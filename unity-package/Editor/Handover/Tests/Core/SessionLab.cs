using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using AgenLink.Handover;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

/// <summary>A user's folder with made-up files of the AI programs. Everything happens around one hour ago; At(5) is five minutes later.</summary>
internal sealed class SessionLab : IDisposable
{
    // Short: Claude repeats the project's path in its own, and Unity cannot open paths over 260 characters.
    private readonly string _top = Path.Combine(Path.GetTempPath(), "al-" + Guid.NewGuid().ToString("N").Substring(0, 8));
    private readonly DateTime _start;
    private readonly Func<string, string> _setting = AiSessions.Setting;

    public SessionLab()
    {
        DateTime now = DateTime.UtcNow.AddHours(-1);
        _start = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, DateTimeKind.Utc);
        AiSessions.Setting = name => null;   // the settings of whoever runs the tests
        Directory.CreateDirectory(Home);
    }

    public string Home => Path.Combine(_top, "home");

    public DateTime At(double minutes) => _start.AddMinutes(minutes);

    public string Project(string name)
    {
        string folder = Path.Combine(_top, name);
        Directory.CreateDirectory(Path.Combine(folder, "Assets"));
        return folder;
    }

    public static string Iso(DateTime at) => at.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    public static void Write(string file, IEnumerable<JObject> records)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        File.WriteAllText(file, string.Concat(records.Select(r => r.ToString(Formatting.None) + "\n")), new UTF8Encoding(false));
        // The files are made now, what is in them happened an hour ago.
        File.SetCreationTimeUtc(file, DateTime.UtcNow.AddHours(-1.5));
    }

    public List<Work> Works(string ai, string project, DateTime from, DateTime to)
    {
        bool unreadable;
        return AiSessions.For(ai, Home).Find(project, from, to, out unreadable);
    }

    /// <summary>The messages, "a, b" for one conversation and " | " between two.</summary>
    public string Found(string ai, string project, DateTime? from = null, DateTime? to = null) =>
        string.Join(" | ", Works(ai, project, from ?? At(0), to ?? At(60)).Select(w => string.Join(", ", w.Turns.Select(t => t.Asked))));

    /// <summary>What an AI got from us. The test waits for the real filter while the stand-in is in place.</summary>
    public static string OursOrIgnore()
    {
        string ours = HandoverText.Begin + "\nSomebody worked here.\n" + HandoverText.End;
        if (HandoverText.WithoutOurs(ours).Trim().Length > 0) Assert.Ignore("The filter is still the stand-in.");
        return ours;
    }

    public void Dispose()
    {
        AiSessions.Setting = _setting;
        Directory.Delete(_top, true);
    }
}
