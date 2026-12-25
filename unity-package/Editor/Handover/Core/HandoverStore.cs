using System;
using System.Collections.Generic;
using AgenLink.UserMemory;

namespace AgenLink.Handover
{
    /// <summary>The user drew a line under everything done so far: "new" (New chat) or "account" (Sign out, Switch account).</summary>
    internal sealed class Closing
    {
        public long Order;
        public string Reason = "";
        public DateTime At;
    }

    /// <summary>
    /// The works of one project, one protected file each, in %LOCALAPPDATA%\AgenLink\handover\[project key]. Never throws for a
    /// missing, damaged or locked file: such a work is simply not there.
    /// </summary>
    internal sealed class HandoverStore
    {
        public const int KeepDays = 30;

        /// <param name="root">%LOCALAPPDATA%\AgenLink\handover; another folder in tests.</param>
        public HandoverStore(string root, string projectFolder, IKeyProtector protector, Func<DateTime> clock)
        {
        }

        /// <summary>
        /// Writes a work. <paramref name="newMessage"/>: a new message of the user is in it, so it gets the next order and
        /// becomes the newest. False when it could not be written.
        /// </summary>
        public bool Save(Work work, bool newMessage) => throw new NotImplementedException();

        /// <summary>All works kept for this project, newest order first. Terminal works have no turns yet.</summary>
        public List<Work> Load() => throw new NotImplementedException();

        /// <summary>Draws the line: everything recorded so far is closed.</summary>
        public void Close(string reason) => throw new NotImplementedException();

        public Closing LastClosing() => throw new NotImplementedException();

        /// <summary>Removes what is older than <see cref="KeepDays"/> days, in every project, and texts that nobody picked up.</summary>
        public static void DeleteOld(string root, DateTime now) => throw new NotImplementedException();

        /// <summary>The feature was switched off: every record of every project goes.</summary>
        public static void DeleteAll(string root) => throw new NotImplementedException();
    }
}
