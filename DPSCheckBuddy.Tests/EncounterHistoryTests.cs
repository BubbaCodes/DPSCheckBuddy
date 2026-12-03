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
