using System.Threading;

namespace DPSCheckBuddy;

internal enum CaptureMode
{
    Pve = 0,
    Pvp = 1,
    Unknown = 2,
}

internal sealed class CaptureGate
{
    private int state = (int)CaptureMode.Unknown;

    public int Snapshot => Volatile.Read(ref state);
    public static CaptureMode Mode(int snapshot) => (CaptureMode)(snapshot & 3);
    public bool Accepts(int snapshot) => Mode(snapshot) == CaptureMode.Pve && Snapshot == snapshot;

    public void Transition(CaptureMode mode)
    {
        int previous;
        int next;
        do
        {
            previous = Snapshot;
            next = unchecked(((previous & ~3) + 4) | (int)mode);
        }
        while (Interlocked.CompareExchange(ref state, next, previous) != previous);
    }
}
