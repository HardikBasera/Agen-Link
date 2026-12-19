using System;

namespace AgenLink.Setup
{
    /// <summary>
    /// The steps of updating one AI program from the chat: wait until no reply is running, pause the chat if it uses
    /// that program, run the update, read the version again, and start the chat again. The chat is started again
    /// whatever happens. Everything it touches comes in through <see cref="Ports"/>, so it can be tested without a
    /// chat or an install, and what it has to remember is in <see cref="Memory"/>, so it goes on after a script
    /// recompile.
    /// </summary>
    internal sealed class UpdateFlow
    {
        public enum Step { Idle, WaitingForReply, Installing, Checking, Done, Failed, Blocked }

        /// <summary>What the update needs from the Editor. Stand-ins in tests.</summary>
        public sealed class Ports
        {
            public Func<bool> ReplyRunning = () => false;
            /// <summary>Whether the chat is using the program that is being updated.</summary>
            public Func<bool> ChatUsesIt = () => false;
            /// <summary>Whether a Terminal session of the same AI is open. It is the user's to close, never ours.</summary>
            public Func<bool> TerminalRunsIt = () => false;
            public Action Pause = () => { };
            public Action Restart = () => { };
            /// <summary>Starts the update run.</summary>
            public Action Install = () => { };
            public Func<Installer.State> RunState = () => Installer.State.Idle;
            /// <summary>Asks for the installed version to be read again.</summary>
            public Action CheckNow = () => { };
            /// <summary>The installed version now; null while it is being read.</summary>
            public Func<string> Installed = () => null;
            /// <summary>Why the run failed, in its own words.</summary>
            public Func<string> Reason = () => "";
            public Func<DateTime> Now = () => DateTime.UtcNow;
        }

        /// <summary>What has to survive a script recompile in the middle of an update.</summary>
        [Serializable]
        public sealed class Memory
        {
            public Step Step;
            public string Name, Before;
            public bool Paused;
            public long CheckUntilTicks;
        }

        /// <summary>How long to wait for the new version to show after the run ended well.</summary>
        public static TimeSpan CheckFor = TimeSpan.FromSeconds(90);

        private readonly Ports _ports;

        public readonly Memory M;

        /// <summary>What to tell the user once it is over, or why it didn't start. Null while it runs.</summary>
        public string Message { get; private set; }

        public bool Busy => M.Step == Step.WaitingForReply || M.Step == Step.Installing || M.Step == Step.Checking;

        public UpdateFlow(Ports ports, Memory memory = null)
        {
            _ports = ports ?? new Ports();
            M = memory ?? new Memory();
        }

        /// <summary>Starts updating the AI called <paramref name="name"/>, installed in version <paramref name="before"/>.</summary>
        public void Begin(string name, string before)
        {
            if (Busy) return;
            M.Name = name;
            M.Before = before;
            M.Paused = false;
            Message = null;
            if (_ports.TerminalRunsIt())
            {
                M.Step = Step.Blocked;
                Message = name + " is running in the Terminal tab. Close that session first, then update.";
                return;
            }
            M.Step = Step.WaitingForReply;
            Tick();
        }

        /// <summary>One small step. Called from the editor loop while <see cref="Busy"/>.</summary>
        public void Tick()
        {
            switch (M.Step)
            {
                case Step.WaitingForReply:
                    if (_ports.ReplyRunning()) return;
                    if (_ports.ChatUsesIt())
                    {
                        _ports.Pause();
                        M.Paused = true;
                    }
                    // An update that can't start (another run is going, the script can't be written) must not leave
                    // the chat paused, and must not be tried again every second.
                    try { _ports.Install(); }
                    catch (Exception e)
                    {
                        Finish(false, e.Message);
                        return;
                    }
                    M.Step = Step.Installing;
                    return;

                case Step.Installing:
                    Installer.State run = _ports.RunState();
                    if (run == Installer.State.Running) return;
                    if (run != Installer.State.Done)
                    {
                        Finish(false, _ports.Reason());
                        return;
                    }
                    // The program is free again: the chat comes back now, not after the version has been read.
                    Resume();
                    _ports.CheckNow();
                    M.CheckUntilTicks = (_ports.Now() + CheckFor).Ticks;
                    M.Step = Step.Checking;
                    return;

                case Step.Checking:
                    string now = _ports.Installed();
                    // Done only when the version really changed: a run can end well and leave the old program.
                    if (!string.IsNullOrEmpty(now) && now != M.Before)
                    {
                        Finish(true, now);
                        return;
                    }
                    if (_ports.Now().Ticks < M.CheckUntilTicks) return;
                    Finish(false, "The update finished, but the version didn't change.");
                    return;
            }
        }

        private void Resume()
        {
            if (!M.Paused) return;
            _ports.Restart();
            M.Paused = false;
        }

        private void Finish(bool ok, string detail)
        {
            // Always, also after a failed, stopped or timed-out update: the chat must not stay paused.
            Resume();
            M.Step = ok ? Step.Done : Step.Failed;
            if (ok)
            {
                Message = M.Name + " is now " + detail + ".";
                return;
            }
            detail = (detail ?? "").Trim();
            Message = M.Name + " didn't update." + (detail.Length > 0 ? " " + detail : "") +
                      (string.IsNullOrEmpty(M.Before) ? "" : " Version " + M.Before + " is still there.");
        }
    }
}
