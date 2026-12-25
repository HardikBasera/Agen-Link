using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace AgenLink.UserMemory
{
    /// <summary>One file that would be committed with text from a private note in it.</summary>
    internal sealed class LeakHit
    {
        /// <summary>The note's id. Never its text.</summary>
        public string NoteId;

        /// <summary>The file as git names it, for example "Assets/Scripts/Player.cs". Empty when the diff did not name one.</summary>
        public string File;
    }

    /// <summary>
    /// Looks for text from private notes in what a commit would add.
    ///
    /// A text is read as its words: lower case, and everything that is not a letter, a digit or a sign on a letter only separates words. Eight words
    /// in a row that are in a note and in the added lines of one file count as a copy. Capitals, punctuation, comment marks and
    /// line breaks therefore do not hide a copy. A note of five to seven words counts only as a whole, and a note under five
    /// words is never looked for: it would be found by chance all the time.
    ///
    /// What this cannot see: a note that was reworded, a copy with a word changed in every run of eight, text inside a binary
    /// file, and anything that is not in the diff it is given.
    ///
    /// The diff is read as it streams by, a piece at a time. Nothing of it is kept, so a commit of a whole project costs no
    /// memory. No Unity API in here.
    /// </summary>
    internal static class LeakCheck
    {
        /// <summary>Words in a row that count as a copy.</summary>
        public const int Run = 8;

        /// <summary>A note with fewer words than this is never looked for.</summary>
        private const int Shortest = 5;

        /// <summary>
        /// Chinese, Japanese, Thai and a few others write no spaces, so there a whole clause would be one word. Each such
        /// character is a unit of its own, and this many of them are worth one word: 24 in a row count as a copy. The
        /// guard of the project notes (mcp-server/src/userMemory.ts) has the same rule.
        /// </summary>
        private const int PerWord = 3;
        /// <summary>The most units one run can have.</summary>
        private const int MostUnits = Run * PerWord;

        // FNV-1a, 64 bit. Written out here because string.GetHashCode gives other numbers on another runtime, and in every
        // run on some. A word is hashed over its letters, a run over the hashes of its words.
        private const ulong Offset = 14695981039346656037UL;
        private const ulong Prime = 1099511628211UL;

        private const int PieceSize = 32768;
        private const int LongestHeader = 8192;
        private const int NamesShown = 3;
        private const int LongestName = 120;
        private const string NoName = "a file without a name";

        /// <summary>For the characters under 128: the lower case letter or the digit, and 0 for everything that separates words.</summary>
        private static readonly byte[] Ascii = BuildAscii();

        private static byte[] BuildAscii()
        {
            var table = new byte[128];
            for (int c = '0'; c <= '9'; c++) table[c] = (byte)c;
            for (int c = 'a'; c <= 'z'; c++) table[c] = (byte)c;
            for (int c = 'A'; c <= 'Z'; c++) table[c] = (byte)(c + 32);
            return table;
        }

        /// <summary>
        /// The texts under which a note is looked for: its title, summary and body, and the title with the body right behind
        /// it. That second one is how an AI is told a rule, so a copy has it in that order, and with the summary in between
        /// a short one would not be recognised.
        /// </summary>
        public static List<string> TextsOf(Note note)
        {
            var texts = new List<string> { note.Title + "\n" + note.Summary + "\n" + note.Body };
            if (!string.IsNullOrWhiteSpace(note.Summary) && !string.IsNullOrWhiteSpace(note.Body)) texts.Add(note.Title + "\n" + note.Body);
            return texts;
        }

        /// <summary>
        /// The numbers that stand for a text: one for every run of eight words in it. A text of five to seven words gives one
        /// number for the whole of it, a shorter one gives none. The same text gives the same numbers in every run and on
        /// every machine.
        /// </summary>
        public static HashSet<ulong> Shingles(string text)
        {
            var shingles = new HashSet<ulong>();
            List<bool> single;
            List<ulong> words = WordHashes(text, out single);
            foreach (KeyValuePair<int, int> run in RunsOf(single)) shingles.Add(RunHash(words, run.Key, run.Value));
            return shingles;
        }

        /// <summary>
        /// The stretches that are looked for, as start and number of units: every shortest one that is worth
        /// <see cref="Run"/> words, or the whole text when it is worth less but at least <see cref="Shortest"/> words.
        /// A character of a script without spaces is worth a third of a word.
        /// </summary>
        private static List<KeyValuePair<int, int>> RunsOf(List<bool> single)
        {
            var runs = new List<KeyValuePair<int, int>>();
            int end = 0, sum = 0;
            for (int start = 0; start < single.Count; start++)
            {
                while (end < single.Count && sum < Run * PerWord) sum += single[end++] ? 1 : PerWord;
                if (sum < Run * PerWord)
                {
                    if (start == 0 && sum >= Shortest * PerWord) runs.Add(new KeyValuePair<int, int>(0, single.Count));
                    break;
                }
                runs.Add(new KeyValuePair<int, int>(start, end - start));
                sum -= single[start] ? 1 : PerWord;
            }
            return runs;
        }

        /// <summary>
        /// Reads the output of "git diff --cached -U0" and says which notes have text in the lines a commit would add.
        /// One hit for each note and file, in the order they are found. Only added lines count: not removed ones, not the
        /// unchanged ones around a change, not the lines that name a file. The added lines of one file are read as one text,
        /// so a note wrapped over several lines is found. Binary files and deleted files have no added lines.
        /// </summary>
        /// <param name="unifiedDiff">The diff. Null or empty gives no hits.</param>
        /// <param name="noteTextById">The text of each note under its id. The text is never kept, shown or logged.</param>
        public static List<LeakHit> FindInDiff(string unifiedDiff, IEnumerable<KeyValuePair<string, string>> noteTextById)
        {
            var scan = new Scan(noteTextById);
            if (string.IsNullOrEmpty(unifiedDiff) || !scan.HasNotes) return scan.Hits;

            var piece = new char[Math.Min(unifiedDiff.Length, PieceSize)];
            for (int at = 0; at < unifiedDiff.Length; at += piece.Length)
            {
                int count = Math.Min(piece.Length, unifiedDiff.Length - at);
                unifiedDiff.CopyTo(at, piece, 0, count);
                scan.Feed(piece, 0, count);
            }
            scan.Finish();
            return scan.Hits;
        }

        /// <summary>
        /// The same, for a diff that is still being written by git. It is read to its end, in pieces, and never held as a whole.
        /// When no note is long enough to look for, nothing is read at all.
        /// </summary>
        public static List<LeakHit> FindInDiff(TextReader unifiedDiff, IEnumerable<KeyValuePair<string, string>> noteTextById)
        {
            var scan = new Scan(noteTextById);
            if (unifiedDiff == null || !scan.HasNotes) return scan.Hits;

            var piece = new char[PieceSize];
            int count;
            while ((count = unifiedDiff.Read(piece, 0, piece.Length)) > 0) scan.Feed(piece, 0, count);
            scan.Finish();
            return scan.Hits;
        }

        /// <summary>The same for a plain text: true when one of the notes has a run in it. For what an AI writes into the project notes.</summary>
        public static bool FindInText(string text, IEnumerable<KeyValuePair<string, string>> noteTextById)
        {
            var scan = new Scan(noteTextById);
            if (!string.IsNullOrEmpty(text) && scan.HasNotes) scan.ReadText(text.ToCharArray());
            return scan.Hits.Count > 0;
        }

        // ---- the words for the user ----------------------------------------------------------------------------------

        /// <summary>
        /// The question to ask before a commit (or a push) goes on. It names the files and nothing else: never a note's text
        /// or id. Empty when there are no hits.
        /// </summary>
        public static string Question(List<LeakHit> hits, bool push)
        {
            List<string> files = Files(hits);
            if (files.Count == 0) return "";
            string doing = push ? "pushed" : "committed";
            string start = files.Count == 1
                ? "A file to be " + doing + " holds"
                : files.Count.ToString(CultureInfo.InvariantCulture) + " files to be " + doing + " hold";
            return start + " text from your private memory: " + Listed(files) + ". " + (push ? "Push" : "Commit") + " anyway?";
        }

        /// <summary>What to tell the user after the answer was no. Empty when there are no hits.</summary>
        public static string Stopped(List<LeakHit> hits, bool push)
        {
            List<string> files = Files(hits);
            if (files.Count == 0) return "";
            return "Cancelled. Nothing was " + (push ? "pushed" : "committed") + ". Text from your private memory is in: " + Listed(files) + ".";
        }

        /// <summary>The question when notes were looked up but cannot be read now, so nothing could be compared.</summary>
        internal const string NotChecked = "Agen-Link could not check these files for text from your private notes. Go on anyway?";

        /// <summary>What to tell the user after the answer to <see cref="NotChecked"/> was no.</summary>
        public static string StoppedUnchecked(bool push)
        {
            return "Cancelled. Nothing was " + (push ? "pushed" : "committed") + ". Agen-Link could not check these files for text from your private notes.";
        }

        /// <summary>The files of the hits, each once, in the order found, made safe to show: no control characters, not too long.</summary>
        public static List<string> Files(List<LeakHit> hits)
        {
            var files = new List<string>();
            if (hits == null) return files;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (LeakHit hit in hits)
            {
                string name = ShownName(hit == null ? null : hit.File);
                if (seen.Add(name)) files.Add(name);
            }
            return files;
        }

        private static string Listed(List<string> files)
        {
            var text = new StringBuilder();
            for (int i = 0; i < files.Count && i < NamesShown; i++)
            {
                if (i > 0) text.Append(", ");
                text.Append(files[i]);
            }
            if (files.Count > NamesShown) text.Append(" and ").Append((files.Count - NamesShown).ToString(CultureInfo.InvariantCulture)).Append(" more");
            return text.ToString();
        }

        private static string ShownName(string file)
        {
            if (string.IsNullOrEmpty(file)) return NoName;
            string name = Clean(file);
            // The end of a path is the file's own name, so that is the part to keep.
            return name.Length <= LongestName ? name : "..." + name.Substring(name.Length - (LongestName - 3));
        }

        /// <summary>A file name may hold any character. One that would break a line or a dialog is shown as a question mark.</summary>
        private static string Clean(string name)
        {
            StringBuilder clean = null;
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (!char.IsControl(c) && c != '\u2028' && c != '\u2029') continue;
                if (clean == null) clean = new StringBuilder(name);
                clean[i] = '?';
            }
            return clean == null ? name : clean.ToString();
        }

        // ---- words and their numbers ---------------------------------------------------------------------------------

        /// <summary>A letter of a script that is written without spaces between the words. The marks of such a script are no letters and are stepped over.</summary>
        private static bool IsUnspaced(char c)
        {
            if (c < '\u0e01') return false;
            bool inRange = c <= '\u0eff'                      // Thai, Lao
                || (c >= '\u1000' && c <= '\u109f')           // Myanmar
                || (c >= '\u1780' && c <= '\u17ff')           // Khmer
                || (c >= '\u3005' && c <= '\u3007')
                || (c >= '\u3041' && c <= '\u30ff')           // Hiragana, Katakana
                || (c >= '\u31f0' && c <= '\u31ff')
                || (c >= '\u3400' && c <= '\u4dbf')           // Han
                || (c >= '\u4e00' && c <= '\u9fff')
                || (c >= '\uf900' && c <= '\ufaff')
                || (c >= '\uff66' && c <= '\uff9d');
            return inRange && char.IsLetterOrDigit(c);
        }

        /// <summary>
        /// A vowel sign or an accent that is a character of its own. It belongs to the word it stands in: Hindi and its
        /// relatives are full of them, and cut at every sign three ordinary words would count as eight.
        /// </summary>
        private static bool IsMark(char c)
        {
            UnicodeCategory kind = char.GetUnicodeCategory(c);
            return kind == UnicodeCategory.NonSpacingMark || kind == UnicodeCategory.SpacingCombiningMark || kind == UnicodeCategory.EnclosingMark;
        }

        /// <summary>The number of every unit of a text: a word, or one character of a script without spaces (<paramref name="single"/> says which).</summary>
        private static List<ulong> WordHashes(string text, out List<bool> single)
        {
            var words = new List<ulong>();
            single = new List<bool>();
            if (text == null) return words;
            ulong word = Offset;
            bool inWord = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                bool alone = IsUnspaced(c);
                if (!alone && (char.IsLetterOrDigit(c) || (inWord && IsMark(c))))
                {
                    word = unchecked((word ^ char.ToLowerInvariant(c)) * Prime);
                    inWord = true;
                    continue;
                }
                if (inWord)
                {
                    words.Add(word);
                    single.Add(false);
                    word = Offset;
                    inWord = false;
                }
                if (!alone) continue;
                words.Add(unchecked((Offset ^ c) * Prime));
                single.Add(true);
            }
            if (inWord)
            {
                words.Add(word);
                single.Add(false);
            }
            return words;
        }

        private static ulong RunHash(List<ulong> words, int start, int size)
        {
            ulong run = Offset;
            for (int i = 0; i < size; i++) run = unchecked((run ^ words[start + i]) * Prime);
            return run;
        }

        // ---- reading a diff ------------------------------------------------------------------------------------------

        /// <summary>
        /// Reads a diff one character at a time and keeps only: the name of the file it is in, how many lines of the change
        /// are still to come, and the last eight words that were added to that file.
        /// </summary>
        private sealed class Scan
        {
            private enum Mode
            {
                /// <summary>The next character is the first of a line.</summary>
                LineStart,
                /// <summary>In the signs at the start of a line of a merge's diff, which has one sign for each older text.</summary>
                Marks,
                /// <summary>In an added line: its words are read.</summary>
                Added,
                /// <summary>In a line that does not count: skipped to its end.</summary>
                Skip,
                /// <summary>In a line outside a change. It is kept, to see at its end whether it names a file or starts a change.</summary>
                Header,
            }

            public readonly List<LeakHit> Hits = new List<LeakHit>();
            public readonly bool HasNotes;

            // What is looked for: for each run length, the notes that hold a run with that number.
            private readonly Dictionary<ulong, List<int>>[] _tables = new Dictionary<ulong, List<int>>[MostUnits + 1];
            private readonly List<string> _ids = new List<string>();
            private readonly int _smallest = MostUnits + 1;
            private readonly int _largest;
            private readonly HashSet<string> _seen = new HashSet<string>(StringComparer.Ordinal);

            /// <summary>
            /// One bit for each of 65536 groups of word numbers, set when a note has a word in that group. Most words of
            /// a project are in no note, and a run with such a word in it cannot be a note's run. That is seen here in
            /// one step, which is what makes a commit of a whole project quick to read.
            /// </summary>
            private readonly ulong[] _noteWords = new ulong[1024];

            // Where the reading is.
            private Mode _mode = Mode.LineStart;
            private readonly StringBuilder _line = new StringBuilder(256);
            private string _file = "";
            private bool _noFile;       // the part is about a deleted file
            private bool _inHunk;       // between an "@@" line and the end of its lines
            private bool _counted;      // the "@@" line said how many lines follow
            private int _oldLeft;
            private int _newLeft;
            private int _marks = 1;     // signs at the start of each line: 1, or more in the diff of a merge
            private int _marksLeft;
            private bool _allPlus;

            // The words added to this file so far.
            private readonly ulong[] _last = new ulong[MostUnits];
            private int _at;
            private int _streak;        // how many of the newest units, without a gap, are units of some note (counted up to MostUnits)
            private ulong _word = Offset;
            private bool _inWord;

            public Scan(IEnumerable<KeyValuePair<string, string>> noteTextById)
            {
                if (noteTextById == null) return;
                foreach (KeyValuePair<string, string> note in noteTextById)
                {
                    List<bool> single;
                    List<ulong> words = WordHashes(note.Value, out single);
                    List<KeyValuePair<int, int>> runs = RunsOf(single);
                    if (runs.Count == 0) continue;

                    int index = _ids.Count;
                    _ids.Add(note.Key ?? "");
                    foreach (ulong word in words)
                    {
                        int group = (int)(word >> 48);
                        _noteWords[group >> 6] |= 1UL << (group & 63);
                    }
                    foreach (KeyValuePair<int, int> part in runs)
                    {
                        int size = part.Value;
                        if (_tables[size] == null) _tables[size] = new Dictionary<ulong, List<int>>();
                        if (size < _smallest) _smallest = size;
                        if (size > _largest) _largest = size;
                        ulong run = RunHash(words, part.Key, size);
                        List<int> notes;
                        if (!_tables[size].TryGetValue(run, out notes)) _tables[size][run] = notes = new List<int>(1);
                        if (notes.Count == 0 || notes[notes.Count - 1] != index) notes.Add(index);
                    }
                }
                HasNotes = _ids.Count > 0;
            }

            public void Feed(char[] text, int from, int count)
            {
                int i = from;
                int end = from + count;
                while (i < end)
                {
                    switch (_mode)
                    {
                        case Mode.Added:
                            i = ReadAdded(text, i, end);
                            break;

                        case Mode.Skip:
                            while (i < end && text[i] != '\n') i++;
                            if (i < end)
                            {
                                i++;
                                _mode = Mode.LineStart;
                            }
                            break;

                        case Mode.Header:
                        {
                            int stop = i;
                            while (stop < end && text[stop] != '\n') stop++;
                            int room = LongestHeader - _line.Length;
                            if (room > 0) _line.Append(text, i, Math.Min(room, stop - i));
                            i = stop;
                            if (i < end)
                            {
                                i++;
                                _mode = Mode.LineStart;
                                HeaderLine();
                            }
                            break;
                        }

                        case Mode.Marks:
                        {
                            char mark = text[i++];
                            if (mark == '\n')
                            {
                                _mode = Mode.LineStart; // the line was shorter than its signs: nothing was added by it
                                break;
                            }
                            if (mark != '+') _allPlus = false;
                            if (--_marksLeft <= 0) _mode = _allPlus && !_noFile ? Mode.Added : Mode.Skip;
                            break;
                        }

                        default:
                            i = LineStart(text, i);
                            break;
                    }
                }
            }

            /// <summary>Reads a whole text that is no diff, as if each of its lines had been added.</summary>
            public void ReadText(char[] text)
            {
                for (int i = 0; i < text.Length;) i = ReadAdded(text, i, text.Length);
                EndWord();
            }

            /// <summary>The diff is over. A last line without a line end still ends its last word.</summary>
            public void Finish()
            {
                if (_mode == Mode.Added) EndWord();
            }

            /// <summary>Looks at the first character of a line and decides what kind of line it is.</summary>
            private int LineStart(char[] text, int i)
            {
                char c = text[i];
                if (_inHunk && _counted && _oldLeft <= 0 && _newLeft <= 0) _inHunk = false; // every line the "@@" line promised was read

                if (_inHunk)
                {
                    switch (c)
                    {
                        case '+':
                            _newLeft--;
                            if (_marks > 1)
                            {
                                _allPlus = true;
                                _marksLeft = _marks - 1;
                                _mode = Mode.Marks;
                            }
                            else _mode = _noFile ? Mode.Skip : Mode.Added;
                            return i + 1;

                        case '-':
                            _oldLeft--;
                            _mode = Mode.Skip;
                            return i + 1;

                        case ' ':
                            _oldLeft--;
                            _newLeft--;
                            _mode = Mode.Skip;
                            return i + 1;

                        case '\\': // "\ No newline at end of file": about the line before it, not a line of the file
                            _mode = Mode.Skip;
                            return i + 1;

                        case '\n':
                        case '\r':
                            // An empty line: an unchanged empty line that lost its one space on the way. When no unchanged
                            // line can come any more it is not counted, so that an added line after it is still read.
                            if (_oldLeft > 0)
                            {
                                _oldLeft--;
                                _newLeft--;
                            }
                            if (c == '\r') _mode = Mode.Skip;
                            return i + 1;
                    }
                    _inHunk = false; // not a line of a change: the change ended before its count said so
                }

                if (c == '\n') return i + 1;
                _line.Length = 0;
                _mode = Mode.Header;
                return i; // the line is read again from its first character, as a whole
            }

            /// <summary>Reads the words of an added line up to its end, or as far as this piece of the diff goes.</summary>
            private int ReadAdded(char[] text, int i, int end)
            {
                ulong word = _word;
                bool inWord = _inWord;
                for (; i < end; i++)
                {
                    char c = text[i];
                    if (c < 128)
                    {
                        byte lower = Ascii[c];
                        if (lower != 0)
                        {
                            word = unchecked((word ^ lower) * Prime);
                            inWord = true;
                            continue;
                        }
                        if (c == '\n')
                        {
                            // The end of a line ends a word like a space does, and the next added line goes on with the
                            // same text.
                            _word = word;
                            _inWord = inWord;
                            EndWord();
                            _mode = Mode.LineStart;
                            return i + 1;
                        }
                    }
                    else if (IsUnspaced(c))
                    {
                        _word = word;
                        _inWord = inWord;
                        EndWord();                              // the word before it, if there is one
                        _word = unchecked((Offset ^ c) * Prime);
                        _inWord = true;
                        EndWord();
                        word = Offset;
                        inWord = false;
                        continue;
                    }
                    else if (char.IsLetterOrDigit(c) || (inWord && IsMark(c)))
                    {
                        word = unchecked((word ^ char.ToLowerInvariant(c)) * Prime);
                        inWord = true;
                        continue;
                    }

                    if (inWord)
                    {
                        _word = word;
                        _inWord = true;
                        EndWord();
                        word = Offset;
                        inWord = false;
                    }
                }
                _word = word;
                _inWord = inWord;
                return i;
            }

            /// <summary>A word of the added text is complete: see whether the words up to it are a run of a note.</summary>
            private void EndWord()
            {
                if (!_inWord) return;
                ulong word = _word;
                _word = Offset;
                _inWord = false;

                int group = (int)(word >> 48);
                if ((_noteWords[group >> 6] & (1UL << (group & 63))) == 0)
                {
                    _streak = 0; // a word of no note: no run with it in it can be a note's run
                    return;
                }
                _last[_at] = word;
                _at = _at + 1 == MostUnits ? 0 : _at + 1;
                if (_streak < MostUnits) _streak++;

                for (int size = _smallest; size <= _largest; size++)
                {
                    Dictionary<ulong, List<int>> table = _tables[size];
                    if (table == null || _streak < size) continue;

                    ulong run = Offset;
                    int at = _at - size;
                    if (at < 0) at += MostUnits;
                    for (int n = 0; n < size; n++)
                    {
                        run = unchecked((run ^ _last[at]) * Prime);
                        at = at + 1 == MostUnits ? 0 : at + 1;
                    }

                    List<int> notes;
                    if (table.TryGetValue(run, out notes)) Found(notes);
                }
            }

            private void Found(List<int> notes)
            {
                for (int i = 0; i < notes.Count; i++)
                {
                    string id = _ids[notes[i]];
                    if (_seen.Add(id + "\n" + _file)) Hits.Add(new LeakHit { NoteId = id, File = _file });
                }
            }

            /// <summary>A new file begins: what was added to the file before it is not part of its text.</summary>
            private void NewFile(string name, bool noFile)
            {
                _file = name;
                _noFile = noFile;
                _at = 0;
                _streak = 0;
                _word = Offset;
                _inWord = false;
            }

            /// <summary>A line outside a change is complete. Three kinds matter; every other line is stepped over.</summary>
            private void HeaderLine()
            {
                int length = _line.Length;
                if (length > 0 && _line[length - 1] == '\r') length--;
                if (length < 2) return;

                if (_line[0] == '@' && _line[1] == '@')
                {
                    Hunk(_line.ToString(0, length));
                }
                else if (length >= 4 && _line[0] == '+' && _line[1] == '+' && _line[2] == '+' && _line[3] == ' ')
                {
                    // "+++ b/Assets/Player.cs": the file the lines after it are added to.
                    string name = ReadName(_line.ToString(4, length - 4));
                    NewFile(name ?? "", name == null);
                }
                else if (length >= 5 && _line[0] == 'd' && _line[1] == 'i' && _line[2] == 'f' && _line[3] == 'f' && _line[4] == ' ')
                {
                    // "diff --git a/x b/x": the part about the next file begins. Its name follows in a "+++" line; a file
                    // that only moved, an empty one and a binary one have no such line and no added lines either.
                    NewFile("", false);
                }
            }

            /// <summary>
            /// "@@ -12,3 +14,2 @@ void Update()": a change begins, of 3 old lines and 2 new ones. The counts say where the
            /// change ends, which is what tells an added line "++ x" (written "+++ x") from the line that names a file.
            /// The words behind the second "@@" repeat an unchanged line and are not added text.
            /// </summary>
            private void Hunk(string line)
            {
                int signs = 0;
                while (signs < line.Length && line[signs] == '@') signs++;

                _inHunk = true;
                _counted = false;
                _marks = Math.Max(1, signs - 1); // "@@@" is the diff of a merge: two signs at the start of each line
                if (signs != 2) return;

                int at = 2;
                int oldCount;
                int newCount;
                if (!Range(line, ref at, '-', out oldCount) || !Range(line, ref at, '+', out newCount)) return;
                _counted = true;
                _oldLeft = oldCount;
                _newLeft = newCount;
            }

            /// <summary>Reads " -12,3" or " +7" and gives the count, which is 1 when it is left out.</summary>
            private static bool Range(string line, ref int at, char sign, out int count)
            {
                count = 1;
                if (at + 1 >= line.Length || line[at] != ' ' || line[at + 1] != sign) return false;
                at += 2;

                int digits = 0;
                for (; at < line.Length && line[at] >= '0' && line[at] <= '9'; at++) digits++;
                if (digits == 0) return false;
                if (at >= line.Length || line[at] != ',') return true;

                at++;
                int value = 0;
                digits = 0;
                for (; at < line.Length && line[at] >= '0' && line[at] <= '9'; at++)
                {
                    if (++digits > 9) return false;
                    value = value * 10 + (line[at] - '0');
                }
                if (digits == 0) return false;
                count = value;
                return true;
            }

            /// <summary>
            /// The name in a "+++" line, or null for "/dev/null" (the file is deleted). git puts "b/" in front, a TAB
            /// behind a name with a space in it, and writes a name with unusual characters in quotes.
            /// </summary>
            private static string ReadName(string rest)
            {
                string name;
                if (rest.Length > 0 && rest[0] == '"') name = Unquote(rest);
                else
                {
                    int tab = rest.IndexOf('\t');
                    name = tab < 0 ? rest : rest.Substring(0, tab);
                }
                if (name == "/dev/null") return null;
                if (name.StartsWith("b/", StringComparison.Ordinal)) name = name.Substring(2);
                return Clean(name);
            }

            /// <summary>Reads a name in quotes, where "\303\251" stands for two bytes of one letter and "\"" for a quote.</summary>
            private static string Unquote(string text)
            {
                var bytes = new List<byte>(text.Length);
                int i = 1;
                int plain = 1; // where the characters that stand for themselves began
                while (i < text.Length && text[i] != '"')
                {
                    if (text[i] != '\\' || i + 1 >= text.Length)
                    {
                        i++;
                        continue;
                    }

                    AddPlain(bytes, text, plain, i);
                    char c = text[i + 1];
                    i += 2;
                    if (c >= '0' && c <= '7')
                    {
                        int value = c - '0';
                        for (int digits = 1; digits < 3 && i < text.Length && text[i] >= '0' && text[i] <= '7'; digits++, i++)
                            value = value * 8 + (text[i] - '0');
                        bytes.Add((byte)(value & 0xFF));
                        plain = i;
                    }
                    else
                    {
                        switch (c)
                        {
                            case 'a': bytes.Add(7); plain = i; break;
                            case 'b': bytes.Add(8); plain = i; break;
                            case 't': bytes.Add(9); plain = i; break;
                            case 'n': bytes.Add(10); plain = i; break;
                            case 'v': bytes.Add(11); plain = i; break;
                            case 'f': bytes.Add(12); plain = i; break;
                            case 'r': bytes.Add(13); plain = i; break;
                            default: plain = i - 1; break; // a backslash or a quote, written with a backslash before it
                        }
                    }
                }
                AddPlain(bytes, text, plain, i);
                return Encoding.UTF8.GetString(bytes.ToArray());
            }

            private static void AddPlain(List<byte> to, string text, int from, int end)
            {
                if (end > from) to.AddRange(Encoding.UTF8.GetBytes(text.Substring(from, end - from)));
            }
        }
    }
}
