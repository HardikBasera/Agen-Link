// One conversation with an AI. This class is the shared part plus the Claude CLI; codex.js and antigravity.js
// replace only how the CLI is spoken to. Keeps everything as a list of items so that Unity can disconnect
// (every script recompile does that) and redraw the chat exactly as it was.
const crypto = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');
const { spawn, spawnSync } = require('node:child_process');
const { StringDecoder } = require('node:string_decoder');
const { decide } = require('./policy');
const labels = require('./labels');
const changes = require('./changes');
const account = require('./account');
const { toContent } = require('./attachments');

const STOP_TIMEOUT = 6000;
const REPLY_TIMEOUT = 60000;
const MAX_RESTORE = 20 * 1024 * 1024;
const HOLDS = '2.1.110'; // the first Claude Code that takes a message without answering it (its Agent SDK 0.2.110 says so)
const LIMIT = /(usage|session|weekly|daily|hour|monthly|rate|spend(ing)?|credit) limit|hit your .{0,30}limit|credit balance|out of (extra |free )?(usage|credits)|quota|exhausted your capacity|resource_exhausted|\b429\b/i;
const NO = 'The user did not allow this. Do not try another way around it; ask them what they would like instead.';

/** @param hint 'limit', 'signin' or 'offline' when the program names the kind of its error itself */
function friendly(text, ai = 'Claude', hint = '') {
  text = String(text || '').trim();
  if (text.startsWith('{')) try { const o = JSON.parse(text); text = String((o.error || {}).message || o.message || text); } catch (_) { /* not JSON after all */ }
  const why = hint || (/not logged in|\/login|authenticat|unauthorized|oauth token|\b401\b/i.test(text) ? 'signin'
    : /ENOTFOUND|ECONNREFUSED|ETIMEDOUT|fetch failed|unable to connect|connection (error|dropped|refused|reset)|ECONNRESET|network (issue|error)|error sending request/i.test(text) ? 'offline'
    : LIMIT.test(text) ? 'limit' : '');
  if (why === 'signin') return { why, signedOut: true, text: 'You need to sign in again.' };
  if (why === 'offline') return { why, text: ai + " can't be reached. Check your internet connection, then try again." };
  return { why, text: text || 'Something went wrong. Try sending that again.' }; // limits already say when they reset
}
/** A time in seconds, as the programs give it, as ISO text. Empty when it is unknown or over. */
const iso = (seconds) => (seconds * 1000 > Date.now() ? new Date(seconds * 1000).toISOString() : '');
const number = (version) => ((/(\d+)\.(\d+)\.(\d+)/.exec(version || '') || []).slice(1).reduce((n, part) => n * 10000 + Number(part), 0));
/** What an error says first. A refusal is no error; its card already says so. */
function firstLine(text) {
  const line = String(text || '').replace(/<\/?tool_use_error>/g, '').split('\n').map((l) => l.trim()).find(Boolean) || '';
  if (/^(the user did not allow|user rejected|user denied|permission check failed)/i.test(line)) return '';
  // Cut between two words: Unity takes passwords out of it later, and half a password doesn't look like one.
  return line.length > 200 ? line.slice(0, 201).replace(/\S*$/, '').trim() : line;
}
/** The steps of a plan that are not done yet. */
const left = (steps, key) => (Array.isArray(steps) ? steps : []).filter((s) => s && s.status !== 'completed' && s[key]).map((s) => String(s[key]));

/** What a chat is called: its first message. */
const titleOf = (m) => (m.text || ((m.attachments || [])[0] || {}).name || 'New chat').slice(0, 80);

/** Ends the CLI and whatever it started, such as a command that is still running. */
function killTree(child) {
  if (process.platform === 'win32' && child.pid) spawnSync('taskkill', ['/PID', String(child.pid), '/T', '/F'], { windowsHide: true, stdio: 'ignore', timeout: 5000 });
  child.kill();
}

class ChatSession {
  /** @param cfg {exe, exeArgs, args, cwd, model, effort, mode}  @param emit (event) => void */
  constructor(cfg, emit) {
    this.cfg = cfg;
    this.out = emit;
    this.ai = cfg.name || 'Claude';
    this.items = [];
    this.allowed = new Set();
    this.nextId = 1;
    this.session = {
      cli: cfg.cli || 'claude', name: this.ai,
      phase: 'starting', error: '', title: '', account: { email: '', plan: '', method: '' }, models: [],
      model: cfg.model || 'default', effort: cfg.effort || '', mode: cfg.mode === 'auto' ? 'auto' : 'ask', login: null, unity: '',
      conversation: '',
    };
    this.resetRun();
  }
  /** The CLI's id for this conversation. Unity keeps it, so a new helper can continue the same conversation. */
  get sid() { return this.session.conversation || null; }
  set sid(id) { if ((id || '') !== this.session.conversation) this.set({ conversation: id || '' }); }
  resetRun() {
    clearTimeout(this.stopTimer); // it must never fire at the next run
    for (const done of (this.ctl || new Map()).values()) done({ subtype: 'error' });
    this.child = null; this.ctl = new Map(); this.open = new Map(); this.tools = new Map(); this.turn = null; this.live = null; this.stopping = false; this.held = null; this.resets = 0;
  }

  /**
   * After an Agen-Link update Unity hands over the items the old helper showed, in a file that is read once and deleted.
   * Called before anyone connects, so the first snapshot already holds them. Without them the chat goes on, with a note.
   */
  restore(file) {
    this.unseen = !!this.cfg.resume; // what was said before is only known once the items are here
    if (!file) return;
    let items = null;
    try { if (fs.statSync(file).size <= MAX_RESTORE) items = JSON.parse(fs.readFileSync(file, 'utf8')); } catch (_) { /* missing or damaged */ }
    try { fs.rmSync(file, { force: true }); fs.rmdirSync(path.dirname(file)); } catch (_) { /* Unity removes what is left */ }
    if (!Array.isArray(items) || !items.every((i) => i && typeof i === 'object' && typeof i.id === 'string')) {
      this.put({ kind: 'turn', status: 'note', message: "Agen-Link was updated, but the earlier messages couldn't be shown again. The conversation goes on." });
      return;
    }
    for (const i of items) {
      if ((i.kind === 'ask' || i.kind === 'question') && i.status === 'open') i.status = 'closed'; // the old helper took its answer with it
      if (i.kind === 'step' && i.status === 'run') { i.running = 0; i.failed = i.count; i.status = 'fail'; } // as when a reply ends early
      const n = /^i(\d+)$/.exec(i.id);
      if (n) this.nextId = Math.max(this.nextId, Number(n[1]) + 1);
    }
    this.items = items;
    this.unseen = false;
    const first = items.find((i) => i.kind === 'user');
    if (first) this.session.title = titleOf(first);
  }

  // ---- telling Unity ----
  snapshot() { return { t: 'snapshot', session: this.session, items: this.items, ...(this.lost ? { lost: true } : {}) }; }
  /**
   * Every start without the AI's own conversation comes here: it is gone (deleted, or cleaned up), or never began, because the program
   * was ended first. Unity is told once, so that it counts what follows as a new one.
   */
  lose() {
    const message = `${this.ai} lost this chat and starts without the earlier messages.`;
    const since = this.items.slice(this.items.findLastIndex((i) => i.message === message) + 1);
    if (!this.unseen && !since.some((i) => i.kind === 'user')) return; // nothing was said, so nothing is lost: ChatGPT keeps no file of an empty chat
    this.unseen = false;
    this.put({ kind: 'turn', status: 'note', message });
    this.lost = true;
    if (this.out(this.snapshot()) !== false) this.lost = false; // false: nobody is connected, so the next snapshot says it
  }
  set(patch) { this.flush(); Object.assign(this.session, patch); this.out({ t: 'session', session: this.session }); }
  put(item) {
    this.flush();
    if (!item.id) { item.id = 'i' + this.nextId++; this.items.push(item); }
    this.out({ t: 'item', item });
    return item;
  }
  delta(text) { // streamed words arrive far faster than anyone can read, so they are sent in small batches
    this.live.text += text;
    this.pending = (this.pending || '') + text;
    if (!this.timer) this.timer = setTimeout(() => this.flush(), 40);
  }
  flush() {
    clearTimeout(this.timer); this.timer = null;
    if (this.pending && this.live) this.out({ t: 'delta', id: this.live.id, text: this.pending });
    this.pending = '';
  }

  // ---- the CLI process ----
  async start(resume) {
    const run = (this.run = {}); // a newer start() makes this one stale
    this.set({ phase: 'starting', error: '', login: null });
    if (resume) this.sid = resume; // before anything can fail: by it Restart and Unity find the chat again
    const who = await account.status(this.cfg);
    if (this.run !== run) return;
    this.set({ account: { email: who.email, plan: who.plan, method: who.method } });
    if (who.known && !who.loggedIn) return this.set({ phase: 'signedOut' });

    const s = this.session;
    const args = [...(this.cfg.exeArgs || []), '-p', '--input-format', 'stream-json', '--output-format', 'stream-json', '--verbose',
      '--include-partial-messages', '--permission-prompt-tool', 'stdio', ...(this.cfg.args || [])];
    if (s.model && s.model !== 'default') args.push('--model', s.model);
    if (s.effort) args.push('--effort', s.effort);
    if (resume) args.push('--resume', resume); else this.lose();
    const child = this.spawnCli(args);
    this.resuming = !!resume;
    const init = await this.control({ subtype: 'initialize' });
    if (this.child !== child) return;
    this.resuming = false;
    if (init.subtype === 'error') return this.noAnswer();
    this.version = (init.response || {}).claude_code_version || '';
    if (!this.version) this.askVersion();
    const models = ((init.response || {}).models || []).filter((m) => !m.overflow)
      .map((m) => ({ id: m.value, label: m.displayName, description: m.description || '', efforts: m.supportedEffortLevels || [] }));
    if (models.length) this.set({ models });
    await this.applyMode();
    if (this.child === child) this.set({ phase: 'ready' });
  }
  /** Older versions don't name themselves. Until the answer is in, a hidden text goes the plain way (see tell). */
  askVersion() {
    const child = this.child, asked = spawn(this.cfg.exe, [...(this.cfg.exeArgs || []), '--version'], { cwd: this.cfg.cwd, windowsHide: true });
    let answer = '';
    asked.stdout.on('data', (d) => { answer += d; });
    asked.on('error', () => {});
    asked.on('close', () => { if (this.child === child) this.version = answer; });
  }
  noAnswer() { this.kill(); this.set({ phase: 'error', error: `${this.ai} didn't answer. Restart to try again.` }); }
  /** Starts the CLI and feeds each JSON line it prints to onMessage. */
  spawnCli(args) {
    this.resetRun();
    const child = (this.child = spawn(this.cfg.exe, args, { cwd: this.cfg.cwd, windowsHide: true }));
    const dec = new StringDecoder('utf8');
    let buf = '', err = '';
    child.stdin.on('error', () => {});
    child.stderr.on('data', (d) => { err = (err + d).slice(-2000); });
    child.stdout.on('data', (d) => {
      buf += dec.write(d);
      for (let i; (i = buf.indexOf('\n')) >= 0;) {
        const line = buf.slice(0, i); buf = buf.slice(i + 1);
        let m; try { m = JSON.parse(line); } catch (_) { continue; } // not for us
        if (this.child !== child || !m || typeof m !== 'object') continue;
        try { this.onMessage(m); } catch (_) { // one odd message must not end the conversation, nor leave the CLI waiting
          this.refuse(m);
        }
      }
    });
    const gone = (why) => {
      if (this.child !== child) return;
      if (this.resuming && /no conversation found/i.test(err)) { this.child = null; this.resetRun(); this.sid = null; this.start(); return; }
      const f = friendly(why || (this.quietErrors ? '' : err), this.ai), stopped = this.stopping;
      this.child = null;
      this.closeAsks();
      this.endTurn(stopped ? 'stopped' : 'error', f.signedOut ? f.text : stopped ? 'Stopped.' : `${this.ai} stopped before it finished.`, stopped ? 'stopped' : f.signedOut ? 'signin' : '');
      this.resetRun();
      this.set(f.signedOut ? { phase: 'signedOut' } : { phase: 'error', error: why ? `${this.ai} couldn't be started. Check its path in Settings.` : `${this.ai} stopped unexpectedly. Restart to carry on from here.` });
    };
    child.on('error', (e) => gone(e.message));
    child.on('close', () => gone(''));
    return child;
  }
  refuse(m) { if (m.type === 'control_request') this.write({ type: 'control_response', response: { subtype: 'success', request_id: m.request_id, response: { behavior: 'deny', message: 'Agen-Link could not read this request.' } } }); }
  kill() { const c = this.child; this.run = null; this.closeAsks(); this.child = null; if (c) { try { c.stdin.end(); } catch (_) { /* gone */ } killTree(c); } clearTimeout(this.stopTimer); }
  write(o) { if (this.child) this.child.stdin.write(JSON.stringify(o) + '\n'); }
  control(request) {
    return new Promise((resolve) => {
      const id = 'c' + this.nextId++;
      const timer = setTimeout(() => { this.ctl.delete(id); resolve({ subtype: 'error' }); }, REPLY_TIMEOUT);
      this.ctl.set(id, (r) => { clearTimeout(timer); resolve(r); });
      this.write({ type: 'control_request', request_id: id, request });
    });
  }
  async applyMode() {
    // "Full access" is not a CLI mode here: we simply say yes to each request, so no unsafe launch flag is needed.
    const wanted = this.session.mode;
    // Left alone, the CLI runs commands it considers harmless without asking, and "Ask for approval" promises to ask.
    this.control({ subtype: 'apply_flag_settings', settings: { permissions: { ask: wanted === 'ask' ? ['Bash', 'PowerShell'] : [] } } });
    const r = await this.control({ subtype: 'set_permission_mode', mode: wanted === 'auto' ? 'auto' : 'default' });
    if (r.subtype === 'error' && wanted === 'auto' && this.session.mode === 'auto') { this.set({ mode: 'ask' }); await this.applyMode(); }
  }

  // ---- messages from the CLI ----
  onMessage(m) {
    if (m.type === 'control_response') {
      const r = m.response || {}, done = this.ctl.get(r.request_id);
      this.ctl.delete(r.request_id);
      if (done) done(r);
    } else if (m.type === 'control_request') this.onRequest(m);
    else if (m.type === 'control_cancel_request') this.closeAsks(m.request_id);
    else if (m.type === 'system' && m.subtype === 'init') {
      this.sid = m.session_id;
      const us = (m.mcp_servers || []).find((x) => x.name === 'agenlink');
      const unity = !us || us.status === 'failed' ? 'missing' : 'ok';
      if (unity !== this.session.unity) this.set({ unity });
    } else if (m.type === 'rate_limit_event') { const r = m.rate_limit_info || {}; this.resets = r.status === 'rejected' ? r.resetsAt : 0; } // only sent when it changes
    else if (m.parent_tool_use_id) { /* a helper's inner work: its own step already shows */ }
    else if (m.type === 'stream_event') { this.held = null; this.onStream(m.event || {}); }
    else if (m.type === 'assistant') {
      this.held = null;
      const { content } = m.message || {};
      if (m.is_api_error_message && this.turn) this.turn.unshown = (Array.isArray(content) ? content : []).map((x) => x.text || '').join('\n'); // its result says it again
      else this.onAssistant(content);
    }
    else if (m.type === 'user') this.onResults((m.message || {}).content);
    else if (m.type === 'result') this.onResult(m);
  }
  onStream(e) {
    if (e.type === 'content_block_start' && e.content_block && e.content_block.type === 'text') this.live = this.put({ kind: 'text', text: '' });
    else if (e.type === 'content_block_delta' && e.delta && e.delta.type === 'text_delta' && this.live) this.delta(e.delta.text);
  }
  onAssistant(content) {
    for (const c of Array.isArray(content) ? content : []) {
      if (c.type === 'text') {
        if (this.live) { this.flush(); const it = this.live; this.live = null; if (it.text !== c.text) { it.text = c.text; this.put(it); } }
        else this.put({ kind: 'text', text: c.text });
      } else if (c.type === 'tool_use') this.beginStep(c);
    }
  }
  beginStep(c) {
    this.flush(); this.live = null;
    const d = labels.describe(c.name, c.input);
    let step = this.items[this.items.length - 1];
    if (!step || step.kind !== 'step' || step.key !== d.key) step = { kind: 'step', key: d.key, tool: c.name, count: 0, running: 0, failed: 0 };
    step.count++; step.running++;
    this.tools.set(c.id, { tool: c.name, input: c.input, step, text: d.text });
    this.showStep(step, d.text);
  }
  showStep(step, text) {
    step.status = step.running > 0 ? 'run' : step.failed === step.count ? 'fail' : 'ok';
    step.label = text(step.count, step.status !== 'run');
    if (step.status === 'ok') delete step.why;
    this.put(step);
  }
  onResults(content) {
    for (const c of Array.isArray(content) ? content : []) {
      if (c.type === 'tool_result') this.finishStep(c.tool_use_id, c.is_error, typeof c.content === 'string' ? c.content : (c.content || []).filter((x) => x.type === 'text').map((x) => x.text).join('\n'));
    }
  }
  finishStep(id, failed, text) {
    const t = this.tools.get(id);
    if (!t) return;
    this.tools.delete(id);
    t.step.running--;
    if (failed) { t.step.failed++; t.step.why = firstLine(text) || undefined; } else if (this.turn) {
      changes.merge(this.turn.changes, changes.collect(t.tool, t.input, text));
      if (t.tool === 'TodoWrite') this.turn.open = left((t.input || {}).todos, 'content');
    }
    this.showStep(t.step, t.text);
  }
  onResult(m) {
    if (this.resuming) return undefined; // only a conversation that is gone answers now; how the program ends says so too
    // The held message (see tell) gets an empty result of its own, before the user's reply has begun.
    if (this.held && m.num_turns === 0 && !m.is_error && (m.user_message_uuid ? m.user_message_uuid === this.held : !m.result)) {
      this.held = null;
      if (this.stopping) this.interrupt(); // the first one may have met only the held message
      return undefined;
    }
    if (this.stopping) return this.finishStop();
    if (!m.is_error) {
      if (this.turn && this.turn.unshown) this.put({ kind: 'text', text: this.turn.unshown });
      this.endTurn('ok', '');
      return this.set({ phase: 'ready' });
    }
    const limited = m.api_error === 'usage_limit_reached' || m.api_error_status === 429;
    return this.failTurn(m.result || (m.errors || []).join('\n'), limited ? 'limit' : '', limited ? iso(this.resets) : '');
  }
  failTurn(text, hint, until) {
    const f = friendly(text, this.ai, hint);
    this.endTurn('error', f.text, f.why, until);
    this.set({ phase: f.signedOut ? 'signedOut' : 'ready' });
  }
  /** @param why 'limit', 'signin', 'offline' or 'stopped'  @param until when a limit ends (ISO) */
  endTurn(status, message, why, until) {
    const t = this.turn;
    if (!t) return;
    this.turn = null;
    this.flush(); this.live = null;
    for (const x of this.tools.values()) if (x.step.running) { x.step.running = 0; x.step.failed = status === 'ok' ? x.step.failed : x.step.count; this.showStep(x.step, x.text); }
    this.tools.clear();
    if (t.changes.objects.length || t.changes.files.length) this.put({ kind: 'changes', turn: t.user, ...t.changes });
    this.put({ kind: 'turn', turn: t.user, status, seconds: Math.max(1, Math.round((Date.now() - t.at) / 1000)), message, ...(why ? { why } : {}), ...(until ? { until } : {}), ...(t.open.length ? { open: t.open } : {}) });
  }

  // ---- approvals and questions ----
  onRequest(m) {
    const q = m.request || {};
    if (q.subtype !== 'can_use_tool') return this.write({ type: 'control_response', response: { subtype: 'error', request_id: m.request_id, error: 'Not supported by Agen-Link' } });
    const yes = (input) => this.write({ type: 'control_response', response: { subtype: 'success', request_id: m.request_id, response: { behavior: 'allow', updatedInput: input } } });
    const no = (message) => this.write({ type: 'control_response', response: { subtype: 'success', request_id: m.request_id, response: { behavior: 'deny', message } } });
    this.askFor(q.tool_name, q.input || {}, yes, no, m.request_id);
  }
  /** Goes ahead, or shows a card and waits. yes(input) and no(message) answer the CLI. */
  askFor(tool, input, yes, no, request) {
    let item, key = '';
    if (tool === 'AskUserQuestion') item = { kind: 'question', questions: input.questions || [], status: 'open' };
    else {
      const d = decide(tool, input, { mode: this.session.mode, cwd: this.cfg.cwd, allowed: this.allowed, judge: this.judge });
      if (d.allow) return yes(input);
      key = d.key;
      item = { kind: 'ask', title: d.title, detail: d.detail, code: d.code, status: 'open' };
      // By this Unity knows a yes that comes after a no. A better version of a change to the same file is the same question; anything else only when all of it is the same.
      if (!/^(Write|Edit|MultiEdit|NotebookEdit|Patch)$/.test(tool)) item.act = crypto.createHash('sha256').update(d.key + '\n' + d.code).digest('hex').slice(0, 16);
    }
    this.put(item);
    this.open.set(item.id, { item, yes, no, key, input, request });
    this.set({ phase: 'waiting' });
  }
  settle(id, status, act) {
    const a = this.open.get(id);
    if (!a) return;
    this.open.delete(id);
    a.item.status = status;
    this.put(a.item);
    act(a);
    if (!this.open.size && this.turn && !this.stopping) this.set({ phase: 'working' });
  }
  /** Not 'denied': that is only a click on No, and the next AI is told what the user refused. */
  closeAsks(request) { for (const [id, a] of [...this.open]) if (!request || a.request === request) this.settle(id, 'closed', (x) => { if (!request) x.no(NO); }); }

  // ---- commands from Unity ----
  async handle(c) {
    switch (c.t) {
      case 'send': return this.send(c);
      case 'stop': return this.stop();
      case 'answer':
        return this.settle(c.id, c.allow ? 'allowed' : 'denied', (a) => {
          if (!c.allow) return a.no(NO);
          a.yes(a.input);
          if (!c.forChat) return;
          this.allowed.add(a.key);
          for (const [id, b] of [...this.open]) if (b.key === a.key && b.key) this.settle(id, 'allowed', (x) => x.yes(x.input));
        });
      case 'reply': return this.settle(c.id, 'allowed', (a) => { a.item.answers = c.answers; this.put(a.item); a.yes({ ...a.input, answers: c.answers }); });
      case 'setModel': this.set({ model: c.model }); return this.pushModel(c.model);
      case 'setEffort': this.set({ effort: c.effort }); return this.pushEffort(c.effort);
      case 'setMode':
        if (!['ask', 'auto', 'full'].includes(c.mode)) return undefined;
        this.set({ mode: c.mode });
        if (c.mode === 'full') for (const [id, a] of [...this.open]) if (a.item.kind === 'ask') this.settle(id, 'allowed', (x) => x.yes(x.input));
        return this.child ? this.applyMode() : undefined;
      // Nothing may start the program while it is paused for an update.
      case 'newChat': return this.session.phase === 'paused' ? this.refusePaused() : this.fresh('new');
      case 'pause': return this.pause();
      case 'restart':
        this.closeAsks();
        this.endTurn('error', 'Restarted before this reply finished.');
        this.kill();
        return this.start(this.sid);
      case 'signIn': return this.session.phase === 'paused' ? this.refusePaused() : this.signIn(c);
      case 'signInCode': return this.session.phase === 'paused' ? this.refusePaused() : void (this.login && this.login.code(c.code));
      case 'cancelSignIn': if (this.login) this.login.cancel(); this.login = null; return this.set({ login: null, phase: this.child && this.signedIn !== false ? 'ready' : 'signedOut' });
      case 'signOut': return this.signOut();
      default: return undefined; // from a newer Unity package
    }
  }
  async send(c) {
    this.news = [this.news, c.news].filter(Boolean).join('\n'); // Unity says once that changes were undone, so it is kept until a message takes it along
    if (this.session.phase === 'paused') return this.out({ t: 'rejected', text: c.text, attachments: c.attachments || [], message: `${this.ai} is paused for an update. Send your message again when it's back.` });
    if (this.session.phase !== 'ready') return this.out({ t: 'rejected', text: c.text, attachments: c.attachments || [], message: `${this.ai} isn't ready yet.` });
    let content;
    try { content = toContent(c.text, c.attachments, { cwd: this.cfg.cwd, pdf: this.readsPdf }); }
    catch (e) { return this.out({ t: 'rejected', text: c.text, attachments: c.attachments || [], message: e.message }); }
    const user = this.put({ kind: 'user', text: c.text || '', attachments: (c.attachments || []).map(({ name, kind, path }) => ({ name, kind, path })) });
    const turn = (this.turn = { user: user.id, at: Date.now(), changes: { objects: [], files: [] }, open: [] });
    this.set({ phase: 'working', error: '', title: this.session.title || titleOf(c) });
    // What the user did not write: the last changes were undone, or what was done with another AI (Unity builds and cleans that text).
    const hand = c.handover && String(c.handover.text || '').trim() ? c.handover : null;
    const hidden = [this.news && `[From Agen-Link] ${this.news}`, hand && hand.text].filter(Boolean).join('\n\n');
    if (hidden) {
      const way = await this.tell(content, hidden);
      if (this.turn !== turn) return undefined; // stopped meanwhile, or the program is gone
      if (way) this.news = '';
      else if (this.news) this.put(Object.assign(user, { untold: true })); // so Unity tells it again when this chat comes back in a new helper
      if (way && hand) this.put({ kind: 'handover', from: String(hand.from || ''), text: hand.text, way }); // what Unity goes by: the AI has it. Without it the summary comes again
    }
    return this.deliver(content);
  }
  /**
   * Gives the AI a text that is not the user's words, without breaking their @file and /command. Claude keeps such a message for its
   * next request and does not answer it. @returns how it went, for the item Unity keeps; empty when it can't go with this message
   */
  async tell(content, text) {
    if (number(this.version) < number(HOLDS)) return this.behind(content, text);
    this.held = crypto.randomUUID();
    this.write({ type: 'user', uuid: this.held, isSynthetic: true, shouldQuery: false, client_composed: true, parent_tool_use_id: null, message: { role: 'user', content: [{ type: 'text', text }] } });
    return 'held';
  }
  /** The plain way, for a program that has no better one: a block of its own after the user's words. */
  behind(content, text) { content.push({ type: 'text', text }); return 'behind'; }
  deliver(content) { this.write({ type: 'user', message: { role: 'user', content } }); }
  pushModel(model) { this.control({ subtype: 'set_model', model }); }
  pushEffort(effortLevel) { this.control({ subtype: 'apply_flag_settings', settings: { effortLevel } }); }
  interrupt() { this.control({ subtype: 'interrupt' }); }
  stop() {
    if (!this.turn || this.stopping) return;
    this.stopping = true;
    this.closeAsks();
    this.interrupt();
    // A CLI that ignores the request is restarted; the conversation itself is kept.
    this.stopTimer = setTimeout(() => { this.kill(); this.finishStop(true); this.start(this.sid); }, this.cfg.stopTimeout || STOP_TIMEOUT);
  }
  finishStop(restarting) {
    clearTimeout(this.stopTimer);
    this.stopping = false;
    this.endTurn('stopped', 'Stopped. Anything already added to your scene is still there.', 'stopped');
    if (!restarting) this.set({ phase: 'ready' });
  }
  /** Ends the program, for example while it is updated, but keeps the conversation and everything on screen. Restart continues it. */
  pause() {
    this.closeAsks();
    this.endTurn('stopped', 'Paused before this reply finished.');
    // A sign-in under way would start the program again when it finishes.
    if (this.login) { if (typeof this.login.cancel === 'function') this.login.cancel(); this.login = null; }
    this.kill();
    this.set({ phase: 'paused', error: '', login: null });
  }
  refusePaused() { this.set({ error: `${this.ai} is paused for an update. Try again when it's back.` }); }
  /** @param why 'new' for New chat, 'account' when the account changes: Unity keeps the two apart */
  clear(why = 'new') { clearTimeout(this.stopTimer); this.kill(); this.resetRun(); this.items = []; this.unseen = false; this.news = ''; this.allowed.clear(); this.sid = null; this.session.title = ''; this.out({ t: 'clear', why }); }
  fresh(why) { this.clear(why); return this.start(); }
  signIn(c) {
    if (this.turn || this.session.phase === 'starting') return; // the menu is off then too
    if (this.login) this.login.cancel();
    this.set({ phase: 'signingIn', error: '', login: { url: '' } });
    this.login = account.signIn(this.cfg, c, {
      onUrl: (url) => this.set({ login: { url } }),
      onDone: (ok) => {
        this.login = null;
        if (ok) return this.fresh('account');
        return this.set({ login: null, error: "Sign-in didn't finish. Please try again.", phase: this.child ? 'ready' : 'signedOut' });
      },
    });
  }
  async signOut() {
    if (this.turn) { this.closeAsks(); this.endTurn('stopped', 'Stopped.'); }
    this.clear('account');
    this.set({ phase: 'starting', error: '' });
    await account.signOut(this.cfg);
    const who = await account.status(this.cfg);
    if (who.loggedIn) return this.set({ phase: 'signedOut', account: who, error: 'This PC is still signed in with an API key or another setting, which signing out can\'t remove.' });
    return this.set({ phase: 'signedOut', account: { email: '', plan: '', method: '' } });
  }
}
ChatSession.prototype.readsPdf = true;
module.exports = { ChatSession, friendly, iso, left };
