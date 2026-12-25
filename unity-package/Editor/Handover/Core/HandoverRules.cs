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
            DateTime cut = KnownUntil(line, self, afterAll);
            List<Work> all = works.ToList();
            Func<DateTime, bool> open = at => at > line && (afterAll || !IsLeftOut(self, at));
            var plan = new HandoverPlan
            {
                Works = Elsewhere(all, self, at => at > cut && open(at), (w, t) => t.At > line && ((!InWork(w, t) && self.Unfinished.Contains(Key(w, t))) || (open(t.At) && CouldNotBeTold(self, w, t)))),
                Unfinished = Unfinished(all, line, self, afterAll),
            };
            // Starting the same AI in the Terminal again usually means "start fresh": there only another AI's work is told.
            if (plan.Waiting && self.View == Work.Terminal && plan.Works[0].Ai == self.Ai) plan.Works.Clear();
            return plan;
        }

        /// <summary>
        /// What the tool may show to <paramref name="self"/>: everything done elsewhere since the line, except what the user left out. What it
        /// was told already and waits for the result of was not left out, see <see cref="Unfinished"/>.
        /// </summary>
        /// <param name="declined">True when there is nothing to show because the user left it out.</param>
        public static List<Work> MayRead(IEnumerable<Work> works, DateTime line, Work self, out bool declined)
        {
            List<Work> all = works.ToList();
            List<Work> open = Elsewhere(all, self, at => at > line && !IsLeftOut(self, at), (w, t) => t.At > line && self.Unfinished.Contains(Key(w, t)));
            declined = open.Count == 0 && LeftOut(self) && Elsewhere(all, self, at => at > line).Count > 0;
            return open;
        }

        /// <summary>
        /// What <paramref name="self"/> has to be told once more after this time. A key "work/time" is a message elsewhere that an AI is still
        /// working on: its result follows. When a file of a work can't be read, "work/time+" stands for all its messages after that time, and
        /// "work/time-" for each of them that could be read and is told.
        /// </summary>
        public static List<string> Unfinished(IEnumerable<Work> works, DateTime line, Work self, bool afterAll = false)
        {
            var keys = new List<string>();
            foreach (Work w in works.Where(w => w.Id != self.Id))
            {
                // What it was told already was not left out, also when a later "no" reaches back over it.
                keys.AddRange(w.Turns.Where(t => t.At > line && InWork(w, t) && (afterAll || !IsLeftOut(self, t.At) || self.Unfinished.Contains(Key(w, t)))).Select(t => Key(w, t)));
                if (!w.Gaps) continue;
                List<string> before = self.Unfinished.Where(k => k.StartsWith(w.Id + "/", StringComparison.Ordinal)).ToList();
                keys.AddRange(before.Where(k => k.EndsWith("-", StringComparison.Ordinal) || (IsMessage(k) && !w.Turns.Any(t => Key(w, t) == k))));
                DateTime from = before.Where(k => k.EndsWith("+", StringComparison.Ordinal)).Select(AtOf).Concat(new[] { KnownUntil(line, self, afterAll) }).Min();
                keys.Add(w.Id + "/" + Ticks(from) + "+");
                keys.AddRange(w.Turns.Where(t => t.At > from).Select(t => Key(w, t) + "-"));
            }
            return keys.Distinct().ToList();
        }

        /// <summary>Its file could not be read when it would have been told.</summary>
        private static bool CouldNotBeTold(Work self, Work work, WorkTurn turn) =>
            !self.Unfinished.Contains(Key(work, turn) + "-") &&
            self.Unfinished.Any(k => k.EndsWith("+", StringComparison.Ordinal) && k.StartsWith(work.Id + "/", StringComparison.Ordinal) && turn.At > AtOf(k));

        /// <summary>
        /// Everything done elsewhere up to this time is told, left out, or from before New chat: <paramref name="self"/> is told nothing of it any
        /// more, except what it waits for (<see cref="WaitsFor"/>).
        /// </summary>
        public static DateTime KnownUntil(DateTime line, Work self, bool afterAll) =>
            Later(line, afterAll && LeftOut(self) ? Earlier(self.LeftOutFrom, self.Told) : self.Told);

        /// <summary>Something of that work is still to be told, whatever its time, see <see cref="Unfinished"/>.</summary>
        public static bool WaitsFor(Work self, Work work) => self.Unfinished.Any(k => k.StartsWith(work.Id + "/", StringComparison.Ordinal));

        /// <summary>The text has arrived: the conversation knows everything that was read for it.</summary>
        /// <param name="unfinished">See <see cref="Unfinished"/>, as it was when it was read.</param>
        public static void Accept(Work self, DateTime readAt, bool afterAll, List<string> unfinished = null)
        {
            self.Unfinished = unfinished ?? new List<string>();
            self.Told = Later(self.Told, readAt);
            if (afterAll) self.LeftOutFrom = self.LeftOutTo = default;
        }

        /// <summary>"Start without it", "Leave it out": the conversation is not told what is waiting, and the tool does not show it.</summary>
        /// <param name="unfinished">See <see cref="Unfinished"/>, as it was when it was read.</param>
        public static void LeaveOut(Work self, DateTime line, DateTime readAt, List<string> unfinished = null)
        {
            // A conversation that takes the place of a lost one has its "no", but was told nothing: then this one reaches further back.
            DateTime from = Later(line, self.Told);
            // So it does when the result of something waits that was told while the AI still worked on it, or words that could not be read then.
            Func<string, bool> stays = k => IsMessage(k) && unfinished != null && unfinished.Contains(k);
            foreach (string waits in self.Unfinished.Where(k => !stays(k))) from = Earlier(from, IsMessage(waits) ? AtOf(waits).AddTicks(-1) : AtOf(waits));
            self.Unfinished = self.Unfinished.Where(stays).ToList();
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

        private static string Key(Work work, WorkTurn turn) => work.Id + "/" + Ticks(turn.At);
        private static string Ticks(DateTime at) => at.Ticks.ToString(CultureInfo.InvariantCulture);
        private static bool IsMessage(string key) => char.IsDigit(key[key.Length - 1]);
        private static DateTime AtOf(string key) => new DateTime(long.Parse(key.Substring(key.IndexOf('/') + 1).TrimEnd('+', '-'), CultureInfo.InvariantCulture), DateTimeKind.Utc);
        private static bool IsLeftOut(Work self, DateTime at) => LeftOut(self) && at > self.LeftOutFrom && at <= self.LeftOutTo;
        private static DateTime Later(DateTime a, DateTime b) => a > b ? a : b;
        private static DateTime Earlier(DateTime a, DateTime b) => a < b ? a : b;
    }
}
