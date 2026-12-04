using DPSCheckBuddy;
using Xunit;

public class DutyEntryTests
{
    [Fact]
    public void OpensOncePerDutyEntryButNotForOrdinaryZones()
    {
        var duty = new DutyEntry();
        duty.OnZoneInit(0);
        Assert.False(duty.Consume(true));
        duty.OnZoneInit(123);
        Assert.True(duty.Consume(true));
        Assert.False(duty.Consume(true));
        duty.OnZoneInit(123);
        Assert.True(duty.Consume(true));
    }

    [Fact]
    public void DisabledOrSupersededEntryDoesNotOpenLater()
    {
        var duty = new DutyEntry();
        duty.OnZoneInit(123);
        Assert.False(duty.Consume(false));
        Assert.False(duty.Consume(true));
        duty.OnZoneInit(123);
        duty.OnZoneInit(0);
        Assert.False(duty.Consume(true));
    }
}
