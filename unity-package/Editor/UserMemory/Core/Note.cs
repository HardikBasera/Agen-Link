using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AgenLink.UserMemory
{
    /// <summary>The five kinds of note. The words are stored in files and shown to the AI, so they never change.</summary>
    internal static class NoteTypes
    {
        public const string Style = "style";
        public const string Workflow = "workflow";
        public const string Mistake = "mistake";
        public const string Technique = "technique";
        public const string Plain = "note";

        public static readonly string[] All = { Style, Workflow, Mistake, Technique, Plain };

        public static bool IsValid(string type)
        {
            return Array.IndexOf(All, type) >= 0;
        }
    }

    internal static class NoteStatus
    {
        /// <summary>Trusted: the user said it, typed it, or confirmed it.</summary>
        public const string Active = "active";
        /// <summary>Saved by an AI on its own conclusion. Found by search, but marked as unconfirmed.</summary>
        public const string Candidate = "candidate";
        /// <summary>Put away. Not found by search. The user can bring it back.</summary>
        public const string Archived = "archived";

        public static bool IsValid(string status)
        {
            return status == Active || status == Candidate || status == Archived;
        }
    }

    internal static class NoteSource
    {
        /// <summary>The user said it or corrected the AI.</summary>
        public const string User = "user";
        /// <summary>The AI concluded it by itself.</summary>
        public const string Agent = "agent";
        /// <summary>Typed in the Memory tab.</summary>
        public const string Manual = "manual";
        /// <summary>Came in through Restore.</summary>
        public const string Import = "import";

        public static bool IsValid(string source)
        {
            return source == User || source == Agent || source == Manual || source == Import;
        }
    }

    /// <summary>A note file could not be understood. The message never contains the note's text.</summary>
    internal sealed class MemoryFormatException : Exception
    {
        public MemoryFormatException(string message) : base(message) { }
    }

    /// <summary>
    /// One note: one small fact about how this user makes games. This is the content of one sealed file.
    /// Fields this version does not know (written by a newer Agen-Link in another project) are kept in
    /// <see cref="Extra"/> and written back unchanged.
    /// </summary>
    internal sealed class Note
    {
        /// <summary>The note format this code writes.</summary>
        public const int CurrentSchema = 1;
        public const int IdLength = 10;
        /// <summary>No i, l, o, u, 0 or 1: nothing that is easy to misread.</summary>
        public const string IdAlphabet = "abcdefghjkmnpqrstvwxyz23456789";

        public string Id;
        public string Type = NoteTypes.Plain;
        public string Title = "";
        /// <summary>One line: when it applies, or the symptom. This is what a search shows.</summary>
        public string Summary = "";
        public string Body = "";
        public List<string> Tags = new List<string>();
        /// <summary>Error codes or names that should bring this note back.</summary>
        public List<string> Triggers = new List<string>();
        /// <summary>Where it applies (urp, mobile, unity6 ...). Empty means everywhere.</summary>
        public List<string> Scope = new List<string>();
        public List<string> Links = new List<string>();
        public string Status = NoteStatus.Active;
        public string Source = NoteSource.Manual;
        public bool Pinned;
        public int Helped;
        public int Wrong;
        /// <summary>How often the error this note is about came back.</summary>
        public int Recurrences;
        public DateTime Created;
        public DateTime Updated;
        /// <summary>When the user or a later AI session last confirmed it. Null if never.</summary>
        public DateTime? Confirmed;
        /// <summary>16 hex characters made from the project's path. Never the path itself.</summary>
        public string OriginProject = "";
        /// <summary>The project's folder name. Shown only in the Memory tab, never sent to an AI.</summary>
        public string OriginLabel = "";
        public string OriginAi = "";
        public string OriginUnity = "";
        /// <summary>The last few AI sessions that said this note helped, so one session cannot count twice.</summary>
        public List<string> ConfirmSessions = new List<string>();
        public long Rev;
        public int Schema = CurrentSchema;
        /// <summary>The number of the scrubber rules this note last went through.</summary>
        public int Scrub;
        /// <summary>Fields from a newer version. Kept as they are.</summary>
        public JObject Extra;

        private static readonly string[] Known =
        {
            "schema", "id", "type", "title", "summary", "body", "tags", "triggers", "scope", "links", "status", "source",
            "pinned", "helped", "wrong", "recurrences", "created", "updated", "confirmed", "origin", "confirmSessions", "rev", "scrub",
        };

        /// <summary>True when a newer Agen-Link wrote this note. Such a note is shown but never rewritten.</summary>
        public bool IsNewer { get { return Schema > CurrentSchema; } }

        public static string NewId()
        {
            // Rejection sampling: 240 is the largest multiple of 30 that fits a byte, so every letter is equally likely.
            var id = new char[IdLength];
            int filled = 0;
            while (filled < IdLength)
            {
                foreach (byte b in MemoryCrypto.RandomBytes(IdLength * 2))
                {
                    if (b >= 240) continue;
                    id[filled++] = IdAlphabet[b % IdAlphabet.Length];
                    if (filled == IdLength) break;
                }
            }
            return new string(id);
        }

        public static bool IsValidId(string id)
        {
            if (id == null || id.Length != IdLength) return false;
            foreach (char c in id)
                if (IdAlphabet.IndexOf(c) < 0) return false;
            return true;
        }

        public Note Clone()
        {
            return FromJson(ToJson());
        }

        public string ToJson()
        {
            var o = new JObject
            {
                ["schema"] = Schema,
                ["id"] = Id,
                ["type"] = Type,
                ["title"] = Title ?? "",
                ["summary"] = Summary ?? "",
                ["body"] = Body ?? "",
                ["tags"] = new JArray(Tags ?? new List<string>()),
                ["triggers"] = new JArray(Triggers ?? new List<string>()),
                ["scope"] = new JArray(Scope ?? new List<string>()),
                ["links"] = new JArray(Links ?? new List<string>()),
                ["status"] = Status,
                ["source"] = Source,
                ["pinned"] = Pinned,
                ["helped"] = Helped,
                ["wrong"] = Wrong,
                ["recurrences"] = Recurrences,
                ["created"] = Stamp(Created),
                ["updated"] = Stamp(Updated),
                ["confirmed"] = Confirmed.HasValue ? (JToken)Stamp(Confirmed.Value) : JValue.CreateNull(),
                ["origin"] = new JObject
                {
                    ["project"] = OriginProject ?? "",
                    ["label"] = OriginLabel ?? "",
                    ["ai"] = OriginAi ?? "",
                    ["unity"] = OriginUnity ?? "",
                },
                ["confirmSessions"] = new JArray(ConfirmSessions ?? new List<string>()),
                ["rev"] = Rev,
                ["scrub"] = Scrub,
            };
            if (Extra != null)
                foreach (JProperty p in Extra.Properties())
                    if (o[p.Name] == null) o[p.Name] = p.Value.DeepClone();
            return o.ToString(Formatting.None);
        }

        public static Note FromJson(string json)
        {
            JObject o;
            try
            {
                o = MemoryJson.ParseObject(json);
            }
            catch (Exception)
            {
                throw new MemoryFormatException("The note is not valid JSON.");
            }

            var note = new Note
            {
                Schema = Int(o, "schema", CurrentSchema),
                Id = Str(o, "id", null),
                Type = Str(o, "type", NoteTypes.Plain),
                Title = Str(o, "title", ""),
                Summary = Str(o, "summary", ""),
                Body = Str(o, "body", ""),
                Tags = List(o, "tags"),
                Triggers = List(o, "triggers"),
                Scope = List(o, "scope"),
                Links = List(o, "links"),
                Status = Str(o, "status", NoteStatus.Active),
                Source = Str(o, "source", NoteSource.Manual),
                Pinned = Bool(o, "pinned"),
                Helped = Int(o, "helped", 0),
                Wrong = Int(o, "wrong", 0),
                Recurrences = Int(o, "recurrences", 0),
                Created = Time(o, "created") ?? DateTime.MinValue,
                Updated = Time(o, "updated") ?? DateTime.MinValue,
                Confirmed = Time(o, "confirmed"),
                ConfirmSessions = List(o, "confirmSessions"),
                Rev = Long(o, "rev", 0),
                Scrub = Int(o, "scrub", 0),
            };
            if (!IsValidId(note.Id)) throw new MemoryFormatException("The note has no valid id.");

            var origin = o["origin"] as JObject;
            if (origin != null)
            {
                note.OriginProject = Str(origin, "project", "");
                note.OriginLabel = Str(origin, "label", "");
                note.OriginAi = Str(origin, "ai", "");
                note.OriginUnity = Str(origin, "unity", "");
            }

            // A note from this or an older version must use words this code knows. A newer one may use new words.
            if (!note.IsNewer)
            {
                if (!NoteTypes.IsValid(note.Type)) throw new MemoryFormatException("The note has an unknown type.");
                if (!NoteStatus.IsValid(note.Status)) throw new MemoryFormatException("The note has an unknown status.");
                if (!NoteSource.IsValid(note.Source)) note.Source = NoteSource.Import;
            }

            foreach (string name in Known) o.Remove(name);
            if (o.Count > 0) note.Extra = o;
            return note;
        }

        internal static string Stamp(DateTime time)
        {
            return time.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        }

        internal static DateTime? ParseStamp(string text)
        {
            DateTime parsed;
            if (string.IsNullOrEmpty(text)) return null;
            if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out parsed)) return parsed;
            return null;
        }

        private static string Str(JObject o, string name, string fallback)
        {
            JToken t = o[name];
            return t != null && t.Type == JTokenType.String ? (string)t : fallback;
        }

        private static int Int(JObject o, string name, int fallback)
        {
            return (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, Long(o, name, fallback)));
        }

        private static long Long(JObject o, string name, long fallback)
        {
            JToken t = o[name];
            if (t == null || t.Type != JTokenType.Integer) return fallback;
            try { return (long)t; }
            catch (OverflowException) { throw new MemoryFormatException("The note has a number that is too large."); }
        }

        private static bool Bool(JObject o, string name)
        {
            JToken t = o[name];
            return t != null && t.Type == JTokenType.Boolean && (bool)t;
        }

        private static DateTime? Time(JObject o, string name)
        {
            JToken t = o[name];
            return t != null && t.Type == JTokenType.String ? ParseStamp((string)t) : null;
        }

        private static List<string> List(JObject o, string name)
        {
            var list = new List<string>();
            var array = o[name] as JArray;
            if (array == null) return list;
            foreach (JToken t in array)
                if (t.Type == JTokenType.String) list.Add((string)t);
            return list;
        }
    }

    /// <summary>JSON reading for the memory's files. Text that looks like a date stays text.</summary>
    internal static class MemoryJson
    {
        public static JObject ParseObject(string json)
        {
            using (var reader = new JsonTextReader(new StringReader(json ?? "")) { DateParseHandling = DateParseHandling.None, FloatParseHandling = FloatParseHandling.Double, MaxDepth = 32 })
            {
                JObject o = JObject.Load(reader);
                while (reader.Read())
                    if (reader.TokenType != JsonToken.Comment) throw new JsonReaderException("Text after the end of the JSON object.");
                return o;
            }
        }
    }
}
