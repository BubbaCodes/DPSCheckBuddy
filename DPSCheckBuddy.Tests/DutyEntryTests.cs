using DPSCheckBuddy;
using Xunit;

public class DutyEntryTests
{
    [Fact]
    public void OpensOncePerDutyEntryButNotForOrdinaryZones()
    {
        var duty = new DutyEntry();
        duty.OnZoneInit(0);
        Assert.Equal(DutyTransition.None, duty.Consume());
        duty.OnZoneInit(123);
        Assert.Equal(DutyTransition.Entered, duty.Consume());
        Assert.Equal(DutyTransition.None, duty.Consume());
        duty.OnZoneInit(123);
        Assert.Equal(DutyTransition.Entered, duty.Consume());
    }

    [Fact]
    public void ExitIsReportedOnceAndNotForOrdinaryZoneChanges()
    {
        var duty = new DutyEntry();
        duty.OnZoneInit(123);
        Assert.Equal(DutyTransition.Entered, duty.Consume());
        duty.OnZoneInit(0);
        duty.OnZoneInit(0);
        Assert.Equal(DutyTransition.Exited, duty.Consume());
        Assert.Equal(DutyTransition.None, duty.Consume());
        duty.OnZoneInit(0);
        Assert.Equal(DutyTransition.None, duty.Consume());
    }

    [Fact]
    public void LatestDutyTransitionSupersedesEarlierTransitions()
    {
        var duty = new DutyEntry();
        duty.OnZoneInit(123);
        duty.OnZoneInit(0);
        Assert.Equal(DutyTransition.Exited, duty.Consume());
        duty.OnZoneInit(123);
        duty.OnZoneInit(0);
        duty.OnZoneInit(456);
        Assert.Equal(DutyTransition.Entered, duty.Consume());
    }

    [Fact]
    public void DetectsExitWhenInitializedInsideDuty()
    {
        var duty = new DutyEntry(inDuty: true);
        Assert.Equal(DutyTransition.None, duty.Consume());
        duty.OnZoneInit(0);
        Assert.Equal(DutyTransition.Exited, duty.Consume());
    }
}
