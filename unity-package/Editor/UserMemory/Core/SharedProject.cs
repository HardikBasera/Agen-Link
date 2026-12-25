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
        /// <summary>The folder that holds .git. Empty when there is none, or when the search could not be finished.</summary>
        public string GitFolder = "";
    }

    /// <summary>The few file calls of the check, in one place. A test puts its own in to see every path that is touched.</summary>
    internal class GitFiles
    {
        public static readonly GitFiles Real = new GitFiles();

        public virtual bool FolderExists(string path) { return Directory.Exists(path); }
        public virtual bool FileExists(string path) { return File.Exists(path); }
        public virtual bool HasEntries(string folder) { return Directory.GetFileSystemEntries(folder).Length > 0; }

        /// <summary>
        /// True when the entry itself is a link: a symbolic link, a junction, or anything else that Windows calls a
        /// reparse point. Only the entry's own attributes are read, so the link is not followed. An entry that is
        /// not there is no link.
        /// </summary>
        public virtual bool IsLink(string path)
        {
            try
            {
                return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
            }
            catch (FileNotFoundException)
            {
                return false;
            }
            catch (DirectoryNotFoundException)
            {
                return false;
            }
        }

        /// <summary>Opens a file for reading without locking other programs out.</summary>
        public virtual Stream OpenRead(string path)
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
    }

    /// <summary>
    /// Tells whether a project lives in a git repository that has a remote. It only reads files: git is never run.
    /// It never throws. Whenever the answer cannot be worked out, it is the careful one: a repository, and shared.
    /// It never follows a path to another computer: opening a file there would hand the user's network login to
    /// whoever wrote that path into a downloaded project. For the same reason no link at or below .git is followed.
    /// </summary>
    internal static class SharedProject
    {
        /// <summary>
        /// The folder and at most this many folders above it are searched. An ordinary Windows path cannot be this
        /// deep, so the search reaches the top of the drive. If it ever stops earlier, the answer is the careful one.
        /// </summary>
        public const int MaxParents = 128;
        /// <summary>No more than this much of a git config file is read.</summary>
        public const int MaxConfigBytes = 256 * 1024;

        public static SharedInfo Detect(string projectFolder)
        {
            return Detect(projectFolder, GitFiles.Real);
        }

        internal static SharedInfo Detect(string projectFolder, GitFiles files)
        {
            var info = new SharedInfo();
            if (projectFolder == null || projectFolder.Trim().Length == 0) return info;
            string folder;
            try
            {
                folder = Path.GetFullPath(projectFolder);
            }
            catch (PathTooLongException)
            {
                return Careful(info);   // a real folder may be there
            }
            catch (Exception)
            {
                return info;   // not a path at all: there is no project folder to speak of
            }

            try
            {
                for (int level = 0; folder != null; level++)
                {
                    if (level > MaxParents) return Careful(info);   // stopped before the top: not known

                    // Without this a slash at the end would make "the parent" the same folder again.
                    string root = Path.GetPathRoot(folder) ?? "";
                    if (folder.Length > root.Length) folder = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

                    string dotGit = Path.Combine(folder, ".git");
                    bool isLink = files.IsLink(dotGit);   // asked first: the two calls below would go where a link leads
                    bool isFolder = !isLink && files.FolderExists(dotGit);
                    if (isLink || isFolder || files.FileExists(dotGit))
                    {
                        Careful(info);   // the careful answer, until the config says otherwise
                        info.GitFolder = folder;
                        if (isLink) return info;
                        string config = isFolder ? Path.Combine(dotGit, "config") : ConfigBehindFile(dotGit, folder, files);
                        info.HasRemote = config == null || LeadsThroughALink(config, folder, files) || ConfigHasRemote(config, files);
                        return info;
                    }

                    if (folder.Length <= root.Length) break;   // the top of the drive or of the share
                    string parent = Path.GetDirectoryName(folder);
                    if (parent != null && parent.Length >= folder.Length) return Careful(info);
                    folder = parent;
                }
            }
            catch (Exception)
            {
                // The search could not be finished, so nothing is known. If a .git was found, its folder stays.
                Careful(info);
            }
            return info;
        }

        private static SharedInfo Careful(SharedInfo info)
        {
            info.IsGitRepo = true;
            info.HasRemote = true;
            return info;
        }

        /// <summary>
        /// A .git that is a file ("gitdir: path", as worktrees and submodules have it) points to the real git folder.
        /// If that folder has a "commondir" file, the config is in the folder it names. Null when it cannot be worked
        /// out, and also when a path leads to another computer: that one is refused before any file call on it.
        /// </summary>
        private static string ConfigBehindFile(string dotGitFile, string folder, GitFiles files)
        {
            const string key = "gitdir:";
            bool cut;
            string text = ReadText(dotGitFile, 4096, out cut, files);
            if (text == null) return null;
            string line = FirstLine(text);
            if (!line.StartsWith(key, StringComparison.OrdinalIgnoreCase)) return null;
            string gitDir = Follow(folder, line.Substring(key.Length).Trim(), folder);
            if (gitDir == null) return null;

            string commonFile = Path.Combine(gitDir, "commondir");
            if (LeadsThroughALink(commonFile, folder, files)) return null;
            if (!files.FileExists(commonFile)) return Path.Combine(gitDir, "config");
            string common = ReadText(commonFile, 4096, out cut, files);
            if (common == null) return null;
            string commonDir = Follow(gitDir, FirstLine(common), folder);
            return commonDir == null ? null : Path.Combine(commonDir, "config");
        }

        /// <summary>
        /// The full path a .git file or a commondir file names: a full path stays as it is, a relative one counts from
        /// "from". Null when it names nothing, or a place on another computer. The text is checked as it was written
        /// and again as a full path, each time before anything is done with it.
        /// </summary>
        private static string Follow(string from, string written, string home)
        {
            if (written.Length == 0 || IsElsewhere(written, home)) return null;
            string full = Path.GetFullPath(Path.Combine(from, written));
            return IsElsewhere(full, home) ? null : full;
        }

        /// <summary>
        /// True when an entry on the way to this path, or the path itself, is a link. It is read from the top of the
        /// drive down, one entry at a time, and stops at the first link, so nothing behind a link is ever touched: the
        /// link may lead to another computer. The folder that holds .git and the folders above it may be links (a
        /// cloud folder, for one): the user opened the project there.
        /// </summary>
        private static bool LeadsThroughALink(string path, string home, GitFiles files)
        {
            string full = Path.GetFullPath(path);
            string above = Path.GetFullPath(home).TrimEnd('\\', '/') + "\\";
            int at = (Path.GetPathRoot(full) ?? "").Length;
            while (at < full.Length)
            {
                if (IsSlash(full[at]))
                {
                    at++;
                    continue;
                }
                int end = NextSlash(full, at);
                if (end < 0) end = full.Length;
                string entry = full.Substring(0, end);
                if (!above.StartsWith(entry + "\\", StringComparison.OrdinalIgnoreCase) && files.IsLink(entry)) return true;
                at = end;
            }
            return false;
        }

        /// <summary>
        /// True for a path that starts with two slashes of either kind: a network share, or a device form such as
        /// "\\?\" and "\\.\" (and "\??\", which Windows reads the same way). Only the share that the project itself
        /// lives on is not "elsewhere".
        /// </summary>
        internal static bool IsElsewhere(string path, string home)
        {
            if (path == null || path.Length < 2 || !IsSlash(path[0])) return false;
            if (path.Length >= 4 && path[1] == '?' && path[2] == '?' && IsSlash(path[3])) return true;
            if (!IsSlash(path[1])) return false;   // one slash: a path on a drive of this computer
            string share = ShareOf(path);
            return share == null || !string.Equals(share, ShareOf(home), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>"\\server\share" of a plain network path, with '\' between the parts. Null for anything else, device forms included.</summary>
        private static string ShareOf(string path)
        {
            if (path == null || path.Length < 5 || !IsSlash(path[0]) || !IsSlash(path[1]) || IsSlash(path[2])) return null;
            int serverEnd = NextSlash(path, 2);
            if (serverEnd < 0) return null;
            int shareEnd = NextSlash(path, serverEnd + 1);
            if (shareEnd < 0) shareEnd = path.Length;
            string server = path.Substring(2, serverEnd - 2);
            string share = path.Substring(serverEnd + 1, shareEnd - serverEnd - 1);
            if (share.Length == 0 || server == "?" || server == ".") return null;
            return "\\\\" + server + "\\" + share;
        }

        private static bool IsSlash(char c)
        {
            return c == '\\' || c == '/';
        }

        private static int NextSlash(string path, int from)
        {
            return from >= path.Length ? -1 : path.IndexOfAny(new[] { '\\', '/' }, from);
        }

        /// <summary>
        /// True when the config has a remote section, and also when it cannot be read or is too long to read in full.
        /// Git takes remotes from a few other places too. They are not read; each of them gives the careful answer:
        /// settings pulled in from another file, a branch that names an address in place of a remote, and remote
        /// files written the old way beside the config.
        /// </summary>
        private static bool ConfigHasRemote(string configPath, GitFiles files)
        {
            bool cut;
            string text = ReadText(configPath, MaxConfigBytes, out cut, files);
            if (text == null) return true;
            string section = "";
            foreach (string raw in text.Split(new[] { '\n', '\r' }))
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
            return cut || HasOldStyleRemote(configPath, files);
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
        /// for each worktree, or a branch (or the default for sending) that names an address or a path and not a
        /// remote's name.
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
            if ((section == "branch" && (key == "remote" || key == "pushremote")) || (section == "remote" && key == "pushdefault"))
                return value.IndexOfAny(new[] { '/', ':', '\\' }) >= 0;
            return false;
        }

        /// <summary>Old versions of git wrote each remote as a file in "remotes" or "branches" beside the config. Git still reads them.</summary>
        private static bool HasOldStyleRemote(string configPath, GitFiles files)
        {
            try
            {
                string gitFolder = Path.GetDirectoryName(configPath);
                if (string.IsNullOrEmpty(gitFolder)) return false;
                foreach (string name in new[] { "remotes", "branches" })
                {
                    string folder = Path.Combine(gitFolder, name);
                    if (files.IsLink(folder)) return true;   // not followed: the careful answer
                    if (files.FolderExists(folder) && files.HasEntries(folder)) return true;
                }
                return false;
            }
            catch (Exception)
            {
                return true;   // a folder that may not be read: the careful answer
            }
        }

        /// <summary>
        /// A line such as [remote "origin"], in any case and with any spacing. The old form [remote.origin] counts
        /// too, and so does [svn-remote "svn"]: commits are sent to that server as well.
        /// </summary>
        private static bool IsRemoteSection(string line)
        {
            string s = line.Trim();
            if (s.Length == 0 || s[0] != '[') return false;
            s = s.Substring(1).TrimStart();
            foreach (string word in new[] { "remote", "svn-remote" })
            {
                if (s.Length <= word.Length || !s.StartsWith(word, StringComparison.OrdinalIgnoreCase)) continue;
                char next = s[word.Length];
                if (next == '"' || next == '.' || char.IsWhiteSpace(next)) return true;
            }
            return false;
        }

        private static string FirstLine(string text)
        {
            int end = text.IndexOfAny(new[] { '\n', '\r' });
            return (end < 0 ? text : text.Substring(0, end)).Trim();
        }

        /// <summary>Reads up to maxBytes of a file as text. Null when it cannot be read.</summary>
        private static string ReadText(string path, int maxBytes, out bool cut, GitFiles files)
        {
            cut = false;
            try
            {
                using (Stream stream = files.OpenRead(path))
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
