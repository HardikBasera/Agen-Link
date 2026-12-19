using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using AgenLink;
using AgenLink.Cli;

/// <summary>
/// Two Unity projects open at once must never reach each other's Editor: each picks its own port, and a request
/// meant for another project is refused. Ports are played by stand-ins, so no socket is opened.
/// </summary>
public class BridgePortTests
{
    private const string ThisGame = "D:/Games/ThisGame";

    private static Func<int, bool> FreeOnly(params int[] free) => port => Array.IndexOf(free, port) >= 0;

    [Test]
    public void ChoosePort_KeepsTheWantedPortWhenFree()
    {
        var asked = new List<int>();
        int port = BridgeServer.ChoosePort(6577, ThisGame, p => { asked.Add(p); return null; }, FreeOnly(6577));

        Assert.AreEqual(6577, port);
        CollectionAssert.IsEmpty(asked, "a free port needs no question");
    }

    [Test]
    public void ChoosePort_MovesOnWhenAnotherProjectAnswers()
    {
        // 6578 and 6579 are taken too, so the next free one is 6580.
        Assert.AreEqual(6580, BridgeServer.ChoosePort(6577, ThisGame, p => "D:/Games/OtherGame", FreeOnly(6580, 6581)));

        // An Editor with Agen-Link 0.4.5 answers without a project. Its requests can't be told apart, so move on.
        Assert.AreEqual(6578, BridgeServer.ChoosePort(6577, ThisGame, p => "", FreeOnly(6578)));

        // Nothing free within 20 ports: keep the wanted one, so the usual bind warning names it.
        Assert.AreEqual(6577, BridgeServer.ChoosePort(6577, ThisGame, p => "D:/Games/OtherGame", FreeOnly(6598)));
        Assert.AreEqual(6597, BridgeServer.ChoosePort(6577, ThisGame, p => "D:/Games/OtherGame", FreeOnly(6597)));
    }

    [Test]
    public void ChoosePort_StaysWhenNobodyAnswers()
    {
        // Busy but silent is our own socket from before a recompile, still being released. Retry it.
        Assert.AreEqual(6577, BridgeServer.ChoosePort(6577, ThisGame, p => null, FreeOnly(6578)));
    }

    [Test]
    public void ChoosePort_StaysWhenItIsTheSameProject()
    {
        // Case, slash direction and a trailing slash don't make it another project.
        Assert.AreEqual(6577, BridgeServer.ChoosePort(6577, ThisGame, p => "d:\\games\\THISGAME\\", FreeOnly(6578)));
    }

    [Test]
    public void BindError_SaysToClickRestartBridgeAfterChangingThePort()
    {
        // The port is chosen once per Editor session, so a new Port setting only counts after "Restart bridge".
        // Restarting just the AI session would hand it the same old, still-blocked port.
        string advice = BridgeServer.PersistentBindAdvice(6577, 75.0);

        StringAssert.Contains("Restart bridge", advice);
        StringAssert.Contains("6577", advice);
        Assert.Less(advice.IndexOf("Restart bridge", StringComparison.Ordinal),
                    advice.IndexOf("restart the AI session", StringComparison.Ordinal),
                    "the bridge must move to the new port before the AI session is restarted");
    }

    [Test]
    public void Request_ForAnotherProjectIsRefused()
    {
        string reply = Send("{\"id\":\"r1\",\"command\":\"ping\",\"params\":{},\"project\":\"D:/Games/OtherGame\"}");

        StringAssert.Contains("\"ok\":false", reply);
        StringAssert.Contains("This AI session belongs to another Unity project (OtherGame). " +
                              "Restart it from this project's Agen-Link window.", reply);
    }

    [Test]
    public void Request_WithoutAProjectStillWorks()
    {
        StringAssert.Contains("\"ok\":true", Send("{\"id\":\"r2\",\"command\":\"ping\",\"params\":{}}"));
    }

    [Test]
    public void Request_FromThisProjectWorks()
    {
        string here = ConfigBuilder.ProjectRoot().Replace("/", "\\").ToUpperInvariant() + "\\";
        StringAssert.Contains("\"ok\":true", Send("{\"id\":\"r3\",\"command\":\"ping\",\"params\":{},\"project\":" + Json.Str(here) + "}"));
    }

    [Test]
    public void AgyConfig_UnreadableFileIsLeftAlone()
    {
        var saved = CliProvider.SpecialFolder;
        string home = Path.Combine(Path.GetTempPath(), "agenlink-agy-" + Guid.NewGuid().ToString("N"));
        try
        {
            CliProvider.SpecialFolder = folder => Path.Combine(home, folder.ToString());
            string file = Path.Combine(home, "UserProfile", ".gemini", "config", "mcp_config.json");
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            byte[] before = System.Text.Encoding.UTF8.GetBytes("{ \"mcpServers\": { \"mine\": { \"command\": \"x\" } }, oops");
            File.WriteAllBytes(file, before);

            Assert.IsFalse(ConfigBuilder.WriteAntigravityMcpConfig(out string problem));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(file), "the user's other servers must survive");
            StringAssert.Contains(file, problem, "the person is told which file it is");
        }
        finally
        {
            CliProvider.SpecialFolder = saved;
            try { Directory.Delete(home, true); } catch { /* a locked temp folder is harmless */ }
        }
    }

    private static string Send(string line)
    {
        var task = CommandHandlers.DispatchAsync(line);
        Assert.IsTrue(task.IsCompleted, "ping finishes on the calling frame");
        return task.Result;
    }
}
