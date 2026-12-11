using System;
using System.Collections.Generic;
using System.IO;
using DPSCheckBuddy;
using Xunit;

public class EncounterHistoryTests
{
    [Fact]
    public void RetainsAndReloadsOnlyTheNewestFifty()
    {
        using var folder = new TestFolder();
        var history = new EncounterHistory(folder.Path, ex => throw ex);
        for (var i = 0; i < 52; i++)
            history.Add(Encounter(i));

        var reloaded = new EncounterHistory(folder.Path, ex => throw ex);
        Assert.Equal(50, reloaded.Encounters.Count);
        Assert.Equal("51", reloaded.Encounters[0].Combatants[0].Name);
        Assert.Equal("2", reloaded.Encounters[49].Combatants[0].Name);
    }

    [Fact]
    public void ArchivesOnceAcrossExpiryResetAndUnloadAndSplitsQueuedEncounters()
    {
        using var folder = new TestFolder();
        var history = new EncounterHistory(folder.Path, ex => throw ex);
        var recorder = new EncounterRecorder(history);
        recorder.Record(1, "First", 100, 30, 0, 19, "PLD");
        recorder.RecordUnattributed(12, 4, 1);
        recorder.SaveIfExpired(16);
        recorder.SaveIfExpired(20);
        recorder.Record(1, "First", 5, 0, 2);
        recorder.RecordUnattributed(3, 0, 3);
        Assert.Single(history.Encounters);
        Assert.Equal(105, history.Encounters[0].Combatants[0].Damage);
        Assert.Equal(15, history.Encounters[0].UnattributedDamage);
        recorder.Record(2, "Second", 200, 0, 18);
        recorder.Record(3, "Third", 300, 0, 33);
        recorder.Reset();
        recorder.SaveCurrent();

        var reloaded = new EncounterHistory(folder.Path, ex => throw ex);
        Assert.Equal(3, reloaded.Encounters.Count);
        Assert.Equal("Third", reloaded.Encounters[0].Combatants[0].Name);
        Assert.Equal("Second", reloaded.Encounters[1].Combatants[0].Name);
        Assert.Equal("PLD", reloaded.Encounters[2].Combatants[0].JobAbbreviation);
        Assert.Equal(4, reloaded.Encounters[2].UnattributedHealing);
    }

    [Fact]
    public void ConfiguredGapControlsExpirySplittingAndUnattributedTicks()
    {
        using var folder = new TestFolder();
        var history = new EncounterHistory(folder.Path, ex => throw ex);
        var recorder = new EncounterRecorder(history);
        recorder.Meter.EncounterGapSeconds = 30;
        recorder.Record(1, "First", 100, 0, 0);
        recorder.RecordUnattributed(10, 0, 20);
        recorder.SaveIfExpired(49);
        Assert.Empty(history.Encounters);
        recorder.SaveIfExpired(50);
        Assert.Single(history.Encounters);
        recorder.Record(2, "Second", 50, 0, 50);
        recorder.Reset();
        Assert.Equal(2, history.Encounters.Count);
        Assert.Equal(10, history.Encounters[1].UnattributedDamage);
        Assert.Equal("Second", history.Encounters[0].Combatants[0].Name);
    }

    [Fact]
    public void ChangingGapAppliesToCurrentEncounter()
    {
        using var folder = new TestFolder();
        var recorder = new EncounterRecorder(new EncounterHistory(folder.Path, ex => throw ex));
        recorder.Record(1, "First", 100, 0, 0);
        recorder.Meter.EncounterGapSeconds = 5;
        Assert.True(recorder.Meter.Active(4.99));
        Assert.False(recorder.Meter.Active(5));
        recorder.Record(2, "Second", 50, 0, 5);
        Assert.Single(recorder.Meter.Entries);
        Assert.Throws<ArgumentOutOfRangeException>(() => recorder.Meter.EncounterGapSeconds = 0);
    }

    [Fact]
    public void SavedPlayerMarkerAndDamageRankingSurviveReloadAndLateUpdates()
    {
        using var folder = new TestFolder();
        var history = new EncounterHistory(folder.Path, ex => throw ex);
        var recorder = new EncounterRecorder(history);
        recorder.Record(1, "You", 50, 20, 0, isLocalPlayer: true);
        recorder.Record(2, "Other", 100, 0, 1);
        recorder.SaveIfExpired(16);
        recorder.Record(1, "You", 75, 0, 2);

        var encounter = new EncounterHistory(folder.Path, ex => throw ex).Encounters[0];
        Assert.Equal("You", encounter.Combatants[0].Name);
        Assert.True(encounter.Combatants[0].IsCurrentOrRecordedPlayer(null));
        Assert.False(encounter.Combatants[1].IsCurrentOrRecordedPlayer("Other"));
    }

    [Fact]
    public void SavedEncounterKeepsDutyStartDateAndDurationAfterLateUpdates()
    {
        using var folder = new TestFolder();
        var history = new EncounterHistory(folder.Path, ex => throw ex);
        var recorder = new EncounterRecorder(history);
        var dutyDate = new DateTimeOffset(2026, 12, 4, 5, 0, 0, TimeSpan.Zero);
        recorder.Record(1, "Player", 100, 0, 10, recordedAt: dutyDate);
        recorder.Record(1, "Player", 50, 0, 14, recordedAt: dutyDate.AddSeconds(4), currentDutyName: "Example Duty");
        Assert.Equal("Example Duty", recorder.DutyName);
        recorder.SaveCurrent();
        recorder.Record(1, "Player", 25, 0, 15, recordedAt: dutyDate.AddSeconds(5), currentDutyName: "Other Duty");

        var encounter = new EncounterHistory(folder.Path, ex => throw ex).Encounters[0];
        Assert.Equal(dutyDate, encounter.StartedAt);
        Assert.Equal(5, encounter.Duration);
        Assert.Equal("Example Duty", encounter.DutyName);
        Assert.Equal(175, encounter.Combatants[0].Damage);
    }

    [Fact]
    public void DutyNameDoesNotCarryOverToTheNextEncounterOrAfterReset()
    {
        using var folder = new TestFolder();
        var history = new EncounterHistory(folder.Path, ex => throw ex);
        var recorder = new EncounterRecorder(history);
        recorder.Record(1, "Player", 100, 0, 0, currentDutyName: "First Duty");
        recorder.Record(1, "Player", 100, 0, 15);
        recorder.Reset();
        recorder.Record(1, "Player", 100, 0, 16, currentDutyName: "Second Duty");
        recorder.Reset();

        var encounters = new EncounterHistory(folder.Path, ex => throw ex).Encounters;
        Assert.Equal("Second Duty", encounters[0].DutyName);
        Assert.Null(encounters[1].DutyName);
        Assert.Equal("First Duty", encounters[2].DutyName);
    }

    [Fact]
    public void SavesHighestHpDamagedEnemyAndUpdatesArchivedEncounter()
    {
        using var folder = new TestFolder();
        var history = new EncounterHistory(folder.Path, ex => throw ex);
        var recorder = new EncounterRecorder(history);
        recorder.Record(1, "Player", 100, 0, 0, enemy: new EncounterEnemy("Add", 1000));
        recorder.Record(1, "Player", 0, 100, 1, enemy: new EncounterEnemy("Friendly", 10000));
        recorder.Record(1, "Player", 100, 0, 2, enemy: new EncounterEnemy("Boss", 5000));
        Assert.Equal("Boss", recorder.BossName);
        recorder.SaveCurrent();
        recorder.Record(1, "Player", 100, 0, 3, enemy: new EncounterEnemy("Another add", 2000));
        recorder.Record(1, "Player", 100, 0, 4, enemy: new EncounterEnemy("Final boss", 8000));
        Assert.Equal("Final boss", recorder.BossName);

        var encounter = new EncounterHistory(folder.Path, ex => throw ex).Encounters[0];
        Assert.Equal("Final boss", encounter.BossName);
        Assert.Equal(400, encounter.Combatants[0].Damage);
        Assert.Equal(100, encounter.Combatants[0].Healing);
    }

    [Fact]
    public void EnemyNameDoesNotCarryOverAcrossEncounterSplitsOrReset()
    {
        using var folder = new TestFolder();
        var history = new EncounterHistory(folder.Path, ex => throw ex);
        var recorder = new EncounterRecorder(history);
        recorder.Record(1, "Player", 100, 0, 0, currentDutyName: "First duty", enemy: new EncounterEnemy("First", 1000));
        recorder.Record(1, "Player", 100, 0, 15, enemy: new EncounterEnemy("", 10000));
        Assert.Null(recorder.DutyName);
        Assert.Null(recorder.BossName);
        recorder.Record(1, "Player", 100, 0, 16, enemy: new EncounterEnemy("No HP", 0));
        recorder.Reset();
        recorder.Record(1, "Player", 100, 0, 17, currentDutyName: "Second duty", enemy: new EncounterEnemy("Second", 10));
        recorder.Reset();
        Assert.Null(recorder.DutyName);
        Assert.Null(recorder.BossName);

        var encounters = new EncounterHistory(folder.Path, ex => throw ex).Encounters;
        Assert.Equal("Second", encounters[0].BossName);
        Assert.Null(encounters[1].BossName);
        Assert.Equal("First", encounters[2].BossName);
    }

    [Fact]
    public void OlderHistoryFallsBackToCurrentCharacterName()
    {
        using var folder = new TestFolder();
        File.WriteAllText(folder.Path,
            """[{"SavedAt":"2026-01-01T00:00:00+00:00","Duration":1,"Combatants":[{"Name":"Player","JobId":19,"JobAbbreviation":"PLD","Damage":100,"Healing":0}],"UnattributedDamage":0,"UnattributedHealing":0}]""");
        var encounter = new EncounterHistory(folder.Path, ex => throw ex).Encounters[0];
        var actor = encounter.Combatants[0];

        Assert.Null(encounter.DutyName);
        Assert.Null(encounter.StartedAt);
        Assert.Null(encounter.BossName);
        Assert.True(actor.IsCurrentOrRecordedPlayer("Player"));
        Assert.False(actor.IsCurrentOrRecordedPlayer("Someone Else"));
        Assert.False(actor.IsCurrentOrRecordedPlayer(null));
    }

    [Fact]
    public void HistoryWithDutyNameButWithoutBossNameLoads()
    {
        using var folder = new TestFolder();
        File.WriteAllText(folder.Path,
            """[{"SavedAt":"2026-01-01T00:00:00+00:00","StartedAt":"2026-01-01T00:00:00+00:00","DutyName":"Example Duty","Duration":2,"Combatants":[],"UnattributedDamage":0,"UnattributedHealing":0}]""");

        var encounter = new EncounterHistory(folder.Path, ex => throw ex).Encounters[0];
        Assert.Equal("Example Duty", encounter.DutyName);
        Assert.Null(encounter.BossName);
        Assert.Null(encounter.Deaths);
    }

    [Fact]
    public void DeathsAndRecentPossibleCausesAreSavedAndUpdatedAfterArchiving()
    {
        using var folder = new TestFolder();
        var history = new EncounterHistory(folder.Path, ex => throw ex);
        var recorder = new EncounterRecorder(history);
        var time = DateTimeOffset.UtcNow;
        recorder.Record(1, "Player", 100, 0, 0);
        recorder.RecordIncomingDamage(1, 1, "Enemy attack");
        recorder.SaveCurrent();
        recorder.RecordDeath(1, "Player", 2, 19, "PLD", true, time, "Duty");
        recorder.RecordIncomingDamage(1, 3, "Previous attack");
        recorder.RecordIncomingDamage(1, 4, null);
        recorder.RecordDeath(1, "Player", 5, 19, "PLD", true, time, "Duty");
        recorder.RecordIncomingDamage(2, 6, "Old attack");
        recorder.RecordDeath(2, "Other", 12, 0, "", false, time, "Duty");

        var encounter = new EncounterHistory(folder.Path, ex => throw ex).Encounters[0];
        Assert.Equal(3, encounter.Deaths!.Count);
        Assert.Equal("Enemy attack", encounter.Deaths[0].LastDamageAction);
        Assert.Null(encounter.Deaths[1].LastDamageAction);
        Assert.Null(encounter.Deaths[2].LastDamageAction);
        Assert.Equal("Other", encounter.Deaths[2].PlayerName);
        Assert.Equal(100, encounter.Combatants[0].Damage);
    }

    [Fact]
    public void PossibleCauseMustBelongToTheDeceasedAndPrecedeTheDeath()
    {
        using var folder = new TestFolder();
        var recorder = new EncounterRecorder(new EncounterHistory(folder.Path, ex => throw ex));
        var time = DateTimeOffset.UtcNow;
        recorder.RecordIncomingDamage(1, 10, "Other player's hit");
        recorder.RecordIncomingDamage(2, 12, "Later hit");
        recorder.RecordDeath(2, "Player", 11, 0, "", false, time, null);
        Assert.Null(recorder.Deaths[0].LastDamageAction);
    }

    [Fact]
    public void DeathCanStartAnEncounterAndDoesNotCarryAcrossResetOrGap()
    {
        using var folder = new TestFolder();
        var history = new EncounterHistory(folder.Path, ex => throw ex);
        var recorder = new EncounterRecorder(history);
        var time = DateTimeOffset.UtcNow;
        recorder.RecordIncomingDamage(1, 0, "Opening attack");
        recorder.RecordDeath(1, "Player", 1, 19, "PLD", true, time, "Duty");
        Assert.Single(recorder.Deaths);
        recorder.Record(1, "Player", 100, 0, 16);
        Assert.Empty(recorder.Deaths);
        recorder.RecordDeath(1, "Player", 17, 19, "PLD", true, time, "Duty");
        recorder.Reset();
        Assert.Empty(recorder.Deaths);
        recorder.RecordDeath(1, "Player", 18, 19, "PLD", true, time, "Duty");
        recorder.Reset();

        var encounters = new EncounterHistory(folder.Path, ex => throw ex).Encounters;
        Assert.Equal("Opening attack", encounters[2].Deaths![0].LastDamageAction);
        Assert.Null(encounters[1].Deaths![0].LastDamageAction);
        Assert.Null(encounters[0].Deaths![0].LastDamageAction);
    }

    [Fact]
    public void CorruptHistoryIsPreservedAndSavingIsBlocked()
    {
        using var folder = new TestFolder();
        File.WriteAllText(folder.Path, "{broken");
        var errors = new List<Exception>();
        var history = new EncounterHistory(folder.Path, errors.Add);
        history.Add(Encounter(1));
        history.Save();

        Assert.Single(errors);
        Assert.NotNull(history.Error);
        Assert.False(history.CanSave);
        Assert.Equal("{broken", File.ReadAllText(folder.Path));
    }

    [Fact]
    public void FailedWriteCanBeRetriedWithoutLosingEncounter()
    {
        using var folder = new TestFolder();
        var errors = new List<Exception>();
        var history = new EncounterHistory(folder.Path, errors.Add);
        Directory.CreateDirectory(folder.Path);
        history.Add(Encounter(1));
        Assert.True(history.IsDirty);
        Assert.NotNull(history.Error);
        Assert.NotEmpty(errors);

        Directory.Delete(folder.Path);
        history.Save();
        Assert.False(history.IsDirty);
        Assert.Null(history.Error);
        Assert.Single(new EncounterHistory(folder.Path, ex => throw ex).Encounters);
    }

    private static SavedEncounter Encounter(int number) =>
        new(DateTimeOffset.Now, 1, [new SavedCombatant(number.ToString(), 19, "PLD", number, 0)], 0, 0);

    private sealed class TestFolder : IDisposable
    {
        private readonly string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "DPSCheckBuddyTests-" + Guid.NewGuid());
        public string Path => System.IO.Path.Combine(directory, "history.json");

        public TestFolder() => Directory.CreateDirectory(directory);

        public void Dispose() => Directory.Delete(directory, true);
    }
}
