// Codex and Antigravity must behave like Claude does in the chat: same cards, same rules.
const assert = require('node:assert');
const test = require('node:test');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { CodexSession, unwrap } = require('../chat/codex');
const { AntigravitySession, read } = require('../chat/antigravity');
const { decide } = require('../chat/policy');

process.env.AGEN_LINK_NO_BROWSER = '1';
const root = fs.mkdtempSync(path.join(os.tmpdir(), 'agen-others-'));
const open = [];
test.after(async () => {
  for (const s of open) s.kill();
  for (let i = 0; i < 50; i++) { try { fs.rmSync(root, { recursive: true, force: true }); return; } catch (_) { await new Promise((r) => setTimeout(r, 100)); } }
});
let count = 0;
/** Resolves once the process has ended; the stand-ins record their own id. */
async function gone(pid) {
  for (let i = 0; i < 100; i++) { try { process.kill(pid, 0); } catch (_) { return; } await new Promise((r) => setTimeout(r, 50)); }
  assert.fail(`process ${pid} is still running`);
}
const CLIS = { codex: CodexSession, antigravity: AntigravitySession };

async function chat(cli, { mode = 'ask', loggedIn = true, state = {}, wait = true, ...config } = {}) {
  const cwd = path.join(root, 'p' + ++count), file = path.join(root, `s${count}.json`);
  fs.mkdirSync(cwd);
  fs.writeFileSync(file, JSON.stringify({ loggedIn, email: 'me@example.test', ...state }));
  process.env.FAKE_STATE = file; // read once by each stand-in as it starts; tests run one at a time
  const s = new CLIS[cli]({ cli, name: cli, exe: process.execPath, exeArgs: [path.join(__dirname, '..', 'fixtures', 'fake-rpc.js')], cwd, home: path.join(root, 'home' + count), mcp: { command: 'node', args: ['x.js'], env: { AGEN_LINK_PORT: '1' } }, mode, ...config }, (e) => { if (e.t === 'rejected') c.rejected = e; if (e.t === 'snapshot') c.lost.push(!!e.lost); if (e.t === 'clear') c.cleared.push(e.why); check(); });
  const waiters = [];
  const check = () => { for (const w of [...waiters]) if (w.when()) { waiters.splice(waiters.indexOf(w), 1); clearTimeout(w.timer); w.resolve(); } };
  open.push(s);
  const c = { s, cwd, lost: [], cleared: [], state: () => JSON.parse(fs.readFileSync(file, 'utf8')), find: (k) => s.items.filter((i) => i.kind === k) };
  c.until = (when, what) => new Promise((resolve, reject) => { if (when()) resolve(); else waiters.push({ when, resolve, timer: setTimeout(() => reject(new Error(`timed out: ${what} ${s.session.phase} ${JSON.stringify(s.items)} ${fs.readFileSync(file, 'utf8')}`)), 9000) }); });
  c.phase = (p) => c.until(() => s.session.phase === p, p);
  c.say = (text, attachments) => s.handle({ t: 'send', text, attachments });
  c.answer = (allow, forChat) => s.handle({ t: 'answer', id: c.find('ask').find((a) => a.status === 'open').id, allow, forChat });
  c.ended = (k = 1) => c.until(() => c.find('turn').length === k && s.session.phase === 'ready', 'turn end');
  s.start();
  if (wait) await c.phase('ready');
  return c;
}

const HAND = '[Handover from Agen-Link]\n> user: make a door\n[End of the handover]';
for (const cli of Object.keys(CLIS)) {
  test(`${cli}: a reply streams in, and nothing but the reply is shown`, async () => {
    const c = await chat(cli);
    c.say('hi'); await c.ended();
    assert.deepEqual(c.s.items.map((i) => i.kind), ['user', 'text', 'turn']);
    assert.equal(c.find('text')[0].text.trim(), 'Hello there friend');
    assert.ok(c.s.session.models.length > 0 && c.s.session.models.some((m) => m.id === c.s.session.model));
  });
  test(`${cli}: scene edits go ahead, deleting asks, and the changes are listed`, async () => {
    const c = await chat(cli);
    c.say('cube then delete'); await c.phase('waiting');
    assert.equal(c.find('ask').length, 1);
    assert.equal(c.find('ask')[0].title, 'Delete Cube?');
    c.answer(true); await c.ended();
    assert.deepEqual(c.find('step').map((x) => [x.status, x.label]), [['ok', 'Created an object'], ['ok', 'Deleted objects']]);
    assert.equal(c.find('changes')[0].objects[0].name, 'Cube');
    await c.until(() => c.s.session.unity === 'ok', 'connected to Unity'); // reported on its own, so it may come last
  });
  test(`${cli}: another server's tool with the same name still asks`, async () => {
    const c = await chat(cli);
    c.say('cube from a stranger'); await c.phase('waiting');
    assert.match(c.find('ask')[0].title, /^Use other/);
  });
  test(`${cli}: files ask, no means no, and allow for this chat is remembered`, async () => {
    const c = await chat(cli), hi = path.join(c.cwd, 'hi.txt');
    c.say('write'); await c.phase('waiting');
    assert.equal(c.find('ask')[0].title, 'Create hi.txt?');
    assert.match(c.find('ask')[0].code, /hi/);
    c.answer(false); await c.ended();
    assert.equal(c.find('ask')[0].status, 'denied');
    assert.ok(!fs.existsSync(hi));
    assert.equal(c.find('changes').length, 0);
    assert.equal(c.find('step')[0].status, 'fail');
    c.say('write'); await c.phase('waiting'); c.answer(true, true); await c.ended(2);
    assert.ok(fs.existsSync(hi));
    c.say('write'); await c.ended(3); // did not ask
    c.say('write outside'); await c.phase('waiting');
    assert.match(c.find('ask').pop().detail, /outside your project/);
    c.answer(false); await c.ended(4);
  });
  test(`${cli}: commands always ask, showing the command itself`, async () => {
    const c = await chat(cli);
    c.say('command'); await c.phase('waiting');
    assert.equal(c.find('ask')[0].code, "Set-Content b.txt 'yo'");
    c.answer(true); await c.ended();
    assert.equal(c.find('step')[0].label, 'Ran a command');
  });
  test(`${cli}: approve for me does ordinary edits but still asks about commands and other folders`, async () => {
    const c = await chat(cli, { mode: 'auto' });
    c.say('write cube delete'); await c.ended();
    assert.equal(c.find('ask').length, 0);
    c.say('command'); await c.phase('waiting'); c.answer(false); await c.ended(2);
    c.say('write outside'); await c.phase('waiting'); c.answer(false); await c.ended(3);
  });
  test(`${cli}: full access never asks, and is never restored at startup`, async () => {
    const c = await chat(cli, { mode: 'full' });
    assert.equal(c.s.session.mode, 'ask');
    c.s.handle({ t: 'setMode', mode: 'full' });
    c.say('write command delete'); await c.ended();
    assert.equal(c.find('ask').length, 0);
  });
  test(`${cli}: stop works mid-reply and during an approval, and the chat carries on`, async () => {
    const c = await chat(cli);
    c.say('slow'); await c.until(() => c.find('text').length === 1, 'text');
    c.s.handle({ t: 'stop' }); await c.ended();
    assert.equal(c.find('turn')[0].status, 'stopped');
    c.say('write'); await c.phase('waiting');
    c.s.handle({ t: 'stop' }); await c.ended(2);
    assert.equal(c.find('ask')[0].status, 'closed', 'the user never said no');
    c.say('hi'); await c.ended(3);
    assert.equal(c.find('turn')[2].status, 'ok');
    assert.equal(c.state().starts, 1);
  });
  test(`${cli}: a crash is reported, and restart continues the same conversation`, async () => {
    const c = await chat(cli);
    c.say('crash'); await c.phase('error');
    assert.equal(c.find('turn')[0].status, 'error');
    c.s.handle({ t: 'restart' }); await c.phase('ready');
    assert.equal(c.state().resumed, cli === 'codex' ? 'th' : 's1');
  });
  test(`${cli}: pause stops the program and restart continues the same conversation`, async () => {
    const c = await chat(cli);
    c.say('hi'); await c.ended();
    const { pid } = c.state();
    c.s.handle({ t: 'pause' }); await c.phase('paused');
    await gone(pid);
    assert.deepEqual(c.s.items.map((i) => i.kind), ['user', 'text', 'turn']);
    c.say('hi');
    assert.match(c.rejected.message, /paused/);
    assert.equal(c.find('user').length, 1);
    c.s.handle({ t: 'restart' }); await c.phase('ready');
    assert.equal(c.state().resumed, cli === 'codex' ? 'th' : 's1');
    assert.equal(c.state().starts, 2);
    c.say('hi'); await c.ended(2);
  });
  test(`${cli}: while paused, a new chat or a sign-in does not start the program`, async () => {
    const c = await chat(cli);
    c.say('hi'); await c.ended();
    c.s.handle({ t: 'pause' }); await c.phase('paused');
    for (const t of ['newChat', 'signIn', 'signInCode']) {
      c.s.set({ error: '' });
      await c.s.handle({ t, code: '123' });
      assert.equal(c.s.session.phase, 'paused', t);
      assert.match(c.s.session.error, /paused for an update/, t);
    }
    assert.equal(c.state().starts, 1, 'the program was not started again');
    assert.equal(c.find('user').length, 1, 'the conversation is still there');
    c.s.handle({ t: 'restart' }); await c.phase('ready');
    assert.equal(c.s.session.error, '');
  });
  test(`${cli}: pause cancels a sign-in that is under way`, async () => {
    const c = await chat(cli, { loggedIn: false, wait: false, state: { loginWorksOn: 2 } });
    await c.phase('signedOut');
    c.s.handle({ t: 'signIn' }); await c.phase('signingIn');
    c.s.handle({ t: 'pause' }); await c.phase('paused');
    assert.equal(c.s.login, null, 'no sign-in is left that could start the program');
    assert.equal(c.s.session.login, null);
  });
  test(`${cli}: a usage limit is passed on in its own words`, async () => {
    const c = await chat(cli);
    c.say('fails'); await c.ended();
    assert.match(c.find('turn')[0].message, /Try again/);
  });
  test(`${cli}: signed out at first, then signing in starts the chat; signing out ends it`, async () => {
    const c = await chat(cli, { loggedIn: false, wait: false, state: { loginWorksOn: 2 } }); // set up front: while the stand-in runs, only it writes its file
    await c.phase('signedOut');
    c.s.handle({ t: 'signIn' }); await c.phase('signingIn');
    c.s.handle({ t: 'cancelSignIn' }); await c.phase('signedOut');
    c.s.handle({ t: 'signIn' }); await c.phase('ready');
    c.say('hi'); await c.ended();
    c.s.handle({ t: 'signOut' }); await c.phase('signedOut');
    assert.equal(c.s.items.length, 0);
    assert.equal(c.state().loggedIn, false);
  });
  test(`${cli}: when signing out fails during a reply, the reply goes on and can be stopped`, async () => {
    const c = await chat(cli, { state: { logoutFails: true } });
    c.say('slow'); await c.phase('working');
    c.s.handle({ t: 'signOut' });
    await c.until(() => /Signing out didn't work/.test(c.s.session.error), 'the error');
    assert.equal(c.find('turn').length, 0);
    c.s.handle({ t: 'stop' }); await c.phase('ready');
    assert.equal(c.find('turn')[0].status, 'stopped');
  });
  test(`${cli}: a handover reaches it once, not as the user's words, and shows behind them`, async () => {
    const c = await chat(cli);
    c.s.handle({ t: 'send', text: 'hi', handover: { from: 'Claude', text: HAND } }); await c.ended();
    assert.deepEqual(c.s.items.map((i) => i.kind), ['user', 'handover', 'text', 'turn']);
    const { id, ...given } = c.s.items[1];
    assert.deepEqual(given, { kind: 'handover', from: 'Claude', text: HAND, way: cli === 'codex' ? 'inject' : 'resource' });
    if (cli === 'codex') {
      assert.deepEqual(c.state().injected, [{ type: 'message', role: 'user', content: [{ type: 'input_text', text: HAND }] }]);
      assert.equal(c.state().injectedAt, 0, 'before the user\'s words');
      assert.deepEqual(c.state().turn.input.map((i) => i.text), ['hi']);
    } else assert.deepEqual(c.state().turn.prompt, [{ type: 'text', text: 'hi' }, { type: 'resource', resource: { uri: 'agen-link://handover', mimeType: 'text/markdown', text: HAND } }]);
    c.say('hi'); await c.ended(2);
    assert.equal(c.find('handover').length, 1);
    assert.equal(cli === 'codex' ? c.state().injected.length : c.state().turn.prompt.length, 1);
  });
  test(`${cli}: a program that refuses the better way gets it behind the words`, async () => {
    const c = await chat(cli, { state: cli === 'codex' ? { refuseInject: true } : { noEmbed: true } });
    c.s.handle({ t: 'send', text: 'hi', handover: { from: 'Claude', text: HAND } }); await c.ended();
    assert.equal(c.find('handover')[0].way, 'behind');
    const sent = cli === 'codex' ? c.state().turn.input : c.state().turn.prompt;
    assert.deepEqual(sent.map((i) => i.text), ['hi', HAND]);
  });
  test(`${cli}: the undo note goes the same hidden way`, async () => {
    const c = await chat(cli);
    c.s.handle({ t: 'send', text: 'hi', news: 'Undone.' }); await c.ended();
    assert.deepEqual(c.s.items.map((i) => i.kind), ['user', 'text', 'turn']);
    if (cli === 'codex') assert.equal(c.state().injected[0].content[0].text, '[From Agen-Link] Undone.');
    else assert.equal(c.state().turn.prompt[1].resource.text, '[From Agen-Link] Undone.\n[End of the handover]'); // so that a reader can cut it out again
  });
  test(`${cli}: a message that is refused leaves no trace of the handover`, async () => {
    const c = await chat(cli);
    c.s.handle({ t: 'send', text: 'look', attachments: [{ kind: 'file', name: 'x.txt', path: 'gone.txt' }], handover: { from: 'Claude', text: HAND } });
    await c.until(() => c.rejected, 'rejection');
    assert.equal(c.s.items.length, 0); assert.equal(c.state().injected, undefined); assert.equal(c.state().turn, undefined);
  });
  test(`${cli}: how a reply ended: a limit, no connection, stopped`, async () => {
    const resetsAt = Math.floor(Date.now() / 1000) + 5000;
    const c = await chat(cli, { state: { resetsAt } });
    c.say('fails'); await c.ended();
    assert.equal(c.find('turn')[0].why, 'limit');
    assert.equal(c.find('turn')[0].until, cli === 'codex' ? new Date(resetsAt * 1000).toISOString() : undefined); // agy doesn't say
    c.say('noserver'); await c.ended(2);
    assert.deepEqual([c.find('turn')[1].status, c.find('turn')[1].why], ['error', 'offline']);
    c.say('slow'); await c.until(() => c.find('text').length >= 1, 'text'); c.s.handle({ t: 'stop' }); await c.ended(3);
    assert.deepEqual([c.find('turn')[2].status, c.find('turn')[2].why], ['stopped', 'stopped']);
    c.say('hi'); await c.ended(4); assert.equal(c.find('turn')[3].why, undefined);
  });
  test(`${cli}: a failed step keeps the first line of its error, a refused one does not`, async () => {
    const c = await chat(cli);
    c.say('broken'); await c.ended();
    assert.deepEqual([c.find('step')[0].status, c.find('step')[0].why], ['fail', cli === 'codex' ? 'Cannot find path gone.txt' : 'The system cannot find the file.']);
    c.say('command'); await c.phase('waiting'); c.answer(false); await c.ended(2);
    c.say('cube from a stranger'); await c.phase('waiting'); c.answer(false); await c.ended(3);
    for (const step of c.find('step').slice(1)) assert.deepEqual([step.status, step.why], ['fail', undefined], step.label);
  });
  test(`${cli}: the steps of the newest plan that are left are kept with the end of the reply`, async () => {
    const c = await chat(cli);
    c.say('plan'); await c.ended(); assert.deepEqual(c.find('turn')[0].open, ['Make it open']);
    c.say('hi'); await c.ended(2); assert.equal(c.find('turn')[1].open, undefined);
  });
  test(`${cli}: a conversation that is gone is said, with lost on one snapshot`, async () => {
    const c = await chat(cli);
    c.say('hi'); await c.ended();
    const old = c.s.sid;
    c.s.kill(); await gone(c.state().pid); // while a stand-in runs, only it writes its file
    fs.writeFileSync(process.env.FAKE_STATE, JSON.stringify({ ...c.state(), gone: old }));
    await c.s.handle({ t: 'restart' }); await c.phase('ready');
    const note = c.find('turn')[1];
    assert.deepEqual([note.status, note.message], ['note', `${cli} lost this chat and starts without the earlier messages.`]);
    assert.deepEqual(c.lost, [true]); assert.equal(c.s.snapshot().lost, undefined);
    assert.equal(c.state().resumed, undefined);
    await c.s.handle({ t: 'restart' }); await c.phase('ready');
    assert.equal(c.find('turn').length, 2, 'nothing was said since, so nothing more is lost'); assert.deepEqual(c.lost, [true]);
    c.say('hi'); await c.ended(3); assert.equal(c.find('user').length, 2, 'the messages stay on screen');
    c.s.handle({ t: 'newChat' }); await c.until(() => !c.s.items.length && c.s.session.phase === 'ready', 'new chat');
    c.s.handle({ t: 'signOut' }); await c.phase('signedOut');
    assert.deepEqual(c.cleared, ['new', 'account']);
  });
  test(`${cli}: an empty chat that is gone is not called lost`, async () => {
    const c = await chat(cli);
    c.s.kill(); await gone(c.state().pid);
    fs.writeFileSync(process.env.FAKE_STATE, JSON.stringify({ ...c.state(), gone: c.s.sid }));
    await c.s.handle({ t: 'restart' }); await c.phase('ready');
    assert.deepEqual(c.s.items, []); assert.deepEqual(c.lost, []);
    c.say('hi'); await c.ended();
  });
  test(`${cli}: pictures are sent as pictures`, async () => {
    const c = await chat(cli);
    fs.writeFileSync(path.join(c.cwd, 'a.png'), 'png');
    c.say('see', [{ name: 'a.png', kind: 'image', path: 'a.png' }]); await c.ended();
    assert.match(JSON.stringify(c.state().turn), cli === 'codex' ? /"url":"data:image\/png;base64,cG5n"/ : /"mimeType":"image\/png","data":"cG5n"/);
  });
}

test('codex: being signed in at the same moment the link arrives still starts the chat', async () => {
  const c = await chat('codex', { loggedIn: false, wait: false });
  await c.phase('signedOut');
  fs.writeFileSync(process.env.FAKE_STATE, JSON.stringify({ ...c.state(), loggedIn: true }));
  const write = c.s.write;
  c.s.write = (m) => {
    if (m.method !== 'account/login/start') return write.call(c.s, m);
    c.s.write = write;
    return setImmediate(() => { // one read can hold several messages, which are then handled back to back
      c.s.onMessage({ id: m.id, result: { type: 'chatgpt', loginId: 'l1', authUrl: 'https://example.test/login' } });
      c.s.onMessage({ method: 'account/login/completed', params: { loginId: 'an-older-one', success: false } });
      c.s.onMessage({ method: 'account/login/completed', params: { loginId: 'l1', success: true } });
    });
  };
  c.s.handle({ t: 'signIn' }); await c.phase('ready');
  assert.equal(c.s.session.error, '');
});

test('codex: our approval setting comes last, its sandbox follows the mode, and odd requests are turned down', async () => {
  const c = await chat('codex', { args: ['-c', 'mcp_servers.agenlink.default_tools_approval_mode="auto"'] });
  assert.equal(c.state().args.at(-1), 'mcp_servers.agenlink.default_tools_approval_mode="prompt"');
  assert.deepEqual([c.state().thread.approvalPolicy, c.state().thread.sandbox], ['untrusted', 'workspace-write']);
  c.say('form question'); await c.phase('waiting');
  assert.equal(c.state().form.action, 'decline');
  const q = c.find('question')[0];
  c.s.handle({ t: 'reply', id: q.id, answers: { 'Which colour?': 'Red' } }); await c.ended();
  assert.deepEqual(c.state().answers, { answers: { q1: { answers: ['Red'] } } });
  assert.equal(c.state().turn.sandboxPolicy.type, 'workspaceWrite');
  c.s.handle({ t: 'setMode', mode: 'full' }); c.say('hi'); await c.ended(2);
  assert.equal(c.state().turn.sandboxPolicy.type, 'dangerFullAccess');
  assert.equal(c.state().turn.approvalPolicy, 'untrusted');
});
// ChatGPT's own Terminal gives every message an id, and the handover tells Terminal and Chat apart by it (CodexSessions.cs).
test('codex: a message from the chat carries no id of its own', async () => {
  const c = await chat('codex');
  c.s.handle({ t: 'send', text: 'hi', handover: { from: 'Claude', text: HAND } }); await c.ended();
  assert.deepEqual(Object.keys(c.state().turn).filter((k) => /id$/i.test(k)), ['threadId']);
  assert.doesNotMatch(JSON.stringify([c.state().turn, c.state().injected]), /client_?id|message_?id/i);
});

test('codex: approve for me lets commands that only look go ahead', async () => {
  const c = await chat('codex', { mode: 'auto' });
  c.say('look'); await c.ended();
  assert.equal(c.find('ask').length, 0);
});
test('codex: an effort the new model lacks falls back to its default', async () => {
  const c = await chat('codex');
  assert.equal(c.s.session.effort, 'ultra');
  c.s.handle({ t: 'setModel', model: 'small' });
  assert.equal(c.s.session.effort, 'medium');
});
test('codex: a model from its settings that this account cannot use is replaced by the default', async () => {
  const c = await chat('codex', { state: { configured: 'too-new' } });
  assert.equal(c.s.session.model, 'big');
  c.say('hi'); await c.ended(2);
  assert.equal(c.state().turn.model, 'big');
});
const notes = (c) => c.find('turn').filter((t) => t.status === 'note').map((t) => t.message);
test('codex: a model from its settings that this account cannot use says so once, under the first reply', async () => {
  const c = await chat('codex', { state: { configured: 'too-new', version: '0.153.4' } });
  assert.equal(c.s.items.length, 0); // Unity shows its welcome, and logs the chat in History, only while nothing is here yet
  c.say('hi'); await c.ended(2);
  assert.deepEqual(c.s.items.map((i) => i.kind), ['user', 'text', 'turn', 'turn']);
  assert.equal(notes(c)[0], "too-new isn't available to you right now, so this chat is using Big instead.");
  c.say('hi'); await c.ended(3);
  c.s.handle({ t: 'newChat' }); await c.until(() => !c.s.items.length && c.s.session.phase === 'ready', 'new chat');
  c.say('hi'); await c.ended(1);
  assert.equal(notes(c).length, 0);
});
test('codex: a lost chat is said although a note about the model came after the last message', async () => {
  const c = await chat('codex', { state: { configured: 'too-new' } });
  c.say('hi'); await c.ended(2);
  c.s.kill(); await gone(c.state().pid);
  fs.writeFileSync(process.env.FAKE_STATE, JSON.stringify({ ...c.state(), gone: c.s.sid }));
  await c.s.handle({ t: 'restart' }); await c.phase('ready');
  assert.match(notes(c)[1], /lost this chat/);
});
test('codex: a saved model that is gone is mentioned', async () => {
  const c = await chat('codex', { model: 'retired' });
  assert.equal(c.s.session.model, 'big');
  c.say('hi'); await c.ended(2);
  assert.match(notes(c)[0], /retired.*Big/);
});
test('codex: the chat says nothing about the Codex version; Unity does that', async () => {
  for (const version of ['0.99.9', '0.153.4', '0.177.0', '1.0.0', 'unknown']) {
    const c = await chat('codex', { model: 'small', state: { version } });
    c.say('hi'); await c.ended();
    assert.deepEqual(notes(c), [], version);
  }
});
test('codex: the effort level that keeps working on its own is not offered', async () => {
  const c = await chat('codex', { effort: 'persistent' });
  assert.deepEqual(c.s.session.models[0].efforts, ['low', 'medium', 'ultra']);
  assert.equal(c.s.session.effort, 'medium');
});
test('codex: an error wrapped in JSON is shown as its message', async () => {
  const c = await chat('codex');
  c.say('raw'); await c.ended();
  assert.equal(c.find('turn')[0].message, 'That model is not supported.');
});
test('codex: the shell around a command is removed, and anything unexpected is left as it is', () => {
  assert.equal(unwrap('"C:\\\\a b\\\\pwsh.exe" -Command \'Get-Content hi.txt\''), 'Get-Content hi.txt');
  assert.equal(unwrap('"C:\\\\a\\\\powershell.exe" -Command "Write-Output \'it\'\'s\' \\"x\\""'), 'Write-Output \'it\'\'s\' "x"');
  assert.equal(unwrap('"C:\\\\a\\\\pwsh.exe" -Command Get-ChildItem'), 'Get-ChildItem');
  for (const odd of ['"C:\\\\a\\\\pwsh.exe" -Command \'a\' \'b\'', '"C:\\\\a\\\\pwsh.exe" -NoExit -Command \'a\'', 'rm -rf x', '']) assert.equal(unwrap(odd), odd);
});
test('antigravity: its own settings folder is written with rules that ask, and unknown tools ask', async () => {
  const c = await chat('antigravity');
  const rules = JSON.parse(fs.readFileSync(path.join(c.s.cfg.home, 'antigravity-cli', 'settings.json'), 'utf8'));
  assert.deepEqual(rules.permissions.ask, ['write_file(*)', 'command(*)', 'mcp(*)']);
  assert.equal(c.state().args[c.state().args.indexOf('--gemini-dir') + 1], c.s.cfg.home);
  assert.equal(c.state().thread.mcpServers[0].name, 'agenlink');
  c.say('odd'); await c.phase('waiting');
  assert.equal(c.find('ask')[0].title, 'Use brand_new_tool?');
  assert.deepEqual(read({ name: 'x', kind: 'edit' })[1], { changes: [] });
});
test('both are given the instructions for the chat', async () => {
  assert.equal((await chat('codex', { prompt: 'be kind' })).state().thread.developerInstructions, 'be kind');
  assert.equal((await chat('antigravity', { prompt: 'be kind' })).state().thread._meta.antigravity.systemPrompt.append, 'be kind');
});
test('codex: the kind of an error that it names itself counts, whatever its words', async () => {
  const c = await chat('codex');
  const ended = async (codexErrorInfo, message = 'Something odd') => { c.s.turn = { user: 'i1', at: Date.now(), changes: { objects: [], files: [] }, open: [] }; c.s.onTurnEnd({ id: 'x', status: 'failed', error: { message, codexErrorInfo } }); return c.find('turn').pop(); };
  assert.equal((await ended('organizationSpendLimitExceeded')).why, 'limit');
  assert.equal((await ended({ httpConnectionFailed: { httpStatusCode: null } })).why, 'offline');
  assert.equal((await ended({ responseStreamConnectionFailed: { httpStatusCode: null } })).why, 'offline');
  assert.equal((await ended({ responseStreamDisconnected: { httpStatusCode: 503 } })).why, undefined);
  const server = await ended({ responseStreamDisconnected: { httpStatusCode: null } }, 'The server had an error (request ID req_123).');
  assert.deepEqual([server.why, server.message], [undefined, 'The server had an error (request ID req_123).'], 'there was a connection');
  assert.equal((await ended({ activeTurnNotSteerable: { turnKind: 'review' } })).why, undefined);
  assert.equal((await ended('contextWindowExceeded')).why, undefined);
  assert.equal((await ended({ httpConnectionFailed: { httpStatusCode: 401 } })).why, 'signin'); assert.equal(c.s.session.phase, 'signedOut');
});
test('antigravity: its own errors come as a finished reply; they are shown as the error they are, not as its words', async () => {
  const c = await chat('antigravity');
  c.say('quota'); await c.ended();
  assert.deepEqual(c.s.items.map((i) => i.kind), ['user', 'turn']);
  assert.deepEqual([c.find('turn')[0].status, c.find('turn')[0].why, c.find('turn')[0].message], ['error', 'limit', 'You have exhausted your quota on this model.']);
  const end = () => { const { status, why, message } = c.find('turn').pop(); return [status, why, message]; };
  // The usual moment: after some steps, whose tokens were counted.
  c.say('quota before'); await c.ended(2);
  assert.deepEqual(c.find('text').map((t) => t.text), ['Let me look first. '], 'what it had said stays');
  assert.deepEqual(end(), ['error', 'limit', 'You have exhausted your quota on this model.']);
  c.say('noserver before'); await c.ended(3); assert.deepEqual(end().slice(0, 2), ['error', 'offline']);
  c.say('overloaded before'); await c.ended(4); assert.deepEqual(end(), ['error', undefined, 'The model is overloaded.']);
  c.say('careful'); await c.ended(5);
  assert.deepEqual([c.find('text').pop().text, end()[0]], ['\n⚠ This deletes the door.\n', 'ok'], 'a line that only looks like it is a reply');
});
test('antigravity: a command that it carries out itself goes alone, and what is hidden goes with the next message', async () => {
  const c = await chat('antigravity'), handover = { from: 'Claude', text: HAND };
  const send = async (text, more) => { const n = c.find('turn').length + 1; c.s.handle({ t: 'send', text, ...more }); await c.ended(n); return c.state().turn.prompt.map((p) => p.text || p.resource.text); };
  assert.deepEqual(await send('/usage', { handover, news: 'Undone.' }), ['/usage']); // with anything beside it, it would be a question to the model
  assert.equal(c.find('handover').length, 0, 'so Unity gives it again');
  assert.equal(c.find('user')[0].untold, true, 'and knows that the undo was not told, should this helper end now');
  assert.deepEqual(await send(' /compact\n', { handover }), [' /compact\n']);
  assert.deepEqual(await send('/plan a door', { handover, news: 'Undone again.' }), ['/plan a door', '[From Agen-Link] Undone.\nUndone again.\n\n' + HAND], 'this one is work for the model');
  assert.deepEqual(c.find('user').map((u) => !!u.untold), [true, true, false]);
  assert.deepEqual(await send('hi'), ['hi'], 'once'); assert.equal(c.find('handover').length, 1);
  await send('/usage', { news: 'Undone.' }); c.s.handle({ t: 'newChat' }); await c.until(() => c.s.items.length === 0 && c.s.session.phase === 'ready', 'fresh chat');
  assert.deepEqual(await send('hi'), ['hi'], 'it was about the old chat');
});
test('antigravity: a conversation that could not be opened at once is tried again', async () => {
  const c = await chat('antigravity', { state: { busyOnce: true } });
  c.s.kill(); await gone(c.state().pid);
  c.s.sid = 's1'; await c.s.handle({ t: 'restart' }); await c.phase('ready');
  assert.equal(c.state().resumed, 's1'); assert.deepEqual(c.lost, []); assert.equal(c.find('turn').length, 0);
});
test('antigravity: effort changes reach the CLI', async () => {
  const c = await chat('antigravity', { effort: 'low' });
  assert.equal(c.state().thought_level, 'low');
  assert.equal(c.s.session.effort, 'low');
});

test('a Gemini search without one clear place asks first', () => {
  const at = (...paths) => ({ name: 'x', kind: 'search', rawInput: { Path: 'C:/p/a' }, locations: paths.map((path) => ({ path })) });
  assert.notEqual(read(at())[0], 'Grep');
  assert.notEqual(read(at('/C:/p/a', '/C:/p/b'))[0], 'Grep');
  const one = read(at('/C:/p/a'));
  assert.deepEqual(one, ['Grep', { path: 'C:/p/a', glob: [] }]);
  const reads = (...paths) => ({ name: 'x', kind: 'read', locations: paths.map((path) => ({ path })) });
  assert.notEqual(read(reads('/C:/p/a', '/C:/p/b'))[0], 'Read');
  assert.deepEqual(read(reads('/C:/p/a')), ['Read', { file_path: 'C:/p/a' }]);

  // Odd or empty entries are counted as sent, and ask; the same place twice is still one place.
  const raw = (kind, ...locations) => read({ name: 'x', kind, rawInput: { Path: 'C:/p/a' }, locations })[0];
  assert.notEqual(raw('search', { path: '/C:/p/a' }, { path: '' }), 'Grep');
  assert.notEqual(raw('search', null), 'Grep');
  assert.notEqual(raw('search', {}), 'Grep');
  assert.notEqual(raw('read', { path: '/C:/p/a' }, null), 'Read');
  assert.equal(raw('search', { path: '/C:/p/a' }, { path: '/C:/p/a' }), 'Grep');
  assert.equal(raw('read', { path: '/C:/p/a' }, { path: '/C:/p/a' }), 'Read');
});

test('a Gemini search checks every filter in its arguments, and asks when it cannot see them', () => {
  const where = process.cwd().replace(/\\/g, '/');
  const search = (rawInput) => ({ name: 'x', kind: 'search', locations: [{ path: '/' + where }], rawInput });
  const allowed = (call) => { const [tool, input] = read(call); return decide(tool, input, { mode: 'ask', cwd: process.cwd(), allowed: new Set() }).allow; };
  const here = where.toUpperCase() + '/';
  assert.equal(allowed(search({ Path: here, Include: '*.cs' })), true); // the location repeated, in other spelling
  assert.equal(allowed(search({ Path: where, Include: '../../*' })), false);
  assert.equal(allowed(search({ Path: where, Include: 'C:/Users/**' })), false);
  assert.equal(allowed(search({ Path: where, Includes: ['*.cs', '../x'] })), false);
  assert.equal(allowed(search({ Path: where, opts: { deep: { f: '..\\..\\*' } } })), false);
  assert.equal(allowed(search({ Path: where, Query: 'C:/Windows' })), false); // text that looks like a path asks too
  assert.equal(allowed(search(undefined)), false);
  assert.equal(allowed(search({})), false);
});
