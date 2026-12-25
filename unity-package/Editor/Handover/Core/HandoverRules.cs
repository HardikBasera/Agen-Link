using System;
using System.Collections.Generic;

namespace AgenLink.Handover
{
    internal enum HandoverKind { None, Automatic, Offer }

    /// <summary>What a starting AI is to be told.</summary>
    internal sealed class HandoverPlan
    {
        public static readonly HandoverPlan Nothing = new HandoverPlan();
        public HandoverKind Kind = HandoverKind.None;
        /// <summary>The works to hand over, newest first; the first one was the last thing the user did.</summary>
        public List<Work> Works = new List<Work>();
        /// <summary>True when these works were closed by New chat, Sign out or Switch account.</summary>
        public bool Closed;
    }

    /// <summary>Decides who is told what. The table is in the design, section 3.</summary>
    internal static class HandoverRules
    {
        public const int AutomaticDays = 7;

        /// <param name="works">Works with their turns, any order. Works without a message of the user are ignored.</param>
        /// <param name="toAi">The AI that starts or is about to get a message.</param>
        /// <param name="self">The asking conversation when it already has a message of the user, otherwise null.</param>
        public static HandoverPlan Plan(IEnumerable<Work> works, Closing closing, string toAi, Work self, DateTime now) => throw new NotImplementedException();
    }
}
