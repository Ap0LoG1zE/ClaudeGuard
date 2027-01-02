"""Opt-in network probes. Only return stage labels, elapsed times and interface names."""
import asyncio as aio
import math
import socket
import time

from bridge import Gate, LOCAL
import strict_node

ERRORS = {5:'代理解析失败', 6:'域名解析失败', 7:'连接失败', 22:'HTTP 请求失败',
          28:'超时', 35:'TLS 握手失败', 56:'接收失败', 60:'证书验证失败', 97:'代理握手失败'}


def timings(raw, code):
    if code:
        return ERRORS.get(code, 'HTTPS 探测失败')
    try:
        tcp, tls, first, total = map(float, raw.split())
        if not (0 < tcp <= tls <= first <= total and math.isfinite(total)):
            raise ValueError
    except ValueError:
        return '计时不可用'
    return (f'连接 {tcp*1000:.0f} · 隧道及 TLS {(tls-tcp)*1000:.0f} · '
            f'首字节等待 {(first-tls)*1000:.0f} · 总计 {total*1000:.0f} ms')


async def https(port, url):
    proc = await aio.create_subprocess_exec(
        'curl', '-q', '-fs', '--max-time', '10', '--max-filesize', '65536',
        '--output', '/dev/null', '--noproxy', '', '--proxy', f'http://{LOCAL}:{port}',
        '--write-out', '%{time_connect} %{time_appconnect} %{time_starttransfer} %{time_total}',
        '--url', url, stdout=aio.subprocess.PIPE, stderr=aio.subprocess.DEVNULL)
    try:
        raw, _ = await proc.communicate()
        return timings(raw, proc.returncode)
    finally:
        if proc.returncode is None:
            proc.kill()
            await proc.wait()


async def upstream(pin):
    try:
        endpoint, _ = strict_node.build(strict_node.select(strict_node.PROFILE, pin))
        expected = strict_node.interface()
        started = time.monotonic()
        _, writer = await aio.wait_for(strict_node.dial(endpoint), 4)
        try:
            actual = writer.get_extra_info('socket').getsockopt(
                socket.SOL_SOCKET, socket.SO_BINDTODEVICE, 16).rstrip(b'\0')
            elapsed = (time.monotonic()-started)*1000
            if actual != expected.encode():
                return '上游 TCP · 默认网卡已变化或绑定不匹配'
            return f'上游 TCP · {expected} 绑定匹配 · {elapsed:.0f} ms'
        finally:
            writer.close()
            await writer.wait_closed()
    except TimeoutError:
        return '上游 TCP · 超时'
    except OSError:
        return '上游 TCP · 请检查物理默认路由和节点连接'
    except Exception:
        return '上游 TCP · 请检查节点配置'


async def diagnose(cfg):
    pin = cfg['strict_node']
    lines = [await upstream(pin) if pin else '系统代理模式 · 未采样独立节点']
    gate = Gate(cfg['proxy_port'], pin)
    server = await aio.start_server(gate.accept, LOCAL, 0)
    async with server:
        gate.switch(True)
        try:
            port = server.sockets[0].getsockname()[1]
            results = await aio.gather(*(https(port, url) for url in cfg['endpoints'][:3]))
            return lines + [f'HTTPS {i} · {value}' for i,value in enumerate(results, 1)]
        finally:
            gate.switch(False)


if __name__ == '__main__':
    from health import load

    try:
        print(*aio.run(diagnose(load())), sep='\n')
    except Exception:
        print('无法完成诊断，请检查配置和本机网络。')
        raise SystemExit(1) from None
