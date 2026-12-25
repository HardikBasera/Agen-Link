const assert = require('node:assert');
const test = require('node:test');
const fs = require('node:fs');
const net = require('node:net');
const os = require('node:os');
const path = require('node:path');
const { spawn } = require('node:child_process');
const { encode, Decoder, T } = require('../protocol');
const { ChatSession, friendly } = require('../chat/session');

const cwd = fs.mkdtempSync(path.join(os.tmpdir(), 'agen-session-'));
const hosts = [];
test.after(async () => {
  await Promise.all(hosts.map((h) => new Promise((r) => { if (h.exitCode !== null) r(); h.once('exit', r); h.kill(); })));
  for (let i = 0; i < 50; i++) { // Windows keeps the folder locked until the last child has gone
    try { fs.rmSync(cwd, { recursive: true, force: true }); return; } catch (_) { await new Promise((r) => setTimeout(r, 100)); }
  }
});
let count = 0;

async function host({ loggedIn = true, env = {}, config = {}, state = {} } = {}) {
  const file = path.join(cwd, `state${++count}.json`);
  fs.writeFileSync(file, JSON.stringify({ loggedIn, email: loggedIn ? 'me@example.test' : '', ...state }));
  const child = spawn(process.execPath, [path.join(__dirname, '..', 'chat.js')], {
    env: { ...process.env, FAKE_STATE: file, ...env, UBCHAT_TOKEN: 'secret', UBCHAT_CONFIG: JSON.stringify({ exe: process.execPath, exeArgs: [path.join(__dirname, '..', 'fixtures', 'fake-claude.js')], cwd, ...config }) },
  });
  hosts.push(child);
  const port = await new Promise((r) => child.stdout.on('data', (d) => { const m = /UBCHAT_PORT=(\d+)/.exec(d); if (m) r(Number(m[1])); }));
  return { port, state: () => JSON.parse(fs.readFileSync(file, 'utf8')) };
}
/** A tiny copy of what Unity does: apply events to a model. */
function connect(port, token = 'secret') {
  const c = { items: [], session: {}, rejected: null, closed: false, deltas: 0, lost: [], cleared: [] };
  const sock = net.connect(port, '127.0.0.1'), dec = new Decoder();
  const waiters = [];
  sock.on('connect', () => sock.write(encode(T.AUTH, Buffer.from(token))));
  sock.on('error', () => {});
  sock.on('close', () => { c.closed = true; check(); });
  sock.on('data', (b) => {
    for (const f of dec.push(b)) {
      const e = JSON.parse(f.payload.toString());
      if (e.t === 'snapshot') { c.items = e.items; c.session = e.session; c.lost.push(!!e.lost); }
      else if (e.t === 'session') c.session = e.session;
      else if (e.t === 'clear') { c.last = c.items[c.items.length - 1]; c.items = []; c.cleared.push(e.why); }
      else if (e.t === 'rejected') c.rejected = e;
      else if (e.t === 'delta') { c.deltas++; c.items.find((x) => x.id === e.id).text += e.text; }
      else if (e.t === 'item') { const i = c.items.findIndex((x) => x.id === e.item.id); if (i < 0) c.items.push(e.item); else c.items[i] = e.item; }
    }
    check();
  });
  const check = () => { for (const w of [...waiters]) if (w.when()) { waiters.splice(waiters.indexOf(w), 1); clearTimeout(w.timer); w.resolve(); } };
  c.until = (when, what) => new Promise((resolve, reject) => {
    if (when()) { resolve(); return; }
    waiters.push({ when, resolve, timer: setTimeout(() => reject(new Error(`timed out waiting for ${what || when}: ${JSON.stringify(c.session.phase)} ${JSON.stringify(c.items)}`)), 9000) });
  });
  c.phase = (p) => c.until(() => c.session.phase === p, p);
  c.cmd = (o) => sock.write(encode(T.CHAT_CMD, Buffer.from(JSON.stringify(o))));
  c.say = (text, attachments) => c.cmd({ t: 'send', text, attachments });
  c.kinds = () => c.items.map((i) => i.kind);
  c.find = (kind) => c.items.filter((i) => i.kind === kind);
  c.close = () => sock.destroy();
  return c;
}
async function ready(o) { const h = await host(o), c = connect(h.port); await c.phase('ready'); return { h, c }; }
const ended = (c, n = 1) => c.until(() => c.find('turn').length === n && c.session.phase !== 'working', 'turn end');

test('a reply streams in, and the account and current models are reported', async () => {
  const { c } = await ready();
  assert.equal(c.session.account.email, 'me@example.test');
  assert.deepEqual(c.session.models.map((m) => m.id), ['default']);
  c.say('hi'); await ended(c);
  assert.ok(c.deltas > 0);
  assert.deepEqual(c.kinds(), ['user', 'text', 'turn']);
  assert.equal(c.items[1].text, 'Hello there friend');
  assert.equal(c.session.title, 'hi');
});
test('scene edits go ahead without asking, merge into one step, and are listed as changes', async () => {
  const { c } = await ready();
  c.say('create'); await ended(c);
  assert.deepEqual(c.kinds(), ['user', 'step', 'text', 'changes', 'turn']);
  assert.deepEqual([c.items[1].label, c.items[1].status], ['Created 3 objects', 'ok']);
  assert.deepEqual(c.items[3].objects.map((o) => o.name), ['A', 'B', 'C']);
});
test('an open approval survives a recompile and still works', async () => {
  const { h, c } = await ready();
  c.say('write'); await c.phase('waiting');
  c.close();
  const again = connect(h.port); await again.phase('waiting');
  const card = again.find('ask')[0];
  assert.deepEqual([card.title, card.status], ['Create One.cs?', 'open']);
  again.cmd({ t: 'answer', id: card.id, allow: true });
  await again.until(() => again.find('ask').length === 2, 'second card');
  again.cmd({ t: 'answer', id: again.find('ask')[1].id, allow: true }); await ended(again);
  assert.deepEqual(again.find('changes')[0].files.map((f) => f.verb), ['Created', 'Created']);
});
test('allow for this chat stops asking about files', async () => {
  const { c } = await ready();
  c.say('write'); await c.phase('waiting');
  c.cmd({ t: 'answer', id: c.find('ask')[0].id, allow: true, forChat: true }); await ended(c);
  assert.equal(c.find('ask').length, 1);
});
test('saying no writes nothing and lists no changes', async () => {
  const { c } = await ready();
  c.say('write'); await c.phase('waiting');
  c.cmd({ t: 'answer', id: c.find('ask')[0].id, allow: false }); await ended(c);
  assert.equal(c.find('ask')[0].status, 'denied'); assert.equal(c.find('step')[0].status, 'fail'); assert.equal(c.find('changes').length, 0);
});
test('stop works mid-reply and while an approval is open, and the chat carries on', async () => {
  const { c } = await ready();
  c.say('slow'); await c.until(() => c.find('text').length === 1, 'text');
  c.cmd({ t: 'stop' }); await ended(c); assert.equal(c.find('turn')[0].status, 'stopped');
  c.say('write'); await c.phase('waiting');
  c.cmd({ t: 'stop' }); await ended(c, 2); assert.equal(c.find('ask')[0].status, 'closed', 'the user never said no');
  await c.phase('ready'); c.say('hi'); await ended(c, 3); assert.equal(c.find('turn')[2].status, 'ok');
});
test('new chat during an approval clears everything', async () => {
  const { c } = await ready();
  c.say('write'); await c.phase('waiting');
  c.cmd({ t: 'newChat' }); await c.until(() => c.items.length === 0 && c.session.phase === 'ready', 'fresh chat');
  assert.equal(c.session.title, '');
});
test('a crash is reported, and restart continues the same conversation', async () => {
  const { h, c } = await ready();
  c.say('hi'); await ended(c);
  c.say('crash'); await c.phase('error'); assert.equal(c.find('turn')[1].status, 'error');
  c.cmd({ t: 'restart' }); await c.phase('ready');
  const { args } = h.state(); assert.equal(args[args.indexOf('--resume') + 1], 'sess-1');
  assert.equal(c.find('user').length, 2);
});
test('pause stops the program and restart continues the same conversation', async () => {
  const { h, c } = await ready();
  c.say('hi'); await ended(c);
  c.say('slow'); await c.until(() => c.find('text').length === 2, 'second reply');
  const { pid } = h.state();
  c.cmd({ t: 'pause' }); await c.phase('paused');
  for (let i = 0; ; i++) { // the program has ended
    try { process.kill(pid, 0); } catch (_) { break; }
    assert.ok(i < 100, 'the program is still running');
    await new Promise((r) => setTimeout(r, 50));
  }
  assert.deepEqual(c.find('turn').map((t) => t.status), ['ok', 'stopped']);
  c.say('are you there?'); await c.until(() => c.rejected, 'refused');
  assert.match(c.rejected.message, /paused/);
  assert.equal(c.find('user').length, 2);
  c.cmd({ t: 'restart' }); await c.phase('ready');
  const { args } = h.state(); assert.equal(args[args.indexOf('--resume') + 1], 'sess-1');
  c.say('hi'); await ended(c, 3);
  assert.equal(c.find('user').length, 3);
});
test('a new helper continues the conversation it is given', async () => {
  // Unity starts a new helper after an Agen-Link update and hands it the conversation the old one had.
  const rpc = { exeArgs: [path.join(__dirname, '..', 'fixtures', 'fake-rpc.js')], home: path.join(cwd, 'agy-home'), mcp: { command: 'node', args: ['x.js'], env: {} } };
  for (const [cli, extra] of [['claude', {}], ['codex', rpc], ['antigravity', rpc]]) {
    const { h, c } = await ready({ config: { cli, resume: 'old-chat', ...extra } });
    const { args, resumed } = h.state();
    if (cli === 'claude') assert.equal(args[args.indexOf('--resume') + 1], 'old-chat');
    else assert.equal(resumed, 'old-chat', cli);
    assert.equal(c.session.conversation, 'old-chat', cli); // so the next update can hand it on again
    c.close();
  }
});

const rpcConfig = () => ({ exeArgs: [path.join(__dirname, '..', 'fixtures', 'fake-rpc.js')], home: path.join(cwd, 'agy-home'), mcp: { command: 'node', args: ['x.js'], env: {} } });
/** What Unity does when it moves to an updated helper: writes the items it shows to a file in a fresh folder. */
function restoreFile(content) {
  const dir = fs.mkdtempSync(path.join(cwd, 'restore-')), file = path.join(dir, 'items.json');
  if (content !== undefined) fs.writeFileSync(file, content);
  return { dir, file };
}
const number = (id) => Number(id.slice(1));
test('a chat that comes back is not lost when the program fails its first start, or when nobody is signed in', async () => {
  for (const [cli, extra] of [['claude', {}], ['codex', rpcConfig()], ['antigravity', rpcConfig()]]) {
    const h = await host({ config: { cli, resume: 'old-chat', ...extra }, state: { failStarts: 1 } }), c = connect(h.port);
    await c.phase('error');
    assert.equal(c.session.conversation, 'old-chat', cli); // by this id Unity keeps the chat when another AI is chosen now
    c.cmd({ t: 'restart' }); await c.phase('ready');
    const { args, resumed } = h.state();
    assert.equal(cli === 'claude' ? args[args.indexOf('--resume') + 1] : resumed, 'old-chat', cli);
    assert.ok(!c.lost.includes(true), cli);
    c.close();
  }
  for (const [cli, extra] of [['claude', {}], ['codex', rpcConfig()]]) {
    const h = await host({ loggedIn: false, config: { cli, resume: 'old-chat', ...extra } }), c = connect(h.port);
    await c.phase('signedOut');
    assert.equal(c.session.conversation, 'old-chat', cli);
    c.close();
  }
});
test('what Gemini says about its own settings while a chat comes back does not replace the chosen effort', async () => {
  const { h, c } = await ready({ config: { cli: 'antigravity', resume: 'old-chat', model: 'gem', effort: 'high', ...rpcConfig() }, state: { tellsOptions: true } });
  assert.equal(c.session.effort, 'high'); assert.equal(h.state().thought_level, 'high');
  c.close();
});
test('a card for anything but a file names what exactly it was about', async () => {
  for (const [text, extra, act] of [['write', {}, /^undefined$/], ['cube then delete', { cli: 'codex', ...rpcConfig() }, /^[0-9a-f]{16}$/]]) {
    const { c } = await ready({ config: extra });
    c.say(text); await c.phase('waiting');
    assert.match(String(c.find('ask')[0].act), act);
    c.close();
  }
});
test('signing out ends the reply that is running before the chat is cleared', async () => {
  for (const [cli, extra] of [['claude', {}], ['codex', rpcConfig()], ['antigravity', rpcConfig()]]) {
    const { c } = await ready({ config: { cli, ...extra } });
    c.say('slow'); await c.until(() => c.find('text').length === 1, 'text');
    c.cmd({ t: 'signOut' }); await c.until(() => c.cleared.length === 1, 'clear');
    assert.deepEqual([c.last.kind, c.last.status], ['turn', 'stopped'], cli); // else the record says "still working on it" for good
    c.close();
  }
});
test('the items on screen, their ids and the undo card survive a move to a new helper', async () => {
  for (const [cli, extra] of [['claude', {}], ['codex', rpcConfig()], ['antigravity', rpcConfig()]]) {
    const { c: old } = await ready({ config: { cli, ...extra } });
    if (cli === 'claude') old.say('create');
    else { old.say('cube then delete'); await old.phase('waiting'); old.cmd({ t: 'answer', id: old.find('ask')[0].id, allow: true }); }
    await ended(old);
    assert.equal(old.find('changes').length, 1, cli);
    const shown = JSON.parse(JSON.stringify(old.items)), conversation = old.session.conversation;
    old.close();

    const { dir, file } = restoreFile(JSON.stringify(shown));
    const { c } = await ready({ config: { cli, resume: conversation, restore: file, ...extra } });
    assert.deepEqual(c.items, shown, cli); // already in the first snapshot, so Unity keeps its undo state
    assert.equal(c.session.conversation, conversation, cli);
    assert.equal(c.session.title, old.session.title, cli);
    assert.ok(!fs.existsSync(file) && !fs.existsSync(dir), cli + ': the file is deleted once read');
    c.say('hi'); await ended(c, 2);
    const highest = Math.max(...shown.map((i) => number(i.id)));
    assert.ok(c.items.slice(shown.length).every((i) => number(i.id) > highest), cli + ': new items are numbered after the old ones');
    assert.equal(new Set(c.items.map((i) => i.id)).size, c.items.length, cli);
    c.close();
  }
});
test('restored questions that were still open are closed, and a running step has ended', async () => {
  const { file } = restoreFile(JSON.stringify([
    { id: 'i1', kind: 'user', text: 'make it' },
    { id: 'i2', kind: 'step', key: 'k', tool: 'x', count: 1, running: 1, failed: 0, status: 'run', label: 'Making it' },
    { id: 'i3', kind: 'question', questions: [], status: 'open' },
    { id: 'i4', kind: 'ask', title: 'Delete it?', status: 'open' },
  ]));
  const { c } = await ready({ config: { resume: 'old-chat', restore: file } });
  assert.deepEqual(c.items.map((i) => i.status), [undefined, 'fail', 'closed', 'closed']);
  assert.equal(c.items[1].running, 0);
  assert.equal(c.session.phase, 'ready');
  c.close();
});
test('a missing, damaged or too large restore file starts without the old items and says so once', async () => {
  for (const content of [undefined, '[{"id":"i1", "kind": "us', ' '.repeat(20 * 1024 * 1024 + 1)]) {
    const { dir, file } = restoreFile(content);
    const { c } = await ready({ config: { resume: 'old-chat', restore: file } });
    assert.deepEqual(c.items.map((i) => [i.kind, i.status]), [['turn', 'note']]);
    assert.match(c.items[0].message, /earlier messages/);
    assert.ok(!fs.existsSync(file) && !fs.existsSync(dir), 'the file is deleted');
    c.close();
  }
});
test('a CLI that dies while stopping does not take the next reply down with it', async () => {
  const { c } = await ready({ config: { stopTimeout: 1200 } });
  c.say('slow stopcrash'); await c.until(() => c.find('text').length === 1, 'text');
  c.cmd({ t: 'stop' }); await c.phase('error');
  c.cmd({ t: 'restart' }); await c.phase('ready');
  c.say('slow'); await c.phase('working');
  await new Promise((r) => setTimeout(r, 1800));
  assert.equal(c.session.phase, 'working'); assert.equal(c.find('turn').length, 1);
});
test('restarting in the middle of a reply closes that reply', async () => {
  const { c } = await ready();
  c.say('write'); await c.phase('waiting');
  c.cmd({ t: 'restart' }); await c.phase('ready');
  assert.equal(c.find('turn')[0].status, 'error'); assert.equal(c.find('step')[0].status, 'fail'); assert.equal(c.find('ask')[0].status, 'closed');
});
test('only a click on No is a refusal: a card that a pause or the program itself closes is not', async () => {
  const { c } = await ready();
  c.say('write'); await c.phase('waiting'); c.cmd({ t: 'pause' }); await c.phase('paused'); assert.equal(c.find('ask')[0].status, 'closed');
  c.cmd({ t: 'restart' }); await c.phase('ready');
  c.say('withdraw'); await ended(c, 2); assert.equal(c.find('ask')[1].status, 'closed');
});
test('the account cannot be switched in the middle of a reply', async () => {
  const { c } = await ready();
  c.say('slow'); await c.until(() => c.find('text').length === 1, 'text');
  c.cmd({ t: 'signIn' }); await new Promise((r) => setTimeout(r, 300));
  assert.equal(c.session.phase, 'working');
});
test('split characters and stray output lines do no harm', async () => {
  const { c } = await ready();
  c.say('split'); await ended(c); assert.equal(c.find('text')[0].text, 'Héllo 🎮');
});
test('full access stops asking without an unsafe launch flag', async () => {
  const { h, c } = await ready();
  c.cmd({ t: 'setMode', mode: 'full' }); await c.until(() => c.session.mode === 'full', 'full');
  c.say('write'); await ended(c); assert.equal(c.find('ask').length, 0);
  assert.ok(!h.state().args.some((a) => /dangerously|bypass/.test(a)));
});
test('full access is never restored at startup, and auto falls back to ask if unsupported', async () => {
  assert.equal((await ready({ config: { mode: 'full' } })).c.session.mode, 'ask');
  assert.equal((await ready({ config: { mode: 'auto' } })).c.session.mode, 'auto');
  const { h, c } = await ready({ config: { mode: 'auto' }, env: { FAKE_NO_AUTO: '1' } });
  assert.equal(c.session.mode, 'ask'); assert.equal(h.state().set_permission_mode, 'default');
});
test('model and effort changes reach the CLI', async () => {
  const { h, c } = await ready();
  c.cmd({ t: 'setModel', model: 'opus' }); c.cmd({ t: 'setEffort', effort: 'low' });
  c.say('hi'); await ended(c);
  assert.equal(h.state().set_model, 'opus'); assert.deepEqual(h.state().apply_flag_settings, { effortLevel: 'low' });
});
test('ask mode makes the CLI ask about every command, and only ask mode', async () => {
  const { h, c } = await ready();
  assert.deepEqual(h.state().apply_flag_settings.permissions.ask, ['Bash', 'PowerShell']);
  c.cmd({ t: 'setMode', mode: 'auto' }); c.say('hi'); await ended(c);
  assert.deepEqual(h.state().apply_flag_settings.permissions.ask, []);
});
test('a question card passes the answer back', async () => {
  const { c } = await ready();
  c.say('question'); await c.phase('waiting');
  c.cmd({ t: 'reply', id: c.find('question')[0].id, answers: { 'Which colour?': 'Blue' } }); await ended(c);
  assert.equal(c.find('text')[0].text, 'You chose Blue');
});
test('the AI is told when its changes were undone, without it showing in the chat', async () => {
  const { h, c } = await ready();
  c.cmd({ t: 'send', text: 'hi', news: 'Undone.' }); await ended(c);
  // Behind the user's words it would break their @file and /command, so it goes as a message of its own that starts no reply.
  assert.deepEqual(h.state().held, [[{ type: 'text', text: '[From Agen-Link] Undone.' }]]);
  assert.deepEqual(h.state().lastContent, [{ type: 'text', text: 'hi' }]);
  assert.deepEqual(c.kinds(), ['user', 'text', 'turn']); assert.equal(c.find('user')[0].text, 'hi'); assert.equal(c.find('turn')[0].status, 'ok');
});

test('an undo note waits when its message is refused, because Unity says it only once', async () => {
  const { h, c } = await ready();
  c.cmd({ t: 'send', text: 'look', attachments: [{ kind: 'file', name: 'x.txt', path: 'gone.txt' }], news: 'Undone.' });
  await c.until(() => c.rejected, 'rejection'); assert.equal(h.state().held, undefined);
  c.say('hi'); await ended(c); assert.deepEqual(h.state().held, [[{ type: 'text', text: '[From Agen-Link] Undone.' }]]);
  c.say('hi'); await ended(c, 2); assert.equal(h.state().held.length, 1, 'once');
});

const HAND = '[Handover from Agen-Link]\n> user: make a door\n[End of the handover]';
test('a handover reaches Claude as a message of its own, shows behind the words, and does not end the reply', async () => {
  const { h, c } = await ready();
  c.cmd({ t: 'send', text: 'look at @Assets/One.cs', handover: { from: 'ChatGPT', text: HAND }, news: 'Undone.' }); await ended(c);
  assert.deepEqual(h.state().held, [[{ type: 'text', text: '[From Agen-Link] Undone.\n\n' + HAND }]]); // both at once
  assert.ok(h.state().heldFirst, 'before the user\'s words');
  assert.deepEqual(h.state().lastContent, [{ type: 'text', text: 'look at @Assets/One.cs' }]);
  assert.deepEqual(c.kinds(), ['user', 'handover', 'text', 'turn']);
  const { id, ...given } = c.items[1];
  assert.deepEqual(given, { kind: 'handover', from: 'ChatGPT', text: HAND, way: 'held' });
  assert.equal(c.find('turn')[0].status, 'ok');
  c.say('hi'); await ended(c, 2);
  assert.equal(h.state().held.length, 1); assert.equal(c.find('handover').length, 1); // once
});
test('a Claude that does not know held messages gets it behind the words', async () => {
  for (const [version, way] of [['2.1.109', 'behind'], ['2.1.110', 'held'], ['', 'behind']]) {
    const { h, c } = await ready({ env: { FAKE_OLD: '1' }, state: { version } });
    for (let i = 0; h.state().askedVersion !== 1; i++) { assert.ok(i < 100, 'not asked for its version'); await new Promise((r) => setTimeout(r, 50)); }
    await new Promise((r) => setTimeout(r, 300)); // its answer
    c.cmd({ t: 'send', text: 'hi', handover: { from: 'Gemini', text: HAND } }); await ended(c);
    assert.equal(c.find('handover')[0].way, way, version);
    assert.equal(h.state().lastContent.length, way === 'behind' ? 2 : 1, version);
    if (way === 'behind') assert.equal(h.state().lastContent[1].text, HAND);
    assert.equal(c.find('turn')[0].status, 'ok', version);
    assert.equal(h.state().askedVersion, 1);
    c.close();
  }
  const { h, c } = await ready({ state: { version: '2.1.110' } }); // named in its first answer: no question
  c.cmd({ t: 'send', text: 'hi', handover: { from: 'Gemini', text: HAND } }); await ended(c);
  assert.equal(c.find('handover')[0].way, 'held'); assert.equal(h.state().askedVersion, undefined);
});
test('only the empty result of the held message is skipped, not one of the user\'s own', () => {
  const s = new ChatSession({ cwd, exe: process.execPath }, () => {});
  const begin = () => { s.turn = { user: 'i1', at: Date.now(), changes: { objects: [], files: [] }, open: [] }; s.held = 'u1'; };
  const empty = { type: 'result', is_error: false, num_turns: 0, result: '' };
  begin(); s.onMessage(empty); assert.ok(s.turn, 'the held one, without a name'); s.onMessage(empty); assert.equal(s.turn, null, 'only once');
  begin(); s.onMessage({ ...empty, user_message_uuid: 'u1' }); assert.ok(s.turn, 'the held one, by its name');
  begin(); s.onMessage({ ...empty, user_message_uuid: 'u2' }); assert.equal(s.turn, null, 'another one');
  begin(); s.onMessage({ ...empty, result: 'Compacted.' }); assert.equal(s.turn, null, 'a command that asked nothing');
  begin(); s.onMessage({ type: 'assistant', message: { content: [{ type: 'text', text: 'Hi' }] } }); s.onMessage({ ...empty, num_turns: 1 }); assert.equal(s.turn, null);
  assert.equal(s.held, null, 'forgotten when the reply begins');
});
test('a stop that only met the held message is sent again for the user\'s own', () => {
  const s = new ChatSession({ cwd, exe: process.execPath }, () => {}), sent = [];
  s.child = { stdin: { write: (line) => sent.push(JSON.parse(line).request.subtype), end() {} }, kill() {} };
  s.turn = { user: 'i1', at: Date.now(), changes: { objects: [], files: [] }, open: [] }; s.held = 'u1';
  s.stop(); assert.deepEqual(sent, ['interrupt']);
  const empty = { type: 'result', is_error: false, num_turns: 0, result: '' };
  s.onMessage({ ...empty, user_message_uuid: 'u1' }); // Claude had not come to the user's words yet
  assert.deepEqual(sent, ['interrupt', 'interrupt']); assert.ok(s.turn, 'it goes on until Claude says that it stopped');
  s.onMessage({ ...empty, user_message_uuid: 'u2' }); assert.equal(s.turn, null); assert.equal(s.items[s.items.length - 1].status, 'stopped');
  assert.deepEqual(sent, ['interrupt', 'interrupt']);
  s.resetRun(); // its timers
});
test('a message that is refused leaves no trace of the handover', async () => {
  const { h, c } = await ready();
  c.cmd({ t: 'send', text: 'look', attachments: [{ kind: 'file', name: 'x.txt', path: 'gone.txt' }], handover: { from: 'ChatGPT', text: HAND } });
  await c.until(() => c.rejected, 'rejection');
  assert.equal(c.items.length, 0); assert.equal(h.state().held, undefined);
  for (const handover of [null, { from: 'ChatGPT', text: ' ' }, { from: 'ChatGPT' }]) { c.cmd({ t: 'send', text: 'hi', handover }); await ended(c, c.find('turn').length + 1); }
  assert.equal(c.find('handover').length, 0); assert.equal(h.state().held, undefined);
});
test('how a reply ended: a limit with its end, no connection, signed out, stopped', async () => {
  const resetsAt = Math.floor(Date.now() / 1000) + 5000;
  const { c } = await ready({ state: { resetsAt } });
  c.say('limit'); await ended(c);
  const [limit] = c.find('turn');
  assert.deepEqual([limit.status, limit.why, limit.until], ['error', 'limit', new Date(resetsAt * 1000).toISOString()]);
  assert.match(limit.message, /5-hour limit/);
  assert.equal(c.find('text').length, 0, 'the program\'s sentence is not shown as a reply too');
  c.say('noserver'); await ended(c, 2); assert.equal(c.find('turn')[1].why, 'offline'); assert.match(c.find('turn')[1].message, /can't be reached/);
  c.say('slow'); await c.until(() => c.find('text').length === 1, 'text'); c.cmd({ t: 'stop' }); await ended(c, 3); assert.equal(c.find('turn')[2].why, 'stopped');
  c.say('hi'); await ended(c, 4); assert.equal(c.find('turn')[3].why, undefined);
  c.say('limit'); await ended(c, 5); assert.deepEqual([c.find('turn')[4].why, c.find('turn')[4].until], ['limit', limit.until], 'Claude says the time only once');
  c.say('signedout'); await c.phase('signedOut'); assert.equal(c.find('turn')[5].why, 'signin');
});
test('the programs\' own words for a lost connection, a limit and signing in', () => {
  const why = (text) => friendly(text).why;
  for (const text of ['API Error: Connection dropped (ECONNRESET). Check the gateway set in ANTHROPIC_BASE_URL, then try again.', 'API Error: Unable to connect to API (ConnectionRefused)',
    'stream disconnected before completion: error sending request', 'stream disconnected before completion: Transport error: network error: error decoding response body', 'There was a network issue connecting to the server, please try again.']) assert.equal(why(text), 'offline', text);
  for (const text of ["You've hit your 5-hour limit · resets 11:18am (Asia/Kolkata)", 'API Error: Request rejected (429) · limit', "You’ve hit your usage limit. Upgrade to Pro (https://chatgpt.com/explore/pro) or try again at 11:19 AM.",
    'You have exhausted your quota on this model.', 'You exceeded your current quota.', 'Credit balance is too low', 'stream disconnected before completion: Rate limit reached for this model. Please try again in 2s.']) assert.equal(why(text), 'limit', text);
  assert.equal(why('Not logged in · Please run /login'), 'signin');
  for (const text of ['Prompt is too long', "Codex ran out of room in the model's context window.", 'Something else',
    'stream disconnected before completion: The server had an error while processing your request. (request ID req_123)']) assert.deepEqual(friendly(text), { why: '', text }, 'the connection is fine');
});
test('a failed step keeps the first line of its error, a refused one does not', async () => {
  const { c } = await ready();
  c.say('broken'); await ended(c);
  assert.deepEqual([c.find('step')[0].status, c.find('step')[0].why], ['fail', 'File does not exist.']);
  c.say('write'); await c.phase('waiting'); c.cmd({ t: 'answer', id: c.find('ask')[0].id, allow: false }); await ended(c, 2);
  assert.deepEqual([c.find('step')[1].status, c.find('step')[1].why], ['fail', undefined]);
});
test('the steps of a plan that are left are kept with the end of the reply', async () => {
  const { c } = await ready();
  c.say('plan'); await ended(c); assert.deepEqual(c.find('turn')[0].open, ['Make it open', 'Add a sound']);
  c.say('hi'); await ended(c, 2); assert.equal(c.find('turn')[1].open, undefined);
});
test('a conversation that is gone is said, and the first snapshot after it says so once', async () => {
  const { h, c } = await ready({ config: { resume: 'gone-1' }, state: { gone: 'gone-1' } }); // Unity connects while Claude is still being asked
  await c.until(() => c.find('turn').length === 1, 'the note');
  assert.deepEqual([c.find('turn')[0].status, c.find('turn')[0].message], ['note', 'Claude lost this chat and starts without the earlier messages.']);
  assert.ok(c.lost.includes(true)); assert.equal(h.state().starts, 2);
  await c.phase('ready');
  c.close();
  const again = connect(h.port); await again.phase('ready'); assert.deepEqual(again.lost, [false], 'said once');
  again.say('hi'); await ended(again, 2); assert.equal(again.find('turn')[1].status, 'ok');
});
test('a message that Claude never took, because it was ended first, is a lost chat: said once, not in an empty chat', async () => {
  const { h, c } = await ready({ config: { stopTimeout: 300 } });
  const notes = () => c.find('turn').filter((t) => t.status === 'note').map((t) => t.message);
  const restart = async () => { const n = h.state().starts + 1; c.cmd({ t: 'restart' }); await c.until(() => h.state().starts === n && c.session.phase === 'ready', 'start ' + n); };
  await restart(); assert.deepEqual(c.items, [], 'nothing was said yet');
  c.cmd({ t: 'send', text: 'toolserver', handover: { from: 'ChatGPT', text: HAND } }); await c.until(() => c.find('handover').length === 1, 'sent');
  c.cmd({ t: 'stop' }); await c.until(() => h.state().starts === 3 && c.session.phase === 'ready', 'a new Claude');
  assert.ok(!h.state().args.includes('--resume'), 'it had not named the conversation yet');
  assert.deepEqual(notes(), ['Claude lost this chat and starts without the earlier messages.']);
  assert.deepEqual([c.kinds(), c.lost], [['user', 'handover', 'turn', 'turn'], [false, true]]);
  await restart(); assert.equal(notes().length, 1, 'said once');
  c.say('hi'); await ended(c, 3); await restart(); assert.equal(notes().length, 1, 'this one goes on');
  c.cmd({ t: 'newChat' }); await c.until(() => c.items.length === 0 && c.session.phase === 'ready', 'fresh chat'); await restart(); assert.deepEqual(c.items, []);
});
test('a chat that came back without its messages is called lost too when it is gone, and once', async () => {
  const { h, c } = await ready({ config: { resume: 'gone-1', restore: restoreFile('[{"id":').file }, state: { gone: 'gone-1' } });
  const lost = () => c.find('turn').filter((t) => /lost this chat/.test(t.message)).length;
  await c.until(() => lost() === 1, 'the note'); await c.phase('ready');
  const n = h.state().starts + 1; c.cmd({ t: 'restart' }); await c.until(() => h.state().starts === n && c.session.phase === 'ready', 'start ' + n);
  assert.equal(lost(), 1);
});
test('why the chat was emptied', async () => {
  const { c } = await ready();
  c.say('hi'); await ended(c);
  c.cmd({ t: 'newChat' }); await c.until(() => c.items.length === 0 && c.session.phase === 'ready', 'fresh chat'); assert.deepEqual(c.cleared, ['new']);
  c.cmd({ t: 'signOut' }); await c.phase('signedOut'); assert.deepEqual(c.cleared, ['new', 'account']);
  c.cmd({ t: 'signIn' }); await c.until(() => c.session.login && c.session.login.url, 'link'); c.cmd({ t: 'signInCode', code: 'good' }); await c.phase('ready');
  assert.deepEqual(c.cleared, ['new', 'account', 'account']);
});
test('a bad attachment is refused and the message is handed back', async () => {
  const { c } = await ready();
  c.say('look', [{ kind: 'file', name: 'x.txt', path: 'gone.txt' }]); await c.until(() => c.rejected, 'rejection');
  assert.equal(c.rejected.text, 'look'); assert.match(c.rejected.message, /no longer there/); assert.equal(c.items.length, 0);
});
test('sign out, then sign in as someone else, including a wrong code', async () => {
  const { h, c } = await ready();
  c.say('hi'); await ended(c);
  c.cmd({ t: 'signOut' }); await c.phase('signedOut'); assert.equal(c.items.length, 0); assert.equal(h.state().loggedIn, false);
  c.cmd({ t: 'signIn' }); await c.until(() => c.session.login && c.session.login.url, 'link'); assert.equal(c.session.login.url, 'https://example.test/oauth?x=1');
  c.cmd({ t: 'signInCode', code: 'bad' }); await c.phase('signedOut'); assert.match(c.session.error, /didn't finish/);
  c.cmd({ t: 'signIn', email: 'other@example.test' }); await c.until(() => c.session.login && c.session.login.url, 'link');
  c.cmd({ t: 'signInCode', code: 'good' }); await c.phase('ready'); assert.equal(c.session.account.email, 'other@example.test');
});
test('cancelling a switch keeps the current account and chat', async () => {
  const { c } = await ready();
  c.say('hi'); await ended(c);
  c.cmd({ t: 'signIn' }); await c.phase('signingIn'); c.cmd({ t: 'cancelSignIn' }); await c.phase('ready');
  assert.equal(c.session.account.email, 'me@example.test'); assert.equal(c.items.length, 3);
});
test('starting signed out, or being signed out mid-chat, asks to sign in', async () => {
  const c = connect((await host({ loggedIn: false })).port); await c.phase('signedOut');
  const b = (await ready()).c; b.say('signedout'); await b.phase('signedOut');
});
test('a wrong token gets nothing', async () => {
  const c = connect((await host()).port, 'wrong'); await c.until(() => c.closed, 'close'); assert.deepEqual(c.session, {});
});
