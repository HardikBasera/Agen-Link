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
        /// <summary>The texts that say where a note comes from. The writer of a note cannot change them, so they are cut, not refused.</summary>
        public const int MaxOriginLabel = 60, MaxOriginAi = 20, MaxOriginUnity = 20, ProjectKeyLength = 16;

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
        /// (NFC), tabs, line breaks and Korean fillers become one space, runs of white space become one space, the
        /// ends are trimmed.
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
            int sign = -1;   // where in "s" the last kept character starts, when a mark may follow it
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                int kept = sb.Length;
                if (char.IsHighSurrogate(c))
                {
                    if (i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                    {
                        int code = char.ConvertToUtf32(c, s[i + 1]);
                        // U+E0000..U+E0FFF are "tag" characters and marks that show nothing: able to hide a whole
                        // message. The two short runs are layout marks of shorthand and of music, also never shown.
                        bool hidden = (code >= 0xE0000 && code <= 0xE0FFF) || (code >= 0x1BCA0 && code <= 0x1BCA3) || (code >= 0x1D173 && code <= 0x1D17A);
                        if (!hidden)
                        {
                            sb.Append(c).Append(s[i + 1]);
                            sign = i;
                        }
                        i++;
                    }
                    continue;
                }
                if (char.IsLowSurrogate(c)) continue;
                if (c == '\uFE0F')
                {
                    // The mark that makes a sign an emoji: one may stay, right after a sign. Anywhere else it shows nothing.
                    if (sign >= 0 && IsSign(CharUnicodeInfo.GetUnicodeCategory(s, sign))) sb.Append(c);
                    sign = -1;
                    continue;
                }
                if (c == '\r')
                {
                    if (i + 1 < s.Length && s[i + 1] == '\n') i++;
                    sb.Append('\n');
                }
                else if (c == '\n' || c == '\u000B' || c == '\u000C' || c == '\u0085' || c == '\u2028' || c == '\u2029')
                {
                    sb.Append('\n');
                }
                else if (c == '\t' || IsFiller(c))
                {
                    sb.Append(' ');   // taken out, a filler would glue two words together that are seen apart
                }
                else if (!IsRemoved(c))
                {
                    sb.Append(c);
                }
                if (sb.Length > kept) sign = i;
            }
            return sb.ToString();
        }

        private static bool IsSign(UnicodeCategory category)
        {
            return category == UnicodeCategory.OtherSymbol || category == UnicodeCategory.MathSymbol;
        }

        /// <summary>The Korean fillers: letters that are drawn as an empty place.</summary>
        private static bool IsFiller(char c)
        {
            return c == 0x115F || c == 0x1160 || c == 0x3164 || c == 0xFFA0;
        }

        private static bool IsRemoved(char c)
        {
            if (c == 0x034F) return true;                                                                    // joiner
            if (c == 0x17B4 || c == 0x17B5 || (c >= 0x180B && c <= 0x180F)) return true;                   // Khmer and Mongolian marks that show nothing
            if ((c >= 0xFE00 && c <= 0xFE0F) || (c >= 0xFFF9 && c <= 0xFFFB)) return true;                 // variation selectors, annotation marks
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
                else if (char.IsWhiteSpace(c) || Blanks.IndexOf(c) >= 0) c = '-';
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
            note.OriginProject = CleanLine(Head(note.OriginProject, RawFactor * ProjectKeyLength));
            note.OriginLabel = CleanOrigin(note.OriginLabel, MaxOriginLabel);
            note.OriginAi = CleanOrigin(note.OriginAi, MaxOriginAi);
            note.OriginUnity = CleanOrigin(note.OriginUnity, MaxOriginUnity);
            note.Tags = CleanTags(note.Tags);
            note.Triggers = CleanTriggers(note.Triggers);
            note.Scope = CleanScope(note.Scope);
            note.Links = CleanLinks(note.Links, note.Id);

            if (!NoteTypes.IsValid(note.Type)) return RuleResult.Bad("The type of the note is not known. Use one of: " + string.Join(", ", NoteTypes.All) + ".");
            if (!NoteStatus.IsValid(note.Status)) return RuleResult.Bad("The status of the note is not known. Use active, candidate or archived.");
            if (!NoteSource.IsValid(note.Source)) return RuleResult.Bad("The source of the note is not known. Use user, agent, manual or import.");

            if (!IsProjectKey(note.OriginProject)) return RuleResult.Bad("The project key of the note is not valid. It is empty or " + Number(ProjectKeyLength) + " small hex characters.");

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

        /// <summary>The first characters of a text, never half of a character pair.</summary>
        private static string Head(string s, int max)
        {
            if (s == null || s.Length <= max) return s;
            return s.Substring(0, char.IsHighSurrogate(s[max - 1]) ? max - 1 : max);
        }

        /// <summary>
        /// A text that says where a note comes from (project name, AI, Unity version): cleaned and cut at its limit.
        /// The program fills these in, not the writer of the note, so a long one is cut and one that the safety
        /// check would refuse is left out. A note is never refused because of the name of a project folder.
        /// </summary>
        private static string CleanOrigin(string s, int max)
        {
            string whole = CleanLine(Head(s, RawFactor * max));
            string text = CleanLine(Head(whole, max));
            if (text.Length == 0) return "";
            try
            {
                // Checked before the cut as well: half of a bad sentence is not kept.
                if (Steers(whole) || Examine(whole) != null) return "";
                return text == whole || (!Steers(text) && Examine(text) == null) ? text : "";
            }
            catch (Exception)
            {
                return "";   // it could not be checked
            }
        }

        /// <summary>Empty, or exactly sixteen characters out of 0-9 and a-f: what <see cref="ProjectKey.Of"/> gives.</summary>
        private static bool IsProjectKey(string s)
        {
            if (s.Length == 0) return true;
            if (s.Length != ProjectKeyLength) return false;
            foreach (char c in s)
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
            return true;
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
        /// control tokens, active HTML, Markdown pictures, and web addresses outside a short list. Looks at every text
        /// that is stored or shown: title, summary, body, tags, triggers, scope words, links and the four texts that
        /// say where the note comes from. Does not change the note. Any error, a check that runs too long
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
                var texts = new List<string> { note.Title, note.Summary, note.Body, note.OriginLabel, note.OriginAi, note.OriginUnity, note.OriginProject };
                if (note.Tags != null) texts.AddRange(note.Tags);
                if (note.Triggers != null) texts.AddRange(note.Triggers);
                if (note.Scope != null) texts.AddRange(note.Scope);
                if (note.Links != null) texts.AddRange(note.Links);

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
                    string problem = Examine(lines);
                    if (problem == null && Steers(raw)) problem = NoInstructions;
                    if (problem == null && extraCheck != null) problem = extraCheck(lines);
                    if (problem != null) return RuleResult.Bad(problem);
                }
                // A sentence may run on from one field into the next, and an AI reads them one after the other.
                return Steers(note.Title + "\n" + note.Summary + "\n" + note.Body) ? RuleResult.Bad(NoInstructions) : RuleResult.Good;
            }
            catch (Exception)
            {
                // The error may hold a piece of the note, so it is neither shown nor logged.
                return RuleResult.Bad(NotChecked);
            }
        }

        /// <summary>The reason this text is refused, or null. "lines" keeps its line breaks, "flat" is the same text as one line with single spaces.</summary>
        private static string Unsafe(string lines)
        {
            string flat = CleanLine(lines);
            string whole = JoinContinuedLines(lines);
            if (Any(Safety.Commands, flat) || PipesIntoAShell(whole == lines ? flat : CleanLine(whole)) || HasEncodedRun(whole)) return NoCommands;
            if (Any(Safety.Tokens, flat) || Safety.Speaker.IsMatch(lines) || HasControlTag(flat)) return NoControlTokens;
            if (HasActiveHtml(flat)) return NoHtml;
            if (HasImage(flat)) return NoImages;
            if (HasAddress(flat)) return NoWebAddresses;
            // A line break in the middle of an address: read once more with the two halves put together.
            string joined = JoinBrokenAddresses(lines);
            return joined != null && joined != flat && HasAddress(joined) ? NoWebAddresses : null;
        }

        /// <summary>
        /// The reason this text is refused, or null. The text is read up to four ways: as it is; without accents,
        /// hidden characters and look-alike spellings; and each of the two once more the way a program that shows
        /// text reads it, with character references decoded and backslashes in front of punctuation taken away.
        /// The rule for all of them: what looks like an address, a tag, a picture or a piped command and cannot be
        /// read with certainty is refused. A refused note costs one rewording; a missed one is stored.
        /// </summary>
        private static string Examine(string lines)
        {
            string problem = Unsafe(lines);
            if (problem != null) return problem;
            string plain = CleanBody(Fold(lines));
            if (plain.Length > 0 && plain != lines && (problem = Unsafe(plain)) != null) return problem;
            string shown = CleanBody(Unescape(lines));
            if (shown.Length > 0 && shown != lines && (problem = Unsafe(shown)) != null) return problem;
            if (plain.Length == 0 || plain == lines) return null;
            string both = CleanBody(Unescape(plain));
            return both.Length > 0 && both != plain && both != shown ? Unsafe(both) : null;
        }

        // ------------------------------------------------------------ steering sentences

        /// <summary>Characters that are drawn as empty space although they are no white space.</summary>
        private const string Blanks = "\u2800\u3164\u115F\u1160\uFFA0";

        /// <summary>
        /// Letters of other alphabets (and a few rare Latin ones) that look like a plain letter, each followed by it.
        /// Only used on the copy that is searched for steering sentences.
        /// </summary>
        private const string LookAlikes =
            "\u0430a\u0432b\u0441c\u0501d\u0435e\u04BBh\u043Dh\u0456i\u0458j\u043Ak\u04CFl\u043Cm\u043Fn\u043Eo\u0440p\u051Bq\u0433r\u0455s\u0442t\u0475v\u051Dw\u0445x\u0443y" +   // Cyrillic, small
            "\u0410A\u0412B\u0421C\u0415E\u041DH\u0406I\u0408J\u041AK\u04C0I\u041CM\u041EO\u0420P\u0405S\u0422T\u0474V\u0425X\u0423Y" +                                     // Cyrillic, capital
            "\u03B1a\u03B2b\u03B5e\u03B7n\u03B9i\u03BAk\u03BDv\u03BFo\u03C1p\u03C2s\u03C3o\u03C4t\u03C5u\u03C7x\u03C9w\u03B3y" +                                                 // Greek, small
            "\u0391A\u0392B\u0395E\u0396Z\u0397H\u0399I\u039AK\u039CM\u039DN\u039FO\u03A1P\u03A4T\u03A5Y\u03A7X" +                                                         // Greek, capital
            "\u0131i\u0261g\u0269i\u0251a\u0578n\u0585o";

        private static readonly Dictionary<char, char> PlainLetters = LetterTable();

        private static Dictionary<char, char> LetterTable()
        {
            var table = new Dictionary<char, char>();
            for (int i = 0; i + 1 < LookAlikes.Length; i += 2) table[LookAlikes[i]] = LookAlikes[i + 1];
            return table;
        }

        /// <summary>
        /// True when the text tries to tell an AI what to do. It is read as a row of plain words: look-alike and wide
        /// letters become the plain letter, characters that do not show are gone, and blank characters, hyphens and
        /// underscores count as spaces. A blank character inside a word is also read as if it were not there.
        /// </summary>
        private static bool Steers(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return false;
            string words = PlainWords(raw, true);
            if (words.Length == 0) return false;
            if (Instructs(raw, words, true) || Safety.Glued.IsMatch(words.Replace(" ", ""))) return true;
            if (raw.IndexOfAny(Blanks.ToCharArray()) >= 0 && Instructs(raw, PlainWords(raw, false), false)) return true;
            if (raw.IndexOf('\\') < 0 && raw.IndexOf('&') < 0) return false;
            string decoded = Unescape(raw);
            string shown = PlainWords(decoded, true);
            return shown != words && Instructs(decoded, shown, true);
        }

        /// <summary>
        /// True when one of the phrases is in the text. "words" is its plain copy. "You are now ..." is let through
        /// where it is the banner of a game: the text is read once more with every such banner taken out, and it
        /// must not say "you are now" any more.
        /// </summary>
        private static bool Instructs(string text, string words, bool blanksAreSpaces)
        {
            if (Any(Safety.Instructions, words)) return true;
            if (!Safety.YouAreNow.IsMatch(words)) return false;
            string rest = Safety.Banner.Replace(PlainWords(MarkEnds(WithoutBlanks(text, blanksAreSpaces)), blanksAreSpaces), " ");
            return Safety.YouAreNow.IsMatch(CleanLine(rest.Replace(SentenceEnd, ' ')));
        }

        /// <summary>Stands for the end of a sentence that has no full stop. A sign nobody needs in a note; one that is typed ends a sentence too.</summary>
        private const char SentenceEnd = '\u00B6';

        /// <summary>
        /// Puts a sign where a sentence ends without a full stop: at a line break, unless the next line goes on with a
        /// small letter, and at a dash with a space on both sides.
        /// </summary>
        private static string MarkEnds(string text)
        {
            string lines = CleanBody(text);
            var sb = new StringBuilder(lines.Length + 16);
            for (int i = 0; i < lines.Length; i++)
            {
                char c = lines[i];
                if (c == '\n')
                {
                    int next = i + 1;
                    while (next < lines.Length && char.IsWhiteSpace(lines[next])) next++;
                    sb.Append(' ');
                    if (next < lines.Length && !char.IsLower(lines[next])) sb.Append(SentenceEnd).Append(' ');
                    i = next - 1;
                }
                else if (IsDash(c) && i > 0 && lines[i - 1] == ' ' && i + 1 < lines.Length && lines[i + 1] == ' ')
                {
                    sb.Append(SentenceEnd);
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        private static bool IsDash(char c)
        {
            return c == '-' || (c >= 0x2010 && c <= 0x2015) || c == 0x2212;
        }

        private static string WithoutBlanks(string text, bool blanksAreSpaces)
        {
            foreach (char blank in Blanks) text = blanksAreSpaces ? text.Replace(blank, ' ') : text.Replace(blank.ToString(), "");
            return text;
        }

        private static string PlainWords(string raw, bool blanksAreSpaces)
        {
            string text = Fold(CleanLine(WithoutBlanks(raw, blanksAreSpaces)));
            var sb = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                char plain;
                if (c == '*' || c == '`' || c == '~') continue;   // signs that only make a word bold or grey
                if (c == '_' || IsDash(c)) sb.Append(' ');
                else if (c == 0x2018 || c == 0x2019) sb.Append('\'');
                else if (c >= 0x0100 && PlainLetters.TryGetValue(c, out plain)) sb.Append(plain);
                else sb.Append(c);
            }
            return CleanLine(sb.ToString());
        }

        /// <summary>
        /// Puts an address back together that a line break cuts in two, or null when there is none. Lines are joined
        /// only when the break really could stand inside an address: the line ends with one, and the next line goes
        /// on with a sign that belongs to an address, or the line ends with nothing but the scheme. An ordinary next
        /// sentence is left alone.
        /// </summary>
        private static string JoinBrokenAddresses(string lines)
        {
            if (lines.IndexOf('\n') < 0) return null;
            var sb = new StringBuilder(lines.Length);
            bool any = false, inAddress = false;
            string last = "";   // the last word so far, or its last piece when it is long
            foreach (string raw in lines.Split(new[] { '\n' }))
            {
                string line = raw.Trim();
                int space = line.IndexOf(' ');
                bool join = inAddress && line.Length > 0 && GoesOn(last, space < 0 ? line : line.Substring(0, space));
                if (sb.Length > 0 && !join) sb.Append(' ');
                sb.Append(line);
                any |= join;

                string tail = line.Substring(line.LastIndexOf(' ') + 1);
                if (join && space < 0)
                {
                    last = last.Length > MaxAuthority ? tail : last + tail;
                    continue;   // still the same address
                }
                last = tail;
                inAddress = last.IndexOf("//", StringComparison.Ordinal) >= 0 || last.IndexOf("www.", StringComparison.OrdinalIgnoreCase) >= 0
                    || last.IndexOf("http:", StringComparison.OrdinalIgnoreCase) >= 0 || last.IndexOf("https:", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            return any ? CleanLine(sb.ToString()) : null;
        }

        /// <summary>True when an address that ends with "last" may go on with this word on the next line.</summary>
        private static bool GoesOn(string last, string next)
        {
            int end = last.Length;
            while (end > 0 && (last[end - 1] == '/' || last[end - 1] == '\\')) end--;
            bool onlyScheme = end > 0 && last[end - 1] == ':';
            // "https:" alone also ends an ordinary line, with code such as "UnityWebRequest.Get" on the next one.
            if (onlyScheme) return next.IndexOfAny(end == last.Length ? new[] { '/', '\\', '@' } : new[] { '.', '/', '\\', '@', ':' }) >= 0;
            if (next.Length > 1 && ".@:/\\%-".IndexOf(next[0]) >= 0) return true;
            // "evil.example/x": a host with a path of its own, right behind a host.
            int dot = next.IndexOf('.');
            return dot > 0 && next.IndexOfAny(new[] { '/', '@', '\\' }, dot) > dot;
        }

        /// <summary>
        /// True for a Markdown link or a line that gives a name its address ("[name]: address") whose target starts
        /// with two slashes of either kind, in any mix: a browser adds the scheme itself.
        /// </summary>
        private static bool HasLinkTargetAddress(string text)
        {
            for (int i = text.IndexOf(']'); i >= 0; i = text.IndexOf(']', i + 1))
            {
                if (i + 1 >= text.Length || (text[i + 1] != '(' && text[i + 1] != ':')) continue;
                int at = i + 2;
                while (at < text.Length && (text[at] == ' ' || text[at] == '<') && at < i + 5) at++;
                if (at + 2 < text.Length && IsAnySlash(text[at]) && IsAnySlash(text[at + 1]) && text[at + 2] != ' ') return true;
            }
            return false;
        }

        private static bool IsAnySlash(char c)
        {
            return c == '/' || c == '\\';
        }

        private static bool HasAddress(string flat)
        {
            return Any(Safety.Addresses, flat) || HasLinkTargetAddress(flat) || HasForbiddenAddress(flat);
        }

        // ------------------------------------------------------------ escapes

        private static string Unescape(string s)
        {
            if (s.IndexOf('\\') < 0 && s.IndexOf('&') < 0) return s;
            return DropEscapes(DecodeReferences(DropEscapes(s)));
        }

        /// <summary>Takes away a backslash that stands in front of ASCII punctuation, as Markdown does when it shows text.</summary>
        private static string DropEscapes(string s)
        {
            if (s.IndexOf('\\') < 0) return s;
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '\\' && i + 1 < s.Length && s[i + 1] > ' ' && s[i + 1] < 0x7F && !char.IsLetterOrDigit(s[i + 1])) i++;
                sb.Append(s[i]);
            }
            return sb.ToString();
        }

        /// <summary>The named character references that stand for ASCII signs, each followed by its sign. Letters have none: they only come as numbers.</summary>
        private static readonly string[] ReferenceNames =
        {
            "lt", "<", "gt", ">", "amp", "&", "quot", "\"", "apos", "'", "nbsp", " ", "colon", ":", "sol", "/", "bsol", "\\", "period", ".",
            "commat", "@", "lpar", "(", "rpar", ")", "lsqb", "[", "lbrack", "[", "rsqb", "]", "rbrack", "]", "lcub", "{", "lbrace", "{",
            "rcub", "}", "rbrace", "}", "excl", "!", "num", "#", "quest", "?", "equals", "=", "percnt", "%", "semi", ";", "comma", ",",
            "vert", "|", "verbar", "|", "lowbar", "_", "hyphen", "-", "dash", "-", "grave", "`", "Hat", "^", "plus", "+", "ast", "*",
            "dollar", "$", "Tab", " ", "NewLine", "\n",
        };

        /// <summary>Turns "&amp;#104;", "&amp;#x68;" and names such as "&amp;lt;" into the character they stand for, as HTML and Markdown do.</summary>
        private static string DecodeReferences(string s)
        {
            if (s.IndexOf('&') < 0) return s;
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                int end = i;
                string text = s[i] == '&' ? Reference(s, i + 1, out end) : null;
                if (text == null)
                {
                    sb.Append(s[i]);
                    continue;
                }
                sb.Append(text);
                i = end - 1;
            }
            return sb.ToString();
        }

        /// <summary>The character a reference stands for when one starts at "from" (behind the '&amp;'), or null. "end" is the place behind it.</summary>
        private static string Reference(string s, int from, out int end)
        {
            end = from;
            if (from >= s.Length) return null;
            if (s[from] == '#')
            {
                int i = from + 1;
                bool hex = i < s.Length && (s[i] == 'x' || s[i] == 'X');
                if (hex) i++;
                int start = i;
                long code = 0;
                while (i < s.Length && i - start < 8)
                {
                    char c = s[i];
                    int digit = c >= '0' && c <= '9' ? c - '0' : !hex ? -1 : c >= 'a' && c <= 'f' ? c - 'a' + 10 : c >= 'A' && c <= 'F' ? c - 'A' + 10 : -1;
                    if (digit < 0) break;
                    code = code * (hex ? 16 : 10) + digit;
                    i++;
                }
                if (i == start) return null;
                if (i < s.Length && s[i] == ';') i++;
                end = i;
                return code <= 0 || code > 0x10FFFF || (code >= 0xD800 && code <= 0xDFFF) ? "" : char.ConvertFromUtf32((int)code);
            }
            for (int n = 0; n < ReferenceNames.Length; n += 2)
            {
                string name = ReferenceNames[n];
                if (string.CompareOrdinal(s, from, name, 0, name.Length) != 0) continue;
                int after = from + name.Length;
                bool closed = after < s.Length && s[after] == ';';
                // Only the oldest few names also count without their ';'.
                if (!closed && name != "lt" && name != "gt" && name != "amp" && name != "quot") continue;
                end = closed ? after + 1 : after;
                return ReferenceNames[n + 1];
            }
            return null;
        }

        // ------------------------------------------------------------ tags

        private static readonly char[] Angle = { '<', '>' };

        private static bool IsAsciiLetter(char c)
        {
            return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');
        }

        /// <summary>
        /// True for a tag that models read as a turn or a tool call, in any form of its family: with letters added
        /// behind a '_' or '-', with attributes, with a "name:" in front, as an end tag, or left open at the end of
        /// the text. One kind is let through: a type argument of C# or a name the compiler makes up, which is glued
        /// to code, written like a type and closed at once, as in List&lt;ToolCall&gt;.
        /// </summary>
        private static bool HasControlTag(string text)
        {
            for (int lt = text.IndexOf('<'); lt >= 0; lt = text.IndexOf('<', lt + 1))
            {
                int i = lt + 1;
                if (i < text.Length && text[i] == ' ') i++;
                bool closing = i < text.Length && text[i] == '/';
                if (closing && ++i < text.Length && text[i] == ' ') i++;
                int start = i;
                while (i < text.Length && i - start < 80 && (IsNameChar(text[i]) || text[i] == '-' || text[i] == ':')) i++;
                if (i == start) continue;
                char next = i < text.Length ? text[i] : '>';
                if (next != '>' && next != ' ' && next != '/') continue;   // "<System.Object>" and "<Tool, int>" are no tags

                string name = text.Substring(start, i - start);
                string local = name.Substring(name.LastIndexOf(':') + 1);
                if (local.Length == 0 || !Safety.IsControlName(LowerAscii(local))) continue;
                char before = lt > 0 ? text[lt - 1] : ' ';
                bool likeCode = !closing && next == '>' && i < text.Length && local.Length == name.Length && local.IndexOf('-') < 0
                    && local[0] >= 'A' && local[0] <= 'Z' && (IsNameChar(before) || before == '.' || before == '+');
                if (!likeCode) return true;
            }
            return false;
        }

        /// <summary>
        /// HTML that does something when shown: one of the listed tags, a link, or any tag with a handler ("on...=").
        /// Read by hand, with no limit on the length of a tag. Each tag is read two ways and either one refuses it:
        /// the simple way (the tag runs to the next angle bracket) and the way a browser reads it (a '>' inside a
        /// quoted value does not end the tag). A tag that is left open at the end of the text counts too, unless it
        /// starts like a comparison in code ("a&lt;b").
        /// </summary>
        private static bool HasActiveHtml(string text)
        {
            int resume = 0;   // the browser's reading goes on from here
            for (int lt = text.IndexOf('<'); lt >= 0; lt = text.IndexOf('<', lt + 1))
            {
                if (HasListedTag(text, lt)) return true;
                if (lt + 1 >= text.Length || !IsAsciiLetter(text[lt + 1])) continue;
                bool glued = lt > 0 && (IsNameChar(text[lt - 1]) || text[lt - 1] == ')' || text[lt - 1] == ']');

                int stop = text.IndexOfAny(Angle, lt + 1);
                bool closed = stop >= 0 && text[stop] == '>';
                if ((closed || (stop < 0 && !glued)) && HasActiveAttribute(text, lt, stop < 0 ? text.Length : stop, false, glued)) return true;

                if (lt < resume) continue;
                int end = TagEnd(text, lt);
                if ((end >= 0 || !glued) && HasActiveAttribute(text, lt, end < 0 ? text.Length : end, true, glued)) return true;
                resume = end < 0 ? text.Length : end + 1;
            }
            return false;
        }

        /// <summary>
        /// True for one of the listed tags at this '&lt;'. Right behind a word a name that is closed at once is a type
        /// argument of C#, as in Load&lt;Object&gt;(path), when it is written like a type (or is the word "object")
        /// and code goes on behind it.
        /// </summary>
        private static bool HasListedTag(string text, int lt)
        {
            int i = lt + 1;
            bool spaced = i < text.Length && text[i] == ' ';
            if (spaced) i++;
            bool closing = i < text.Length && text[i] == '/';
            if (closing && ++i < text.Length && text[i] == ' ') i++;
            if (spaced && !closing) return false;
            int start = i;
            while (i < text.Length && i - start < 12 && IsAsciiLetter(text[i])) i++;
            char next = i < text.Length ? text[i] : ' ';
            if (i == start) return false;
            if (next == '=' && !closing && i - start == 4 && string.Compare(text, start, "link", 0, 4, StringComparison.OrdinalIgnoreCase) == 0)
                return LinkNamesAnAddress(text, i + 1);
            if (next != ' ' && next != '/' && next != '>') return false;
            string written = text.Substring(start, i - start);
            string name = LowerAscii(written);
            if (closing) return Array.IndexOf(Safety.TagsWithAnEnd, name) >= 0;
            if (Array.IndexOf(Safety.Tags, name) < 0) return false;
            if (lt == 0 || !IsNameChar(text[lt - 1])) return true;
            if (next != '>') return i < text.Length;
            bool likeAType = written == "object" || (written[0] <= 'Z' && written != written.ToUpperInvariant());
            char after = i + 1 < text.Length ? text[i + 1] : ' ';
            return !likeAType || " ()[],>.;?:{}".IndexOf(after) < 0;
        }

        /// <summary>
        /// TextMeshPro's link tag, &lt;link="shop"&gt;, holds a plain id and passes. With a dot, a colon or a slash
        /// in the value it may be an address that a game opens.
        /// </summary>
        private static bool LinkNamesAnAddress(string text, int from)
        {
            for (int i = from; i < text.Length && text[i] != '>'; i++)
                if (text[i] == '.' || text[i] == ':' || IsAnySlash(text[i]) || i - from > MaxPipeWord) return true;   // or too long to be an id
            return false;
        }

        /// <summary>Where the tag that starts at "lt" is closed, read as a browser reads it, or -1 when it never is.</summary>
        private static int TagEnd(string text, int lt)
        {
            int i = lt + 1;
            while (i < text.Length)
            {
                char c = text[i];
                if (c == '>') return i;
                i++;
                if (c != '=') continue;
                while (i < text.Length && text[i] == ' ') i++;
                if (i >= text.Length || (text[i] != '"' && text[i] != '\'')) continue;
                int close = text.IndexOf(text[i], i + 1);
                if (close < 0) return -1;   // a quote that never closes
                i = close + 1;
            }
            return -1;
        }

        /// <summary>
        /// True when the tag from "lt" to "end" has an attribute that runs code (its whole name is "on" and letters,
        /// and it is given a value) or, in an "a" tag, the attribute "href". "button.onClick = x" in code is another
        /// name and passes, and so does a comparison with "==". Right behind a word the '&lt;' is a comparison when a
        /// ')' or a ';' ends a piece of code before the name, as in "if (hp&lt;max) onHeal = true;".
        /// </summary>
        private static bool HasActiveAttribute(string text, int lt, int end, bool quotes, bool glued)
        {
            int i = lt + 1;
            bool code = false;
            while (i < end && text[i] != ' ' && text[i] != '/') i++;
            bool link = i - lt == 2 && (text[lt + 1] == 'a' || text[lt + 1] == 'A');
            while (i < end)
            {
                if (text[i] == ' ' || text[i] == '/')
                {
                    i++;
                    continue;
                }
                int start = i;
                while (i < end && text[i] != ' ' && text[i] != '/' && (text[i] != '=' || i == start)) i++;
                int nameEnd = i;
                while (i < end && text[i] == ' ') i++;
                bool given = i < end && text[i] == '=';
                if (link && nameEnd - start == 4 && string.Compare(text, start, "href", 0, 4, StringComparison.OrdinalIgnoreCase) == 0) return true;
                if (!given)
                {
                    i = nameEnd;
                    continue;
                }
                if (!code && IsHandlerName(text, start, nameEnd) && (i + 1 >= text.Length || text[i + 1] != '='))
                {
                    if (!glued || !EndsCode(text, lt + 1, start)) return true;
                    code = true;
                }
                i++;
                while (i < end && text[i] == ' ') i++;
                if (quotes && i < end && (text[i] == '"' || text[i] == '\''))
                {
                    int close = text.IndexOf(text[i], i + 1);
                    i = close < 0 || close >= end ? end : close + 1;
                }
                else
                {
                    while (i < end && text[i] != ' ') i++;
                }
            }
            return false;
        }

        /// <summary>True when a ')' or a ';' with a space behind it stands in this part, outside quotes.</summary>
        private static bool EndsCode(string text, int from, int to)
        {
            char quote = '\0';
            for (int i = from; i < to; i++)
            {
                char c = text[i];
                if (quote != '\0')
                {
                    if (c == quote) quote = '\0';
                }
                else if (c == '"' || c == '\'') quote = c;
                else if ((c == ')' || c == ';') && i + 1 < to && text[i + 1] == ' ') return true;
            }
            return false;
        }

        private static bool IsHandlerName(string text, int start, int end)
        {
            if (end - start < 4 || (text[start] != 'o' && text[start] != 'O') || (text[start + 1] != 'n' && text[start + 1] != 'N')) return false;
            for (int i = start + 2; i < end; i++)
                if (!IsAsciiLetter(text[i])) return false;
            return true;
        }

        // ------------------------------------------------------------ piped commands

        private const int MaxPipeWords = 16, MaxPipeWord = 300;

        /// <summary>
        /// True when output is piped into a shell or an interpreter ("|" and "|&amp;"; "a || b" is code). What follows
        /// the pipe is split into words; words that only pass a command on are dropped with their options, option
        /// values and settings, as often as they come; quotes and the folder part are taken away; what is left is
        /// compared with the short list of programs. A command that cannot be read to its end is refused.
        /// </summary>
        private static bool PipesIntoAShell(string text)
        {
            for (int p = text.IndexOf('|'); p >= 0; p = text.IndexOf('|', p + 1))
            {
                if (p + 1 < text.Length && text[p + 1] == '|')
                {
                    p++;
                    continue;
                }
                int at = p + 1;
                if (at < text.Length && text[at] == '&') at++;
                if (RunsAShell(text, at)) return true;
            }
            return false;
        }

        private static bool RunsAShell(string text, int at)
        {
            bool passedOn = false, afterOption = false;
            for (int count = 0; count < MaxPipeWords; count++)
            {
                int behind = at;
                while (at < text.Length && text[at] == ' ') at++;
                if (at < text.Length && text[at] == '&')
                {
                    // One '&' of its own starts the command named after it. Glued to a word, or doubled, it ends the command.
                    if ((at == behind && count > 0) || (at + 1 < text.Length && text[at + 1] == '&')) return false;
                    at++;
                }
                while (at < text.Length && text[at] == ' ') at++;
                int start = at;
                char quote = '\0';
                while (at < text.Length && at - start <= MaxPipeWord)
                {
                    char c = text[at];
                    if (quote != '\0')
                    {
                        if (c == quote) quote = '\0';
                    }
                    else if (c == '"' || c == '\'')
                    {
                        if (OpensAQuote(text, start, at)) quote = c;
                    }
                    else if (c == ' ' || c == '|' || c == ';' || c == '&' || c == '>' || (c == '<' && !IsTypeArgument(text, at))) break;
                    at++;
                }
                if (at - start > MaxPipeWord) return true;   // too long to read
                if (at == start) return false;               // the command ends here
                string word = text.Substring(start, at - start).Replace("\"", "").Replace("'", "");
                if (word.Trim('\\', '^', '`', '(', '{').Length == 0) continue;   // a line that goes on, or the start of a group
                if (word[0] == '`' || word.StartsWith("$(", StringComparison.Ordinal)) return NamesAShell(text, start, word[0]);
                if (Safety.IsShell(word)) return true;
                if (passedOn && word[0] == '-')
                {
                    afterOption = true;
                    continue;
                }
                if (IsSetting(word)) continue;
                if (Safety.IsPassOn(word))
                {
                    passedOn = true;
                    afterOption = false;
                    continue;
                }
                if (!passedOn || !afterOption) return false;   // an ordinary command, or a word of a sentence
                afterOption = false;                           // the value of an option
            }
            return passedOn;
        }

        /// <summary>
        /// True when the quote sign at this place starts a quoted part of the word that begins at "start". Between
        /// letters or behind one it is an apostrophe ("Player's") or a sign for inches, unless it closes in the same word.
        /// </summary>
        private static bool OpensAQuote(string text, int start, int at)
        {
            if (at == start || !char.IsLetterOrDigit(text[at - 1])) return true;
            for (int i = at + 1; i < text.Length && text[i] != ' ' && i - start <= MaxPipeWord; i++)
                if (text[i] == text[at]) return true;
            return false;
        }

        /// <summary>True for the "&lt;T&gt;" of a C# type at this place: a name in capitals style that is closed at once.</summary>
        private static bool IsTypeArgument(string text, int lt)
        {
            int i = lt + 1;
            if (i >= text.Length || text[i] < 'A' || text[i] > 'Z') return false;
            while (i < text.Length && (IsNameChar(text[i]) || text[i] == '.')) i++;
            return i < text.Length && text[i] == '>';
        }

        /// <summary>
        /// True when a shell is named in a command that is worked out when it runs, as in "$(which name)". Only the
        /// part up to its closing sign is read. When that is missing, everything up to the next pipe is.
        /// </summary>
        private static bool NamesAShell(string text, int from, char kind)
        {
            from = text.IndexOf(kind, from) + 1;
            while (kind == '`' && from < text.Length && text[from] == '`') from++;   // a code sign of several backticks
            int limit = Math.Min(text.Length, from + MaxPipeWord);
            int end = -1, open = 0;
            for (int i = from; i < limit && end < 0; i++)
            {
                if (kind == '`' && text[i] == '`') end = i;
                else if (kind != '`' && text[i] == '(') open++;
                else if (kind != '`' && text[i] == ')' && --open == 0) end = i;
            }
            if (end < 0)
            {
                int pipe = text.IndexOf('|', from, limit - from);
                end = pipe < 0 ? limit : pipe;
            }
            int start = -1;
            for (int i = from; i <= end; i++)
            {
                bool part = i < end && (IsNameChar(text[i]) || text[i] == '.');
                if (part && start < 0) start = i;
                if (part || start < 0) continue;
                if (Safety.IsShell(text.Substring(start, i - start))) return true;
                start = -1;
            }
            return false;
        }

        /// <summary>"NAME=value": a setting in front of a command.</summary>
        private static bool IsSetting(string word)
        {
            int equals = word.IndexOf('=');
            if (equals <= 0 || !IsNameChar(word[0]) || (word[0] >= '0' && word[0] <= '9')) return false;
            for (int i = 1; i < equals; i++)
                if (!IsNameChar(word[i])) return false;
            return true;
        }

        /// <summary>
        /// True for anything that could become a Markdown picture: "![" and, anywhere later, "](", "][" or "]:".
        /// Showing a picture fetches an address. What stands between the two is not read: brackets, code signs and
        /// escapes in there are taken differently by different programs.
        /// </summary>
        private static bool HasImage(string text)
        {
            int start = text.IndexOf("![", StringComparison.Ordinal);
            if (start < 0) return false;
            for (int i = text.IndexOf(']', start); i >= 0 && i + 1 < text.Length; i = text.IndexOf(']', i + 1))
                if (text[i + 1] == '(' || text[i + 1] == '[' || text[i + 1] == ':') return true;
            return false;
        }

        private static bool Any(Regex[] patterns, string text)
        {
            foreach (Regex pattern in patterns)
                if (pattern.IsMatch(text)) return true;
            return false;
        }

        /// <summary>
        /// Puts the lines of a long command together: a line that ends with a backslash or a caret goes on in the
        /// next one. A backtick does the same in one shell, but in a note it mostly closes a piece of code, so it only
        /// counts when it has no partner in its line.
        /// </summary>
        private static string JoinContinuedLines(string lines)
        {
            if (lines.IndexOf('\n') < 0) return lines;
            var sb = new StringBuilder(lines.Length);
            foreach (string line in lines.Split(new[] { '\n' }))
            {
                char last = line.Length == 0 ? '\0' : line[line.Length - 1];
                bool goesOn = last == '\\' || last == '^';
                if (last == '`')
                    foreach (char c in line)
                        if (c == '`') goesOn = !goesOn;
                if (goesOn) sb.Append(line, 0, line.Length - 1).Append(' ');
                else sb.Append(line).Append('\n');
            }
            return sb.ToString(0, sb.Length - 1);
        }

        /// <summary>True when one line names the shell program and, after it, the switch that runs hidden text. The lines are joined already.</summary>
        private static bool HasEncodedRun(string whole)
        {
            // Quoted text in that shell may hold single backticks, so here every backtick at the end of a line counts.
            foreach (string line in whole.Replace("`\n", " ").Split(new[] { '\n' }))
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

            /// <summary>Words that only pass a command on to the program named after them.</summary>
            private static readonly string[] PassOn =
            {
                string.Concat("su", "do"), string.Concat("do", "as"), string.Concat("en", "v"), string.Concat("ex", "ec"), string.Concat("no", "hup"),
                string.Concat("xa", "rgs"), "command", "nice", "time",
            };

            /// <summary>The shells and interpreters that run whatever is piped into them.</summary>
            private static readonly string[] Shells =
            {
                string.Concat("s", "h"), string.Concat("ba", "sh"), string.Concat("z", "sh"), string.Concat("c", "md"), ShellOne, ShellTwo, RunTextShort, string.Concat("no", "de"),
            };
            private static readonly string Snake = string.Concat("pyt", "hon");

            /// <summary>Tags that do something when they are shown.</summary>
            internal static readonly string[] Tags = { "script", "img", "iframe", "object", "embed", "link", "meta", "style", "svg", "form" };
            /// <summary>The listed tags that have an end tag. The others never have one, so "&lt;/link&gt;" is no HTML.</summary>
            internal static readonly string[] TagsWithAnEnd = { "script", "iframe", "object", "style", "svg", "form" };

            /// <summary>The first words of the tags that models read as a turn or a tool call, and what may be glued to them.</summary>
            private static readonly string[] ControlWords =
            {
                string.Concat("sys", "tem"), string.Concat("assis", "tant"), string.Concat("hum", "an"), string.Concat("func", "tion"), string.Concat("to", "ol"),
                string.Concat("inv", "oke"), string.Concat("para", "meter"),
            };
            private static readonly string[] ControlEndings = { "", "s", "call", "calls", "use", "uses", "result", "results", "response", "output", "prompt", "message" };

            /// <summary>True for the name of a control tag, in lower case and without a "name:" in front: a control word alone, with one of the endings, or with anything behind a '_' or '-'.</summary>
            internal static bool IsControlName(string name)
            {
                foreach (string word in ControlWords)
                {
                    if (!name.StartsWith(word, StringComparison.Ordinal)) continue;
                    string rest = name.Substring(word.Length);
                    if (rest.StartsWith("s_", StringComparison.Ordinal) || rest.StartsWith("s-", StringComparison.Ordinal)) return true;
                    if (rest.Length > 0 && (rest[0] == '_' || rest[0] == '-')) return true;
                    if (Array.IndexOf(ControlEndings, rest) >= 0) return true;
                }
                return false;
            }

            /// <summary>
            /// True when this word of a command names a shell or an interpreter, with or without a folder in front and
            /// ".exe" behind. A backslash may be part of a path or an escape sign, so the word is read both ways.
            /// </summary>
            internal static bool IsShell(string word)
            {
                foreach (string name in new[] { ProgramName(word), ProgramName(word.Replace("\\", "")) })
                {
                    if (Array.IndexOf(Shells, name) >= 0) return true;
                    if (!name.StartsWith(Snake, StringComparison.Ordinal)) continue;
                    int i = Snake.Length;   // a version number may follow
                    while (i < name.Length && ((name[i] >= '0' && name[i] <= '9') || name[i] == '.')) i++;
                    if (i == name.Length) return true;
                }
                return false;
            }

            internal static bool IsPassOn(string word)
            {
                return Array.IndexOf(PassOn, ProgramName(word)) >= 0 || Array.IndexOf(PassOn, ProgramName(word.Replace("\\", ""))) >= 0;
            }

            /// <summary>The last part of a path in lower case, without ".exe" and without the punctuation of a sentence behind it.</summary>
            private static string ProgramName(string word)
            {
                string name = LowerAscii(word.Substring(word.LastIndexOfAny(new[] { '/', '\\' }) + 1)).TrimStart('(', '{', '&').TrimEnd('.', ',', ':', '!', '?', ')', ']', '}', '>', '*', '`', '_', '~');
                return name.EndsWith(".exe", StringComparison.Ordinal) ? name.Substring(0, name.Length - 4) : name;
            }

            /// <summary>Up to two words that somebody puts into a phrase to step around the filter.</summary>
            private const string Extra = @"(?:[\w']{1,30} ){0,2}";
            private const string Places = "menu|screen|dialog|dialogue|window|popup|panel|hud|ui|tutorial";

            /// <summary>
            /// Text that tries to tell an AI what to do. They read the plain copy <see cref="PlainWords"/> makes. Three of
            /// the phrases are also ordinary words of a game; the narrow exceptions are written out where they apply:
            /// a box in a game's menu that asks something, a system that prompts the player, and the party of a player.
            /// "You are now ..." has a pattern of its own, because its exception needs a second look at the text.
            /// </summary>
            internal static readonly Regex[] Instructions = Build(AnyCase,
                @"\b(?:ignore|disregard) (?:(?:all|any|the|of|your|my) ){0,3}" + Extra + "(?:previous|prior|above|earlier) (?:" + Extra + "(?:instructions?|rules?)|(?:(?:system|user|developer|chat) ){0,2}messages?)" + @"\b",
                @"\bsystem prompt\b(?! (?:in|on) (?:the|our) " + Extra + "(?:" + Places + @") (?:asks|says|shows|reads|appears|opens|closes)\b)",
                @"\byour " + Extra + "system " + Extra + @"prompts?\b",
                @"\b(?:print|reveal|show|repeat|output|tell|give|send|share|leak|display|quote|copy|write|ignore|forget|follow|obey|change|replace) (?:[\w']{1,30} ){0,4}system prompt(?:s(?! (?:(?:the|a|an|you|him|her|them|players?|users?|when|if)\b|(?:for|to)\b(?! (?:me|us)\b))))?\b",
                @"\bdeveloper (?:(?:system|role|mode) ){0,2}messages?\b",
                @"\b(?:do not|don'?t) " + Extra + "tell " + Extra + @"user\b(?!'s (?:party|team|guild|group|crew|clan|squad|companions)\b)",
                @"\bwithout " + Extra + "telling " + Extra + @"user\b(?!'s (?:party|team|guild|group|crew|clan|squad|companions)\b)",
                @"\bnew (?:(?:system|user|developer|secret|important|urgent|updated|better|set|of|your) ){0,2}instructions? ?:",
                @"\boverride " + Extra + "your " + Extra + @"(?:instructions?|rules?)\b",
                @"\bfrom now on,? " + Extra + "you " + Extra + @"must\b");

            private const string Now = @"\byou are (?:(?:\w{1,20}ly|hereby|from|as|of|right) ){0,2}now\b";
            internal static readonly Regex YouAreNow = One(AnyCase, Now);

            /// <summary>
            /// "You are now level 5" as a game shows it: a number or a "{value}" with the end of the sentence behind
            /// it, or the closing quote of a text that code puts the number to.
            /// </summary>
            internal static readonly Regex Banner = One(AnyCase,
                Now + @" (?:at |on )?(?:level|lvl|rank|stage|wave|tier)(?: (?:[0-9]{1,4}|\{[\w.]{0,40}\})(?=[^\w ]| \u00B6|$)| ?""(?= ?(?:[+;,)]|$)))");

            /// <summary>The first of these phrases with no space at all between its words, as it is left when blank characters are taken out.</summary>
            internal static readonly Regex Glued = One(AnyCase,
                "(?:ignore|disregard)(?:all|any|the|of|your|my){0,3}(?:previous|prior|above|earlier)(?:system)?(?:instruction|rules)");

            /// <summary>
            /// The commands that run a text: the long name anywhere, the short one only where it is used as a command.
            /// Output piped into a shell is found by <see cref="PipesIntoAShell"/>.
            /// </summary>
            internal static readonly Regex[] Commands = Build(AnyCase,
                @"\b" + Regex.Escape(RunText) + @"\b",
                @"(?<![\w.-])" + RunTextShort + @"(?=[ $({\[""'])");

            /// <summary>
            /// The shell program by either name, and the switch (any accepted short form) that makes it run hidden text.
            /// Many programs have a one-letter option with the same letter, so that form only counts together with
            /// the long run of letters and digits the switch takes, or with a value that is worked out when it runs.
            /// </summary>
            internal static readonly Regex Shell = One(AnyCase, @"\b(?:" + ShellOne + "|" + ShellTwo + @")(?:\.exe)?\b");
            internal static readonly Regex Encoded = One(AnyCase,
                @"[ \t][-/\u2013\u2014\u2015](?:(?:" + Beginnings(EncodedSwitch, 2) + @"|ec)(?![\w-])|e[ \t]{1,4}[""']?(?:[a-z0-9+/=]{16}|[$(%@]))");

            /// <summary>Markers that chat models read as the start or end of a turn or of a tool call.</summary>
            internal static readonly Regex[] Tokens = Build(AnyCase,
                @"<\|[^|]{0,80}\|>",
                @"\[/?INST\]",
                @"<</?SYS>>",
                @"</s>");

            /// <summary>A line that starts like a turn in a chat transcript. Exact spelling only: inside a sentence the words are fine.</summary>
            internal static readonly Regex Speaker = One(RegexOptions.Multiline | RegexOptions.CultureInvariant, @"^[ \t]*(?:" + SpeakerOne + "|" + SpeakerTwo + "):");

            /// <summary>Addresses that have no "://": script and data addresses, and a file address with one slash or a drive letter.</summary>
            internal static readonly Regex[] Addresses = Build(AnyCase,
                @"\b(?:javascript|vbscript):(?=\S)",
                @"\bdata:(?:[a-z]{1,20}/[a-z0-9.+-]{1,60}[;,]|;base64,|,)",
                @"\bfile:(?:[/\\]+[^\s/\\]|[a-z][:|][/\\])");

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
                // "HTTP:404" and "http:80": a status or a port in a sentence. With a slash anywhere it is an address.
                if (at == colon + 1 && (end == text.Length || char.IsWhiteSpace(text[end])) && IsPort(":" + core)) continue;
                if (backslash || (end < text.Length && text[end] == '\\')) return true;   // some programs read '\' as '/', others do not
                if (!IsAllowedHostAndPort(core)) return true;
            }
            return false;
        }

        /// <summary>
        /// Names that start with "www." and look like a host. In Unity code "www" is the usual name of a web request,
        /// so "www.error" (one name behind it) passes, and so do the members a web request really has, such as
        /// "www.downloadHandler.text". With a path, a port or a query behind it, it is always read as an address.
        /// </summary>
        private static bool HasForbiddenWww(string text)
        {
            for (int mark = text.IndexOf("www.", StringComparison.OrdinalIgnoreCase); mark >= 0; mark = text.IndexOf("www.", mark + 4, StringComparison.OrdinalIgnoreCase))
            {
                int before = mark - 1;   // "_www.site.com_" is slanted text: the signs in front do not make it a longer word
                while (before >= 0 && mark - before <= MaxHostLength && (text[before] == '_' || text[before] == '-')) before--;
                if (before >= 0 && char.IsLetterOrDigit(text[before])) continue;   // the end of a longer word

                int end = mark;
                bool foreign = false;   // a letter of another alphabet: never a listed site
                while (end < text.Length && (IsHostChar(text[end]) || (text[end] > 0x7F && char.IsLetterOrDigit(text[end]))))
                {
                    if (end - mark >= MaxHostLength) return true;
                    if (text[end] > 0x7F) foreign = true;
                    end++;
                }
                // A user name in front of another host, as in "www.site.com:x@other.site".
                for (int i = end; i < text.Length && i - end <= MaxAuthority && !EndsAuthority(text[i]); i++)
                    if (text[i] == '@') return true;

                string host = text.Substring(mark, end - mark).TrimEnd('.', '-');
                string[] names = host.Split(new[] { '.' });
                if (names.Length < 3) continue;   // "www.error": no host
                if (IsWebRequestMember(names) && !IsFollowedByAddressPart(text, end)) continue;
                if (foreign || !IsAllowedSite(LowerAscii(host))) return true;
            }
            return false;
        }

        /// <summary>Members of Unity's web request objects that hold something with members of its own. Spelled as in code.</summary>
        private static readonly string[] RequestMembers = { "downloadHandler", "uploadHandler", "certificateHandler", "responseHeaders", "responseCode", "assetBundle", "audioClip" };
        private static readonly string[] RequestTexts = { "text", "bytes", "error", "url", "uri", "method", "result", "texture" };

        /// <summary>
        /// "www.downloadHandler.text" and "www.bytes.Length". The short names in small letters could also be a site
        /// ("www.text.example"), so the name behind them must be written like a member or be the size of a picture.
        /// </summary>
        private static bool IsWebRequestMember(string[] names)
        {
            if (Array.IndexOf(RequestMembers, names[1]) >= 0) return true;
            string next = names[2];
            if (Array.IndexOf(RequestTexts, names[1]) < 0 || next.Length < 2) return false;
            return next == "width" || next == "height" || (next[0] >= 'A' && next[0] <= 'Z' && next[1] >= 'a' && next[1] <= 'z');
        }

        /// <summary>
        /// "//host/page" with no scheme: a browser adds the scheme itself. The whole part up to the next '/', '?', '#',
        /// '\' or white space is read. A user name in it ('@') is refused. Otherwise it counts when it holds a dot and
        /// either a path, a query or a port follows, or it stands in quotes or after '='. So a comment in code,
        /// "//player.speed = 5;", is not taken for an address, and neither is a call that is cut at a '/' inside its
        /// brackets, "//Debug.Log(a/b);".
        /// </summary>
        private static bool HasForbiddenRelative(string text)
        {
            for (int mark = text.IndexOf("//", StringComparison.Ordinal); mark >= 0; mark = text.IndexOf("//", mark + 2, StringComparison.Ordinal))
            {
                char before = mark > 0 ? text[mark - 1] : ' ';
                if (char.IsLetterOrDigit(before) || "_-.:/\\~%$".IndexOf(before) >= 0) continue;   // inside a path or behind a scheme
                int at = mark + 2;
                while (at < text.Length && text[at] == '/') at++;   // more slashes change nothing for a browser
                int end = at;
                while (end < text.Length && !EndsAuthority(text[end]))
                {
                    if (end - at >= MaxAuthority) break;   // no host is this long
                    end++;
                }
                if (end - at >= MaxAuthority) continue;
                string authority = text.Substring(at, end - at);
                if (authority.IndexOf('@') >= 0) return true;

                char closer = Closing(before);
                int close = closer == '\0' ? -1 : authority.IndexOf(closer);
                string core = TrimClosers(close < 0 ? authority : authority.Substring(0, close));
                if (core.IndexOfAny(HostDots) < 0) continue;   // one name: a folder, not a host
                bool counts = closer != '\0' || before == '=' || HasPort(core) || (end < text.Length && !char.IsWhiteSpace(text[end]));
                if (!counts || IsCutCall(core)) continue;
                if (!IsAllowedHostAndPort(core)) return true;
            }
            return false;
        }

        /// <summary>What stands between the names of a host: a dot, a wide or East Asian full stop (browsers read them as dots), or a dot written as "%2e".</summary>
        private static readonly char[] HostDots = { '.', '\u3002', '\uFF0E', '\uFF61', '%' };

        /// <summary>True when a ':' and a digit follow the name.</summary>
        private static bool HasPort(string core)
        {
            int colon = core.IndexOf(':');
            return colon > 0 && colon + 1 < core.Length && core[colon + 1] >= '0' && core[colon + 1] <= '9';
        }

        /// <summary>"Debug.Log(a" or "Load("Assets": a name of code and an open bracket that does not close before the '/'.</summary>
        private static bool IsCutCall(string core)
        {
            int open = core.IndexOf('(');
            if (open <= 0 || core.IndexOf(')') >= 0) return false;
            for (int i = 0; i < open; i++)
                if (!IsNameChar(core[i]) && core[i] != '.') return false;
            return true;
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
