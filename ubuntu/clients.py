"""Client selection and single-instance safety checks."""
from pathlib import Path
import shutil

def codex_command(desktop, args):
    if not desktop:
        exe = shutil.which('codex') or str(Path.home()/'.local/bin/codex')
        return [exe,*args]
    exe = next((str(p) for p in (Path('/usr/bin/chatgpt'),Path('/usr/bin/codex-desktop'),
                                 Path('/opt/Codex/codex')) if p.is_file()),None)
    if not exe:
        raise RuntimeError('未找到 Codex 桌面应用')
    safe = [x for x in args if x.startswith(('codex://','chatgpt://','https://','http://'))
            or (not x.startswith('-') and Path(x).is_file())]
    return [exe,'--disable-setuid-sandbox',*safe]


def codex_profile():
    """Read the explicitly provisioned profile. Never infer settings from probes."""
    import ipaddress
    import json
    import re
    from zoneinfo import ZoneInfo, ZoneInfoNotFoundError
    from health import CONFIG
    from region.policy import PORT
    path = CONFIG.with_name('codex-env.json')
    if not path.exists():
        return None
    try:
        data = json.loads(path.read_text())
        if set(data) != {'country','region','expected_exit_ip','timezone','language',
                         'locale','proxy_port','no_proxy'}:
            raise ValueError
        address = ipaddress.IPv4Address(str(data['expected_exit_ip']))
        lang = data['language']
        if (not address.is_global or address.is_multicast
                or not re.fullmatch('[a-z]{2}-[A-Z]{2}', lang)
                or data['locale'] != lang.replace('-','_')+'.UTF-8'
                or not re.fullmatch('[A-Z]{2}', data['country'])
                or not isinstance(data['region'],str) or not data['region'].strip()
                or data['proxy_port'] != PORT
                or data['no_proxy'] != 'localhost,127.0.0.1,::1'):
            raise ValueError
        ZoneInfo(data['timezone'])
        return data
    except (TypeError,ValueError,OSError,ZoneInfoNotFoundError):
        raise RuntimeError('请核对 codex-env.json 的出口、区域、语言、时区和专用端口') from None


def matches_exit(profile, route):
    return all(route.get(k)==profile[v] for k,v in (
        ('country','country'), ('region','region'), ('ip','expected_exit_ip')))


def codex_environment(profile, env):
    url = 'http://127.0.0.1:'+str(profile['proxy_port'])
    return dict(env, TZ=profile['timezone'], LANG=profile['locale'], LC_ALL=profile['locale'],
                LANGUAGE=profile['language'].replace('-','_')+':'+profile['language'][:2],
                HTTP_PROXY=url, HTTPS_PROXY=url, http_proxy=url, https_proxy=url,
                NO_PROXY=profile['no_proxy'], no_proxy=profile['no_proxy'])
