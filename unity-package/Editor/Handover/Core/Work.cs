using System;
using System.Collections.Generic;

namespace AgenLink.Handover
{
    /// <summary>How the AI's last reply to a message ended.</summary>
    internal enum TurnEnd { Unknown, Answered, Running, Stopped, CutOff, Limit, SignedOut, NoConnection, Failed }

    /// <summary>One file or scene object that a reply created, changed or deleted.</summary>
    internal sealed class WorkChange
    {
        /// <summary>"created", "changed" or "deleted".</summary>
        public string Verb = "changed";
        /// <summary>A file's path inside the project with forward slashes, or the name of a scene object. Never a full path.</summary>
        public string Name = "";
        /// <summary>True for a scene object, false for a file.</summary>
        public bool InScene;
        /// <summary>The file as the reply left it (UTC time and size), so that a later change by hand shows. Zero when unknown.</summary>
        public DateTime FileTime;
        public long FileSize;
    }

    /// <summary>One message of the user and what came of it. Every text in here is already free of recognised secrets.</summary>
    internal sealed class WorkTurn
    {
        /// <summary>When the user sent it (UTC).</summary>
        public DateTime At;
        /// <summary>Chat: the id of the user's item, to find the turn again after a recompile. Empty for the Terminal.</summary>
        public string Key = "";
        /// <summary>The user's own words; attachments only by name, for example "(with door.png)".</summary>
        public string Asked = "";
        /// <summary>The AI's last words in this turn, without code blocks. An error sentence of the program is not the AI's words.</summary>
        public string Said = "";
        public TurnEnd End;
        /// <summary>A short addition in our own words, for example "until 15:24". Never the program's own sentence.</summary>
        public string EndNote = "";
        /// <summary>The user took this reply's scene changes back.</summary>
        public bool Undone;
        public List<WorkChange> Changes = new List<WorkChange>();
        /// <summary>Titles of what the user did not allow.</summary>
        public List<string> Refused = new List<string>();
        /// <summary>Steps that failed: a label and, when known, the first line of the error.</summary>
        public List<string> Failed = new List<string>();
        /// <summary>Steps of the AI's own plan or to-do list that were still open.</summary>
        public List<string> Open = new List<string>();
    }

    /// <summary>One conversation that Agen-Link started, in the Chat or in the Terminal.</summary>
    internal sealed class Work
    {
        public const string Chat = "chat", Terminal = "terminal";

        /// <summary>Our own random id: letters and digits, 8 to 40 of them. It is the file's name.</summary>
        public string Id = "";
        /// <summary>The CLI's id as in <c>CliRegistry</c>: "claude", "codex" or "antigravity".</summary>
        public string Ai = "";
        /// <summary><see cref="Chat"/> or <see cref="Terminal"/>.</summary>
        public string View = Chat;
        /// <summary>The scene that was open when the last change was made; empty when unknown.</summary>
        public string Scene = "";
        /// <summary>UTC.</summary>
        public DateTime Started;
        /// <summary>It knows everything done elsewhere up to here (UTC), or was left without it. The default value when nothing was waiting yet.</summary>
        public DateTime Told;
        /// <summary>What the user left out: everything done elsewhere after the first and up to the second. The default values when nothing was left out.</summary>
        public DateTime LeftOutFrom, LeftOutTo;
        /// <summary>What it has to be told later although its time is past, see <see cref="HandoverRules.Unfinished"/>.</summary>
        public List<string> Unfinished = new List<string>();
        /// <summary>The text it was given last, for "See it". It is never written to a file.</summary>
        public string Given = "";
        /// <summary>Oldest first. For the Terminal empty in the store: read from the AI's own files when they are needed.</summary>
        public List<WorkTurn> Turns = new List<WorkTurn>();
        /// <summary>Ids of the personal notes that the AI had looked up in this conversation.</summary>
        public List<string> Notes = new List<string>();
        /// <summary>Terminal: something was done there, but its words could not be read. <see cref="Until"/> says until when it ran.</summary>
        public bool Unreadable;
        /// <summary>Terminal: a file that may hold words of it could not be read just now, so some or all may be missing.</summary>
        public bool Gaps;
        public DateTime Until;
        /// <summary>Terminal: the program is still running and may change files.</summary>
        public bool Running;

        /// <summary>A copy that holds these turns instead.</summary>
        public Work With(List<WorkTurn> turns)
        {
            var copy = (Work)MemberwiseClone();
            copy.Turns = turns;
            return copy;
        }
    }
}
