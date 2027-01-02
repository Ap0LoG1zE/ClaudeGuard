#!/bin/bash
# 离线冒烟测试：在临时目录解包 claude-guard deb，检查区域面板整合内容。
# 用法：bash test-region-deb.sh /path/to/claude-guard_*.deb
set -euo pipefail
umask 077

if [ "$#" -ne 1 ]; then
    echo "用法: $0 <deb 路径>" >&2
    exit 2
fi

deb_arg=$1
if [ ! -f "$deb_arg" ] || [ ! -r "$deb_arg" ]; then
    echo "FAIL: 找不到可读的 deb 文件: $deb_arg" >&2
    exit 1
fi
deb=$(cd -- "$(dirname -- "$deb_arg")" && pwd)/$(basename -- "$deb_arg")

for tool in dpkg-deb desktop-file-validate; do
    command -v "$tool" >/dev/null 2>&1 || { echo "FAIL: 缺少命令 $tool" >&2; exit 1; }
done
[ -x /usr/bin/python3 ] || { echo "FAIL: 缺少 /usr/bin/python3" >&2; exit 1; }

tmpbase=${TMPDIR:-/tmp}
work=$(mktemp -d "$tmpbase/cg-region-deb.XXXXXX")
cleanup() {
    /usr/bin/python3 -c 'import shutil,sys; shutil.rmtree(sys.argv[1])' "$work"
}
trap cleanup EXIT

fail() {
    echo "FAIL: $*" >&2
    exit 1
}

pass() {
    echo "ok - $*"
}

# 1. 元数据：包名与架构
pkg=$(dpkg-deb -f "$deb" Package)
arch=$(dpkg-deb -f "$deb" Architecture)
[ "$pkg" = "claude-guard" ] || fail "包名应为 claude-guard，实际为: $pkg"
[ "$arch" = "amd64" ] || fail "架构应为 amd64，实际为: $arch"
pass "包名 $pkg，架构 $arch"

# 2. 解包到临时根目录
root="$work/root"
mkdir -p "$root"
dpkg-deb -x "$deb" "$root"

region="$root/usr/lib/claude-guard/region"
panel="$region/panel.py"
system_region="$region/system_region.py"
desktop_entry="$region/desktop_entry.py"
code_check="$region/code_check.py"
claude_menu="$region/claude-menu"
desktop_file="$root/usr/share/applications/io.github.ClaudeGuard.RegionPanel.desktop"
login_service="$root/usr/lib/systemd/user/region-login.service"

for f in "$panel" "$system_region" "$desktop_entry" "$code_check" "$region/policy.py" "$region/../diagnostics.py" \
         "$claude_menu" "$desktop_file" "$login_service"; do
    [ -f "$f" ] || fail "缺少文件: ${f#"$root"}"
done
[ -x "$claude_menu" ] || fail "claude-menu 不可执行: ${claude_menu#"$root"}"
for item in runtime transparent ports clients unmanaged console_bridge policy_admin; do
    test -f "$region/../$item.py" || fail "缺少 $item.py"
done
test -x "$region/../policy_admin.py"
test -x "$region/codex-menu"
test -f "$root/usr/lib/systemd/user/claude-guard-watch.service"
for suffix in timer service; do
    test -f "$root/usr/lib/systemd/system/claude-guard-audit@.$suffix"
    test ! -f "$root/usr/lib/systemd/user/claude-guard-audit@.$suffix"
done
icon=io.github.ClaudeGuard.RegionPanel
cmp "$root/usr/lib/claude-guard/icons/$icon.svg" "$root/usr/share/icons/hicolor/scalable/apps/$icon.svg"
entries=("$root"/usr/share/applications/*.desktop)
[ "${#entries[@]}" -eq 1 ] || fail "应当只有一个应用入口"
grep -Fxq "Icon=$icon" "$desktop_file" || fail "应用图标不一致"
grep -Fxq 'Name=ClaudeGuard for Ubuntu' "$desktop_file" || fail "应用名称不一致"
pass "文件齐全且 claude-menu 可执行"

# 3. 新增文件不得包含硬编码个人 /home/ 路径
new_files=("$panel" "$system_region" "$desktop_entry" "$code_check" "$region/policy.py" "$region/../diagnostics.py" \
           "$claude_menu" "$desktop_file" "$login_service")
if hits=$(grep -R -n -F -- "/home/" "${new_files[@]}" 2>/dev/null); then
    echo "$hits" >&2
    fail "新增文件中出现硬编码 /home/ 路径"
fi
pass "新增文件无硬编码 /home/ 路径"

# 4. 隔离 HOME 后校验 desktop 文件
home="$work/home"
mkdir -p "$home/.config" "$home/.cache" "$home/.local/share" "$home/.local/state" "$home/run"
chmod 700 "$home" "$home/run"
HOME="$home" desktop-file-validate "$desktop_file" > "$work/dfv.out" 2>&1 || {
    cat "$work/dfv.out" >&2
    fail "desktop-file-validate 未通过"
}
if [ -s "$work/dfv.out" ]; then
    cat "$work/dfv.out" >&2
    fail "desktop-file-validate 有告警或错误"
fi
pass "desktop-file-validate 通过"

# 5. 隔离临时 HOME，用系统 python3 -B 导入 panel 模块
(
    cd "$region"
    HOME="$home" XDG_CONFIG_HOME="$home/.config" XDG_CACHE_HOME="$home/.cache" \
    XDG_DATA_HOME="$home/.local/share" XDG_STATE_HOME="$home/.local/state" \
    XDG_RUNTIME_DIR="$home/run" EXPECTED_HOME="$home" EXPECTED_REGION="$region" \
    PYTHONDONTWRITEBYTECODE=1 \
        /usr/bin/python3 -B - <<"PY"
import os
import sys

home = os.environ["HOME"]
assert home == os.environ["EXPECTED_HOME"], "HOME 未被隔离"
region = os.path.realpath(os.environ["EXPECTED_REGION"])
sys.path.insert(0, region)
import panel

panel_dir = os.path.realpath(os.path.dirname(os.path.abspath(panel.__file__)))
assert panel_dir == region, f"导入的 panel 不在临时目录: {panel.__file__}"
assert sys.dont_write_bytecode, "-B 未生效"
assert not os.path.exists(os.path.join(region, "__pycache__")), "生成了 __pycache__"
assert callable(getattr(panel, "Panel", None)), "panel.Panel 缺失"
print("ok - 隔离 HOME 下导入 panel 成功")
PY
)

echo "PASS: test-region-deb.sh"
