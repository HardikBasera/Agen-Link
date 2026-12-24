import { z } from "zod";
import { randomUUID } from "node:crypto";
import { appendFileSync, existsSync, mkdirSync, readFileSync } from "node:fs";
import { join } from "node:path";
import { Says } from "./says.js";
import { holdsSecret } from "./secrets.js";
import type { ToolDef } from "./tools.js";

// The PROJECT notes: shared, model-agnostic, plain text inside one Unity project. These tools are pure filesystem
// ops — deliberately NOT routed through the Unity bridge — so they work even when the Editor is "parked" (unfocused)
// and stalls bridge calls. Every AI CLI points at this same MCP server, so all of them read and write one store.
// Not to be confused with the user's personal memory in userMemory.ts, which is private and lives outside projects.

interface MemoryEntry {
  id: string;
  ts: string;
  author: string;
  scope?: string;
  tags?: string[];
  text: string;
}

// Trust AGEN_LINK_PROJECT_ROOT only when this process is actually running inside that project.
// The Antigravity CLI reads a GLOBAL config (~/.gemini/config/mcp_config.json) holding the env of the
// LAST Unity-started project — if the user runs agy standalone in some other folder, that stale root
// must not receive this session's memory. cwd is the CLI's launch dir (the real project), so fall back
// to it whenever cwd is outside the env root.
export const projectRoot = (): string => {
  const env = process.env.AGEN_LINK_PROJECT_ROOT;
  const cwd = process.cwd();
  if (!env) return cwd;
  const norm = (p: string) => p.replace(/\\/g, "/").replace(/\/+$/, "").toLowerCase();
  return (norm(cwd) + "/").startsWith(norm(env) + "/") ? env : cwd;
};
const author = (): string => process.env.AGEN_LINK_CLI ?? "unknown";
const memoryDir = (): string => join(projectRoot(), "AgenLink~", "memory");
const storePath = (): string => join(memoryDir(), "memory.jsonl");

/** Every note in the file, oldest first. A line that is not a note (damaged, or edited by hand) is left out. */
function readEntries(): MemoryEntry[] {
  const p = storePath();
  if (!existsSync(p)) return [];
  const out: MemoryEntry[] = [];
  for (const line of readFileSync(p, "utf8").split("\n")) {
    const s = line.trim();
    if (!s) continue;
    try {
      const e = JSON.parse(s) as MemoryEntry | null;
      if (typeof e === "object" && e !== null && typeof e.text === "string") out.push(e);
    } catch {
      /* skip malformed line */
    }
  }
  return out;
}

// What one call may hand to the AI. A search used to return up to 20 whole notes of 8,192 characters each: about
// 160 KB that the user pays for, in one call.
const DEFAULT_NOTES = 5;
const MAX_NOTES = 10;
const MAX_NOTE_CHARS = 600;
const MAX_RESULT_CHARS = 6000; // of the answer as index.ts sends it: JSON.stringify(result, null, 2)

/** The text, or its beginning and "…". Never cuts a character in two. */
function cut(value: unknown, max: number): string {
  const s = typeof value === "string" ? value : value === undefined || value === null ? "" : String(value);
  if (s.length <= max) return s;
  const last = s.charCodeAt(max - 1);
  return s.slice(0, last >= 0xd800 && last <= 0xdbff ? max - 1 : max) + "…";
}

const scopeOf = (e: MemoryEntry): string | undefined => (e.scope === undefined || e.scope === null ? undefined : String(e.scope));
const tagsOf = (e: MemoryEntry): string[] => (Array.isArray(e.tags) ? e.tags.filter((t): t is string => typeof t === "string") : []);

/** A note as it is shown: every field has a limit, so one odd line in the file cannot fill the answer. */
function shown(e: MemoryEntry): Record<string, unknown> {
  const tags = tagsOf(e).slice(0, 8).map((t) => cut(t, 40));
  const scope = scopeOf(e);
  return {
    id: cut(e.id, 40),
    ts: cut(e.ts, 30),
    author: cut(e.author, 40),
    ...(scope === undefined ? {} : { scope: cut(scope, 60) }),
    ...(tags.length > 0 ? { tags } : {}),
    text: cut(e.text, MAX_NOTE_CHARS),
  };
}

/**
 * The first few of the notes found, cut to size: five unless a limit is given, ten at most, and never more than
 * 6,000 characters in all. When notes were left out, the last line says how many and how to get at them.
 */
function fewOf(found: MemoryEntry[], limit: unknown, narrow: string): Record<string, unknown> {
  const wanted = typeof limit === "number" && limit >= 1 ? Math.floor(limit) : DEFAULT_NOTES;
  const results = found.slice(0, Math.min(wanted, MAX_NOTES)).map(shown);
  const answer = (): Record<string, unknown> => {
    const more = found.length - results.length;
    return more > 0 ? { count: results.length, results, more: `${more} more ${more === 1 ? "note is" : "notes are"} not shown. ${narrow}` } : { count: results.length, results };
  };
  while (results.length > 1 && JSON.stringify(answer(), null, 2).length > MAX_RESULT_CHARS) results.pop();
  return answer();
}

const NOT_SAVED = "Not saved: this looks like it holds a password or key. Project notes are plain text inside the project.";

// The wording of the three descriptions was tested with Claude and ChatGPT: with it, no personal note went into the
// project file (before: 16 of 18). Keep the meaning when changing a word. The last sentences depend on whether the
// user's personal memory is on, so userMemory.ts sets them when the server starts (describeProjectNotes).
const APPEND =
  "Save a note about THIS Unity project only. It is stored inside the project folder, where teammates and the other " +
  "AI CLIs working on this project can read it. Use it for facts that are true only here: where a system or asset " +
  "lives, a design or architecture decision of this game, a gotcha of this project. Do NOT put the user's personal " +
  "preferences, working style or general Unity lessons here: ";
const PERSONAL_GO = {
  learn: "those go to agen_remember.",
  use: "they belong in the user memory, where saving is switched off for this project: do not save them, tell the user instead.",
  off: "they belong in the user memory, which is switched off: do not save them, tell the user instead.",
};
const SEARCH =
  "Search THIS project's notes (facts about this game saved earlier by any AI CLI). Call it when you need to know " +
  "where something lives or why this project is built the way it is, before re-reading many files. Not needed for " +
  "simple editor operations.";
const SEARCH_ELSEWHERE = " The user's own preferences and general lessons are in agen_recall, not here.";

/** Sets the sentences that name the personal memory's tools: only the tools that are really listed are named. */
export function describeProjectNotes(tools: ToolDef[], mode: "learn" | "use" | "off"): void {
  for (const tool of tools) {
    if (tool.name === "agen_memory_append") tool.description = APPEND + PERSONAL_GO[mode];
    if (tool.name === "agen_memory_search") tool.description = SEARCH + (mode === "off" ? "" : SEARCH_ELSEWHERE);
  }
}

export const memoryTools: ToolDef[] = [
  {
    name: "agen_memory_append",
    description: APPEND + PERSONAL_GO.off,
    schema: {
      text: z.string().min(1).describe("The note to remember (a focused fact or decision)."),
      tags: z.array(z.string()).optional().describe("Optional keywords to aid later search."),
      scope: z.string().optional().describe("Optional area/system this note is about (e.g. 'combat', 'ui')."),
    },
    run: async (_port, a) => {
      const entry: MemoryEntry = {
        id: randomUUID(),
        ts: new Date().toISOString(),
        author: author(),
        scope: a.scope ? String(a.scope) : undefined,
        tags: Array.isArray(a.tags) ? (a.tags as unknown[]).map(String) : undefined,
        text: String(a.text ?? "").slice(0, 8192),
      };
      // Everything that would be written is checked, as one text: a secret may sit in a tag as well as in the note.
      // The answer never repeats what was found.
      if (holdsSecret([entry.text, ...(entry.tags ?? []), entry.scope ?? ""].join("\n"))) throw new Says(NOT_SAVED);
      mkdirSync(memoryDir(), { recursive: true });
      appendFileSync(storePath(), JSON.stringify(entry) + "\n", "utf8");
      return { ok: true, id: entry.id };
    },
  },
  {
    name: "agen_memory_search",
    description: SEARCH,
    schema: {
      query: z.string().min(1).describe("Keywords to search for."),
      limit: z.number().int().positive().optional().describe("Max results (default 5, at most 10)."),
      scope: z.string().optional().describe("Restrict to this scope."),
    },
    run: async (_port, a) => {
      const scope = a.scope ? String(a.scope) : undefined;
      const terms = String(a.query ?? "")
        .toLowerCase()
        .split(/\s+/)
        .filter(Boolean);
      const found = readEntries()
        .filter((e) => !scope || scopeOf(e) === scope)
        .map((e) => {
          const hay = `${e.text} ${tagsOf(e).join(" ")} ${scopeOf(e) ?? ""}`.toLowerCase();
          return { e, score: terms.reduce((n, t) => n + (hay.includes(t) ? 1 : 0), 0) };
        })
        .filter((x) => x.score > 0)
        .sort((x, y) => y.score - x.score || String(y.e.ts).localeCompare(String(x.e.ts)))
        .map((x) => x.e);
      return fewOf(found, a.limit, "To narrow the search, use more exact words or a scope.");
    },
  },
  {
    name: "agen_memory_list",
    description: "List the newest notes of THIS project (newest first), optionally filtered by scope.",
    schema: {
      limit: z.number().int().positive().optional().describe("Max results (default 5, at most 10)."),
      scope: z.string().optional().describe("Restrict to this scope."),
    },
    run: async (_port, a) => {
      const scope = a.scope ? String(a.scope) : undefined;
      const found = readEntries()
        .filter((e) => !scope || scopeOf(e) === scope)
        .reverse();
      return fewOf(found, a.limit, "Pass a scope, or use agen_memory_search with a few words.");
    },
  },
];
