using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace AgenLink.Handover
{
    /// <summary>
    /// ChatGPT (Codex): .codex/sessions/[year]/[month]/[day]/rollout-[time]-[id].jsonl, for all projects and all ways to use it. The first
    /// line says where it was started and by what. Windows does not renew the date of a file that the program keeps open: it stays that
    /// of the first message, or of the moment when the conversation was continued.
    /// </summary>
    internal sealed class CodexSessions : SessionReader
    {
        private static readonly Regex Name = new Regex("^rollout-[0-9T-]{19}-([0-9a-f-]{36})(?:_([0-9a-f-]{36}))?\\.jsonl(\\.zst)?$", RegexOptions.CultureInvariant);

        private readonly string _sessions;

        public CodexSessions(string home)
        {
            string own = AiSessions.Setting("CODEX_HOME");
            _sessions = Path.Combine(string.IsNullOrEmpty(own) ? Path.Combine(home, ".codex") : own, "sessions");
        }

        protected override IEnumerable<SessionFile> Files(string project, DateTime from, DateTime to)
        {
            var found = new List<Conversation>();
            foreach (FileInfo file in List(_sessions, "rollout-*", SearchOption.AllDirectories).Where(f => f.LastWriteTimeUtc >= from).OrderBy(f => f.CreationTimeUtc > to))
            {
                Match name = Name.Match(file.Name);
                if (!name.Success) continue;
                string thread = name.Groups[1].Value, id = name.Groups[2].Success ? name.Groups[2].Value : thread;
                if (name.Groups[3].Success)
                {
                    // Packed by the program; we have nothing to unpack it. The id begins with the time in milliseconds.
                    DateTime start = DateTimeOffset.FromUnixTimeMilliseconds(Convert.ToInt64(id.Replace("-", "").Substring(0, 12), 16)).UtcDateTime;
                    Unread |= start >= from && start <= to;
                    continue;
                }
                // One that was made later only says what was taken back in a conversation of that time. The others stay closed: there can be thousands.
                if (file.CreationTimeUtc > to && found.All(c => c.Thread != thread)) continue;
                try
                {
                    var head = (JObject)JsonLines.First(file.FullName)["payload"];
                    string source = (string)head["source"], kind = (string)head["thread_source"];   // no text for a helper agent
                    // The chat's conversations are the ones we started; one of them can be continued in the Terminal.
                    if ((source != "cli" && (string)head["originator"] != "agen-link") || (kind != null && kind != "user") || SessionFile.InProject(project, (string)head["cwd"]) != "") continue;
                    found.Add(new Conversation(file, thread, id, source == "cli", head["history_base"] as JObject));
                }
                catch (IOException)
                {
                    Unread = true;
                }
                catch (Exception)
                {
                    // Not one of the Terminal's, or not begun yet.
                }
            }

            // When the user goes back in a conversation, a new file continues an earlier one from a place in it. What followed there does not count.
            var living = new List<Conversation>();
            foreach (IGrouping<string, Conversation> files in found.GroupBy(c => c.Thread))
                for (Conversation c = files.OrderBy(x => x.Id, StringComparer.Ordinal).Last(), older; c != null; c = older)
                {
                    living.Add(c);
                    older = c.Base == null ? null : files.FirstOrDefault(x => x.Id == (string)c.Base["thread_id"] && !living.Contains(x));
                    if (older != null) older.End = (long)c.Base["end_byte_offset"];
                }
            return living.Where(c => c.File.CreationTimeUtc <= to).OrderByDescending(c => c.File.LastWriteTimeUtc);
        }

        private sealed class Conversation : SessionFile
        {
            // Most of a file are tool results and settings. A line that looks different is read completely.
            private static readonly Regex Notes = new Regex("^\\{\"timestamp\":\"[^\"]*\",(?:\"ordinal\":\\d+,)?\"type\":\"(?!event_msg\")|\"item\":\\{\"type\":\"(?!UserMessage\"|AgentMessage\"|FileChange\")", RegexOptions.CultureInvariant);

            public readonly FileInfo File;
            public readonly string Thread;
            /// <summary>The file that this one continues and the byte where, or null.</summary>
            public readonly JObject Base;
            private readonly bool _terminal;

            public Conversation(FileInfo file, string thread, string id, bool terminal, JObject @base) : base("codex", id, file.FullName)
            {
                File = file;
                Thread = thread;
                Base = @base;
                _terminal = terminal;
            }

            protected override void Take(ArraySegment<byte> line)
            {
                if (Notes.IsMatch(JsonLines.Head(line))) return;
                JObject r = JsonLines.Parse(line);
                var p = (JObject)r["payload"];
                if ((string)r["type"] != "event_msg" || ((string)p["turn_id"] ?? "").StartsWith("external-import-turn-", StringComparison.Ordinal)) return;
                DateTime at = Time(r["timestamp"]);
                JObject item = p["item"] as JObject ?? p;
                switch ((string)item["type"])
                {
                    case "UserMessage":
                        // Only the Terminal gives a message an id of its own.
                        Message(at, _terminal || (string)item["client_id"] != null ? TextOf(item["content"]) : "");
                        break;
                    case "user_message":   // this and the next one: older versions
                        Message(at, _terminal ? TextOf(item["message"]) : "");
                        break;
                    case "agent_message":
                        Said(at, TextOf(item["message"]));
                        break;
                    case "AgentMessage":
                        Said(at, TextOf(item["content"]));
                        break;
                    case "FileChange":
                    case "patch_apply_end":
                        if ((string)(item["status"] ?? "completed") == "completed" && (bool?)item["success"] != false) Files((JObject)item["changes"]);
                        break;
                    case "turn_aborted":
                        Ended((string)p["reason"] == "interrupted" ? TurnEnd.Stopped : TurnEnd.Unknown);
                        break;
                    case "task_complete":
                        if (p["error"] is JObject error) Ended(In(error, "codex_error_info")?.ToString() == "usage_limit_exceeded" ? TurnEnd.Limit : TurnEnd.Unknown);
                        else if ((string)p["last_agent_message"] != null) Ended(TurnEnd.Answered);   // not when it only made the conversation shorter
                        break;
                    case "token_count":
                        long? resets = new[] { "primary", "secondary" }.Select(w => In(p["rate_limits"], w)).Where(w => (double?)In(w, "used_percent") >= 100).Max(w => (long?)In(w, "resets_at"));
                        if (resets != null) LimitUntil(FromSeconds(resets.Value), at);
                        break;
                }
            }

            private void Files(JObject changes)
            {
                foreach (JProperty change in changes.Properties().Reverse())
                {
                    string how = (string)change.Value["type"], movedTo = (string)change.Value["move_path"];
                    if (movedTo != null) Edited(movedTo, "created");
                    Edited(change.Name, how == "add" ? "created" : how == "delete" || movedTo != null ? "deleted" : "changed");
                }
            }
        }
    }
}
