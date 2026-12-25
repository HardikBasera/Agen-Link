using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace AgenLink.Handover
{
    /// <summary>What only Unity knows about the chat on screen. Given from outside, so that the rest needs no Unity.</summary>
    internal sealed class ChatFacts
    {
        /// <summary>A reply is running now.</summary>
        public bool Busy;
        /// <summary>When the user's message with this item id was seen first (UTC).</summary>
        public Func<string, DateTime> Time = id => default;
        /// <summary>The user took that reply's scene changes back.</summary>
        public Func<string, bool> Undone = id => false;
        /// <summary>Takes our own texts and recognised secrets out.</summary>
        public Func<string, string> Clean = text => text;
        /// <summary>The name of a changed scene object; null when it can't be told.</summary>
        public Func<JObject, string> ObjectName = o => (string)o["name"];
        /// <summary>A changed file inside the project with its time and size now; null for a file outside.</summary>
        public Func<string, WorkChange> File = path => new WorkChange { Name = path };
        public DateTime Now = DateTime.UtcNow;
        public TimeZoneInfo Zone = TimeZoneInfo.Local;
    }

    /// <summary>
    /// Turns the items of the Chat into the turns of its record. Words only: never commands, results, file contents or pictures.
    /// </summary>
    internal static class ChatTurns
    {
        private const int MostPerList = 20;

        /// <summary>
        /// Brings <paramref name="work"/> up to date with the items on screen. A turn that ended is read once; only "undone" can still
        /// change. Messages from before <see cref="Work.Started"/> (after "Delete the record") are not recorded.
        /// </summary>
        /// <returns>The turns that were read now.</returns>
        public static List<WorkTurn> Update(Work work, IEnumerable<JObject> items, ChatFacts facts)
        {
            JObject[] all = items.ToArray();
            Dictionary<string, WorkTurn> known = work.Turns.Where(t => t.Key.Length > 0).GroupBy(t => t.Key).ToDictionary(g => g.Key, g => g.Last());
            var turns = new List<WorkTurn>();
            var fresh = new List<WorkTurn>();
            for (int n = 0; n < all.Length; n++)
            {
                if (Kind(all[n]) != "user") continue;
                int to = n + 1;
                while (to < all.Length && Kind(all[to]) != "user") to++;
                string id = Text(all[n], "id");
                WorkTurn old;
                DateTime at = known.TryGetValue(id, out old) ? old.At : facts.Time(id);
                if (at < work.Started) continue;
                if (old != null && old.End != TurnEnd.Running && old.End != TurnEnd.Unknown)
                {
                    if (facts.Undone(id)) old.Undone = true;
                    if (old.Refused.Count > 0 && all.Skip(to).Any(i => Kind(i) == "changes" || (Kind(i) == "ask" && Text(i, "status") == "allowed"))) old.Refused = Refused(all, n, to, facts);   // a yes after a no
                    turns.Add(old);
                    continue;
                }
                WorkTurn turn = Read(all, n, to, id, at, facts.Busy && to == all.Length, facts);
                turns.Add(turn);
                fresh.Add(turn);
            }
            work.Turns = turns;
            return fresh;
        }

        private static WorkTurn Read(JObject[] all, int from, int to, string id, DateTime at, bool running, ChatFacts facts)
        {
            var turn = new WorkTurn { Key = id, At = at, End = running ? TurnEnd.Running : TurnEnd.CutOff, Undone = facts.Undone(id) };
            List<string> said = new List<string>(), answers = new List<string>();
            JObject ended = null;
            for (int n = from + 1; n < to; n++)
            {
                JObject i = all[n];
                switch (Kind(i))
                {
                    case "text": if (Text(i, "text").Trim().Length > 0) said.Add(Text(i, "text")); break;
                    case "step": if (Text(i, "status") == "fail") Add(turn.Failed, facts.Clean(Failure(i))); break;
                    case "question":
                        if (i["answers"] == null) said.Add(string.Join("\n", Objects(i, "questions").Select(Unanswered)));
                        answers.AddRange(Answers(i));
                        break;
                    case "changes": if (Text(i, "turn") == id) turn.Changes = Changes(i, facts); break;
                    case "turn": if (Text(i, "turn") == id) ended = i; break;
                }
            }
            turn.Refused = Refused(all, from, to, facts);
            turn.Asked = Asked(all[from], answers, facts.Clean);
            if (ended != null)
            {
                turn.End = End(ended);
                if (turn.End == TurnEnd.Limit) turn.EndNote = Until(Text(ended, "until"), facts.Now, facts.Zone);
                foreach (JToken step in (ended["open"] as JArray ?? new JArray()).Where(s => s.Type == JTokenType.String).Take(MostPerList)) Add(turn.Open, facts.Clean((string)step));
                if (Text(ended, "status") == "error" && Same(said.LastOrDefault(), Text(ended, "message"))) said.RemoveAt(said.Count - 1);   // Claude repeats the program's error as its own words
            }
            // What it had found out stands in the texts before the last one, and only an answer sums it up.
            turn.Said = string.Join("\n", said.Skip(turn.End == TurnEnd.Answered ? said.Count - 1 : 0).Select(facts.Clean));
            return turn;
        }

        /// <summary>The user's words, the answers given to the AI's questions, and the names of what was attached: pictures last, because the text for the next AI says that it can't see them.</summary>
        private static string Asked(JObject user, List<string> answers, Func<string, string> clean)
        {
            var parts = new List<string> { clean(Text(user, "text")) };
            parts.AddRange(answers.Select(clean));
            foreach (IGrouping<bool, JObject> some in Objects(user, "attachments").GroupBy(a => Text(a, "kind") == "image").OrderBy(g => g.Key))
                parts.Add(clean("(with " + string.Join(", ", some.Select(a => (Text(a, "kind") == "unity" ? "the Unity object " : "") + Text(a, "name"))) + ")"));
            return string.Join("\n", parts.Where(p => p.Trim().Length > 0));
        }

        /// <summary>Titles of what the user refused between two items and did not allow later in this chat.</summary>
        private static List<string> Refused(JObject[] all, int from, int to, ChatFacts facts)
        {
            var titles = new List<string>();
            foreach (int n in Enumerable.Range(from + 1, to - from - 1).Where(n => Kind(all[n]) == "ask" && Text(all[n], "status") == "denied"))
            {
                JObject no = all[n];
                string title = Text(no, "title").Trim().TrimEnd('?');
                // The same title is not enough: two commands or two pieces of code can have the same one.
                if (all.Skip(n + 1).Any(i => Kind(i) == "ask" && Text(i, "status") == "allowed" && Text(i, "title") == Text(no, "title") && Text(i, "act") == Text(no, "act"))) continue;
                // "Allow for this chat" and full access change a file without a card. A no to deleting it ends only when it was deleted.
                bool delete = title.StartsWith("Delete ", StringComparison.Ordinal);
                if (all.Skip(to).Where(i => Kind(i) == "changes").SelectMany(i => Objects(i, "files")).Any(f => Text(f, "verb") == "Removed" == delete && Regex.IsMatch(title, @"(?<!\w)" + Regex.Escape(Text(f, "path").Split('/', '\\').Last())))) continue;
                if (title != "Run a command") Add(titles, facts.Clean(WithNames(title, Text(no, "code"), facts)));   // that one doesn't say what was refused
            }
            return titles;
        }

        /// <summary>AIs give objects by number, and the card can only count them. After a no they are still there, so Unity knows their names.</summary>
        private static string WithNames(string title, string numbers, ChatFacts facts)
        {
            Match unnamed = Regex.Match(title, @"^Delete (?:an object|(\d{1,6}) objects)$", RegexOptions.CultureInvariant);
            if (!unnamed.Success) return title;
            List<string> names = numbers.Split('\n').Select(i => facts.ObjectName(new JObject { ["name"] = "#" + i.Trim() }))
                .Where(n => !string.IsNullOrEmpty(n) && !n.StartsWith("#", StringComparison.Ordinal)).Select(n => OneName(n, facts.Clean)).Take(3).ToList();
            if (names.Count == 0) return title;
            int more = (unnamed.Groups[1].Success ? int.Parse(unnamed.Groups[1].Value) : 1) - names.Count;
            if (more > 0) names.Add(more + " more");
            return "Delete " + (names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names.Last());
        }

        // What a command, code, a web page or another program's tool answers can be anything, also private. The errors of these tools are known.
        private static readonly Regex KnownErrors = new Regex("^(?:Read|Write|Edit|MultiEdit|NotebookEdit|Patch|Glob|Grep|LS|mcp__agenlink__(?!agen_execute_code$).+)$", RegexOptions.CultureInvariant);

        /// <summary>A failed step with its reason. Empty when it has none (it was refused or stopped), or when the reason must not be kept.</summary>
        private static string Failure(JObject step) =>
            KnownErrors.IsMatch(Text(step, "tool")) && Text(step, "why").Length > 0 ? Text(step, "label") + ": " + Text(step, "why") : "";

        private static string Unanswered(JObject question) =>
            "(asked the user, no answer yet: " + (Text(question, "question") + " " + string.Join(" / ", Objects(question, "options").Select(o => Text(o, "label")))).Trim() + ")";

        private static IEnumerable<string> Answers(JObject question)
        {
            var given = question["answers"] as JObject;
            foreach (JObject q in Objects(question, "questions"))
            {
                string asked = Text(q, "question"), answer = given == null ? "" : (string)(given[asked] as JValue) ?? "";
                if (answer.Length > 0) yield return "(answered \"" + asked + "\" with \"" + answer + "\")";
            }
        }

        private static List<WorkChange> Changes(JObject changes, ChatFacts facts)
        {
            var found = new List<WorkChange>();
            foreach (JObject o in Objects(changes, "objects"))
            {
                string name = facts.ObjectName(o);
                found.Add(new WorkChange { Verb = Verb(Text(o, "verb")), Name = string.IsNullOrEmpty(name) ? "an object" : OneName(name, facts.Clean), InScene = true });
            }
            foreach (JObject f in Objects(changes, "files"))
            {
                WorkChange file = facts.File(Text(f, "path"));
                if (file == null) continue;
                file.Verb = Verb(Text(f, "verb"));
                file.Name = OneName(file.Name, facts.Clean);
                if (file.Verb == "deleted") { file.FileTime = default; file.FileSize = 0; }
                found.Add(file);
            }
            return found;
        }

        /// <summary>A name in a sentence, so that a filter that takes a lone word for a password leaves "Cube1" alone.</summary>
        internal static string OneName(string name, Func<string, string> clean)
        {
            const string before = "the name ";
            string cleaned = clean(before + name.Replace('\n', ' ').Replace('\r', ' '));
            return cleaned.StartsWith(before, StringComparison.Ordinal) ? cleaned.Substring(before.Length) : "(left out)";
        }

        private static string Verb(string shown) => shown == "Added" || shown == "Created" ? "created" : shown == "Removed" ? "deleted" : "changed";

        private static TurnEnd End(JObject ended)
        {
            string status = Text(ended, "status"), why = Text(ended, "why"), message = Text(ended, "message");
            if (status == "ok") return TurnEnd.Answered;
            // Texts of the chat helper from before it said why.
            bool cut = message.StartsWith("Paused before", StringComparison.Ordinal) || message.StartsWith("Restarted before", StringComparison.Ordinal) || message.EndsWith("stopped before it finished.", StringComparison.Ordinal);
            if (status == "stopped") return cut ? TurnEnd.CutOff : TurnEnd.Stopped;
            return why == "limit" ? TurnEnd.Limit : why == "signin" ? TurnEnd.SignedOut : why == "offline" ? TurnEnd.NoConnection : why == "stopped" || cut ? TurnEnd.CutOff : TurnEnd.Failed;
        }

        /// <summary>"until 15:24" on the same day, else "until 27 Dec 15:24"; empty when no time was given.</summary>
        private static string Until(string iso, DateTime now, TimeZoneInfo zone)
        {
            DateTime at;
            return DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out at) ? Until(at, now, zone) : "";
        }

        internal static string Until(DateTime at, DateTime now, TimeZoneInfo zone)
        {
            DateTime local = TimeZoneInfo.ConvertTimeFromUtc(at, zone), today = TimeZoneInfo.ConvertTimeFromUtc(now.ToUniversalTime(), zone);
            return "until " + local.ToString(local.Date == today.Date ? "HH:mm" : "d MMM HH:mm", CultureInfo.InvariantCulture);
        }

        private static bool Same(string said, string message)
        {
            string a = Words(said), b = Words(message);
            return a.Length > 0 && b.Length > 0 && (a == b || b.Contains(a) || a.Contains(b));
        }

        private static string Words(string text) => string.Join(" ", (text ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries));

        /// <summary>When there are too many, the oldest goes.</summary>
        private static void Add(List<string> list, string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            list.Add(text.Trim());
            if (list.Count > MostPerList) list.RemoveAt(0);
        }

        private static string Kind(JObject item) => Text(item, "kind");
        private static string Text(JObject o, string name) => (o[name] as JValue)?.Value as string ?? "";
        private static IEnumerable<JObject> Objects(JObject o, string name) => (o[name] as JArray ?? new JArray()).OfType<JObject>();
    }
}
