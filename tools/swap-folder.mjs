// Puts a freshly built folder in place of the old one without ever leaving the old one half deleted.
import fs from 'node:fs';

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
export function swapIn(fresh, final, backup, { retryMs = 3000, log = console.warn } = {}) {
  fs.rmSync(backup, { recursive: true, force: true }); // left over from an earlier run
  const hadOld = fs.existsSync(final);
  if (hadOld) renameRetry(final, backup, retryMs);
  try {
    renameRetry(fresh, final, retryMs);
  } catch (e) {
    if (hadOld) renameRetry(backup, final, retryMs);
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
