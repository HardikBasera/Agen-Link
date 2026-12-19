using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine.UIElements;
using AgenLink.Setup;

/// <summary>
/// The package's own files must be found in both layouts: added from a folder (the package is unity-package itself)
/// and added from the git link (the package is the whole repository, with unity-package inside it).
/// </summary>
public class PackageFilesTests
{
    [Test]
    public void SubFolder_IsUnityPackageOnlyForTheLinkLayout()
    {
        string root = Path.Combine(Path.GetTempPath(), "AgenLinkPackageFiles-" + System.Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "link", "unity-package", "Editor"));
            Directory.CreateDirectory(Path.Combine(root, "folder", "Editor"));
            Assert.AreEqual("unity-package", PackageFiles.SubFolder(Path.Combine(root, "link")));
            Assert.AreEqual("", PackageFiles.SubFolder(Path.Combine(root, "folder")));
            Assert.AreEqual("", PackageFiles.SubFolder(null));
        }
        finally { Directory.Delete(root, true); }
    }

    [Test]
    public void TheStyleSheetHelpersAndTemplateAreFoundInThisInstall()
    {
        Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<StyleSheet>(PackageFiles.Asset("Editor/Chat/ChatView.uss")), "the style sheet of the chat and the setup window");
        Assert.IsNotNull(PackageFiles.Folder, "the package's folder");
        Assert.IsTrue(File.Exists(Path.Combine(PackageFiles.Folder, "Helpers~", "pty-host", "chat.js")), "the shipped helpers");
        Assert.IsTrue(File.Exists(Path.Combine(PackageFiles.Folder, "templates", "unity.gitignore")), "the .gitignore template");
    }
}
