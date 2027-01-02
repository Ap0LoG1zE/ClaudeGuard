import unittest
from pathlib import Path
from tempfile import TemporaryDirectory
from unittest.mock import patch
import desktop_entry as entry


class EntryTest(unittest.TestCase):
    def setUp(self):
        tmp = TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        root = Path(tmp.name)
        paths = patch.multiple(entry, ENTRY=root/'app.desktop', ONCE=root/'login.desktop')
        paths.start()
        self.addCleanup(paths.stop)

    def test_menu(self):
        entry.ENTRY.write_text('Exec=claude-desktop %U\nTryExec=claude-desktop\nExec=other\n')
        entry.fix_entry()
        text = entry.ENTRY.read_text()
        self.assertEqual(text, f'Exec="{entry.MENU}" %U\nTryExec=claude-desktop\nExec=other\n')
        entry.fix_entry()
        self.assertEqual(entry.ENTRY.read_text(),text)

    @patch('desktop_entry.launch')
    @patch('desktop_entry.subprocess.run')
    def test_once(self, run, launch):
        entry.schedule(True)
        with patch.object(Path,'read_text',return_value='{}'), patch('desktop_entry.health',return_value=('ok','good')):
            entry.login()
            entry.login()
        launch.assert_called_once()
        run.assert_called_once()
        self.assertFalse(entry.ONCE.exists())

    @patch('desktop_entry.subprocess.run')
    def test_cancel(self, run):
        entry.schedule(True)
        entry.schedule(False)
        entry.login()
        run.assert_not_called()

    def test_uninstall(self):
        original = 'Exec=claude-desktop %U\nExec=other\n'
        entry.ENTRY.write_text(original)
        entry.fix_entry()
        entry.schedule(True)
        entry.undo()
        self.assertEqual(entry.ENTRY.read_text(), original)
        self.assertFalse(entry.ONCE.exists())
        entry.ONCE.write_text('another installation')
        entry.undo()
        self.assertTrue(entry.ONCE.exists())
