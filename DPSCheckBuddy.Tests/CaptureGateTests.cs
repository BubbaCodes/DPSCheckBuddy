using DPSCheckBuddy;
using Xunit;

public class CaptureGateTests
{
    [Fact]
    public void OnlyCurrentPveEventsAreAccepted()
    {
        var gate = new CaptureGate();
        Assert.False(gate.Accepts(gate.Snapshot));
        gate.Transition(CaptureMode.Pve);
        var firstZone = gate.Snapshot;
        Assert.True(gate.Accepts(firstZone));
        gate.Transition(CaptureMode.Pvp);
        Assert.False(gate.Accepts(firstZone));
        Assert.False(gate.Accepts(gate.Snapshot));
        gate.Transition(CaptureMode.Pve);
        Assert.False(gate.Accepts(firstZone));
        Assert.True(gate.Accepts(gate.Snapshot));
        gate.Transition(CaptureMode.Unknown);
        Assert.False(gate.Accepts(gate.Snapshot));
    }

    [Fact]
    public void PveToPveTransitionDiscardsPreviousZoneEvents()
    {
        var gate = new CaptureGate();
        gate.Transition(CaptureMode.Pve);
        var previous = gate.Snapshot;
        gate.Transition(CaptureMode.Pve);
        Assert.False(gate.Accepts(previous));
        Assert.True(gate.Accepts(gate.Snapshot));
    }
}
