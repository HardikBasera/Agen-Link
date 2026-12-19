using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AgenLink.Setup
{
    /// <summary>
    /// The setup list in a window of its own. Opens by itself once per PC after a new install, never in batch mode and
    /// never as a modal window; people who used Agen-Link before see it only when something required is missing. Also at
    /// Window ▸ Agen-Link Setup and from Settings.
    /// </summary>
    internal sealed class SetupWindow : EditorWindow
    {
        /// <summary>EditorPrefs key, shared by every project on this PC: the window has opened by itself. Replaced in picture runs.</summary>
        internal static string ShownKey = "AgenLink.Setup.Shown";

        /// <summary>
        /// EditorPrefs keys that v0.4.5 and older wrote only once someone used Agen-Link: a setting changed, a chat had,
        /// a GitHub repository linked. Only read, never created. "AgenLink.MainView" is left out on purpose: this version
        /// writes it the first time the Agen-Link window opens, which can happen before the setup window decides.
        /// </summary>
        internal static readonly string[] EarlierUseKeys =
        {
            "AgenLink.Term.Cli", "AgenLink.Term.Font", "AgenLink.Port", "AgenLink.McpServerPath",
            "AgenLink.ClaudePath", "AgenLink.AntigravityPath", "AgenLink.CodexPath", "AgenLink.AllowCodeExec",
            "AgenLink.Chat.Cli", "AgenLink.Chat.Mode", "AgenLink.Chat.LastEmail",
            "AgenLink.GitHubOwner", "AgenLink.GitHubRepo", "AgenLink.GitHubBranch",
        };

        /// <summary>Whether this PC used Agen-Link before this version. Replaced in picture runs.</summary>
        internal static Func<bool> UsedBefore = () => EarlierUseKeys.Any(EditorPrefs.HasKey);

        /// <summary>
        /// Whether the window opens by itself: once per PC, for a new user whether or not everything is there, for an
        /// earlier user only when something required is missing, and never in batch mode.
        /// </summary>
        internal static bool ShouldOpen(bool shownBefore, bool usedBefore, bool ready, bool batch) =>
            !batch && !shownBefore && (!usedBefore || !ready);

        [MenuItem("Window/Agen-Link Setup")]
        public static void Open()
        {
            var window = GetWindow<SetupWindow>(false, "Agen-Link Setup", true);
            window.minSize = new Vector2(480, 440);
            window.Show();
        }

        private void CreateGUI()
        {
            rootVisualElement.Add(SetupView.Framed(new SetupView(StartChatting), "setup-window"));
        }

        private void StartChatting()
        {
            AgenLinkWindow.ShowWindow();
            Close();
        }
    }

    /// <summary>
    /// Opens the setup window by itself when <see cref="SetupWindow.ShouldOpen"/> says so. Kept apart from the window:
    /// Unity runs a window's static constructor while it restores the window after a script recompile, where calls such
    /// as Application.isBatchMode aren't allowed.
    /// </summary>
    [InitializeOnLoad]
    internal static class SetupAutoOpen
    {
        // Decided once per Editor session, so a script recompile doesn't look for programs again.
        private const string DecidedKey = "AgenLink.Setup.Decided";

        static SetupAutoOpen()
        {
            if (Application.isBatchMode || AssetDatabase.IsAssetImportWorkerProcess()) return;
            if (SessionState.GetBool(DecidedKey, false)) return;
            // EditorApplication.delayCall has been seen not to fire, so the first idle editor tick opens it.
            EditorApplication.update += FirstIdleTick;
        }

        private static void FirstIdleTick()
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating || EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (!EditorPrefs.GetBool(SetupWindow.ShownKey, false))
            {
                SetupState.KeepLooking();
                if (!SetupState.Known) return;   // asked over the next ticks, a little at a time
            }
            EditorApplication.update -= FirstIdleTick;
            SessionState.SetBool(DecidedKey, true);
            if (!SetupWindow.ShouldOpen(EditorPrefs.GetBool(SetupWindow.ShownKey, false), SetupWindow.UsedBefore(), SetupState.Ready, Application.isBatchMode)) return;
            EditorPrefs.SetBool(SetupWindow.ShownKey, true);
            SetupWindow.Open();
        }
    }
}
