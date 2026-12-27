"""Explicit, on-demand Claude Code checks. No model calls during panel refresh."""
import json
import subprocess
import tempfile
from pathlib import Path


GUARD = (Path('/usr/bin/claude-guard') if Path(__file__).resolve().parents[1] == Path('/usr/lib/claude-guard')
         else Path.home()/'.local/bin/claude-guard')


def invoke(args, timeout):
    with tempfile.TemporaryDirectory(prefix='code-check-') as folder:
        try:
            p = subprocess.run([str(GUARD), 'code', *args],
                               cwd=folder, stdin=subprocess.DEVNULL, capture_output=True,
                               timeout=timeout, text=True)
            data = json.loads(p.stdout)
            if isinstance(data, dict):
                return p.returncode, data
        except (OSError, ValueError, subprocess.TimeoutExpired):
            pass
    return None, {}


def check(rows, send=False):
    for key, title in [('daemon','守护服务'), ('node','节点服务'), ('lock','直连锁'),
                       ('check','网络检查')]:
        if key in ('node', 'lock') and rows.get(key, ('',''))[1] == 'muted':
            continue
        if rows.get(key, ('',''))[1] != 'good':
            return False, f'{title}未就绪，请检查网络与守护面板。未发消息。'
    rc, auth = invoke(['auth','status'], 15)
    if auth.get('loggedIn') is False:
        return False, '未登录。请先确认账号权限，再在新终端运行 claude auth login。未发消息。'
    if rc != 0 or auth.get('loggedIn') is not True:
        return False, '无法确认登录状态。未发消息。'
    if not send:
        return True, '已登录。尚未验证模型能否回复。'
    rc, data = invoke(['-p','只回答 17 加 26 的和，只输出数字。','--tools','',
                       '--no-session-persistence','--output-format','json'], 75)
    if rc == 0 and data.get('is_error') is False:
        if str(data.get('result','')).strip() == '43':
            return False, '实测通过。Claude Code 回复了 43。'
        return False, '收到结果，但与预期的 43 不一致。'
    status = data.get('api_error_status')
    detail = f'（HTTP {status}）' if isinstance(status,int) else ''
    return False, f'未能验证模型回复{detail}。请检查账号权限、额度及网络。'
