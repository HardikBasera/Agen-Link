using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AgenLink.Chat;
using AgenLink.Cli;
using AgenLink.UserMemory;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AgenLink.Handover
{
    /// <summary>What a conversation is to be told now, ready to be shown and sent. Empty <see cref="Text"/>: nothing is waiting.</summary>
    internal sealed class HandoverMessage
    {
        public static readonly HandoverMessage Nothing = new HandoverMessage();
        public bool Waiting => Text.Length > 0;
        /// <summary>The AIs whose work is in it, as people know them: "Claude", "Claude and Gemini".</summary>
        public string From = "";
        /// <summary>All of it was done with the AI that is asking, in other conversations.</summary>
        public bool SameAi;
        /// <summary>The user's last message elsewhere: one line, at most 160 characters. Empty when it could not be read.</summary>
        public string LastAsked = "";
        /// <summary>The AI that got it, as people know it.</summary>
        public string LastAi = "";
        /// <summary>Exactly what the AI gets, frame included. "See it" shows this.</summary>
        public string Text = "";
        /// <summary>When the works were read for it (UTC), and whether it holds what had been left out before.</summary>
        public DateTime ReadAt;
        public bool AfterAll;
        /// <summary>What was still being worked on then, see <see cref="HandoverRules.Unfinished"/>.</summary>
        public List<string> Unfinished = new List<string>();
        /// <summary>Ids of private notes whose words may be in the text.</summary>
        public List<string> Notes = new List<string>();
    }

    /// <summary>
    /// The Unity side of the handover: the store of this project, the conversations on screen, the state of the Editor, and the tool's
    /// answers. The Chat and the Terminal use only this class. Main thread only. Nothing here throws at its callers.
    /// </summary>
    internal static class HandoverHost
    {
        /// <summary>
        /// Where the records lie, or null: then nothing is kept. Automatic runs of Unity keep nothing. Tests put their own folder here
        /// and call <see cref="Forget"/>.
        /// </summary>
        internal static Func<string> Root = () =>
            Application.isBatchMode ? null : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AgenLink", "handover");
        internal static Func<string> ProjectFolder = () => ConfigBuilder.ProjectRoot();
        internal static Func<string> Home = () => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        internal static Func<DateTime> Clock = () => DateTime.UtcNow;
        internal static Func<IKeyProtector> Protector = () =>
            Environment.OSVersion.Platform == PlatformID.Win32NT ? new DpapiKeyProtector(Encoding.ASCII.GetBytes("AgenLink.handover.v1")) : (IKeyProtector)new UnavailableKeyProtector();
        internal static Func<string, IAiSessions> Sessions = ai => AiSessions.For(ai, Home());

        /// <summary>The Chat and the Terminal draw their lines again: a text arrived or was left out, the switch or the record changed.</summary>
        public static event Action Changed;

        private static HandoverStore _store;
        private static List<Work> _works;                                                          // every work of the project; the current ones are the same objects as in _current
        private static readonly Dictionary<string, Work> _current = new Dictionary<string, Work>();   // view -> the conversation on screen
        private static readonly Dictionary<string, DateTime> _readAt = new Dictionary<string, DateTime>(); // Terminal work -> when its words were read
        private static readonly Dictionary<string, SessionFile> _files = new Dictionary<string, SessionFile>(); // and what was read of the AIs' own files
        private static readonly HashSet<string> _noTime = new HashSet<string>(); // "conversation/Terminal work": there was no time to read it for that one, see ReadFor
        /// <summary>
        /// How long one look may read finished Terminal conversations: Unity stands still meanwhile, and after weeks of work there are many.
        /// The newest come first. What there is no time for is not told, also not a moment later when the message is sent: the user has seen
        /// the text without it. The summary is one page anyway. The longer record that an AI can look up has all of it.
        /// </summary>
        internal static TimeSpan ReadFor = TimeSpan.FromSeconds(0.5);
        private const string SwitchedKey = "AgenLink.Handover.Switched";   // the last use of the switch that this Editor has seen

        // ---- the switch and the record ----

        /// <summary>"Tell the next AI what you were doing". On unless switched off; switching it off deletes every record of every project.</summary>
        public static bool On
        {
            get => Obey() && !HandoverStore.IsOff(Root());
            set
            {
                Try(() => { if (Usable()) HandoverStore.SetOff(Root(), !value, NextTime()); return true; }, false);
                Obey();
            }
        }

        /// <summary>
        /// When the switch was used, here or in another open project, everything from before is forgotten: asked before anything is told or
        /// kept. False where nothing is kept.
        /// </summary>
        private static bool Obey()
        {
            return Try(() =>
            {
                if (!Usable()) return false;
                string switched = HandoverStore.SwitchedAt(Root()).Ticks.ToString(), known = SessionState.GetString(SwitchedKey, "");
                if (switched == known) return true;
                SessionState.SetString(SwitchedKey, switched);
                if (known.Length == 0) return true;   // Unity has just started
                ChatRecord.ForgetWords(true);
                ChatHostLauncher.DeleteOldRestores();
                Forget();
                Current(Work.Terminal);   // one that runs is on record again from here on
                Raise();
                return true;
            }, false);
        }

        /// <summary>False where records cannot be protected (not Windows) or must not be kept (automatic runs).</summary>
        public static bool Usable() => !string.IsNullOrEmpty(Root()) && Protector().Available && !MemoryFiles.IsInside(Root(), ProjectFolder());

        /// <summary>"Delete the record": forgets what was done in this project. The conversations on screen go on and are recorded again.</summary>
        /// <returns>False when a file is in use, so that it must be tried again. What is on screen then stays as it is, with its button.</returns>
        public static bool DeleteRecord()
        {
            DateTime now = NextTime();
            bool deleted = Try(() => Store()?.DeleteProject(now) ?? true, false);
            ChatRecord.ForgetWords(false);
            ChatHostLauncher.DeleteOldRestores();
            // All of them, also the ones that are not kept on: a chat of another AI that comes back later must not bring its words back.
            foreach (Work work in Works())
            {
                work.Turns.Clear();
                work.Notes.Clear();
                work.Given = work.Scene = "";
                work.LeftOutFrom = work.LeftOutTo = default;
                work.Started = now;   // what was said in it before is not recorded again
            }
            Works().RemoveAll(w => w != Current(Work.Chat) && w != Current(Work.Terminal));
            foreach (Work work in Works()) Record(work);
            _readAt.Clear();
            _files.Clear();
            _noTime.Clear();
            if (deleted) Raise();
            return deleted;
        }

        /// <summary>Reads everything again at the next question. For tests and after the switch.</summary>
        internal static void Forget()
        {
            _store = null;
            _works = null;
            _current.Clear();
            _readAt.Clear();
            _files.Clear();
            _noTime.Clear();
        }

        // ---- the conversations on screen ----

        /// <summary>A new conversation: the list in the Chat became empty, or a Terminal starts.</summary>
        /// <param name="view"><see cref="Work.Chat"/> or <see cref="Work.Terminal"/>.</param>
        public static Work Begin(string ai, string view)
        {
            var work = new Work { Id = Guid.NewGuid().ToString("N"), Ai = ai, View = view, Started = NextTime() };
            Record(work);
            return work;
        }

        /// <summary>This conversation is on screen and on record from now on.</summary>
        private static void Record(Work work)
        {
            Continue(work);
            Save(work);
            // The terminal host only renews the time of this file: while nothing is kept there is none.
            if (work.View == Work.Terminal) Try(() => { if (On) File.WriteAllText(LiveFile(work), ""); return true; }, false);
        }

        /// <summary>An earlier conversation is on screen again.</summary>
        public static void Continue(Work work)
        {
            Work before = Current(work.View);
            if (before != null && before != work && before.View == Work.Chat && Empty(before)) _works?.Remove(before);
            _current[work.View] = work;
            Remember(work);
            if (!Works().Contains(work)) Works().Add(work);
        }

        /// <summary>
        /// What a recompile must not forget. The text that the Terminal's AI got stays in the Editor's memory for "See it": in the work's file
        /// it would outlive the works that it tells of.
        /// </summary>
        private static void Remember(Work work) =>
            SessionState.SetString(KeyOf(work.View), work.Id + " " + work.Ai + " " + work.Started.Ticks + " " + (work.View == Work.Terminal ? work.Given : ""));

        /// <summary>The Terminal was stopped. From now on its AI is not at work any more, whatever the time of its file says.</summary>
        public static void End(string view)
        {
            Work work = Current(view);
            if (work == null) return;
            Save(work);
            _current.Remove(view);
            SessionState.EraseString(KeyOf(view));
            Raise();
        }

        /// <summary>The conversation on screen in that view, also after a recompile; null when there is none.</summary>
        public static Work Current(string view)
        {
            Obey();
            Work work;
            if (_current.TryGetValue(view, out work)) return work;
            string[] kept = SessionState.GetString(KeyOf(view), "").Split(new[] { ' ' }, 4);   // see Remember
            work = kept[0].Length == 0 ? null : Works().FirstOrDefault(w => w.Id == kept[0]);
            if (work != null)
            {
                _current[view] = work;
                work.Given = kept.Last();
            }
            else if (view == Work.Terminal && kept.Length == 4)
            {
                // The switch took its record away while it runs, or "Delete the record" did while its file was in use. What is said from then on is recorded.
                DateTime switched = Try(() => HandoverStore.SwitchedAt(Root()), default), started = new DateTime(long.Parse(kept[2]), DateTimeKind.Utc);
                if (switched > started || Try(() => !Store().Has(kept[0]), false))
                    Record(_current[view] = work = new Work { Id = kept[0], Ai = kept[1], View = view, Started = switched > started ? switched : started });
            }
            return work;
        }

        /// <summary>A conversation of this project by its id, or null.</summary>
        public static Work Find(string id) => Works().FirstOrDefault(w => w.Id == id);

        /// <summary>The time for the user's next chat message (UTC).</summary>
        public static DateTime NextTime() => Try(() => HandoverRules.NextTime(Clock(), Line(), Works()), Clock());

        /// <summary>Keeps a conversation as it is now. Every text in it must already be clean.</summary>
        /// <returns>False when nothing was written.</returns>
        public static bool Save(Work work)
        {
            return Try(() =>
            {
                if (!On || !Works().Contains(work)) return false;   // a work from before the switch was used
                // Only next to words that may hold those of a note. A Terminal's words are not in the work.
                if (work.View == Work.Terminal || work.Turns.Count > 0 || work.Given.Length > 0)
                    foreach (string id in UserMemoryHost.RecalledIds)
                        if (!work.Notes.Contains(id)) work.Notes.Add(id);
                if (work.View == Work.Chat && Empty(work)) return false;
                // A Terminal's words stay where the AI's own program keeps them.
                return Store().Save(work.View == Work.Terminal ? work.With(new List<WorkTurn>()) : work);
            }, false);
        }

        /// <summary>New chat: no AI is told what was done before. When the line cannot be written, on a full disk, the record goes instead.</summary>
        public static void DrawLine()
        {
            if (On && !Try(() => Store().DrawLine(NextTime()), false)) DeleteRecord();
        }

        /// <summary>The terminal host keeps this file's time current while the Terminal runs. It is there only while a record is kept.</summary>
        public static string LiveFile(Work work) => Try(() => Store()?.LiveFile(work.Id) ?? "", "");

        /// <summary>
        /// An AI just got words of private notes. A Terminal's work learns it at once: its own words come from the AI's file, also after a
        /// crash of Unity, and then nothing else says which notes may be in them.
        /// </summary>
        internal static void KeepNotes()
        {
            Work work = Current(Work.Terminal);
            if (work != null) Save(work);
        }

        // ---- telling ----

        /// <summary>What <paramref name="self"/> is to be told now.</summary>
        /// <param name="afterAll">"Tell it after all": also what the user left out before.</param>
        public static HandoverMessage For(Work self, bool afterAll = false)
        {
            return Try(() =>
            {
                if (!On || self == null) return HandoverMessage.Nothing;
                // The same AI again in the Terminal is told only of others (HandoverRules.Plan). Without any there is nothing to read for it.
                if (self.View == Work.Terminal && Works().All(w => w.Ai == self.Ai)) return HandoverMessage.Nothing;
                ReadTerminals(self, HandoverRules.KnownUntil(Line(), self, afterAll));
                HandoverPlan plan = HandoverRules.Plan(Works().Where(w => !NoTimeFor(self, w)), Line(), self, afterAll);
                if (!plan.Waiting) return HandoverMessage.Nothing;
                Work lastWork;
                WorkTurn last = HandoverText.LastAsked(plan, out lastWork);
                var message = new HandoverMessage
                {
                    Text = HandoverText.Build(plan, self.Ai, NameOf, Live(), Clock(), TimeZoneInfo.Local), ReadAt = NextTime(), AfterAll = afterAll, Unfinished = plan.Unfinished,
                    // Its own earlier work is not news about another AI, unless there is nothing else.
                    From = Join(plan.Works.Where(w => w.Ai != self.Ai || plan.Works.All(x => x.Ai == self.Ai)).Select(w => NameOf(w.Ai)).Distinct().ToList()), SameAi = plan.Works.All(w => w.Ai == self.Ai),
                    LastAi = NameOf(lastWork.Ai), LastAsked = last == null ? "" : OneLine(last.Asked, 160), Notes = plan.Works.SelectMany(w => w.Notes).Distinct().ToList(),
                };
                return message;
            }, HandoverMessage.Nothing);
        }

        /// <summary>The AI has the text. Call it only when that is certain: the helper said so, or the tool returned it.</summary>
        public static void Given(Work self, HandoverMessage message)
        {
            HandoverRules.Accept(self, message.ReadAt, message.AfterAll, message.Unfinished);
            // Deleted or switched off while the text was on its way: it was told, but none of it is kept again.
            self.Given = On && message.ReadAt > self.Started ? message.Text : "";
            if (self.View == Work.Terminal) Remember(self);
            Guard(message);
            Save(self);
            Raise();
        }

        /// <summary>The commit guard must know the private notes whose words may be in a text that an AI gets, also after Unity was closed in between.</summary>
        public static void Guard(HandoverMessage message) => Try(() => { UserMemoryHost.AddRecalledIds(message.Notes); return true; }, false);

        /// <summary>"Start without it", "Leave it out".</summary>
        public static void LeaveOut(Work self, HandoverMessage message)
        {
            HandoverRules.LeaveOut(self, Try(Line, default), message.ReadAt, message.Unfinished);
            if (!Save(self)) DrawLine();   // else the user's no would be forgotten at the next recompile
            Raise();
        }

        /// <summary>The answer of the tool agen_handover: the short text without a page, the longer record with one.</summary>
        /// <param name="view">Where the asking AI runs.</param>
        public static string Read(string view, int page)
        {
            return Try(() =>
            {
                Work self = Current(view);
                if (!On || self == null) return NothingSentence;
                // The short text is a summary and has a time limit. The longer record says where it ends, so it has to have everything.
                ReadTerminals(self, default, page > 0);
                bool declined;
                List<Work> works = HandoverRules.MayRead(Works().Where(w => page > 0 || !NoTimeFor(self, w)), Line(), self, out declined);
                if (works.Count == 0) return !declined ? NothingSentence : view == Work.Terminal ? DeclinedInTerminal : DeclinedSentence;
                string text = page > 0 ? HandoverText.Page(works, page, NameOf, Clock(), TimeZoneInfo.Local)
                    : HandoverText.Build(new HandoverPlan { Works = works }, self.Ai, NameOf, Live(), Clock(), TimeZoneInfo.Local);
                var message = new HandoverMessage { Text = text, ReadAt = NextTime(), Unfinished = HandoverRules.Unfinished(Works(), Line(), self), Notes = works.SelectMany(w => w.Notes).Distinct().ToList() };
                // Some AIs ask for page 1 straight away: then that is what it was given. Else a page is only more of it.
                if (page == 0 || (page == 1 && self.Given.Length == 0))
                {
                    // One page of the longer record can be about some of the AIs only. What was said then stands behind ">" and can name any.
                    string ours = string.Join("\n", text.Split('\n').Where(l => !l.StartsWith(">", StringComparison.Ordinal)));
                    if (view == Work.Terminal) TerminalHandover.HasRead(self, Join(works.Where(w => w.Ai != self.Ai).Select(w => NameOf(w.Ai)).Distinct().Where(ours.Contains).ToList()));
                    Given(self, message);
                }
                else Guard(message);
                return text;
            }, NothingSentence);
        }

        internal const string DeclinedSentence = "The user has not shared earlier work in this conversation. They can do that with one click in Unity.";
        internal const string DeclinedInTerminal = "The user has not shared earlier work in this conversation. They can share it by restarting the Terminal.";
        internal const string NothingSentence = "There is no earlier work here.";

        // ---- names ----

        public static string NameOf(string ai) => CliRegistry.Find(ai)?.ChatName ?? "the other AI";

        /// <summary>The company that gets the text.</summary>
        public static string CompanyOf(string ai) => ai == "codex" ? "OpenAI" : ai == "antigravity" ? "Google" : "Anthropic";

        // ---- inside ----

        /// <summary>The notes that the AI in the Terminal looked up are known only while Unity runs, so they are written down at the end.</summary>
        [InitializeOnLoadMethod]
        private static void KeepAtTheEnd()
        {
            EditorApplication.quitting += () =>
            {
                foreach (Work work in new[] { Current(Work.Chat), Current(Work.Terminal) })
                    if (work != null) Save(work);
            };
        }

        private static HandoverStore Store()
        {
            if (_store == null && Usable())
            {
                _store = new HandoverStore(Root(), ProjectFolder(), Protector());
                HandoverStore.DeleteOld(Root(), Clock());
            }
            return _store;
        }

        private static List<Work> Works()
        {
            Obey();
            if (_works != null) return _works;
            _works = Try(() => On ? Store().Load() : new List<Work>(), new List<Work>());
            // A reply that was still running when Unity closed never got its end.
            string onScreen = SessionState.GetString(KeyOf(Work.Chat), "").Split(' ')[0];
            foreach (WorkTurn t in _works.Where(w => w.View == Work.Chat && w.Id != onScreen).SelectMany(w => w.Turns).Where(t => t.End == TurnEnd.Running))
            {
                t.End = TurnEnd.CutOff;
                t.EndNote = "the chat was closed";
            }
            return _works;
        }

        /// <summary>Nothing done up to here is told. When New chat's file cannot be read, that is everything done until now.</summary>
        private static DateTime Line() => Store()?.Line(HandoverRules.NextTime(Clock(), default, Works())) ?? default;

        /// <summary>Read however long it takes: the one that still runs, and what <paramref name="self"/> waits for the result of.</summary>
        private static bool AlwaysRead(Work self, Work work) => work.Running || HandoverRules.WaitsFor(self, work);

        /// <summary>There was no time to read this Terminal work when <paramref name="self"/> was to be told of it.</summary>
        private static bool NoTimeFor(Work self, Work work) => _noTime.Contains(self.Id + "/" + work.Id) && !AlwaysRead(self, work);

        /// <summary>Fills in the words of the Terminal's conversations, from the AI programs' own files. A finished one is read once.</summary>
        /// <param name="self">Who asks.</param>
        /// <param name="known">Of the finished ones nothing from before this time is needed, except what it waits for.</param>
        /// <param name="all">However long it takes, see <see cref="ReadFor"/>.</param>
        private static void ReadTerminals(Work self, DateTime known, bool all = false)
        {
            DateTime now = Clock(), line = Line();
            List<Work> terminals = Works().Where(w => w.View == Work.Terminal).ToList();
            foreach (Work work in terminals)
            {
                DateTime until = Store().LiveUntil(work.Id);
                work.Running = work == Current(Work.Terminal) && now - until < TimeSpan.FromSeconds(15);
                work.Until = work.Running ? now : until < work.Started ? work.Started : until;
            }
            var readers = new Dictionary<string, IAiSessions>();
            System.Diagnostics.Stopwatch watch = null;
            foreach (Work work in terminals.OrderByDescending(w => AlwaysRead(self, w)).ThenByDescending(w => w.Until))
            {
                DateTime to = work.Until.AddSeconds(5), read;
                bool always = AlwaysRead(self, work), before = _readAt.TryGetValue(work.Id, out read);
                if (work.Id == self.Id || to <= line || (to <= known && !always) || (!all && NoTimeFor(self, work))) continue;
                if (before && !work.Running && read > work.Until.AddSeconds(15)) continue;
                // One that was looked at before may have been shown. It must not run out of time now.
                if (!all && !always && !before && !work.Gaps)
                {
                    if (watch == null) watch = System.Diagnostics.Stopwatch.StartNew();
                    else if (watch.Elapsed >= ReadFor)
                    {
                        _noTime.Add(self.Id + "/" + work.Id);
                        continue;
                    }
                }
                IAiSessions reader;
                if (!readers.TryGetValue(work.Ai, out reader)) readers[work.Ai] = reader = Sessions(work.Ai);
                bool unreadable = false;
                List<Work> found = Try(() => reader?.Find(ProjectFolder(), work.Started, to, out unreadable, _files), null);
                work.Turns = (found ?? new List<Work>()).SelectMany(w => w.Turns).OrderBy(t => t.At).ToList();
                work.Gaps = unreadable || (found == null && reader != null);
                work.Unreadable = work.Turns.Count == 0 && work.Gaps;
                if (!work.Gaps) _readAt[work.Id] = now;
            }
        }

        private static LiveState Live()
        {
            Scene scene = SceneManager.GetActiveScene();
            bool known = scene.IsValid() && scene.isLoaded;
            HashSet<string> names = null;
            return new LiveState
            {
                Scene = string.IsNullOrEmpty(scene.name) ? "" : ChatTurns.OneName(scene.name, SecretScrubber.CleanWords), SceneUnsaved = scene.isDirty, Playing = EditorApplication.isPlaying, Compiling = EditorApplication.isCompiling,
                CompileErrors = CompileWatcher.Snapshot().Where(m => m.Type == "Error").Select(m => OneLine(SecretScrubber.CleanWords(m.Message), 300)).ToList(),
                Since = (work, change) => change.InScene ? (!known || change.Verb == "deleted" || work.Scene != scene.name || (names ?? (names = NamesIn(scene))).Contains(change.Name) ? "" : "not in the open scene now") : FileSince(change),
            };
        }

        private static string FileSince(WorkChange change)
        {
            if (change.Name.Contains("[removed: ")) return "";   // cleaned: nobody can look for that file
            return Try(() =>
            {
                var file = new FileInfo(Path.Combine(ProjectFolder(), change.Name));
                if (!file.Exists) return change.Verb == "deleted" || Directory.Exists(file.FullName) ? "" : "gone";
                if (change.Verb == "deleted") return "there again";
                return change.FileTime != default && (file.LastWriteTimeUtc != change.FileTime || file.Length != change.FileSize) ? "changed since" : "";
            }, "");
        }

        private static HashSet<string> NamesIn(Scene scene)
        {
            var names = new HashSet<string>();
            foreach (GameObject root in scene.GetRootGameObjects())
                foreach (Transform t in root.GetComponentsInChildren<Transform>(true)) names.Add(t.name);
            return names;
        }

        private static bool Empty(Work work) => work.Turns.Count == 0 && work.Told == default && !HandoverRules.LeftOut(work);

        private static string KeyOf(string view) => "AgenLink.Handover." + view;

        private static string OneLine(string text, int most)
        {
            return HandoverText.Shorten(string.Join(" ", (text ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries)), most);
        }

        /// <summary>"Claude", "Claude and Gemini", "Claude, ChatGPT and Gemini".</summary>
        internal static string Join(IList<string> names) =>
            names.Count < 2 ? names.FirstOrDefault() ?? "" : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[names.Count - 1];

        private static void Raise()
        {
            try
            {
                Changed?.Invoke();
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogException(e);
            }
        }

        /// <summary>A handover that fails must never keep the user from working: then there is none.</summary>
        private static T Try<T>(Func<T> work, T otherwise)
        {
            try
            {
                return work();
            }
            catch (Exception)
            {
                return otherwise;
            }
        }
    }
}
