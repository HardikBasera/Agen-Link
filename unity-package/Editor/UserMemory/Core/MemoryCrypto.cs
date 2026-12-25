using System;
using System.Security.Cryptography;
using System.Text;

namespace AgenLink.UserMemory
{
    /// <summary>What a sealed file holds. The number is written into the file and is covered by its tag.</summary>
    internal enum RecordType : byte
    {
        Note = 1,
        Index = 2,
        Activity = 3,
        Usage = 4,
        Backup = 5,
    }

    /// <summary>Why a sealed file could not be opened.</summary>
    internal enum CryptoProblem
    {
        None = 0,
        /// <summary>Shorter than the smallest possible file.</summary>
        TooShort,
        /// <summary>It does not start with the memory's own mark.</summary>
        NotAMemoryFile,
        /// <summary>A format or cipher number this version does not know (written by a newer Agen-Link, or damaged).</summary>
        UnsupportedFormat,
        /// <summary>The length written inside does not fit the file.</summary>
        WrongLength,
        /// <summary>The tag does not match: the file was changed, is damaged, or belongs to another key.</summary>
        NotAuthentic,
        /// <summary>A genuine file, but not the one that was asked for (renamed, or swapped with another).</summary>
        WrongRecord,
    }

    /// <summary>A sealed file could not be opened. The message never contains file content or key material.</summary>
    internal sealed class MemoryCryptoException : Exception
    {
        public readonly CryptoProblem Problem;

        public MemoryCryptoException(CryptoProblem problem, string message) : base(message)
        {
            Problem = problem;
        }
    }

    /// <summary>The readable start of a sealed file. Trust it only after <see cref="MemoryCrypto.Open"/> succeeded.</summary>
    internal sealed class SealedHeader
    {
        public RecordType Type;
        public uint KeyId;
        public string RecordId;
        public ulong Revision;
    }

    /// <summary>The two working keys made from one master key: one to encrypt, one to tag. Wiped when disposed.</summary>
    internal sealed class MemoryKeys : IDisposable
    {
        private static readonly byte[] CheckLabel = Encoding.ASCII.GetBytes("AgenLink.memory.v1.keycheck");
        private static readonly byte[] OriginLabel = Encoding.ASCII.GetBytes("AgenLink.memory.v1.backup-origin");
        private bool _disposed;

        public readonly uint KeyId;
        internal readonly byte[] Enc;
        internal readonly byte[] Mac;

        internal MemoryKeys(uint keyId, byte[] enc, byte[] mac)
        {
            KeyId = keyId;
            Enc = enc;
            Mac = mac;
        }

        /// <summary>A value that is stored beside the wrapped key, to notice a wrong or damaged key at once.</summary>
        public byte[] Check()
        {
            ThrowIfDisposed();
            return MemoryCrypto.HmacSha256(Mac, CheckLabel);
        }

        /// <summary>
        /// Shows that this very memory made some data: HMAC-SHA256 under a key of its own, made from the tag key. It goes
        /// into a backup, so that a restore can tell the user's own file from one that only says it is.
        /// </summary>
        public byte[] OriginProof(byte[] data)
        {
            ThrowIfDisposed();
            if (data == null) throw new ArgumentNullException(nameof(data));
            byte[] key = MemoryCrypto.HmacSha256(Mac, OriginLabel);
            try { return MemoryCrypto.HmacSha256(key, data); }
            finally { Array.Clear(key, 0, key.Length); }
        }

        internal void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(MemoryKeys));
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Array.Clear(Enc, 0, Enc.Length);
            Array.Clear(Mac, 0, Mac.Length);
        }
    }

    /// <summary>
    /// Encryption for the memory's files: AES-256-CBC, then HMAC-SHA256 over everything before the tag
    /// (encrypt-then-MAC). AES-GCM is not used on purpose: on Unity's Mono the class exists and throws.
    ///
    /// File layout, all numbers little-endian:
    ///   0   4  "ALM1"
    ///   4   1  format version (1)
    ///   5   1  cipher suite (1 = AES-256-CBC + HMAC-SHA256)
    ///   6   1  record type
    ///   7   1  flags (0)
    ///   8   4  key id
    ///   12  16 record id, ASCII, zero padded
    ///   28  8  revision
    ///   36  16 IV, random for every write
    ///   52  4  ciphertext length N
    ///   56  N  ciphertext (PKCS7 padding)
    ///   56+N 32 HMAC-SHA256 of bytes 0 .. 56+N-1
    /// The type, the id and the revision are covered by the tag, so a genuine file cannot stand in for another one.
    /// Pure .NET: no Unity API, safe on any thread.
    /// </summary>
    internal static class MemoryCrypto
    {
        public const int HeaderLength = 56;
        public const int TagLength = 32;
        public const int KeyLength = 32;
        public const int StoreIdLength = 16;
        /// <summary>Header, one AES block (empty text is still padded to one block) and the tag.</summary>
        public const int MinLength = HeaderLength + 16 + TagLength;
        public const int MaxRecordIdLength = 16;

        private const byte FormatVersion = 1;
        private const byte Suite = 1;
        private static readonly byte[] Magic = { 0x41, 0x4C, 0x4D, 0x31 }; // "ALM1"
        private static readonly byte[] EncLabel = Encoding.ASCII.GetBytes("AgenLink.memory.v1.enc");
        private static readonly byte[] MacLabel = Encoding.ASCII.GetBytes("AgenLink.memory.v1.mac");

        public static byte[] RandomBytes(int count)
        {
            var bytes = new byte[count];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            return bytes;
        }

        public static byte[] HmacSha256(byte[] key, byte[] data)
        {
            return HmacSha256(key, data, 0, data.Length);
        }

        public static byte[] HmacSha256(byte[] key, byte[] data, int offset, int count)
        {
            using (var hmac = new HMACSHA256(key)) return hmac.ComputeHash(data, offset, count);
        }

        /// <summary>HKDF-Extract (RFC 5869) with SHA-256. An empty salt means 32 zero bytes, as the RFC says.</summary>
        public static byte[] HkdfExtract(byte[] salt, byte[] inputKey)
        {
            return HmacSha256(salt == null || salt.Length == 0 ? new byte[32] : salt, inputKey);
        }

        /// <summary>HKDF-Expand (RFC 5869) with SHA-256.</summary>
        public static byte[] HkdfExpand(byte[] prk, byte[] info, int length)
        {
            if (length < 1 || length > 255 * 32) throw new ArgumentOutOfRangeException(nameof(length));
            info = info ?? new byte[0];
            var output = new byte[length];
            var previous = new byte[0];
            int written = 0;
            byte counter = 1;
            using (var hmac = new HMACSHA256(prk))
            {
                while (written < length)
                {
                    var input = new byte[previous.Length + info.Length + 1];
                    Buffer.BlockCopy(previous, 0, input, 0, previous.Length);
                    Buffer.BlockCopy(info, 0, input, previous.Length, info.Length);
                    input[input.Length - 1] = counter++;
                    previous = hmac.ComputeHash(input);
                    int take = Math.Min(previous.Length, length - written);
                    Buffer.BlockCopy(previous, 0, output, written, take);
                    written += take;
                }
            }
            return output;
        }

        /// <summary>Makes the encryption key and the tag key from the master key. The store id keeps two stores apart.</summary>
        public static MemoryKeys DeriveKeys(byte[] masterKey, byte[] storeId, uint keyId)
        {
            if (masterKey == null || masterKey.Length != KeyLength) throw new ArgumentException("The master key must be 32 bytes.", nameof(masterKey));
            if (storeId == null || storeId.Length != StoreIdLength) throw new ArgumentException("The store id must be 16 bytes.", nameof(storeId));
            byte[] prk = HkdfExtract(storeId, masterKey);
            try
            {
                return new MemoryKeys(keyId, HkdfExpand(prk, EncLabel, KeyLength), HkdfExpand(prk, MacLabel, KeyLength));
            }
            finally
            {
                Array.Clear(prk, 0, prk.Length);
            }
        }

        /// <summary>PBKDF2 with HMAC-SHA512. The passphrase is taken as UTF-8. The salt must be at least 8 bytes.</summary>
        public static byte[] Pbkdf2(string passphrase, byte[] salt, int iterations, int length)
        {
            byte[] password = Encoding.UTF8.GetBytes(passphrase ?? "");
            try
            {
                using (var kdf = new Rfc2898DeriveBytes(password, salt, iterations, HashAlgorithmName.SHA512)) return kdf.GetBytes(length);
            }
            finally
            {
                Array.Clear(password, 0, password.Length);
            }
        }

        /// <summary>Compares without stopping at the first difference, so timing tells nothing about a tag.</summary>
        public static bool FixedTimeEquals(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int difference = 0;
            for (int i = 0; i < a.Length; i++) difference |= a[i] ^ b[i];
            return difference == 0;
        }

        internal static byte[] AesCbcEncrypt(byte[] key, byte[] iv, byte[] plain)
        {
            using (Aes aes = NewAes(key, iv))
            using (ICryptoTransform encryptor = aes.CreateEncryptor())
                return encryptor.TransformFinalBlock(plain, 0, plain.Length);
        }

        internal static byte[] AesCbcDecrypt(byte[] key, byte[] iv, byte[] cipher)
        {
            return AesCbcDecrypt(key, iv, cipher, 0, cipher.Length);
        }

        private static byte[] AesCbcDecrypt(byte[] key, byte[] iv, byte[] cipher, int offset, int count)
        {
            using (Aes aes = NewAes(key, iv))
            using (ICryptoTransform decryptor = aes.CreateDecryptor())
                return decryptor.TransformFinalBlock(cipher, offset, count);
        }

        private static Aes NewAes(byte[] key, byte[] iv)
        {
            Aes aes = Aes.Create();
            aes.KeySize = 256;
            aes.BlockSize = 128;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            aes.Key = key;
            aes.IV = iv;
            return aes;
        }

        /// <summary>Encrypts and tags one record. Every call uses a new random IV.</summary>
        public static byte[] Seal(MemoryKeys keys, RecordType type, string recordId, ulong revision, byte[] plaintext)
        {
            if (keys == null) throw new ArgumentNullException(nameof(keys));
            keys.ThrowIfDisposed();
            if (plaintext == null) throw new ArgumentNullException(nameof(plaintext));
            byte[] id = RecordIdBytes(recordId);

            byte[] iv = RandomBytes(16);
            byte[] cipher = AesCbcEncrypt(keys.Enc, iv, plaintext);

            var file = new byte[HeaderLength + cipher.Length + TagLength];
            Buffer.BlockCopy(Magic, 0, file, 0, 4);
            file[4] = FormatVersion;
            file[5] = Suite;
            file[6] = (byte)type;
            file[7] = 0;
            WriteUInt32(file, 8, keys.KeyId);
            Buffer.BlockCopy(id, 0, file, 12, id.Length);
            WriteUInt64(file, 28, revision);
            Buffer.BlockCopy(iv, 0, file, 36, 16);
            WriteUInt32(file, 52, (uint)cipher.Length);
            Buffer.BlockCopy(cipher, 0, file, HeaderLength, cipher.Length);

            byte[] tag = HmacSha256(keys.Mac, file, 0, HeaderLength + cipher.Length);
            Buffer.BlockCopy(tag, 0, file, HeaderLength + cipher.Length, TagLength);
            return file;
        }

        /// <summary>
        /// Reads the start of a sealed file without a key. Useful to list files; the values are only trustworthy after
        /// <see cref="Open"/> has checked the tag.
        /// </summary>
        public static bool TryReadHeader(byte[] file, out SealedHeader header)
        {
            header = null;
            return CheckShape(file, out header) == CryptoProblem.None;
        }

        /// <summary>
        /// Checks the tag first and decrypts only a genuine file. <paramref name="expectedRecordId"/> may be null to accept
        /// any record of the expected type. Throws <see cref="MemoryCryptoException"/> for everything that is wrong.
        /// </summary>
        public static byte[] Open(MemoryKeys keys, byte[] file, RecordType expectedType, string expectedRecordId, out SealedHeader header)
        {
            if (keys == null) throw new ArgumentNullException(nameof(keys));
            keys.ThrowIfDisposed();

            CryptoProblem shape = CheckShape(file, out header);
            if (shape != CryptoProblem.None) throw new MemoryCryptoException(shape, Describe(shape));

            int cipherLength = file.Length - HeaderLength - TagLength;
            byte[] expectedTag = HmacSha256(keys.Mac, file, 0, HeaderLength + cipherLength);
            var actualTag = new byte[TagLength];
            Buffer.BlockCopy(file, HeaderLength + cipherLength, actualTag, 0, TagLength);
            if (!FixedTimeEquals(expectedTag, actualTag)) throw new MemoryCryptoException(CryptoProblem.NotAuthentic, Describe(CryptoProblem.NotAuthentic));

            if (header.Type != expectedType || (expectedRecordId != null && !string.Equals(header.RecordId, expectedRecordId, StringComparison.Ordinal)))
                throw new MemoryCryptoException(CryptoProblem.WrongRecord, Describe(CryptoProblem.WrongRecord));

            var iv = new byte[16];
            Buffer.BlockCopy(file, 36, iv, 0, 16);
            try
            {
                return AesCbcDecrypt(keys.Enc, iv, file, HeaderLength, cipherLength);
            }
            catch (CryptographicException)
            {
                // Cannot happen for a file this code wrote: the tag covered the ciphertext. Kept so that no padding
                // error ever leaves this method with details.
                throw new MemoryCryptoException(CryptoProblem.NotAuthentic, Describe(CryptoProblem.NotAuthentic));
            }
        }

        private static CryptoProblem CheckShape(byte[] file, out SealedHeader header)
        {
            header = null;
            if (file == null || file.Length < MinLength) return CryptoProblem.TooShort;
            for (int i = 0; i < 4; i++)
                if (file[i] != Magic[i]) return CryptoProblem.NotAMemoryFile;
            if (file[4] != FormatVersion || file[5] != Suite) return CryptoProblem.UnsupportedFormat;

            uint cipherLength = ReadUInt32(file, 52);
            if (cipherLength < 16 || cipherLength % 16 != 0 || (long)HeaderLength + cipherLength + TagLength != file.Length) return CryptoProblem.WrongLength;

            int idLength = 0;
            while (idLength < MaxRecordIdLength && file[12 + idLength] != 0) idLength++;
            header = new SealedHeader
            {
                Type = (RecordType)file[6],
                KeyId = ReadUInt32(file, 8),
                RecordId = Encoding.ASCII.GetString(file, 12, idLength),
                Revision = ReadUInt64(file, 28),
            };
            return CryptoProblem.None;
        }

        private static string Describe(CryptoProblem problem)
        {
            switch (problem)
            {
                case CryptoProblem.TooShort: return "The file is too short to be a memory file.";
                case CryptoProblem.NotAMemoryFile: return "The file is not a memory file.";
                case CryptoProblem.UnsupportedFormat: return "The file uses a format this version of Agen-Link does not know.";
                case CryptoProblem.WrongLength: return "The file is damaged: its length does not fit.";
                case CryptoProblem.NotAuthentic: return "The file was changed outside Agen-Link, is damaged, or belongs to another memory.";
                case CryptoProblem.WrongRecord: return "The file is genuine but is not the one that was asked for.";
                default: return "The file could not be opened.";
            }
        }

        /// <summary>1 to 16 characters out of letters, digits, dot, dash and underscore.</summary>
        internal static bool IsValidRecordId(string recordId)
        {
            if (string.IsNullOrEmpty(recordId) || recordId.Length > MaxRecordIdLength) return false;
            foreach (char c in recordId)
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '.' || c == '-' || c == '_';
                if (!ok) return false;
            }
            return true;
        }

        private static byte[] RecordIdBytes(string recordId)
        {
            if (!IsValidRecordId(recordId)) throw new ArgumentException("A record id is 1 to 16 letters, digits, dots, dashes or underscores.", nameof(recordId));
            return Encoding.ASCII.GetBytes(recordId);
        }

        private static void WriteUInt32(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)value;
            buffer[offset + 1] = (byte)(value >> 8);
            buffer[offset + 2] = (byte)(value >> 16);
            buffer[offset + 3] = (byte)(value >> 24);
        }

        private static void WriteUInt64(byte[] buffer, int offset, ulong value)
        {
            WriteUInt32(buffer, offset, (uint)value);
            WriteUInt32(buffer, offset + 4, (uint)(value >> 32));
        }

        private static uint ReadUInt32(byte[] buffer, int offset)
        {
            return buffer[offset] | ((uint)buffer[offset + 1] << 8) | ((uint)buffer[offset + 2] << 16) | ((uint)buffer[offset + 3] << 24);
        }

        private static ulong ReadUInt64(byte[] buffer, int offset)
        {
            return ReadUInt32(buffer, offset) | ((ulong)ReadUInt32(buffer, offset + 4) << 32);
        }
    }
}
