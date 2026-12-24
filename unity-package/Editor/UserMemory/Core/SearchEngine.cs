using System;
using System.Collections.Generic;

namespace AgenLink.UserMemory
{
    /// <summary>What is known about the open project and the moment of the search. Any field may be empty.</summary>
    internal sealed class SearchContext
    {
        /// <summary>The first number of the Unity version: "6000" is Unity 6, "2022" is 2022.</summary>
        public string UnityMajor;
        /// <summary>urp, hdrp or builtin, or the name Unity gives the pipeline (UniversalRenderPipelineAsset, HDRenderPipelineAsset).</summary>
        public string Pipeline;
        /// <summary>The build target, as Unity names it or as a scope word: Android, iOS, WebGL, StandaloneWindows64, pc ...</summary>
        public string Platform;
        public string ProjectKey;
        /// <summary>The time of the search. The search never reads a clock itself.</summary>
        public DateTime Now;
        /// <summary>How much a note has been used, by id. May return null.</summary>
        public Func<string, NoteUsage> Usage;
    }

    internal sealed class SearchHit
    {
        public IndexEntry Entry;
        public double Score;
    }

    /// <summary>
    /// Finds notes by their words. It works on index entries only and never opens a note file. No model, no network,
    /// no clock and no randomness: the same notes and the same question always give the same answer.
    ///
    /// Scoring is BM25F: a word counts by the field it is in (trigger 4, title 3, tag 2.5, summary 2, scope 1, body 1),
    /// the counts of all fields are added up and flattened once, and a word that few notes hold counts more.
    ///
    /// The relevance floor decides whether a note is an answer at all. A question about something the memory does not
    /// hold must find nothing, because an empty answer is the cheapest one for the user. So a note needs real evidence.
    /// The evidence is counted in telling words: the words of the question that do not fit just any note ("fix",
    /// "error" and "use" do). A telling word weighs between 0 and 1, more when fewer notes hold it. The head of a note
    /// is its title, tags, triggers and summary. A note passes when
    ///   1. one of its triggers stands in the question, or
    ///   2. its head holds at least half of the question's telling weight, or
    ///   3. it holds two or more telling words, at least one of them in its head, and together they are rare enough
    ///      (a long question about a task; a word outside the head counts for about a third), or
    ///   4. it holds three or more telling words anywhere, also only in its body, and they are most of what the
    ///      question says, or
    ///   5. the question has no telling word at all and the title holds every one of its three or more plain words
    ///      ("Start is not called"), or
    ///   6. it is a style or workflow note, and an item of the question (its parts between commas) says nothing but one of
    ///      its tags: "coin pickup, score, C# script" shares only that with a rule for all C# scripts. As a word inside
    ///      a sentence a tag is not enough: it often means something else there ("server side rendering").
    /// One or two words that only a body holds are never enough, and neither is a trigger that fits any text
    /// ("error", "not found").
    ///
    /// After that the score is adjusted by what is known about the note and the open project. An adjustment never brings
    /// back a note that failed the floor.
    ///
    /// Only the start of a long text is read: the first <see cref="MaxTextLength"/> characters of a question or of an
    /// error text, and the first 64 different words of a question. What a text is about stands at its start, and the
    /// time a search takes must not grow with a stack trace someone pasted.
    ///
    /// Each entry is prepared once; the prepared words are kept in <see cref="IndexEntry.SearchCache"/> as one finished
    /// object, so several threads may search the same list.
    /// </summary>
    internal static class SearchEngine
    {
        public const int MaxLimit = 20;
        /// <summary>Two notes with this much word overlap in title and summary are about the same thing.</summary>
        public const double SimilarOverlap = 0.6;
        /// <summary>The word overlap that is enough when two notes of one type also share a trigger.</summary>
        public const double SimilarOverlapWithTrigger = 0.3;
        /// <summary>How much of a question or of an error text is read, in characters. The rest is not looked at.</summary>
        public const int MaxTextLength = 2000;
        /// <summary>How many error texts are searched for triggers: the first ones that are not empty.</summary>
        public const int MaxErrorTexts = 64;

        private const int MaxQueryTerms = 64;
        private const double K1 = 1.2;
        private const float TriggerWeight = 4f, TitleWeight = 3f, TagWeight = 2.5f, SummaryWeight = 2f, ScopeWeight = 1f, BodyWeight = 1f;

        // The floor. Tuned on the two sets of questions in SearchGoldenTests; the numbers belong to the rules above.
        private const double EnoughCoverage = 0.5;                                       // rule 2
        private const double EnoughTellingWeight = 1.2, BodyShare = 0.35;                // rule 3
        private const int EnoughWordsAnywhere = 3;                                       // rule 4
        private const double EnoughWeightAnywhere = 2.0, EnoughCoverageAnywhere = 0.6;
        private const int EnoughPlainWords = 3;                                          // rule 5

        private const double CandidateFactor = 0.8, WrongFactor = 0.6, ScopeConflictFactor = 0.5, ScopeFitFactor = 1.2;
        private const double UseBoost = 0.10, HelpedBoost = 0.05, MaxBoost = 1.15, UseHalfLifeDays = 90.0;

        private static readonly string[] Pipelines = { "urp", "hdrp", "builtin" };
        private static readonly string[] Platforms = { "android", "ios", "mobile", "webgl", "pc", "console", "vr" };
        private static readonly string[] UnityVersions = { "unity6", "unity2023", "unity2022", "unity2021" };

        /// <summary>
        /// Words that fit almost any note about making a game. They help to rank, but they are no evidence. The first
        /// four stand in nearly every script and every stack trace: the namespaces of Unity and the base class of a script.
        /// </summary>
        private static readonly HashSet<string> Ordinary = AsSearchWords(
            "unityengine", "unityeditor", "engine", "monobehaviour",
            "fix", "bug", "error", "warning", "problem", "issue", "help", "work", "working", "code", "script", "game", "unity", "project",
            "make", "making", "use", "using", "used", "add", "adding", "create", "creating", "write", "writing", "change", "new", "get", "set",
            "need", "want", "thing", "something", "way", "good", "best", "better", "like", "try", "trying", "look", "now", "one", "two", "first",
            "time", "file", "line", "name", "type", "not", "no", "never", "without", "found", "see", "know", "think", "show", "give", "take",
            "put", "keep", "let", "run", "running", "start", "call", "called", "happen", "wrong", "right", "sure", "really", "still", "even",
            "back", "well", "other", "many", "much", "more", "most", "few", "lot", "thank", "ok", "okay", "yes", "hello", "hi", "hey");

        /// <summary>
        /// Words of the compiler's own sentences and of nearly every class name it prints. For a trigger that is only a
        /// compiler code they are no evidence: "System" stands in every CS0104 about a class of .NET.
        /// </summary>
        private static readonly HashSet<string> CompilerWords = AsSearchWords(
            "system", "reference", "namespace", "type", "assembly", "directive", "missing", "ambiguous");

        /// <summary>
        /// Words with which a question asks for the user's own ways. They count only as they are written here: a question
        /// with "format" or "name" is about something else.
        /// </summary>
        private static readonly HashSet<string> StyleWords = new HashSet<string>(StringComparer.Ordinal)
        {
            "style", "styles", "convention", "conventions", "preference", "preferences", "naming", "formatting",
        };
        private static readonly HashSet<string> WorkflowWords = new HashSet<string>(StringComparer.Ordinal) { "workflow", "workflows", "habit", "habits" };
        private static readonly string[] HowILike = { "how", "i", "like" };
        private static readonly char[] ItemEnds = { ',', ';', '\n' };

        /// <summary>The words as they are listed and as the tokenizer folds them, so that "called" and "call" are both known.</summary>
        private static HashSet<string> AsSearchWords(params string[] words)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (string word in words)
            {
                set.Add(word);
                foreach (string token in Tokenizer.Tokens(word)) set.Add(token);
            }
            return set;
        }

        // ---- search -------------------------------------------------------------------------------------------------

        /// <summary>
        /// The types of notes a question asks for by the name of their kind: style for "naming" or "how I like it",
        /// workflow for "habits". Such a note answers the question although it seldom shares another word with it.
        /// </summary>
        public static List<string> WaysAskedFor(string query)
        {
            var types = new List<string>();
            if (string.IsNullOrEmpty(query)) return types;
            string[] words = Tokenizer.Words(StartOf(query));
            var places = new WordPlaces();
            places.Add(words);
            if (places.Holds(HowILike) || Array.Exists(words, word => StyleWords.Contains(word))) types.Add(NoteTypes.Style);
            if (Array.Exists(words, word => WorkflowWords.Contains(word))) types.Add(NoteTypes.Workflow);
            return types;
        }

        /// <summary>
        /// The notes that answer the question, best first; notes with the same score go by id. Archived notes are never
        /// returned. <paramref name="type"/> may be null or blank for every type, and its case does not matter;
        /// <paramref name="limit"/> is kept between 1 and 20; <paramref name="context"/> may be null. Of a very long
        /// question only the start is read, see <see cref="MaxTextLength"/>.
        /// </summary>
        public static List<SearchHit> Search(IReadOnlyList<IndexEntry> entries, string query, string type, int limit, SearchContext context)
        {
            return Run(entries, query, type, limit, context, null);
        }

        /// <summary>
        /// Why the floor let a note through or kept it out, for tests and for tuning: one line for every note that holds
        /// a word of the question, with the rule that passed it (0 for none) and the numbers the rules look at. A line
        /// holds the id of a note and numbers, never a word of a note or of the question.
        /// </summary>
        internal static List<string> Explain(IReadOnlyList<IndexEntry> entries, string query)
        {
            var lines = new List<string>();
            Run(entries, query, null, MaxLimit, null, lines);
            return lines;
        }

        private static List<SearchHit> Run(IReadOnlyList<IndexEntry> entries, string query, string type, int limit, SearchContext context, List<string> explain)
        {
            var hits = new List<SearchHit>();
            if (entries == null || string.IsNullOrEmpty(query)) return hits;
            limit = Math.Max(1, Math.Min(MaxLimit, limit));
            query = StartOf(query);
            string wanted = type == null ? "" : type.Trim();

            var terms = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string token in Tokenizer.Tokens(query))
            {
                if (!seen.Add(token)) continue;
                terms.Add(token);
                if (terms.Count == MaxQueryTerms) break;
            }
            int count = terms.Count;
            if (count == 0) return hits;

            // First pass: which notes hold which words of the question, and in how many notes each word occurs.
            // Every note that is not archived counts here, also one of another type: how rare a word is does not
            // depend on the filter.
            var holders = new int[count];
            int notes = 0;
            var candidates = new List<Candidate>();
            for (int e = 0; e < entries.Count; e++)
            {
                IndexEntry entry = entries[e];
                if (entry == null || entry.Status == NoteStatus.Archived) continue;
                notes++;
                Prepared prepared = Prepare(entry);
                Tf[] found = null;
                for (int j = 0; j < count; j++)
                {
                    Tf tf;
                    if (!prepared.Terms.TryGetValue(terms[j], out tf)) continue;
                    if (found == null) found = new Tf[count];
                    found[j] = tf;
                    holders[j]++;
                }
                if (found != null && (wanted.Length == 0 || string.Equals(entry.Type, wanted, StringComparison.OrdinalIgnoreCase)))
                    candidates.Add(new Candidate { Entry = entry, Prepared = prepared, Found = found });
            }
            if (candidates.Count == 0) return hits;

            // How much each word of the question counts. "Telling" is the same on a scale of 0 to 1, where 1 is a word
            // that a single note holds; an ordinary word tells nothing.
            var rarity = new double[count];
            var telling = new double[count];
            double rarest = Rarity(1, notes);
            double allTelling = 0;
            for (int j = 0; j < count; j++)
            {
                rarity[j] = Rarity(holders[j], notes);
                if (Ordinary.Contains(terms[j])) continue;
                telling[j] = Math.Min(1.0, rarity[j] / rarest);
                allTelling += telling[j];
            }

            // Second pass: score, floor, adjustment.
            WordPlaces places = null;
            HashSet<string> items = null;
            foreach (Candidate candidate in candidates)
            {
                double text = 0, head = 0, body = 0;
                int headWords = 0, bodyWords = 0;
                for (int j = 0; j < count; j++)
                {
                    Tf tf = candidate.Found[j];
                    double weight = tf.Strong + tf.Weak;
                    if (weight <= 0) continue;
                    text += rarity[j] * weight / (K1 + weight);
                    if (telling[j] <= 0) continue;
                    if (tf.Strong > 0)
                    {
                        head += telling[j];
                        headWords++;
                    }
                    else
                    {
                        body += telling[j];
                        bodyWords++;
                    }
                }

                int rule = 0;
                if (allTelling > 0 && head >= EnoughCoverage * allTelling) rule = 2;
                else if (headWords >= 1 && headWords + bodyWords >= 2 && head + BodyShare * body >= EnoughTellingWeight) rule = 3;
                else if (headWords + bodyWords >= EnoughWordsAnywhere && head + body >= EnoughWeightAnywhere
                         && head + body >= EnoughCoverageAnywhere * allTelling) rule = 4;
                else if (allTelling <= 0 && count >= EnoughPlainWords && HoldsAll(candidate.Prepared.Title, terms)) rule = 5;
                else if (candidate.Prepared.TriggerWords.Length > 0)
                {
                    if (places == null)
                    {
                        places = new WordPlaces();
                        places.Add(Tokenizer.Words(query));
                    }
                    if (HoldsATriggerOf(candidate.Prepared, places)) rule = 1;
                }
                if (rule == 0 && candidate.Prepared.Subjects.Length > 0 && (candidate.Entry.Type == NoteTypes.Style || candidate.Entry.Type == NoteTypes.Workflow))
                {
                    if (items == null) items = ItemsOf(query);
                    if (Array.Exists(candidate.Prepared.Subjects, items.Contains)) rule = 6;
                }
                if (explain != null)
                    explain.Add(candidate.Entry.Id + ": rule " + rule + ", head " + Number(head) + " in " + headWords + ", body " + Number(body) + " in " + bodyWords
                                + ", question " + Number(allTelling) + ", score " + Number(text));
                if (rule == 0) continue;
                hits.Add(new SearchHit { Entry = candidate.Entry, Score = text * Adjustment(candidate.Entry, candidate.Prepared, context) });
            }

            hits.Sort((a, b) =>
            {
                int byScore = b.Score.CompareTo(a.Score);
                return byScore != 0 ? byScore : string.CompareOrdinal(a.Entry.Id, b.Entry.Id);
            });
            if (hits.Count > limit) hits.RemoveRange(limit, hits.Count - limit);
            return hits;
        }

        /// <summary>The part of a text that is read: all of it, or its first <see cref="MaxTextLength"/> characters without a cut-off last word.</summary>
        private static string StartOf(string text)
        {
            if (text.Length <= MaxTextLength) return text;
            int end = MaxTextLength;
            // Not in the middle of a word, if a gap is near: half a word is another word.
            for (int back = 0; back < 64 && char.IsLetterOrDigit(text[end - 1]) && char.IsLetterOrDigit(text[end]); back++) end--;
            if (char.IsLetterOrDigit(text[end - 1]) && char.IsLetterOrDigit(text[end])) end = MaxTextLength;
            return text.Substring(0, end);
        }

        /// <summary>How much a word counts by how few notes hold it. Always above zero, also for a word every note holds.</summary>
        private static double Rarity(int holders, int notes)
        {
            return Math.Log(1.0 + (notes - holders + 0.5) / (holders + 0.5));
        }

        private static string Number(double value)
        {
            return value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        }

        private static bool HoldsAll(HashSet<string> words, List<string> terms)
        {
            for (int j = 0; j < terms.Count; j++)
                if (!words.Contains(terms[j])) return false;
            return true;
        }

        private static double Adjustment(IndexEntry entry, Prepared prepared, SearchContext context)
        {
            double factor = 1.0;
            if (entry.Status == NoteStatus.Candidate) factor *= CandidateFactor;
            if (entry.Wrong > entry.Helped) factor *= WrongFactor;
            factor *= ScopeFactor(prepared.Scope, context);

            double recent = 0;
            if (context != null && context.Usage != null && context.Now > DateTime.MinValue)
            {
                NoteUsage usage = context.Usage(entry.Id);
                if (usage != null && usage.LastUsed > DateTime.MinValue)
                    recent = Math.Pow(0.5, Math.Max(0.0, (context.Now - usage.LastUsed).TotalDays) / UseHalfLifeDays);
            }
            double helped = entry.Helped > 0 ? Math.Min(1.0, Math.Log(1 + entry.Helped) / Math.Log(11)) : 0;
            return factor * Math.Min(MaxBoost, 1.0 + UseBoost * recent + HelpedBoost * helped);
        }

        /// <summary>
        /// Compares where a note applies with the open project, family by family (render pipeline, platform, Unity
        /// version). A note with no word of a family neither fits nor conflicts there. One conflict outweighs a fit.
        /// </summary>
        private static double ScopeFactor(string[] scope, SearchContext context)
        {
            if (context == null || scope.Length == 0) return 1.0;
            bool fit = false, conflict = false;
            Judge(scope, Pipelines, PipelineWord(context.Pipeline), ref fit, ref conflict);
            Judge(scope, Platforms, PlatformWord(context.Platform), ref fit, ref conflict);
            Judge(scope, UnityVersions, UnityWord(context.UnityMajor), ref fit, ref conflict);
            return conflict ? ScopeConflictFactor : fit ? ScopeFitFactor : 1.0;
        }

        private static void Judge(string[] scope, string[] family, string open, ref bool fit, ref bool conflict)
        {
            if (open == null) return;
            bool named = false, matches = false;
            foreach (string word in scope)
            {
                if (Array.IndexOf(family, word) < 0) continue;
                // A headset project is also an Android or a PC project, so "vr" and another platform say nothing
                // about each other: they neither fit nor conflict.
                if ((word == "vr") != (open == "vr")) continue;
                named = true;
                if (word == open || (word == "mobile" && (open == "android" || open == "ios")) || (open == "mobile" && (word == "android" || word == "ios")))
                    matches = true;
            }
            if (!named) return;
            if (matches) fit = true;
            else conflict = true;
        }

        private static bool Has(string text, string part)
        {
            return text.IndexOf(part, StringComparison.Ordinal) >= 0;
        }

        private static string PipelineWord(string pipeline)
        {
            if (string.IsNullOrEmpty(pipeline)) return null;
            string p = pipeline.ToLowerInvariant();
            if (Has(p, "urp") || Has(p, "universal")) return "urp";
            if (Has(p, "hdrp") || Has(p, "high") || Has(p, "hdrender")) return "hdrp"; // HDRenderPipelineAsset
            if (Has(p, "built") || Has(p, "legacy") || Has(p, "standard")) return "builtin";
            return null;
        }

        private static string PlatformWord(string platform)
        {
            if (string.IsNullOrEmpty(platform)) return null;
            string p = platform.ToLowerInvariant();
            if (Has(p, "android")) return "android";
            if (Has(p, "vision") || Has(p, "quest") || p == "vr" || p == "xr") return "vr";
            if (Has(p, "ios") || Has(p, "iphone") || Has(p, "ipad")) return "ios";
            if (Has(p, "webgl")) return "webgl";
            if (Has(p, "ps4") || Has(p, "ps5") || Has(p, "playstation") || Has(p, "xbox") || Has(p, "switch") || Has(p, "gamecore") || Has(p, "console")) return "console";
            if (Has(p, "standalone") || Has(p, "windows") || Has(p, "osx") || Has(p, "linux") || p == "pc" || p == "mac") return "pc";
            if (p == "mobile") return "mobile";
            return null;
        }

        private static string UnityWord(string major)
        {
            if (string.IsNullOrEmpty(major)) return null;
            int digits = 0;
            while (digits < major.Length && char.IsDigit(major[digits])) digits++;
            switch (major.Substring(0, digits))
            {
                case "6":
                case "6000": return "unity6";
                case "2023": return "unity2023";
                case "2022": return "unity2022";
                case "2021": return "unity2021";
                default: return null;
            }
        }

        // ---- similar notes ------------------------------------------------------------------------------------------

        /// <summary>
        /// Notes that say about the same as a note that is about to be saved: the same title (however it is spelled and
        /// punctuated), or enough shared words in title and summary. With <paramref name="triggers"/> and
        /// <paramref name="type"/> also a note of the same type that shares two triggers, or one trigger and some words:
        /// one lesson is often written down twice in different words, but the error it is about stays the same. A trigger
        /// that fits any text ("error") does not count. Archived notes are skipped. Best first.
        /// Of a very long title or summary only the start is read, see <see cref="MaxTextLength"/>, and of the triggers
        /// the first <see cref="MaxErrorTexts"/>.
        /// </summary>
        public static List<IndexEntry> Similar(IReadOnlyList<IndexEntry> entries, string title, string summary, int max = 3,
            IEnumerable<string> triggers = null, string type = null)
        {
            var result = new List<IndexEntry>();
            if (entries == null || max <= 0) return result;
            title = StartOf(title ?? "");
            summary = StartOf(summary ?? "");
            string wanted = string.Join(" ", Tokenizer.Words(title));
            string sameType = type == null ? "" : type.Trim();
            HashSet<string> wantedTriggers = sameType.Length > 0 ? Telling(triggers) : new HashSet<string>(StringComparer.Ordinal);
            var words = new HashSet<string>(Tokenizer.Tokens(title + "\n" + summary), StringComparer.Ordinal);

            var found = new List<KeyValuePair<double, IndexEntry>>();
            for (int e = 0; e < entries.Count; e++)
            {
                IndexEntry entry = entries[e];
                if (entry == null || entry.Status == NoteStatus.Archived) continue;
                Prepared prepared = Prepare(entry);
                double overlap = Jaccard(words, prepared.Head);
                if (wanted.Length > 0 && wanted == prepared.NormalTitle) found.Add(new KeyValuePair<double, IndexEntry>(2.0 + overlap, entry));
                else if (overlap >= SimilarOverlap) found.Add(new KeyValuePair<double, IndexEntry>(overlap, entry));
                else if (wantedTriggers.Count > 0 && string.Equals(entry.Type, sameType, StringComparison.OrdinalIgnoreCase))
                {
                    int shared = SharedTriggers(prepared, wantedTriggers);
                    // After the notes that share most of their words, and among themselves by shared words.
                    if (shared >= 2 || (shared == 1 && overlap >= SimilarOverlapWithTrigger)) found.Add(new KeyValuePair<double, IndexEntry>(overlap, entry));
                }
            }
            found.Sort((a, b) =>
            {
                int byScore = b.Key.CompareTo(a.Key);
                return byScore != 0 ? byScore : string.CompareOrdinal(a.Value.Id, b.Value.Id);
            });
            for (int i = 0; i < found.Count && i < max; i++) result.Add(found[i].Value);
            return result;
        }

        /// <summary>How many triggers a note shares with the wanted ones. "CS0104" and "error CS0104" are one code written twice and count once.</summary>
        private static int SharedTriggers(Prepared prepared, HashSet<string> wanted)
        {
            int shared = 0;
            var codes = new List<string[]>();
            for (int t = 0; t < prepared.TriggerTexts.Length; t++)
            {
                if (!wanted.Contains(prepared.TriggerTexts[t])) continue;
                if (prepared.TriggerIsCode[t])
                {
                    string[] code = prepared.TriggerWords[t];
                    if (codes.Exists(known => SameCode(known, code))) continue;
                    codes.Add(code);
                }
                shared++;
            }
            return shared;
        }

        /// <summary>The triggers that do not fit any text, each once, written the way <see cref="Prepared.TriggerTexts"/> writes them.</summary>
        private static HashSet<string> Telling(IEnumerable<string> triggers)
        {
            var telling = new HashSet<string>(StringComparer.Ordinal);
            if (triggers == null) return telling;
            int read = 0;
            foreach (string trigger in triggers)
            {
                if (string.IsNullOrEmpty(trigger)) continue;
                string text = StartOf(trigger);
                if (Prepared.SaysSomething(Tokenizer.Tokens(text))) telling.Add(string.Join(" ", Tokenizer.Words(text)));
                if (++read == MaxErrorTexts) break;
            }
            return telling;
        }

        private static double Jaccard(HashSet<string> a, HashSet<string> b)
        {
            if (a.Count == 0 || b.Count == 0) return 0;
            HashSet<string> small = a.Count <= b.Count ? a : b;
            HashSet<string> large = ReferenceEquals(small, a) ? b : a;
            int shared = 0;
            foreach (string word in small)
                if (large.Contains(word)) shared++;
            return (double)shared / (a.Count + b.Count - shared);
        }

        // ---- triggers -----------------------------------------------------------------------------------------------

        /// <summary>
        /// The notes whose triggers stand in one of the error texts. A trigger matches when its words appear in a text as
        /// a run of whole words, whatever the case: CS0104 in "error CS0104: 'Debug' is an ambiguous reference". A trigger
        /// made only of words that fit any text ("error", "not found", a lone letter or number) never matches, and one that
        /// is only a compiler code needs more in the same text to count, see <see cref="CodeFits"/>. Archived
        /// notes and the ids in <paramref name="exclude"/> are skipped. Order: more matching triggers, then the longer
        /// trigger, then mistakes, then confirmed notes before unconfirmed ones, then by id.
        /// Of the texts, the first <see cref="MaxErrorTexts"/> that are not empty are read, and of each its first
        /// <see cref="MaxTextLength"/> characters.
        /// </summary>
        public static List<IndexEntry> MatchTriggers(IReadOnlyList<IndexEntry> entries, IEnumerable<string> errorTexts, ICollection<string> exclude, int max)
        {
            var result = new List<IndexEntry>();
            if (entries == null || errorTexts == null || max <= 0) return result;
            var places = new WordPlaces();
            var texts = new List<ErrorText>();
            foreach (string text in errorTexts)
            {
                if (string.IsNullOrEmpty(text)) continue;
                string start = StartOf(text);
                string[] words = Tokenizer.Words(start);
                if (words.Length == 0) continue;
                places.Add(words);
                texts.Add(new ErrorText(start, words));
                if (texts.Count == MaxErrorTexts) break;
            }
            if (texts.Count == 0) return result;

            var found = new List<TriggerMatch>();
            for (int e = 0; e < entries.Count; e++)
            {
                IndexEntry entry = entries[e];
                if (entry == null || entry.Status == NoteStatus.Archived) continue;
                if (exclude != null && entry.Id != null && exclude.Contains(entry.Id)) continue;
                Prepared prepared = Prepare(entry);
                int matching = 0, longest = 0;
                for (int t = 0; t < prepared.TriggerWords.Length; t++)
                {
                    if (!places.Holds(prepared.TriggerWords[t])) continue;
                    if (prepared.TriggerIsCode[t] && !CodeFits(prepared, t, texts)) continue;
                    matching++;
                    longest = Math.Max(longest, prepared.TriggerTexts[t].Length);
                }
                if (matching > 0) found.Add(new TriggerMatch { Entry = entry, Matching = matching, Longest = longest });
            }

            found.Sort((a, b) =>
            {
                if (a.Matching != b.Matching) return b.Matching.CompareTo(a.Matching);
                if (a.Longest != b.Longest) return b.Longest.CompareTo(a.Longest);
                int byType = TypeRank(a.Entry).CompareTo(TypeRank(b.Entry));
                if (byType != 0) return byType;
                int byStatus = StatusRank(a.Entry).CompareTo(StatusRank(b.Entry));
                return byStatus != 0 ? byStatus : string.CompareOrdinal(a.Entry.Id, b.Entry.Id);
            });
            for (int i = 0; i < found.Count && i < max; i++) result.Add(found[i].Entry);
            return result;
        }

        /// <summary>
        /// A compiler code names a kind of error and not this one: CS0104 is about any two classes with one name. So a
        /// trigger that is only a code counts when the same text also holds another trigger of the note, or a word of
        /// its title that says something (not the code itself, no other code, no word that fits any note, and none that
        /// the compiler always prints).
        /// </summary>
        private static bool CodeFits(Prepared prepared, int code, List<ErrorText> texts)
        {
            foreach (ErrorText text in texts)
            {
                if (!text.Places.Holds(prepared.TriggerWords[code])) continue;
                for (int t = 0; t < prepared.TriggerWords.Length; t++)
                {
                    if (t == code || !text.Places.Holds(prepared.TriggerWords[t])) continue;
                    // "CS0104" and "error CS0104" are one code written twice, not two triggers.
                    if (!prepared.TriggerIsCode[t] || !SameCode(prepared.TriggerWords[code], prepared.TriggerWords[t])) return true;
                }
                foreach (string word in prepared.Title)
                    if (!Ordinary.Contains(word) && !CompilerWords.Contains(word) && !Tokenizer.IsCode(word) && text.Tokens.Contains(word)) return true;
            }
            return false;
        }

        private static bool SameCode(string[] a, string[] b)
        {
            foreach (string word in a)
                if (Tokenizer.IsCode(word) && Array.IndexOf(b, word) >= 0) return true;
            return false;
        }

        /// <summary>One error text by itself. Its places and search words are worked out only when a bare code asks for them.</summary>
        private sealed class ErrorText
        {
            private readonly string _text;
            private readonly string[] _words;
            private WordPlaces _places;
            private HashSet<string> _tokens;

            public ErrorText(string text, string[] words)
            {
                _text = text;
                _words = words;
            }

            public WordPlaces Places
            {
                get
                {
                    if (_places == null)
                    {
                        _places = new WordPlaces();
                        _places.Add(_words);
                    }
                    return _places;
                }
            }

            public HashSet<string> Tokens
            {
                get { return _tokens ?? (_tokens = new HashSet<string>(Tokenizer.Tokens(_text), StringComparer.Ordinal)); }
            }
        }

        private static int TypeRank(IndexEntry entry)
        {
            return entry.Type == NoteTypes.Mistake ? 0 : 1;
        }

        private static int StatusRank(IndexEntry entry)
        {
            return entry.Status == NoteStatus.Active ? 0 : entry.Status == NoteStatus.Candidate ? 1 : 2;
        }

        private static bool HoldsATriggerOf(Prepared prepared, WordPlaces places)
        {
            for (int t = 0; t < prepared.TriggerWords.Length; t++)
                if (places.Holds(prepared.TriggerWords[t])) return true;
            return false;
        }

        /// <summary>What each item of a question is about: "coin pickup, C# script" has the items "coin pickup" and "csharp".</summary>
        private static HashSet<string> ItemsOf(string question)
        {
            var items = new HashSet<string>(StringComparer.Ordinal);
            foreach (string part in question.Split(ItemEnds))
            {
                string subject = SubjectOf(part);
                if (subject.Length > 0) items.Add(subject);
            }
            return items;
        }

        /// <summary>The telling words of a text, each once and in a fixed order. Empty when it only has words that fit any note.</summary>
        private static string SubjectOf(string text)
        {
            var words = new SortedSet<string>(StringComparer.Ordinal);
            foreach (string word in Tokenizer.Tokens(text))
                if (!Ordinary.Contains(word)) words.Add(word);
            return string.Join(" ", words);
        }

        /// <summary>The note rules write the tag C# as "c"; a question about C# holds the word csharp.</summary>
        private static string TagText(string tag)
        {
            return tag == "c" ? "csharp" : tag;
        }

        /// <summary>
        /// Where each word stands in one or more texts, so that a run of words is found without reading a text again for
        /// every trigger of every note.
        /// </summary>
        private sealed class WordPlaces
        {
            /// <summary>The words of all texts in order. A null stands between two texts, so no run reaches from one into the next.</summary>
            private readonly List<string> _words = new List<string>();
            private readonly Dictionary<string, List<int>> _places = new Dictionary<string, List<int>>(StringComparer.Ordinal);

            public void Add(string[] words)
            {
                if (words.Length == 0) return;
                if (_words.Count > 0) _words.Add(null);
                for (int i = 0; i < words.Length; i++)
                {
                    List<int> places;
                    if (!_places.TryGetValue(words[i], out places)) _places[words[i]] = places = new List<int>(1);
                    places.Add(_words.Count);
                    _words.Add(words[i]);
                }
            }

            /// <summary>Whether these words stand somewhere in a row.</summary>
            public bool Holds(string[] run)
            {
                // Start from the word of the run that stands in the fewest places; a run with a word no text has is out at once.
                List<int> fewest = null;
                int anchor = 0;
                for (int k = 0; k < run.Length; k++)
                {
                    List<int> places;
                    if (!_places.TryGetValue(run[k], out places)) return false;
                    if (fewest != null && places.Count >= fewest.Count) continue;
                    fewest = places;
                    anchor = k;
                }
                if (fewest == null) return false;
                if (run.Length == 1) return true;
                for (int p = 0; p < fewest.Count; p++)
                {
                    int start = fewest[p] - anchor;
                    if (start < 0 || start + run.Length > _words.Count) continue;
                    int k = 0;
                    while (k < run.Length && string.Equals(_words[start + k], run[k], StringComparison.Ordinal)) k++;
                    if (k == run.Length) return true;
                }
                return false;
            }
        }

        // ---- related notes ------------------------------------------------------------------------------------------

        /// <summary>
        /// Notes to show beside a note: first the ones it links to (those that exist and are not archived, in the order of
        /// its links), then the ones that share tags or triggers with it, most shared first. Never the note itself.
        /// </summary>
        public static List<IndexEntry> Related(IReadOnlyList<IndexEntry> entries, IndexEntry note, int max = 3)
        {
            var result = new List<IndexEntry>();
            if (entries == null || note == null || max <= 0) return result;

            var byId = new Dictionary<string, IndexEntry>(StringComparer.Ordinal);
            for (int e = 0; e < entries.Count; e++)
            {
                IndexEntry entry = entries[e];
                if (entry != null && entry.Id != null && !byId.ContainsKey(entry.Id)) byId[entry.Id] = entry;
            }

            var taken = new HashSet<string>(StringComparer.Ordinal);
            if (note.Id != null) taken.Add(note.Id);
            if (note.Links != null)
                foreach (string link in note.Links)
                {
                    IndexEntry linked;
                    if (link == null || !byId.TryGetValue(link, out linked)) continue;
                    if (ReferenceEquals(linked, note) || linked.Status == NoteStatus.Archived || !taken.Add(link)) continue;
                    result.Add(linked);
                    if (result.Count == max) return result;
                }

            HashSet<string> tags = Lowered(note.Tags);
            HashSet<string> triggers = Lowered(note.Triggers);
            var sharing = new List<KeyValuePair<int, IndexEntry>>();
            for (int e = 0; e < entries.Count; e++)
            {
                IndexEntry entry = entries[e];
                if (entry == null || ReferenceEquals(entry, note) || entry.Status == NoteStatus.Archived) continue;
                if (entry.Id != null && taken.Contains(entry.Id)) continue;
                int shared = Shared(entry.Tags, tags) + Shared(entry.Triggers, triggers);
                if (shared > 0) sharing.Add(new KeyValuePair<int, IndexEntry>(shared, entry));
            }
            sharing.Sort((a, b) => a.Key != b.Key ? b.Key.CompareTo(a.Key) : string.CompareOrdinal(a.Value.Id, b.Value.Id));
            for (int i = 0; i < sharing.Count && result.Count < max; i++) result.Add(sharing[i].Value);
            return result;
        }

        private static HashSet<string> Lowered(List<string> items)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            if (items == null) return set;
            foreach (string item in items)
                if (!string.IsNullOrEmpty(item)) set.Add(item.Trim().ToLowerInvariant());
            return set;
        }

        private static int Shared(List<string> items, HashSet<string> with)
        {
            if (items == null || with.Count == 0) return 0;
            int shared = 0;
            var counted = new HashSet<string>(StringComparer.Ordinal);
            foreach (string item in items)
            {
                if (string.IsNullOrEmpty(item)) continue;
                string lower = item.Trim().ToLowerInvariant();
                if (with.Contains(lower) && counted.Add(lower)) shared++;
            }
            return shared;
        }

        // ---- prepared entries ---------------------------------------------------------------------------------------

        /// <summary>How much a note holds of one word: in the fields that are evidence, and in the others (scope, body).</summary>
        private struct Tf
        {
            public float Strong;
            public float Weak;
        }

        private sealed class Candidate
        {
            public IndexEntry Entry;
            public Prepared Prepared;
            public Tf[] Found;
        }

        private sealed class TriggerMatch
        {
            public IndexEntry Entry;
            public int Matching;
            public int Longest;
        }

        private static Prepared Prepare(IndexEntry entry)
        {
            var prepared = entry.SearchCache as Prepared;
            if (prepared != null && prepared.IsFor(entry)) return prepared;
            prepared = new Prepared(entry);
            // One finished object is stored. Two threads may both prepare the same entry: either result is right.
            entry.SearchCache = prepared;
            return prepared;
        }

        /// <summary>The words of one entry, weighted by field. Never changed after it was made.</summary>
        private sealed class Prepared
        {
            public readonly Dictionary<string, Tf> Terms = new Dictionary<string, Tf>(StringComparer.Ordinal);
            /// <summary>
            /// Each trigger that can match as its plain words in order, those words written out as one text, and whether
            /// it is only a compiler code. A trigger that fits any text is not here: "error", "not found", "C", "12".
            /// </summary>
            public readonly string[][] TriggerWords;
            public readonly string[] TriggerTexts;
            public readonly bool[] TriggerIsCode;
            /// <summary>What each tag says, as <see cref="SubjectOf"/> gives it. A tag that fits any note ("unity", "script") is not here.</summary>
            public readonly string[] Subjects;
            /// <summary>The scope words as they were written, lower case.</summary>
            public readonly string[] Scope;
            /// <summary>The search words of the title alone.</summary>
            public readonly HashSet<string> Title;
            /// <summary>The search words of title and summary, for comparing two notes.</summary>
            public readonly HashSet<string> Head;
            public readonly string NormalTitle;

            // What the entry looked like when this was made. A changed entry is prepared again.
            private readonly string _title, _summary;
            private readonly object _tags, _triggers, _scope, _body;
            private readonly int _tagCount, _triggerCount, _scopeCount, _bodyCount;

            public Prepared(IndexEntry entry)
            {
                _title = entry.Title;
                _summary = entry.Summary;
                _tags = entry.Tags;
                _triggers = entry.Triggers;
                _scope = entry.Scope;
                _body = entry.BodyTerms;
                _tagCount = Count(entry.Tags);
                _triggerCount = Count(entry.Triggers);
                _scopeCount = Count(entry.Scope);
                _bodyCount = entry.BodyTerms == null ? 0 : entry.BodyTerms.Count;

                List<string> title = Tokenizer.Tokens(entry.Title);
                List<string> summary = Tokenizer.Tokens(entry.Summary);
                Add(title, TitleWeight, true);
                Add(summary, SummaryWeight, true);
                Title = new HashSet<string>(title, StringComparer.Ordinal);
                Head = new HashSet<string>(title, StringComparer.Ordinal);
                Head.UnionWith(summary);
                NormalTitle = string.Join(" ", Tokenizer.Words(entry.Title));

                var subjects = new List<string>();
                if (entry.Tags != null)
                    foreach (string tag in entry.Tags)
                    {
                        Add(Tokenizer.Tokens(TagText(tag)), TagWeight, true);
                        string subject = SubjectOf(TagText(tag));
                        if (subject.Length > 0) subjects.Add(subject);
                    }
                Subjects = subjects.ToArray();

                var triggerWords = new List<string[]>();
                var triggerTexts = new List<string>();
                var triggerIsCode = new List<bool>();
                var known = new HashSet<string>(StringComparer.Ordinal);
                if (entry.Triggers != null)
                    foreach (string trigger in entry.Triggers)
                    {
                        List<string> tokens = Tokenizer.Tokens(trigger);
                        Add(tokens, TriggerWeight, true);
                        if (!SaysSomething(tokens)) continue;
                        string[] words = Tokenizer.Words(trigger);
                        string written = string.Join(" ", words);
                        if (words.Length == 0 || !known.Add(written)) continue;
                        triggerWords.Add(words);
                        triggerTexts.Add(written);
                        triggerIsCode.Add(IsBareCode(tokens));
                    }
                TriggerWords = triggerWords.ToArray();
                TriggerTexts = triggerTexts.ToArray();
                TriggerIsCode = triggerIsCode.ToArray();

                var scope = new List<string>();
                if (entry.Scope != null)
                    foreach (string word in entry.Scope)
                    {
                        if (string.IsNullOrEmpty(word)) continue;
                        scope.Add(word.Trim().ToLowerInvariant());
                        Add(Tokenizer.Tokens(word), ScopeWeight, false);
                    }
                Scope = scope.ToArray();

                if (entry.BodyTerms != null)
                    foreach (KeyValuePair<string, int> term in entry.BodyTerms)
                    {
                        if (term.Key == null || term.Value <= 0) continue;
                        Tf tf;
                        Terms.TryGetValue(term.Key, out tf);
                        tf.Weak += BodyWeight * term.Value;
                        Terms[term.Key] = tf;
                    }
            }

            public bool IsFor(IndexEntry entry)
            {
                return ReferenceEquals(_title, entry.Title) && ReferenceEquals(_summary, entry.Summary)
                       && ReferenceEquals(_tags, entry.Tags) && ReferenceEquals(_triggers, entry.Triggers)
                       && ReferenceEquals(_scope, entry.Scope) && ReferenceEquals(_body, entry.BodyTerms)
                       && _tagCount == Count(entry.Tags) && _triggerCount == Count(entry.Triggers) && _scopeCount == Count(entry.Scope)
                       && _bodyCount == (entry.BodyTerms == null ? 0 : entry.BodyTerms.Count);
            }

            private static int Count(List<string> list)
            {
                return list == null ? 0 : list.Count;
            }

            /// <summary>Whether a trigger has a search word that does not fit any text. "error" and "not found" have none, and neither has "C" or "12".</summary>
            internal static bool SaysSomething(List<string> tokens)
            {
                foreach (string token in tokens)
                    if (!Ordinary.Contains(token)) return true;
                return false;
            }

            /// <summary>Whether all that a telling trigger says is a compiler or error code: "CS0104", "error CS0104".</summary>
            private static bool IsBareCode(List<string> tokens)
            {
                foreach (string token in tokens)
                    if (!Ordinary.Contains(token) && !Tokenizer.IsCode(token)) return false;
                return true;
            }

            private void Add(List<string> tokens, float weight, bool strong)
            {
                foreach (string token in tokens)
                {
                    Tf tf;
                    Terms.TryGetValue(token, out tf);
                    if (strong) tf.Strong += weight;
                    else tf.Weak += weight;
                    Terms[token] = tf;
                }
            }
        }
    }
}
