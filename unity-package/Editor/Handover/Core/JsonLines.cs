using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AgenLink.Handover
{
    /// <summary>Reads the files of JSON lines in which the AI programs keep their conversations. They may be written at the same time.</summary>
    internal static class JsonLines
    {
        /// <summary>At most this much of a file is read, from its end.</summary>
        public const int MaxBytes = 32 << 20;
        private const int Block = 1 << 20, MaxFirstLine = 256 << 10;

        /// <summary>
        /// The program can go on writing, moving and deleting the file. File.ReadLines and its like would block it, and Gemini then
        /// loses the message it was writing.
        /// </summary>
        public static FileStream Open(string path) => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        /// <summary>
        /// Another text when something was written to the file; empty when it cannot be opened. Codex keeps its file open, and Windows tells
        /// the new size of such a file only to somebody who opens it too.
        /// </summary>
        public static string Stamp(string path)
        {
            try
            {
                using (FileStream file = Open(path)) return file.Length + " " + File.GetLastWriteTimeUtc(path).Ticks;
            }
            catch (Exception)
            {
                return "";
            }
        }

        /// <summary>
        /// The whole lines before the byte <paramref name="end"/>, the last one first, without empty ones. What follows the last line
        /// break is still being written and left out. A line is valid until the next one is asked for.
        /// </summary>
        public static IEnumerable<ArraySegment<byte>> Backwards(string path, long end = long.MaxValue)
        {
            using (FileStream file = Open(path))
            {
                long at = Math.Min(file.Length, end), stop = Math.Max(0, at - MaxBytes);
                byte[] later = null;   // the read part of a line that begins in an earlier block; null before the first line break
                while (at > stop)
                {
                    var block = new byte[(int)Math.Min(Block, at - stop)];
                    file.Position = at -= block.Length;
                    for (int got = 0, n; got < block.Length; got += n)
                        if ((n = file.Read(block, got, block.Length - got)) == 0) yield break;   // it became shorter meanwhile

                    int to = block.Length;
                    for (int i = to - 1; i >= 0; i--)
                    {
                        if (block[i] != 10) continue;
                        if (later != null)
                        {
                            ArraySegment<byte> line = Join(block, i + 1, to - i - 1, later);
                            if (line.Count > 0) yield return line;
                        }
                        later = new byte[0];
                        to = i;
                    }
                    if (later != null) later = Join(block, 0, to, later).ToArray();
                }
                if (at == 0 && later != null && later.Length > 0) yield return new ArraySegment<byte>(later);
            }
        }

        /// <summary>All lines from the first to the last.</summary>
        public static IEnumerable<string> Forwards(string path)
        {
            using (var reader = new StreamReader(Open(path)))
                for (string line; (line = reader.ReadLine()) != null;) yield return line;
        }

        /// <summary>The first line, or null when it is not complete yet or no JSON object.</summary>
        public static JObject First(string path)
        {
            using (FileStream file = Open(path))
            {
                var bytes = new byte[(int)Math.Min(file.Length, MaxFirstLine)];
                int got = 0, n;
                while (got < bytes.Length && (n = file.Read(bytes, got, bytes.Length - got)) > 0) got += n;
                int end = Array.IndexOf(bytes, (byte)10, 0, got);
                return end < 0 ? null : Parse(new ArraySegment<byte>(bytes, 0, end));
            }
        }

        /// <summary>The line as an object, or null when it is damaged. Times stay text.</summary>
        public static JObject Parse(ArraySegment<byte> line)
        {
            try
            {
                using (var reader = new JsonTextReader(new StringReader(Encoding.UTF8.GetString(line.Array, line.Offset, line.Count))) { DateParseHandling = DateParseHandling.None })
                {
                    JObject o = JObject.Load(reader);
                    return reader.Read() ? null : o;
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>The first characters of a line, to see what kind it is without reading all of it. Only for plain letters.</summary>
        public static string Head(ArraySegment<byte> line, int most = 600)
        {
            var head = new char[Math.Min(most, line.Count)];
            for (int i = 0; i < head.Length; i++) head[i] = (char)line.Array[line.Offset + i];
            return new string(head);
        }

        /// <summary>Whether these plain letters stand anywhere in the line.</summary>
        public static bool Contains(ArraySegment<byte> line, string letters)
        {
            byte[] bytes = line.Array;
            int last = line.Offset + line.Count - letters.Length;
            for (int i = line.Offset; i <= last; i++)
            {
                if (bytes[i] != letters[0]) continue;
                int k = 1;
                while (k < letters.Length && bytes[i + k] == letters[k]) k++;
                if (k == letters.Length) return true;
            }
            return false;
        }

        private static ArraySegment<byte> Join(byte[] block, int from, int count, byte[] later)
        {
            if (later.Length == 0) return new ArraySegment<byte>(block, from, count);
            var line = new byte[count + later.Length];
            Buffer.BlockCopy(block, from, line, 0, count);
            Buffer.BlockCopy(later, 0, line, count, later.Length);
            return new ArraySegment<byte>(line);
        }
    }
}
