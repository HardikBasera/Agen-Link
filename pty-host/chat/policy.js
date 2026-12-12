// Decides which actions may go ahead and which must wait for the person. Anything not listed here asks.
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
  // scene edits that Unity can undo, and running the game
  'agen_create_gameobject', 'agen_modify_gameobject', 'agen_manage_component', 'agen_set_component_properties',
  'agen_set_selection', 'agen_playmode', 'agen_run_tests', 'agen_refresh_assets',
]);
// The CLI's own bookkeeping: touches nothing of the user's.
const INTERNAL = new Set(['TodoWrite', 'TaskCreate', 'TaskUpdate', 'TaskList', 'TaskGet', 'ToolSearch']);
const READERS = new Set(['Read', 'Glob', 'Grep', 'LS']);
const WRITERS = new Set(['Write', 'Edit', 'MultiEdit', 'NotebookEdit']);
const MAX_CODE = 20000;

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
function inside(root, p) {
  const rel = path.relative(real(root), real(path.resolve(root, p)));
  return rel === '' || (rel !== '..' && !rel.startsWith('..' + path.sep) && !path.isAbsolute(rel));
}

const clip = (s) => {
  s = String(s == null ? '' : s);
  return s.length > MAX_CODE ? s.slice(0, MAX_CODE) + '\n… (shortened)' : s;
};
const mark = (s, m) => String(s == null ? '' : s).split('\n').map((l) => m + l).join('\n');

function describeWrite(tool, input, cwd) {
  const full = path.resolve(cwd, input.file_path || input.notebook_path || '.');
  const name = path.basename(full);
  const within = inside(cwd, full);
  const rel = within ? path.relative(real(cwd), real(full)).replace(/\\/g, '/') : full;
  const folder = path.posix.dirname(rel);
  const exists = fs.existsSync(full);
  const edits = tool === 'MultiEdit' ? input.edits || [] : tool === 'Edit' ? [input] : null;
  return {
    // Dot folders (.git, .claude) can change what runs later, so "allow for this chat" never covers them.
    key: within && !/(^|\/)\./.test(rel) ? 'files' : 'file:' + full.toLowerCase(),
    title: exists ? `Change ${name}?` : `Create ${name}?`,
    detail: !within ? `wants to write outside your project: ${full}`
      : exists ? `wants to edit ${rel}.`
        : `wants to add ${name} to ${folder === '.' ? 'your project folder' : folder}.`,
    code: clip(edits ? edits.map((e) => mark(e.old_string, '- ') + '\n' + mark(e.new_string, '+ ')).join('\n\n')
      : input.content != null ? input.content : input.new_source),
  };
}

// Details starting with a lower-case verb are shown after the assistant's name ("Claude wants to ...").
function describe(tool, input, cwd) {
  const mine = ours(tool);
  const targets = Array.isArray(input.targets) ? input.targets.map(String) : [];
  if (WRITERS.has(tool)) return describeWrite(tool, input, cwd);
  if (READERS.has(tool)) {
    const p = input.file_path || input.path || 'another folder';
    return { key: 'read:' + p, title: 'Look outside your project?', detail: `wants to look at ${p}.`, code: '' };
  }
  if (tool === 'Bash' || tool === 'PowerShell') {
    return { key: 'cmd:' + input.command, title: 'Run a command?', detail: 'wants to run a command on your computer' + (input.description ? `: ${input.description}` : '.'), code: clip(input.command) };
  }
  if (tool === 'WebFetch') {
    let host = '';
    try { host = new URL(input.url).host; } catch (_) { /* the address is shown below */ }
    return { key: 'web:' + (host || input.url), title: `Open ${host || 'a web page'}?`, detail: 'wants to read a web page.', code: clip(input.url) };
  }
  if (tool === 'WebSearch') return { key: 'websearch', title: 'Search the web?', detail: 'wants to look something up online.', code: clip(input.query) };

  if (mine === 'agen_delete_gameobjects') {
    return { key: mine, title: targets.length === 1 ? 'Delete an object?' : `Delete ${targets.length} objects?`, detail: 'wants to remove this from your scene.', code: clip(targets.join('\n')) };
  }
  if (mine === 'agen_manage_scene') {
    const title = { save: 'Save your scene?', create: 'Create a new scene?' }[input.action] || 'Open another scene?';
    return { key: `${mine}:${input.action}:${!!input.force}`, title, detail: input.force ? 'wants to do this and throw away unsaved changes.' : `wants to ${input.action} a scene.`, code: clip(input.path) };
  }
  if (mine === 'agen_manage_asset') {
    const verb = { move: 'Move', copy: 'Copy', delete: 'Delete' }[input.action] || 'Replace';
    return { key: `${mine}:${input.action}`, title: `${verb} ${path.posix.basename(String(input.path || 'a file'))}?`, detail: "This changes files in your project. Ctrl+Z can't undo it.", code: clip([input.path, input.destination].filter(Boolean).join('\nto ')) };
  }
  if (mine === 'agen_execute_code') return { key: 'code:' + input.code, title: 'Run code inside Unity?', detail: 'wants to run this code in your Editor.', code: clip(input.code) };
  if (mine === 'agen_execute_menu_item') return { key: 'menu:' + input.menuPath, title: 'Use a Unity menu?', detail: 'wants to click this menu item.', code: clip(input.menuPath) };
  if (mine === 'agen_apply_fixes') {
    return { key: mine, title: 'Apply performance fixes?', detail: "Ctrl+Z can undo scene changes, but not changes to textures, sounds or models.", code: clip((input.fixes || []).map((f) => `${f.type}  ${f.target}`).join('\n')) };
  }
  const shown = tool.replace(/^mcp__/, '').replace(/__/g, ' / ');
  return { key: 'tool:' + tool, title: `Use ${shown}?`, detail: "wants to use a tool that Agen-Link doesn't know.", code: clip(JSON.stringify(input, null, 2)) };
}

function safe(tool, input, cwd) {
  if (INTERNAL.has(tool)) return true;
  if (READERS.has(tool)) {
    const pattern = String((tool === 'Glob' ? input.pattern : input.glob) || '');
    return inside(cwd, input.file_path || input.path || '.') && !path.win32.isAbsolute(pattern) && !/(^|[\\/{,])\.\.([\\/]|$)/.test(pattern);
  }
  const mine = ours(tool);
  if (!mine) return false;
  if (GOES_AHEAD.has(mine)) return true;
  // A new colour means a new material file, so asking each time would be noise. Replacing a file still asks.
  return mine === 'agen_manage_asset' && /^create_(material|prefab)$/.test(input.action || '') && !!input.path
    && inside(path.join(cwd, 'Assets'), path.resolve(cwd, input.path)) && !fs.existsSync(path.resolve(cwd, input.path));
}

/** @returns {{allow:boolean,key:string,title:string,detail:string,code:string}} */
function decide(tool, input, { mode, cwd, allowed }) {
  input = input || {};
  if (mode === 'full' || safe(tool, input, cwd)) return { allow: true, key: '', title: '', detail: '', code: '' };
  const d = describe(tool, input, cwd);
  return { allow: allowed.has(d.key), ...d };
}

module.exports = { decide, ours, inside, SERVER, GOES_AHEAD };
