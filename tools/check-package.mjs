// Checks that installing from the plain git link gives Unity a clean package:
//   - package.json at the root and unity-package/package.json are the same
//   - every root item Unity receives has a .meta (dotfiles and items hidden by .npmignore are not received)
//   - every file and folder under unity-package/ has a .meta (except names starting with . or ending with ~,
//     which Unity ignores)
//   - no two .meta files share a guid
// Only files git tracks or would add are looked at: git-ignored files never reach users.
//
//   node tools/check-package.mjs [repo folder]
//
// Prints one line per problem and exits 1, or prints one line and exits 0.
import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = path.resolve(process.argv[2] || path.join(path.dirname(fileURLToPath(import.meta.url)), '..'));
const problems = [];

const files = execFileSync('git', ['-C', root, 'ls-files', '--cached', '--others', '--exclude-standard', '-z'],
  { encoding: 'utf8', maxBuffer: 1 << 28 })
  .split('\0')
  .filter((f) => f && fs.existsSync(path.join(root, f))) // a deleted file can still be in the index
  .sort();
const tracked = new Set(files);
const hasMeta = (item) => tracked.has(item + '.meta');
const readText = (file) => fs.readFileSync(path.join(root, file), 'utf8');

// 1. The two package.json files. Line endings alone don't count, since Git may change them on checkout.
const manifests = ['package.json', 'unity-package/package.json'];
const missing = manifests.filter((f) => !tracked.has(f));
for (const f of missing) problems.push(`${f} is missing`);
if (missing.length === 0) {
  const [a, b] = manifests.map((f) => readText(f).replace(/\r\n/g, '\n'));
  if (a !== b) problems.push(`${manifests[0]} and ${manifests[1]} differ`);
}

// 2. Root items. .npmignore is read as a list of plain names, which is all this repo uses.
const npmignore = tracked.has('.npmignore') ? readText('.npmignore').split(/\r?\n/) : [];
const hidden = new Set(npmignore.map((l) => l.trim()).filter((l) => l && !l.startsWith('#'))
  .map((l) => l.replace(/^\/|\/$/g, '')));
for (const name of new Set(files.map((f) => f.split('/')[0]))) {
  if (name.startsWith('.') || name.endsWith('.meta') || hidden.has(name)) continue;
  if (!hasMeta(name)) problems.push(`${name} has no .meta`);
}

// 3. Everything under unity-package/, folders included.
const items = new Set();
for (const f of files) {
  const parts = f.split('/');
  if (parts[0] !== 'unity-package' || parts.length < 2) continue;
  for (let i = 2; i <= parts.length; i++) {
    const name = parts[i - 1];
    if (name.startsWith('.') || name.endsWith('~')) break;
    items.add(parts.slice(0, i).join('/'));
  }
}
for (const item of items) {
  if (!item.endsWith('.meta') && !hasMeta(item)) problems.push(`${item} has no .meta`);
}

// 4. Guids must be unique, or Unity mixes the two assets up.
const owners = new Map();
for (const f of files.filter((name) => name.endsWith('.meta'))) {
  const m = /^guid:\s*(\S+)/m.exec(readText(f));
  if (!m) continue;
  if (owners.has(m[1])) problems.push(`${owners.get(m[1])} and ${f} share the guid ${m[1]}`);
  else owners.set(m[1], f);
}

if (problems.length > 0) {
  console.log(problems.join('\n'));
  process.exit(1);
}
console.log(`Package layout OK (${files.length} files checked).`);
