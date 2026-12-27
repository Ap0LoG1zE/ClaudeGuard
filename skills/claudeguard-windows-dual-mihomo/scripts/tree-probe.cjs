// Run only against the two preverified loopback listeners in the test plan.
const net = require('node:net');
const { spawnSync } = require('node:child_process');
const [mode, a, b, depth = '0'] = process.argv.slice(2);
if (!['managed', 'control'].includes(mode) || a === b ||
    ![a,b].every(p => /^[1-9]\d{0,4}$/.test(p) && Number(p) <= 65535) ||
    !['0','1','2'].includes(depth)) {
  console.error('node tree-probe.cjs managed|control A_PORT B_PORT');
  process.exit(2);
}
function check(port) {
  return new Promise(resolve => {
    const socket = net.createConnection({host: '127.0.0.1', port: Number(port)});
    function finish(result) { socket.destroy(); resolve(result); }
    socket.once('connect', () => finish('connected'));
    socket.once('error', e => finish(e.code || 'error'));
    socket.setTimeout(2000, () => finish('timeout'));
  });
}
(async () => {
  const [A, B] = await Promise.all([check(a), check(b)]);
  console.log(JSON.stringify({mode, depth: Number(depth), pid: process.pid, ppid: process.ppid, A, B}));
  // Non-connectivity alone does not establish policy enforcement.
  let ok = mode === 'managed' ? A !== 'connected' && B === 'connected' : A === 'connected';
  if (+depth < 2) {
    const env = Object.fromEntries(Object.entries(process.env).filter(([key]) => !/proxy/i.test(key)));
    const child = spawnSync(process.execPath, [__filename, mode, a, b, String(+depth + 1)],
                            {env, stdio: 'inherit', timeout: 15000});
    ok = child.status === 0 && ok;
  }
  process.exitCode = ok ? 0 : 1;
})().catch(() => { process.exitCode = 2; });
