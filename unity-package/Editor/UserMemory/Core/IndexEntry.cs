using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace AgenLink.UserMemory
{
    /// <summary>How much a note has been used. Kept apart from the note so that reading never rewrites a note file.</summary>
    internal sealed class NoteUsage
    {
        /// <summary>How often an AI read the note in full.</summary>
        public int Uses;
        public DateTime LastUsed;
        /// <summary>How often the error this note is about came back after the note was written.</summary>
        public int Recurrences;
    }

    /// <summary>
    /// What the index keeps for one note: everything a search or the note list needs, without opening the note file.
    /// The index is a cache: it is rebuilt from the note files whenever it is missing, damaged or out of date.
    /// </summary>
    internal sealed class IndexEntry
    {
        public string Id;
        public string Type;
        public string Title = "";
        public string Summary = "";
        public string Status;
        public string Source;
        public string OriginProject = "";
        public bool Pinned;
        public List<string> Tags = new List<string>();
        public List<string> Triggers = new List<string>();
        public List<string> Scope = new List<string>();
        public List<string> Links = new List<string>();
        public int Helped;
        public int Wrong;
        public int Recurrences;
        public DateTime Created;
        public DateTime Updated;
        public long Rev;
        /// <summary>True when a newer Agen-Link wrote the note: shown and found, never rewritten.</summary>
        public bool Newer;
        /// <summary>Size and time of the note file when it was indexed. A difference means: read the file again.</summary>
        public long FileLength;
        public long FileTicks;
        /// <summary>Search words of the body with their counts. The body itself is not in the index.</summary>
        public Dictionary<string, int> BodyTerms = new Dictionary<string, int>();

        /// <summary>Room for the search code to keep prepared words. Never written to disk.</summary>
        internal object SearchCache;

        public static IndexEntry From(Note note, long fileLength, long fileTicks, Dictionary<string, int> bodyTerms)
        {
            return new IndexEntry
            {
                Id = note.Id,
                Type = note.Type,
                Title = note.Title ?? "",
                Summary = note.Summary ?? "",
                Status = note.Status,
                Source = note.Source,
                OriginProject = note.OriginProject ?? "",
                Pinned = note.Pinned,
                Tags = new List<string>(note.Tags ?? new List<string>()),
                Triggers = new List<string>(note.Triggers ?? new List<string>()),
                Scope = new List<string>(note.Scope ?? new List<string>()),
                Links = new List<string>(note.Links ?? new List<string>()),
                Helped = note.Helped,
                Wrong = note.Wrong,
                Recurrences = note.Recurrences,
                Created = note.Created,
                Updated = note.Updated,
                Rev = note.Rev,
                Newer = note.IsNewer,
                FileLength = fileLength,
                FileTicks = fileTicks,
                BodyTerms = bodyTerms ?? new Dictionary<string, int>(),
            };
        }

        public JObject ToJson()
        {
            var terms = new JObject();
            foreach (KeyValuePair<string, int> pair in BodyTerms) terms[pair.Key] = pair.Value;
            return new JObject
            {
                ["id"] = Id,
                ["type"] = Type,
                ["title"] = Title ?? "",
                ["summary"] = Summary ?? "",
                ["status"] = Status,
                ["source"] = Source,
                ["project"] = OriginProject ?? "",
                ["pinned"] = Pinned,
                ["tags"] = new JArray(Tags),
                ["triggers"] = new JArray(Triggers),
                ["scope"] = new JArray(Scope),
                ["links"] = new JArray(Links),
                ["helped"] = Helped,
                ["wrong"] = Wrong,
                ["recurrences"] = Recurrences,
                ["created"] = Note.Stamp(Created),
                ["updated"] = Note.Stamp(Updated),
                ["rev"] = Rev,
                ["newer"] = Newer,
                ["len"] = FileLength,
                ["ticks"] = FileTicks,
                ["terms"] = terms,
            };
        }

        /// <summary>Returns null for an entry that cannot be used; the caller then reads the note file again.</summary>
        public static IndexEntry FromJson(JObject o)
        {
            if (o == null) return null;
            string id = Text(o, "id");
            if (!Note.IsValidId(id)) return null;
            var entry = new IndexEntry
            {
                Id = id,
                Type = Text(o, "type"),
                Title = Text(o, "title") ?? "",
                Summary = Text(o, "summary") ?? "",
                Status = Text(o, "status"),
                Source = Text(o, "source"),
                OriginProject = Text(o, "project") ?? "",
                Pinned = Flag(o, "pinned"),
                Tags = Strings(o, "tags"),
                Triggers = Strings(o, "triggers"),
                Scope = Strings(o, "scope"),
                Links = Strings(o, "links"),
                Helped = (int)Number(o, "helped"),
                Wrong = (int)Number(o, "wrong"),
                Recurrences = (int)Number(o, "recurrences"),
                Created = Time(o, "created"),
                Updated = Time(o, "updated"),
                Rev = Number(o, "rev"),
                Newer = Flag(o, "newer"),
                FileLength = Number(o, "len"),
                FileTicks = Number(o, "ticks"),
            };
            if (entry.Type == null || entry.Status == null) return null;
            var terms = o["terms"] as JObject;
            if (terms != null)
                foreach (JProperty p in terms.Properties())
                    if (p.Value.Type == JTokenType.Integer) entry.BodyTerms[p.Name] = (int)p.Value;
            return entry;
        }

        private static string Text(JObject o, string name)
        {
            JToken t = o[name];
            return t != null && t.Type == JTokenType.String ? (string)t : null;
        }

        /// <summary>Reads a time whether the JSON reader left it as text or already turned it into a date.</summary>
        private static DateTime Time(JObject o, string name)
        {
            JToken t = o[name];
            if (t == null) return DateTime.MinValue;
            if (t.Type == JTokenType.Date) return ((DateTime)t).ToUniversalTime();
            return t.Type == JTokenType.String ? Note.ParseStamp((string)t) ?? DateTime.MinValue : DateTime.MinValue;
        }

        private static long Number(JObject o, string name)
        {
            JToken t = o[name];
            return t != null && t.Type == JTokenType.Integer ? (long)t : 0;
        }

        private static bool Flag(JObject o, string name)
        {
            JToken t = o[name];
            return t != null && t.Type == JTokenType.Boolean && (bool)t;
        }

        private static List<string> Strings(JObject o, string name)
        {
            var list = new List<string>();
            var array = o[name] as JArray;
            if (array == null) return list;
            foreach (JToken t in array)
                if (t.Type == JTokenType.String) list.Add((string)t);
            return list;
        }
    }
}
