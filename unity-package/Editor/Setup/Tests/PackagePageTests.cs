using NUnit.Framework;
using UnityEditor.PackageManager;
using AgenLink.Setup;

public class PackagePageTests
{
    private const string Ours = "com.hardikbasera.agenlink";
    private const string Link = "https://github.com/HardikBasera/Agen-Link.git";
    private static readonly string[] News = { "Faster chat.", "Update notices.", "One-link install.", "Fourth point." };

    private static PackagePage.Content Page(string name = Ours, PackageSource source = PackageSource.Git,
        string id = Ours + "@" + Link, bool updateButton = true, string version = "0.6.0", string[] news = null) =>
        PackagePage.Build(name, source, id, updateButton, version, news ?? News);

    [Test]
    public void PackagePage_AppearsOnlyForAgenLink()
    {
        Assert.IsNull(Page(name: "com.unity.timeline", id: "com.unity.timeline@1.8.0", source: PackageSource.Registry));
        Assert.IsNull(Page(name: null, id: null));

        PackagePage.Content page = Page();
        Assert.AreEqual("Version 0.6.0 is available", page.Heading);
        CollectionAssert.AreEqual(new[] { "Faster chat.", "Update notices.", "One-link install." }, page.News);
        CollectionAssert.AreEqual(new[] { "Click Update above to get it." }, page.Notes);
        Assert.IsNull(page.Link, "the Update button does it, so no link is needed");
    }

    [Test]
    public void PackagePage_ACopyInsideTheProjectMustBeRemovedFirst()
    {
        PackagePage.Content page = Page(source: PackageSource.Embedded, id: Ours + "@file:Packages/com.hardikbasera.agenlink");
        Assert.AreEqual("Version 0.6.0 is available", page.Heading);
        Assert.AreEqual(Link, page.Link);
        Assert.AreEqual(2, page.Notes.Length);
        StringAssert.Contains("inside this project's Packages folder", page.Notes[0]);
        StringAssert.Contains("Remove that copy first", page.Notes[0]);
        StringAssert.Contains("paste this link", page.Notes[1]);
    }

    [Test]
    public void PackagePage_FolderInstallGetsTheLink()
    {
        foreach (PackageSource source in new[] { PackageSource.Local, PackageSource.LocalTarball })
        {
            PackagePage.Content page = Page(source: source, id: Ours + "@file:D:/Agen-Link/unity-package");
            Assert.AreEqual("Version 0.6.0 is available", page.Heading, source.ToString());
            Assert.AreEqual(Link, page.Link, source.ToString());
            Assert.AreEqual(1, page.Notes.Length, source.ToString());
            StringAssert.Contains("paste this link", page.Notes[0]);
        }

        // A Unity without the Update button for links gets the same.
        PackagePage.Content old = Page(updateButton: false);
        Assert.AreEqual(Link, old.Link);
        StringAssert.Contains("paste this link", old.Notes[0]);
    }

    [Test]
    public void PackagePage_PinnedLinkSaysSo()
    {
        foreach (string pin in new[] { "v0.5.0", "0.5.0", "1a2b3c4d5e6f" })
        {
            PackagePage.Content page = Page(id: Ours + "@" + Link + "#" + pin);
            Assert.AreEqual(Link, page.Link, pin);
            StringAssert.Contains("pinned to " + pin + ", so it stays on that version", page.Notes[0], pin);
            StringAssert.Contains("paste this link", page.Notes[1], pin);
        }

        // A branch moves forward with the Update button.
        PackagePage.Content branch = Page(id: Ours + "@" + Link + "#next/0.5");
        CollectionAssert.AreEqual(new[] { "Click Update above to get it." }, branch.Notes);
    }

    [Test]
    public void PackagePage_NothingNewShowsNothing()
    {
        Assert.IsNull(Page(version: null));
        Assert.IsNull(Page(version: null, source: PackageSource.Local));
        Assert.IsNull(Page(version: null, id: Ours + "@" + Link + "#v0.5.0"));
        Assert.AreEqual(0, Page(news: new string[0]).News.Length, "no news lines is fine");
    }
}
