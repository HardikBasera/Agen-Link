using System;
using System.Collections.Generic;

namespace AgenLink.UserMemory
{
    /// <summary>
    /// Cuts text into search words, the same way for a note and for a question, so the two can meet.
    ///
    /// Prose and code are mixed in these notes, so the rules are:
    ///   - lower case; anything that is not a letter or a digit ends a word;
    ///   - an identifier gives its whole name and also its parts: FindObjectOfType gives findobjectoftype, find, object,
    ///     type; player_controller gives playercontroller, player, controller;
    ///   - error codes and versions stay whole: CS0104 gives cs0104; 2022.3.16f1 gives 2022.3.16f1 and 2022;
    ///   - C# gives csharp, .NET gives dotnet, 2D and 3D stay; "Unity 6" and "Unity 2022.3" also give unity6 and
    ///     unity2022, the words a note uses to say where it applies;
    ///   - from a file path only the file's name is kept, and the (line,column) after it is dropped;
    ///   - small words (the, of, is ...) are dropped;
    ///   - the forms of a plain word are folded into one: shaders gives shader, bodies gives body, spawned and spawning
    ///     give spawn, chasing gives chase. See <see cref="Fold"/>. A code and a word under four letters are never
    ///     folded, except a listed short name, which gives its long word: rb gives rigidbody, pos gives position;
    ///   - a name that is written in a special way (an identifier with parts, a word in capitals) is kept as it is
    ///     written. Its parts are folded, so that GetComponents and GetComponent meet through "component". When folding
    ///     would change the whole name, the folded form is added, so that the same name typed in small letters still
    ///     meets it: timeScale gives timescale and timescal, DOTS gives dots and dot.
    /// Pure .NET: no Unity API, no state, safe on any thread.
    /// </summary>
    internal static class Tokenizer
    {
        /// <summary>Words that say nothing about a subject. Kept out: not, no, never, without (they change a rule's meaning).</summary>
        private static readonly HashSet<string> Stop = new HashSet<string>(StringComparer.Ordinal)
        {
            "the", "a", "an", "is", "are", "was", "were", "be", "been", "being", "to", "of", "in", "on", "for", "and", "or", "it", "its",
            "this", "that", "these", "those", "with", "as", "by", "at", "from", "into", "than", "then", "so", "but", "if",
            "i", "me", "my", "we", "our", "you", "your", "he", "she", "they", "them", "their",
            "do", "does", "did", "done", "can", "could", "should", "would", "will", "shall", "may", "might", "must", "have", "has", "had",
            "how", "what", "why", "when", "where", "which", "who", "there", "here", "am", "about", "also", "just", "very", "too", "quite",
            "some", "any", "all", "each", "every", "always", "please", "after", "before", "during", "while", "through", "between",
            "up", "down", "out", "off", "again", "both", "such", "only", "own", "same", "etc", "via", "per", "vs",
            "dont", "doesnt", "isnt", "didnt", "cant", "wont", "arent", "wasnt", "im", "ive", "thats", "whats", "lets",
        };

        /// <summary>Endings that mark a bare name as a file ("Player.cs"). Words that are also members (shader, asset) are not here.</summary>
        private static readonly HashSet<string> FileEndings = new HashSet<string>(StringComparer.Ordinal)
        {
            "cs", "json", "asmdef", "asmref", "png", "jpg", "jpeg", "txt", "md", "xml", "yaml", "yml", "dll", "exe", "fbx", "uss", "uxml",
            "hlsl", "cginc", "html", "js", "ts", "csproj", "sln", "apk", "aab", "ipa", "wav", "mp3", "ogg", "tga", "psd", "meta",
        };

        /// <summary>Words that are left as they are, because the rules of <see cref="Fold"/> would cut them wrongly.</summary>
        private static readonly string[] Kept =
        {
            "series", "species", "lens", "canvas", "atlas", "alias", "bias", "chaos", "whereas", "paste",
            "setting", "scripting", "naming", "timing", "typing", "coding", "warning", "evening", "hundred", "embed",
        };

        /// <summary>
        /// Forms the rules get wrong, and words of one family. The first word of a row is the one the others stand for.
        /// A family is listed only when a note and a question really use both words for one thing ("an enemy spawner",
        /// "spawn enemies"). There is no general rule for -er and -ion on purpose: player is not play, timer is not time,
        /// shader is not shade and a version is no verse.
        /// </summary>
        private static readonly string[] Families =
        {
            "index indices", "vertex vertices", "matrix matrices", "axis axes", "child children", "cache caches", "canvas canvases",
            "atlas atlases", "alias aliases", "bias biases", "lens lenses", "status statuses", "bus buses", "bonus bonuses",
            "focus focuses", "radius radiuses radii", "menu menus", "mouse mice", "life lives", "queue queued queuing queueing", "die dying",
            "agree agreed", "free freed", "guarantee guaranteed",
            "mechanic mechanics", "metric metrics", "topic topics", "generic generics", "statistic statistics", "diagnostic diagnostics",
            "behaviour behavior", "monobehaviour monobehavior", "color colour", "center centre", "gray grey",
            "spawn spawner", "collide collider collision", "convert converter conversion", "import importer", "export exporter",
            "load loader", "emit emitter", "listen listener", "handle handler", "profile profiler", "schedule scheduler",
            "compile compiler compilation", "generate generator generation", "serialize serializer serialization serialise serialisation",
            "allocate allocation alloc", "instantiate instantiation", "initialize initialization initialise initialisation init",
            "optimize optimization optimise optimisation", "animate animation anim", "rotate rotation rot", "translate translation",
            "interpolate interpolation", "configure configuration config", "install installation", "detect detection",
            "compress compression", "localize localization localise localisation",
            "synchronize synchronization synchronise synchronisation sync", "move movement", "navigate navigation nav",
            // The short names that code and people use for a long word. Only where the short name means nothing else
            // in a Unity project: "dir" (direction, directory), "col" and "mat" are left out for that reason.
            "parameter param", "argument arg", "repository repo", "rigidbody rb", "position pos", "velocity vel", "camera cam",
            "texture tex", "button btn", "message msg", "application app", "library lib", "environment env", "development dev",
            "information info", "temporary temp", "performance perf", "utility util",
        };

        /// <summary>Every word of <see cref="Kept"/> and <see cref="Families"/>, with the search word it gives.</summary>
        private static readonly Dictionary<string, string> Known = BuildKnown();

        /// <summary>
        /// The base class of nearly every script. Its parts would meet the Mono runtime and the plain word "behaviour",
        /// so it gives one word and no parts.
        /// </summary>
        private const string ScriptBase = "monobehaviour";

        /// <summary>A longer run of letters is no word of any language: it is never folded, so the work for one word has a limit.</summary>
        private const int MaxFoldedLength = 64;

        private static readonly char[] Dot = { '.' };
        private static readonly char[] Underscore = { '_' };
        private static readonly char[] Space = { ' ' };

        /// <summary>The search words of a text, in order, repeats included.</summary>
        public static List<string> Tokens(string text)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(text)) return result;

            var segments = new List<string>(4);
            int n = text.Length;
            int i = 0;
            while (i < n)
            {
                char c = text[i];
                if (c == '(')
                {
                    i += Math.Max(1, LineAndColumnLength(text, i));
                    continue;
                }
                if (c == '.' && IsDotNet(text, i))
                {
                    result.Add("dotnet");
                    i += 4;
                    continue;
                }
                if (!IsWordChar(c))
                {
                    i++;
                    continue;
                }

                // One name, or several joined by slashes (a path, or just "URP/HDRP").
                segments.Clear();
                while (true)
                {
                    int start = i;
                    i = EndOfChunk(text, i);
                    segments.Add(text.Substring(start, i - start));
                    if (i + 1 < n && (text[i] == '/' || text[i] == '\\') && IsWordChar(text[i + 1])) i++;
                    else break;
                }

                if (segments.Count == 1 && i < n && text[i] == '#' && (segments[0] == "C" || segments[0] == "c"))
                {
                    result.Add("csharp");
                    i++;
                    continue;
                }

                string last = segments[segments.Count - 1];
                int ending = segments.Count > 1 ? FileEndingStart(last) : -1;
                if (ending > 0) AddChunk(last.Substring(0, ending), result); // a file path: the folders and the ending say nothing
                else
                    for (int s = 0; s < segments.Count; s++) AddChunk(segments[s], result);

                if (string.Equals(last, "unity", StringComparison.OrdinalIgnoreCase))
                {
                    string version = UnityVersionAfter(text, i);
                    if (version != null) result.Add(version);
                }
            }
            return result;
        }

        /// <summary>
        /// How often each search word occurs. Over the limit the most used words are kept; words with the same count go by
        /// alphabet, so the result never depends on chance.
        /// </summary>
        public static Dictionary<string, int> TermCounts(string text, int maxTerms = 200)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            if (maxTerms <= 0) return counts;
            foreach (string token in Tokens(text))
            {
                int seen;
                counts.TryGetValue(token, out seen);
                counts[token] = seen + 1;
            }
            if (counts.Count <= maxTerms) return counts;

            var all = new List<KeyValuePair<string, int>>(counts);
            all.Sort((a, b) => a.Value != b.Value ? b.Value.CompareTo(a.Value) : string.CompareOrdinal(a.Key, b.Key));
            var kept = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int k = 0; k < maxTerms; k++) kept[all[k].Key] = all[k].Value;
            return kept;
        }

        /// <summary>
        /// The plain runs of letters and digits, lower case, in order: nothing dropped, nothing folded, nothing split.
        /// Used where the order matters: a trigger must appear in an error text as a run of whole words.
        /// The two names that are not plain runs are written as the search words write them: C# is csharp and .NET is
        /// dotnet. As "c" and "net" they would stand in every Windows path and in System.Net.
        /// </summary>
        internal static string[] Words(string text)
        {
            if (string.IsNullOrEmpty(text)) return new string[0];
            var words = new List<string>();
            int n = text.Length;
            int i = 0;
            while (i < n)
            {
                char c = text[i];
                if (c == '.' && IsDotNet(text, i))
                {
                    words.Add("dotnet");
                    i += 4;
                    continue;
                }
                if (!char.IsLetterOrDigit(c))
                {
                    i++;
                    continue;
                }
                int start = i;
                while (i < n && char.IsLetterOrDigit(text[i])) i++;
                if (i - start == 1 && (c == 'C' || c == 'c') && i < n && text[i] == '#')
                {
                    words.Add("csharp");
                    i++;
                    continue;
                }
                words.Add(text.Substring(start, i - start).ToLowerInvariant());
            }
            return words.ToArray();
        }

        private static bool IsWordChar(char c)
        {
            return char.IsLetterOrDigit(c) || c == '_';
        }

        /// <summary>A chunk is a run of letters, digits and underscores. A dot or an apostrophe stays inside when it stands between two of them.</summary>
        private static int EndOfChunk(string text, int i)
        {
            int n = text.Length;
            while (i < n)
            {
                char c = text[i];
                if (IsWordChar(c))
                {
                    i++;
                    continue;
                }
                bool between = i > 0 && i + 1 < n && char.IsLetterOrDigit(text[i - 1]) && char.IsLetterOrDigit(text[i + 1]);
                if (between && (c == '.' || ((c == '\'' || c == '\u2019') && char.IsLetter(text[i - 1]) && char.IsLetter(text[i + 1]))))
                {
                    i++;
                    continue;
                }
                break;
            }
            return i;
        }

        /// <summary>The length of "(12,34)" at this place, or 0. That is the line and column in a compiler message.</summary>
        private static int LineAndColumnLength(string text, int open)
        {
            int n = text.Length;
            int i = open + 1;
            int digits = 0;
            while (i < n && char.IsDigit(text[i])) { i++; digits++; }
            if (digits == 0 || i >= n || text[i] != ',') return 0;
            i++;
            digits = 0;
            while (i < n && char.IsDigit(text[i])) { i++; digits++; }
            if (digits == 0 || i >= n || text[i] != ')') return 0;
            return i + 1 - open;
        }

        private static bool IsDotNet(string text, int dot)
        {
            if (dot > 0 && char.IsLetterOrDigit(text[dot - 1])) return false;
            if (dot + 3 >= text.Length) return false;
            if (string.Compare(text, dot + 1, "NET", 0, 3, StringComparison.OrdinalIgnoreCase) != 0) return false;
            return dot + 4 >= text.Length || !IsWordChar(text[dot + 4]);
        }

        /// <summary>
        /// The word for the Unity version that is written after "Unity" at this place, or null: unity6 for " 6", " 6.1" and
        /// " 6000.3", unity2022 for " 2022.3.16f1". Not for "Unity 3D", and not for a count such as "Unity 60 times".
        /// </summary>
        private static string UnityVersionAfter(string text, int space)
        {
            int n = text.Length;
            if (space >= n || text[space] != ' ') return null;
            int start = space + 1;
            int end = start;
            while (end < n && text[end] >= '0' && text[end] <= '9') end++;
            if (end < n && (char.IsLetter(text[end]) || text[end] == '_')) return null;
            int digits = end - start;
            if (digits == 1) return text[start] >= '4' ? "unity" + text[start] : null;
            if (digits != 4) return null;
            if (text[start] == '2' && text[start + 1] == '0') return "unity" + text.Substring(start, 4);
            // 6000 is Unity 6.
            if (text[start] >= '6' && text[start + 1] == '0' && text[start + 2] == '0' && text[start + 3] == '0') return "unity" + text[start];
            return null;
        }

        /// <summary>Where the ending of a file name starts (the place of its last dot), or -1 when this is no file name.</summary>
        private static int FileEndingStart(string name)
        {
            int dot = name.LastIndexOf('.');
            int length = name.Length - dot - 1;
            if (dot <= 0 || length < 1 || length > 12 || char.IsDigit(name[0])) return -1;
            if (!char.IsLetter(name[dot + 1])) return -1;
            for (int i = dot + 1; i < name.Length; i++)
                if (!(char.IsLower(name[i]) || char.IsDigit(name[i]))) return -1;
            return dot;
        }

        private static void AddChunk(string chunk, List<string> result)
        {
            if (chunk.IndexOf('\'') >= 0 || chunk.IndexOf('\u2019') >= 0) chunk = chunk.Replace("'", "").Replace("\u2019", "");
            chunk = chunk.Trim('_', '.');
            if (chunk.Length == 0) return;
            if (char.IsDigit(chunk[0]))
            {
                AddNumber(chunk, result);
                return;
            }
            if (chunk.IndexOf('.') < 0)
            {
                AddName(chunk, result);
                return;
            }
            string[] parts = chunk.Split(Dot);
            int count = parts.Length;
            while (count > 1 && FileEndings.Contains(parts[count - 1])) count--; // "Player.cs" and "Player.cs.meta" are about Player
            for (int i = 0; i < count; i++) AddName(parts[i], result);
        }

        /// <summary>Something that starts with a digit: a version (kept whole, plus a four-digit start), 2D, 3D, or a plain number.</summary>
        private static void AddNumber(string chunk, List<string> result)
        {
            if (chunk.IndexOf('_') >= 0)
            {
                foreach (string piece in chunk.Split(Underscore)) AddChunk(piece, result);
                return;
            }
            string lower = chunk.ToLowerInvariant();
            int dot = lower.IndexOf('.');
            if (dot >= 0)
            {
                result.Add(lower);
                if (dot >= 4 && AllDigits(lower, 0, dot)) result.Add(lower.Substring(0, dot));
                return;
            }
            if (AllDigits(lower, 0, lower.Length))
            {
                if (lower.Length >= 4) result.Add(lower); // a year or a major version; line numbers and counts say nothing
                return;
            }
            if (lower.Length >= 2) result.Add(lower);
        }

        /// <summary>One name without dots: a code, an identifier with parts, a word in capitals, or a plain word.</summary>
        private static void AddName(string name, List<string> result)
        {
            name = name.Trim('_');
            if (name.Length == 0) return;
            if (char.IsDigit(name[0]))
            {
                AddNumber(name, result);
                return;
            }
            if (IsCode(name))
            {
                result.Add(name.ToLowerInvariant());
                return;
            }
            // "APIs", "GUIDs": capitals with a small s are the plural of a short form.
            if (name.Length >= 3 && name[name.Length - 1] == 's' && AllUpperLetters(name, name.Length - 1)) name = name.Substring(0, name.Length - 1);

            List<string> parts = Parts(name);
            if (parts.Count <= 1)
            {
                string lower = name.ToLowerInvariant();
                // DOTS and GLES are short forms and no plurals, so a word in capitals is kept as it is written.
                if (AllUpperLetters(name, name.Length)) AddAsWritten(lower, result);
                else AddWord(lower, result);
                return;
            }

            string whole = string.Concat(parts.ToArray());
            if (Fold(whole) == ScriptBase)
            {
                result.Add(ScriptBase);
                return;
            }
            AddAsWritten(whole, result);
            foreach (string part in parts)
                if (part.Length >= 2 && !AllDigits(part, 0, part.Length)) AddWord(part, result);
        }

        private static void AddWord(string word, List<string> result)
        {
            if (word.Length < 2 || Stop.Contains(word)) return;
            result.Add(Fold(word));
        }

        /// <summary>A name as it is written, and its folded form too when that is another word.</summary>
        private static void AddAsWritten(string name, List<string> result)
        {
            if (name.Length < 2 || Stop.Contains(name)) return;
            result.Add(name);
            string folded = Fold(name);
            if (!string.Equals(folded, name, StringComparison.Ordinal)) result.Add(folded);
        }

        /// <summary>Two to six letters followed by three or more digits: CS0104, BCE0005, UNT0001.</summary>
        internal static bool IsCode(string name)
        {
            int letters = 0;
            while (letters < name.Length && IsAsciiLetter(name[letters])) letters++;
            if (letters < 2 || letters > 6 || name.Length - letters < 3) return false;
            bool upper = char.IsUpper(name[0]);
            for (int i = 1; i < letters; i++)
                if (char.IsUpper(name[i]) != upper) return false;
            return AllDigits(name, letters, name.Length);
        }

        private static bool IsAsciiLetter(char c)
        {
            return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');
        }

        private static bool AllDigits(string s, int from, int to)
        {
            if (to <= from) return false;
            for (int i = from; i < to; i++)
                if (!char.IsDigit(s[i])) return false;
            return true;
        }

        private static bool AllUpperLetters(string s, int to)
        {
            if (to < 2) return false;
            for (int i = 0; i < to; i++)
                if (!char.IsUpper(s[i])) return false;
            return true;
        }

        /// <summary>
        /// The parts of an identifier, lower case: cut at an underscore, at small-to-capital (getComponent), at the last
        /// capital of a short form (XMLHttp gives XML, Http) and where digits begin (Enter2D gives Enter, 2D).
        /// </summary>
        private static List<string> Parts(string name)
        {
            var parts = new List<string>(4);
            int start = 0;
            for (int k = 0; k < name.Length; k++)
            {
                char c = name[k];
                if (c == '_')
                {
                    if (k > start) parts.Add(name.Substring(start, k - start).ToLowerInvariant());
                    start = k + 1;
                    continue;
                }
                if (k == start) continue;
                char before = name[k - 1];
                bool cut = false;
                if (char.IsDigit(c)) cut = char.IsLetter(before);
                else if (char.IsUpper(c))
                {
                    bool smallNext = k + 1 < name.Length && char.IsLower(name[k + 1]);
                    cut = char.IsLower(before) || ((char.IsUpper(before) || char.IsDigit(before)) && smallNext);
                }
                if (!cut) continue;
                parts.Add(name.Substring(start, k - start).ToLowerInvariant());
                start = k;
            }
            if (name.Length > start) parts.Add(name.Substring(start).ToLowerInvariant());
            return parts;
        }

        // ---- the forms of one word ----------------------------------------------------------------------------------

        /// <summary>
        /// One search word for the forms of a plain word, so that "patrolling" in a note meets "patrol" in a question.
        /// Only a word of 4 to 64 of the letters a to z is folded, and a listed short name (rb for rigidbody);
        /// anything else comes back unchanged.
        ///
        /// The steps, in this order: a word from the lists above; plural to singular (shaders, bodies, meshes); -ing and
        /// -ed off (spawning, stopped, chased, applied); then one spelling for the end of the word: a last e goes unless
        /// the word is short (release and releasing both give releas, but game, move and state stay), zombie gives zomby
        /// as zombies does, and patroll gives patrol. The result is a key to search with and need not be a real word.
        /// These are the first and the last steps of Porter's stemmer. The steps between them, which cut -er, -ion,
        /// -ness and the like, are left out: in notes about code they join words that mean different things.
        /// </summary>
        private static string Fold(string word)
        {
            string known;
            if (Known.TryGetValue(word, out known)) return known; // also a listed short name of two or three letters: rb, pos
            int n = word.Length;
            if (n < 4 || n > MaxFoldedLength) return word;
            for (int i = 0; i < n; i++)
                if (word[i] < 'a' || word[i] > 'z') return word;

            string one = Singular(word);
            if (!ReferenceEquals(one, word) && Known.TryGetValue(one, out known)) return known;
            string stem = Base(one);
            // "coloured" gives colour, "initialised" gives initialis: look for the word itself and for the word with its e.
            if (!ReferenceEquals(stem, one) && (Known.TryGetValue(stem, out known) || Known.TryGetValue(stem + "e", out known))) return known;
            return Ending(stem);
        }

        /// <summary>The same as <see cref="Fold"/> but by the rules alone. Used to work out what a listed word stands for.</summary>
        private static string Regular(string word)
        {
            return word.Length < 4 ? word : Ending(Base(Singular(word)));
        }

        private static Dictionary<string, string> BuildKnown()
        {
            var known = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string word in Kept) known[word] = word;
            foreach (string family in Families)
            {
                string[] words = family.Split(Space);
                string stands;
                if (!known.TryGetValue(words[0], out stands)) stands = Regular(words[0]);
                foreach (string word in words) known[word] = stands;
            }
            return known;
        }

        /// <summary>Plural to singular. An s that is no plural stays: class, status, axis, physics.</summary>
        private static string Singular(string word)
        {
            int n = word.Length;
            if (word[n - 1] != 's') return word;
            if (Ends(word, "ss") || Ends(word, "us") || Ends(word, "is") || Ends(word, "ics")) return word;
            if (Ends(word, "ies")) return n > 4 ? word.Substring(0, n - 3) + "y" : word.Substring(0, n - 1); // bodies; but ties gives tie
            if (Ends(word, "sses") || Ends(word, "shes") || Ends(word, "ches") || Ends(word, "xes")) return word.Substring(0, n - 2);
            if (n >= 6 && Ends(word, "oes")) return word.Substring(0, n - 2); // heroes, echoes; but shoes gives shoe
            return word.Substring(0, n - 1);
        }

        /// <summary>Takes -ing and -ed off a word that is long enough to be a form of a shorter one.</summary>
        private static string Base(string word)
        {
            int n = word.Length;
            if (n == 4 && Ends(word, "ied")) return word.Substring(0, 3); // tied, died
            if (n < 5) return word;
            if (Ends(word, "ing"))
            {
                if (Ends(word, "thing")) return word; // something, nothing, anything
                return IsStem(word, n - 3) ? Mend(word.Substring(0, n - 3)) : word;
            }
            if (Ends(word, "ied")) return word.Substring(0, n - 3) + "y"; // applied, copied, modified
            if (Ends(word, "eed")) return word; // speed, need, exceed
            if (Ends(word, "ed")) return IsStem(word, n - 2) ? Mend(word.Substring(0, n - 2)) : word;
            return word;
        }

        /// <summary>What is left of a word without its ending is a word itself only with three letters and a vowel: not str(ing), not br(ing).</summary>
        private static bool IsStem(string word, int length)
        {
            if (length < 3) return false;
            for (int i = 0; i < length; i++)
                if (IsVowel(word, i)) return true;
            return false;
        }

        /// <summary>Repairs what taking -ing or -ed off has left: creat gives create, stopp gives stop, chas gives chase.</summary>
        private static string Mend(string stem)
        {
            int n = stem.Length;
            if (Ends(stem, "at") || Ends(stem, "bl") || Ends(stem, "iz")) return stem + "e";
            char last = stem[n - 1];
            // A doubled letter goes (running, stripped), but not from a word that is written with one: add, call, pass, buzz, stuff.
            if (n > 3 && last == stem[n - 2] && !IsVowel(stem, n - 1) && last != 'l' && last != 's' && last != 'z' && last != 'f')
                return stem.Substring(0, n - 1);
            if (Measure(stem, n) == 1 && EndsShort(stem, n)) return stem + "e";
            return stem;
        }

        /// <summary>One spelling for the end of a word, whether or not an ending was taken off before.</summary>
        private static string Ending(string word)
        {
            int n = word.Length;
            if (n < 4) return word;
            if (n >= 5 && Ends(word, "ie")) return word.Substring(0, n - 2) + "y"; // zombie, movie: as zombies and movies give
            if (word[n - 1] == 'e')
            {
                int measure = Measure(word, n - 1);
                if (measure > 1 || (measure == 1 && !EndsShort(word, n - 1)))
                {
                    word = word.Substring(0, n - 1);
                    n--;
                }
            }
            if (word[n - 1] == 'l' && word[n - 2] == 'l' && Measure(word, n) > 1) word = word.Substring(0, n - 1); // patroll, controll
            return word;
        }

        /// <summary>A vowel is a, e, i, o, u, and a y that follows a consonant (as in "copy").</summary>
        private static bool IsVowel(string word, int i)
        {
            // In a row of y every second one is a vowel, counted from the letter before the row. A loop and no recursion:
            // the length of a word is up to whoever wrote the text.
            int first = i;
            while (first > 0 && word[first] == 'y') first--;
            char c = word[first];
            bool vowel = c == 'a' || c == 'e' || c == 'i' || c == 'o' || c == 'u';
            return (i - first) % 2 == 0 ? vowel : !vowel;
        }

        /// <summary>How many times a vowel is followed by a consonant in the first letters of a word: tree 0, move 1, patrol 2.</summary>
        private static int Measure(string word, int length)
        {
            int measure = 0;
            bool afterVowel = false;
            for (int i = 0; i < length; i++)
            {
                bool vowel = IsVowel(word, i);
                if (!vowel && afterVowel) measure++;
                afterVowel = vowel;
            }
            return measure;
        }

        /// <summary>Ends consonant, vowel, consonant, where the last is not w, x or y: the end of hop(e), mov(e), chas(e).</summary>
        private static bool EndsShort(string word, int length)
        {
            if (length < 3) return false;
            char last = word[length - 1];
            if (last == 'w' || last == 'x' || last == 'y') return false;
            return !IsVowel(word, length - 3) && IsVowel(word, length - 2) && !IsVowel(word, length - 1);
        }

        private static bool Ends(string word, string ending)
        {
            // Ordinal on purpose: the culture-aware form is several times slower on Unity's Mono.
            return word.EndsWith(ending, StringComparison.Ordinal);
        }
    }
}
