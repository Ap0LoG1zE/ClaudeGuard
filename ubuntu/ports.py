"""Per-client TCP bridges, never expose a general path to host loopback."""
import asyncio as aio
from contextlib import asynccontextmanager
import json
from pathlib import Path
import re
import subprocess
import sys
from bridge import LOCAL, relay

PATTERN = re.compile(r'(desktop|code|codex|codex-desktop):(mcp|oauth):([1-9][0-9]{3,4})')


def parse(values, proxy=7897):
    if not isinstance(values,list) or len(values)>32:
        raise ValueError('最多允许 32 条本地端口规则')
    seen = set()
    rules = set()
    for value in values:
        match = PATTERN.fullmatch(value) if isinstance(value,str) else None
        if not match:
            raise ValueError('本地端口格式示例 code:mcp:3000')
        app, kind, number = match.groups()
        port = int(number)
        if (not 1024<=port<=65535 or port in {proxy,17897,17898,19981,19982}
                or (app,port) in seen):
            raise ValueError('本地端口越界、重复或与代理冲突')
        seen.add((app,port))
        rules.add((app,kind,port))
    return rules


def update_filter(ports):
    rules = 'flush set inet cg local_tcp\n'
    if ports:
        rules += 'add element inet cg local_tcp { '+','.join(map(str,sorted(ports)))+' }\n'
    subprocess.run(['/usr/sbin/nft','-f','-'],input=rules,text=True,check=True)


class Bridges:
    def __init__(self, path, inside):
        self.root = Path(path).parent
        self.inside = inside
        self.listeners = {}
        self.streams = {}

    async def add(self, kind, port):
        path = self.root/f'{kind}-{port}'
        tcp = self.inside == (kind=='mcp')
        tasks = set()

        async def forward(r,w):
            task = aio.current_task()
            tasks.add(task)
            try:
                if (kind,port) not in self.listeners:
                    w.close()
                    return
                await relay(r,w,lambda: (aio.open_unix_connection(path) if tcp
                                         else aio.open_connection(LOCAL,port)))
            finally:
                tasks.discard(task)

        if tcp:
            server = await aio.start_server(forward,LOCAL,port)
        else:
            server = await aio.start_unix_server(forward,path)
        self.listeners[kind,port] = server
        self.streams[kind,port] = tasks

    async def apply(self, desired):
        for key in self.listeners.keys()-desired:
            server = self.listeners.pop(key)
            server.close()
            pending = list(self.streams.pop(key))
            for task in pending:
                task.cancel()
            await aio.gather(*pending,return_exceptions=True)
            await server.wait_closed()
        for key in desired-self.listeners.keys():
            await self.add(*key)


@asynccontextmanager
async def active(path, app, inside=False, config=None):
    if not app:
        yield
        return
    if config is None:
        from health import CONFIG
        config = CONFIG
    bridges = Bridges(path,inside)
    previous = None

    async def refresh():
        nonlocal previous
        try:
            cfg = json.loads(config.read_text())
            rules = parse(cfg.get('local_ports',[]),cfg.get('proxy_port',7897))
            desired = {(k,p) for a,k,p in rules if a==app}
        except (OSError, ValueError, TypeError, AttributeError):
            desired = set()
        if desired != previous:
            await bridges.apply(desired)
            if inside:
                update_filter({p for _,p in desired})
            previous = desired

    async def watch():
        while True:
            await aio.sleep(0.5)
            try:
                await refresh()
            except (OSError,subprocess.CalledProcessError):
                await bridges.apply(set())
                print('本地端口更新失败，已关闭本次会话的端口桥接',file=sys.stderr)
                return

    task = None
    try:
        await refresh()
        task = aio.create_task(watch())
        yield
    finally:
        if task:
            task.cancel()
            await aio.gather(task,return_exceptions=True)
        await bridges.apply(set())
