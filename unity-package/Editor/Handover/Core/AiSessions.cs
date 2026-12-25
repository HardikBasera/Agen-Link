using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using AgenLink.UserMemory;

namespace AgenLink.Handover
{
    /// <summary>Reads conversations from an AI program's own session files. Read only, never blocks the program's own writing.</summary>
    internal interface IAiSessions
    {
        /// <summary>
        /// The conversations whose working folder is <paramref name="projectFolder"/> and in which the user wrote something between
        /// <paramref name="from"/> and <paramref name="to"/> (UTC), the one with the newest message first, each with the turns of that time only,
        /// already cleaned. Three facts per turn: the message with its time, the AI's last answer, the files it edited; and a reached
        /// limit where one plain field says so. Never throws.
        /// </summary>
        /// <param name="unreadable">True when a file of that folder and time could not be read, or shows no message although the AI answered.</param>
        /// <param name="read">What earlier calls read, kept by the caller: a file that did not change since is not read again.</param>
        List<Work> Find(string projectFolder, DateTime from, DateTime to, out bool unreadable, IDictionary<string, SessionFile> read = null);
    }

    internal static class AiSessions
    {
        /// <summary>What every text goes through, in this order. Fields, so tests can see that it happens.</summary>
        internal static Func<string, string> WithoutOurs = HandoverText.WithoutOurs, WithoutSecrets = SecretScrubber.CleanWords;
        /// <summary>The programs' own settings for another folder, such as CODEX_HOME.</summary>
        internal static Func<string, string> Setting = Environment.GetEnvironmentVariable;

        /// <param name="home">The user's profile folder; another one in tests.</param>
        /// <returns>Null for an AI whose files cannot be read.</returns>
        public static IAiSessions For(string ai, string home)
        {
            switch (ai)
            {
                case "claude": return new ClaudeSessions(home);
                case "codex": return new CodexSessions(home);
                case "antigravity": return new GeminiSessions(home);
                default: return null;
            }
        }

        /// <summary>"until 15:24", or "until 27 Dec 15:24" when that is not the day of <paramref name="at"/>. The user's local time.</summary>
        public static string Until(DateTime resets, DateTime at)
        {
            DateTime local = resets.ToLocalTime();
            return "until " + local.ToString(local.Date == at.ToLocalTime().Date ? "HH:mm" : "d MMM HH:mm", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>What the three readers share: which files, how many, and what is made of them. A reader serves one look: it lists a folder only once.</summary>
    internal abstract class SessionReader : IAiSessions
    {
        private const int MostFiles = 20;
        private readonly Dictionary<string, FileInfo[]> _lists = new Dictionary<string, FileInfo[]>();

        /// <summary>A file of that time is there, but nobody can say what is in it.</summary>
        protected bool Unread;

        /// <summary>The conversations that may hold a message of that time, the newest file first.</summary>
        /// <param name="project">The project's folder as <see cref="ProjectKey.Normalize"/> gives it.</param>
        protected abstract IEnumerable<SessionFile> Files(string project, DateTime from, DateTime to);

        protected FileInfo[] List(string folder, string pattern, SearchOption depth = SearchOption.TopDirectoryOnly)
        {
            FileInfo[] files;
            if (!_lists.TryGetValue(folder, out files)) _lists[folder] = files = Directory.Exists(folder) ? new DirectoryInfo(folder).GetFiles(pattern, depth) : new FileInfo[0];
            return files;
        }

        public List<Work> Find(string projectFolder, DateTime from, DateTime to, out bool unreadable, IDictionary<string, SessionFile> read = null)
        {
            var works = new List<Work>();
            var told = new HashSet<string>();   // a branched conversation begins with a copy of the old one
            Unread = false;
            try
            {
                string project = ProjectKey.Normalize(projectFolder);
                foreach (SessionFile found in Files(project, from, to).Take(MostFiles))
                {
                    SessionFile file = found, before;
                    string key = file.Source + " " + from.Ticks;
                    file.Stamp = JsonLines.Stamp(file.Source);
                    if (read != null && read.TryGetValue(key, out before) && before.Stamp == file.Stamp && before.End == file.End) file = before;
                    else file.Read(project, from, to);
                    if (read != null) read[key] = file;
                    Unread |= file.Unclear;
                    List<WorkTurn> turns = Enumerable.Reverse(file.Turns).Where(t => told.Add(t.At.Ticks + t.Asked)).ToList();
                    if (turns.Count > 0) works.Add(new Work { Id = file.Id.Replace("-", ""), Ai = file.Ai, View = Work.Terminal, Started = turns[0].At, Turns = turns });
                }
            }
            catch (Exception)
            {
                Unread = true;
            }
            unreadable = Unread;
            return works.OrderByDescending(HandoverRules.LastOf).ToList();
        }
    }
}
