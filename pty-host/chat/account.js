// Sign-in state, through the CLI's own `auth` commands. We never see a password, and never log the link or code.
const { spawn } = require('node:child_process');

function run(cli, args, timeoutMs) {
  return new Promise((resolve) => {
    let out = '';
    const p = spawn(cli.exe, [...(cli.exeArgs || []), 'auth', ...args], { cwd: cli.cwd, windowsHide: true, stdio: ['ignore', 'pipe', 'ignore'] });
    const timer = setTimeout(() => p.kill(), timeoutMs);
    p.stdout.on('data', (d) => { out += d; });
    p.on('error', () => { clearTimeout(timer); resolve({ code: -1, out: '' }); });
    p.on('close', (code) => { clearTimeout(timer); resolve({ code, out }); });
  });
}

/** @returns {Promise<{known:boolean, loggedIn:boolean, email:string, plan:string, method:string}>} */
async function status(cli) {
  const { out } = await run(cli, ['status'], 15000);
  try {
    const o = JSON.parse(out);
    return { known: true, loggedIn: !!o.loggedIn, email: o.email || '', plan: o.subscriptionType || '', method: o.authMethod || '' };
  } catch (_) { return { known: false, loggedIn: false, email: '', plan: '', method: '' }; } // a CLI too old to say
}

const signOut = (cli) => run(cli, ['logout'], 15000);

/** Opens the browser. onUrl gets the link to show in case it doesn't open; onDone(ok) fires once. */
function signIn(cli, { email, console: api }, { onUrl, onDone }) {
  const args = [...(cli.exeArgs || []), 'auth', 'login'];
  if (api) args.push('--console');
  if (email) args.push('--email', email);
  const p = spawn(cli.exe, args, { cwd: cli.cwd, windowsHide: true });
  let out = '', told = false, over = false;
  const finish = (ok) => { if (!over) { over = true; onDone(ok); } };
  p.stdout.on('data', (d) => {
    out += d;
    const m = !told && /(https:\/\/\S+)\s/.exec(out);
    if (m) { told = true; onUrl(m[1]); }
  });
  p.stderr.resume();
  p.stdin.on('error', () => {});
  p.on('error', () => finish(false));
  p.on('close', (code) => finish(code === 0));
  return {
    code: (c) => p.stdin.write(String(c).trim() + '\n'),
    cancel: () => { over = true; p.kill(); },
  };
}
module.exports = { status, signIn, signOut };
