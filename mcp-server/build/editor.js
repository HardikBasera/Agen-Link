import { readFileSync } from "node:fs";
import { homedir } from "node:os";
import { join } from "node:path";
import { agenLinkRequest, BridgeRefusal } from "./agenLinkClient.js";
// The door to what the Unity Editor keeps private: the user's memory (userMemory.ts) and the record of their earlier
// work (handover.ts). The Editor answers these requests only with the token it wrote for this Windows account.
/** %LOCALAPPDATA%\AgenLink: things the Editor can make again, such as the bridge's token. */
export const localDir = () => process.env.AGEN_LINK_LOCAL_DIR ||
    (process.env.LOCALAPPDATA ? join(process.env.LOCALAPPDATA, "AgenLink") : join(homedir(), "AppData", "Local", "AgenLink"));
/** No Editor to ask: there is no token file, or the Editor that wrote it is no longer running. */
class NoEditor extends Error {
}
// How the Editor's answer to a token it does not know begins. It may just have started its bridge again, with a new token.
const TOKEN_REFUSED = "This request may not ";
const TOOL_TIMEOUT_MS = 8000; // a tool that the AI called
const RELOAD_WAIT_MS = 20000; // how long such a tool waits for an open Editor that is loading its scripts again
export const QUICK_MS = 1500; // what rides on other tools (hints and pinned rules) may not hold them up for longer
/**
 * The bridge's token for this Editor session. The Editor writes it for this Windows account whenever the bridge
 * starts, with a new token each time, so it is read afresh for every request and never kept or logged. The first
 * line is the token, the second the process id of the Editor that wrote it. Empty when there is no file, and also
 * when that Editor is gone (it crashed and left the file behind): whoever holds the port now must get neither the
 * token nor a note. A file with one line (an older Editor) is taken as it is.
 */
export function readToken(port) {
    try {
        const lines = readFileSync(join(localDir(), "bridge", `port-${port}.token`), "utf8").split("\n");
        const token = lines[0].trim();
        const editor = (lines[1] ?? "").trim();
        if (token === "" || token.length > 512 || (editor !== "" && !isRunning(editor)))
            return "";
        lastEditor = editor;
        return token;
    }
    catch {
        return "";
    }
}
let lastEditor = ""; // the process id of the Editor whose token was read last
/** Looks once which Editor is open, so that the first request already knows whether waiting for it makes sense. */
export function noteEditor(port) {
    readToken(port);
}
/**
 * The token for a tool that the AI called. The Editor takes its token away before it loads its scripts again, and that is
 * just when an AI has finished a script and saves what it learned. So while the Editor seen last still runs, its new
 * token is waited for. No waiting when that Editor was closed, or when none was seen.
 */
export async function tokenInTime(port) {
    const until = Date.now() + RELOAD_WAIT_MS;
    for (;;) {
        const token = readToken(port);
        if (token !== "" || lastEditor === "" || !isRunning(lastEditor) || Date.now() >= until)
            return token;
        await new Promise((r) => setTimeout(r, 200));
    }
}
/**
 * True when the process with this id runs. Anything that is not a plain process id counts as not running, and so does
 * a process this account may not signal: the Editor runs as the same Windows user as this server, so it is not that one.
 */
function isRunning(id) {
    const pid = /^[0-9]{1,10}$/.test(id) ? Number(id) : 0;
    if (pid <= 0 || pid > 0x7fffffff)
        return false;
    try {
        process.kill(pid, 0); // signal 0 only asks; it ends nothing
        return true;
    }
    catch {
        return false;
    }
}
/**
 * One request with the token. Rejects with NoEditor when there is nobody to ask (nothing is sent then), with BridgeRefusal
 * when the Editor said no, with another error when no answer came.
 * The token is read for this request. When the Editor does not know it, the file is read once more and the request
 * sent a second time, never a third: a refused request was not carried out, so sending it again is safe.
 * @param quick for what rides on other tools: no waiting for an Editor that loads its scripts again
 * @param limitMs how long the answer may take
 */
export async function ask(port, command, params, quick = false, limitMs = quick ? QUICK_MS : TOOL_TIMEOUT_MS) {
    const send = async () => {
        const token = quick ? readToken(port) : await tokenInTime(port);
        if (!token)
            throw new NoEditor();
        return agenLinkRequest(port, command, params, limitMs, {
            top: { token },
            connectBudgetMs: quick ? QUICK_MS : undefined,
        });
    };
    try {
        return await send();
    }
    catch (err) {
        if (!(err instanceof BridgeRefusal) || !err.message.startsWith(TOKEN_REFUSED))
            throw err;
        return send();
    }
}
