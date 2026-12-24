using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using AgenLink;
using AgenLink.UserMemory;
using NUnit.Framework;
using UnityEngine.UIElements;

/// <summary>
/// The Memory tab, built against a store in a temporary folder with a stand-in key protector. The view gets ports that
/// run everything at once and answer the dialogs, so no test reads or changes the real memory, the real settings or
/// the clipboard of this PC, and no window is opened.
/// </summary>
public class MemoryViewTests
{
    private sealed class StandInProtector : IKeyProtector
    {
        public string Name { get { return "test"; } }
        public bool Available { get { return true; } }

        public byte[] Protect(byte[] key)
        {
            var wrapped = new byte[key.Length + 1];
            wrapped[0] = 0x5A;
            for (int i = 0; i < key.Length; i++) wrapped[i + 1] = (byte)(key[i] ^ 0x5A);
            return wrapped;
        }

        public byte[] Unprotect(byte[] wrapped)
        {
            var key = new byte[wrapped.Length - 1];
            for (int i = 0; i < key.Length; i++) key[i] = (byte)(wrapped[i + 1] ^ 0x5A);
            return key;
        }
    }

    private string _root, _folder;
    private MemoryStore _store;
    private DateTime _now;
    private bool _on, _yes;
    private string _mode, _problem, _file, _exportFolder, _pass, _copied;
    private MemoryProject _project;
    private DateTime? _lastBackup;
    private int _storeAsked, _settingsOpened;
    private List<string> _asked, _told;

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(Path.GetTempPath(), "agenlink-memory-view-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _folder = Path.Combine(_root, "memory");
        _now = new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc);
        _store = new MemoryStore(_folder, new StandInProtector(), () => _now);
        _on = true;
        _yes = true;
        _mode = "learn";
        _problem = null;
        _file = _exportFolder = _pass = _copied = null;
        _project = new MemoryProject { Folder = Path.Combine(_root, "project"), Key = "0123456789abcdef", Label = "Castle", UnityVersion = "6000.3.25f1", UnityMajor = "6000", Pipeline = "urp", Platform = "pc" };
        _lastBackup = null;
        _storeAsked = _settingsOpened = 0;
        _asked = new List<string>();
        _told = new List<string>();
    }

    [TearDown]
    public void TearDown()
    {
        if (_store != null) _store.Dispose();
        try { Directory.Delete(_root, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private MemoryView View()
    {
        var ports = new MemoryPorts();
        ports.SwitchedOn = () => _on;
        ports.Store = () => { _storeAsked++; return _store; };
        ports.Problem = () => _problem;
        ports.Mode = () => _mode;
        ports.SetMode = mode => _mode = mode;
        ports.Project = () => _project;
        ports.AppData = () => _root;
        ports.Now = () => _now;
        ports.LastBackup = () => _lastBackup;
        ports.SetLastBackup = when => _lastBackup = when;
        ports.Confirm = (title, message, yes, no) => { _asked.Add(title); return _yes; };
        ports.Tell = (title, message) => _told.Add(message);
        ports.SaveFile = (title, name) => _file;
        ports.OpenFile = title => _file;
        ports.PickFolder = title => _exportFolder;
        ports.AskPassphrase = (twice, limits) => _pass;
        ports.Copy = text => _copied = text;
        ports.OpenSettings = () => _settingsOpened++;
        return new MemoryView(ports);
    }

    private Note Add(string title, string body = "Use the small font.", string status = null, string type = null)
    {
        Note note = MemoryListModel.NewNote(_project.Key, _project.Label, _project.UnityVersion);
        note.Title = title;
        note.Body = body;
        if (status != null) note.Status = status;
        if (type != null) note.Type = type;
        return _store.Save(note, "user");
    }

    private static string TextOf(VisualElement root, string name)
    {
        var label = root.Q<Label>(name);
        return label == null ? null : label.text;
    }

    private static List<string> Texts(VisualElement root)
    {
        var texts = new List<string>();
        root.Query<Label>().ForEach(label => texts.Add(label.text));
        return texts;
    }

    private static bool Has(VisualElement root, string name)
    {
        return root.Q<VisualElement>(name) != null;
    }

    /// <summary>The screen of the given state says every line the model gives it and offers every button.</summary>
    private static void AssertScreen(MemoryView view, MemoryScreen expected)
    {
        Assert.AreEqual(expected, MemoryListModel.ScreenOf(view.Snapshot), "the screen of this state");
        MemoryScreenText text = MemoryListModel.ScreenText(view.Snapshot);
        List<string> shown = Texts(view);
        if (text.Title.Length > 0) Assert.AreEqual(text.Title, TextOf(view, "screen-title"), "the title of the screen");
        foreach (string line in text.Lines) CollectionAssert.Contains(shown, line, "a line of the screen is missing");
        foreach (string action in text.Buttons) Assert.IsTrue(Has(view, "do-" + action), "the screen has no button for: " + action);
    }

    // ---- the list ---------------------------------------------------------------------------------------------------

    [Test]
    public void List_ShowsTheNotesOfTheStore()
    {
        Note first = Add("Use tabs in shaders");
        Add("Name prefabs after their room");
        Add("Check the light bake", "It was wrong twice.", NoteStatus.Candidate, NoteTypes.Mistake);
        MemoryView view = View();

        view.Activate();

        Assert.AreEqual(3, view.Rows.Count, "every note of the store is listed");
        Assert.IsTrue(Has(view, "row-" + first.Id), "a note has no row");
        CollectionAssert.Contains(Texts(view), "Use tabs in shaders", "the row shows the note's title");
        List<MemoryChip> chips = MemoryListModel.Chips(MemoryListModel.Counts(view.Snapshot), view.Snapshot.Limits);
        foreach (MemoryChip chip in chips)
            Assert.AreEqual(chip.Label, view.Q<Button>("chip-" + chip.Filter).Q<Label>().text, "the chip shows the model's label");
    }

    [Test]
    public void List_FollowsTheChipAndTheSearch()
    {
        Add("Use tabs in shaders");
        Note mistake = Add("Check the light bake", "It was wrong twice.", null, NoteTypes.Mistake);
        MemoryView view = View();
        view.Activate();

        view.SetFilter(MemoryFilter.Mistakes);
        Assert.AreEqual(1, view.Rows.Count, "only the mistakes are listed");
        Assert.AreEqual(mistake.Id, view.Rows[0].Id);

        view.SetFilter(MemoryFilter.All);
        view.SetQuery("zzzqqq");
        Assert.AreEqual(0, view.Rows.Count, "nothing matches these words");
        Assert.AreEqual(MemoryListModel.EmptyListText(MemoryFilter.All, "zzzqqq"), TextOf(view, "list-empty"));
    }

    [Test]
    public void List_UpAndDownMoveTheMarkAndEnterOpensIt()
    {
        Add("Use tabs in shaders");
        Add("Name prefabs after their room");
        MemoryView view = View();
        view.Activate();

        view.MoveCursor(1);
        Assert.AreEqual(view.Rows[0].Id, view.CursorId, "Down marks the first note");
        view.MoveCursor(1);
        Assert.AreEqual(view.Rows[1].Id, view.CursorId, "Down again marks the next note");
        view.MoveCursor(-1);
        Assert.AreEqual(view.Rows[0].Id, view.CursorId, "Up goes back");
        view.Open(view.CursorId);
        Assert.AreEqual(view.Rows[0].Id, view.OpenId, "the marked note is opened");
    }

    // ---- the note pane ----------------------------------------------------------------------------------------------

    [Test]
    public void Detail_ShowsTheOpenNoteAndItsButtons()
    {
        Note note = Add("Use tabs in shaders", "Four wide. Never spaces.");
        MemoryView view = View();
        view.Activate();

        view.Open(note.Id);

        Assert.AreEqual("Use tabs in shaders", TextOf(view, "note-title"));
        Assert.AreEqual("Four wide. Never spaces.", TextOf(view, "note-body"));
        MemoryDetail expected = MemoryListModel.Detail(_store.Read(note.Id), view.Snapshot, _now);
        Assert.AreEqual(expected.Meta, TextOf(view, "note-meta"), "the line under the title");
        foreach (string action in expected.Actions) Assert.IsTrue(Has(view, "do-" + action), "the note has no button for: " + action);
        Assert.IsTrue(Has(view, "do-" + MemoryActions.Edit) && Has(view, "do-" + MemoryActions.Copy));
    }

    [Test]
    public void Detail_CopyPutsTheNoteOnTheClipboardPort()
    {
        Note note = Add("Use tabs in shaders", "Four wide.");
        MemoryView view = View();
        view.Activate();
        view.Open(note.Id);

        view.Do(MemoryActions.Copy);

        Assert.AreEqual(MemoryListModel.CopyText(_store.Read(note.Id)), _copied);
        Assert.AreEqual(MemoryTexts.CopiedDone, view.StatusText);
    }

    [Test]
    public void Detail_PinLooksRightArchiveAndRestoreChangeTheNote()
    {
        Note note = Add("Check the light bake", "It was wrong twice.", NoteStatus.Candidate);
        MemoryView view = View();
        view.Activate();
        view.Open(note.Id);

        view.Do(MemoryActions.LooksRight);
        Note read = _store.Read(note.Id);
        Assert.AreEqual(NoteStatus.Active, read.Status, "Looks right makes the note a confirmed one");
        Assert.IsNotNull(read.Confirmed, "the day it was confirmed is kept");

        view.Do(MemoryActions.Pin);
        Assert.IsTrue(_store.Read(note.Id).Pinned, "Pin pins the note");
        Assert.IsTrue(Has(view, "do-" + MemoryActions.Unpin), "a pinned note offers Unpin");
        view.Do(MemoryActions.Unpin);
        Assert.IsFalse(_store.Read(note.Id).Pinned, "Unpin takes the pin away");

        view.Do(MemoryActions.Archive);
        Assert.AreEqual(NoteStatus.Archived, _store.Read(note.Id).Status);
        view.Do(MemoryActions.Restore);
        Assert.AreEqual(NoteStatus.Active, _store.Read(note.Id).Status);
    }

    [Test]
    public void Delete_AsksOnceAndMovesTheNoteToTheTrash()
    {
        Note note = Add("Use tabs in shaders");
        MemoryView view = View();
        view.Activate();
        view.Open(note.Id);

        _yes = false;
        view.Do(MemoryActions.Delete);
        Assert.AreEqual(1, _asked.Count, "the tab asks before it deletes");
        Assert.IsNotNull(_store.Read(note.Id), "No keeps the note");

        _yes = true;
        view.Do(MemoryActions.Delete);
        Assert.AreEqual(2, _asked.Count, "one question for one delete");
        Assert.IsNull(_store.Read(note.Id), "the note left the list");
        Assert.AreEqual(1, _store.Trash().Count, "the note is in the trash");
        Assert.IsNull(view.OpenId, "the pane of a deleted note closes");

        view.SetFilter(MemoryFilter.Trash);
        Assert.AreEqual(1, view.Rows.Count, "the Trash chip lists it");
        view.Open(note.Id, true);
        Assert.IsTrue(Has(view, "do-" + MemoryActions.RestoreFromTrash) && Has(view, "do-" + MemoryActions.DeleteForever));
        view.Do(MemoryActions.RestoreFromTrash);
        Assert.IsNotNull(_store.Read(note.Id), "Restore brings the note back");

        view.SetFilter(MemoryFilter.All);
        view.Open(note.Id);
        view.Do(MemoryActions.Delete);
        view.SetFilter(MemoryFilter.Trash);
        view.Open(note.Id, true);
        view.Do(MemoryActions.DeleteForever);
        Assert.AreEqual(0, _store.Trash().Count, "Delete forever empties it from the trash");
    }

    // ---- editing ----------------------------------------------------------------------------------------------------

    [Test]
    public void Edit_RoundTripChangesTheNoteAndKeepsTheOldVersion()
    {
        Note note = Add("Use tabs in shaders", "Four wide.");
        MemoryView view = View();
        view.Activate();
        view.Open(note.Id);

        view.Do(MemoryActions.Edit);
        Assert.IsTrue(view.Editing, "the form is open");
        Assert.AreEqual("Use tabs in shaders", view.Q<TextField>("f-title").value, "the form starts with the note");
        view.FillForm(new MemoryEdit { Title = "Use tabs in every shader", When = "When writing a shader", Body = "Four wide. Never spaces.", Type = NoteTypes.Style, Tags = "shader, style", Triggers = "", AppliesTo = "" });
        view.Do(MemoryActions.Save);

        Assert.IsFalse(view.Editing, "the form closes after saving");
        Assert.AreEqual(MemoryTexts.Saved, view.StatusText);
        Note read = _store.Read(note.Id);
        Assert.AreEqual("Use tabs in every shader", read.Title);
        Assert.AreEqual("Four wide. Never spaces.", read.Body);
        Assert.AreEqual(NoteTypes.Style, read.Type);
        Assert.AreEqual(2, read.Tags.Count, "both tags are kept");
        Assert.AreEqual("Use tabs in every shader", TextOf(view, "note-title"), "the pane shows the saved note");
        Assert.AreEqual(1, _store.History(note.Id).Count, "the wording before the change is kept as an earlier version");
    }

    [Test]
    public void Edit_ANewNoteIsSavedAsTypedByTheUser()
    {
        MemoryView view = View();
        view.Activate();
        AssertScreen(view, MemoryScreen.Empty);

        view.Do(MemoryActions.New);
        Assert.IsTrue(view.Editing, "New note opens the form");
        view.FillForm(new MemoryEdit { Title = "Name prefabs after their room", When = "", Body = "Kitchen_Table, not Table_3.", Type = NoteTypes.Workflow, Tags = "", Triggers = "", AppliesTo = "" });
        view.Do(MemoryActions.Save);

        Assert.IsFalse(view.Editing);
        Assert.AreEqual(1, _store.Entries().Count, "the note is in the store");
        Note read = _store.Read(_store.Entries()[0].Id);
        Assert.AreEqual(NoteSource.Manual, read.Source, "a note typed here is marked as typed by the user");
        Assert.AreEqual(NoteStatus.Active, read.Status);
        Assert.AreEqual("Name prefabs after their room", read.Title);
    }

    [Test]
    public void Edit_ARefusedNoteStaysInTheFormWithTheReason()
    {
        MemoryView view = View();
        view.Activate();
        view.Do(MemoryActions.New);
        var edit = new MemoryEdit { Title = "Too long", When = "", Body = new string('x', NoteRules.MaxBody + 10), Type = NoteTypes.Plain, Tags = "", Triggers = "", AppliesTo = "" };
        view.FillForm(edit);

        view.Do(MemoryActions.Save);

        Assert.IsTrue(view.Editing, "the form stays open");
        MemoryEditResult refused = MemoryListModel.Prepare(MemoryListModel.NewNote(_project.Key, _project.Label, _project.UnityVersion), edit);
        Assert.IsFalse(refused.Ok, "a note text over the limit is refused");
        Assert.AreEqual(refused.Problem, TextOf(view, "form-problem"), "the form says what is wrong");
        Assert.AreEqual(0, _store.Entries().Count, "nothing was saved");

        view.Do(MemoryActions.Cancel);
        Assert.IsFalse(view.Editing, "Cancel closes the form");
    }

    [Test]
    public void Edit_AChangeMadeMeanwhileKeepsTheTypedTextAndSaysSo()
    {
        Note note = Add("Use tabs in shaders", "Four wide.");
        MemoryView view = View();
        view.Activate();
        view.Open(note.Id);
        view.Do(MemoryActions.Edit);
        view.FillForm(new MemoryEdit { Title = "Typed by the user", When = "", Body = "Four wide.", Type = NoteTypes.Plain, Tags = "", Triggers = "", AppliesTo = "" });

        Note other = _store.Read(note.Id);
        other.Body = "Changed by someone else.";
        _store.Save(other, "ai", other.Rev);
        view.Do(MemoryActions.Save);

        Assert.IsTrue(view.Editing, "the form stays open");
        Assert.AreEqual(MemoryTexts.Conflict, TextOf(view, "form-problem"));
        Assert.AreEqual("Typed by the user", view.Q<TextField>("f-title").value, "what was typed is still there");
        Assert.AreEqual("Changed by someone else.", _store.Read(note.Id).Body, "the other change was not overwritten");

        view.Do(MemoryActions.Save);
        Assert.IsFalse(view.Editing, "saving again works");
        Assert.AreEqual("Typed by the user", _store.Read(note.Id).Title);
    }

    // ---- the screens ------------------------------------------------------------------------------------------------

    [Test]
    public void Screen_SwitchedOffNeverTouchesTheStore()
    {
        _on = false;
        MemoryView view = View();

        view.Activate();

        AssertScreen(view, MemoryScreen.Off);
        Assert.AreEqual(0, _storeAsked, "a memory that is switched off is not opened");
        view.Do(MemoryActions.OpenSettings);
        Assert.AreEqual(1, _settingsOpened, "the button leads to Settings");
    }

    [Test]
    public void Screen_WaitsWhileTheProjectIsNotKnownYet()
    {
        _project = null;
        MemoryView view = View();

        view.Activate();

        AssertScreen(view, MemoryScreen.Loading);
        Assert.AreEqual(0, _storeAsked);
    }

    [Test]
    public void Screen_SaysWhyTheMemoryCannotBeUsedHere()
    {
        _store.Dispose();
        _store = null;
        _problem = "The personal memory needs Windows.";
        MemoryView view = View();

        view.Activate();

        AssertScreen(view, MemoryScreen.NotAvailable);
        CollectionAssert.Contains(Texts(view), _problem, "the reason is shown");
    }

    [Test]
    public void Screen_NoNotesYetOffersANewNote()
    {
        MemoryView view = View();

        view.Activate();

        AssertScreen(view, MemoryScreen.Empty);
        Assert.IsTrue(Has(view, "mode-learn") && Has(view, "mode-use") && Has(view, "mode-off"), "the project switch is there before the first note");
    }

    [TestCase("Locked")]
    [TestCase("Newer")]
    [TestCase("Unavailable")]
    public void Screen_EveryOtherStateHasItsOwnScreen(string state)
    {
        MemoryView view = View();

        view.ShowState(new MemorySnapshot { State = state, StateDetail = "A plain sentence about it.", Folder = _folder, AppData = _root });

        MemoryScreen expected = state == "Locked" ? MemoryScreen.Locked : state == "Newer" ? MemoryScreen.Newer : MemoryScreen.NotAvailable;
        AssertScreen(view, expected);
    }

    [Test]
    public void Screen_ALockedMemoryCanBeStartedAnewOnlyAfterAYes()
    {
        MemoryView view = View();
        view.ShowState(new MemorySnapshot { State = "Locked", Folder = _folder, AppData = _root });

        _yes = false;
        view.Do(MemoryActions.StartNew);

        Assert.AreEqual(1, _asked.Count, "starting anew is asked first");
        Assert.AreEqual(0, _storeAsked, "No leaves everything as it is");
    }

    // ---- the footer -------------------------------------------------------------------------------------------------

    [Test]
    public void Footer_ShowsTheSwitchTheFolderAndTheSharedLine()
    {
        Add("Use tabs in shaders");
        _project.Shared = true;
        MemoryView view = View();
        view.Activate();

        MemoryFooter expected = MemoryListModel.Footer(view.Snapshot, "learn", null, _now);
        Assert.AreEqual(expected.Folder, TextOf(view, "foot-folder"));
        Assert.AreEqual(expected.Shared, TextOf(view, "foot-shared"), "a shared project gets its line");
        Assert.AreEqual(expected.ModeHint, TextOf(view, "mode-hint"));
        Assert.IsTrue(view.Q<Button>("mode-learn").ClassListContains("on"), "the chosen way is marked");

        view.SetMode("off");

        Assert.AreEqual("off", _mode, "the switch is written through");
        Assert.IsTrue(view.Q<Button>("mode-off").ClassListContains("on"));
        Assert.AreEqual(MemoryListModel.Footer(view.Snapshot, "off", null, _now).ModeHint, TextOf(view, "mode-hint"));
    }

    [Test]
    public void Footer_ShowsFilesThatWereSetAside()
    {
        Add("Use tabs in shaders");
        MemoryView view = View();
        view.Activate();
        MemorySnapshot snapshot = view.Snapshot;
        snapshot.Quarantined = 2;
        snapshot.QuarantineFolder = Path.Combine(_folder, "quarantine");

        view.ShowState(snapshot);

        Assert.AreEqual(MemoryListModel.Footer(snapshot, "learn", null, _now).Quarantine, TextOf(view, "foot-set-aside"));
    }

    [Test]
    public void Backup_WritesTheFileAndRemembersTheDay()
    {
        Add("Use tabs in shaders");
        Add("Name prefabs after their room");
        MemoryView view = View();
        view.Activate();
        _file = Path.Combine(_root, "backup." + MemoryListModel.BackupExtension);
        _pass = "a long enough passphrase";

        view.Do(MemoryActions.BackUp);

        Assert.IsTrue(File.Exists(_file), "the backup file was written");
        Assert.AreEqual(MemoryListModel.BackupDone(2, new FileInfo(_file).Length), view.StatusText, "the tab says how many notes went in");
        Assert.AreEqual(_now, _lastBackup, "the day of the backup is remembered");
    }

    [Test]
    public void Backup_WithoutAPassphraseWritesNothing()
    {
        Add("Use tabs in shaders");
        MemoryView view = View();
        view.Activate();
        _file = Path.Combine(_root, "backup." + MemoryListModel.BackupExtension);
        _pass = null;   // the user closed the small window

        view.Do(MemoryActions.BackUp);

        Assert.IsFalse(File.Exists(_file), "no file without a passphrase");
        Assert.IsNull(_lastBackup);
    }

    // ---- the tab ----------------------------------------------------------------------------------------------------

    [Test]
    public void Tab_AppearsInTheWindowBeforeSettings()
    {
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        var tabs = (string[])typeof(AgenLinkWindow).GetField("Tabs", hidden).GetValue(null);

        int memory = Array.IndexOf(tabs, MemoryTexts.TabName), settings = Array.IndexOf(tabs, "Settings");
        Assert.GreaterOrEqual(memory, 0, "the window has a Memory tab");
        Assert.AreEqual(memory + 1, settings, "it stands before Settings");
        Assert.AreEqual(memory, (int)typeof(AgenLinkWindow).GetField("MemoryTab", hidden).GetRawConstantValue(), "the window shows the view on that tab");
        Assert.AreEqual(settings, (int)typeof(AgenLinkWindow).GetField("SettingsTab", hidden).GetRawConstantValue());
        Assert.IsNotNull(typeof(AgenLinkWindow).GetMethod("SyncMemory", hidden), "the window lays the view over the tab");
    }

    [Test]
    public void Tab_OpeningItWithNoStoreCreatesNothingOnDisk()
    {
        MemoryView view = View();

        view.Activate();
        view.SetFilter(MemoryFilter.Trash);
        view.SetFilter(MemoryFilter.All);
        view.SetQuery("shader");
        view.Do(MemoryActions.New);
        view.Do(MemoryActions.Cancel);
        view.Refresh();

        Assert.IsFalse(Directory.Exists(_folder), "looking at an empty memory must not create its folder");
        Assert.AreEqual(0, Directory.GetFileSystemEntries(_root).Length, "nothing was written next to it either");
    }

    [Test]
    public void Tab_AViewThatWasNeverShownReadsNothing()
    {
        Add("Use tabs in shaders");
        _storeAsked = 0;

        MemoryView view = View();

        Assert.AreEqual(0, _storeAsked, "building the view opens nothing");
        Assert.IsNull(view.Snapshot);
        AssertScreen(view, MemoryScreen.Loading);
    }
}
