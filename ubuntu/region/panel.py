#!/usr/bin/python3
"""GNOME 守护面板。手动开启与重登复检分开验证网络保护。"""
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
import policy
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
    ('系统策略与图标', [
        ('policy-apply','安装系统规则并定期核验'),('policy-audit','核验内核规则'),
        ('policy-repair','修复系统规则'),('policy-remove','撤销系统规则'),
        ('entries-on','接管 Claude 和 Codex 原图标'),('entries-off','恢复原图标')]),
    ('浏览器与文件', [
        ('browser', '隔离浏览器'), ('score', '隔离浏览器检测'),
        ('clean', '清理文件')]),
    ('区域检测 · 临时 Chrome', [
        ('native', '保留 Linux 标识'), ('temporary', '模拟 macOS 标识')]),
]


def tool_command(key):
    if key.startswith(('policy-','entries-')):
        return [str(code_check.GUARD),*key.split('-',1)]
    if key in ('native', 'temporary'):
        return [sys.executable, str(ROOT/'launch.py')] + (['--native'] if key=='native' else [])
    return [str(code_check.GUARD)] + (['browser','score'] if key=='score' else [key])


GROUPS = [
    ('系统与区域', 'preferences-system-time-symbolic', [
        ('zone','系统时区'), ('auto','自动时区'), ('login','登录时复检'),
        ('lang','系统语言'), ('user','用户语言'), ('font','字体过滤')]),
    ('网络与守护', 'network-wired-symbolic', [
        ('boot','ClaudeGuard for Ubuntu 自启'), ('daemon','守护服务'), ('node','节点服务'),
        ('check','网络检查'), ('lock','回环端口锁'), ('tun','网络隧道')]),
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


LINK_REGION = sr.STATE/'include-region'


def prepare(current):
    if not current:
        raise RuntimeError('无法识别当前登录会话。')
    linked = LINK_REGION.is_file()
    if linked and not sr.BACKUP.exists():
        sr.chrome_closed()
        sr.check_clients()
    result = sc.test(code_check.GUARD)
    if linked and not sr.BACKUP.exists():
        subprocess.run([sys.executable, str(ROOT/'system_region.py'), 'on'],
                       check=True, capture_output=True, text=True)
        if not sr.BACKUP.is_file():
            raise RuntimeError('区域切换未完成，请检查备份。')
    sc.mark(current, True, sr.atomic)
    return result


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
    locked = unit('claude-guard-lock.service',user=False)=='active'
    flag('lock',locked and policy.verified(),f'主机 {policy.PORT}','旧版或异常' if locked else '未开启')
    rows['route'] = ('独立节点' if strict else '本地代理','plain')
    if strict and rows['lock'][1]!='good':
        rows['reason'] = '请先退出客户端，在高级设置的更多工具中安装或修复系统规则。'
    if not strict:
        for key in ('node', 'lock'):
            if rows.get(key, ('', ''))[1] != 'good' and not (key=='lock' and locked):
                rows[key] = ('未开启（可选）','muted')
    data = {}
    try:
        data = json.loads((sc.STATE/'status.json').read_text())
        rows['check'] = health(data)
        if data.get('state') == 'blocked' and rows['check'][0] != '状态过期':
            rows['reason'] = sc.explain(str(data.get('reason',''))) or rows.get('reason','')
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
    if LINK_REGION.is_file() and not sr.BACKUP.exists() and rows['phase'] in ('returned','pending'):
        rows['phase'] = 'idle'
    required = ['daemon','check'] + (['lock','node'] if strict else [])
    rows['ready'] = all(rows.get(key, ('',''))[1]=='good' for key in required)
    rows.update(sc.applications(data.get('sessions',{}), rows['ready']))
    return rows


CSS = b"""
.hero { border-radius: 22px; padding: 20px; background: linear-gradient(125deg, #102c3e, #12524d); color: #ffffff; }
.hero .subtitle { color: #c9e4df; font-size: 0.97em; }
.hero .emblem { background: #30595c; color: #ceefeb; border-radius: 50%; padding: 14px; }
.hero .emblem.safe { background: #a5f5cc; color: #12513e; }
.hero .emblem.wait { background: #ffe2ae; color: #824506; }
.hero .emblem.error { background: #ffd6cc; color: #922f18; }
.hero .primary { color: #103b36; background: #bcf3d9; border-radius: 13px; padding: 11px 22px; font-weight: bold; }
.hero .primary:hover { background: #daf9eb; }
.hero .primary:disabled { opacity: 0.55; }
.summary { padding: 13px 6px; }
.client { padding: 15px 16px; }
.client .launch { padding: 7px 18px; border-radius: 12px; }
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


def home_state(rows, passed, failed):
    phase = rows.get('phase','unknown')
    if phase == 'pending':
        return ('wait','等待重新登录','请保存工作并注销 Ubuntu，登录后再打开 ClaudeGuard for Ubuntu。','注销 Ubuntu…','logout')
    returned = phase == 'returned'
    if phase == 'unknown':
        return ('error','无法确认登录状态','请在 Ubuntu 图形桌面中打开面板。','重新读取','refresh')
    if failed or rows.get('reason') or (returned and not passed):
        detail = rows.get('reason') or (failed if isinstance(failed,str) else '')
        if rows.get('ready') and detail and '出口为' in detail:
            detail = '出口检查已恢复，请重新运行隔离自检。'
        return ('error','重登后保护未就绪' if returned else '保护未就绪',
                detail or '网络自检未通过或已过期。请重新检查，详情见高级设置。',
                '重新检查' if returned else '重试开启','verify' if returned else 'prepare')
    if any(rows.get(k, ('',''))[1]=='warn' for k in ('desktop','code','codex-desktop','codex')):
        return ('error','应用保护未确认','请退出下方标记异常的应用，再从这里打开。',
                '重新检查' if passed else '一键开启保护','verify' if passed else 'prepare')
    if passed:
        return ('safe','重登后保护已就绪' if returned else '当前网络保护已就绪',
                '网络隔离自检通过。下方显示各应用的实际状态。','','')
    return ('idle','等待开启保护','开启后请注销并重新登录，再打开 ClaudeGuard for Ubuntu 查看结果。','一键开启保护','prepare')


class Panel(Adw.Application):
    def __init__(self):
        super().__init__(application_id='io.github.ClaudeGuard.RegionPanel')
        self.values = {}
        self.busy = False
        self.loading = False
        self.active = None
        self.verified = None
        self.first = True
        self.failed = False
        self.next_action = None

    def do_activate(self):
        if self.props.active_window:
            self.props.active_window.present()
            return
        GLib.set_application_name('ClaudeGuard for Ubuntu')
        style = Gtk.CssProvider()
        style.load_from_data(CSS)
        Gtk.StyleContext.add_provider_for_display(Gdk.Display.get_default(),style,800)
        self.win = Adw.ApplicationWindow(application=self,title='ClaudeGuard for Ubuntu',default_width=504,default_height=798)
        self.win.set_icon_name(self.get_application_id())
        self.win.connect('close-request',lambda *_: self.busy)
        self.overlay = Adw.ToastOverlay()
        self.win.set_content(self.overlay)
        view = Adw.ToolbarView()
        self.overlay.set_child(view)
        bar = Adw.HeaderBar()
        bar.set_title_widget(Adw.WindowTitle(title='ClaudeGuard for Ubuntu',subtitle='0.3.9 · ubuntu4'))
        view.add_top_bar(bar)
        scroll = Gtk.ScrolledWindow(hscrollbar_policy=Gtk.PolicyType.NEVER)
        view.set_content(scroll)
        home = Gtk.Box(orientation=Gtk.Orientation.VERTICAL,spacing=16,
                       margin_start=22,margin_end=22,margin_top=8,margin_bottom=18)
        scroll.set_child(home)
        hero = Gtk.Box(orientation=Gtk.Orientation.VERTICAL,spacing=12,css_classes=['hero'])
        home.append(hero)
        self.emblem = Gtk.Image(icon_name='security-medium-symbolic',pixel_size=36,halign=Gtk.Align.CENTER)
        self.emblem.add_css_class('emblem')
        hero.append(self.emblem)
        self.mode = Gtk.Label(label='正在读取保护状态',css_classes=['title-1'])
        hero.append(self.mode)
        self.hint = Gtk.Label(wrap=True,justify=Gtk.Justification.CENTER,max_width_chars=32,
                              css_classes=['subtitle'])
        hero.append(self.hint)
        self.fix = Gtk.Button(label='请稍候',css_classes=['primary'],margin_top=5,sensitive=False)
        self.fix.connect('clicked',self.primary)
        hero.append(self.fix)
        summary = Gtk.Box(homogeneous=True,css_classes=['card','summary'])
        self.summary = {}
        for key,title in [('route','连接方式'),('check','出口检查'),('lock','回环端口锁')]:
            item = Gtk.Box(orientation=Gtk.Orientation.VERTICAL,spacing=6,halign=Gtk.Align.CENTER)
            item.append(Gtk.Label(label=title,css_classes=['caption','dim-label']))
            self.summary[key] = Gtk.Label(label='读取中')
            item.append(self.summary[key])
            summary.append(item)
        home.append(summary)
        clients = Gtk.Box(orientation=Gtk.Orientation.VERTICAL,css_classes=['card'])
        home.append(clients)
        self.badges = {}
        self.clients = {}
        for key,title,icon,action in [('desktop','Claude Desktop','computer-symbolic','open'),
                                      ('code','Claude Code','utilities-terminal-symbolic','code'),
                                      ('codex-desktop','Codex Desktop','computer-symbolic','codex-desktop'),
                                      ('codex','Codex CLI','utilities-terminal-symbolic','codex')]:
            if key!='desktop':
                clients.append(Gtk.Separator())
            row = Gtk.Box(spacing=14,css_classes=['client'])
            row.append(Gtk.Image(icon_name=icon,pixel_size=24))
            text = Gtk.Box(orientation=Gtk.Orientation.VERTICAL,spacing=3,hexpand=True)
            text.append(label(title,'heading'))
            self.badges[key] = label('检查中','dim-label')
            text.append(self.badges[key])
            row.append(text)
            button = Gtk.Button(label='打开',sensitive=False,valign=Gtk.Align.CENTER,css_classes=['launch'])
            button.connect('clicked',lambda _,a=action:self.start(a))
            row.append(button)
            clients.append(row)
            self.clients[key] = button
        more = Gtk.Button(css_classes=['flat'])
        link = Gtk.Box(spacing=7,halign=Gtk.Align.CENTER)
        link.append(Gtk.Image(icon_name='preferences-system-symbolic'))
        link.append(label('高级设置'))
        link.append(Gtk.Image(icon_name='go-next-symbolic'))
        more.set_child(link)
        footer = Gtk.Box(spacing=10,homogeneous=True)
        self.diagnose = Gtk.Button(label='网络诊断',css_classes=['flat'])
        self.diagnose.connect('clicked',lambda *_: self.start('diagnose'))
        footer.append(self.diagnose)
        footer.append(more)
        home.append(footer)
        self.advanced = Adw.Window(title='高级设置',transient_for=self.win,modal=True,
                                   hide_on_close=True,default_width=810,default_height=755)
        more.connect('clicked',lambda *_: self.advanced.present())
        self.details = Adw.ToastOverlay()
        self.advanced.set_content(self.details)
        self.advanced.set_destroy_with_parent(True)
        view = Adw.ToolbarView()
        self.details.set_child(view)
        bar = Adw.HeaderBar()
        bar.set_title_widget(Adw.WindowTitle(title='高级设置'))
        view.add_top_bar(bar)
        self.refresh_btn = Gtk.Button(icon_name='view-refresh-symbolic',tooltip_text='立即刷新')
        self.refresh_btn.connect('clicked',lambda *_: self.refresh())
        bar.pack_start(self.refresh_btn)
        scroll = Gtk.ScrolledWindow(hscrollbar_policy=Gtk.PolicyType.NEVER)
        view.set_content(scroll)
        body = Gtk.Box(orientation=Gtk.Orientation.VERTICAL,spacing=16,
                       margin_start=22,margin_end=22,margin_top=10,margin_bottom=20)
        scroll.set_child(body)
        self.include = Gtk.CheckButton(label='一键开启时同时切换全机区域、字体和日常 Chrome 偏好（UTC · 美式英语）',
                                       active=LINK_REGION.is_file())
        self.include.connect('toggled',self.change_link)
        body.append(self.include)
        controls = Gtk.Box(spacing=10)
        self.action = Gtk.Button(label='切换区域',sensitive=False)
        self.action.connect('clicked',self.toggle)
        controls.append(self.action)
        self.verify = Gtk.Button(label='网络隔离自检')
        self.verify.connect('clicked',lambda *_: self.start('verify'))
        controls.append(self.verify)
        self.probe = Gtk.Button(label='检查 Claude Code')
        self.probe.connect('clicked',lambda *_: self.start('auth'))
        controls.append(self.probe)
        actions = Gio.SimpleActionGroup()
        self.advanced.insert_action_group('tool', actions)
        menu = Gio.Menu()
        for title, tools in TOOLS:
            section = Gio.Menu()
            for key, text in tools:
                action = Gio.SimpleAction.new(key,None)
                action.connect('activate',lambda a,_: self.launch_tool(a.get_name()))
                actions.add_action(action)
                section.append(text,'tool.'+key)
            menu.append_section(title,section)
        self.tools = Gtk.MenuButton(label='更多工具',menu_model=menu)
        self.tools.set_halign(Gtk.Align.END)
        self.tools.set_hexpand(True)
        controls.append(self.tools)
        for client in self.clients.values():
            client.set_sensitive(False)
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

    def primary(self,*_):
        if self.next_action == 'refresh':
            self.refresh()
        elif self.next_action:
            self.start(self.next_action)

    def toast(self, text):
        overlay = self.details if self.advanced.get_visible() else self.overlay
        overlay.add_toast(Adw.Toast(title=GLib.markup_escape_text(text)))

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
        for key,w in self.summary.items():
            text,style = rows.get(key,('未知','warn'))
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
        state,title,hint,button_text,self.next_action = home_state(rows,passed,self.failed)
        icon = {'idle':'security-medium-symbolic','safe':'security-high-symbolic',
                'wait':'system-log-out-symbolic','error':'dialog-warning-symbolic'}[state]
        self.emblem.set_from_icon_name(icon)
        self.emblem.set_css_classes(['emblem',state])
        if LINK_REGION.is_file():
            if not self.active and self.next_action=='prepare' and not self.failed and state=='idle':
                hint = '先退出 Chrome 和 Claude。开启后会切换到 UTC 和美式英语，调整字体及 Chrome 偏好。'
            elif self.active and state=='safe':
                ok = all(rows.get(k, ('',))[0]==v for k,v in (
                    ('lang','en_US'),('user','en_US'),('zone','UTC'),('font','已配置')))
                if sr.chrome_path().exists():
                    ok = ok and rows.get('pref',('',))[0]=='en-US' and rows.get('rtc',('',))[0]=='已限制'
                hint = ('网络自检通过 · 区域偏好已切换。' if ok else '网络自检通过，但区域或 Chrome 偏好未完全生效。')
        self.mode.set_label(title)
        self.hint.set_label(hint)
        self.fix.set_visible(bool(button_text))
        self.fix.set_label(button_text)
        self.fix.set_sensitive(True)
        for key,button in self.clients.items():
            text,style = rows.get(key,('状态未知','warn'))
            self.badges[key].set_label(text)
            self.badges[key].set_css_classes(['caption',style,'badge'])
            self.badges[key].set_halign(Gtk.Align.START)
            button.set_sensitive(state=='safe' and text=='未运行')
        self.note.set_label(time.strftime('%H:%M:%S')+' 更新    ·    每 8 秒刷新    ·    '+
                            f'{warnings} 项需检查    ·    网络自检结果保留 15 分钟，不代表账号已登录。')

    def launch_tool(self,key):
        if key.startswith(('policy-','entries-')):
            if key in ('policy-apply','policy-repair','policy-remove'):
                msg = ('撤销将停用本用户的防火墙维护。最后一个用户撤销时整机锁将关闭。'
                       if key=='policy-remove' else
                       '将启用全机 Claude 和 Codex 端口锁并定期修复，可能中断已运行的应用。请保存工作并退出所有相关客户端。')
                dlg = Adw.AlertDialog(heading='更改系统网络规则',body=msg)
                dlg.add_response('cancel','取消')
                dlg.add_response('ok','继续')
                dlg.set_default_response('cancel')
                dlg.connect('response',lambda _,v: self.start(key) if v=='ok' else None)
                dlg.present(self.advanced)
            else:
                self.start(key)
            return
        try:
            subprocess.run(['systemd-run','--user','--quiet','--collect',
                            '--property=Type=exec','--property=PartOf=graphical-session.target',
                            *tool_command(key)],check=True,timeout=5)
        except (OSError,subprocess.SubprocessError):
            self.toast('启动失败，请检查用户服务。')

    def change_link(self,button):
        try:
            if button.get_active():
                sr.atomic(LINK_REGION, '1')
            else:
                LINK_REGION.unlink(missing_ok=True)
        except OSError:
            self.toast('无法保存设置，请检查目录权限。')
            button.set_sensitive(False)
        self.refresh()

    def toggle(self,*_):
        self.start('restore' if self.active else 'on')

    def start(self,action):
        if self.busy:
            return
        self.busy = True
        for w in (self.diagnose,self.action,self.fix,self.refresh_btn,self.probe,self.verify,self.tools,self.include,*self.clients.values()):
            w.set_sensitive(False)
        if action=='diagnose':
            self.diagnose.set_label('正在诊断…')
        if action in ('prepare','verify'):
            self.failed = False
            self.fix.set_visible(False)
            self.emblem.set_css_classes(['emblem'])
            self.emblem.set_from_icon_name('content-loading-symbolic')
            self.verified = None
            self.mode.set_label('正在开启保护…' if action=='prepare' else '正在验证保护…')
            self.hint.set_label('正在检查 Desktop 和 Code 的网络连接，请稍候。')
        self.note.set_label('正在处理，请等待系统提示…')
        def worker():
            msg = None
            try:
                if action.startswith(('policy-','entries-')):
                    result = subprocess.run(tool_command(action),text=True,capture_output=True,timeout=150)
                    msg = (result.stdout.strip() or '操作完成') if not result.returncode else (
                        '操作未完成，请检查授权或运行终端命令查看详情。')
                elif action=='diagnose':
                    result = subprocess.run([str(code_check.GUARD),'diagnose'], capture_output=True,
                                            text=True, timeout=22)
                    msg = {'report':result.stdout.strip() or '诊断不可用，请确认已安装新版。'}
                elif action=='open':
                    desktop_entry.launch()
                    msg = '已请求打开 Claude 桌面版。'
                elif action in ('auth','send'):
                    msg = code_check.check(collect(), send=action=='send')
                elif action in ('prepare','verify'):
                    current = sc.login_id(query)
                    if action=='verify' and sc.phase(current)=='returned':
                        sc.mark(current, False, sr.atomic)
                    self.verified = prepare(current) if action=='prepare' else sc.test(code_check.GUARD)
                elif action=='logout':
                    subprocess.run(['gnome-session-quit','--logout'],check=True)
                elif action in ('code','codex'):
                    subprocess.Popen(['x-terminal-emulator','-e',str(code_check.GUARD),action],cwd=sr.HOME)
                elif action=='codex-desktop':
                    subprocess.run(['systemd-run','--user','--collect',str(code_check.GUARD),action],check=True)
                else:
                    subprocess.run([sys.executable,str(ROOT/'system_region.py'),action,'--gui'],check=True)
                    if action=='restore' and not sr.BACKUP.exists():
                        sc.MARK.unlink(missing_ok=True)
                        self.verified = None
                        self.failed = False
            except Exception as e:
                if action in ("prepare","verify"):
                    self.failed = str(e) if isinstance(e,sc.ProbeFailure) else True
                if action=='prepare':
                    msg = (e.stdout or '').strip() if isinstance(e,subprocess.CalledProcessError) else str(e)
                    self.failed = msg or '开启失败，请检查高级设置。'
                else:
                    msg = '操作未完成，请检查提示。' if isinstance(e,subprocess.CalledProcessError) else str(e)
            GLib.idle_add(self.done,msg)
        threading.Thread(target=worker,daemon=True).start()

    def done(self,msg):
        self.busy = False
        for w in (self.diagnose,self.action,self.refresh_btn,self.probe,self.verify,self.tools,self.include):
            w.set_sensitive(True)
        for client in self.clients.values():
            client.set_sensitive(False)
        self.diagnose.set_label('网络诊断')
        if isinstance(msg,dict):
            dlg = Adw.AlertDialog(heading='网络诊断',body=msg['report']+'\n\n按配置顺序检查最多三个站点。诊断不会改变保护状态。',body_use_markup=False)
            dlg.add_response('close','关闭')
            dlg.present(self.win)
        elif isinstance(msg,tuple):
            ready, text = msg
            if ready:
                text += '\n\n发送一道加法题到已配置的模型，可能消耗额度。请确认所在地区和账号有使用权限。'
            dlg = Adw.AlertDialog(heading='Claude Code 检查结果',body=text)
            dlg.add_response('close','关闭')
            if ready:
                dlg.add_response('send','发送一条测试消息')
                dlg.connect('response',lambda _,v: self.start('send') if v=='send' else None)
            dlg.present(self.advanced if self.advanced.get_visible() else self.win)
        elif msg:
            self.toast(msg)
        self.refresh()


if __name__=='__main__':
    raise SystemExit(Panel().run(sys.argv))
