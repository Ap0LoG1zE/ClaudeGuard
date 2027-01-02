#!/usr/bin/env python3
"""以临时区域设置打开中文检测页。"""
import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
from xml.sax.saxutils import escape

URL = 'https://fuck-claude.vercel.app/zh/'
FAMILIES = """
Microsoft YaHei|Microsoft YaHei UI|SimSun|NSimSun|SimHei|KaiTi|FangSong|DengXian
PingFang SC|Hiragino Sans GB|STHeiti|STSong|Songti SC|Source Han Sans CN|Source Han Sans SC
Noto Sans CJK SC|Noto Serif CJK SC|WenQuanYi Micro Hei|WenQuanYi Zen Hei
Microsoft JhengHei|PMingLiU|MingLiU|DFKai-SB|PingFang TC|PingFang HK|Source Han Sans TW|Noto Sans CJK TC|Noto Serif CJK TC|AR PL UMing TW
MiSans|MIUI|HarmonyOS Sans SC|HarmonyOS Sans|HONOR Sans|OPPO Sans|vivo Sans
Alibaba PuHuiTi|Alibaba Sans|DingTalk JinBuTi|Douyin Sans|HYQiHei
FZShuSong-Z01S|FZKai-Z03S|FZHei-B01S|FZFangSong-Z02S
""".strip().replace('\n', '|').split('|')


def configure(root, native=False):
    chrome = shutil.which('google-chrome')
    if not chrome:
        raise SystemExit('未找到 google-chrome')
    config = root / 'fonts.conf'
    patterns = ''.join(
        f'<pattern><patelt name="family"><string>{escape(name)}</string></patelt></pattern>\n'
        for name in FAMILIES)
    config.write_text('<fontconfig><include>/etc/fonts/fonts.conf</include>'
                      f'<selectfont><rejectfont>{patterns}</rejectfont></selectfont></fontconfig>')
    env = dict(os.environ, TZ='UTC', LANG='en_US.UTF-8', LC_ALL='en_US.UTF-8',
               LANGUAGE='en_US:en', FONTCONFIG_FILE=str(config))
    profile = root / 'chrome'
    default = profile / 'Default'
    default.mkdir(parents=True)
    (default / 'Preferences').write_text(json.dumps({
        'intl': {'accept_languages': 'en-US,en', 'selected_languages': 'en-US,en'},
        'webrtc': {'ip_handling_policy': 'disable_non_proxied_udp'},
    }))
    args = [chrome, f'--user-data-dir={profile}', '--lang=en-US',
            '--no-first-run', '--no-default-browser-check', '--disable-background-mode',
            '--force-webrtc-ip-handling-policy=disable_non_proxied_udp']
    if not native:
        version = subprocess.check_output([chrome, '--product-version'], text=True)
        major = int(version.split('.')[0])
        args.append('--user-agent=Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) '
                    f'AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{major}.0.0.0 Safari/537.36')
    return args, env


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--native', action='store_true', help='保留 Linux User-Agent')
    parser.add_argument('--preview', action='store_true', help='只显示设置')
    opts = parser.parse_args()
    print('临时 Chrome | UTC | en-US | 限制 WebRTC 直连 UDP | 过滤指定字体 |',
          '原始 UA' if opts.native else '模拟 macOS Chrome UA', flush=True)
    if opts.preview:
        return
    with tempfile.TemporaryDirectory(prefix='region-check-') as directory:
        args, env = configure(Path(directory), opts.native)
        return subprocess.call([*args, URL], env=env)


if __name__ == '__main__':
    raise SystemExit(main())
