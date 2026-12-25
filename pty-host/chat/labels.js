// Turns tool calls into short plain-English steps. Repeats of the same key merge into one line.
const path = require('node:path');
const { ours } = require('./policy');

const n = (c, one, many) => (c === 1 ? one : `${c} ${many}`);
const fixed = (doing, did) => (c, done) => (done ? did : doing);
const counted = (doing, did, one, many) => (c, done) => `${done ? did : doing} ${n(c, one, many)}`;

const MINE = {
  agen_ping: fixed('Checking the connection', 'Checked the connection'),
  agen_get_project_info: fixed('Looking at your project', 'Looked at your project'),
  agen_recall: fixed('Checking your memory', 'Checked your memory'),
  agen_handover: fixed('Looking up your earlier work', 'Looked up your earlier work'),
  agen_memory_append: fixed('Saving a project note', 'Saved a project note'), // the other two project-notes tools only look: see GROUPS
  agen_read_console: fixed('Reading the Console', 'Read the Console'),
  agen_get_compile_errors: fixed('Checking that it compiles', 'Checked that it compiles'),
  agen_refresh_assets: fixed('Loading the changes into Unity', 'Loaded the changes into Unity'),
  agen_get_scene_hierarchy: fixed('Looking at your scene', 'Looked at your scene'),
  agen_get_selection: fixed('Checking what you have selected', 'Checked what you have selected'),
  agen_find_assets: fixed('Searching your project', 'Searched your project'),
  agen_find_gameobjects: fixed('Searching your scene', 'Searched your scene'),
  agen_get_gameobject: counted('Looking at', 'Looked at', 'an object', 'objects'),
  agen_create_gameobject: counted('Creating', 'Created', 'an object', 'objects'),
  agen_modify_gameobject: counted('Adjusting', 'Adjusted', 'an object', 'objects'),
  agen_delete_gameobjects: fixed('Deleting objects', 'Deleted objects'),
  agen_manage_component: counted('Changing', 'Changed', 'a component', 'components'),
  agen_set_component_properties: counted('Changing', 'Changed', 'some settings', 'groups of settings'),
  agen_set_selection: fixed('Selecting objects', 'Selected objects'),
  agen_capture_screenshot: fixed('Taking a picture of the view', 'Took a picture of the view'),
  agen_run_tests: fixed('Running the tests', 'Ran the tests'),
  agen_execute_code: fixed('Running code in Unity', 'Ran code in Unity'),
  agen_execute_menu_item: fixed('Using a Unity menu', 'Used a Unity menu'),
  agen_apply_fixes: fixed('Applying performance fixes', 'Applied performance fixes'),
  agen_audit_scene: fixed('Checking the scene for slow spots', 'Checked the scene for slow spots'),
  agen_audit_assets: fixed('Checking your files for slow spots', 'Checked your files for slow spots'),
};
// tool -> action -> [doing, did] or [doing, did, one, many]
const BY_ACTION = {
  agen_playmode: {
    play: ['Starting the game', 'Started the game'], stop: ['Stopping the game', 'Stopped the game'],
    pause: ['Pausing the game', 'Paused the game'], unpause: ['Resuming the game', 'Resumed the game'],
    other: ['Checking the game', 'Checked the game'],
  },
  agen_manage_scene: {
    save: ['Saving the scene', 'Saved the scene'], open: ['Opening a scene', 'Opened a scene'],
    create: ['Creating a scene', 'Created a scene'], other: ['Working on the scene', 'Worked on the scene'],
  },
  agen_manage_asset: {
    create_material: ['Creating', 'Created', 'a material', 'materials'], create_prefab: ['Creating', 'Created', 'a prefab', 'prefabs'],
    move: ['Moving', 'Moved', 'a file', 'files'], copy: ['Copying', 'Copied', 'a file', 'files'],
    delete: ['Deleting', 'Deleted', 'a file', 'files'], other: ['Changing', 'Changed', 'a file', 'files'],
  },
  // The user's private memory. A step that did not work is marked by the server, so "Saved" is never shown for a note that was not kept.
  agen_remember: {
    forget: ['Removing a note from your memory', 'Removed a note from your memory'],
    helped: ['Rating a note in your memory', 'Rated a note in your memory'], wrong: ['Rating a note in your memory', 'Rated a note in your memory'],
    other: ['Saving to your memory', 'Saved to your memory'], // save (also when no action is named) and update
  },
};
const GROUPS = [
  ['agen_graph_', 'Studying how your project fits together', 'Studied how your project fits together'],
  ['agen_perf_', 'Measuring performance', 'Measured performance'],
  ['agen_memory_', 'Checking project notes', 'Checked project notes'],
];

/** @returns {{key:string, text:(count:number, done:boolean)=>string}} */
function describe(tool, input) {
  input = input || {};
  const mine = ours(tool);
  if (mine && BY_ACTION[mine]) {
    const a = (Object.hasOwn(BY_ACTION[mine], input.action) && BY_ACTION[mine][input.action]) || BY_ACTION[mine].other;
    return { key: `${mine}:${input.action}`, text: a.length === 2 ? fixed(...a) : counted(...a) };
  }
  if (mine && MINE[mine]) return { key: mine, text: MINE[mine] };
  const group = mine && GROUPS.find((g) => mine.startsWith(g[0]));
  if (group) return { key: group[0], text: fixed(group[1], group[2]) };

  const file = path.win32.basename(String(input.file_path || input.notebook_path || input.path || 'a file'));
  switch (tool) {
    case 'Read': return { key: 'Read ' + file, text: fixed(`Reading ${file}`, `Read ${file}`) };
    case 'Write': return { key: 'Write ' + file, text: fixed(`Writing ${file}`, `Wrote ${file}`) };
    case 'Edit': case 'MultiEdit': case 'NotebookEdit': return { key: 'Edit ' + file, text: fixed(`Changing ${file}`, `Changed ${file}`) };
    case 'Patch': {
      const list = input.changes || [], one = list.length === 1 ? path.win32.basename(String(list[0].path)) : '';
      const all = (kind) => list.length > 0 && list.every((c) => c.kind === kind);
      const [doing, did] = all('add') ? ['Writing', 'Wrote'] : all('delete') ? ['Deleting', 'Deleted'] : ['Changing', 'Changed'];
      return { key: `Patch ${did} ${one || list.length}`, text: fixed(`${doing} ${one || 'files'}`, `${did} ${one || list.length + ' files'}`) };
    }
    case 'Glob': case 'Grep': case 'LS': return { key: 'search', text: fixed('Searching your project', 'Searched your project') };
    case 'Bash': case 'PowerShell': return { key: 'command', text: counted('Running', 'Ran', 'a command', 'commands') };
    case 'WebSearch': return { key: 'web', text: fixed('Searching the web', 'Searched the web') };
    case 'WebFetch': return { key: 'page', text: counted('Reading', 'Read', 'a web page', 'web pages') };
    case 'TodoWrite': case 'update_steps': case 'TaskCreate': case 'TaskUpdate': case 'TaskList': case 'TaskGet':
      return { key: 'plan', text: fixed('Planning the steps', 'Planned the steps') };
    case 'ToolSearch': return { key: 'tools', text: fixed('Getting its tools ready', 'Got its tools ready') };
    case 'Task': case 'Agent': return { key: 'helper', text: counted('Using', 'Used', 'a helper', 'helpers') };
    case 'AskUserQuestion': return { key: 'question', text: fixed('Asking you a question', 'Asked you a question') };
    default: {
      const shown = tool.replace(/^mcp__/, '').replace(/__/g, ' / ');
      return { key: tool, text: (c, done) => `${done ? 'Used' : 'Using'} ${shown}${c > 1 ? ` ${c} times` : ''}` };
    }
  }
}
module.exports = { describe };
