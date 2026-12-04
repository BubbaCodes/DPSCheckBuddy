using System;
using System.Linq;
using DPSCheckBuddy;
using Xunit;

public class DamageMeterTests
{
    [Fact]
    public void TracksPartyDamageAndEncounterDuration()
    {
        var meter = new DamageMeter();
        meter.Add(1, "First", 100, 0, 10);
        meter.Add(2, "Second", 300, 500, 12);
        meter.Add(1, "First", 50, 20, 14);
        Assert.Equal(4, meter.Duration);
        Assert.Equal(new long[] { 300, 150 }, meter.Entries.Select(e => e.Damage));
        Assert.Equal(new long[] { 500, 20 }, meter.Entries.Select(e => e.Healing));
        Assert.True(meter.Active(20));
        Assert.False(meter.Active(29));
    }

    [Fact]
    public void TracksDutyStartDateAndDuration()
    {
        var meter = new DamageMeter();
        var dutyDate = new DateTimeOffset(2026, 12, 4, 5, 0, 0, TimeSpan.Zero);
        meter.Add(1, "First", 100, 0, 10, recordedAt: dutyDate);
        meter.Add(1, "First", 50, 0, 14, recordedAt: dutyDate.AddSeconds(4));

        Assert.Equal(dutyDate, meter.StartedAt);
        Assert.Equal(4, meter.Duration);
    }

    [Fact]
    public void StartsNewEncounterAfterGapAndResetsManually()
    {
        var meter = new DamageMeter();
        meter.Add(1, "First", 100, 0, 0);
        meter.Add(2, "Second", 200, 0, 15);
        Assert.Single(meter.Entries);
        Assert.Equal(200, meter.Entries.Single().Damage);
        Assert.Equal(1, meter.Duration);
        meter.Reset();
        Assert.Empty(meter.Entries);
        Assert.Equal(0, meter.Duration);
    }

    [Theory]
    [InlineData(3, 0, 0, 200, 200)]
    [InlineData(5, 2, 64, 1, 131073)]
    [InlineData(6, 2, 0, 1, 1)]
    [InlineData(4, 0, 0, 200, 0)]
    [InlineData(11, 0, 0, 200, 0)]
    [InlineData(3, 0, 128, 200, 0)]
    public void DecodesOnlyDirectDamage(byte type, byte high, byte flags, ushort value, long expected)
    {
        Assert.Equal(expected, DamageEffect.Amount(type, high, flags, value));
    }

    [Theory]
    [InlineData(4, 2, 64, 10, 131082)]
    [InlineData(4, 0, 128, 300, 300)]
    [InlineData(3, 0, 0, 300, 0)]
    public void DecodesHealingIncludingSelfTargetEffects(byte type, byte high, byte flags, ushort value, long expected)
    {
        Assert.Equal(expected, DamageEffect.Healing(type, high, flags, value));
    }

    [Fact]
    public void CombinedTicksRemainUnattributedAndDoNotStartAnEncounter()
    {
        var meter = new DamageMeter();
        meter.AddUnattributed(100, 20, 1);
        Assert.Equal(0, meter.UnattributedDamage);
        meter.Add(1, "First", 200, 0, 2);
        meter.AddUnattributed(100, 20, 3);
        Assert.Equal(100, meter.UnattributedDamage);
        Assert.Equal(20, meter.UnattributedHealing);
        Assert.Equal(200, meter.Entries.Single().Damage);
        meter.Reset();
        Assert.Equal(0, meter.UnattributedDamage);
        Assert.Equal(0, meter.UnattributedHealing);
    }

    [Fact]
    public void UpdatesJobMetadataWithoutLosingItWhenUnavailable()
    {
        var meter = new DamageMeter();
        meter.Add(1, "First", 100, 0, 0, 19, "PLD");
        meter.Add(1, "First", 50, 0, 1);
        Assert.Equal(19u, meter.Entries.Single().JobId);
        Assert.Equal("PLD", meter.Entries.Single().JobAbbreviation);
        meter.Add(1, "First", 50, 0, 2, 21, "WAR");
        Assert.Equal(21u, meter.Entries.Single().JobId);
        Assert.Equal("WAR", meter.Entries.Single().JobAbbreviation);
    }
}
