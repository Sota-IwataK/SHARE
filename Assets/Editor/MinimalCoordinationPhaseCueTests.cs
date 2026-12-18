#if UNITY_EDITOR
using NUnit.Framework;

public sealed class MinimalCoordinationPhaseCueTests
{
    [TestCase(TaskPhase.Independent, "Independent")]
    [TestCase(TaskPhase.Preparing, "Preparing")]
    [TestCase(TaskPhase.Ready, "Ready")]
    [TestCase(TaskPhase.Transfer, "Transfer")]
    [TestCase(TaskPhase.Released, "Released")]
    [TestCase((TaskPhase)(-1), "Unavailable")]
    [TestCase((TaskPhase)5, "Unavailable")]
    public void PhaseMapsToFrozenDisplayText(TaskPhase phase, string expected)
    {
        Assert.AreEqual(expected, MinimalCoordinationPhaseCue.DisplayFor(phase));
    }

    [TestCase(0d, "Task Time 00:00")]
    [TestCase(59.9d, "Task Time 00:59")]
    [TestCase(60d, "Task Time 01:00")]
    [TestCase(3600d, "Task Time 60:00")]
    public void TaskTimeUsesElapsedMinutesAndSeconds(double elapsedSeconds, string expected)
    {
        Assert.AreEqual(expected, MinimalCoordinationPhaseCue.FormatTaskTime(elapsedSeconds));
    }
}
#endif
