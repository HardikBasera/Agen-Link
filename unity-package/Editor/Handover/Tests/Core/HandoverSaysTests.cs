using AgenLink.Handover;
using NUnit.Framework;

/// <summary>The words of the design, section 10: they name the company that gets the text.</summary>
public class HandoverSaysTests
{
    [Test]
    public void TheLine_NamesTheAiTheWorkAndTheCompany()
    {
        Assert.AreEqual("ChatGPT will know what you did with Claude. OpenAI gets a short summary with your next message.", HandoverSays.Waiting("ChatGPT", "OpenAI", "Claude", false));
        Assert.AreEqual("Claude will know what you did here last. Anthropic gets a short summary with your next message.", HandoverSays.Waiting("Claude", "Anthropic", "Claude", true));
        Assert.AreEqual("ChatGPT doesn't know about your work with Claude and Gemini.", HandoverSays.LeftOut("ChatGPT", "Claude and Gemini", false));
        Assert.AreEqual("ChatGPT didn't get the summary. OpenAI gets it with your next message.", HandoverSays.Failed("ChatGPT", "OpenAI"));
        Assert.AreEqual("Start without it", HandoverSays.LeaveOut(false));
        Assert.AreEqual("Leave it out", HandoverSays.LeaveOut(true));
    }

    /// <summary>New chat also closes the chats that were kept for the way back.</summary>
    [Test]
    public void NewChat_SaysThatItCountsForEveryAi() => Assert.AreEqual("Starts fresh with every AI. No AI is told what you did before.", HandoverSays.NewChat);

    [Test]
    public void InTheChat_ItSaysWhatTheAiGot()
    {
        Assert.AreEqual("ChatGPT got a short summary of your work with Claude.", HandoverSays.Got("ChatGPT", "Claude"));
        Assert.AreEqual("Claude got a short summary of what you did here last.", HandoverSays.Got("Claude", "Claude"));
        StringAssert.StartsWith("This is what Gemini gets with your next message.", HandoverSays.Details("Gemini", false));
        StringAssert.StartsWith("This is what Gemini got.", HandoverSays.Details("Gemini", true));
        Assert.AreEqual("Last you asked Claude: \"make a door\"", HandoverSays.LastAsked("Claude", "make a door"));
    }
}
