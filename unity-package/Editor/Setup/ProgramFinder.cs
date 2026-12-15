using System;
using System.Collections.Generic;
using System.IO;

namespace AgenLink.Setup
{
    /// <summary>
    /// Finds programs, including ones installed after Unity started. Unity keeps the PATH it started with, so a fresh
    /// install is only on the User or Machine PATH that Windows keeps in the registry.
    /// </summary>
    internal static class ProgramFinder
    {
        /// <summary>Reads an environment variable with any %VARS% in it expanded. Replaceable in tests.</summary>
        internal static Func<string, EnvironmentVariableTarget, string> ReadPath = ReadExpanded;

        private static readonly EnvironmentVariableTarget[] PathOrder =
        {
            EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine,
        };

        /// <summary>
        /// First <paramref name="exe"/> in <paramref name="folders"/>, then on the process, User and Machine PATH.
        /// Null if none. Blank and malformed folders are skipped.
        /// </summary>
        public static string Find(string exe, params string[] folders)
        {
            List<string> all = FindAll(exe, folders);
            return all.Count > 0 ? all[0] : null;
        }

        /// <summary>
        /// Every <paramref name="exe"/> in the same order as <see cref="Find"/>, each once, for a caller that must
        /// skip a copy that is too old.
        /// </summary>
        public static List<string> FindAll(string exe, params string[] folders)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var found = new List<string>();
            AddFound(exe, folders, seen, found);
            foreach (EnvironmentVariableTarget target in PathOrder) AddFound(exe, Split(Read(target)), seen, found);
            return found;
        }

        /// <summary>
        /// The process PATH plus the User and Machine entries it lacks, for starting a helper that must see programs
        /// installed after Unity started. Each folder appears once, compared ignoring case and a trailing backslash.
        /// </summary>
        public static string FreshPath()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var entries = new List<string>();
            foreach (EnvironmentVariableTarget target in PathOrder)
            {
                foreach (string entry in Split(Read(target)))
                {
                    if (seen.Add(entry.TrimEnd('\\'))) entries.Add(entry);
                }
            }
            return string.Join(";", entries);
        }

        private static void AddFound(string exe, IEnumerable<string> folders, HashSet<string> seen, List<string> found)
        {
            if (folders == null) return;
            foreach (string folder in folders)
            {
                if (string.IsNullOrWhiteSpace(folder)) continue;
                try
                {
                    string candidate = Path.GetFullPath(Path.Combine(folder.Trim(), exe));
                    if (File.Exists(candidate) && seen.Add(candidate)) found.Add(candidate);
                }
                catch { /* malformed folder, such as one with a | in it */ }
            }
        }

        /// <summary>One PATH value. A PATH that can't be read counts as empty.</summary>
        private static string Read(EnvironmentVariableTarget target)
        {
            try { return ReadPath("PATH", target); }
            catch { return null; }
        }

        /// <summary>The non-blank entries of a PATH value, trimmed.</summary>
        private static List<string> Split(string pathValue)
        {
            var entries = new List<string>();
            if (string.IsNullOrEmpty(pathValue)) return entries;
            foreach (string raw in pathValue.Split(';'))
            {
                string entry = raw.Trim();
                if (entry.Length > 0) entries.Add(entry);
            }
            return entries;
        }

        private static string ReadExpanded(string name, EnvironmentVariableTarget target)
        {
            try
            {
                string value = Environment.GetEnvironmentVariable(name, target);
                return value == null ? null : Environment.ExpandEnvironmentVariables(value);
            }
            catch { return null; }   // a registry value we may not read
        }
    }
}
