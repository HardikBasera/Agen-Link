using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AgenLink.Chat;
using AgenLink.Cli;
using AgenLink.UserMemory;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AgenLink.Handover
{
    /// <summary>
    /// The Chat's part of the handover: keeps the record of the conversation on screen, knows what this conversation is to be told
    /// next, and keeps the chats of the other AIs of this Editor session, so that going back brings them back. No drawing here.
    /// </summary>
    internal sealed class ChatRecord
    {
        // SessionState, because a reply that writes a script recompiles this class away. Memory of the Editor, never a file.
        private const string SeenKey = "AgenLink.Handover.Seen", SentKey = "AgenLink.Handover.Sent", NewKey = "AgenLink.Handover.NewChat", AfterAllKey = "AgenLink.Handover.AfterAll", StoppedKey = "AgenLink.Handover.Stopped", KeptKey = "AgenLink.Chat.Kept.";
        private const int MostKept = 8 * 1024 * 1024;

        private readonly ChatModel _model;
        private Dictionary<string, DateTime> _seen; // user item id -> when it was seen first, so that a deleted record isn't written again
        private string _mine;       // the conversation this window shows and keeps the record of; null when another window has taken it over

        /// <summary>What the next message will carry; empty when nothing waits.</summary>
        public HandoverMessage Message { get; private set; } = HandoverMessage.Nothing;
        /// <summary>What the user left out, while nothing new waits.</summary>
        public HandoverMessage Left { get; private set; } = HandoverMessage.Nothing;
        /// <summary>The last message was accepted, but the summary didn't arrive with it. It waits for the next one.</summary>
        public bool Failed { get; private set; }
        /// <summary>Called after every <see cref="Look"/>.</summary>
        public Action Redraw;

        public ChatRecord(ChatModel model) { _model = model; }

        private static Work Now => HandoverHost.Current(Work.Chat);
        private static bool HasMessages(ChatModel model) => model.Items.Any(i => i.Kind == "user");

        // ---- what happens in the chat ----

        /// <summary>The list on screen was replaced: a snapshot, New chat, signing in, or the switch to another AI.</summary>
        public void Opened()
        {
            bool messages = HasMessages(_model);
            // Only another account clears a chat that the user didn't close. A helper from before an update gives no reason at all.
            if (!messages && (SessionState.GetString(NewKey, "").Length > 0 || (_model.Cleared != null && _model.Cleared != "account")))
            {
                HandoverHost.DrawLine();
                ForgetWords(true);
            }
            else if (_model.Cleared != null) SessionState.EraseString(KeptKey + _model.CliId);
            if (!messages) SessionState.EraseString(NewKey);

            Work work = Now;
            // An empty list is a new conversation, unless it was empty before: after a recompile, or before the first message.
            bool begin = work == null || work.Ai != _model.CliId || _model.Cleared != null || _model.Lost || (!messages && Seen.Count > 0);
            if (begin)
            {
                if (!messages) Seen = new Dictionary<string, DateTime>();
                WorkTurn last = work?.Turns.LastOrDefault();
                if (last != null && last.End == TurnEnd.Running)
                {
                    last.End = TurnEnd.CutOff;   // nothing works on it any more
                    last.EndNote = "the chat was closed";
                    HandoverHost.Save(work);
                }
                Work next = Begin();
                if (_model.Lost)
                {
                    Sent = null;   // what arrived went with the lost conversation
                    // The same chat is still on screen, so what the user left out of it stays left out.
                    if (work != null && work.Id != AfterAll) { next.LeftOutFrom = work.LeftOutFrom; next.LeftOutTo = work.LeftOutTo; }
                }
                Failed = false;
            }
            _mine = Now.Id;
            if (messages) Save();
            LookForDelivery();
            Look();
        }

        /// <summary>
        /// A new conversation, or a new record for the chat on screen. What was said in it before stays out: it gets no time instead of an old
        /// one, because a clock that was put back can be earlier than that.
        /// </summary>
        private Work Begin()
        {
            Seen = Seen.Keys.ToDictionary(id => id, id => default(DateTime));
            Work work = HandoverHost.Begin(_model.CliId, Work.Chat);
            _mine = work.Id;
            return work;
        }

        /// <summary>
        /// The user clicked New chat. Remembered until the chat is empty: scripts can recompile before the helper answers, or the user goes
        /// on to another AI at once.
        /// </summary>
        public void NewChat() => SessionState.SetString(NewKey, "1");

        /// <summary>A new item in the list.</summary>
        public void Item(ChatItem item)
        {
            if (item.Kind == "user") Save(true);   // accepted; the phase says so only after this
            else if (item.Kind == "handover") Delivered();
            else if (item.Kind == "turn" && item.Str("turn").Length > 0)
            {
                if (item.Str("status") == "stopped") SessionState.SetInt(StoppedKey, (int)EditorApplication.timeSinceStartup);
                Save();
                LookForDelivery();
                Look();
            }
        }

        /// <summary>A reply's scene changes were taken back, or brought back by Redo.</summary>
        public void UndoChanged()
        {
            Work work = Now;
            if (work != null && work.Turns.Any(t => !t.Undone && ChatUndo.WasUndone(t.Key))) Save();
            if (Message.Waiting) Look();   // the text can speak of it
        }

        /// <summary>
        /// Writes it into the record of the conversation the reply belongs to. That isn't always the one on screen: the user went to another
        /// AI before Redo, or the AI has lost the conversation and the list stayed.
        /// </summary>
        internal static void Mark(string id, string turn, bool undone)
        {
            Work work = HandoverHost.Find(id);
            WorkTurn reply = work?.Turns.FirstOrDefault(t => t.Key == turn);
            if (reply == null) return;
            reply.Undone = undone;
            HandoverHost.Save(work);
        }

        /// <summary>Brings the record up to date. A message that was seen while nothing is kept is not recorded later either.</summary>
        public void Save(bool running = false)
        {
            Work work = Now;
            if (work == null || work.Id != _mine || !HasMessages(_model)) return;   // an empty list may be a kept chat whose helper hasn't started yet
            if (!HandoverHost.On)
            {
                foreach (ChatItem i in _model.Items) if (i.Kind == "user") SeenAt(i.Id);
                return;
            }
            List<WorkTurn> fresh = ChatTurns.Update(work, _model.Items.Select(i => i.Data), new ChatFacts
            {
                Busy = running || _model.Busy, Time = SeenAt, Undone = ChatUndo.WasUndone, Clean = t => SecretScrubber.CleanWords(HandoverText.WithoutOurs(t)), ObjectName = ObjectName, File = FileNow,
                Now = HandoverHost.Clock(),
            });
            if (fresh.Any(t => t.Changes.Any(c => c.InScene))) work.Scene = SceneManager.GetActiveScene().name ?? "";
            HandoverHost.Save(work);
        }

        /// <summary>The connection to the helper is gone.</summary>
        /// <param name="helperAlive">It still runs: another Agen-Link window has the chat from now on, and records it.</param>
        public void Disconnected(bool helperAlive)
        {
            if (!helperAlive) { Save(); return; }   // a reply that was running is over
            _mine = null;
            _seen = null;   // the other window keeps the list from now on
        }

        // ---- telling ----

        /// <summary>What waits for this conversation, looked up again.</summary>
        public void Look()
        {
            Work work = Now;
            Message = work == null ? HandoverMessage.Nothing : HandoverHost.For(work, work.Id == AfterAll);
            if (!Message.Waiting) Failed = false;
            Left = work == null || Message.Waiting || !HandoverRules.LeftOut(work) ? HandoverMessage.Nothing : HandoverHost.For(work, true);
            Redraw?.Invoke();
        }

        /// <summary>Puts what waits into the user's message, looked up once more: something may have been done elsewhere just now.</summary>
        public void Sending(JObject command)
        {
            Work work = Now;
            HandoverMessage message = work == null ? HandoverMessage.Nothing : HandoverHost.For(work, work.Id == AfterAll);
            Sent = message.Waiting ? message : null;
            Failed = false;
            SessionState.EraseString(NewKey);   // the helper refused New chat, and the user goes on
            if (!message.Waiting) return;
            command["handover"] = new JObject { ["from"] = message.From, ["text"] = message.Text };
            HandoverHost.Guard(message);
        }

        /// <summary>The message was refused, so nothing was told.</summary>
        public void Rejected()
        {
            Sent = null;
            Look();
        }

        public void LeaveOut()
        {
            AfterAll = "";
            Failed = false;
            if (Now != null) HandoverHost.LeaveOut(Now, Message);
        }

        public void TellAfterAll()
        {
            AfterAll = Now?.Id ?? "";
            Look();
        }

        /// <summary>The conversation in which the user said "Tell it after all", until a message has carried it.</summary>
        private static string AfterAll
        {
            get => SessionState.GetString(AfterAllKey, "");
            set => SessionState.SetString(AfterAllKey, value);
        }

        private void Delivered()
        {
            Work work = Now;
            HandoverMessage sent = Sent;
            if (work == null || sent == null) return;   // a second window was faster
            Sent = null;
            AfterAll = "";
            Failed = false;
            HandoverHost.Given(work, sent);   // looks again through Changed
        }

        /// <summary>After a recompile or at the end of a reply: did the summary that was sent arrive?</summary>
        private void LookForDelivery()
        {
            if (Sent == null) return;
            int asked = _model.Items.FindLastIndex(i => i.Kind == "user");
            if (asked < 0) return;
            List<ChatItem> since = _model.Items.Skip(asked + 1).ToList();
            if (since.Any(i => i.Kind == "handover")) Delivered();
            else if (since.Any(i => i.Kind == "turn" && i.Str("turn") == _model.Items[asked].Id))
            {
                Sent = null;
                Failed = true;
            }
        }

        // ---- going to another AI and back ----

        /// <summary>Just before the chat is replaced by another AI's. Keeps it for the way back.</summary>
        public void Leave()
        {
            Save();
            Work work = Now;
            WorkTurn last = work?.Turns.LastOrDefault();
            if (last != null && last.End == TurnEnd.Stopped && EditorApplication.timeSinceStartup - SessionState.GetInt(StoppedKey, -1000) < 60)
            {
                // The menu asks to stop the reply before switching, so this stop was the switch.
                last.End = TurnEnd.CutOff;
                last.EndNote = "the user switched AI";
                HandoverHost.Save(work);
            }
            SessionState.EraseInt(StoppedKey);
            Sent = null;
            if (work == null || work.Id != _mine || !HasMessages(_model)) return;   // also a kept chat whose helper never started: it stays kept
            SessionState.EraseString(KeptKey + _model.CliId);
            if (!HandoverHost.On || _model.Conversation.Length == 0) return;
            string items = new JArray(_model.Items.Select(i => i.Data)).ToString(Formatting.None);
            if (items.Length > MostKept) return;   // going back then starts a new chat, which is told about this one
            var undone = new JArray(_model.Items.Select(i => i.Id).Where(ChatUndo.WasUndone));
            SessionState.SetString(KeptKey + _model.CliId, new JObject { ["work"] = work.Id, ["conversation"] = _model.Conversation, ["seen"] = SeenJson(), ["undone"] = undone, ["items"] = items }.ToString(Formatting.None));
        }

        /// <summary>
        /// The chat with <paramref name="ai"/> from earlier in this Editor session, for its new helper, or null. Call it when the list
        /// on screen is empty. New chat and a sign-out forget it; a recompile doesn't.
        /// </summary>
        public ChatView.HelperStart Back(string ai)
        {
            string text = SessionState.GetString(KeptKey + ai, "");
            if (text.Length == 0 || !HandoverHost.On) return null;
            try
            {
                JObject kept = Parse(text);
                JArray items = (JArray)Parse("{\"items\":" + (string)kept["items"] + "}")["items"];
                Seen = Times(kept["seen"] as JObject);
                Work work = HandoverHost.Find((string)kept["work"]);
                if (work == null) work = Begin();   // after "Delete the record"
                else HandoverHost.Continue(work);
                // What Redo brought back meanwhile, only the record knows.
                List<string> undone = kept["undone"].Select(id => (string)id).Where(id => !work.Turns.Any(t => t.Key == id && !t.Undone)).ToList();
                ChatUndo.Restore(undone, undone.Contains((string)items.LastOrDefault(i => (string)i["kind"] == "user" && i["untold"] == null)?["id"]));
                return new ChatView.HelperStart { Conversation = (string)kept["conversation"], Items = items };
            }
            catch (Exception)
            {
                return null;   // a new chat then
            }
        }

        /// <summary>The other AIs whose chat comes back when the user goes to them, by name.</summary>
        internal static List<string> Kept(string ai) =>
            CliRegistry.All.Where(p => p.Id != ai && HandoverHost.On && SessionState.GetString(KeptKey + p.Id, "").Length > 0).Select(p => p.ChatName).ToList();

        /// <summary>The switch in Settings, a deleted record, a text that arrived, or work done in the Terminal.</summary>
        public void Changed()
        {
            // Switched on again: only what is said from now on is kept. A window that lost the chat leaves that to the other one.
            if (Now == null && _model.Phase != "offline") Begin();
            Look();
        }

        /// <summary>
        /// Takes words out of the Editor's memory, also when no chat is open: a summary on its way, and with <paramref name="chats"/> the
        /// chats that were kept for the way back.
        /// </summary>
        internal static void ForgetWords(bool chats)
        {
            SessionState.EraseString(SentKey);
            SessionState.EraseString(AfterAllKey);
            if (chats) foreach (CliProvider p in CliRegistry.All) SessionState.EraseString(KeptKey + p.Id);
        }

        // ---- when a message was seen ----

        private Dictionary<string, DateTime> Seen
        {
            get
            {
                if (_seen != null) return _seen;
                try { return _seen = Times(Parse(SessionState.GetString(SeenKey, "{}"))); }
                catch (Exception) { return _seen = new Dictionary<string, DateTime>(); }
            }
            set { _seen = value; SeenKeep(); }
        }

        private DateTime SeenAt(string id)
        {
            DateTime at;
            if (Seen.TryGetValue(id, out at)) return at;
            SessionState.EraseString(KeptKey + _model.CliId);   // the chat goes on, so its copy from an earlier switch is old
            Seen[id] = at = HandoverHost.NextTime();
            SeenKeep();
            return at;
        }

        private void SeenKeep() => SessionState.SetString(SeenKey, SeenJson().ToString(Formatting.None));
        private JObject SeenJson() => new JObject(Seen.Select(p => new JProperty(p.Key, p.Value.Ticks)));
        private static Dictionary<string, DateTime> Times(JObject o) => (o ?? new JObject()).Properties().ToDictionary(p => p.Name, p => new DateTime((long)p.Value, DateTimeKind.Utc));

        /// <summary>The message that is on its way with the user's words. Survives a recompile.</summary>
        private HandoverMessage Sent
        {
            get
            {
                string text = SessionState.GetString(SentKey, "");
                if (text.Length == 0) return null;
                try
                {
                    JObject o = Parse(text);
                    return new HandoverMessage
                    {
                        Text = (string)o["text"], From = (string)o["from"], ReadAt = new DateTime((long)o["readAt"], DateTimeKind.Utc), AfterAll = (bool)o["afterAll"],
                        Notes = ((JArray)o["notes"]).Select(t => (string)t).ToList(), Unfinished = ((JArray)o["unfinished"]).Select(t => (string)t).ToList(),
                    };
                }
                catch (Exception) { return null; }
            }
            set
            {
                if (value == null) { SessionState.EraseString(SentKey); return; }
                SessionState.SetString(SentKey, new JObject
                {
                    ["text"] = value.Text, ["from"] = value.From, ["readAt"] = value.ReadAt.Ticks, ["afterAll"] = value.AfterAll, ["notes"] = new JArray(value.Notes), ["unfinished"] = new JArray(value.Unfinished),
                }.ToString(Formatting.None));
            }
        }

        // ---- facts from Unity ----

        private static string ObjectName(JObject o)
        {
            string name = (string)o["name"] ?? "";
            if (!name.StartsWith("#")) return name;
            GameObject go = null;
            try { go = Ops.ObjectResolver.ResolveGameObject(name.Substring(1)); } catch { /* gone or not loaded */ }
            return go != null ? go.name : null;
        }

        /// <summary>The path inside the project, with the time and size the reply left behind; null for a file outside.</summary>
        private static WorkChange FileNow(string path)
        {
            try
            {
                string root = HandoverHost.ProjectFolder().Replace('\\', '/').TrimEnd('/') + "/", full = Path.GetFullPath(Path.Combine(root, path)).Replace('\\', '/');
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return null;
                var change = new WorkChange { Name = full.Substring(root.Length) };
                var file = new FileInfo(full);
                if (file.Exists) { change.FileTime = file.LastWriteTimeUtc; change.FileSize = file.Length; }
                return change;
            }
            catch (Exception) { return null; }
        }

        private static JObject Parse(string text) => ChatModel.Parse(text);
    }
}
