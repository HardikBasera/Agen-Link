using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AgenLink.UserMemory
{
    /// <summary>What the memory's folder is like right now.</summary>
    internal enum StoreState
    {
        /// <summary>The key is open. Notes can be read, and changed when <see cref="MemoryStore.CanWrite"/> says so.</summary>
        Ready,
        /// <summary>There is no memory yet. The first save makes it.</summary>
        Empty,
        /// <summary>There are notes, but their key is missing, damaged or belongs to somebody else. Nothing is touched.</summary>
        Locked,
        /// <summary>A newer Agen-Link made this memory and this version must not read it. Nothing is touched.</summary>
        Newer,
        /// <summary>This system cannot protect a key (not Windows). Nothing is touched.</summary>
        Unavailable,
    }

    /// <summary>Somebody else changed the note after the caller read it. The message is ready to be shown.</summary>
    internal sealed class MemoryConflictException : Exception
    {
        public MemoryConflictException() : base("This note was changed in the meantime. Open it again.") { }
        public MemoryConflictException(string message) : base(message) { }
    }

    /// <summary>
    /// The memory cannot take this change: it is locked, read-only, full, or the note belongs to a newer Agen-Link.
    /// The message is one plain sentence, ready to be shown, with no note text and no path in it.
    /// </summary>
    internal sealed class MemoryStateException : Exception
    {
        public MemoryStateException(string message) : base(message) { }
    }

    /// <summary>One line of the activity list: who did what to which note, and when.</summary>
    internal sealed class ActivityEvent
    {
        public DateTime Time;
        /// <summary>saved, updated, archived, restored, deleted, quarantined, missing, external or imported.</summary>
        public string Action;
        public string NoteId;
        public string Title;
        /// <summary>The AI or "user"; empty for what the store found out by itself.</summary>
        public string Actor;
        /// <summary>The folder name of the project the note came from. Shown in the Memory tab only.</summary>
        public string Project;
    }

    /// <summary>An earlier version of a note.</summary>
    internal sealed class HistoryItem
    {
        public string Id;
        public long Rev;
        public DateTime Updated;
        public string Title;
    }

    /// <summary>A deleted note that can still be brought back.</summary>
    internal sealed class TrashItem
    {
        public string Id;
        public string Title;
        public string Type;
        public DateTime DeletedAt;
    }

    /// <summary>What a full check found.</summary>
    internal sealed class CheckReport
    {
        /// <summary>Notes that are fine.</summary>
        public int Notes;
        /// <summary>Files that failed their check and were set aside.</summary>
        public int Quarantined;
        /// <summary>Notes the index knew whose file is gone.</summary>
        public int Missing;
        /// <summary>Index entries that were absent or wrong and were made again from the note file.</summary>
        public int Repaired;
    }

    /// <summary>
    /// The memory on disk: one sealed file per note, a sealed index, earlier versions, a trash, an activity list and
    /// use counters, in one folder that every open Unity Editor of this Windows account shares.
    ///
    ///   keyring.alk             the key (see <see cref="Keyring"/>)
    ///   keyring.bak             a spare copy of it, the same bytes; each of the two is made again from the other
    ///   index.alm               what a search needs of every note; a cache, rebuilt from the notes whenever needed
    ///   notes/(id).alm          one note
    ///   history/(id).(rev).alm  earlier versions, the newest five per note
    ///   trash/(id).alm          deleted notes, kept for 30 days
    ///   activity.alm            the last 300 changes
    ///   usage.alm               how often each note was read, and the characters sent to AIs per day
    ///   quarantine/             files that failed their check, kept for the user
    ///   store.lock              the writer lock        pending   left behind by a writer that died
    ///   READ ME.txt             plain words for somebody who finds the folder
    ///
    /// The note files are the truth. The index only saves opening them: a missing or damaged index never means "no
    /// notes", it means "read the note files again".
    ///
    /// Reading takes no lock. A change takes the writer lock and then: looks at the index and, when the last writer
    /// died, at the whole folder; leaves the marker "pending"; writes the note, then the index, then the activity
    /// list; removes the marker. Each file is replaced in one step, so a reader gets a whole old or a whole new file.
    ///
    /// A file is believed only when its tag fits and it says itself which note and which revision it is. Anything
    /// else is moved to quarantine/ and never read again. While the memory is locked, newer or unavailable nothing in
    /// the folder is created, changed or deleted.
    ///
    /// Nothing runs while nobody calls: no watcher, no timer, no thread. Every public call first compares the index
    /// file's size and time with what it remembers (one look at the file) and reads again what changed, so a second
    /// Editor sees a change at its next call.
    ///
    /// Thread-safe. One gate guards what is kept in memory; the writer lock guards the folder. No Unity API.
    /// </summary>
    internal sealed class MemoryStore : IDisposable
    {
        public const int MaxNotes = 3000;
        public const int HistoryKept = 5;
        public const int TrashDays = 30;
        public const int ActivityKept = 300;
        /// <summary>
        /// The highest revision a note can have. Nobody changes a note that often, but a file made by hand can say
        /// anything, and one more than the largest number there is would be a negative one: a note nobody can open.
        /// </summary>
        public const long MaxRev = 1000000000;

        private const int FileSchema = 1;
        private const int UsageDaysKept = 60;
        private const int FlushAfterChanges = 20;
        private const int FlushAfterSeconds = 60;
        private const int LongestRepairPauseMs = 60000;
        private const string IndexRecord = "index";
        private const string ActivityRecord = "activity";
        private const string UsageRecord = "usage";
        private const string Extension = ".alm";
        private const string DayFormat = "yyyy-MM-dd";

        private const string KeyMissing = "The key file is missing. Without it the notes cannot be opened. Restore a backup, or start a new memory.";
        private const string KeyForeign = "The key file does not belong to these notes, so they cannot be opened. Restore a backup, or start a new memory.";
        private const string ReadOnly = "This memory was changed by a newer Agen-Link. This version can read it but cannot change it. Update Agen-Link to save notes.";
        private const string NoWindows = "The memory needs Windows: it is protected with your Windows account.";
        private const string NewerNote = "This note was made by a newer Agen-Link. Update Agen-Link to change it.";
        private const string NoMoreRevs = "This note cannot be changed any more. Make a new note with its text and delete this one.";
        private const string InTrash ="This note is in the trash. Restore it from the trash first.";
        private const string NotLocked = "A new memory can only be started while the memory is locked.";
        internal const string KeyNotReadNow = "The key file cannot be read right now. Your notes are still there. Try again in a moment.";
        internal const string FolderAwayText = "The folder of the memory cannot be reached. Connect the drive or the network, then try again.";
        private const string CannotSetAside ="The old memory could not be set aside. Close other programs that use its folder, then try again.";
        private const string CannotProtect = "The key for the memory could not be protected on this system, so nothing was saved.";
        private const string FileInUse = "A file of the memory is in use by another program. Try again in a moment.";
        private const string FolderProblem = "The memory's folder could not be read or written. Try again in a moment.";

        private const string ReadMeText =
            "Agen-Link memory\r\n"
            + "================\r\n"
            + "\r\n"
            + "This folder holds your personal memory for Agen-Link: the notes your AI tools keep about how you make games.\r\n"
            + "The notes are encrypted. Only your Windows account on this PC can open them.\r\n"
            + "\r\n"
            + "Please do not edit, rename or delete anything in this folder.\r\n"
            + "A file that was changed is set aside in the folder \"quarantine\" and its note is lost.\r\n"
            + "The file keyring.alk is the key to all notes, and keyring.bak is its spare copy.\r\n"
            + "Without them the notes cannot be opened by anybody, ever.\r\n"
            + "\r\n"
            + "Back up and restore the memory from the Memory tab of the Agen-Link window in Unity.\r\n"
            + "Copying this folder to another PC does not work: the key only opens on this PC, for this Windows account.\r\n";

        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        private static readonly Stopwatch Running = Stopwatch.StartNew();

        private enum Found { Ok, Gone, Bad, Busy }

        /// <summary>Which of the two key files has to be made again from the other one.</summary>
        private enum KeyRepair { None, KeyFile, Spare }

        /// <summary>Size and time of a file: enough to know whether it has to be read again.</summary>
        private struct FileStamp
        {
            public bool Exists;
            public long Length;
            public long Ticks;

            public bool Same(FileStamp other)
            {
                return Exists == other.Exists && Length == other.Length && Ticks == other.Ticks;
            }
        }

        /// <summary>One note in the index: the entry and its line in the index file, so that unchanged notes need no work.</summary>
        private sealed class Slot
        {
            public IndexEntry Entry;
            public string Line;
        }

        private sealed class UsageData
        {
            public readonly Dictionary<string, NoteUsage> Notes = new Dictionary<string, NoteUsage>(StringComparer.Ordinal);
            public readonly Dictionary<string, long> Days = new Dictionary<string, long>(StringComparer.Ordinal);
        }

        private readonly object _gate = new object();
        private readonly string _folder;
        private readonly IKeyProtector _protector;
        private readonly Func<DateTime> _clock;

        /// <summary>How long a change waits for the writer lock, in milliseconds. A field, so that a test need not wait.</summary>
        internal int LockTimeoutMs = 3000;

        /// <summary>How long a repair that did not work is left alone the first time, in milliseconds. A field for the same reason.</summary>
        internal int RepairPauseMs = 2000;

        private bool _disposed;
        private bool _loaded;
        private StoreState _state = StoreState.Empty;
        private string _detail = "";
        private bool _canWrite;
        private Keyring _keyring;
        /// <summary>True once a sealed file opened with the key, so a failing file means "damaged" and not "wrong key".</summary>
        private bool _keyProven;
        private FileStamp _keyStamp;
        private FileStamp _spareStamp;
        /// <summary>True when the open key came out of the spare copy, because the key file is missing or damaged.</summary>
        private bool _keyFromSpare;
        private KeyRepair _keyRepair;
        /// <summary>
        /// True when the state was decided without a file that is there but could not be read just then. It holds only
        /// for as long as that is so: see <see cref="LookAgain"/>. Until then nothing is written.
        /// </summary>
        private bool _undecided;
        /// <summary>That file, or null when it was a folder that could not be listed.</summary>
        private string _unread;
        private long _lookAgainAt;

        /// <summary>What Entries() gives. Never the same object as <see cref="_disk"/>.</summary>
        private Dictionary<string, Slot> _slots = new Dictionary<string, Slot>(StringComparer.Ordinal);
        /// <summary>What index.alm said when it was last read or written here. Null when it was missing or failed.</summary>
        private Dictionary<string, Slot> _disk;
        private ReadOnlyCollection<IndexEntry> _snapshot;
        private FileStamp _indexStamp;
        private bool _indexLoaded;
        private long _generation;
        /// <summary>The list in memory differs from index.alm: the index has to be written.</summary>
        private bool _dirty;
        /// <summary>Something in the folder waits for the writer lock: a file to set aside, a file to check again.</summary>
        private bool _repair;
        /// <summary>A note file nobody here knows yet could not be read. The marker stays and the file is read again until it can be.</summary>
        private bool _notesWaiting;
        /// <summary>The drive or the network folder that holds the memory is not there. Asked again after a pause.</summary>
        private bool _folderAway;
        /// <summary>Set when the store is being closed: whoever waits for the writer lock then gives up at once.</summary>
        private volatile bool _closing;
        private long _repairPausedUntil;
        /// <summary>How often in a row a repair of the key files did not work. Each time the pause gets longer.</summary>
        private int _failedKeyRepairs;
        /// <summary>The index could not be written in this change, so its end does not try (and wait) once more.</summary>
        private bool _indexInUse;
        /// <summary>Note files that failed their check and could not be set aside yet, with their size and time.</summary>
        private Dictionary<string, FileStamp> _bad = new Dictionary<string, FileStamp>(StringComparer.Ordinal);
        /// <summary>Notes whose file has to be read again under the lock whatever its size and time say.</summary>
        private readonly HashSet<string> _recheck = new HashSet<string>(StringComparer.Ordinal);

        private List<ActivityEvent> _activity = new List<ActivityEvent>();
        private FileStamp _activityStamp;
        private bool _activityLoaded;

        private UsageData _usage = new UsageData();
        private FileStamp _usageStamp;
        private bool _usageLoaded;
        private bool _usageLookAgain;
        private readonly Dictionary<string, NoteUsage> _countedNotes = new Dictionary<string, NoteUsage>(StringComparer.Ordinal);
        private readonly Dictionary<string, long> _countedDays = new Dictionary<string, long>(StringComparer.Ordinal);
        private int _countedChanges;
        private DateTime _countedSince;

        /// <summary>Touches nothing on disk. The folder is looked at when the store is first used.</summary>
        public MemoryStore(string folder, IKeyProtector protector, Func<DateTime> clock = null)
        {
            if (string.IsNullOrEmpty(folder)) throw new ArgumentException("A folder for the memory is needed.");
            _folder = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            _protector = protector ?? new UnavailableKeyProtector();
            _clock = clock ?? (() => DateTime.UtcNow);
        }

        public string Folder { get { return _folder; } }

        public StoreState State
        {
            get
            {
                lock (_gate)
                {
                    Enter(true);
                    return _state;
                }
            }
        }

        /// <summary>One plain sentence about a state that is not simply fine, or an empty text.</summary>
        public string StateDetail
        {
            get
            {
                lock (_gate)
                {
                    Enter(true);
                    return _detail;
                }
            }
        }

        /// <summary>True when a save can work: the memory is ready and not read-only, or it is empty and can be made.</summary>
        public bool CanWrite
        {
            get
            {
                lock (_gate)
                {
                    Enter(true);
                    return _canWrite;
                }
            }
        }

        /// <summary>
        /// The id of this memory (32 hex digits), or an empty text while there is none or it cannot be opened. It is no
        /// secret: it only tells two memories apart.
        /// </summary>
        public string StoreId
        {
            get
            {
                lock (_gate)
                {
                    Enter(true);
                    if (_keyring == null) return "";
                    var hex = new StringBuilder(2 * _keyring.StoreId.Length);
                    foreach (byte b in _keyring.StoreId) hex.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                    return hex.ToString();
                }
            }
        }

        /// <summary>
        /// Shows that this very memory made some data (see <see cref="MemoryKeys.OriginProof"/>), or null while the memory
        /// is not open.
        /// </summary>
        public byte[] OriginProof(byte[] data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            lock (_gate)
            {
                Enter(true);
                return _keyring == null ? null : _keyring.Keys.OriginProof(data);
            }
        }

        private string KeyPath { get { return Path.Combine(_folder, "keyring.alk"); } }
        private string SparePath { get { return Path.Combine(_folder, "keyring.bak"); } }
        private string IndexPath { get { return Path.Combine(_folder, "index" + Extension); } }
        private string ActivityPath { get { return Path.Combine(_folder, "activity" + Extension); } }
        private string UsagePath { get { return Path.Combine(_folder, "usage" + Extension); } }
        private string LockPath { get { return Path.Combine(_folder, "store.lock"); } }
        private string PendingPath { get { return Path.Combine(_folder, "pending"); } }
        private string ReadMePath { get { return Path.Combine(_folder, "READ ME.txt"); } }
        private string NotesDir { get { return Path.Combine(_folder, "notes"); } }
        private string HistoryDir { get { return Path.Combine(_folder, "history"); } }
        private string TrashDir { get { return Path.Combine(_folder, "trash"); } }
        private string QuarantineDir { get { return Path.Combine(_folder, "quarantine"); } }

        private string NotePath(string id)
        {
            return Path.Combine(NotesDir, id + Extension);
        }

        private string TrashPath(string id)
        {
            return Path.Combine(TrashDir, id + Extension);
        }

        private string HistoryPath(string id, long rev)
        {
            return Path.Combine(HistoryDir, id + "." + rev.ToString(CultureInfo.InvariantCulture) + Extension);
        }

        // ---- reading ---------------------------------------------------------------------------------------------

        /// <summary>
        /// Every note, ordered by id. A snapshot: the list never changes, a later call gives a new one. The entry
        /// objects are shared and read-only, and an entry stays the same object for as long as its note is unchanged.
        /// </summary>
        public IReadOnlyList<IndexEntry> Entries()
        {
            lock (_gate)
            {
                Enter();
                return View();
            }
        }

        /// <summary>
        /// How many notes wait for the user's approval, as far as this store knows them now. For a label that is drawn
        /// often: it opens no file and never waits. -1 while the store is busy.
        /// </summary>
        public int WaitingForReview()
        {
            if (!Monitor.TryEnter(_gate)) return -1;
            try
            {
                int waiting = 0;
                foreach (IndexEntry entry in View()) if (entry.Status == NoteStatus.Candidate) waiting++;
                return waiting;
            }
            finally { Monitor.Exit(_gate); }
        }

        /// <summary>The note, or null when there is none or its file failed the check.</summary>
        public Note Read(string id)
        {
            lock (_gate)
            {
                Enter();
                if (_state != StoreState.Ready || !Note.IsValidId(id)) return null;

                string path = NotePath(id);
                Slot slot;
                bool known = _slots.TryGetValue(id, out slot);
                if (!known)
                {
                    FileStamp bad;
                    if (!File.Exists(path) || (_bad.TryGetValue(id, out bad) && bad.Same(StampOf(path)))) return null;
                }

                Note note;
                byte[] bytes;
                switch (LoadNote(id, path, out note, out bytes))
                {
                    case Found.Ok:
                        if (!known || slot.Entry.Rev != note.Rev)
                        {
                            // The list is behind the file. It is corrected here, and on disk as soon as the lock is free.
                            // No size and time are noted: the file is read once more before the index is written.
                            SetSlot(IndexEntry.From(note, -1, 0, Tokenizer.TermCounts(note.Body)));
                            _recheck.Add(id);
                            _repair = true;
                            TryRepair();
                        }
                        return note;
                    case Found.Bad:
                        _bad[id] = StampOf(path);
                        DropSlot(id);
                        _repair = true;
                        TryRepair();
                        return null;
                    case Found.Gone:
                        if (known)
                        {
                            DropSlot(id);
                            TryRepair();
                        }
                        return null;
                    default:
                        throw new IOException(FileInUse);
                }
            }
        }

        /// <summary>Deleted notes that can still be brought back, the last deleted first.</summary>
        public IReadOnlyList<TrashItem> Trash()
        {
            lock (_gate)
            {
                Enter();
                var items = new List<TrashItem>();
                if (_state != StoreState.Ready) return items;
                foreach (FileInfo file in ListQuietly(TrashDir, "*" + Extension))
                {
                    string id = IdOf(file.Name);
                    if (id == null) continue;
                    Note note = ReadSealedNote(file.FullName, id, -1);
                    if (note == null) continue;
                    FileStamp stamp = StampOf(file.FullName);
                    if (!stamp.Exists) continue;
                    items.Add(new TrashItem { Id = id, Title = note.Title, Type = note.Type, DeletedAt = new DateTime(stamp.Ticks, DateTimeKind.Utc) });
                }
                items.Sort((a, b) =>
                {
                    int byTime = b.DeletedAt.CompareTo(a.DeletedAt);
                    return byTime != 0 ? byTime : string.CompareOrdinal(a.Id, b.Id);
                });
                return items;
            }
        }

        /// <summary>The earlier versions of a note that are still kept, the newest first.</summary>
        public IReadOnlyList<HistoryItem> History(string id)
        {
            lock (_gate)
            {
                Enter();
                var items = new List<HistoryItem>();
                if (_state != StoreState.Ready || !Note.IsValidId(id)) return items;
                foreach (long rev in HistoryRevs(id))
                {
                    Note note = ReadSealedNote(HistoryPath(id, rev), id, rev);
                    if (note != null) items.Add(new HistoryItem { Id = id, Rev = rev, Updated = note.Updated, Title = note.Title });
                }
                return items;
            }
        }

        /// <summary>One earlier version, or null when it is not kept (any more) or its file failed the check.</summary>
        public Note ReadHistory(string id, long rev)
        {
            lock (_gate)
            {
                Enter();
                if (_state != StoreState.Ready || !Note.IsValidId(id) || rev < 0) return null;
                return ReadSealedNote(HistoryPath(id, rev), id, rev);
            }
        }

        /// <summary>The last changes, the newest first.</summary>
        public IReadOnlyList<ActivityEvent> Activity(int max = 50)
        {
            lock (_gate)
            {
                Enter();
                var result = new List<ActivityEvent>();
                if (_state != StoreState.Ready || max <= 0) return result;
                List<ActivityEvent> all = LoadActivity(false);
                for (int i = all.Count - 1; i >= 0 && result.Count < max; i--)
                {
                    ActivityEvent e = all[i];
                    result.Add(new ActivityEvent { Time = e.Time, Action = e.Action, NoteId = e.NoteId, Title = e.Title, Actor = e.Actor, Project = e.Project });
                }
                return result;
            }
        }

        // ---- changing --------------------------------------------------------------------------------------------

        /// <summary>
        /// Saves a new note or a new version of one. Gives back the note as it was written: with its id, the next
        /// revision and the dates from the clock. The note that was handed in is not changed.
        /// With <paramref name="expectedRev"/> of 0 or more the save is refused with
        /// <see cref="MemoryConflictException"/> unless the note on disk has exactly that revision.
        /// The note rules and the scrubber are the caller's work: only a missing title, an invalid id and an unknown
        /// type or status are refused here.
        /// </summary>
        public Note Save(Note note, string actor, long expectedRev = -1, bool keepHistory = true)
        {
            Check(note, false);
            lock (_gate)
            {
                Writable(true);
                return UnderLock(LockTimeoutMs, true, null, (now, events) => Write(note, actor ?? "", expectedRev, keepHistory, false, now, events));
            }
        }

        /// <summary>
        /// Writes a note as it is given, with its id, revision and dates: for Restore. Over a note that is there the
        /// old version becomes an earlier version, and the revision is raised above the old one when it is not higher
        /// already, so that nobody mistakes the new text for the old. A revision below 0 or above <see cref="MaxRev"/>
        /// is refused with an ArgumentException, like a note without a title.
        /// </summary>
        public Note Import(Note note, string actor)
        {
            Check(note, true);
            lock (_gate)
            {
                Writable(true);
                return UnderLock(LockTimeoutMs, true, null, (now, events) => Write(note, actor ?? "", -1, true, true, now, events));
            }
        }

        /// <summary>Sets active, candidate or archived. False when there is no such note.</summary>
        public bool SetStatus(string id, string status, string actor)
        {
            if (!NoteStatus.IsValid(status)) throw new ArgumentException("That is not a status a note can have.");
            lock (_gate)
            {
                if (!Writable(false) || !Note.IsValidId(id)) return false;
                return UnderLock(LockTimeoutMs, false, null, (now, events) =>
                {
                    Note note = Existing(id, now, events);
                    if (note == null) return false;
                    if (note.IsNewer) throw new MemoryStateException(NewerNote);
                    if (note.Status == status) return true;

                    string action = status == NoteStatus.Archived ? "archived" : (note.Status == NoteStatus.Archived ? "restored" : "updated");
                    note.Status = status;
                    note.Rev = NextRev(note.Rev);
                    note.Updated = now;
                    WriteNote(note);
                    events.Add(NewEvent(now, action, id, note.Title, actor, note.OriginLabel));
                    return true;
                });
            }
        }

        /// <summary>Moves a note to the trash, where it stays for <see cref="TrashDays"/> days. False when there is no such note.</summary>
        public bool Delete(string id, string actor)
        {
            lock (_gate)
            {
                if (!Writable(false) || !Note.IsValidId(id)) return false;
                return UnderLock(LockTimeoutMs, false, null, (now, events) =>
                {
                    Note note = Existing(id, now, events);
                    if (note == null) return false;
                    if (note.IsNewer) throw new MemoryStateException(NewerNote);

                    // A file with this id cannot be in the trash already. If one is, it is kept and not overwritten.
                    if (File.Exists(TrashPath(id))) MemoryFiles.MoveAside(TrashPath(id), QuarantineDir);
                    // The time first: it says when the note was deleted, and a note must never look older than it is.
                    string path = NotePath(id);
                    Touch(path, now);
                    if (MemoryFiles.MoveAside(path, TrashDir) == null) return false;
                    DropSlot(id);
                    events.Add(NewEvent(now, "deleted", id, note.Title, actor, note.OriginLabel));
                    return true;
                });
            }
        }

        /// <summary>Brings a deleted note back as it was. False when it is not in the trash or a note with its id exists.</summary>
        public bool RestoreFromTrash(string id, string actor)
        {
            lock (_gate)
            {
                if (!Writable(false) || !Note.IsValidId(id) || !File.Exists(TrashPath(id))) return false;
                return UnderLock(LockTimeoutMs, false, null, (now, events) =>
                {
                    string from = TrashPath(id);
                    if (!File.Exists(from) || File.Exists(NotePath(id))) return false;
                    DropSlot(id);   // an entry without a file, left from before the note was deleted
                    if (_slots.Count >= MaxNotes) throw new MemoryStateException(FullMessage());

                    Note note;
                    byte[] bytes;
                    switch (LoadNote(id, from, out note, out bytes))
                    {
                        case Found.Ok: break;
                        case Found.Bad:
                            SetAside(from, id, "", now, events, null);
                            return false;
                        case Found.Busy: throw new IOException(FileInUse);
                        default: return false;
                    }

                    string to = MemoryFiles.MoveAside(from, NotesDir);
                    if (to == null) return false;
                    FileStamp stamp = StampOf(to);
                    SetSlot(IndexEntry.From(note, stamp.Length, stamp.Ticks, Tokenizer.TermCounts(note.Body)));
                    events.Add(NewEvent(now, "restored", id, note.Title, actor, note.OriginLabel));
                    return true;
                });
            }
        }

        /// <summary>
        /// The notes whose file failed its check and was set aside, while an earlier version of them still opens. Each
        /// is shown as that version: its title, its type and the time it was written.
        /// </summary>
        public IReadOnlyList<TrashItem> Damaged()
        {
            lock (_gate)
            {
                Enter();
                var items = new List<TrashItem>();
                if (_state != StoreState.Ready) return items;
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (FileInfo file in ListQuietly(QuarantineDir, "*"))
                {
                    int end = 0;
                    while (end < file.Name.Length && char.IsLetterOrDigit(file.Name[end])) end++;
                    string id = file.Name.Substring(0, end);
                    if (!Note.IsValidId(id) || !seen.Add(id)) continue;
                    Note version = DamagedVersion(id);
                    if (version != null) items.Add(new TrashItem { Id = id, Title = version.Title, Type = version.Type, DeletedAt = version.Updated });
                }
                return items;
            }
        }

        /// <summary>Puts the newest earlier version of a damaged note back into the list. False when there is none, or the note is there.</summary>
        public bool RestoreDamaged(string id, string actor)
        {
            lock (_gate)
            {
                if (!Writable(false) || !Note.IsValidId(id)) return false;
                Note version = DamagedVersion(id);
                if (version == null) return false;
                // One above the lost version, which came right after this one: nobody takes the text for the lost one.
                version.Rev = NextRev(NextRev(version.Rev));
                return Import(version, actor) != null;
            }
        }

        /// <summary>The newest earlier version that opens, for a note that is neither in the list nor in the trash. Else null.</summary>
        private Note DamagedVersion(string id)
        {
            if (_slots.ContainsKey(id) || File.Exists(NotePath(id)) || File.Exists(TrashPath(id))) return null;
            var revs = new List<long>(HistoryRevs(id));
            revs.Sort();
            for (int i = revs.Count - 1; i >= 0; i--)
            {
                Note note = ReadSealedNote(HistoryPath(id, revs[i]), id, revs[i]);
                if (note != null) return note;
            }
            return null;
        }

        /// <summary>
        /// Deletes the notes that have been in the trash for more than <see cref="TrashDays"/> days, with their earlier
        /// versions and everything else <see cref="DeleteForever"/> removes. Gives the number of notes that are gone
        /// from the trash. A note of which a file is in use right now stays in the trash, is not counted and is tried
        /// again by the next purge.
        /// </summary>
        public int PurgeTrash()
        {
            lock (_gate)
            {
                if (!Writable(false) || OldTrash(Now()).Count == 0) return 0;
                return UnderLock(LockTimeoutMs, false, null, (now, events) => PurgeOldTrash(now, events));
            }
        }

        /// <summary>
        /// Deletes a note in the trash for good, with every earlier version, its copies in quarantine/ and its use
        /// counters. Its lines in the activity list stay, without the title. False when it is not in the trash. When a
        /// note with this id is in the memory as well, only the old file in the trash is deleted.
        /// Throws an IOException with a plain sentence when a file of the note could not be deleted: the note is then
        /// still in the trash, and asking again finishes the work.
        /// </summary>
        public bool DeleteForever(string id)
        {
            lock (_gate)
            {
                if (!Writable(false) || !Note.IsValidId(id) || !File.Exists(TrashPath(id))) return false;
                string problem = null;
                bool gone = UnderLock(LockTimeoutMs, false, null, (now, events) =>
                {
                    if (!File.Exists(TrashPath(id))) return false;
                    return RemoveForGood(new[] { id }, now, events, out problem) == 1;
                });
                // Said after the change ended in the usual way: nothing is half-done that a repair would have to mend.
                if (problem != null) throw new IOException(problem);
                return gone;
            }
        }

        /// <summary>
        /// Checks every note file, sets aside what fails, makes the index again, deletes temp files older than an
        /// hour, trash older than <see cref="TrashDays"/> days and earlier versions of notes that are nowhere any more.
        /// </summary>
        public CheckReport CheckAll()
        {
            lock (_gate)
            {
                var report = new CheckReport();
                if (!Writable(false)) return report;
                UnderLock(LockTimeoutMs, false, report, (now, events) =>
                {
                    TimeSpan hour = TimeSpan.FromHours(1);
                    MemoryFiles.DeleteStaleTemps(_folder, hour);
                    MemoryFiles.DeleteStaleTemps(NotesDir, hour);
                    MemoryFiles.DeleteStaleTemps(HistoryDir, hour);
                    PurgeOldTrash(now, events);
                    RemoveOrphanHistory();
                    try
                    {
                        if (!File.Exists(ReadMePath)) MemoryFiles.WriteAtomic(ReadMePath, Utf8.GetBytes(ReadMeText));
                        ForgetUsageOfDeletedNotes(now);
                    }
                    catch (IOException)
                    {
                        // Neither is worth failing the check for.
                    }
                    report.Notes = _slots.Count;
                    return true;
                });
                return report;
            }
        }

        /// <summary>
        /// Works only while the memory is locked: the whole folder is kept under the name
        /// "(folder).locked-(date)-(time)" and the memory is empty again.
        /// </summary>
        public void StartNew()
        {
            lock (_gate)
            {
                Enter();
                LoadState();
                if (_state != StoreState.Locked) throw new MemoryStateException(NotLocked);
                // Nothing is known about this memory: it may be a good one whose key file is only in use, or not there
                // while the PC is offline. A good memory is never put out of use.
                if (_undecided) throw new MemoryStateException(KeyNotReadNow);

                string name = _folder + ".locked-" + Now().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                string target = name;
                for (int n = 2; Directory.Exists(target) || File.Exists(target); n++) target = name + "-" + n.ToString(CultureInfo.InvariantCulture);

                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        Directory.Move(_folder, target);
                        break;
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                    {
                        if (attempt >= 4) throw new MemoryStateException(CannotSetAside);
                        Pause(60);   // a virus scanner may still be looking at a file in it
                    }
                }
                LoadState();
            }
        }

        /// <summary>Forgets what is in memory and looks at the folder again, now.</summary>
        public void Refresh()
        {
            lock (_gate)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(MemoryStore));
                LoadState();
                TryRepair();
            }
        }

        // ---- how often a note is used ------------------------------------------------------------------------------

        /// <summary>How often a note was used, counting what this window has not written yet. Never null. Cheap: no look at the disk.</summary>
        public NoteUsage Usage(string id)
        {
            lock (_gate)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(MemoryStore));
                if (!_loaded) Enter();
                LoadUsage();

                var usage = new NoteUsage();
                if (id == null) return usage;
                NoteUsage part;
                if (_usage.Notes.TryGetValue(id, out part)) Add(usage, part);
                if (_countedNotes.TryGetValue(id, out part)) Add(usage, part);
                return usage;
            }
        }

        /// <summary>
        /// Notes that an AI read these notes in full, and how many characters were sent to it. Only memory changes;
        /// <see cref="Flush"/> writes. It is flushed by itself after 20 changes or a minute, at the next call.
        /// </summary>
        public void CountUse(IEnumerable<string> ids, int charsServed)
        {
            lock (_gate)
            {
                Enter();
                DateTime now = Now();
                bool counted = false;
                if (ids != null)
                {
                    foreach (string id in ids)
                    {
                        if (!Note.IsValidId(id)) continue;
                        NoteUsage usage = Counted(id);
                        if (usage.Uses < int.MaxValue) usage.Uses++;
                        usage.LastUsed = now;
                        counted = true;
                    }
                }
                if (charsServed > 0)
                {
                    string day = now.ToString(DayFormat, CultureInfo.InvariantCulture);
                    long before;
                    _countedDays.TryGetValue(day, out before);
                    _countedDays[day] = before + charsServed;
                    counted = true;
                }
                if (counted) CountedOne(now);
            }
        }

        /// <summary>Notes that the error a note is about came back.</summary>
        public void CountRecurrence(string id)
        {
            lock (_gate)
            {
                Enter();
                if (!Note.IsValidId(id)) return;
                NoteUsage usage = Counted(id);
                if (usage.Recurrences < int.MaxValue) usage.Recurrences++;
                CountedOne(Now());
            }
        }

        /// <summary>The characters sent to AIs since that day, the day itself included. Days are counted in UTC; 60 days are kept.</summary>
        public int CharsServedSince(DateTime sinceUtc)
        {
            lock (_gate)
            {
                Enter();
                _usageLookAgain = true;
                LoadUsage();
                if (sinceUtc.Kind == DateTimeKind.Local) sinceUtc = sinceUtc.ToUniversalTime();
                string from = sinceUtc.ToString(DayFormat, CultureInfo.InvariantCulture);
                long sum = 0;
                foreach (KeyValuePair<string, long> day in _usage.Days)
                    if (string.CompareOrdinal(day.Key, from) >= 0) sum += day.Value;
                foreach (KeyValuePair<string, long> day in _countedDays)
                    if (string.CompareOrdinal(day.Key, from) >= 0) sum += day.Value;
                return (int)Math.Max(0, Math.Min(int.MaxValue, sum));
            }
        }

        /// <summary>
        /// Writes what was counted: under the lock the file is read as it is now and the counts are ADDED, so two
        /// Editors add up. Never throws for a busy memory; the counts then wait for the next flush.
        /// </summary>
        public void Flush()
        {
            lock (_gate)
            {
                Enter();
                FlushUsage(LockTimeoutMs);
            }
        }

        /// <summary>
        /// Flushes the counters (waiting a second at most) and wipes the keys. Safe to call twice. A change on another
        /// thread that waits for the writer lock gives up at once; one that is at work gets <see cref="LockTimeoutMs"/> to
        /// end. When it needs longer, the store refuses every later call and the keys go with it.
        /// </summary>
        public void Dispose()
        {
            _closing = true;
            if (!Monitor.TryEnter(_gate, Math.Max(0, LockTimeoutMs))) return;
            try
            {
                if (_disposed) return;
                try
                {
                    if (_loaded) FlushUsage(Math.Min(LockTimeoutMs, 1000));
                }
                catch (Exception)
                {
                    // Closing never fails; counts that could not be written are lost.
                }
                _disposed = true;
                DropKeyring();
            }
            finally
            {
                Monitor.Exit(_gate);
            }
        }

        // ---- the state -------------------------------------------------------------------------------------------

        /// <summary>
        /// The start of every public call: one look at the index file (and at the key file where the state is asked
        /// for), reading again what changed. Then what waits for the writer lock is tried, without waiting for it.
        /// </summary>
        private void Enter(bool lookAtKey = false)
        {
            if (_disposed || _closing) throw new ObjectDisposedException(nameof(MemoryStore));
            if (!_loaded)
            {
                LoadState();
            }
            else if (_folderAway)
            {
                // Asking for a network folder that is not there can take seconds, so not at every call.
                if (Running.ElapsedMilliseconds >= _lookAgainAt) LoadState();
            }
            else if (_state == StoreState.Ready)
            {
                if (LookAgain() || (lookAtKey && KeyFilesChanged()))
                {
                    LoadState();
                }
                else
                {
                    FileStamp index = StampOf(IndexPath);
                    if (!_indexLoaded || !index.Same(_indexStamp))
                    {
                        if (KeyFilesChanged()) LoadState();
                        else
                        {
                            LoadIndex(index);
                            Merge(false, false, default(DateTime), null, null);
                        }
                    }
                }
            }
            else if (_state != StoreState.Unavailable)
            {
                if (KeyFilesChanged() || LookAgain()) LoadState();
            }

            TryRepair();
            if (_countedChanges > 0)
            {
                if (_countedChanges >= FlushAfterChanges || (Now() - _countedSince).TotalSeconds > FlushAfterSeconds) FlushUsage(0);
            }
        }

        /// <summary>
        /// Is a key file another one than when the state was decided? One look at the key file. The spare is looked
        /// at too where it matters: while the memory is not open, and while the spare is the only key there is.
        /// </summary>
        private bool KeyFilesChanged()
        {
            if (!StampOf(KeyPath).Same(_keyStamp)) return true;
            return (_state != StoreState.Ready || _keyFromSpare) && !StampOf(SparePath).Same(_spareStamp);
        }

        /// <summary>
        /// Has the state to be decided again, because it was decided without a file that could not be read and that
        /// file is free now? Its size and time do not tell. While it is still in use this costs one try to open it.
        /// </summary>
        private bool LookAgain()
        {
            if (!_undecided) return false;
            return _unread != null ? !MemoryFiles.CannotBeReadNow(_unread) : Running.ElapsedMilliseconds >= _lookAgainAt;
        }

        /// <summary>
        /// Looks at the folder from the start and decides the state. Never writes: a key file that has to be made
        /// again is only noted, for <see cref="RepairKeyFiles"/>.
        /// </summary>
        private void LoadState()
        {
            _loaded = true;
            _undecided = false;
            _unread = null;
            _keyRepair = KeyRepair.None;
            _keyFromSpare = false;
            DropKeyring();
            _keyProven = false;
            _indexLoaded = false;
            _indexStamp = default(FileStamp);
            _dirty = false;
            _repair = false;
            _notesWaiting = false;
            _folderAway = false;
            _bad.Clear();
            _recheck.Clear();
            _activityLoaded = false;
            _usageLoaded = false;
            _usage = new UsageData();
            _keyStamp = StampOf(KeyPath);
            _spareStamp = StampOf(SparePath);

            if (!_protector.Available)
            {
                Close(StoreState.Unavailable, NoWindows, false);
                return;
            }

            Keyring keyring = null;
            string problem = null;
            string wait = null;
            KeyringState found = KeyringState.Missing;
            if (_keyStamp.Exists) found = Keyring.TryLoad(KeyPath, _protector, out keyring, out problem, out _undecided);
            if (_undecided)
            {
                _unread = KeyPath;   // nothing is known about it, so nothing is done about it
            }
            else if (found != KeyringState.Ready && found != KeyringState.Newer && _spareStamp.Exists)
            {
                // The key file is lost, or its key does not open. The second can mean another Windows account, and a
                // memory of another account is left alone; but then its spare does not open either. A spare that opens
                // here, names the same memory and fits the notes says that the key file is damaged.
                bool lost = found != KeyringState.Locked;
                Keyring spare;
                string spareProblem;
                KeyringState foundSpare = Keyring.TryLoad(SparePath, _protector, out spare, out spareProblem, out _undecided);
                if (_undecided)
                {
                    _unread = SparePath;
                    wait = spareProblem;
                }
                if (foundSpare == KeyringState.Newer && lost)
                {
                    Close(StoreState.Newer, spareProblem, false);
                    return;
                }
                if (foundSpare == KeyringState.Ready && !lost && !Keyring.NamesMemory(KeyPath, spare.StoreId))
                {
                    spare.Dispose();
                }
                else if (foundSpare == KeyringState.Ready)
                {
                    bool sure;
                    if (OpenWith(spare, out sure) && sure)
                    {
                        _keyFromSpare = true;
                        if (_canWrite) _keyRepair = KeyRepair.KeyFile;
                        Merge(false, false, default(DateTime), null, null);
                        return;
                    }
                    DropKeyring();   // the spare of another memory: as good as none
                    if (!sure) wait = FileInUse;   // or its own spare, which only a file in use could tell
                }
            }
            switch (found)
            {
                case KeyringState.Ready:
                    break;
                case KeyringState.Missing:
                    // Notes without their key cannot be opened by any new key. Making one would only hide that.
                    if (HasNoteFiles()) Close(StoreState.Locked, wait ?? KeyMissing, false);
                    else if (Reachable(_folder)) Close(StoreState.Empty, "", true);
                    else
                    {
                        // Not a memory without notes: nobody can say what is in it.
                        _folderAway = true;
                        _lookAgainAt = Running.ElapsedMilliseconds + RepairPauseMs;
                        Close(StoreState.Unavailable, FolderAwayText, false);
                    }
                    return;
                case KeyringState.Newer:
                    Close(StoreState.Newer, problem, false);
                    return;
                default:
                    Close(StoreState.Locked, wait ?? problem, false);
                    return;
            }

            bool certain;
            if (!OpenWith(keyring, out certain))
            {
                // A key that opens, but not one file here: it belongs to another memory. Setting every note aside as
                // "damaged" would be the worst answer, so nothing is touched.
                DropKeyring();
                Close(StoreState.Locked, KeyForeign, false);
                return;
            }
            // The spare is written over only when this is surely the right key: the spare could be the right one.
            if (_canWrite && certain && Keyring.SpareNeedsWriting(KeyPath, SparePath, _protector)) _keyRepair = KeyRepair.Spare;
            Merge(false, false, default(DateTime), null, null);
        }

        /// <summary>
        /// Takes this key as the memory's key, reads the index with it and asks whether it belongs to the files here.
        /// False when it does not; the caller then closes the memory. <paramref name="certain"/> is false when the
        /// answer is yes only because no file could be read right now.
        /// </summary>
        private bool OpenWith(Keyring keyring, out bool certain)
        {
            _keyring = keyring;
            _state = StoreState.Ready;
            _canWrite = keyring.WriteAllowed;
            _detail = keyring.WriteAllowed ? "" : ReadOnly;

            // Entries whose line in the index did not change stay the same objects; everything else is read again.
            LoadIndex(StampOf(IndexPath));
            _slots = new Dictionary<string, Slot>(StringComparer.Ordinal);
            _snapshot = null;
            certain = true;
            if (!_keyProven && !ProveKey(out certain)) return false;
            _keyProven = true;
            if (!certain)
            {
                _undecided = true;
                _lookAgainAt = Running.ElapsedMilliseconds + RepairPauseMs;
            }
            return true;
        }

        /// <summary>
        /// Under the writer lock: makes the key file again from its spare copy, or the spare from the key file. A
        /// damaged key file is moved to quarantine/. Everything is looked at once more first, because another window
        /// may have done it by now. Throws an IOException when the key file could not be put back: nothing is saved
        /// with a key of which only one copy is left. A spare that cannot be written stops nobody; it is tried again
        /// when the memory is opened the next time.
        /// A real change waits for a program that has the file. With <paramref name="once"/>, for a repair that
        /// nobody asked for, nobody is kept waiting: it is tried again later, or by the next real change.
        /// </summary>
        private void RepairKeyFiles(bool once)
        {
            LoadState();
            if (_state != StoreState.Ready || !_canWrite) return;
            if (_keyRepair == KeyRepair.KeyFile)
            {
                try
                {
                    Keyring.Copy(SparePath, KeyPath, _protector, _keyring.StoreId, QuarantineDir, once);
                    _failedKeyRepairs = 0;
                }
                catch (IOException)
                {
                    LoadState();
                    if (_keyRepair == KeyRepair.KeyFile) throw new IOException(FileInUse);
                    return;
                }
                LoadState();
            }
            if (_state == StoreState.Ready && _keyRepair == KeyRepair.Spare) WriteSpare(once);
        }

        private void WriteSpare(bool once)
        {
            _keyRepair = KeyRepair.None;
            try
            {
                Keyring.Copy(KeyPath, SparePath, _protector, _keyring.StoreId, null, once);
                _failedKeyRepairs = 0;
            }
            catch (IOException)
            {
                // The key file itself is fine.
                if (once)
                {
                    _keyRepair = KeyRepair.Spare;
                    KeyRepairFailed();
                }
            }
            _spareStamp = StampOf(SparePath);
        }

        /// <summary>Repairs that nobody asked for rest for a while, longer each time: whoever has the file may keep it all day.</summary>
        private void KeyRepairFailed()
        {
            _repairPausedUntil = Running.ElapsedMilliseconds + Math.Min(LongestRepairPauseMs, (long)RepairPauseMs << Math.Min(_failedKeyRepairs, 10));
            _failedKeyRepairs++;
        }

        private void Close(StoreState state, string detail, bool canWrite)
        {
            _state = state;
            _detail = detail ?? "";
            _canWrite = canWrite;
            _slots = new Dictionary<string, Slot>(StringComparer.Ordinal);
            _disk = null;
            _snapshot = null;
            _activity = new List<ActivityEvent>();
        }

        private void DropKeyring()
        {
            if (_keyring != null) _keyring.Dispose();
            _keyring = null;
        }

        /// <summary>True while the drive or the network folder that holds the memory cannot be reached.</summary>
        internal bool FolderAway
        {
            get { lock (_gate) return _folderAway; }
        }

        /// <summary>True while the memory is locked only because its key file cannot be read right now.</summary>
        internal bool KeyUnreadNow
        {
            get { lock (_gate) return _state == StoreState.Locked && _undecided; }
        }

        /// <summary>True while a note file that is in use is missing from the list of notes.</summary>
        internal bool NotesWaiting
        {
            get { lock (_gate) return _notesWaiting; }
        }

        /// <summary>
        /// Can the place of this folder be looked at? The folder itself need not exist yet, but the nearest folder above
        /// it that does must open: a drive that is unplugged has none, and a link to such a place exists but does not open.
        /// </summary>
        private static bool Reachable(string folder)
        {
            try
            {
                for (string at = Path.GetFullPath(folder); !string.IsNullOrEmpty(at); at = Path.GetDirectoryName(at))
                {
                    if (!Directory.Exists(at)) continue;
                    foreach (string any in Directory.EnumerateFileSystemEntries(at)) return any != null;
                    return true;
                }
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return true;   // it is there; what may be done in it shows later
            }
            catch (Exception e) when (e is IOException || e is ArgumentException || e is NotSupportedException)
            {
                return false;
            }
        }

        /// <summary>True when a note, an earlier version or a deleted note is in the folder.</summary>
        private bool HasNoteFiles()
        {
            foreach (string folder in new[] { NotesDir, HistoryDir, TrashDir })
            {
                try
                {
                    if (!Directory.Exists(folder)) continue;
                    foreach (string file in Directory.GetFiles(folder, "*" + Extension))
                        if (file.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)) return true;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    return true;   // cannot look: better to take it for notes than to make a new key over them
                }
            }
            return false;
        }

        /// <summary>
        /// Asked when the index did not open: does this key belong to these files at all? One file with a fitting
        /// tag says yes. Files that all fail say no. No files at all: nothing can be lost, so yes.
        /// <paramref name="certain"/> is false for a yes with files that are there but cannot be read right now.
        /// </summary>
        private bool ProveKey(out bool certain)
        {
            certain = true;
            if (Authentic(ActivityPath) == true || Authentic(UsagePath) == true) return true;
            bool anyFile = false;
            foreach (string folder in new[] { NotesDir, TrashDir, HistoryDir })
            {
                foreach (FileInfo file in ListQuietly(folder, "*" + Extension))
                {
                    bool? authentic = Authentic(file.FullName);
                    if (authentic == true) return true;
                    if (authentic == false) anyFile = true;
                }
            }
            if (!anyFile) certain = !HasNoteFiles();
            return !anyFile;
        }

        /// <summary>True when the file's tag fits the key, false when it does not, null when the file is not there or cannot be read now.</summary>
        private bool? Authentic(string path)
        {
            byte[] bytes;
            try
            {
                if (!File.Exists(path) || !MemoryFiles.TryReadShared(path, out bytes)) return null;
            }
            catch (IOException)
            {
                if (_unread == null) _unread = path;   // matters only when no other file can answer
                return null;
            }

            SealedHeader header;
            if (!MemoryCrypto.TryReadHeader(bytes, out header)) return false;
            try
            {
                MemoryCrypto.Open(_keyring.Keys, bytes, header.Type, null, out header);
                return true;
            }
            catch (MemoryCryptoException e)
            {
                return e.Problem == CryptoProblem.WrongRecord;
            }
        }

        // ---- the index -------------------------------------------------------------------------------------------

        private IReadOnlyList<IndexEntry> View()
        {
            if (_snapshot == null)
            {
                var ids = new List<string>(_slots.Keys);
                ids.Sort(StringComparer.Ordinal);
                var entries = new IndexEntry[ids.Count];
                for (int i = 0; i < entries.Length; i++) entries[i] = _slots[ids[i]].Entry;
                _snapshot = Array.AsReadOnly(entries);
            }
            return _snapshot;
        }

        private static Slot NewSlot(IndexEntry entry)
        {
            return new Slot { Entry = entry, Line = entry.Id + "\t" + entry.ToJson().ToString(Formatting.None) };
        }

        private void SetSlot(IndexEntry entry)
        {
            _slots[entry.Id] = NewSlot(entry);
            _snapshot = null;
            _dirty = true;
        }

        private void DropSlot(string id)
        {
            if (!_slots.Remove(id)) return;
            _snapshot = null;
            _dirty = true;
        }

        /// <summary>
        /// Reads index.alm into <see cref="_disk"/>: null when it is missing or fails in any way, which only means
        /// that the note files have to be read. The file is one sealed text: a line of JSON about the index, then one
        /// line per note, "(id) TAB (entry as JSON)". A line that did not change keeps its entry object.
        /// </summary>
        private void LoadIndex(FileStamp stamp)
        {
            Dictionary<string, Slot> before = _disk;
            _disk = null;
            _indexStamp = stamp;
            _indexLoaded = true;
            _usageLookAgain = true;
            if (!stamp.Exists) return;

            byte[] plain;
            try
            {
                byte[] bytes;
                if (!MemoryFiles.TryReadShared(IndexPath, out bytes)) return;
                SealedHeader header;
                plain = MemoryCrypto.Open(_keyring.Keys, bytes, RecordType.Index, IndexRecord, out header);
            }
            catch (IOException)
            {
                return;
            }
            catch (MemoryCryptoException)
            {
                return;
            }
            _keyProven = true;

            try
            {
                string[] lines = Utf8.GetString(plain).Split('\n');
                JObject head = MemoryJson.ParseObject(lines[0]);
                if (Whole(head, "schema") != FileSchema) return;

                var loaded = new Dictionary<string, Slot>(lines.Length, StringComparer.Ordinal);
                for (int i = 1; i < lines.Length; i++)
                {
                    string line = lines[i];
                    if (line.Length == 0) continue;
                    if (line.Length <= Note.IdLength + 1 || line[Note.IdLength] != '\t') return;
                    string id = line.Substring(0, Note.IdLength);

                    Slot slot = SameLine(before, id, line) ?? SameLine(_slots, id, line);
                    if (slot == null)
                    {
                        IndexEntry entry;
                        try
                        {
                            entry = IndexEntry.FromJson(MemoryJson.ParseObject(line.Substring(Note.IdLength + 1)));
                        }
                        catch (JsonException)
                        {
                            entry = null;
                        }
                        if (entry == null || entry.Id != id) continue;   // the note file is read again
                        slot = new Slot { Entry = entry, Line = line };
                    }
                    loaded[id] = slot;
                }
                _generation = Math.Max(_generation, Whole(head, "generation"));
                _disk = loaded;
            }
            catch (JsonException)
            {
                // Not an index this version can use: the note files are read.
            }
        }

        private static Slot SameLine(Dictionary<string, Slot> slots, string id, string line)
        {
            Slot slot;
            return slots != null && slots.TryGetValue(id, out slot) && slot.Line == line ? slot : null;
        }

        private void WriteIndex()
        {
            IReadOnlyList<IndexEntry> entries = View();
            var lines = new string[entries.Count + 1];
            long generation = _generation + 1;
            lines[0] = new JObject { ["schema"] = FileSchema, ["generation"] = generation, ["count"] = entries.Count }.ToString(Formatting.None);
            for (int i = 0; i < entries.Count; i++) lines[i + 1] = _slots[entries[i].Id].Line;

            byte[] file = MemoryCrypto.Seal(_keyring.Keys, RecordType.Index, IndexRecord, (ulong)generation, Utf8.GetBytes(string.Join("\n", lines)));
            _indexStamp = Replace(IndexPath, file);
            _generation = generation;
            _indexLoaded = true;
            _disk = new Dictionary<string, Slot>(_slots, StringComparer.Ordinal);
            _dirty = false;
        }

        /// <summary>
        /// Compares the note files with the index and makes the list from both. A file whose size and time are the
        /// ones the index noted is believed without opening it; every other file is read. An entry without a file is
        /// dropped.
        ///
        /// Without the lock this only corrects the list in memory. Under the lock it is also said out loud: a file
        /// that fails its check is moved to quarantine/, and events are noted for a file that was set aside, a note
        /// whose file is gone and a genuine file that is older than the index remembered.
        /// </summary>
        private void Merge(bool underLock, bool readAll, DateTime now, List<ActivityEvent> events, CheckReport report)
        {
            FileInfo[] files;
            try
            {
                files = List(NotesDir, "*" + Extension);
            }
            catch (IOException)
            {
                if (underLock) throw;
                if (_disk != null)
                {
                    // The folder cannot be listed right now: the index is the best there is.
                    _slots = new Dictionary<string, Slot>(_disk, StringComparer.Ordinal);
                    _snapshot = null;
                    _dirty = false;
                }
                return;
            }

            var result = new Dictionary<string, Slot>(Math.Max(16, files.Length), StringComparer.Ordinal);
            var stillBad = new Dictionary<string, FileStamp>(StringComparer.Ordinal);
            HashSet<string> setAside = null;
            bool waiting = false;
            foreach (FileInfo file in files)
            {
                string name = file.Name;
                if (!name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)) continue;
                string id = IdOf(name);
                if (id == null)
                {
                    // A memory file under a name no note has: a copy somebody made, or a file that was renamed.
                    if (underLock) SetAside(file.FullName, "", "", now, events, report);
                    else _repair = true;
                    continue;
                }

                FileStamp stamp = StampOf(file);
                if (!stamp.Exists) continue;   // gone since the listing

                FileStamp bad;
                bool knownBad = _bad.TryGetValue(id, out bad) && bad.Same(stamp);
                if (knownBad && !underLock)
                {
                    stillBad[id] = stamp;      // waits for the lock; not read again and not listed
                    continue;
                }

                Slot theirs = null, mine;
                if (_disk != null) _disk.TryGetValue(id, out theirs);
                _slots.TryGetValue(id, out mine);

                Slot use = null;
                bool mustRead = underLock && (readAll || knownBad || _recheck.Contains(id));
                if (!mustRead)
                {
                    if (Fits(theirs, stamp)) use = theirs;
                    else if (Fits(mine, stamp)) use = mine;
                }
                if (use == null)
                {
                    Note note;
                    byte[] bytes;
                    switch (LoadNote(id, file.FullName, out note, out bytes))
                    {
                        case Found.Ok:
                            use = NewSlot(IndexEntry.From(note, stamp.Length, stamp.Ticks, Tokenizer.TermCounts(note.Body)));
                            if (theirs != null && theirs.Line == use.Line) use = theirs;
                            else if (mine != null && mine.Line == use.Line) use = mine;
                            break;
                        case Found.Bad:
                            if (underLock)
                            {
                                Slot known = theirs ?? mine;
                                if (SetAside(file.FullName, id, known != null ? known.Entry.Title : "", now, events, report))
                                    (setAside ?? (setAside = new HashSet<string>(StringComparer.Ordinal))).Add(id);
                                else stillBad[id] = stamp;
                            }
                            else
                            {
                                stillBad[id] = stamp;
                                _repair = true;
                            }
                            continue;
                        case Found.Busy:
                            use = theirs ?? mine;   // cannot be read right now: what is known stays
                            if (use == null)
                            {
                                waiting = true;     // nothing is known: it has to be read again when it is free
                                continue;
                            }
                            break;
                        default:
                            continue;               // gone since the listing
                    }
                }

                if (underLock && theirs != null && use.Entry.Rev < theirs.Entry.Rev) events.Add(NewEvent(now, "external", id, use.Entry.Title, "", ""));
                result[id] = use;
            }

            if (underLock && _disk != null)
            {
                foreach (KeyValuePair<string, Slot> pair in _disk)
                {
                    if (result.ContainsKey(pair.Key) || (setAside != null && setAside.Contains(pair.Key)) || stillBad.ContainsKey(pair.Key)) continue;
                    if (File.Exists(TrashPath(pair.Key))) continue;   // deleted in the usual way; only the index was behind
                    events.Add(NewEvent(now, "missing", pair.Key, pair.Value.Entry.Title, "", ""));
                    if (report != null) report.Missing++;
                }
            }

            int different = 0;
            foreach (KeyValuePair<string, Slot> pair in result)
            {
                Slot onDisk = null;
                if (_disk == null || !_disk.TryGetValue(pair.Key, out onDisk) || (!ReferenceEquals(onDisk, pair.Value) && onDisk.Line != pair.Value.Line)) different++;
            }

            _slots = result;
            _snapshot = null;
            _dirty = _disk == null || different > 0 || _disk.Count != result.Count;
            _bad = stillBad;
            if (report != null) report.Repaired += different;
            _notesWaiting = waiting;
            if (underLock)
            {
                _recheck.Clear();
                _repair = waiting;
                if (waiting) _repairPausedUntil = Running.ElapsedMilliseconds + RepairPauseMs;
            }
            else if (waiting)
            {
                _repair = true;
            }
        }

        private static bool Fits(Slot slot, FileStamp stamp)
        {
            return slot != null && slot.Entry.FileLength == stamp.Length && slot.Entry.FileTicks == stamp.Ticks;
        }

        // ---- one note file ---------------------------------------------------------------------------------------

        /// <summary>Reads and checks a note file. Busy means that it is there but cannot be read right now.</summary>
        private Found LoadNote(string id, string path, out Note note, out byte[] bytes)
        {
            note = null;
            bytes = null;
            try
            {
                if (!MemoryFiles.TryReadShared(path, out bytes)) return Found.Gone;
            }
            catch (IOException)
            {
                return Found.Busy;
            }
            note = OpenNote(id, bytes, -1);
            return note != null ? Found.Ok : Found.Bad;
        }

        /// <summary>
        /// The note in a sealed file, or null when the file is not genuine, is another note than its name says, or
        /// holds another id or revision inside than on its cover.
        /// </summary>
        private Note OpenNote(string id, byte[] bytes, long rev)
        {
            try
            {
                SealedHeader header;
                byte[] plain = MemoryCrypto.Open(_keyring.Keys, bytes, RecordType.Note, id, out header);
                Note note = Note.FromJson(Utf8.GetString(plain));
                if (note.Id != id || note.Rev < 0 || (ulong)note.Rev != header.Revision) return null;
                return rev < 0 || note.Rev == rev ? note : null;
            }
            catch (MemoryCryptoException)
            {
                return null;
            }
            catch (MemoryFormatException)
            {
                return null;
            }
        }

        /// <summary>A note outside notes/ (an earlier version or a deleted note), or null. Never throws and never moves anything.</summary>
        private Note ReadSealedNote(string path, string id, long rev)
        {
            try
            {
                byte[] bytes;
                if (!File.Exists(path) || !MemoryFiles.TryReadShared(path, out bytes)) return null;
                return OpenNote(id, bytes, rev);
            }
            catch (IOException)
            {
                return null;
            }
        }

        /// <summary>Under the lock: the note as it is on disk now, or null. A file that fails its check is set aside here.</summary>
        private Note Existing(string id, DateTime now, List<ActivityEvent> events)
        {
            string path = NotePath(id);
            Slot slot;
            _slots.TryGetValue(id, out slot);
            Note note = null;
            if (File.Exists(path))
            {
                byte[] bytes;
                switch (LoadNote(id, path, out note, out bytes))
                {
                    case Found.Ok:
                        return note;
                    case Found.Busy:
                        throw new IOException(FileInUse);
                    case Found.Bad:
                        if (!SetAside(path, id, slot != null ? slot.Entry.Title : "", now, events, null)) throw new IOException(FileInUse);
                        DropSlot(id);
                        return null;
                }
            }
            if (slot != null)
            {
                DropSlot(id);
                if (!File.Exists(TrashPath(id))) events.Add(NewEvent(now, "missing", id, slot.Entry.Title, "", ""));
            }
            return null;
        }

        private void WriteNote(Note note)
        {
            // Size and time are read back from the disk, so the next look finds the entry up to date.
            FileStamp stamp = Replace(NotePath(note.Id), MemoryCrypto.Seal(_keyring.Keys, RecordType.Note, note.Id, (ulong)note.Rev, Utf8.GetBytes(note.ToJson())));
            SetSlot(IndexEntry.From(note, stamp.Length, stamp.Ticks, Tokenizer.TermCounts(note.Body)));
        }

        /// <summary>The body of Save and Import, under the lock. Every refusal comes before the first change.</summary>
        private Note Write(Note given, string actor, long expectedRev, bool keepHistory, bool import, DateTime now, List<ActivityEvent> events)
        {
            string id = given.Id;
            Note old = null;
            byte[] oldBytes = null;
            Slot slot = null;
            if (id != null)
            {
                _slots.TryGetValue(id, out slot);
                string path = NotePath(id);
                if (File.Exists(path))
                {
                    switch (LoadNote(id, path, out old, out oldBytes))
                    {
                        case Found.Busy:
                            throw new IOException(FileInUse);
                        case Found.Bad:
                            // Not the note it says it is. It is kept out of the way, and this goes on as for a lost note.
                            if (!SetAside(path, id, slot != null ? slot.Entry.Title : "", now, events, null)) throw new IOException(FileInUse);
                            DropSlot(id);
                            break;
                    }
                }
            }

            bool exists = old != null;
            bool inTrash = !exists && id != null && File.Exists(TrashPath(id));
            if (import)
            {
                if (inTrash) throw new MemoryStateException(InTrash);
            }
            else if (exists ? expectedRev >= 0 && old.Rev != expectedRev : expectedRev >= 0 || inTrash)
            {
                throw new MemoryConflictException();
            }
            if ((exists && old.IsNewer) || (!import && given.IsNewer)) throw new MemoryStateException(NewerNote);
            if (!exists && slot == null && _slots.Count >= MaxNotes) throw new MemoryStateException(FullMessage());

            if (id == null)
            {
                do id = Note.NewId();
                while (_slots.ContainsKey(id) || File.Exists(NotePath(id)) || File.Exists(TrashPath(id)));
            }

            // A copy of the caller's note; theirs stays as it is.
            Note saved;
            try
            {
                JObject copy = MemoryJson.ParseObject(given.ToJson());
                copy["id"] = id;
                saved = Note.FromJson(copy.ToString(Formatting.None));
            }
            catch (MemoryFormatException)
            {
                throw new ArgumentException("The note cannot be saved as it is.");
            }

            bool known = exists || slot != null;
            long next = known ? NextRev(exists ? old.Rev : slot.Entry.Rev) : 1;
            if (import)
            {
                saved.Rev = Math.Max(saved.Rev, next);
            }
            else
            {
                saved.Rev = next;
                saved.Updated = now;
                saved.Created = exists ? old.Created : (slot != null ? slot.Entry.Created : now);
                if (saved.Schema < Note.CurrentSchema) saved.Schema = Note.CurrentSchema;
                if (exists && old.Extra != null)
                {
                    // Fields of a newer version that this caller never saw are not wiped by its save.
                    if (saved.Extra == null) saved.Extra = new JObject();
                    foreach (JProperty field in old.Extra.Properties())
                        if (saved.Extra[field.Name] == null) saved.Extra[field.Name] = field.Value.DeepClone();
                }
            }

            if (exists && (keepHistory || import))
            {
                MemoryFiles.WriteAtomic(HistoryPath(id, old.Rev), oldBytes);
                PruneHistory(id, HistoryKept);
            }
            WriteNote(saved);
            events.Add(NewEvent(now, import ? "imported" : (known ? "updated" : "saved"), id, saved.Title, actor, saved.OriginLabel));
            return saved;
        }

        /// <summary>The revision after this one. Refuses the change when there is none: see <see cref="MaxRev"/>.</summary>
        private static long NextRev(long rev)
        {
            if (rev >= MaxRev) throw new MemoryStateException(NoMoreRevs);
            return Math.Max(0, rev) + 1;
        }

        private static void Check(Note note, bool import)
        {
            if (note == null) throw new ArgumentNullException(null, "A note is needed.");
            if (note.Id == null ? import : !Note.IsValidId(note.Id)) throw new ArgumentException("The note has no valid id.");
            // A save counts the revision itself; an import takes it from the file.
            if (import && (note.Rev < 0 || note.Rev > MaxRev)) throw new ArgumentException("The note's revision is not one a note can have.");
            if (!note.IsNewer)
            {
                if (!NoteTypes.IsValid(note.Type)) throw new ArgumentException("The note's type is not one of the kinds of note.");
                if (!NoteStatus.IsValid(note.Status)) throw new ArgumentException("The note's status is not one a note can have.");
            }
            if (string.IsNullOrWhiteSpace(note.Title)) throw new ArgumentException("The note has no title.");
        }

        private static string FullMessage()
        {
            return "The memory is full: it holds " + MaxNotes.ToString("N0", CultureInfo.InvariantCulture) + " notes. Delete some notes first.";
        }

        // ---- under the writer lock ---------------------------------------------------------------------------------

        /// <summary>
        /// Asked before every change. False when there is no memory yet and this change would not make one. Throws
        /// <see cref="MemoryStateException"/> when the memory must not be changed.
        /// </summary>
        private bool Writable(bool mayCreate)
        {
            Enter(true);
            if (_state == StoreState.Empty) LoadState();   // look again: another Editor may have made it, or notes turned up
            if (_state == StoreState.Empty) return mayCreate;
            if (_state != StoreState.Ready || !_canWrite) throw new MemoryStateException(_detail);
            return true;
        }

        /// <summary>
        /// One change, from taking the writer lock to giving it back. In this order: the key file is looked at again,
        /// and made again from its spare copy (or the spare from it) when that is needed; a memory that does not exist
        /// is made (when the change may do that); a marker left by a writer that died has its temp files cleaned up and
        /// the whole folder compared with the index; the marker is set; the change runs; the index is written when it
        /// differs; the events go to the activity list; the marker is removed.
        /// A refusal (conflict, state, argument) comes before the change's first write and still ends cleanly. Any
        /// other failure leaves the marker, so the next writer checks the folder.
        /// <paramref name="askedFor"/> is false for a repair during a call that only reads.
        /// </summary>
        private T UnderLock<T>(int timeoutMs, bool mayCreate, CheckReport report, Func<DateTime, List<ActivityEvent>, T> change, bool askedFor = true)
        {
            DateTime now = Now();
            using (MemoryFiles.Lock(LockPath, timeoutMs, () => _closing))
            {
                _indexInUse = false;
                if (!_loaded || _state == StoreState.Empty || KeyFilesChanged() || LookAgain()) LoadState();
                if (_keyRepair != KeyRepair.None) RepairKeyFiles(!askedFor);
                // Not one file could say whether this is the right key. Nothing is written with it on a guess.
                if (_undecided) throw new IOException(FileInUse);
                if (_state == StoreState.Empty)
                {
                    if (!mayCreate) return default(T);
                    CreateStore();
                }
                if (_state != StoreState.Ready || !_canWrite) throw new MemoryStateException(_detail);

                var events = new List<ActivityEvent>();
                bool ended = false;
                try
                {
                    bool crashed = File.Exists(PendingPath);
                    if (crashed)
                    {
                        // Only writers put temp files into these two folders, and no other writer is alive: every one
                        // of them is dead, whatever its age.
                        MemoryFiles.DeleteStaleTemps(NotesDir, TimeSpan.Zero);
                        MemoryFiles.DeleteStaleTemps(HistoryDir, TimeSpan.Zero);
                        // Other parts of Agen-Link keep small files in the main folder without this lock.
                        MemoryFiles.DeleteStaleTemps(_folder, TimeSpan.FromSeconds(10));
                    }

                    FileStamp index = StampOf(IndexPath);
                    bool again = !_indexLoaded || !index.Same(_indexStamp);
                    if (again) LoadIndex(index);
                    if (again || crashed || report != null || _dirty || _repair || _disk == null || _bad.Count > 0) Merge(true, report != null, now, events, report);
                    if (!crashed) MarkPending();

                    T result;
                    try
                    {
                        result = change(now, events);
                    }
                    catch (Exception e) when (e is MemoryConflictException || e is MemoryStateException || e is ArgumentException)
                    {
                        End(events);
                        ended = true;
                        throw;
                    }
                    End(events);
                    ended = true;
                    return result;
                }
                finally
                {
                    if (!ended)
                    {
                        _dirty = true;
                        _repair = true;
                        _repairPausedUntil = Running.ElapsedMilliseconds + RepairPauseMs;
                    }
                }
            }
        }

        /// <summary>
        /// The end of a change. The note is saved by now, so a problem with the index or the activity list is not a
        /// failed save: the index is a cache that the next call makes again, and the marker stays until it is right.
        /// </summary>
        private void End(List<ActivityEvent> events)
        {
            bool indexRight = true;
            if (_dirty)
            {
                try
                {
                    if (_indexInUse) throw new IOException(FileInUse);
                    WriteIndex();
                }
                catch (IOException)
                {
                    indexRight = false;
                    _repair = true;
                    _repairPausedUntil = Running.ElapsedMilliseconds + RepairPauseMs;
                }
            }
            if (events.Count > 0)
            {
                try
                {
                    AppendActivity(events);
                }
                catch (IOException)
                {
                    // The list of changes is not worth failing a change for.
                }
            }
            // An index without a note that is in use right now looks right to everybody, so the marker has to say it is not.
            if (!indexRight || _notesWaiting) return;
            try
            {
                File.Delete(PendingPath);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // It stays, and the next writer compares the folder with the index once more.
            }
        }

        /// <summary>Under the lock, with no memory there: the explanation for whoever finds the folder, then the key.</summary>
        private void CreateStore()
        {
            Keyring keyring;
            try
            {
                if (!File.Exists(ReadMePath)) MemoryFiles.WriteAtomic(ReadMePath, Utf8.GetBytes(ReadMeText));
                keyring = Keyring.Create(KeyPath, _protector);
            }
            catch (KeyProtectorException)
            {
                throw new MemoryStateException(CannotProtect);
            }
            catch (IOException) when (File.Exists(KeyPath))
            {
                LoadState();   // a key file turned up: that one is the memory's key
                return;
            }

            DropKeyring();
            _keyring = keyring;
            _keyProven = true;
            _keyStamp = StampOf(KeyPath);
            WriteSpare(false);
            _state = StoreState.Ready;
            _detail = "";
            _canWrite = true;
            _slots = new Dictionary<string, Slot>(StringComparer.Ordinal);
            _disk = null;
            _snapshot = null;
            _indexLoaded = false;
            _dirty = false;
        }

        private void MarkPending()
        {
            try
            {
                using (new FileStream(PendingPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                {
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                throw new IOException(FolderProblem);
            }
        }

        /// <summary>
        /// What waits for the writer lock is done now if the lock is free: a file that failed its check is set
        /// aside, an index that differs from the note files is written. When somebody else is writing, nothing
        /// happens; they compare the folder themselves, or the next call tries again.
        /// </summary>
        private void TryRepair()
        {
            if (!SomethingToRepair()) return;
            if (Running.ElapsedMilliseconds < _repairPausedUntil) return;
            if (!KeyStillThere() || !SomethingToRepair()) return;
            try
            {
                UnderLock(0, false, null, (now, events) => true, false);
            }
            catch (MemoryBusyException)
            {
            }
            catch (MemoryStateException)
            {
            }
            catch (IOException)
            {
                if (_keyRepair != KeyRepair.None) KeyRepairFailed();
                else _repairPausedUntil = Running.ElapsedMilliseconds + RepairPauseMs;
            }
        }

        private bool SomethingToRepair()
        {
            return _state == StoreState.Ready && _canWrite && (_dirty || _repair || _keyRepair != KeyRepair.None);
        }

        /// <summary>
        /// Asked before the writer lock is taken for something nobody asked for (a repair, the counters): is the key
        /// file the one this window opened, and may the memory be changed? Taking the lock makes the lock file, and
        /// in a memory whose key is gone not even that is made. No also while it is not known whose key it is.
        /// </summary>
        private bool KeyStillThere()
        {
            if (_state != StoreState.Ready || !_canWrite || _undecided) return false;
            if (!KeyFilesChanged()) return true;
            LoadState();
            return _state == StoreState.Ready && _canWrite && !_undecided;
        }

        /// <summary>Moves a file that failed its check to quarantine/. False when it could not be moved now.</summary>
        private bool SetAside(string path, string id, string title, DateTime now, List<ActivityEvent> events, CheckReport report)
        {
            try
            {
                if (MemoryFiles.MoveAside(path, QuarantineDir) == null) return true;   // gone already
            }
            catch (IOException)
            {
                return false;
            }
            if (events != null) events.Add(NewEvent(now, "quarantined", id, title, "", ""));
            if (report != null) report.Quarantined++;
            return true;
        }

        // ---- earlier versions and the trash ------------------------------------------------------------------------

        /// <summary>The revisions of a note that are kept as earlier versions, the highest first.</summary>
        private List<long> HistoryRevs(string id)
        {
            var revs = new List<long>();
            string start = id + ".";
            foreach (FileInfo file in ListQuietly(HistoryDir, start + "*" + Extension))
            {
                string name = file.Name;
                if (!name.StartsWith(start, StringComparison.Ordinal) || !name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)) continue;
                long rev;
                string middle = name.Substring(start.Length, name.Length - start.Length - Extension.Length);
                if (long.TryParse(middle, NumberStyles.None, CultureInfo.InvariantCulture, out rev)) revs.Add(rev);
            }
            revs.Sort();
            revs.Reverse();
            return revs;
        }

        private void PruneHistory(string id, int keep)
        {
            List<long> revs = HistoryRevs(id);
            for (int i = keep; i < revs.Count; i++) TryDelete(HistoryPath(id, revs[i]));
        }

        /// <summary>
        /// The files in a folder whose name starts with this text, whatever comes after it (a copy somebody made, the
        /// temp file of a writer that died). Throws when the folder cannot be listed: "could not look" must never be
        /// taken for "nothing there".
        /// </summary>
        private static List<FileInfo> FilesThatStartWith(string folder, string start)
        {
            var files = new List<FileInfo>();
            foreach (FileInfo file in List(folder, start + "*"))
                if (file.Name.StartsWith(start, StringComparison.OrdinalIgnoreCase)) files.Add(file);
            return files;
        }

        /// <summary>
        /// Under the lock: removes deleted notes for good. First every file of a note in history/ and its copies in
        /// quarantine/, then its entry in an index that is behind, its titles in the activity list and its use
        /// counters, then the file in the trash. The trash file goes last on purpose: while anything of the note is
        /// left, the note is still in the trash, where the user sees it and where deleting it can be asked for again.
        /// An earlier version must never stay behind with nothing left that points to it.
        /// When a note with that id is in notes/ (somebody put it back from a file backup), only the old file in the
        /// trash goes: everything else belongs to the note that is there.
        /// Gives the number of files that are gone from the trash and, when that is not all of them, the sentence that
        /// says why not.
        /// </summary>
        private int RemoveForGood(ICollection<string> ids, DateTime now, List<ActivityEvent> events, out string problem)
        {
            problem = null;
            var ready = new List<string>();
            var forget = new HashSet<string>(StringComparer.Ordinal);
            foreach (string id in ids)
            {
                if (File.Exists(NotePath(id)))
                {
                    ready.Add(id);
                    continue;
                }
                string why = RemoveCopies(id);
                if (why == null) forget.Add(id);
                else problem = why;
            }

            if (forget.Count > 0)
            {
                try
                {
                    // An index that could not be written when the note was deleted still holds its title, and with the
                    // trash file gone the next writer would take the note for a missing one and write the title down.
                    if (_dirty)
                    {
                        _indexInUse = true;
                        WriteIndex();
                        _indexInUse = false;
                    }
                    ForgetTitles(forget, events);
                    ForgetUsage(forget, now);
                    ready.AddRange(forget);
                }
                catch (IOException)
                {
                    problem = FileInUse;
                }
            }

            int gone = 0;
            foreach (string id in ready)
            {
                try
                {
                    DeleteFile(TrashPath(id));
                    gone++;
                }
                catch (IOException)
                {
                    problem = FileInUse;
                }
            }
            return gone;
        }

        /// <summary>The earlier versions of a note and its copies in quarantine/. Gives null when all are gone, else the reason.</summary>
        private string RemoveCopies(string id)
        {
            List<FileInfo> copies;
            try
            {
                copies = FilesThatStartWith(HistoryDir, id + ".");
                copies.AddRange(FilesThatStartWith(QuarantineDir, id));
            }
            catch (IOException)
            {
                return FolderProblem;
            }
            try
            {
                foreach (FileInfo copy in copies) DeleteFile(copy.FullName);
            }
            catch (IOException)
            {
                return FileInUse;
            }
            return null;
        }

        /// <summary>The note id at the start of a file name, or null when the name does not start with one.</summary>
        private static string LeadingId(string fileName)
        {
            if (fileName == null || fileName.Length < Note.IdLength) return null;
            string id = fileName.Substring(0, Note.IdLength);
            return Note.IsValidId(id) ? id : null;
        }

        /// <summary>
        /// Part of the full check, under the lock: earlier versions whose note is nowhere any more are deleted. A
        /// note is somewhere while a file with its id is in notes/, in the trash or in quarantine/ (also under
        /// another note's name: a sealed file says on its cover which note it is). What is left are the versions of
        /// notes that were deleted for good or whose file disappeared: nothing points to them, nobody could ever
        /// delete them, and "deleted" has to mean deleted.
        /// Nothing is deleted on a guess: when a folder cannot be listed or a file in quarantine/ cannot be looked
        /// at, the next check tries again. A leftover that is in use waits for the next check too.
        /// </summary>
        private void RemoveOrphanHistory()
        {
            try
            {
                FileInfo[] versions = List(HistoryDir, "*");
                if (versions.Length == 0) return;

                var there = new HashSet<string>(StringComparer.Ordinal);
                foreach (string folder in new[] { NotesDir, TrashDir, QuarantineDir })
                {
                    foreach (FileInfo file in List(folder, "*"))
                    {
                        string id = LeadingId(file.Name);
                        if (id != null) there.Add(id);
                        if (folder != QuarantineDir) continue;

                        byte[] bytes;
                        SealedHeader header;
                        if (MemoryFiles.TryReadShared(file.FullName, out bytes) && MemoryCrypto.TryReadHeader(bytes, out header) && Note.IsValidId(header.RecordId))
                            there.Add(header.RecordId);
                    }
                }

                foreach (FileInfo version in versions)
                {
                    string name = version.Name;
                    string id = LeadingId(name);
                    if (id == null || name.Length == Note.IdLength || name[Note.IdLength] != '.' || there.Contains(id)) continue;
                    try
                    {
                        DeleteFile(version.FullName);
                    }
                    catch (IOException)
                    {
                        // In use. The next check tries again.
                    }
                }
            }
            catch (IOException)
            {
                // Could not look at everything, so nothing more is deleted now.
            }
        }

        private List<string> OldTrash(DateTime now)
        {
            var old = new List<string>();
            long limit = now.AddDays(-TrashDays).Ticks;
            foreach (FileInfo file in ListQuietly(TrashDir, "*" + Extension))
            {
                if (IdOf(file.Name) == null) continue;
                FileStamp stamp = StampOf(file);
                if (stamp.Exists && stamp.Ticks < limit) old.Add(file.FullName);
            }
            return old;
        }

        private int PurgeOldTrash(DateTime now, List<ActivityEvent> events)
        {
            var ids = new List<string>();
            foreach (string path in OldTrash(now)) ids.Add(IdOf(Path.GetFileName(path)));
            // A note of which a file cannot be deleted now stays in the trash, and the next purge tries again.
            string problem;
            return RemoveForGood(ids, now, events, out problem);
        }

        // ---- the activity list -------------------------------------------------------------------------------------

        private static ActivityEvent NewEvent(DateTime time, string action, string id, string title, string actor, string project)
        {
            return new ActivityEvent { Time = time, Action = action, NoteId = id ?? "", Title = title ?? "", Actor = actor ?? "", Project = project ?? "" };
        }

        /// <summary>
        /// The list as it is on disk, the oldest first: one sealed JSON object {"schema":1,"events":[...]}. A file
        /// that fails its check counts as an empty list; under the lock it is set aside before a new one is written.
        /// </summary>
        private List<ActivityEvent> LoadActivity(bool underLock)
        {
            FileStamp stamp = StampOf(ActivityPath);
            if (_activityLoaded && stamp.Same(_activityStamp)) return _activity;

            var list = new List<ActivityEvent>();
            if (stamp.Exists)
            {
                try
                {
                    byte[] bytes;
                    if (MemoryFiles.TryReadShared(ActivityPath, out bytes))
                    {
                        SealedHeader header;
                        JObject root = MemoryJson.ParseObject(Utf8.GetString(MemoryCrypto.Open(_keyring.Keys, bytes, RecordType.Activity, ActivityRecord, out header)));
                        var events = root["events"] as JArray;
                        if (events != null)
                        {
                            foreach (JToken token in events)
                            {
                                var o = token as JObject;
                                if (o == null) continue;
                                list.Add(NewEvent(Note.ParseStamp(Text(o, "time")) ?? DateTime.MinValue, Text(o, "action"), Text(o, "id"), Text(o, "title"), Text(o, "actor"), Text(o, "project")));
                            }
                        }
                    }
                }
                catch (IOException)
                {
                    if (underLock) throw;
                    return _activity;   // cannot be read right now: what was known stays, and the next call looks again
                }
                catch (Exception e) when (e is MemoryCryptoException || e is JsonException)
                {
                    list.Clear();
                    if (underLock) MemoryFiles.MoveAside(ActivityPath, QuarantineDir);
                }
            }
            _activity = list;
            _activityStamp = stamp;
            _activityLoaded = true;
            return list;
        }

        private void AppendActivity(List<ActivityEvent> events)
        {
            var all = new List<ActivityEvent>(LoadActivity(true));
            all.AddRange(events);
            if (all.Count > ActivityKept) all.RemoveRange(0, all.Count - ActivityKept);
            WriteActivity(all);
        }

        /// <summary>
        /// Under the lock: empties the title in every event of these notes, in the file and in what this change is
        /// about to add. The events stay. Throws an IOException when the list cannot be read or written now.
        /// </summary>
        private void ForgetTitles(HashSet<string> ids, List<ActivityEvent> events)
        {
            foreach (ActivityEvent e in events)
                if (ids.Contains(e.NoteId)) e.Title = "";

            bool any = false;
            var all = new List<ActivityEvent>();
            foreach (ActivityEvent e in LoadActivity(true))
            {
                bool forget = ids.Contains(e.NoteId) && e.Title.Length > 0;
                any |= forget;
                all.Add(forget ? NewEvent(e.Time, e.Action, e.NoteId, "", e.Actor, e.Project) : e);
            }
            if (any) WriteActivity(all);
        }

        private void WriteActivity(List<ActivityEvent> all)
        {
            var array = new JArray();
            foreach (ActivityEvent e in all)
            {
                array.Add(new JObject
                {
                    ["time"] = Note.Stamp(e.Time),
                    ["action"] = e.Action ?? "",
                    ["id"] = e.NoteId ?? "",
                    ["title"] = e.Title ?? "",
                    ["actor"] = e.Actor ?? "",
                    ["project"] = e.Project ?? "",
                });
            }
            byte[] plain = Utf8.GetBytes(new JObject { ["schema"] = FileSchema, ["events"] = array }.ToString(Formatting.None));
            _activityStamp = Replace(ActivityPath, MemoryCrypto.Seal(_keyring.Keys, RecordType.Activity, ActivityRecord, 1, plain));
            _activity = all;
            _activityLoaded = true;
        }

        // ---- the use counters --------------------------------------------------------------------------------------

        private NoteUsage Counted(string id)
        {
            NoteUsage usage;
            if (!_countedNotes.TryGetValue(id, out usage)) _countedNotes[id] = usage = new NoteUsage();
            return usage;
        }

        private void CountedOne(DateTime now)
        {
            if (_countedChanges++ == 0) _countedSince = now;
            if (_countedChanges >= FlushAfterChanges) FlushUsage(0);
        }

        private static void Add(NoteUsage sum, NoteUsage part)
        {
            sum.Uses = (int)Math.Min(int.MaxValue, (long)sum.Uses + part.Uses);
            sum.Recurrences = (int)Math.Min(int.MaxValue, (long)sum.Recurrences + part.Recurrences);
            if (part.LastUsed > sum.LastUsed) sum.LastUsed = part.LastUsed;
        }

        /// <summary>What usage.alm says, read when it is first needed and again when something says it may have changed.</summary>
        private void LoadUsage()
        {
            if (_usageLoaded && !_usageLookAgain) return;
            _usageLookAgain = false;
            if (_state != StoreState.Ready)
            {
                _usage = new UsageData();
                _usageLoaded = true;
                _usageStamp = default(FileStamp);
                return;
            }
            FileStamp stamp = StampOf(UsagePath);
            if (_usageLoaded && stamp.Same(_usageStamp)) return;
            JObject root = ReadUsageFile(false);
            _usage = Parse(root);
            _usageStamp = stamp;
            _usageLoaded = true;
        }

        /// <summary>
        /// The content of usage.alm: {"schema":1,"notes":{"(id)":{"uses":3,"last":"...","recurrences":1}},"days":{"2026-12-24":5120}}.
        /// Null when it is missing or fails its check; under the lock a failing file is set aside first.
        /// </summary>
        private JObject ReadUsageFile(bool underLock)
        {
            try
            {
                byte[] bytes;
                if (!File.Exists(UsagePath) || !MemoryFiles.TryReadShared(UsagePath, out bytes)) return null;
                SealedHeader header;
                return MemoryJson.ParseObject(Utf8.GetString(MemoryCrypto.Open(_keyring.Keys, bytes, RecordType.Usage, UsageRecord, out header)));
            }
            catch (IOException)
            {
                if (underLock) throw;
                return null;
            }
            catch (Exception e) when (e is MemoryCryptoException || e is JsonException)
            {
                if (underLock) MemoryFiles.MoveAside(UsagePath, QuarantineDir);
                return null;
            }
        }

        private static UsageData Parse(JObject root)
        {
            var data = new UsageData();
            if (root == null) return data;
            var notes = root["notes"] as JObject;
            if (notes != null)
            {
                foreach (JProperty p in notes.Properties())
                {
                    var o = p.Value as JObject;
                    if (o == null) continue;
                    data.Notes[p.Name] = new NoteUsage
                    {
                        Uses = (int)Math.Max(0, Math.Min(int.MaxValue, Whole(o, "uses"))),
                        LastUsed = Note.ParseStamp(Text(o, "last")) ?? DateTime.MinValue,
                        Recurrences = (int)Math.Max(0, Math.Min(int.MaxValue, Whole(o, "recurrences"))),
                    };
                }
            }
            var days = root["days"] as JObject;
            if (days != null)
            {
                foreach (JProperty p in days.Properties())
                    data.Days[p.Name] = Math.Max(0, Whole(days, p.Name));
            }
            return data;
        }

        private void FlushUsage(int timeoutMs)
        {
            if (_countedChanges == 0 || !KeyStillThere()) return;
            try
            {
                DateTime now = Now();
                using (MemoryFiles.Lock(LockPath, timeoutMs))
                {
                    if (KeyFilesChanged())
                    {
                        LoadState();
                        if (_state != StoreState.Ready || !_canWrite || _undecided) return;
                    }
                    WriteUsage(now, false);
                }
            }
            catch (MemoryBusyException)
            {
                // Somebody is saving. The counts wait.
            }
            catch (IOException)
            {
            }
        }

        /// <summary>
        /// Under the lock: reads the file as it is now, ADDS what this window counted, drops days older than 60 and
        /// writes it. Fields a newer version added are kept. The counters of the notes in <paramref name="forget"/>
        /// are dropped, and with <paramref name="forgetDeleted"/> those of every note that is nowhere any more.
        /// </summary>
        private void WriteUsage(DateTime now, bool forgetDeleted, ICollection<string> forget = null)
        {
            JObject root = ReadUsageFile(true) ?? new JObject();
            root["schema"] = FileSchema;
            var notes = root["notes"] as JObject;
            if (notes == null) root["notes"] = notes = new JObject();
            var days = root["days"] as JObject;
            if (days == null) root["days"] = days = new JObject();

            foreach (KeyValuePair<string, NoteUsage> counted in _countedNotes)
            {
                // Another window may have deleted the note for good since it was counted here.
                if (!File.Exists(NotePath(counted.Key)) && !File.Exists(TrashPath(counted.Key))) continue;
                var o = notes[counted.Key] as JObject;
                if (o == null) notes[counted.Key] = o = new JObject();
                o["uses"] = Whole(o, "uses") + counted.Value.Uses;
                DateTime last = Note.ParseStamp(Text(o, "last")) ?? DateTime.MinValue;
                if (counted.Value.LastUsed > last) last = counted.Value.LastUsed;
                if (last > DateTime.MinValue) o["last"] = Note.Stamp(last);
                o["recurrences"] = Whole(o, "recurrences") + counted.Value.Recurrences;
            }
            foreach (KeyValuePair<string, long> counted in _countedDays) days[counted.Key] = Whole(days, counted.Key) + counted.Value;

            string oldest = now.AddDays(1 - UsageDaysKept).ToString(DayFormat, CultureInfo.InvariantCulture);
            var gone = new List<string>();
            foreach (JProperty day in days.Properties())
                if (string.CompareOrdinal(day.Name, oldest) < 0) gone.Add(day.Name);
            foreach (string day in gone) days.Remove(day);

            if (forget != null)
                foreach (string id in forget) notes.Remove(id);
            if (forgetDeleted)
            {
                gone.Clear();
                foreach (JProperty note in notes.Properties())
                    if (!_slots.ContainsKey(note.Name) && !File.Exists(TrashPath(note.Name))) gone.Add(note.Name);
                foreach (string id in gone) notes.Remove(id);
            }

            _usageStamp = Replace(UsagePath, MemoryCrypto.Seal(_keyring.Keys, RecordType.Usage, UsageRecord, 1, Utf8.GetBytes(root.ToString(Formatting.None))));
            _usage = Parse(root);
            _usageLoaded = true;
            _usageLookAgain = false;
            _countedNotes.Clear();
            _countedDays.Clear();
            _countedChanges = 0;
        }

        /// <summary>
        /// Under the lock: drops the use counters of these notes, from the file and from what waits to be written.
        /// The characters per day stay. Throws an IOException when the file cannot be read or written now.
        /// </summary>
        private void ForgetUsage(HashSet<string> ids, DateTime now)
        {
            JObject root = ReadUsageFile(true);
            var notes = root == null ? null : root["notes"] as JObject;
            bool any = false;
            foreach (string id in ids)
            {
                _countedNotes.Remove(id);
                any |= notes != null && notes[id] != null;
            }
            if (any) WriteUsage(now, false, ids);
        }

        /// <summary>Part of the full check: counters of notes that are neither in the memory nor in the trash are dropped.</summary>
        private void ForgetUsageOfDeletedNotes(DateTime now)
        {
            _usageLookAgain = true;
            LoadUsage();
            bool any = _countedChanges > 0;
            if (!any)
            {
                foreach (string id in _usage.Notes.Keys)
                {
                    if (_slots.ContainsKey(id) || File.Exists(TrashPath(id))) continue;
                    any = true;
                    break;
                }
            }
            if (any) WriteUsage(now, true);
        }

        // ---- small helpers -----------------------------------------------------------------------------------------

        /// <summary>The store's clock, in UTC and cut to whole seconds: what a note file can hold.</summary>
        private DateTime Now()
        {
            DateTime time = _clock();
            if (time.Kind == DateTimeKind.Local) time = time.ToUniversalTime();
            return new DateTime(time.Ticks - time.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
        }

        private static FileStamp StampOf(string path)
        {
            try
            {
                return StampOf(new FileInfo(path));
            }
            catch (Exception)
            {
                return default(FileStamp);
            }
        }

        private static FileStamp StampOf(FileInfo file)
        {
            try
            {
                if (!file.Exists) return default(FileStamp);
                return new FileStamp { Exists = true, Length = file.Length, Ticks = file.LastWriteTimeUtc.Ticks };
            }
            catch (Exception)
            {
                return default(FileStamp);   // gone or out of reach between two looks
            }
        }

        /// <summary>
        /// Replaces a file of the memory in one step and gives its new size and time. The time is never the same as
        /// or earlier than the time of the file it replaced: size and time are how every Editor notices a change, and
        /// two writes can fall into the same tick of the system clock, or the clock can be set back. Called under the
        /// writer lock only.
        /// </summary>
        private static FileStamp Replace(string path, byte[] bytes)
        {
            FileStamp before = StampOf(path);
            MemoryFiles.WriteAtomic(path, bytes);
            FileStamp after = StampOf(path);
            if (before.Exists && after.Exists && after.Ticks <= before.Ticks)
            {
                try
                {
                    File.SetLastWriteTimeUtc(path, new DateTime(before.Ticks + 1, DateTimeKind.Utc));
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException)
                {
                    // In use for a moment. The change is then noticed by the size, or at the next write.
                }
                after = StampOf(path);
            }
            return after;
        }

        /// <summary>The note id in a file name "(id).alm", or null when the name is not that.</summary>
        private static string IdOf(string fileName)
        {
            if (fileName == null || !fileName.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)) return null;
            string id = fileName.Substring(0, fileName.Length - Extension.Length);
            return Note.IsValidId(id) ? id : null;
        }

        /// <summary>The files of a folder that fit the pattern; none when the folder is not there. Messages never name the folder.</summary>
        private static FileInfo[] List(string folder, string pattern)
        {
            try
            {
                var info = new DirectoryInfo(folder);
                return info.Exists ? info.GetFiles(pattern) : new FileInfo[0];
            }
            catch (DirectoryNotFoundException)
            {
                return new FileInfo[0];
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                throw new IOException(FolderProblem);
            }
        }

        private static FileInfo[] ListQuietly(string folder, string pattern)
        {
            try
            {
                return List(folder, pattern);
            }
            catch (IOException)
            {
                return new FileInfo[0];
            }
        }

        private static bool TryDelete(string path)
        {
            try
            {
                File.Delete(path);
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static void DeleteFile(string path)
        {
            for (int attempt = 0; !TryDelete(path); attempt++)
            {
                if (attempt >= 3) throw new IOException(FileInUse);
                Pause(40);
            }
        }

        /// <summary>Waits through the same seam as the file code, so a test that does not want to wait does not.</summary>
        private static void Pause(int milliseconds)
        {
            Action<int> sleep = MemoryFiles.Sleep;
            if (sleep != null) sleep(milliseconds);
            else System.Threading.Thread.Sleep(milliseconds);
        }

        /// <summary>Sets a file's time. The system's own message would name the whole path, so it is replaced.</summary>
        private static void Touch(string path, DateTime time)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    File.SetLastWriteTimeUtc(path, time);
                    return;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    if (attempt >= 3) throw new IOException(FileInUse);
                    Pause(40);
                }
            }
        }

        private static string Text(JObject o, string name)
        {
            JToken t = o[name];
            return t != null && t.Type == JTokenType.String ? (string)t : null;
        }

        private static long Whole(JObject o, string name)
        {
            JToken t = o[name];
            if (t == null || t.Type != JTokenType.Integer) return 0;
            try
            {
                return (long)t;
            }
            catch (Exception)
            {
                return 0;   // more digits than a counter ever has
            }
        }
    }
}
