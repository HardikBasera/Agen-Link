using System;
using System.Collections.Generic;
using System.Linq;

namespace AgenLink.Handover
{
    /// <summary>What a conversation is to be told: the turns done elsewhere that it does not know yet.</summary>
    internal sealed class HandoverPlan
    {
        /// <summary>
        /// Copies of the works with only the turns to hand over, the work with the newest turn first; its last turn was the last thing the
        /// user did elsewhere. A Terminal work that could not be read has no turns and <see cref="Work.Unreadable"/> set.
        /// </summary>
        public List<Work> Works = new List<Work>();
        public bool Waiting => Works.Count > 0;
    }

    /// <summary>
    /// The one rule (design, section 1): an AI is told what was done elsewhere in this project since it was last spoken to, and New chat
    /// draws a line under everything before it. No Unity, no files, no clock.
    /// </summary>
    internal static class HandoverRules
    {
        /// <param name="works">All works of the project with their turns, any order; the asking one may be among them.</param>
        /// <param name="line">Time of the last New chat; the default value when there was none.</param>
        /// <param name="self">The asking conversation. A new one has no turns and default times.</param>
        /// <param name="afterAll">"Tell it after all": also what the user left out before.</param>
        public static HandoverPlan Plan(IEnumerable<Work> works, DateTime line, Work self, bool afterAll = false)
        {
            DateTime cut = Later(line, self.Told);
            if (afterAll && LeftOut(self)) cut = Later(line, Earlier(self.LeftOutFrom, self.Told));
            var plan = new HandoverPlan { Works = Elsewhere(works, self, at => at > cut && (afterAll || !IsLeftOut(self, at))) };
            // Starting the same AI in the Terminal again usually means "start fresh": there only another AI's work is told.
            if (plan.Waiting && self.View == Work.Terminal && plan.Works[0].Ai == self.Ai) plan.Works.Clear();
            return plan;
        }

        /// <summary>What the tool may show to <paramref name="self"/>: everything done elsewhere since the line, except what the user left out.</summary>
        /// <param name="declined">True when there is nothing to show because the user left it out.</param>
        public static List<Work> MayRead(IEnumerable<Work> works, DateTime line, Work self, out bool declined)
        {
            List<Work> all = works.ToList();
            List<Work> open = Elsewhere(all, self, at => at > line && !IsLeftOut(self, at));
            declined = open.Count == 0 && LeftOut(self) && Elsewhere(all, self, at => at > line).Count > 0;
            return open;
        }

        /// <summary>The text has arrived: the conversation knows everything that was read for it.</summary>
        public static void Accept(Work self, DateTime readAt, bool afterAll)
        {
            self.Told = Later(self.Told, readAt);
            if (afterAll) self.LeftOutFrom = self.LeftOutTo = default;
        }

        /// <summary>"Start without it", "Leave it out": the conversation is not told what is waiting, and the tool does not show it.</summary>
        public static void LeaveOut(Work self, DateTime line, DateTime readAt)
        {
            // A conversation that takes the place of a lost one has its "no", but was told nothing: then this one reaches further back.
            DateTime from = Later(line, self.Told);
            self.LeftOutFrom = LeftOut(self) ? Earlier(self.LeftOutFrom, from) : from;
            self.LeftOutTo = Later(self.LeftOutTo, readAt);
            self.Told = Later(self.Told, readAt);
        }

        public static bool LeftOut(Work self) => self.LeftOutTo != default;

        /// <summary>
        /// The time for a new chat message: now, but always later than every time known in this project, so that a clock that was
        /// put back does no harm.
        /// </summary>
        public static DateTime NextTime(DateTime now, DateTime line, IEnumerable<Work> works)
        {
            DateTime newest = line;
            foreach (Work work in works)
                foreach (DateTime at in new[] { LastOf(work), work.Started, work.Told }) newest = Later(newest, at);
            return now > newest ? now : newest.AddMilliseconds(1);
        }

        /// <summary>When the user last wrote something in it; for a work whose words could not be read, until when it ran.</summary>
        public static DateTime LastOf(Work work) => work.Turns.Count > 0 ? work.Turns.Max(t => t.At) : work.Unreadable ? work.Until : default;

        private static List<Work> Elsewhere(IEnumerable<Work> works, Work self, Func<DateTime, bool> wanted)
        {
            var found = new List<Work>();
            foreach (Work work in works)
            {
                if (work.Id == self.Id) continue;
                Work copy = work.With(work.Turns.Where(t => wanted(t.At)).OrderBy(t => t.At).ToList());
                // One that still runs is told once, by its start; else each message to the AI beside it would bring it again.
                if (copy.Turns.Count > 0 || (work.Turns.Count == 0 && work.Unreadable && wanted(work.Running ? work.Started : work.Until))) found.Add(copy);
            }
            return found.OrderByDescending(LastOf).ToList();
        }

        private static bool IsLeftOut(Work self, DateTime at) => LeftOut(self) && at > self.LeftOutFrom && at <= self.LeftOutTo;
        private static DateTime Later(DateTime a, DateTime b) => a > b ? a : b;
        private static DateTime Earlier(DateTime a, DateTime b) => a < b ? a : b;
    }
}
