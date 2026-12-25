using System;
using System.Collections.Generic;
using System.Linq;
using AgenLink.Handover;
using UnityEditor;
using UnityEditor.SceneManagement;

namespace AgenLink.Chat
{
    /// <summary>
    /// "Undo scene changes" for the latest reply. It rolls Unity's undo history back to where the reply began, which
    /// is only safe while nothing else has happened since. So any change we can't put down to the reply switches it off.
    /// </summary>
    [InitializeOnLoad]
    internal static class ChatUndo
    {
        private static readonly string[] Edits =
        {
            "create_gameobject", "modify_gameobject", "delete_gameobjects", "manage_component", "set_component_properties",
            "apply_fixes", "manage_asset", "manage_scene", "execute_menu_item", "execute_code",
        };

        /// <summary>The button's state changed.</summary>
        public static Action Changed;

        private static int _oursFor; // editor ticks during which a reported change is the tool call that just ran

        // SessionState, because a reply that writes a script recompiles this class away halfway through.
        private static string Turn { get => SessionState.GetString("AgenLink.Undo.Turn", ""); set => SessionState.SetString("AgenLink.Undo.Turn", value); }
        private static string Chat { get => SessionState.GetString("AgenLink.Undo.Chat", ""); set => SessionState.SetString("AgenLink.Undo.Chat", value); } // the conversation it began in
        private static int Group { get => SessionState.GetInt("AgenLink.Undo.Group", 0); set => SessionState.SetInt("AgenLink.Undo.Group", value); }
        private static bool Recording { get => SessionState.GetBool("AgenLink.Undo.Recording", false); set => SessionState.SetBool("AgenLink.Undo.Recording", value); }
        private static bool Edited { get => SessionState.GetBool("AgenLink.Undo.Edited", false); set => SessionState.SetBool("AgenLink.Undo.Edited", value); }
        private static string Undone { get => SessionState.GetString("AgenLink.Undo.Done", ""); set => SessionState.SetString("AgenLink.Undo.Done", value); }
        private static bool Untold { get => SessionState.GetBool("AgenLink.Undo.Untold", false); set => SessionState.SetBool("AgenLink.Undo.Untold", value); }

        // While Redo can bring back what was undone last: that reply, as "<conversation> <turn>", and how many steps were undone after it.
        private static string Last { get => SessionState.GetString("AgenLink.Undo.Last", ""); set => SessionState.SetString("AgenLink.Undo.Last", value); }
        private static int After { get => SessionState.GetInt("AgenLink.Undo.After", 0); set => SessionState.SetInt("AgenLink.Undo.After", value); }

        /// <summary>Why undo is off for the latest reply, in words for the user. Empty while it is available.</summary>
        public static string Blocked { get => SessionState.GetString("AgenLink.Undo.Blocked", ""); private set => SessionState.SetString("AgenLink.Undo.Blocked", value); }

        static ChatUndo()
        {
            ObjectChangeEvents.changesPublished += OnChanges;
            Undo.undoRedoPerformed += () => Block("You've used Undo or Redo since this reply. Carry on with Ctrl+Z.");
#if UNITY_2022_2_OR_NEWER
            Undo.undoRedoEvent += (in UndoRedoInfo step) => Stepped(step.isRedo);
#endif
            Undo.postprocessModifications += OnModified;
            EditorSceneManager.sceneOpened += (s, m) => Block("A different scene was opened after this reply.");
            EditorSceneManager.newSceneCreated += (s, a, b) => Block("A different scene was opened after this reply.");
            EditorApplication.playModeStateChanged += _ => Changed?.Invoke();
            EditorApplication.update += () => { if (_oursFor > 0) _oursFor--; };
        }

        public static void Begin(string turn)
        {
            Undo.IncrementCurrentGroup();
            Turn = turn; Chat = HandoverHost.Current(Work.Chat)?.Id ?? ""; Group = Undo.GetCurrentGroup(); Recording = true; Edited = false; Blocked = "";
            Changed?.Invoke();
        }

        public static void End() { Recording = false; Changed?.Invoke(); }

        public static void Clear() { Turn = ""; Recording = false; Edited = false; Blocked = ""; Undone = ""; Untold = false; }

        /// <summary>A chat from before is on screen again.</summary>
        /// <param name="undone">Its replies that were undone.</param>
        /// <param name="untold">Nothing was said in it since the last of them.</param>
        internal static void Restore(IEnumerable<string> undone, bool untold) { Undone = string.Join(",", undone); Untold = untold; }

        /// <summary>Every tool call passes through here just before it runs.</summary>
        public static void OnCommand(string command, string action)
        {
            if (!Recording || !Edits.Contains(command)) return;
            _oursFor = 3;
            Edited = true;
            if (command == "execute_code" || command == "execute_menu_item") Block("This reply ran code or a menu command, which can't always be undone.");
            else if (command == "manage_scene" && action != "save") Block("This reply opened a different scene.");
        }

        private static bool NotOurs => _oursFor <= 0 && Turn.Length > 0 && !EditorApplication.isPlayingOrWillChangePlaymode;
        private const string Since = "Something has been changed since, so undoing here could undo your own work.";

        /// <summary>Any value changed in an Inspector, which includes materials, other assets and project settings.</summary>
        private static UndoPropertyModification[] OnModified(UndoPropertyModification[] changes)
        {
            if (NotOurs) Block(Since);
            return changes;
        }

        private static void OnChanges(ref ObjectChangeEventStream stream)
        {
            if (!NotOurs) return;
            for (int i = 0; i < stream.length; i++)
                switch (stream.GetEventType(i))
                {
                    case ObjectChangeKind.CreateGameObjectHierarchy:
                    case ObjectChangeKind.ChangeGameObjectStructureHierarchy:
                    case ObjectChangeKind.ChangeGameObjectStructure:
                    case ObjectChangeKind.ChangeGameObjectParent:
                    case ObjectChangeKind.ChangeGameObjectOrComponentProperties:
                    case ObjectChangeKind.DestroyGameObjectHierarchy:
                    case ObjectChangeKind.CreateAssetObject:
                    case ObjectChangeKind.DestroyAssetObject:
                    case ObjectChangeKind.ChangeAssetObjectProperties:
                        Block(Since);
                        return;
                }
        }

        internal static void Block(string why)
        {
            if (Turn.Length == 0 || Blocked.Length > 0) return;
            Blocked = why;
            Changed?.Invoke();
        }

        public static bool Offers(string turn) => turn.Length > 0 && turn == Turn && Edited && !Recording;
        public static bool Ready => Blocked.Length == 0 && !EditorApplication.isPlayingOrWillChangePlaymode;
        public static bool WasUndone(string turn) => Undone.Split(',').Contains(turn);

        /// <summary>One step in Unity's own history, so Ctrl+Y brings everything back.</summary>
        public static void Run()
        {
            if (!Ready || Turn.Length == 0 || !Edited) return;
            string turn = Turn;
            int group = Group;
            Turn = ""; // our own undo must not count as the user's
            Undo.SetCurrentGroupName("AI scene changes");
            Undo.CollapseUndoOperations(group);
            Undo.PerformUndo();
            Undone += (Undone.Length > 0 ? "," : "") + turn;
            Untold = true;
            Last = Chat + " " + turn;
            After = 0;
            ChatRecord.Mark(Chat, turn, true);
            Changed?.Invoke();
        }

        /// <summary>
        /// A step back or forward in Unity's history. Redo goes over the undone steps in turn, so it brings the reply's changes back when
        /// none is left that was undone after them. Any new change in between leaves nothing to redo.
        /// </summary>
        private static void Stepped(bool redo)
        {
            if (Last.Length == 0) return;
            if (!redo) { After++; return; }
            if (After > 0) { After--; return; }
            string[] last = Last.Split(' ');
            Last = "";
            ChatRecord.Mark(last[0], last[1], false);
            // Every chat counts from i1. When the record on screen still says so, that is an undone reply of another chat with the same id.
            if (WasUndone(last[1]) && HandoverHost.Current(Work.Chat)?.Turns.Any(t => t.Key == last[1] && t.Undone) != true)
            {
                Undone = string.Join(",", Undone.Split(',').Where(t => t != last[1]));
                Untold = false;
            }
            Changed?.Invoke();
        }

        /// <summary>The message that carried the news was refused.</summary>
        /// <param name="latest">The last message in the chat.</param>
        internal static void NotTold(string latest) => Untold = WasUndone(latest);

        /// <summary>Once after an undo: what the AI needs to be told with the next message.</summary>
        public static string TakeNews()
        {
            if (!Untold) return "";
            Untold = false;
            return "The user pressed \"Undo scene changes\": the scene edits from your previous reply were reverted. Files were not.";
        }
    }
}
