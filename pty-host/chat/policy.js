// Decides which actions may go ahead and which must wait for the person. Anything not listed here asks.
const crypto = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');

// Our own MCP server's tools, and only ours: another server could also expose an "agen_..." name.
const SERVER = 'agenlink';
const PREFIX = `mcp__${SERVER}__`;
const ours = (tool) => (tool.startsWith(PREFIX) ? tool.slice(PREFIX.length) : null);

const GOES_AHEAD = new Set([
  // looking
  'agen_ping', 'agen_get_project_info', 'agen_read_console', 'agen_get_compile_errors', 'agen_get_scene_hierarchy',
  'agen_get_selection', 'agen_find_assets', 'agen_graph_build', 'agen_graph_status', 'agen_graph_query',
  'agen_graph_systems', 'agen_graph_name_systems', 'agen_audit_scene', 'agen_audit_assets', 'agen_perf_start',
  'agen_perf_status', 'agen_perf_report', 'agen_find_gameobjects', 'agen_get_gameobject', 'agen_capture_screenshot',
  'agen_memory_list', 'agen_memory_search', 'agen_memory_append',
  // looking into the user's own private memory (agen_remember is judged by what it is asked to do: see plainRemember)
  'agen_recall',
  // what was done in this project with another AI; Unity shows it only what the user has not left out
  'agen_handover',
  // scene edits that Unity can undo, and running the game
  'agen_create_gameobject', 'agen_modify_gameobject', 'agen_manage_component', 'agen_set_component_properties',
  'agen_set_selection', 'agen_playmode', 'agen_run_tests', 'agen_refresh_assets',
]);
// The CLI's own bookkeeping: touches nothing of the user's.
const INTERNAL = new Set(['TodoWrite', 'TaskCreate', 'TaskUpdate', 'TaskList', 'TaskGet', 'ToolSearch']);
const READERS = new Set(['Read', 'Glob', 'Grep', 'LS']);
const WRITERS = new Set(['Write', 'Edit', 'MultiEdit', 'NotebookEdit']);
const MAX_CODE = 20000;

// agen_remember, the user's private memory. A new note goes ahead: the Editor checks it and keeps it unconfirmed until
// the user approves it. So does a rating. Changing a note, removing one, or saving although a similar note exists
// (force) waits for the person: a poisoned file must not be able to rewrite or remove what the user keeps.
const ADDS_OR_RATES = new Set(['save', 'helped', 'wrong']);
function plainRemember(input) {
  const action = input.action === undefined ? 'save' : input.action;
  if (!ADDS_OR_RATES.has(action)) return false;
  if (input.force !== undefined && input.force !== false) return false;
  // A new note names no existing one. With an id this is no plain save, whatever the Editor would make of it.
  return action !== 'save' || input.id === undefined || input.id === null || input.id === '';
}
/** One line for a card: no line breaks or control characters, and never longer than a title may be. */
const oneLine = (s, max) => String(s == null ? '' : s).replace(/[\p{Cc}\u2028\u2029\s]+/gu, ' ').trim().slice(0, max);
/** What a title names: up to three, and how many more there are. Another assistant is told only the titles of what the user refused. */
function some(names, all = names.length) {
  const shown = names.slice(0, 3).map((n) => oneLine(n, 40));
  if (all > shown.length) shown.push(`${all - shown.length} more`);
  return shown.length > 1 ? `${shown.slice(0, -1).join(', ')} and ${shown.at(-1)}` : shown[0];
}
const NOTE_FIELDS = ['title', 'summary', 'body', 'type', 'tags', 'triggers', 'scope', 'links', 'source'];
function describeRemember(input) {
  const id = oneLine(input.id, 40);
  const sent = NOTE_FIELDS.filter((f) => input[f] !== undefined && input[f] !== null);
  const forced = input.force !== undefined && input.force !== false;
  const [title, asks] = input.action === 'forget' ? ['Remove a note from your memory?', 'wants to remove this note from your memory.']
    : input.action === 'update' ? ['Change a note in your memory?', 'wants to change this note in your memory.']
      : forced && (input.action === undefined || input.action === 'save') ? ['Save a similar note to your memory?', 'wants to save this note although a similar one is in your memory already.']
        : ['Change your memory?', 'wants to change your memory.'];
  return {
    // The key is a fingerprint of the whole request, so "allow for this chat" covers this one change only, and no
    // text of the note is kept in it.
    key: 'memory:' + crypto.createHash('sha256').update(JSON.stringify(input)).digest('hex'),
    title,
    // Everything the user approves stands in the detail, which the card always shows. A code of more than one line
    // would wait behind "Show details" (DrawAsk in ChatThread.cs).
    detail: [asks, ...(input.action === 'forget'
      // The id only: a title that comes with a removal is the caller's word for the note, and could be a lie.
      ? [id && `[${id}]`, "Takes this note out of use. It stays in the Memory tab's archive."]
      // What the note will say in a list, and which parts of it are written. The text itself is read and approved in
      // the Memory tab; until then the note stays unconfirmed.
      : [[id && `[${id}]`, oneLine(input.title, 100)].filter(Boolean).join(' '), oneLine(input.summary, 200), sent.length > 0 && `Changes: ${sent.join(', ')}`]
    )].filter(Boolean).join('\n'),
    code: '',
  };
}

/** Follow links even when the last part of the path does not exist yet. */
function real(p) {
  let dir = path.resolve(p);
  const tail = [];
  for (;;) {
    try { return path.join(fs.realpathSync.native(dir), ...tail); } catch (_) { /* not there yet */ }
    const up = path.dirname(dir);
    if (up === dir) return path.resolve(p);
    tail.unshift(path.basename(dir));
    dir = up;
  }
}
const CONTROL = /[\p{Cc}\u2028\u2029]/u; // every control character, and the two line breaks outside that set
/**
 * True for a path that every program reads the same way. Spaces at either end, a control character or a ~ at the
 * start (a CLI may read it as the home folder) could mean one place to Node and another to the AI.
 */
const plain = (p) => typeof p === 'string' && p === p.trim() && !p.startsWith('~') && !CONTROL.test(p);
/** A path for a card or a key: in full, or exactly as written when it is not plain, so the oddity shows. */
const where = (cwd, p) => (plain(p) ? path.resolve(cwd, p) : JSON.stringify(p));
const nameOf = (cwd, p) => path.basename(plain(p) ? path.resolve(cwd, p) : String(p));
/** Anything that is not a plain path counts as outside. */
function inside(root, p) {
  if (!plain(p)) return false;
  const rel = path.relative(real(root), real(path.resolve(root, p)));
  return rel === '' || (rel !== '..' && !rel.startsWith('..' + path.sep) && !path.isAbsolute(rel));
}

const clip = (s) => {
  s = String(s == null ? '' : s);
  return s.length > MAX_CODE ? s.slice(0, MAX_CODE) + '\n… (shortened)' : s;
};
const mark = (s, m) => String(s == null ? '' : s).split('\n').map((l) => m + l).join('\n');

const relOf = (cwd, p) => path.relative(real(cwd), real(path.resolve(cwd, p))).replace(/\\/g, '/');
const dotted = (rel) => /(^|\/)\./.test(rel);
const unique = (list) => [...new Set(list)];

function describeWrite(tool, input, cwd) {
  // Every path the request names is judged: a tool may use either one.
  const paths = [input.file_path, input.notebook_path].filter((p) => p != null);
  if (!paths.length) paths.push('.');
  const out = paths.filter((p) => !inside(cwd, p));
  const rels = out.length ? [] : unique(paths.map((p) => relOf(cwd, p)));
  const name = nameOf(cwd, paths[0]);
  const folder = rels.length ? path.posix.dirname(rels[0]) : '';
  const exists = !out.length && fs.existsSync(path.resolve(cwd, paths[0]));
  const edits = tool === 'MultiEdit' ? input.edits || [] : tool === 'Edit' ? [input] : null;
  return {
    // Dot folders (.git, .claude) can change what runs later, so "allow for this chat" never covers them.
    key: !out.length && !rels.some(dotted) ? 'files' : 'file:' + unique(paths.map((p) => where(cwd, p).toLowerCase())).join('|'),
    title: exists ? `Change ${name}?` : `Create ${name}?`,
    // Every path is named, also the ones inside the project: the request touches them all.
    detail: out.length ? `wants to write outside your project: ${unique(paths.map((p) => where(cwd, p))).join(' and ')}`
      : rels.length > 1 ? `wants to change ${rels.join(' and ')}.`
        : exists ? `wants to edit ${rels[0]}.`
          : `wants to add ${name} to ${folder === '.' ? 'your project folder' : folder}.`,
    code: clip(edits ? edits.map((e) => mark(e.old_string, '- ') + '\n' + mark(e.new_string, '+ ')).join('\n\n')
      : input.content != null ? input.content : input.new_source),
  };
}

const pathsOf = (input) => (input.changes || []).flatMap((c) => [c.path, c.to]).filter((p) => p != null && p !== '');
function describePatch(input, cwd) {
  const list = input.changes || [], paths = pathsOf(input);
  if (!paths.length) return { key: '', title: 'Change files?', detail: "wants to change files, but didn't say which.", code: '' };
  const out = paths.filter((p) => !inside(cwd, p));
  const rel = (p) => (inside(cwd, p) ? relOf(cwd, p) : where(cwd, p));
  const verb = (c) => (c.kind === 'delete' ? 'Delete' : c.kind === 'add' ? 'Create' : 'Change');
  const deletes = list.some((c) => c.kind === 'delete'), same = list.every((c) => verb(c) === verb(list[0]));
  return {
    key: !out.length && !deletes && !paths.some((p) => dotted(rel(p))) ? 'files' : 'file:' + paths.map((p) => where(cwd, p).toLowerCase()).join('|') + (deletes ? ':delete' : ''),
    title: `${same ? verb(list[0]) : 'Change'} ${list.length === 1 ? nameOf(cwd, paths[0]) : some(list.map((c) => nameOf(cwd, c.path)))}?`,
    detail: out.length ? `wants to write outside your project: ${unique(out.map((p) => where(cwd, p))).join(' and ')}` : list.length === 1 ? `wants to ${verb(list[0]).toLowerCase()} ${rel(paths[0])}.` : `wants to ${same ? verb(list[0]).toLowerCase() : 'change'} ${list.length} files in your project.`,
    code: clip(list.length === 1 ? list[0].diff : list.map((c) => `${verb(c)} ${rel(c.path)}\n${c.diff || ''}`).join('\n\n')),
  };
}

// Details starting with a lower-case verb are shown after the assistant's name ("Claude wants to ...").
function describe(tool, input, cwd) {
  const mine = ours(tool);
  const targets = Array.isArray(input.targets) ? input.targets.map(String) : [];
  if (WRITERS.has(tool)) return describeWrite(tool, input, cwd);
  if (tool === 'Patch') return describePatch(input, cwd);
  if (READERS.has(tool)) {
    const places = placesOf(input);
    const filters = filtersOf(tool, input);
    // The key holds the tool, the places and every filter, so "allow for this chat" covers only this exact request.
    return { key: JSON.stringify([tool, places, filters]), title: 'Look outside your project?', detail: `wants to look at ${places.map((p) => (plain(p) ? p : JSON.stringify(p))).join(' and ') || 'another folder'}.`, code: clip(filters.map((f) => (typeof f === 'string' ? f : JSON.stringify(f))).join('\n')) };
  }
  if (tool === 'Bash' || tool === 'PowerShell') {
    const what = String(input.description || '').trim(), name = oneLine(what, 80).replace(/[.?!]+$/, '');
    return { key: 'cmd:' + input.command, title: name ? `Run a command: ${name}?` : 'Run a command?', detail: 'wants to run a command on your computer' + (what.length > 80 ? `: ${what}` : '.'), code: clip(input.command) };
  }
  if (tool === 'WebFetch') {
    let host = '';
    try { host = new URL(input.url).host; } catch (_) { /* the address is shown below */ }
    return { key: 'web:' + (host || input.url), title: `Open ${host || 'a web page'}?`, detail: 'wants to read a web page.', code: clip(input.url) };
  }
  if (tool === 'WebSearch') return { key: 'websearch', title: 'Search the web?', detail: 'wants to look something up online.', code: clip(input.query) };

  if (mine === 'agen_delete_gameobjects') {
    const names = targets.map((t) => t.split('/').pop()).filter((t) => t && !/^-?\d+$/.test(t));   // the number of an object says nothing to anybody
    return { key: mine, title: names.length ? `Delete ${some(names, targets.length)}?` : targets.length === 1 ? 'Delete an object?' : `Delete ${targets.length} objects?`, detail: 'wants to remove this from your scene.', code: clip(targets.join('\n')) };
  }
  if (mine === 'agen_manage_scene') {
    const title = { save: 'Save your scene?', create: 'Create a new scene?' }[input.action] || (input.path ? `Open ${oneLine(path.posix.basename(String(input.path)), 80)}?` : 'Open another scene?');
    return { key: `${mine}:${input.action}:${!!input.force}`, title, detail: input.force ? 'wants to do this and throw away unsaved changes.' : `wants to ${input.action} a scene.`, code: clip(input.path) };
  }
  if (mine === 'agen_manage_asset') {
    const verb = { move: 'Move', copy: 'Copy', delete: 'Delete' }[input.action] || 'Replace';
    return { key: `${mine}:${input.action}`, title: `${verb} ${path.posix.basename(String(input.path || 'a file'))}?`, detail: "This changes files in your project. Ctrl+Z can't undo it.", code: clip([input.path, input.destination].filter(Boolean).join('\nto ')) };
  }
  if (mine === 'agen_remember') return describeRemember(input);
  if (mine === 'agen_execute_code') return { key: 'code:' + input.code, title: 'Run code inside Unity?', detail: 'wants to run this code in your Editor.', code: clip(input.code) };
  if (mine === 'agen_execute_menu_item') return { key: 'menu:' + input.menuPath, title: input.menuPath ? `Use the menu ${oneLine(input.menuPath, 80)}?` : 'Use a Unity menu?', detail: 'wants to click this menu item.', code: clip(input.menuPath) };
  if (mine === 'agen_apply_fixes') {
    return { key: mine, title: 'Apply performance fixes?', detail: "Ctrl+Z can undo scene changes, but not changes to textures, sounds or models.", code: clip((input.fixes || []).map((f) => `${f.type}  ${f.target}`).join('\n')) };
  }
  const shown = tool.replace(/^mcp__/, '').replace(/__/g, ' / ');
  return { key: 'tool:' + tool, title: `Use ${shown}?`, detail: "wants to use a tool that Agen-Link doesn't know.", code: clip(JSON.stringify(input, null, 2)) };
}

const MAX_COMBINATIONS = 64;
/** Every place a reader names. A call can carry both, and each must be inside the project. */
const placesOf = (input) => [input.file_path, input.path].filter((p) => p != null);
/** The filters of a search: Grep's "glob" or Glob's "pattern", each one a text or a list of texts. */
const filtersOf = (tool, input) => [tool === 'Glob' ? input.pattern : input.glob].flat().filter((f) => f != null);

/**
 * True only for a search filter that cannot match anything outside the project once its braces are expanded.
 * It judges what the filter matches, not how it is spelled; whatever it cannot be sure of asks.
 */
function staysInside(filter) {
  if (typeof filter !== 'string') return false;
  const f = filter.startsWith('!') ? filter.slice(1) : filter; // "!" leaves files out
  if (/[\[\]():~]/.test(f) || CONTROL.test(f)) return false;
  // One level of {a,b}: split into fixed parts and option lists, then expand every combination.
  const parts = [];
  let text = '', options = null;
  for (const ch of f) {
    if (ch === '{') { if (options) return false; parts.push([text]); text = ''; options = []; }
    else if (ch === '}') { if (!options) return false; options.push(text); parts.push(options); text = ''; options = null; }
    else if (ch === ',' && options) { options.push(text); text = ''; }
    else text += ch;
  }
  if (options) return false;
  parts.push([text]);
  let all = [''];
  for (const opts of parts) {
    if (all.length * opts.length > MAX_COMBINATIONS) return false;
    all = all.flatMap((a) => opts.map((o) => a + o));
  }
  // A backslash can be a separator or an escape, so ".." is looked for as written and with every backslash removed.
  return all.every((x) => !/^[\\/]/.test(x) && !x.includes('..') && !x.replace(/\\/g, '').includes('..'));
}

function safe(tool, input, cwd) {
  if (INTERNAL.has(tool)) return true;
  if (READERS.has(tool)) {
    const places = placesOf(input);
    return (places.length ? places : ['.']).every((p) => inside(cwd, p)) && filtersOf(tool, input).every(staysInside);
  }
  const mine = ours(tool);
  if (!mine) return false;
  if (GOES_AHEAD.has(mine)) return true;
  if (mine === 'agen_remember') return plainRemember(input);
  // A new colour means a new material file, so asking each time would be noise. Replacing a file still asks.
  return mine === 'agen_manage_asset' && /^create_(material|prefab)$/.test(input.action || '') && !!input.path && plain(input.path)
    && inside(path.join(cwd, 'Assets'), path.resolve(cwd, input.path)) && !fs.existsSync(path.resolve(cwd, input.path));
}

/**
 * "Approve for me" for a CLI that leaves the judging to us: ordinary edits inside the project, scene edits Unity can
 * undo, and commands that only look. Everything else still asks.
 */
function routine(tool, input, cwd) {
  if (tool === 'Patch') return describePatch(input, cwd).key === 'files';
  if (tool === 'Bash') return input.looksOnly === true;
  return ours(tool) === 'agen_delete_gameobjects' || tool === 'WebSearch';
}

/** @returns {{allow:boolean,key:string,title:string,detail:string,code:string}} */
function decide(tool, input, { mode, cwd, allowed, judge }) {
  input = input || {};
  if (mode === 'full' || safe(tool, input, cwd)) return { allow: true, key: '', title: '', detail: '', code: '' };
  const d = describe(tool, input, cwd);
  return { allow: (!!d.key && allowed.has(d.key)) || (!!judge && mode === 'auto' && routine(tool, input, cwd)), ...d };
}

module.exports = { decide, staysInside, ours, inside, SERVER, GOES_AHEAD };
