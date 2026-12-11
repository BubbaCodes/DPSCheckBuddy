using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DPSCheckBuddy;

internal sealed record SavedCombatant(string Name, uint JobId, string JobAbbreviation, long Damage, long Healing,
    bool? IsLocalPlayer = null)
{
    public bool IsCurrentOrRecordedPlayer(string? localPlayerName) =>
        IsLocalPlayer ?? (localPlayerName != null && string.Equals(Name, localPlayerName, StringComparison.Ordinal));
}

internal sealed record SavedEncounter(DateTimeOffset SavedAt, double Duration, List<SavedCombatant> Combatants,
    long UnattributedDamage, long UnattributedHealing, DateTimeOffset? StartedAt = null, string? DutyName = null,
    string? BossName = null, List<SavedDeath>? Deaths = null);

internal sealed record SavedDeath(string PlayerName, string? LastDamageAction);

internal readonly record struct EncounterEnemy(string Name, uint MaxHp);

internal sealed class EncounterHistory
{
    public const int Limit = 50;
    private readonly string path;
    private readonly Action<Exception> reportError;
    private readonly List<SavedEncounter> encounters = [];
    private bool loadFailed;

    public IReadOnlyList<SavedEncounter> Encounters => encounters;
    public string? Error { get; private set; }
    public bool IsDirty { get; private set; }
    public bool CanSave => !loadFailed;

    public EncounterHistory(string path, Action<Exception> reportError)
    {
        this.path = path;
        this.reportError = reportError;
        try
        {
            var saved = JsonSerializer.Deserialize<List<SavedEncounter>>(File.ReadAllText(path))
                ?? throw new JsonException("Encounter history is empty or invalid.");
            if (saved.Exists(item => item == null || item.Combatants == null || item.Duration <= 0 ||
                item.Combatants.Exists(actor => actor == null || actor.Name == null || actor.JobAbbreviation == null) ||
                (item.Deaths != null && item.Deaths.Exists(death => death == null || death.PlayerName == null))))
                throw new JsonException("Encounter history contains an invalid entry.");
            encounters.AddRange(saved);
            if (encounters.Count > Limit)
                encounters.RemoveRange(Limit, encounters.Count - Limit);
        }
        catch (FileNotFoundException)
        {
        }
        catch (DirectoryNotFoundException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            loadFailed = true;
            Error = $"Could not load encounter history; the existing file was preserved and new encounters cannot be saved until the issue is resolved and the plugin is reloaded. {ex.Message}";
            reportError(ex);
        }
    }

    public void Add(SavedEncounter encounter)
    {
        encounters.Insert(0, encounter);
        if (encounters.Count > Limit)
            encounters.RemoveAt(encounters.Count - 1);
        IsDirty = true;
        Save();
    }

    public void ReplaceLatest(SavedEncounter encounter)
    {
        encounters[0] = encounter;
        IsDirty = true;
        Save();
    }

    public void Save()
    {
        if (!IsDirty || loadFailed)
            return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(encounters));
            File.Move(temporary, path, true);
            IsDirty = false;
            Error = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            Error = $"Could not save encounter history. Retry saving or check the plugin log. {ex.Message}";
            reportError(ex);
        }
    }
}

internal sealed class EncounterRecorder(EncounterHistory history)
{
    private bool archived;
    private string? dutyName;
    private EncounterEnemy? boss;
    private readonly List<SavedDeath> deaths = [];
    private readonly Dictionary<uint, (double At, string? Action)> recentDamage = [];
    public DamageMeter Meter { get; } = new();
    public string? DutyName => dutyName;
    public string? BossName => boss?.Name;
    public IReadOnlyList<SavedDeath> Deaths => deaths;

    public void Record(uint actor, string name, long damage, long healing, double at,
        uint jobId = 0, string jobAbbreviation = "", bool isLocalPlayer = false,
        DateTimeOffset? recordedAt = null, string? currentDutyName = null, EncounterEnemy? enemy = null)
    {
        if (damage <= 0 && healing <= 0)
            return;
        var newEncounter = !Meter.HasEntries || !Meter.Active(at);
        if (newEncounter)
        {
            SaveCurrent();
            dutyName = null;
            boss = null;
            deaths.Clear();
        }
        if (dutyName == null && !string.IsNullOrWhiteSpace(currentDutyName))
            dutyName = currentDutyName;
        if (damage > 0 && enemy is { MaxHp: > 0 } candidate && !string.IsNullOrWhiteSpace(candidate.Name) &&
            (boss == null || candidate.MaxHp > boss.Value.MaxHp))
            boss = candidate;
        Meter.Add(actor, name, damage, healing, at, jobId, jobAbbreviation, isLocalPlayer, recordedAt);
        if (newEncounter)
            archived = false;
        else if (archived)
            UpdateArchivedEncounter();
    }

    public void RecordIncomingDamage(uint target, double at, string? action)
    {
        recentDamage[target] = (at, action);
    }

    public void RecordDeath(uint actor, string name, double at, uint jobId, string jobAbbreviation,
        bool isLocalPlayer, DateTimeOffset recordedAt, string? currentDutyName)
    {
        var newEncounter = !Meter.HasEntries || !Meter.Active(at);
        if (newEncounter)
        {
            SaveCurrent();
            dutyName = null;
            boss = null;
            deaths.Clear();
        }
        if (dutyName == null && !string.IsNullOrWhiteSpace(currentDutyName))
            dutyName = currentDutyName;
        string? action = null;
        if (recentDamage.Remove(actor, out var hit) && at >= hit.At && at - hit.At <= 5)
            action = hit.Action;
        Meter.AddDeath(actor, name, at, jobId, jobAbbreviation, isLocalPlayer, recordedAt);
        deaths.Add(new SavedDeath(name, action));
        if (newEncounter)
            archived = false;
        else if (archived)
            UpdateArchivedEncounter();
    }

    public void RecordUnattributed(long damage, long healing, double at)
    {
        var updatesEncounter = (damage > 0 || healing > 0) && Meter.Active(at);
        Meter.AddUnattributed(damage, healing, at);
        if (archived && updatesEncounter)
            UpdateArchivedEncounter();
    }

    public void SaveIfExpired(double now)
    {
        if (Meter.HasEntries && !Meter.Active(now))
            SaveCurrent();
    }

    public void SaveCurrent()
    {
        if (archived || !Meter.HasEntries)
            return;
        history.Add(Snapshot());
        archived = true;
    }

    private SavedEncounter Snapshot() => new(DateTimeOffset.Now, Meter.Duration,
        Meter.Entries.Select(entry =>
            new SavedCombatant(entry.Name, entry.JobId, entry.JobAbbreviation, entry.Damage, entry.Healing,
                entry.IsLocalPlayer)).ToList(),
        Meter.UnattributedDamage, Meter.UnattributedHealing, Meter.StartedAt, dutyName, boss?.Name, [.. deaths]);

    private void UpdateArchivedEncounter() => history.ReplaceLatest(Snapshot());

    public void Reset()
    {
        SaveCurrent();
        Meter.Reset();
        archived = false;
        dutyName = null;
        boss = null;
        deaths.Clear();
        recentDamage.Clear();
    }
}
