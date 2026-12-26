"""Shared forwarding gate. The strict path only accepts a private Unix socket."""

import asyncio as aio
import os
from pathlib import Path

LOCAL = "127.0.0.1"


def node_socket(pin):
    return (
        Path(os.environ["XDG_RUNTIME_DIR"]) / "claude-guard-node" / (pin[:24] + ".sock")
    )


async def relay(reader, writer, connect):
    async def copy(src, dst):
        while data := await src.read(65536):
            dst.write(data)
            await dst.drain()
        if dst.can_write_eof():
            dst.write_eof()

    streams = [writer]
    tasks = []
    try:
        peer, output = await aio.wait_for(connect(), 4)
        streams.append(output)
        tasks = [
            aio.create_task(copy(reader, output)),
            aio.create_task(copy(peer, writer)),
        ]
        await aio.gather(*tasks)
    except (OSError, TimeoutError):
        pass
    finally:
        for task in tasks:
            task.cancel()
        for stream in streams:
            stream.close()


class Gate:
    def __init__(self, port, pin=""):
        self.pin = pin
        self.port = port
        self.enabled = False
        self.sessions = set()

    def switch(self, enabled):
        self.enabled = enabled
        if not enabled:
            for session in self.sessions:
                session.cancel()

    async def accept(self, reader, writer):
        if not self.enabled:
            writer.close()
            return
        task = aio.current_task()
        self.sessions.add(task)
        try:
            if self.pin:
                await relay(
                    reader,
                    writer,
                    lambda: aio.open_unix_connection(node_socket(self.pin)),
                )
            else:
                await relay(
                    reader, writer, lambda: aio.open_connection(LOCAL, self.port)
                )
        finally:
            self.sessions.remove(task)
