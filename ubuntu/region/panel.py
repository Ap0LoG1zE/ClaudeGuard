#!/usr/bin/python3
"""本机 GNOME 区域与守护面板。状态采集只读，不启动被检查的程序。"""
import json
import os
import subprocess
import sys
import threading
import time
from pathlib import Path
import gi
import yaml
gi.require_version('Gtk', '4.0')
gi.require_version('Adw', '1')
from gi.repository import Adw, Gio, GLib, Gtk, Gdk
import system_region as sr
import code_check
import desktop_entry
import session_check as sc

ROOT = Path(__file__).resolve().parent
GUARD = 'claude-guard.service'
LOGIN = 'region-login.service'
TOOLS = [
    ('网络与守护', [
        ('stack-only', '启动 Clash 与守护'), ('tray', '守护面板'),
        ('check', '检查出口'), ('settings', '守护设置')]),
    ('浏览器与文件', [
        ('browser', '隔离浏览器'), ('score', '隔离浏览器检测'),
        ('clean', '清理文件')]),
    ('区域检测 · 临时 Chrome', [
        ('native', '保留 Linux 标识'), ('temporary', '模拟 macOS 标识')]),
]


def tool_command(key):
    if key in ('native', 'temporary'):
        return [sys.executable, str(ROOT/'launch.py')] + (['--native'] if key=='native' else [])
    return [str(code_check.GUARD)] + (['browser','score'] if key=='score' else [key])


GROUPS = [
    ('系统与区域', 'preferences-system-time-symbolic', [
        ('zone','系统时区'), ('auto','自动时区'), ('login','登录时复检'),
        ('lang','系统语言'), ('user','用户语言'), ('font','字体过滤')]),
    ('网络与守护', 'network-wired-symbolic', [
        ('boot','ClaudeGuard 自启'), ('daemon','守护服务'), ('node','节点服务'),
        ('check','网络检查'), ('lock','直连锁'), ('tun','网络隧道')]),
    ('日常 Chrome', 'web-browser-symbolic', [
        ('browser','浏览器进程'), ('pref','首选语言'), ('account','账号语言偏好'), ('rtc','WebRTC 非代理 UDP')]),
    ('本机应用', 'applications-system-symbolic', [
        ('desktop','Claude Desktop'), ('code','Claude Code'), ('hermes','Hermes'), ('model','Hermes 默认模型')])
]


def query(*args):
    try:
        p = subprocess.run(args, capture_output=True, text=True, timeout=4)
        return p.stdout.strip()
    except (OSError, subprocess.TimeoutExpired):
        return ''


health = desktop_entry.health


def network_options():
    try:
        cfg = json.loads((sr.HOME/'.config/claude-guard/config.json').read_text())
        return bool(cfg.get('strict_node')), str(cfg.get('tun', 'Mihomo'))
    except FileNotFoundError:
        return False, 'Mihomo'
    except (AttributeError, ValueError, OSError):
        return True, 'Mihomo'


def collect():
    strict, tun = network_options()
    rows = {}
    def flag(key, yes, on, off, important=True):
        rows[key] = (on, 'good') if yes else (off, 'warn' if important else 'muted')
    def unit(name, action='is-active', user=True):
        return query('systemctl', *(['--user'] if user else []), action, name)
    def service(key, name, user=True):
        value = unit(name, user=user)
        if value:
            flag(key, value=='active','运行中','未运行')
    for key, name in [('daemon', GUARD), ('node','claude-guard-node.service')]:
        service(key, name)
    for key, name in [('boot',GUARD),('login',LOGIN)]:
        value = unit(name,'is-enabled')
        if value:
            rows[key] = ('已启用','plain') if value=='enabled' else ('手动','muted')
    flag('lock',unit('claude-guard-lock.service',user=False)=='active' and
         Path('/run/claude-guard-lock.active').exists(),'已开启','未开启')
    if not strict:
        for key in ('node', 'lock'):
            if rows.get(key, ('', ''))[1] != 'good':
                rows[key] = ('未开启（可选）','muted')
    data = {}
    try:
        data = json.loads((sc.STATE/'status.json').read_text())
        rows['check'] = health(data)
        if data.get('config_version') != sc.CONFIG.stat().st_mtime_ns or data.get('strict_node') != strict:
            rows['check'] = ('配置待复检','warn')
    except (OSError, ValueError, TypeError, KeyError):
        rows['check'] = ('暂无结果','warn')
    try:
        flags = int((Path('/sys/class/net')/Path(tun).name/'flags').read_text(), 0)
    except (OSError, ValueError):
        flags = 0
    flag('tun',flags & 1,'已开启','未开启')
    auto = query('gsettings','get',*sr.AUTO)
    if auto in ('true','false'):
        flag('auto',auto=='false','已关闭','已开启')
    zone = query('timedatectl','show','-p','Timezone','--value')
    if zone:
        rows['zone'] = (zone,'plain')
    for key, svc, prop in [('lang','locale1','Locale'), ('user','user','Languages')]:
        try:
            values = sr.prop(svc,prop)
            val = next((s[5:] for s in values if s.startswith('LANG=')), '') if key=='lang' else values[0]
            if val:
                rows[key] = (val.split('.')[0], 'plain')
        except (RuntimeError,OSError,ValueError,IndexError):
            pass
    flag('font',sr.FONT.is_file(),'已配置','未配置',False)
    try:
        config = yaml.safe_load((sr.HOME/'.hermes/config.yaml').read_text())
        model = config['model']['default']
        if isinstance(model,str) and len(model)<=80 and '://' not in model:
            rows['model'] = ('DeepSeek Flash' if model=='deepseek-flash' else model[:25],'plain')
    except (KeyError,TypeError,OSError,yaml.YAMLError):
        pass
    try:
        prefs = sr.chrome_state()
        if prefs is not None:
            intl = prefs.get('account_values.intl') or prefs.get('intl',{})
            langs = intl.get('selected_languages') or intl.get('accept_languages')
            rows['pref'] = (langs.split(',')[0] if langs else '默认','plain')
            synced = prefs.get('account_values.intl',{})
            account = synced.get('selected_languages') or synced.get('accept_languages')
            rows['account'] = (account.split(',')[0] if account else '跟随本机','plain')
            flag('rtc',prefs.get('webrtc',{}).get('ip_handling_policy')=='disable_non_proxied_udp',
                 '已限制','未设置',False)
    except (OSError,ValueError,AttributeError):
        pass
    procs = set(query('ps','-u',str(os.getuid()),'-o','comm=').lower().splitlines())
    for k, name in [('browser','chrome'),('hermes','hermes')]:
        flag(k,name in procs,'运行中','未运行',False)
    rows['phase'] = sc.phase(sc.login_id(query))
    required = ['daemon','check'] + (['lock','node'] if strict else [])
    rows['ready'] = all(rows.get(key, ('',''))[1]=='good' for key in required)
    rows.update(sc.applications(data.get('sessions',{}), rows['ready']))
    return rows


CSS = b"""
.summary { background: #123b41; color: #ffffff; border-radius: 18px; padding: 20px 22px; }
.summary .hint { color: #c1e4df; }
.summary .accent { background: #bcf3d9; color: #103b36; border-radius: 11px; padding: 9px 16px; font-weight: bold; }
.summary .accent:hover { background: #daf9eb; }
.metric { padding: 8px 15px; }
.group { font-weight: bold; font-size: 1.06em; }
.good { color: #107452; background: #dff5ea; }
.warn { color: #934614; background: #ffead6; }
.muted { color: #596270; background: #e9edf2; }
.badge { border-radius: 8px; padding: 3px 9px; font-size: 0.93em; font-weight: 600; }
.plain { font-weight: bold; }
"""
def label(text, cls=None):
    w = Gtk.Label(label=text,xalign=0)
    if cls:
        w.add_css_class(cls)
    return w


class Panel(Adw.Application):
    def __init__(self):
        super().__init__(application_id='io.github.ClaudeGuard.RegionPanel')
        self.values = {}
        self.busy = False
        self.loading = False
        self.active = None
        self.verified = None
        self.first = True

    def do_activate(self):
        if self.props.active_window:
            self.props.active_window.present()
            return
        style = Gtk.CssProvider()
        style.load_from_data(CSS)
        Gtk.StyleContext.add_provider_for_display(Gdk.Display.get_default(),style,800)
        self.win = Adw.ApplicationWindow(application=self,title='ClaudeGuard · 保护与隔离',default_width=810,default_height=810)
        self.win.set_icon_name(self.get_application_id())
        self.win.connect('close-request',lambda *_: self.busy)
        self.overlay = Adw.ToastOverlay()
        self.win.set_content(self.overlay)
        view = Adw.ToolbarView()
        self.overlay.set_child(view)
        bar = Adw.HeaderBar()
        bar.set_title_widget(Adw.WindowTitle(title='ClaudeGuard · 保护与隔离',subtitle='手动模式'))
        self.refresh_btn = Gtk.Button(icon_name='view-refresh-symbolic',tooltip_text='立即刷新')
        self.refresh_btn.connect('clicked',lambda *_: self.refresh())
        bar.pack_start(self.refresh_btn)
        self.probe = Gtk.Button(label='检查 Claude Code')
        self.probe.connect('clicked',lambda *_: self.start('auth'))
        bar.pack_start(self.probe)
        self.fix = Gtk.Button(label='准备重登',css_classes=['suggested-action'])
        self.fix.connect('clicked',lambda *_: self.start('prepare'))
        bar.pack_end(self.fix)
        view.add_top_bar(bar)
        scroll = Gtk.ScrolledWindow(hscrollbar_policy=Gtk.PolicyType.NEVER)
        view.set_content(scroll)
        clamp = Adw.Clamp(maximum_size=990,tightening_threshold=920)
        scroll.set_child(clamp)
        body = Gtk.Box(orientation=Gtk.Orientation.VERTICAL,spacing=16,
                       margin_start=22,margin_end=22,margin_top=10,margin_bottom=20)
        clamp.set_child(body)
        summary = Gtk.Box(spacing=16,css_classes=['summary'])
        body.append(summary)
        title = Gtk.Box(orientation=Gtk.Orientation.VERTICAL,spacing=5,hexpand=True)
        self.mode = label('正在读取本机设置','title-2')
        self.hint = label('','hint')
        self.hint.set_wrap(True)
        title.append(self.mode)
        title.append(self.hint)
        summary.append(title)
        self.action = Gtk.Button(label='请稍候',valign=Gtk.Align.CENTER,css_classes=['accent'],sensitive=False)
        self.action.connect('clicked',self.toggle)
        summary.append(self.action)
        controls = Gtk.Box(spacing=12)
        self.open_app = Gtk.Button(label='打开 Claude 桌面版')
        self.open_app.connect('clicked',lambda *_: self.start('open'))
        controls.append(self.open_app)
        self.code = Gtk.Button(label='打开 Claude Code')
        self.code.connect('clicked',lambda *_: self.start('code'))
        controls.append(self.code)
        self.verify = Gtk.Button(label='启动守护并自检')
        self.verify.connect('clicked',lambda *_: self.start('verify'))
        controls.append(self.verify)
        menu = Gio.Menu()
        for title, tools in TOOLS:
            section = Gio.Menu()
            for key, text in tools:
                action = Gio.SimpleAction.new(key,None)
                action.connect('activate',lambda a,_: self.launch_tool(a.get_name()))
                self.win.add_action(action)
                section.append(text,'win.'+key)
            menu.append_section(title,section)
        self.tools = Gtk.MenuButton(label='更多工具',menu_model=menu)
        self.tools.set_halign(Gtk.Align.END)
        self.tools.set_hexpand(True)
        controls.append(self.tools)
        self.open_app.set_sensitive(False)
        self.code.set_sensitive(False)
        body.append(controls)
        grid = Gtk.Grid(column_spacing=16,row_spacing=16,column_homogeneous=True)
        body.append(grid)
        for i,(heading,icon,fields) in enumerate(GROUPS):
            group = Gtk.Box(orientation=Gtk.Orientation.VERTICAL,spacing=9)
            header = Gtk.Box(spacing=8,margin_start=3)
            header.append(Gtk.Image(icon_name=icon))
            header.append(label(heading,'group'))
            group.append(header)
            card = Gtk.Box(orientation=Gtk.Orientation.VERTICAL,css_classes=['card'])
            group.append(card)
            for j,(key,text) in enumerate(fields):
                if j:
                    card.append(Gtk.Separator())
                row = Gtk.Box(css_classes=['metric'],spacing=8)
                row.set_size_request(-1,42)
                name = label(text)
                name.set_hexpand(True)
                row.append(name)
                self.values[key] = label('…')
                row.append(self.values[key])
                card.append(row)
            grid.attach(group,i%2,i//2,1,1)
        self.note = label('正在检查…','dim-label')
        self.note.set_wrap(True)
        body.append(self.note)
        self.win.present()
        self.refresh()
        GLib.timeout_add_seconds(8,self.refresh)

    def refresh(self):
        if not self.busy and not self.loading:
            self.loading = True
            def worker():
                try:
                    rows = collect()
                except Exception:
                    rows = {}
                GLib.idle_add(self.render,rows)
            threading.Thread(target=worker,daemon=True).start()
        return True

    def render(self,rows):
        self.loading = False
        if self.busy:
            return
        self.active = sr.BACKUP.exists()
        self.action.set_sensitive(True)
        self.action.set_label('恢复原区域' if self.active else '切换区域（可选）')
        warnings = 0
        for key,w in self.values.items():
            text,style = rows.get(key,('未知','warn'))
            warnings += int(style=='warn')
            w.set_label(text)
            w.set_css_classes(['badge',style])
        phase = rows.get('phase','unknown')
        returned = phase == 'returned'
        first, self.first = self.first, False
        if first and returned:
            self.start('verify')
            return
        if not rows.get('ready'):
            self.verified = None
        if self.verified:
            try:
                version, checked = self.verified
                if version != sc.CONFIG.stat().st_mtime_ns or time.monotonic()-checked > 900:
                    self.verified = None
            except OSError:
                self.verified = None
        passed = bool(self.verified and rows.get('ready'))
        prefix = {'pending':'等待注销重登', 'returned':'已确认重登',
                  'idle':'当前会话','unknown':'登录会话未知'}[phase]
        if phase=='pending':
            title, hint = prefix, '保存工作并注销 Ubuntu。重新登录后手动打开此面板，系统将检查两种启动方式。'
        elif any(rows.get(k, ('',''))[1]=='warn' for k in ('desktop','code')):
            title, hint = prefix+' · 应用保护未确认', '检查下方应用状态。请退出未受控的应用并通过本面板重新打开。'
        elif passed:
            title = prefix+' · 网络隔离自检通过'
            hint = '已测试 Desktop 与 Code 的直连阻断和代理连通性。实际进程状态见下方「本机应用」。'
        else:
            title = prefix+' · '+('待自检' if rows.get('ready') else '保护未就绪')
            hint = '点击「准备重登」记录当前会话，或直接启动守护并自检。自检不发送模型消息。'
        self.mode.set_label(title)
        self.hint.set_label(hint)
        self.fix.set_sensitive(phase!='pending')
        for button, key in [(self.open_app,'desktop'), (self.code,'code')]:
            button.set_sensitive(passed and phase!='pending' and rows.get(key, ('',))[0]=='未运行')
        self.note.set_label(time.strftime('%H:%M:%S')+' 更新    ·    每 8 秒刷新    ·    '+
                            f'{warnings} 项需检查    ·    网络自检结果保留 15 分钟，不代表账号已登录。')

    def launch_tool(self,key):
        try:
            subprocess.run(['systemd-run','--user','--quiet','--collect',
                            '--property=Type=exec','--property=PartOf=graphical-session.target',
                            *tool_command(key)],check=True,timeout=5)
        except (OSError,subprocess.SubprocessError):
            self.overlay.add_toast(Adw.Toast(title='启动失败，请检查用户服务。'))

    def toggle(self,*_):
        self.start('restore' if self.active else 'on')

    def start(self,action):
        if self.busy:
            return
        self.busy = True
        for w in (self.action,self.fix,self.refresh_btn,self.probe,self.verify,self.tools,self.code,self.open_app):
            w.set_sensitive(False)
        if action=='verify':
            self.verified = None
            self.mode.set_label('正在验证网络隔离…')
            self.hint.set_label('检查守护状态、IPv4 / IPv6 直连阻断和代理 HTTPS。')
        self.note.set_label('正在处理，请等待系统提示…')
        def worker():
            msg = None
            try:
                if action=='open':
                    desktop_entry.launch()
                    msg = '已请求打开 Claude 桌面版。'
                elif action in ('auth','send'):
                    msg = code_check.check(collect(), send=action=='send')
                elif action=='prepare':
                    sc.mark(sc.login_id(query), True, sr.atomic)
                    msg = '已记录本次登录。请保存工作后自行注销。'
                elif action=='verify':
                    current = sc.login_id(query)
                    if sc.phase(current)=='returned':
                        sc.mark(current, False, sr.atomic)
                    self.verified = sc.test(code_check.GUARD)
                    msg = '两种启动方式的网络自检均已通过。'
                elif action=='code':
                    subprocess.Popen(['x-terminal-emulator','-e',str(code_check.GUARD),'code'],cwd=sr.HOME)
                else:
                    subprocess.run([sys.executable,str(ROOT/'system_region.py'),action,'--gui'],check=True)
            except Exception as e:
                msg = '操作未完成，请检查提示。' if isinstance(e,subprocess.CalledProcessError) else str(e)
            GLib.idle_add(self.done,msg)
        threading.Thread(target=worker,daemon=True).start()

    def done(self,msg):
        self.busy = False
        for w in (self.action,self.fix,self.refresh_btn,self.probe,self.verify,self.tools,self.code,self.open_app):
            w.set_sensitive(True)
        self.open_app.set_sensitive(False)
        self.code.set_sensitive(False)
        if isinstance(msg,tuple):
            ready, text = msg
            if ready:
                text += '\n\n发送一道加法题到已配置的模型，可能消耗额度。请确认所在地区和账号有使用权限。'
            dlg = Adw.AlertDialog(heading='Claude Code 检查结果',body=text)
            dlg.add_response('close','关闭')
            if ready:
                dlg.add_response('send','发送一条测试消息')
                dlg.connect('response',lambda _,v: self.start('send') if v=='send' else None)
            dlg.present(self.win)
        elif msg:
            self.overlay.add_toast(Adw.Toast(title=GLib.markup_escape_text(msg)))
        self.refresh()


if __name__=='__main__':
    raise SystemExit(Panel().run(sys.argv))
