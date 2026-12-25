using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace AgenLink.Handover
{
    /// <summary>
    /// Claude Code: .claude/projects/[folder]/[session id].jsonl. Several projects can share a folder, and the chat's conversations lie
    /// beside those of the Terminal; every record names its working folder and where it was written.
    /// </summary>
    internal sealed class ClaudeSessions : SessionReader
    {
        private readonly string _projects;

        public ClaudeSessions(string home)
        {
            string own = AiSessions.Setting("CLAUDE_CONFIG_DIR");
            _projects = Path.Combine(string.IsNullOrEmpty(own) ? Path.Combine(home, ".claude") : own, "projects");
        }

        /// <summary>The name Claude makes from a working folder: everything but a-z, A-Z and 0-9 becomes '-'.</summary>
        internal static string FolderName(string projectFolder)
        {
            var name = new StringBuilder();
            foreach (char c in Path.GetFullPath(projectFolder).TrimEnd('\\', '/'))
                name.Append((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') ? c : '-');
            return name.ToString();
        }

        protected override IEnumerable<SessionFile> Files(string project, DateTime from, DateTime to)
        {
            var folder = new DirectoryInfo(Path.Combine(_projects, FolderName(project)));
            if (!folder.Exists) return new SessionFile[0];
            // Beside them lie copies that Claude set aside, with longer names.
            return folder.GetFiles("*.jsonl").Where(f => Guid.TryParseExact(Path.GetFileNameWithoutExtension(f.Name), "D", out _) && f.LastWriteTimeUtc >= from && f.CreationTimeUtc <= to)
                .OrderByDescending(f => f.LastWriteTimeUtc).Select(f => (SessionFile)new Conversation(f));
        }

        private sealed class Conversation : SessionFile
        {
            // The first letters of a line say whether it is needed. A line that looks different is read completely.
            private static readonly Regex Notes = new Regex("^\\{\"type\":\"(?!user\"|assistant\"|attachment\")|\"attachment\":\\{\"type\":\"(?!queued_command\")", RegexOptions.CultureInvariant);
            private static readonly Regex ToolResult = new Regex("\"tool_use_id\":\"([^\"]+)\"", RegexOptions.CultureInvariant);
            private static readonly Regex Command = new Regex("^\\s*<command-(?:name|message)>", RegexOptions.CultureInvariant);
            private static readonly Regex Program = new Regex("^\\s*<[a-z][a-z-]*[ >]|^\\[Request interrupted", RegexOptions.CultureInvariant);
            private static readonly Regex Wrapping = new Regex("<system-reminder>.*?</system-reminder>|</?pasted_content[^>]*>", RegexOptions.Singleline | RegexOptions.CultureInvariant);
            private const int MostOfAnError = 256 << 10;

            private readonly Dictionary<string, string> _results = new Dictionary<string, string>();     // tool call -> "created", "changed" or null: failed or refused
            private readonly Dictionary<string, int> _children = new Dictionary<string, int>();           // record -> how many turns were known when a message hanging on it was read

            public Conversation(FileInfo file) : base("claude", Path.GetFileNameWithoutExtension(file.Name), file.FullName)
            {
            }

            protected override void Take(ArraySegment<byte> line)
            {
                string head = JsonLines.Head(line);
                if (Notes.IsMatch(head)) return;
                Match result = ToolResult.Match(head);
                if (result.Success)
                {
                    // Results can be huge and only this is needed. An error is a short text.
                    bool failed = line.Count < MostOfAnError && JsonLines.Contains(line, "\"is_error\":true");
                    _results[result.Groups[1].Value] = failed ? null : JsonLines.Head(line, 4096).Contains("\"toolUseResult\":{\"type\":\"create\"") ? "created" : "changed";
                    return;
                }
                JObject r = JsonLines.Parse(line);
                if ((bool?)r["isSidechain"] == true) return;   // a helper agent
                string type = (string)r["type"];
                if (type == "assistant") Assistant(r);
                else if (type == "user" && r["message"]["content"] is JArray parts && parts.OfType<JObject>().Any(p => (string)p["type"] == "tool_result"))
                    // A failed step or an approved plan: the id stands behind the text, too far back for the look above.
                    foreach (JObject part in parts.OfType<JObject>().Where(p => p["tool_use_id"] != null))
                        _results[(string)part["tool_use_id"]] = (bool?)part["is_error"] == true ? null : (string)In(r["toolUseResult"], "type") == "create" ? "created" : "changed";
                else if (type == "user" || type == "attachment") User(r, type);
            }

            private void User(JObject r, string type)
            {
                string typed = Typed(r, type, out bool interrupted), parent = type == "user" ? (string)r["parentUuid"] ?? "" : null;   // "" for the first of all
                if (interrupted) Ended(TurnEnd.Stopped);
                if (parent != null && _children.TryGetValue(parent, out int known))
                {
                    // Something newer hangs on the same record: the user went back to before this message.
                    Turns.RemoveRange(known, Turns.Count - known);
                    Drop();
                    return;
                }
                if (typed != null) Message(Time(r["timestamp"]), (string)r["entrypoint"] == "cli" && InProject((string)r["cwd"]) != null ? typed : "");
                if (parent != null && (parent != "" || typed != null)) _children[parent] = Turns.Count;
            }

            /// <summary>The user's own words, or null for what a program wrote.</summary>
            private static string Typed(JObject r, string type, out bool interrupted)
            {
                interrupted = false;
                if ((bool?)r["isMeta"] == true || (bool?)r["isCompactSummary"] == true) return null;
                if (type == "attachment")
                {
                    JToken a = r["attachment"];
                    string kind = (string)In(a["origin"], "kind");
                    return (string)a["type"] == "queued_command" && (kind == null ? (string)a["commandMode"] == "prompt" : kind == "human") ? Unwrapped(TextOf(a["prompt"])) : null;
                }
                string text = TextOf(r["message"]["content"]), source = (string)r["promptSource"], turn = (string)r["turnOrigin"], origin = (string)In(r["origin"], "kind");
                if (Command.IsMatch(text)) return turn == "human" ? (Tag(text, "command-name") + " " + Tag(text, "command-args")).Trim() : null;   // not /clear, /cost and so on
                if (source != null) return source != "system" && (origin == null || origin == "human") ? Unwrapped(text) : null;
                interrupted = text.StartsWith("[Request interrupted by user", StringComparison.Ordinal);
                return turn == null && r["rowSource"] == null && !Program.IsMatch(text) ? Unwrapped(text) : null;   // versions without promptSource
            }

            private void Assistant(JObject r)
            {
                JToken message = r["message"];
                DateTime at = Time(r["timestamp"]);
                if ((string)r["entrypoint"] != "cli") return;
                if ((bool?)r["isApiErrorMessage"] == true)
                {
                    string error = (string)r["error"];
                    var resets = (long?)In(r["quotaLimits"], "resetsAt");
                    if (error == "rate_limit" || error == "billing_error") Ended(TurnEnd.Limit, resets == null ? "" : AiSessions.Until(FromSeconds(resets.Value), at));
                    else Ended(TurnEnd.Unknown);
                    return;
                }
                string stop = (string)message["stop_reason"];
                Ended((bool?)r["isAbortedMidStream"] == true ? TurnEnd.Stopped : stop == "end_turn" || stop == "stop_sequence" ? TurnEnd.Answered : TurnEnd.Unknown);
                Said(at, string.Join("\n", message["content"].OfType<JObject>().Where(b => (string)b["type"] == "text").Select(b => (string)b["text"])), (string)message["id"]);   // each part is a record of its own
                foreach (JObject call in message["content"].OfType<JObject>().Where(b => (string)b["type"] == "tool_use").Reverse())
                {
                    string name = (string)call["name"], verb;
                    if (name != "Write" && name != "Edit" && name != "MultiEdit" && name != "NotebookEdit") continue;
                    // Without a result it was never carried out, for example because the user was still being asked.
                    if (_results.TryGetValue((string)call["id"], out verb) && verb != null) Edited((string)(call["input"]["file_path"] ?? call["input"]["notebook_path"]), verb);
                }
            }

            private static string Unwrapped(string text) => Wrapping.Replace(text, "");

            private static string Tag(string text, string name) => Regex.Match(text, "<" + name + ">(.*?)</" + name + ">", RegexOptions.Singleline).Groups[1].Value.Trim();
        }
    }
}
