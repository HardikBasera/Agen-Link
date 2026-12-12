using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using static AgenLink.Chat.ChatUi;

namespace AgenLink.Chat
{
    /// <summary>The message box: text, attachments, and the approval, model and send buttons.</summary>
    internal sealed class ChatComposer : VisualElement
    {
        private const string DraftKey = "AgenLink.Chat.Draft"; // survives script recompiles, not an Editor restart

        private const string AttachKey = "AgenLink.Chat.Attachments";

        public readonly List<JObject> Attachments = new List<JObject>();
        private readonly ChatModel _model;
        private readonly Action<JObject> _send;
        private readonly TextField _field;
        private readonly Label _placeholder, _modeText, _modelText, _effortText;
        private readonly Button _mode, _modelButton, _go;
        private readonly VisualElement _tiles, _note;
        private string _modeIcon;
        private bool _swallowNewline;
        private double _lastPaste;

        public ChatComposer(ChatModel model, Action<JObject> send, Action<VisualElement> openAdd, Action<VisualElement> openMode, Action<VisualElement> openModel)
        {
            _model = model; _send = send;
            AddToClassList("dock");
            Add(_note = Box("composer-note"));
            VisualElement box = Box("composer");
            Add(box);
            box.Add(_tiles = Box("tiles"));

            _field = new TextField { multiline = true };
            _field.AddToClassList("input");
            _field.SetValueWithoutNotify(SessionState.GetString(DraftKey, ""));
            _field.RegisterValueChangedCallback(_ => { SessionState.SetString(DraftKey, _field.value); Refresh(); });
            _field.RegisterCallback<KeyDownEvent>(OnKey, TrickleDown.TrickleDown);
            // Unity 2021 text fields have no placeholder. It must not go inside the field: a label announces its own
            // text with the same event as typing, so the hint would be saved as the draft.
            _placeholder = Text("", "placeholder");
            _placeholder.pickingMode = PickingMode.Ignore;
            box.Add(Box("input-wrap", _field, _placeholder));

            // Ctrl+V reaches a text field as a key, as a command, or as both, depending on the Unity version.
            _field.RegisterCallback<ValidateCommandEvent>(e => { if (e.commandName == "Paste" && WindowsClipboard.HasAttachment()) e.StopImmediatePropagation(); }, TrickleDown.TrickleDown);
            _field.RegisterCallback<ExecuteCommandEvent>(e => { if (e.commandName == "Paste" && WindowsClipboard.HasAttachment()) { e.StopImmediatePropagation(); Paste(); } }, TrickleDown.TrickleDown);
            try { Attachments.AddRange(JArray.Parse(SessionState.GetString(AttachKey, "[]")).OfType<JObject>()); } catch { /* start empty */ }

            Button add = null;
            add = Button("plus", null, "pill icon-only", () => openAdd(add), "Add files, pictures or Unity objects");
            _mode = Button("hand", "", "pill", () => openMode(_mode));
            _modeText = _mode.Q<Label>();
            _modelButton = Button(null, "", "pill", () => openModel(_modelButton), "Model and effort");
            _modelText = _modelButton.Q<Label>();
            _modelButton.Add(_effortText = Text("", "effort"));
            _go = Button("up", null, "go", Go);
            box.Add(Box("bar", add, _mode, Box("space"), _modelButton, _go));
            Refresh();
        }

        public void FocusInput() => _field.Focus();

        public void SetDraft(string text)
        {
            _field.value = text;
            _field.Focus();
        }

        public void Restore(string reason, JObject command)
        {
            if (_field.value.Length == 0) _field.value = (string)command["text"] ?? "";
            if (Attachments.Count == 0) Attachments.AddRange((command["attachments"] as JArray ?? new JArray()).OfType<JObject>());
            Note(reason);
        }

        /// <summary>Adds what it can and explains the first thing it couldn't.</summary>
        public void Attach(IEnumerable<Func<JObject>> makers)
        {
            string problem = null;
            foreach (Func<JObject> make in makers)
            {
                if (Attachments.Count >= ChatAttachments.MaxCount) { problem = problem ?? "You can add up to " + ChatAttachments.MaxCount + " attachments to a message."; break; }
                try { Attachments.Add(make()); }
                catch (Exception e) { problem = problem ?? e.Message; }
            }
            Note(problem);
            FocusInput();
        }

        public void Paste()
        {
            if (EditorApplication.timeSinceStartup - _lastPaste < 0.3) return; // the same Ctrl+V arriving twice
            _lastPaste = EditorApplication.timeSinceStartup;
            WindowsClipboard.Read(out List<string> files, out byte[] png);
            if (files.Count > 0) Attach(files.Select(f => (Func<JObject>)(() => ChatAttachments.FromFile(f))));
            else if (png != null) Attach(new Func<JObject>[] { () => ChatAttachments.FromPicture(png, "Pasted picture.png") });
            else Note("That couldn't be pasted. Save it as a file, then drop it here.");
        }

        public void Note(string text)
        {
            _note.Clear();
            if (!string.IsNullOrEmpty(text)) _note.Add(Text(text, "bad wrap"));
            Refresh();
        }

        public void Refresh()
        {
            bool busy = _model.Busy, has = _field.value.Trim().Length > 0 || Attachments.Count > 0;
            _placeholder.text = busy ? _model.Ai + " is working" : "Describe what you want to make or fix";
            _placeholder.style.display = _field.value.Length == 0 ? DisplayStyle.Flex : DisplayStyle.None;

            ChatMenus.ModeInfo mode = ChatMenus.Modes.First(m => m.Id == _model.Mode || m.Id == "ask" && _model.Mode != "auto" && _model.Mode != "full");
            _modeText.text = mode.Name;
            _mode.tooltip = mode.Hint;
            _mode.EnableInClassList("full", mode.Id == "full");
            if (_modeIcon != mode.Icon) { _mode.RemoveAt(0); _mode.Insert(0, Icon(_modeIcon = mode.Icon)); }

            ChatModelInfo current = _model.Models.FirstOrDefault(m => m.Id == _model.Model);
            _modelText.text = current == null ? _model.Ai : ChatMenus.ShortName(current.Label);
            _effortText.text = current != null && current.Efforts.Contains(_model.Effort) ? ChatMenus.EffortName(_model.Effort) : "";

            _go.Clear();
            _go.Add(Icon(busy ? "stop" : "up"));
            _go.tooltip = busy ? "Stop" : "Send";
            _go.SetEnabled(busy || (has && _model.Phase == "ready"));

            SessionState.SetString(AttachKey, new JArray(Attachments.Select(a => a.DeepClone())).ToString(Newtonsoft.Json.Formatting.None));
            _tiles.Clear();
            foreach (JObject a in Attachments)
            {
                JObject mine = a;
                _tiles.Add(Box("tile", Icon((string)a["kind"] == "unity" ? "cube" : (string)a["kind"] == "image" ? "camera" : "file"), Text((string)a["name"], "tile-name"),
                    Button("x", null, "tile-x", () => { Attachments.Remove(mine); Refresh(); }, "Remove")));
            }
        }

        private void Go()
        {
            if (_model.Busy) { _send(new JObject { ["t"] = "stop" }); return; }
            string text = _field.value.Trim();
            if (_model.Phase != "ready" || (text.Length == 0 && Attachments.Count == 0)) return;
            var command = new JObject { ["t"] = "send", ["text"] = text, ["attachments"] = new JArray(Attachments.Select(a => a.DeepClone())), ["news"] = ChatUndo.TakeNews() };
            Attachments.Clear();
            _field.value = "";
            Note(null);
            _send(command);
        }

        private void OnKey(KeyDownEvent e)
        {
            if (e.keyCode == KeyCode.V && e.actionKey && !e.altKey && WindowsClipboard.HasAttachment()) { Swallow(e); Paste(); return; }
            // Unity sends Enter twice: once as a key and once as the character it types. Both must be caught.
            bool key = e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter, newline = e.character == '\n' || e.character == '\r';
            if (key && !e.shiftKey && Input.compositionString.Length == 0)
            {
                _swallowNewline = true;
                Swallow(e);
                if (!_model.Busy) Go(); // Enter never stops a reply by accident
            }
            else if (newline && !e.shiftKey && _swallowNewline) { _swallowNewline = false; Swallow(e); }
        }

        private void Swallow(KeyDownEvent e)
        {
            e.StopImmediatePropagation();
#if UNITY_2023_2_OR_NEWER
            focusController?.IgnoreEvent(e);
#else
            e.PreventDefault();
#endif
        }
    }
}
