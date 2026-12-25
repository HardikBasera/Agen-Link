// Codex (ChatGPT), through `codex app-server`. Every edit, command and Unity action is sent to us to decide
// ("untrusted"); an approved one then runs in Codex's own sandbox, unless the user chose Full access.
const { RpcSession, CLIENT } = require('./rpc');
const { iso, left } = require('./session');
const { SERVER } = require('./policy');

/** Codex reports commands wrapped in the shell that runs them. Anything unexpected is shown as it is. */
function unwrap(command) {
  const m = /^"[^"]*\\(?:pwsh|powershell)\.exe" -Command (?:'([^']*)'|"((?:[^"\\]|\\[^])*)"|([^\s'"\\]+))$/i.exec(String(command || ''));
  if (!m) return String(command || '');
  return m[2] !== undefined ? m[2].replace(/\\([^])/g, '$1') : m[1] !== undefined ? m[1] : m[3];
}
// "persistent" keeps going on long tasks by itself. On a Faster-Smarter slider it would look like the smartest choice.
const effortsOf = (m) => (m.supportedReasoningEfforts || []).map((e) => e.reasoningEffort).filter((e) => e !== 'persistent');
const looksOnly = (actions) => Array.isArray(actions) && actions.length > 0 && actions.every((a) => ['read', 'listFiles', 'search'].includes(a.type));
/** Codex names the kind of its error. Only a connection that was never made is "no connection": it has no HTTP status. */
function kindOf(info) {
  if (typeof info === 'string') return /limit|budget/i.test(info) ? 'limit' : info === 'unauthorized' ? 'signin' : '';
  if (!info || typeof info !== 'object') return '';
  const [name] = Object.keys(info), { httpStatusCode: status } = info[name] || {};
  return status === 401 ? 'signin' : status === 429 ? 'limit' : !status && /ConnectionFailed$/.test(name) ? 'offline' : '';
}
const patch = (changes) => ({ changes: (changes || []).map((c) => ({ path: c.path, to: (c.kind || {}).move_path || undefined, kind: (c.kind || {}).type, diff: c.diff })) });

class CodexSession extends RpcSession {
  resetRun() { super.resetRun(); this.begun = new Map(); this.turnId = null; this.limits = {}; }

  async start(resume) {
    const run = (this.run = {});
    this.set({ phase: 'starting', error: '', login: null });
    if (resume) this.sid = resume; // before anything can fail, see ChatSession.start
    // Ours comes last, so it wins over the Terminal's setting, which lets every Unity tool go ahead.
    const child = this.spawnCli([...(this.cfg.exeArgs || []), 'app-server', ...(this.cfg.args || []), '-c', `mcp_servers.${SERVER}.default_tools_approval_mode="prompt"`]);
    const stale = () => this.run !== run || this.child !== child;
    const hello = await this.request('initialize', { clientInfo: CLIENT, capabilities: null });
    if (stale()) return;
    if (hello.error) return this.noAnswer();
    this.notify('initialized');
    if (!(await this.readAccount()) || stale()) { if (!stale()) this.set({ phase: 'signedOut' }); return; }

    const list = await this.request('model/list', {});
    if (stale()) return;
    this.defaults = {};
    const models = (list.data || []).filter((m) => !m.hidden).map((m) => {
      this.defaults[m.model] = m.defaultReasoningEffort;
      return { id: m.model, label: m.displayName, description: m.description || '', efforts: effortsOf(m) };
    });
    const s = this.session;
    const model = models.some((m) => m.id === s.model) ? s.model : null;
    const params = { cwd: this.cfg.cwd, model, ...(this.cfg.prompt ? { developerInstructions: this.cfg.prompt } : {}), ...this.safety(true) };
    let thread = resume ? await this.request('thread/resume', { threadId: resume, ...params }) : { error: true };
    if (stale()) return;
    const anew = thread.error;
    if (anew) thread = await this.request('thread/start', params);
    if (stale()) return;
    if (thread.error) { this.kill(); return this.set({ phase: 'error', error: thread.error.message || `${this.ai} couldn't start a chat.` }); }
    this.sid = thread.thread.id;
    if (anew) this.lose();
    // Codex's own settings may name a model this account can't use; every message would then fail.
    const usable = !models.length || models.some((m) => m.id === thread.model);
    const picked = usable ? thread.model : ((list.data || []).find((m) => m.isDefault) || { model: models[0].id }).model;
    const wanted = !models.length ? '' : s.model && s.model !== 'default' && !model ? s.model : usable ? '' : thread.model;
    // Whether Codex itself is out of date is Unity's to say, from its daily version check.
    const used = (models.find((m) => m.id === picked) || {}).label || picked;
    this.note = wanted ? `${wanted} isn't available to you right now, so this chat is using ${used} instead.` : '';
    this.set({ models, model: picked, effort: this.fitEffort(models, picked, s.effort || thread.reasoningEffort) });
    this.set({ phase: 'ready' });
  }
  /** Said once, and only after a reply: Unity's undo and History both rely on what comes before that. */
  endTurn(status, message, why, until) {
    const talking = !!this.turn;
    super.endTurn(status, message, why, until);
    if (!talking || !this.note || this.said) return;
    this.said = true;
    this.put({ kind: 'turn', status: 'note', message: this.note });
  }
  fitEffort(models, id, effort) {
    const m = models.find((x) => x.id === id);
    return !m || m.efforts.includes(effort) ? effort || '' : this.defaults[id] || '';
  }
  safety(starting) {
    const full = this.session.mode === 'full';
    if (starting) return { approvalPolicy: 'untrusted', approvalsReviewer: 'user', sandbox: full ? 'danger-full-access' : 'workspace-write' };
    return {
      approvalPolicy: 'untrusted', approvalsReviewer: 'user',
      sandboxPolicy: full ? { type: 'dangerFullAccess' } : { type: 'workspaceWrite', writableRoots: [], networkAccess: true, excludeTmpdirEnvVar: false, excludeSlashTmp: false },
    };
  }
  pushModel(id) { this.set({ effort: this.fitEffort(this.session.models, id, this.session.effort) }); }

  // ---- account ----
  async readAccount() {
    const r = await this.request('account/read', { refreshToken: false });
    if (r.error) return true; // can't say: carry on, and a failing message will ask to sign in
    const a = r.account;
    this.signedIn = !!a || !r.requiresOpenaiAuth;
    this.set({ account: { email: (a && a.email) || '', plan: (a && a.planType) || '', method: (a && a.type) || '' } });
    return this.signedIn;
  }
  async signIn() {
    if (this.turn || this.session.phase === 'starting') return undefined;
    if (!this.child) { await this.start(this.sid); if (!this.child) return undefined; }
    if (this.login) this.login.cancel();
    this.set({ phase: 'signingIn', error: '', login: { url: '' } });
    const login = (this.login = { id: null, early: [], cancel: () => { if (login.id) this.request('account/login/cancel', { loginId: login.id }); }, code: () => {} });
    const r = await this.request('account/login/start', { type: 'chatgpt' });
    if (this.login !== login) { login.id = r.loginId; login.cancel(); return undefined; } // cancelled meanwhile
    if (r.error || !r.authUrl) return this.signInFailed();
    login.id = r.loginId;
    this.set({ login: { url: r.authUrl } });
    for (const p of login.early) this.onNote('account/login/completed', p);
    if (this.login === login) this.openBrowser(r.authUrl);
    return undefined;
  }
  signInFailed() {
    this.login = null;
    this.set({ login: null, error: "Sign-in didn't finish. Please try again.", phase: this.signedIn ? 'ready' : 'signedOut' });
  }
  async signOut() {
    const r = this.child ? await this.request('account/logout') : { error: true };
    if (r.error) return this.set({ error: "Signing out didn't work. Please try again." });
    if (this.turn) { this.closeAsks(); this.endTurn('stopped', 'Stopped.'); }
    this.clear('account');
    return this.start();
  }

  // ---- talking ----
  /** Added to the conversation like a message of the user, but outside the turn: it is not in the list's title and survives a compaction. */
  async tell(content, text) {
    const r = await this.request('thread/inject_items', { threadId: this.sid, items: [{ type: 'message', role: 'user', content: [{ type: 'input_text', text }] }] });
    return r.error ? this.behind(content, text) : 'inject';
  }
  async deliver(content) {
    const input = content.map((c) => (c.type === 'image' ? { type: 'image', url: `data:${c.source.media_type};base64,${c.source.data}` } : { type: 'text', text: c.text, text_elements: [] }));
    const turn = this.turn, s = this.session;
    const r = await this.request('turn/start', { threadId: this.sid, input, model: s.model, effort: s.effort || null, ...this.safety() });
    if (this.turn !== turn) return;
    if (r.error) { if (this.stopping) this.finishStop(); else this.failTurn(r.error.message); return; }
    this.turnId = (r.turn || {}).id;
    if (this.stopping) this.interrupt(); // Stop was pressed before Codex had begun
  }
  interrupt() { if (this.turnId) this.request('turn/interrupt', { threadId: this.sid, turnId: this.turnId }); }

  onNote(method, p) {
    if (method === 'account/login/completed') {
      if (!this.login) return undefined;
      if (!this.login.id) { this.login.early.push(p); return undefined; } // came in together with the link, before signIn() has read its id
      if (p.loginId && p.loginId !== this.login.id) return undefined;
      if (!p.success) return this.signInFailed();
      this.login = null;
      return this.fresh('account');
    }
    if (method === 'account/rateLimits/updated') { this.limits = p.rateLimits || {}; return undefined; }
    if (method === 'mcpServer/startupStatus/updated') {
      if (p.name === SERVER && p.status !== 'starting') this.set({ unity: p.status === 'ready' ? 'ok' : 'missing' });
      return undefined;
    }
    if (p.threadId !== this.sid || !this.turn) return undefined; // a helper's inner work, or the tail of something stopped
    if (method === 'item/agentMessage/delta') return this.stream(p.itemId, p.delta);
    if (method === 'turn/plan/updated') { this.turn.open = left(p.plan, 'step'); return undefined; }
    if (method === 'item/started') return this.onStarted(p.item);
    if (method === 'item/completed') return this.onFinished(p.item);
    if (method === 'turn/completed') return this.onTurnEnd(p.turn || {});
    return undefined;
  }
  /** @returns {[string, object]|null} the tool name and input the shared rules understand */
  static read(item) {
    switch (item.type) {
      case 'commandExecution': return ['Bash', { command: unwrap(item.command), looksOnly: looksOnly(item.commandActions) }];
      case 'fileChange': return ['Patch', patch(item.changes)];
      case 'mcpToolCall': return [`mcp__${item.server}__${item.tool}`, item.arguments || {}];
      case 'webSearch': return ['WebSearch', { query: item.query }];
      default: return null;
    }
  }
  onStarted(item) {
    const call = CodexSession.read(item);
    if (!call || this.begun.has(item.id)) return;
    this.begun.set(item.id, call);
    this.beginStep({ id: item.id, name: call[0], input: call[1] });
  }
  onFinished(item) {
    if (item.type === 'agentMessage') {
      if (this.live && this.liveId === item.id) { this.flush(); const it = this.live; this.live = null; if (it.text !== item.text) { it.text = item.text; this.put(it); } } else if (item.text) this.put({ kind: 'text', text: item.text });
      return;
    }
    this.onStarted(item);
    const text = ((item.result || {}).content || []).filter((x) => x.type === 'text').map((x) => x.text).join('\n');
    const failed = ['failed', 'declined'].includes(item.status) || !!item.error;
    this.finishStep(item.id, failed, failed ? (item.error || {}).message || text || item.aggregatedOutput : text);
  }
  onTurnEnd(turn) {
    if (this.turnId && turn.id !== this.turnId) return undefined;
    this.turnId = null;
    this.begun.clear();
    if (this.stopping) return this.finishStop();
    this.closeAsks();
    if (turn.status === 'failed') {
      const e = turn.error || {}, kind = kindOf(e.codexErrorInfo), full = [this.limits.primary, this.limits.secondary].filter((w) => w && w.usedPercent >= 100);
      return this.failTurn(e.message, kind, kind === 'limit' ? iso(Math.max(0, ...full.map((w) => w.resetsAt || 0))) : '');
    }
    this.endTurn('ok', '');
    return this.set({ phase: 'ready' });
  }

  // ---- approvals ----
  onAsked(method, p, m) {
    const decision = (d) => () => this.reply(m.id, { decision: d });
    if (method === 'item/commandExecution/requestApproval') {
      return this.askFor('Bash', { command: unwrap(p.command), looksOnly: p.kind === 'command' && looksOnly(p.commandActions), description: p.reason || '' }, decision('accept'), decision('decline'), m.id);
    }
    if (method === 'item/fileChange/requestApproval') {
      const known = this.begun.get(p.itemId);
      const input = known && known[0] === 'Patch' ? known[1] : { changes: [] };
      return this.askFor('Patch', p.grantRoot ? { changes: [...input.changes, { path: p.grantRoot, kind: 'update', diff: '' }] } : input, decision('accept'), decision('decline'), m.id);
    }
    if (method === 'mcpServer/elicitation/request') {
      const tool = /run tool "([^"]+)"/.exec(p.message || ''), meta = p._meta || {};
      if (meta.codex_approval_kind !== 'mcp_tool_call' || !tool) return this.reply(m.id, { action: 'decline', content: null, _meta: null });
      return this.askFor(`mcp__${p.serverName}__${tool[1]}`, meta.tool_params || {}, () => this.reply(m.id, { action: 'accept', content: {}, _meta: null }), () => this.reply(m.id, { action: 'decline', content: null, _meta: null }), m.id);
    }
    if (method === 'item/tool/requestUserInput') {
      const asked = p.questions || [];
      const questions = asked.map((q) => ({ header: q.header, question: q.question, options: q.options || [], multiSelect: false }));
      const answers = (given) => Object.fromEntries(asked.map((q) => [q.id, { answers: [].concat((given || {})[q.question] || []).map(String) }]));
      return this.askFor('AskUserQuestion', { questions }, (input) => this.reply(m.id, { answers: answers(input.answers) }), () => this.reply(m.id, { answers: answers({}) }), m.id);
    }
    return this.refuse(m);
  }
}
module.exports = { CodexSession, unwrap };
