import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest
from unittest.mock import patch, Mock
import unmanaged

class Watcher(unittest.TestCase):
    def test_real_pid(self):
        with tempfile.TemporaryDirectory() as d:
            path=shutil.copy('/usr/bin/python3',Path(d)/'codex')
            p=subprocess.Popen([path,'-I','-c','import time;time.sleep(5)'])
            try:
                found=unmanaged.scan()
                self.assertIn(str(p.pid),{pid for pid,_ in found['codex']})
                self.assertIsNone(p.poll())
            finally:
                p.terminate()
                p.wait()

    def test_variants(self):
        for exe,kind in [('/opt/claude/versions/2','code'),('/usr/lib/chatgpt/resources/codex','codex-desktop'),
                          ('/bin/node',None),('/opt/claude-desktop','desktop')]:
            self.assertEqual(unmanaged.identify(Path(exe)),kind)

    def test_no_duplicate(self):
        with patch('unmanaged.scan',return_value={'desktop':{('1','2')}}),patch(
                'unmanaged.subprocess.run',return_value=Mock(returncode=0)) as run:
            unmanaged.confirm('desktop')
            self.assertEqual(run.call_args.args[0][0],'notify-send')

    def test_relaunch(self):
        with patch('unmanaged.scan',return_value={}),patch('unmanaged.subprocess.run',
                return_value=Mock(returncode=0)) as run:
            unmanaged.confirm('codex')
            self.assertEqual(run.call_args.args[0][-1],'codex')
            self.assertIn('x-terminal-emulator',run.call_args.args[0])

    def test_cancel(self):
        with patch('unmanaged.subprocess.run',return_value=Mock(returncode=1)) as run:
            unmanaged.confirm('desktop')
            run.assert_called_once()
