using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine.UIElements;
using AgenLink.Setup;

/// <summary>
/// The setup window and the list it shows. Every lookup is a stand-in and every run folder is a throwaway one, so no test
/// looks for, installs or starts a real program.
/// </summary>
public class SetupTests
{
    private Func<Program, bool?> _savedLook;
    private Func<bool> _savedHelpers;
    private Func<Program, bool> _savedIsFound;
    private string _savedRoot, _root;
    private readonly Dictionary<Program, bool> _has = new Dictionary<Program, bool>();

    private System.Func<Program, Age> _savedAge;

    [SetUp]
    public void SetUp()
    {
        // The list must not read this PC's real version answers.
        _savedAge = SetupView.AgeOf;
        SetupView.AgeOf = p => Age.Unknown;
        _savedLook = SetupState.Look;
        _savedHelpers = SetupState.LookHelpers;
        _savedIsFound = Installer.IsFound;
        _savedRoot = Installer.Root;

        _root = Path.Combine(Path.GetTempPath(), "agenlink-setup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        Installer.Root = _root;
        _has.Clear();
        SetupState.Look = p => _has.TryGetValue(p, out bool found) ? found : false;
        SetupState.LookHelpers = () => true;
        Installer.IsFound = p => _has.TryGetValue(p, out bool found) && found;
        SetupState.Forget();
    }

    [TearDown]
    public void TearDown()
    {
        SetupView.AgeOf = _savedAge;
        // Each step on its own, so one that fails can't leave the others undone.
        try { SetupState.Look = _savedLook; SetupState.LookHelpers = _savedHelpers; SetupState.Forget(); } catch (Exception e) { UnityEngine.Debug.LogException(e); }
        try { Installer.IsFound = _savedIsFound; Installer.Root = _savedRoot; } catch (Exception e) { UnityEngine.Debug.LogException(e); }
        for (int attempt = 0; attempt < 20 && Directory.Exists(_root); attempt++)
        {
            try { Directory.Delete(_root, true); }
            catch { Thread.Sleep(100); }
        }
    }

    private static void LookEverywhere()
    {
        for (int i = 0; i < SetupState.Steps; i++) SetupState.Step();
    }

    private static string AllText(VisualElement e) => string.Join(" | ", e.Query<Label>().ToList().Select(l => l.text));

    // ----- when the window opens by itself -----

    [Test]
    public void ShouldOpen_ForANewUserReadyOrNot()
    {
        Assert.IsTrue(SetupWindow.ShouldOpen(shownBefore: false, usedBefore: false, ready: false, batch: false));
        Assert.IsTrue(SetupWindow.ShouldOpen(shownBefore: false, usedBefore: false, ready: true, batch: false));
    }

    [Test]
    public void ShouldOpen_ForAnEarlierUserOnlyWhenSomethingIsMissing()
    {
        Assert.IsTrue(SetupWindow.ShouldOpen(shownBefore: false, usedBefore: true, ready: false, batch: false));
        Assert.IsFalse(SetupWindow.ShouldOpen(shownBefore: false, usedBefore: true, ready: true, batch: false));
    }

    [Test]
    public void ShouldOpen_NeverOnceShownOrInBatchMode()
    {
        foreach (bool used in new[] { false, true })
        foreach (bool ready in new[] { false, true })
        {
            Assert.IsFalse(SetupWindow.ShouldOpen(shownBefore: true, usedBefore: used, ready: ready, batch: false));
            Assert.IsFalse(SetupWindow.ShouldOpen(shownBefore: false, usedBefore: used, ready: ready, batch: true));
        }
    }

    // ----- what counts as ready -----

    [Test]
    public void Ready_NeedsHelpersNodeAndOneAi()
    {
        Assert.IsFalse(SetupState.Known);
        Assert.IsFalse(SetupState.Ready, "nothing is known before the first look");

        _has[Program.Node] = true;
        LookEverywhere();
        Assert.IsTrue(SetupState.Known);
        Assert.IsFalse(SetupState.Ready, "no AI yet");

        _has[Program.Codex] = true;
        LookEverywhere();
        Assert.IsTrue(SetupState.Ready, "GitHub is optional");

        SetupState.LookHelpers = () => false;
        LookEverywhere();
        Assert.IsFalse(SetupState.Ready, "the helpers are needed too");
    }

    [Test]
    public void Ready_StaysUnknownWhileNodeIsStillBeingChecked()
    {
        _has[Program.Claude] = true;
        SetupState.Look = p => p == Program.Node ? (bool?)null : _has.ContainsKey(p);
        LookEverywhere();
        Assert.IsFalse(SetupState.Known);
        Assert.IsNull(SetupState.Has(Program.Node));
        Assert.AreEqual(true, SetupState.Has(Program.Claude));
    }

    [Test]
    public void PickAi_KeepsAnInstalledChoiceElseTakesTheFirstInstalled()
    {
        Assert.AreEqual("codex", SetupView.PickAi("codex", p => p == Program.Codex || p == Program.Claude));
        Assert.AreEqual("antigravity", SetupView.PickAi("claude", p => p == Program.Antigravity));
        Assert.AreEqual("claude", SetupView.PickAi("codex", p => p == Program.Claude || p == Program.Antigravity));
        Assert.AreEqual("claude", SetupView.PickAi("nonsense", p => p == Program.Claude));
    }

    // ----- the list -----

    [Test]
    public void SetupView_ShowsOneRowPerProgram()
    {
        LookEverywhere();
        var view = new SetupView(null);
        view.Refresh();

        foreach (Program p in SetupState.Programs)
        {
            VisualElement row = view.Q("row-" + p);
            Assert.IsNotNull(row, "a row for " + p);
            Recipe r = Recipes.Install(p);
            string text = AllText(row);
            StringAssert.Contains(r.Name, text);
            StringAssert.Contains(r.Size, text);
            StringAssert.Contains(r.Publisher, text);

            Button install = row.Q<Button>("install-" + p);
            Assert.IsNotNull(install, p + " is missing, so it offers Install");
            StringAssert.Contains(r.Publisher, install.tooltip);
            StringAssert.Contains(r.Size, install.tooltip);
            StringAssert.Contains(r.AsksWindows ? "Windows will ask" : "Windows won't ask", install.tooltip);
        }
        StringAssert.Contains("PATH", view.Q<Button>("install-" + Program.Claude).tooltip, "Claude's button says its folder goes on PATH");
        Assert.IsNotNull(view.Q("row-Helpers"));
        Assert.AreEqual(5, SetupState.Programs.Length);
    }

    [Test]
    public void SetupView_SaysLookingUntilTheFirstAnswer()
    {
        var view = new SetupView(null);
        view.Refresh();
        StringAssert.Contains("Looking…", AllText(view.Q("row-" + Program.Claude)));
        Assert.IsNull(view.Q<Button>("install-" + Program.Claude), "no Install button before the answer");
    }

    [Test]
    public void SetupView_FoundProgramsHaveNoInstallButtonAndStartNeedsReady()
    {
        _has[Program.Node] = true;
        LookEverywhere();
        bool started = false;
        var view = new SetupView(() => started = true);
        view.Refresh();
        Assert.IsNull(view.Q<Button>("install-" + Program.Node));
        StringAssert.Contains("Installed", AllText(view.Q("row-" + Program.Node)));
        Assert.IsFalse(view.Q<Button>("start").enabledSelf, "no AI yet");

        _has[Program.Claude] = true;
        LookEverywhere();
        view.Refresh();
        Assert.IsTrue(view.Q<Button>("start").enabledSelf);
        Assert.IsFalse(started);
    }

    [Test]
    public void SetupView_FailedInstallOffersThePage()
    {
        LookEverywhere();
        string folder = Path.Combine(_root, "setup", Program.Codex.ToString());
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "log.txt"), "Downloading\nFailed: The address gave a web page, not an install script.\n");
        File.WriteAllText(Path.Combine(folder, "exit.txt"), "1");

        var view = new SetupView(null);
        view.Refresh();
        VisualElement row = view.Q("row-" + Program.Codex);
        StringAssert.Contains("Didn't install", AllText(row));
        StringAssert.Contains("The address gave a web page", AllText(row), "the reason, in its own words");
        Button page = row.Q<Button>("page-" + Program.Codex);
        Assert.IsNotNull(page, "a failed install offers the official download page");
        StringAssert.Contains(Recipes.Install(Program.Codex).Page, page.tooltip);
        Assert.IsNotNull(row.Q<Button>("install-" + Program.Codex), "and a way to try again");
        Assert.IsNotNull(row.Q<Button>("details-" + Program.Codex));
    }

    [Test]
    public void SetupView_SaysWhenAnInstalledAiHasAnUpdate()
    {
        System.Func<Program, Age> ageOf = SetupView.AgeOf;
        try
        {
            _has[Program.Claude] = true;
            _has[Program.Codex] = true;
            LookEverywhere();
            SetupView.AgeOf = p => p == Program.Claude ? Age.Slightly : Age.Current;
            var view = new SetupView(null);
            view.Refresh();
            StringAssert.Contains("Update available", AllText(view.Q("row-" + Program.Claude)));
            StringAssert.DoesNotContain("Update available", AllText(view.Q("row-" + Program.Codex)));

            Assert.AreEqual("Update available", UpdateCard.Label(Age.Clearly));
            Assert.AreEqual("Update available", UpdateCard.Label(Age.Slightly));
            Assert.IsNull(UpdateCard.Label(Age.Current));
            Assert.IsNull(UpdateCard.Label(Age.Unknown));
        }
        finally { SetupView.AgeOf = ageOf; }
    }

    [Test]
    public void SetupView_HelpersRowSaysReadyOnce()
    {
        LookEverywhere();
        var view = new SetupView(null);
        view.Refresh();
        string text = AllText(view.Q("row-Helpers"));
        Assert.AreEqual(1, text.Split(new[] { "Ready" }, StringSplitOptions.None).Length - 1, text);
    }

    [Test]
    public void SetupView_OpenedRightAfterAnInstallLooksBeforeSayingItFailed()
    {
        LookEverywhere();   // Claude not found: the answer from before the install
        string folder = Path.Combine(_root, "setup", Program.Claude.ToString());
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "exit.txt"), "0");
        _has[Program.Claude] = true;   // the install put it there, and nothing has looked since

        var view = new SetupView(null);
        view.Refresh();
        string text = AllText(view.Q("row-" + Program.Claude));
        StringAssert.DoesNotContain("Didn't install", text);
        StringAssert.Contains("Looking…", text, "the answer may be from before the install");

        LookEverywhere();
        view.Refresh();
        StringAssert.Contains("Installed", AllText(view.Q("row-" + Program.Claude)));
    }

    [Test]
    public void SetupView_SaysStoppingWhileARunIsBeingEnded()
    {
        LookEverywhere();
        Func<int, int?> savedKill = Installer.KillTree;
        TimeSpan savedPatience = Installer.StopPatience;
        System.Diagnostics.Process sleeper = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = "-NoProfile -Command Start-Sleep -Seconds 30",
            UseShellExecute = false,
            CreateNoWindow = true,
        });
        try
        {
            string folder = Path.Combine(_root, "setup", Program.Claude.ToString());
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "pid.txt"), sleeper.Id + " " + sleeper.StartTime.ToUniversalTime().Ticks);
            Installer.KillTree = id => null;   // the stop doesn't get through
            Installer.StopPatience = TimeSpan.FromMinutes(5);
            var view = new SetupView(null);

            Installer.Stop(Program.Claude);
            view.Refresh();
            VisualElement row = view.Q("row-" + Program.Claude);
            StringAssert.Contains("Stopping…", AllText(row));
            StringAssert.DoesNotContain("Didn't install", AllText(row));
            Assert.IsNull(row.Q<Button>("stop-" + Program.Claude), "it is being stopped already");

            Installer.StopPatience = TimeSpan.Zero;
            view.Refresh();
            StringAssert.Contains("couldn't stop this install", AllText(view.Q("row-" + Program.Claude)));
        }
        finally
        {
            Installer.KillTree = savedKill;
            Installer.StopPatience = savedPatience;
            try { if (!sleeper.HasExited) sleeper.Kill(); } catch { /* already gone */ }
            sleeper.Dispose();
        }
    }

    [Test]
    public void SetupView_RefreshLooksForNoProgram()
    {
        // Every program has a run that ended with 0, as after installs through the window. Run folders stay for good.
        LookEverywhere();
        foreach (Program p in SetupState.Programs)
        {
            string folder = Path.Combine(_root, "setup", p.ToString());
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "log.txt"), "done\n");
            File.WriteAllText(Path.Combine(folder, "exit.txt"), "0");
        }
        int looks = 0;
        Installer.IsFound = p => { looks++; return false; };

        var view = new SetupView(null);   // the constructor refreshes too
        view.Refresh();
        view.Refresh();

        Assert.AreEqual(0, looks, "an open list only reads the run folders; lookups are SetupState's, one per tick");
        // A list that opens on a finished run waits for one fresh answer before it says the run failed.
        LookEverywhere();
        view.Refresh();
        Assert.AreEqual(0, looks);
        VisualElement row = view.Q("row-" + Program.Codex);
        StringAssert.Contains("Didn't install", AllText(row), "ended with 0, but the last look didn't find it");
        StringAssert.Contains("can't find ChatGPT (Codex)", AllText(row));
    }

    [Test]
    public void SetupView_ARunThatJustEndedSaysLookingUntilTheNextLook()
    {
        LookEverywhere();   // Claude not found yet
        System.Diagnostics.Process sleeper = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = "-NoProfile -Command Start-Sleep -Seconds 30",
            UseShellExecute = false,
            CreateNoWindow = true,
        });
        try
        {
            string folder = Path.Combine(_root, "setup", Program.Claude.ToString());
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "pid.txt"), sleeper.Id + " " + sleeper.StartTime.ToUniversalTime().Ticks);
            var view = new SetupView(null);
            view.Refresh();
            StringAssert.Contains("Installing…", AllText(view.Q("row-" + Program.Claude)));

            sleeper.Kill();
            sleeper.WaitForExit(5000);
            File.WriteAllText(Path.Combine(folder, "exit.txt"), "0");
            _has[Program.Claude] = true;
            view.Refresh();
            string text = AllText(view.Q("row-" + Program.Claude));
            StringAssert.Contains("Looking…", text, "the answer from before the install is old");
            StringAssert.DoesNotContain("Didn't install", text);

            LookEverywhere();
            view.Refresh();
            StringAssert.Contains("Installed", AllText(view.Q("row-" + Program.Claude)));
        }
        finally
        {
            try { if (!sleeper.HasExited) sleeper.Kill(); } catch { /* already gone */ }
            sleeper.Dispose();
        }
    }

    [Test]
    public void SetupView_ARunningInstallShowsTimeDetailsAndStop()
    {
        LookEverywhere();
        System.Diagnostics.Process sleeper = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = "-NoProfile -Command Start-Sleep -Seconds 30",
            UseShellExecute = false,
            CreateNoWindow = true,
        });
        try
        {
            string folder = Path.Combine(_root, "setup", Program.Claude.ToString());
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "pid.txt"), sleeper.Id + " " + sleeper.StartTime.ToUniversalTime().Ticks);

            var view = new SetupView(null);
            view.Refresh();
            VisualElement row = view.Q("row-" + Program.Claude);
            StringAssert.Contains("Installing… 0:0", AllText(row));
            Assert.IsNotNull(row.Q<Button>("details-" + Program.Claude));
            Assert.IsNotNull(row.Q<Button>("stop-" + Program.Claude));
            Assert.IsNotNull(view.Q<Button>("install-" + Program.Codex), "other buttons stay usable");
        }
        finally
        {
            try { if (!sleeper.HasExited) sleeper.Kill(); } catch { /* already gone */ }
            sleeper.Dispose();
        }
    }
}
