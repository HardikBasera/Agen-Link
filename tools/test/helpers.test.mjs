// Proves the shipped helpers in unity-package/Helpers~ run with plain Node and no npm install.
// The folder is copied somewhere with an awkward name (space, apostrophe, o-umlaut) and no
// node_modules above it, so anything that secretly needs the repo or npm fails here.
import test, { before, after } from 'node:test';
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import net from 'node:net';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { createRequire } from 'node:module';

const repo = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..');
const shipped = path.join(repo, 'unity-package', 'Helpers~');
const { T, encode, Decoder } = createRequire(import.meta.url)(path.join(repo, 'pty-host', 'protocol.js'));

let sandbox; // the temp copy of Helpers~
let helpers;
const started = []; // helper processes to stop at the end

before(() => {
  assert.ok(fs.existsSync(shipped), `${shipped} is missing: run "npm --prefix tools run build"`);
  sandbox = fs.mkdtempSync(path.join(os.tmpdir(), "agen link it's ö "));
  helpers = path.join(sandbox, 'Helpers~');
  fs.cpSync(shipped, helpers, { recursive: true });
});
after(async () => {
  // Wait for the helpers to be gone, or Windows refuses to delete the folder they were started from.
  for (const c of started) {
    // A helper that a test already stopped has no exit code, only a signal: waiting for it again would never end,
    // and every run would leave its copy of Helpers~ in the temp folder.
    if (c.exitCode === null && c.signalCode === null) { c.kill(); await new Promise((r) => c.once('exit', r)); }
  }
  if (sandbox) fs.rmSync(sandbox, { recursive: true, force: true, maxRetries: 20, retryDelay: 250 });
});

function listFiles(dir) {
  return fs.readdirSync(dir, { withFileTypes: true }).flatMap((e) =>
    e.isDirectory() ? listFiles(path.join(dir, e.name)) : [path.join(dir, e.name)]);
}

test('the MCP server answers initialize and lists every tool declared in the sources', async () => {
  // Tools live in tools.ts and memory.ts, so every source file is scanned.
  const srcDir = path.join(repo, 'mcp-server', 'src');
  const source = fs.readdirSync(srcDir).filter((f) => f.endsWith('.ts'))
    .map((f) => fs.readFileSync(path.join(srcDir, f), 'utf8')).join('\n');
  const expected = [...source.matchAll(/name: "(agen_\w+)"/g)].map((m) => m[1]).sort();
  assert.ok(expected.length > 0);

  const child = spawn(process.execPath, [path.join(helpers, 'mcp-server', 'index.cjs')], {
    cwd: os.tmpdir(), // not the sandbox, so no process keeps the folder locked
    // The two folders are named, or the server would read the personal-memory switches of whoever runs this test
    // and list two tools fewer on a PC where that memory is switched off.
    env: {
      SystemRoot: process.env.SystemRoot, AGEN_LINK_PORT: '1', AGEN_LINK_PROJECT_ROOT: sandbox,
      AGEN_LINK_USER_DIR: path.join(sandbox, 'user'), AGEN_LINK_LOCAL_DIR: path.join(sandbox, 'local'),
    },
  });
  started.push(child);
  let stderr = '';
  child.stderr.on('data', (d) => (stderr += d));
  const pending = new Map();
  let buf = '';
  child.stdout.on('data', (d) => {
    buf += d;
    let i;
    while ((i = buf.indexOf('\n')) >= 0) {
      const msg = JSON.parse(buf.slice(0, i));
      buf = buf.slice(i + 1);
      pending.get(msg.id)?.(msg);
    }
  });
  let nextId = 0;
  const rpc = (method, params) => new Promise((resolve, reject) => {
    const id = ++nextId;
    pending.set(id, resolve);
    setTimeout(() => reject(new Error(`${method} timed out; stderr: ${stderr}`)), 20000).unref();
    child.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method, params }) + '\n');
  });

  try {
    const init = await rpc('initialize', { protocolVersion: '2025-06-18', capabilities: {}, clientInfo: { name: 'test', version: '0' } });
    assert.ok(init.result.serverInfo, 'initialize returned no serverInfo');
    child.stdin.write(JSON.stringify({ jsonrpc: '2.0', method: 'notifications/initialized' }) + '\n');
    const list = await rpc('tools/list', {});
    assert.deepEqual(list.result.tools.map((t) => t.name).sort(), expected);
  } finally {
    child.kill();
  }
});

test('the terminal host starts, accepts AUTH and streams the output of its child', async () => {
  const token = 'test-token';
  const child = spawn(process.execPath, [path.join(helpers, 'pty-host', 'index.js')], {
    cwd: os.tmpdir(), // not the sandbox, so no process keeps the folder locked
    env: { ...process.env, UBPTY_TOKEN: token, UBPTY_CMD: 'cmd.exe', // The host exits right after its child does; the ping keeps the child alive long enough to connect.
    UBPTY_ARGS: JSON.stringify(['/c', 'echo hi & ping -n 4 127.0.0.1 >nul']) },
  });
  started.push(child);
  try {
    const port = await new Promise((resolve, reject) => {
      let out = '';
      child.stdout.on('data', (d) => {
        out += d;
        const m = out.match(/UBPTY_PORT=(\d+)/);
        if (m) resolve(Number(m[1]));
      });
      child.on('exit', (code) => reject(new Error(`host exited early (${code}): ${out}`)));
      setTimeout(() => reject(new Error('no UBPTY_PORT line: ' + out)), 15000).unref();
    });

    const output = await new Promise((resolve, reject) => {
      const sock = net.connect(port, '127.0.0.1');
      const decoder = new Decoder();
      let acc = '';
      sock.on('connect', () => sock.write(encode(T.AUTH, Buffer.from(token))));
      sock.on('data', (b) => {
        for (const f of decoder.push(b)) {
          if (f.type === T.OUTPUT) acc += f.payload.toString();
        }
        if (/hi\r?\n/.test(acc)) { sock.destroy(); resolve(acc); }
      });
      sock.on('error', (e) => { if (!/hi\r?\n/.test(acc)) reject(e); }); // the host closes the socket once its child exits
      setTimeout(() => reject(new Error('child output never contained "hi": ' + JSON.stringify(acc))), 15000).unref();
    });
    assert.match(output, /hi\r?\n/);
  } finally {
    child.kill();
  }
});

test('the shipped folder has no node_modules, no .pdb files and stays small', () => {
  const files = listFiles(shipped);
  assert.ok(files.length > 0);
  for (const f of files) {
    const rel = path.relative(shipped, f);
    assert.ok(!rel.split(path.sep).includes('node_modules'), `node_modules in ${rel}`);
    assert.ok(!rel.toLowerCase().endsWith('.pdb'), `debug symbols shipped: ${rel}`);
  }
  const total = files.reduce((n, f) => n + fs.statSync(f).size, 0);
  assert.ok(total < 3 * 1024 * 1024, `Helpers~ is ${total} bytes, limit is 3 MB`);
});

test('every expected file is in the shipped folder, stored byte for byte', () => {
  const expected = [
    '.gitattributes', 'pty-host/package.json',
    'mcp-server/index.cjs', 'mcp-server/THIRD-PARTY-NOTICES.txt',
    'pty-host/index.js', 'pty-host/chat.js', 'pty-host/conpty_console_list_agent.js', 'pty-host/worker/conoutSocketWorker.js',
    'pty-host/THIRD-PARTY-NOTICES.txt',
    ...['x64', 'arm64'].flatMap((a) => ['conpty.node', 'conpty_console_list.node'].map((f) => `pty-host/prebuilds/win32-${a}/${f}`)),
  ];
  assert.equal(expected.length, 13);
  for (const f of expected) assert.ok(fs.existsSync(path.join(shipped, f)), `missing from Helpers~: ${f}`);
  assert.match(fs.readFileSync(path.join(shipped, '.gitattributes'), 'utf8'), /^\* -text$/m);
});

test('swapping a built folder in keeps the old one complete when it cannot be moved', async () => {
  const { swapIn } = await import('../swap-folder.mjs');
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'agen-swap-'));
  const final = path.join(root, 'Helpers~'), fresh = path.join(root, 'Helpers-building~'), backup = path.join(root, 'Helpers-old~');
  const make = (dir, text) => { fs.mkdirSync(dir, { recursive: true }); fs.writeFileSync(path.join(dir, 'a.txt'), text); fs.writeFileSync(path.join(dir, 'b.txt'), text); };
  let held;
  try {
    // A normal swap, with a backup left over from an earlier run.
    make(final, 'old'); make(fresh, 'new'); make(backup, 'stale');
    assert.equal(swapIn(fresh, final, backup, { retryMs: 0 }), true);
    assert.equal(fs.readFileSync(path.join(final, 'a.txt'), 'utf8'), 'new');
    assert.ok(!fs.existsSync(backup) && !fs.existsSync(fresh));

    // A file in the old folder is held open: the swap fails and the old folder is still whole.
    make(fresh, 'newer');
    held = await holdOpen(path.join(final, 'a.txt'));
    assert.throws(() => swapIn(fresh, final, backup, { retryMs: 200 }), /EPERM|EACCES|EBUSY/);
    assert.deepEqual(fs.readdirSync(final).sort(), ['a.txt', 'b.txt']);
    assert.equal(fs.readFileSync(path.join(final, 'a.txt'), 'utf8'), 'new');
    assert.equal(fs.readFileSync(path.join(final, 'b.txt'), 'utf8'), 'new');
    assert.ok(fs.existsSync(fresh), 'the new build must survive a failed swap');
    await held.release(); held = undefined;
    assert.equal(swapIn(fresh, final, backup, { retryMs: 0 }), true); // and works once released
    assert.equal(fs.readFileSync(path.join(final, 'a.txt'), 'utf8'), 'newer');
  } finally {
    if (held) await held.release();
    fs.rmSync(root, { recursive: true, force: true, maxRetries: 20, retryDelay: 250 });
  }
});

// Holds a file open the way a loaded program does: reading it, and allowing nobody to delete or move it.
async function holdOpen(file) {
  const script = path.join(os.tmpdir(), `agen-hold-${process.pid}-${Date.now()}.ps1`);
  fs.writeFileSync(script, "param($file)\n$f = [IO.File]::Open($file, 'Open', 'Read', 'Read')\n[Console]::Out.WriteLine('READY')\n[Console]::In.ReadLine() | Out-Null\n$f.Close()\n");
  const ps = spawn('powershell.exe', ['-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', script, file],
  { stdio: ['pipe', 'pipe', 'inherit'] });
  await new Promise((resolve, reject) => {
    ps.stdout.on('data', (d) => /READY/.test(String(d)) && resolve());
    ps.on('exit', () => reject(new Error('the holder exited early')));
    setTimeout(() => reject(new Error('the holder did not start')), 20000).unref();
  });
  return { release: () => new Promise((r) => { ps.removeAllListeners('exit'); ps.once('exit', () => { fs.rmSync(script, { force: true }); r(); }); ps.stdin.write('\n'); }) };
}

test('a refused restore says where the previous helpers are, and the next run puts them back', async () => {
  const { swapIn } = await import('../swap-folder.mjs');
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'agen-swap-'));
  const final = path.join(root, 'Helpers~'), fresh = path.join(root, 'Helpers-building~'), backup = path.join(root, 'Helpers-old~');
  const make = (dir, text) => { fs.mkdirSync(dir, { recursive: true }); fs.writeFileSync(path.join(dir, 'a.txt'), text); };
  try {
    make(final, 'old'); make(fresh, 'new');
    const refuse = Object.assign(new Error('refused'), { code: 'EPERM' });
    const rename = (from, to) => { if (from === final) return fs.renameSync(from, to); throw refuse; }; // only the first move works
    assert.throws(() => swapIn(fresh, final, backup, { retryMs: 0, rename }), (e) => {
      assert.ok(e.message.includes(`Helpers~ is missing. The previous helpers are in ${backup}. Rename that folder back to Helpers~.`), e.message);
      assert.equal(e.cause, refuse);
      return true;
    });
    assert.ok(!fs.existsSync(final));
    assert.equal(fs.readFileSync(path.join(backup, 'a.txt'), 'utf8'), 'old');

    // The next run (here one that fails again before it starts) must not delete that backup.
    fs.rmSync(fresh, { recursive: true, force: true });
    assert.throws(() => swapIn(fresh, final, backup, { retryMs: 0 }));
    assert.equal(fs.readFileSync(path.join(final, 'a.txt'), 'utf8'), 'old');
  } finally {
    fs.rmSync(root, { recursive: true, force: true, maxRetries: 20, retryDelay: 250 });
  }
});

test('a locked leftover backup does not stop the build', async () => {
  const { swapIn } = await import('../swap-folder.mjs');
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'agen-swap-'));
  const final = path.join(root, 'Helpers~'), fresh = path.join(root, 'Helpers-building~'), backup = path.join(root, 'Helpers-old~');
  const make = (dir, text) => { fs.mkdirSync(dir, { recursive: true }); fs.writeFileSync(path.join(dir, 'a.txt'), text); };
  let held;
  const said = [];
  try {
    make(final, 'old'); make(fresh, 'new'); make(backup, 'stale');
    held = await holdOpen(path.join(backup, 'a.txt'));
    swapIn(fresh, final, backup, { retryMs: 200, log: (m) => said.push(m) });
    assert.equal(fs.readFileSync(path.join(final, 'a.txt'), 'utf8'), 'new');
    assert.ok(said.some((m) => m.includes(backup)), 'the leftover folder should be named');
    assert.ok(fs.existsSync(backup), 'the locked leftover is still there');
  } finally {
    if (held) await held.release();
    fs.rmSync(root, { recursive: true, force: true, maxRetries: 20, retryDelay: 250 });
  }
});

test('a refused restore of an earlier backup at the start gives the same friendly message', async () => {
  const { swapIn } = await import('../swap-folder.mjs');
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'agen-swap-'));
  const final = path.join(root, 'Helpers~'), fresh = path.join(root, 'Helpers-building~'), backup = path.join(root, 'Helpers-old~');
  try {
    // An earlier run died after moving the old folder away; only the backup is left.
    fs.mkdirSync(backup); fs.writeFileSync(path.join(backup, 'a.txt'), 'old');
    fs.mkdirSync(fresh); fs.writeFileSync(path.join(fresh, 'a.txt'), 'new');
    const refuse = Object.assign(new Error('refused'), { code: 'EPERM' });
    let tries = 0;
    const rename = () => { tries++; throw refuse; };
    assert.throws(() => swapIn(fresh, final, backup, { retryMs: 0, rename }), (e) => {
      assert.ok(e.message.includes(`Helpers~ is missing. The previous helpers are in ${backup}. Rename that folder back to Helpers~.`), e.message);
      assert.equal(e.cause, refuse);
      return true;
    });
    assert.equal(tries, 1, 'the message comes after the first failed try, not after going through the retries twice');
    assert.equal(fs.readFileSync(path.join(backup, 'a.txt'), 'utf8'), 'old', 'the backup is left alone');
  } finally {
    fs.rmSync(root, { recursive: true, force: true, maxRetries: 20, retryDelay: 250 });
  }
});
