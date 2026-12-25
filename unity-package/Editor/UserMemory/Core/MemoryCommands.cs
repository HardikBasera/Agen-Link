using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AgenLink.UserMemory
{
    /// <summary>
    /// The memory's five bridge commands. One request line comes in, one response line goes out:
    ///
    ///   {"id":..,"command":"memory_recall","params":{..},"project":"D:/Games/ThisGame","token":".."}
    ///   {"id":..,"ok":true,"data":{..}}     or     {"id":..,"ok":false,"error":"plain sentence"}
    ///
    /// The other bridge commands answer anyone on this PC. These hand out the user's private notes, so every request
    /// must carry the token that Agen-Link wrote for this Windows account when the bridge started, and must name the
    /// project that is open in this Editor.
    ///
    /// Pure: no Unity API, no state, safe on any thread. <see cref="Handle"/> never throws and never logs.
    /// </summary>
    internal static class MemoryCommands
    {
        public const string Recall = "memory_recall", Remember = "memory_remember", Hints = "memory_hints", Pinned = "memory_pinned", Guard = "memory_guard";

        internal const string NotAllowed = "This request may not use the memory.";
        internal const string OtherProject = "This request is for another project.";
        internal const string Unreadable = "The memory request could not be read.";
        internal const string NotReady = "The memory is not ready yet.";
        internal const string Trouble = "The memory had a problem.";

        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        public static bool IsMemoryCommand(string command)
        {
            return command == Recall || command == Remember || command == Hints || command == Pinned || command == Guard;
        }

        /// <summary>
        /// Answers one request line. The result is always one line of JSON without a line break inside.
        /// </summary>
        /// <param name="expectedToken">This Editor session's token. Empty or null refuses every request.</param>
        /// <param name="openProjectFolder">The project that is open in this Editor.</param>
        public static string Handle(string line, MemoryService service, string expectedToken, string openProjectFolder)
        {
            JToken id = null;
            try
            {
                JObject request;
                try
                {
                    request = MemoryJson.ParseObject(line);
                }
                catch (Exception)
                {
                    return Error(null, Unreadable);
                }
                if (request == null) return Error(null, Unreadable);
                id = IdOf(request);

                // The token first: without it a caller learns nothing, not even whether its request made sense.
                if (!TokenFits(request["token"], expectedToken)) return Error(id, NotAllowed);
                if (!SameProject(request["project"], openProjectFolder)) return Error(id, OtherProject);

                string command = Text(request, "command");
                if (!IsMemoryCommand(command)) return Error(id, Unreadable);
                if (service == null) return Error(id, NotReady);
                JObject p = request["params"] as JObject ?? new JObject();

                JObject data;
                switch (command)
                {
                    case Recall:
                    {
                        ServiceReply reply = service.Recall(new RecallRequest
                        {
                            Query = Text(p, "query"),
                            Ids = Texts(p, "ids"),
                            Type = Text(p, "type"),
                            Limit = Number(p, "limit"),
                            Session = Text(p, "session"),
                            SessionChars = Number(p, "sessionChars"),
                            RuleChars = Number(p, "ruleChars"),
                            ReservedChars = Number(p, "reservedChars"),
                            PinnedIds = Texts(p, "pinnedIds"),
                            IncludePinned = Flag(p, "includePinned"),
                        }) ?? new ServiceReply();
                        data = new JObject
                        {
                            ["text"] = reply.Text ?? "",
                            ["ids"] = Strings(reply.Ids),
                            ["bodies"] = Strings(reply.Bodies),
                            ["chars"] = reply.Chars,
                        };
                        break;
                    }
                    case Remember:
                    {
                        ServiceReply reply = service.Remember(new RememberRequest
                        {
                            Action = Text(p, "action"),
                            Id = Text(p, "id"),
                            Type = Text(p, "type"),
                            Title = Text(p, "title"),
                            Summary = Text(p, "summary"),
                            Body = Text(p, "body"),
                            Tags = Texts(p, "tags"),
                            Triggers = Texts(p, "triggers"),
                            Scope = Texts(p, "scope"),
                            Links = Texts(p, "links"),
                            Source = Text(p, "source"),
                            Force = Flag(p, "force"),
                            Session = Text(p, "session"),
                            SessionWrites = Number(p, "sessionWrites"),
                        }) ?? new ServiceReply();
                        // A refusal is an answer too: the AI must read its sentence, so it travels as data, not as an error.
                        // "ok" says whether the request did what it asked for. "Already saved" did, and wrote nothing.
                        data = new JObject
                        {
                            ["text"] = reply.Text ?? "",
                            ["ids"] = Strings(reply.Ids),
                            ["wrote"] = reply.Wrote,
                            ["ok"] = reply.Ok,
                        };
                        break;
                    }
                    case Hints:
                    {
                        HintsReply reply = service.Hints(Texts(p, "texts") ?? new List<string>(), Texts(p, "exclude") ?? new List<string>(), Number(p, "max")) ?? new HintsReply();
                        data = new JObject
                        {
                            ["lines"] = Strings(reply.Lines),
                            ["ids"] = Strings(reply.Ids),
                        };
                        break;
                    }
                    case Guard:
                    {
                        // Yes or no, never which note and never a word of it.
                        data = new JObject { ["copy"] = service.HoldsCopy(Text(p, "text")) };
                        break;
                    }
                    default:
                    {
                        // With the session's name the service knows what this session was told already, so its
                        // first search does not repeat these rules. Without one the caller counts as "no name".
                        var ids = new List<string>();
                        data = new JObject { ["rules"] = Strings(service.Pinned(Text(p, "session"), ids)) };
                        data["ids"] = Strings(ids);
                        break;
                    }
                }
                return new JObject { ["id"] = id, ["ok"] = true, ["data"] = data }.ToString(Formatting.None);
            }
            catch (Exception)
            {
                // Whatever went wrong may hold a piece of a note or of the token, so it is neither shown nor logged.
                return Error(id, Trouble);
            }
        }

        private static string Error(JToken id, string sentence)
        {
            try
            {
                return new JObject { ["id"] = id ?? JValue.CreateNull(), ["ok"] = false, ["error"] = sentence }.ToString(Formatting.None);
            }
            catch (Exception)
            {
                // An id that cannot be written back. The sentence still has to arrive.
                return new JObject { ["id"] = JValue.CreateNull(), ["ok"] = false, ["error"] = sentence }.ToString(Formatting.None);
            }
        }

        /// <summary>The request's id as it was sent: a text or a number. Anything else is answered with null.</summary>
        private static JToken IdOf(JObject request)
        {
            JToken id = request["id"];
            if (id == null) return JValue.CreateNull();
            if (id.Type == JTokenType.String || id.Type == JTokenType.Integer) return id.DeepClone();
            if (id.Type == JTokenType.Float)
            {
                double number = (double)id;
                if (!double.IsNaN(number) && !double.IsInfinity(number)) return id.DeepClone();
            }
            return JValue.CreateNull();
        }

        /// <summary>Compares all bytes of both tokens whatever they hold, so the time it takes tells nothing about the token.</summary>
        internal static bool TokenFits(JToken sent, string expected)
        {
            if (string.IsNullOrEmpty(expected)) return false;
            if (sent == null || sent.Type != JTokenType.String) return false;
            string token = (string)sent;
            if (string.IsNullOrEmpty(token)) return false;
            return MemoryCrypto.FixedTimeEquals(Utf8.GetBytes(token), Utf8.GetBytes(expected));
        }

        /// <summary>True when the request names the project that is open here. A request that names none, or names it by a path that is not complete, is refused.</summary>
        internal static bool SameProject(JToken sent, string openProjectFolder)
        {
            if (sent == null || sent.Type != JTokenType.String) return false;
            string project = (string)sent;
            if (!MemoryFiles.IsFullPath(project) || !MemoryFiles.IsFullPath(openProjectFolder)) return false;
            string theirs = ProjectKey.Of(project), ours = ProjectKey.Of(openProjectFolder);
            return theirs.Length > 0 && string.Equals(theirs, ours, StringComparison.Ordinal);
        }

        // ---- reading parameters: a value of the wrong kind counts as "not sent" ------------------------------------------

        private static string Text(JObject o, string name)
        {
            JToken t = o[name];
            return t != null && t.Type == JTokenType.String ? (string)t : null;
        }

        /// <summary>A list of texts. One text alone is taken as a list of one. Null when the parameter was not sent.</summary>
        private static List<string> Texts(JObject o, string name)
        {
            JToken t = o[name];
            if (t == null) return null;
            if (t.Type == JTokenType.String) return new List<string> { (string)t };
            var array = t as JArray;
            if (array == null) return null;
            var list = new List<string>();
            foreach (JToken item in array)
                if (item != null && item.Type == JTokenType.String) list.Add((string)item);
            return list;
        }

        private static int Number(JObject o, string name)
        {
            JToken t = o[name];
            if (t == null) return 0;
            try
            {
                double number;
                if (t.Type == JTokenType.Integer || t.Type == JTokenType.Float) number = (double)t;
                else if (t.Type != JTokenType.String || !double.TryParse((string)t, NumberStyles.Integer, CultureInfo.InvariantCulture, out number)) return 0;
                if (double.IsNaN(number)) return 0;
                if (number >= int.MaxValue) return int.MaxValue;
                if (number <= int.MinValue) return int.MinValue;
                return (int)number;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        private static bool Flag(JObject o, string name)
        {
            JToken t = o[name];
            if (t == null) return false;
            if (t.Type == JTokenType.Boolean) return (bool)t;
            return t.Type == JTokenType.String && string.Equals((string)t, "true", StringComparison.OrdinalIgnoreCase);
        }

        private static JArray Strings(List<string> items)
        {
            var array = new JArray();
            if (items == null) return array;
            foreach (string item in items) array.Add(item ?? "");
            return array;
        }
    }
}
