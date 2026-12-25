using System;
using System.Collections.Generic;
using System.Linq;
using AgenLink.Handover;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine.UIElements;
using static AgenLink.Chat.ChatUi;

namespace AgenLink.Chat
{
    /// <summary>The three pop-up menus: approvals, model and effort, and account.</summary>
    internal static class ChatMenus
    {
        internal sealed class ModeInfo { public string Id, Icon, Name, Hint; }

        public static readonly ModeInfo[] Modes =
        {
            new ModeInfo { Id = "ask", Icon = "hand", Name = "Ask for approval", Hint = "Asks before editing files, deleting objects or running commands" },
            new ModeInfo { Id = "auto", Icon = "shield", Name = "Approve for me", Hint = "Only asks when an action looks risky" },
            new ModeInfo { Id = "full", Icon = "warn", Name = "Full access", Hint = "Never asks. Can change any file on your computer" },
        };
        private const string ConfirmedKey = "AgenLink.Chat.FullConfirmed";

        public static string EffortName(string id) => id == "xhigh" ? "Extra high" : string.IsNullOrEmpty(id) ? "" : char.ToUpperInvariant(id[0]) + id.Substring(1);

        /// <summary>"Default (recommended)" is too long for the button.</summary>
        public static string ShortName(string label) { int p = label.IndexOf(" (", StringComparison.Ordinal); return p > 0 ? label.Substring(0, p) : label; }

        private static Button Option(string icon, string name, string hint, bool on, Action pick, string classes = "")
        {
            Button b = Button(icon, null, "opt " + classes, pick);
            b.Add(Box("opt-text", Text(name, "wrap"), string.IsNullOrEmpty(hint) ? null : Text(hint, "hint wrap")));
            if (on) b.Add(Icon("check"));
            return b;
        }

        public static void FillAdd(VisualElement menu, string ai, Action<System.Collections.Generic.IEnumerable<Func<JObject>>> attach, Action close)
        {
            menu.Add(Option("file", "Files or pictures", "You can also paste them or drop them on the chat", false, () =>
            {
                close();
                string path = EditorUtility.OpenFilePanel("Add to your message", "", "");
                if (path.Length > 0) attach(new Func<JObject>[] { () => ChatAttachments.FromFile(path) });
            }));
            menu.Add(Option("camera", "Picture of the Scene view", "So " + ai + " sees what you see", false, () => { close(); attach(new Func<JObject>[] { ChatAttachments.FromSceneView }); }));
            UnityEngine.Object[] picked = Selection.objects;
            Button selected = Option("cube", "What's selected in Unity", picked.Length == 0 ? "Nothing is selected" : picked.Length == 1 ? picked[0].name : picked.Length + " things", false,
                () => { close(); attach(picked.Select(o => (Func<JObject>)(() => ChatAttachments.FromObject(o)))); });
            selected.SetEnabled(picked.Length > 0);
            menu.Add(selected);
        }

        public static void FillMode(VisualElement menu, ChatModel model, Action<JObject> send, Action close)
        {
            void Pick(string id)
            {
                BridgeSettings.ChatMode = id; // Full access is stored as Ask, so it never survives a restart
                send(new JObject { ["t"] = "setMode", ["mode"] = id });
                close();
            }
            menu.Add(Text("When should " + model.Ai + " check with you?", "menu-head"));
            foreach (ModeInfo m in Modes)
                menu.Add(Option(m.Icon, m.Name, m.Hint, model.Mode == m.Id, () =>
                {
                    if (m.Id != "full" || EditorPrefs.GetBool(ConfirmedKey, false)) { Pick(m.Id); return; }
                    menu.Clear();
                    menu.Add(Text("Turn on full access?", "card-title"));
                    menu.Add(Text(model.Ai + " will be able to change or delete any file on your computer and run commands without asking. It turns off again when you restart Unity.", "card-detail wrap"));
                    menu.Add(Box("buttons", Button(null, "Turn on", "btn", () => { EditorPrefs.SetBool(ConfirmedKey, true); Pick("full"); }), Button(null, "Cancel", "btn primary", close)));
                }, m.Id == "full" ? "full" : ""));
        }

        /// <summary>The three AIs. A conversation can't move between them; what was done does (<see cref="ChatRecord"/>).</summary>
        public static void FillAi(VisualElement menu, ChatModel model, Action<string> pick)
        {
            VisualElement row = Box("ai-row");
            foreach (string id in new[] { "claude", "codex", "antigravity" })
            {
                Button b = Button(null, Cli.CliRegistry.Find(id).ChatName, id == model.CliId ? "btn ai on" : "btn ai", () => pick(id));
                b.Insert(0, Box("ai-dot dot-" + id));
                b.SetEnabled(id == model.CliId || !model.Busy);
                row.Add(b);
            }
            menu.Add(row);
            List<string> kept = ChatRecord.Kept(model.CliId);
            menu.Add(Text(model.Busy ? "Stop the reply to switch AI"
                : model.Items.Any(i => i.Kind == "user") && HandoverHost.On ? HandoverSays.MenuHint(model.Ai)
                : kept.Count > 0 ? HandoverSays.ComesBack(HandoverHost.Join(kept), kept.Count > 1) : "Switching AI starts a new chat", "hint wrap ai-hint"));
        }

        public static void FillModel(VisualElement menu, ChatModel model, Action<JObject> send, Action refill)
        {
            ChatModelInfo current = model.Models.FirstOrDefault(m => m.Id == model.Model);
            if (model.Models.Count == 0) { menu.Add(Text("Models appear once " + model.Ai + " is connected.", "card-detail wrap")); return; }
            if (current != null && current.Efforts.Length > 1)
            {
                string[] efforts = current.Efforts;
                int at = Math.Max(0, Array.IndexOf(efforts, model.Effort.Length > 0 ? model.Effort : "high"));
                Label name = Text(EffortName(efforts[at]), "effort");
                var slider = new SliderInt(0, efforts.Length - 1) { value = at };
                slider.AddToClassList("effort-slider");
                slider.RegisterValueChangedCallback(e =>
                {
                    string id = efforts[e.newValue];
                    name.text = EffortName(id);
                    BridgeSettings.ChatEffort = id;
                    send(new JObject { ["t"] = "setEffort", ["effort"] = id });
                });
                menu.Add(Box("effort-head", Text("Effort"), name));
                menu.Add(slider);
                menu.Add(Box("effort-ends", Text("Faster", "hint"), Text("Smarter", "hint")));
            }
            menu.Add(Text("Model", "menu-head"));
            foreach (ChatModelInfo m in model.Models)
                menu.Add(Option(null, m.Label, m.Description, m.Id == model.Model, () =>
                {
                    BridgeSettings.ChatModel = m.Id;
                    send(new JObject { ["t"] = "setModel", ["model"] = m.Id });
                    refill();
                }));
        }

        public static void FillAccount(VisualElement menu, ChatModel model, Action<JObject> send, Action close)
        {
            menu.Add(Text(model.Email.Length > 0 ? model.Email : model.CliId == "antigravity" ? "Signed in with Google" : "Signed in", "account-mail wrap"));
            if (model.Plan.Length > 0) menu.Add(Text(model.CliId == "antigravity" ? model.Plan : model.Ai + " " + EffortName(model.Plan) + " plan", "hint account-plan"));
            Button change = Option("person", "Switch account", model.Busy ? "Stop the reply first" : "Sign in with a different account. Starts a new chat", false, () => { send(new JObject { ["t"] = "signIn" }); close(); });
            change.SetEnabled(!model.Busy);
            menu.Add(change);
            menu.Add(Option("right", "Sign out", Cli.CliRegistry.Find(model.CliId)?.SignOutNote ?? "", false, () =>
            {
                menu.Clear();
                menu.Add(Text("Sign out of " + model.Ai + "?", "card-title"));
                menu.Add(Text("This chat will close. Your scene and files stay as they are.", "card-detail wrap"));
                menu.Add(Box("buttons", Button(null, "Sign out", "btn", () => { send(new JObject { ["t"] = "signOut" }); close(); }), Button(null, "Cancel", "btn primary", close)));
            }));
        }
    }
}
