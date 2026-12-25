using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace AgenLink.Handover
{
    /// <summary>
    /// Gemini (Antigravity's agy): .gemini/antigravity-cli/history.jsonl lists every message typed in a terminal with its folder and
    /// conversation; the words of a conversation are in brain/[id]. Scripts and helper agents are not in the list, the chat has a folder of its own.
    /// </summary>
    internal sealed class GeminiSessions : SessionReader
    {
        private readonly string _app;

        public GeminiSessions(string home) => _app = Path.Combine(home, ".gemini", "antigravity-cli");

        protected override IEnumerable<SessionFile> Files(string project, DateTime from, DateTime to)
        {
            string list = Path.Combine(_app, "history.jsonl"), brain = Path.Combine(_app, "brain");
            var ids = new List<string>();
            if (File.Exists(list))
                foreach (ArraySegment<byte> line in JsonLines.Backwards(list))
                {
                    JObject typed = JsonLines.Parse(line);
                    try
                    {
                        DateTime at = DateTimeOffset.FromUnixTimeMilliseconds((long)typed["timestamp"]).UtcDateTime;
                        if (at < from) break;
                        string id = (string)typed["conversationId"];
                        if (at <= to && !ids.Contains(id) && Guid.TryParseExact(id, "D", out Guid _) && SessionFile.InProject(project, (string)typed["workspace"]) == "") ids.Add(id);
                    }
                    catch (Exception)
                    {
                        // Damaged.
                    }
                }
            else Unread = Directory.Exists(brain);
            return ids.Select(id => new Conversation(id, Path.Combine(brain, id, ".system_generated", "logs", "transcript_full.jsonl")));
        }

        private sealed class Conversation : SessionFile
        {
            private static readonly Regex ToolResult = new Regex("^\\{\"step_index\":(\\d+),\"source\":\"[^\"]*\",\"type\":\"(?!USER_INPUT\"|PLANNER_RESPONSE\"|ERROR_MESSAGE\")[^\"]*\",\"status\":\"([^\"]*)\"", RegexOptions.CultureInvariant);
            private static readonly Regex Request = new Regex("<USER_REQUEST>(.*?)</USER_REQUEST>", RegexOptions.Singleline | RegexOptions.CultureInvariant);
            private static readonly Regex FileLink = new Regex("\\[([^\\]\n]+)\\]\\(file://[^)\n]*\\)", RegexOptions.CultureInvariant);

            private readonly HashSet<int> _done = new HashSet<int>();   // steps of tools that worked
            private int _next = int.MaxValue;                           // the step of the user's message that comes after

            public Conversation(string id, string path) : base("antigravity", id, path)
            {
            }

            protected override void Take(ArraySegment<byte> line)
            {
                Match result = ToolResult.Match(JsonLines.Head(line));
                if (result.Success)
                {
                    if (result.Groups[2].Value == "DONE") _done.Add(int.Parse(result.Groups[1].Value));
                    return;
                }
                JObject r = JsonLines.Parse(line);
                int step = (int)r["step_index"];
                if (step >= _next) return;   // the user went back to before it, and its number was given again
                DateTime at = Time(r["created_at"]);
                string content = (string)r["content"] ?? "", status = (string)r["status"];
                switch ((string)r["type"])
                {
                    case "USER_INPUT":
                        Match words = Request.Match(content);
                        if (!words.Success) return;
                        _next = step;
                        _done.Clear();
                        Message(at, words.Groups[1].Value.Trim() == "/compact" ? "" : TextOf(words.Groups[1].Value));
                        break;
                    case "ERROR_MESSAGE":
                        Ended((int?)r["error_code"] == 429 ? TurnEnd.Limit : TurnEnd.Unknown);
                        break;
                    case "PLANNER_RESPONSE":
                        List<JObject> calls = (r["tool_calls"] as JArray ?? new JArray()).OfType<JObject>().ToList();
                        if (status == "CANCELED") Ended(TurnEnd.CutOff);   // the program was closed
                        else if (((string)r["error"] ?? "").Contains("canceled by user")) Ended(TurnEnd.Stopped);
                        else Ended(status == "DONE" && calls.Count == 0 ? TurnEnd.Answered : TurnEnd.Unknown);
                        Said(at, FileLink.Replace(content, "$1"));
                        for (int i = calls.Count - 1; i >= 0; i--)
                        {
                            string name = (string)calls[i]["name"];
                            JToken args = calls[i]["args"];
                            // The results are the next steps, in the order of the calls. Without "Overwrite" only a new file can be written.
                            if ((name == "write_file" || name == "edit_file") && _done.Contains(step + 1 + i)) Edited((string)args["Path"], name == "write_file" && (bool?)args["Overwrite"] != true ? "created" : "changed");
                        }
                        break;
                }
            }
        }
    }
}
