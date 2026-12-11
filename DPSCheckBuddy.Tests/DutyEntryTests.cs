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
        duty.OnZoneInit(123, true);
        Assert.Equal(DutyTransition.Entered, duty.Consume());
        Assert.Equal(DutyTransition.None, duty.Consume());
        duty.OnZoneInit(123, true);
        Assert.Equal(DutyTransition.Entered, duty.Consume());
    }

    [Fact]
    public void ExitIsReportedOnceAndNotForOrdinaryZoneChanges()
    {
        var duty = new DutyEntry();
        duty.OnZoneInit(123, true);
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
        duty.OnZoneInit(123, true);
        duty.OnZoneInit(0);
        Assert.Equal(DutyTransition.Exited, duty.Consume());
        duty.OnZoneInit(123, true);
        duty.OnZoneInit(0);
        duty.OnZoneInit(456, true);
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

    [Theory]
    [InlineData(2, false, true)]
    [InlineData(4, false, true)]
    [InlineData(5, false, true)]
    [InlineData(21, false, true)]
    [InlineData(30, false, true)]
    [InlineData(19, false, false)]
    [InlineData(31, false, false)]
    [InlineData(32, false, false)]
    [InlineData(2, true, false)]
    [InlineData(5, true, false)]
    [InlineData(0, false, false)]
    public void OnlyBattlePveDutyCategoriesAutoOpen(uint type, bool pvp, bool expected) =>
        Assert.Equal(expected, DutyEntry.IsBattleDuty(type, pvp));

    [Fact]
    public void NonBattleDutyDoesNotOpenButStillReportsExit()
    {
        var duty = new DutyEntry();
        duty.OnZoneInit(123, true);
        duty.OnZoneInit(456);
        Assert.Equal(DutyTransition.None, duty.Consume());
        duty.OnZoneInit(0);
        Assert.Equal(DutyTransition.Exited, duty.Consume());
    }
}
