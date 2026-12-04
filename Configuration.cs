using System;
using System.Numerics;
using Dalamud.Configuration;

namespace DPSCheckBuddy;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;
    public bool OpenOnDutyEntry { get; set; } = true;
    public bool CloseOnDutyExit { get; set; }
    public bool IncludePets { get; set; }
    public int EncounterGapSeconds { get; set; } = DamageMeter.DefaultEncounterGapSeconds;
    public float BackgroundOpacity { get; set; }
    public Vector4 HighlightColor { get; set; } = new(0.2f, 0.5f, 0.85f, 0.3f);
}
