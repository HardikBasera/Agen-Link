import { test } from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..');
const repo = 'https://github.com/HardikBasera/Agen-Link';

// Without these, Package Manager's Documentation, Changelog and Licenses links open the local copy in the file explorer.
for (const file of ['package.json', 'unity-package/package.json']) {
  test(`${file}: Package Manager's three links lead to GitHub`, () => {
    const p = JSON.parse(fs.readFileSync(path.join(root, file), 'utf8'));
    assert.equal(p.documentationUrl, `${repo}#readme`);
    assert.equal(p.changelogUrl, `${repo}/blob/main/CHANGELOG.md`);
    assert.equal(p.licensesUrl, `${repo}/blob/main/LICENSE`);
  });
}
