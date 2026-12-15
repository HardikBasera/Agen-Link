using System.Text.RegularExpressions;

namespace AgenLink.Setup
{
    /// <summary>How far an installed program is behind its newest version.</summary>
    internal enum Age { Unknown, Current, Slightly, Clearly }

    /// <summary>What the makers' public addresses said about a program's newest version.</summary>
    internal sealed class Latest
    {
        /// <summary>The newest version, e.g. "2.1.347".</summary>
        public string Version;

        /// <summary>Claude only: the version Anthropic calls stable, which trails the newest one.</summary>
        public string Stable;

        /// <summary>Codex only: the newest listed model this Codex is missing, and the version it needs.</summary>
        public string NeededFor, NeededVersion;

        /// <summary>
        /// Codex only: whether OpenAI's model list was read. When it wasn't, a missing model can't be named, and the
        /// card says "Newer models may be missing." instead.
        /// </summary>
        public bool ModelsKnown;
    }

    /// <summary>Reads and compares version numbers, and decides when a program is clearly out of date.</summary>
    internal static class Versions
    {
        private static readonly Regex Triple = new Regex(@"(\d+)\.(\d+)\.(\d+)");

        /// <summary>The first a.b.c in the text, or null when there is none.</summary>
        public static int[] Parse(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            Match m = Triple.Match(text);
            if (!m.Success) return null;
            var parts = new int[3];
            for (int i = 0; i < 3; i++)
                if (!int.TryParse(m.Groups[i + 1].Value, out parts[i])) return null;   // too many digits
            return parts;
        }

        /// <summary>Negative when a is older than b, zero when equal, positive when newer.</summary>
        public static int Compare(int[] a, int[] b)
        {
            for (int i = 0; i < 3; i++)
                if (a[i] != b[i]) return a[i] < b[i] ? -1 : 1;
            return 0;
        }

        /// <summary>
        /// How far behind <paramref name="installed"/> (any text holding a version) is. "Clearly" earns a card
        /// with an Update button, "Slightly" only a small label, so the limits keep daily releases quiet:
        /// Claude older than its stable version; Codex older than a listed model needs, or 5 or more minor
        /// versions behind; Antigravity a minor version behind, or 10 or more behind in the last number.
        /// Programs that aren't checked (Node, GitHub CLI) are always Unknown.
        /// </summary>
        public static Age Judge(Program p, string installed, Latest latest)
        {
            if (p != Program.Claude && p != Program.Codex && p != Program.Antigravity) return Age.Unknown;
            int[] have = Parse(installed);
            if (have == null || latest == null) return Age.Unknown;

            int[] newest = Parse(latest.Version);
            int[] stable = Parse(latest.Stable);
            if (newest == null || (stable != null && Compare(stable, newest) > 0)) newest = stable;
            if (newest == null) return Age.Unknown;
            if (Compare(have, newest) >= 0) return Age.Current;

            switch (p)
            {
                case Program.Claude:
                    if (stable != null && Compare(have, stable) < 0) return Age.Clearly;
                    break;
                case Program.Codex:
                    int[] needed = Parse(latest.NeededVersion);
                    if (needed != null && Compare(have, needed) < 0) return Age.Clearly;
                    if (have[0] < newest[0] || newest[1] - have[1] >= 5) return Age.Clearly;
                    break;
                case Program.Antigravity:
                    if (have[0] < newest[0] || have[1] < newest[1]) return Age.Clearly;
                    if (newest[2] - have[2] >= 10) return Age.Clearly;
                    break;
            }
            return Age.Slightly;
        }
    }
}
