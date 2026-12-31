#!/usr/bin/env python3
"""Ubuntu 26.04 / GNOME 区域切换器。始终以桌面用户运行。"""
import argparse
import fcntl
import json
import os
import re
from pathlib import Path
import subprocess
import tempfile
from xml.sax.saxutils import escape

from launch import FAMILIES

HOME = Path.home()
STATE = HOME / '.local/state/region-switch'
BACKUP = STATE / 'original.json'
FONT = HOME / '.config/fontconfig/conf.d/99-region-switch.conf'
PAM = HOME / '.pam_environment'
APPS = {
    'desktop': (HOME / '.config/Claude/config.json', 'locale', 'en-US'),
    'guard': (HOME / '.config/claude-guard/config.json', 'system_timezone', 'UTC'),
}
ACCOUNT = ['org.freedesktop.Accounts', f'/org/freedesktop/Accounts/User{os.getuid()}',
           'org.freedesktop.Accounts.User']
AUTO = ['org.gnome.desktop.datetime', 'automatic-timezone']
EN = 'en_US.UTF-8'


def run(*cmd):
    p = subprocess.run(cmd, text=True, capture_output=True)
    if p.returncode:
        raise RuntimeError(p.stderr.strip() or f'{cmd[0]} 操作未完成')
    return p.stdout.strip()


def prop(service, name):
    args = ACCOUNT if service == 'user' else [
        'org.freedesktop.' + service, '/org/freedesktop/' + service, 'org.freedesktop.' + service]
    return json.loads(run('busctl', '--json=short', 'get-property', *args, name))['data']


def atomic(path, value):
    if path.is_symlink():
        raise RuntimeError(f'不覆盖符号链接 {path}')
    path.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as tmp:
        temp = Path(tmp.name)
        tmp.write(value.encode())
        tmp.flush()
        os.fsync(tmp.fileno())
    try:
        if path.exists():
            temp.chmod(path.stat().st_mode & 0o777)
        temp.replace(path)
    finally:
        temp.unlink(missing_ok=True)


def font_xml():
    rules = ''.join(f'<pattern><patelt name="family"><string>{escape(f)}</string>'
                    '</patelt></pattern>\n' for f in FAMILIES)
    return f'<fontconfig><selectfont><rejectfont>{rules}</rejectfont></selectfont></fontconfig>\n'


def pam_lines(text):
    return [line for line in text.splitlines(keepends=True)
            if re.match(r'^(LANG|LANGUAGE)(?:\s+DEFAULT|=)', line)]


def set_login_locale(lines):
    current = PAM.read_text() if PAM.exists() else ''
    previous = pam_lines(current)
    if previous == lines:
        return
    remaining = ''.join(line for line in current.splitlines(keepends=True) if line not in previous)
    if not lines and not remaining:
        PAM.unlink(missing_ok=True)
    else:
        atomic(PAM, ''.join(lines) + remaining)


CHROME_KEYS = {
    'intl': {'selected_languages': 'en-US,en', 'accept_languages': 'en-US,en'},
    'webrtc': {'ip_handling_policy': 'disable_non_proxied_udp'},
    'account_values.intl': {'selected_languages': 'en-US,en', 'accept_languages': 'en-US,en'},
}


def chrome_path():
    return HOME / '.config/google-chrome/Default/Preferences'


def chrome_closed():
    lock = chrome_path().parents[1] / 'SingletonLock'
    if lock.is_symlink():
        host, _, pid = str(lock.readlink()).rpartition('-')
        if host == os.uname().nodename and pid.isdigit() and not Path('/proc', pid).exists():
            return  # Chrome handles its own stale lock at next startup.
    if lock.is_symlink() or lock.exists():
        raise RuntimeError('请先在日常 Chrome 中按 Ctrl+Shift+Q 完全退出，再重试。')


def chrome_state():
    path = chrome_path()
    if not path.exists():
        return None
    prefs = json.loads(path.read_text())
    result = {}
    for group, keys in CHROME_KEYS.items():
        fields = prefs
        for part in group.split('.'):
            fields = fields.get(part) if fields is not None else None
        if fields is not None:
            result[group] = {k: fields[k] for k in keys if k in fields}
    return result


def set_chrome(saved, restore):
    chrome_closed()
    path = chrome_path()
    raw = path.read_text()
    prefs = json.loads(raw)
    for group, keys in CHROME_KEYS.items():
        parent = prefs
        if group == 'account_values.intl':
            if not saved.get(group):
                continue
            parent = prefs.get('account_values', {})
            if 'intl' not in parent:
                raise RuntimeError('Chrome 账号偏好已变化，请检查是否切换了账号')
        name = group.split('.')[-1]
        fields = parent.setdefault(name, {})
        original = saved.get(group, {})
        for key, target in keys.items():
            if fields.get(key) not in (target, original.get(key)):
                raise RuntimeError(f'Chrome 的 {group}.{key} 已另行修改，未覆盖')
            if not restore:
                fields[key] = target
            elif key in original:
                fields[key] = original[key]
            else:
                fields.pop(key, None)
        if not fields and group not in saved:
            del parent[name]
    chrome_closed()
    if path.read_text() != raw:
        raise RuntimeError('Chrome 偏好发生变化，请退出后重试')
    if prefs != json.loads(raw):
        atomic(path, json.dumps(prefs, ensure_ascii=False, separators=(',', ':')))


def snapshot():
    data = dict(zone=prop('timedate1', 'Timezone'), locale=prop('locale1', 'Locale'),
                auto=run('gsettings', 'get', *AUTO), languages=prop('user', 'Languages'),
                formats=prop('user', 'FormatsLocale'), pam=pam_lines(PAM.read_text()) if PAM.exists() else [],
                apps={}, font=font_xml())
    for name, (path, key, _) in APPS.items():
        if path.exists():
            obj = json.loads(path.read_text())
            if key in obj and (name != 'guard' or obj[key] == data['zone']):
                data['apps'][name] = obj[key]
    return data


def update_app(name, value, allowed):
    path, key, _ = APPS[name]
    obj = json.loads(path.read_text())
    if obj.get(key) == value:
        return
    if obj.get(key) != allowed:
        raise RuntimeError(f'{path} 的 {key} 已另行修改，未覆盖')
    obj[key] = value
    atomic(path, json.dumps(obj, ensure_ascii=False, indent=2) + '\n')


def login_policy():
    return (HOME / '.config/systemd/user/graphical-session-pre.target.wants/region-login.service').is_file()


def apply(old, restore):
    errors = []

    def step(fn, *args):
        try:
            fn(*args)
        except Exception as exc:
            if not restore:
                raise
            errors.append(str(exc))

    def set_auto(value):
        if run('gsettings', 'get', *AUTO) != value:
            run('gsettings', 'set', *AUTO, value)

    def change(service, key, value, cmd):
        if prop(service, key) != value:
            run(*cmd)
            if prop(service, key) != value:
                raise RuntimeError(f'{key} 未切换至 {value}')

    def account(key, values):
        params = ['as', str(len(values)), *values] if isinstance(values, list) else ['s', values]
        change('user', key, values, ['busctl', '--allow-interactive-authorization=yes',
                                    'call', *ACCOUNT, 'Set' + key, *params])

    def fonts():
        if restore:
            if FONT.exists() and FONT.read_text() != old['font']:
                raise RuntimeError(f'{FONT} 已另行修改，未删除')
            FONT.unlink(missing_ok=True)
        else:
            atomic(FONT, old['font'])

    zone = old['zone'] if restore else 'UTC'
    locale = old['locale'] if restore else ['LANG=' + EN]
    if not restore:
        step(set_auto, 'false')
    step(change, 'timedate1', 'Timezone', zone, ['timedatectl', 'set-timezone', zone])
    step(change, 'locale1', 'Locale', locale, ['localectl', 'set-locale', *locale])
    step(account, 'Languages', old['languages'] if restore else [EN])
    step(account, 'FormatsLocale', old['formats'] if restore else EN)
    step(set_login_locale, old['pam'] if restore else
         ['LANGUAGE\tDEFAULT=en_US:en\n', 'LANG\tDEFAULT=en_US.UTF-8\n'])
    if restore:
        step(set_auto, 'false' if login_policy() else old['auto'])
    step(fonts)
    for name, original in old['apps'].items():
        target = APPS[name][2]
        step(update_app, name, original if restore else target, target if restore else original)
    if 'chrome' in old:
        step(set_chrome, old['chrome'], restore)
    if errors:
        raise RuntimeError('恢复尚未完成，请重试。原始备份已保留。\n' + '\n'.join(errors))


def check_clients():
    for p in Path('/proc').glob('[0-9]*/exe'):
        try:
            if p.parent.stat().st_uid != os.getuid():
                continue
            running = p.readlink().name.startswith('claude-desktop')
            guard = os.fsencode(HOME / '.local/share/claude-guard/guard.py')
            args = (p.parent / 'cmdline').read_bytes().split(b'\0')
            if (guard in args or b"/usr/lib/claude-guard/guard.py" in args) and any(arg in args for arg in (b'desktop', b'code', b'browser', b'run')):
                raise RuntimeError('请先退出正在运行的 ClaudeGuard for Ubuntu，再执行切换。')
        except OSError:
            continue
        if running:
            raise RuntimeError('请先从托盘完全退出 Claude Desktop，再执行切换。')


def switch(action):
    active = BACKUP.exists()
    if action == 'status':
        s = snapshot()
        chrome = chrome_state()
        return (f'{"已保存原值，可恢复" if active else "未切换"}\n'
                f'系统时区 {s["zone"]}，自动时区 {s["auto"]}\n系统语言 {s["locale"]}\n'
                f'登录语言 {s["languages"]}，区域 {s["formats"]}\n客户端 {s["apps"]}\n'
                f'Chrome {chrome}\n'
                f'字体规则 {"已加载配置" if FONT.exists() else "未配置"}')
    if action == 'add-chrome':
        if not active:
            raise RuntimeError('请先执行 on')
        chrome_closed()
        old = json.loads(BACKUP.read_text())
        if 'chrome' not in old:
            saved = chrome_state()
            if saved is None:
                raise RuntimeError('未找到日常 Chrome 配置')
            old['chrome'] = saved
            atomic(BACKUP, json.dumps(old, ensure_ascii=False))
        current = chrome_state()
        if current and 'account_values.intl' in current and 'account_values.intl' not in old['chrome']:
            old['chrome']['account_values.intl'] = current['account_values.intl']
            atomic(BACKUP, json.dumps(old, ensure_ascii=False))
        set_chrome(old['chrome'], False)
        return '已将日常 Chrome 偏好纳入当前切换和恢复。'
    if action == 'toggle':
        action = 'restore' if active else 'on'
    if (action == 'restore') != active:
        return '已有备份，请先恢复。' if active else '没有待恢复的设置。'
    if (active and 'chrome' in json.loads(BACKUP.read_text())) or (not active and chrome_path().exists()):
        chrome_closed()
    check_clients()
    if active:
        apply(json.loads(BACKUP.read_text()), True)
        BACKUP.unlink()
        return '已恢复原区域设置。请保存工作，注销并重新登录。'
    if FONT.exists() or FONT.is_symlink() or PAM.is_symlink():
        raise RuntimeError('发现冲突的字体配置或 PAM 符号链接，未切换。')
    old = snapshot()
    saved = chrome_state()
    if saved is not None:
        old['chrome'] = saved
    if not old['locale'] or not old['languages'] or 'en_US.utf8' not in run('locale', '-a').splitlines():
        raise RuntimeError('请检查系统语言和英文语言包。')
    atomic(BACKUP, json.dumps(old, ensure_ascii=False))
    try:
        apply(old, False)
    except Exception as exc:
        apply(old, True)
        BACKUP.unlink()
        raise RuntimeError(f'切换失败，已回滚。\n{exc}') from exc
    return '已切换至 UTC 和美式英语。请保存工作，注销并重新登录。'


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('action', choices=['on', 'restore', 'toggle', 'status', 'add-chrome'])
    parser.add_argument('--gui', action='store_true')
    args = parser.parse_args()
    error = False
    try:
        if os.getuid() == 0:
            raise RuntimeError('请使用普通桌面用户运行，不要加 sudo。')
        STATE.mkdir(mode=0o700, parents=True, exist_ok=True)
        with (STATE / 'lock').open('a') as lock:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
            if args.gui and args.action in ('toggle', 'on', 'restore'):
                prompt = ('恢复备份的时区、语言、字体及应用偏好？' if args.action == 'restore' or (args.action == 'toggle' and BACKUP.exists()) else
                          '将全机时区和默认语言改为 UTC 和美式英语？\n'
                          '同时调整本账户登录语言、字体、日常 Chrome 语言和 WebRTC、Claude Desktop 语言和匹配的 ClaudeGuard for Ubuntu 时区。')
                if subprocess.call(['zenity', '--question', '--title=系统区域切换',
                                    '--text=' + prompt + ('\n保留守护自启和关闭自动时区的设置。' if login_policy() else '') + '\n请先完全退出 Chrome、Claude Desktop 和受保护的会话。之后需注销并重新登录。']):
                    return 0
            message = switch(args.action)
    except Exception as exc:
        error = True
        message = str(exc)
    if args.gui:
        subprocess.run(['zenity', '--error' if error else '--info', '--no-markup',
                        '--title=系统区域切换', '--text=' + message])
    else:
        print(message)
    return int(error)


if __name__ == '__main__':
    raise SystemExit(main())
