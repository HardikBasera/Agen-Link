using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace AgenLink.Handover
{
    /// <summary>What is true in Unity at the moment the text is made.</summary>
    internal sealed class LiveState
    {
        /// <summary>Name of the open scene; empty when it was never saved.</summary>
        public string Scene = "";
        public bool SceneUnsaved, Playing, Compiling;
        /// <summary>Compile errors, newest list, one line each with the path inside the project.</summary>
        public List<string> CompileErrors = new List<string>();
        /// <summary>
        /// What happened to a changed file or object since: "" (as it was left, or unknown), "gone", "there again", "changed since" or
        /// "not in the open scene now".
        /// </summary>
        public Func<Work, WorkChange, string> Since = (work, change) => "";
    }

    /// <summary>Writes the record for the new AI. By rules only, no AI involved.</summary>
    internal static class HandoverText
    {
        public const int MaxLength = 5500;
        public const int MaxPageLength = 6000;
        /// <summary>First and last line of every text we hand to an AI. Readers of old conversations cut out what is between.</summary>
        public const string Begin = "[Handover from Agen-Link]", End = "[End of the handover]";

        /// <summary>The short record, frame included; empty when nothing is waiting.</summary>
        /// <param name="nameOf">Turns a CLI id into the name people know: Claude, ChatGPT, Gemini.</param>
        public static string Build(HandoverPlan plan, string toAi, Func<string, string> nameOf, LiveState live, DateTime nowUtc, TimeZoneInfo zone)
        {
            // Provisional: only as much as the other parts need to run. Lane 1 writes the real one.
            if (!plan.Waiting) return "";
            Work first = plan.Works[0];
            var text = new StringBuilder(Begin).Append('\n').Append("The user worked on this project with ").Append(nameOf(first.Ai)).Append(".\n");
            WorkTurn last = first.Turns.LastOrDefault();
            if (last != null) text.Append("> user: ").Append(last.Asked.Replace("\n", "\n> ")).Append('\n').Append("> ").Append(nameOf(first.Ai)).Append(": ").Append(last.Said.Replace("\n", "\n> ")).Append('\n');
            if (text.Length > MaxLength - End.Length) text.Length = MaxLength - End.Length;
            return text.Append(End).ToString();
        }

        /// <summary>The longer record for the tool agen_handover, newest first, page 1 and up, frame included.</summary>
        public static string Page(IList<Work> works, int page, Func<string, string> nameOf, DateTime nowUtc, TimeZoneInfo zone) =>
            Begin + "\n" + string.Join("\n", works.SelectMany(w => w.Turns).Select(t => "> user: " + t.Asked.Replace("\n", "\n> "))) + "\n" + End;   // provisional

        /// <summary>Takes every text of ours out of old words (handovers, "[From Agen-Link]" blocks, the memory's marks).</summary>
        public static string WithoutOurs(string text) => text ?? "";   // provisional
    }
}
