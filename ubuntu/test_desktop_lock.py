import os
import socket
import tempfile
import unittest
from pathlib import Path
from guard import desktop_busy


class LockTest(unittest.TestCase):
    def test_old_socket(self):
        with tempfile.TemporaryDirectory() as d:
            p = Path(d)
            real = p/'old'/'SingletonSocket'
            real.parent.mkdir()
            with socket.socket(socket.AF_UNIX) as s:
                s.bind(str(real))
                s.listen()
                (p/'SingletonSocket').symlink_to(real)
                lock = p/'SingletonLock'
                lock.symlink_to(socket.gethostname()+'-99999999')
                self.assertTrue(desktop_busy(p))
            self.assertFalse(desktop_busy(p))
            self.assertTrue(real.exists())
            lock.unlink()
            lock.symlink_to(socket.gethostname()+'-'+str(os.getpid()))
            self.assertTrue(desktop_busy(p))
