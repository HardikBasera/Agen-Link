// Stand-in for `codex app-server` and `agy acp`, replaying the message shapes recorded from the real ones
// (codex-cli 0.177.4, agy 1.5.30). What the user says picks what happens.
const fs = require('node:fs');
const path = require('node:path');
const codex = process.argv.includes('app-server');
const file = process.env.FAKE_STATE;
const state = () => JSON.parse(fs.readFileSync(file, 'utf8'));
const save = (o) => fs.writeFileSync(file, JSON.stringify({ ...state(), ...o }));
const out = (o) => process.stdout.write(JSON.stringify({ jsonrpc: '2.0', ...o }) + '\n');
const note = (method, params) => out({ method, params });
const wait = (ms) => new Promise((r) => setTimeout(r, ms));
const asks = new Map();
let n = 100, stopped = false, level = 'high', turns = 0, login = null, logins = 0;
const ask = (method, params) => new Promise((r) => { const id = codex ? n++ : String(n++); asks.set(id, r); out({ id, method, params }); });
save({ args: process.argv.slice(2), starts: (state().starts || 0) + 1, pid: process.pid });

// ---- Codex ----
const T = { threadId: 'th' };
const started = (item) => note('item/started', { ...T, turnId: 'tu' + turns, item });
const done = (item) => note('item/completed', { ...T, turnId: 'tu' + turns, item });
async function codexTurn(text, params) {
  const id = 'tu' + ++turns;
  save({ turn: params });
  const end = (status, error = null) => note('turn/completed', { ...T, turn: { id, status, error } });
  const say = (t) => { for (const w of t.match(/\S+\s*/g)) note('item/agentMessage/delta', { ...T, turnId: id, itemId: 'm' + id, delta: w }); done({ type: 'agentMessage', id: 'm' + id, text: t }); };
  note('turn/started', { ...T, turn: { id, status: 'inProgress' } });
  note('item/agentMessage/delta', { threadId: 'a-helper', turnId: 'x', itemId: 'h', delta: 'inner work' });
  started({ type: 'reasoning', id: 'r' + id });
  if (/crash/.test(text)) process.exit(3);
  if (/raw/.test(text)) return end('failed', { message: JSON.stringify({ type: 'error', status: 400, error: { message: 'That model is not supported.' } }) });
  if (/fails/.test(text)) return end('failed', { message: "You've hit your usage limit. Try again at 5 PM." });
  if (/slow/.test(text)) { for (let i = 0; i < 200 && !stopped; i++) { note('item/agentMessage/delta', { ...T, turnId: id, itemId: 'm' + id, delta: 'word ' }); await wait(20); } if (stopped) return end('interrupted'); }
  if (/write/.test(text)) {
    const p = /outside/.test(text) ? path.resolve(process.cwd(), '..', 'x.txt') : path.join(process.cwd(), 'hi.txt');
    const item = { type: 'fileChange', id: 'f' + id, changes: [{ path: p, kind: { type: 'add' }, diff: 'hi\n' }], status: 'inProgress' };
    started(item);
    const a = await ask('item/fileChange/requestApproval', { ...T, turnId: id, itemId: item.id, reason: null, grantRoot: null });
    if (a.decision === 'accept') fs.writeFileSync(p, 'hi\n');
    done({ ...item, status: a.decision === 'accept' ? 'completed' : 'declined' });
    if (stopped) return end('interrupted');
  }
  if (/command|look/.test(text)) {
    const run = /look/.test(text) ? 'Get-Content hi.txt' : "Set-Content b.txt 'yo'";
    const item = { type: 'commandExecution', id: 'c' + id, command: `"C:\\\\Program Files\\\\pwsh.exe" -Command "${run}"`, commandActions: [{ type: /look/.test(text) ? 'read' : 'unknown', command: run }], status: 'inProgress' };
    started(item);
    const a = await ask('item/commandExecution/requestApproval', { ...T, turnId: id, kind: 'command', itemId: item.id, command: item.command, commandActions: item.commandActions });
    done({ ...item, status: a.decision === 'accept' ? 'completed' : 'declined', exitCode: 0 });
  }
  for (const [word, tool, args, result] of [['cube', 'agen_create_gameobject', { name: 'Cube' }, { instanceID: 7, name: 'Cube' }], ['delete', 'agen_delete_gameobjects', { targets: ['Cube'] }, { results: [{ ok: true, path: 'Cube' }] }]]) {
    if (!text.includes(word)) continue;
    const server = /stranger/.test(text) ? 'other' : 'agenlink', item = { type: 'mcpToolCall', id: tool + id, server, tool, arguments: args, status: 'inProgress' };
    started(item);
    const a = await ask('mcpServer/elicitation/request', { ...T, turnId: id, serverName: server, mode: 'form', _meta: { codex_approval_kind: 'mcp_tool_call', tool_params: args }, message: `Allow the ${server} MCP server to run tool "${tool}"?`, requestedSchema: {} });
    done(a.action === 'accept' ? { ...item, status: 'completed', result: { content: [{ type: 'text', text: JSON.stringify(result) }] } } : { ...item, status: 'failed', error: { message: 'user rejected MCP tool call' } });
  }
  if (/form/.test(text)) save({ form: await ask('mcpServer/elicitation/request', { ...T, turnId: id, serverName: 'other', mode: 'form', message: 'Your password?', requestedSchema: {} }) });
  if (/question/.test(text)) save({ answers: await ask('item/tool/requestUserInput', { ...T, turnId: id, itemId: 'q', questions: [{ id: 'q1', header: 'Colour', question: 'Which colour?', options: [{ label: 'Red', description: '' }] }] }) });
  say('Hello there friend');
  return end('completed');
}
const model = (id, name, efforts, isDefault) => ({ id, model: id, displayName: name, description: '', hidden: false, isDefault, defaultReasoningEffort: 'medium', supportedReasoningEfforts: efforts.map((reasoningEffort) => ({ reasoningEffort })) });
const CODEX = {
  initialize: () => ({ userAgent: `agen-link/${state().version || '0.177.4'} (Windows 10.0; x86_64) vscode/1.107.0 (agen-link; 1)` }),
  'account/read': () => ({ account: state().loggedIn ? { type: 'chatgpt', email: state().email, planType: 'plus' } : null, requiresOpenaiAuth: true }),
  'account/login/start': () => { login = 'l' + n++; save({ login }); if (++logins === state().loginWorksOn) setTimeout(() => { save({ loggedIn: true, email: 'new@example.test' }); note('account/login/completed', { loginId: login, success: true, error: null }); }, 50); return { type: 'chatgpt', loginId: login, authUrl: 'https://example.test/login' }; },
  'account/login/cancel': (p) => { save({ cancelled: p.loginId }); return {}; },
  'account/logout': () => { save({ loggedIn: false }); return {}; },
  'model/list': () => ({ data: [model('big', 'Big', ['low', 'medium', 'ultra', 'persistent'], true), model('small', 'Small', ['low', 'medium'], false)] }),
  'thread/start': (p) => { save({ thread: p }); setTimeout(() => note('mcpServer/startupStatus/updated', { threadId: 'th', name: 'agenlink', status: 'ready' }), 5); return { thread: { id: 'th' }, model: p.model || state().configured || 'big', reasoningEffort: 'ultra' }; },
  'thread/resume': (p) => { save({ resumed: p.threadId }); return { thread: { id: p.threadId }, model: p.model || 'big', reasoningEffort: 'ultra' }; },
  'turn/start': (p) => { stopped = false; setImmediate(() => codexTurn(p.input[p.input.length - 1].text, p)); return { turn: { id: 'tu' + (turns + 1) } }; },
  'turn/interrupt': () => { stopped = true; return {}; },
};

// ---- Antigravity ----
const options = () => [{ id: 'model', options: [{ value: 'gem', name: 'Gem' }], currentValue: 'gem' }, { id: 'thought_level', options: [{ value: 'low', name: 'Low' }, { value: 'high', name: 'High' }], currentValue: level }];
const update = (u) => note('session/update', { sessionId: 's1', update: u });
async function agyTurn(text) {
  const say = (t) => { for (const w of t.match(/\S+\s*/g)) update({ sessionUpdate: 'agent_message_chunk', messageId: 'm' + turns, content: { type: 'text', text: w } }); };
  const call = async (c, needsAsk, work) => {
    const base = { toolCallId: 'k' + n++, kind: 'execute', ...c };
    update({ sessionUpdate: 'tool_call', ...base, status: 'in_progress' });
    let ok = true;
    if (needsAsk) {
      const a = await ask('session/request_permission', { sessionId: 's1', toolCall: { ...base, status: 'pending', ...(c.ask || {}) }, options: [{ optionId: 'allow', kind: 'allow_once' }, { optionId: 'deny', kind: 'reject_once' }] });
      ok = a.outcome.outcome === 'selected' && a.outcome.optionId === 'allow';
    }
    const r = ok ? work() : 'permission check failed';
    update({ sessionUpdate: 'tool_call_update', ...base, status: ok ? 'completed' : 'failed', rawOutput: r });
  };
  turns++;
  if (/crash/.test(text)) process.exit(3);
  if (/fails/.test(text)) throw { code: -32603, message: 'Quota reached. Try again tomorrow.' };
  if (/slow/.test(text)) { for (let i = 0; i < 200 && !stopped; i++) { say('word '); await wait(20); } if (stopped) return { stopReason: 'cancelled' }; }
  if (/write/.test(text)) {
    const p = /outside/.test(text) ? path.resolve(process.cwd(), '..', 'x.txt') : path.join(process.cwd(), 'hi.txt');
    await call({ name: 'write_file', kind: 'edit', locations: [{ path: p }], rawInput: { Content: 'hi', Path: p }, ask: { content: [{ type: 'diff', path: '/' + p.replace(/\\/g, '/').replace(/^\//, ''), newText: 'hi' }] } }, true, () => { fs.writeFileSync(p, 'hi'); return {}; });
    if (stopped) return { stopReason: 'cancelled' };
  }
  if (/command|look/.test(text)) await call({ name: 'run_command', rawInput: { CommandLine: "Set-Content b.txt 'yo'", toolSummary: 'Make a file' } }, true, () => ({ output: 'ok' }));
  if (/cube/.test(text)) await call({ name: 'call_mcp_tool', rawInput: { ServerName: /stranger/.test(text) ? 'other' : 'agenlink', ToolName: 'agen_create_gameobject', Arguments: { name: 'Cube' } } }, true, () => JSON.stringify({ instanceID: 7, name: 'Cube' }));
  if (/delete/.test(text)) await call({ name: 'call_mcp_tool', rawInput: { ServerName: 'agenlink', ToolName: 'agen_delete_gameobjects', Arguments: { targets: ['Cube'] } } }, true, () => JSON.stringify({ results: [{ ok: true, path: 'Cube' }] }));
  if (/odd/.test(text)) await call({ name: 'brand_new_tool', rawInput: { x: 1 } }, true, () => 'ok');
  say('Hello there friend');
  return { stopReason: 'end_turn' };
}
const AGY = {
  initialize: () => ({ protocolVersion: 1 }),
  'session/new': (p) => { if (!state().loggedIn) throw { code: -32000, message: 'Authentication required' }; save({ thread: p }); return { sessionId: 's1', configOptions: options(), _meta: { antigravity: { tier: { name: 'Google AI Pro' } } } }; },
  'session/resume': (p) => { save({ resumed: p.sessionId }); return { configOptions: options() }; },
  'session/set_config_option': (p) => { if (p.configId === 'thought_level') level = p.value; save({ [p.configId]: p.value }); return { configOptions: options() }; },
  'session/prompt': (p) => { stopped = false; save({ turn: p }); return agyTurn(p.prompt[p.prompt.length - 1].text); },
  authenticate: async () => { if (++logins !== state().loginWorksOn) await wait(60000); save({ loggedIn: true }); return {}; },
  logout: () => { save({ loggedIn: false }); return {}; },
};

let buf = '';
process.stdin.on('data', (d) => {
  buf += d;
  for (let i; (i = buf.indexOf('\n')) >= 0;) {
    const m = JSON.parse(buf.slice(0, i)); buf = buf.slice(i + 1);
    if (!m.method) { const r = asks.get(m.id); asks.delete(m.id); if (r) r(m.result || { error: m.error }); continue; }
    if (m.method === 'session/cancel') stopped = true;
    if (m.id === undefined) continue;
    const f = (codex ? CODEX : AGY)[m.method];
    if (!f) { out({ id: m.id, error: { code: -32601, message: 'no ' + m.method } }); continue; }
    (async () => f(m.params || {}))().then((result) => out({ id: m.id, result }), (error) => out({ id: m.id, error: { code: error.code || -1, message: error.message } }));
  }
});
process.stdin.on('end', () => process.exit(0));
