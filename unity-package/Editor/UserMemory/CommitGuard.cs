using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using UnityEditor;
using UnityEditor.Compilation;

namespace AgenLink.UserMemory
{
    /// <summary>
    /// Keeps notes from the private memory out of the commits and pushes that Agen-Link itself makes (the GitHub tab).
    ///
    /// The AI is told not to copy notes into project files. This is the second line of defence: before Agen-Link commits
    /// or pushes, the notes that were given to an AI in full are compared with the lines that would go out. When eight
    /// words in a row of a note are in an added line, the user is asked first.
    ///
    /// What this does NOT do, said plainly:
    /// - It cannot see a commit or a push the AI makes on its own, in its terminal or through a tool. Only the buttons
    ///   of Agen-Link's GitHub tab come through here. A commit the AI made is checked when Agen-Link pushes it, not before.
    /// - It finds copies, not meaning: a reworded note is not found, nor is text inside a binary file.
    /// - It knows only the notes recalled in this Unity session, and none after the memory was switched off.
    /// - What a merge commit changed by hand is not looked at when pushing.
    ///
    /// When no note was recalled, or the memory is off or not ready, nothing happens: no git call and no waiting.
    /// A note's text is never shown and never logged. The question names files only.
    /// </summary>
    [InitializeOnLoad]
    internal static class CommitGuard
    {
        internal const string DialogTitle = "Private memory";

        /// <summary>The most note ids kept for one Unity session. A session recalls a handful.</summary>
        internal const int MostIds = 1000;

        // ---- Seams. Tests replace them and put them back. ----

        /// <summary>The ids the running service gave out in full, or null while there is no service. Builds nothing.</summary>
        internal static Func<IEnumerable<string>> LiveIds = () =>
        {
            MemoryService service = UserMemoryHost.ServiceIfStarted;
            return service == null ? null : service.RecalledIds;
        };

        /// <summary>
        /// The text of each of these notes (title, summary and body), or null while the memory is off for this project
        /// or cannot be read. Uses no Unity API, so a push may call it from its background thread.
        /// </summary>
        internal static Func<IList<string>, List<KeyValuePair<string, string>>> ReadNotes = ids =>
        {
            MemoryContext context = UserMemoryHost.Context;
            if (context == null || context.Mode == MemorySettings.Off) return null;
            MemoryStore store = UserMemoryHost.Store;
            if (store == null || store.State != StoreState.Ready) return null;

            var notes = new List<KeyValuePair<string, string>>();
            foreach (string id in ids)
            {
                Note note;
                try { note = store.Read(id); }
                catch (Exception) { continue; } // a note that cannot be read cannot be compared; the others still are
                if (note == null) continue;     // deleted since
                notes.Add(new KeyValuePair<string, string>(id, note.Title + "\n" + note.Summary + "\n" + note.Body));
            }
            return notes;
        };

        /// <summary>Asks the user on the main thread. True means: go on.</summary>
        internal static Func<string, bool, bool> Ask = AskInDialogs;

        internal static Action<string> Log = line => UnityEngine.Debug.LogWarning(line);

        // ---- The ids of this session. A script reload makes a new service that knows none, so they are kept here. ----

        private static readonly object Gate = new object();
        private static readonly List<string> Kept = new List<string>();
        private static readonly HashSet<string> KeptSet = new HashSet<string>(StringComparer.Ordinal);
        private static readonly int MainThread;

        private static string Key { get { return MemorySettings.KeyPrefix + "RecalledIds"; } }

        static CommitGuard()
        {
            MainThread = Thread.CurrentThread.ManagedThreadId;
            Restore();

            // The AI usually changes a script after it read a note, and Unity then reloads all scripts. The ids are
            // written down before that. Two of the three moments come before the host lets go of its service for
            // certain; the third covers a reload that neither of them announces.
            CompilationPipeline.compilationStarted += OnCompilationStarted;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            AssemblyReloadEvents.beforeAssemblyReload += KeepIds;
        }

        private static void OnCompilationStarted(object context)
        {
            KeepIds();
        }

        private static void OnPlayModeChanged(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.ExitingEditMode) KeepIds();
        }

        /// <summary>
        /// Called by Agen-Link's git code after "git add" and before a commit, and before a push.
        /// <paramref name="readDiff"/> runs git and hands over what would go out; it is only called when there is
        /// something to compare. Returns null when the commit or push may go on, else the sentence to show instead.
        /// Any thread. Never throws: a problem in here must not stop a commit.
        /// </summary>
        internal static string Check(bool push, Func<Action<TextReader>, bool> readDiff)
        {
            List<LeakHit> hits = null;
            try
            {
                List<string> ids = IdsToCheck();
                if (ids.Count == 0 || readDiff == null) return null;

                List<KeyValuePair<string, string>> read = ReadNotes(ids);
                if (read == null) return null;
                var notes = new List<KeyValuePair<string, string>>();
                foreach (KeyValuePair<string, string> note in read)
                    if (LeakCheck.Shingles(note.Value).Count > 0) notes.Add(note); // long enough to be looked for
                if (notes.Count == 0) return null;

                List<LeakHit> found = null;
                bool ran = readDiff(reader => found = LeakCheck.FindInDiff(reader, notes));
                if (!ran || found == null)
                {
                    Log("[Agen-Link] The private memory check could not read what git would " + (push ? "push" : "commit") +
                        ", so this " + (push ? "push" : "commit") + " was not checked.");
                    return null;
                }
                if (found.Count == 0) return null;

                hits = found;
                return AskUser(LeakCheck.Question(hits, push), push) ? null : LeakCheck.Stopped(hits, push);
            }
            catch (Exception)
            {
                // Never the exception's own text: it could carry a path or a piece of a note.
                string what = push ? "push" : "commit";
                Log(hits == null
                    ? "[Agen-Link] The private memory check had a problem, so this " + what + " was not checked."
                    : "[Agen-Link] The question about your private memory could not be shown, so the " + what + " went on. " +
                      "Text from your private memory is in: " + string.Join(", ", LeakCheck.Files(hits).ToArray()) + ".");
                return null;
            }
        }

        private static bool AskUser(string question, bool push)
        {
            if (Thread.CurrentThread.ManagedThreadId == MainThread) return Ask(question, push);
            // A push works on a background thread. The question is asked on the main thread and the push waits for it.
            return MainThreadDispatcher.RunAsync(() => Ask(question, push)).GetAwaiter().GetResult();
        }

        /// <summary>
        /// Unity's dialog answers Enter with its first button, and Esc or the close box with its second. "Cancel" is
        /// the first button, so Enter is safe. But then closing the dialog looks the same as a click on the second
        /// button. So that answer is asked for once more with the buttons the other way round: there, closing the
        /// dialog means no. No single key press lets the text out.
        /// </summary>
        private static bool AskInDialogs(string question, bool push)
        {
            string anyway = push ? "Push anyway" : "Commit anyway";
            if (EditorUtility.DisplayDialog(DialogTitle, question, "Cancel", anyway)) return false;
            string sure = push
                ? "Are you sure? The text from your private memory will be uploaded."
                : "Are you sure? The text from your private memory will be in the commit.";
            return EditorUtility.DisplayDialog(DialogTitle, sure, anyway, "Cancel");
        }

        /// <summary>The ids kept from before the last script reload, and those of the running service. Any thread.</summary>
        private static List<string> IdsToCheck()
        {
            var ids = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            lock (Gate)
            {
                foreach (string id in Kept)
                    if (seen.Add(id)) ids.Add(id);
            }
            IEnumerable<string> live = LiveIds();
            if (live != null)
            {
                foreach (string id in live)
                    if (Usable(id) && ids.Count < MostIds && seen.Add(id)) ids.Add(id);
            }
            return ids;
        }

        /// <summary>
        /// Writes the ids the service gave out so far into this Unity session's state. Ids only, never text. Main thread.
        /// The list only grows: the AI keeps a note it read for as long as its session runs, whatever is committed.
        /// </summary>
        internal static void KeepIds()
        {
            try
            {
                IEnumerable<string> live = LiveIds();
                if (live == null) return;
                string joined = null;
                lock (Gate)
                {
                    int before = Kept.Count;
                    foreach (string id in live) Add(id);
                    if (Kept.Count > before) joined = string.Join("\n", Kept.ToArray());
                }
                if (joined != null) SessionState.SetString(Key, joined);
            }
            catch (Exception)
            {
                // A reload must go on. The cost is that notes recalled before it are not compared.
            }
        }

        /// <summary>Reads the kept ids back after a script reload. Main thread. Also for tests.</summary>
        internal static void Restore()
        {
            try
            {
                string saved = SessionState.GetString(Key, "");
                lock (Gate)
                {
                    Kept.Clear();
                    KeptSet.Clear();
                    foreach (string id in saved.Split('\n')) Add(id);
                }
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Call with Gate held.</summary>
        private static void Add(string id)
        {
            if (!Usable(id) || Kept.Count >= MostIds) return;
            if (KeptSet.Add(id)) Kept.Add(id);
        }

        private static bool Usable(string id)
        {
            return !string.IsNullOrEmpty(id) && id.Length <= 64 && id.IndexOf('\n') < 0;
        }
    }
}
