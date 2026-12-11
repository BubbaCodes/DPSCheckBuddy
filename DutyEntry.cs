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

    // ContentType row IDs for combat duties; unknown categories do not auto-open.
    public static bool IsBattleDuty(uint contentType, bool isPvp) =>
        !isPvp && contentType is 2 or 3 or 4 or 5 or 7 or 9 or 20 or 21 or 26 or 27 or 28 or 29 or 30 or 37 or 38;

    public void OnZoneInit(uint contentFinderConditionId, bool isBattleDuty = false)
    {
        lock (sync)
        {
            if (contentFinderConditionId != 0)
            {
                inDuty = true;
                pending = isBattleDuty ? DutyTransition.Entered : DutyTransition.None;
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
