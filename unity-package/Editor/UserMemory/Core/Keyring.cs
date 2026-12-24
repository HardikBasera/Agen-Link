using System;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AgenLink.UserMemory
{
    /// <summary>What <see cref="Keyring.TryLoad"/> found.</summary>
    internal enum KeyringState
    {
        /// <summary>There is no key file.</summary>
        Missing,
        /// <summary>The key is open. Notes can be read, and written when <see cref="Keyring.WriteAllowed"/> says so.</summary>
        Ready,
        /// <summary>
        /// A key file is there, but its key cannot be opened here: it was made by another Windows account or on another
        /// PC, it holds no key for this system's kind of protection, or the file cannot be read right now. The file
        /// itself may be fine. It may also be damaged: Windows says the same about a damaged key as about one of
        /// another account. Only a spare copy that opens here and names the same memory tells the two apart, see
        /// <see cref="Keyring.NamesMemory"/>.
        /// </summary>
        Locked,
        /// <summary>A newer Agen-Link wrote it and says that this version must not read it.</summary>
        Newer,
        /// <summary>Not a key file, or one with parts missing or broken, or its key opens here but does not pass its check.</summary>
        Damaged,
    }

    /// <summary>
    /// The memory's key file, keyring.alk, and the open keys that come out of it. The file is plain JSON on purpose,
    /// so that every version of Agen-Link can read the numbers in it even if the encryption of the notes changes:
    ///
    ///   {"magic":"ALK1","format":1,"minReader":1,"minWriter":1,"storeId":"(32 hex digits)","created":"2026-12-24T18:30:05Z",
    ///    "keys":[{"id":1,"protector":"dpapi","wrapped":"(base64)","check":"(base64)"}]}
    ///
    /// "wrapped" is the 32-byte master key as the protector wrapped it (on Windows: for this account on this PC). The
    /// master key itself is never stored and is wiped from memory as soon as the two working keys are made from it.
    /// "check" is a value made from the working keys: a wrong or damaged key is noticed here and not at the first note.
    /// "minReader" and "minWriter" are the lowest format numbers a version needs to read and to write this memory;
    /// where they are missing the format number counts. No version ever lowers them. Fields this version does not know
    /// are ignored, and so are keys for other kinds of protection.
    ///
    /// There is only ever the first key file: <see cref="Create"/> never replaces one, and <see cref="TryLoad"/> never
    /// writes. Whoever finds the file missing must make sure there are no notes before making a new one.
    ///
    /// Without this one small file every note is lost, so a spare copy with the same bytes lies beside it. It is
    /// wrapped the same way and gives nothing away. When to use it and when to write it again is the store's
    /// decision: <see cref="SpareNeedsWriting"/> only looks, and <see cref="Copy"/> is the one that writes.
    /// </summary>
    internal sealed class Keyring : IDisposable
    {
        /// <summary>The format this code writes, and the highest one it fully understands.</summary>
        public const int CurrentFormat = 1;

        private const string Magic = "ALK1";
        private const uint FirstKeyId = 1;

        private const string NoFile = "There is no memory key file yet.";
        private const string DamagedFile = "The memory's key file is damaged.";
        private const string NewerFile = "This memory was made by a newer version of Agen-Link, which this version cannot read.";
        private const string OtherProtection = "This memory is protected in a way this version of Agen-Link cannot open.";
        private const string MadeElsewhere = "This memory was made by another Windows account or on another PC.";
        private const string CannotUnwrap = "The memory's key could not be opened.";
        private const string CheckFailed = "The memory's key did not pass its check, so the key file was changed or is damaged.";
        private const string Unreadable = "The memory's key file could not be read.";
        private const string NotCopied = "The memory's key file could not be copied.";

        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        private Keyring(byte[] storeId, MemoryKeys keys, int format, bool writeAllowed)
        {
            StoreId = storeId;
            Keys = keys;
            Format = format;
            WriteAllowed = writeAllowed;
        }

        /// <summary>16 random bytes that name this memory. Not a secret. Do not change the array.</summary>
        public byte[] StoreId { get; }

        /// <summary>The two working keys. They belong to this keyring and are wiped when it is disposed.</summary>
        public MemoryKeys Keys { get; }

        /// <summary>The format number in the file. It can be higher than <see cref="CurrentFormat"/>.</summary>
        public int Format { get; }

        /// <summary>
        /// False when a newer Agen-Link wrote this memory and says that this version may read it but must not write
        /// to it ("minWriter" is above <see cref="CurrentFormat"/>).
        /// </summary>
        public bool WriteAllowed { get; }

        /// <summary>
        /// Makes a new memory: a random master key, a random store id and the key file. It never replaces a file:
        /// when one is there, or turns up while this is working (another window was faster), it is left untouched and
        /// an IOException is thrown; load that file then. That IOException is the same in both cases and is the only
        /// one with the HResult <see cref="MemoryFiles.AlreadyThereHResult"/>: any other IOException means that the
        /// key file could not be written. Throws <see cref="KeyProtectorException"/>, and writes nothing, when this
        /// system cannot protect the key. The path has to be a full one (<see cref="MemoryFiles.IsFullPath"/>).
        /// Gives back the keyring, ready to use.
        /// </summary>
        public static Keyring Create(string path, IKeyProtector protector)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("A path for the key file is needed.", nameof(path));
            if (protector == null) throw new ArgumentNullException(nameof(protector));
            if (!MemoryFiles.IsFullPath(path)) throw new ArgumentException("A full path for the key file is needed, one that does not depend on the current folder.", nameof(path));
            if (File.Exists(path)) throw MemoryFiles.AlreadyThere(Path.GetFileName(path));

            byte[] master = MemoryCrypto.RandomBytes(MemoryCrypto.KeyLength);
            byte[] storeId = MemoryCrypto.RandomBytes(MemoryCrypto.StoreIdLength);
            MemoryKeys keys = null;
            try
            {
                byte[] wrapped = protector.Protect(master);
                CheckItUnwraps(protector, wrapped, master);
                keys = MemoryCrypto.DeriveKeys(master, storeId, FirstKeyId);

                var file = new JObject
                {
                    ["magic"] = Magic,
                    ["format"] = CurrentFormat,
                    ["minReader"] = CurrentFormat,
                    ["minWriter"] = CurrentFormat,
                    ["storeId"] = Hex(storeId),
                    ["created"] = Note.Stamp(DateTime.UtcNow),
                    ["keys"] = new JArray
                    {
                        new JObject
                        {
                            ["id"] = FirstKeyId,
                            ["protector"] = protector.Name,
                            ["wrapped"] = Convert.ToBase64String(wrapped),
                            ["check"] = Convert.ToBase64String(keys.Check()),
                        },
                    },
                };
                MemoryFiles.WriteNew(path, new UTF8Encoding(false).GetBytes(file.ToString(Formatting.None)));

                var keyring = new Keyring(storeId, keys, CurrentFormat, true);
                keys = null;   // they belong to the keyring now
                return keyring;
            }
            finally
            {
                Array.Clear(master, 0, master.Length);
                if (keys != null) keys.Dispose();
            }
        }

        /// <summary>
        /// A key that cannot be unwrapped again would make a memory that nobody can ever open. Better to notice
        /// before anything is saved with it.
        /// </summary>
        private static void CheckItUnwraps(IKeyProtector protector, byte[] wrapped, byte[] master)
        {
            byte[] back = null;
            try
            {
                if (wrapped != null && wrapped.Length > 0) back = protector.Unprotect(wrapped);
                if (!MemoryCrypto.FixedTimeEquals(back, master))
                    throw new KeyProtectorException("The memory's key could not be protected: it did not come back the same.");
            }
            finally
            {
                if (back != null) Array.Clear(back, 0, back.Length);
            }
        }

        /// <summary>
        /// Reads the key file and opens its key. Never throws and never writes, moves or deletes anything.
        /// Only <see cref="KeyringState.Ready"/> gives a keyring; every other state gives null and, in
        /// <paramref name="problem"/>, one plain sentence for the user with no key material and no path in it.
        /// Of several keys for this protector the last one is used.
        /// </summary>
        public static KeyringState TryLoad(string path, IKeyProtector protector, out Keyring keyring, out string problem)
        {
            bool unreadable;
            return TryLoad(path, protector, out keyring, out problem, out unreadable);
        }

        /// <summary>
        /// The same, and in <paramref name="unreadable"/> whether the answer is Locked only because the file could not
        /// be read just now. It says nothing about the file then, and a later look can give another answer.
        /// </summary>
        internal static KeyringState TryLoad(string path, IKeyProtector protector, out Keyring keyring, out string problem, out bool unreadable)
        {
            keyring = null;
            unreadable = false;
            try
            {
                return Load(path, protector, out keyring, out problem);
            }
            catch (Exception)
            {
                // The file is there but could not be read: in use, no permission, or a folder in its place.
                if (keyring != null) keyring.Dispose();
                keyring = null;
                problem = Unreadable;
                unreadable = true;
                return KeyringState.Locked;
            }
        }

        /// <summary>
        /// Is this a key file that names the memory with this id and that this version may replace? Asked about a key
        /// file whose key does not open, when a spare copy of that memory does. Not a proof of anything: the id is no
        /// secret. No for a file that a newer Agen-Link says must not be read or written, and when it cannot be read
        /// now. Never throws and never writes.
        /// </summary>
        internal static bool NamesMemory(string path, byte[] storeId)
        {
            try
            {
                byte[] bytes;
                JObject file;
                long format, minReader, minWriter;
                return MemoryFiles.TryReadShared(path, out bytes) && TryParse(bytes, out file) && Text(file, "magic") == Magic
                    && Number(file, "format", out format)
                    && NumberOr(file, "minReader", format, out minReader) && minReader <= CurrentFormat
                    && NumberOr(file, "minWriter", format, out minWriter) && minWriter <= CurrentFormat
                    && MemoryCrypto.FixedTimeEquals(FromHex(Text(file, "storeId")), storeId);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static KeyringState Load(string path, IKeyProtector protector, out Keyring keyring, out string problem)
        {
            keyring = null;

            byte[] bytes;
            if (string.IsNullOrEmpty(path) || !MemoryFiles.TryReadShared(path, out bytes))
            {
                problem = NoFile;
                return KeyringState.Missing;
            }
            return Open(bytes, protector, out keyring, out problem);
        }

        /// <summary>
        /// Looks at the key file and its spare copy: does the spare have to be written again from the key file? Yes
        /// when it is missing or does not hold the same bytes. No when a newer Agen-Link made the spare and says
        /// that this version must not read or write the memory, and no when one of the two cannot be read right now.
        /// Ask only for a key file that opened. Never throws and never writes.
        /// </summary>
        internal static bool SpareNeedsWriting(string path, string sparePath, IKeyProtector protector)
        {
            Keyring spare = null;
            try
            {
                byte[] main, copy;
                if (!File.Exists(path) || !MemoryFiles.TryReadShared(path, out main)) return false;
                if (!File.Exists(sparePath) || !MemoryFiles.TryReadShared(sparePath, out copy)) return true;
                if (MemoryCrypto.FixedTimeEquals(main, copy)) return false;

                string problem;
                KeyringState state = Open(copy, protector, out spare, out problem);
                return state != KeyringState.Newer && (spare == null || spare.WriteAllowed);
            }
            catch (Exception)
            {
                return false;   // could not look: nothing is decided on a guess
            }
            finally
            {
                if (spare != null) spare.Dispose();
            }
        }

        /// <summary>
        /// Writes a key file again from its other copy, byte for byte. The bytes are checked first: they have to open
        /// here, belong to the memory with this id and allow this version to write; otherwise nothing is changed.
        /// With a folder in <paramref name="setAsideInto"/> a file that is in the way is moved there and never
        /// deleted; without one it is replaced. Call it under the store's lock. Throws IOException when the copy was
        /// not made. A file in the way that another program holds is waited for, with <paramref name="once"/> not.
        /// </summary>
        internal static void Copy(string from, string to, IKeyProtector protector, byte[] storeId, string setAsideInto, bool once = false)
        {
            byte[] bytes;
            if (!MemoryFiles.TryReadShared(from, out bytes)) throw new IOException(NotCopied);

            Keyring keyring = null;
            try
            {
                string problem;
                if (Open(bytes, protector, out keyring, out problem) != KeyringState.Ready || !keyring.WriteAllowed
                    || !MemoryCrypto.FixedTimeEquals(keyring.StoreId, storeId)) throw new IOException(NotCopied);
            }
            finally
            {
                if (keyring != null) keyring.Dispose();
            }

            if (setAsideInto == null)
            {
                MemoryFiles.WriteAtomic(to, bytes, once);
                return;
            }
            MemoryFiles.MoveAside(to, setAsideInto, once);
            MemoryFiles.WriteNew(to, bytes);   // nothing is in the way any more
        }

        private static KeyringState Open(byte[] bytes, IKeyProtector protector, out Keyring keyring, out string problem)
        {
            keyring = null;
            JObject file;
            long format, minReader, minWriter;
            if (!TryParse(bytes, out file) || Text(file, "magic") != Magic
                || !Number(file, "format", out format) || format < 1
                || !NumberOr(file, "minReader", format, out minReader) || !NumberOr(file, "minWriter", format, out minWriter))
            {
                problem = DamagedFile;
                return KeyringState.Damaged;
            }

            // Asked before anything else is looked at: a newer version may keep the rest in another shape.
            if (minReader > CurrentFormat)
            {
                problem = NewerFile;
                return KeyringState.Newer;
            }

            byte[] storeId = FromHex(Text(file, "storeId"));
            var keys = file["keys"] as JArray;
            if (storeId == null || storeId.Length != MemoryCrypto.StoreIdLength || keys == null)
            {
                problem = DamagedFile;
                return KeyringState.Damaged;
            }

            // Keys for other kinds of protection may look different and are passed over.
            JObject entry = null;
            string wanted = protector == null ? null : protector.Name;
            foreach (JToken token in keys)
            {
                var candidate = token as JObject;
                if (candidate != null && wanted != null && Text(candidate, "protector") == wanted) entry = candidate;
            }
            if (entry == null)
            {
                problem = OtherProtection;
                return KeyringState.Locked;
            }

            long id;
            byte[] wrapped = FromBase64(Text(entry, "wrapped"));
            byte[] check = FromBase64(Text(entry, "check"));
            if (!Number(entry, "id", out id) || id < 1 || id > uint.MaxValue || wrapped == null || check == null)
            {
                problem = DamagedFile;
                return KeyringState.Damaged;
            }

            byte[] master = null;
            MemoryKeys opened = null;
            try
            {
                try
                {
                    master = protector.Unprotect(wrapped);
                }
                catch (KeyProtectorException)
                {
                    problem = MadeElsewhere;
                    return KeyringState.Locked;
                }
                catch (Exception)
                {
                    problem = CannotUnwrap;
                    return KeyringState.Locked;
                }

                // This account can unwrap it, so it is ours, but it is not the key that was written: the file is damaged.
                if (master == null || master.Length != MemoryCrypto.KeyLength)
                {
                    problem = CheckFailed;
                    return KeyringState.Damaged;
                }
                opened = MemoryCrypto.DeriveKeys(master, storeId, (uint)id);
                if (!MemoryCrypto.FixedTimeEquals(opened.Check(), check))
                {
                    problem = CheckFailed;
                    return KeyringState.Damaged;
                }

                keyring = new Keyring(storeId, opened, (int)Math.Min(format, int.MaxValue), minWriter <= CurrentFormat);
                opened = null;   // they belong to the keyring now
                problem = null;
                return KeyringState.Ready;
            }
            finally
            {
                if (master != null) Array.Clear(master, 0, master.Length);
                if (opened != null) opened.Dispose();
            }
        }

        /// <summary>Wipes the keys.</summary>
        public void Dispose()
        {
            Keys.Dispose();
        }

        private static bool TryParse(byte[] bytes, out JObject file)
        {
            file = null;
            try
            {
                // A byte order mark in front, as some programs add when a text file is saved again, changes nothing.
                int start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
                file = MemoryJson.ParseObject(StrictUtf8.GetString(bytes, start, bytes.Length - start));
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string Text(JObject o, string name)
        {
            JToken t = o[name];
            return t != null && t.Type == JTokenType.String ? (string)t : null;
        }

        /// <summary>True when the field is a whole number. False when it is missing or anything else.</summary>
        private static bool Number(JObject o, string name, out long value)
        {
            value = 0;
            JToken t = o[name];
            if (t == null || t.Type != JTokenType.Integer) return false;
            try
            {
                value = (long)t;
                return true;
            }
            catch (Exception)
            {
                return false;   // more digits than any format number will ever have
            }
        }

        /// <summary>A number of 1 or more, or the fallback when the field is not there at all. False for anything else.</summary>
        private static bool NumberOr(JObject o, string name, long fallback, out long value)
        {
            value = fallback;
            if (o[name] == null) return true;
            return Number(o, name, out value) && value >= 1;
        }

        private static string Hex(byte[] bytes)
        {
            return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        }

        private static byte[] FromHex(string text)
        {
            if (text == null || text.Length % 2 != 0) return null;
            var bytes = new byte[text.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                int high = HexDigit(text[i * 2]), low = HexDigit(text[i * 2 + 1]);
                if (high < 0 || low < 0) return null;
                bytes[i] = (byte)((high << 4) | low);
            }
            return bytes;
        }

        private static int HexDigit(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            return -1;
        }

        /// <summary>The bytes, or null when the text is missing, empty or not base64.</summary>
        private static byte[] FromBase64(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            try
            {
                byte[] bytes = Convert.FromBase64String(text);
                return bytes.Length > 0 ? bytes : null;
            }
            catch (FormatException)
            {
                return null;
            }
        }
    }
}
