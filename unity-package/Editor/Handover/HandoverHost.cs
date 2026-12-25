using System;
using System.Collections.Generic;

namespace AgenLink.Handover
{
    /// <summary>What a starting AI can be told, ready to be shown and sent.</summary>
    internal sealed class HandoverOffer
    {
        public static readonly HandoverOffer Nothing = new HandoverOffer();
        public HandoverKind Kind = HandoverKind.None;
        /// <summary>The AIs whose work is in it, as people know them: "Claude", "Claude and Gemini".</summary>
        public string From = "";
        /// <summary>The CLI id of the AI that worked last.</summary>
        public string FromAi = "";
        /// <summary>When the user last wrote to it (UTC).</summary>
        public DateTime Last;
        /// <summary>The user drew a line under that work (New chat, Sign out, Switch account).</summary>
        public bool Closed;
        /// <summary>There was work, but it could not be read. <see cref="Text"/> is empty then.</summary>
        public bool Unreadable;
        /// <summary>Exactly what the new AI gets, frame included. "See it" shows this.</summary>
        public string Text = "";
        /// <summary>Ids of personal notes whose words may be in the text.</summary>
        public List<string> Notes = new List<string>();
    }

    /// <summary>
    /// The Unity side of the handover: the setting, the store of this project, the state of the Editor, and the tool's answers.
    /// The Chat and the Terminal use only this class. Main thread only, except <see cref="Read"/>.
    /// </summary>
    internal static class HandoverHost
    {
        /// <summary>"Tell the next AI what you were doing". On by default; switching it off deletes every record.</summary>
        public static bool On { get => false; set { } }

        /// <summary>What <paramref name="toAi"/> should be told now. Never throws; <see cref="HandoverOffer.Nothing"/> when there is nothing.</summary>
        /// <param name="self">The asking conversation once it has a message of the user, otherwise null.</param>
        public static HandoverOffer For(string toAi, Work self) => HandoverOffer.Nothing;

        /// <summary>Keeps a work. Does nothing while the feature is off, in batch mode, and in tests without their own folder.</summary>
        public static void Save(Work work, bool newMessage) { }

        /// <summary>New chat ("new"), Sign out and Switch account ("account").</summary>
        public static void Close(string reason) { }

        /// <summary>The new AI has the text: the commit guard must know the notes whose words may be in it.</summary>
        public static void Given(HandoverOffer offer) { }

        /// <summary>The answer of the tool agen_handover. Any thread.</summary>
        /// <param name="conversation">The asking AI's own conversation id when known, so that it is not told about itself.</param>
        public static string Read(string find, int page, string conversation) => "";

        /// <summary>The company that gets the text: Anthropic, OpenAI or Google.</summary>
        public static string CompanyOf(string ai) => ai == "codex" ? "OpenAI" : ai == "antigravity" ? "Google" : "Anthropic";
    }
}
