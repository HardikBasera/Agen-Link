using System;
using System.Collections.Generic;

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
        /// <summary>Says what happened to a changed file since: "" (as it was left), "gone" or "changed since". Never null.</summary>
        public Func<WorkChange, string> Since = change => "";
    }

    /// <summary>Writes the record for the new AI. By rules only, no AI involved.</summary>
    internal static class HandoverText
    {
        public const int MaxLength = 5500;
        public const int MaxPageLength = 6000;
        /// <summary>First and last line of every text we hand to an AI. Readers of old conversations cut out what is between.</summary>
        public const string Begin = "[Handover from Agen-Link]", End = "[End of the handover]";

        /// <param name="nameOf">Turns a CLI id into the name people know: Claude, ChatGPT, Gemini.</param>
        public static string Build(HandoverPlan plan, string toAi, Func<string, string> nameOf, LiveState live, DateTime nowUtc, TimeZoneInfo zone) => throw new NotImplementedException();

        /// <summary>The longer record for the tool agen_handover, newest first, page 1 and up. <paramref name="find"/> may be empty.</summary>
        public static string Page(IList<Work> works, string find, int page, Func<string, string> nameOf, DateTime nowUtc, TimeZoneInfo zone) => throw new NotImplementedException();

        /// <summary>Takes every text of ours out of old words (handovers, "[From Agen-Link]" blocks, the memory's marks).</summary>
        public static string WithoutOurs(string text) => throw new NotImplementedException();
    }
}
