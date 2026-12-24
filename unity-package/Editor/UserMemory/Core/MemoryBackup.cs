using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AgenLink.UserMemory
{
    /// <summary>What a restore did with the notes of a backup file.</summary>
    internal sealed class RestoreReport
    {
        /// <summary>Notes this memory did not have.</summary>
        public int Added;
        /// <summary>Notes that were newer in the backup. The version that was here went to the note's history.</summary>
        public int Updated;
        /// <summary>Unchanged: notes that are the same or newer here, and notes that are in this PC's trash.</summary>
        public int Skipped;
        /// <summary>
        /// Entries that were not taken: not a note, too large, against the note rules, refused by the scrubber or by the
        /// safety check, or a note of a newer Agen-Link that would have replaced a note of this version.
        /// </summary>
        public int Refused;
        /// <summary>
        /// Of the added and updated notes, those that came in without the user's approval, because the backup was made by
        /// another memory and this one already held notes. They wait in the Memory tab until the user approves them.
        /// </summary>
        public int Unconfirmed;
    }

    /// <summary>What a readable export wrote, and where.</summary>
    internal sealed class ExportReport
    {
        /// <summary>How many notes were written, one file each.</summary>
        public int Written;
        /// <summary>The full path of the folder.</summary>
        public string Folder;
    }

    /// <summary>
    /// A backup, a restore or an export could not be done. The message is one or two plain sentences for the user.
    /// It never holds note text, a passphrase or a file name made from a note.
    /// </summary>
    internal sealed class MemoryBackupException : Exception
    {
        public MemoryBackupException(string message) : base(message) { }
    }

    /// <summary>
    /// The way across a Windows reinstall, a new PC or another Windows account. The memory's own key is tied to this
    /// Windows account, so none of those can open the store. A backup is one file that a passphrase opens anywhere.
    ///
    /// Backup file, all numbers little-endian:
    ///   0   4  "ALB1"
    ///   4   1  format number (1)
    ///   5   4  rounds of PBKDF2
    ///   9   16 salt, random for every backup
    ///   25  .. one sealed record (see <see cref="MemoryCrypto"/>), type Backup, id "backup", revision 1
    /// Key: master = PBKDF2-HMAC-SHA512(passphrase, salt, rounds, 32 bytes), then the two working keys as the store makes
    /// them, with the salt in the place of the store id and key id 0. The record holds the JSON
    /// {"schema":1,"made":"...","store":"(32 hex digits)","notes":[ each note's own JSON object ]} with every note that
    /// is not in the trash. "store" is the id of the memory that made the backup.
    /// The 25 bytes in front are not covered by the record's tag, but every one of them decides the key or is checked
    /// by itself, so a change to any byte of the file is noticed.
    ///
    /// Restore merges and never wipes. The readable export is one way: it is never read back.
    /// No state of its own: every method may be called from any thread. Two calls that write to the same file or
    /// folder at the same time are the caller's to avoid.
    /// </summary>
    internal static class MemoryBackup
    {
        public const int Iterations = 210000, MinPassphrase = 8, FileVersion = 1;
        /// <summary>A file that asks for fewer rounds is too weak; one that asks for more was made to hang the Editor.</summary>
        public const int MinIterations = 10000, MaxIterations = 5000000;
        /// <summary>The mark, the format number, the rounds and the salt.</summary>
        public const int HeaderLength = 25;
        public const int SaltLength = 16;
        /// <summary>Far above any real backup (3,000 full notes are a few megabytes). A larger file is not read at all.</summary>
        public const long MaxFileBytes = 64L * 1024 * 1024;
        /// <summary>How much of a title goes into the name of an exported file.</summary>
        public const int MaxTitleInFileName = 60;
        /// <summary>Written first into every export. A folder that holds it may be written to again.</summary>
        public const string MarkerFile = "agen-link-memory-export.txt";

        internal const string ShortPassphrase = "Choose a passphrase of at least 8 characters.";
        internal const string WrongOrDamaged = "That passphrase does not open this backup, or the file is damaged.";
        internal const string NotABackup = "This is not an Agen-Link memory backup.";
        internal const string NewerBackup = "This backup was made by a newer Agen-Link.";
        internal const string StartNewFirst = "Start a new memory first, then restore.";
        internal const string NothingToBackUp = "There are no notes to back up yet.";
        internal const string NothingToExport = "There are no notes to export yet.";
        internal const string MemoryLocked = "The memory is locked, so its notes cannot be read.";
        internal const string NewerMemory = "This memory was made by a newer Agen-Link. Update Agen-Link first.";
        internal const string NeedsWindows = "The memory is not available on this computer. It needs Windows.";
        internal const string CannotReadMemory = "The memory could not be read just now. Try again in a moment.";
        internal const string Busy = "The memory is busy. Another Agen-Link window is saving. Try again in a moment.";
        internal const string StoppedHalfway = "The restore stopped because the memory could not be written. The notes restored so far are kept. Try again.";
        internal const string NoFileChosen = "Choose where to save the backup.";
        internal const string NotAFile = "Choose a file name for the backup, not a folder.";
        internal const string CannotWriteBackup = "The backup could not be written there. Choose another place.";
        internal const string NoBackupChosen = "Choose the backup file to restore.";
        internal const string BackupNotFound = "The backup file was not found.";
        internal const string BackupIsAFolder = "Choose a backup file, not a folder.";
        internal const string CannotReadBackup = "The backup file could not be read.";
        internal const string NoFolderChosen = "Choose a folder for the readable copy.";
        internal const string NotAFolder = "Choose a folder, not a file.";
        internal const string CannotWriteExport = "The readable copy could not be written there. Close any program that has its files open, or choose another folder.";
        internal const string CannotUsePlace = "This place cannot be used. Choose another one.";
        internal const string PathTooLong = "The path of this place is too long. Choose a place with a shorter path.";
        internal const string InsideTheMemory = "This place is inside the memory's own folder. Choose another place.";
        internal const string InsideThisProject = "This place is inside your game project. Choose a place outside it, so the notes stay private.";
        internal const string InsideAUnityProject = "This place is inside a Unity project. Choose a place outside it, so the notes stay private.";
        internal const string InsideAGitRepository = "This place is inside a git repository. Choose a place outside it, so the notes are never shared by accident.";
        internal const string HoldsOtherFiles = "This folder already holds other files. Choose an empty folder, or the folder of an earlier export.";
        internal const string InsideAppData = "Choose a folder outside AppData and Temp. Windows removes those when it is reset.";
        /// <summary>No note in a backup may be larger, whatever fields it holds. A real note is a few thousand bytes.</summary>
        internal const int MaxNoteBytes = 64 * 1024;
        internal static readonly string DoesNotFit = "This backup does not fit. The memory holds at most " + MemoryStore.MaxNotes.ToString("N0", CultureInfo.InvariantCulture) +
                                                     " notes. Delete some notes first, then restore again.";

        // Seams: tests put their own values here and restore them.
        /// <summary>When above 0, backups are made with this many rounds, and files with as few are accepted. Tests only: the real number takes seconds.</summary>
        internal static int IterationsForTests;
        internal static Func<DateTime> Clock = () => DateTime.UtcNow;
        /// <summary>
        /// The folders Windows empties when it is reset: AppData (Roaming, Local, LocalLow) and the temp folders. A copy of
        /// the notes is never written into one of them. Tests name folders of their own here.
        /// </summary>
        internal static Func<string[]> ResetFolders = WindowsResetFolders;

        private const int ContentSchema = 1;
        private const string KeyFileName = "keyring.alk";
        private const string RecordId = "backup";
        private const ulong RecordRevision = 1;
        private const uint KeyId = 0;
        /// <summary>Who the store's activity list names for a restored note: the user pressed Restore.</summary>
        private const string Actor = "user";
        /// <summary>Windows' classic limit for a full file path.</summary>
        private const int LongestPath = 259;
        private const string Untitled = "Untitled";
        /// <summary>The folder for a note whose type this version does not know (written by a newer Agen-Link).</summary>
        private const string OtherFolder = "other";
        private const string ForbiddenInNames = "\\/:*?\"<>|#^[]";
        private const string QuotedAtStart = "[{-*&!|>%@`?,]}";
        private static readonly char[] QuotedAnywhere = { ':', '#', '"', '\'' };
        private static readonly char[] QuotedInLists = { ',', '[', ']', '{', '}' };
        private static readonly string[] OtherMeanings = { "true", "false", "yes", "no", "on", "off", "null", "y", "n", "~", ".inf", "+.inf", ".nan" };
        private static readonly byte[] Magic = { 0x41, 0x4C, 0x42, 0x31 }; // "ALB1"
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        // ---- where a copy may go ---------------------------------------------------------------------------------------

        /// <summary>
        /// Tells whether a backup file may be written to this path. Bad when the place is inside the open project, inside
        /// any Unity project or inside a git work tree (a backup there could be committed or shared), and when it is
        /// inside AppData or a temp folder (Windows removes those when it is reset). Folder links are followed. Never throws.
        /// </summary>
        public static RuleResult CheckDestination(string path, string projectFolder)
        {
            try
            {
                string full;
                string problem = FileProblem(path, projectFolder, null, out full);
                return problem == null ? RuleResult.Good : RuleResult.Bad(problem);
            }
            catch (MemoryBackupException e)
            {
                return RuleResult.Bad(e.Message);
            }
        }

        /// <summary>Null when a backup may be written to this path, else the sentence that says why not.</summary>
        private static string FileProblem(string path, string projectFolder, string storeFolder, out string full)
        {
            full = FullPath(path);
            if (full == null) return NoFileChosen;
            try
            {
                if (Directory.Exists(full)) return NotAFile;
                string folder = Path.GetDirectoryName(full);
                if (string.IsNullOrEmpty(folder)) return NotAFile;
                return PlaceProblem(folder, projectFolder, storeFolder);
            }
            catch (Exception e) when (IsFileTrouble(e) || e is ArgumentException)
            {
                return CannotUsePlace;
            }
        }

        /// <summary>Null when an export may be written into this folder, else the sentence that says why not.</summary>
        private static string FolderProblem(string folder, string projectFolder, string storeFolder)
        {
            try
            {
                string place = PlaceProblem(folder, projectFolder, storeFolder);
                if (place != null) return place;
                if (File.Exists(folder)) return NotAFolder;
                // Only a folder that is new, empty or marked as an earlier export is written to: nobody's files get mixed with notes.
                if (Directory.Exists(folder) && !File.Exists(Path.Combine(folder, MarkerFile)) && Directory.GetFileSystemEntries(folder).Length > 0) return HoldsOtherFiles;
                return null;
            }
            catch (Exception e) when (IsFileTrouble(e) || e is ArgumentException)
            {
                return CannotUsePlace;
            }
        }

        /// <summary>
        /// The rules every copy of the notes must keep: never in the memory's folder, a project, a repository, AppData or
        /// a temp folder. Every rule is asked twice: for the path as it is written, and for the path the disk really has
        /// once every folder link on the way is followed. A link is not refused for being one (cloud folders are links):
        /// it is followed. A folder that exists but cannot be asked where it really is, is not used.
        /// </summary>
        private static string PlaceProblem(string folder, string projectFolder, string storeFolder)
        {
            string real = null;
            if (OnWindows)
            {
                real = PhysicalPath(folder);
                if (real == null) return CannotUsePlace;
            }
            if (Inside(folder, real, storeFolder)) return InsideTheMemory;
            if (Inside(folder, real, projectFolder)) return InsideThisProject;
            if (IsInsideUnityProject(folder) || (real != null && IsInsideUnityProject(real))) return InsideAUnityProject;
            if (IsInsideGitWorkTree(folder) || (real != null && IsInsideGitWorkTree(real))) return InsideAGitRepository;
            string[] emptied = null;
            try
            {
                emptied = ResetFolders == null ? null : ResetFolders();
            }
            catch (Exception)
            {
                return CannotUsePlace;   // the folders Windows empties could not be named, so no place is known to be safe
            }
            foreach (string gone in emptied ?? new string[0])
                if (!IsDriveTop(gone) && Inside(folder, real, gone)) return InsideAppData;
            return null;
        }

        private static bool OnWindows { get { return Environment.OSVersion.Platform == PlatformID.Win32NT; } }

        /// <summary>
        /// True when the place is the folder or inside it: by the written paths, or by the paths the disk really has
        /// (the folder may be named through a link as well as the place).
        /// </summary>
        private static bool Inside(string written, string real, string folder)
        {
            if (!HasText(folder)) return false;
            if (MemoryFiles.IsInside(written, folder)) return true;
            if (real == null) return false;
            if (MemoryFiles.IsInside(real, folder)) return true;
            string realFolder;
            try
            {
                string full = FullPath(folder);
                realFolder = full == null ? null : PhysicalPath(full);
            }
            catch (MemoryBackupException)
            {
                realFolder = null;
            }
            return realFolder != null && (MemoryFiles.IsInside(real, realFolder) || MemoryFiles.IsInside(written, realFolder));
        }

        /// <summary>A whole drive is never taken for a folder that Windows empties, whatever a setting says.</summary>
        private static bool IsDriveTop(string folder)
        {
            try
            {
                string full = HasText(folder) ? Path.GetFullPath(folder) : null;
                return full == null || string.Equals(full, Path.GetPathRoot(full), StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return true;   // no usable path: nothing can be inside it
            }
        }

        /// <summary>
        /// The path the disk really has for a full path: the deepest folder on it that exists is opened and asked for
        /// its final path, which follows every link (junction, symbolic link, mapped drive), and the parts that do not
        /// exist yet are added again. Null when that cannot be told.
        /// </summary>
        private static string PhysicalPath(string full)
        {
            try
            {
                var missing = new List<string>();
                string existing = full;
                while (!Directory.Exists(existing))
                {
                    string above = Path.GetDirectoryName(existing);
                    if (string.IsNullOrEmpty(above) || missing.Count > 512) return null;   // not even the drive is there
                    missing.Add(Path.GetFileName(existing));
                    existing = above;
                }
                string real = FinalPath(existing);
                if (real == null) return null;
                for (int i = missing.Count - 1; i >= 0; i--) real = Path.Combine(real, missing[i]);
                return real;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Opens a folder without asking for any right to its content and asks Windows where it really is.</summary>
        private static string FinalPath(string folder)
        {
            const uint shareAll = 7, openExisting = 3, mayBeAFolder = 0x02000000;
            IntPtr handle = CreateFile(folder, 0, shareAll, IntPtr.Zero, openExisting, mayBeAFolder, IntPtr.Zero);
            if (handle == IntPtr.Zero || handle == new IntPtr(-1)) return null;
            try
            {
                // First with a drive letter; a volume that has none is named by its own id instead.
                foreach (uint form in new uint[] { 0, 1 })
                {
                    var text = new StringBuilder(1024);
                    uint length = GetFinalPathNameByHandle(handle, text, (uint)text.Capacity, form);
                    if (length >= text.Capacity)
                    {
                        text = new StringBuilder((int)length + 2);
                        length = GetFinalPathNameByHandle(handle, text, (uint)text.Capacity, form);
                    }
                    if (length == 0 || length >= text.Capacity) continue;
                    string path = text.ToString();
                    const string longForm = "\\\\?\\", network = "\\\\?\\UNC\\";
                    if (path.StartsWith(network, StringComparison.OrdinalIgnoreCase)) return "\\\\" + path.Substring(network.Length);
                    if (path.StartsWith(longForm, StringComparison.Ordinal) && path.Length > 5 && path[5] == ':') return path.Substring(longForm.Length);
                    return path;
                }
                return null;
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        [DllImport("kernel32.dll", EntryPoint = "CreateFileW", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern uint GetFinalPathNameByHandle(IntPtr handle, [Out] StringBuilder path, uint length, uint flags);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr handle);

        /// <summary>AppData with everything in it, and the temp folders of the user and of Windows. Never throws.</summary>
        private static string[] WindowsResetFolders()
        {
            var folders = new List<string>();
            try
            {
                foreach (Environment.SpecialFolder kind in new[] { Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData })
                {
                    string folder = Environment.GetFolderPath(kind);
                    if (!HasText(folder)) continue;
                    folders.Add(folder);
                    // LocalLow has no name of its own here: it lies beside the other two, in the folder AppData.
                    string above = Path.GetDirectoryName(folder);
                    if (HasText(above) && string.Equals(Path.GetFileName(above), "AppData", StringComparison.OrdinalIgnoreCase)) folders.Add(above);
                    else if (HasText(above) && kind == Environment.SpecialFolder.LocalApplicationData) folders.Add(Path.Combine(above, "LocalLow"));
                }
                folders.Add(Path.GetTempPath());
                folders.Add(Environment.GetEnvironmentVariable("TEMP"));
                folders.Add(Environment.GetEnvironmentVariable("TMP"));
                string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                if (HasText(windows)) folders.Add(Path.Combine(windows, "Temp"));
            }
            catch (Exception)
            {
                // What could be named so far still counts.
            }
            return folders.ToArray();
        }

        /// <summary>True when the folder or any folder above it holds both Assets and ProjectSettings.</summary>
        private static bool IsInsideUnityProject(string folder)
        {
            string dir = folder;
            for (int level = 0; level < 256 && !string.IsNullOrEmpty(dir); level++)
            {
                if (Directory.Exists(Path.Combine(dir, "Assets")) && Directory.Exists(Path.Combine(dir, "ProjectSettings"))) return true;
                dir = Path.GetDirectoryName(dir);
            }
            return false;
        }

        /// <summary>
        /// True when the folder or any folder above it holds a .git. <see cref="SharedProject.Detect"/> looks at a folder
        /// and a few of its parents, so it is asked again further up until the top of the drive is reached.
        /// </summary>
        private static bool IsInsideGitWorkTree(string folder)
        {
            string dir = folder;
            for (int round = 0; round < 64 && !string.IsNullOrEmpty(dir); round++)
            {
                if (SharedProject.Detect(dir).IsGitRepo) return true;
                for (int level = 0; level <= SharedProject.MaxParents && !string.IsNullOrEmpty(dir); level++) dir = Path.GetDirectoryName(dir);
            }
            return false;
        }

        // ---- back up -------------------------------------------------------------------------------------------------

        /// <summary>
        /// Writes every note that is not in the trash into one file that only the passphrase opens. Returns the number
        /// of notes. The memory itself is only read.
        /// </summary>
        public static int Write(MemoryStore store, string filePath, string passphrase)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (passphrase == null || passphrase.Length < MinPassphrase) throw new MemoryBackupException(ShortPassphrase);
            RequireNotes(store, NothingToBackUp);

            string path;
            string problem = FileProblem(filePath, null, store.Folder, out path);
            if (problem != null) throw new MemoryBackupException(problem);

            var notes = new JArray();
            try
            {
                foreach (IndexEntry entry in InOrder(store.Entries()))
                {
                    Note note = store.Read(entry.Id);
                    if (note != null) notes.Add(MemoryJson.ParseObject(note.ToJson()));
                }
            }
            catch (Exception e) when (IsStoreTrouble(e))
            {
                throw new MemoryBackupException(CannotReadMemory);
            }
            // An empty backup has no use, and written over an older file it would destroy a good one.
            if (notes.Count == 0) throw new MemoryBackupException(NothingToBackUp);

            // "store" names the memory that made the backup. A restore uses it to tell the user's own backup from a file of another memory.
            var content = new JObject { ["schema"] = ContentSchema, ["made"] = Note.Stamp(Clock()), ["store"] = StoreIdOf(store), ["notes"] = notes };
            byte[] plain = Utf8.GetBytes(content.ToString(Formatting.None));
            byte[] file;
            try
            {
                int rounds = IterationsForTests > 0 ? IterationsForTests : Iterations;
                byte[] salt = MemoryCrypto.RandomBytes(SaltLength);
                byte[] record = Seal(passphrase, salt, rounds, plain);
                file = new byte[HeaderLength + record.Length];
                Buffer.BlockCopy(Magic, 0, file, 0, Magic.Length);
                file[4] = FileVersion;
                file[5] = (byte)rounds;
                file[6] = (byte)(rounds >> 8);
                file[7] = (byte)(rounds >> 16);
                file[8] = (byte)(rounds >> 24);
                Buffer.BlockCopy(salt, 0, file, 9, SaltLength);
                Buffer.BlockCopy(record, 0, file, HeaderLength, record.Length);
            }
            finally
            {
                Array.Clear(plain, 0, plain.Length);
            }

            try
            {
                MemoryFiles.WriteAtomic(path, file);
            }
            catch (Exception e) when (IsFileTrouble(e))
            {
                throw new MemoryBackupException(CannotWriteBackup);
            }
            return notes.Count;
        }

        private static byte[] Seal(string passphrase, byte[] salt, int rounds, byte[] plain)
        {
            byte[] master = MemoryCrypto.Pbkdf2(passphrase, salt, rounds, MemoryCrypto.KeyLength);
            try
            {
                using (MemoryKeys keys = MemoryCrypto.DeriveKeys(master, salt, KeyId))
                    return MemoryCrypto.Seal(keys, RecordType.Backup, RecordId, RecordRevision, plain);
            }
            finally
            {
                Array.Clear(master, 0, master.Length);
            }
        }

        // ---- restore -------------------------------------------------------------------------------------------------

        /// <summary>
        /// Merges a backup into the memory. Nothing that is here is wiped: a note the memory does not have is added, a
        /// note that is newer in the backup replaces the one here (which goes to the note's history), everything else
        /// is skipped, and a note in this PC's trash stays deleted. Every note goes through the note rules, the scrubber
        /// and the safety check again, a note of a newer Agen-Link too (it is taken only when no check would change it).
        /// When this memory already holds notes and the backup was made by another memory, what is taken comes in as
        /// unconfirmed. The same file twice changes nothing the second time.
        /// </summary>
        public static RestoreReport Restore(MemoryStore store, string filePath, string passphrase)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            RequireWritable(store);
            string madeBy;
            JArray entries = ReadBackup(filePath, passphrase, out madeBy);

            var here = new Dictionary<string, Known>(StringComparer.Ordinal);
            var trashed = new HashSet<string>(StringComparer.Ordinal);
            bool sameMemory = false;
            try
            {
                if (store.State == StoreState.Ready)
                {
                    foreach (IndexEntry entry in store.Entries()) here[entry.Id] = new Known { Updated = entry.Updated, Newer = entry.Newer };
                    foreach (TrashItem item in store.Trash()) trashed.Add(item.Id);
                    sameMemory = madeBy.Length > 0 && madeBy == StoreIdOf(store);
                }
            }
            catch (Exception e) when (IsStoreTrouble(e))
            {
                throw new MemoryBackupException(CannotReadMemory);
            }
            // Whose notes are these? In a memory that holds nothing they are the user's own backup on a new PC, and a
            // backup of this very memory is the user's too: every note keeps its state. Any other file, one that does not
            // say where it comes from included, is another memory's: what is taken from it waits for the user's approval.
            bool trusted = sameMemory || (here.Count == 0 && trashed.Count == 0);

            // Every note is checked first, so a backup that cannot fit is refused before anything is written.
            var report = new RestoreReport();
            var notes = new List<Note>();
            var unknownHere = new HashSet<string>(StringComparer.Ordinal);
            foreach (JToken entry in entries)
            {
                Note note = CheckedNote(entry);
                if (note == null)
                {
                    report.Refused++;
                    continue;
                }
                notes.Add(note);
                if (!here.ContainsKey(note.Id) && !trashed.Contains(note.Id)) unknownHere.Add(note.Id);
            }
            if (here.Count + unknownHere.Count > MemoryStore.MaxNotes) throw new MemoryBackupException(DoesNotFit);

            foreach (Note note in notes)
            {
                if (trashed.Contains(note.Id))
                {
                    report.Skipped++;   // the user deleted it on this PC: it stays deleted
                    continue;
                }
                Known mine;
                bool known = here.TryGetValue(note.Id, out mine);
                // A note of a newer Agen-Link that is here is never rewritten. Otherwise the one changed last wins.
                if (known && (mine.Newer || Seconds(note.Updated) <= Seconds(mine.Updated)))
                {
                    report.Skipped++;
                    continue;
                }
                // A note in a newer format is never rewritten. So it cannot take the place of a note this version can
                // change, and it cannot be marked as unconfirmed: in both cases it stays out.
                if (note.IsNewer && (known || !trusted))
                {
                    report.Refused++;
                    continue;
                }
                if (!trusted) Unconfirm(note);
                if (!Import(store, note))
                {
                    report.Refused++;
                    continue;
                }
                here[note.Id] = new Known { Updated = note.Updated, Newer = note.IsNewer };
                if (known) report.Updated++;
                else report.Added++;
                if (!trusted) report.Unconfirmed++;
            }
            return report;
        }

        /// <summary>
        /// Takes away what only this user's approval can give. A note from another memory starts here as a note that
        /// waits for approval, whatever its file says: not active, not pinned, never confirmed, and with no count of
        /// how often it helped. A note that was put away stays put away, and counts as never approved when it comes back.
        /// </summary>
        private static void Unconfirm(Note note)
        {
            if (note.Status != NoteStatus.Archived) note.Status = NoteStatus.Candidate;
            note.Source = NoteSource.Import;
            note.Pinned = false;
            note.Confirmed = null;
            note.ConfirmSessions = new List<string>();
            note.Helped = 0;
            note.Wrong = 0;
            note.Recurrences = 0;
        }

        /// <summary>
        /// The id of a memory as its key file names it: 32 hex digits, or an empty text when it cannot be read. It is no
        /// secret. It only tells two memories apart, and a wrong one would not open the notes at all.
        /// </summary>
        private static string StoreIdOf(MemoryStore store)
        {
            try
            {
                byte[] bytes;
                if (!MemoryFiles.TryReadShared(Path.Combine(store.Folder, KeyFileName), out bytes) || bytes == null) return "";
                JToken id = MemoryJson.ParseObject(Utf8.GetString(bytes))["storeId"];
                return id != null && id.Type == JTokenType.String ? StoreId((string)id) : "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        /// <summary>A store id in its one form (32 lower-case hex digits), or an empty text for anything else.</summary>
        private static string StoreId(string text)
        {
            if (text == null || text.Length != 2 * MemoryCrypto.StoreIdLength) return "";
            string lower = text.ToLowerInvariant();
            foreach (char c in lower)
                if ((c < '0' || c > '9') && (c < 'a' || c > 'f')) return "";
            return lower;
        }

        /// <summary>What the memory holds for an id, as far as a restore needs it.</summary>
        private sealed class Known
        {
            public DateTime Updated;
            public bool Newer;
        }

        /// <summary>One entry of a backup as a note that may be stored, or null when it is refused.</summary>
        private static Note CheckedNote(JToken entry)
        {
            var o = entry as JObject;
            if (o == null) return null;
            Note note;
            try
            {
                string json = o.ToString(Formatting.None);
                // The limit for the whole note, so for every field of it, known to this version or not.
                if (Utf8.GetByteCount(json) > MaxNoteBytes) return null;
                note = Note.FromJson(json);
                if (!note.IsNewer) return Passes(note) ? note : null;

                // The format number comes from the file, so it must not switch a single check off. A note of a newer
                // Agen-Link is never rewritten, so the checks run on a copy: when one of them refuses the copy or would
                // change it, the note stays out; when all pass, the note is stored exactly as it came.
                Note copy = note.Clone();
                copy.Scrub = 0;   // only the number of the scrubber rules may differ
                string before = copy.ToJson();
                if (!Passes(copy)) return null;
                copy.Scrub = 0;
                return copy.ToJson() == before ? note : null;
            }
            catch (Exception)
            {
                // Not a note, or a note with a value no note has (a number too large to read, for one).
                return null;
            }
        }

        /// <summary>The checks of every write, on the note itself: the note rules, the scrubber, then the safety check.</summary>
        private static bool Passes(Note note)
        {
            return NoteRules.Normalize(note).Ok && !SecretScrubber.ScrubNote(note).Refuse && NoteRules.CheckSafe(note).Ok;
        }

        /// <summary>False when the store refused this one note. A store that cannot be written at all ends the restore.</summary>
        private static bool Import(MemoryStore store, Note note)
        {
            try
            {
                store.Import(note, Actor);
                return true;
            }
            catch (MemoryBusyException)
            {
                throw new MemoryBackupException(Busy);
            }
            catch (Exception e) when (IsFileTrouble(e))
            {
                throw new MemoryBackupException(StoppedHalfway);
            }
            catch (MemoryStateException)
            {
                // The store refuses this note (one it may not change, for one), or it cannot be written any more at all.
                if (store.State != StoreState.Ready || !store.CanWrite) throw new MemoryBackupException(StoppedHalfway);
                return false;
            }
            catch (Exception e) when (e is MemoryConflictException || e is MemoryFormatException || e is ArgumentException)
            {
                return false;
            }
        }

        /// <summary>Whole seconds, as a note's dates are stored. Two versions of a note are compared at that precision.</summary>
        private static long Seconds(DateTime time)
        {
            return time.ToUniversalTime().Ticks / TimeSpan.TicksPerSecond;
        }

        /// <summary>Reads a backup file and returns its list of notes. Everything that is wrong ends in a plain sentence.</summary>
        private static JArray ReadBackup(string filePath, string passphrase, out string madeBy)
        {
            madeBy = "";
            string path = FullPath(filePath);
            if (path == null) throw new MemoryBackupException(NoBackupChosen);
            return OpenBackup(ReadFile(path), passphrase, out madeBy);
        }

        internal static JArray OpenBackup(byte[] file, string passphrase)
        {
            string madeBy;
            return OpenBackup(file, passphrase, out madeBy);
        }

        /// <summary>
        /// The list of notes in the bytes of a backup file. The bytes are checked in the order of their cost: the
        /// mark, the format number, the number of rounds and the shape of the record first, the key work last.
        /// </summary>
        internal static JArray OpenBackup(byte[] file, string passphrase, out string madeBy)
        {
            madeBy = "";
            if (file == null || file.Length < Magic.Length) throw new MemoryBackupException(NotABackup);
            for (int i = 0; i < Magic.Length; i++)
                if (file[i] != Magic[i]) throw new MemoryBackupException(NotABackup);
            if (file.Length < HeaderLength) throw new MemoryBackupException(WrongOrDamaged);
            if (file[4] > FileVersion) throw new MemoryBackupException(NewerBackup);
            if (file[4] < 1) throw new MemoryBackupException(WrongOrDamaged);

            // The number of rounds comes from the file, so it is checked before any work is done with it.
            int rounds = file[5] | (file[6] << 8) | (file[7] << 16) | (file[8] << 24);
            int fewest = IterationsForTests > 0 && IterationsForTests < MinIterations ? IterationsForTests : MinIterations;
            if (rounds < fewest || rounds > MaxIterations) throw new MemoryBackupException(WrongOrDamaged);

            var salt = new byte[SaltLength];
            Buffer.BlockCopy(file, 9, salt, 0, SaltLength);
            var record = new byte[file.Length - HeaderLength];
            Buffer.BlockCopy(file, HeaderLength, record, 0, record.Length);
            // A record whose shape is wrong cannot be opened by any key: say so without the seconds of key work.
            SealedHeader header;
            if (!MemoryCrypto.TryReadHeader(record, out header)) throw new MemoryBackupException(WrongOrDamaged);
            if (string.IsNullOrEmpty(passphrase)) throw new MemoryBackupException(WrongOrDamaged);

            byte[] plain = Open(passphrase, salt, rounds, record);
            try
            {
                return ParseContent(plain, out madeBy);
            }
            finally
            {
                Array.Clear(plain, 0, plain.Length);
            }
        }

        private static byte[] ReadFile(string path)
        {
            try
            {
                if (Directory.Exists(path)) throw new MemoryBackupException(BackupIsAFolder);
                var info = new FileInfo(path);
                if (!info.Exists) throw new MemoryBackupException(BackupNotFound);
                if (info.Length > MaxFileBytes) throw new MemoryBackupException(NotABackup);
                return MemoryFiles.ReadShared(path);
            }
            catch (FileNotFoundException)
            {
                throw new MemoryBackupException(BackupNotFound);
            }
            catch (DirectoryNotFoundException)
            {
                throw new MemoryBackupException(BackupNotFound);
            }
            catch (Exception e) when (IsFileTrouble(e))
            {
                throw new MemoryBackupException(CannotReadBackup);
            }
        }

        private static byte[] Open(string passphrase, byte[] salt, int rounds, byte[] record)
        {
            byte[] master = MemoryCrypto.Pbkdf2(passphrase, salt, rounds, MemoryCrypto.KeyLength);
            try
            {
                using (MemoryKeys keys = MemoryCrypto.DeriveKeys(master, salt, KeyId))
                {
                    SealedHeader header;
                    return MemoryCrypto.Open(keys, record, RecordType.Backup, RecordId, out header);
                }
            }
            catch (MemoryCryptoException)
            {
                // A wrong passphrase and a changed file look the same from here, and that is all anyone should learn.
                throw new MemoryBackupException(WrongOrDamaged);
            }
            finally
            {
                Array.Clear(master, 0, master.Length);
            }
        }

        /// <summary>The list of notes, and the id of the memory that made the backup (empty when the file does not say).</summary>
        private static JArray ParseContent(byte[] plain, out string madeBy)
        {
            madeBy = "";
            JObject content;
            try
            {
                // As MemoryJson.ParseObject, with room for the two levels that are around every note here.
                using (var reader = new JsonTextReader(new StringReader(Utf8.GetString(plain))) { DateParseHandling = DateParseHandling.None, FloatParseHandling = FloatParseHandling.Double, MaxDepth = 64 })
                {
                    content = JObject.Load(reader);
                    while (reader.Read())
                        if (reader.TokenType != JsonToken.Comment) throw new JsonReaderException("Text after the end of the JSON object.");
                }
            }
            catch (Exception)
            {
                throw new MemoryBackupException(WrongOrDamaged);
            }

            long schema;
            if (!TryInteger(content["schema"], out schema) || schema < 1) throw new MemoryBackupException(WrongOrDamaged);
            if (schema > ContentSchema) throw new MemoryBackupException(NewerBackup);
            var notes = content["notes"] as JArray;
            if (notes == null) throw new MemoryBackupException(WrongOrDamaged);
            JToken store = content["store"];
            if (store != null && store.Type == JTokenType.String) madeBy = StoreId((string)store);
            return notes;
        }

        private static bool TryInteger(JToken token, out long value)
        {
            value = 0;
            if (token == null || token.Type != JTokenType.Integer) return false;
            try
            {
                value = (long)token;
            }
            catch (Exception)
            {
                value = long.MaxValue;   // too large to read: certainly no number this version knows
            }
            return true;
        }

        // ---- readable export -------------------------------------------------------------------------------------------

        /// <summary>
        /// Writes one Markdown file per note that is not in the trash: folder/type/safe title - id.md, with properties
        /// at the top and links by file name, so that Obsidian can open the folder. Every note goes through the scrubber
        /// again. The copy is one way: it is never read back. The place must be outside every project and repository,
        /// and either new, empty or an earlier export.
        /// </summary>
        public static ExportReport ExportReadable(MemoryStore store, string folder, string projectFolder)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            RequireNotes(store, NothingToExport);

            string root = FullPath(folder);
            if (root == null) throw new MemoryBackupException(NoFolderChosen);
            string problem = FolderProblem(root, projectFolder, store.Folder);
            if (problem != null) throw new MemoryBackupException(problem);

            List<Page> pages;
            var trashed = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                pages = Pages(store);
                foreach (TrashItem item in store.Trash()) trashed.Add(item.Id);
            }
            catch (Exception e) when (IsStoreTrouble(e))
            {
                throw new MemoryBackupException(CannotReadMemory);
            }
            if (pages.Count == 0) throw new MemoryBackupException(NothingToExport);

            var byId = new Dictionary<string, Page>(StringComparer.Ordinal);
            foreach (Page page in pages)
            {
                page.Path = Path.Combine(root, page.Folder, page.Name + ".md");
                // Checked for every file before the first one is written, so an export is never left half done for this reason.
                if (page.Path.Length > LongestPath) throw new MemoryBackupException(PathTooLong);
                byId[page.Note.Id] = page;
            }

            try
            {
                Directory.CreateDirectory(root);
                // The marker goes first: from here on the folder is known as an export, whatever happens next.
                File.WriteAllBytes(Path.Combine(root, MarkerFile), Utf8.GetBytes(MarkerText()));
                RemoveOutdated(root, pages, trashed);
                foreach (Page page in pages)
                {
                    Directory.CreateDirectory(Path.Combine(root, page.Folder));
                    File.WriteAllBytes(page.Path, Utf8.GetBytes(PageText(page, byId)));
                }
                RemoveEmptyFolders(root);
            }
            catch (Exception e) when (IsFileTrouble(e))
            {
                throw new MemoryBackupException(CannotWriteExport);
            }
            return new ExportReport { Written = pages.Count, Folder = root };
        }

        /// <summary>One note on its way into a file.</summary>
        private sealed class Page
        {
            public Note Note;
            /// <summary>The title as one clean line.</summary>
            public string Title;
            /// <summary>The folder of the note's type.</summary>
            public string Folder;
            /// <summary>The file name without ".md". Links to this note use it, because Obsidian finds a note by its file name.</summary>
            public string Name;
            public string Path;
        }

        private static List<Page> Pages(MemoryStore store)
        {
            var pages = new List<Page>();
            foreach (IndexEntry entry in InOrder(store.Entries()))
            {
                Note note = store.Read(entry.Id);
                if (note == null || !Note.IsValidId(note.Id)) continue;
                try
                {
                    note = note.Clone();   // the scrubber changes the note it is given: never the store's own object
                }
                catch (MemoryFormatException)
                {
                    continue;
                }
                // A note the scrubber refuses is not exported at all, not even its title as a file name.
                if (SecretScrubber.ScrubNote(note).Refuse) continue;
                string title = NoteRules.CleanLine(note.Title);
                pages.Add(new Page
                {
                    Note = note,
                    Title = title,
                    Folder = NoteTypes.IsValid(note.Type) ? note.Type : OtherFolder,   // a type is never used as a path
                    Name = SafeTitle(title) + " - " + note.Id,
                });
            }
            return pages;
        }

        private static string PageText(Page page, Dictionary<string, Page> byId)
        {
            Note note = page.Note;
            var sb = new StringBuilder(1024);
            sb.Append("---\n");
            Property(sb, "id", YamlText(note.Id, false));
            Property(sb, "type", YamlText(note.Type, false));
            Property(sb, "status", YamlText(note.Status, false));
            Property(sb, "tags", YamlList(note.Tags));
            Property(sb, "triggers", YamlList(note.Triggers));
            Property(sb, "scope", YamlList(note.Scope));
            Property(sb, "source", YamlText(note.Source, false));
            Property(sb, "created", Note.Stamp(note.Created));
            Property(sb, "updated", Note.Stamp(note.Updated));
            Property(sb, "helped", note.Helped.ToString(CultureInfo.InvariantCulture));
            Property(sb, "wrong", note.Wrong.ToString(CultureInfo.InvariantCulture));
            sb.Append("---\n");

            sb.Append("# ").Append(Heading(page.Title)).Append('\n');
            string summary = NoteRules.CleanLine(note.Summary);
            if (summary.Length > 0) sb.Append('\n').Append(summary).Append('\n');
            string body = NoteRules.CleanBody(note.Body);
            if (body.Length > 0) sb.Append('\n').Append(body).Append('\n');
            string related = Related(note, byId);
            if (related.Length > 0) sb.Append('\n').Append("Related: ").Append(related).Append('\n');
            return sb.ToString();
        }

        private static void Property(StringBuilder sb, string name, string value)
        {
            sb.Append(name).Append(": ").Append(value).Append('\n');
        }

        /// <summary>The title as a Markdown heading. A '#' that stands alone at the end would be read as decoration and vanish.</summary>
        private static string Heading(string title)
        {
            if (title.Length == 0) return Untitled;
            int run = title.Length;
            while (run > 0 && title[run - 1] == '#') run--;
            if (run == title.Length || (run > 0 && title[run - 1] != ' ')) return title;   // no '#' at the end, or one that belongs to a word ("C#")
            return title.Substring(0, run) + "\\" + title.Substring(run);
        }

        /// <summary>Links to the related notes that are exported too. A link to any other note is left out.</summary>
        private static string Related(Note note, Dictionary<string, Page> byId)
        {
            var sb = new StringBuilder();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string id in note.Links ?? new List<string>())
            {
                Page target;
                if (id == null || id == note.Id || !byId.TryGetValue(id, out target) || !seen.Add(id)) continue;
                if (sb.Length > 0) sb.Append(", ");
                // [ ] and | would end the link early or split it, so the shown text does without them.
                string shown = target.Title.Replace('[', '(').Replace(']', ')').Replace('|', '/');
                sb.Append("[[").Append(target.Name).Append('|').Append(shown.Length > 0 ? shown : target.Name).Append("]]");
            }
            return sb.ToString();
        }

        private static string YamlList(List<string> items)
        {
            var sb = new StringBuilder("[");
            foreach (string item in items ?? new List<string>())
            {
                if (NoteRules.CleanLine(item).Length == 0) continue;
                if (sb.Length > 1) sb.Append(", ");
                sb.Append(YamlText(item, true));
            }
            return sb.Append(']').ToString();
        }

        /// <summary>
        /// A text value for the properties at the top of a file, as one line. It is written plainly when YAML reads it
        /// back as the same text, and in double quotes (with \ and " escaped) when it would be read as something else:
        /// when it holds : # or a quote, starts with a character that has a meaning in YAML, would break a list, or
        /// looks like yes/no, nothing, a number or a date.
        /// </summary>
        internal static string YamlText(string text, bool inList)
        {
            string s = NoteRules.CleanLine(text);
            if (!NeedsQuotes(s, inList)) return s;
            var sb = new StringBuilder(s.Length + 8);
            sb.Append('"');
            foreach (char c in s)
            {
                if (c == '\\' || c == '"') sb.Append('\\');
                sb.Append(c);
            }
            return sb.Append('"').ToString();
        }

        private static bool NeedsQuotes(string s, bool inList)
        {
            if (s.Length == 0) return true;
            if (s.IndexOfAny(QuotedAnywhere) >= 0) return true;
            if (QuotedAtStart.IndexOf(s[0]) >= 0) return true;
            if (inList && s.IndexOfAny(QuotedInLists) >= 0) return true;

            string lower = s.ToLowerInvariant();
            if (Array.IndexOf(OtherMeanings, lower) >= 0) return true;
            char first = lower[0];
            if (first != '+' && first != '.' && (first < '0' || first > '9')) return false;
            // It starts like a number. It stays plain only when it holds a letter that no number and no date has ("2d", "6000.3.25f1").
            bool hex = lower.StartsWith("0x", StringComparison.Ordinal) || lower.StartsWith("+0x", StringComparison.Ordinal);
            foreach (char c in lower)
            {
                bool inNumbers = (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '+' || c == '-' || c == 'e' || c == 'x' || c == 'o' || c == 'b';
                if (!inNumbers && !(hex && c >= 'a' && c <= 'f')) return false;
            }
            return true;
        }

        /// <summary>
        /// A title as part of a file name: none of \ / : * ? " &lt; &gt; | # ^ [ ] (Windows refuses some, the others break
        /// links in Obsidian), no dot at the start (Obsidian hides such files), at most 60 characters.
        /// </summary>
        internal static string SafeTitle(string title)
        {
            string line = NoteRules.CleanLine(title);
            var sb = new StringBuilder(line.Length);
            foreach (char c in line)
            {
                if (ForbiddenInNames.IndexOf(c) >= 0) sb.Append(' ');
                else if (c == '%' && sb.Length > 0 && sb[sb.Length - 1] == '%') continue;   // "%%" starts a comment in Obsidian
                else sb.Append(c);
            }
            string name = NoteRules.CleanLine(sb.ToString()).TrimStart('.', ' ');
            // Windows keeps a few names for devices, whatever follows their first dot: a file "aux.h - id.md" cannot be made.
            int dot = name.IndexOf('.');
            if (dot > 0 && IsDeviceName(name.Substring(0, dot).TrimEnd(' '))) name = "_" + name;
            if (name.Length > MaxTitleInFileName)
            {
                int cut = MaxTitleInFileName;
                if (char.IsHighSurrogate(name[cut - 1])) cut--;   // never half of a character
                name = name.Substring(0, cut);
            }
            name = name.TrimEnd('.', ' ');
            return name.Length > 0 ? name : Untitled;
        }

        private static bool IsDeviceName(string name)
        {
            string n = name.ToLowerInvariant();
            if (n == "con" || n == "prn" || n == "aux" || n == "nul") return true;
            return n.Length == 4 && (n.StartsWith("com", StringComparison.Ordinal) || n.StartsWith("lpt", StringComparison.Ordinal)) && n[3] >= '0' && n[3] <= '9';
        }

        private static string MarkerText()
        {
            return "Agen-Link: a readable copy of your personal memory\r\n" +
                   "Made: " + Note.Stamp(Clock()) + "\r\n" +
                   "\r\n" +
                   "Each note is one text file, in a folder for its kind. You can open this folder in Obsidian or in any text editor.\r\n" +
                   "This is a copy for reading. Agen-Link never reads these files back, and the next export writes them again.\r\n" +
                   "The notes are private and they are not encrypted here. Keep this folder out of game projects and shared folders.\r\n" +
                   "Leave this file where it is. It tells Agen-Link that it may write into this folder again.\r\n";
        }

        /// <summary>
        /// Brings an earlier export up to date. A file goes when its note is written again under another name or in
        /// another folder, and when its note is in this memory's trash. Everything else stays: files the user added, and
        /// notes this memory does not know. An export made before a Windows reset may be the only copy of those.
        /// </summary>
        private static void RemoveOutdated(string root, List<Page> pages, HashSet<string> trashed)
        {
            var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var exported = new HashSet<string>(StringComparer.Ordinal);
            foreach (Page page in pages)
            {
                written.Add(page.Path);
                exported.Add(page.Note.Id);
            }
            foreach (string folder in ExportFolders(root))
            {
                if (!Directory.Exists(folder)) continue;
                foreach (string file in Directory.GetFiles(folder, "*.md"))
                {
                    if (written.Contains(file)) continue;
                    string id = IdInFileName(file);
                    if (id == null || (!exported.Contains(id) && !trashed.Contains(id))) continue;
                    try
                    {
                        File.Delete(file);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        /// <summary>A folder of a type that has no note left is removed. Only an empty folder ever is.</summary>
        private static void RemoveEmptyFolders(string root)
        {
            foreach (string folder in ExportFolders(root))
            {
                try
                {
                    if (Directory.Exists(folder) && Directory.GetFileSystemEntries(folder).Length == 0) Directory.Delete(folder, false);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static List<string> ExportFolders(string root)
        {
            var folders = new List<string>();
            foreach (string type in NoteTypes.All) folders.Add(Path.Combine(root, type));
            folders.Add(Path.Combine(root, OtherFolder));
            return folders;
        }

        /// <summary>The note id an exported file was named after ("title - id.md"), or null for any other file.</summary>
        private static string IdInFileName(string path)
        {
            const string extension = ".md", divider = " - ";
            string name = Path.GetFileName(path);
            int idStart = name.Length - extension.Length - Note.IdLength;
            if (idStart <= divider.Length || !name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) return null;
            if (string.CompareOrdinal(name, idStart - divider.Length, divider, 0, divider.Length) != 0) return null;
            string id = name.Substring(idStart, Note.IdLength);
            return Note.IsValidId(id) ? id : null;
        }

        // ---- shared ----------------------------------------------------------------------------------------------------

        /// <summary>For a backup and an export the notes must be readable.</summary>
        private static void RequireNotes(MemoryStore store, string whenEmpty)
        {
            switch (store.State)
            {
                case StoreState.Ready: return;
                case StoreState.Empty: throw new MemoryBackupException(whenEmpty);
                case StoreState.Locked: throw new MemoryBackupException(MemoryLocked);
                case StoreState.Newer: throw new MemoryBackupException(NewerMemory);
                default: throw new MemoryBackupException(NeedsWindows);
            }
        }

        /// <summary>A restore needs a memory that can be written: a ready one, or an empty one that the first note starts.</summary>
        private static void RequireWritable(MemoryStore store)
        {
            switch (store.State)
            {
                case StoreState.Empty: return;
                case StoreState.Ready:
                    if (store.CanWrite) return;
                    throw new MemoryBackupException(NewerMemory);
                case StoreState.Locked: throw new MemoryBackupException(StartNewFirst);
                case StoreState.Newer: throw new MemoryBackupException(NewerMemory);
                default: throw new MemoryBackupException(NeedsWindows);
            }
        }

        /// <summary>The notes by id, so that two backups of the same notes list them in the same order.</summary>
        private static List<IndexEntry> InOrder(IReadOnlyList<IndexEntry> entries)
        {
            var list = new List<IndexEntry>();
            if (entries != null) list.AddRange(entries);
            list.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
            return list;
        }

        /// <summary>The full path without a separator at the end, or null when there is no usable path.</summary>
        private static string FullPath(string path)
        {
            if (!HasText(path)) return null;
            try
            {
                string full = Path.GetFullPath(path);
                string top = Path.GetPathRoot(full) ?? "";
                return full.Length > top.Length ? full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : full;
            }
            catch (PathTooLongException)
            {
                throw new MemoryBackupException(PathTooLong);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool HasText(string s)
        {
            return s != null && s.Trim().Length > 0;
        }

        /// <summary>The errors a disk, a folder or a path can give. They become a plain sentence; their own text may hold paths.</summary>
        private static bool IsFileTrouble(Exception e)
        {
            return e is IOException || e is UnauthorizedAccessException || e is NotSupportedException || e is SecurityException;
        }

        /// <summary>What reading the memory can run into: the disk, another window that is writing, or a memory that just stopped being usable.</summary>
        private static bool IsStoreTrouble(Exception e)
        {
            return IsFileTrouble(e) || e is MemoryBusyException || e is MemoryStateException;
        }
    }
}
