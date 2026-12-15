// Checks that installing from the plain git link gives Unity a clean package:
//   - package.json at the root and unity-package/package.json are the same
//   - every root item Unity receives has a .meta (dotfiles and items hidden by .npmignore are not received)
//   - every file and folder under unity-package/ has a .meta (except names starting with . or ending with ~,
//     which Unity ignores)
//   - no two .meta files share a guid
//   - unity-package/Third Party Notices.md holds an exact copy of each generated
//     Helpers~/<name>/THIRD-PARTY-NOTICES.txt, so it never goes stale after a dependency change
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

// 5. Third Party Notices.md copies each generated notice in full, in a ```text block under a heading
//    that ends with "(Helpers~/<name>)". Line endings alone don't count.
const noticesDoc = 'unity-package/Third Party Notices.md';
const generatedNotices = files.filter((f) => /^unity-package\/Helpers~\/[^/]+\/THIRD-PARTY-NOTICES\.txt$/.test(f));
if (generatedNotices.length > 0 && !tracked.has(noticesDoc)) problems.push(`${noticesDoc} is missing`);
else if (generatedNotices.length > 0) {
  const copies = new Map(); // helper name -> text of its block
  let helper = null;
  let block = null;
  for (const line of readText(noticesDoc).replace(/\r\n/g, '\n').split('\n')) {
    if (block !== null) {
      if (line === '```') { copies.set(helper, block.join('\n')); block = null; helper = null; }
      else block.push(line);
      continue;
    }
    const heading = /^## .*\(Helpers~\/([^/)]+)\)\s*$/.exec(line);
    if (heading) helper = heading[1];
    else if (line.startsWith('## ')) helper = null;
    else if (line === '```text' && helper !== null) block = [];
  }
  for (const f of generatedNotices) {
    const text = readText(f).replace(/\r\n/g, '\n').replace(/\n$/, '');
    if (copies.get(f.split('/')[2]) !== text) {
      problems.push(`${noticesDoc} is out of date with ${f.slice('unity-package/'.length)}`);
    }
  }
}

if (problems.length > 0) {
  console.log(problems.join('\n'));
  process.exit(1);
}
console.log(`Package layout OK (${files.length} files checked).`);
