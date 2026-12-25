using Xunit;

namespace StarshipTitanicAp.Tests;

public class AutoAttachTests
{
    [Fact]
    public void LooksOnlyWhileConnected()
    {
        var auto = new AutoAttach(intervalTicks: 1);
        Assert.False(auto.IsDue(connected: false));
        Assert.True(auto.IsDue(connected: true));
    }

    [Fact]
    public void LooksAtOnceThenOncePerInterval()
    {
        var auto = new AutoAttach(intervalTicks: 3);
        bool[] due = Enumerable.Range(0, 7).Select(_ => auto.IsDue(connected: true)).ToArray();
        Assert.Equal(new[] { true, false, false, true, false, false, true }, due);
    }

    [Fact]
    public void StaysOffAfterDetachUntilResumed()
    {
        var auto = new AutoAttach(intervalTicks: 1);
        auto.Pause();
        Assert.False(auto.IsDue(connected: true));
        Assert.False(auto.IsDue(connected: true));
        auto.Resume();
        Assert.True(auto.IsDue(connected: true));
    }

    [Fact]
    public void ReportsATakenGameOnceUntilTheResultChanges()
    {
        var auto = new AutoAttach(intervalTicks: 1);
        Assert.True(auto.ShouldReport(AttachResult.AllTaken));
        Assert.False(auto.ShouldReport(AttachResult.AllTaken));
        Assert.False(auto.ShouldReport(AttachResult.NotRunning));
        Assert.True(auto.ShouldReport(AttachResult.AllTaken));
    }

    [Fact]
    public void ReportsAFailureOnceItRepeats()
    {
        var auto = new AutoAttach(intervalTicks: 1);
        bool[] reported = Enumerable.Range(0, AutoAttach.FailuresBeforeReport + 2)
            .Select(_ => auto.ShouldReport(AttachResult.Failed)).ToArray();
        Assert.Equal(AutoAttach.FailuresBeforeReport - 1, Array.IndexOf(reported, true));
        Assert.Single(reported, r => r);
    }
}
