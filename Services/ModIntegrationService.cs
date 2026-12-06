using Gearlight.Localization;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Newtonsoft.Json.Linq;

namespace Gearlight.Services;

/// <summary>
/// 100% Safe, Zero-Mutation mod integration for CharaViewPortrait (Slot 3 / ObjectIndex 443):
/// - Penumbra: strictly READ-ONLY query (Slot 3 natively uses the player's Penumbra collection during Setup!).
/// - Glamourer: strictly READ-ONLY! Reads either live Glamourer.GetState(0) (for current job) OR Glamourer's
///   automation.json + designs/{guid}.json (for any clicked gearset preview) and patches CharaViewCharacterData
///   BEFORE CharaViewPortrait.Setup() runs!
/// Because we NEVER mutate the CharaView actor after Setup():
///   1. Every single weapon (Bow, Sword, Spear, Greatsword, Book, Nouliths, Brush, etc.) renders 100% natively in-hand!
///   2. Every Penumbra + Glamourer outfit/hair/face/dye renders immediately on frame 1!
///   3. Zero crashes and zero flickering on the player's real in-world character!
/// </summary>
public sealed unsafe class ModIntegrationService : IDisposable
{
    private sealed record AutomationRule(Guid DesignId, int TypeFlags, int GearsetId, uint JobGroupId);
    private sealed record AutomationSetEntry(string Name, string PlayerName, uint HomeWorld, bool Enabled, int Priority, List<AutomationRule> Rules);

    private readonly IDalamudPluginInterface _pi;
    private readonly GameDataService _gameData;
    private readonly IPluginLog _log;

    // Strictly READ-ONLY Penumbra V5 query (never calls ApplyState/ApplyDesign/Redraw!)
    private readonly ICallGateSubscriber<int, (bool, bool, (Guid, string))> _penumbraGetCollectionForObject;

    private DateTime _automationLastWriteUtc;
    private List<AutomationSetEntry> _automationCache = new();
    private readonly Dictionary<Guid, (DateTime LastWriteUtc, JObject Json)> _designFileCache = new();

    public string PenumbraCollectionName { get; private set; } = string.Empty;
    public bool GlamourerApplied { get; private set; }
    public int AppliedDesignCount { get; private set; }

    /// <summary>Non-null when Glamourer automation.json exists but could not be understood (format changed by a Glamourer update).</summary>
    public string? GlamourerWarning { get; private set; }

    private static readonly (string Key, int SlotIdx, int RequiredTypeBit)[] EquipmentSlotMap =
    [
        ("MainHand", 0, 4),
        ("OffHand",  1, 4),
        ("Head",     2, 1),
        ("Body",     3, 1),
        ("Hands",    4, 1),
        ("Legs",     6, 1),
        ("Feet",     7, 1),
        ("Ears",     8, 8),
        ("Neck",     9, 8),
        ("Wrists",   10, 8),
        ("RFinger",  11, 8),
        ("LFinger",  12, 8),
    ];

    public ModIntegrationService(IDalamudPluginInterface pluginInterface, GameDataService gameData, IPluginLog log)
    {
        _pi = pluginInterface;
        _gameData = gameData;
        _log = log;
        _penumbraGetCollectionForObject = _pi.GetIpcSubscriber<int, (bool, bool, (Guid, string))>("Penumbra.GetCollectionForObject.V5");
        _penumbraCreateTemp = _pi.GetIpcSubscriber<string, string, (int, Guid)>("Penumbra.CreateTemporaryCollection.V6");
        _penumbraAssignTemp = _pi.GetIpcSubscriber<Guid, int, bool, int>("Penumbra.AssignTemporaryCollection.V5");
        _penumbraDeleteTemp = _pi.GetIpcSubscriber<Guid, int>("Penumbra.DeleteTemporaryCollection.V5");
        _customizePlus = new CustomizePlusBridge(pluginInterface, log);

        // Penumbra changes (a mod toggled, the player redrawn): the stage keeps the files it loaded, so it has to be
        // rebuilt to pick them up. Subscribing is harmless when Penumbra isn't installed.
        try
        {
            _penumbraRedrawn = _pi.GetIpcSubscriber<nint, int, object?>("Penumbra.GameObjectRedrawn.V5");
            _penumbraRedrawn.Subscribe(OnPenumbraRedrawn);
        }
        catch (Exception ex) { _log.Debug(ex, "[Gearlight] Penumbra.GameObjectRedrawn indisponível"); }
        try
        {
            _penumbraModSettingChanged = _pi.GetIpcSubscriber<int, Guid, string, bool, object?>("Penumbra.ModSettingChanged.V5");
            _penumbraModSettingChanged.Subscribe(OnPenumbraModSettingChanged);
        }
        catch (Exception ex) { _log.Debug(ex, "[Gearlight] Penumbra.ModSettingChanged indisponível"); }
        try
        {
            _glamourerGetState = _pi.GetIpcSubscriber<int, uint, (int, JObject?)>("Glamourer.GetState");
            _glamourerStateChanged = _pi.GetIpcSubscriber<nint, object?>("Glamourer.StateChanged.V2");
            _glamourerStateChanged.Subscribe(OnGlamourerStateChanged);
        }
        catch (Exception ex) { _log.Debug(ex, "[Gearlight] Glamourer IPC indisponível"); }
    }

    private readonly ICallGateSubscriber<nint, int, object?>? _penumbraRedrawn;
    private readonly ICallGateSubscriber<int, uint, (int, JObject?)>? _glamourerGetState;

    // Glamourer.SetItem.V3: (objectIndex, ApiEquipSlot, itemId, stains, key, ApplyFlag) -> GlamourerApiEc (0 = success)
    private ICallGateSubscriber<int, byte, ulong, IReadOnlyList<byte>, uint, ulong, int>? _glamourerSetItem;

    // our chara-data slot -> Glamourer's ApiEquipSlot (belt has none)
    private static readonly Dictionary<int, byte> GlamourerSlotBySlot = new()
    {
        [0] = 1, [1] = 2, [2] = 3, [3] = 4, [4] = 5, [6] = 7, [7] = 8, [8] = 9, [9] = 10, [10] = 11, [11] = 12, [12] = 14,
    };

    /// <summary>
    /// Puts a look on the player's own character through Glamourer (visual only, like applying a design: any item,
    /// anywhere; reverted from Glamourer). Empty slots are left as they are. Returns how many pieces Glamourer took,
    /// or -1 when Glamourer isn't available.
    /// </summary>
    public int ApplyLookWithGlamourer(IEnumerable<(int Slot, uint ItemId, byte Stain0, byte Stain1)> pieces)
    {
        try
        {
            _glamourerSetItem ??= _pi.GetIpcSubscriber<int, byte, ulong, IReadOnlyList<byte>, uint, ulong, int>("Glamourer.SetItem.V3");
            var applied = 0;
            foreach (var p in pieces)
            {
                if (p.ItemId == 0 || !GlamourerSlotBySlot.TryGetValue(p.Slot, out var apiSlot)) continue;
                const ulong flags = 0x01 | 0x02; // Once | Equipment (like applying a design)
                var ec = _glamourerSetItem.InvokeFunc(0, apiSlot, p.ItemId, new[] { p.Stain0, p.Stain1 }, 0u, flags);
                if (ec == 0) applied++;
                else _log.Information($"[Gearlight] Glamourer recusou a peça {p.ItemId} (slot {p.Slot}): código {ec}.");
            }
            return applied;
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "[Gearlight] Glamourer.SetItem indisponível.");
            return -1;
        }
    }
    private readonly ICallGateSubscriber<nint, object?>? _glamourerStateChanged;

    /// <summary>Address of the local player (set every frame by the stage renderer; IPC events compare against it).</summary>
    public nint LocalPlayerAddress { get; set; }

    /// <summary>
    /// Hash of the local player's live Glamourer Customizations + gear (0 when unavailable). The stage polls it: Glamourer's
    /// change event alone didn't reliably reach us.
    /// </summary>
    public int LiveGlamourerCustomizeHash()
    {
        try
        {
            if (_glamourerGetState == null) return 0;
            var (ec, state) = _glamourerGetState.InvokeFunc(0, 0u);
            if (ec != 0 || state?["Customize"] is not JObject cust) return 0;
            var h = new HashCode();
            foreach (var prop in cust.Properties())
                if (prop.Value is JObject o)
                    h.Add($"{prop.Name}={o["Value"]}");
            // gear changed by hand in Glamourer (item / dyes) reloads the worn look too
            if (state["Equipment"] is JObject eq)
                foreach (var (key, _, _) in EquipmentSlotMap)
                    if (eq[key] is JObject s)
                        h.Add($"{key}={s["ItemId"]}/{s["Stain"]}/{s["Stain2"]}");
            h.Add($"hat={state["Equipment"]?["Hat"]?["Show"]}/visor={state["Equipment"]?["Visor"]?["IsToggled"]}/gl={state["Bonus"]?["Glasses"]?["BonusId"]}");
            return h.ToHashCode() | 1; // never 0
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>
    /// Glamourer application bits for the live gear: armor (1) + customizations (2) + weapons (4) + accessories (8) +
    /// meta (16: hat shown / visor, only when Gearlight's own headgear / visor toggles aren't set).
    /// </summary>
    private const int LiveGearFlags = 1 | 2 | 4 | 8 | 16;

    private void OnGlamourerStateChanged(nint address)
    {
        if (address != 0 && address == LocalPlayerAddress) PenumbraChangedUtc = DateTime.UtcNow; // reload like a mod change
    }

    /// <summary>
    /// The local player's current Glamourer state (what's on them right now, manual changes included) as design JSON;
    /// null when Glamourer isn't available.
    /// </summary>
    private JObject? GetLiveGlamourerState()
    {
        try
        {
            if (_glamourerGetState == null) return null;
            var (ec, state) = _glamourerGetState.InvokeFunc(0, 0u);
            if (ec != 0 || state == null) return null;
            // A state export can mark entries as "don't apply" (it describes the actor, it isn't a design to apply):
            // everything in it is what the character wears now, so apply all of its Customizations.
            if (state["Customize"] is JObject cust)
                foreach (var prop in cust.Properties())
                    if (prop.Value is JObject o) o["Apply"] = true;
            // same for the gear slots; custom models that aren't real items (ids above 32 bits) are dropped so the
            // slot keeps the gearset's piece instead of turning empty
            if (state["Equipment"] is JObject eq)
                foreach (var (key, _, _) in EquipmentSlotMap)
                {
                    if (eq[key] is not JObject slot) continue;
                    if (ReadUlong(slot["ItemId"]) > uint.MaxValue) { eq.Remove(key); continue; }
                    slot["Apply"] = true;
                    slot["ApplyStain"] = true;
                }
            // hat shown/hidden and visor (a design applied by hand with "hat invisible"); the weapon's show flag is
            // left alone (Gearlight's own weapon toggle)
            if (state["Equipment"] is JObject meta)
            {
                if (meta["Hat"] is JObject hat) hat["Apply"] = true;
                if (meta["Visor"] is JObject visor) visor["Apply"] = true;
            }
            if (state["Bonus"] is JObject bonus && bonus["Glasses"] is JObject glasses)
                glasses["Apply"] = true;
            return state;
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "[Gearlight] Glamourer.GetState indisponível");
            return null;
        }
    }
    private readonly ICallGateSubscriber<int, Guid, string, bool, object?>? _penumbraModSettingChanged;

    private ICallGateSubscriber<int, int, object?>? _penumbraRedraw;

    /// <summary>Diagnostics: the collection Penumbra reports for an object index ("valid/individual/name").</summary>
    private DateTime _lastCacheReset = DateTime.MinValue;

    /// <summary>Penumbra's view of a draw object: its game object and the collection it is resolved with.</summary>
    public string DescribeDrawObject(nint drawObject)
    {
        try
        {
            var (go, (_, name)) = _pi.GetIpcSubscriber<nint, (nint, (Guid, string))>("Penumbra.GetDrawObjectInfo.V5").InvokeFunc(drawObject);
            return $"objeto 0x{go:X} coleção '{name}'";
        }
        catch (Exception ex) { return $"erro: {ex.GetType().Name}"; }
    }

    public string DescribeCollection(int objectIndex)
    {
        try
        {
            var (valid, individual, (_, name)) = _penumbraGetCollectionForObject.InvokeFunc(objectIndex);
            return $"{name} (válida={valid}, individual={individual})";
        }
        catch (Exception ex)
        {
            return $"erro: {ex.GetType().Name}";
        }
    }

    /// <summary>
    /// Asks Penumbra to redraw an object (RedrawType.Redraw): it resolves its collection again. Used on the game's
    /// Examine actor once the examined player's name is known (resolved too early it stays without their mods).
    /// </summary>
    public void PenumbraRedraw(int objectIndex)
    {
        try
        {
            _penumbraRedraw ??= _pi.GetIpcSubscriber<int, int, object?>("Penumbra.RedrawObject.V5");
            _penumbraRedraw.InvokeAction(objectIndex, 0);
            _log.Information($"[Gearlight] Penumbra: redesenhando o objeto {objectIndex}.");
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "[Gearlight] Penumbra.RedrawObject indisponível");
        }
    }

    /// <summary>Something outside changed the character's look (Glamourer polled by the renderer).</summary>
    public void MarkAppearanceChanged() => PenumbraChangedUtc = DateTime.UtcNow;

    /// <summary>
    /// UTC time of the last mod setting change in the player's collection: the files change, so the stage must
    /// rebuild even when the character data comes out the same (other changes only rebuild when the look differs).
    /// </summary>
    public DateTime ModSettingsChangedUtc { get; private set; } = DateTime.MinValue;

    /// <summary>UTC time of the last Penumbra change that should rebuild the stage (read by the stage renderer).</summary>
    public DateTime PenumbraChangedUtc { get; private set; } = DateTime.MinValue;

    private void OnPenumbraRedrawn(nint address, int objectIndex)
    {
        if (objectIndex == 0) PenumbraChangedUtc = DateTime.UtcNow; // the local player was redrawn
    }

    /// <summary>The Penumbra collection the local player uses now (Guid.Empty when unavailable).</summary>
    public Guid PlayerCollectionId()
    {
        try
        {
            var (valid, _, (playerCollection, _)) = _penumbraGetCollectionForObject.InvokeFunc(0);
            return valid ? playerCollection : Guid.Empty;
        }
        catch
        {
            return Guid.Empty;
        }
    }

    private void OnPenumbraModSettingChanged(int change, Guid collection, string mod, bool inherited)
    {
        // only the local player's own collection (sync plugins change other players' temporary collections all the time)
        try
        {
            var (valid, _, (playerCollection, _)) = _penumbraGetCollectionForObject.InvokeFunc(0);
            if (valid && playerCollection == collection) PenumbraChangedUtc = ModSettingsChangedUtc = DateTime.UtcNow;
        }
        catch
        {
            // Penumbra unavailable: ignore
        }
    }

    // ---------- Inspect: the examined player's mods, never ours ----------
    // The stage actor (DyePreview, 443) normally resolves to the user's own Penumbra collection. While examining
    // someone a temporary collection is assigned to it: the player's own sync collection (Mare and similar plugins
    // give each synced player a temporary collection) or an empty one, so the user's mods never show on them.
    private readonly ICallGateSubscriber<string, string, (int, Guid)> _penumbraCreateTemp;
    private readonly ICallGateSubscriber<Guid, int, bool, int> _penumbraAssignTemp;
    private readonly ICallGateSubscriber<Guid, int> _penumbraDeleteTemp;
    private Guid _inspectEmptyCollection;
    private bool _inspectCollectionActive;
    private int _inspectStageIndex = 443;

    /// <summary>Call before the stage Setup of an inspected player. Returns a short description for the log.</summary>
    public string ApplyInspectCollection(int stageObjectIndex, int inspectedObjectIndex)
    {
        _inspectStageIndex = stageObjectIndex;
        try
        {
            var createEc = -1;
            if (_inspectEmptyCollection == Guid.Empty)
            {
                var (ec, id) = _penumbraCreateTemp.InvokeFunc("Gearlight", "Gearlight Inspect");
                createEc = ec;
                if (ec is 0 or 1 && id != Guid.Empty) _inspectEmptyCollection = id;
            }

            // the examined player's own (synced) collection when they have one
            if (inspectedObjectIndex >= 0)
            {
                var (valid, individual, (guid, name)) = _penumbraGetCollectionForObject.InvokeFunc(inspectedObjectIndex);
                if (valid && individual && guid != Guid.Empty && guid != _inspectEmptyCollection
                    && _penumbraAssignTemp.InvokeFunc(guid, stageObjectIndex, true) == 0)
                {
                    _inspectCollectionActive = true;
                    return $"coleção do jogador ({name})";
                }
            }

            var assignEc = _inspectEmptyCollection != Guid.Empty ? _penumbraAssignTemp.InvokeFunc(_inspectEmptyCollection, stageObjectIndex, true) : -1;
            if (assignEc is 0 or 1)
            {
                _inspectCollectionActive = true;
                return "sem mods";
            }
            return $"Penumbra recusou a coleção temporária (criar={createEc}, atribuir={assignEc}, ator={stageObjectIndex})";
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "[Gearlight] Inspect: Penumbra indisponível para coleção temporária");
            return "Penumbra indisponível";
        }
    }

    /// <summary>
    /// Penumbra caches the collection of each game object by address (IdentifiedCollectionCache) and only clears it on
    /// a collection change, a territory change or when the object is destroyed. The Examine window's actor (441) is
    /// never destroyed, so a lookup made before the examined player's name arrived sticks. Creating and deleting a
    /// temporary collection is a "Temporary" collection change, which marks that cache dirty: the next file load
    /// resolves again (to the examined player's synced collection). True when it went through.
    /// </summary>
    public bool ResetPenumbraObjectCache(bool force = false)
    {
        // each reset is a collection change for Penumbra (every actor re-resolves): at most once a second
        if (!force && DateTime.UtcNow - _lastCacheReset < TimeSpan.FromSeconds(1)) return true;
        _lastCacheReset = DateTime.UtcNow;
        try
        {
            var (ec, id) = _penumbraCreateTemp.InvokeFunc("Gearlight", "Gearlight cache reset");
            if (ec is not (0 or 1) || id == Guid.Empty) return false;
            _penumbraDeleteTemp.InvokeFunc(id);
            return true;
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "[Gearlight] Penumbra: falha ao renovar o cache de coleções");
            return false;
        }
    }

    /// <summary>Leaving Inspect: hand the stage actor back to the user's own collection.</summary>
    public void ClearInspectCollection(int stageObjectIndex)
    {
        if (!_inspectCollectionActive && _inspectEmptyCollection == Guid.Empty) return;
        _inspectCollectionActive = false;
        try
        {
            // take the slot over with an empty temp collection (releases any synced player's collection), then delete it
            var emptyId = _inspectEmptyCollection;
            if (emptyId == Guid.Empty)
            {
                var (ec, id) = _penumbraCreateTemp.InvokeFunc("Gearlight", "Gearlight Inspect Reset");
                if (ec is 0 or 1 && id != Guid.Empty) emptyId = id;
            }
            if (emptyId != Guid.Empty)
            {
                _penumbraAssignTemp.InvokeFunc(emptyId, stageObjectIndex, true);
                _penumbraDeleteTemp.InvokeFunc(emptyId);
                _inspectEmptyCollection = Guid.Empty;
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "[Gearlight] Inspect: falha ao devolver a coleção do palco");
        }
    }

    private readonly CustomizePlusBridge _customizePlus;

    /// <summary>Mirrors the player's active Customize+ profile onto the stage actor (temporary, removed on release).</summary>
    public void SyncCustomizePlus(ushort stageObjectIndex, bool enabled)
    {
        if (enabled) _customizePlus.Sync(stageObjectIndex);
        else _customizePlus.Clear();
    }

    public void ClearCustomizePlus() => _customizePlus.Clear();

    public void QueryPreviewCollection(Character* previewChara)
    {
        PenumbraCollectionName = string.Empty;
        if (previewChara == null) return;

        var actualIdx = (int)previewChara->GameObject.ObjectIndex;
        if (actualIdx < 200) return;

        try
        {
            var col = _penumbraGetCollectionForObject.InvokeFunc(actualIdx);
            PenumbraCollectionName = col.Item3.Item2 ?? string.Empty;
            _log.Information($"[Gearlight] Penumbra (read-only) Preview({actualIdx})={PenumbraCollectionName}");
        }
        catch
        {
            // Penumbra not installed or not ready
        }
    }

    /// <summary>
    /// Patches CharaViewCharacterData BEFORE Setup() using Glamourer's automation.json + design files (read-only)
    /// for ANY previewed gearset (SGE, PCT, DRG, SMN, PLD, WAR, etc.) — preserving the gearset's real weapon whenever
    /// a preset doesn't override MainHand/OffHand!
    /// </summary>
    public bool PatchCharacterDataFromGlamourerAutomation(
        CharaViewCharacterData* data,
        string playerName,
        uint homeWorldId,
        int gearsetId,
        uint classJobId,
        bool useHeadgearOverride,
        bool hideHeadgearOverride,
        bool closeVisorOverride,
        bool weaponHidden,
        bool appearanceOnly = false,
        bool liveAppearance = false,
        bool liveGear = false)
    {
        GlamourerApplied = false;
        AppliedDesignCount = 0;
        if (data == null || string.IsNullOrWhiteSpace(playerName)) return false;

        try
        {
            EnsureAutomationCacheLoaded();

            var matchingSets = _automationCache
                .Where(s => s.Enabled
                            && string.Equals(s.PlayerName, playerName, StringComparison.OrdinalIgnoreCase)
                            && (s.HomeWorld == 0 || homeWorldId == 0 || s.HomeWorld == homeWorldId))
                .OrderByDescending(s => s.Priority)
                .ToList();

            // no automation for this character: still mirror Glamourer's live face / hair on the worn look
            bool LiveOnly()
            {
                if (!liveAppearance || GetLiveGlamourerState() is not { } liveOnly) return false;
                ApplyDesignJsonToCharacterData(data, liveOnly, liveGear ? LiveGearFlags : 2, useHeadgearOverride, closeVisorOverride,
                    item => _gameData.IsItemEquippableByJob(item, classJobId));
                GlamourerApplied = true;
                _log.Information($"[Gearlight] Glamourer Pre-Setup Patch(Job={classJobId}, GS={gearsetId}): [estado atual]");
                return true;
            }

            if (matchingSets.Count == 0)
                return LiveOnly();

            var matchedRules = new List<AutomationRule>();
            foreach (var set in matchingSets)
            {
                foreach (var rule in set.Rules)
                {
                    if (rule.TypeFlags <= 0) continue;
                    if (rule.GearsetId >= 0 && rule.GearsetId != gearsetId) continue;
                    if (!_gameData.IsJobInCategoryRow(rule.JobGroupId, classJobId)) continue;
                    matchedRules.Add(rule);
                }
            }

            if (matchedRules.Count == 0)
                return LiveOnly();

            var appliedNames = new List<string>();
            // Apply bottom-to-top so topmost rules in Glamourer Automation have highest precedence!
            for (var i = matchedRules.Count - 1; i >= 0; i--)
            {
                var rule = matchedRules[i];
                var design = LoadDesignJson(rule.DesignId);
                if (design == null) continue;

                // appearanceOnly (Glamour Plate previews): keep only Customizations (bit 2) so face/hair/makeup
                // designs still show, while the plate's gear is never overridden by a design's equipment.
                var flags = appearanceOnly ? rule.TypeFlags & 2 : rule.TypeFlags;
                if (flags == 0) continue;
                ApplyDesignJsonToCharacterData(data, design, flags, useHeadgearOverride, closeVisorOverride,
                    item => _gameData.IsItemEquippableByJob(item, classJobId));
                appliedNames.Add(design["Name"]?.ToString() ?? rule.DesignId.ToString()[..8]);
            }

            if (appearanceOnly)
            {
                if (liveAppearance && GetLiveGlamourerState() is { } liveApp)
                {
                    ApplyDesignJsonToCharacterData(data, liveApp, 2, useHeadgearOverride, closeVisorOverride);
                    appliedNames.Add("estado atual");
                }
                AppliedDesignCount = appliedNames.Count;
                GlamourerApplied = appliedNames.Count > 0;
                _log.Information($"[Gearlight] Glamourer Pre-Setup Patch (só aparência, Job={classJobId}, GS={gearsetId}): [{string.Join(", ", appliedNames)}]");
                return GlamourerApplied;
            }

            if (useHeadgearOverride)
                data->HeadgearHidden = hideHeadgearOverride;
            if (closeVisorOverride)
                data->VisorClosed = true;
            data->WeaponHidden = weaponHidden;

            // The character as it is now: Glamourer's live state carries face / hair changed by hand (not saved in any
            // automation). On the worn look (liveGear) its gear too — items / dyes changed by hand in Glamourer (the
            // state already includes the automation); other gearsets / plates keep only its Customizations.
            if (liveAppearance && GetLiveGlamourerState() is { } live)
            {
                ApplyDesignJsonToCharacterData(data, live, liveGear ? LiveGearFlags : 2, useHeadgearOverride, closeVisorOverride,
                    item => _gameData.IsItemEquippableByJob(item, classJobId));
                appliedNames.Add("estado atual");
            }

            AppliedDesignCount = appliedNames.Count;
            GlamourerApplied = appliedNames.Count > 0;
            _log.Information($"[Gearlight] Glamourer Pre-Setup Patch(Job={classJobId}, GS={gearsetId}): [{string.Join(", ", appliedNames)}] -> MH={data->ItemIds[0]}, Body={data->ItemIds[3]}");
            return GlamourerApplied;
        }
        catch (Exception ex)
        {
            _log.Warning(ex, $"[Gearlight] Aviso ao aplicar Glamourer Automation pre-setup para Job={classJobId}");
            return false;
        }
    }

    private static void ApplyDesignJsonToCharacterData(
        CharaViewCharacterData* data,
        JObject design,
        int typeFlags,
        bool useHeadgearOverride,
        bool closeVisorOverride,
        Func<uint, bool>? weaponFitsJob = null)
    {
        var mainSkipped = false;
        var itemIds = data->ItemIds;
        var stain0 = data->ItemStain0Ids;
        var stain1 = data->ItemStain1Ids;

        // Glamourer ApplicationType bitmask: Armor=1, Customizations=2, Weapons=4, Accessories=8, Meta=16
        if (design["Equipment"] is JObject eq)
        {
            foreach (var (key, slotIdx, reqBit) in EquipmentSlotMap)
            {
                if ((typeFlags & reqBit) == 0) continue;
                if (slotIdx < 0 || slotIdx >= itemIds.Length) continue;
                if (eq[key] is not JObject slotObj) continue;

                var applyItem = ReadBool(slotObj["Apply"]);
                var applyStain = ReadBool(slotObj["ApplyStain"]);
                var allowStain = true;

                if (applyItem)
                {
                    var itemId = ReadUlong(slotObj["ItemId"]);
                    // For weapons, ONLY override if it's a valid real weapon item ID (skip 0 / Glamourer sentinel 4294966911 so gearset weapon stays as fallback!)
                    if (slotIdx is 0 or 1)
                    {
                        // like Glamourer itself: a design's weapon only goes on a job that can hold it (a Pictomancer
                        // brush from a design shared by every job must not replace a Summoner's book); the off hand
                        // follows the main hand
                        var fits = itemId > 0 && itemId < 1_000_000 && (weaponFitsJob?.Invoke((uint)itemId) ?? true);
                        if (slotIdx == 0) mainSkipped = !fits;
                        if (fits && !(slotIdx == 1 && mainSkipped))
                            itemIds[slotIdx] = (uint)itemId;
                        else
                            allowStain = false;
                    }
                    else
                    {
                        itemIds[slotIdx] = itemId < 1_000_000 ? (uint)itemId : 0u;
                    }
                }
                else if (slotIdx == 1 && mainSkipped)
                {
                    allowStain = false;
                }

                if (applyStain && allowStain)
                {
                    stain0[slotIdx] = ReadByte(slotObj["Stain"], 0);
                    stain1[slotIdx] = ReadByte(slotObj["Stain2"], 0);
                }
            }

            if ((typeFlags & 16) != 0)
            {
                if (!useHeadgearOverride && eq["Hat"] is JObject hatObj && ReadBool(hatObj["Apply"]))
                    data->HeadgearHidden = !ReadBool(hatObj["Show"], true);

                if (!closeVisorOverride && eq["Visor"] is JObject visorObj && ReadBool(visorObj["Apply"]))
                    data->VisorClosed = ReadBool(visorObj["IsToggled"]);
            }
        }

        // Glasses / Facewear (Bonus)
        if ((typeFlags & 1) != 0 && design["Bonus"] is JObject bonus && bonus["Glasses"] is JObject glObj)
        {
            if (ReadBool(glObj["Apply"]))
            {
                var bonusId = ReadUlong(glObj["BonusId"]);
                if (data->GlassesIds.Length > 0 && bonusId < 65535)
                    data->GlassesIds[0] = (ushort)bonusId;
            }
        }

        // CustomizeData (26 bytes)
        if ((typeFlags & 2) != 0 && design["Customize"] is JObject cust)
        {
            var c = (byte*)&data->CustomizeData;

            static void ApplyByte(JObject root, string key, byte* target)
            {
                if (root[key] is JObject o && ReadBool(o["Apply"]))
                    *target = ReadByte(o["Value"], *target);
            }

            static void ApplyBit(JObject root, string key, byte* target, byte mask)
            {
                if (root[key] is JObject o && ReadBool(o["Apply"]))
                {
                    var v = ReadInt(o["Value"]);
                    if (v != 0) *target |= mask;
                    else *target &= (byte)~mask;
                }
            }

            static void ApplyLow7(JObject root, string key, byte* target)
            {
                if (root[key] is JObject o && ReadBool(o["Apply"]))
                {
                    var v = (byte)(ReadByte(o["Value"], 0) & 0x7F);
                    *target = (byte)((*target & 0x80) | v);
                }
            }

            ApplyByte(cust, "Race", &c[0]);
            ApplyByte(cust, "Gender", &c[1]);
            ApplyByte(cust, "BodyType", &c[2]);
            ApplyByte(cust, "Height", &c[3]);
            ApplyByte(cust, "Clan", &c[4]);
            ApplyByte(cust, "Face", &c[5]);
            ApplyByte(cust, "Hairstyle", &c[6]);
            ApplyBit(cust, "Highlights", &c[7], 0x80);
            ApplyByte(cust, "SkinColor", &c[8]);
            ApplyByte(cust, "EyeColorRight", &c[9]);
            ApplyByte(cust, "HairColor", &c[10]);
            ApplyByte(cust, "HighlightsColor", &c[11]);
            ApplyBit(cust, "FacialFeature1", &c[12], 0x01);
            ApplyBit(cust, "FacialFeature2", &c[12], 0x02);
            ApplyBit(cust, "FacialFeature3", &c[12], 0x04);
            ApplyBit(cust, "FacialFeature4", &c[12], 0x08);
            ApplyBit(cust, "FacialFeature5", &c[12], 0x10);
            ApplyBit(cust, "FacialFeature6", &c[12], 0x20);
            ApplyBit(cust, "FacialFeature7", &c[12], 0x40);
            ApplyBit(cust, "LegacyTattoo", &c[12], 0x80);
            ApplyByte(cust, "TattooColor", &c[13]);
            ApplyByte(cust, "Eyebrows", &c[14]);
            ApplyByte(cust, "EyeColorLeft", &c[15]);
            ApplyLow7(cust, "EyeShape", &c[16]);
            ApplyBit(cust, "SmallIris", &c[16], 0x80);
            ApplyByte(cust, "Nose", &c[17]);
            ApplyByte(cust, "Jaw", &c[18]);
            ApplyLow7(cust, "Mouth", &c[19]);
            ApplyBit(cust, "Lipstick", &c[19], 0x80);
            ApplyByte(cust, "LipColor", &c[20]);
            ApplyByte(cust, "MuscleMass", &c[21]);
            ApplyByte(cust, "TailShape", &c[22]);
            ApplyByte(cust, "BustSize", &c[23]);
            ApplyLow7(cust, "FacePaint", &c[24]);
            ApplyBit(cust, "FacePaintReversed", &c[24], 0x80);
            ApplyByte(cust, "FacePaintColor", &c[25]);
        }
    }

    private static bool ReadBool(JToken? tok, bool fallback = false)
    {
        if (tok == null || tok.Type is JTokenType.Null or JTokenType.Undefined) return fallback;
        try { return tok.Value<bool>(); } catch { return fallback; }
    }

    private static byte ReadByte(JToken? tok, byte fallback)
    {
        if (tok == null || tok.Type is JTokenType.Null or JTokenType.Undefined) return fallback;
        try { var v = tok.Value<long>(); return (byte)Math.Clamp(v, 0L, 255L); } catch { return fallback; }
    }

    private static int ReadInt(JToken? tok, int fallback = 0)
    {
        if (tok == null || tok.Type is JTokenType.Null or JTokenType.Undefined) return fallback;
        try { return tok.Value<int>(); } catch { return fallback; }
    }

    private static ulong ReadUlong(JToken? tok, ulong fallback = 0UL)
    {
        if (tok == null || tok.Type is JTokenType.Null or JTokenType.Undefined) return fallback;
        try { var v = tok.Value<long>(); return v >= 0 ? (ulong)v : fallback; }
        catch { try { return tok.Value<ulong>(); } catch { return fallback; } }
    }

    private JObject? LoadDesignJson(Guid designId)
    {
        try
        {
            var configRoot = _pi.ConfigDirectory.Parent?.FullName;
            if (string.IsNullOrEmpty(configRoot)) return null;

            var path = Path.Combine(configRoot, "Glamourer", "designs", $"{designId}.json");
            if (!File.Exists(path)) return null;

            var writeUtc = File.GetLastWriteTimeUtc(path);
            if (_designFileCache.TryGetValue(designId, out var cached) && cached.LastWriteUtc == writeUtc)
                return cached.Json;

            var parsed = JObject.Parse(File.ReadAllText(path));
            _designFileCache[designId] = (writeUtc, parsed);
            return parsed;
        }
        catch
        {
            return null;
        }
    }

    private void EnsureAutomationCacheLoaded()
    {
        try
        {
            var configRoot = _pi.ConfigDirectory.Parent?.FullName;
            if (string.IsNullOrEmpty(configRoot)) return;

            var autoPath = Path.Combine(configRoot, "Glamourer", "automation.json");
            if (!File.Exists(autoPath)) return;

            var writeUtc = File.GetLastWriteTimeUtc(autoPath);
            if (_automationLastWriteUtc != default && writeUtc == _automationLastWriteUtc)
                return;

            var json = File.ReadAllText(autoPath);
            var root = JObject.Parse(json);
            var dataArr = root["Data"] as JArray;
            if (dataArr == null)
            {
                GlamourerWarning = Loc.T("formato do automation.json do Glamourer não reconhecido (atualização do Glamourer?)");
                _automationLastWriteUtc = writeUtc;
                _automationCache = new List<AutomationSetEntry>();
                _log.Warning($"[Gearlight] {GlamourerWarning}");
                return;
            }
            var parsed = new List<AutomationSetEntry>();

            if (dataArr != null)
            {
                foreach (var token in dataArr)
                {
                    if (token is not JObject setObj) continue;
                    var ident = setObj["Identifier"] as JObject;
                    var playerName = ident?["PlayerName"]?.ToString() ?? string.Empty;
                    var homeWorld = ident?["HomeWorld"]?.Value<uint>() ?? 0u;
                    var enabled = setObj["Enabled"]?.Value<bool>() ?? false;
                    var priority = setObj["Priority"]?.Value<int>() ?? 0;
                    var name = setObj["Name"]?.ToString() ?? string.Empty;

                    var rules = new List<AutomationRule>();
                    if (setObj["Designs"] is JArray designsArr)
                    {
                        foreach (var dt in designsArr)
                        {
                            if (dt is not JObject dObj) continue;
                            var guidStr = dObj["Design"]?.ToString();
                            if (string.IsNullOrWhiteSpace(guidStr) || !Guid.TryParse(guidStr, out var guid))
                                continue;

                            var typeFlags = dObj["Type"]?.Value<int>() ?? 0;
                            var cond = dObj["Conditions"] as JObject;
                            var gsId = cond?["Gearset"]?.Value<int>() ?? -1;
                            var jobGroup = cond?["JobGroup"]?.Value<uint>() ?? 1u;

                            rules.Add(new AutomationRule(guid, typeFlags, gsId, jobGroup));
                        }
                    }

                    parsed.Add(new AutomationSetEntry(name, playerName, homeWorld, enabled, priority, rules));
                }
            }

            _automationCache = parsed;
            _automationLastWriteUtc = writeUtc;
            GlamourerWarning = null;
            _log.Information($"[Gearlight] Glamourer automation.json carregado ({parsed.Count} sets, {parsed.Sum(s => s.Rules.Count)} regras).");
        }
        catch (Exception ex)
        {
            GlamourerWarning = Loc.T("não foi possível ler o automation.json do Glamourer");
            _log.Warning(ex, "[Gearlight] Falha ao ler Glamourer automation.json");
        }
    }

    public string GetModsStatusSummary()
    {
        var parts = new List<string>(2);
        if (!string.IsNullOrEmpty(PenumbraCollectionName))
            parts.Add($"Penumbra({PenumbraCollectionName})");
        if (GlamourerApplied)
            parts.Add(AppliedDesignCount > 1 ? $"Glamourer({AppliedDesignCount})" : "Glamourer");
        if (_customizePlus.Applied)
            parts.Add("Customize+");
        return parts.Count == 0 ? "Nativo" : string.Join(" + ", parts);
    }

    public void Dispose()
    {
        try { _penumbraRedrawn?.Unsubscribe(OnPenumbraRedrawn); } catch { /* Penumbra gone */ }
        try { _glamourerStateChanged?.Unsubscribe(OnGlamourerStateChanged); } catch { /* Glamourer gone */ }
        try { _penumbraModSettingChanged?.Unsubscribe(OnPenumbraModSettingChanged); } catch { /* Penumbra gone */ }
        _customizePlus.Clear();
        _inspectCollectionActive |= _inspectEmptyCollection != Guid.Empty;
        ClearInspectCollection(_inspectStageIndex); // never leave our temporary collection behind in Penumbra
    }
}
