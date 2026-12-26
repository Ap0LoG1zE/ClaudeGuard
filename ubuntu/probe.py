"""Run under either network policy."""

import socket
import subprocess
import sys

if len(sys.argv) == 1 and {name for _, name in socket.if_nameindex()} != {"lo"}:
    raise SystemExit("意外的网络接口")
for addr in ("1.1.1.1", "2606:4700:4700::1111"):
    try:
        connection = socket.create_connection((addr, 443), 2)
    except OSError as error:
        if (
            len(sys.argv) > 1
            and addr == "1.1.1.1"
            and not isinstance(error, PermissionError)
        ):
            raise SystemExit(f"未确认 Landlock 阻断 {error}")
        continue
    connection.close()
    raise SystemExit("直连未阻断")
try:
    socket.socket(socket.AF_INET, socket.SOCK_DGRAM).close()
except PermissionError:
    pass
else:
    if len(sys.argv) > 1:
        raise SystemExit("UDP 未阻断")
subprocess.run(
    [
        "curl",
        "-q",
        "-fsS",
        "-m",
        "10",
        "-o",
        "/dev/null",
        "https://www.cloudflare.com/cdn-cgi/trace",
    ],
    check=True,
)
print(
    "Desktop" if len(sys.argv) > 1 else "Code",
    "PASS IPv4/IPv6 直连失败，代理 HTTPS 成功",
)
