using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using AgenLink.Handover;
using static AgenLink.Chat.ChatUi;

namespace AgenLink.Chat
{
    /// <summary>The scrolling conversation. Each item has one row, and only the row that changed is rebuilt.</summary>
    internal sealed class ChatThread : ScrollView
    {
        private readonly ChatModel _model;
        private readonly Action<JObject> _send;
        private readonly Action<string> _suggest, _switch;
        private readonly Func<HandoverMessage> _waiting;
        private readonly Dictionary<string, VisualElement> _rows = new Dictionary<string, VisualElement>();
        private readonly HashSet<string> _showCode = new HashSet<string>(), _opened = new HashSet<string>();
        private readonly VisualElement _col;
        private bool _details;
        private ChatItem _late;
        private string _lastAsked = "";   // what the empty page says about it now

        /// <param name="waiting">What the next message tells the AI about earlier work.</param>
        /// <param name="switchAi">Goes on with another AI, as its button in the menu does.</param>
        public ChatThread(ChatModel model, Action<JObject> send, Action<string> suggest, Func<HandoverMessage> waiting = null, Action<string> switchAi = null) : base(ScrollViewMode.Vertical)
        {
            _model = model; _send = send; _suggest = suggest; _waiting = waiting ?? (() => HandoverMessage.Nothing); _switch = switchAi ?? (id => { });
            AddToClassList("thread");
            Add(_col = Box("col"));
        }

        public void Rebuild()
        {
            _late = null;
            _col.Clear();
            _rows.Clear();
            EnableInClassList("empty", _model.Items.Count == 0);
            if (_model.Items.Count == 0) { DrawEmpty(); return; }
            foreach (ChatItem i in _model.Items) Place(i);
            foreach (ChatItem i in _model.Items) if (i.Kind == "turn") FinishTurn();
            ToEnd();
        }

        /// <summary>
        /// Something else may wait for the next message now. The empty page is drawn again only then: a button that is replaced under the
        /// mouse loses its click.
        /// </summary>
        public void RefreshEmpty()
        {
            if (_model.Items.Count == 0 && LastAsked() != _lastAsked) Rebuild();
        }

        private string LastAsked()
        {
            HandoverMessage waiting = _waiting();
            return waiting.Waiting && waiting.LastAsked.Length > 0 ? HandoverSays.LastAsked(waiting.LastAi, waiting.LastAsked) : "";
        }

        public void Changed(ChatItem item, bool isNew)
        {
            if (isNew && _model.Items.Count == 1) { Rebuild(); return; }
            if (isNew && item.Kind == "user") foreach (ChatItem i in _model.Items) if (IsLimit(i)) Place(i);   // its offer to go on elsewhere is over
            // A long reply is laid out again for every few words that arrive, so the longer it is, the less often.
            if (!isNew && item.Kind == "text" && item.Str("text").Length > 3000 && _model.Busy)
            {
                if (_late == null) schedule.Execute(() => { ChatItem l = _late; _late = null; if (l != null) Draw(l); }).ExecuteLater(250);
                else if (_late != item) Draw(_late);
                _late = item;
                return;
            }
            Draw(item);
        }

        private void Draw(ChatItem item)
        {
            bool atEnd = AtEnd || item.Kind == "user";
            Place(item);
            if (item.Kind == "turn") FinishTurn();
            if (atEnd) ToEnd();
        }

        public void RefreshChanges() { foreach (ChatItem i in _model.Items) if (i.Kind == "changes") Place(i); }

        private float _place;
        private bool _wasAtEnd;

        /// <summary>Another tab is about to cover the chat. While it is hidden, a scroll view forgets where it stood.</summary>
        public void KeepPlace() { _place = verticalScroller.value; _wasAtEnd = AtEnd; }

        /// <summary>The chat is shown again.</summary>
        public void BackToPlace() { if (_wasAtEnd) ToEnd(); else Soon(() => verticalScroller.value = _place); }

        private bool AtEnd => verticalScroller.value >= verticalScroller.highValue - 40;
        private void ToEnd() => Soon(End);
        private void End() => verticalScroller.value = verticalScroller.highValue;

        // Twice and one after the other, because new text is only measured on the next layout pass.
        private void Soon(Action scroll) => schedule.Execute(() => { scroll(); schedule.Execute(scroll).ExecuteLater(70); }).ExecuteLater(20);

        private void Place(ChatItem item)
        {
            if (!_rows.TryGetValue(item.Id, out VisualElement row))
            {
                _rows[item.Id] = row = new VisualElement();
                if (item.Kind == "step")
                {
                    VisualElement group = _col.childCount > 0 ? _col[_col.childCount - 1] : null;
                    if (group == null || !group.ClassListContains("steps")) _col.Add(group = NewGroup(item.Id));
                    group[1].Add(row);
                }
                else
                {
                    // Something came after these steps, so they are done unless it is the question they are waiting on.
                    if (item.Kind == "text" && _col.childCount > 0 && _col[_col.childCount - 1].ClassListContains("steps")) Count(_col[_col.childCount - 1]);
                    _col.Add(row);
                }
            }
            row.Clear();
            switch (item.Kind)
            {
                case "user": DrawUser(row, item); break;
                case "text": DrawText(row, item); break;
                case "step": DrawStep(row, item); break;
                case "ask": DrawAsk(row, item); break;
                case "question": DrawQuestion(row, item); break;
                case "changes": DrawChanges(row, item); break;
                case "handover": DrawHandover(row, item); break;
                case "turn":
                    if (item.Str("status") != "ok") row.Add(Selectable(item.Str("message"), item.Str("status") == "error" ? "notice bad" : "notice"));
                    if (IsLimit(item) && _model.Items[_model.Items.Count - 1] == item) DrawGoOnWith(row);
                    break;
            }
        }

        private static bool IsLimit(ChatItem i) => i.Kind == "turn" && i.Str("why") == "limit";

        /// <summary>Under a reached limit: the other AIs that are installed.</summary>
        private void DrawGoOnWith(VisualElement row)
        {
            VisualElement buttons = Box("buttons");
            foreach (Cli.CliProvider p in Cli.CliRegistry.All)
            {
                Setup.Program? program = ChatUpdate.ProgramOf(p.Id);
                if (p.Id == _model.CliId || program == null || Setup.SetupState.Has(program.Value) != true) continue;
                string id = p.Id;
                buttons.Add(Button(null, HandoverSays.GoOnWith(p.ChatName), "btn", () => _switch(id)));
            }
            if (buttons.childCount > 0) row.Add(buttons);
        }

        /// <summary>"ChatGPT got a short summary of your work with Claude." with a way to read it.</summary>
        private void DrawHandover(VisualElement row, ChatItem i)
        {
            bool show = _showCode.Contains(i.Id);
            row.Add(Box("handover-line", Text(HandoverSays.Got(_model.Ai, i.Str("from")), "hint wrap handover-text"),
                Button(null, show ? HandoverSays.Hide : HandoverSays.SeeIt, "link", () => { if (!_showCode.Remove(i.Id)) _showCode.Add(i.Id); Changed(i, false); })));
            if (show) row.Add(HandoverLine.DetailsOf(_model.Ai, i.Str("text"), true));
        }

        // ---- steps ----
        private VisualElement NewGroup(string id)
        {
            VisualElement group = Box("steps");
            var head = Button("down", "Working", "steps-head", () =>
            {
                bool show = group[1].style.display == DisplayStyle.None;
                if (show) _opened.Add(id); else _opened.Remove(id);
                Fold(group, show);
            });
            group.userData = id;
            group.Add(head);
            group.Add(Box("steps-list"));
            return group;
        }

        private static void Fold(VisualElement group, bool show)
        {
            group[1].style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
            var head = (Button)group[0];
            head.RemoveAt(0);
            head.Insert(0, Icon(show ? "down" : "right"));
        }

        private static void Count(VisualElement group)
        {
            int n = group[1].childCount;
            group.Q<Label>(className: "b-text").text = n == 1 ? "1 step" : n + " steps";
        }

        private void FinishTurn()
        {
            foreach (VisualElement g in _col.Children().Where(c => c.ClassListContains("steps")))
            {
                Count(g);
                Fold(g, _details || _opened.Contains((string)g.userData));
            }
        }

        private void DrawStep(VisualElement row, ChatItem i)
        {
            row.AddToClassList("step");
            string status = i.Str("status");
            row.EnableInClassList("running", status == "run");
            row.Add(Text(i.Str("label") + (status == "fail" ? " (didn't work)" : ""), status == "fail" ? "bad" : ""));
            if (_details) row.Add(Text(i.Str("tool").Replace("mcp__agenlink__", ""), "tool"));
        }

        // ---- messages ----
        private static void DrawUser(VisualElement row, ChatItem i)
        {
            VisualElement bubble = Box("me");
            if (i.Str("text").Length > 0) bubble.Add(Selectable(i.Str("text"), "wrap"));
            VisualElement tiles = Box("tiles");
            foreach (JObject a in i.List("attachments")) tiles.Add(Box("tile", Icon((string)a["kind"] == "unity" ? "cube" : (string)a["kind"] == "image" ? "camera" : "file"), Text((string)a["name"], "tile-name")));
            if (tiles.childCount > 0) bubble.Add(tiles);
            row.AddToClassList("me-row");
            row.Add(bubble);
        }

        private static void DrawText(VisualElement row, ChatItem i)
        {
            string source = i.Str("text");
            row.AddToClassList("say");
            foreach (ChatMarkdown.Block b in ChatMarkdown.Parse(source))
            {
                switch (b.Kind)
                {
                    case ChatMarkdown.Kind.Code:
                        row.Add(Box("code", Box("code-bar", Text(b.Tag, "hint"), CopyButton(b.Text)), Selectable(b.Text, "code-text")));
                        break;
                    case ChatMarkdown.Kind.Table:
                        VisualElement table = Box("table");
                        for (int r = 0; r < b.Rows.Count; r++)
                        {
                            VisualElement tr = Box(r == 0 ? "tr th" : "tr");
                            foreach (string cell in b.Rows[r]) tr.Add(Selectable(cell, "td wrap", true));
                            table.Add(tr);
                        }
                        row.Add(table);
                        break;
                    case ChatMarkdown.Kind.Rule: row.Add(Box("rule")); break;
                    case ChatMarkdown.Kind.Bullet:
                    case ChatMarkdown.Kind.Number:
                        VisualElement li = Box("li", Text(b.Kind == ChatMarkdown.Kind.Number ? b.Tag : "•", "li-mark"), Selectable(b.Text, "li-text wrap", true));
                        li.style.marginLeft = b.Indent * 16;
                        row.Add(li);
                        break;
                    default: row.Add(Selectable(b.Text, b.Kind == ChatMarkdown.Kind.Heading ? "heading wrap" : "para wrap", true)); break;
                }
            }
            if (source.Length > 0) row.Add(CopyButton(source));
        }

        private static Button CopyButton(string text)
        {
            Button b = null;
            b = Button("copy", "Copy", "copy", () =>
            {
                EditorGUIUtility.systemCopyBuffer = text;
                Label l = b.Q<Label>();
                l.text = "Copied";
                b.schedule.Execute(() => l.text = "Copy").ExecuteLater(1500);
            });
            return b;
        }

        // ---- cards ----
        private void DrawAsk(VisualElement row, ChatItem i)
        {
            string status = i.Str("status"), title = i.Str("title").TrimEnd('?');
            row.EnableInClassList("card-ask", status == "open");
            if (status != "open") { row.Add(Text((status == "allowed" ? "You allowed: " : "Not allowed: ") + title, "hint")); return; }
            string detail = i.Str("detail");
            row.Add(Text(i.Str("title"), "card-title wrap"));
            row.Add(Selectable(detail.Length > 0 && char.IsLower(detail[0]) ? _model.Ai + " " + detail : detail, "card-detail wrap"));
            string code = i.Str("code");
            // A command is the whole point of the question, so it is never hidden behind a click.
            bool show = _showCode.Contains(i.Id) || (code.Length > 0 && code.IndexOf('\n') < 0);
            if (show && code.Length > 0)
            {
                var scroll = new ScrollView(ScrollViewMode.Vertical);
                scroll.AddToClassList("card-code");
                scroll.Add(Selectable(code, "code-text"));
                row.Add(scroll);
            }
            void Answer(bool allow, bool forChat) => _send(new JObject { ["t"] = "answer", ["id"] = i.Id, ["allow"] = allow, ["forChat"] = forChat });
            VisualElement buttons = Box("buttons",
                Button(null, "Allow", "btn primary", () => Answer(true, false)),
                Button(null, "Allow for this chat", "btn", () => Answer(true, true)),
                Button(null, "Don't allow", "btn", () => Answer(false, false)));
            if (code.IndexOf('\n') >= 0) buttons.Add(Button(null, show ? "Hide details" : "Show details", "btn quiet", () => { if (!_showCode.Remove(i.Id)) _showCode.Add(i.Id); Changed(i, false); }));
            row.Add(buttons);
        }

        private void DrawQuestion(VisualElement row, ChatItem i)
        {
            bool open = i.Str("status") == "open";
            row.EnableInClassList("card-ask", open);
            var answers = i.Data["answers"] as JObject;
            List<JObject> questions = i.List("questions").ToList();
            if (!open)
            {
                foreach (JObject q in questions) row.Add(Text((string)q["question"] + " " + ((string)answers?[(string)q["question"]] ?? "(not answered)"), "hint wrap"));
                return;
            }
            var picked = new Dictionary<string, List<string>>();
            Button done = null;
            void Finish()
            {
                var a = new JObject();
                foreach (KeyValuePair<string, List<string>> p in picked) a[p.Key] = string.Join(", ", p.Value);
                _send(new JObject { ["t"] = "reply", ["id"] = i.Id, ["answers"] = a });
            }
            bool oneClick = questions.Count == 1 && (bool?)questions[0]["multiSelect"] != true;
            foreach (JObject q in questions)
            {
                string name = (string)q["question"];
                bool many = (bool?)q["multiSelect"] == true;
                row.Add(Text(name, "card-title wrap"));
                var group = new List<Button>();
                foreach (JObject o in (q["options"] as JArray ?? new JArray()).OfType<JObject>())
                {
                    string label = (string)o["label"];
                    Button b = null;
                    b = Button(null, null, "choice", () =>
                    {
                        if (!picked.TryGetValue(name, out List<string> set)) picked[name] = set = new List<string>();
                        if (!many) { set.Clear(); group.ForEach(x => x.RemoveFromClassList("on")); }
                        bool on = !set.Remove(label);
                        if (on) set.Add(label);
                        b.EnableInClassList("on", on);
                        if (set.Count == 0) picked.Remove(name);
                        done?.SetEnabled(picked.Count == questions.Count);
                        if (oneClick) Finish();
                    });
                    b.Add(Text(label, "choice-name wrap"));
                    if (!string.IsNullOrEmpty((string)o["description"])) b.Add(Text((string)o["description"], "hint wrap"));
                    group.Add(b);
                    row.Add(b);
                }
            }
            if (oneClick) return;
            row.Add(Box("buttons", done = Button(null, "Send answers", "btn primary", Finish)));
            done.SetEnabled(false);
        }

        private void DrawChanges(VisualElement row, ChatItem i)
        {
            row.AddToClassList("card");
            string turn = i.Str("turn");
            if (ChatUndo.WasUndone(turn))
            {
                row.Add(Text("Scene changes undone", "card-title"));
                row.Add(Text(i.List("files").Any() ? "Files were kept. Ctrl+Y brings the scene changes back." : "Ctrl+Y brings them back.", "hint wrap"));
                return;
            }
            row.Add(Text("What changed", "card-title"));
            IEnumerable<(string verb, VisualElement chip)> all = i.List("objects").Select(o => ((string)o["verb"], ObjectChip(o))).Concat(i.List("files").Select(f => ((string)f["verb"], FileChip(f))));
            foreach (IGrouping<string, (string verb, VisualElement chip)> g in all.GroupBy(x => x.verb))
            {
                VisualElement line = Box("change", Text(g.Key, "hint verb"));
                foreach ((string verb, VisualElement chip) x in g.Take(12)) line.Add(x.chip);
                if (g.Count() > 12) line.Add(Text("and " + (g.Count() - 12) + " more", "hint"));
                row.Add(line);
            }
            Button undo = null;
            if (ChatUndo.Offers(turn))
            {
                undo = Button("undo", "Undo scene changes", "btn", ChatUndo.Run);
                undo.SetEnabled(ChatUndo.Ready);
                if (!ChatUndo.Ready) row.Add(Text(ChatUndo.Blocked.Length > 0 ? ChatUndo.Blocked : "Stop the game to undo these changes.", "hint wrap"));
            }
            row.Add(Box("buttons", undo, Button(null, _details ? "Hide technical details" : "Show technical details", "btn quiet", () => { _details = !_details; Rebuild(); })));
        }

        private static VisualElement ObjectChip(JObject o)
        {
            int id = (int?)o["id"] ?? 0;
            string name = (string)o["name"] ?? "";
            GameObject go = Find(id, name);
            if (go != null && name.StartsWith("#")) name = go.name;
            if ((string)o["verb"] == "Removed") return Text(name, "chip gone");
            return Button("cube", name.StartsWith("#") ? "an object" : name, "chip", () =>
            {
                GameObject now = Find(id, name);
                if (now == null) return;
                Selection.activeGameObject = now;
                EditorGUIUtility.PingObject(now);
            }, "Select in the scene");
        }

        private static GameObject Find(int id, string name)
        {
            try { return Ops.ObjectResolver.ResolveGameObject(id != 0 ? id.ToString() : name); } catch { return null; }
        }

        private static VisualElement FileChip(JObject f)
        {
            string path = ((string)f["path"] ?? "").Replace('\\', '/'), root = ConfigBuilder.ProjectRoot().Replace('\\', '/').TrimEnd('/') + "/";
            if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) path = path.Substring(root.Length);
            if ((string)f["verb"] == "Removed") return Text(Path.GetFileName(path), "chip gone");
            return Button("file", Path.GetFileName(path), "chip", () =>
            {
                var asset = AssetDatabase.LoadMainAssetAtPath(path);
                if (asset != null) { EditorGUIUtility.PingObject(asset); AssetDatabase.OpenAsset(asset); }
                else EditorUtility.RevealInFinder(path);
            }, path);
        }

        private void DrawEmpty()
        {
            Label title = Text("What do you want to make?", "empty-title wrap");
            _col.Add(title);
            _col.Add(Text("Describe it in your own words. " + _model.Ai + " can see your open scene.", "empty-sub wrap"));
            _lastAsked = LastAsked();
            if (_lastAsked.Length > 0)
            {
                _col.Add(Text(_lastAsked, "last-asked wrap"));
                _col.Add(Button("right", HandoverSays.GoOn, "suggest", () => _suggest(HandoverSays.GoOnWords)));
                return;
            }
            foreach ((string icon, string text) in new[]
                     {
                         ("cube", "Build a cannon that knocks over a tower of blocks"), ("eye", "Explain what's in this scene"),
                         ("warn", "Fix the errors in my Console"), ("speed", "Find what's slowing my game down"),
                     })
                _col.Add(Button(icon, text, "suggest", () => _suggest(text)));
        }
    }
}
