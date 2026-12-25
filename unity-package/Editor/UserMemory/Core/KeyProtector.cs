using System;
using System.Runtime.InteropServices;
using System.Text;

namespace AgenLink.UserMemory
{
    /// <summary>Wraps the memory's master key so that only this person's account on this PC can unwrap it.</summary>
    internal interface IKeyProtector
    {
        /// <summary>A short name stored beside the wrapped key ("dpapi").</summary>
        string Name { get; }

        /// <summary>False where this system has no way to protect a key.</summary>
        bool Available { get; }

        byte[] Protect(byte[] key);

        byte[] Unprotect(byte[] wrapped);
    }

    /// <summary>The key could not be wrapped or unwrapped. The message holds no key material and no control characters.</summary>
    internal sealed class KeyProtectorException : Exception
    {
        /// <summary>The Windows error number, or 0.</summary>
        public readonly int Code;

        public KeyProtectorException(string message, int code = 0) : base(message)
        {
            Code = code;
        }
    }

    internal static class KeyProtector
    {
        /// <summary>The protector for this system. A field, so tests can put a stand-in here.</summary>
        internal static Func<IKeyProtector> ForThisSystem = () =>
            Environment.OSVersion.Platform == PlatformID.Win32NT ? (IKeyProtector)new DpapiKeyProtector() : new UnavailableKeyProtector();
    }

    /// <summary>For systems other than Windows: the memory is not available there yet.</summary>
    internal sealed class UnavailableKeyProtector : IKeyProtector
    {
        public string Name { get { return "none"; } }

        public bool Available { get { return false; } }

        public byte[] Protect(byte[] key)
        {
            throw new KeyProtectorException("The memory needs Windows: it is protected with your Windows account.");
        }

        public byte[] Unprotect(byte[] wrapped)
        {
            throw new KeyProtectorException("The memory needs Windows: it is protected with your Windows account.");
        }
    }

    /// <summary>
    /// Windows data protection (DPAPI) for the current user, called directly in crypt32.dll. The .NET class for it
    /// (ProtectedData) is not referenced by Unity's Editor assemblies, so it cannot be used here.
    ///
    /// What this gives: the wrapped key is useless to other accounts on this PC and on any other PC, and it survives
    /// removing and adding the Agen-Link package. What it does not give: programs that run as the same Windows user can
    /// ask Windows to unwrap it too. The label below is no secret (this code is public); it only keeps other programs'
    /// blocks and ours apart.
    /// </summary>
    internal sealed class DpapiKeyProtector : IKeyProtector
    {
        private const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;
        private static readonly byte[] OurLabel = Encoding.ASCII.GetBytes("AgenLink.memory.v1");

        private readonly byte[] _label;

        public DpapiKeyProtector() : this(OurLabel) { }

        /// <summary>For tests: a block wrapped under another label must not unwrap under ours.</summary>
        internal DpapiKeyProtector(byte[] label)
        {
            _label = label;
        }

        public string Name { get { return "dpapi"; } }

        public bool Available { get { return Environment.OSVersion.Platform == PlatformID.Win32NT; } }

        public byte[] Protect(byte[] key)
        {
            if (key == null || key.Length == 0) throw new KeyProtectorException("There is no key to protect.");
            return Call(key, true);
        }

        public byte[] Unprotect(byte[] wrapped)
        {
            if (wrapped == null || wrapped.Length == 0) throw new KeyProtectorException("There is no wrapped key to open.");
            return Call(wrapped, false);
        }

        private byte[] Call(byte[] input, bool protect)
        {
            if (!Available) throw new KeyProtectorException("The memory needs Windows: it is protected with your Windows account.");

            GCHandle inputPin = GCHandle.Alloc(input, GCHandleType.Pinned);
            GCHandle labelPin = GCHandle.Alloc(_label, GCHandleType.Pinned);
            try
            {
                var inputBlob = new DATA_BLOB { cbData = input.Length, pbData = inputPin.AddrOfPinnedObject() };
                var labelBlob = new DATA_BLOB { cbData = _label.Length, pbData = labelPin.AddrOfPinnedObject() };
                DATA_BLOB outputBlob;
                bool ok;
                try
                {
                    ok = protect
                        ? CryptProtectData(ref inputBlob, null, ref labelBlob, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out outputBlob)
                        : CryptUnprotectData(ref inputBlob, IntPtr.Zero, ref labelBlob, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out outputBlob);
                }
                catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException)
                {
                    throw new KeyProtectorException("Windows data protection is not available on this system.");
                }

                if (!ok)
                {
                    int code = Marshal.GetLastWin32Error();
                    throw new KeyProtectorException(protect
                        ? "Windows could not protect the memory's key (error " + code + ")."
                        : "Windows could not open the memory's key (error " + code + "). It was made by another Windows account or on another PC, or the file is damaged.", code);
                }

                try
                {
                    var output = new byte[outputBlob.cbData];
                    if (outputBlob.cbData > 0) Marshal.Copy(outputBlob.pbData, output, 0, outputBlob.cbData);
                    return output;
                }
                finally
                {
                    if (outputBlob.pbData != IntPtr.Zero) LocalFree(outputBlob.pbData);
                }
            }
            finally
            {
                inputPin.Free();
                labelPin.Free();
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DATA_BLOB
        {
            public int cbData;
            public IntPtr pbData;
        }

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptProtectData(ref DATA_BLOB pDataIn, string szDataDescr, ref DATA_BLOB pOptionalEntropy,
            IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DATA_BLOB pDataOut);

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptUnprotectData(ref DATA_BLOB pDataIn, IntPtr ppszDataDescr, ref DATA_BLOB pOptionalEntropy,
            IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DATA_BLOB pDataOut);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr LocalFree(IntPtr hMem);
    }
}
