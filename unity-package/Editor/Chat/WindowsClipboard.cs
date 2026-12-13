using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;

namespace AgenLink.Chat
{
    /// <summary>Files and pictures on the Windows clipboard. Unity itself can only read text from it.</summary>
    internal static class WindowsClipboard
    {
        private const uint CF_DIB = 8, CF_UNICODETEXT = 13, CF_HDROP = 15;
        private const int MaxBytes = 200 * 1024 * 1024;

#if UNITY_EDITOR_WIN
        [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr owner);
        [DllImport("user32.dll")] private static extern bool CloseClipboard();
        [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);
        [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint format);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormatW(string name);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr h);
        [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr h);
        [DllImport("kernel32.dll")] private static extern UIntPtr GlobalSize(IntPtr h);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint DragQueryFileW(IntPtr drop, uint index, StringBuilder name, uint size);

        /// <summary>Word and Excel put a picture next to the text they copy. The text is what people meant.</summary>
        public static bool HasAttachment() =>
            !IsClipboardFormatAvailable(CF_UNICODETEXT) &&
            (IsClipboardFormatAvailable(CF_HDROP) || IsClipboardFormatAvailable(CF_DIB) || IsClipboardFormatAvailable(RegisterClipboardFormatW("PNG")));

        public static void Read(out List<string> files, out byte[] png)
        {
            files = new List<string>();
            png = null;
            if (!HasAttachment() || !OpenClipboard(IntPtr.Zero)) return;
            try
            {
                IntPtr drop = IsClipboardFormatAvailable(CF_HDROP) ? GetClipboardData(CF_HDROP) : IntPtr.Zero;
                if (drop != IntPtr.Zero)
                {
                    uint n = DragQueryFileW(drop, 0xFFFFFFFF, null, 0);
                    for (uint i = 0; i < n; i++)
                    {
                        var name = new StringBuilder((int)DragQueryFileW(drop, i, null, 0) + 1);
                        if (DragQueryFileW(drop, i, name, (uint)name.Capacity) > 0) files.Add(name.ToString());
                    }
                    return;
                }
                png = Bytes(RegisterClipboardFormatW("PNG")) ?? DibToPng(Bytes(CF_DIB));
            }
            finally { CloseClipboard(); }
        }

        private static byte[] Bytes(uint format)
        {
            IntPtr h = IsClipboardFormatAvailable(format) ? GetClipboardData(format) : IntPtr.Zero;
            if (h == IntPtr.Zero) return null;
            ulong size = GlobalSize(h).ToUInt64();
            IntPtr p = size == 0 || size > MaxBytes ? IntPtr.Zero : GlobalLock(h);
            if (p == IntPtr.Zero) return null;
            try { var b = new byte[size]; Marshal.Copy(p, b, 0, b.Length); return b; }
            finally { GlobalUnlock(h); }
        }
#else
        public static bool HasAttachment() => false;
        public static void Read(out List<string> files, out byte[] png) { files = new List<string>(); png = null; }
#endif

        /// <summary>Converts an uncompressed 24 or 32 bit Windows bitmap. Null when it is something else.</summary>
        internal static byte[] DibToPng(byte[] dib)
        {
            if (dib == null || dib.Length < 40) return null;
            int header = BitConverter.ToInt32(dib, 0), w = BitConverter.ToInt32(dib, 4), h = BitConverter.ToInt32(dib, 8);
            int bits = BitConverter.ToInt16(dib, 14), compression = BitConverter.ToInt32(dib, 16);
            bool topDown = h < 0;
            if (topDown) h = -h;
            if (header < 40 || w <= 0 || h <= 0 || w > 16384 || h > 16384 || (bits != 24 && bits != 32) || (compression != 0 && compression != 3)) return null;
            int start = header + (compression == 3 && header == 40 ? 12 : 0), bytes = bits / 8, stride = (w * bits + 31) / 32 * 4;
            if ((long)start + (long)stride * h > dib.Length) return null;
            var px = new Color32[w * h];
            for (int y = 0; y < h; y++)
            {
                int row = start + (topDown ? h - 1 - y : y) * stride; // Unity's rows also start at the bottom
                for (int x = 0; x < w; x++)
                {
                    int i = row + x * bytes;
                    px[y * w + x] = new Color32(dib[i + 2], dib[i + 1], dib[i], 255); // the fourth byte is usually junk
                }
            }
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            try { tex.SetPixels32(px); return tex.EncodeToPNG(); }
            finally { UnityEngine.Object.DestroyImmediate(tex); }
        }
    }
}
