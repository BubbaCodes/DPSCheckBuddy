namespace DPSCheckBuddy;

internal enum DutyTransition
{
    None,
    Entered,
    Exited,
}

internal sealed class DutyEntry
{
    private readonly object sync = new();
    private bool inDuty;
    private DutyTransition pending;

    public DutyEntry(bool inDuty = false) => this.inDuty = inDuty;

    public void OnZoneInit(uint contentFinderConditionId)
    {
        lock (sync)
        {
            if (contentFinderConditionId != 0)
            {
                inDuty = true;
                pending = DutyTransition.Entered;
            }
            else if (inDuty)
            {
                inDuty = false;
                pending = DutyTransition.Exited;
            }
        }
    }

    public DutyTransition Consume()
    {
        lock (sync)
        {
            var transition = pending;
            pending = DutyTransition.None;
            return transition;
        }
    }
}
