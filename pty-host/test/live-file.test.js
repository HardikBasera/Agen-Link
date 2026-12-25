// While a Terminal runs, its host keeps the time of one small file current (AGEN_LINK_LIVE). Unity reads from it until when that
// Terminal ran, also after Unity itself was closed.
const assert = require('node:assert');
const test = require('node:test');
const net = require('node:net');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { spawn } = require('node:child_process');
const { encode, Decoder, T } = require('../protocol');

const wait = (ms) => new Promise((r) => setTimeout(r, ms));
async function until(done, what) {
  for (const end = Date.now() + 12000; !done(); await wait(50)) assert.ok(Date.now() < end, 'never happened: ' + what);
}
const exists = (file) => fs.existsSync(file);

async function withHost(live, body) {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'agen-live-'));
  const script = 'console.log("INSIDE:" + Object.keys(process.env).filter((k) => /AGEN_LINK_LIVE/i.test(k)).length); setInterval(() => {}, 1000)';
  const child = spawn(process.execPath, [path.join(__dirname, '..', 'index.js')], {
    env: {
      ...process.env, UBPTY_TOKEN: 'secret', UBPTY_CMD: process.execPath, UBPTY_ARGS: JSON.stringify(['-e', script]),
      UBPTY_PARENT_PID: String(process.pid), AGEN_LINK_LIVE: live(dir),
    },
  });
  try {
    const port = await new Promise((r) => child.stdout.on('data', (d) => { const m = /UBPTY_PORT=(\d+)/.exec(d); if (m) r(Number(m[1])); }));
    await body(dir, child, port);
  } finally {
    child.kill();
    fs.rmSync(dir, { recursive: true, force: true, maxRetries: 20, retryDelay: 250 });
  }
}

test('the file gets the current time again and again; once it is deleted it stays away until Unity writes it again', async () => {
  const old = new Date(Date.now() - 3600 * 1000);
  const write = (file) => { fs.writeFileSync(file, ''); fs.utimesSync(file, old, old); return file; }; // as Unity does when a Terminal starts
  await withHost((dir) => write(path.join(dir, 'work.live')), async (dir, child, port) => {
    const file = path.join(dir, 'work.live'), current = () => Date.now() - fs.statSync(file).mtimeMs < 5000;
    await until(current, 'its time is current');
    assert.strictEqual(fs.readFileSync(file, 'utf8'), '', 'only its time says something');
    fs.utimesSync(file, old, old);
    await until(current, 'its time is current again');

    fs.rmSync(file); // the user deleted the record or switched the feature off: nothing may be kept
    await wait(4000); // the timer has run
    assert.deepStrictEqual([fs.readdirSync(dir), child.exitCode], [[], null]);
    write(file); // on again, while the same Terminal runs
    await until(current, 'it is kept current again');

    // The program inside, and everything it starts, learns nothing about it.
    const sock = net.connect(port, '127.0.0.1'), dec = new Decoder();
    let said = '';
    sock.on('data', (b) => { for (const f of dec.push(b)) if (f.type === T.OUTPUT) said += f.payload.toString(); });
    sock.write(encode(T.AUTH, Buffer.from('secret')));
    await until(() => said.includes('INSIDE:'), 'the program inside answered');
    sock.destroy();
    assert.match(said, /INSIDE:0/);
  });
});

test('no file is written without a name, and a folder that is gone does no harm', async () => {
  const strays = () => fs.readdirSync(path.join(__dirname, '..')).filter((f) => f.endsWith('.live') || f === 'undefined');
  await Promise.all([
    withHost(() => '', async (dir, child) => {
      await wait(4000); // the timer has run
      assert.deepStrictEqual([fs.readdirSync(dir), strays(), child.exitCode], [[], [], null]);
    }),
    withHost((dir) => path.join(dir, 'gone', 'work.live'), async (dir, child) => {
      await wait(4000);
      assert.deepStrictEqual([exists(path.join(dir, 'gone')), child.exitCode], [false, null], 'the terminal goes on');
    }),
  ]);
});
