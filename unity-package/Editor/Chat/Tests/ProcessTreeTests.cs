using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using AgenLink.Chat;

namespace AgenLink.Chat.Tests
{
    /// <summary>Stopping the chat ends the AI's commands too, and never a program that only got an old number.</summary>
    public class ProcessTreeTests
    {
        private static readonly DateTime T = new DateTime(2026, 12, 25, 9, 0, 0);

        [Test]
        public void Descendants_AreTheOnesThatStartedLater()
        {
            var parents = new Dictionary<int, int> { [10] = 1, [11] = 10, [12] = 11, [13] = 10, [20] = 10, [21] = 99 };
            var started = new Dictionary<int, DateTime> { [11] = T.AddSeconds(1), [12] = T.AddSeconds(2), [13] = T.AddSeconds(3), [20] = T.AddSeconds(-60), [21] = T.AddSeconds(5) };
            DateTime at;
            List<int> tree = ProcessTree.Descendants(10, T, parents, id => started.TryGetValue(id, out at) ? at : (DateTime?)null);
            CollectionAssert.AreEqual(new[] { 10, 11, 13, 12 }, tree, "20 has our number as its parent, but started before us");
        }

        [Test]
        public void End_StopsACommandTheProgramStarted()
        {
            Process root;
            try
            {
                root = Process.Start(new ProcessStartInfo("node", "-e \"require('child_process').spawn(process.execPath, ['-e', 'setInterval(() => {}, 1000)']); setInterval(() => {}, 1000)\"")
                    { UseShellExecute = false, CreateNoWindow = true });
            }
            catch (Exception) { Assert.Ignore("Node isn't on PATH"); return; }
            using (root)
            {
                int child = 0;
                for (int i = 0; i < 100 && child == 0; i++)
                {
                    Thread.Sleep(50);
                    child = ProcessTree.Parents().Where(p => p.Value == root.Id).Select(p => p.Key).FirstOrDefault();
                }
                Assert.AreNotEqual(0, child, "the stand-in started its command");
                var watch = Stopwatch.StartNew();
                ProcessTree.End(root);
                Assert.Less(watch.ElapsedMilliseconds, 3500);
                Assert.IsTrue(root.HasExited);
                Assert.Throws<ArgumentException>(() => Process.GetProcessById(child), "the command is gone too");
            }
        }

        [Test]
        public void ARememberedNumber_IsOnlyOursWithItsStartTime()
        {
            using (Process me = Process.GetCurrentProcess())
            {
                long started = ChatHostLauncher.StartedAt(me);
                Assert.IsTrue(ChatHostLauncher.SameProgram(me, started));
                Assert.IsTrue(ChatHostLauncher.SameProgram(me, 0), "from before an update: not known");
                Assert.IsFalse(ChatHostLauncher.SameProgram(me, started - TimeSpan.TicksPerMinute));
            }
        }
    }
}
