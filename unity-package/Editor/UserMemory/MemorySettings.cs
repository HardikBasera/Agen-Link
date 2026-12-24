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

        /// <summary>The whole memory, for every project on this PC. On by default.</summary>
        public static bool Enabled
        {
            get { return EditorPrefs.GetBool(KeyPrefix + "Enabled", true); }
            set
            {
                if (value == Enabled) return;
                EditorPrefs.SetBool(KeyPrefix + "Enabled", value);
                Apply();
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
                Apply();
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

        /// <summary>The prompt an AI is started with, plus the memory sentence while the memory is on for this project.</summary>
        public static string AddInstructions(string prompt)
        {
            string sentence = Instructions;
            if (string.IsNullOrEmpty(sentence)) return prompt;
            return string.IsNullOrEmpty(prompt) ? sentence : prompt + " " + sentence;
        }

        /// <summary>
        /// Bring the switch files in line with the switches: "off.flag" exists while the whole memory is off, and
        /// "project-&lt;key&gt;.mode" holds "use" or "off" (no file means "learn"). Called at load and after every
        /// change. Touches the disk only when something differs, and creates the folder only for a file that is needed.
        /// </summary>
        internal static void WriteMirrorFiles()
        {
            try
            {
                string root = UserMemoryHost.Root();
                string project = UserMemoryHost.ProjectFolder();
                // Nothing of the memory is ever written inside a project, not even a switch.
                if (string.IsNullOrEmpty(root) || !Path.IsPathRooted(root) || MemoryFiles.IsInside(root, project)) return;

                string offFlag = Path.Combine(root, "off.flag");
                bool off = !Enabled;
                if (off != File.Exists(offFlag))
                {
                    if (off) MemoryFiles.WriteAtomic(offFlag, new byte[0]);
                    else File.Delete(offFlag);
                }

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

        private static void Apply()
        {
            WriteMirrorFiles();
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
