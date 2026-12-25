using AgenLink.Handover;
using NUnit.Framework;

/// <summary>The words that other parts rely on: readers cut out what is between them.</summary>
public class HandoverContractTests
{
    [Test]
    public void Marks_AreWhatTheHelpersLookFor()
    {
        Assert.AreEqual("[Handover from Agen-Link]", HandoverText.Begin);
        Assert.AreEqual("[End of the handover]", HandoverText.End);
    }

    [Test]
    public void Nothing_IsNothing()
    {
        Assert.IsFalse(HandoverRules.Plan(new Work[0], default, new Work { Id = "aaaaaaaa", Ai = "claude" }).Waiting);
    }
}
