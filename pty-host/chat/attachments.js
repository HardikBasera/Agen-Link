// Builds what the AI receives for a message with attachments. Files are only read from the project folder
// (Unity copies anything else into AgenLink~/attachments first).
const fs = require('node:fs');
const path = require('node:path');
const { inside } = require('./policy');

const MAX_COUNT = 10;
const MAX_BYTES = 20 * 1024 * 1024;
const MAX_IMAGE = 3.75 * 1024 * 1024; // 5 MB once encoded
const MAX_PDF_TOTAL = 20 * 1024 * 1024; // keeps the whole request under 32 MB once encoded
const MEDIA = { '.png': 'image/png', '.jpg': 'image/jpeg', '.jpeg': 'image/jpeg', '.gif': 'image/gif', '.webp': 'image/webp' };

function toContent(text, list, { cwd, pdf = true }) {
  list = list || [];
  if (list.length > MAX_COUNT) throw new Error(`You can add up to ${MAX_COUNT} attachments to a message.`);
  const blocks = [], notes = [];
  let pdfTotal = 0;
  for (const a of list) {
    if (a.kind === 'unity') { notes.push(`Unity object: ${a.text || a.name}`); continue; }
    if (a.kind === 'note') { notes.push(`${a.name}:\n${a.text}`); continue; }
    const full = path.resolve(cwd, a.path || '');
    if (!a.path || !inside(cwd, full)) throw new Error(`${a.name} couldn't be attached because it's outside your project.`);
    let size;
    try { size = fs.statSync(full).size; }
    catch (_) { throw new Error(`${a.name} is no longer there. Remove it and add it again.`); }
    if (size > MAX_BYTES) throw new Error(`${a.name} is too big. Each attachment can be up to 20 MB.`);

    const rel = path.relative(cwd, full).replace(/\\/g, '/');
    const media = MEDIA[path.extname(full).toLowerCase()];
    if (a.kind === 'image' && media && size <= MAX_IMAGE) {
      blocks.push({ type: 'image', source: { type: 'base64', media_type: media, data: fs.readFileSync(full).toString('base64') } });
      notes.push(`Picture "${a.name}" (also at ${rel})`);
    } else if (a.kind === 'pdf' && pdf && pdfTotal + size <= MAX_PDF_TOTAL) {
      pdfTotal += size;
      blocks.push({ type: 'document', source: { type: 'base64', media_type: 'application/pdf', data: fs.readFileSync(full).toString('base64') }, title: a.name });
    } else notes.push(`File "${a.name}" at ${rel}`);
  }
  const extra = notes.length ? `\n\n[Attached by the user]\n${notes.map((x) => '- ' + x).join('\n')}` : '';
  blocks.push({ type: 'text', text: (text || 'Please look at what I attached.') + extra });
  return blocks;
}
module.exports = { toContent, MAX_COUNT, MAX_BYTES };
