import { z } from "zod";
import { existsSync } from "node:fs";
import { join } from "node:path";
import { BridgeRefusal } from "./agenLinkClient.js";
import { ask, localDir } from "./editor.js";
import { projectRoot } from "./memory.js";
import { HANDOVER, HANDOVER_NOT_NOW, handoverSentence, HANDOVER_WAITING, NO_EARLIER_WORK } from "./says.js";
import type { ToolDef } from "./tools.js";

// The door to the record of what the user did in this project in other conversations, also with other AIs. The Unity
// Editor keeps that record, writes the text and decides who may read it. Nothing of it passes through the environment
// or a command line: the launcher only names the AIs whose work waits (AGEN_LINK_HANDOVER, in the Terminal).

// Unity writes the text on its main thread, and the bridge gives that 12 seconds. Hanging up before would leave Unity in the
// belief that the AI has read it.
const ANSWER_MS = 15000;

/** The user's switch. Unity keeps it as a file. */
const switchedOff = (): boolean => existsSync(join(localDir(), "handover", "off.flag"));

/**
 * The sentence that sends a newly started AI to the tool, or undefined when nothing waits for it. Gemini's settings file
 * is shared by every folder, so the names in it count only inside the project they were written for.
 */
export function handoverInstructions(): string | undefined {
  const from = process.env.AGEN_LINK_HANDOVER;
  return from && !switchedOff() && projectRoot() === process.env.AGEN_LINK_PROJECT_ROOT ? handoverSentence(from) : undefined;
}

/** Every failure is a plain sentence and no error: an AI that cannot read the record has to go on with the user's request. */
async function read(port: number, page: unknown): Promise<string> {
  if (switchedOff()) return NO_EARLIER_WORK;
  try {
    const data = await ask(port, "handover_read", {
      page: page ?? 0,
      view: process.env.AGEN_LINK_VIEW ?? "terminal",
      cli: process.env.AGEN_LINK_CLI ?? "",
    }, false, ANSWER_MS);
    const text = (data as { text?: unknown } | null)?.text;
    return typeof text === "string" && text !== "" ? text : HANDOVER_NOT_NOW;
  } catch (err) {
    return err instanceof BridgeRefusal ? `${err.message} Go on without it.` : HANDOVER_NOT_NOW;
  }
}

/** Adds the tool, unless the user switched the handover off. */
export function addHandover(tools: ToolDef[]): void {
  if (switchedOff()) return;
  const sentence = handoverInstructions();
  tools.push({
    name: "agen_handover",
    description: sentence ? `${sentence} ${HANDOVER_WAITING}` : HANDOVER,
    schema: { page: z.number().int().min(0).optional() },
    annotations: { readOnlyHint: true },
    // Gemini shows its model neither the instructions nor a tool's description, unless the tool carries this mark. Claude
    // calls a marked tool at once instead of searching for it first. In every other session the mark would only cost.
    meta: sentence ? { "antigravity/alwaysLoad": true, "anthropic/alwaysLoad": true } : undefined,
    run: (port, a) => read(port, a.page),
  });
}
