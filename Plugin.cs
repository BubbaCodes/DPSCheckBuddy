using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Threading;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Command;
using Dalamud.Game.ClientState;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Hooking;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Network;
using Lumina.Excel;
using BattleNpcSubKind = Dalamud.Game.ClientState.Objects.Enums.BattleNpcSubKind;

namespace DPSCheckBuddy;

public sealed unsafe class Plugin : IDalamudPlugin
{
    [PluginService] private static IDalamudPluginInterface Interface { get; set; } = null!;
    [PluginService] private static ICommandManager Commands { get; set; } = null!;
    [PluginService] private static IFramework Framework { get; set; } = null!;
    [PluginService] private static IGameInteropProvider Interop { get; set; } = null!;
    [PluginService] private static IObjectTable Objects { get; set; } = null!;
    [PluginService] private static IPartyList Party { get; set; } = null!;
    [PluginService] private static ICondition Condition { get; set; } = null!;
    [PluginService] private static IClientState ClientState { get; set; } = null!;
    [PluginService] private static IDutyState DutyState { get; set; } = null!;
    [PluginService] private static IDataManager Data { get; set; } = null!;
    [PluginService] internal static ITextureProvider Textures { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    private delegate void ReceiveDelegate(uint caster, Character* character, Vector3* position,
        ActionEffectHandler.Header* header, ActionEffectHandler.TargetEffects* effects, GameObjectId* targets);
    private delegate void ActorControlDelegate(uint entity, uint category, uint arg1, uint arg2, uint arg3,
        uint arg4, uint arg5, uint arg6, uint arg7, uint arg8, GameObjectId target, byte isRecorded);
    private readonly ConcurrentQueue<CombatEvent> pending = new();
    private readonly CaptureGate capture = new();
    private readonly DutyEntry dutyEntry;
    private readonly WindowSystem windows = new("DPSCheckBuddy");
    private readonly MeterWindow window;
    private Hook<ReceiveDelegate>? hook;
    private Hook<ActorControlDelegate>? periodicHook;
    private readonly Configuration config;
    private readonly Dictionary<uint, string?> actionNames = new();
    private int queued;
    private int dropped;
    private int displayedGeneration = -1;

    public Plugin()
    {
        config = Interface.GetPluginConfig() as Configuration ?? new Configuration();
        dutyEntry = new DutyEntry(ClientState.IsLoggedIn && DutyState.ContentFinderCondition.RowId != 0);
        if (config.EncounterGapSeconds <= 0)
        {
            Log.Warning("Invalid encounter gap in configuration; resetting it to 15 seconds.");
            config.EncounterGapSeconds = DamageMeter.DefaultEncounterGapSeconds;
            Interface.SavePluginConfig(config);
        }
        var history = new EncounterHistory(Path.Combine(Interface.GetPluginConfigDirectory(), "encounter-history.json"),
            ex => Log.Error(ex, "Encounter history I/O failed"));
        window = new MeterWindow(config, () => Interface.SavePluginConfig(config), history);
        windows.AddWindow(window);
        ClientState.ZoneInit += OnZoneInit;
        ClientState.Login += OnLogin;
        ClientState.Logout += OnLogout;
        ClientState.EnterPvP += OnEnterPvp;
        OnLogin();
        try
        {
            var address = (nint)ActionEffectHandler.Addresses.Receive.Value;
            if (address == nint.Zero)
                throw new InvalidOperationException("The action effect address could not be resolved.");
            hook = Interop.HookFromAddress<ReceiveDelegate>(address, Receive);
            hook.Enable();
            window.SourceAvailable = true;
            window.SourceStatus = "Combat data source active.";
        }
        catch (Exception ex)
        {
            hook?.Dispose();
            hook = null;
            Log.Error(ex, "Unable to initialize the combat data source");
            window.SourceStatus = "Combat data unavailable. Check /xllog; the game may have updated.";
        }
        try
        {
            var address = (nint)PacketDispatcher.Addresses.HandleActorControlPacket.Value;
            if (address == nint.Zero)
                throw new InvalidOperationException("The periodic effect address could not be resolved.");
            periodicHook = Interop.HookFromAddress<ActorControlDelegate>(address, ActorControl);
            periodicHook.Enable();
            window.PeriodicAvailable = true;
            window.PeriodicStatus = "Periodic effect source active.";
        }
        catch (Exception ex)
        {
            periodicHook?.Dispose();
            periodicHook = null;
            Log.Error(ex, "Unable to initialize the periodic effect source");
            window.PeriodicStatus = "DoT/HoT data unavailable. Check /xllog; the game may have updated.";
        }
        Commands.AddHandler("/dpsbuddy", new CommandInfo((_, _) => window.Toggle())
        {
            HelpMessage = "Open DPS Check Buddy.",
        });
        Framework.Update += Update;
        Interface.UiBuilder.Draw += windows.Draw;
        Interface.UiBuilder.OpenMainUi += window.Toggle;
        Interface.UiBuilder.OpenConfigUi += window.Toggle;
    }

    private void OnLogin()
    {
        if (ClientState.IsLoggedIn && ClientState.TerritoryType != 0)
            capture.Transition(ClientState.IsPvP ? CaptureMode.Pvp : CaptureMode.Pve);
    }

    private void OnZoneInit(ZoneInitEventArgs args)
    {
        var territory = args.TerritoryType;
        var duty = args.ContentFinderCondition;
        var isBattleDuty = duty.RowId != 0 && duty.IsValid && territory.IsValid &&
                           DutyEntry.IsBattleDuty(duty.Value.ContentType.RowId, duty.Value.PvP || territory.Value.IsPvpZone);
        dutyEntry.OnZoneInit(duty.RowId, isBattleDuty);
        capture.Transition(!territory.IsValid ? CaptureMode.Unknown
            : territory.Value.IsPvpZone ? CaptureMode.Pvp : CaptureMode.Pve);
    }

    private void OnEnterPvp() => capture.Transition(CaptureMode.Pvp);

    private void OnLogout(int type, int code)
    {
        dutyEntry.OnZoneInit(0);
        capture.Transition(CaptureMode.Unknown);
    }

    private void Receive(uint caster, Character* character, Vector3* position, ActionEffectHandler.Header* header,
        ActionEffectHandler.TargetEffects* effects, GameObjectId* targets)
    {
        try
        {
            var token = capture.Snapshot;
            if (capture.Accepts(token) && header != null && effects != null && header->NumTargets <= 32)
            {
                long total = 0;
                long healing = 0;
                List<uint>? damageTargets = null;
                for (var t = 0; t < header->NumTargets; t++)
                {
                    long targetDamage = 0;
                    var entries = effects[t].Effects;
                    for (var i = 0; i < entries.Length; i++)
                    {
                        var effect = entries[i];
                        targetDamage += DamageEffect.Amount(effect.Type, effect.Param3, effect.Param4, effect.Value);
                        healing += DamageEffect.Healing(effect.Type, effect.Param3, effect.Param4, effect.Value);
                    }
                    total += targetDamage;
                    if (targetDamage > 0 && targets != null && targets[t].Type == 0)
                        (damageTargets ??= new List<uint>()).Add(targets[t].ObjectId);
                }
                if (total > 0 || healing > 0)
                    Enqueue(new CombatEvent(caster, 0, total, healing, false, Now(), DateTimeOffset.UtcNow, token,
                        damageTargets?.ToArray(), header->ActionType == 1 ? header->SpellId : 0u));
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to read an action effect");
        }
        finally
        {
            hook!.Original(caster, character, position, header, effects, targets);
        }
    }

    private void ActorControl(uint entity, uint category, uint arg1, uint arg2, uint arg3,
        uint arg4, uint arg5, uint arg6, uint arg7, uint arg8, GameObjectId target, byte isRecorded)
    {
        try
        {
            var token = capture.Snapshot;
            if (capture.Accepts(token))
            {
                if (category == 0x6)
                    Enqueue(new CombatEvent(0, entity, 0, 0, false, Now(), DateTimeOffset.UtcNow, token, IsDeath: true));
                else if (arg2 > 0 && (category == 0x605 || category == 0x604))
                    Enqueue(new CombatEvent(arg3, entity, category == 0x605 ? arg2 : 0,
                        category == 0x604 ? arg2 : 0, arg1 == 0, Now(), DateTimeOffset.UtcNow, token));
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to read a periodic effect");
        }
        finally
        {
            periodicHook!.Original(entity, category, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, target, isRecorded);
        }
    }

    private static double Now() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    private void Enqueue(CombatEvent item)
    {
        if (!capture.Accepts(item.CaptureToken))
            return;
        if (Interlocked.Increment(ref queued) <= 4096)
            pending.Enqueue(item);
        else
        {
            Interlocked.Decrement(ref queued);
            Interlocked.Increment(ref dropped);
        }
    }

    private void Update(IFramework framework)
    {
        var dutyTransition = dutyEntry.Consume();
        if (dutyTransition == DutyTransition.Entered && config.OpenOnDutyEntry)
            window.IsOpen = true;
        else if (dutyTransition == DutyTransition.Exited && config.CloseOnDutyExit)
            window.IsOpen = false;

        var token = capture.Snapshot;
        if (displayedGeneration != token)
        {
            displayedGeneration = token;
            window.ResetEncounter();
        }
        window.CurrentMode = CaptureGate.Mode(token);
        window.CaptureStatus = window.CurrentMode switch
        {
            CaptureMode.Pve => "PvE tracking enabled.",
            CaptureMode.Pvp => "Tracking paused in PvP areas, including the Wolves' Den.",
            _ => "Tracking paused until the current territory is known.",
        };
        window.Dropped = Volatile.Read(ref dropped);
        var localPlayer = Objects.LocalPlayer;
        window.LocalPlayerEntityId = localPlayer?.EntityId;
        window.LocalPlayerName = localPlayer?.Name.TextValue;
        if (pending.IsEmpty)
        {
            window.SaveIfExpired(Now());
            return;
        }
        var players = new Dictionary<uint, PlayerDetails>();
        if (localPlayer != null)
            players[localPlayer.EntityId] = GetPlayerDetails(localPlayer.Name.TextValue, localPlayer.ClassJob);
        foreach (var member in Party)
            players[member.EntityId] = GetPlayerDetails(member.Name.TextValue, member.ClassJob);
        if (Party.IsAlliance)
        {
            for (var i = 0; i < 20; i++)
            {
                var member = Party.CreateAllianceMemberReference(Party.GetAllianceMemberAddress(i));
                if (member != null && member.EntityId != 0 && member.EntityId != 0xE0000000)
                    players[member.EntityId] = GetPlayerDetails(member.Name.TextValue, member.ClassJob);
            }
        }

        var duty = DutyState.ContentFinderCondition;
        var dutyName = duty.RowId != 0 && duty.IsValid ? duty.Value.Name.ToString() : null;
        while (pending.TryDequeue(out var item))
        {
            Interlocked.Decrement(ref queued);
            if (!capture.Accepts(item.CaptureToken))
                continue;
            if (item.IsDeath)
            {
                if (players.TryGetValue(item.Target, out var deceased))
                    window.Recorder.RecordDeath(item.Target, deceased.Name, item.At, deceased.JobId,
                        deceased.JobAbbreviation, item.Target == localPlayer?.EntityId, item.RecordedAt, dutyName);
                continue;
            }
            if (item.Damage > 0)
            {
                if (item.DamageTargets != null)
                {
                    foreach (var target in item.DamageTargets)
                    {
                        if (players.ContainsKey(target))
                            window.Recorder.RecordIncomingDamage(target, item.At, GetEnemyActionName(item));
                    }
                }
                else if (item.Target != 0 && players.ContainsKey(item.Target))
                    window.Recorder.RecordIncomingDamage(item.Target, item.At, null);
            }
            if (item.Combined)
            {
                if (Condition[ConditionFlag.InCombat] &&
                    (item.Damage > 0 || players.ContainsKey(item.Target)))
                    window.Recorder.RecordUnattributed(item.Damage, item.Healing, item.At);
                continue;
            }
            if (players.TryGetValue(item.Actor, out var player))
                window.Recorder.Record(item.Actor, player.Name, item.Damage,
                    Condition[ConditionFlag.InCombat] ? item.Healing : 0, item.At,
                    player.JobId, player.JobAbbreviation, item.Actor == localPlayer?.EntityId, item.RecordedAt, dutyName,
                    FindEncounterEnemy(item));
            else if (config.IncludePets && Objects.SearchByEntityId(item.Actor) is IBattleNpc pet &&
                     players.TryGetValue(pet.OwnerId, out var owner))
                window.Recorder.Record(item.Actor, $"{pet.Name.TextValue} ({owner.Name})", item.Damage,
                    Condition[ConditionFlag.InCombat] ? item.Healing : 0, item.At, recordedAt: item.RecordedAt,
                    currentDutyName: dutyName, enemy: FindEncounterEnemy(item));
        }
        window.SaveIfExpired(Now());
    }

    private string? GetEnemyActionName(CombatEvent item)
    {
        if (item.ActionId == 0 || Objects.SearchByEntityId(item.Actor) is not IBattleNpc npc ||
            npc.BattleNpcKind != BattleNpcSubKind.Combatant)
            return null;
        if (!actionNames.TryGetValue(item.ActionId, out var name))
        {
            var row = Data.GetExcelSheet<Lumina.Excel.Sheets.Action>().GetRowOrDefault(item.ActionId);
            name = row?.Name.ToString();
            if (string.IsNullOrWhiteSpace(name))
                name = null;
            actionNames[item.ActionId] = name;
        }
        return name;
    }

    private static EncounterEnemy? FindEncounterEnemy(CombatEvent item)
    {
        if (item.Damage <= 0)
            return null;
        EncounterEnemy? best = null;
        if (item.DamageTargets != null)
        {
            foreach (var target in item.DamageTargets)
                best = PickEncounterEnemy(best, target);
        }
        else if (item.Target != 0)
            best = PickEncounterEnemy(best, item.Target);
        return best;
    }

    private static EncounterEnemy? PickEncounterEnemy(EncounterEnemy? best, uint target)
    {
        if (Objects.SearchByEntityId(target) is IBattleNpc npc &&
            npc.BattleNpcKind == BattleNpcSubKind.Combatant && npc.MaxHp > 0 &&
            !string.IsNullOrWhiteSpace(npc.Name.TextValue) && (best == null || npc.MaxHp > best.Value.MaxHp))
            return new EncounterEnemy(npc.Name.TextValue, npc.MaxHp);
        return best;
    }

    private static PlayerDetails GetPlayerDetails(string name, RowRef<Lumina.Excel.Sheets.ClassJob> job) =>
        job.IsValid
            ? new PlayerDetails(name, job.RowId, job.Value.Abbreviation.ToString())
            : new PlayerDetails(name, 0, "");

    public void Dispose()
    {
        Framework.Update -= Update;
        Interface.UiBuilder.Draw -= windows.Draw;
        Interface.UiBuilder.OpenMainUi -= window.Toggle;
        Interface.UiBuilder.OpenConfigUi -= window.Toggle;
        ClientState.ZoneInit -= OnZoneInit;
        ClientState.Login -= OnLogin;
        ClientState.Logout -= OnLogout;
        ClientState.EnterPvP -= OnEnterPvp;
        Commands.RemoveHandler("/dpsbuddy");
        window.Recorder.SaveCurrent();
        window.SaveHistory();
        hook?.Dispose();
        periodicHook?.Dispose();
        windows.RemoveAllWindows();
    }

    private readonly record struct CombatEvent(uint Actor, uint Target, long Damage, long Healing, bool Combined,
        double At, DateTimeOffset RecordedAt, int CaptureToken, uint[]? DamageTargets = null,
        uint ActionId = 0, bool IsDeath = false);
    private readonly record struct PlayerDetails(string Name, uint JobId, string JobAbbreviation);
}

internal sealed class MeterWindow : Window
{
    public EncounterRecorder Recorder { get; }
    public DamageMeter Meter => Recorder.Meter;
    public string SourceStatus { get; set; } = "Initializing combat data source...";
    public string PeriodicStatus { get; set; } = "Initializing periodic effect source...";
    public string CaptureStatus { get; set; } = "Waiting for territory information.";
    public bool SourceAvailable { get; set; }
    public bool PeriodicAvailable { get; set; }
    public CaptureMode CurrentMode { get; set; } = CaptureMode.Unknown;
    public uint? LocalPlayerEntityId { get; set; }
    public string? LocalPlayerName { get; set; }
    public int Dropped { get; set; }
    private readonly Configuration config;
    private readonly Action save;
    private readonly EncounterHistory history;
    private readonly HashSet<uint> reportedIconFailures = new();
    private int encounterGapInput;

    public MeterWindow(Configuration config, Action save, EncounterHistory history) : base("DPS Check Buddy###DPSCheckBuddy")
    {
        this.config = config;
        this.save = save;
        this.history = history;
        Recorder = new EncounterRecorder(history);
        Recorder.Meter.EncounterGapSeconds = config.EncounterGapSeconds;
        encounterGapInput = config.EncounterGapSeconds;
        Size = new Vector2(660, 360);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void PreDraw() => ImGui.SetNextWindowBgAlpha(Math.Clamp(config.BackgroundOpacity, 0f, 1f));

    public void SaveIfExpired(double now) => Recorder.SaveIfExpired(now);
    public void ResetEncounter() => Recorder.Reset();
    public void SaveHistory() => history.Save();

    public override void Draw()
    {
        if (!SourceAvailable)
            ImGui.TextWrapped(SourceStatus);
        if (!PeriodicAvailable)
            ImGui.TextWrapped(PeriodicStatus);
        if (CurrentMode != CaptureMode.Pve)
            ImGui.TextWrapped(CaptureStatus);
        if (Dropped > 0)
            ImGui.TextWrapped($"Warning: {Dropped} combat events were dropped; totals may be incomplete.");
        if (history.Error != null)
            ImGui.TextWrapped(history.Error);

        if (ImGui.CollapsingHeader("Settings"))
        {
            var openOnDutyEntry = config.OpenOnDutyEntry;
            if (ImGui.Checkbox("Open window when entering a PvE battle duty", ref openOnDutyEntry))
            {
                config.OpenOnDutyEntry = openOnDutyEntry;
                save();
            }
            var closeOnDutyExit = config.CloseOnDutyExit;
            if (ImGui.Checkbox("Close window when leaving a duty", ref closeOnDutyExit))
            {
                config.CloseOnDutyExit = closeOnDutyExit;
                save();
            }
            var includePets = config.IncludePets;
            if (ImGui.Checkbox("Include pets (future events)", ref includePets))
            {
                config.IncludePets = includePets;
                save();
            }
            if (ImGui.InputInt("Encounter gap (seconds)", ref encounterGapInput) && encounterGapInput > 0)
            {
                config.EncounterGapSeconds = encounterGapInput;
                Meter.EncounterGapSeconds = encounterGapInput;
                save();
            }
            if (encounterGapInput <= 0)
                ImGui.TextWrapped($"Enter a whole number greater than zero. Current gap: {config.EncounterGapSeconds}s.");
            var opacity = config.BackgroundOpacity;
            if (ImGui.SliderFloat("Background opacity", ref opacity, 0f, 1f, "%.2f"))
                config.BackgroundOpacity = opacity;
            if (ImGui.IsItemDeactivatedAfterEdit())
                save();
            var highlight = config.HighlightColor;
            if (ImGui.ColorEdit4("Your row highlight", ref highlight, ImGuiColorEditFlags.AlphaBar))
                config.HighlightColor = highlight;
            if (ImGui.IsItemDeactivatedAfterEdit())
                save();
        }

        if (ImGui.CollapsingHeader("Saved encounters"))
            DrawHistory();

        if (ImGui.CollapsingHeader("Tracking details"))
        {
            ImGui.TextWrapped(SourceStatus);
            ImGui.TextWrapped(PeriodicStatus);
            ImGui.TextWrapped(CaptureStatus);
            ImGui.TextWrapped("DoT/HoT combined ticks are shown separately and may include other nearby players. Healing includes overheal. Totals may differ from ACT.");
            ImGui.TextWrapped($"A {Meter.EncounterGapSeconds}s gap starts a new encounter.");
        }

        if (ImGui.CollapsingHeader("Encounter", ImGuiTreeNodeFlags.DefaultOpen))
            DrawEncounter();
    }

    private void DrawEncounter()
    {
        var now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        ImGui.TextUnformatted(Meter.Active(now) ? "Encounter: active" : "Encounter: ended / waiting");
        if (Meter.HasEntries)
        {
            ImGui.TextUnformatted($"Duty: {Recorder.DutyName ?? "Unknown duty"}");
            ImGui.TextUnformatted($"Boss/enemy: {Recorder.BossName ?? "Unknown"}");
        }
        ImGui.TextUnformatted($"Duration: {Meter.Duration:F1}s (first to last recorded event)");
        DrawDeaths(Recorder.Deaths);
        if (ImGui.Button("Reset encounter"))
            ResetEncounter();
        if (ImGui.BeginTable("damage", 5, ImGuiTableFlags.BordersInnerV))
        {
            ImGui.TableSetupColumn("Player");
            ImGui.TableSetupColumn("Damage");
            ImGui.TableSetupColumn("DPS");
            ImGui.TableSetupColumn("Healing");
            ImGui.TableSetupColumn("HPS");
            ImGui.TableHeadersRow();
            var rank = 0;
            foreach (var entry in Meter.Entries)
            {
                ImGui.TableNextRow();
                var isLocalPlayer = LocalPlayerEntityId == entry.Actor;
                if (isLocalPlayer)
                    ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0,
                        ImGui.ColorConvertFloat4ToU32(Vector4.Clamp(config.HighlightColor, Vector4.Zero, Vector4.One)));
                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{++rank}.");
                ImGui.SameLine();
                if (entry.JobId != 0)
                {
                    DrawJobIcon(entry);
                    ImGui.SameLine();
                }
                ImGui.TextUnformatted(isLocalPlayer ? $"{entry.Name} (You)" : entry.Name);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{entry.Damage:N0}");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{entry.Damage / Meter.Duration:N0}");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{entry.Healing:N0}");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{entry.Healing / Meter.Duration:N0}");
            }
            if (Meter.UnattributedDamage > 0 || Meter.UnattributedHealing > 0)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted("Unattributed ticks");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{Meter.UnattributedDamage:N0}");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted("-");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{Meter.UnattributedHealing:N0}");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted("-");
            }
            ImGui.EndTable();
        }
    }

    private void DrawHistory()
    {
        ImGui.TextWrapped("The latest 50 encounters are saved locally when they end, are reset, or the zone changes.");
        if (history.IsDirty && history.CanSave && ImGui.Button("Retry saving history"))
            history.Save();
        if (history.Encounters.Count == 0)
            ImGui.TextUnformatted("No saved encounters yet.");
        for (var i = 0; i < history.Encounters.Count; i++)
        {
            var encounter = history.Encounters[i];
            ImGui.PushID(i);
            var dutyDate = (encounter.StartedAt ?? encounter.SavedAt).LocalDateTime;
            var dutyName = string.IsNullOrWhiteSpace(encounter.DutyName) ? "Unknown duty" : encounter.DutyName;
            var bossName = string.IsNullOrWhiteSpace(encounter.BossName) ? "Unknown" : encounter.BossName;
            if (ImGui.TreeNode($"{dutyName} | Boss/enemy: {bossName} | Date: {dutyDate:g} | Duration: {encounter.Duration:F1}s"))
            {
                DrawDeaths(encounter.Deaths);
                if (ImGui.BeginTable("saved-combatants", 5, ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.RowBg))
                {
                    ImGui.TableSetupColumn("Player");
                    ImGui.TableSetupColumn("Damage");
                    ImGui.TableSetupColumn("DPS");
                    ImGui.TableSetupColumn("Healing");
                    ImGui.TableSetupColumn("HPS");
                    ImGui.TableHeadersRow();
                    var rank = 0;
                    var duration = Math.Max(1, encounter.Duration);
                    foreach (var actor in encounter.Combatants)
                    {
                        ImGui.TableNextRow();
                        var isLocalPlayer = actor.IsCurrentOrRecordedPlayer(LocalPlayerName);
                        if (isLocalPlayer)
                            ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0,
                                ImGui.ColorConvertFloat4ToU32(Vector4.Clamp(config.HighlightColor, Vector4.Zero, Vector4.One)));
                        ImGui.TableNextColumn();
                        var job = string.IsNullOrEmpty(actor.JobAbbreviation) ? "" : $" [{actor.JobAbbreviation}]";
                        var name = isLocalPlayer ? $"{actor.Name} (You)" : actor.Name;
                        ImGui.TextUnformatted($"{++rank}. {name}{job}");
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted($"{actor.Damage:N0}");
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted($"{actor.Damage / duration:N0}");
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted($"{actor.Healing:N0}");
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted($"{actor.Healing / duration:N0}");
                    }
                    if (encounter.UnattributedDamage > 0 || encounter.UnattributedHealing > 0)
                    {
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted("Unattributed ticks");
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted($"{encounter.UnattributedDamage:N0}");
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted("-");
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted($"{encounter.UnattributedHealing:N0}");
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted("-");
                    }
                    ImGui.EndTable();
                }
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
    }

    private static void DrawDeaths(IReadOnlyList<SavedDeath>? deaths)
    {
        if (deaths == null)
        {
            ImGui.TextUnformatted("Deaths: unavailable for this saved encounter");
            return;
        }
        ImGui.TextUnformatted($"Deaths: {deaths.Count}");
        foreach (var death in deaths)
            ImGui.TextUnformatted($"{death.PlayerName} - last damage (possible cause): {death.LastDamageAction ?? "Unknown"}");
    }

    private void DrawJobIcon(DamageMeter.Entry entry)
    {
        var lookup = new GameIconLookup(entry.JobId + 62000);
        if (Plugin.Textures.TryGetFromGameIcon(lookup, out var texture))
        {
            if (texture.TryGetWrap(out var wrap, out var error) && wrap != null)
            {
                ImGui.Image(wrap.Handle, new Vector2(ImGui.GetTextLineHeight()));
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(entry.JobAbbreviation);
                return;
            }
            if (error != null && reportedIconFailures.Add(entry.JobId))
                Plugin.Log.Warning(error, $"Unable to load class/job icon for {entry.JobId}");
        }
        else if (reportedIconFailures.Add(entry.JobId))
            Plugin.Log.Warning($"Class/job icon not found for {entry.JobId}");
        ImGui.TextUnformatted(string.IsNullOrEmpty(entry.JobAbbreviation) ? "?" : entry.JobAbbreviation);
    }
}
