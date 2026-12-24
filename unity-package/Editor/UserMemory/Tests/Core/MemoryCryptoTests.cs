using System;
using System.Linq;
using System.Text;
using AgenLink.UserMemory;
using NUnit.Framework;

/// <summary>
/// The encryption building blocks, checked against published test values (RFC 5869, RFC 4231, NIST SP 800-38A) and
/// against every kind of change to a stored file. Nothing here reads or writes a file.
/// </summary>
public class MemoryCryptoTests
{
    private static byte[] Hex(string s)
    {
        var bytes = new byte[s.Length / 2];
        for (int i = 0; i < bytes.Length; i++) bytes[i] = Convert.ToByte(s.Substring(i * 2, 2), 16);
        return bytes;
    }

    private static string Hex(byte[] b) { return BitConverter.ToString(b).Replace("-", "").ToLowerInvariant(); }

    private static MemoryKeys Keys(byte seed = 7)
    {
        var master = Enumerable.Range(0, 32).Select(i => (byte)(i * 3 + seed)).ToArray();
        var storeId = Enumerable.Range(0, 16).Select(i => (byte)(200 - i)).ToArray();
        return MemoryCrypto.DeriveKeys(master, storeId, 1);
    }

    // ---- published test values ---------------------------------------------------------------------------------

    [Test]
    public void Hkdf_MatchesRfc5869TestCase1()
    {
        byte[] ikm = Enumerable.Repeat((byte)0x0b, 22).ToArray();
        byte[] prk = MemoryCrypto.HkdfExtract(Hex("000102030405060708090a0b0c"), ikm);
        Assert.AreEqual("077709362c2e32df0ddc3f0dc47bba6390b6c73bb50f9c3122ec844ad7c2b3e5", Hex(prk));
        byte[] okm = MemoryCrypto.HkdfExpand(prk, Hex("f0f1f2f3f4f5f6f7f8f9"), 42);
        Assert.AreEqual("3cb25f25faacd57a90434f64d0362f2a2d2d0a90cf1a5a4c5db02d56ecc4c5bf34007208d5b887185865", Hex(okm));
    }

    [Test]
    public void Hkdf_MatchesRfc5869TestCase3_EmptySaltAndInfo()
    {
        byte[] ikm = Enumerable.Repeat((byte)0x0b, 22).ToArray();
        byte[] okm = MemoryCrypto.HkdfExpand(MemoryCrypto.HkdfExtract(new byte[0], ikm), new byte[0], 42);
        Assert.AreEqual("8da4e775a563c18f715f802a063c5a31b8a11f5c5ee1879ec3454e5f3c738d2d9d201395faa4b61a96c8", Hex(okm));
    }

    [Test]
    public void Hkdf_GivesTheLengthAskedFor_AlsoAcrossBlockEdges()
    {
        byte[] prk = MemoryCrypto.HkdfExtract(new byte[16], new byte[32]);
        foreach (int length in new[] { 1, 31, 32, 33, 64, 100 })
            Assert.AreEqual(length, MemoryCrypto.HkdfExpand(prk, new byte[] { 1 }, length).Length);
        // A longer output starts with the shorter one: the blocks are produced in order.
        CollectionAssert.AreEqual(MemoryCrypto.HkdfExpand(prk, new byte[] { 1 }, 32), MemoryCrypto.HkdfExpand(prk, new byte[] { 1 }, 64).Take(32).ToArray());
    }

    [Test]
    public void Hmac_MatchesRfc4231TestCase2()
    {
        byte[] tag = MemoryCrypto.HmacSha256(Encoding.ASCII.GetBytes("Jefe"), Encoding.ASCII.GetBytes("what do ya want for nothing?"));
        Assert.AreEqual("5bdcc146bf60754e6a042426089575c75a003f089d2739839dec58b964ec3843", Hex(tag));
    }

    [Test]
    public void AesCbc_MatchesNistSp80038A_AndRoundTrips()
    {
        byte[] key = Hex("603deb1015ca71be2b73aef0857d77811f352c073b6108d72d9810a30914dff4");
        byte[] iv = Hex("000102030405060708090a0b0c0d0e0f");
        byte[] plain = Hex("6bc1bee22e409f96e93d7e117393172aae2d8a571e03ac9c9eb76fac45af8e5130c81c46a35ce411e5fbc1191a0a52eff69f2445df4f9b17ad2b417be66c3710");
        byte[] cipher = MemoryCrypto.AesCbcEncrypt(key, iv, plain);
        Assert.AreEqual(
            "f58c4c04d6e5f1ba779eabfb5f7bfbd69cfc4e967edb808d679f777bc6702c7d39f23369a9d9bacfa530e26304231461b2eb05e2c39be9fcda6c19078c6a9d1b" +
            "3f461796d6b0d6b2e0c2a72b4d80e644", Hex(cipher), "four data blocks from the standard, then one block of padding");
        CollectionAssert.AreEqual(plain, MemoryCrypto.AesCbcDecrypt(key, iv, cipher));
    }

    [Test]
    public void Pbkdf2_MatchesAKnownValue()
    {
        byte[] key = MemoryCrypto.Pbkdf2("passwordPASSWORDpassword", Encoding.ASCII.GetBytes("saltSALTsaltSALTsaltSALTsaltSALTsalt"), 4096, 40);
        Assert.AreEqual("8c0511f4c6e597c6ac6315d8f0362e225f3c501495ba23b868c005174dc4ee71115b59f9e60cd953", Hex(key));
    }

    [Test]
    public void Pbkdf2_TreatsThePassphraseAsUtf8()
    {
        // Worked out with another implementation (Node's crypto.pbkdf2Sync), so both sides agree on the encoding.
        Assert.AreEqual("38cd0502822a0952b5b16b710e27df56505e8ed2dafa4b384cfef526279cc2e4",
            Hex(MemoryCrypto.Pbkdf2("correct horse", Encoding.ASCII.GetBytes("0123456789abcdef"), 1000, 32)));
        CollectionAssert.AreNotEqual(MemoryCrypto.Pbkdf2("pässword", new byte[16], 10, 32), MemoryCrypto.Pbkdf2("password", new byte[16], 10, 32));
    }

    // ---- keys --------------------------------------------------------------------------------------------------

    [Test]
    public void DeriveKeys_GivesTwoDifferentKeys_TheSameEveryTime()
    {
        using (MemoryKeys a = Keys()) using (MemoryKeys b = Keys())
        {
            Assert.AreEqual(32, a.Enc.Length);
            Assert.AreEqual(32, a.Mac.Length);
            CollectionAssert.AreNotEqual(a.Enc, a.Mac, "one key must never do both jobs");
            CollectionAssert.AreEqual(a.Enc, b.Enc);
            CollectionAssert.AreEqual(a.Mac, b.Mac);
            CollectionAssert.AreEqual(a.Check(), b.Check());
            Assert.AreEqual(32, a.Check().Length);
        }
    }

    [Test]
    public void DeriveKeys_DependsOnTheMasterKeyAndOnTheStore()
    {
        var master = new byte[32];
        using (MemoryKeys a = MemoryCrypto.DeriveKeys(master, new byte[16], 1))
        using (MemoryKeys otherStore = MemoryCrypto.DeriveKeys(master, Enumerable.Repeat((byte)1, 16).ToArray(), 1))
        using (MemoryKeys otherMaster = MemoryCrypto.DeriveKeys(Enumerable.Repeat((byte)1, 32).ToArray(), new byte[16], 1))
        {
            CollectionAssert.AreNotEqual(a.Enc, otherStore.Enc);
            CollectionAssert.AreNotEqual(a.Mac, otherMaster.Mac);
            CollectionAssert.AreNotEqual(a.Check(), otherMaster.Check());
        }
    }

    [Test]
    public void OriginProof_IsTheSameForOneMemory_AndDifferentForAnotherMemoryOrOtherData()
    {
        byte[] data = Encoding.UTF8.GetBytes("a backup made on Monday");
        byte[] changed = Encoding.UTF8.GetBytes("a backup made on Friday");
        using (MemoryKeys a = Keys()) using (MemoryKeys b = Keys())
        using (MemoryKeys other = MemoryCrypto.DeriveKeys(Enumerable.Repeat((byte)9, 32).ToArray(), new byte[16], 1))
        {
            Assert.AreEqual(32, a.OriginProof(data).Length);
            CollectionAssert.AreEqual(a.OriginProof(data), b.OriginProof(data));
            CollectionAssert.AreNotEqual(a.OriginProof(data), a.OriginProof(changed));
            CollectionAssert.AreNotEqual(a.OriginProof(data), other.OriginProof(data));
            CollectionAssert.AreNotEqual(a.OriginProof(data), MemoryCrypto.HmacSha256(a.Mac, data), "the key for the tags must not do this job as well");
        }
        MemoryKeys gone = Keys();
        gone.Dispose();
        Assert.Throws<ObjectDisposedException>(() => gone.OriginProof(data));
    }

    [Test]
    public void DeriveKeys_RefusesAKeyOfTheWrongSize()
    {
        Assert.Throws<ArgumentException>(() => MemoryCrypto.DeriveKeys(new byte[31], new byte[16], 1));
        Assert.Throws<ArgumentException>(() => MemoryCrypto.DeriveKeys(new byte[32], new byte[15], 1));
    }

    [Test]
    public void Keys_AreWipedWhenDisposed()
    {
        MemoryKeys keys = Keys();
        byte[] enc = keys.Enc, mac = keys.Mac;
        keys.Dispose();
        Assert.IsTrue(enc.All(b => b == 0) && mac.All(b => b == 0));
        Assert.Throws<ObjectDisposedException>(() => MemoryCrypto.Seal(keys, RecordType.Note, "abc", 1, new byte[1]));
    }

    [Test]
    public void FixedTimeEquals_ComparesContent()
    {
        Assert.IsTrue(MemoryCrypto.FixedTimeEquals(new byte[] { 1, 2, 3 }, new byte[] { 1, 2, 3 }));
        Assert.IsFalse(MemoryCrypto.FixedTimeEquals(new byte[] { 1, 2, 3 }, new byte[] { 1, 2, 4 }));
        Assert.IsFalse(MemoryCrypto.FixedTimeEquals(new byte[] { 1, 2, 3 }, new byte[] { 1, 2 }));
        Assert.IsFalse(MemoryCrypto.FixedTimeEquals(null, new byte[0]));
        Assert.IsTrue(MemoryCrypto.FixedTimeEquals(new byte[0], new byte[0]));
    }

    [Test]
    public void RandomBytes_AreNotRepeated()
    {
        byte[] a = MemoryCrypto.RandomBytes(32), b = MemoryCrypto.RandomBytes(32);
        Assert.AreEqual(32, a.Length);
        CollectionAssert.AreNotEqual(a, b);
        Assert.IsFalse(a.All(x => x == 0));
    }

    // ---- sealed records ----------------------------------------------------------------------------------------

    [Test]
    public void Seal_ThenOpen_GivesBackTheText_AndTheHeader()
    {
        using (MemoryKeys keys = Keys())
        {
            byte[] plain = Encoding.UTF8.GetBytes("Pool bullets — never Instantiate in Update. ünïcödé 日本語");
            byte[] file = MemoryCrypto.Seal(keys, RecordType.Note, "k7m2q9x4bt", 42, plain);

            SealedHeader header;
            byte[] back = MemoryCrypto.Open(keys, file, RecordType.Note, "k7m2q9x4bt", out header);
            CollectionAssert.AreEqual(plain, back);
            Assert.AreEqual(RecordType.Note, header.Type);
            Assert.AreEqual("k7m2q9x4bt", header.RecordId);
            Assert.AreEqual(42UL, header.Revision);
            Assert.AreEqual(1U, header.KeyId);
        }
    }

    [Test]
    public void Seal_WritesTheDocumentedLayout()
    {
        using (MemoryKeys keys = Keys())
        {
            byte[] file = MemoryCrypto.Seal(keys, RecordType.Index, "index", 0x0102030405060708UL, new byte[20]);
            Assert.AreEqual("414c4d31", Hex(file.Take(4).ToArray()), "magic ALM1");
            Assert.AreEqual(1, file[4], "format version");
            Assert.AreEqual(1, file[5], "suite 1 = AES-256-CBC + HMAC-SHA256");
            Assert.AreEqual(2, file[6], "record type");
            Assert.AreEqual(0, file[7], "flags");
            Assert.AreEqual("01000000", Hex(file.Skip(8).Take(4).ToArray()), "key id, little-endian");
            Assert.AreEqual("696e6465780000000000000000000000", Hex(file.Skip(12).Take(16).ToArray()), "record id as ASCII, zero padded");
            Assert.AreEqual("0807060504030201", Hex(file.Skip(28).Take(8).ToArray()), "revision, little-endian");
            Assert.AreEqual(32, BitConverter.ToInt32(file, 52), "20 bytes of text become two AES blocks");
            Assert.AreEqual(56 + 32 + 32, file.Length, "header, ciphertext, tag");
        }
    }

    [Test]
    public void Seal_AllowsEmptyText()
    {
        using (MemoryKeys keys = Keys())
        {
            SealedHeader header;
            byte[] file = MemoryCrypto.Seal(keys, RecordType.Usage, "usage", 0, new byte[0]);
            Assert.AreEqual(MemoryCrypto.MinLength, file.Length);
            Assert.AreEqual(0, MemoryCrypto.Open(keys, file, RecordType.Usage, "usage", out header).Length);
        }
    }

    [Test]
    public void Seal_TwiceGivesDifferentFiles()
    {
        using (MemoryKeys keys = Keys())
        {
            byte[] plain = Encoding.UTF8.GetBytes("the same text");
            byte[] a = MemoryCrypto.Seal(keys, RecordType.Note, "aaaaaaaaaa", 1, plain);
            byte[] b = MemoryCrypto.Seal(keys, RecordType.Note, "aaaaaaaaaa", 1, plain);
            CollectionAssert.AreNotEqual(a, b, "a fresh random IV every time");
            CollectionAssert.AreNotEqual(a.Skip(56).Take(16).ToArray(), b.Skip(56).Take(16).ToArray(), "so the ciphertext differs too");
        }
    }

    [Test]
    public void Seal_RefusesABadRecordId()
    {
        using (MemoryKeys keys = Keys())
        {
            Assert.Throws<ArgumentException>(() => MemoryCrypto.Seal(keys, RecordType.Note, "", 1, new byte[1]));
            Assert.Throws<ArgumentException>(() => MemoryCrypto.Seal(keys, RecordType.Note, "seventeen-chars-x", 1, new byte[1]));
            Assert.Throws<ArgumentException>(() => MemoryCrypto.Seal(keys, RecordType.Note, "ünï", 1, new byte[1]));
            Assert.Throws<ArgumentException>(() => MemoryCrypto.Seal(keys, RecordType.Note, "a b", 1, new byte[1]));
        }
    }

    [Test]
    public void Open_NoticesAChangeToAnySingleByte()
    {
        using (MemoryKeys keys = Keys())
        {
            byte[] file = MemoryCrypto.Seal(keys, RecordType.Note, "k7m2q9x4bt", 3, Encoding.UTF8.GetBytes("a note that is long enough for two blocks"));
            for (int i = 0; i < file.Length; i++)
            {
                byte[] changed = (byte[])file.Clone();
                changed[i] ^= 0x01;
                SealedHeader header;
                var error = Assert.Throws<MemoryCryptoException>(() => MemoryCrypto.Open(keys, changed, RecordType.Note, "k7m2q9x4bt", out header), "byte " + i);
                Assert.AreNotEqual(CryptoProblem.None, error.Problem, "byte " + i);
            }
        }
    }

    [Test]
    public void Open_SaysWhatIsWrong()
    {
        using (MemoryKeys keys = Keys())
        using (MemoryKeys otherKeys = Keys(9))
        {
            byte[] file = MemoryCrypto.Seal(keys, RecordType.Note, "k7m2q9x4bt", 3, Encoding.UTF8.GetBytes("hello, this text needs two blocks"));
            SealedHeader h;
            Func<byte[], MemoryKeys, RecordType, string, CryptoProblem> problem = (bytes, k, type, id) =>
                Assert.Throws<MemoryCryptoException>(() => MemoryCrypto.Open(k, bytes, type, id, out h)).Problem;

            Assert.AreEqual(CryptoProblem.TooShort, problem(file.Take(50).ToArray(), keys, RecordType.Note, "k7m2q9x4bt"));
            Assert.AreEqual(CryptoProblem.TooShort, problem(new byte[0], keys, RecordType.Note, "k7m2q9x4bt"));
            Assert.AreEqual(CryptoProblem.TooShort, problem(null, keys, RecordType.Note, "k7m2q9x4bt"));

            byte[] magic = (byte[])file.Clone(); magic[0] = (byte)'X';
            Assert.AreEqual(CryptoProblem.NotAMemoryFile, problem(magic, keys, RecordType.Note, "k7m2q9x4bt"));

            byte[] version = (byte[])file.Clone(); version[4] = 2;
            Assert.AreEqual(CryptoProblem.UnsupportedFormat, problem(version, keys, RecordType.Note, "k7m2q9x4bt"));

            byte[] suite = (byte[])file.Clone(); suite[5] = 2;
            Assert.AreEqual(CryptoProblem.UnsupportedFormat, problem(suite, keys, RecordType.Note, "k7m2q9x4bt"));

            Assert.AreEqual(CryptoProblem.WrongLength, problem(file.Concat(new byte[] { 0 }).ToArray(), keys, RecordType.Note, "k7m2q9x4bt"), "one extra byte at the end");
            Assert.AreEqual(CryptoProblem.WrongLength, problem(file.Take(file.Length - 1).ToArray(), keys, RecordType.Note, "k7m2q9x4bt"), "one byte cut off");

            Assert.AreEqual(CryptoProblem.NotAuthentic, problem(file, otherKeys, RecordType.Note, "k7m2q9x4bt"), "another key");
            byte[] body = (byte[])file.Clone(); body[60] ^= 0x80;
            Assert.AreEqual(CryptoProblem.NotAuthentic, problem(body, keys, RecordType.Note, "k7m2q9x4bt"), "edited by hand");

            Assert.AreEqual(CryptoProblem.WrongRecord, problem(file, keys, RecordType.Note, "zzzzzzzzzz"), "a valid file under another note's name");
            Assert.AreEqual(CryptoProblem.WrongRecord, problem(file, keys, RecordType.Index, "k7m2q9x4bt"), "a note put in place of the index");
        }
    }

    [Test]
    public void Open_WithNoExpectedId_AcceptsAnyRecordOfThatType()
    {
        using (MemoryKeys keys = Keys())
        {
            SealedHeader header;
            byte[] file = MemoryCrypto.Seal(keys, RecordType.Note, "k7m2q9x4bt", 3, Encoding.UTF8.GetBytes("hello"));
            Assert.AreEqual("hello", Encoding.UTF8.GetString(MemoryCrypto.Open(keys, file, RecordType.Note, null, out header)));
            Assert.AreEqual("k7m2q9x4bt", header.RecordId);
        }
    }

    [Test]
    public void TryReadHeader_NeedsNoKey_AndRejectsRubbish()
    {
        using (MemoryKeys keys = Keys())
        {
            byte[] file = MemoryCrypto.Seal(keys, RecordType.Note, "k7m2q9x4bt", 9, new byte[5]);
            SealedHeader header;
            Assert.IsTrue(MemoryCrypto.TryReadHeader(file, out header));
            Assert.AreEqual("k7m2q9x4bt", header.RecordId);
            Assert.AreEqual(9UL, header.Revision);
            Assert.AreEqual(RecordType.Note, header.Type);

            Assert.IsFalse(MemoryCrypto.TryReadHeader(new byte[10], out header));
            Assert.IsFalse(MemoryCrypto.TryReadHeader(Encoding.ASCII.GetBytes(new string('x', 200)), out header));
            Assert.IsFalse(MemoryCrypto.TryReadHeader(null, out header));
        }
    }

    [Test]
    public void Open_DoesNotPutSecretsIntoItsErrorText()
    {
        using (MemoryKeys keys = Keys())
        {
            byte[] file = MemoryCrypto.Seal(keys, RecordType.Note, "k7m2q9x4bt", 3, Encoding.UTF8.GetBytes("PRIVATE-NOTE-TEXT"));
            file[70] ^= 1;
            SealedHeader header;
            string message = Assert.Throws<MemoryCryptoException>(() => MemoryCrypto.Open(keys, file, RecordType.Note, "k7m2q9x4bt", out header)).Message;
            StringAssert.DoesNotContain("PRIVATE", message);
            Assert.IsFalse(message.Any(char.IsControl), "safe to show in Unity's Console");
        }
    }
}
