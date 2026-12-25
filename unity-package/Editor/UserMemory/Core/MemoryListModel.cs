using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AgenLink.UserMemory
{
    /// <summary>The chips above the list of the Memory tab.</summary>
    internal enum MemoryFilter { All, Review, Style, Workflow, Mistakes, Techniques, Notes, Archived, Trash }

    /// <summary>What the Memory tab shows as a whole.</summary>
    internal enum MemoryScreen { Loading, Off, NotAvailable, Locked, Newer, Empty, Notes }

    /// <summary>Numbers the wording depends on. The tab fills them from the store, the service and the backup code, so the words cannot drift from the rules.</summary>
    internal sealed class MemoryLimits
    {
        public int MaxPinned = 5;
        public int TrashDays = 30;
        public int MinPassphrase = 8;
    }

    /// <summary>How often a note was sent to an AI, and how often the error it is about came back.</summary>
    internal sealed class MemoryUse
    {
        public int Uses;
        public DateTime LastUsed;
        public int CameBack;
    }

    /// <summary>What the tab needs to know about the open project. Taken on the main thread, read anywhere.</summary>
    internal sealed class MemoryProject
    {
        public string Folder = "", Key = "", Label = "", UnityVersion = "", UnityMajor = "", Pipeline = "", Platform = "";
        public bool Shared;
    }

    /// <summary>One deleted note, as the trash lists it.</summary>
    internal sealed class MemoryTrashEntry
    {
        public string Id, Title, Type;
        public DateTime DeletedAt;
        /// <summary>Not deleted by the user: its file was damaged, and this is an earlier version that still opens.</summary>
        public bool Damaged;
    }

    /// <summary>
    /// Everything the Memory tab knows at one moment. The tab fills it on a worker thread; after that it is only read.
    /// It holds no Unity object and no open file, so every rule about what to show can be tested without a window.
    /// </summary>
    internal sealed class MemorySnapshot
    {
        /// <summary>The whole-memory switch in Settings.</summary>
        public bool SwitchedOn = true;
        /// <summary>The name of the store's state: Ready, Empty, Locked, Newer or Unavailable. Empty while it is not known yet.</summary>
        public string State = "";
        /// <summary>The store's own plain sentence about its state, when it has one.</summary>
        public string StateDetail = "";
        /// <summary>Locked only because the key file cannot be read right now. Then nothing is offered that would put the notes out of use.</summary>
        public bool KeyUnreadNow;
        public bool CanWrite;
        public List<IndexEntry> Entries = new List<IndexEntry>();
        public List<MemoryTrashEntry> Trash = new List<MemoryTrashEntry>();
        public Dictionary<string, MemoryUse> Use = new Dictionary<string, MemoryUse>(StringComparer.Ordinal);
        public string Folder = "";
        /// <summary>The user's roaming profile folder, so the tab can write %APPDATA% in place of it.</summary>
        public string AppData = "";
        /// <summary>The open project is a git repository with a remote.</summary>
        public bool Shared;
        /// <summary>Characters of notes sent to AIs in the last seven days.</summary>
        public int CharsThisWeek;
        /// <summary>Characters of the pinned rules as an AI gets them, once per session.</summary>
        public int PinnedChars;
        /// <summary>Files that failed their check and were set aside.</summary>
        public int Quarantined;
        public string QuarantineFolder = "";
        public MemoryLimits Limits = new MemoryLimits();
    }

    /// <summary>One line of the list.</summary>
    internal sealed class MemoryRow
    {
        public string Id, Title, Detail;
        public bool Pinned, Unconfirmed, Archived, InTrash;
    }

    internal sealed class MemoryCounts
    {
        public int All, Review, Style, Workflow, Mistakes, Techniques, Notes, Archived, Trash, Pinned;

        public int Of(MemoryFilter filter)
        {
            switch (filter)
            {
                case MemoryFilter.All: return All;
                case MemoryFilter.Review: return Review;
                case MemoryFilter.Style: return Style;
                case MemoryFilter.Workflow: return Workflow;
                case MemoryFilter.Mistakes: return Mistakes;
                case MemoryFilter.Techniques: return Techniques;
                case MemoryFilter.Notes: return Notes;
                case MemoryFilter.Archived: return Archived;
                case MemoryFilter.Trash: return Trash;
                default: return 0;
            }
        }
    }

    internal sealed class MemoryChip
    {
        public MemoryFilter Filter;
        /// <summary>The name alone ("To review"); <see cref="Label"/> adds the count ("To review 3").</summary>
        public string Name, Label, Tooltip;
        public int Count;
    }

    /// <summary>A screen that stands in for the list: a title, a few sentences and the buttons that fit.</summary>
    internal sealed class MemoryScreenText
    {
        public string Title = "";
        public List<string> Lines = new List<string>();
        /// <summary>Ids from <see cref="MemoryActions"/>.</summary>
        public List<string> Buttons = new List<string>();
    }

    internal sealed class MemoryField
    {
        public string Label, Text;
    }

    internal sealed class MemoryLink
    {
        public string Id, Title;
    }

    /// <summary>The right-hand pane for one note, in words.</summary>
    internal sealed class MemoryDetail
    {
        public string Id, Title = "", Meta = "", When = "", Body = "", Counts = "";
        public List<MemoryField> Fields = new List<MemoryField>();
        public List<string> Notices = new List<string>();
        public List<MemoryLink> Related = new List<MemoryLink>();
        /// <summary>Ids from <see cref="MemoryActions"/>, in the order the buttons are shown.</summary>
        public List<string> Actions = new List<string>();
        /// <summary>Buttons that are shown greyed out, each with the short sentence that says why.</summary>
        public Dictionary<string, string> Disabled = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    /// <summary>The lines under the list. An empty text means: leave the line out.</summary>
    internal sealed class MemoryFooter
    {
        public string ModeName = "", ModeHint = "", Shared = "", Tokens = "", Folder = "", Pinned = "", Reminder = "", Quarantine = "", ReadOnly = "";
    }

    internal sealed class MemoryModeChoice
    {
        public string Id, Name, Hint;
    }

    internal sealed class MemoryTypeChoice
    {
        public string Id, Name, Hint;
    }

    /// <summary>What the edit form holds: plain text in every field, lists as text with commas, the triggers one on each line.</summary>
    internal sealed class MemoryEdit
    {
        public string Title = "", When = "", Body = "", Type = NoteTypes.Plain, Tags = "", Triggers = "", AppliesTo = "";

        public static MemoryEdit From(Note note)
        {
            var edit = new MemoryEdit();
            if (note == null) return edit;
            edit.Title = note.Title ?? "";
            edit.When = note.Summary ?? "";
            edit.Body = note.Body ?? "";
            edit.Type = string.IsNullOrEmpty(note.Type) ? NoteTypes.Plain : note.Type;
            edit.Tags = MemoryListModel.JoinList(note.Tags);
            edit.Triggers = MemoryListModel.JoinLines(note.Triggers);
            edit.AppliesTo = MemoryListModel.JoinList(note.Scope);
            return edit;
        }
    }

    /// <summary>An edit made ready to save, or the reason it cannot be saved.</summary>
    internal sealed class MemoryEditResult
    {
        public bool Ok;
        /// <summary>Why it was refused. Empty when fine. Never repeats the note's text.</summary>
        public string Problem = "";
        /// <summary>What was taken out before saving ("Saved with 1 part removed (password)."). Empty when nothing was.</summary>
        public string Notice = "";
        /// <summary>The note to hand to the store. Null when refused.</summary>
        public Note Note;
        /// <summary>Refused because the note in the memory is no longer the one on screen. The tab opens it again.</summary>
        public bool Changed;

        public static MemoryEditResult Bad(string problem)
        {
            return new MemoryEditResult { Ok = false, Problem = string.IsNullOrEmpty(problem) ? MemoryTexts.Problem : problem };
        }
    }

    /// <summary>The buttons of the Memory tab: one id each, with the words on the button and its tooltip.</summary>
    internal static class MemoryActions
    {
        internal const string New = "new";
        internal const string RestoreBackup = "restore-backup";
        internal const string StartNew = "start-new";
        internal const string OpenSettings = "open-settings";
        internal const string Edit = "edit";
        internal const string Pin = "pin";
        internal const string Unpin = "unpin";
        internal const string LooksRight = "looks-right";
        internal const string Archive = "archive";
        internal const string Restore = "restore";
        internal const string Delete = "delete";
        internal const string Copy = "copy";
        internal const string RestoreFromTrash = "restore-from-trash";
        internal const string DeleteForever = "delete-forever";
        internal const string RestoreVersion = "restore-version";
        internal const string Back = "back";
        internal const string BackUp = "back-up";
        internal const string Export = "export";
        internal const string Save = "save";
        internal const string Cancel = "cancel";
        internal const string ShowFolder = "show-folder";

        internal static readonly string[] All =
        {
            New, RestoreBackup, StartNew, OpenSettings, Edit, Pin, Unpin, LooksRight, Archive, Restore, Delete, Copy,
            RestoreFromTrash, DeleteForever, RestoreVersion, Back, BackUp, Export, Save, Cancel, ShowFolder,
        };

        /// <summary>The words on the button. Empty for an id this version does not know.</summary>
        internal static string Label(string action)
        {
            switch (action)
            {
                case New: return "New note";
                case RestoreBackup: return "Restore a backup\u2026";
                case StartNew: return "Start a new memory";
                case OpenSettings: return "Open Settings";
                case Edit: return "Edit";
                case Pin: return "Pin";
                case Unpin: return "Unpin";
                case LooksRight: return "Approve";
                case Archive: return "Archive";
                case Restore: return "Restore";
                case Delete: return "Delete";
                case Copy: return "Copy";
                case RestoreFromTrash: return "Restore";
                case DeleteForever: return "Delete forever";
                case RestoreVersion: return "Restore this version";
                case Back: return "Back";
                case BackUp: return "Back up\u2026";
                case Export: return "Export a readable copy\u2026";
                case Save: return "Save";
                case Cancel: return "Cancel";
                case ShowFolder: return "Show the folder";
                default: return "";
            }
        }

        /// <summary>One or two short sentences for the tooltip. Empty where the button says it all.</summary>
        internal static string Tooltip(string action, MemoryLimits limits)
        {
            limits = limits ?? new MemoryLimits();
            switch (action)
            {
                case New: return "Write a note yourself.";
                case RestoreBackup: return "Bring notes back from a backup file.";
                case StartNew: return "Begin with no notes. The locked notes are kept in a folder of their own.";
                case OpenSettings: return "Go to the Settings tab.";
                case Edit: return "Change the words of this note.";
                case Pin: return MemoryTexts.PinnedMeans + " You can pin at most " + MemoryListModel.Number(limits.MaxPinned) + " notes.";
                case Unpin: return "Stop telling this to the AI in every session.";
                case LooksRight: return "Confirm this note. The AI then treats it like a note of your own, in every project.";
                case Archive: return "Put the note away. The AI no longer finds it, and you can bring it back.";
                case Restore: return "Bring the note back, so the AI finds it again.";
                case Delete: return "Moves the note to the trash. It stays there for " + MemoryListModel.Number(limits.TrashDays) + " days.";
                case Copy: return "Copy the note as plain text.";
                case RestoreFromTrash: return "Take the note out of the trash.";
                case DeleteForever: return "Remove the note for good. This cannot be undone.";
                case RestoreVersion: return "Make this earlier version the current one. The current one is kept as an earlier version.";
                case Back: return "Back to the current version.";
                case BackUp: return "Write every note into one file, locked with a passphrase you choose.";
                case Export: return "Write the notes as plain text files that you can read in any editor.";
                case ShowFolder: return "Open the folder in Explorer.";
                default: return "";
            }
        }
    }

    /// <summary>
    /// The fixed sentences of the Memory tab, in one place so that one test can read all of them. Plain English, short
    /// sentences, and none of the words of the machinery behind it.
    /// </summary>
    internal static class MemoryTexts
    {
        internal const string TabName = "Memory";
        internal const string SearchHint = "Search your notes";
        internal const string Loading = "Opening the memory...";
        internal const string Working = "Working...";
        internal const string Problem = "Something went wrong. Nothing was changed.";
        internal const string NoTitle = "(no title)";

        // The list.
        internal const string NoMatch = "Nothing found in titles, summaries and tags.";
        internal const string NothingHere = "No notes here yet.";
        /// <summary>The name of the tab. The number says how many notes wait for the user: only an approved one counts everywhere.</summary>
        internal static string TabTitle(int waiting)
        {
            return waiting <= 0 ? "Memory" : waiting > 99 ? "Memory (99+)" : "Memory (" + waiting + ")";
        }

        internal const string NothingToReview = "Nothing to review. Notes that an AI saves show up here.";
        internal const string ReviewTip = "Notes you have not approved yet. Check them, then press Approve or delete them.";
        internal const string NothingArchived = "No archived notes.";
        internal const string TrashEmpty = "The trash is empty.";
        internal const string PickANote = "Choose a note to read it.";
        internal const string AllNotes = "All notes";

        // The screens that stand in for the list.
        internal const string OffTitle = "The memory is switched off";
        internal const string OffLine = "Nothing is read or saved while it is off. Your notes are kept. Switch it on again in Settings.";
        internal const string NotAvailableTitle = "The memory is not available here";
        internal const string NeedsWindows = "The memory needs Windows. It protects your notes with your Windows account.";
        internal const string NotAvailableLine = "This version of Agen-Link cannot open the memory.";
        internal const string LockedTitle = "This memory is locked";
        internal const string LockedWhy = "These notes were made by another Windows account or on another PC, so they cannot be opened here.";
        internal const string LockedWhatNow = "Restore a backup to get your notes back, or start a new memory. The locked notes are kept in a folder of their own.";
        internal const string NewerTitle = "Made by a newer Agen-Link";
        internal const string NewerLine = "This memory was made by a newer Agen-Link. Update Agen-Link in this project to use it. Nothing here was changed.";
        internal const string EmptyTitle = "No notes yet";
        internal const string EmptyOne = "Claude, ChatGPT or Gemini can keep short notes here about how you like to work.";
        internal const string EmptyTwo = "They read them again in later sessions, in every project on this PC.";
        internal const string EmptyThree = "The notes stay on this PC, encrypted, and you can read, change or delete each one here.";

        // The note pane.
        // Why a note waits for the user, by its source (see Unconfirmed). "User" is what an AI says, so the text says that.
        private const string PressApprove = " Press Approve if it is right, or delete it.";
        internal const string UnconfirmedNote = "Unconfirmed. You have not approved this note yet." + PressApprove;
        internal const string UnconfirmedFromUser = "Unconfirmed. An AI says this comes from you." + PressApprove;
        internal const string UnconfirmedFromAgent = "Unconfirmed. An AI saved this on its own." + PressApprove;
        internal const string UnconfirmedFromBackup = "Unconfirmed. It came from a backup." + PressApprove;

        internal static string Unconfirmed(string source)
        {
            switch (source)
            {
                case NoteSource.User: return UnconfirmedFromUser;
                case NoteSource.Agent: return UnconfirmedFromAgent;
                case NoteSource.Import: return UnconfirmedFromBackup;
                default: return UnconfirmedNote;
            }
        }

        internal const string ArchivedNote = "Archived. The AI does not find this note. Restore it to use it again.";
        internal const string UnconfirmedArchivedNote = "Unconfirmed. You have not approved this note yet. Restore it first, then press Approve if it is right.";
        /// <summary>What pinning does, in the words that are true: the rules go out once, with the AI's first look, not with every message.</summary>
        internal const string PinnedMeans = "Told to the AI once per session, the first time it looks at the project or at your memory.";
        internal const string PinnedNote = "Pinned. " + PinnedMeans;
        internal const string ApproveFirst = "Approve it first.";
        internal const string NewerNote = "This note was written by a newer Agen-Link. You can read it here, but not change it.";
        internal const string NotUsedYet = "Not used yet.";
        internal const string Everything = "everything";
        internal const string LabelTags = "Tags";
        internal const string LabelTriggers = "Triggers";
        internal const string LabelAppliesTo = "Applies to";
        internal const string LabelSavedIn = "Saved in";
        internal const string LabelRelated = "Related";
        internal const string LabelVersions = "Earlier versions";
        internal const string WhenPrefix = "When: ";
        internal const string IdPrefix = "Note id: ";

        // The edit form.
        internal const string NewNoteTitle = "New note";
        internal const string EditNoteTitle = "Edit note";
        internal const string FieldTitle = "Title";
        internal const string FieldWhen = "When it applies";
        internal const string FieldBody = "Note";
        internal const string FieldType = "Type";
        internal const string HintWhen = "One line: when this applies, or what the problem looks like.";
        internal const string HintTags = "Short words, separated by commas.";
        internal const string HintTriggers = "Error codes or names that should bring this note back, one on each line.";
        internal const string HintAppliesTo = "Words like urp, mobile or unity6. Leave it empty when the note applies everywhere.";

        // What the tab says after a button.
        internal const string Saved = "Saved.";
        internal const string Conflict = "This note was changed while you were writing. It was opened again, and your text is still here. Save again to keep it.";
        internal const string DeletedMeanwhile = "This note was deleted while you were writing. Your text is still here. Save again to keep it as a new note.";
        internal const string NewNoteNotPinned = "The new note is not pinned.";
        internal const string FormClosed = "The form was closed, because the memory is not open any more. Your text was not saved.";
        internal const string NoteGone = "This note is no longer there.";
        internal const string VersionNotOpened = "This earlier version could not be opened. Try again in a moment.";
        internal const string ReadTrouble = "The memory could not be read just now. Agen-Link tries again in a moment.";
        internal const string ChangedWhileReading = "This note changed while you were reading it. Please read it again.";
        internal const string ConfirmedDone = "Approved. It now counts like a note of your own.";
        internal const string ArchivedDone = "Archived. The AI no longer finds it.";
        internal const string RestoredDone = "Restored. The AI finds it again.";
        internal const string CorrectFirst = "Edit the note first, then restore it.";
        internal const string RestoredUnconfirmedDone = "Restored. It is still unconfirmed. Press Approve if it is right.";
        internal const string DeletedDone = "Moved to the trash.";
        internal const string TrashRestoredDone = "Taken out of the trash.";
        internal const string DeletedForeverDone = "Deleted for good.";
        internal const string UnpinnedDone = "Unpinned.";
        internal const string CopiedDone = "Copied.";
        internal const string VersionRestoredDone = "The earlier version is back. The one it replaced is kept under Earlier versions.";
        internal const string StartedNew = "A new memory was started. The locked notes are kept in a folder of their own.";

        internal const string BackupNotRestored = "The backup could not be restored.";

        // The footer.
        internal const string ThisProject = "This project:";
        internal const string ModeAtOnce = "This works at once, also for an AI that is running.";
        internal const string ModeNextSession = "Start a new AI session to use it.";
        internal const string RestoreInterrupted = "The restore was interrupted. The notes restored so far are kept. Choose Restore again with the same file to finish.";
        internal const string PleaseWait = "Please wait. Agen-Link is still working on the last step.";
        internal const string LostWithWindows = "This folder is lost when Windows is reinstalled. Copy the file to another drive or a USB stick.";
        internal const string DraftBack = "Unity reloaded the scripts. Your text is still here and not saved yet.";
        internal const string SharedLine = "Shared git project: yes. Nothing from the memory is written into this project.";
        internal const string SentThisWeek = "Sent to AIs this week: ";
        internal const string StoredIn = "Stored in ";
        internal const string RestoreShort = "Restore\u2026";
        internal const string BackupReminder = "This memory is tied to your Windows account. Back it up to keep it across a Windows reinstall.";
        internal const string ReadOnlyLine = "This memory was last used by a newer Agen-Link. You can read it here, but not change it. Update Agen-Link to change it.";

        // Questions and small windows.
        internal const string DeleteTitle = "Delete this note?";
        internal const string DeleteForeverTitle = "Delete this note forever?";
        internal const string StartNewTitle = "Start a new memory?";
        internal const string StartNewQuestion = "You start with no notes. The locked notes are kept in a folder of their own, and Agen-Link no longer uses them.";
        internal const string RestoreIntoNewQuestion = "A backup can only be restored into a new memory. The locked notes are kept in a folder of their own.";
        internal const string BackupTitle = "Back up the memory";
        internal const string BackupFileKind = "Agen-Link memory backup";
        internal const string RestoreTitle = "Restore a backup";
        internal const string RestoreIntro = "Type the passphrase this backup was made with.";
        internal const string ExportTitle = "Export a readable copy";
        internal const string ExportPick = "Choose an empty folder for the readable copy";
        internal const string ExportWarning = "The copy is plain text that anyone can read, so keep it out of shared folders.";
        internal const string ExportGo = "Write the copy";
        internal const string OwnBackup = "This is my own backup. Keep my approved and pinned notes as they are.";
        internal const string NotOwnBackup = "Notes come in as unconfirmed. You can approve them one by one.";
        internal const string Passphrase = "Passphrase";
        internal const string PassphraseAgain = "Type it again";
        internal const string PassphraseDifferent = "The two passphrases are not the same.";
        internal const string PassphraseMissing = "Type the passphrase of this backup.";
        internal const string Ok = "OK";

        // Settings.
        internal const string SettingsHeading = "Personal memory";
        internal const string SettingsToggle = "Use the personal memory";
        internal const string SettingsHint = "Private notes about how you like to work, kept on this PC for all your projects. Open the Memory tab to see them.";
    }

    /// <summary>
    /// What the Memory tab shows, worked out from a <see cref="MemorySnapshot"/>: rows, chips, counts, the screen for
    /// every state, the words of the note pane and the footer, and what an edit becomes before it is saved.
    /// No Unity API, no file, no clock of its own. Every method may be called from any thread.
    /// </summary>
    internal static class MemoryListModel
    {
        internal const string Dot = " \u00B7 ";
        /// <summary>The file name ending of a backup. The file's content says what it is; the ending only helps the user find it.</summary>
        internal const string BackupExtension = "almbackup";
        internal const int ReminderNotes = 10;
        internal const int ReminderDays = 30;
        internal const int MaxRelated = 3;

        private const string PlaceholderId = "aaaaaaaaaa";

        private static readonly string[] Months = { "Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec" };
        private static readonly MemoryFilter[] Filters =
        {
            MemoryFilter.All, MemoryFilter.Review, MemoryFilter.Style, MemoryFilter.Workflow, MemoryFilter.Mistakes,
            MemoryFilter.Techniques, MemoryFilter.Notes, MemoryFilter.Archived, MemoryFilter.Trash,
        };

        /// <summary>From the stored time (UTC) to the user's own time. Dates are shown as the user's days. Tests replace it.</summary>
        internal static Func<DateTime, DateTime> ToLocal = t => t.Kind == DateTimeKind.Local ? t : t.ToLocalTime();

        // ---- counts and chips ---------------------------------------------------------------------------------------

        public static MemoryCounts Counts(MemorySnapshot snapshot)
        {
            var counts = new MemoryCounts();
            if (snapshot == null) return counts;
            foreach (IndexEntry entry in EntriesOf(snapshot))
            {
                if (entry == null) continue;
                if (entry.Status == NoteStatus.Archived)
                {
                    counts.Archived++;
                    continue;
                }
                counts.All++;
                if (entry.Status == NoteStatus.Candidate) counts.Review++;
                if (entry.Pinned) counts.Pinned++;
                switch (entry.Type)
                {
                    case NoteTypes.Style: counts.Style++; break;
                    case NoteTypes.Workflow: counts.Workflow++; break;
                    case NoteTypes.Mistake: counts.Mistakes++; break;
                    case NoteTypes.Technique: counts.Techniques++; break;
                    case NoteTypes.Plain: counts.Notes++; break;
                }
            }
            foreach (MemoryTrashEntry item in TrashOf(snapshot))
                if (item != null) counts.Trash++;
            return counts;
        }

        /// <summary>The nine chips in their fixed order. A chip with nothing behind it shows its name without a number.</summary>
        public static List<MemoryChip> Chips(MemoryCounts counts, MemoryLimits limits = null)
        {
            var chips = new List<MemoryChip>();
            foreach (MemoryFilter filter in Filters)
            {
                int count = counts == null ? 0 : counts.Of(filter);
                string name = FilterName(filter);
                chips.Add(new MemoryChip
                {
                    Filter = filter, Name = name, Count = count,
                    Label = count > 0 ? name + " " + Number(count) : name,
                    Tooltip = FilterTip(filter, limits ?? new MemoryLimits()),
                });
            }
            return chips;
        }

        public static string FilterName(MemoryFilter filter)
        {
            switch (filter)
            {
                case MemoryFilter.All: return "All";
                case MemoryFilter.Review: return "To review";
                case MemoryFilter.Style: return "Style";
                case MemoryFilter.Workflow: return "Workflow";
                case MemoryFilter.Mistakes: return "Mistakes";
                case MemoryFilter.Techniques: return "Techniques";
                case MemoryFilter.Notes: return "Notes";
                case MemoryFilter.Archived: return "Archived";
                case MemoryFilter.Trash: return "Trash";
                default: return "";
            }
        }

        private static string FilterTip(MemoryFilter filter, MemoryLimits limits)
        {
            switch (filter)
            {
                case MemoryFilter.All: return "Every note the AI can find.";
                case MemoryFilter.Review: return MemoryTexts.ReviewTip;
                case MemoryFilter.Archived: return "Notes that were put away. The AI does not find them.";
                case MemoryFilter.Trash: return "Deleted notes. They are removed for good after " + Number(limits.TrashDays) + " days.";
                default: return TypeHint(TypeOf(filter));
            }
        }

        /// <summary>The note type a chip stands for, or null for the chips that are not about a type.</summary>
        public static string TypeOf(MemoryFilter filter)
        {
            switch (filter)
            {
                case MemoryFilter.Style: return NoteTypes.Style;
                case MemoryFilter.Workflow: return NoteTypes.Workflow;
                case MemoryFilter.Mistakes: return NoteTypes.Mistake;
                case MemoryFilter.Techniques: return NoteTypes.Technique;
                case MemoryFilter.Notes: return NoteTypes.Plain;
                default: return null;
            }
        }

        /// <summary>The five kinds of note for the edit form, each with a line that says what belongs there.</summary>
        public static List<MemoryTypeChoice> Types()
        {
            var types = new List<MemoryTypeChoice>();
            foreach (string type in NoteTypes.All)
                types.Add(new MemoryTypeChoice { Id = type, Name = TypeName(type), Hint = TypeHint(type) });
            return types;
        }

        public static string TypeName(string type)
        {
            switch (type)
            {
                case NoteTypes.Style: return "Style";
                case NoteTypes.Workflow: return "Workflow";
                case NoteTypes.Mistake: return "Mistake";
                case NoteTypes.Technique: return "Technique";
                default: return "Note";
            }
        }

        private static string TypeHint(string type)
        {
            switch (type)
            {
                case NoteTypes.Style: return "How you like your code and your project to look.";
                case NoteTypes.Workflow: return "How you like the AI to work with you.";
                case NoteTypes.Mistake: return "Something that went wrong before, so it does not happen again.";
                case NoteTypes.Technique: return "A way of doing something that worked.";
                default: return "Anything else worth remembering.";
            }
        }

        // ---- rows ---------------------------------------------------------------------------------------------------

        /// <summary>
        /// The list under a chip. Without search words: newest change first. With search words: first what the AI's own
        /// search finds, in its order, then every other note that holds each typed word as typed, newest first. The AI's
        /// search passes over everyday words and half-typed words, and never returns the archive or the trash.
        /// </summary>
        public static List<MemoryRow> Rows(MemorySnapshot snapshot, MemoryFilter filter, string query, SearchContext context, DateTime now)
        {
            var rows = new List<MemoryRow>();
            if (snapshot == null) return rows;
            string words = (query ?? "").Trim();

            if (filter == MemoryFilter.Trash)
            {
                var trash = new List<MemoryTrashEntry>();
                foreach (MemoryTrashEntry item in TrashOf(snapshot))
                    if (item != null && (words.Length == 0 || Holds(words, item.Title, null, null, null, item.Type))) trash.Add(item);
                trash.Sort((a, b) =>
                {
                    int byTime = b.DeletedAt.CompareTo(a.DeletedAt);
                    return byTime != 0 ? byTime : string.CompareOrdinal(a.Id, b.Id);
                });
                foreach (MemoryTrashEntry item in trash) rows.Add(TrashRow(item, now));
                return rows;
            }

            List<IndexEntry> entries = EntriesOf(snapshot);
            var found = new HashSet<string>(StringComparer.Ordinal);
            if (words.Length > 0 && filter != MemoryFilter.Archived)
            {
                List<IndexEntry> pool = entries;
                if (filter == MemoryFilter.Review)
                {
                    pool = new List<IndexEntry>();
                    foreach (IndexEntry entry in entries)
                        if (entry != null && entry.Status == NoteStatus.Candidate) pool.Add(entry);
                }
                foreach (SearchHit hit in SearchEngine.Search(pool, words, TypeOf(filter), SearchEngine.MaxLimit, context))
                    if (found.Add(hit.Entry.Id)) rows.Add(Row(hit.Entry, snapshot));
            }

            var listed = new List<IndexEntry>();
            foreach (IndexEntry entry in entries)
            {
                if (entry == null || !Matches(entry, filter) || (entry.Id != null && found.Contains(entry.Id))) continue;
                if (words.Length > 0 && !Holds(words, entry.Title, entry.Summary, entry.Tags, entry.Triggers, entry.Type)) continue;
                listed.Add(entry);
            }
            listed.Sort((a, b) =>
            {
                int byTime = b.Updated.CompareTo(a.Updated);
                return byTime != 0 ? byTime : string.CompareOrdinal(a.Id, b.Id);
            });
            foreach (IndexEntry entry in listed) rows.Add(Row(entry, snapshot));
            return rows;
        }

        /// <summary>True when the note belongs under the chip. The trash has its own list and never matches here.</summary>
        public static bool Matches(IndexEntry entry, MemoryFilter filter)
        {
            if (entry == null || filter == MemoryFilter.Trash) return false;
            bool archived = entry.Status == NoteStatus.Archived;
            if (filter == MemoryFilter.Archived) return archived;
            if (archived) return false;
            if (filter == MemoryFilter.All) return true;
            if (filter == MemoryFilter.Review) return entry.Status == NoteStatus.Candidate;
            return string.Equals(entry.Type, TypeOf(filter), StringComparison.Ordinal);
        }

        /// <summary>What an empty list says: that nothing matched, or that there is nothing of this kind.</summary>
        public static string EmptyListText(MemoryFilter filter, string query)
        {
            if ((query ?? "").Trim().Length > 0) return MemoryTexts.NoMatch;
            switch (filter)
            {
                case MemoryFilter.Review: return MemoryTexts.NothingToReview;
                case MemoryFilter.Archived: return MemoryTexts.NothingArchived;
                case MemoryFilter.Trash: return MemoryTexts.TrashEmpty;
                default: return MemoryTexts.NothingHere;
            }
        }

        /// <summary>
        /// The row the Up and Down keys go to: one step from the chosen row, stopping at the ends. With nothing chosen,
        /// or a chosen row that is no longer listed, Down takes the first row and Up the last. Null for an empty list.
        /// </summary>
        public static string Move(IReadOnlyList<MemoryRow> rows, string selectedId, int delta)
        {
            if (rows == null || rows.Count == 0) return null;
            int at = -1;
            for (int i = 0; i < rows.Count && at < 0; i++)
                if (rows[i] != null && rows[i].Id == selectedId) at = i;
            if (at < 0) return rows[delta < 0 ? rows.Count - 1 : 0].Id;
            return rows[Math.Max(0, Math.Min(rows.Count - 1, at + delta))].Id;
        }

        private static MemoryRow Row(IndexEntry entry, MemorySnapshot snapshot)
        {
            bool archived = entry.Status == NoteStatus.Archived;
            bool unconfirmed = entry.Status == NoteStatus.Candidate;
            var parts = new List<string> { TypeWord(entry.Type) };
            if (entry.Pinned && !archived) parts.Add("pinned");
            if (unconfirmed) parts.Add("unconfirmed");
            if (archived) parts.Add("archived");
            if (entry.Newer) parts.Add("from a newer Agen-Link");
            MemoryUse use = UseOf(snapshot, entry.Id);
            if (use != null && use.Uses > 0) parts.Add("used " + Number(use.Uses) + "x");
            return new MemoryRow
            {
                Id = entry.Id, Title = TitleOf(entry.Title), Detail = string.Join(Dot, parts),
                Pinned = entry.Pinned && !archived, Unconfirmed = unconfirmed, Archived = archived,
            };
        }

        private static MemoryRow TrashRow(MemoryTrashEntry item, DateTime now)
        {
            return new MemoryRow { Id = item.Id, Title = TitleOf(item.Title), Detail = DeletedText(item, now), InTrash = true };
        }

        private static string DeletedText(MemoryTrashEntry item, DateTime now)
        {
            string when = DateText(item.DeletedAt, now);
            if (item.Damaged) return TypeWord(item.Type) + Dot + "file damaged";
            return when.Length == 0 ? TypeWord(item.Type) : TypeWord(item.Type) + Dot + "deleted " + when;
        }

        /// <summary>True when every typed word is a part of the title, the summary, a tag, a trigger or the name of the type, whatever the case.</summary>
        private static bool Holds(string words, string title, string summary, List<string> tags, List<string> triggers, string type)
        {
            string text = (title ?? "") + "\n" + (summary ?? "") + "\n" + JoinList(tags) + "\n" + JoinList(triggers) + "\n" + TypeName(type) + "\n" + TypeWord(type);
            foreach (string word in words.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                if (text.IndexOf(word, StringComparison.OrdinalIgnoreCase) < 0) return false;
            return true;
        }

        // ---- which screen -------------------------------------------------------------------------------------------

        public static MemoryScreen ScreenOf(MemorySnapshot snapshot)
        {
            if (snapshot == null) return MemoryScreen.Loading;
            if (!snapshot.SwitchedOn) return MemoryScreen.Off;
            switch (snapshot.State ?? "")
            {
                case "": return MemoryScreen.Loading;
                case "Locked": return MemoryScreen.Locked;
                case "Newer": return MemoryScreen.Newer;
                case "Ready":
                case "Empty":
                    foreach (IndexEntry entry in EntriesOf(snapshot))
                        if (entry != null) return MemoryScreen.Notes;
                    foreach (MemoryTrashEntry item in TrashOf(snapshot))
                        if (item != null) return MemoryScreen.Notes;
                    return MemoryScreen.Empty;
                default: return MemoryScreen.NotAvailable;
            }
        }

        /// <summary>The title, sentences and buttons of a screen that stands in for the list. Empty for the list itself.</summary>
        public static MemoryScreenText ScreenText(MemorySnapshot snapshot)
        {
            var text = new MemoryScreenText();
            string detail = snapshot == null ? "" : Plain(snapshot.StateDetail);
            switch (ScreenOf(snapshot))
            {
                case MemoryScreen.Loading:
                    text.Lines.Add(MemoryTexts.Loading);
                    break;
                case MemoryScreen.Off:
                    text.Title = MemoryTexts.OffTitle;
                    text.Lines.Add(MemoryTexts.OffLine);
                    text.Buttons.Add(MemoryActions.OpenSettings);
                    break;
                case MemoryScreen.NotAvailable:
                    text.Title = MemoryTexts.NotAvailableTitle;
                    if (detail.Length > 0) text.Lines.Add(detail);
                    else text.Lines.Add(snapshot.State == "Unavailable" ? MemoryTexts.NeedsWindows : MemoryTexts.NotAvailableLine);
                    break;
                case MemoryScreen.Locked:
                    text.Title = MemoryTexts.LockedTitle;
                    if (snapshot.KeyUnreadNow)
                    {
                        text.Lines.Add(MemoryStore.KeyNotReadNow);
                        break;
                    }
                    text.Lines.Add(detail.Length > 0 ? detail : MemoryTexts.LockedWhy);
                    text.Lines.Add(MemoryTexts.LockedWhatNow);
                    text.Buttons.Add(MemoryActions.RestoreBackup);
                    text.Buttons.Add(MemoryActions.StartNew);
                    break;
                case MemoryScreen.Newer:
                    text.Title = MemoryTexts.NewerTitle;
                    text.Lines.Add(MemoryTexts.NewerLine);
                    break;
                case MemoryScreen.Empty:
                    text.Title = MemoryTexts.EmptyTitle;
                    text.Lines.Add(MemoryTexts.EmptyOne);
                    text.Lines.Add(MemoryTexts.EmptyTwo);
                    text.Lines.Add(MemoryTexts.EmptyThree);
                    text.Buttons.Add(MemoryActions.New);
                    text.Buttons.Add(MemoryActions.RestoreBackup);
                    break;
            }
            return text;
        }

        /// <summary>True when notes may be added and changed: the memory is on and open, and this version may write it.</summary>
        public static bool Writable(MemorySnapshot snapshot)
        {
            if (snapshot == null || !snapshot.SwitchedOn) return false;
            return snapshot.State == "Empty" || (snapshot.State == "Ready" && snapshot.CanWrite);
        }

        // ---- the note pane ------------------------------------------------------------------------------------------

        public static MemoryDetail Detail(Note note, MemorySnapshot snapshot, DateTime now)
        {
            var detail = new MemoryDetail();
            if (note == null) return detail;
            bool archived = note.Status == NoteStatus.Archived;

            detail.Id = note.Id;
            detail.Title = TitleOf(note.Title);
            var meta = new List<string> { TypeWord(note.Type), SavedBy(note) };
            string created = DateText(note.Created, now), updated = DateText(note.Updated, now);
            if (created.Length > 0) meta.Add(created);
            if (updated.Length > 0 && updated != created) meta.Add("changed " + updated);
            detail.Meta = string.Join(Dot, meta);
            AddWords(detail, note);
            detail.Counts = CountsText(note, UseOf(snapshot, note.Id), now);

            if (note.IsNewer)
            {
                detail.Notices.Add(MemoryTexts.NewerNote);
            }
            else
            {
                if (note.Status == NoteStatus.Candidate) detail.Notices.Add(MemoryTexts.Unconfirmed(note.Source));
                // Putting a note away must not look like approving it: it comes back as it was (see RestoredStatus).
                if (archived && !note.Confirmed.HasValue) detail.Notices.Add(MemoryTexts.UnconfirmedArchivedNote);
                if (archived) detail.Notices.Add(MemoryTexts.ArchivedNote);
                if (note.Pinned && !archived) detail.Notices.Add(MemoryTexts.PinnedNote);
            }
            if (note.Wrong > note.Helped)
                detail.Notices.Add("An AI reported this note as wrong " + (note.Wrong == 1 ? "1 time." : Number(note.Wrong) + " times."));

            var self = new IndexEntry
            {
                Id = note.Id, Tags = note.Tags ?? new List<string>(), Triggers = note.Triggers ?? new List<string>(), Links = note.Links ?? new List<string>(),
            };
            foreach (IndexEntry other in SearchEngine.Related(EntriesOf(snapshot), self, MaxRelated))
                detail.Related.Add(new MemoryLink { Id = other.Id, Title = TitleOf(other.Title) });

            if (Writable(snapshot) && !note.IsNewer)
            {
                if (archived)
                {
                    detail.Actions.Add(MemoryActions.Restore);
                    detail.Actions.Add(MemoryActions.Edit);   // a note that breaks the rules is corrected before it comes back
                }
                else
                {
                    detail.Actions.Add(MemoryActions.Edit);
                    if (note.Status == NoteStatus.Candidate) detail.Actions.Add(MemoryActions.LooksRight);
                    if (note.Pinned)
                    {
                        detail.Actions.Add(MemoryActions.Unpin);
                    }
                    else
                    {
                        // Only a note the user approved may become a standing rule. Until then Pin is shown greyed out.
                        detail.Actions.Add(MemoryActions.Pin);
                        if (note.Status != NoteStatus.Active) detail.Disabled[MemoryActions.Pin] = MemoryTexts.ApproveFirst;
                    }
                    detail.Actions.Add(MemoryActions.Archive);
                }
                detail.Actions.Add(MemoryActions.Delete);
            }
            detail.Actions.Add(MemoryActions.Copy);
            return detail;
        }

        /// <summary>The pane for a deleted note. The trash keeps title and type; the rest shows again after Restore.</summary>
        public static MemoryDetail TrashDetail(MemoryTrashEntry item, MemorySnapshot snapshot, DateTime now)
        {
            var detail = new MemoryDetail();
            if (item == null) return detail;
            MemoryLimits limits = LimitsOf(snapshot);
            detail.Id = item.Id;
            detail.Title = TitleOf(item.Title);
            detail.Meta = DeletedText(item, now);

            if (item.Damaged)
            {
                string from = DateText(item.DeletedAt, now);
                detail.Notices.Add("This note's file was damaged and was set aside. Restore brings back the earlier version" + (from.Length > 0 ? " from " + from : "") + ".");
                if (Writable(snapshot)) detail.Actions.Add(MemoryActions.RestoreFromTrash);
                return detail;
            }

            string left = "soon";
            if (item.DeletedAt.Year > 1900)
            {
                int days = (int)Math.Ceiling(limits.TrashDays - (now - item.DeletedAt).TotalDays);
                if (days == 1) left = "tomorrow";
                else if (days > 1) left = "in " + Number(days) + " days";
            }
            detail.Notices.Add("In the trash. It is removed for good " + left + ".");

            if (Writable(snapshot))
            {
                detail.Actions.Add(MemoryActions.RestoreFromTrash);
                detail.Actions.Add(MemoryActions.DeleteForever);
            }
            return detail;
        }

        /// <summary>The pane for an earlier version of a note: its words, and the way back.</summary>
        public static MemoryDetail EarlierDetail(Note old, MemorySnapshot snapshot, DateTime now)
        {
            var detail = new MemoryDetail();
            if (old == null) return detail;
            detail.Id = old.Id;
            detail.Title = TitleOf(old.Title);
            detail.Meta = TypeWord(old.Type);
            AddWords(detail, old);
            string changed = DateText(old.Updated, now);
            detail.Notices.Add(changed.Length == 0 ? "An earlier version." : "An earlier version, last changed " + changed + ".");
            if (Writable(snapshot) && !old.IsNewer) detail.Actions.Add(MemoryActions.RestoreVersion);
            detail.Actions.Add(MemoryActions.Back);
            detail.Actions.Add(MemoryActions.Copy);
            return detail;
        }

        /// <summary>One line of the list of earlier versions.</summary>
        public static string VersionText(long rev, DateTime updated, DateTime now)
        {
            string when = DateText(updated, now);
            string name = "Version " + rev.ToString(CultureInfo.InvariantCulture);
            return when.Length == 0 ? name : name + Dot + when;
        }

        /// <summary>Who saved the note, in the words people use for the AIs.</summary>
        public static string SavedBy(Note note)
        {
            if (note == null) return "";
            switch (note.Source)
            {
                case NoteSource.Manual: return "written by you";
                case NoteSource.Import: return "brought in from a backup";
                default: return "saved by " + AiName(note.OriginAi);
            }
        }

        /// <summary>Claude, ChatGPT or Gemini, from whatever name or id was stored with the note. "an AI" when it is not one of them.</summary>
        public static string AiName(string stored)
        {
            string name = (stored ?? "").ToLowerInvariant();
            if (name.IndexOf("claude", StringComparison.Ordinal) >= 0) return "Claude";
            if (name.IndexOf("codex", StringComparison.Ordinal) >= 0 || name.IndexOf("gpt", StringComparison.Ordinal) >= 0 || name.IndexOf("openai", StringComparison.Ordinal) >= 0) return "ChatGPT";
            if (name.IndexOf("gemini", StringComparison.Ordinal) >= 0 || name.IndexOf("antigravity", StringComparison.Ordinal) >= 0 || name == "agy") return "Gemini";
            return "an AI";
        }

        /// <summary>The note as plain text for the clipboard.</summary>
        public static string CopyText(Note note)
        {
            if (note == null) return "";
            var text = new StringBuilder(note.Title ?? "");
            if (!string.IsNullOrEmpty(note.Summary)) text.Append('\n').Append(MemoryTexts.WhenPrefix).Append(note.Summary);
            if (!string.IsNullOrEmpty(note.Body)) text.Append("\n\n").Append(note.Body);
            var lists = new List<string>();
            if (Any(note.Tags)) lists.Add(MemoryTexts.LabelTags + ": " + JoinList(note.Tags));
            if (Any(note.Triggers)) lists.Add(MemoryTexts.LabelTriggers + ": " + JoinList(note.Triggers));
            if (Any(note.Scope)) lists.Add(MemoryTexts.LabelAppliesTo + ": " + JoinList(note.Scope));
            if (lists.Count > 0) text.Append("\n\n").Append(string.Join("\n", lists));
            return text.ToString();
        }

        /// <summary>Why this note cannot be pinned now, or null when it can. Unpinning is always allowed.</summary>
        public static string PinProblem(MemorySnapshot snapshot, string id)
        {
            MemoryLimits limits = LimitsOf(snapshot);
            int pinned = 0;
            foreach (IndexEntry entry in EntriesOf(snapshot))
            {
                if (entry == null) continue;
                if (entry.Id == id && entry.Status == NoteStatus.Candidate) return MemoryTexts.ApproveFirst;
                if (!entry.Pinned || entry.Status == NoteStatus.Archived) continue;
                if (entry.Id == id) return null;
                pinned++;
            }
            return pinned >= limits.MaxPinned ? "You can pin at most " + Number(limits.MaxPinned) + " notes. Unpin one first." : null;
        }

        /// <summary>
        /// True when a pinned note that comes back from the archive or the trash would be one pinned note too many: the
        /// AI would never be told the last one. Such a note comes back without its pin.
        /// </summary>
        public static bool NoRoomForPin(IEnumerable<IndexEntry> entries, string id, MemoryLimits limits)
        {
            int pinned = 0;
            if (entries != null)
                foreach (IndexEntry entry in entries)
                    if (entry != null && entry.Pinned && entry.Status != NoteStatus.Archived && entry.Id != id) pinned++;
            return pinned >= (limits ?? new MemoryLimits()).MaxPinned;
        }

        /// <summary>What the tab adds when a note came back without its pin.</summary>
        public static string CameBackUnpinned(MemoryLimits limits)
        {
            return "It came back unpinned, because " + Number((limits ?? new MemoryLimits()).MaxPinned) + " notes are pinned already.";
        }

        /// <summary>What the tab adds when a note came out of the trash with its pin and the pin could not be taken away.</summary>
        public static string TooManyPinned(MemoryLimits limits)
        {
            return "More than " + Number((limits ?? new MemoryLimits()).MaxPinned) + " notes are pinned now. Unpin one.";
        }

        // ---- approving ----------------------------------------------------------------------------------------------

        /// <summary>
        /// "Approve": the note on screen, made the user's own. The approval belongs to the words the user read, so
        /// it is refused when the note in the memory has another revision by now; the tab then opens the note again.
        /// What is handed to the store is a copy of the shown note, never the newer one.
        /// </summary>
        public static MemoryEditResult Approve(Note shown, Note inStore, DateTime now)
        {
            MemoryEditResult refused = StillShown(shown, inStore);
            if (refused != null) return refused;
            Note note = shown.Clone();
            if (note.Status == NoteStatus.Candidate) note.Status = NoteStatus.Active;
            note.Confirmed = now;
            return new MemoryEditResult { Ok = true, Note = note };
        }

        /// <summary>
        /// Pin or unpin. A pinned note becomes a standing rule for the AI, so pinning needs a note the user approved and
        /// the very revision that is on screen. Taking a pin away approves nothing: it is done on the newest version.
        /// </summary>
        public static MemoryEditResult Pin(Note shown, Note inStore, bool pin)
        {
            if (!pin)
            {
                if (shown == null) return MemoryEditResult.Bad(null);
                if (inStore == null) return MemoryEditResult.Bad(MemoryTexts.NoteGone);
                if (inStore.IsNewer) return MemoryEditResult.Bad(MemoryTexts.NewerNote);
                Note newest = inStore.Clone();
                newest.Pinned = false;
                return new MemoryEditResult { Ok = true, Note = newest };
            }
            MemoryEditResult refused = StillShown(shown, inStore);
            if (refused != null) return refused;
            if (shown.Status != NoteStatus.Active) return MemoryEditResult.Bad(MemoryTexts.ApproveFirst);
            Note note = shown.Clone();
            note.Pinned = true;
            return new MemoryEditResult { Ok = true, Note = note };
        }

        /// <summary>Null when the note in the memory is still the one on screen; otherwise the refusal.</summary>
        private static MemoryEditResult StillShown(Note shown, Note inStore)
        {
            if (shown == null) return MemoryEditResult.Bad(null);
            if (inStore == null) return MemoryEditResult.Bad(MemoryTexts.NoteGone);
            if (inStore.Rev != shown.Rev) return new MemoryEditResult { Ok = false, Changed = true, Problem = MemoryTexts.ChangedWhileReading };
            if (shown.IsNewer || inStore.IsNewer) return MemoryEditResult.Bad(MemoryTexts.NewerNote);
            return null;
        }

        /// <summary>
        /// The state an archived note comes back in: the one it had. A note the user never approved is unconfirmed
        /// again, so putting a note away and bringing it back never approves it.
        /// </summary>
        public static string RestoredStatus(Note note)
        {
            return note != null && note.Confirmed.HasValue ? NoteStatus.Active : NoteStatus.Candidate;
        }

        /// <summary>
        /// May this archived note come back? Not when it breaks the rules for a note: a restored backup keeps such a note
        /// in the archive, where no AI sees it, until the user has corrected it.
        /// </summary>
        public static MemoryEditResult BringBack(Note note)
        {
            if (note == null) return MemoryEditResult.Bad(MemoryTexts.NoteGone);
            RuleResult safe = NoteRules.CheckSafe(note);
            if (safe != null && safe.Ok) return new MemoryEditResult { Ok = true, Note = note };
            string problem = safe == null || string.IsNullOrEmpty(safe.Problem) ? MemoryTexts.Problem : safe.Problem;
            return MemoryEditResult.Bad(problem + " " + MemoryTexts.CorrectFirst);
        }

        /// <summary>What the tab says after Restore.</summary>
        public static string RestoredText(Note note)
        {
            return RestoredStatus(note) == NoteStatus.Active ? MemoryTexts.RestoredDone : MemoryTexts.RestoredUnconfirmedDone;
        }

        /// <summary>How many notes wait for the user, as one short line that is shown above the list whatever chip is chosen. Empty when none wait.</summary>
        public static string ReviewText(MemoryCounts counts)
        {
            int waiting = counts == null ? 0 : counts.Review;
            if (waiting <= 0) return "";
            return waiting == 1 ? "1 note to review" : Number(waiting) + " notes to review";
        }

        private static void AddWords(MemoryDetail detail, Note note)
        {
            detail.When = string.IsNullOrEmpty(note.Summary) ? "" : MemoryTexts.WhenPrefix + note.Summary;
            detail.Body = note.Body ?? "";
            if (Any(note.Tags)) detail.Fields.Add(new MemoryField { Label = MemoryTexts.LabelTags, Text = JoinList(note.Tags) });
            if (Any(note.Triggers)) detail.Fields.Add(new MemoryField { Label = MemoryTexts.LabelTriggers, Text = JoinList(note.Triggers) });
            detail.Fields.Add(new MemoryField { Label = MemoryTexts.LabelAppliesTo, Text = Any(note.Scope) ? JoinList(note.Scope) : MemoryTexts.Everything });

            string where = note.OriginLabel ?? "";
            if (!string.IsNullOrEmpty(note.OriginUnity)) where = (where.Length > 0 ? where + ", " : "") + "Unity " + note.OriginUnity;
            if (where.Length > 0) detail.Fields.Add(new MemoryField { Label = MemoryTexts.LabelSavedIn, Text = where });
        }

        private static string CountsText(Note note, MemoryUse use, DateTime now)
        {
            var parts = new List<string>();
            if (note.Helped > 0) parts.Add("helped " + Times(note.Helped));
            if (note.Wrong > 0) parts.Add("wrong " + Times(note.Wrong));
            int cameBack = Math.Max(note.Recurrences, use == null ? 0 : use.CameBack);
            if (cameBack > 0) parts.Add("came back " + Times(cameBack));
            if (use != null && use.Uses > 0)
            {
                string last = DateText(use.LastUsed, now);
                parts.Add("read by an AI " + Times(use.Uses) + (last.Length > 0 ? ", last time " + last : ""));
            }
            if (parts.Count == 0) return MemoryTexts.NotUsedYet;
            string text = string.Join(Dot, parts);
            return char.ToUpperInvariant(text[0]) + text.Substring(1);
        }

        // ---- the footer ---------------------------------------------------------------------------------------------

        public static MemoryFooter Footer(MemorySnapshot snapshot, string mode, DateTime? lastBackup, DateTime now)
        {
            var footer = new MemoryFooter();
            MemoryModeChoice choice = ModeOf(mode);
            footer.ModeName = choice.Name;
            footer.ModeHint = choice.Hint;
            if (snapshot == null) return footer;

            footer.Shared = snapshot.Shared ? MemoryTexts.SharedLine : "";
            footer.Tokens = MemoryTexts.SentThisWeek + TokensText(snapshot.CharsThisWeek);
            footer.Folder = MemoryTexts.StoredIn + FolderText(snapshot.Folder, snapshot.AppData);

            MemoryLimits limits = LimitsOf(snapshot);
            int pinned = 0, notes = 0;
            foreach (IndexEntry entry in EntriesOf(snapshot))
            {
                if (entry == null) continue;
                notes++;
                if (!entry.Pinned || entry.Status == NoteStatus.Archived || pinned >= limits.MaxPinned) continue;
                pinned++;
            }
            if (pinned > 0)
                footer.Pinned = Number(pinned) + (pinned == 1 ? " pinned note costs " : " pinned notes cost ") + TokensText(snapshot.PinnedChars) + " once per session.";

            bool open = snapshot.State == "Ready" || snapshot.State == "Empty";
            if (open && NeedsBackupReminder(notes, lastBackup, now)) footer.Reminder = MemoryTexts.BackupReminder;
            if (snapshot.Quarantined > 0)
            {
                string where = FolderText(snapshot.QuarantineFolder, snapshot.AppData);
                footer.Quarantine = snapshot.Quarantined == 1
                    ? "1 file failed its check and was set aside. It is kept in " + where + "."
                    : Number(snapshot.Quarantined) + " files failed their check and were set aside. They are kept in " + where + ".";
                int back = 0;
                string title = "";
                foreach (MemoryTrashEntry item in TrashOf(snapshot))
                {
                    if (item == null || !item.Damaged) continue;
                    back++;
                    title = item.Title;
                }
                if (back == 1) footer.Quarantine += " " + Named(title) + " can be brought back from an earlier version: open Trash.";
                else if (back > 1) footer.Quarantine += " " + Number(back) + " notes can be brought back from an earlier version: open Trash.";
                else footer.Quarantine += " If a note is missing, restore a backup to get it back.";
            }
            if (snapshot.State == "Ready" && !snapshot.CanWrite) footer.ReadOnly = MemoryTexts.ReadOnlyLine;
            return footer;
        }

        /// <summary>What the open project may do with the memory: three choices, each with one line that says what it means.</summary>
        public static List<MemoryModeChoice> Modes()
        {
            return new List<MemoryModeChoice>
            {
                new MemoryModeChoice { Id = "learn", Name = "Use and learn", Hint = "The AI reads your notes in this project and saves new ones." },
                new MemoryModeChoice { Id = "use", Name = "Use only", Hint = "The AI reads your notes in this project. It saves nothing new from here." },
                new MemoryModeChoice { Id = "off", Name = "Off", Hint = "The AI gets nothing from the memory in this project and saves nothing." },
            };
        }

        /// <summary>The choice for a stored mode word. Anything unknown counts as "learn", like the switch itself does.</summary>
        public static MemoryModeChoice ModeOf(string mode)
        {
            string word = (mode ?? "").Trim().ToLowerInvariant();
            List<MemoryModeChoice> modes = Modes();
            foreach (MemoryModeChoice choice in modes)
                if (choice.Id == word) return choice;
            return modes[0];
        }

        /// <summary>The reminder comes with ten notes or more and no backup in the last thirty days.</summary>
        public static bool NeedsBackupReminder(int notes, DateTime? lastBackup, DateTime now)
        {
            if (notes < ReminderNotes) return false;
            return !lastBackup.HasValue || (now - lastBackup.Value).TotalDays > ReminderDays;
        }

        /// <summary>A short text that changes whenever something the tab shows changes. The tab draws again only then.</summary>
        public static string Signature(MemorySnapshot snapshot)
        {
            if (snapshot == null) return "";
            ulong hash = 14695981039346656037UL;
            hash = Mix(hash, snapshot.SwitchedOn ? 1 : 0);
            hash = Mix(hash, snapshot.State);
            hash = Mix(hash, snapshot.StateDetail);
            hash = Mix(hash, (snapshot.CanWrite ? 1 : 0) + (snapshot.KeyUnreadNow ? 2 : 0));
            hash = Mix(hash, snapshot.Shared ? 1 : 0);
            hash = Mix(hash, snapshot.Folder);
            hash = Mix(hash, snapshot.CharsThisWeek);
            hash = Mix(hash, snapshot.PinnedChars);
            hash = Mix(hash, snapshot.Quarantined);
            foreach (IndexEntry entry in EntriesOf(snapshot))
            {
                if (entry == null) continue;
                hash = Mix(hash, entry.Id);
                hash = Mix(hash, entry.Rev);
                hash = Mix(hash, entry.Updated.Ticks);
                hash = Mix(hash, entry.Status);
                hash = Mix(hash, entry.Type);
                hash = Mix(hash, entry.Title);
                hash = Mix(hash, (entry.Pinned ? 1 : 0) + (entry.Newer ? 2 : 0));
                MemoryUse use = UseOf(snapshot, entry.Id);
                if (use == null) continue;
                hash = Mix(hash, use.Uses);
                hash = Mix(hash, use.CameBack);
            }
            hash = Mix(hash, "trash");
            foreach (MemoryTrashEntry item in TrashOf(snapshot))
            {
                if (item == null) continue;
                hash = Mix(hash, item.Id);
                hash = Mix(hash, item.DeletedAt.Ticks);
            }
            return hash.ToString("x16", CultureInfo.InvariantCulture);
        }

        private static ulong Mix(ulong hash, long value)
        {
            unchecked
            {
                for (int i = 0; i < 8; i++)
                {
                    hash = (hash ^ (byte)(value >> (i * 8))) * 1099511628211UL;
                }
                return hash;
            }
        }

        private static ulong Mix(ulong hash, string text)
        {
            unchecked
            {
                foreach (char c in text ?? "")
                {
                    hash = (hash ^ (byte)c) * 1099511628211UL;
                    hash = (hash ^ (byte)(c >> 8)) * 1099511628211UL;
                }
                return (hash ^ 0xFF) * 1099511628211UL;   // an end mark, so "ab" + "c" differs from "a" + "bc"
            }
        }

        // ---- dates, sizes, numbers ----------------------------------------------------------------------------------

        /// <summary>"today", "yesterday", "24 Dec", or "24 Dec 2025" for another year. Empty for a time that is not known.</summary>
        public static string DateText(DateTime when, DateTime now)
        {
            if (when.Year < 1900) return "";
            DateTime day, today;
            try
            {
                day = ToLocal(when).Date;
                today = ToLocal(now).Date;
            }
            catch (Exception)
            {
                day = when.Date;
                today = now.Date;
            }
            int days = (today - day).Days;
            if (days == 0) return "today";
            if (days == 1) return "yesterday";
            string text = Number(day.Day) + " " + Months[day.Month - 1];
            return day.Year == today.Year ? text : text + " " + day.Year.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>"0 bytes", "1 byte", "1.5 KB", "35 KB", "1 MB".</summary>
        public static string SizeText(long bytes)
        {
            if (bytes <= 0) return "0 bytes";
            if (bytes == 1) return "1 byte";
            if (bytes < 1024) return bytes.ToString(CultureInfo.InvariantCulture) + " bytes";
            string[] units = { "KB", "MB", "GB", "TB" };
            double value = bytes / 1024.0;
            int unit = 0;
            while (value >= 1024 && unit < units.Length - 1)
            {
                value /= 1024.0;
                unit++;
            }
            string number = value < 10 ? value.ToString("0.#", CultureInfo.InvariantCulture) : Math.Round(value, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);
            return number + " " + units[unit];
        }

        /// <summary>A round estimate at four characters a token: "about 1,200 tokens". "nothing" for nothing.</summary>
        public static string TokensText(int characters)
        {
            if (characters <= 0) return "nothing";
            double tokens = characters / 4.0;
            long step = 10;
            while (tokens >= step * 100) step *= 10;      // two leading digits from 1,000 on
            if (tokens < 1000) step = tokens < 100 ? 10 : 100;
            long shown = (long)Math.Round(tokens / step, MidpointRounding.AwayFromZero) * step;
            if (shown < 10) shown = 10;
            return "about " + shown.ToString("N0", CultureInfo.InvariantCulture) + " tokens";
        }

        /// <summary>"once" or "3 times".</summary>
        public static string Times(int count)
        {
            return count == 1 ? "once" : Number(count) + " times";
        }

        /// <summary>The folder with %APPDATA% in place of the profile folder, as people know it from Windows.</summary>
        public static string FolderText(string folder, string appData)
        {
            string path = Slashes(folder);
            string root = Slashes(appData);
            if (path.Length == 0 || root.Length == 0) return path;
            if (path.Length == root.Length && string.Equals(path, root, StringComparison.OrdinalIgnoreCase)) return "%APPDATA%";
            if (path.Length > root.Length && path[root.Length] == '\\' && path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return "%APPDATA%" + path.Substring(root.Length);
            return path;
        }

        private static string Slashes(string path)
        {
            return string.IsNullOrEmpty(path) ? "" : path.Replace('/', '\\').TrimEnd('\\');
        }

        internal static string Number(int n)
        {
            return n.ToString("N0", CultureInfo.InvariantCulture);
        }

        // ---- editing ------------------------------------------------------------------------------------------------

        /// <summary>
        /// The items of a list typed into one field: split at commas, semicolons and line breaks, and at spaces too
        /// where an item is a single word (where a note applies).
        /// </summary>
        public static List<string> SplitList(string text, bool alsoSpaces)
        {
            var items = new List<string>();
            if (string.IsNullOrEmpty(text)) return items;
            char[] marks = alsoSpaces ? new[] { ',', ';', '\n', '\r', ' ', '\t' } : new[] { ',', ';', '\n', '\r' };
            foreach (string raw in text.Split(marks, StringSplitOptions.RemoveEmptyEntries))
            {
                string item = raw.Trim();
                if (item.Length > 0) items.Add(item);
            }
            return items;
        }

        internal static string JoinList(List<string> items)
        {
            return items == null ? "" : string.Join(", ", items);
        }

        /// <summary>The triggers in the form: one on each line, because an error text or a method signature may hold commas.</summary>
        internal static string JoinLines(List<string> items)
        {
            return items == null ? "" : string.Join("\n", items);
        }

        private static List<string> SplitLines(string text)
        {
            var items = new List<string>();
            foreach (string raw in (text ?? "").Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string item = raw.Trim();
                if (item.Length > 0) items.Add(item);
            }
            return items;
        }

        /// <summary>The list as it was when its field still shows it unchanged: only what the user typed is taken apart.</summary>
        private static List<string> Edited(List<string> before, string shown, string typed, Func<string, List<string>> split)
        {
            return before != null && string.Equals(shown, typed ?? "", StringComparison.Ordinal) ? new List<string>(before) : split(typed);
        }

        /// <summary>
        /// The note for a form whose note was deleted meanwhile: a new one, so that the typed text can still be saved. It
        /// does not take over a pin, because the pin may belong to another note by now.
        /// </summary>
        public static Note AsNewNote(Note note)
        {
            Note fresh = Copy(note);
            fresh.Id = null;
            fresh.Pinned = false;
            return fresh;
        }

        /// <summary>A note the user starts to type: trusted at once, and it gets its id when it is saved.</summary>
        public static Note NewNote(string projectKey, string projectLabel, string unityVersion)
        {
            return new Note
            {
                Id = null, Type = NoteTypes.Plain, Status = NoteStatus.Active, Source = NoteSource.Manual,
                OriginProject = projectKey ?? "", OriginLabel = projectLabel ?? "", OriginUnity = unityVersion ?? "", OriginAi = "",
            };
        }

        /// <summary>
        /// Puts what the form holds into a copy of the note and makes it ready to save: the note rules clean it and
        /// check the limits, then keys and passwords are cut out. The rules that keep an AI from planting instructions
        /// hold here too: a note that breaks them would be refused later, when a backup is restored, so the user hears
        /// it now, while the words can still be changed. The opened note itself is never changed here.
        /// With <paramref name="approvedAt"/> (the tab gives the time of the save) the note also counts as approved:
        /// words the user saved in the form are the user's own, so an unconfirmed note no longer waits for a review.
        /// </summary>
        public static MemoryEditResult Prepare(Note original, MemoryEdit edit, DateTime? approvedAt = null)
        {
            if (original == null || edit == null) return MemoryEditResult.Bad(null);
            try
            {
                Note note = Copy(original);
                note.Title = edit.Title ?? "";
                note.Summary = edit.When ?? "";
                note.Body = edit.Body ?? "";
                if (NoteTypes.IsValid(edit.Type)) note.Type = edit.Type;
                note.Tags = Edited(original.Tags, JoinList(original.Tags), edit.Tags, text => SplitList(text, false));
                note.Triggers = Edited(original.Triggers, JoinLines(original.Triggers), edit.Triggers, SplitLines);
                note.Scope = Edited(original.Scope, JoinList(original.Scope), edit.AppliesTo, text => SplitList(text, false));   // split at spaces too once it is checked
                if (approvedAt.HasValue)
                {
                    if (note.Status == NoteStatus.Candidate) note.Status = NoteStatus.Active;
                    note.Confirmed = approvedAt;
                }
                return Check(note, original.Scope == null || JoinList(original.Scope) != (edit.AppliesTo ?? ""));
            }
            catch (Exception)
            {
                // Never the error's own text: it could hold a piece of the note.
                return MemoryEditResult.Bad(null);
            }
        }

        /// <summary>
        /// The current note with the words of an earlier version. Counters, status and the pin stay as they are now, and
        /// it is saved on top of the current note, so that one becomes an earlier version itself.
        /// </summary>
        public static MemoryEditResult RestoreVersion(Note current, Note old)
        {
            if (current == null || old == null) return MemoryEditResult.Bad(null);
            try
            {
                Note note = Copy(current);
                note.Title = old.Title ?? "";
                note.Summary = old.Summary ?? "";
                note.Body = old.Body ?? "";
                if (NoteTypes.IsValid(old.Type)) note.Type = old.Type;
                note.Tags = new List<string>(old.Tags ?? new List<string>());
                note.Triggers = new List<string>(old.Triggers ?? new List<string>());
                note.Scope = new List<string>(old.Scope ?? new List<string>());
                return Check(note);
            }
            catch (Exception)
            {
                return MemoryEditResult.Bad(null);
            }
        }

        /// <param name="scopeWasTyped">The words of "where it applies" were typed, so spaces separate them too.</param>
        private static MemoryEditResult Check(Note note, bool scopeWasTyped = false)
        {
            ScrubResult words = SecretScrubber.DropBadWords(note);   // before the signs are taken out of them
            if (words.Refuse) return MemoryEditResult.Bad(SecretScrubber.Describe(words));
            // Only now: "password:" and the password behind it say nothing once they are two words.
            if (scopeWasTyped) note.Scope = SplitList(JoinList(note.Scope), true);
            RuleResult rules = NoteRules.Normalize(note);
            if (rules == null || !rules.Ok) return MemoryEditResult.Bad(Reword(rules == null ? null : rules.Problem));
            ScrubResult scrub = SecretScrubber.Joined(words, SecretScrubber.ScrubNote(note));
            if (scrub == null || scrub.Refuse) return MemoryEditResult.Bad(scrub == null ? SecretScrubber.CouldNotCheck : SecretScrubber.Describe(scrub));
            RuleResult safe = NoteRules.CheckSafe(note);   // last, on the very text that would be stored
            if (safe == null || !safe.Ok) return MemoryEditResult.Bad(safe == null ? null : safe.Problem);
            return new MemoryEditResult { Ok = true, Note = note, Notice = SecretScrubber.Describe(scrub) };
        }

        /// <summary>The note rules name the fields as they are stored. The form has its own names for three of them.</summary>
        private static string Reword(string problem)
        {
            if (string.IsNullOrEmpty(problem)) return problem;
            string[,] names =
            {
                { "The summary ", "\"" + MemoryTexts.FieldWhen + "\" " },
                { "The body ", "The note text " },
                { "Too many scope words", "Too many words under \"" + MemoryTexts.LabelAppliesTo + "\"" },
                { "A scope word ", "A word under \"" + MemoryTexts.LabelAppliesTo + "\" " },
            };
            for (int i = 0; i < names.GetLength(0); i++)
                if (problem.StartsWith(names[i, 0], StringComparison.Ordinal)) return names[i, 1] + problem.Substring(names[i, 0].Length);
            return problem;
        }

        /// <summary>A copy that shares nothing with the note, fields of a newer version included. A note that has no id yet keeps none.</summary>
        private static Note Copy(Note note)
        {
            if (Note.IsValidId(note.Id)) return note.Clone();
            JObject o = MemoryJson.ParseObject(note.ToJson());
            o["id"] = PlaceholderId;
            Note copy = Note.FromJson(o.ToString(Formatting.None));
            copy.Id = note.Id;
            return copy;
        }

        // ---- backup, restore, export --------------------------------------------------------------------------------

        /// <summary>What is wrong with a typed passphrase, or null when it will do. A new backup asks for it twice.</summary>
        public static string PassphraseProblem(string first, string second, bool twice, MemoryLimits limits)
        {
            limits = limits ?? new MemoryLimits();
            first = first ?? "";
            if (!twice) return first.Length == 0 ? MemoryTexts.PassphraseMissing : null;
            if (first.Length < limits.MinPassphrase) return "Choose a passphrase of at least " + Number(limits.MinPassphrase) + " characters.";
            return string.Equals(first, second ?? "", StringComparison.Ordinal) ? null : MemoryTexts.PassphraseDifferent;
        }

        public static string BackupIntro(MemoryLimits limits)
        {
            limits = limits ?? new MemoryLimits();
            return "Choose a passphrase of at least " + Number(limits.MinPassphrase) + " characters. Without it the backup cannot be opened.";
        }

        /// <summary>The question names the note: with the keyboard the marked note need not be the one that is open.</summary>
        public static string DeleteQuestion(MemoryLimits limits, string title)
        {
            limits = limits ?? new MemoryLimits();
            return Named(title) + " goes to the trash. It stays there for " + Number(limits.TrashDays) + " days and can be restored.";
        }

        public static string DeleteForeverQuestion(string title)
        {
            return Named(title) + " is removed for good. This cannot be undone.";
        }

        private static string Named(string title)
        {
            string name = Plain(title);
            return name.Length == 0 ? "The note" : "\"" + name + "\"";
        }

        /// <summary>What to add when a backup went into the user's Windows folder, which a clean reinstall removes with the memory. Else empty.</summary>
        public static string BackupPlace(string file, string profileFolder)
        {
            return !string.IsNullOrEmpty(profileFolder) && MemoryFiles.IsInside(file, profileFolder) ? " " + MemoryTexts.LostWithWindows : "";
        }

        /// <summary>How far a restore is. It says that waiting is right, because it can take minutes.</summary>
        public static string RestoreProgress(int done, int all)
        {
            return "Restoring notes: " + Number(done) + " of " + Number(all) + "." + (all > 100 ? " This can take a few minutes." : "") + " Keep Unity open.";
        }

        /// <summary>When a new choice for the project counts: a stricter one at once, also for an AI that is running; a wider one from the next session.</summary>
        public static string ModeChange(string from, string to)
        {
            return Width(to) < Width(from) || Width(to) == 0 ? MemoryTexts.ModeAtOnce : MemoryTexts.ModeNextSession;
        }

        private static int Width(string mode)
        {
            return mode == "learn" ? 2 : mode == "use" ? 1 : 0;
        }

        // ---- a form that a script reload interrupts ------------------------------------------------------------------

        /// <summary>A half-typed form as one text, kept in Unity's memory while the scripts reload. Never written to a file.</summary>
        public static string DraftText(Note note, MemoryEdit edit)
        {
            if (note == null || edit == null) return "";
            return new JObject
            {
                ["isNew"] = note.Id == null, ["note"] = MemoryJson.ParseObject(note.ToJson()),
                ["title"] = edit.Title, ["when"] = edit.When, ["body"] = edit.Body, ["type"] = edit.Type,
                ["tags"] = edit.Tags, ["triggers"] = edit.Triggers, ["appliesTo"] = edit.AppliesTo,
            }.ToString(Formatting.None);
        }

        /// <summary>The form of <see cref="DraftText"/>. False when the text is not one.</summary>
        public static bool ReadDraft(string text, out Note note, out MemoryEdit edit)
        {
            note = null;
            edit = null;
            if (string.IsNullOrEmpty(text)) return false;
            try
            {
                JObject o = MemoryJson.ParseObject(text);
                var stored = (JObject)o["note"];
                bool isNew = (bool)o["isNew"];
                if (isNew) stored["id"] = PlaceholderId;
                Note read = Note.FromJson(stored.ToString(Formatting.None));
                if (isNew) read.Id = null;
                edit = new MemoryEdit
                {
                    Title = (string)o["title"] ?? "", When = (string)o["when"] ?? "", Body = (string)o["body"] ?? "", Type = (string)o["type"] ?? NoteTypes.Plain,
                    Tags = (string)o["tags"] ?? "", Triggers = (string)o["triggers"] ?? "", AppliesTo = (string)o["appliesTo"] ?? "",
                };
                note = read;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static string BackupDone(int notes, long bytes)
        {
            string size = bytes > 0 ? " (" + SizeText(bytes) + ")" : "";
            return (notes == 1 ? "1 note went" : Number(notes) + " notes went") + " into the backup" + size + ". Keep the file and its passphrase in a safe place.";
        }

        /// <summary>
        /// What a restore did. <paramref name="unconfirmed"/> of the added and updated notes wait for the user's
        /// approval; <paramref name="setAside"/> of them, from the user's own backup, broke the rules and are in the archive.
        /// </summary>
        public static string RestoreDone(int added, int updated, int skipped, int refused, int unconfirmed = 0, int setAside = 0, int inTrash = 0)
        {
            if (added <= 0 && updated <= 0 && skipped <= 0 && refused <= 0 && setAside <= 0 && inTrash <= 0) return "The backup held no notes.";
            string already = skipped <= 0 ? "" : skipped == 1 ? "1 was already here." : Number(skipped) + " were already here.";
            // Deleted notes stay deleted. A user who wants them back has to know where they are.
            if (inTrash > 0)
                already += (already.Length > 0 ? " " : "") + (inTrash == 1
                    ? "1 is in the trash and stayed there. Open Trash to bring it back."
                    : Number(inTrash) + " are in the trash and stayed there. Open Trash to bring them back.");
            if (added <= 0 && updated <= 0 && refused <= 0 && setAside <= 0) return "Nothing new: " + already;
            var parts = new List<string>();
            if (added > 0) parts.Add(added == 1 ? "1 note added." : Number(added) + " notes added.");
            if (updated > 0) parts.Add(Number(updated) + " updated.");
            if (already.Length > 0) parts.Add(already);
            if (refused > 0) parts.Add(refused == 1 ? "1 was refused because it broke the rules for a note." : Number(refused) + " were refused because they broke the rules for a note.");
            if (unconfirmed > 0) parts.Add(Number(unconfirmed) + " came in unconfirmed. Approve " + (unconfirmed == 1 ? "it" : "them") + " under To review.");
            if (setAside > 0)
                parts.Add(setAside == 1
                    ? "1 of them is in the archive because it broke the rules for a note. Correct it there before you restore it."
                    : Number(setAside) + " of them are in the archive because they broke the rules for a note. Correct them there before you restore them.");
            return string.Join(" ", parts);
        }

        public static string ExportDone(int written)
        {
            if (written <= 0) return "There were no notes to write.";
            return written == 1 ? "1 note was written as a text file." : Number(written) + " notes were written as text files.";
        }

        /// <summary>The name a new backup file is offered under, without its ending.</summary>
        public static string BackupFileName(DateTime now)
        {
            DateTime day;
            try { day = ToLocal(now); }
            catch (Exception) { day = now; }
            return "agen-link-memory-" + day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        // ---- small helpers ------------------------------------------------------------------------------------------

        private static List<IndexEntry> EntriesOf(MemorySnapshot snapshot)
        {
            return snapshot == null || snapshot.Entries == null ? new List<IndexEntry>() : snapshot.Entries;
        }

        private static List<MemoryTrashEntry> TrashOf(MemorySnapshot snapshot)
        {
            return snapshot == null || snapshot.Trash == null ? new List<MemoryTrashEntry>() : snapshot.Trash;
        }

        private static MemoryLimits LimitsOf(MemorySnapshot snapshot)
        {
            return snapshot == null || snapshot.Limits == null ? new MemoryLimits() : snapshot.Limits;
        }

        /// <summary>How often the note was used, or null when it never was.</summary>
        public static MemoryUse UseOf(MemorySnapshot snapshot, string id)
        {
            MemoryUse use;
            if (snapshot == null || snapshot.Use == null || id == null) return null;
            return snapshot.Use.TryGetValue(id, out use) ? use : null;
        }

        /// <summary>The trash entry with this id, or null.</summary>
        public static MemoryTrashEntry TrashEntry(MemorySnapshot snapshot, string id)
        {
            foreach (MemoryTrashEntry item in TrashOf(snapshot))
                if (item != null && item.Id == id) return item;
            return null;
        }

        private static bool Any(List<string> items)
        {
            return items != null && items.Count > 0;
        }

        private static string TitleOf(string title)
        {
            return string.IsNullOrEmpty(title) ? MemoryTexts.NoTitle : title;
        }

        private static string TypeWord(string type)
        {
            string word = Plain(type);
            return word.Length == 0 ? NoteTypes.Plain : word;
        }

        /// <summary>The text without control characters and without spaces at its ends.</summary>
        internal static string Plain(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new StringBuilder(text.Length);
            foreach (char c in text)
                if (!char.IsControl(c)) sb.Append(c);
            return sb.ToString().Trim();
        }
    }
}
