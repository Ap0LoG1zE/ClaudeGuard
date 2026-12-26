"""Static diagnostics adapted from Fingerprint.cs. See THIRD_PARTY_NOTICES-FuckClaude.txt."""

import datetime
import json
import os
import subprocess
from pathlib import Path

from health import timezone

CNTIMEZONES = [
    "Asia/Shanghai",
    "Asia/Urumqi",
    "Asia/Chongqing",
    "Asia/Chungking",
    "Asia/Harbin",
    "Asia/Kashgar",
]
GREATERCNTIMEZONES = ["Asia/Hong_Kong", "Asia/Macau"]
FONTSSC = [
    "Microsoft YaHei",
    "Microsoft YaHei UI",
    "SimSun",
    "NSimSun",
    "SimHei",
    "KaiTi",
    "FangSong",
    "DengXian",
    "PingFang SC",
    "Hiragino Sans GB",
    "STHeiti",
    "STSong",
    "Songti SC",
    "Source Han Sans CN",
    "Source Han Sans SC",
    "Noto Sans CJK SC",
    "Noto Serif CJK SC",
    "WenQuanYi Micro Hei",
    "WenQuanYi Zen Hei",
]
FONTSTC = [
    "Microsoft JhengHei",
    "PMingLiU",
    "MingLiU",
    "DFKai-SB",
    "PingFang TC",
    "PingFang HK",
    "Source Han Sans TW",
    "Noto Sans CJK TC",
]
FONTSCNVENDOR = [
    "MiSans",
    "MIUI",
    "HarmonyOS Sans SC",
    "HarmonyOS Sans",
    "HONOR Sans",
    "OPPO Sans",
    "vivo Sans",
    "Alibaba PuHuiTi",
    "Alibaba Sans",
    "DingTalk JinBuTi",
    "Douyin Sans",
    "HYQiHei",
    "FZShuSong-Z01S",
    "FZKai-Z03S",
    "FZHei-B01S",
    "FZFangSong-Z02S",
]


def preferences(file):
    try:
        obj = json.loads((Path.home() / ".config/microsoft-edge" / file).read_text())
        return obj if isinstance(obj, dict) else {}
    except (OSError, ValueError):
        return {}


def language_score(langs):
    kept = []
    tw = False
    for lang in langs:
        lang = lang.lower().strip()
        if lang.startswith("zh-tw") or ("hant" in lang and "tw" in lang):
            tw = True
        elif lang and not (lang == "zh" and tw):
            kept.append(lang)
    if not kept:
        return 0

    def cn(v):
        return v.startswith("zh-cn") or v == "zh" or "hans" in v

    if cn(kept[0]):
        return 1
    if kept[0].startswith(("zh-hk", "zh-mo")) or "hant" in kept[0]:
        return 0.5
    if any(cn(l) for l in kept):
        return 0.7
    return 0.4 if any(l.startswith("zh") for l in kept) else 0


def fingerprint():
    tz = timezone()
    offset = datetime.datetime.now().astimezone().utcoffset().total_seconds() / 3600
    prefs = preferences("Default/Preferences")
    lang = os.getenv("LANG", "").split(".")[0].replace("_", "-")
    langs = prefs.get("intl", {}).get("accept_languages", lang)
    locale = preferences("Local State").get("intl", {}).get("app_locale", lang).lower()
    try:
        fonts = subprocess.check_output(
            ["fc-list", ":", "family"], text=True, timeout=3
        ).casefold()
    except (OSError, subprocess.SubprocessError):
        fonts = ""
    sc, tc, vendor = (
        [n for n in names if n.casefold() in fonts]
        for names in [FONTSSC, FONTSTC, FONTSCNVENDOR]
    )
    rtc = prefs.get("webrtc", {})
    policy = rtc.get("ip_handling_policy", "未验证")
    restricted = (
        policy == "disable_non_proxied_udp"
        and not rtc.get("multiple_routes_enabled")
        and not rtc.get("nonproxied_udp_enabled")
    )
    rows = [
        (
            "时区",
            tz,
            1 if tz in CNTIMEZONES else 0.6 if tz in GREATERCNTIMEZONES else 0,
            24,
        ),
        ("UTC 偏移", f"{offset:+g}", 0.7 if offset == 8 else 0, 3),
        ("语言", langs, language_score(langs.split(",")), 18),
        (
            "区域格式",
            locale,
            1
            if locale.startswith("zh-cn") or "hans" in locale or locale == "zh"
            else 0.5
            if locale.startswith("zh") and not locale.startswith("zh-tw")
            else 0,
            4,
        ),
        (
            "中文字体",
            ", ".join((sc or tc)[:4]),
            min(1, 0.75 + 0.08 * len(sc)) if sc else 0.2 if tc else 0,
            14,
        ),
        (
            "厂商字体",
            ", ".join(vendor[:3]),
            1 if len(vendor) > 1 else 0.8 if vendor else 0,
            10,
        ),
        ("WebRTC 配置", policy, 0.5 if rtc and not restricted else 0, 10),
        ("浏览器品牌", "未检测", 0, 8),
        ("设备厂商", "未检测", 0, 6),
        ("Emoji", "未检测", 0, 3),
    ]
    total = sum(int(x * w + 0.5) for _, _, x, w in rows)
    return (
        f"静态地区信号   {total}/100   ·   非风险概率\n\n"
        + "\n".join(
            f"{name}   +{int(x * w + 0.5)}    {raw or '未检出'}"
            for name, raw, x, w in rows
        )
        + "\n\n依据系统与 Edge 本地偏好，缺失时使用系统语言。\n未运行网页、ICE 或 UA 实测，不参与阻断。"
    )
