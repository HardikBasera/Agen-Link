// Builds unity-package/Helpers~: the two helpers, ready to run with plain Node and no npm install.
//
//   npm ci --ignore-scripts   (in mcp-server, because the bundle reads its dependencies)
//   npm ci                    (in pty-host, which provides node-pty and its native files)
//   npm --prefix tools run build
//
// Result:
//   Helpers~/mcp-server/index.cjs               the MCP server and all its dependencies in one file
//   Helpers~/pty-host/{index.js,chat.js}        the terminal host and the chat host
//   Helpers~/pty-host/conpty_console_list_agent.js, worker/conoutSocketWorker.js
//                                               small files node-pty starts as separate processes
//   Helpers~/pty-host/prebuilds/win32-*/        node-pty's native files (never bundled)
//   Helpers~/**/THIRD-PARTY-NOTICES.txt         licences of everything bundled
//
// The pty-host entries are bundled one by one on purpose: a single combined bundle hangs.
import { createRequire } from 'node:module';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { swapIn } from './swap-folder.mjs';

const repo = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const mcpDir = path.join(repo, 'mcp-server');
const ptyDir = path.join(repo, 'pty-host');
const finalDir = path.join(repo, 'unity-package', 'Helpers~');
// Built beside the real folder and swapped in at the end, so a failed build never leaves Helpers~ half deleted.
const outDir = path.join(repo, 'unity-package', 'Helpers-building~');
const esbuild = createRequire(import.meta.url)('esbuild');

// Bundles one entry file into one CommonJS file. Returns the folders of the npm packages
// whose code ended up in the output, so their licences can be listed.
async function bundle(workDir, entry, outFile) {
  const result = await esbuild.build({
    absWorkingDir: workDir,
    entryPoints: [entry],
    outfile: outFile,
    bundle: true,
    platform: 'node',
    target: 'node20',
    format: 'cjs',
    legalComments: 'inline',
    metafile: true,
    logLevel: 'warning',
  });
  if (result.warnings.length > 0) throw new Error(`esbuild warnings while bundling ${entry}`);

  const packageDirs = new Set();
  for (const output of Object.values(result.metafile.outputs)) {
    for (const [inputPath, input] of Object.entries(output.inputs)) {
      if (input.bytesInOutput === 0) continue;
      // "node_modules/@scope/name/..." or "node_modules/name/..." (the last node_modules wins).
      const match = inputPath.match(/^(.*node_modules\/(?:@[^/]+\/)?[^/]+)\//);
      if (match) packageDirs.add(path.join(workDir, match[1]));
    }
  }
  return packageDirs;
}

// Writes one text file with the licence of every given package folder.
function writeNotices(file, packageDirs) {
  let text = 'Third-party software included in this folder.\n';
  const missing = [];
  for (const dir of [...packageDirs].sort()) {
    const info = JSON.parse(fs.readFileSync(path.join(dir, 'package.json'), 'utf8'));
    const licenseFile = fs.readdirSync(dir).find((f) => /^(licen[sc]e|copying)/i.test(f));
    if (!licenseFile) missing.push(info.name);
    const rule = '='.repeat(78);
    const body = licenseFile
      ? fs.readFileSync(path.join(dir, licenseFile), 'utf8').trim()
      : 'NO LICENSE FILE IN PACKAGE';
    text += `\n${rule}\n${info.name} ${info.version} (${info.license})\n${rule}\n${body}\n`;
  }
  if (missing.length > 0) throw new Error(`no licence text for bundled package: ${missing.join(', ')}`);
  // Same bytes on every machine, whatever line endings the packages use.
  fs.mkdirSync(path.dirname(file), { recursive: true });
  fs.writeFileSync(file, text.replace(/\r\n/g, '\n'));
}

fs.rmSync(outDir, { recursive: true, force: true });
try {

// The folder is stored byte for byte: CRLF conversion on checkout would change the
// bundle and break the "committed build is in sync" check in CI.
fs.mkdirSync(outDir, { recursive: true });
fs.writeFileSync(path.join(outDir, '.gitattributes'), '* -text\n');

console.log('mcp-server');
const mcpPackages = await bundle(mcpDir, 'src/index.ts', path.join(outDir, 'mcp-server', 'index.cjs'));
writeNotices(path.join(outDir, 'mcp-server', 'THIRD-PARTY-NOTICES.txt'), mcpPackages);

console.log('pty-host');
const ptyOut = path.join(outDir, 'pty-host');
const nodePtyLib = 'node_modules/node-pty/lib/';
const ptyPackages = new Set([
  ...(await bundle(ptyDir, 'index.js', path.join(ptyOut, 'index.js'))),
  ...(await bundle(ptyDir, 'chat.js', path.join(ptyOut, 'chat.js'))),
  // node-pty starts these two as separate processes, so each needs its own file.
  ...(await bundle(ptyDir, nodePtyLib + 'worker/conoutSocketWorker.js', path.join(ptyOut, 'worker', 'conoutSocketWorker.js'))),
  ...(await bundle(ptyDir, nodePtyLib + 'conpty_console_list_agent.js', path.join(ptyOut, 'conpty_console_list_agent.js'))),
  // The native files are copied below; node-addon-api is what they were built with.
  path.join(ptyDir, 'node_modules', 'node-addon-api'),
]);

// Native files cannot be bundled. Windows only, both CPU types.
for (const arch of ['x64', 'arm64']) {
  for (const file of ['conpty.node', 'conpty_console_list.node']) {
    const target = path.join(ptyOut, 'prebuilds', `win32-${arch}`, file);
    fs.mkdirSync(path.dirname(target), { recursive: true });
    fs.copyFileSync(path.join(ptyDir, 'node_modules', 'node-pty', 'prebuilds', `win32-${arch}`, file), target);
  }
}

// Marks the folder as CommonJS so no package.json further up changes how the files load.
fs.writeFileSync(
  path.join(ptyOut, 'package.json'),
  JSON.stringify({ name: 'agen-link-pty-host', private: true, type: 'commonjs' }, null, 2) + '\n',
);
writeNotices(path.join(ptyOut, 'THIRD-PARTY-NOTICES.txt'), ptyPackages);
} catch (e) {
  fs.rmSync(outDir, { recursive: true, force: true });
  throw e;
}
swapIn(outDir, finalDir, path.join(repo, 'unity-package', 'Helpers-old~'));
console.log('done:', finalDir);
