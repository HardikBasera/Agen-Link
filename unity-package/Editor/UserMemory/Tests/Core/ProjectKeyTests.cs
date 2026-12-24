using System;
using System.IO;
using AgenLink.UserMemory;
using NUnit.Framework;

/// <summary>
/// The short name a project gets in the memory. The Node helper works out the same name from the same folder,
/// so the fixed values here must never change.
/// </summary>
public class ProjectKeyTests
{
    [TestCase("D:\\UnityProjects\\My Game\\", ExpectedResult = "d:/unityprojects/my game")]
    [TestCase("d:/UnityProjects/My Game", ExpectedResult = "d:/unityprojects/my game")]
    [TestCase("D:/UnityProjects/My Game/", ExpectedResult = "d:/unityprojects/my game")]
    [TestCase("C:\\Users\\Zo\u00eb\\Projects\\Spiel", ExpectedResult = "c:/users/zo\u00eb/projects/spiel")]
    [TestCase("D:\\Anti\\Agen-Link-memory-test\\unity\\dev-6000", ExpectedResult = "d:/anti/agen-link-memory-test/unity/dev-6000")]
    public string Normalize_FixedValues(string path)
    {
        return ProjectKey.Normalize(path);
    }

    [TestCase("D:\\UnityProjects\\My Game\\", ExpectedResult = "fb57711293e4d5d1")]
    [TestCase("d:/UnityProjects/My Game", ExpectedResult = "fb57711293e4d5d1")]
    [TestCase("C:\\Users\\Zo\u00eb\\Projects\\Spiel", ExpectedResult = "e73a272bbbd19504")]
    [TestCase("D:\\Anti\\Agen-Link-memory-test\\unity\\dev-6000", ExpectedResult = "1d3f9f01fcca771e")]
    public string Of_FixedValues(string folder)
    {
        return ProjectKey.Of(folder);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public void NormalizeAndOf_NothingGivesEmpty(string path)
    {
        Assert.AreEqual("", ProjectKey.Normalize(path), "No folder gives no path.");
        Assert.AreEqual("", ProjectKey.Of(path), "No folder gives no key.");
    }

    [Test]
    public void Normalize_LowersOnlyAsciiLetters()
    {
        Assert.AreEqual("c:/\u00C9cole/\u00C4b\u0130z", ProjectKey.Normalize("C:\\\u00C9COLE\\\u00C4B\u0130Z"),
            "Only A to Z are lowered, so JavaScript and C# always agree on other letters.");
    }

    [Test]
    public void Normalize_ResolvesDotsInThePath()
    {
        Assert.AreEqual("d:/projects/game", ProjectKey.Normalize("D:\\Projects\\Other\\..\\Game"), "Two dots go one folder up.");
        Assert.AreEqual("d:/projects/game", ProjectKey.Normalize("D:/Projects/./Game/Assets/.."), "One dot is the same folder.");
        Assert.AreEqual(ProjectKey.Of("D:\\Projects\\Game"), ProjectKey.Of("D:\\Projects\\Other\\..\\Game\\"), "The same folder gives the same key.");
    }

    [Test]
    public void Normalize_MakesARelativePathFull()
    {
        string here = Directory.GetCurrentDirectory();
        string expected = ProjectKey.Normalize(Path.Combine(here, "Some", "Folder"));
        Assert.AreEqual(expected, ProjectKey.Normalize("Some/Folder"), "A relative path counts from the current folder.");
        Assert.AreEqual(expected, ProjectKey.Normalize("Some\\Other\\..\\Folder\\"), "Dots are resolved in a relative path too.");
        StringAssert.EndsWith("/some/folder", expected);
        StringAssert.DoesNotContain("\\", expected, "Only forward slashes are left.");
        Assert.AreEqual(ProjectKey.Normalize(here), ProjectKey.Normalize("."), "One dot is the current folder.");
    }

    [Test]
    public void Normalize_KeepsADriveRootUsable()
    {
        Assert.AreEqual("d:", ProjectKey.Normalize("D:\\"), "The slash at the end goes, also for a drive.");
        Assert.AreEqual(16, ProjectKey.Of("D:\\").Length);
    }

    [Test]
    public void Normalize_DoesNotThrowOnAStrangePath()
    {
        Assert.DoesNotThrow(() => ProjectKey.Normalize("D:\\bad|name<>\\x"), "A path Windows refuses must not stop the memory.");
        Assert.DoesNotThrow(() => ProjectKey.Of("D:\\bad|name<>\\x"));
        Assert.DoesNotThrow(() => ProjectKey.Of("::::"));
    }

    [Test]
    public void Of_IsSixteenLowerHexCharactersAndStable()
    {
        string key = ProjectKey.Of("D:\\Projects\\Game");
        Assert.AreEqual(16, key.Length, "The key is 16 characters.");
        foreach (char c in key)
            Assert.IsTrue((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'), "The key is lower-case hex.");
        Assert.AreEqual(key, ProjectKey.Of("d:/projects/GAME/"), "Case and slashes do not change the key.");
        Assert.AreNotEqual(key, ProjectKey.Of("D:\\Projects\\Game2"), "Another folder gives another key.");
    }
}
