using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace AgenLink.UserMemory
{
    /// <summary>
    /// Somebody else is writing the memory right now, usually another Agen-Link window. The message is ready to be
    /// shown as it is. Trying again a moment later is the right answer.
    /// </summary>
    internal sealed class MemoryBusyException : Exception
    {
        public MemoryBusyException(string message) : base(message) { }
    }

    /// <summary>
    /// Safe file handling for the memory's folder, which every open Unity Editor shares.
    ///
    /// Writing: a file is never changed in place. The new content goes into a temp file beside it, is flushed to the
    /// disk and is then renamed over the old file, so a reader gets the whole old file or the whole new one and a
    /// crash leaves at worst a temp file behind. On Windows the rename is MoveFileExW. .NET's File.Replace is not
    /// used: on Unity's Mono it takes the old file away for a moment, and readers then see "not found" or "in use"
    /// (measured: about one read in a hundred).
    /// Windows does not replace a file while anybody has it open, and virus scanners open new files for a moment, so
    /// putting a file in place is tried again a few times before it is given up.
    ///
    /// Reading: readers take no lock. They open a file so that nobody else is kept from reading, replacing or moving
    /// it. Never use File.ReadAllBytes on a file of the memory: it fails while a writer has the file.
    ///
    /// One writer at a time, also between programs: see <see cref="Lock"/>.
    ///
    /// Every failure is an IOException (FileNotFoundException for a missing file) whose message names the file and
    /// never its folder: the folder holds the user's name, and messages travel into logs and to the AI.
    ///
    /// Whatever makes, replaces, locks, moves or deletes a file wants a full path ("C:\..." or "\\server\share\...")
    /// and throws ArgumentException for any other: a relative path would be completed from the current folder, and
    /// inside Unity that is the project, where nothing of the memory may ever be written. Reading takes any path.
    /// Pure .NET plus two calls into Windows: no Unity API, safe on any thread.
    /// </summary>
    internal static class MemoryFiles
    {
        /// <summary>Every wait goes through here, in milliseconds. A field, so tests can count the waits and not wait.</summary>
        internal static Action<int> Sleep = Thread.Sleep;

        private const string BusyMessage = "The memory is busy. Another Agen-Link window is saving. Try again in a moment.";
        private const string InUse = ". Another program is using the file. Try again in a moment.";

        /// <summary>Putting a file in place is tried once and then up to this many times more.</summary>
        private const int MoveRetries = 8;
        /// <summary>Doubled each time: 20, 40, 80 ... 2560 ms, about five seconds in all, each with up to a quarter more.</summary>
        private const int FirstMoveWaitMs = 20;
        private const int ReadRetries = 6;
        /// <summary>Doubled each time: 10, 20, 40 ... 320 ms.</summary>
        private const int FirstReadWaitMs = 10;
        private const int MissingSecondLookMs = 30;
        private const int LockWaitMinMs = 15;
        private const int LockWaitMaxMs = 60;
        private const int MaxAsideNumber = 9999;

        private const int MOVEFILE_REPLACE_EXISTING = 0x1;
        private const int MOVEFILE_WRITE_THROUGH = 0x8;

        // Windows error numbers.
        private const int ERROR_FILE_NOT_FOUND = 2;
        private const int ERROR_PATH_NOT_FOUND = 3;
        private const int ERROR_ACCESS_DENIED = 5;
        private const int ERROR_WRITE_PROTECT = 19;
        private const int ERROR_HANDLE_DISK_FULL = 39;
        private const int ERROR_DISK_FULL = 112;
        private const int ERROR_SHARING_VIOLATION = 32;
        private const int ERROR_LOCK_VIOLATION = 33;
        private const int ERROR_FILE_EXISTS = 80;
        private const int ERROR_ALREADY_EXISTS = 183;
        private const int ERROR_DIRECTORY = 267;
        private const int UnknownError = -1;

        /// <summary>
        /// The HResult of the IOException for "the file is already there" (see <see cref="AlreadyThere"/>), and of no
        /// other failure of <see cref="WriteNew"/> or of the key file's Create. It is Windows' own number for
        /// "already exists". A caller that gets it loads the file that is there.
        /// </summary>
        internal const int AlreadyThereHResult = unchecked((int)0x80070000) | ERROR_ALREADY_EXISTS;

        /// <summary>The longest path Windows answers questions about without special marks.</summary>
        private const int MaxPathToAsk = 260;

        private static int _processId;

        /// <summary>
        /// True once Windows' own call for replacing a file turned out to be missing: from then on .NET's calls are
        /// used. Internal so that a test can take that road on a system where the call is there.
        /// </summary>
        internal static volatile bool MoveFileExMissing;
        private static volatile bool _longNamesMissing;

        private static bool OnWindows { get { return Environment.OSVersion.Platform == PlatformID.Win32NT; } }

        // ---- writing -------------------------------------------------------------------------------------------

        /// <summary>
        /// Writes the file so that readers never see a part of it. The folder is made if it is missing. An existing
        /// file is replaced. When the file stays in use through all tries, the old file is still there untouched,
        /// the temp file is removed and an IOException says so. The tries take up to 6 seconds; with
        /// <paramref name="once"/> there is only one, for work that nobody asked for and that can wait.
        /// </summary>
        public static void WriteAtomic(string path, byte[] bytes, bool once = false)
        {
            Write(path, bytes, true, once ? 0 : MoveRetries);
        }

        /// <summary>
        /// Writes a file that must not be there yet, as safely as <see cref="WriteAtomic"/>. It never replaces
        /// anything: when the file is there, or turns up while this is writing, it is left as it is and an
        /// IOException is thrown. For the key file, of which there must only ever be the first one.
        /// </summary>
        internal static void WriteNew(string path, byte[] bytes)
        {
            Write(path, bytes, false, MoveRetries);
        }

        private static void Write(string path, byte[] bytes, bool replace, int retries)
        {
            string full = FileToChange(path, nameof(path));
            if (bytes == null) throw new ArgumentNullException(nameof(bytes));
            string name = Path.GetFileName(full);
            string folder = Path.GetDirectoryName(full);
            if (string.IsNullOrEmpty(folder)) throw new ArgumentException("The path must name a file in a folder.", nameof(path));
            if (Directory.Exists(full)) throw new IOException("Could not save " + name + ". A folder with that name is in the way.");
            if (!replace && File.Exists(full)) throw AlreadyThere(name);

            string temp = null;
            bool placed = false;
            try
            {
                try
                {
                    Directory.CreateDirectory(folder);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    // Windows calls a file that stands where a folder should be "already exists" as well.
                    int error = ErrorOf(e);
                    if (IsTaken(error)) throw new IOException("Could not save " + name + ". A file is in the way of its folder.", HResultOf(ERROR_DIRECTORY));
                    throw CouldNotSave(name, error, e.HResult);
                }

                try
                {
                    string tempPath = Path.Combine(folder, name + "." + ProcessId.ToString(CultureInfo.InvariantCulture) + "." + Hex(MemoryCrypto.RandomBytes(4)) + ".tmp");
                    using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                    {
                        temp = tempPath;   // from here on the file is ours to remove
                        stream.Write(bytes, 0, bytes.Length);
                        stream.Flush(true);
                    }
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    throw CouldNotSave(name, ErrorOf(e), e.HResult);
                }

                PutInPlace(temp, full, name, replace, retries);
                placed = true;
            }
            finally
            {
                // Also when the thread is stopped half-way, as a script reload in Unity does.
                if (!placed && temp != null) TryDelete(temp);
            }
        }

        /// <summary>What the user can do about a write that failed for a reason they can mend, or null.</summary>
        internal static string WhySaveFailed(int error)
        {
            switch (error)
            {
                case ERROR_HANDLE_DISK_FULL:
                case ERROR_DISK_FULL: return "Could not save. The disk is full. Free some space, then save again.";
                case ERROR_ACCESS_DENIED:
                case ERROR_WRITE_PROTECT: return "Could not save. Windows does not allow writing to the memory's folder.";
                default: return null;
            }
        }

        /// <summary>
        /// A failure to save that is not "the file is already there". Only <see cref="AlreadyThere"/> may carry
        /// <see cref="AlreadyThereHResult"/>, whatever number the system gave for something else.
        /// </summary>
        private static IOException CouldNotSave(string name, int error, int hresult)
        {
            return new IOException(WhySaveFailed(error) ?? "Could not save " + name + Code(error) + ".", hresult == AlreadyThereHResult ? HResultOf(UnknownError) : hresult);
        }

        private static void PutInPlace(string temp, string target, string name, bool replace, int retries)
        {
            for (int attempt = 0; ; attempt++)
            {
                int error = replace ? MoveOver(temp, target) : MoveNew(temp, target);
                if (error == 0) return;
                if (!replace && IsTaken(error)) throw AlreadyThere(name);
                if (!IsBusy(error)) throw CouldNotSave(name, error, HResultOf(error));
                // Windows gives the same answer for a file that is marked read-only. Waiting does not change that.
                if (error == ERROR_ACCESS_DENIED && IsReadOnly(target)) throw new IOException("Could not save " + name + ". The file is read-only.", HResultOf(error));
                if (attempt >= retries) throw new IOException("Could not save " + name + InUse, HResultOf(error));
                WaitLonger(attempt);
            }
        }

        private static bool IsReadOnly(string file)
        {
            try
            {
                return File.Exists(file) && (File.GetAttributes(file) & FileAttributes.ReadOnly) != 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// What <see cref="WriteNew"/> and the key file's Create throw when the file is already there: always this
        /// sentence and always <see cref="AlreadyThereHResult"/>, whether the file was found at the first look or
        /// turned up while the new one was being written.
        /// </summary>
        internal static IOException AlreadyThere(string name)
        {
            return new IOException("The file " + name + " is already there. It was left unchanged.", AlreadyThereHResult);
        }

        /// <summary>Renames a file over another one. Gives 0, or the number of the error.</summary>
        private static int MoveOver(string from, string to)
        {
            if (OnWindows && !MoveFileExMissing)
            {
                try
                {
                    if (MoveFileEx(from, to, MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH)) return 0;
                    int error = Marshal.GetLastWin32Error();
                    return error != 0 ? error : UnknownError;
                }
                catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException)
                {
                    MoveFileExMissing = true;   // not the Windows we know: use what .NET offers
                }
            }

            try
            {
                if (File.Exists(to)) File.Replace(from, to, null);
                else File.Move(from, to);
                return 0;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return ErrorOf(e);
            }
        }

        /// <summary>Renames a file to a name that must be free. Gives 0, or the number of the error. Never replaces.</summary>
        private static int MoveNew(string from, string to)
        {
            try
            {
                File.Move(from, to);
                return 0;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return File.Exists(to) || Directory.Exists(to) ? ERROR_ALREADY_EXISTS : ErrorOf(e);
            }
        }

        // ---- reading -------------------------------------------------------------------------------------------

        /// <summary>
        /// Reads a whole file without keeping anybody else from reading, replacing or moving it. Waits a little for
        /// a file that is in use. Throws FileNotFoundException when the file is not there (see
        /// <see cref="TryReadShared"/>) and IOException when it cannot be read.
        /// </summary>
        public static byte[] ReadShared(string path)
        {
            byte[] bytes;
            if (TryReadShared(path, out bytes)) return bytes;
            throw new FileNotFoundException("The file " + Path.GetFileName(FullPath(path, nameof(path))) + " was not found.");
        }

        /// <summary>
        /// Like <see cref="ReadShared"/>, but a missing file gives false. A file counts as missing only when it is
        /// still not there at a second look a moment later: a writer that does not rename in one step takes the old
        /// file away just before the new one is in place, and "the index is gone" must never be concluded from that.
        /// A file that is there but cannot be read still throws IOException.
        /// </summary>
        public static bool TryReadShared(string path, out byte[] bytes)
        {
            string full = FullPath(path, nameof(path));
            if (ReadIfThere(full, out bytes)) return true;
            Wait(MissingSecondLookMs);
            return ReadIfThere(full, out bytes);
        }

        private static bool ReadIfThere(string full, out byte[] bytes)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    bytes = ReadOnce(full);
                    return true;
                }
                catch (FileNotFoundException)
                {
                    bytes = null;
                    return false;
                }
                catch (DirectoryNotFoundException)
                {
                    bytes = null;
                    return false;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    int error = ErrorOf(e);
                    string name = Path.GetFileName(full);
                    if (error != ERROR_SHARING_VIOLATION && error != ERROR_LOCK_VIOLATION) throw new IOException("Could not read " + name + Code(error) + ".", e.HResult);
                    if (attempt >= ReadRetries) throw new IOException("Could not read " + name + InUse, e.HResult);
                    Wait(FirstReadWaitMs << attempt);
                }
            }
        }

        /// <summary>
        /// Opens a file the way every reader of the memory does: so that nobody else is kept from reading it, writing
        /// it, moving it or deleting it meanwhile. Internal so that a test can hold a file exactly as a reader does.
        /// </summary>
        internal static FileStream OpenForRead(string path)
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }

        /// <summary>
        /// One quick look: would reading this file still fail because another program has it? Never waits and never
        /// throws. False when the file can be read, and also when it is gone: the answer to that is not to wait.
        /// </summary>
        internal static bool CannotBeReadNow(string path)
        {
            try
            {
                using (FileStream stream = OpenForRead(path)) stream.ReadByte();
                return false;
            }
            catch (FileNotFoundException)
            {
                return false;
            }
            catch (DirectoryNotFoundException)
            {
                return false;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return true;
            }
        }

        private static byte[] ReadOnce(string full)
        {
            using (FileStream stream = OpenForRead(full))
            {
                long length = stream.Length;
                if (length > int.MaxValue) throw new IOException("The file is too large.");
                var bytes = new byte[(int)length];
                int done = 0;
                while (done < bytes.Length)
                {
                    int read = stream.Read(bytes, done, bytes.Length - done);
                    if (read <= 0) break;
                    done += read;
                }
                if (done < bytes.Length) Array.Resize(ref bytes, done);   // cut short by another program; files of the memory never shrink in place
                return bytes;
            }
        }

        // ---- the writer lock -----------------------------------------------------------------------------------

        /// <summary>
        /// Takes the writer lock: the lock file, held open so that nobody else can open it. It works between threads
        /// and between programs, and Windows lets go of it by itself when the program dies, so no lock is ever left
        /// behind. While somebody else holds it this waits in steps of 15 to 60 ms, for about
        /// <paramref name="timeoutMs"/> in all (0 or less = try once), then throws <see cref="MemoryBusyException"/>.
        /// Dispose gives the lock back. The lock file stays: it is never deleted and nothing is written into it.
        ///
        /// NOT re-entrant: a thread that holds the lock and asks again waits like anybody else and times out. Hold it
        /// only inside one "using" block, never across frames or a script reload.
        /// Not fair either: there is no queue. Whoever asks at the right moment gets it, so a thread that takes the
        /// lock again and again without a pause can keep the others waiting until they time out.
        /// </summary>
        /// <param name="giveUp">Asked before every wait. True ends the waiting at once, as if the time were over.</param>
        public static IDisposable Lock(string lockPath, int timeoutMs = 3000, Func<bool> giveUp = null)
        {
            string full = FileToChange(lockPath, nameof(lockPath));
            var watch = System.Diagnostics.Stopwatch.StartNew();
            long waited = 0;
            bool folderMade = false;
            while (true)
            {
                try
                {
                    if (!folderMade)
                    {
                        string folder = Path.GetDirectoryName(full);
                        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
                        folderMade = true;
                    }
                    return new HeldLock(new FileStream(full, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    // "In use" means somebody else holds the lock. Anything else will not get better by waiting.
                    int error = ErrorOf(e);
                    if (error != ERROR_SHARING_VIOLATION && error != ERROR_LOCK_VIOLATION)
                        throw new IOException("Could not open the lock file " + Path.GetFileName(full) + Code(error) + ".", e.HResult);
                }

                // The waits asked for are counted as well as the clock, so a test that does not really wait still ends.
                if (waited >= timeoutMs || watch.ElapsedMilliseconds >= timeoutMs || (giveUp != null && giveUp())) throw new MemoryBusyException(BusyMessage);
                int wait = LockWaitMinMs + UpTo(LockWaitMaxMs - LockWaitMinMs);
                Wait(wait);
                waited += wait;
            }
        }

        private sealed class HeldLock : IDisposable
        {
            private FileStream _stream;

            public HeldLock(FileStream stream)
            {
                _stream = stream;
            }

            public void Dispose()
            {
                FileStream stream = Interlocked.Exchange(ref _stream, null);
                if (stream != null) stream.Dispose();
            }
        }

        // ---- setting aside and cleaning up ---------------------------------------------------------------------

        /// <summary>
        /// Moves a file into another folder (made if it is missing) under its own name. It never overwrites: when the
        /// name is taken there, ".1", ".2" ... is added. Gives the new full path, or null when the file is not there
        /// (any more). For files that failed their check, deleted notes and earlier versions. A file in use is tried
        /// again for up to 6 seconds, with <paramref name="once"/> not at all.
        /// </summary>
        public static string MoveAside(string path, string folder, bool once = false)
        {
            string full = FileToChange(path, nameof(path));
            string into = PathToChange(folder, nameof(folder));
            string name = Path.GetFileName(full);
            if (!File.Exists(full)) return null;

            try
            {
                Directory.CreateDirectory(into);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                throw new IOException("Could not move " + name + Code(ErrorOf(e)) + ".", e.HResult);
            }

            int number = 0, waits = 0;
            while (true)
            {
                string target = Path.Combine(into, number == 0 ? name : name + "." + number.ToString(CultureInfo.InvariantCulture));
                int error = File.Exists(target) || Directory.Exists(target) ? ERROR_ALREADY_EXISTS : MoveNew(full, target);
                if (error == 0) return target;
                if (IsTaken(error))
                {
                    if (++number > MaxAsideNumber) throw new IOException("Could not move " + name + ". Too many files with that name are there already.");
                    continue;
                }
                if (!File.Exists(full)) return null;   // somebody else moved or deleted it meanwhile
                if (!IsBusy(error)) throw new IOException("Could not move " + name + Code(error) + ".", HResultOf(error));
                if (waits >= (once ? 0 : MoveRetries)) throw new IOException("Could not move " + name + InUse, HResultOf(error));
                WaitLonger(waits++);
            }
        }

        /// <summary>
        /// Deletes the temp files ("*.tmp") in this folder, not in the folders inside it, that were last written
        /// longer ago than <paramref name="olderThan"/>: what a writer left behind when it died. A young temp file
        /// may belong to a write that is going on right now and is kept. A time span of nothing, or less, means
        /// every temp file whatever its time: for a writer that knows that no other writer is alive. Gives the
        /// number deleted. Never throws; a temp file that cannot be deleted now, such as one that a writer still has
        /// open, is left for the next time. A folder that is not given as a full path (see <see cref="IsFullPath"/>)
        /// is left alone: it would be looked for in the current folder.
        /// </summary>
        public static int DeleteStaleTemps(string folder, TimeSpan olderThan)
        {
            int deleted = 0;
            try
            {
                if (!IsFullPath(folder) || !Directory.Exists(folder)) return 0;
                // For "older than nothing" no time is looked at. The system clock moves in steps, so a file written
                // a moment ago carries the very time of "now" and would never count as older, and neither would a
                // file from before the clock was set back.
                bool all = olderThan <= TimeSpan.Zero;
                DateTime limit = all ? DateTime.MaxValue : DateTime.UtcNow - olderThan;
                foreach (string file in Directory.GetFiles(folder, "*.tmp"))
                {
                    try
                    {
                        // Some systems also match longer endings such as ".tmpx" for a three-letter pattern.
                        if (!file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
                        if (!File.Exists(file)) continue;
                        if (!all && File.GetLastWriteTimeUtc(file) >= limit) continue;
                        File.Delete(file);
                        deleted++;
                    }
                    catch (Exception)
                    {
                        // In use, protected or gone already.
                    }
                }
            }
            catch (Exception)
            {
                // Cleaning up is never worth failing for.
            }
            return deleted;
        }

        /// <summary>
        /// True when <paramref name="path"/> is <paramref name="folder"/> itself or lies inside it. Both are made
        /// full paths first (a relative one counts from the current folder, ".." is followed), both kinds of slash
        /// are the same, slashes at the end do not count and neither does upper or lower case. "C:\proj2" is not
        /// inside "C:\proj". Names count the way Windows opens them: dots and spaces at the end of a name are dropped
        /// ("C:\proj.\a" is inside "C:\proj"), and so are a stream name after a colon and a "\\?\" in front of the path.
        /// Never throws: input that is no path at all is inside nothing.
        ///
        /// The short second names that Windows keeps for long ones ("PROGRA~1") are turned into the long ones first,
        /// for as much of a path as is there on a drive of this PC. Apart from that it looks at the text only: links
        /// between folders (junctions), drive letters made with "subst" or mapped to a network folder, a network name
        /// for a folder on this PC, short names on a network folder and short names without a "~" (set by hand) are
        /// not followed. So "not inside" is no proof when somebody is trying to get around the question.
        /// </summary>
        public static bool IsInside(string path, string folder)
        {
            try
            {
                string inner = Resolved(path), outer = Resolved(folder);
                if (inner == null || outer == null) return false;
                if (inner.Length == outer.Length) return string.Equals(inner, outer, StringComparison.OrdinalIgnoreCase);
                return inner.Length > outer.Length
                       && inner[outer.Length] == Path.DirectorySeparatorChar
                       && string.Compare(inner, 0, outer, 0, outer.Length, StringComparison.OrdinalIgnoreCase) == 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>The full path with one kind of separator and none at the end ("C:\" becomes "C:"). Null for no path.</summary>
        private static string Resolved(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            bool windows = OnWindows;
            foreach (char c in path)
            {
                // No path holds these. Some systems throw for them and some do not, so it is decided here.
                if (c < ' ' || (windows && (c == '"' || c == '<' || c == '>' || c == '|'))) return null;
            }

            char separator = Path.DirectorySeparatorChar;
            if (windows) path = WithoutLongPathMark(path);
            string full = Path.GetFullPath(path).Replace(Path.AltDirectorySeparatorChar, separator);
            if (!windows) return full.TrimEnd(separator);

            string[] names = full.Split(new[] { separator });
            var resolved = new StringBuilder(full.Length);
            for (int i = 0; i < names.Length; i++)
            {
                if (i > 0) resolved.Append(separator);
                string name = names[i];

                // After the drive, a colon starts the name of a stream inside a file or folder: the name ends there.
                int colon = i > 0 ? name.IndexOf(':') : -1;
                if (colon > 0) name = name.Substring(0, colon);

                // "proj." and "proj " open the folder "proj" on Windows. A name of dots only is left as it is.
                string shorter = name.TrimEnd('.', ' ');
                resolved.Append(shorter.Length > 0 ? shorter : name);
            }
            return WithLongNames(resolved.ToString().TrimEnd(separator));
        }

        /// <summary>
        /// Windows keeps a second, short name for a file or folder with a long one ("PROGRA~1" for "Program Files")
        /// and opens it under either. Here the short names in a full path are replaced by the long ones, as far as
        /// the path is there to be asked about: what is not there yet has no short name and stays as it is written.
        /// The disk is asked only when a name holds a "~", as every short name that Windows makes up does, and only
        /// for a path on a drive letter: a network server may not answer for a long time. No answer keeps the text.
        /// </summary>
        private static string WithLongNames(string full)
        {
            const int drive = 2;   // "C:"
            if (_longNamesMissing || full.Length <= drive || full[1] != ':' || full.Length >= MaxPathToAsk) return full;
            try
            {
                char separator = Path.DirectorySeparatorChar;
                string head = full, tail = "";
                while (head.Length > drive && head.IndexOf('~', drive) >= 0)
                {
                    string known = LongNamesOf(head);
                    if (known != null) return known.TrimEnd(separator) + tail;
                    int cut = head.LastIndexOf(separator);
                    if (cut < drive) break;
                    tail = head.Substring(cut) + tail;
                    head = head.Substring(0, cut);
                }
            }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException)
            {
                _longNamesMissing = true;   // not the Windows we know: the text has to do
            }
            return full;
        }

        /// <summary>The path with long names only. Null when Windows gives no answer: the path is not there or may not be looked at.</summary>
        private static string LongNamesOf(string path)
        {
            var buffer = new StringBuilder(1024);
            int length = GetLongPathName(path, buffer, buffer.Capacity);
            if (length >= buffer.Capacity)
            {
                // Too small: the answer is the size that is needed. A long name can be far longer than its short one.
                buffer = new StringBuilder(length + 1);
                length = GetLongPathName(path, buffer, buffer.Capacity);
            }
            return length > 0 && length < buffer.Capacity ? buffer.ToString() : null;
        }

        /// <summary>"\\?\C:\x" and "\\.\C:\x" are "C:\x", and "\\?\UNC\server\share" is "\\server\share". Anything else is left alone.</summary>
        private static string WithoutLongPathMark(string path)
        {
            if (path.Length < 6 || !IsSeparator(path[0]) || !IsSeparator(path[1]) || (path[2] != '?' && path[2] != '.') || !IsSeparator(path[3])) return path;
            string rest = path.Substring(4);
            bool driveLetter = (rest[0] >= 'A' && rest[0] <= 'Z') || (rest[0] >= 'a' && rest[0] <= 'z');
            if (driveLetter && rest[1] == ':') return rest;
            if (rest.Length > 4 && rest.StartsWith("UNC", StringComparison.OrdinalIgnoreCase) && IsSeparator(rest[3])) return "\\\\" + rest.Substring(4);
            return path;
        }

        private static bool IsSeparator(char c)
        {
            return c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar;
        }

        // ---- helpers -------------------------------------------------------------------------------------------

        /// <summary>For reading. A relative path counts from the current folder.</summary>
        private static string FullPath(string path, string argument)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("A path is needed.", argument);
            return Path.GetFullPath(path);
        }

        /// <summary>
        /// True for a path that says by itself where it is: "C:\..." or "\\server\share\...". False for anything that
        /// Windows completes from the current folder or the current drive: "notes\a.alm", "C:a.alm", "\a.alm".
        /// Inside Unity the current folder is the project, the one place where nothing of the memory may be written.
        /// </summary>
        internal static bool IsFullPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            if (!OnWindows) return path[0] == Path.DirectorySeparatorChar;
            if (path.Length >= 3 && path[1] == ':' && IsSeparator(path[2])) return (path[0] >= 'A' && path[0] <= 'Z') || (path[0] >= 'a' && path[0] <= 'z');
            return path.Length > 2 && IsSeparator(path[0]) && IsSeparator(path[1]);
        }

        /// <summary>
        /// The full path of a file or folder that is about to be made, locked, moved or written into. Stricter than
        /// for reading: it has to be a full path already (see <see cref="IsFullPath"/>), and behind the drive letter
        /// no name may hold a colon. A colon there names a second stream inside another file, which no folder
        /// listing shows.
        /// </summary>
        private static string PathToChange(string path, string argument)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("A path is needed.", argument);
            if (!IsFullPath(path)) throw new ArgumentException("A full path is needed, one that does not depend on the current folder.", argument);
            string full = Path.GetFullPath(path);
            if (OnWindows)
            {
                bool marked = full.Length >= 6 && IsSeparator(full[0]) && IsSeparator(full[1]) && (full[2] == '?' || full[2] == '.') && IsSeparator(full[3]) && full[5] == ':';   // "\\?\C:\..."
                int afterDrive = full[1] == ':' ? 2 : marked ? 6 : 0;
                if (full.IndexOf(':', afterDrive) >= 0) throw new ArgumentException("The path must not hold a colon behind the drive letter.", argument);
            }
            return full;
        }

        /// <summary>Like <see cref="PathToChange"/>, for a path that has to name a file: one that ends in a slash names a folder.</summary>
        private static string FileToChange(string path, string argument)
        {
            string full = PathToChange(path, argument);
            if (string.IsNullOrEmpty(Path.GetFileName(full))) throw new ArgumentException("The path must name a file.", argument);
            return full;
        }

        private static int ProcessId
        {
            get
            {
                if (_processId == 0)
                    using (System.Diagnostics.Process me = System.Diagnostics.Process.GetCurrentProcess()) _processId = me.Id;
                return _processId;
            }
        }

        private static void Wait(int milliseconds)
        {
            Action<int> sleep = Sleep;
            if (sleep != null) sleep(milliseconds);
            else Thread.Sleep(milliseconds);
        }

        /// <summary>The wait before try number attempt + 2: 20 ms doubled each time, plus up to a quarter so that two waiting programs do not keep step.</summary>
        private static void WaitLonger(int attempt)
        {
            int wait = FirstMoveWaitMs << attempt;
            Wait(wait + UpTo(wait / 4));
        }

        /// <summary>A random number from 0 to max, both included.</summary>
        private static int UpTo(int max)
        {
            if (max <= 0) return 0;
            byte[] two = MemoryCrypto.RandomBytes(2);
            return ((two[0] << 8) | two[1]) % (max + 1);
        }

        private static string Hex(byte[] bytes)
        {
            return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        }

        private static void TryDelete(string file)
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception)
            {
                // DeleteStaleTemps gets it later.
            }
        }

        /// <summary>"In use" or "access denied": what Windows answers while another program has the file open.</summary>
        private static bool IsBusy(int error)
        {
            return error == ERROR_ACCESS_DENIED || error == ERROR_SHARING_VIOLATION || error == ERROR_LOCK_VIOLATION;
        }

        private static bool IsTaken(int error)
        {
            return error == ERROR_ALREADY_EXISTS || error == ERROR_FILE_EXISTS;
        }

        /// <summary>The Windows error number behind an exception of System.IO, or UnknownError.</summary>
        private static int ErrorOf(Exception e)
        {
            if (e is UnauthorizedAccessException) return ERROR_ACCESS_DENIED;
            if (e is FileNotFoundException) return ERROR_FILE_NOT_FOUND;
            if (e is DirectoryNotFoundException) return ERROR_PATH_NOT_FOUND;
            int hresult = e.HResult;
            bool fromWindows = (hresult & unchecked((int)0xFFFF0000)) == unchecked((int)0x80070000);
            return fromWindows && (hresult & 0xFFFF) != 0 ? hresult & 0xFFFF : UnknownError;
        }

        private static int HResultOf(int error)
        {
            return error > 0 ? unchecked((int)0x80070000) | error : unchecked((int)0x80131620);
        }

        /// <summary>The error number for the end of a message. Numbers only: the system's own texts name the full path.</summary>
        private static string Code(int error)
        {
            return error == UnknownError ? "" : " (error " + error.ToString(CultureInfo.InvariantCulture) + ")";
        }

        [DllImport("kernel32.dll", EntryPoint = "MoveFileExW", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool MoveFileEx(string existingFileName, string newFileName, int flags);

        /// <summary>Gives the length of the answer, the size that is needed when the buffer is too small, or 0 when there is no answer.</summary>
        [DllImport("kernel32.dll", EntryPoint = "GetLongPathNameW", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern int GetLongPathName(string shortPath, StringBuilder longPath, int bufferLength);
    }
}
