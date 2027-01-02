import unittest
from pathlib import Path
from unittest.mock import patch
import guard
import clients

class Clients(unittest.IsolatedAsyncioTestCase):
    def test_deep_link(self):
        with patch.object(Path,'is_file',return_value=True):
            cmd=clients.codex_command(True,['codex://project','--proxy-server=bad'])
        self.assertEqual(cmd,['/usr/bin/chatgpt','--disable-setuid-sandbox','codex://project'])

    def test_cli(self):
        with patch('shutil.which',return_value='/bin/codex'):
            self.assertEqual(clients.codex_command(False,['--version']),['/bin/codex','--version'])

    async def test_environ(self):
        class Started:
            async def wait(self):
                return 0
        with (patch('guard.transparent.sandbox',return_value=['mock']) as sandbox,
              patch('guard.aio.create_subprocess_exec',return_value=Started()),
              patch('guard.monitor',side_effect=self.stall)):
            await guard.launch(dict(proxy_port=7897,strict_node=''),['chatgpt'],True)
        _,command,_,env,_=sandbox.call_args.args
        self.assertIn('--proxy-server='+guard.PROXY,command)
        self.assertEqual(env['HTTPS_PROXY'],guard.PROXY)

    async def stall(self,*args,**kw):
        await guard.aio.sleep(1)

    async def test_cold_start(self):
        import supervisor
        with (patch.object(supervisor,'load',return_value={'strict_node':'p'}),
              patch.object(supervisor,'ctl'),patch.object(supervisor,'CONFIG') as config,
              patch.object(supervisor.aio,'sleep'),patch.object(supervisor,'status',side_effect=[
                 dict(config_version=5,state='blocked',reason='[Errno 2] missing',healthy=False),
                 dict(config_version=5,state='healthy',healthy=True)])):
            config.stat.return_value.st_mtime_ns = 5
            self.assertTrue((await supervisor.ready())['healthy'])

    def test_codex_profile(self):
        import tempfile,json,health
        with tempfile.TemporaryDirectory() as d, patch.object(health,'CONFIG',Path(d)/'config.json'):
            self.assertIsNone(clients.codex_profile())
            path=Path(d)/'codex-env.json'
            path.write_text('{}')
            with self.assertRaises(RuntimeError):
                clients.codex_profile()
            data=dict(country='US',region='Oregon',expected_exit_ip='8.8.8.8',
                      timezone='America/Los_Angeles',language='en-US',locale='en_US.UTF-8',
                      no_proxy='localhost,127.0.0.1,::1',proxy_port=17897)
            path.write_text(json.dumps(data))
            env=clients.codex_environment(clients.codex_profile(),{})
            self.assertEqual(env['TZ'],'America/Los_Angeles')
            self.assertEqual(env['HTTP_PROXY'],'http://127.0.0.1:17897')
            self.assertEqual(env['NO_PROXY'],data['no_proxy'])
            route=dict(country='US',region='Oregon',ip='8.8.8.8')
            self.assertTrue(clients.matches_exit(data,route))
            for key in route:
                self.assertFalse(clients.matches_exit(data,route|{key:''}))
            for bad in [dict(proxy_port=7897),dict(no_proxy='*'),dict(expected_exit_ip='127.0.0.1')]:
                path.write_text(json.dumps(data|bad))
                with self.assertRaises(RuntimeError):
                    clients.codex_profile()

    async def test_codex_mismatch_before_launch(self):
        with patch('clients.codex_profile',return_value={'country':'US'}),patch('guard.status',return_value={}):
            with self.assertRaisesRegex(RuntimeError,'出口'):
                await guard.launch(dict(proxy_port=7897,strict_node='pin'),['codex'],app='codex')
