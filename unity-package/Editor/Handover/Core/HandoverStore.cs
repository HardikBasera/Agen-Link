using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AgenLink.UserMemory;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AgenLink.Handover
{
    /// <summary>
    /// The works of one project, one protected file each, in %LOCALAPPDATA%\AgenLink\handover\[project key]. Never throws for a
    /// missing, damaged or locked file: such a work is simply not there.
    /// </summary>
    internal sealed class HandoverStore
    {
        /// <summary>A work is deleted this many days after it was last written.</summary>
        public const int KeepDays = 30;
        /// <summary>Of one project, only this many works are kept, the newest.</summary>
        public const int KeepWorks = 50;
        public const int MaxTurns = 200, FirstTurnsKept = 5, MaxAsked = 4000, MaxSaid = 6000, MaxChanges = 200;
        private const int Format = 1;
        private const string LineName = "line.bin", OffName = "off.flag", SwitchedName = "switched.flag";

        private readonly string _root, _folder;
        private readonly long _made;
        private readonly IKeyProtector _protector;

        /// <param name="root">%LOCALAPPDATA%\AgenLink\handover; another folder in tests.</param>
        public HandoverStore(string root, string projectFolder, IKeyProtector protector)
        {
            _root = root;
            _folder = Path.Combine(root, ProjectKey.Of(projectFolder));
            _made = MadeAt(projectFolder);
            _protector = protector;
        }

        /// <summary>Writes a work. False when it could not be written.</summary>
        public bool Save(Work work) => ValidId(work.Id) && Write(work.Id + ".bin", ToJson(work));

        /// <summary>All works kept for this project, any order. Terminal works have no turns yet.</summary>
        public List<Work> Load()
        {
            var works = new List<Work>();
            DateTime gone = Gone();
            foreach (string file in Files(_folder))
            {
                if (!file.EndsWith(".bin", StringComparison.OrdinalIgnoreCase)) continue;
                Work work = Find(Path.GetFileNameWithoutExtension(file));
                if (work != null && work.Started < gone) TryDelete(file);
                else if (work != null) works.Add(work);
            }
            return works;
        }

        /// <summary>The work with this id, or null.</summary>
        public Work Find(string id)
        {
            if (!ValidId(id)) return null;
            try
            {
                JObject o = Open(id + ".bin");
                Work work = o == null ? null : FromJson(o);
                return work != null && work.Id == id ? work : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>New chat: draws the line under everything done up to <paramref name="at"/> (UTC).</summary>
        public bool DrawLine(DateTime at) => Write(LineName, new JObject { ["at"] = at.Ticks, ["gone"] = Gone().Ticks });

        /// <summary>Nothing done up to here is told: the last New chat, or the last use of the switch. The default value when there was neither.</summary>
        /// <param name="now">Taken when New chat's file is there but says nothing: in doubt nothing is told.</param>
        public DateTime Line(DateTime now)
        {
            DateTime line = default, switched = SwitchedAt(_root);
            try
            {
                JObject o = Open(LineName);
                if (o != null) line = Time(o, "at");
            }
            catch (IOException)
            {
                line = now;   // in use for a moment
            }
            catch (Exception)
            {
                line = now;   // damaged: it is drawn again
                DrawLine(now);
            }
            return line > switched ? line : switched;
        }

        /// <summary>The file whose time the terminal host keeps current while that Terminal runs.</summary>
        public string LiveFile(string id) => Path.Combine(_folder, id + ".live");

        /// <summary>Until when that Terminal ran (UTC); the default value when nothing says so.</summary>
        public DateTime LiveUntil(string id)
        {
            try
            {
                var file = new FileInfo(LiveFile(id));
                return file.Exists ? file.LastWriteTimeUtc : default;
            }
            catch (Exception)
            {
                return default;
            }
        }

        /// <summary>"Delete the record": every work of this project goes. The line of New chat stays.</summary>
        /// <returns>False when a file is in use and nothing keeps its words from being told later.</returns>
        public bool DeleteProject(DateTime now)
        {
            bool all = true;
            foreach (string file in Files(_folder))
                if (Path.GetFileName(file) != LineName) all &= TryDelete(file);
            return all || Write(LineName, new JObject { ["at"] = now.Ticks, ["gone"] = now.Ticks });
        }

        /// <summary>Whether a work is kept. One whose file can't be read now is; one that was deleted while its file was in use isn't.</summary>
        public bool Has(string id)
        {
            if (!File.Exists(Path.Combine(_folder, id + ".bin"))) return false;
            Work work = Find(id);
            return work == null || work.Started >= Gone();
        }

        /// <summary>What began before this time was deleted; a file that was in use then goes when the works are loaded.</summary>
        private DateTime Gone()
        {
            DateTime gone = default, switched = SwitchedAt(_root);
            try
            {
                JObject o = Open(LineName);
                if (o != null) gone = Time(o, "gone");
            }
            catch (Exception)
            {
                // In use or damaged: then nothing at all is told, see Line.
            }
            return gone > switched ? gone : switched;
        }

        /// <summary>In every project: removes works that are too old or too many, and folders without any. While it is switched off, everything.</summary>
        public static void DeleteOld(string root, DateTime now)
        {
            bool off = IsOff(root);
            foreach (string folder in Folders(root))
            {
                List<string> files = Files(folder).Where(f => Path.GetFileName(f) != LineName).OrderByDescending(WrittenAt).ToList();
                int works = 0, left = 0;
                foreach (string file in files)
                {
                    bool tooMany = file.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) && ++works > KeepWorks;
                    bool goes = off || tooMany || now - WrittenAt(file) > TimeSpan.FromDays(KeepDays);
                    if (!goes || !TryDelete(file)) left++;
                }
                if (left > 0) continue;
                TryDelete(Path.Combine(folder, LineName));   // a line under nothing
                try
                {
                    Directory.Delete(folder);
                }
                catch (Exception)
                {
                    // Something else lies in it: not ours to delete.
                }
            }
        }

        /// <summary>The switch: off.flag in the root.</summary>
        public static bool IsOff(string root) => File.Exists(Path.Combine(root, OffName));

        /// <summary>
        /// When the switch was last used (UTC); the default value when it never was. It is the date of an empty file that stays: by it the
        /// other open projects learn that they must forget too, also when they look only after it was switched on again.
        /// </summary>
        public static DateTime SwitchedAt(string root)
        {
            var file = new FileInfo(Path.Combine(root, SwitchedName));
            return file.Exists ? file.LastWriteTimeUtc : default;
        }

        /// <summary>Uses the switch. Every record of every project goes, also when it goes on again: something may have been in use before.</summary>
        public static void SetOff(string root, bool off, DateTime now)
        {
            string flag = Path.Combine(root, OffName), switched = Path.Combine(root, SwitchedName);
            if (!off && !File.Exists(flag)) return;   // it is on
            Directory.CreateDirectory(root);
            if (off) File.WriteAllText(flag, "");
            File.WriteAllText(switched, "");
            File.SetLastWriteTimeUtc(switched, now);
            foreach (string folder in Folders(root))
                foreach (string file in Files(folder)) TryDelete(file);
            if (!off) File.Delete(flag);
        }

        // ---- files -------------------------------------------------------------------------------------------------

        private bool Write(string name, JObject o)
        {
            try
            {
                o["v"] = Format;
                o["made"] = _made;
                byte[] bytes = _protector.Protect(new UTF8Encoding(false).GetBytes(o.ToString(Formatting.None)));
                MemoryFiles.WriteAtomic(Path.Combine(_folder, name), bytes, once: true);
                return true;
            }
            catch (Exception)
            {
                return false;   // a full disk or a locked file: the user's work goes on without a record
            }
        }

        /// <summary>
        /// Null for a file that is missing, from another project that once lay at this path, or from a newer Agen-Link; it throws for one that
        /// is in use or damaged. Such files are left alone; they go when they are too old.
        /// </summary>
        private JObject Open(string name)
        {
            string path = Path.Combine(_folder, name);
            if (!File.Exists(path)) return null;   // the shared reader would wait a moment for it
            JObject o = JObject.Parse(new UTF8Encoding(false, true).GetString(_protector.Unprotect(MemoryFiles.ReadShared(path))));
            return (long?)o["made"] == _made && (int?)o["v"] == Format ? o : null;
        }

        private static string[] Files(string folder)
        {
            try
            {
                return Directory.Exists(folder) ? Directory.GetFiles(folder) : new string[0];
            }
            catch (Exception)
            {
                return new string[0];
            }
        }

        private static string[] Folders(string root)
        {
            try
            {
                return Directory.Exists(root) ? Directory.GetDirectories(root) : new string[0];
            }
            catch (Exception)
            {
                return new string[0];
            }
        }

        private static DateTime WrittenAt(string file)
        {
            try
            {
                return File.GetLastWriteTimeUtc(file);
            }
            catch (Exception)
            {
                return DateTime.MaxValue;   // cannot be asked now, so it is not called old
            }
        }

        /// <summary>False when it is still there, because another program has it open.</summary>
        private static bool TryDelete(string path)
        {
            try
            {
                File.Delete(path);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>When the project's Assets folder was made: tells apart two projects that lay at the same path one after the other.</summary>
        private static long MadeAt(string projectFolder)
        {
            try
            {
                return Directory.GetCreationTimeUtc(Path.Combine(projectFolder, "Assets")).Ticks;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        private static bool ValidId(string id) => id != null && id.Length >= 8 && id.Length <= 40 && id.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'));

        // ---- JSON --------------------------------------------------------------------------------------------------

        internal static JObject ToJson(Work work)
        {
            IEnumerable<WorkTurn> turns = work.Turns;
            if (work.Turns.Count > MaxTurns) turns = work.Turns.Take(FirstTurnsKept).Concat(work.Turns.Skip(work.Turns.Count - (MaxTurns - FirstTurnsKept)));
            return new JObject
            {
                ["id"] = work.Id, ["ai"] = work.Ai, ["view"] = work.View, ["scene"] = work.Scene, ["started"] = work.Started.Ticks, ["told"] = work.Told.Ticks,
                ["outFrom"] = work.LeftOutFrom.Ticks, ["outTo"] = work.LeftOutTo.Ticks, ["unfinished"] = new JArray(work.Unfinished), ["notes"] = new JArray(work.Notes),
                ["turns"] = new JArray(turns.Select(t => new JObject
                {
                    ["at"] = t.At.Ticks, ["key"] = t.Key, ["asked"] = HandoverText.Shorten(t.Asked ?? "", MaxAsked), ["said"] = HandoverText.Shorten(t.Said ?? "", MaxSaid), ["end"] = t.End.ToString(), ["note"] = t.EndNote, ["undone"] = t.Undone,
                    ["refused"] = new JArray(t.Refused), ["failed"] = new JArray(t.Failed), ["open"] = new JArray(t.Open),
                    ["changes"] = new JArray(t.Changes.Take(MaxChanges).Select(c => new JObject
                    {
                        ["verb"] = c.Verb, ["name"] = c.Name, ["scene"] = c.InScene, ["time"] = c.FileTime.Ticks, ["size"] = c.FileSize,
                    })),
                })),
            };
        }

        internal static Work FromJson(JObject o)
        {
            var work = new Work
            {
                Id = Text(o, "id"), Ai = Text(o, "ai"), View = Text(o, "view"), Scene = Text(o, "scene"), Started = Time(o, "started"), Told = Time(o, "told"),
                LeftOutFrom = Time(o, "outFrom"), LeftOutTo = Time(o, "outTo"), Unfinished = Texts(o, "unfinished"), Notes = Texts(o, "notes"),
            };
            foreach (JObject t in Objects(o, "turns"))
            {
                TurnEnd end;
                work.Turns.Add(new WorkTurn
                {
                    At = Time(t, "at"), Key = Text(t, "key"), Asked = Text(t, "asked"), Said = Text(t, "said"), EndNote = Text(t, "note"), Undone = (bool?)t["undone"] == true,
                    End = Enum.TryParse(Text(t, "end"), out end) ? end : TurnEnd.Unknown, Refused = Texts(t, "refused"), Failed = Texts(t, "failed"), Open = Texts(t, "open"),
                    Changes = Objects(t, "changes").Select(c => new WorkChange
                    {
                        Verb = Text(c, "verb"), Name = Text(c, "name"), InScene = (bool?)c["scene"] == true, FileTime = Time(c, "time"), FileSize = (long?)c["size"] ?? 0,
                    }).ToList(),
                });
            }
            return work;
        }

        private static string Text(JObject o, string name) => (o[name] as JValue)?.Value as string ?? "";
        private static List<string> Texts(JObject o, string name) => (o[name] as JArray ?? new JArray()).Where(t => t.Type == JTokenType.String).Select(t => (string)t).ToList();
        private static IEnumerable<JObject> Objects(JObject o, string name) => (o[name] as JArray ?? new JArray()).OfType<JObject>();

        private static DateTime Time(JObject o, string name)
        {
            long ticks = (long?)o[name] ?? 0;
            return ticks <= 0 || ticks > DateTime.MaxValue.Ticks ? default : new DateTime(ticks, DateTimeKind.Utc);
        }
    }
}
