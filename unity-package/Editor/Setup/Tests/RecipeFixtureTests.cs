using System;
using System.IO;
using System.Text;
using NUnit.Framework;
using AgenLink.Setup;

/// <summary>
/// Keeps the install scripts under tools/test/recipes equal to what <see cref="Recipes"/> and <see cref="Installer"/>
/// write, so the clean-machine workflow (.github/workflows/installers.yml) tries the real scripts. The tests write
/// nothing; <see cref="Export"/> refreshes the files.
/// </summary>
public class RecipeFixtureTests
{
    /// <summary>How to refresh the files after a recipe changed.</summary>
    internal const string Refresh =
        "Unity -batchmode -quit -projectPath <a project that lists com.hardikbasera.agenlink under testables> -executeMethod RecipeFixtureTests.Export";

    /// <summary>Stands in for the user's home folder, so the files hold nothing of the PC they were written on.</summary>
    internal const string Home = @"C:\Users\YOU";

    internal static readonly Program[] Programs = { Program.Node, Program.Claude, Program.Codex, Program.Antigravity, Program.GitHub };

    private static string Tools
    {
        get
        {
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(Installer).Assembly);
            return package == null ? null : Path.GetFullPath(Path.Combine(package.resolvedPath, "..", "tools", "test"));
        }
    }

    internal static string FileOf(Program p) => Path.Combine(Tools, "recipes", "install-" + p.ToString().ToLowerInvariant() + ".ps1");

    /// <summary>The whole file the installer would run for <paramref name="p"/>, with this PC's folders replaced.</summary>
    internal static string Text(Program p)
    {
        string script = Installer.Wrap(Recipes.Install(p).Script).Replace("\r\n", "\n");
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return script.Replace(Installer.Root, Home + @"\AppData\Local\AgenLink").Replace(profile, Home);
    }

    [Test]
    public void Fixtures_AreWhatRecipesWrites()
    {
        if (Tools == null || !Directory.Exists(Tools)) Assert.Ignore("The repository's tools folder isn't here: the package is installed on its own.");
        foreach (Program p in Programs)
        {
            string file = FileOf(p);
            Assert.IsTrue(File.Exists(file), Path.GetFileName(file) + " is missing. Refresh the files: " + Refresh);
            Assert.AreEqual(Text(p), File.ReadAllText(file).Replace("\r\n", "\n"),
                Path.GetFileName(file) + " is not what the code writes now. Refresh the files: " + Refresh);
        }
    }

    [Test]
    public void Fixtures_HoldNothingOfThisPc()
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (Program p in Programs)
        {
            string text = Text(p);
            StringAssert.DoesNotContain(profile.ToLowerInvariant(), text.ToLowerInvariant(), p.ToString());
            StringAssert.DoesNotContain(local.ToLowerInvariant(), text.ToLowerInvariant(), p.ToString());
            StringAssert.DoesNotContain(Path.GetTempPath().TrimEnd('\\').ToLowerInvariant(), text.ToLowerInvariant(), p.ToString());
            StringAssert.DoesNotContain(@"\users\" + Environment.UserName.ToLowerInvariant() + @"\", text.ToLowerInvariant(), p.ToString());
        }
    }

    /// <summary>Writes the files again. Run in batch mode; see <see cref="Refresh"/>.</summary>
    public static void Export()
    {
        Directory.CreateDirectory(Path.Combine(Tools, "recipes"));
        foreach (Program p in Programs)
        {
            // With a byte order mark, as the installer writes its own: Windows PowerShell 5.1 needs it.
            File.WriteAllText(FileOf(p), Text(p), new UTF8Encoding(true));
            UnityEngine.Debug.Log("Agen-Link: wrote " + FileOf(p));
        }
    }
}
