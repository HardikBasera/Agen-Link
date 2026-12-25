using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace AgenLink.Chat
{
    /// <summary>One thing in the conversation: a message, a step, an approval card, and so on.</summary>
    internal sealed class ChatItem
    {
        public JObject Data;
        public string Id => (string)Data["id"] ?? "";
        public string Kind => (string)Data["kind"] ?? "";
        public string Str(string key) => (string)Data[key] ?? "";
        public int Int(string key) => (int?)Data[key] ?? 0;
        public IEnumerable<JObject> List(string key) => (Data[key] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>();
    }

    internal sealed class ChatModelInfo
    {
        public string Id, Label, Description;
        public string[] Efforts = Array.Empty<string>();
    }

    /// <summary>
    /// What the chat helper says is true right now. The helper owns the conversation; this is a copy that is
    /// rebuilt from a snapshot after every script recompile, so nothing here needs to be serialized.
    /// </summary>
    internal sealed class ChatModel
    {
        public readonly List<ChatItem> Items = new List<ChatItem>();
        public readonly List<ChatModelInfo> Models = new List<ChatModelInfo>();
        public string Phase = "offline", Error = "", Title = "", Model = "default", Effort = "", Mode = "ask";
        public string Email = "", Plan = "", LoginUrl = "", Unity = "";
        /// <summary>The AI's own id for this conversation, so a new helper can continue it.</summary>
        public string Conversation = "";
        /// <summary>Why the list was emptied just now, in the helper's word: "new" for New chat, "account" for signing in or out, "" when it doesn't say. Null for a snapshot or a switch.</summary>
        public string Cleared;
        /// <summary>The AI lost this conversation: the messages stay on screen, but it starts without them.</summary>
        public bool Lost;

        /// <summary>What to call the AI. The helper says which one it is running; before that, the one chosen.</summary>
        public string Ai => Cli.CliRegistry.Find(CliId)?.ChatName ?? "Claude";
        public string CliId { get => _cli.Length > 0 ? _cli : BridgeSettings.ChatCli; private set => _cli = value; }
        private string _cli = "";

        /// <summary>Another AI was picked: forget the old one's conversation, account and models.</summary>
        public void Clear()
        {
            Items.Clear(); Models.Clear();
            _cli = Error = Title = Email = Plan = LoginUrl = Unity = Conversation = "";
            Cleared = null; Lost = false;
            Reset?.Invoke();
        }

        public bool Busy => Phase == "working" || Phase == "waiting";

        /// <summary>The whole conversation must be redrawn.</summary>
        public Action Reset;
        /// <summary>An item is new or different. Streaming text reports through here too.</summary>
        public Action<ChatItem, bool> ItemChanged;
        public Action SessionChanged;
        /// <summary>A message could not be sent: reason, then the original command so the draft can be put back.</summary>
        public Action<string, JObject> Rejected;

        public void Apply(string json)
        {
            JObject e;
            try { e = Parse(json); } catch { return; }
            switch ((string)e["t"])
            {
                case "snapshot":
                    Items.Clear();
                    foreach (JObject o in (e["items"] as JArray ?? new JArray()).OfType<JObject>()) Items.Add(new ChatItem { Data = o });
                    ReadSession(e["session"] as JObject);
                    Cleared = null; Lost = (bool?)e["lost"] == true || (bool?)e["session"]?["lost"] == true;
                    Reset?.Invoke();
                    break;
                case "clear":
                    Items.Clear();
                    Cleared = (string)e["why"] ?? ""; Lost = false;
                    Reset?.Invoke();
                    break;
                case "session":
                    ReadSession(e["session"] as JObject);
                    break;
                case "item":
                    if (!(e["item"] is JObject data)) return;
                    ChatItem item = Find((string)data["id"]);
                    bool isNew = item == null;
                    if (isNew) Items.Add(item = new ChatItem());
                    item.Data = data;
                    ItemChanged?.Invoke(item, isNew);
                    break;
                case "delta":
                    ChatItem text = Find((string)e["id"]);
                    if (text == null) return;
                    text.Data["text"] = text.Str("text") + (string)e["text"];
                    ItemChanged?.Invoke(text, false);
                    break;
                case "rejected":
                    Rejected?.Invoke((string)e["message"], e);
                    break;
            }
        }

        /// <summary>Reads JSON without turning words that look like a date into dates.</summary>
        internal static JObject Parse(string json)
        {
            using (var reader = new Newtonsoft.Json.JsonTextReader(new System.IO.StringReader(json)) { DateParseHandling = Newtonsoft.Json.DateParseHandling.None })
                return JObject.Load(reader);
        }

        private ChatItem Find(string id)
        {
            for (int i = Items.Count - 1; i >= 0; i--) if (Items[i].Id == id) return Items[i]; // newest change most
            return null;
        }

        private void ReadSession(JObject s)
        {
            if (s == null) return;
            string S(JToken t) => t == null || t.Type == JTokenType.Null ? "" : (string)t;
            Phase = S(s["phase"]); Error = S(s["error"]); Title = S(s["title"]); Unity = S(s["unity"]);
            CliId = S(s["cli"]); Conversation = S(s["conversation"]);
            Model = S(s["model"]); Effort = S(s["effort"]); Mode = S(s["mode"]);
            Email = S(s["account"]?["email"]); Plan = S(s["account"]?["plan"]);
            LoginUrl = s["login"] is JObject login ? S(login["url"]) : "";
            Models.Clear();
            foreach (JObject m in (s["models"] as JArray ?? new JArray()).OfType<JObject>())
                Models.Add(new ChatModelInfo
                {
                    Id = S(m["id"]), Label = S(m["label"]), Description = S(m["description"]),
                    Efforts = (m["efforts"] as JArray)?.Select(x => (string)x).ToArray() ?? Array.Empty<string>(),
                });
            SessionChanged?.Invoke();
        }
    }
}
