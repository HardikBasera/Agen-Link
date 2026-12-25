// Antigravity, through `agy acp` (the Agent Client Protocol). It gets a settings folder of its own, because its rules
// and its Unity connection are otherwise shared by every project: there, edits inside a project go ahead without asking,
// and the Unity connection points at whichever project opened a terminal last. The sign-in is shared, not copied.
const fs = require('node:fs');
const path = require('node:path');
const { RpcSession, CLIENT, LOGIN_TIMEOUT } = require('./rpc');
const { left } = require('./session');
const { SERVER, inside } = require('./policy');

const RULES = { enableTelemetry: false, permissions: { allow: [], ask: ['write_file(*)', 'command(*)', 'mcp(*)'], deny: [] } };
const AUTH_NEEDED = -32000;
const END = '[End of the handover]'; // the same words as HandoverText.End in Unity

// Every text in the arguments, at any depth.
const strings = (v, out = []) => {
  if (typeof v === 'string') out.push(v);
  else if (v && typeof v === 'object') Object.values(v).forEach((x) => strings(x, out));
  return out;
};
const same = (a, b) => { const n = (s) => local(s).replace(/\\/g, '/').replace(/\/+$/, '').toLowerCase(); return n(a) === n(b); };
const local = (p) => String(p || '').replace(/^\/(?=[A-Za-z]:[\\/])/, ''); // "/C:/x" -> "C:/x"
const lines = (s, m) => (s ? s.split('\n').map((l) => m + l).join('\n') : '');

/** The tool name and input the shared rules understand. Anything unknown keeps its own name, and so always asks. */
function read(call) {
  const a = call.rawInput || call.args || {};
  const diffs = (call.content || []).filter((c) => c.type === 'diff');
  const sent = (call.locations || []).map((l) => local(l && l.path));
  const at = sent.filter(Boolean);
  const place = sent.length > 0 && at.length === sent.length && new Set(at).size === 1 ? at[0] : null; // exactly one place, however often it is named
  switch (call.name) {
    case 'run_command': return ['Bash', { command: a.CommandLine, description: a.toolSummary }];
    case 'call_mcp_tool': return [`mcp__${a.ServerName}__${a.ToolName}`, a.Arguments || {}];
    case 'search_web': return ['WebSearch', { query: a.query || a.Query || '' }];
    case 'read_url_content': return ['WebFetch', { url: a.Url || a.url || '' }];
    default:
  }
  if (call.kind === 'edit' || diffs.length) {
    const changes = diffs.length
      ? diffs.map((d) => ({ path: local(d.path), kind: d.oldText == null ? 'add' : 'update', diff: d.oldText == null ? d.newText || '' : [lines(d.oldText, '- '), lines(d.newText, '+ ')].filter(Boolean).join('\n') }))
      : (at.length ? at : [a.Path].filter(Boolean)).map((p) => ({ path: p, kind: fs.existsSync(p) ? 'update' : 'add', diff: a.Content || '' }));
    return ['Patch', { changes }];
  }
  if (call.kind === 'read' && place) return ['Read', { file_path: place }];
  if (call.kind === 'search' && place) {
    // We do not know which of its arguments are filters, so every text that is not the location itself is checked as one.
    const all = strings(a);
    if (all.length) return ['Grep', { path: place, glob: all.filter((s) => !same(s, place)) }]; // none at all: it asks
  }
  return [String(call.name || call.title || 'a tool'), a];
}

class AntigravitySession extends RpcSession {
  async start(resume) {
    const run = (this.run = {});
    this.set({ phase: 'starting', error: '', login: null });
    if (resume) this.sid = resume; // before anything can fail, see ChatSession.start
    const dir = path.join(this.cfg.home, 'antigravity-cli');
    try {
      fs.mkdirSync(dir, { recursive: true });
      fs.writeFileSync(path.join(dir, 'settings.json'), JSON.stringify(RULES, null, 2));
    } catch (e) { return this.set({ phase: 'error', error: `Agen-Link couldn't write its Antigravity settings: ${e.message}` }); } // without them it would not ask
    const child = this.spawnCli([...(this.cfg.exeArgs || []), 'acp', '--gemini-dir', this.cfg.home]);
    const stale = () => this.run !== run || this.child !== child;
    const hello = await this.request('initialize', { protocolVersion: 1, clientCapabilities: { fs: { readTextFile: false, writeTextFile: false }, terminal: false }, clientInfo: CLIENT });
    if (stale()) return undefined;
    if (hello.error) return this.noAnswer();
    this.embeds = !!((hello.agentCapabilities || {}).promptCapabilities || {}).embeddedContext;

    const mcp = this.cfg.mcp, where = { cwd: this.cfg.cwd, ...(this.cfg.prompt ? { _meta: { antigravity: { systemPrompt: { append: this.cfg.prompt } } } } : {}), mcpServers: mcp ? [{ name: SERVER, command: mcp.command, args: mcp.args, env: Object.entries(mcp.env || {}).map(([name, value]) => ({ name, value })) }] : [] };
    let s = resume ? await this.request('session/resume', { sessionId: resume, ...where }) : { error: true };
    if (stale()) return undefined;
    if (resume && s.error) s = await this.request('session/resume', { sessionId: resume, ...where }); // "retry" is what it says itself
    if (stale()) return undefined;
    const resumed = !s.error;
    if (s.error) s = await this.request('session/new', where);
    if (stale()) return undefined;
    if (s.error) {
      this.signedIn = false;
      if (s.error.code === AUTH_NEEDED || /authenticat|sign.?in|log.?in/i.test(s.error.message)) return this.set({ phase: 'signedOut' });
      this.kill();
      return this.set({ phase: 'error', error: s.error.message || `${this.ai} couldn't start a chat.` });
    }
    this.signedIn = true;
    this.sid = resumed ? resume : s.sessionId;
    if (!resumed) this.lose();
    const tier = (((s._meta || {}).antigravity || {}).tier || {}).name || this.session.account.plan;
    this.set({ account: { email: '', plan: tier || '', method: 'google' }, unity: mcp ? this.session.unity : 'missing' });
    const { model, effort } = this.session;
    this.readOptions(s.configOptions);
    if (model !== this.session.model && this.session.models.some((m) => m.id === model)) await this.option('model', model);
    if (effort && effort !== this.session.effort) await this.option('thought_level', effort);
    if (!stale()) this.set({ phase: 'ready' });
    return undefined;
  }

  // ---- model and effort ----
  readOptions(options) {
    const find = (id) => (options || []).find((o) => o.id === id);
    const model = find('model'), level = find('thought_level');
    if (!model) return;
    const efforts = level ? level.options.map((o) => o.value) : [];
    this.set({ models: model.options.map((o) => ({ id: o.value, label: o.name, description: o.description || '', efforts })), model: model.currentValue, effort: level ? level.currentValue : '' });
  }
  async option(configId, value) {
    const r = await this.request('session/set_config_option', { sessionId: this.sid, configId, value });
    if (!r.error) this.readOptions(r.configOptions);
  }
  pushModel(id) { return this.option('model', id); }
  pushEffort(id) { return this.option('thought_level', id); }

  // ---- account ----
  async signIn() {
    if (this.turn || this.session.phase === 'starting') return undefined;
    if (!this.child) { await this.start(this.sid); if (!this.child) return undefined; }
    this.set({ phase: 'signingIn', error: '', login: { url: '' } });
    const login = (this.login = { cancel: () => {}, code: () => {} });
    const r = await this.request('authenticate', { methodId: 'oauth-personal' }, LOGIN_TIMEOUT); // opens the browser itself
    if (this.login !== login) return undefined; // cancelled
    this.login = null;
    if (!r.error) return this.fresh('account');
    return this.set({ login: null, error: "Sign-in didn't finish. Please try again.", phase: this.signedIn ? 'ready' : 'signedOut' });
  }
  async signOut() {
    const r = this.child ? await this.request('logout', {}) : { error: true };
    if (r.error) return this.set({ error: "Signing out didn't work. Please try again." });
    if (this.turn) { this.closeAsks(); this.endTurn('stopped', 'Stopped.'); }
    this.clear('account');
    return this.start();
  }

  // ---- talking ----
  /** A document in the message. agy keeps it in the user's message, so the mark at its end is what a reader cuts it out by. */
  async tell(content, text) {
    if (/^\s*\/(usage|compact)\s*$/i.test(content.find((c) => c.type === 'text').text)) return ''; // agy carries these out itself, if nothing else is in the message
    if (!this.embeds) return this.behind(content, text);
    content.push({ type: 'told', text: text.endsWith('\n' + END) ? text : `${text}\n${END}` });
    return 'resource';
  }
  async deliver(content) {
    this.warning = null;
    const prompt = content.map((c) => {
      if (c.type === 'image') return { type: 'image', mimeType: c.source.media_type, data: c.source.data };
      if (c.type === 'document') return { type: 'resource', resource: { uri: 'attachment:///' + encodeURIComponent(c.title), mimeType: c.source.media_type, blob: c.source.data } };
      if (c.type === 'told') return { type: 'resource', resource: { uri: 'agen-link://handover', mimeType: 'text/markdown', text: c.text } };
      return { type: 'text', text: c.text };
    });
    const turn = this.turn;
    const r = await this.request('session/prompt', { sessionId: this.sid, prompt }, 0);
    if (this.turn !== turn) return undefined;
    if (this.stopping) return this.finishStop();
    this.closeAsks();
    if (r.error) return this.failTurn(r.error.message);
    if (this.warning) { // agy's own error, which it sends like a reply: "⚠ You have exhausted your quota on this model."
      const said = this.warning.text.replace(/^\s*⚠\s*/, '').trim();
      this.warning = null;
      return this.failTurn((/Message: (.+?), Status:/.exec(said) || [])[1] || said);
    }
    const cut = { max_tokens: 'The reply was too long and was cut off. Ask it to carry on.', max_turn_requests: 'It stopped after a lot of steps. Ask it to carry on.', refusal: `${this.ai} can't help with that.` }[r.stopReason];
    this.endTurn(cut ? 'error' : 'ok', cut || '');
    return this.set({ phase: 'ready' });
  }
  interrupt() { this.notify('session/cancel', { sessionId: this.sid }); }

  onNote(method, p) {
    const u = p.update || {};
    if (method !== 'session/update' || p.sessionId !== this.sid || this.session.phase === 'starting') return; // start() reads the options itself
    if (u.sessionUpdate === 'config_option_update') this.readOptions(u.configOptions);
    else if (!this.turn) { /* the tail of something that was stopped */ }
    else if (u.sessionUpdate === 'agent_message_chunk' && u.content && u.content.type === 'text') {
      const id = u.messageId || 'reply', { text } = u.content;
      this.showWarning();
      if (id !== this.liveId && /^\n⚠ [^]+\n$/.test(text)) this.warning = { id, text }; // an error of agy itself, unless something follows (see deliver)
      else this.stream(id, text);
    } else if (u.sessionUpdate === 'usage_update') this.showWarning(); // it counts the tokens of Gemini's words right after them, and none for its own
    else if (u.sessionUpdate === 'plan') this.turn.open = left(u.entries, 'content');
    else if (u.sessionUpdate === 'tool_call' || u.sessionUpdate === 'tool_call_update') this.onTool(u);
  }
  /** It was Gemini's own words after all. */
  showWarning() { const w = this.warning; this.warning = null; if (w) this.stream(w.id, w.text); }
  onTool(u) {
    this.showWarning();
    if (!this.tools.has(u.toolCallId)) {
      if (u.status === 'completed' || u.status === 'failed') { if (u.sessionUpdate === 'tool_call_update') return; } // already counted
      let [name, input] = read(u);
      if (name === 'Read' && inside(this.cfg.home, input.file_path)) [name, input] = ['ToolSearch', {}]; // how it looks up our tools
      this.beginStep({ id: u.toolCallId, name, input });
    }
    if (u.status !== 'completed' && u.status !== 'failed') return;
    const out = u.rawOutput, text = typeof out === 'string' ? out : (u.content || []).map((c) => (c.content || {}).text || '').join('\n');
    if (u.status === 'completed' && this.tools.get(u.toolCallId).tool.startsWith(`mcp__${SERVER}__`) && this.session.unity !== 'ok') this.set({ unity: 'ok' });
    this.finishStep(u.toolCallId, u.status === 'failed', text);
  }

  // ---- approvals ----
  onAsked(method, p, m) {
    if (method !== 'session/request_permission') return this.refuse(m);
    const options = p.options || [], once = (kind) => options.find((o) => o.kind === kind);
    const answer = (o) => this.reply(m.id, { outcome: o ? { outcome: 'selected', optionId: o.optionId } : { outcome: 'cancelled' } });
    const [name, input] = read(p.toolCall || {});
    return this.askFor(name, input, () => answer(once('allow_once')), () => answer(once('reject_once')), m.id);
  }
}
module.exports = { AntigravitySession, read };
