// Checks the user documents against what the code can do, for claims a reader would act on.
import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..');

// Paragraphs, split on blank lines and before each bullet, so a README bullet or an INSTALL.txt entry is one piece.
function paragraphs(file) {
  return fs.readFileSync(path.join(root, file), 'utf8').replace(/\r\n/g, '\n').split(/\n\s*\n|\n(?=\s*[-*] )/);
}

// Settings has path overrides only for the AIs (one per provider in Cli/CliRegistry). GitIntegration finds
// gh.exe in fixed folders and on the PATH, with no override, so the documents must not send people there.
for (const file of ['README.md', 'INSTALL.txt']) {
  test(`${file} doesn't offer a GitHub CLI path setting that doesn't exist`, () => {
    const wrong = paragraphs(file).filter((p) => /GitHub CLI/.test(p) && /\bpath\b[^.]*\bSettings\b/i.test(p));
    assert.deepEqual(wrong, []);
  });
}
