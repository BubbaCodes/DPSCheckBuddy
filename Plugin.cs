using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Threading;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Command;
using Dalamud.Game.ClientState;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Hooking;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Network;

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
    [PluginService] private static IPluginLog Log { get; set; } = null!;

    private delegate void ReceiveDelegate(uint caster, Character* character, Vector3* position,
        ActionEffectHandler.Header* header, ActionEffectHandler.TargetEffects* effects, GameObjectId* targets);
    private delegate void ActorControlDelegate(uint entity, uint category, uint arg1, uint arg2, uint arg3,
        uint arg4, uint arg5, uint arg6, uint arg7, uint arg8, GameObjectId target, byte isRecorded);
    private readonly ConcurrentQueue<CombatEvent> pending = new();
    private readonly CaptureGate capture = new();
    private readonly WindowSystem windows = new("DPSCheckBuddy");
    private readonly MeterWindow window;
    private Hook<ReceiveDelegate>? hook;
    private Hook<ActorControlDelegate>? periodicHook;
    private readonly Configuration config;
    private int queued;
    private int dropped;
    private int displayedGeneration = -1;

    public Plugin()
    {
        config = Interface.GetPluginConfig() as Configuration ?? new Configuration();
        window = new MeterWindow(config, () => Interface.SavePluginConfig(config));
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
        capture.Transition(!territory.IsValid ? CaptureMode.Unknown
            : territory.Value.IsPvpZone ? CaptureMode.Pvp : CaptureMode.Pve);
    }

    private void OnEnterPvp() => capture.Transition(CaptureMode.Pvp);

    private void OnLogout(int type, int code) => capture.Transition(CaptureMode.Unknown);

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
                for (var t = 0; t < header->NumTargets; t++)
                {
                    var entries = effects[t].Effects;
                    for (var i = 0; i < entries.Length; i++)
                    {
                        var effect = entries[i];
                        total += DamageEffect.Amount(effect.Type, effect.Param3, effect.Param4, effect.Value);
                        healing += DamageEffect.Healing(effect.Type, effect.Param3, effect.Param4, effect.Value);
                    }
                }
                if (total > 0 || healing > 0)
                    Enqueue(new CombatEvent(caster, 0, total, healing, false, Now(), token));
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
            if (capture.Accepts(token) && arg2 > 0 && (category == 0x605 || category == 0x604))
                Enqueue(new CombatEvent(arg3, entity, category == 0x605 ? arg2 : 0,
                    category == 0x604 ? arg2 : 0, arg1 == 0, Now(), token));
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
        var token = capture.Snapshot;
        if (displayedGeneration != token)
        {
            displayedGeneration = token;
            window.Meter.Reset();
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
        if (pending.IsEmpty)
            return;
        var names = new Dictionary<uint, string>();
        if (localPlayer != null)
            names[localPlayer.EntityId] = localPlayer.Name.TextValue;
        foreach (var member in Party)
            names[member.EntityId] = member.Name.TextValue;
        if (Party.IsAlliance)
        {
            for (var i = 0; i < 20; i++)
            {
                var member = Party.CreateAllianceMemberReference(Party.GetAllianceMemberAddress(i));
                if (member != null && member.EntityId != 0 && member.EntityId != 0xE0000000)
                    names[member.EntityId] = member.Name.TextValue;
            }
        }

        while (pending.TryDequeue(out var item))
        {
            Interlocked.Decrement(ref queued);
            if (!capture.Accepts(item.CaptureToken))
                continue;
            if (item.Combined)
            {
                if (Condition[ConditionFlag.InCombat] &&
                    (item.Damage > 0 || names.ContainsKey(item.Target)))
                    window.Meter.AddUnattributed(item.Damage, item.Healing, item.At);
                continue;
            }
            if (names.TryGetValue(item.Actor, out var name))
                window.Meter.Add(item.Actor, name, item.Damage,
                    Condition[ConditionFlag.InCombat] ? item.Healing : 0, item.At);
            else if (config.IncludePets && Objects.SearchByEntityId(item.Actor) is IBattleNpc pet &&
                     names.TryGetValue(pet.OwnerId, out var owner))
                window.Meter.Add(item.Actor, $"{pet.Name.TextValue} ({owner})", item.Damage,
                    Condition[ConditionFlag.InCombat] ? item.Healing : 0, item.At);
        }
    }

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
        hook?.Dispose();
        periodicHook?.Dispose();
        windows.RemoveAllWindows();
    }

    private readonly record struct CombatEvent(uint Actor, uint Target, long Damage, long Healing, bool Combined, double At, int CaptureToken);
}

internal sealed class MeterWindow : Window
{
    public DamageMeter Meter { get; } = new();
    public string SourceStatus { get; set; } = "Initializing combat data source...";
    public string PeriodicStatus { get; set; } = "Initializing periodic effect source...";
    public string CaptureStatus { get; set; } = "Waiting for territory information.";
    public bool SourceAvailable { get; set; }
    public bool PeriodicAvailable { get; set; }
    public CaptureMode CurrentMode { get; set; } = CaptureMode.Unknown;
    public uint? LocalPlayerEntityId { get; set; }
    public int Dropped { get; set; }
    private readonly Configuration config;
    private readonly Action save;

    public MeterWindow(Configuration config, Action save) : base("DPS Check Buddy###DPSCheckBuddy")
    {
        this.config = config;
        this.save = save;
        Size = new Vector2(660, 360);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void PreDraw() => ImGui.SetNextWindowBgAlpha(Math.Clamp(config.BackgroundOpacity, 0f, 1f));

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

        if (ImGui.CollapsingHeader("Encounter", ImGuiTreeNodeFlags.DefaultOpen))
            DrawEncounter();

        if (ImGui.CollapsingHeader("Settings"))
        {
            var includePets = config.IncludePets;
            if (ImGui.Checkbox("Include pets (future events)", ref includePets))
            {
                config.IncludePets = includePets;
                save();
            }
            var opacity = config.BackgroundOpacity;
            if (ImGui.SliderFloat("Background opacity", ref opacity, 0f, 1f, "%.2f"))
                config.BackgroundOpacity = opacity;
            if (ImGui.IsItemDeactivatedAfterEdit())
                save();
        }

        if (ImGui.CollapsingHeader("Tracking details"))
        {
            ImGui.TextWrapped(SourceStatus);
            ImGui.TextWrapped(PeriodicStatus);
            ImGui.TextWrapped(CaptureStatus);
            ImGui.TextWrapped("DoT/HoT combined ticks are shown separately and may include other nearby players. Healing includes overheal. Totals may differ from ACT.");
            ImGui.TextWrapped("A 15s gap starts a new encounter.");
        }
    }

    private void DrawEncounter()
    {
        var now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        ImGui.TextUnformatted(Meter.Active(now) ? "Encounter: active" : "Encounter: ended / waiting");
        ImGui.TextUnformatted($"Duration: {Meter.Duration:F1}s (first to last recorded event)");
        if (ImGui.Button("Reset encounter"))
            Meter.Reset();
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
                        ImGui.ColorConvertFloat4ToU32(new Vector4(0.2f, 0.5f, 0.85f, 0.3f)));
                ImGui.TableNextColumn();
                var name = $"{++rank}. {entry.Name}";
                ImGui.TextUnformatted(isLocalPlayer ? $"{name} (You)" : name);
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
}
