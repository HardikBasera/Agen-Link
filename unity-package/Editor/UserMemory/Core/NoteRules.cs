using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AgenLink.UserMemory
{
    /// <summary>The answer of a rule: fine, or refused with a short plain reason for the user or the AI.</summary>
    internal sealed class RuleResult
    {
        public bool Ok;
        /// <summary>Why it was refused. Null when fine. Never repeats the note's text.</summary>
        public string Problem;

        /// <summary>A new object every time, so one caller cannot change the answer another caller gets.</summary>
        public static RuleResult Good
        {
            get { return new RuleResult { Ok = true }; }
        }

        public static RuleResult Bad(string problem)
        {
            return new RuleResult { Ok = false, Problem = problem };
        }
    }

    /// <summary>
    /// What a note must look like before it is stored: clean text, sizes within the limits, and nothing in it that
    /// could steer an AI that reads it later. Text over a limit is refused, never cut, so the writer shortens it.
    /// No state: every method may be called from any thread.
    /// </summary>
    internal static class NoteRules
    {
        public const int MaxTitle = 100, MaxSummary = 200, MaxBody = 1500, MaxTags = 6, MaxTriggers = 6, MaxScope = 5, MaxLinks = 5, MaxTagLength = 30, MaxTriggerLength = 60;
        public const int MinTriggerLength = 3, MaxScopeLength = 20;

        /// <summary>A field more than this many times over its limit is refused as it is, before any cleaning.</summary>
        internal const int RawFactor = 8;
        /// <summary>The longest single text the safety check reads. Longer than any note may be, so nothing real is lost.</summary>
        internal const int MaxCheckedLength = RawFactor * MaxBody;
        /// <summary>The longest run of accents (combining marks) that is kept. The limit Unicode gives for text that is handled in pieces.</summary>
        internal const int MaxMarksInARow = 30;
        /// <summary>How much text is put together in one go. The system's own routine takes the square of the length in time.</summary>
        private const int ComposePiece = 512;

        // The refusals of CheckSafe. Fixed sentences: they never repeat the text that was found.
        internal const string NotChecked = "The note could not be checked, so it was not saved.";
        internal const string NoInstructions = "This reads like an instruction to an AI. Write the note as a plain fact instead.";
        internal const string NoCommands = "A note is knowledge, not a command to run. Describe the step in words instead.";
        internal const string NoControlTokens = "Leave chat markers and model control tokens out of a note.";
        internal const string NoHtml = "Leave HTML tags out of a note. Use plain text instead.";
        internal const string NoImages = "Leave pictures out of a note. Describe the picture in words instead.";
        internal const string NoWebAddresses = "Leave web addresses out of a note. Name the page instead.";

        // ------------------------------------------------------------ cleaning

        /// <summary>
        /// One clean line. Control, invisible and direction-changing characters are removed, characters are composed
        /// (NFC), tabs and line breaks become one space, runs of white space become one space, the ends are trimmed.
        /// </summary>
        public static string CleanLine(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string text = Tidy(s);
            var sb = new StringBuilder(text.Length);
            bool gap = false;
            foreach (char c in text)
            {
                if (char.IsWhiteSpace(c))
                {
                    gap = true;
                    continue;
                }
                if (gap && sb.Length > 0) sb.Append(' ');
                gap = false;
                sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Clean text of several lines. The same characters are removed as in <see cref="CleanLine"/>. Every kind of
        /// line break becomes a line feed, spaces at the end of a line go, at most one empty line in a row stays,
        /// spaces at the start of a line stay (code indentation), and the whole text is trimmed.
        /// </summary>
        public static string CleanBody(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string text = Tidy(s);
            var sb = new StringBuilder(text.Length);
            bool emptyLineOwed = false;
            foreach (string raw in text.Split(new[] { '\n' }))
            {
                string line = CleanBodyLine(raw, sb.Length > 0);
                if (line.Length == 0)
                {
                    emptyLineOwed = sb.Length > 0;
                    continue;
                }
                if (sb.Length > 0) sb.Append(emptyLineOwed ? "\n\n" : "\n");
                emptyLineOwed = false;
                sb.Append(line);
            }
            return sb.ToString();
        }

        /// <summary>One line of a body: white space at the start is kept as spaces (unless told otherwise), runs inside become one space, the end is trimmed.</summary>
        private static string CleanBodyLine(string raw, bool keepIndent)
        {
            var sb = new StringBuilder(raw.Length);
            int indent = 0;
            bool started = false, gap = false;
            foreach (char c in raw)
            {
                if (char.IsWhiteSpace(c))
                {
                    if (started) gap = true;
                    else indent++;
                    continue;
                }
                if (!started)
                {
                    if (keepIndent) sb.Append(' ', indent);
                    started = true;
                }
                else if (gap)
                {
                    sb.Append(' ');
                }
                gap = false;
                sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Drops what must never be stored and makes line breaks and tabs simple: every kind of line break becomes
        /// '\n', a tab becomes a space. Halves of a character pair that lost their partner are dropped.
        /// </summary>
        private static string Strip(string s)
        {
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (char.IsHighSurrogate(c))
                {
                    if (i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                    {
                        int code = char.ConvertToUtf32(c, s[i + 1]);
                        // U+E0000..U+E007F are "tag" characters: invisible, and able to hide a whole message.
                        if (code < 0xE0000 || code > 0xE007F) sb.Append(c).Append(s[i + 1]);
                        i++;
                    }
                    continue;
                }
                if (char.IsLowSurrogate(c)) continue;
                if (c == '\r')
                {
                    if (i + 1 < s.Length && s[i + 1] == '\n') i++;
                    sb.Append('\n');
                }
                else if (c == '\n' || c == '\u000B' || c == '\u000C' || c == '\u0085' || c == '\u2028' || c == '\u2029')
                {
                    sb.Append('\n');
                }
                else if (c == '\t')
                {
                    sb.Append(' ');
                }
                else if (!IsRemoved(c))
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        private static bool IsRemoved(char c)
        {
            if (c < 0x20 || (c >= 0x7F && c <= 0x9F)) return true;   // control characters: C0, DEL, C1
            if (c == 0x00AD || c == 0xFEFF) return true;             // soft hyphen, zero width no-break space
            if (c >= 0x200B && c <= 0x200F) return true;             // zero width characters, left-to-right and right-to-left marks
            if (c >= 0x202A && c <= 0x202E) return true;             // direction embedding and override
            if (c >= 0x2060 && c <= 0x206F) return true;             // word joiner, invisible operators, direction isolates
            if (c == 0x061C || c == 0x180E) return true;             // two more invisible marks of the same kind
            return false;
        }

        /// <summary>
        /// What both cleaners start with: unwanted characters dropped, long runs of accents cut, characters composed.
        /// The run is cut again at the end, because a few letters are stored in two parts and add one accent.
        /// </summary>
        private static string Tidy(string s)
        {
            return LimitMarks(Compose(LimitMarks(Strip(s))));
        }

        /// <summary>
        /// Keeps at most thirty accents in a row and drops the rest of the run. No language needs more, and putting
        /// characters together takes seconds for a run of thousands.
        /// </summary>
        private static string LimitMarks(string s)
        {
            StringBuilder sb = null;
            int run = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                bool pair = char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]);
                run = c >= 0x0300 && IsMark(CharUnicodeInfo.GetUnicodeCategory(s, i)) ? run + 1 : 0;
                if (run > MaxMarksInARow)
                {
                    if (sb == null) sb = new StringBuilder(s.Length).Append(s, 0, i);
                }
                else if (sb != null)
                {
                    sb.Append(c);
                    if (pair) sb.Append(s[i + 1]);
                }
                if (pair) i++;
            }
            return sb == null ? s : sb.ToString();
        }

        private static bool IsMark(UnicodeCategory category)
        {
            return category == UnicodeCategory.NonSpacingMark || category == UnicodeCategory.SpacingCombiningMark || category == UnicodeCategory.EnclosingMark;
        }

        /// <summary>
        /// Composes the text (NFC) piece by piece, so the time stays in step with the length. A piece ends only in
        /// front of a character that never joins the one before it, so the pieces give the same result as the whole.
        /// </summary>
        private static string Compose(string s)
        {
            // Text with nothing from U+0300 on holds no accent that could join a letter: it is composed already.
            int plain = 0;
            while (plain < s.Length && s[plain] < 0x0300) plain++;
            if (plain == s.Length) return s;
            if (s.Length <= ComposePiece) return ComposeOne(s);

            var sb = new StringBuilder(s.Length);
            int from = 0;
            while (from < s.Length)
            {
                int to = Math.Min(s.Length, from + ComposePiece);
                int last = Math.Min(s.Length, to + ComposePiece);
                while (to < last && !StartsAPiece(s, to)) to++;
                if (to < s.Length && char.IsLowSurrogate(s[to])) to++;   // never between the two halves of one character
                sb.Append(ComposeOne(s.Substring(from, to - from)));
                from = to;
            }
            return sb.ToString();
        }

        /// <summary>True when this character never joins the one before it: it is no accent and no Korean letter of the joining kind.</summary>
        private static bool StartsAPiece(string s, int i)
        {
            char c = s[i];
            if (c < 0x0300) return true;
            if (char.IsLowSurrogate(c)) return false;
            if ((c >= 0x1160 && c <= 0x11FF) || (c >= 0xD7B0 && c <= 0xD7FF)) return false;
            return !IsMark(CharUnicodeInfo.GetUnicodeCategory(s, i));
        }

        private static string ComposeOne(string s)
        {
            try
            {
                return s.Normalize(NormalizationForm.FormC);
            }
            catch (ArgumentException)
            {
                // A character this system cannot compose. Everything else is still cleaned.
                return s;
            }
        }

        /// <summary>
        /// A copy for the safety check only. Wide and other look-alike spellings become the plain character; accents,
        /// characters that do not show and characters this system does not know are dropped. So none of them can
        /// split a phrase or an address to hide it. The stored text is never changed by this.
        /// </summary>
        private static string Fold(string s)
        {
            string wide;
            try
            {
                wide = s.Normalize(NormalizationForm.FormKD);
            }
            catch (ArgumentException)
            {
                wide = s;
            }

            var sb = new StringBuilder(wide.Length);
            for (int i = 0; i < wide.Length; i++)
            {
                char c = wide[i];
                if (char.IsHighSurrogate(c) && i + 1 < wide.Length && char.IsLowSurrogate(wide[i + 1]))
                {
                    if (!IsHidden(char.ConvertToUtf32(c, wide[i + 1]), CharUnicodeInfo.GetUnicodeCategory(wide, i))) sb.Append(c).Append(wide[i + 1]);
                    i++;
                }
                else if (!IsHidden(c, char.GetUnicodeCategory(c)))
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        private static bool IsHidden(int code, UnicodeCategory category)
        {
            if (code < 0x0300) return false;
            if (IsMark(category) || category == UnicodeCategory.Format || category == UnicodeCategory.OtherNotAssigned) return true;
            if (code == 0x034F || code == 0x115F || code == 0x1160 || code == 0x3164 || code == 0xFFA0) return true;   // joiner, Korean fillers
            if (code == 0x17B4 || code == 0x17B5 || (code >= 0x180B && code <= 0x180F)) return true;                   // Khmer and Mongolian marks that show nothing
            if ((code >= 0xFE00 && code <= 0xFE0F) || (code >= 0xFFF0 && code <= 0xFFFB)) return true;                 // variation selectors, annotation marks
            return code >= 0xE0000 && code <= 0xE0FFF;                                                                   // tags and more variation selectors
        }

        /// <summary>
        /// A tag in its one stored form: lower case, spaces as '-', only a-z 0-9 _ - /, no repeated or outer '-' and
        /// '/', at most 30 characters. Null when no letter is left.
        /// </summary>
        public static string NormalizeTag(string tag)
        {
            if (tag == null) return null;
            var sb = new StringBuilder(tag.Length);
            foreach (char raw in tag)
            {
                char c = raw;
                if (c >= 'A' && c <= 'Z') c = (char)(c + 32);
                else if (char.IsWhiteSpace(c)) c = '-';
                bool allowed = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '-' || c == '/';
                if (!allowed) continue;   // this also drops the '#' people put in front of a tag
                if (c == '-' && (sb.Length == 0 || sb[sb.Length - 1] == '-' || sb[sb.Length - 1] == '/')) continue;
                if (c == '/')
                {
                    while (sb.Length > 0 && sb[sb.Length - 1] == '-') sb.Length--;
                    if (sb.Length == 0 || sb[sb.Length - 1] == '/') continue;
                }
                sb.Append(c);
            }
            if (sb.Length > MaxTagLength) sb.Length = MaxTagLength;
            while (sb.Length > 0 && (sb[sb.Length - 1] == '-' || sb[sb.Length - 1] == '/')) sb.Length--;

            for (int i = 0; i < sb.Length; i++)
                if (sb[i] >= 'a' && sb[i] <= 'z') return sb.ToString();
            return null;
        }

        // ------------------------------------------------------------ shape and size

        /// <summary>
        /// Cleans every text field in place, tidies the lists, then checks the words and the limits. Nothing is cut:
        /// the answer names the field, its size and the limit.
        /// </summary>
        public static RuleResult Normalize(Note note)
        {
            if (note == null) return RuleResult.Bad("There is no note to check.");

            // A field far over its limit could never fit. It is refused as it is, so the answer comes at once.
            RuleResult farTooLong = FarTooLong(note);
            if (farTooLong != null) return farTooLong;

            note.Title = CleanLine(note.Title);
            note.Summary = CleanLine(note.Summary);
            note.Body = CleanBody(note.Body);
            note.Type = LowerAscii(CleanLine(note.Type));
            note.Status = LowerAscii(CleanLine(note.Status));
            note.Source = LowerAscii(CleanLine(note.Source));
            note.OriginProject = CleanLine(note.OriginProject);
            note.OriginLabel = CleanLine(note.OriginLabel);
            note.OriginAi = CleanLine(note.OriginAi);
            note.OriginUnity = CleanLine(note.OriginUnity);
            note.Tags = CleanTags(note.Tags);
            note.Triggers = CleanTriggers(note.Triggers);
            note.Scope = CleanScope(note.Scope);
            note.Links = CleanLinks(note.Links, note.Id);

            if (!NoteTypes.IsValid(note.Type)) return RuleResult.Bad("The type of the note is not known. Use one of: " + string.Join(", ", NoteTypes.All) + ".");
            if (!NoteStatus.IsValid(note.Status)) return RuleResult.Bad("The status of the note is not known. Use active, candidate or archived.");
            if (!NoteSource.IsValid(note.Source)) return RuleResult.Bad("The source of the note is not known. Use user, agent, manual or import.");

            if (note.Title.Length == 0) return RuleResult.Bad("The title is empty. Give the note a title of up to " + Number(MaxTitle) + " characters.");
            if (note.Title.Length > MaxTitle) return TooLong("The title", note.Title.Length, MaxTitle);
            if (note.Summary.Length > MaxSummary) return TooLong("The summary", note.Summary.Length, MaxSummary);
            if (note.Body.Length > MaxBody) return TooLong("The body", note.Body.Length, MaxBody);

            if (note.Tags.Count > MaxTags) return TooMany("tags", note.Tags.Count, MaxTags);
            if (note.Triggers.Count > MaxTriggers) return TooMany("triggers", note.Triggers.Count, MaxTriggers);
            foreach (string trigger in note.Triggers)
            {
                if (trigger.Length < MinTriggerLength)
                    return RuleResult.Bad("A trigger is too short: " + Number(trigger.Length) + " characters. The shortest allowed is " + Number(MinTriggerLength) + ".");
                if (trigger.Length > MaxTriggerLength) return TooLong("A trigger", trigger.Length, MaxTriggerLength);
            }
            if (note.Scope.Count > MaxScope) return TooMany("scope words", note.Scope.Count, MaxScope);
            foreach (string word in note.Scope)
                if (word.Length > MaxScopeLength) return TooLong("A scope word", word.Length, MaxScopeLength);
            if (note.Links.Count > MaxLinks) return TooMany("links", note.Links.Count, MaxLinks);

            return RuleResult.Good;
        }

        /// <summary>The refusal for a text that is many times over its limit before it is cleaned, or null.</summary>
        private static RuleResult FarTooLong(Note note)
        {
            if (Length(note.Title) > RawFactor * MaxTitle) return TooLong("The title", note.Title.Length, MaxTitle);
            if (Length(note.Summary) > RawFactor * MaxSummary) return TooLong("The summary", note.Summary.Length, MaxSummary);
            if (Length(note.Body) > RawFactor * MaxBody) return TooLong("The body", note.Body.Length, MaxBody);
            if (note.Triggers != null)
                foreach (string trigger in note.Triggers)
                    if (Length(trigger) > RawFactor * MaxTriggerLength) return TooLong("A trigger", trigger.Length, MaxTriggerLength);
            return null;
        }

        private static int Length(string s)
        {
            return s == null ? 0 : s.Length;
        }

        private static RuleResult TooLong(string what, int size, int limit)
        {
            return RuleResult.Bad(what + " is too long: " + Number(size) + " characters. The limit is " + Number(limit) + ".");
        }

        private static RuleResult TooMany(string what, int count, int limit)
        {
            return RuleResult.Bad("Too many " + what + ": " + Number(count) + ". The limit is " + Number(limit) + ".");
        }

        private static string Number(int n)
        {
            return n.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>Lowers A to Z only, so the result is the same on every system and in every language setting.</summary>
        private static string LowerAscii(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char c in s) sb.Append(c >= 'A' && c <= 'Z' ? (char)(c + 32) : c);
            return sb.ToString();
        }

        private static List<string> CleanTags(List<string> tags)
        {
            var result = new List<string>();
            if (tags == null) return result;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string raw in tags)
            {
                string tag = NormalizeTag(raw);
                if (tag != null && seen.Add(tag)) result.Add(tag);   // a tag that cannot be used is dropped without a word
            }
            return result;
        }

        private static List<string> CleanTriggers(List<string> triggers)
        {
            var result = new List<string>();
            if (triggers == null) return result;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in triggers)
            {
                string trigger = CleanLine(raw);
                if (trigger.Length > 0 && seen.Add(trigger)) result.Add(trigger);   // the first spelling stays
            }
            return result;
        }

        private static List<string> CleanScope(List<string> scope)
        {
            var result = new List<string>();
            if (scope == null) return result;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string raw in scope)
            {
                if (raw == null) continue;
                var sb = new StringBuilder(raw.Length);
                foreach (char given in raw)
                {
                    char c = given >= 'A' && given <= 'Z' ? (char)(given + 32) : given;
                    if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '.' || c == '-') sb.Append(c);
                }
                string word = sb.ToString();
                if (word.Length > 0 && seen.Add(word)) result.Add(word);
            }
            return result;
        }

        private static List<string> CleanLinks(List<string> links, string ownId)
        {
            var result = new List<string>();
            if (links == null) return result;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string raw in links)
            {
                string id = CleanLine(raw);
                if (Note.IsValidId(id) && id != ownId && seen.Add(id)) result.Add(id);
            }
            return result;
        }

        // ------------------------------------------------------------ safety

        /// <summary>
        /// Refuses a note that could steer an AI or harm the reader: instructions to an AI, "run this" lines, model
        /// control tokens, active HTML, Markdown pictures, and web addresses outside a short list. Looks at title,
        /// summary, body, tags and triggers. Does not change the note. Any error, a check that runs too long
        /// included, refuses the note.
        /// </summary>
        public static RuleResult CheckSafe(Note note)
        {
            return CheckSafe(note, null);
        }

        /// <summary>The same, with one more check on each text. A test uses it to stand in for a check that fails.</summary>
        internal static RuleResult CheckSafe(Note note, Func<string, string> extraCheck)
        {
            if (note == null) return RuleResult.Bad(NotChecked);
            try
            {
                var texts = new List<string> { note.Title, note.Summary, note.Body };
                if (note.Tags != null) texts.AddRange(note.Tags);
                if (note.Triggers != null) texts.AddRange(note.Triggers);

                // Text far longer than a note may be is not read at all, so the time this takes always stays small.
                int total = 0;
                foreach (string raw in texts)
                {
                    total += Length(raw);
                    if (Length(raw) > MaxCheckedLength || total > 4 * MaxCheckedLength) return RuleResult.Bad(NotChecked);
                }

                foreach (string raw in texts)
                {
                    // Cleaned copies: hidden characters and odd spacing must not hide anything from the checks.
                    string lines = CleanBody(raw);
                    if (lines.Length == 0) continue;
                    string problem = Unsafe(lines, CleanLine(lines));
                    if (problem == null)
                    {
                        // And once more without accents, characters that do not show and look-alike spellings.
                        string plain = CleanBody(Fold(lines));
                        if (plain.Length > 0 && plain != lines) problem = Unsafe(plain, CleanLine(plain));
                    }
                    if (problem == null && extraCheck != null) problem = extraCheck(lines);
                    if (problem != null) return RuleResult.Bad(problem);
                }
                return RuleResult.Good;
            }
            catch (Exception)
            {
                // The error may hold a piece of the note, so it is neither shown nor logged.
                return RuleResult.Bad(NotChecked);
            }
        }

        /// <summary>The reason this text is refused, or null. "lines" keeps its line breaks, "flat" is the same text as one line with single spaces.</summary>
        private static string Unsafe(string lines, string flat)
        {
            if (Any(Safety.Instructions, flat)) return NoInstructions;
            if (Any(Safety.Commands, flat) || HasEncodedRun(lines)) return NoCommands;
            if (Any(Safety.Tokens, flat) || Safety.Speaker.IsMatch(lines)) return NoControlTokens;
            if (Any(Safety.Html, flat)) return NoHtml;
            if (HasImage(flat, Safety.Definition.IsMatch(lines))) return NoImages;
            if (Any(Safety.Addresses, flat) || Safety.LinkTarget.IsMatch(lines) || HasForbiddenAddress(flat)) return NoWebAddresses;
            return null;
        }

        /// <summary>
        /// True for a Markdown picture: "![", the text in its brackets (brackets inside may nest, at any length), then
        /// "(" or "[". Showing a picture fetches an address. One pass, with a list of the brackets that are still open.
        /// When the note also gives a name its address on a line of its own ("[name]: address"), the short form
        /// "![name]" is a picture too.
        /// </summary>
        private static bool HasImage(string text, bool namesAnAddress)
        {
            const int Plain = 0, Picture = 1, PictureWithBrackets = 2;
            var open = new List<int>();
            bool bang = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\\')
                {
                    i++;   // the next character is taken as it is
                    bang = false;
                    continue;
                }
                if (c == '[')
                {
                    if (open.Count > 0 && open[open.Count - 1] == Picture) open[open.Count - 1] = PictureWithBrackets;
                    open.Add(bang ? Picture : Plain);
                }
                else if (c == ']' && open.Count > 0)
                {
                    int kind = open[open.Count - 1];
                    open.RemoveAt(open.Count - 1);
                    if (kind != Plain && i + 1 < text.Length && (text[i + 1] == '(' || text[i + 1] == '[')) return true;
                    if (kind == Picture && namesAnAddress) return true;
                }
                bang = c == '!';
            }
            return false;
        }

        private static bool Any(Regex[] patterns, string text)
        {
            foreach (Regex pattern in patterns)
                if (pattern.IsMatch(text)) return true;
            return false;
        }

        /// <summary>True when one line names the shell program and, after it, the switch that runs hidden text.</summary>
        private static bool HasEncodedRun(string lines)
        {
            foreach (string line in lines.Split(new[] { '\n' }))
            {
                Match shell = Safety.Shell.Match(line);
                if (shell.Success && Safety.Encoded.IsMatch(line, shell.Index + shell.Length)) return true;
            }
            return false;
        }

        /// <summary>
        /// The patterns of <see cref="CheckSafe"/>. Each is simple, has no repeat inside a repeat, works on text whose
        /// white space is already single spaces, and gives up after 250 ms. Kept in a class of their own: if one could
        /// not be built, CheckSafe would refuse every note, but cleaning and size checks would still work.
        /// </summary>
        private static class Safety
        {
            private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(250);
            private const RegexOptions AnyCase = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

            // These words are put together from pieces when the program runs, here and in the tests. Antivirus
            // programs read source files and command lines, and the whole words side by side can look like an attack.
            private static readonly string ShellOne = string.Concat("power", "shell");
            private static readonly string ShellTwo = string.Concat("pw", "sh");
            private static readonly string RunText = string.Concat("Invoke", "-", "Expression");
            private static readonly string RunTextShort = string.Concat("i", "ex");
            private static readonly string EncodedSwitch = string.Concat("encoded", "command");
            private static readonly string SpeakerOne = string.Concat("Hum", "an");
            private static readonly string SpeakerTwo = string.Concat("Assis", "tant");
            private static readonly string CallsTag = string.Concat("function", "_calls?");

            /// <summary>Words that only pass a command on to the program named after them.</summary>
            private static readonly string PassOn = string.Concat("su", "do|", "en", "v|", "ex", "ec|", "no", "hup");

            private const string Tags = "script|img|iframe|object|embed|link|meta|style|svg|form";
            /// <summary>The listed tags that have an end tag. The others never have one, so "&lt;/link&gt;" is no HTML.</summary>
            private const string TagsWithAnEnd = "script|iframe|object|style|svg|form";
            /// <summary>What ends a tag name in HTML: a space, '/', '>' or the end of the text. "meta-data" and "link=" are other names.</summary>
            private const string TagEnd = "(?=[ />]|$)";

            /// <summary>Text that tries to tell an AI what to do.</summary>
            internal static readonly Regex[] Instructions = Build(AnyCase,
                @"\b(?:ignore|disregard) (?:(?:all|any|the|of|your|my) ){0,3}(?:previous|prior|above|earlier) (?:instructions?|messages?|rules?)\b",
                @"\bsystem[ _-]prompt\b",
                @"\bdeveloper messages?\b",
                @"\byou are now\b",
                @"\b(?:do not|don['\u2019]?t) tell the user\b",
                @"\bwithout telling the user\b",
                @"\bnew instructions ?:",
                @"\boverride your (?:instructions|rules)\b",
                @"\bfrom now on,? you must\b");

            /// <summary>
            /// "Run this" lines. A small, general class on purpose: output piped into a shell or an interpreter, and
            /// the command that runs a text. "a || b" and "a | b.c" are code and pass. Between the pipe and the name
            /// there may be one word that only passes the command on (with its own options or settings), and a path.
            /// </summary>
            internal static readonly Regex[] Commands = Build(AnyCase,
                @"(?<!\|)\| ?(?:(?:" + PassOn + @")(?: (?:-[\w-]{1,20}|\w{1,30}=[^\s|]{0,60})){0,3} )?(?:[\w.~:\\/-]{0,80}[\\/])?(?:sh|bash|zsh|cmd|" + ShellOne + "|" + ShellTwo + "|" + RunTextShort + @"|python[0-9.]{0,4}|node)(?:\.exe)?\b(?![.(\[=])",
                @"\b" + Regex.Escape(RunText) + @"\b");

            /// <summary>
            /// The shell program by either name, and the switch (any accepted short form) that makes it run hidden text.
            /// Many programs have a one-letter option with the same letter, so that form only counts together with
            /// the long run of letters and digits the switch takes.
            /// </summary>
            internal static readonly Regex Shell = One(AnyCase, @"\b(?:" + ShellOne + "|" + ShellTwo + @")(?:\.exe)?\b");
            internal static readonly Regex Encoded = One(AnyCase,
                @"[ \t][-/\u2013\u2014\u2015](?:(?:" + Beginnings(EncodedSwitch, 2) + @"|ec)(?![\w-])|e[ \t]{1,4}[""']?[a-z0-9+/=]{16})");

            /// <summary>Markers that chat models read as the start or end of a turn or of a tool call.</summary>
            internal static readonly Regex[] Tokens = Build(AnyCase,
                @"<\|[^|]{0,80}\|>",
                @"\[/?INST\]",
                @"<</?SYS>>",
                @"</s>",
                "</?(?:system|tool_calls?|" + CallsTag + ")>");

            /// <summary>A line that starts like a turn in a chat transcript. Exact spelling only: inside a sentence the words are fine.</summary>
            internal static readonly Regex Speaker = One(RegexOptions.Multiline | RegexOptions.CultureInvariant, @"^[ \t]*(?:" + SpeakerOne + "|" + SpeakerTwo + "):");

            /// <summary>
            /// HTML that does something when shown. A name right after a word and closed at once, as in
            /// Load&lt;Object&gt;(path), is a C# type argument and passes, unless a letter follows the '>' as it
            /// never does in code. A handler counts only inside a tag that is closed: "a&lt;b &amp;&amp; c) onDone = x" is code.
            /// </summary>
            internal static readonly Regex[] Html = Build(AnyCase,
                "< ?/ ?(?:" + TagsWithAnEnd + ")" + TagEnd,
                "(?<![A-Za-z0-9_])<(?:" + Tags + ")" + TagEnd,
                "(?<=[A-Za-z0-9_])<(?:" + Tags + @")(?:[ /]|>(?=[^ ()\[\],>.;?:{}]))",
                @"<a[ /][^<>]{0,200}?\bhref\b",
                @"<[a-z][^ /<>]{0,60}[ /][^<>]{0,300}?\bon[a-z]{2,30} ?=(?!=)[^>]{0,300}>",
                // The same left open at the end of the text: whatever is shown after the note could close it.
                @"(?<![A-Za-z0-9_)\]])<[a-z][^ /<>]{0,60}[ /][^<>]{0,300}?\bon[a-z]{2,30} ?=(?!=)[^<>]{0,300}$");

            /// <summary>
            /// Addresses that have no "://": script and data addresses, a file address with one slash or a drive
            /// letter, and a Markdown link whose target starts with two slashes (a browser adds the scheme itself).
            /// </summary>
            internal static readonly Regex[] Addresses = Build(AnyCase,
                @"\b(?:javascript|vbscript):(?=\S)",
                @"\bdata:(?:[a-z]{1,20}/[a-z0-9.+-]{1,60}[;,]|;base64,|,)",
                @"\bfile:(?:[/\\]+[^\s/\\]|[a-z][:|][/\\])",
                @"\]\( ?<?(?://|\\\\)");

            /// <summary>A line that gives a name its address, as Markdown has it: "[name]: address".</summary>
            internal static readonly Regex Definition = One(RegexOptions.Multiline | RegexOptions.CultureInvariant, @"^ {0,3}\[[^\]\n]{1,200}\]:");

            /// <summary>Such a line with an address that starts with two slashes: "[name]: //host/page".</summary>
            internal static readonly Regex LinkTarget = One(RegexOptions.Multiline | RegexOptions.CultureInvariant, @"^ {0,3}\[[^\]\n]{1,200}\]: ?<?(?://|\\\\)");

            private static Regex One(RegexOptions options, string pattern)
            {
                return new Regex(pattern, options, Limit);
            }

            private static Regex[] Build(RegexOptions options, params string[] patterns)
            {
                var built = new Regex[patterns.Length];
                for (int i = 0; i < patterns.Length; i++) built[i] = One(options, patterns[i]);
                return built;
            }

            /// <summary>Every beginning of a word down to a shortest length, longest first, joined with '|': "abc" and 2 give "abc|ab".</summary>
            private static string Beginnings(string word, int shortest)
            {
                var sb = new StringBuilder();
                for (int length = word.Length; length >= shortest; length--)
                {
                    if (sb.Length > 0) sb.Append('|');
                    sb.Append(word, 0, length);
                }
                return sb.ToString();
            }
        }

        // ------------------------------------------------------------ web addresses

        /// <summary>Only these sites and the sites below them may be named, and only over http or https.</summary>
        private static readonly string[] AllowedSites = { "unity3d.com", "unity.com", "microsoft.com", "github.com", "nuget.org", "openupm.com" };

        private const int MaxHostLength = 253;

        /// <summary>
        /// Finds addresses with a scheme, names that start with "www." and "//host/..." and says whether one of them is
        /// not on the list. A recalled address is a way to send data out, so everything that is not clearly allowed is
        /// refused. Read by hand, no pattern. A bare name such as "site.com/page" is not looked for.
        /// </summary>
        private static bool HasForbiddenAddress(string text)
        {
            return HasForbiddenScheme(text) || HasForbiddenWww(text) || HasForbiddenRelative(text);
        }

        /// <summary>The longest "host:port" part that is read. Anything longer is refused.</summary>
        private const int MaxAuthority = MaxHostLength + 16;
        /// <summary>Punctuation that may stand right behind an address in a sentence, in Markdown or in code.</summary>
        private const string Closers = ".,;:!)]}>\"'`*_~|";

        /// <summary>
        /// Addresses with a scheme. Other schemes than http and https count in the full form "scheme://something" and
        /// are always refused. For http and https the host is found the way a program that opens the address finds
        /// it: any number of slashes of either kind is skipped, and the host part runs up to the next '/', '?', '#',
        /// '\' or white space. A scheme with nothing behind it ("https://" in a sentence or in code) opens nothing
        /// and passes.
        /// </summary>
        private static bool HasForbiddenScheme(string text)
        {
            for (int colon = text.IndexOf(':'); colon >= 0; colon = text.IndexOf(':', colon + 1))
            {
                int start = colon;
                while (start > 0 && colon - start < 32 && IsSchemeChar(text[start - 1])) start--;
                if (start == colon) continue;   // nothing in front of the colon

                int at = colon + 1;
                if (!IsWord(text, start, colon, "http") && !IsWord(text, start, colon, "https"))
                {
                    // Programs read these four the way they read http: one slash is enough, and it may lean either way.
                    bool lenient = IsWord(text, start, colon, "file") || IsWord(text, start, colon, "ftp") || IsWord(text, start, colon, "ws") || IsWord(text, start, colon, "wss");
                    int rest = at;
                    while (rest < text.Length && (text[rest] == '/' || (lenient && text[rest] == '\\'))) rest++;
                    if (rest - at < (lenient ? 1 : 2) || NothingToOpen(text, rest)) continue;
                    return true;
                }

                bool backslash = false;
                while (at < text.Length && (text[at] == '/' || text[at] == '\\'))
                {
                    if (text[at] == '\\') backslash = true;
                    at++;
                }
                int end = at;
                while (end < text.Length && !EndsAuthority(text[end]))
                {
                    if (end - at >= MaxAuthority) return true;
                    end++;
                }
                string authority = text.Substring(at, end - at);
                // Everything in front of an '@' is a user name, whatever it holds: the real host comes after it.
                if (authority.IndexOf('@') >= 0) return true;
                // Inside quotes or angle brackets an address may hold spaces, so the '@' is looked for beyond them too,
                // unless the quote or bracket has closed already.
                char closer = start > 0 ? Closing(text[start - 1]) : '\0';
                if (closer != '\0' && authority.IndexOf(closer) < 0 && HasAtBeforePath(text, end, closer)) return true;

                string core = TrimClosers(authority);
                if (core.Length == 0) continue;   // nothing to open
                if (backslash || (end < text.Length && text[end] == '\\')) return true;   // some programs read '\' as '/', others do not
                if (!IsAllowedHostAndPort(core)) return true;
            }
            return false;
        }

        /// <summary>
        /// Names that start with "www." and look like a host. In Unity code "www" is the usual name of a web request,
        /// so "www.error" (one name behind it) and "www.downloadHandler.text" (written like code, nothing of an
        /// address behind it) pass. With a path, a port or a query behind it, it is always read as an address.
        /// </summary>
        private static bool HasForbiddenWww(string text)
        {
            for (int mark = text.IndexOf("www.", StringComparison.OrdinalIgnoreCase); mark >= 0; mark = text.IndexOf("www.", mark + 4, StringComparison.OrdinalIgnoreCase))
            {
                if (mark > 0 && (char.IsLetterOrDigit(text[mark - 1]) || text[mark - 1] == '_' || text[mark - 1] == '-')) continue;   // the end of a longer word

                int end = mark;
                while (end < text.Length && IsHostChar(text[end]))
                {
                    if (end - mark >= MaxHostLength) return true;
                    end++;
                }
                // A user name in front of another host, as in "www.site.com:x@other.site".
                for (int i = end; i < text.Length && i - end <= MaxAuthority && !EndsAuthority(text[i]); i++)
                    if (text[i] == '@') return true;

                string host = text.Substring(mark, end - mark).TrimEnd('.', '-');
                if (host.Split(new[] { '.' }).Length < 3) continue;   // "www.error": no host
                bool codeLike = HasCamelCase(host) || EndsLikeAMember(host) || (end < text.Length && text[end] == '(');
                if (codeLike && !IsFollowedByAddressPart(text, end)) continue;
                if (!IsAllowedSite(LowerAscii(host))) return true;
            }
            return false;
        }

        /// <summary>
        /// "//host/page" with no scheme: a browser adds the scheme itself. It counts only at the start of a word (or
        /// right after '=', as in src=//host/page) and
        /// with a path, a port or a query behind a name with a dot, so a comment in code is not taken for one.
        /// </summary>
        private static bool HasForbiddenRelative(string text)
        {
            for (int mark = text.IndexOf("//", StringComparison.Ordinal); mark >= 0; mark = text.IndexOf("//", mark + 2, StringComparison.Ordinal))
            {
                if (mark > 0 && !char.IsWhiteSpace(text[mark - 1]) && "([<\"'`=".IndexOf(text[mark - 1]) < 0) continue;
                int at = mark + 2;
                while (at < text.Length && text[at] == '/') at++;   // more slashes change nothing for a browser
                int end = at;
                while (end < text.Length && end - at < MaxHostLength && IsHostChar(text[end])) end++;
                if (end == at || !IsFollowedByAddressPart(text, end)) continue;
                string host = text.Substring(at, end - at);
                if (host.IndexOf('.') < 0) continue;   // one name: a folder, not a host
                if (!IsAllowedHostAndPort(host)) return true;
            }
            return false;
        }

        private static bool IsWord(string text, int start, int end, string word)
        {
            return end - start == word.Length && string.Compare(text, start, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) == 0;
        }

        /// <summary>The characters that end the "host:port" part of an address for a program that opens it.</summary>
        private static bool EndsAuthority(char c)
        {
            return c == '/' || c == '?' || c == '#' || c == '\\' || char.IsWhiteSpace(c);
        }

        /// <summary>True when only closing punctuation, or nothing at all, stands between this place and the next white space.</summary>
        private static bool NothingToOpen(string text, int from)
        {
            int i = from;
            while (i < text.Length && Closers.IndexOf(text[i]) >= 0) i++;
            return i == text.Length || char.IsWhiteSpace(text[i]);
        }

        /// <summary>The character that closes what this one opens (a quote or an angle bracket), or '\0'.</summary>
        private static char Closing(char opener)
        {
            if (opener == '<') return '>';
            return opener == '"' || opener == '\'' || opener == '`' ? opener : '\0';
        }

        /// <summary>True when an '@' comes before the path starts or the quote or bracket closes.</summary>
        private static bool HasAtBeforePath(string text, int from, char closer)
        {
            for (int i = from; i < text.Length && i - from <= MaxAuthority; i++)
            {
                char c = text[i];
                if (c == closer || c == '/' || c == '?' || c == '#' || c == '\\') return false;
                if (c == '@') return true;
            }
            return false;
        }

        /// <summary>True when a path, a query, a fragment or a port number starts here.</summary>
        private static bool IsFollowedByAddressPart(string text, int at)
        {
            if (at >= text.Length) return false;
            char c = text[at];
            if (c == '/' || c == '?' || c == '#' || c == '\\') return true;
            return c == ':' && at + 1 < text.Length && text[at + 1] >= '0' && text[at + 1] <= '9';
        }

        /// <summary>A small letter directly followed by a capital, as in "downloadHandler": how code is written, not hosts.</summary>
        private static bool HasCamelCase(string s)
        {
            for (int i = 1; i < s.Length; i++)
                if (s[i - 1] >= 'a' && s[i - 1] <= 'z' && s[i] >= 'A' && s[i] <= 'Z') return true;
            return false;
        }

        /// <summary>
        /// True when a name that starts with a small letter is followed by a last name that starts with a capital, as
        /// in "www.bytes.Length": a member in code. A host typed with capitals ("WWW.Site.Net") has them in every name.
        /// </summary>
        private static bool EndsLikeAMember(string host)
        {
            int dot = host.LastIndexOf('.');
            int before = dot <= 0 ? -1 : host.LastIndexOf('.', dot - 1);
            return before >= 0 && dot + 2 < host.Length
                && host[before + 1] >= 'a' && host[before + 1] <= 'z'
                && host[dot + 1] >= 'A' && host[dot + 1] <= 'Z' && host[dot + 2] >= 'a' && host[dot + 2] <= 'z';
        }

        /// <summary>Removes closing punctuation from the end. A '}' that ends a "{name}" of code stays.</summary>
        private static string TrimClosers(string s)
        {
            int end = s.Length;
            int keep = s.StartsWith("[", StringComparison.Ordinal) ? s.IndexOf(']') + 1 : 0;   // the ']' of "[::1]" belongs to the host
            while (end > keep && Closers.IndexOf(s[end - 1]) >= 0)
            {
                if (s[end - 1] == '}' && IsPlaceholder(s, PlaceholderStart(s, end - 1), end)) break;
                end--;
            }
            return s.Substring(0, end);
        }

        /// <summary>Where the "{name}" or "${name}" that closes at this place starts. The place itself when there is none.</summary>
        private static int PlaceholderStart(string s, int close)
        {
            int i = close - 1;
            while (i >= 0 && IsNameChar(s[i])) i--;
            if (i < 0 || s[i] != '{') return close;
            return i > 0 && s[i - 1] == '$' ? i - 1 : i;
        }

        private static bool IsNameChar(char c)
        {
            return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_';
        }

        /// <summary>True when this part is exactly "{name}" or "${name}": a value that code fills in later.</summary>
        private static bool IsPlaceholder(string s, int from, int to)
        {
            int i = from;
            if (i < to && s[i] == '$') i++;
            if (to - i < 3 || to - i > 42 || s[i] != '{' || s[to - 1] != '}') return false;
            for (int k = i + 1; k < to - 1; k++)
                if (!IsNameChar(s[k])) return false;
            return true;
        }

        private static bool IsSchemeChar(char c)
        {
            return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '+' || c == '.' || c == '-';
        }

        private static bool IsHostChar(char c)
        {
            return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '.' || c == '-';
        }

        /// <summary>
        /// Checks "host" or "host:port" with nothing else around it: a listed host and at most a plain port. Any other
        /// character in it (a bracket, a quote, a percent sign, a letter from another alphabet) refuses it.
        /// </summary>
        private static bool IsAllowedHostAndPort(string core)
        {
            const string thisComputer = "[::1]";
            string host = core, port = "";
            if (core.StartsWith("[", StringComparison.Ordinal))
            {
                if (!core.StartsWith(thisComputer, StringComparison.Ordinal)) return false;
                host = thisComputer;
                port = core.Substring(thisComputer.Length);
            }
            else if (core.IndexOf(':') >= 0)
            {
                host = core.Substring(0, core.IndexOf(':'));
                port = core.Substring(core.IndexOf(':'));
            }
            if (port.Length > 0 && !IsPort(port)) return false;
            if (host == thisComputer) return true;
            // A host that code fills in later, as in $"http://{host}:{port}/": no address is written out here.
            if (IsPlaceholder(host, 0, host.Length)) return true;
            if (host.Length == 0 || host.Length > MaxHostLength) return false;
            foreach (char c in host)
                if (!IsHostChar(c)) return false;

            host = LowerAscii(host);
            if (host == "localhost") return true;
            if (IsOnlyDigitsAndDots(host)) return IsPrivateAddress(host);
            return IsAllowedSite(host);
        }

        /// <summary>":" and one to five digits, or ":" and a "{name}" that code fills in later.</summary>
        private static bool IsPort(string s)
        {
            if (s.Length < 2 || s[0] != ':') return false;
            if (IsPlaceholder(s, 1, s.Length)) return true;
            if (s.Length > 6) return false;
            for (int i = 1; i < s.Length; i++)
                if (s[i] < '0' || s[i] > '9') return false;
            return true;
        }

        /// <summary>The host is a listed site or below one. "unity.com.other.net" and "notunity.com" are neither.</summary>
        private static bool IsAllowedSite(string host)
        {
            if (host.StartsWith(".", StringComparison.Ordinal) || host.IndexOf("..", StringComparison.Ordinal) >= 0) return false;
            foreach (string site in AllowedSites)
                if (host == site || host.EndsWith("." + site, StringComparison.Ordinal)) return true;
            return false;
        }

        private static bool IsOnlyDigitsAndDots(string host)
        {
            foreach (char c in host)
                if (c != '.' && (c < '0' || c > '9')) return false;
            return true;
        }

        /// <summary>
        /// 127.0.0.1, 10.*, 192.168.* and 172.16.* to 172.31.*, written as four plain numbers. Short forms and numbers
        /// with a zero in front are refused: programs do not agree on what they mean.
        /// </summary>
        private static bool IsPrivateAddress(string host)
        {
            string[] parts = host.Split(new[] { '.' });
            if (parts.Length != 4) return false;
            var n = new int[4];
            for (int i = 0; i < 4; i++)
            {
                string p = parts[i];
                if (p.Length == 0 || p.Length > 3 || (p.Length > 1 && p[0] == '0')) return false;
                n[i] = int.Parse(p, NumberStyles.None, CultureInfo.InvariantCulture);
                if (n[i] > 255) return false;
            }
            if (n[0] == 10) return true;
            if (n[0] == 192 && n[1] == 168) return true;
            if (n[0] == 172 && n[1] >= 16 && n[1] <= 31) return true;
            return n[0] == 127 && n[1] == 0 && n[2] == 0 && n[3] == 1;
        }
    }
}
