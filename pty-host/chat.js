// Chat helper: keeps a conversation with the AI alive while Unity recompiles, and serves it to the Chat tab.
// Same framing, token check and localhost-only listening as the terminal host (index.js).
const net = require('node:net');
const { encode, Decoder, T } = require('./protocol');
const { ChatSession } = require('./chat/session');
const { CodexSession } = require('./chat/codex');
const { AntigravitySession } = require('./chat/antigravity');

const TOKEN = process.env.UBCHAT_TOKEN || '';
const CONFIG = JSON.parse(process.env.UBCHAT_CONFIG || '{}');
const PARENT_PID = Number(process.env.UBCHAT_PARENT_PID || 0);
delete process.env.UBCHAT_TOKEN; // the AI's own commands inherit our environment and have no use for it

let client = null;
const write = (sock, event) => { try { sock.write(encode(T.CHAT_EVT, Buffer.from(JSON.stringify(event)))); } catch (_) { /* closing */ } };
const Session = { codex: CodexSession, antigravity: AntigravitySession }[CONFIG.cli] || ChatSession;
const session = new Session(CONFIG, (event) => { if (client) write(client, event); return !!client; });
session.restore(CONFIG.restore); // given after an update, with what the old helper showed

const server = net.createServer((sock) => {
  const dec = new Decoder();
  let authed = false;
  sock.on('data', (chunk) => {
    for (const f of dec.push(chunk)) {
      if (!authed) {
        if (f.type !== T.AUTH || !TOKEN || f.payload.toString() !== TOKEN) { sock.destroy(); return; }
        authed = true;
        if (client) client.destroy();
        client = sock;
        session.flush();
        write(sock, session.snapshot());
        session.lost = false; // said once
      } else if (f.type === T.CHAT_CMD) {
        let command; try { command = JSON.parse(f.payload.toString()); } catch (_) { continue; }
        Promise.resolve(session.handle(command)).catch((e) => session.set({ error: String(e.message || e) }));
      }
    }
  });
  sock.on('close', () => { if (client === sock) client = null; });
  sock.on('error', () => {});
});

const quit = () => { session.kill(); if (session.login) session.login.cancel(); process.exit(0); };
server.listen(0, '127.0.0.1', () => {
  process.stdout.write(`UBCHAT_PORT=${server.address().port}\n`);
  session.start(CONFIG.resume || undefined); // given after an update, to carry on the conversation the old helper had
});
if (PARENT_PID) setInterval(() => { try { process.kill(PARENT_PID, 0); } catch (_) { quit(); } }, 3000);
