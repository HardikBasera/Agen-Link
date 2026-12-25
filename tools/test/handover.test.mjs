// The tool agen_handover of the SHIPPED MCP server (unity-package/Helpers~/mcp-server/index.cjs), run against a stand-in
// for the Unity Editor. Unity keeps the record of the user's earlier work and decides who may read it; the server says
// one fixed sentence to a newly started AI, forwards the call and turns every failure into a sentence the AI can go on with.
// Every test has its own temp folders, so nothing of this PC's real records or settings is read or changed.
import { describe, test } from 'node:test';
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { randomBytes } from 'node:crypto';
import net from 'node:net';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const repo = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..');
const bundle = path.join(repo, 'unity-package', 'Helpers~', 'mcp-server', 'index.cjs');

const sentence = (from) => `The user worked on this project with ${from} and has now switched to you. `
  + 'Before your first answer, call the tool agen_handover once: it returns a short record of that work.';
const NOTHING = 'There is no earlier work here.';
const NOT_NOW = "The record can't be read right now: it needs the Unity Editor with Agen-Link open. Go on without it.";
const TEXT = '[Handover from Agen-Link]\nThe user worked on this project with Claude.\n> user: make the door "open"\n[End of the handover]';
const SHOWN_BY_CHATGPT = 247; // of a tool server's instructions; the rest never reaches ChatGPT's newest models

/** One stand-in Editor, one set of temp folders, one MCP server started in the project (or in `cwd`). */
async function scene({ answer = () => ({ text: TEXT }), env = {}, off = false, memoryOff = false, token = true, inside = true }, body) {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'agenlink-handover-tool-'));
  const project = path.join(root, 'project'), elsewhere = path.join(root, 'elsewhere'), local = path.join(root, 'local'), user = path.join(root, 'user');
  for (const dir of [project, elsewhere, path.join(local, 'bridge'), path.join(local, 'handover'), path.join(user, 'memory')]) fs.mkdirSync(dir, { recursive: true });
  const offFlag = path.join(local, 'handover', 'off.flag');
  if (off) fs.writeFileSync(offFlag, '');
  if (memoryOff) fs.writeFileSync(path.join(user, 'memory', 'off.flag'), '');

  const seen = [], open = new Set();
  const editor = net.createServer((socket) => {
    open.add(socket);
    socket.on('close', () => open.delete(socket));
    socket.on('error', () => {});
    let buf = '';
    socket.on('data', async (chunk) => {
      buf += chunk;
      if (!buf.includes('\n')) return;
      const request = JSON.parse(buf);
      seen.push(request);
      const data = await answer(request, seen.length);
      if (data === undefined) return void socket.destroy(); // the Editor reloads its scripts in the middle of the call
      socket.end(JSON.stringify(typeof data === 'string' ? { id: request.id, ok: false, error: data } : { id: request.id, ok: true, data }) + '\n');
    });
  });
  await new Promise((r) => editor.listen(0, '127.0.0.1', r));
  const port = editor.address().port, tokenFile = path.join(local, 'bridge', `port-${port}.token`);
  const newToken = () => { const made = 'test-' + randomBytes(12).toString('hex'); fs.writeFileSync(tokenFile, `${made}\n${process.pid}`); return made; };
  const secret = token ? newToken() : '';

  const child = spawn(process.execPath, [bundle], {
    cwd: inside ? project : elsewhere,
    env: { SystemRoot: process.env.SystemRoot, AGEN_LINK_PORT: String(port), AGEN_LINK_PROJECT_ROOT: project, AGEN_LINK_CLI: 'codex', AGEN_LINK_LOCAL_DIR: local, AGEN_LINK_USER_DIR: user, ...env },
  });
  const waiting = new Map();
  let out = '', id = 0;
  child.stderr.resume();
  child.stdout.on('data', (d) => {
    out += d;
    for (let i; (i = out.indexOf('\n')) >= 0; out = out.slice(i + 1)) { const m = JSON.parse(out.slice(0, i)); waiting.get(m.id)?.(m.result ?? m.error); }
  });
  const rpc = (method, params) => new Promise((resolve, reject) => {
    waiting.set(++id, resolve);
    setTimeout(() => reject(new Error(method + ' timed out')), 40000).unref();
    child.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method, params }) + '\n');
  });
  try {
    const hello = await rpc('initialize', { protocolVersion: '2025-06-18', capabilities: {}, clientInfo: { name: 'test', version: '0' } });
    child.stdin.write('{"jsonrpc":"2.0","method":"notifications/initialized"}\n');
    const { tools } = await rpc('tools/list', {});
    await body({
      project, seen, secret, newToken, instructions: hello.instructions, tools, tool: tools.find((t) => t.name === 'agen_handover'),
      switchOff: () => fs.writeFileSync(offFlag, ''),
      call: async (args = {}) => {
        const r = await rpc('tools/call', { name: 'agen_handover', arguments: args });
        return { text: r.content[0].text, isError: r.isError === true };
      },
    });
  } finally {
    if (child.exitCode === null) { child.kill(); await new Promise((r) => child.once('exit', r)); }
    for (const socket of open) socket.destroy();
    await new Promise((r) => editor.close(r));
    fs.rmSync(root, { recursive: true, force: true, maxRetries: 20, retryDelay: 250 });
  }
}
const said = (text) => ({ text, isError: false }); // a plain answer: nothing in it stops the AI

describe('agen_handover', { concurrency: 6 }, () => {
  test('while nothing waits, the tool only says what it is for', async () => {
    let before;
    await scene({ off: true }, async (w) => { before = w; });
    await scene({}, async (w) => {
      assert.deepEqual(w.tool.annotations, { readOnlyHint: true }, 'ChatGPT asks the user before every other tool');
      assert.ok(w.tool.description.length <= 300, `${w.tool.description.length} characters are sent with every session, the limit is 300`);
      assert.equal(w.tool._meta, undefined);
      assert.equal(w.instructions, before.instructions, 'the instructions are the ones from before');
      assert.deepEqual(w.tools.filter((t) => t.name !== 'agen_handover'), before.tools, 'and so are all other tools');
      assert.equal(w.seen.length, 0, 'the Editor is not asked');
    });
  });

  test('a new AI is told in one sentence, first in the instructions and first in the description', async () => {
    for (const from of ['Claude', 'Claude and Gemini', 'Claude, ChatGPT and Gemini']) {
      await scene({ env: { AGEN_LINK_HANDOVER: from } }, async (w) => {
        assert.ok(w.instructions.startsWith(sentence(from) + ' This user has a private game-dev memory.'), w.instructions);
        assert.ok(sentence(from).length <= SHOWN_BY_CHATGPT, 'all of it reaches ChatGPT');
        assert.ok(w.tool.description.startsWith(sentence(from)), w.tool.description);
        assert.ok(w.tool.description.length <= 300, `${w.tool.description.length} characters`);
        // Gemini never sees the instructions; with this mark it is shown the description. Claude needs no search for the tool then.
        assert.deepEqual(w.tool._meta, { 'antigravity/alwaysLoad': true, 'anthropic/alwaysLoad': true });
      });
    }
    await scene({ env: { AGEN_LINK_HANDOVER: 'Claude', AGEN_LINK_MEMORY_PROMPT: '1' } }, async (w) => {
      assert.equal(w.instructions, sentence('Claude'), 'also when the start prompt carries the memory sentence');
    });
  });

  // Gemini's settings file is shared by every folder: started by hand somewhere else, it reads the same names.
  test('the names count only inside the project they were written for', async () => {
    await scene({ env: { AGEN_LINK_HANDOVER: 'Claude' }, inside: false }, async (w) => {
      assert.ok(!w.instructions.includes('agen_handover'));
      assert.ok(!w.tool.description.includes('switched to you'));
      assert.equal(w.tool._meta, undefined);
    });
  });

  test('a call asks Unity with token, project, view and AI, and hands the text over as it is', async () => {
    await scene({}, async (w) => {
      assert.deepEqual(await w.call(), said(TEXT));
      await w.call({ page: 2 });
      const [short, long] = w.seen;
      assert.deepEqual([short.command, short.token, short.project], ['handover_read', w.secret, w.project]);
      assert.deepEqual(short.params, { page: 0, view: 'terminal', cli: 'codex' });
      assert.deepEqual(long.params, { page: 2, view: 'terminal', cli: 'codex' });
    });
    await scene({ env: { AGEN_LINK_VIEW: 'chat', AGEN_LINK_CLI: 'claude' } }, async (w) => {
      await w.call();
      assert.deepEqual(w.seen[0].params, { page: 0, view: 'chat', cli: 'claude' });
    });
  });

  test('it works while the personal memory is switched off', async () => {
    await scene({ memoryOff: true, env: { AGEN_LINK_HANDOVER: 'Claude' } }, async (w) => {
      assert.ok(!w.tools.some((t) => t.name === 'agen_recall'), 'the memory is off');
      assert.equal(w.instructions, sentence('Claude'));
      assert.deepEqual(await w.call(), said(TEXT));
    });
  });

  test('switched off: no tool and no sentence, and a running session gets nothing from then on', async () => {
    await scene({ off: true, env: { AGEN_LINK_HANDOVER: 'Claude' } }, async (w) => {
      assert.equal(w.tool, undefined);
      assert.ok(!w.instructions.includes('agen_handover'));
    });
    await scene({}, async (w) => {
      w.switchOff();
      assert.deepEqual(await w.call(), said(NOTHING));
      assert.equal(w.seen.length, 0, 'the Editor is not asked');
    });
  });

  test("Unity's refusal is a sentence, not a failed step", async () => {
    await scene({ answer: () => 'This request is for another project.' }, async (w) => {
      assert.deepEqual(await w.call(), said('This request is for another project. Go on without it.'));
      assert.equal(w.seen.length, 1);
    });
  });

  test('without an Editor, or when it goes quiet, the AI is told to go on', async () => {
    await scene({ token: false }, async (w) => {
      assert.deepEqual(await w.call(), said(NOT_NOW));
      assert.equal(w.seen.length, 0, 'nothing is sent to whoever holds that port');
    });
    await scene({ answer: () => undefined }, async (w) => assert.deepEqual(await w.call(), said(NOT_NOW)));
    await scene({ answer: () => ({}) }, async (w) => assert.deepEqual(await w.call(), said(NOT_NOW)));
  });

  // Unity answers on its main thread, which may be busy for up to 12 seconds. Whoever hangs up before that is not told, and Unity
  // thinks he is.
  test('it waits for a busy Editor', async () => {
    const answer = async () => { await new Promise((r) => setTimeout(r, 9000)); return { text: TEXT }; };
    await scene({ answer }, async (w) => assert.deepEqual(await w.call(), said(TEXT)));
  });

  test('a token that the Editor replaced in between is read again, once', async () => {
    let w2, fresh;
    const answer = (request, nth) => {
      if (nth === 1) { fresh = w2.newToken(); return 'This request may not read the earlier work.'; }
      return { text: TEXT };
    };
    await scene({ answer }, async (w) => {
      w2 = w;
      assert.deepEqual(await w.call(), said(TEXT));
      assert.deepEqual(w.seen.map((r) => r.token), [w.secret, fresh]);
    });
    await scene({ answer: () => 'This request may not read the earlier work.' }, async (w) => {
      assert.deepEqual(await w.call(), said('This request may not read the earlier work. Go on without it.'));
      assert.equal(w.seen.length, 2, 'never a third time');
    });
  });
});
