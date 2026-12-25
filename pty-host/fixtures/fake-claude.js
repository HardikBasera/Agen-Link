// Stand-in for claude.exe in tests. Speaks the same stream-json protocol, recorded from claude 2.1.346 to 2.1.358.
// Sign-in state lives in the file named by FAKE_STATE, so no test ever touches a real account.
const fs = require('node:fs');
const args = process.argv.slice(2);
const state = () => JSON.parse(fs.readFileSync(process.env.FAKE_STATE, 'utf8'));
const save = (o) => { // swap in whole, so a test never reads half a file
  const tmp = `${process.env.FAKE_STATE}.${process.pid}`;
  fs.writeFileSync(tmp, JSON.stringify({ ...state(), ...o }));
  fs.renameSync(tmp, process.env.FAKE_STATE);
};

if (args[0] === '--version') { save({ askedVersion: (state().askedVersion || 0) + 1 }); console.log(`${state().version} (Claude Code)`); process.exit(0); }
if (args[0] === 'auth') {
  const s = state();
  if (args[1] === 'status') { console.log(JSON.stringify({ loggedIn: s.loggedIn, authMethod: s.loggedIn ? 'claude.ai' : 'none', email: s.email, subscriptionType: 'max' })); process.exit(s.loggedIn ? 0 : 1); }
  if (args[1] === 'logout') { save({ loggedIn: false, email: '' }); process.exit(0); }
  console.log('Opening browser to sign in…\nIf the browser didn\'t open, visit:\nhttps://example.test/oauth?x=1\nPaste code here if prompted > ');
  process.stdin.on('data', (d) => { const ok = String(d).trim() === 'good'; if (ok) save({ loggedIn: true, email: args[args.indexOf('--email') + 1] || 'new@example.test' }); process.exit(ok ? 0 : 1); });
} else main();

function main() {
  save({ args, pid: process.pid, starts: (state().starts || 0) + 1 });
  if (state().failStarts) { save({ failStarts: state().failStarts - 1 }); process.exit(1); } // as when it is being updated right now
  const resumed = args.includes('--resume') ? args[args.indexOf('--resume') + 1] : '';
  if (resumed && resumed === state().gone) { // the real one says it in both places, and ends
    process.stderr.write(`No conversation found with session ID: ${resumed}\n`);
    process.stdout.write(JSON.stringify({ type: 'result', subtype: 'error_during_execution', is_error: true, num_turns: 0, session_id: resumed, errors: [`No conversation found with session ID: ${resumed}`] }) + '\n', () => process.exit(1));
    return;
  }
  const out = (o) => process.stdout.write(JSON.stringify(o) + '\n');
  const pending = new Map();
  let n = 0, busy = false, interrupted = null, dieOnStop = false, refused = false;
  const result = (o) => { busy = false; out({ type: 'result', subtype: 'success', is_error: false, result: '', ...o }); };
  const say = (text) => {
    out({ type: 'stream_event', event: { type: 'content_block_start', content_block: { type: 'text' } } });
    for (const w of text.split(/(?<= )/)) out({ type: 'stream_event', event: { type: 'content_block_delta', delta: { type: 'text_delta', text: w } } });
    out({ type: 'assistant', message: { content: [{ type: 'text', text }] } });
  };
  const use = (name, input, broken) => new Promise((resolve) => {
    const id = 't' + ++n;
    out({ type: 'assistant', message: { content: [{ type: 'tool_use', id, name, input }] } });
    pending.set('r' + n, (r) => {
      const ok = r.behavior === 'allow';
      const text = name.endsWith('create_gameobject') ? JSON.stringify({ instanceID: -Number(id.slice(1)), name: input.name }) : 'done';
      out({ type: 'user', message: { content: [{ type: 'tool_result', tool_use_id: id, is_error: !ok || !!broken, content: ok && broken ? broken : [{ type: 'text', text: ok ? text : r.message }] }] } });
      resolve(r);
    });
    out({ type: 'control_request', request_id: 'r' + n, request: { subtype: 'can_use_tool', tool_name: name, input } });
  });
  async function turn(text) {
    interrupted = null; dieOnStop = /stopcrash/.test(text);
    if (/toolserver/.test(text)) { busy = false; return; } // still waits for one of the user's tool servers: the conversation has no name yet, and Stop ends nothing
    out({ type: 'system', subtype: 'init', session_id: 'sess-1', mcp_servers: [{ name: 'agenlink', status: 'connected' }] });
    if (/create/.test(text)) { for (const name of ['A', 'B', 'C']) await use('mcp__agenlink__agen_create_gameobject', { name }); say('Made three.'); }
    else if (/write/.test(text)) { const a = await use('Write', { file_path: 'Assets/One.cs', content: 'one' }); if (a.behavior === 'allow') await use('Write', { file_path: 'Assets/Two.cs', content: 'two' }); say(a.behavior === 'allow' ? 'Wrote it.' : 'Okay.'); }
    else if (/question/.test(text)) { const a = await use('AskUserQuestion', { questions: [{ question: 'Which colour?', header: 'Colour', options: [{ label: 'Red' }, { label: 'Blue' }] }] }); say('You chose ' + a.updatedInput.answers['Which colour?']); }
    else if (/withdraw/.test(text)) { use('Write', { file_path: 'Assets/One.cs', content: 'one' }); out({ type: 'control_cancel_request', request_id: 'r' + n }); }
    else if (/slow/.test(text)) { say('Working on it'); return; }
    else if (/crash/.test(text)) process.exit(1);
    else if (/limit/.test(text)) { // as with a subscription: names the limit and when it ends, and repeats its sentence as if it were a reply
      const words = "You've hit your 5-hour limit · resets 11:18am (Asia/Kolkata)";
      if (!refused) out({ type: 'rate_limit_event', rate_limit_info: { status: 'rejected', resetsAt: state().resetsAt, rateLimitType: 'five_hour' } });
      refused = true; // only said when it changes
      out({ type: 'assistant', is_api_error_message: true, api_error: 'usage_limit_reached', message: { model: '<synthetic>', content: [{ type: 'text', text: words }] } });
      return result({ is_error: true, num_turns: 1, api_error_status: 429, api_error: 'usage_limit_reached', result: words });
    }
    else if (/noserver/.test(text)) return result({ is_error: true, num_turns: 1, result: 'API Error: Unable to connect to API (ConnectionRefused)' });
    else if (/plan/.test(text)) { await use('TodoWrite', { todos: [{ content: 'Add a door', status: 'completed', activeForm: 'Adding a door' }, { content: 'Make it open', status: 'in_progress', activeForm: 'Making it open' }, { content: 'Add a sound', status: 'pending', activeForm: 'Adding a sound' }] }); say('Planned it.'); }
    else if (/broken/.test(text)) { await use('Read', { file_path: 'Assets/One.cs' }, '<tool_use_error>File does not exist.\nNote: the folder is Assets.</tool_use_error>'); say('Could not read it.'); }
    else if (/signedout/.test(text)) return result({ is_error: true, result: 'Not logged in · Please run /login' });
    else if (/split/.test(text)) {
      process.stdout.write('a warning that is not JSON\n');
      const b = Buffer.from(JSON.stringify({ type: 'assistant', message: { content: [{ type: 'text', text: 'Héllo 🎮' }] } }) + '\n');
      const at = b.indexOf(0xf0) + 2;
      process.stdout.write(b.subarray(0, at)); await new Promise((r) => setTimeout(r, 60)); process.stdout.write(b.subarray(at));
    } else say('Hello there friend');
    if (!interrupted) result({});
  }
  let buf = '';
  process.stdin.on('data', (d) => {
    buf += d;
    for (let i; (i = buf.indexOf('\n')) >= 0;) {
      const m = JSON.parse(buf.slice(0, i)); buf = buf.slice(i + 1);
      if (m.type === 'control_response') { const r = m.response; const go = pending.get(r.request_id); pending.delete(r.request_id); if (go) go(r.response); continue; }
      if (m.type === 'user' && m.isSynthetic && m.shouldQuery === false) { // kept for the next request, and answered at once with an empty result
        save({ held: [...(state().held || []), m.message.content], heldFirst: !busy });
        if (!process.env.FAKE_OLD) out({ type: 'result', subtype: 'success', is_error: false, num_turns: 0, result: '', user_message_uuid: m.uuid });
        continue;
      }
      if (m.type === 'user') { busy = true; save({ lastContent: m.message.content }); turn(m.message.content.map((c) => c.text || '').join(' ')); continue; }
      const q = m.request;
      const response = q.subtype === 'initialize' ? { ...(process.env.FAKE_OLD ? {} : { claude_code_version: state().version || '2.1.358' }), models: [{ value: 'default', displayName: 'Default', supportedEffortLevels: ['low', 'high'] }, { value: 'old', displayName: 'Old', overflow: true }] } : {};
      const bad = q.subtype === 'set_permission_mode' && q.mode === 'auto' && process.env.FAKE_NO_AUTO;
      if (q.subtype !== 'initialize' && q.subtype !== 'interrupt') save({ [q.subtype]: q.mode || q.model || q.settings });
      out({ type: 'control_response', response: { subtype: bad ? 'error' : 'success', request_id: m.request_id, response } });
      if (q.subtype === 'interrupt' && dieOnStop) process.exit(1);
      if (q.subtype === 'interrupt' && busy) { interrupted = true; result({ subtype: 'error_during_execution', is_error: true }); }
    }
  });
  process.stdin.on('end', () => process.exit(0));
}
