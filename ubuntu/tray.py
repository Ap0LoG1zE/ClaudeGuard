"""GTK desktop client. The supervisor and sessions run independently."""

import fcntl
import json
import os
import subprocess
import sys
import time
from pathlib import Path

import gi

gi.require_version("Gtk", "3.0")
try:
    gi.require_version("AyatanaAppIndicator3", "0.1")
    from gi.repository import AyatanaAppIndicator3 as Indicator
except ValueError:
    gi.require_version("AppIndicator3", "0.1")
    from gi.repository import AppIndicator3 as Indicator
from gi.repository import GLib, Gtk

from health import CONFIG, ROOT, load, status, validate, write
from signals import fingerprint

COMMAND = ROOT / "claude-guard"
if not COMMAND.exists():
    COMMAND = Path.home() / ".local/bin/claude-guard"
LABELS = {
    "healthy": "出口正常",
    "checking": "验证中",
    "blocked": "已阻断",
    "stopped": "未运行",
}
UPLOADS = Path.home() / "ClaudeGuard"


def run(*args):
    subprocess.Popen(
        ["systemd-run", "--user", "--quiet", "--collect", COMMAND, *args],
        start_new_session=True,
    )


def read():
    try:
        return status()
    except (OSError, RuntimeError, ValueError) as e:
        return {"state": "stopped", "reason": str(e)}


def details(d):
    parts = [f"网络守护    {LABELS[d['state']]}   {d.get('reason', '')}"]
    if d.get("updated"):
        parts.append(
            "更新于    " + time.strftime("%F %T", time.localtime(d["updated"]))
        )
    for key, label in [("proxy", "HTTP 代理"), ("tun", "TUN 接口")]:
        route = d.get("routes", {}).get(key, {})
        parts.append(
            label
            + "    "
            + (
                "  ".join(
                    str(route.get(k, ""))
                    for k in ("country", "region", "ip", "source", "warning")
                ).strip()
                or "无结果"
            )
        )
    parts.extend(
        [
            "专属节点    " + ("已指定" if d.get("strict_node") else "未开启"),
            "系统时区    " + d.get("timezone", "—"),
            "BPF 系统直连锁    "
            + (
                "已记录 127.0.0.1:17897，详见管理员状态"
                if d.get("policy_installed")
                else "未检测到标记"
            ),
            "受保护会话    "
            + str(len(d.get("sessions", {})))
            + "    已冻结    "
            + str(list(d.get("sessions", {}).values()).count("frozen")),
            "暂停的外部进程    " + str(d.get("held", [])),
            "发现的程序路径（不代表已受保护）",
            "\n".join(d.get("detected", [])),
        ]
    )
    return "\n\n".join(parts)


def panel(mode):
    editable = mode == "settings"
    window = Gtk.Window(
        title="ClaudeGuard for Ubuntu  ·  "
        + {"details": "状态", "settings": "设置", "signals": "环境诊断"}[mode]
    )
    window.set_default_size(640, 520)
    window.set_border_width(16)
    box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=12)
    window.add(box)
    label = Gtk.Label(xalign=0)
    label.set_line_wrap(True)
    box.pack_start(label, False, False, 0)
    view = Gtk.TextView(
        editable=editable,
        monospace=True,
        left_margin=14,
        top_margin=12,
        right_margin=14,
        bottom_margin=12,
    )
    view.set_wrap_mode(Gtk.WrapMode.WORD_CHAR)
    buf = view.get_buffer()
    scroll = Gtk.ScrolledWindow()
    scroll.add(view)
    box.pack_start(scroll, True, True, 0)
    if editable:
        label.set_text(
            "编辑 JSON 配置。保存会重新验证网络，修改代理端口后需重启受保护应用。"
        )
        try:
            buf.set_text(json.dumps(load(), ensure_ascii=False, indent=2))
        except ValueError:
            buf.set_text(CONFIG.read_text())

        def save(_):
            try:
                cfg = validate(json.loads(buf.get_text(*buf.get_bounds(), True)))
                write(CONFIG, cfg)
                label.set_text("已保存。后台服务将在下一轮检查时读取配置。")
            except (OSError, ValueError) as exc:
                label.set_text(str(exc))

        btn = Gtk.Button(label="验证并保存")
        btn.connect("clicked", save)
        box.pack_end(btn, False, False, 0)
    elif mode == "details":
        label.set_text("实时状态   ·   每两秒刷新")

        def update():
            buf.set_text(details(read()))
            return True

        update()
        GLib.timeout_add_seconds(2, update)
    else:
        label.set_text("本地环境诊断")
        buf.set_text(fingerprint())
    window.connect("destroy", Gtk.main_quit)
    window.show_all()
    Gtk.main()


def tray():
    lock = (Path(os.environ["XDG_RUNTIME_DIR"]) / "claude-guard-tray.lock").open("a")
    try:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
    except BlockingIOError:
        return
    indicator = Indicator.Indicator.new(
        "claude-guard", "cg-checking", Indicator.IndicatorCategory.APPLICATION_STATUS
    )
    indicator.set_icon_theme_path(str(ROOT / "icons"))
    indicator.set_status(Indicator.IndicatorStatus.ACTIVE)
    menu = Gtk.Menu()
    title = Gtk.MenuItem(label="ClaudeGuard for Ubuntu")
    title.set_sensitive(False)
    menu.append(title)
    for label, args in [
        ("保护面板与网络诊断", ["panel"]),
        ("启动 Claude 桌面版", ["desktop"]),
        ("启动 Codex 桌面版", ["codex-desktop"]),
        ("启动隔离 Chrome", ["browser"]),
        ("在隔离 Chrome 中测评", ["browser", "score"]),
        ("启动独立 Edge", ["edge"]),
        ("启动 Clash 与守护", ["stack-only"]),
        ("立即检测", ["refresh"]),
        ("实时状态", ["details"]),
        ("环境诊断", ["signals"]),
        ("设置", ["settings"]),
        ("", []),
        ("清理文件…", ["clean"]),
        ("清理文件夹…", ["folder"]),
        ("打开清理副本", ["open", "cleaned"]),
        ("打开收件箱", ["open", "inbox"]),
        ("打开隔离区", ["open", "quarantine"]),
        ("查看报告", ["open", "reports"]),
        ("", []),
        ("打开日志", ["open", "log"]),
        ("停止守护并冻结会话", ["stop"]),
        ("退出托盘，保留守护", []),
    ]:
        if not label:
            menu.append(Gtk.SeparatorMenuItem())
            continue
        item = Gtk.MenuItem(label=label)
        item.connect(
            "activate", lambda _, cmd=args: run(*cmd) if cmd else Gtk.main_quit()
        )
        menu.append(item)
    menu.show_all()
    indicator.set_menu(menu)

    def update():
        d = read()
        state = d["state"]
        title.set_label("ClaudeGuard for Ubuntu   ·   " + LABELS[state])
        icon = "io.github.ClaudeGuard.RegionPanel" if state == "healthy" else "cg-" + state
        indicator.set_icon_full(icon, LABELS[state])
        return True

    update()
    GLib.timeout_add_seconds(2, update)
    Gtk.main()


if __name__ == "__main__":
    if sys.argv[1].startswith("choose-"):
        folder = sys.argv[1] == "choose-folder"
        picker = Gtk.FileChooserDialog(
            title="选择要清理的目录" if folder else "选择要清理的文件",
            action=Gtk.FileChooserAction.SELECT_FOLDER
            if folder
            else Gtk.FileChooserAction.OPEN,
        )
        picker.add_buttons(
            "取消", Gtk.ResponseType.CANCEL, "清理副本", Gtk.ResponseType.OK
        )
        picker.set_select_multiple(True)
        print(
            json.dumps(
                picker.get_filenames() if picker.run() == Gtk.ResponseType.OK else []
            )
        )
        picker.destroy()
    elif sys.argv[1] == "tray":
        tray()
    else:
        panel(sys.argv[1])
