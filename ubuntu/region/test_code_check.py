from unittest import TestCase
from unittest.mock import patch
from code_check import check

OK = dict.fromkeys(('daemon','node','lock','check'), ('','good'))
AUTH = (0, {'loggedIn':True})

@patch('code_check.invoke')
class CheckTests(TestCase):
    def test_block(self, run):
        self.assertFalse(check({}, True)[0])
        run.assert_not_called()

    def test_missing(self, run):
        run.return_value = 1, {'loggedIn':False}
        self.assertIn('未登录',check(OK, True)[1])
        run.assert_called_once()

    def test_confirm(self, run):
        run.return_value = AUTH
        self.assertTrue(check(OK)[0])
        run.assert_called_once()

    def test_reply(self, run):
        run.side_effect = [AUTH,(0,dict(result='43',is_error=False))]
        self.assertIn('实测通过',check(OK,True)[1])

    def test_api_error(self, run):
        run.side_effect = [AUTH,(1,dict(result='43',is_error=True,api_error_status=403))]
        self.assertIn('403',check(OK,True)[1])

    def test_shared_mode(self, run):
        run.return_value = AUTH
        optional = ('未开启（可选）', 'muted')
        self.assertTrue(check(dict(OK, node=optional, lock=optional))[0])
        self.assertFalse(check(dict(OK, node=optional, lock=('', 'warn')))[0])
        run.assert_called_once()
