using System;
using System.Linq;
using System.Text;
using AgenLink.UserMemory;
using NUnit.Framework;

/// <summary>
/// Wrapping the master key with the Windows account (DPAPI). These tests call Windows itself; they change nothing on
/// the PC, because a wrapped key is only a block of bytes that is thrown away afterwards.
/// </summary>
public class KeyProtectorTests
{
    private static bool OnWindows { get { return Environment.OSVersion.Platform == PlatformID.Win32NT; } }

    private static string Hex(byte[] b) { return BitConverter.ToString(b).Replace("-", "").ToLowerInvariant(); }

    [Test]
    public void ForThisSystem_IsTheWindowsOne_OnWindows()
    {
        IKeyProtector protector = KeyProtector.ForThisSystem();
        Assert.AreEqual(OnWindows, protector.Available);
        Assert.AreEqual(OnWindows ? "dpapi" : "none", protector.Name);
    }

    [Test]
    public void Dpapi_WrapsAndUnwraps()
    {
        if (!OnWindows) Assert.Ignore("Windows only");
        var protector = new DpapiKeyProtector();
        byte[] key = MemoryCrypto.RandomBytes(32);

        byte[] wrapped = protector.Protect(key);
        Assert.Greater(wrapped.Length, key.Length);
        StringAssert.StartsWith("01000000d08c9ddf0115d1118c7a00c04fc297eb", Hex(wrapped), "a block made by Windows data protection");
        Assert.AreEqual(-1, Hex(wrapped).IndexOf(Hex(key), StringComparison.Ordinal), "the key itself is not inside");
        CollectionAssert.AreEqual(key, protector.Unprotect(wrapped));
    }

    [Test]
    public void Dpapi_GivesADifferentBlockEachTime()
    {
        if (!OnWindows) Assert.Ignore("Windows only");
        var protector = new DpapiKeyProtector();
        byte[] key = MemoryCrypto.RandomBytes(32);
        CollectionAssert.AreNotEqual(protector.Protect(key), protector.Protect(key));
    }

    [Test]
    public void Dpapi_RefusesAChangedBlock()
    {
        if (!OnWindows) Assert.Ignore("Windows only");
        var protector = new DpapiKeyProtector();
        byte[] wrapped = protector.Protect(MemoryCrypto.RandomBytes(32));
        wrapped[wrapped.Length - 5] ^= 0x10;
        var error = Assert.Throws<KeyProtectorException>(() => protector.Unprotect(wrapped));
        Assert.IsFalse(error.Message.Any(char.IsControl), "Windows pads its messages; Unity's Console would cut the text at the first NUL");
    }

    [Test]
    public void Dpapi_RefusesRubbish()
    {
        if (!OnWindows) Assert.Ignore("Windows only");
        var protector = new DpapiKeyProtector();
        Assert.Throws<KeyProtectorException>(() => protector.Unprotect(Encoding.ASCII.GetBytes("this was never a wrapped key at all, just some text")));
        Assert.Throws<KeyProtectorException>(() => protector.Unprotect(new byte[0]));
        Assert.Throws<KeyProtectorException>(() => protector.Unprotect(null));
        Assert.Throws<KeyProtectorException>(() => protector.Protect(null));
        Assert.Throws<KeyProtectorException>(() => protector.Protect(new byte[0]));
    }

    [Test]
    public void Dpapi_IsTiedToAgenLinksOwnLabel()
    {
        if (!OnWindows) Assert.Ignore("Windows only");
        byte[] key = MemoryCrypto.RandomBytes(32);
        byte[] byAnotherProgram = new DpapiKeyProtector(Encoding.ASCII.GetBytes("some.other.app")).Protect(key);
        Assert.Throws<KeyProtectorException>(() => new DpapiKeyProtector().Unprotect(byAnotherProgram),
            "a block wrapped under another label is not ours");
    }

    [Test]
    public void Unavailable_SaysSoInPlainWords()
    {
        var none = new UnavailableKeyProtector();
        Assert.IsFalse(none.Available);
        StringAssert.Contains("Windows", Assert.Throws<KeyProtectorException>(() => none.Protect(new byte[32])).Message);
        Assert.Throws<KeyProtectorException>(() => none.Unprotect(new byte[32]));
    }
}
