import net from "node:net";
import { randomUUID } from "node:crypto";
import { projectRoot } from "./memory.js";

export interface AgenLinkResponse {
  id: string;
  ok: boolean;
  data?: unknown;
  error?: string;
}

/** The Editor answered, and its answer was a refusal. Every other failure means that no answer came at all. */
export class BridgeRefusal extends Error {}
/** The request reached the Editor and no answer came back (too slow, or the connection ended): it may have been carried out. */
export class BridgeSilence extends Error {}

export interface RequestOptions {
  /** Extra top-level fields of the request line, beside id, command, params and project (the memory's token). */
  top?: Record<string, unknown>;
  /** How long a refused connection is retried (default 10 s). Short for a request that only rides on another tool. */
  connectBudgetMs?: number;
}

const CONNECT_BUDGET_MS = 10000;
const CONNECT_BACKOFFS_MS = [250, 500, 1000, 2000];

/**
 * Open a socket to the in-editor Agen-Link, retrying transient CONNECT failures.
 *
 * The Unity listener stops and rebinds on every domain reload (script recompile) — a ~1-5s window in which
 * connect fails with ECONNREFUSED. A tool call that lands in that window should ride it out, not error: a
 * flaky-feeling tool trains the CLI to stop calling tools and ask the user / write scripts instead. We only
 * ever retry the CONNECT, never a request that was already written (see agenLinkRequest) — re-sending a
 * mutation like create_gameobject could execute it twice.
 */
function connectWithRetry(port: number, budgetMs = CONNECT_BUDGET_MS): Promise<net.Socket> {
  const start = Date.now();
  let attempt = 0;

  return new Promise((resolve, reject) => {
    const tryOnce = () => {
      const socket = net.createConnection({ host: "127.0.0.1", port });
      let done = false;

      const onConnect = () => {
        if (done) return;
        done = true;
        socket.removeListener("error", onError);
        resolve(socket);
      };

      const onError = (err: Error) => {
        if (done) return;
        done = true;
        socket.removeListener("connect", onConnect);
        socket.destroy();

        const elapsed = Date.now() - start;
        if (elapsed >= budgetMs) {
          reject(
            new Error(
              `Cannot reach the Agen-Link on 127.0.0.1:${port} (${err.message}). Retried for ` +
                `${Math.round(budgetMs / 1000)}s — open your Unity project and the Agen-Link window, then try again.`,
            ),
          );
          return;
        }
        const backoff = CONNECT_BACKOFFS_MS[Math.min(attempt, CONNECT_BACKOFFS_MS.length - 1)];
        attempt++;
        setTimeout(tryOnce, Math.min(backoff, Math.max(0, budgetMs - elapsed)));
      };

      socket.once("connect", onConnect);
      socket.once("error", onError);
    };

    tryOnce();
  });
}

/**
 * Send one command to the in-editor Agen-Link and await one response.
 *
 * Connect-per-request: the Unity listener restarts on every domain reload, so opening a fresh socket each
 * call is the most resilient approach — there is no stale connection to recover. The response timer starts
 * only AFTER a connection is established, so a slow reconnect does not eat into the command's own timeout.
 */
export function agenLinkRequest(
  port: number,
  command: string,
  params: Record<string, unknown> = {},
  timeoutMs = 15000,
  options: RequestOptions = {},
): Promise<unknown> {
  const id = randomUUID();

  return connectWithRetry(port, options.connectBudgetMs).then(
    (socket) =>
      new Promise<unknown>((resolve, reject) => {
        let buffer = "";
        let settled = false;

        const finish = (fn: () => void) => {
          if (settled) return;
          settled = true;
          clearTimeout(timer);
          socket.removeAllListeners();
          socket.destroy();
          fn();
        };

        const timer = setTimeout(() => {
          finish(() =>
            reject(
              new BridgeSilence(
                `Agen-Link timed out after ${timeoutMs}ms on 127.0.0.1:${port}. The Unity Editor most likely ` +
                  `parked its main thread because its window is unfocused or has been idle — a backgrounded ` +
                  `Editor stops processing until it regains focus. Click the Unity Editor window once to wake ` +
                  `it, then retry. (If you just edited scripts it may instead be mid-recompile — retry shortly.)`,
              ),
            ),
          );
        }, timeoutMs);

        socket.on("data", (chunk: Buffer) => {
          buffer += chunk.toString("utf8");
          const nl = buffer.indexOf("\n");
          if (nl < 0) return; // wait for the full line
          const line = buffer.slice(0, nl);
          let resp: AgenLinkResponse;
          try {
            resp = JSON.parse(line) as AgenLinkResponse;
          } catch (e) {
            finish(() => reject(new Error(`Agen-Link sent malformed JSON: ${(e as Error).message}`)));
            return;
          }
          if (resp.ok) finish(() => resolve(resp.data));
          else finish(() => reject(new BridgeRefusal(resp.error ?? "Agen-Link returned an error")));
        });

        socket.on("error", (err: Error) => {
          finish(() =>
            reject(
              new BridgeSilence(
                `Lost the Agen-Link connection on 127.0.0.1:${port} (${err.message}). ` +
                  `Open your Unity project and the Agen-Link window, then try again.`,
              ),
            ),
          );
        });

        socket.on("close", () => {
          finish(() =>
            reject(
              new BridgeSilence(
                "Agen-Link closed the connection before responding — this usually means the Editor is doing a " +
                  "domain reload (a recompile after a script change). The bridge restarts within a few seconds; " +
                  "call the tool again — do not switch to another approach.",
              ),
            ),
          );
        });

        // The project folder lets the Editor refuse a request meant for another open Unity project.
        socket.write(JSON.stringify({ id, command, params, project: projectRoot(), ...options.top }) + "\n");
      }),
  );
}
