using System;
using Dalamud.Configuration;

namespace DPSCheckBuddy;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;
    public bool IncludePets { get; set; }
    public float BackgroundOpacity { get; set; }
}
