using System.IO;
using AgenLink.Handover;
using NUnit.Framework;

/// <summary>What holds for all three programs. Their files are tested in a class of their own each.</summary>
public class AiSessionsTests
{
    private static readonly string[] Ais = { "claude", "codex", "antigravity" };
    private SessionLab _lab;

    [SetUp]
    public void Make() => _lab = new SessionLab();

    [TearDown]
    public void Remove() => _lab.Dispose();

    [Test]
    public void AnUnknownAi_HasNoReader()
    {
        Assert.IsNull(AiSessions.For("other", _lab.Home));
        foreach (string ai in Ais) Assert.IsNotNull(AiSessions.For(ai, _lab.Home), ai);
    }

    [Test]
    public void NeverUsed_IsEmptyAndNotUnreadable()
    {
        foreach (string ai in Ais)
        {
            bool unreadable;
            Assert.AreEqual(0, AiSessions.For(ai, _lab.Home).Find(_lab.Project("Game"), _lab.At(0), _lab.At(60), out unreadable).Count, ai);
            Assert.IsFalse(unreadable, ai);
        }
    }

    [Test]
    public void NothingEverThrows()
    {
        // A file where a folder should be, and folders that are none.
        File.WriteAllText(Path.Combine(_lab.Home, ".claude"), "x");
        File.WriteAllText(Path.Combine(_lab.Home, ".codex"), "x");
        File.WriteAllText(Path.Combine(_lab.Home, ".gemini"), "x");
        foreach (string ai in Ais)
            foreach (string folder in new[] { _lab.Project("Game"), "", null, "relative", "C:\\a\0b" })
            {
                bool unreadable;
                Assert.AreEqual(0, AiSessions.For(ai, _lab.Home).Find(folder, _lab.At(0), _lab.At(60), out unreadable).Count, ai + " " + folder);
            }
    }
}
