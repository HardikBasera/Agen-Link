const assert = require('node:assert');
const test = require('node:test');
const net = require('node:net');
const { spawn } = require('node:child_process');
const path = require('node:path');
const { encode, Decoder, T } = require('../protocol');

function startHost(env) {
  return new Promise((resolve) => {
    const child = spawn(process.execPath, [path.join(__dirname, '..', 'index.js')],
      { env: { ...process.env, ...env } });
    child.stdout.on('data', (d) => {
      const m = String(d).match(/UBPTY_PORT=(\d+)/);
      if (m) resolve({ child, port: Number(m[1]) });
    });
  });
}

test('client authenticates, drives the child, receives echoed output', async () => {
  const childScript = 'process.stdin.setRawMode(true);process.stdin.on("data",d=>process.stdout.write("ECHO:"+d));';
  const { child, port } = await startHost({
    UBPTY_TOKEN: 'secret',
    UBPTY_CMD: process.execPath,
    UBPTY_ARGS: JSON.stringify(['-e', childScript]),
  });

  const got = await new Promise((resolve, reject) => {
    const sock = net.connect(port, '127.0.0.1');
    const dec = new Decoder();
    let acc = '';
    sock.on('connect', () => {
      sock.write(encode(T.AUTH, Buffer.from('secret')));
      setTimeout(() => sock.write(encode(T.INPUT, Buffer.from('ping\n'))), 100);
    });
    sock.on('data', (b) => {
      for (const f of dec.push(b)) {
        if (f.type === T.OUTPUT) { acc += f.payload.toString(); if (acc.includes('ECHO:ping')) resolve(acc); }
      }
    });
    sock.on('error', reject);
    setTimeout(() => reject(new Error('timeout, got: ' + JSON.stringify(acc))), 4000);
  });

  assert.ok(got.includes('ECHO:ping'));
  child.kill();
});

test('client with wrong token is rejected', async () => {
  const { child, port } = await startHost({
    UBPTY_TOKEN: 'right', UBPTY_CMD: process.execPath, UBPTY_ARGS: JSON.stringify(['-e', '0']),
  });
  const closed = await new Promise((resolve) => {
    const sock = net.connect(port, '127.0.0.1');
    sock.on('connect', () => sock.write(encode(T.AUTH, Buffer.from('wrong'))));
    sock.on('close', () => resolve(true));
    setTimeout(() => resolve(false), 2000);
  });
  assert.strictEqual(closed, true);
  child.kill();
});

// Connects, signs in with `token` (if given) and collects what the host sends back.
function connectTo(port, token) {
  const sock = net.connect(port, '127.0.0.1');
  const dec = new Decoder();
  const c = { sock, out: '', closed: false };
  sock.on('connect', () => { if (token !== undefined) sock.write(encode(T.AUTH, Buffer.from(token))); });
  sock.on('data', (b) => { for (const f of dec.push(b)) if (f.type === T.OUTPUT) c.out += f.payload.toString(); });
  sock.on('close', () => { c.closed = true; });
  sock.on('error', () => {});
  return c;
}
const wait = (ms) => new Promise((r) => setTimeout(r, ms));
async function until(fn, ms = 4000) { const end = Date.now() + ms; while (Date.now() < end && !fn()) await wait(25); return fn(); }

test('the program in the terminal does not receive the terminal\'s secret', async () => {
  // Reports only which names are set, never a value. Stays alive so it can be read.
  const childScript = 'const n=Object.keys(process.env).filter(k=>k.toUpperCase().startsWith("UBPTY_"));'
    + 'console.log("REPORT:"+JSON.stringify({ubpty:n,term:!!process.env.TERM}));setInterval(()=>{},1000);';
  const { child, port } = await startHost({
    UBPTY_TOKEN: 'secret', UBPTY_CMD: process.execPath, UBPTY_ARGS: JSON.stringify(['-e', childScript]),
    ubpty_lowercase: '1', // Windows ignores case in names
  });
  const c = connectTo(port, 'secret');
  try {
  assert.ok(await until(() => /REPORT:(\{.*\})/.test(c.out)), 'no report, got: ' + JSON.stringify(c.out));
  const report = JSON.parse(c.out.match(/REPORT:(\{.*\})/)[1]);
  assert.deepStrictEqual(report.ubpty, []);
  assert.strictEqual(report.term, true);
  } finally { c.sock.destroy(); child.kill(); }
});

test('a Claude in the terminal is not taken for a part of the Claude that started Unity', async () => {
  // The Claude desktop app and scripts leave these names to what they start. Claude would write the second into every record of the
  // terminal's session, and Unity would not find the session any more. The user's own settings stay.
  const childScript = 'const n=Object.keys(process.env),h=(k)=>n.includes(k);'
    + 'console.log("REPORT:"+JSON.stringify([h("CLAUDECODE"),h("CLAUDE_CODE_ENTRYPOINT"),h("CLAUDE_CONFIG_DIR")]));setInterval(()=>{},1000);';
  const { child, port } = await startHost({
    UBPTY_TOKEN: 'secret', UBPTY_CMD: process.execPath, UBPTY_ARGS: JSON.stringify(['-e', childScript]),
    CLAUDECODE: '1', CLAUDE_CODE_ENTRYPOINT: 'claude-desktop', CLAUDE_CONFIG_DIR: 'kept',
  });
  const c = connectTo(port, 'secret');
  try {
    assert.ok(await until(() => /REPORT:(\[.*\])/.test(c.out)), 'no report, got: ' + JSON.stringify(c.out));
    assert.deepStrictEqual(JSON.parse(c.out.match(/REPORT:(\[.*\])/)[1]), [false, false, true]);
  } finally { c.sock.destroy(); child.kill(); }
});

test('a connection that has not signed in leaves the terminal connected', async () => {
  const childScript = 'process.stdin.setRawMode(true);process.stdin.on("data",d=>process.stdout.write("ECHO:"+d));setInterval(()=>{},1000);';
  const { child, port } = await startHost({
    UBPTY_TOKEN: 'secret', UBPTY_CMD: process.execPath, UBPTY_ARGS: JSON.stringify(['-e', childScript]),
  });
  const conns = [];
  const open = (t) => { const c = connectTo(port, t); conns.push(c); return c; };
  try {
  const first = open('secret');
  await wait(300);
  const silent = open(); // connects, says nothing
  const wrong = open('wrong');
  assert.ok(await until(() => wrong.closed), 'the wrong token was not rejected');
  await wait(200);
  assert.strictEqual(first.closed, false);
  first.sock.write(encode(T.INPUT, Buffer.from('one\n')));
  assert.ok(await until(() => first.out.includes('ECHO:one')), 'the first connection stopped receiving output');
  assert.strictEqual(silent.closed, false);

  const second = open('secret'); // a correct AUTH takes over
  assert.ok(await until(() => first.closed), 'the first connection was not replaced');
  second.sock.write(encode(T.INPUT, Buffer.from('two\n')));
  assert.ok(await until(() => second.out.includes('ECHO:two')));
  } finally { for (const c of conns) c.sock.destroy(); child.kill(); }
});
