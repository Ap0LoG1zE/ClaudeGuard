from unittest import TestCase
from unittest.mock import patch
from pathlib import Path
import tempfile
import entries


class Menu(TestCase):
    def test_preserve(self):
        with tempfile.TemporaryDirectory() as d:
            root=Path(d)
            with patch.multiple(entries,SYSTEM=root/'vendor',USER=root/'user',STATE=root/'state'):
                entries.SYSTEM.mkdir()
                entries.USER.mkdir()
                stock=entries.SYSTEM/'chatgpt.desktop'
                stock.write_text('Icon=chatgpt\nExec=chatgpt %U\n')
                original=entries.USER/'com.anthropic.Claude.desktop'
                original.write_text('Exec=claude-desktop %U\n')
                entries.configure(True)
                entries.configure(True)
                user=entries.USER/stock.name
                self.assertIn('Icon=chatgpt',user.read_text())
                self.assertIn('codex-menu" %U',user.read_text())
                self.assertIn('claude-menu',original.read_text())
                entries.configure(False)
                self.assertFalse(user.exists())
                self.assertEqual(original.read_text(),'Exec=claude-desktop %U\n')
                entries.configure(True)
                user.write_text('Exec=custom\n')
                entries.configure(False)
                self.assertEqual(user.read_text(),'Exec=custom\n')
