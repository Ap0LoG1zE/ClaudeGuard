import unittest
from unittest.mock import patch
import panel


class PanelTest(unittest.TestCase):
    @patch('panel.time.time', return_value=100)
    def test_health(self, _):
        data = dict(updated=99, ttl=5, healthy=True, state='healthy')
        self.assertEqual(panel.health(data), ('已通过', 'good'))
        self.assertEqual(panel.health(dict(data, updated=95))[1], 'warn')
        self.assertEqual(panel.health(dict(data, state='blocked'))[1], 'warn')
        self.assertEqual(panel.health(dict(data, healthy=False))[1], 'warn')

    def test_mode(self):
        actions = []
        class Fake:
            active = True
            def start(self, action):
                actions.append(action)
        fake = Fake()
        panel.Panel.toggle(fake)
        fake.active = False
        panel.Panel.toggle(fake)
        self.assertEqual(actions, ['restore', 'on'])

    def test_tool_menu(self):
        keys = [key for _, tools in panel.TOOLS for key, _ in tools]
        self.assertEqual(len(keys),len(set(keys)))
        for mode in ('browser','check','clean','stack-only','tray','settings'):
            self.assertIn(mode,keys)
            self.assertEqual(panel.tool_command(mode),[str(panel.code_check.GUARD),mode])
        self.assertEqual(panel.tool_command('score')[1:],['browser','score'])
        self.assertEqual(panel.tool_command('native'),panel.tool_command('temporary')+['--native'])

    def test_home(self):
        for phase, passed, failed, state, action in [
            ('idle',False,False,'idle','prepare'),
            ('pending',True,False,'wait','logout'),
            ('returned',False,True,'error','verify'),
            ('returned',False,False,'error','verify'),
            ('returned',True,False,'safe',''),
            ('unknown',True,False,'error','refresh'),
            ('idle',False,True,'error','prepare')
        ]:
            with self.subTest(phase=phase, passed=passed, failed=failed):
                view = panel.home_state({'phase':phase}, passed, failed)
                self.assertEqual((view[0],view[-1]), (state,action))

    def test_running_unverified(self):
        for client in ('desktop','code'):
            rows = {'phase':'returned',client:('保护未确认','warn')}
            self.assertEqual(panel.home_state(rows,True,False)[0],'error')

    def test_route_block(self):
        detail='系统 TUN 出口为 JP。允许的出口为 US。'
        view=panel.home_state({'phase':'idle','reason':detail},False,False)
        self.assertEqual(view[2],detail)
        view=panel.home_state({'phase':'idle','ready':True},False,detail)
        self.assertIn('已恢复',view[2])

    @patch('panel.sc.mark')
    @patch('panel.sc.test')
    @patch('panel.subprocess.run')
    def test_linked_switch(self, run, test, mark):
        from tempfile import TemporaryDirectory
        with TemporaryDirectory() as d:
            flag = panel.Path(d)/'linked'
            backup = panel.Path(d)/'original.json'
            with patch.object(panel,'LINK_REGION',flag), patch.multiple(panel.sr,
                    BACKUP=backup, chrome_closed=lambda:None, check_clients=lambda:None):
                panel.prepare('a')
                run.assert_not_called()
                flag.touch()
                mark.reset_mock()
                test.side_effect = RuntimeError('network')
                with self.assertRaises(RuntimeError):
                    panel.prepare('a')
                mark.assert_not_called()
                run.assert_not_called()
                test.side_effect = None
                run.side_effect = lambda *a,**kw: backup.touch()
                panel.prepare('a')
                mark.assert_called_once()
                self.assertEqual(run.call_args.args[0][-1], 'on')
                panel.prepare('b')
                run.assert_called_once()
