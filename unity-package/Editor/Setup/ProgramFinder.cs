using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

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
            string found = Existing(exe, folders).FirstOrDefault();
            foreach (EnvironmentVariableTarget target in PathOrder)
            {
                if (found != null) return found;   // a PATH is only read when needed
                found = Existing(exe, Split(Read(target))).FirstOrDefault();
            }
            return found;
        }

        /// <summary>
        /// Every <paramref name="exe"/> in the same order as <see cref="Find"/>, each once, for a caller that must
        /// skip a copy that is too old.
        /// </summary>
        public static List<string> FindAll(string exe, params string[] folders)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var found = new List<string>();
            found.AddRange(Existing(exe, folders).Where(seen.Add));
            foreach (EnvironmentVariableTarget target in PathOrder) found.AddRange(Existing(exe, Split(Read(target))).Where(seen.Add));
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

        /// <summary>Each <paramref name="exe"/> that exists in <paramref name="folders"/>, in order, found one at a time.</summary>
        private static IEnumerable<string> Existing(string exe, IEnumerable<string> folders)
        {
            if (folders == null) yield break;
            foreach (string folder in folders)
            {
                if (string.IsNullOrWhiteSpace(folder)) continue;
                string candidate = null;
                try { candidate = Path.GetFullPath(Path.Combine(folder.Trim(), exe)); }
                catch { /* malformed folder, such as one with a | in it */ }
                if (candidate != null && File.Exists(candidate)) yield return candidate;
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
