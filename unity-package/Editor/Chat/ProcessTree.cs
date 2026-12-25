using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace AgenLink.Chat
{
    /// <summary>
    /// Ends a program and everything it started, such as a command that the AI is still running. A child is only one when it started
    /// after its parent: Windows gives the numbers of ended programs out again, and an old child's parent number may be someone else's now.
    /// </summary>
    internal static class ProcessTree
    {
        private const uint SnapProcesses = 2;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Entry
        {
            public uint Size, Usage, Id;
            public IntPtr Heap;
            public uint Module, Threads, Parent;
            public int Priority;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string File;
        }

        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint id);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool Process32FirstW(IntPtr snapshot, ref Entry entry);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool Process32NextW(IntPtr snapshot, ref Entry entry);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr handle);

        /// <summary>Ends <paramref name="root"/> and its children, parents first, and waits until they are gone, at most <paramref name="most"/> ms.</summary>
        public static void End(Process root, int most = 3000)
        {
            var watch = Stopwatch.StartNew();
            var programs = new Dictionary<int, Process> { [root.Id] = root };
            List<int> tree = Descendants(root.Id, root.StartTime, Parents(), id =>
            {
                try
                {
                    Process p = Process.GetProcessById(id);
                    programs[id] = p;
                    return p.StartTime;
                }
                catch (Exception) { return null; }   // gone, or not ours to touch
            });
            foreach (int id in tree)
                try { if (!programs[id].HasExited) programs[id].Kill(); } catch (Exception) { /* already gone */ }
            foreach (Process p in programs.Values)
            {
                try { p.WaitForExit(Math.Max(1, most - (int)watch.ElapsedMilliseconds)); } catch (Exception) { /* not ours */ }
                if (p != root) p.Dispose();
            }
        }

        /// <summary>The program and everything it started, parents before children.</summary>
        /// <param name="parents">Every running program's number and the number of the one that started it.</param>
        /// <param name="started">When a program started; null when it is gone or can't be asked.</param>
        internal static List<int> Descendants(int root, DateTime rootStarted, IDictionary<int, int> parents, Func<int, DateTime?> started)
        {
            var times = new Dictionary<int, DateTime> { [root] = rootStarted };
            var tree = new List<int> { root };
            for (int i = 0; i < tree.Count; i++)
                foreach (int child in parents.Where(p => p.Value == tree[i] && !times.ContainsKey(p.Key)).Select(p => p.Key).ToList())
                {
                    DateTime? at = started(child);
                    if (at == null || at.Value < times[tree[i]]) continue;
                    times[child] = at.Value;
                    tree.Add(child);
                }
            return tree;
        }

        internal static Dictionary<int, int> Parents()
        {
            var parents = new Dictionary<int, int>();
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return parents;   // then only the program itself is ended
            IntPtr snapshot = CreateToolhelp32Snapshot(SnapProcesses, 0);
            if (snapshot == new IntPtr(-1)) return parents;
            try
            {
                var entry = new Entry { Size = (uint)Marshal.SizeOf(typeof(Entry)) };
                for (bool more = Process32FirstW(snapshot, ref entry); more; more = Process32NextW(snapshot, ref entry)) parents[(int)entry.Id] = (int)entry.Parent;
            }
            finally { CloseHandle(snapshot); }
            return parents;
        }
    }
}
