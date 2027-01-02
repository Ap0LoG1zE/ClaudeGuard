import unittest
import tempfile
from pathlib import Path
from unittest.mock import Mock,patch
import policy_admin as admin

GROUP='user.slice/user-1000.slice/user@1000.service/claudeguard.slice'
TEXT = f'''table inet claudeguard_1000 {{
 chain output {{
  type filter hook output priority filter; policy accept;
  socket cgroupv2 level 4 "{GROUP}" oifname != "lo" counter packets 1 bytes 84 drop
 }}
}}'''

class Admin(unittest.TestCase):
    def test_exact_rule(self):
        self.assertTrue(admin.firewall_valid(TEXT,GROUP))
        for bad in [TEXT.replace('drop','accept'),TEXT.replace('!=','=='),
                    TEXT.replace('1000','1001'),TEXT.replace('socket','accept\n socket')]:
            self.assertFalse(admin.firewall_valid(bad,GROUP))

    def test_bad_identity(self):
        with patch('os.geteuid',return_value=0),patch.dict('os.environ',PKEXEC_UID='1000'):
            for arg in ['1001','0','../root','1000/']:
                with self.assertRaises(SystemExit):
                    admin.main('apply',arg)

    def test_revocation(self):
        with tempfile.TemporaryDirectory() as d,patch.object(admin,'RUN',Path(d)),patch.object(
                admin,'lock_ok',return_value=False),patch.object(admin,'run') as run:
            stamp = Path(d)/'claude-guard-audit-1000'
            stamp.touch()
            with self.assertRaises(RuntimeError):
                admin.check('1000',False)
            self.assertFalse(stamp.exists())
            run.assert_not_called()

    def test_replace(self):
        with tempfile.TemporaryDirectory() as d,patch.object(admin,'RUN',Path(d)),patch.object(
                admin,'lock_ok',side_effect=[False,True]),patch.object(admin,'run',
                return_value=Mock(returncode=0,stdout=TEXT)) as run,patch.object(
                admin,'Path',side_effect=lambda p:Path(d) if p.startswith('/sys') else Path(p)):
            self.assertTrue(admin.check('1000',True))
            run.assert_any_call(admin.BASE/'direct-lock.sh','replace')
            run.assert_any_call(admin.BASE/'firewall.sh','apply','1000')
