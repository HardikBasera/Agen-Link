using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using AgenLink.Setup;
using static AgenLink.Chat.ChatUi;

namespace AgenLink.UserMemory
{
    /// <summary>
    /// The small form that asks for the passphrase of a backup: once to restore, twice for a new backup. The characters
    /// are hidden. What was typed is handed over once and then wiped from the fields; it is never logged or kept.
    /// </summary>
    internal sealed class PassphraseForm : VisualElement
    {
        private readonly TextField _first, _second;
        private readonly Label _problem;
        private readonly bool _twice;
        private readonly MemoryLimits _limits;
        private readonly Action<string> _done;
        private bool _closed;

        /// <summary><paramref name="done"/> gets the passphrase, or null when the user cancelled.</summary>
        public PassphraseForm(bool twice, MemoryLimits limits, Action<string> done)
        {
            _twice = twice;
            _limits = limits ?? new MemoryLimits();
            _done = done;
            AddToClassList("chat");
            AddToClassList("mem");
            AddToClassList("mem-pass");
            var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(PackageFiles.Asset("Editor/Chat/ChatView.uss"));
            if (sheet != null) styleSheets.Add(sheet);
            EnableInClassList("light", !EditorGUIUtility.isProSkin);

            Add(Text(twice ? MemoryListModel.BackupIntro(_limits) : MemoryTexts.RestoreIntro, "mem-pass-intro wrap"));
            Add(Text(MemoryTexts.Passphrase, "hint mem-label"));
            Add(_first = Hidden("pass-first"));
            _second = Hidden("pass-second");
            if (twice)
            {
                Add(Text(MemoryTexts.PassphraseAgain, "hint mem-label"));
                Add(_second);
            }
            Add(_problem = Text("", "notice bad wrap"));
            _problem.name = "pass-problem";
            Button ok = Button(null, MemoryTexts.Ok, "btn primary", Accept);
            ok.name = "pass-ok";
            Button cancel = Button(null, MemoryActions.Label(MemoryActions.Cancel), "btn", Cancel);
            cancel.name = "pass-cancel";
            Add(Box("buttons", ok, cancel));
            RegisterCallback<KeyDownEvent>(OnKey, TrickleDown.TrickleDown);
        }

        internal string ProblemText { get { return _problem.text; } }

        internal void FocusFirst()
        {
            _first.Focus();
        }

        /// <summary>Types into the form. For tests.</summary>
        internal void Fill(string first, string second)
        {
            _first.SetValueWithoutNotify(first ?? "");
            _second.SetValueWithoutNotify(second ?? "");
        }

        internal void Accept()
        {
            if (_closed) return;
            string first = _first.value, second = _second.value;
            string problem = MemoryListModel.PassphraseProblem(first, second, _twice, _limits);
            if (problem != null)
            {
                _problem.text = problem;
                return;
            }
            Close(first);
        }

        internal void Cancel()
        {
            if (!_closed) Close(null);
        }

        private void Close(string passphrase)
        {
            _closed = true;
            _first.SetValueWithoutNotify("");
            _second.SetValueWithoutNotify("");
            _problem.text = "";
            if (_done != null) _done(passphrase);
        }

        private static TextField Hidden(string name)
        {
            var field = new TextField { isPasswordField = true, name = name };
            field.maskChar = '\u2022';
            field.AddToClassList("input");
            field.AddToClassList("mem-field");
            return field;
        }

        /// <summary>Enter is OK and Escape is Cancel, wherever the keyboard is in the form.</summary>
        internal void OnKey(KeyDownEvent e)
        {
            if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter)
            {
                e.StopImmediatePropagation();
                Accept();
            }
            else if (e.keyCode == KeyCode.Escape)
            {
                e.StopImmediatePropagation();
                Cancel();
            }
        }
    }

    /// <summary>The small windows of the Memory tab.</summary>
    internal static class MemoryDialogs
    {
        /// <summary>
        /// Asks for the passphrase of a backup in a small window that waits for its answer. Null when the user
        /// cancelled or closed the window. Call it on the UI thread.
        /// </summary>
        internal static string AskPassphrase(bool twice, MemoryLimits limits)
        {
            var window = ScriptableObject.CreateInstance<PassphraseWindow>();
            window.titleContent = new GUIContent(twice ? MemoryTexts.BackupTitle : MemoryTexts.RestoreTitle);
            window.Twice = twice;
            window.Limits = limits;
            window.minSize = window.maxSize = new Vector2(420, twice ? 250 : 200);
            window.ShowModalUtility();   // returns when the window is closed
            string answer = window.Answer;
            window.Answer = null;
            return string.IsNullOrEmpty(answer) ? null : answer;
        }
    }

    /// <summary>The window around <see cref="PassphraseForm"/>.</summary>
    internal sealed class PassphraseWindow : EditorWindow
    {
        [NonSerialized] internal bool Twice;
        [NonSerialized] internal MemoryLimits Limits;
        [NonSerialized] internal string Answer;

        private void CreateGUI()
        {
            var form = new PassphraseForm(Twice, Limits, answer =>
            {
                Answer = answer;
                Close();
            });
            rootVisualElement.Add(form);
            form.schedule.Execute(form.FocusFirst).StartingIn(50);
        }
    }
}
