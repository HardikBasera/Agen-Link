using System;
using AgenLink.UserMemory;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AgenLink.Handover
{
    /// <summary>
    /// The bridge command behind the tool agen_handover: handover_read {page, view, cli}, answered with {text}. The other commands answer
    /// anyone on this PC. This one hands out the user's own words, so like the personal memory it asks for this Editor's token and the
    /// open project, and it works while the memory is switched off. Main thread.
    /// </summary>
    internal static class HandoverCommands
    {
        /// <summary>The tool server reads the token once more after a refusal that begins like this (TOKEN_REFUSED in mcp-server/src/editor.ts).</summary>
        internal const string NotAllowed = "This request may not read the earlier work.";

        /// <summary>Answers one request line. A refusal is thrown; the bridge sends its sentence.</summary>
        public static string Read(string line)
        {
            JObject request = MemoryJson.ParseObject(line);
            // The token first: without it a caller learns nothing.
            if (!UserMemoryHost.TokenMatches(request["token"])) throw new UnauthorizedAccessException(NotAllowed);
            if (!MemoryCommands.SameProject(request["project"], HandoverHost.ProjectFolder())) throw new UnauthorizedAccessException(MemoryCommands.OtherProject);

            var p = request["params"] as JObject ?? new JObject();
            string view = p.Value<string>("view") ?? "";
            // Gemini's settings file is shared by every start of it, so one that the user started by hand asks here too.
            bool ours = HandoverHost.Current(view)?.Ai == p.Value<string>("cli");
            int page = (int)Math.Min(p.Value<long?>("page") ?? 0, int.MaxValue);
            return new JObject { ["text"] = ours ? HandoverHost.Read(view, page) : HandoverHost.NothingSentence }.ToString(Formatting.None);
        }
    }
}
