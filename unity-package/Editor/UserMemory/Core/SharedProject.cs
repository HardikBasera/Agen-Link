using System;
using System.IO;
using System.Text;

namespace AgenLink.UserMemory
{
    /// <summary>What was found out about a project folder and git.</summary>
    internal sealed class SharedInfo
    {
        /// <summary>A .git was found in the folder or in one of its parents.</summary>
        public bool IsGitRepo;
        /// <summary>The repository names another place it is sent to, so other people may see the project's files.</summary>
        public bool HasRemote;
        /// <summary>The folder that holds .git. Empty when there is none.</summary>
        public string GitFolder = "";
    }

    /// <summary>
    /// Tells whether a project lives in a git repository that has a remote. It only reads files: git is never run.
    /// It never throws. When a .git is there but its settings cannot be read, the answer is the careful one: shared.
    /// </summary>
    internal static class SharedProject
    {
        /// <summary>How many folders above the project are searched.</summary>
        public const int MaxParents = 6;
        /// <summary>No more than this much of a git config file is read.</summary>
        public const int MaxConfigBytes = 256 * 1024;

        public static SharedInfo Detect(string projectFolder)
        {
            var info = new SharedInfo();
            try
            {
                if (projectFolder == null || projectFolder.Trim().Length == 0) return info;
                string folder = Path.GetFullPath(projectFolder);
                for (int level = 0; level <= MaxParents && folder != null; level++)
                {
                    // Without this a slash at the end would make "the parent" the same folder again.
                    string root = Path.GetPathRoot(folder) ?? "";
                    if (folder.Length > root.Length) folder = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

                    string dotGit = Path.Combine(folder, ".git");
                    bool isFolder = Directory.Exists(dotGit);
                    if (isFolder || File.Exists(dotGit))
                    {
                        info.IsGitRepo = true;
                        info.GitFolder = folder;
                        info.HasRemote = true;   // the careful answer, until the config says otherwise
                        string config = isFolder ? Path.Combine(dotGit, "config") : ConfigBehindFile(dotGit, folder);
                        info.HasRemote = config == null || ConfigHasRemote(config);
                        return info;
                    }
                    folder = Path.GetDirectoryName(folder);
                }
            }
            catch (Exception)
            {
                // A path that cannot be used, or a folder that may not be read. If a .git was found, HasRemote is still true.
            }
            return info;
        }

        /// <summary>
        /// A .git that is a file ("gitdir: path", as worktrees and submodules have it) points to the real git folder.
        /// If that folder has a "commondir" file, the config is in the folder it names. Null when it cannot be worked out.
        /// </summary>
        private static string ConfigBehindFile(string dotGitFile, string folder)
        {
            const string key = "gitdir:";
            bool cut;
            string text = ReadText(dotGitFile, 4096, out cut);
            if (text == null) return null;
            string line = FirstLine(text);
            if (!line.StartsWith(key, StringComparison.OrdinalIgnoreCase)) return null;
            string gitDir = line.Substring(key.Length).Trim();
            if (gitDir.Length == 0) return null;
            gitDir = Path.GetFullPath(Path.Combine(folder, gitDir));   // a full path stays as it is, a relative one counts from the folder

            string commonFile = Path.Combine(gitDir, "commondir");
            if (!File.Exists(commonFile)) return Path.Combine(gitDir, "config");
            string common = ReadText(commonFile, 4096, out cut);
            if (common == null) return null;
            common = FirstLine(common);
            if (common.Length == 0) return null;
            return Path.Combine(Path.GetFullPath(Path.Combine(gitDir, common)), "config");
        }

        /// <summary>
        /// True when the config has a remote section, and also when it cannot be read or is too long to read in full.
        /// Git takes remotes from a few other places too. They are not read; each of them gives the careful answer:
        /// settings pulled in from another file, a branch that names an address in place of a remote, and remote
        /// files written the old way beside the config.
        /// </summary>
        private static bool ConfigHasRemote(string configPath)
        {
            bool cut;
            string text = ReadText(configPath, MaxConfigBytes, out cut);
            if (text == null) return true;
            string section = "";
            foreach (string raw in text.Split(new[] { '\n' }))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                if (line[0] == '[')
                {
                    if (IsRemoteSection(line)) return true;
                    section = SectionName(line);
                    if (section == "include" || section == "includeif") return true;
                    int close = line.IndexOf(']');
                    line = close < 0 ? "" : line.Substring(close + 1).Trim();   // a setting may follow on the same line
                    if (line.Length == 0) continue;
                }
                if (NamesAnotherPlace(section, line)) return true;
            }
            return cut || HasOldStyleRemote(configPath);
        }

        /// <summary>The name of a section line such as [branch "main"], in lower case: "branch".</summary>
        private static string SectionName(string line)
        {
            var sb = new StringBuilder();
            for (int i = 1; i < line.Length; i++)
            {
                char c = line[i];
                if (sb.Length == 0 && char.IsWhiteSpace(c)) continue;
                if (!char.IsLetterOrDigit(c) && c != '-') break;
                sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        /// <summary>
        /// True for a setting that says a remote may be kept where this code does not look: a config file of its own
        /// for each worktree, or a branch whose remote is an address or a path and not a remote's name.
        /// </summary>
        private static bool NamesAnotherPlace(string section, string setting)
        {
            int equals = setting.IndexOf('=');
            string key = (equals < 0 ? setting : setting.Substring(0, equals)).Trim().ToLowerInvariant();
            string value = equals < 0 ? "true" : setting.Substring(equals + 1);
            int comment = value.IndexOfAny(new[] { '#', ';' });
            if (comment >= 0) value = value.Substring(0, comment);
            value = value.Trim().Trim('"').Trim().ToLowerInvariant();

            if (section == "extensions" && key == "worktreeconfig")
                return value != "false" && value != "no" && value != "off" && value != "0";
            if (section == "branch" && (key == "remote" || key == "pushremote"))
                return value.IndexOfAny(new[] { '/', ':', '\\' }) >= 0;
            return false;
        }

        /// <summary>Old versions of git wrote each remote as a file in "remotes" or "branches" beside the config. Git still reads them.</summary>
        private static bool HasOldStyleRemote(string configPath)
        {
            try
            {
                string gitFolder = Path.GetDirectoryName(configPath);
                if (string.IsNullOrEmpty(gitFolder)) return false;
                foreach (string name in new[] { "remotes", "branches" })
                {
                    string folder = Path.Combine(gitFolder, name);
                    if (Directory.Exists(folder) && Directory.GetFileSystemEntries(folder).Length > 0) return true;
                }
                return false;
            }
            catch (Exception)
            {
                return true;   // a folder that may not be read: the careful answer
            }
        }

        /// <summary>A line such as [remote "origin"], in any case and with any spacing. The old form [remote.origin] counts too.</summary>
        private static bool IsRemoteSection(string line)
        {
            const string word = "remote";
            string s = line.Trim();
            if (s.Length == 0 || s[0] != '[') return false;
            s = s.Substring(1).TrimStart();
            if (s.Length <= word.Length || !s.StartsWith(word, StringComparison.OrdinalIgnoreCase)) return false;
            char next = s[word.Length];
            return next == '"' || next == '.' || char.IsWhiteSpace(next);
        }

        private static string FirstLine(string text)
        {
            int end = text.IndexOfAny(new[] { '\n', '\r' });
            return (end < 0 ? text : text.Substring(0, end)).Trim();
        }

        /// <summary>Reads up to maxBytes of a file as text, without locking other programs out. Null when it cannot be read.</summary>
        private static string ReadText(string path, int maxBytes, out bool cut)
        {
            cut = false;
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    cut = stream.Length > maxBytes;
                    var buffer = new byte[(int)Math.Min(maxBytes, stream.Length)];
                    int filled = 0;
                    while (filled < buffer.Length)
                    {
                        int n = stream.Read(buffer, filled, buffer.Length - filled);
                        if (n <= 0) break;
                        filled += n;
                    }
                    return Encoding.UTF8.GetString(buffer, 0, filled).TrimStart('\uFEFF');
                }
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
