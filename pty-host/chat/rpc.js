// What Codex and Antigravity have in common: JSON-RPC, one message per line, with requests going both ways.
const { spawn } = require('node:child_process');
const { ChatSession } = require('./session');

const TIMEOUT = 60000;
const LOGIN_TIMEOUT = 10 * 60000;
const CLIENT = { name: 'agen-link', title: 'Agen-Link', version: '1' };

class RpcSession extends ChatSession {
  /** Resolves to the result, or to {error} - never rejects. */
  request(method, params, timeout = TIMEOUT) {
    return new Promise((resolve) => {
      const id = this.nextId++;
      const timer = timeout ? setTimeout(() => { this.ctl.delete(id); resolve({ error: { message: `${this.ai} didn't answer.` } }); }, timeout) : null;
      // A request whose program was stopped (a pause in the middle of a sign-in) must not keep this process alive.
      if (timer && timer.unref) timer.unref();
      this.ctl.set(id, (r) => { clearTimeout(timer); resolve(r.error || r.subtype === 'error' ? { error: r.error || { message: '' } } : r.result || {}); });
      this.write({ jsonrpc: '2.0', id, method, params });
    });
  }
  notify(method, params) { this.write({ jsonrpc: '2.0', method, params }); }
  reply(id, result) { this.write({ jsonrpc: '2.0', id, result }); }
  refuse(m) { if (m.method && m.id !== undefined) this.write({ jsonrpc: '2.0', id: m.id, error: { code: -32601, message: 'Not supported by Agen-Link' } }); }

  onMessage(m) {
    if (!m.method) {
      const done = this.ctl.get(m.id);
      this.ctl.delete(m.id);
      if (done) done(m);
    } else if (m.id !== undefined) this.onAsked(m.method, m.params || {}, m);
    else this.onNote(m.method, m.params || {});
  }

  // ---- streamed text ----
  stream(id, text) {
    if (!text) return;
    if (!this.live || this.liveId !== id) { this.flush(); this.live = this.put({ kind: 'text', text: '' }); this.liveId = id; }
    this.delta(text);
  }

  // ---- the helper makes the decisions, so a change of mode needs nothing from the CLI ----
  async applyMode() { /* see decide() */ }
  pushModel() { /* sent with the next message */ }
  pushEffort() { /* sent with the next message */ }

  openBrowser(url) {
    if (!/^https:\/\//.test(url) || process.env.AGEN_LINK_NO_BROWSER) return;
    const [exe, args] = process.platform === 'win32' ? ['rundll32.exe', ['url.dll,FileProtocolHandler', url]] : [process.platform === 'darwin' ? 'open' : 'xdg-open', [url]];
    spawn(exe, args, { windowsHide: true, stdio: 'ignore' }).on('error', () => {});
  }
}
RpcSession.prototype.judge = true;
RpcSession.prototype.quietErrors = true; // stderr is full of unrelated warnings, such as other MCP servers wanting a login
module.exports = { RpcSession, CLIENT, LOGIN_TIMEOUT };
