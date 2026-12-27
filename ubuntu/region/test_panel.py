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

    @patch('panel.network_options', return_value=(True, 'tun0'))
    @patch('panel.sr.run')
    def test_repair(self, run, options):
        panel.repair()
        self.assertEqual(run.call_count, 3)
        self.assertIn('enable', run.call_args_list[0].args)
        self.assertIn(panel.LOGIN, run.call_args_list[1].args)
        self.assertNotIn(panel.GUARD, run.call_args_list[1].args)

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

    @patch('panel.network_options', return_value=(False, 'tun0'))
    @patch('panel.sr.run')
    def test_shared_repair(self, run, options):
        panel.repair()
        self.assertEqual(run.call_count, 2)
