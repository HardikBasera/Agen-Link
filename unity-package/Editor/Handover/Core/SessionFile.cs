using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AgenLink.UserMemory;
using Newtonsoft.Json.Linq;

namespace AgenLink.Handover
{
    /// <summary>
    /// One conversation in an AI program's own file. It is read from the last record to the first, so what the AI did comes before the
    /// message it did it for. The formats are not promised by anybody: each record is taken on its own, and what is unknown is skipped.
    /// </summary>
    internal abstract class SessionFile
    {
        private static readonly Regex CodeBlock = new Regex(@"^[ \t]*(```|~~~).*?(^[ \t]*\1[ \t]*\r?$|\z)", RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.CultureInvariant);
        private static readonly Regex EmptyLines = new Regex(@"(\r?\n[ \t]*){3,}", RegexOptions.CultureInvariant);

        public readonly string Ai, Id, Source;
        /// <summary>Only what stands before this byte counts.</summary>
        public long End = long.MaxValue;
        /// <summary>As <see cref="JsonLines.Stamp"/> gave it before the file was read.</summary>
        public string Stamp;

        /// <summary>The user's messages of the wanted time, newest first.</summary>
        public readonly List<WorkTurn> Turns = new List<WorkTurn>();
        /// <summary>The AI worked in the wanted time, but its file could not be read or shows no message.</summary>
        public bool Unclear;

        private string _project;
        private DateTime _from, _to, _saidAt;
        private WorkTurn _turn = new WorkTurn();   // what the AI did for a message that is not reached yet
        private string _said, _answer;
        private bool _ended, _done;

        protected SessionFile(string ai, string id, string source)
        {
            Ai = ai;
            Id = id;
            Source = source;
        }

        /// <summary>One record, from the last to the first. It may throw for a record it does not understand.</summary>
        protected abstract void Take(ArraySegment<byte> line);

        /// <param name="project">The project's folder as <see cref="ProjectKey.Normalize"/> gives it.</param>
        public void Read(string project, DateTime from, DateTime to)
        {
            _project = project;
            _from = from;
            _to = to;
            try
            {
                foreach (ArraySegment<byte> line in JsonLines.Backwards(Source, End))
                {
                    try
                    {
                        Take(line);
                    }
                    catch (Exception)
                    {
                        // Damaged, or a form of another version.
                    }
                    if (_done) break;
                }
                Unclear = Turns.Count == 0 && _said != null && _saidAt >= from && _saidAt <= to;
            }
            catch (Exception)
            {
                Unclear = true;
                Stamp = "";   // in use: read as soon as it can be opened
            }
        }

        // ---- what a record says, called while going back in time ----

        /// <summary>A message of the user: everything taken since the one after it came of this one.</summary>
        /// <param name="text">Empty for a message that is not to be told, such as one of the chat.</param>
        protected void Message(DateTime at, string text)
        {
            WorkTurn turn = _turn;
            string said = _said;
            Drop();
            _done = at < _from;
            if (_done || at > _to) return;
            turn.Asked = Clean(text, HandoverStore.MaxAsked);
            if (turn.Asked.Length == 0) return;   // or it was only a text of ours
            turn.At = at;
            turn.Said = Clean(CodeBlock.Replace(AiSessions.WithoutOurs(said ?? ""), ""), HandoverStore.MaxSaid);
            Turns.Add(turn);
        }

        /// <summary>What was taken since the last message belongs to nobody: it came of a message that was taken back.</summary>
        protected void Drop()
        {
            _turn = new WorkTurn();
            _said = null;
            _ended = false;
        }

        /// <summary>Words of the AI. The last ones count.</summary>
        /// <param name="answer">Its id, when one answer can lie in several records.</param>
        protected void Said(DateTime at, string text, string answer = null)
        {
            if (string.IsNullOrWhiteSpace(text) || (_said != null && (answer == null || answer != _answer || _said.Length > SecretScrubber.MaxLength))) return;
            _saidAt = at;
            _answer = answer;
            _said = _said == null ? text : text + "\n" + _said;
        }

        /// <summary>How it ended. The last sign counts, also when it says nothing.</summary>
        protected void Ended(TurnEnd end, string note = "")
        {
            if (_ended) return;
            _ended = true;
            _turn.End = end;
            _turn.EndNote = note;
        }

        /// <summary>The limit's end is written elsewhere than the limit itself.</summary>
        protected void LimitUntil(DateTime resets, DateTime at)
        {
            if (_turn.End == TurnEnd.Limit && _turn.EndNote.Length == 0) _turn.EndNote = AiSessions.Until(resets, at);
        }

        /// <summary>A file was edited. Files outside the project are left out.</summary>
        /// <param name="verb">"created", "changed" or "deleted".</param>
        protected void Edited(string path, string verb)
        {
            string name = InProject(path);
            if (string.IsNullOrEmpty(name)) return;
            name = ChatTurns.OneName(name, AiSessions.WithoutSecrets);
            WorkChange known = _turn.Changes.Find(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
            if (known == null) _turn.Changes.Insert(0, new WorkChange { Verb = verb, Name = name });
            else if (verb == "created" && known.Verb == "changed") known.Verb = "created";   // first made, then changed
        }

        /// <summary>The path inside the project with forward slashes, "" for the project itself, null for a path outside.</summary>
        /// <param name="project">As <see cref="ProjectKey.Normalize"/> gives it.</param>
        public static string InProject(string project, string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            string full = Path.GetFullPath(Path.Combine(project, path)), normal = ProjectKey.Normalize(full);
            if (normal == project) return "";
            return normal.StartsWith(project + "/", StringComparison.Ordinal) ? full.Substring(project.Length + 1, normal.Length - project.Length - 1).Replace('\\', '/') : null;
        }

        protected string InProject(string path) => InProject(_project, path);

        // ---- small helpers for the readers ----

        /// <summary>A text or a list of parts with "text", without the parts and pieces that are ours.</summary>
        protected static string TextOf(JToken content)
        {
            if (content == null) return "";
            if (content.Type == JTokenType.String) return AiSessions.WithoutOurs((string)content);
            List<JObject> parts = content.OfType<JObject>().ToList();
            string text = string.Join("\n", parts.Where(p => string.Equals((string)p["type"], "text", StringComparison.OrdinalIgnoreCase)).Select(p => AiSessions.WithoutOurs((string)p["text"] ?? "")).Where(t => t.Length > 0));
            return text.Length == 0 && parts.Any(p => ((string)p["type"] ?? "").Contains("image")) ? "(with a picture)" : text;
        }

        /// <summary>A field of something that may be missing or null itself.</summary>
        protected static JToken In(JToken outer, string name) => (outer as JObject)?[name];

        protected static DateTime Time(JToken text) => DateTime.Parse((string)text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

        protected static DateTime FromSeconds(long seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;

        private static string Clean(string text, int most) =>
            Cut(EmptyLines.Replace(AiSessions.WithoutSecrets(text.Trim()), "\n\n").Trim(), most);   // more is never shown

        private static string Cut(string text, int most)
        {
            if (text.Length <= most) return text;
            return text.Substring(0, char.IsHighSurrogate(text[most - 4]) ? most - 4 : most - 3) + "...";
        }
    }
}
