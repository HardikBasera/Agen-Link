// Works out which objects and files a finished tool call touched, for the "What changed" card.
const { ours } = require('./policy');

const parse = (s) => { try { return JSON.parse(s) || {}; } catch (_) { return {}; } };
const leaf = (p) => String(p || '').split('/').pop();
const isId = (t) => /^-?\d+$/.test(String(t));

function collect(tool, input, resultText) {
  const out = { objects: [], files: [] };
  input = input || {};
  if (['Write', 'Edit', 'MultiEdit', 'NotebookEdit'].includes(tool)) {
    const file = input.file_path || input.notebook_path;
    const isNew = tool === 'Write' && !/has been updated/.test(resultText || '');
    if (file) out.files.push({ path: file, verb: isNew ? 'Created' : 'Changed' });
    return out;
  }
  if (tool === 'Patch') {
    for (const c of input.changes || []) out.files.push({ path: c.to || c.path, verb: { add: 'Created', delete: 'Removed' }[c.kind] || (c.to ? 'Moved' : 'Changed') });
    return out;
  }
  const mine = ours(tool);
  if (!mine) return out;
  const r = parse(resultText);
  const add = (id, name, verb) => { if (name) out.objects.push({ id: typeof id === 'number' ? id : 0, name, verb }); };

  if (mine === 'agen_create_gameobject') add(r.instanceID, r.name || input.name, 'Added');
  else if (mine === 'agen_modify_gameobject') add(r.instanceID, r.name, 'Changed');
  else if (mine === 'agen_delete_gameobjects') (r.results || []).filter((x) => x.ok).forEach((x) => add(0, leaf(x.path), 'Removed'));
  else if (mine === 'agen_set_component_properties' || mine === 'agen_manage_component') {
    // Only the reference is known here; Unity turns "#id" into the object's name when it draws the card.
    for (const t of Array.isArray(input.targets) ? input.targets : [input.target]) {
      if (t != null) add(isId(t) ? Number(t) : 0, isId(t) ? '#' + t : leaf(t), 'Changed');
    }
  } else if (mine === 'agen_manage_asset' && r.ok !== false) {
    out.files.push({ path: input.destination || input.path, verb: { delete: 'Removed', move: 'Moved' }[input.action] || 'Created' });
  }
  return out;
}

/** Merge into a running list: the first verb wins, except that Removed always does. */
function merge(total, add) {
  for (const o of add.objects) {
    const hit = total.objects.find((x) => (o.id && x.id === o.id) || ((!o.id || !x.id) && x.name === o.name));
    if (!hit) { total.objects.push(o); continue; }
    if (o.verb === 'Removed') hit.verb = o.verb;
    if (hit.name.startsWith('#') && !o.name.startsWith('#')) hit.name = o.name;
  }
  for (const f of add.files) {
    const hit = total.files.find((x) => x.path === f.path);
    if (!hit) total.files.push(f);
    else if (f.verb === 'Removed') hit.verb = f.verb;
  }
  return total;
}
module.exports = { collect, merge };
