using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using UnityEditor;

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
    /// - It knows only the notes recalled in this Unity session (the newest 200), and not those deleted since.
    /// - What a merge commit changed by hand is not looked at when pushing.
    ///
    /// When no note was recalled, nothing happens: no git call and no waiting. When notes were recalled, they are
    /// compared even if the memory was switched off since. When they cannot be read, the user is told and asked.
    /// A note's text is never shown and never logged. The question names files only.
    ///
    /// An AI that read a note usually changes a script next, and Unity then reloads all scripts. The ids of the
    /// recalled notes survive that: the host keeps them (ids only) in the Editor session's state, see
    /// <see cref="UserMemoryHost.RecalledIds"/>.
    /// </summary>
    [InitializeOnLoad]
    internal static class CommitGuard
    {
        internal const string DialogTitle = "Private memory";

        // ---- Seams. Tests replace them and put them back. ----

        /// <summary>
        /// The ids of the notes an AI was given in full in this Editor session, also those from before the last script
        /// reload. Null or empty when there are none. Builds nothing and uses no Unity API.
        /// </summary>
        internal static Func<IEnumerable<string>> LiveIds = () => UserMemoryHost.RecalledIds;

        /// <summary>
        /// The text of each of these notes (title, summary and body), with null as the text of a note that cannot be read
        /// right now. A note may be in the list twice, with its words in another order (see <see cref="LeakCheck.TextsOf"/>).
        /// Null as a whole while the memory cannot be read. The switches are not asked: they decide what an AI
        /// gets, and a note it got before the memory was switched off may be in a file all the same. The text stays in
        /// this Editor. Uses no Unity API, so a push may call it from its background thread.
        /// </summary>
        internal static Func<IList<string>, List<KeyValuePair<string, string>>> ReadNotes = ids =>
        {
            MemoryStore store = UserMemoryHost.Store;
            if (store == null || store.State != StoreState.Ready) return null;

            var notes = new List<KeyValuePair<string, string>>();
            foreach (string id in ids)
            {
                var texts = new List<string>();
                try
                {
                    Note note = store.Read(id);
                    if (note == null) continue;     // deleted since
                    texts = LeakCheck.TextsOf(note);
                }
                catch (Exception) { texts.Add(null); /* in use: it cannot be compared; the others still are */ }
                foreach (string text in texts) notes.Add(new KeyValuePair<string, string>(id, text));
            }
            return store.State == StoreState.Ready ? notes : null;   // locked in the meantime: nothing was really read
        };

        /// <summary>Asks the user on the main thread. True means: go on.</summary>
        internal static Func<string, bool, bool> Ask = AskInDialogs;

        internal static Action<string> Log = line => UnityEngine.Debug.LogWarning(line);

        /// <summary>Unity's main thread. This class is loaded with the Editor (InitializeOnLoad), which happens there.</summary>
        private static readonly int MainThread;

        static CommitGuard()
        {
            MainThread = Thread.CurrentThread.ManagedThreadId;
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

                List<KeyValuePair<string, string>> read;
                try { read = ReadNotes(ids); }
                catch (Exception) { read = null; }
                bool allRead = read != null;
                var notes = new List<KeyValuePair<string, string>>();
                if (read != null)
                {
                    foreach (KeyValuePair<string, string> note in read)
                    {
                        if (note.Value == null) allRead = false;
                        else if (LeakCheck.Shingles(note.Value).Count > 0) notes.Add(note); // long enough to be looked for
                    }
                }

                if (notes.Count > 0)
                {
                    List<LeakHit> found = null;
                    bool ran = readDiff(reader => found = LeakCheck.FindInDiff(reader, notes));
                    if (!ran || found == null)
                    {
                        Log("[Agen-Link] The private memory check could not read what git would " + (push ? "push" : "commit") +
                            ", so this " + (push ? "push" : "commit") + " was not checked.");
                    }
                    else if (found.Count > 0)
                    {
                        hits = found;
                        return AskUser(LeakCheck.Question(hits, push), push) ? null : LeakCheck.Stopped(hits, push);
                    }
                }
                if (allRead) return null;

                // Notes were handed out and at least one cannot be read now, so nobody can say that no copy goes out.
                return AskUser(LeakCheck.NotChecked, push) ? null : LeakCheck.StoppedUnchecked(push);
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
            if (question == LeakCheck.NotChecked) sure = "Are you sure? Text from your private notes may be in these files.";
            return EditorUtility.DisplayDialog(DialogTitle, sure, anyway, "Cancel");
        }

        /// <summary>The recalled ids, each once and only what looks like a note id. Any thread.</summary>
        private static List<string> IdsToCheck()
        {
            var ids = new List<string>();
            IEnumerable<string> recalled = LiveIds();
            if (recalled == null) return ids;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string id in recalled)
                if (Note.IsValidId(id) && seen.Add(id)) ids.Add(id);
            return ids;
        }
    }
}
