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
// One sentence that names the GitHub CLI (also as gh or gh.exe), Settings, and a place to set. Sentences end at a
// full stop followed by a space, so the dot in gh.exe doesn't end one.
const offersGhSetting = (p) => p.split(/(?<=[.!?])\s+/).some((s) =>
  /GitHub CLI|\bgh(\.exe)?\b/.test(s) && /\bSettings\b/.test(s) && /\b(path|where|location|folder)\b/i.test(s));

for (const file of ['README.md', 'INSTALL.txt']) {
  test(`${file} doesn't offer a GitHub CLI path setting that doesn't exist`, () => {
    assert.deepEqual(paragraphs(file).filter(offersGhSetting), []);
  });
}

test('the check also catches gh, gh.exe, "where" and "location"', () => {
  for (const wrong of [
    'If the GitHub tab is empty, set the GitHub CLI path in Settings.',
    'Tell Agen-Link where gh.exe is under Settings.',
    'Open Settings and choose the location of gh.',
    'In Settings you can point Agen-Link at the folder that holds gh.exe.',
  ]) assert.equal(offersGhSetting(wrong), true, wrong);
  for (const fine of [
    'GitHub CLI is optional. Agen-Link finds gh.exe by itself.',
    'Settings has a path for each AI. The GitHub tab needs the GitHub CLI.',
    'See where your project is backed up in the GitHub tab.',
  ]) assert.equal(offersGhSetting(fine), false, fine);
});
