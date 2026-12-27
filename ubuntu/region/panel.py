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

ROOT = Path(__file__).resolve().parent
GUARD = 'claude-guard.service'
LOGIN = 'region-login.service'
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
            flag(key, value=='enabled','已启用','未启用')
    flag('lock',unit('claude-guard-lock.service',user=False)=='active' and
         Path('/run/claude-guard-lock.active').exists(),'已开启','未开启')
    if not strict:
        for key in ('node', 'lock'):
            if rows.get(key, ('', ''))[1] != 'good':
                rows[key] = ('未开启（可选）','muted')
    try:
        rows['check'] = health(json.loads((sr.HOME/'.local/state/claude-guard/status.json').read_text()))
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
    for k, name in [('browser','chrome'),('desktop','claude-desktop'),('code','claude'),('hermes','hermes')]:
        flag(k,name in procs,'运行中','未运行',False)
    return rows


def repair():
    sr.run('systemctl','--user','enable','--now',GUARD,LOGIN)
    sr.run('systemctl','--user','restart',LOGIN)
    if network_options()[0]:
        sr.run('systemctl','--user','start','claude-guard-node.service')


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

    def do_activate(self):
        if self.props.active_window:
            self.props.active_window.present()
            return
        style = Gtk.CssProvider()
        style.load_from_data(CSS)
        Gtk.StyleContext.add_provider_for_display(Gdk.Display.get_default(),style,800)
        self.win = Adw.ApplicationWindow(application=self,title='系统区域切换',default_width=810,default_height=810)
        self.win.connect('close-request',lambda *_: self.busy)
        self.overlay = Adw.ToastOverlay()
        self.win.set_content(self.overlay)
        view = Adw.ToolbarView()
        self.overlay.set_child(view)
        bar = Adw.HeaderBar()
        bar.set_title_widget(Adw.WindowTitle(title='系统区域切换',subtitle='本机状态'))
        self.refresh_btn = Gtk.Button(icon_name='view-refresh-symbolic',tooltip_text='立即刷新')
        self.refresh_btn.connect('clicked',lambda *_: self.refresh())
        bar.pack_start(self.refresh_btn)
        self.probe = Gtk.Button(label='检查 Claude Code')
        self.probe.connect('clicked',lambda *_: self.start('auth'))
        bar.pack_start(self.probe)
        self.fix = Gtk.Button(label='修复自启与自动时区')
        self.fix.connect('clicked',self.confirm_repair)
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
        self.open_app = Gtk.Button(label='打开 Claude 桌面版',css_classes=['suggested-action'])
        self.open_app.connect('clicked',lambda *_: self.start('open'))
        controls.append(self.open_app)
        self.once = Gtk.CheckButton(label='下次登录 Ubuntu 时自动打开 Claude（仅一次）',
                                    active=desktop_entry.ONCE.exists())
        self.once.connect('toggled',self.schedule)
        controls.append(self.once)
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
        self.action.set_label('恢复原区域' if self.active else '切换到 UTC')
        warnings = 0
        for key,w in self.values.items():
            text,style = rows.get(key,('未知','warn'))
            warnings += int(style=='warn')
            w.set_label(text)
            w.set_css_classes(['badge',style])
        zone = rows.get('zone',('未知',))[0]
        self.mode.set_label(f'{zone}   ·   '+('有原始备份' if self.active else '未保存备份'))
        hint = '切换前将保存当前区域和应用偏好。'
        if self.active:
            hint = '恢复区域后，守护仍会自启，自动时区保持关闭。' if sr.login_policy() and rows.get('boot',('',''))[1]=='good' else '可恢复备份中的时区、语言和应用偏好。'
        self.hint.set_label(hint)
        self.note.set_label(time.strftime('%H:%M:%S')+' 更新    ·    每 8 秒刷新    ·    '+
                            (f'{warnings} 项需检查' if warnings else '守护与启动检查正常')+
                            '    ·    应用状态仅指进程。请单独检查 Claude Code。')

    def schedule(self,button):
        try:
            desktop_entry.schedule(button.get_active())
        except OSError:
            button.set_sensitive(False)
            self.overlay.add_toast(Adw.Toast(title='未能更改登录启动项，请检查目录权限。'))

    def confirm_repair(self,*_):
        dlg = Adw.AlertDialog(heading='修复启动设置？',body='启用并启动 ClaudeGuard，关闭自动时区，并在每次登录时复检。保留当前时区和区域备份。')
        dlg.add_response('cancel','取消')
        dlg.add_response('ok','修复')
        dlg.set_response_appearance('ok',Adw.ResponseAppearance.SUGGESTED)
        dlg.connect('response',lambda _,value: self.start('repair') if value=='ok' else None)
        dlg.present(self.win)

    def toggle(self,*_):
        self.start('restore' if self.active else 'on')

    def start(self,action):
        if self.busy:
            return
        self.busy = True
        for w in (self.action,self.fix,self.refresh_btn,self.probe,self.open_app):
            w.set_sensitive(False)
        self.note.set_label('正在处理，请等待系统提示…')
        def worker():
            msg = None
            try:
                if action=='open':
                    desktop_entry.launch()
                    msg = '已请求打开 Claude 桌面版。'
                elif action in ('auth','send'):
                    msg = code_check.check(collect(), send=action=='send')
                elif action=='repair':
                    repair()
                    msg = '已应用启动设置，网络检查可能需要几秒。'
                else:
                    subprocess.run([sys.executable,str(ROOT/'system_region.py'),action,'--gui'],check=True)
            except Exception as e:
                msg = '操作未完成，请检查提示。' if isinstance(e,subprocess.CalledProcessError) else str(e)
            GLib.idle_add(self.done,msg)
        threading.Thread(target=worker,daemon=True).start()

    def done(self,msg):
        self.busy = False
        for w in (self.action,self.fix,self.refresh_btn,self.probe,self.open_app):
            w.set_sensitive(True)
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
