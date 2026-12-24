using System;
using System.IO;
using System.Text;
using UnityEditor;

namespace AgenLink.UserMemory
{
    /// <summary>
    /// The switches the user controls: the whole memory on or off (for every project on this PC), and what the open
    /// project may do with it. Kept in EditorPrefs, so main thread only; socket threads read the mode from the
    /// snapshot in <see cref="UserMemoryHost.Context"/>.
    ///
    /// Each switch is mirrored into a small file in the memory folder, because the AI's tool server decides at its
    /// start which memory tools to list and it cannot ask Unity then. The files hold a switch, never a note.
    ///
    /// The files are also how the switches hold across Editors: two projects can be open at once, and an Editor only
    /// hears of a change made in its own windows. So the host reads the files again for every memory request
    /// (<see cref="ModeFromFiles"/>) and the stricter of "what this Editor knows" and "what the files say" counts.
    /// </summary>
    internal static class MemorySettings
    {
        /// <summary>The project uses the memory and adds to it. The default.</summary>
        public const string Learn = "learn";
        /// <summary>The project uses the memory without adding to it.</summary>
        public const string Use = "use";
        /// <summary>The memory is off for the project.</summary>
        public const string Off = "off";

        /// <summary>For the Memory tab and Settings: when a changed switch takes effect.</summary>
        public const string SwitchTooltip =
            "A change applies to AI sessions you start from now on. A session that is already open keeps its " +
            "memory tools until you restart it, but Agen-Link itself follows the switch at once.";

        /// <summary>The start of every key this class and the host keep. Tests use their own, so real settings stay untouched.</summary>
        internal static string KeyPrefix = "AgenLink.Memory.";

        /// <summary>Raised on the main thread after a switch changed and its file was written.</summary>
        public static event Action Changed;

        private static bool _warnedMirror;

        /// <summary>
        /// The whole memory, for every project on this PC. On by default. Off as well while another open Editor has
        /// switched it off: this Editor's own setting does not know that, but the flag file they share does.
        /// </summary>
        public static bool Enabled
        {
            get { return OwnEnabled && !FlaggedOff(); }
            set
            {
                if (value == Enabled) return;
                EditorPrefs.SetBool(KeyPrefix + "Enabled", value);
                SessionState.EraseBool(SeenKey);   // a click here starts over: what was seen before says nothing about it
                Apply(value);
            }
        }

        /// <summary>
        /// In this Editor session "off.flag" was in place while this Editor's own setting was "off". When the flag is
        /// gone later, another Editor switched the memory on. Without the mark (a fresh start) a missing flag is written.
        /// </summary>
        private static string SeenKey
        {
            get { return KeyPrefix + "OffFlagSeen"; }
        }

        /// <summary>This Editor's own setting. It is as old as this Editor: a change made in another one is not in it.</summary>
        private static bool OwnEnabled
        {
            get { return EditorPrefs.GetBool(KeyPrefix + "Enabled", true); }
        }

        /// <summary>
        /// The mode by this Editor's own settings alone, for the snapshot. The files are not in it on purpose: they are
        /// read again for every request, so the memory works again as soon as another Editor takes its flag away.
        /// </summary>
        internal static string OwnMode
        {
            get { return OwnEnabled ? ProjectMode : Off; }
        }

        private static bool FlaggedOff()
        {
            try
            {
                string root = UserMemoryHost.Root();
                return MemoryFiles.IsFullPath(root) && File.Exists(Path.Combine(root, "off.flag"));
            }
            catch (Exception)
            {
                return true;   // a switch that cannot be read counts as "off"
            }
        }

        /// <summary>What the open project does with the memory: "learn" (default), "use" or "off".</summary>
        public static string ProjectMode
        {
            get { return Word(EditorPrefs.GetString(ModeKey(), Learn)); }
            set
            {
                string word = Word(value);
                if (word == ProjectMode) return;
                if (word == Learn) EditorPrefs.DeleteKey(ModeKey());
                else EditorPrefs.SetString(ModeKey(), word);
                Apply(false);
            }
        }

        /// <summary>The mode that counts right now: "off" while the whole memory is off, else the project's mode.</summary>
        public static string EffectiveMode
        {
            get { return Enabled ? ProjectMode : Off; }
        }

        /// <summary>
        /// The sentence that tells an AI about the memory, or "" while the memory is off for this project. Also ""
        /// where no AI can reach the memory at all (batch mode), so nothing is spent on tools that would not answer.
        /// </summary>
        public static string Instructions
        {
            get
            {
                if (UserMemoryHost.NoBackgroundWork()) return "";
                string mode = EffectiveMode;
                if (mode == Off) return "";
                return mode == Use ? Cli.CliProvider.MemoryPromptUseOnly : Cli.CliProvider.MemoryPrompt;
            }
        }

        /// <summary>
        /// Bring the switch files in line with the switches: "off.flag" exists while the whole memory is off, and
        /// "project-&lt;key&gt;.mode" holds "use" or "off" (no file means "learn"). Called at load and after every
        /// change. Touches the disk only when something differs, and creates the folder only for a file that is needed.
        /// </summary>
        /// <param name="switchedOn">
        /// True only when the user has just switched the whole memory on here. Nothing else removes "off.flag": it may be
        /// another open Editor's, and a script reload in this one must not switch the memory on again behind the user's back.
        /// </param>
        internal static void WriteMirrorFiles(bool switchedOn = false)
        {
            try
            {
                string root = UserMemoryHost.Root();
                string project = UserMemoryHost.ProjectFolder();
                // Nothing of the memory is ever written inside a project, not even a switch.
                if (!MemoryFiles.IsFullPath(root) || MemoryFiles.IsInside(root, project)) return;

                string offFlag = Path.Combine(root, "off.flag");
                bool flagged = File.Exists(offFlag);
                if (!OwnEnabled && !flagged && SessionState.GetBool(SeenKey, false) && Directory.Exists(root))
                {
                    // The flag was there for this Editor's own "off" and is gone. Only a click on "on" removes it, so the
                    // user switched the memory on in another Editor. That is the latest choice, and it counts here too.
                    EditorPrefs.SetBool(KeyPrefix + "Enabled", true);
                    SessionState.EraseBool(SeenKey);
                }
                if (!OwnEnabled)
                {
                    if (!flagged) MemoryFiles.WriteAtomic(offFlag, new byte[0]);
                    SessionState.SetBool(SeenKey, true);
                }
                else if (switchedOn && flagged) File.Delete(offFlag);

                string modeFile = Path.Combine(root, "project-" + ProjectKey.Of(project) + ".mode");
                string mode = ProjectMode;
                if (mode == Learn)
                {
                    if (File.Exists(modeFile)) File.Delete(modeFile);
                }
                else if (ReadWord(modeFile) != mode)
                {
                    MemoryFiles.WriteAtomic(modeFile, Encoding.ASCII.GetBytes(mode));
                }
            }
            catch (Exception)
            {
                if (_warnedMirror) return;
                _warnedMirror = true;
                UnityEngine.Debug.LogWarning("[Agen-Link] The personal memory could not write its switch file. " +
                                             "An AI session started now may still list the memory tools.");
            }
        }

        private static void Apply(bool switchedOn)
        {
            WriteMirrorFiles(switchedOn);
            Action handler = Changed;
            if (handler != null) handler();
        }

        private static string ModeKey()
        {
            return KeyPrefix + "Mode." + ProjectKey.Of(UserMemoryHost.ProjectFolder());
        }

        /// <summary>One of the three mode words; anything else counts as "learn".</summary>
        internal static string Word(string value)
        {
            string word = (value ?? "").Trim().ToLowerInvariant();
            return word == Use || word == Off ? word : Learn;
        }

        /// <summary>
        /// What the switch FILES in the memory folder say, read afresh: "off" while "off.flag" exists, else the word in
        /// "project-&lt;key&gt;.mode", and "learn" when there is no such file. Two Editors can be open at once and each
        /// knows only its own switches, so every memory request asks the files, which both of them write.
        /// Anything that cannot be read or understood counts as "off". Uses no Unity API: any thread may call it.
        /// </summary>
        internal static string ModeFromFiles(string root, string projectKey)
        {
            try
            {
                if (!MemoryFiles.IsFullPath(root) || !IsPlainName(projectKey)) return Off;
                if (File.Exists(Path.Combine(root, "off.flag"))) return Off;

                string file = Path.Combine(root, "project-" + projectKey + ".mode");
                if (!File.Exists(file)) return Learn;
                var bytes = new byte[16];
                int read;
                try
                {
                    // Shared with a writer on purpose: the Editor that owns the switch may be replacing the file right now.
                    using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        if (stream.Length > bytes.Length) return Off;   // a mode word is three to five letters
                        read = stream.Read(bytes, 0, bytes.Length);
                    }
                }
                catch (FileNotFoundException)
                {
                    return Learn;   // removed between the two looks: that is the switch going back to "learn"
                }
                string word = Encoding.ASCII.GetString(bytes, 0, read).Trim().ToLowerInvariant();
                return word == Learn || word == Use ? word : Off;
            }
            catch (Exception)
            {
                return Off;
            }
        }

        /// <summary>The stricter of two modes: "off" before "use" before "learn". A word that is none of them counts as "off".</summary>
        internal static string Stricter(string a, string b)
        {
            int rank = Math.Max(Rank(a), Rank(b));
            return rank == 0 ? Learn : rank == 1 ? Use : Off;
        }

        private static int Rank(string mode)
        {
            return mode == Learn ? 0 : mode == Use ? 1 : 2;
        }

        /// <summary>Letters, digits, "-" and "_" only: what a project key is made of, and nothing that could leave the folder.</summary>
        private static bool IsPlainName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 128) return false;
            foreach (char c in name)
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_';
                if (!ok) return false;
            }
            return true;
        }

        private static string ReadWord(string file)
        {
            try
            {
                return File.Exists(file) ? File.ReadAllText(file).Trim().ToLowerInvariant() : "";
            }
            catch (Exception)
            {
                return "";
            }
        }
    }
}
