using System;
using System.Collections.Generic;
using System.Globalization;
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
        /// <summary>See <see cref="HandoverRules.Unfinished"/>.</summary>
        public List<string> Unfinished = new List<string>();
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
            List<Work> all = works.ToList();
            Func<DateTime, bool> open = at => at > line && (afterAll || !IsLeftOut(self, at));
            var plan = new HandoverPlan
            {
                Works = Elsewhere(all, self, at => at > cut && open(at), (w, t) => open(t.At) && !InWork(w, t) && self.Unfinished.Contains(Key(w, t))),
                Unfinished = Unfinished(all, line, self, afterAll),
            };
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

        /// <summary>The messages elsewhere that an AI is still working on, as far as <paramref name="self"/> is told about them.</summary>
        public static List<string> Unfinished(IEnumerable<Work> works, DateTime line, Work self, bool afterAll = false) =>
            works.Where(w => w.Id != self.Id).SelectMany(w => w.Turns.Where(t => t.At > line && (afterAll || !IsLeftOut(self, t.At)) && InWork(w, t)).Select(t => Key(w, t))).ToList();

        /// <summary>The text has arrived: the conversation knows everything that was read for it.</summary>
        /// <param name="unfinished">What was still being worked on when it was read.</param>
        public static void Accept(Work self, DateTime readAt, bool afterAll, List<string> unfinished = null)
        {
            self.Unfinished = unfinished ?? new List<string>();
            self.Told = Later(self.Told, readAt);
            if (afterAll) self.LeftOutFrom = self.LeftOutTo = default;
        }

        /// <summary>"Start without it", "Leave it out": the conversation is not told what is waiting, and the tool does not show it.</summary>
        /// <param name="unfinished">What was still being worked on when it was read.</param>
        public static void LeaveOut(Work self, DateTime line, DateTime readAt, List<string> unfinished = null)
        {
            // A conversation that takes the place of a lost one has its "no", but was told nothing: then this one reaches further back.
            DateTime from = Later(line, self.Told);
            // So it does when the result of something waits that was told while the AI still worked on it.
            foreach (string done in self.Unfinished.Where(k => unfinished == null || !unfinished.Contains(k))) from = Earlier(from, AtOf(done).AddTicks(-1));
            self.Unfinished = self.Unfinished.Where(k => unfinished != null && unfinished.Contains(k)).ToList();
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

        /// <param name="again">For a message that is not wanted by its time.</param>
        private static List<Work> Elsewhere(IEnumerable<Work> works, Work self, Func<DateTime, bool> wanted, Func<Work, WorkTurn, bool> again = null)
        {
            var found = new List<Work>();
            foreach (Work work in works)
            {
                if (work.Id == self.Id) continue;
                Work copy = work.With(work.Turns.Where(t => wanted(t.At) || (again != null && again(work, t))).OrderBy(t => t.At).ToList());
                // One that still runs is told once, by its start; else each message to the AI beside it would bring it again.
                if (copy.Turns.Count > 0 || (work.Turns.Count == 0 && work.Unreadable && wanted(work.Running ? work.Started : work.Until))) found.Add(copy);
            }
            return found.OrderByDescending(LastOf).ToList();
        }

        /// <summary>The AI is still working on it. In the Terminal only the last message can be, and no sign says so.</summary>
        private static bool InWork(Work work, WorkTurn turn) => turn.End == TurnEnd.Running || (turn.End == TurnEnd.Unknown && work.Running && turn.At == LastOf(work));

        private static string Key(Work work, WorkTurn turn) => work.Id + "/" + turn.At.Ticks.ToString(CultureInfo.InvariantCulture);
        private static DateTime AtOf(string key) => new DateTime(long.Parse(key.Substring(key.IndexOf('/') + 1), CultureInfo.InvariantCulture), DateTimeKind.Utc);
        private static bool IsLeftOut(Work self, DateTime at) => LeftOut(self) && at > self.LeftOutFrom && at <= self.LeftOutTo;
        private static DateTime Later(DateTime a, DateTime b) => a > b ? a : b;
        private static DateTime Earlier(DateTime a, DateTime b) => a < b ? a : b;
    }
}
