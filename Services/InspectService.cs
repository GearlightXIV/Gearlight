using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Gearlight.Services;

/// <summary>Everything Gearlight shows about an inspected player, copied while the game's Examine data is loaded.</summary>
public sealed record InspectSnapshot(
    uint EntityId,
    string Name,
    string World,
    GearsetInfo Gearset,          // synthetic gearset (job, level, average item level, the examined gear)
    CustomizeData Customize,
    bool HideVieraEars,
    string? FreeCompanyTag,
    string? FreeCompanyName,
    string? SearchComment);

/// <summary>
/// Gearlight Inspect: when the game's Examine window ("CharacterInspect") opens and its data has arrived, copies the
/// inspected player's look (from the actor in the world — Examine needs them nearby) and full gear (the Examine
/// inventory: glamours, dyes, materia), closes the game's window and hands the snapshot to Gearlight.
/// Disabled with <c>Configuration.UseGearlightInspect</c>.
/// </summary>
public sealed unsafe class InspectService : IDisposable
{
    private const string AddonName = "CharacterInspect";
    private readonly IGameGui _gameGui;
    private readonly IObjectTable _objectTable;
    private readonly ITargetManager _targets;
    private readonly IAddonLifecycle _lifecycle;

    // The game refreshes its Examine window when the server data arrives: that is the "data is here" signal.
    private DateTime _windowSetupAt = DateTime.MinValue;
    private DateTime _dataRefreshAt = DateTime.MinValue;
    private ulong _sigAtSetup;
    private readonly GameDataService _gameData;
    private readonly Configuration _config;
    private readonly IPluginLog _log;

    private uint _handledEntityId;
    private int _readyFrames;
    private ulong _lastSig;          // Examine container contents at the previous snapshot
    private ulong _pendingSig;       // contents seen last frame (stability check)
    private uint _pendingKey;
    private DateTime _pendingSince;
    private (short X, short Y)? _savedPos;
    private bool _keptOpen;

    private void RestoreWindow(AtkUnitBase* addon)
    {
        if (_savedPos is { } p) addon->SetPosition(p.X, p.Y);
        addon->SetAlpha(255);
        _savedPos = null;
    }

    /// <summary>Gearlight's Examine ended: put the hidden game window back where it was and close it.</summary>
    public void CloseGameWindow()
    {
        var wasKeptOpen = _keptOpen;
        _keptOpen = false;
        if (!wasKeptOpen && _savedPos == null) return;
        try
        {
            var ptr = _gameGui.GetAddonByName(AddonName, 1);
            if (ptr.Address != 0)
            {
                var addon = (AtkUnitBase*)ptr.Address;
                if (_savedPos is { } p) addon->SetPosition(p.X, p.Y);
                if (!wasKeptOpen) addon->SetAlpha(255);
            }
            _savedPos = null;
            if (wasKeptOpen)
            {
                var agent = AgentInspect.Instance();
                if (agent != null && agent->AgentInterface.IsAgentActive()) agent->AgentInterface.Hide();
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "[Gearlight] Inspect: falha ao fechar a janela do jogo");
        }
    }

    public void OnLogout()
    {
        CloseGameWindow();
        _readyFrames = 0;
        _handledEntityId = 0;
        _pendingKey = 0;
        _pendingSig = 0;
        _lastSig = 0;
        _sigAtSetup = 0;
        _dataRefreshAt = DateTime.MinValue;
        _windowSetupAt = DateTime.MinValue;
        _savedPos = null;
    }

    /// <summary>Raised on the framework thread with a fresh snapshot.</summary>
    public event Action<InspectSnapshot>? Inspected;

    /// <summary>The game's Examine window received a player's data: its 3D model is about to load.</summary>
    public event Action? GameWindowLoading;

    public InspectService(IGameGui gameGui, IObjectTable objectTable, ITargetManager targets, IAddonLifecycle lifecycle, GameDataService gameData, Configuration config, IPluginLog log)
    {
        _gameGui = gameGui;
        _objectTable = objectTable;
        _targets = targets;
        _lifecycle = lifecycle;
        _lifecycle.RegisterListener(AddonEvent.PostSetup, AddonName, OnWindowSetup);
        _lifecycle.RegisterListener(AddonEvent.PostRefresh, AddonName, OnWindowData);
        _lifecycle.RegisterListener(AddonEvent.PostRequestedUpdate, AddonName, OnWindowData);
        _gameData = gameData;
        _config = config;
        _log = log;
    }

    public void Dispose()
    {
        CloseGameWindow();
        _lifecycle.UnregisterListener(AddonEvent.PostSetup, AddonName, OnWindowSetup);
        _lifecycle.UnregisterListener(AddonEvent.PostRefresh, AddonName, OnWindowData);
        _lifecycle.UnregisterListener(AddonEvent.PostRequestedUpdate, AddonName, OnWindowData);
    }

    private void OnWindowSetup(AddonEvent type, AddonArgs args)
    {
        try
        {
            _windowSetupAt = DateTime.UtcNow;
            _dataRefreshAt = DateTime.MinValue;

            // Hide the game's window right as it is created, before its first frame is drawn (hiding it later in
            // Update let it flash for a frame behind Gearlight).
            if (_config.UseGearlightInspect && args.Addon.Address != 0)
            {
                var addon = (AtkUnitBase*)args.Addon.Address;
                _savedPos = (addon->X, addon->Y);
                addon->SetAlpha(0);
                addon->SetPosition(-4000, -4000);
            }

            var invMgr = InventoryManager.Instance();
            var c = invMgr != null ? invMgr->GetInventoryContainer(InventoryType.Examine) : null;
            _sigAtSetup = c != null && c->IsLoaded ? Signature(c) : 0;
            _log.Debug("[Gearlight] Inspect: janela do jogo criada.");
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "[Gearlight] Inspect: falha no PostSetup da janela.");
        }
    }

    private void OnWindowData(AddonEvent type, AddonArgs args)
    {
        // a refresh right as the window is created is the empty "loading" state, not the data
        if (DateTime.UtcNow - _windowSetupAt < TimeSpan.FromMilliseconds(50)) return;
        _dataRefreshAt = DateTime.UtcNow;
        _log.Debug($"[Gearlight] Inspect: janela do jogo atualizada ({type}).");
        GameWindowLoading?.Invoke();
    }

    public void Update()
    {
        if (!_config.UseGearlightInspect)
        {
            if (_keptOpen || _savedPos != null)
            {
                try
                {
                    var p = _gameGui.GetAddonByName(AddonName, 1);
                    if (p.Address != 0) RestoreWindow((AtkUnitBase*)p.Address);
                    else _savedPos = null;
                }
                catch { _savedPos = null; }
                _keptOpen = false;
            }
            return;
        }
        AtkUnitBase* addon = null;
        try
        {
            var ptr = _gameGui.GetAddonByName(AddonName, 1);
            addon = ptr.Address != 0 ? (AtkUnitBase*)ptr.Address : null;
            var agent = AgentInspect.Instance();
            if (addon == null || !addon->IsVisible || agent == null)
            {
                _readyFrames = 0;
                _handledEntityId = 0;
                _pendingKey = 0;
                // keep the position saved by OnWindowSetup while the window is still coming up
                if (DateTime.UtcNow - _windowSetupAt > TimeSpan.FromSeconds(2)) _savedPos = null;
                return;
            }

            // Keep the game's window out of sight while its data loads (it's closed right after the snapshot).
            if (_savedPos == null)
            {
                _savedPos = (addon->X, addon->Y);
                addon->SetAlpha(0);
                addon->SetPosition(-4000, -4000);
            }

            // CurrentEntityId / RequestEntityId can read 0xE0000000 ("invalid") on the first frames before settling;
            // fall back to the resolved world object's EntityId so settling to the real id never re-triggers Inspect!
            var obj = FindInspected(agent);
            var entityId = agent->CurrentEntityId is not (0 or 0xE0000000)
                ? agent->CurrentEntityId
                : agent->RequestEntityId is not (0 or 0xE0000000)
                    ? agent->RequestEntityId
                    : (obj?.EntityId ?? 0u);
            var key = entityId is not (0 or 0xE0000000) ? entityId : 1u;
            if (key == _handledEntityId) return;

            var invMgr = InventoryManager.Instance();
            var container = invMgr != null ? invMgr->GetInventoryContainer(InventoryType.Examine) : null;
            var loaded = container != null && container->IsLoaded && HasAnyItem(container);
            var sig = loaded ? Signature(container) : 0;

            if (key != _pendingKey)
            {
                var switchedInPlace = _pendingKey != 0;
                _pendingKey = key;
                _pendingSince = DateTime.UtcNow;
                if (switchedInPlace)
                {
                    _dataRefreshAt = DateTime.MinValue;
                    _sigAtSetup = sig;
                }
                _readyFrames = 0;
            }

            // The Examine container still holds the PREVIOUS player's gear until the new data arrives: wait until its
            // contents differ from the last snapshot and stay the same for a few frames. Two players in identical gear
            // never "change", so after 3 s stable contents are accepted anyway.
            _readyFrames = loaded && sig == _pendingSig ? _readyFrames + 1 : 0;
            _pendingSig = sig;
            if (_readyFrames < 6) return;

            // Main signal: the game refreshed its Examine window after this inspect request started = the server data
            // has arrived (the same moment the game's own window would show it). Identical gear doesn't matter.
            // Fallback when that event never comes: the old heuristics (contents changed, gear matches the actor's
            // worn models), accepted anyway after 3 s.
            var waited = DateTime.UtcNow - _pendingSince;
            var match = obj is Dalamud.Game.ClientState.Objects.Types.ICharacter && obj.Address != nint.Zero
                ? MatchesWornGear((Character*)obj.Address, container)
                : -1f;
            var dataArrived = _dataRefreshAt > _windowSetupAt && _dataRefreshAt >= _pendingSince - TimeSpan.FromMilliseconds(200);
            if (!dataArrived)
            {
                if (match >= 0f && match < 0.6f && waited < TimeSpan.FromSeconds(3)) return;
                if (sig == _sigAtSetup && sig == _lastSig && waited < TimeSpan.FromSeconds(3)) return;
            }
            _lastSig = sig;

            var snapshot = BuildSnapshot(agent);
            _handledEntityId = snapshot != null && snapshot.EntityId is not (0 or 0xE0000000) ? snapshot.EntityId : key;
            _log.Information($"[Gearlight] Inspect: {snapshot?.Name ?? "?"} (current {agent->CurrentEntityId:X}, request {agent->RequestEntityId:X}, status {agent->FetchCharacterDataStatus}, modelos batendo {match:P0}, espera {waited.TotalSeconds:F1} s, sinal do jogo {(dataArrived ? "sim" : "não")}).");

            // No snapshot: give the game's own window back (never leave it invisible).
            if (snapshot == null)
            {
                RestoreWindow(addon);
                return;
            }
            // Gearlight shows the player: the game's window stays open but hidden while Gearlight's Examine is up.
            // Its CharaView is the one Penumbra resolves to the examined player (their synced mods, never ours), so
            // the stage displays that render; CloseGameWindow ends it.
            _keptOpen = true;
            Inspected?.Invoke(snapshot);
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "[Gearlight] Inspect: falha ao ler os dados do Examine.");
            if (addon != null && _savedPos != null)
            {
                try { RestoreWindow(addon); } catch { _savedPos = null; }
            }
            _handledEntityId = uint.MaxValue - 1; // don't retry every frame for this window
        }
    }

    // Examine slot -> DrawData.EquipmentModelIds index (head, body, hands, legs, feet, ears, neck, wrists, rings)
    private static readonly (int Slot, int Model)[] ArmorSlots =
        [(2, 0), (3, 1), (4, 2), (6, 3), (7, 4), (8, 5), (9, 6), (10, 7), (11, 8), (12, 9)];

    /// <summary>Share (0..1) of the actor's visible armor pieces whose model matches the examined item (glamour first).</summary>
    private float MatchesWornGear(Character* chara, InventoryContainer* c)
    {
        if (chara == null) return -1f;
        var models = chara->DrawData.EquipmentModelIds;
        int compared = 0, same = 0;
        foreach (var (slot, mi) in ArmorSlots)
        {
            if (mi >= models.Length || slot >= c->Size) continue;
            var worn = models[mi];
            if (worn.Id == 0) continue; // hidden / empty on the actor (e.g. hat hidden)
            var it = c->GetInventorySlot(slot);
            if (it == null || it->ItemId == 0) { compared++; continue; }
            var shown = it->GlamourId != 0 ? it->GlamourId : it->ItemId;
            var model = _gameData.GetItemModelMain(shown);
            compared++;
            if ((ushort)(model & 0xFFFF) == worn.Id && (byte)((model >> 16) & 0xFF) == worn.Variant) same++;
        }
        return compared == 0 ? -1f : same / (float)compared;
    }

    /// <summary>Hash of the container's items, glamours and dyes.</summary>
    private static ulong Signature(InventoryContainer* c)
    {
        ulong h = 1469598103934665603UL;
        for (var i = 0; i < c->Size; i++)
        {
            var it = c->GetInventorySlot(i);
            if (it == null) continue;
            h = (h ^ it->ItemId) * 1099511628211UL;
            h = (h ^ it->GlamourId) * 1099511628211UL;
            h = (h ^ ((ulong)it->GetStain(0) << 8 | it->GetStain(1))) * 1099511628211UL;
        }
        return h;
    }

    private static bool HasAnyItem(InventoryContainer* c)
    {
        for (var i = 0; i < c->Size; i++)
            if (c->GetInventorySlot(i) is var s && s != null && s->ItemId != 0) return true;
        return false;
    }

    /// <summary>The inspected player in the world: examine request / current id, then the current target.</summary>
    private Dalamud.Game.ClientState.Objects.Types.IGameObject? FindInspected(AgentInspect* agent)
    {
        foreach (var id in new[] { agent->RequestEntityId, agent->CurrentEntityId })
            if (id is not (0 or 0xE0000000) && _objectTable.SearchByEntityId(id) is { Address: not 0 } o)
                return o;
        if (_targets.Target is Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter t) return t;
        if (_targets.SoftTarget is Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter st) return st;
        return null;
    }

    private InspectSnapshot? BuildSnapshot(AgentInspect* agent)
    {
        var obj = FindInspected(agent);
        // Appearance: the actor in the world, or the copy the game's own Examine preview built.
        Character* chara = obj is Dalamud.Game.ClientState.Objects.Types.ICharacter && obj.Address != nint.Zero
            ? (Character*)obj.Address
            : null;
        if (chara == null)
        {
            var viewChara = agent->CharaView.GetCharacter();
            if (viewChara != null) chara = viewChara;
        }
        if (chara == null) return null;
        var entityId = obj?.EntityId ?? 0;
        var name = obj?.Name.TextValue ?? chara->NameString;

        var classJobId = chara->CharacterData.ClassJob;
        var (jobName, jobAbbr, iconId, role) = _gameData.GetJobInfo(classJobId);
        var slots = _gameData.ReadContainerSlots(InventoryType.Examine);
        var gear = slots.Where(s => s.ItemId != 0 && s.SlotIndex != 5 && s.SlotIndex != 13).ToList();
        // Average item level as the game computes it: a two-handed weapon (no off-hand) counts twice.
        var ilvSum = gear.Sum(s => (int)s.ItemLevel);
        var count = 12;
        if (!slots.Any(s => s.SlotIndex == 1 && s.ItemId != 0))
            ilvSum += (int)(slots.FirstOrDefault(s => s.SlotIndex == 0)?.ItemLevel ?? 0);
        var avgIlv = (short)(ilvSum / count);

        var draw = &chara->DrawData;
        var gs = new GearsetInfo(
            Id: GameDataService.InspectGearsetId,
            Name: name,
            ClassJobId: classJobId,
            JobAbbreviation: jobAbbr,
            JobName: jobName,
            JobLevel: chara->CharacterData.Level,
            ItemLevel: avgIlv,
            JobIconId: iconId,
            Role: role,
            GlamourPlateLink: 0,
            IsEquipped: false,
            HeadgearVisible: !draw->IsHatHidden,
            WeaponsVisible: !draw->IsWeaponHidden,
            VisorEnabled: draw->IsVisorToggled,
            Slots: slots,
            GlassesId0: draw->GlassesIds.Length > 0 ? draw->GlassesIds[0] : (ushort)0,
            GlassesId1: draw->GlassesIds.Length > 1 ? draw->GlassesIds[1] : (ushort)0);

        var world = obj is Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter pc ? pc.HomeWorld.ValueNullable?.Name.ExtractText() ?? string.Empty : string.Empty;
        var fcTag = obj is Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter pc2 ? pc2.CompanyTag.TextValue : null;
        var fcName = agent->FreeCompany.GuildName.ToString();
        var comment = agent->SearchComment.ToString();
        _log.Information($"[Gearlight] Inspect diag: nível struct={chara->CharacterData.Level}, nível Dalamud={(obj as Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter)?.Level}, job={classJobId}, iLv médio={avgIlv}, fonte={(obj != null ? "mundo" : "prévia do Examine")}.");

        return new InspectSnapshot(entityId, name, world, gs, draw->CustomizeData, draw->VieraEarsHidden,
            string.IsNullOrWhiteSpace(fcTag) ? null : fcTag,
            string.IsNullOrWhiteSpace(fcName) ? null : fcName.Trim(),
            string.IsNullOrWhiteSpace(comment) ? null : comment);
    }

    /// <summary>Builds a local-player Examine snapshot so the user can preview their own uploaded Showcase as others see it.</summary>
    public InspectSnapshot? BuildLocalSnapshot()
    {
        var lp = _objectTable.LocalPlayer;
        if (lp == null || lp.Address == nint.Zero) return null;
        var chara = (Character*)lp.Address;
        var name = lp.Name.TextValue;
        var world = lp.HomeWorld.ValueNullable?.Name.ExtractText() ?? string.Empty;
        var classJobId = chara->CharacterData.ClassJob;
        var (jobName, jobAbbr, iconId, role) = _gameData.GetJobInfo(classJobId);
        var slots = _gameData.ReadLiveEquippedSlots();
        var gear = slots.Where(s => s.ItemId != 0 && s.SlotIndex != 5 && s.SlotIndex != 13).ToList();
        var ilvSum = gear.Sum(s => (int)s.ItemLevel);
        if (!slots.Any(s => s.SlotIndex == 1 && s.ItemId != 0))
            ilvSum += (int)(slots.FirstOrDefault(s => s.SlotIndex == 0)?.ItemLevel ?? 0);
        var avgIlv = (short)(ilvSum / 12);

        var draw = &chara->DrawData;
        var gs = new GearsetInfo(
            Id: GameDataService.InspectGearsetId,
            Name: name,
            ClassJobId: classJobId,
            JobAbbreviation: jobAbbr,
            JobName: jobName,
            JobLevel: chara->CharacterData.Level,
            ItemLevel: avgIlv,
            JobIconId: iconId,
            Role: role,
            GlamourPlateLink: 0,
            IsEquipped: false,
            HeadgearVisible: !draw->IsHatHidden,
            WeaponsVisible: !draw->IsWeaponHidden,
            VisorEnabled: draw->IsVisorToggled,
            Slots: slots,
            GlassesId0: draw->GlassesIds.Length > 0 ? draw->GlassesIds[0] : (ushort)0,
            GlassesId1: draw->GlassesIds.Length > 1 ? draw->GlassesIds[1] : (ushort)0);

        var fcTag = lp.CompanyTag.TextValue;
        return new InspectSnapshot(0, name, world, gs, draw->CustomizeData, draw->VieraEarsHidden,
            string.IsNullOrWhiteSpace(fcTag) ? null : fcTag, null, null);
    }
}
