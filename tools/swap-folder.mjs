// Puts a freshly built folder in place of the old one without ever leaving the old one half deleted.
import fs from 'node:fs';
import path from 'node:path';

const LOCKED = new Set(['EPERM', 'EACCES', 'EBUSY']);

// Renames, trying again for a short time when Windows says the folder is in use.
function renameRetry(from, to, retryMs) {
  const end = Date.now() + retryMs;
  for (;;) {
    try { return fs.renameSync(from, to); } catch (e) {
      if (!LOCKED.has(e.code) || Date.now() >= end) throw e;
      Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, 100);
    }
  }
}

// fresh -> final. The old final folder is renamed to `backup` first, so any failure leaves a complete folder at `final`.
// Returns true when the old folder was deleted, false when only that last clean-up failed (the build itself succeeded).
export function swapIn(fresh, final, backup, { retryMs = 3000, log = console.warn, rename = renameRetry } = {}) {
  const mv = (from, to) => rename(from, to, retryMs);
  const name = path.basename(final);
  // Puts the backup back at final; if that fails too, says where the previous helpers are.
  const lost = (e, cause) => new Error(`${name} is missing. The previous helpers are in ${backup}. Rename that folder back to ${name}. (${e.message})`, { cause });
  const restore = (cause) => {
    try { mv(backup, final); } catch (e) { throw lost(e, cause); }
  };
  // An earlier run that died after moving the old folder away: that backup is the only copy, so it comes back first.
  if (!fs.existsSync(final) && fs.existsSync(backup)) {
    try { mv(backup, final); } catch (e) { throw lost(e, e); } // said after the first failed try: mv has retried already
  }
  // Anything else left over is of no use. If it is locked, use another name instead of stopping.
  try {
    fs.rmSync(backup, { recursive: true, force: true, maxRetries: Math.ceil(retryMs / 200), retryDelay: 200 });
  } catch (e) {
    const other = backup.replace(/~$/, `-${Date.now()}~`);
    log(`A leftover folder could not be deleted (${backup}): ${e.code || e.message}. Delete it by hand. Using ${other} for this build.`);
    backup = other;
  }
  const hadOld = fs.existsSync(final);
  if (hadOld) mv(final, backup);
  try {
    mv(fresh, final);
  } catch (e) {
    if (hadOld) restore(e);
    throw e;
  }
  try {
    fs.rmSync(backup, { recursive: true, force: true, maxRetries: 10, retryDelay: 200 });
  } catch (e) {
    log(`The new helpers are in place, but the old copy could not be deleted (${backup}): ${e.code || e.message}. Delete that folder by hand.`);
    return false;
  }
  return true;
}
