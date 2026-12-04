using System.Threading;

namespace DPSCheckBuddy;

internal sealed class DutyEntry
{
    private int pending;

    public void OnZoneInit(uint contentFinderConditionId) =>
        Interlocked.Exchange(ref pending, contentFinderConditionId != 0 ? 1 : 0);

    public bool Consume(bool enabled) => Interlocked.Exchange(ref pending, 0) != 0 && enabled;
}
