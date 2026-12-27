import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

import system_region as sr


class SwitchTest(unittest.TestCase):
    def setUp(self):
        tmp = TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        root = Path(tmp.name)
        self.system = {'Timezone': 'Asia/Shanghai', 'Locale': ['LANG=zh_CN.UTF-8'],
                       'Languages': ['zh_CN.UTF-8', sr.EN], 'FormatsLocale': sr.EN, 'auto': 'true'}
        self.original = self.system.copy()
        self.fail = False

        def fake(*args):
            cmd = args[0]
            if cmd == 'locale':
                return 'en_US.utf8'
            if cmd == 'gsettings':
                if args[1] == 'set':
                    self.system['auto'] = args[-1]
                return self.system['auto']
            if cmd == 'timedatectl':
                self.system['Timezone'] = args[-1]
            elif cmd == 'localectl':
                if self.fail:
                    raise RuntimeError('denied')
                self.system['Locale'] = list(args[2:])
            elif cmd == 'busctl':
                assert args[6] == 'SetLanguages'
                self.system['Languages'] = list(args[9:])
            else:
                raise AssertionError(args)
        apps = {name: (root / name, key, target) for name, (_, key, target) in sr.APPS.items()}
        mock = patch.multiple(sr, check_clients=lambda: None, HOME=root, APPS=apps, PAM=root / 'pam', FONT=root / 'font',
                              BACKUP=root / 'backup', run=fake, prop=lambda _, k: self.system[k])
        mock.start()
        self.addCleanup(mock.stop)
        self.pam = 'LANGUAGE\tDEFAULT=zh_CN:en\nLANG\tDEFAULT=zh_CN.UTF-8\nLC_TIME\tDEFAULT=en_US.UTF-8\n'
        sr.PAM.write_text(self.pam)
        (root / 'desktop').write_text('{"locale":"zh-Hans"}')
        (root / 'guard').write_text('{"system_timezone":"Asia/Shanghai"}')

    def verify_restore(self):
        self.assertEqual(self.original, self.system)
        self.assertEqual(self.pam, sr.PAM.read_text())
        self.assertFalse(sr.BACKUP.exists())
        self.assertFalse(sr.FONT.exists())
        self.assertEqual(sr.snapshot()['apps'], dict(desktop='zh-Hans', guard='Asia/Shanghai'))

    def test_toggle(self):
        sr.switch('toggle')
        self.assertEqual(sr.snapshot()['apps'], dict(desktop='en-US', guard='UTC'))
        self.assertEqual(self.system['Languages'], [sr.EN])
        self.assertEqual(self.system['Locale'], ['LANG=' + sr.EN])
        self.assertEqual(self.system['auto'], 'false')
        self.assertEqual(self.system['Timezone'], 'UTC')
        self.assertTrue(sr.FONT.exists())
        saved = sr.BACKUP.read_bytes()
        sr.switch('on')
        self.assertEqual(saved, sr.BACKUP.read_bytes())
        app = sr.APPS['desktop'][0]
        app.write_text('{"locale":"en-US","other":42}')
        sr.switch('toggle')
        self.verify_restore()
        self.assertEqual(json.loads(app.read_text())['other'], 42)

    def test_denied(self):
        self.fail = True
        with self.assertRaisesRegex(RuntimeError, '已回滚'):
            sr.switch('on')
        self.verify_restore()

    def test_chrome(self):
        file = sr.chrome_path()
        file.parent.mkdir(parents=True)
        before = {'intl': {'selected_languages': 'zh-CN,zh'},
                  'account_values': {'intl': {'accept_languages': 'zh-CN,ja,en'}},
                  'webrtc': {'other': True}}
        file.write_text(json.dumps(before))
        sr.switch('on')
        self.assertEqual(sr.chrome_state(), sr.CHROME_KEYS)
        sr.switch('restore')
        self.assertEqual(json.loads(file.read_text()), before)

    def test_chrome_busy(self):
        file = sr.chrome_path()
        file.parent.mkdir(parents=True)
        file.write_text('{}')
        (file.parents[1] / 'SingletonLock').symlink_to('host-123')
        with self.assertRaisesRegex(RuntimeError, 'Chrome'):
            sr.switch('on')
        self.verify_restore()

    def test_login_policy_survives_restore(self):
        marker = sr.HOME / '.config/systemd/user/graphical-session-pre.target.wants/region-login.service'
        marker.parent.mkdir(parents=True)
        marker.touch()
        sr.switch('toggle')
        self.assertEqual(json.loads(sr.BACKUP.read_text())['auto'], 'true')
        sr.switch('toggle')
        self.assertEqual(self.system['auto'], 'false')
        self.assertEqual(self.system['Timezone'], 'Asia/Shanghai')
        self.assertTrue(marker.exists())
        self.assertFalse(sr.BACKUP.exists())

    def test_retry(self):
        sr.switch('on')
        self.fail = True
        with self.assertRaisesRegex(RuntimeError, '备份已保留'):
            sr.switch('restore')
        self.assertTrue(sr.BACKUP.exists())
        self.fail = False
        sr.switch('restore')
        self.verify_restore()


if __name__ == '__main__':
    unittest.main()
