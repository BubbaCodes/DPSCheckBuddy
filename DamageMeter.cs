using System;
using System.Collections.Generic;
using System.Linq;

namespace DPSCheckBuddy;

internal sealed class DamageMeter
{
    public const int DefaultEncounterGapSeconds = 15;
    private int encounterGapSeconds = DefaultEncounterGapSeconds;
    private readonly Dictionary<uint, Entry> entries = new();
    private double? started;
    private double last;
    public DateTimeOffset? StartedAt { get; private set; }

    public int EncounterGapSeconds
    {
        get => encounterGapSeconds;
        set => encounterGapSeconds = value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    public bool Active(double now) => started.HasValue && now - last < EncounterGapSeconds;
    public double Duration => started.HasValue ? Math.Max(1, last - started.Value) : 0;
    public IEnumerable<Entry> Entries => entries.Values.OrderByDescending(e => e.Damage);
    public bool HasEntries => entries.Count > 0;
    public long UnattributedDamage { get; private set; }
    public long UnattributedHealing { get; private set; }

    public void Add(uint actor, string name, long damage, long healing, double at,
        uint jobId = 0, string jobAbbreviation = "", bool isLocalPlayer = false,
        DateTimeOffset? recordedAt = null)
    {
        if (damage <= 0 && healing <= 0)
            return;
        var entry = GetEntry(actor, name, at, jobId, jobAbbreviation, isLocalPlayer, recordedAt);
        entry.Damage += damage;
        entry.Healing += healing;
    }

    public void AddDeath(uint actor, string name, double at, uint jobId, string jobAbbreviation,
        bool isLocalPlayer, DateTimeOffset recordedAt) =>
        GetEntry(actor, name, at, jobId, jobAbbreviation, isLocalPlayer, recordedAt);

    private Entry GetEntry(uint actor, string name, double at, uint jobId, string jobAbbreviation,
        bool isLocalPlayer, DateTimeOffset? recordedAt)
    {
        if (!started.HasValue || at - last >= EncounterGapSeconds)
        {
            Reset();
            started = at;
            StartedAt = recordedAt ?? DateTimeOffset.Now;
        }
        last = Math.Max(last, at);
        if (!entries.TryGetValue(actor, out var entry))
            entries.Add(actor, entry = new Entry(actor, name));
        entry.Name = name;
        entry.IsLocalPlayer |= isLocalPlayer;
        if (jobId != 0)
        {
            entry.JobId = jobId;
            entry.JobAbbreviation = jobAbbreviation;
        }
        return entry;
    }

    public void AddUnattributed(long damage, long healing, double at)
    {
        if ((damage <= 0 && healing <= 0) || !Active(at))
            return;
        UnattributedDamage += damage;
        UnattributedHealing += healing;
        last = Math.Max(last, at);
    }

    public void Reset()
    {
        entries.Clear();
        started = null;
        StartedAt = null;
        last = 0;
        UnattributedDamage = 0;
        UnattributedHealing = 0;
    }

    internal sealed class Entry(uint actor, string name)
    {
        public uint Actor { get; } = actor;
        public string Name { get; set; } = name;
        public uint JobId { get; set; }
        public string JobAbbreviation { get; set; } = "";
        public bool IsLocalPlayer { get; set; }
        public long Damage { get; set; }
        public long Healing { get; set; }
    }
}

internal static class DamageEffect
{
    public static long Amount(byte type, byte high, byte flags, ushort value)
    {
        if ((type != 3 && type != 5 && type != 6) || (flags & 0x80) != 0)
            return 0;
        return value + ((flags & 0x40) != 0 ? (long)high << 16 : 0);
    }

    public static long Healing(byte type, byte high, byte flags, ushort value) =>
        type == 4 ? value + ((flags & 0x40) != 0 ? (long)high << 16 : 0) : 0;
}
