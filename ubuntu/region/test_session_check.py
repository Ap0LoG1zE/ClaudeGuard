import os
from pathlib import Path
from tempfile import TemporaryDirectory
from unittest import TestCase
from unittest.mock import patch,Mock
import session_check as sc
from system_region import atomic


class SessionTests(TestCase):
    def test_relogin(self):
        with TemporaryDirectory() as d, patch.object(sc,'MARK',Path(d)/'marker'):
            self.assertEqual(sc.phase('A'),'idle')
            sc.mark('A', True, atomic)
            self.assertEqual(sc.phase('A'),'pending')
            self.assertEqual(sc.phase(''),'unknown')
            self.assertEqual(sc.phase('B'),'returned')
            sc.mark('B', False, atomic)
            self.assertEqual(sc.phase('B'),'returned')
            self.assertEqual(sc.phase('C'),'idle')

    def test_one_unmanaged_blocks_claim(self):
        self.assertEqual(sc.verdict('desktop',[True,False],True)[1],'warn')
        self.assertEqual(sc.verdict('desktop',[True],False)[1],'warn')
        self.assertEqual(sc.verdict('code',[],True)[1],'muted')
        self.assertEqual(sc.verdict('code',[True],True)[1],'good')

    def test_code_namespace(self):
        with TemporaryDirectory() as d:
            p = Path(d)
            (p/'ns').mkdir()
            (p/'cgroup').write_text('0::/claudeguard-test.scope\n')
            (p/'ns/net').symlink_to(os.readlink('/proc/self/ns/net'))
            active = {'claudeguard-test.scope':'running'}
            self.assertFalse(sc.evidence(p,'code',active))
            (p/'ns/net').unlink()
            (p/'ns/net').symlink_to('net:[test]')
            self.assertTrue(sc.evidence(p,'code',active))
            self.assertFalse(sc.evidence(p,'code',{}))

    @patch('session_check.subprocess.run')
    def test_partial_probe(self, run):
        run.return_value=Mock(returncode=0,stdout='Code PASS')
        with self.assertRaises(RuntimeError):
            sc.test('guard')

    @patch('session_check.CONFIG')
    @patch('session_check.subprocess.run')
    def test_country_reason(self, run, config):
        config.read_text.return_value='{"allowed_countries":["US"]}'
        run.return_value=Mock(returncode=1, stdout='', stderr='private info\ntun 出口 JP 不在允许列表\n')
        with self.assertRaisesRegex(sc.ProbeFailure,'系统 TUN 出口为 JP。允许的出口为 US') as cm:
            sc.test('guard')
        self.assertNotIn('private', str(cm.exception))
        self.assertEqual(sc.explain('unrecognized private info'), '')
