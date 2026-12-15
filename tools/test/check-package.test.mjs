// Proves tools/check-package.mjs finds each kind of package layout problem, using small
// throwaway git repos so nothing depends on the state of the real one.
import test from 'node:test';
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import crypto from 'node:crypto';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const checker = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', 'check-package.mjs');
const manifest = '{\n  "name": "com.example.pkg",\n  "version": "1.0.0"\n}\n';

function meta(guid = crypto.randomBytes(16).toString('hex')) {
  return `fileFormatVersion: 2\nguid: ${guid}\nDefaultImporter:\n`;
}

// A repo laid out like Agen-Link, with nothing wrong in it.
function goodRepo(t) {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'check-package-'));
  t.after(() => fs.rmSync(root, { recursive: true, force: true }));
  const files = {
    '.gitignore': 'node_modules/\n',
    '.npmignore': '/docs\n/tools\n',
    'package.json': manifest,
    'package.json.meta': meta(),
    'README.md': 'readme\n',
    'README.md.meta': meta(),
    'docs/guide.md': 'not shipped\n',
    'tools/build.mjs': '// not shipped\n',
    'unity-package.meta': meta(),
    'unity-package/package.json': manifest,
    'unity-package/package.json.meta': meta(),
    'unity-package/Editor.meta': meta(),
    'unity-package/Editor/A.cs': 'class A {}\n',
    'unity-package/Editor/A.cs.meta': meta(),
    'unity-package/Helpers~/index.js': '// Unity ignores folders ending in ~\n',
    'unity-package/.hidden': 'Unity ignores names starting with a dot\n',
  };
  for (const [name, text] of Object.entries(files)) write(root, name, text);
  const init = spawnSync('git', ['init', '-q', root], { encoding: 'utf8' });
  assert.equal(init.status, 0, init.stderr);
  return root;
}

function write(root, name, text) {
  fs.mkdirSync(path.dirname(path.join(root, name)), { recursive: true });
  fs.writeFileSync(path.join(root, name), text);
}

function check(root) {
  const r = spawnSync(process.execPath, [checker, root], { encoding: 'utf8' });
  return { code: r.status, lines: r.stdout.split(/\r?\n/).filter(Boolean), stderr: r.stderr };
}

test('a correct layout passes', (t) => {
  const r = check(goodRepo(t));
  assert.equal(r.code, 0, r.lines.join('\n') + r.stderr);
});

test('package.json files that differ fail', (t) => {
  const root = goodRepo(t);
  write(root, 'unity-package/package.json', manifest.replace('1.0.0', '1.0.1'));
  const r = check(root);
  assert.equal(r.code, 1);
  assert.deepEqual(r.lines, ['package.json and unity-package/package.json differ']);
});

test('line endings alone do not count as a difference', (t) => {
  const root = goodRepo(t);
  write(root, 'package.json', manifest.replace(/\n/g, '\r\n'));
  assert.equal(check(root).code, 0);
});

test('a shipped root item without a .meta fails', (t) => {
  const root = goodRepo(t);
  write(root, 'NOTICE', 'notice\n');
  write(root, 'extra/file.txt', 'a folder counts too\n');
  const r = check(root);
  assert.equal(r.code, 1);
  assert.deepEqual(r.lines, ['NOTICE has no .meta', 'extra has no .meta']);
});

test('root items hidden by .npmignore, dotfiles and git-ignored files need no .meta', (t) => {
  const root = goodRepo(t);
  write(root, '.github/ci.yml', 'dotfolder\n');
  write(root, 'docs/more.md', 'hidden by .npmignore\n');
  write(root, 'node_modules/x.js', 'ignored by git, so never shipped\n');
  assert.equal(check(root).code, 0);
});

test('a file or folder under unity-package without a .meta fails', (t) => {
  const root = goodRepo(t);
  write(root, 'unity-package/Editor/B.cs', 'class B {}\n');
  write(root, 'unity-package/Docs/Guide.md', 'new folder and file\n');
  const r = check(root);
  assert.equal(r.code, 1);
  assert.deepEqual(r.lines.sort(), [
    'unity-package/Docs has no .meta',
    'unity-package/Docs/Guide.md has no .meta',
    'unity-package/Editor/B.cs has no .meta',
  ]);
});

test('two .meta files with the same guid fail', (t) => {
  const root = goodRepo(t);
  const guid = 'a'.repeat(32);
  write(root, 'README.md.meta', meta(guid));
  write(root, 'unity-package/Editor/A.cs.meta', meta(guid));
  const r = check(root);
  assert.equal(r.code, 1);
  assert.deepEqual(r.lines, [`README.md.meta and unity-package/Editor/A.cs.meta share the guid ${guid}`]);
});
