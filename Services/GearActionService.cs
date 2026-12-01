using Gearlight.Localization;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Gearlight.Services;

/// <summary>
/// Executes Gear actions (Self-Repair, Glamour Plates, Materia Extraction, Meld & Retrieve) directly
/// or via offscreen headless game callbacks so Gearlight shows its own FFXIV 8.0 UI instead of vanilla windows.
/// </summary>
public sealed class GearActionService : IDisposable
{
    private enum TaskKind
    {
        None = 0,
        ExtractMateria = 1,
        MeldMateria = 2,
        RetrieveMateria = 3,
        EquipRecommended = 4,
    }

    private enum ExtractStep
    {
        OpenMenu = 0,
        SelectCategory = 1,
        SelectItem = 2,
        ConfirmDialog = 3,
        WaitFinish = 4,
    }

    private enum MeldStep
    {
        OpenMenu = 0,
        SelectCategory = 1,
        SelectItem = 2,
        SelectMateria = 3,
        ConfirmDialog = 4,
        WaitFinish = 5,
    }

    private enum RetrieveStep
    {
        ConfirmDialog = 0,
        WaitFinish = 1,
    }

    private readonly IGameGui _gameGui;
    private readonly ICondition _condition;
    private readonly IPluginLog _log;

    private TaskKind _activeTask = TaskKind.None;
    private ExtractStep _extractStep;
    private MeldStep _meldStep;
    private RetrieveStep _retrieveStep;

    private readonly Queue<int> _extractQueue = new();
    private int _extractTargetSlot = -1;
    private float _extractOpenAskedAt = -1f;
    private int _extractDoneCount;

    private int _meldTargetSlot = -1;
    private uint _meldMateriaItemId;
    private int _meldExpectedItemIdx = -1;

    private float _stepTimer;
    private float _waitAfterAnim;
    private float _pendingRefreshTimer = -1f;
    private bool _pendingRefreshReload3D;
    private string? _pendingToastMessage;

    private (short X, short Y, bool Saved) _savedMaterializePos;
    private (short X, short Y, bool Saved) _savedMaterializeDlgPos;
    private (short X, short Y, bool Saved) _savedMeldPos;
    private (short X, short Y, bool Saved) _savedMeldDlgPos;
    private (short X, short Y, bool Saved) _savedRetrieveDlgPos;

    public bool IsBusy => _activeTask != TaskKind.None;

    // ---------- the game's yes/no prompts (they open behind Gearlight's full-bleed window) ----------

    /// <summary>A visible game yes/no prompt: its text, its button labels and whether "yes" can be pressed now.</summary>
    public sealed record GamePrompt(nint Addon, string Text, string Yes, string No, bool YesEnabled);

    /// <summary>The game's SelectYesno prompt when it is on screen (e.g. "save the gearset without the missing weapon?",
    /// "update the portrait too?"), else null.</summary>
    public unsafe GamePrompt? ReadGamePrompt()
    {
        try
        {
            var a = GetAddon("SelectYesno");
            if (a == null || !a->IsVisible || !a->IsReady) return null;
            var y = (AddonSelectYesno*)a;
            var text = y->PromptText != null ? Dalamud.Utility.Utf8StringExtensions.ExtractText(y->PromptText->NodeText) : string.Empty;
            if (string.IsNullOrWhiteSpace(text)) return null;
            var yes = ButtonLabel(y->YesButton);
            var no = ButtonLabel(y->NoButton);
            // prompts with a "confirm" checkbox keep their Yes disabled until it is ticked in the game's window
            var yesEnabled = y->YesButton != null && y->YesButton->IsEnabled;
            return new GamePrompt((nint)a, text.Trim(), yes, no, yesEnabled);
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "[Gearlight] Falha ao ler a pergunta do jogo");
            return null;
        }
    }

    private static unsafe string ButtonLabel(AtkComponentButton* b)
    {
        if (b == null || b->ButtonTextNode == null) return string.Empty;
        return Dalamud.Utility.Utf8StringExtensions.ExtractText(b->ButtonTextNode->NodeText).Trim();
    }

    /// <summary>Presses the game's own Yes / No on that prompt (same as clicking it), if it is still the one on screen.</summary>
    public unsafe void AnswerGamePrompt(GamePrompt prompt, bool yes)
    {
        var a = GetAddon("SelectYesno");
        if (a == null || (nint)a != prompt.Addon || !a->IsVisible) return;
        if (yes && !(((AddonSelectYesno*)a)->YesButton is var yb && yb != null && yb->IsEnabled)) return;
        _log.Information($"[Gearlight] Pergunta do jogo respondida pela Gearlight: {(yes ? "sim" : "não")}.");
        FireSingleInt(a, yes ? 0 : 1, true);
    }
    public string BusyStatusText { get; private set; } = string.Empty;

    /// <summary>
    /// Fired when an action finishes or a delayed post-action data refresh settles: (toastMessage, reload3D).
    /// </summary>
    public event Action<string, bool>? OnActionCompleted;

    public GearActionService(IGameGui gameGui, ICondition condition, IAddonLifecycle lifecycle, IPluginLog log)
    {
        _gameGui = gameGui;
        _condition = condition;
        _lifecycle = lifecycle;
        _log = log;
        _lifecycle.RegisterListener(AddonEvent.PostSetup, PlateWindow, OnPlateWindowSetup);
    }

    // ---------- loading Glamour Plates without showing the game's plate window ----------

    private const string PlateWindow = "MiragePrismMiragePlate";
    private readonly IAddonLifecycle _lifecycle;
    private bool _suppressPlateWindow;
    private (short X, short Y)? _plateWindowPos;

    /// <summary>
    /// While true, the game's Glamour Plate window opens invisible (transparent, off-screen from its first frame):
    /// the plates only reach memory once that window has opened in the session, and there is no request without it.
    /// Setting it back to false puts the window where it was (so the next manual open looks normal).
    /// </summary>
    public unsafe bool SuppressPlateWindow
    {
        get => _suppressPlateWindow;
        set
        {
            _suppressPlateWindow = value;
            if (value) return;
            var addon = GetAddon(PlateWindow);
            if (addon != null && _plateWindowPos is { } p)
            {
                addon->SetPosition(p.X, p.Y);
                addon->SetAlpha(255);
            }
            _plateWindowPos = null;
        }
    }

    /// <summary>
    /// The hidden plate window is about to be closed: put it back at its own position (the game saves the position on
    /// close) but keep it transparent, so its closing animation never shows. Then the caller closes it.
    /// </summary>
    public unsafe void EndPlateSuppressionHidden()
    {
        _suppressPlateWindow = false;
        var addon = GetAddon(PlateWindow);
        if (addon != null && _plateWindowPos is { } p) addon->SetPosition(p.X, p.Y);
        _plateWindowPos = null;
    }

    private unsafe void OnPlateWindowSetup(AddonEvent type, AddonArgs args)
    {
        if (!_suppressPlateWindow) return;
        var addon = (AtkUnitBase*)args.Addon.Address;
        if (addon == null) return;
        _plateWindowPos = (addon->X, addon->Y);
        addon->SetAlpha(0);
        addon->SetPosition(-4000, -4000);
    }

    // ==================== INSTANT NATIVE ACTIONS ====================

    /// <summary>
    /// Equips a piece from the inventory / Armoury Chest into an equipment slot — the same game call as dragging it onto
    /// the character (the old piece goes back where the game puts it). Not in combat or while busy.
    /// </summary>
    public unsafe bool EquipItem(InventoryType container, int slot, int equipSlot)
    {
        if (!CanActNow(out var reason))
        {
            OnActionCompleted?.Invoke(reason, false);
            return false;
        }
        try
        {
            var inv = InventoryManager.Instance();
            if (inv == null) return false;
            var r = inv->MoveItemSlot(container, (ushort)slot, InventoryType.EquippedItems, (ushort)equipSlot, true);
            _log.Information($"[Gearlight] Equipar: {container}[{slot}] -> slot {equipSlot} (resultado {r}).");
            ScheduleDelayedRefresh(0.8f, reload3D: true);
            return true;
        }
        catch (Exception ex)
        {
            _log.Error(ex, "[Gearlight] Falha ao equipar a peça.");
            return false;
        }
    }

    public unsafe bool RepairSlot(int equippedSlot)
    {
        if (!CanActNow(out var reason))
        {
            OnActionCompleted?.Invoke(reason, false);
            return false;
        }

        try
        {
            var rm = RepairManager.Instance();
            if (rm == null) return false;
            var ok = rm->RepairItem(InventoryType.EquippedItems, (ushort)equippedSlot, false);
            if (ok)
            {
                ScheduleDelayedRefresh(0.40f, false);
                OnActionCompleted?.Invoke(Loc.T("Item reparado!"), false);
            }
            else
            {
                OnActionCompleted?.Invoke(Loc.T("Não foi possível reparar este item (verifique Dark Matter e nível Crafter)."), false);
            }
            return ok;
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"Falha ao reparar slot {equippedSlot}");
            return false;
        }
    }

    public unsafe bool RepairAllEquipped()
    {
        if (!CanActNow(out var reason))
        {
            OnActionCompleted?.Invoke(reason, false);
            return false;
        }

        try
        {
            var rm = RepairManager.Instance();
            if (rm == null) return false;
            var ok = rm->RepairEquipped(false);
            if (ok)
            {
                ScheduleDelayedRefresh(0.40f, false);
                OnActionCompleted?.Invoke(Loc.T("Equipamentos reparados!"), false);
            }
            else
            {
                OnActionCompleted?.Invoke(Loc.T("Nenhum item pôde ser reparado agora."), false);
            }
            return ok;
        }
        catch (Exception ex)
        {
            _log.Error(ex, "Falha ao reparar todos os equipamentos");
            return false;
        }
    }

    public unsafe bool ApplyGlamourPlate(int gearsetId, byte plateNumber)
    {
        if (!CanActNow(out var reason))
        {
            OnActionCompleted?.Invoke(reason, false);
            return false;
        }

        try
        {
            if (!UIGlobals.CanApplyGlamourPlates(true))
            {
                OnActionCompleted?.Invoke(Loc.T("Glamour Plates só podem ser aplicadas em cidades ou áreas de descanso."), false);
                return false;
            }

            var mod = RaptureGearsetModule.Instance();
            if (mod == null || !mod->IsValidGearset(gearsetId)) return false;

            var res = mod->EquipGearset(gearsetId, plateNumber);
            if (res == 0)
            {
                ScheduleDelayedRefresh(0.65f, true, Loc.T("Glamour Plate {0} aplicada!", plateNumber));
                return true;
            }

            OnActionCompleted?.Invoke(Loc.T("Não foi possível aplicar a Glamour Plate agora."), false);
            return false;
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"Falha ao aplicar Glamour Plate {plateNumber} no gearset {gearsetId}");
            return false;
        }
    }

    public unsafe bool LinkGlamourPlate(int gearsetId, byte plateNumber)
    {
        try
        {
            var mod = RaptureGearsetModule.Instance();
            if (mod == null || !mod->IsValidGearset(gearsetId)) return false;
            mod->LinkGlamourPlate(gearsetId, plateNumber);
            var msg = plateNumber > 0
                ? Loc.T("Plate {0} vinculada ao gearset!", plateNumber)
                : Loc.T("Glamour Plate desvinculada!");
            OnActionCompleted?.Invoke(msg, false);
            return true;
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"Falha ao vincular Plate {plateNumber}");
            return false;
        }
    }

    // ==================== HEADLESS ASYNC ACTIONS ====================

    public unsafe bool StartExtractSlot(int equippedSlot)
    {
        if (!CanActNow(out var reason))
        {
            OnActionCompleted?.Invoke(reason, false);
            return false;
        }

        var inv = InventoryManager.Instance();
        if (inv == null || inv->GetEmptySlotsInBag() == 0)
        {
            OnActionCompleted?.Invoke(Loc.T("Inventário cheio! Libere espaço antes de extrair matéria."), false);
            return false;
        }

        _extractQueue.Clear();
        _extractQueue.Enqueue(equippedSlot);
        _extractDoneCount = 0;
        BeginExtractNext();
        return true;
    }

    public unsafe bool StartExtractAll(IEnumerable<int> readyEquippedSlots)
    {
        if (!CanActNow(out var reason))
        {
            OnActionCompleted?.Invoke(reason, false);
            return false;
        }

        var inv = InventoryManager.Instance();
        if (inv == null || inv->GetEmptySlotsInBag() == 0)
        {
            OnActionCompleted?.Invoke(Loc.T("Inventário cheio! Libere espaço antes de extrair matéria."), false);
            return false;
        }

        _extractQueue.Clear();
        foreach (var s in readyEquippedSlots)
            _extractQueue.Enqueue(s);

        if (_extractQueue.Count == 0)
        {
            OnActionCompleted?.Invoke(Loc.T("Nenhum item com 100% de Spiritbond."), false);
            return false;
        }

        _extractDoneCount = 0;
        BeginExtractNext();
        return true;
    }

    public unsafe bool StartMeld(int equippedSlot, uint materiaItemId)
    {
        if (!CanActNow(out var reason))
        {
            OnActionCompleted?.Invoke(reason, false);
            return false;
        }

        if (materiaItemId == 0) return false;

        _activeTask = TaskKind.MeldMateria;
        _meldStep = MeldStep.OpenMenu;
        _meldTargetSlot = equippedSlot;
        _meldMateriaItemId = materiaItemId;
        _meldExpectedItemIdx = -1;
        _stepTimer = 0f;
        _waitAfterAnim = 0f;
        BusyStatusText = Loc.T("Engastando matéria...");
        return true;
    }

    public unsafe bool StartRetrieveMateria(int equippedSlot)
    {
        if (!CanActNow(out var reason))
        {
            OnActionCompleted?.Invoke(reason, false);
            return false;
        }

        try
        {
            var inv = InventoryManager.Instance();
            var item = inv != null ? inv->GetInventorySlot(InventoryType.EquippedItems, equippedSlot) : null;
            var ef = EventFramework.Instance();
            if (item == null || item->ItemId == 0 || ef == null) return false;

            ef->MaterializeItem(item, MaterializeEntryId.Retrieve);
            _activeTask = TaskKind.RetrieveMateria;
            _retrieveStep = RetrieveStep.ConfirmDialog;
            _stepTimer = 0f;
            _waitAfterAnim = 0f;
            BusyStatusText = Loc.T("Removendo matéria...");
            return true;
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"Falha ao iniciar remoção de matéria do slot {equippedSlot}");
            return false;
        }
    }

    // ---------- "Dye for real": open the game's own dye window for an equipped piece ----------

    private float _dyeMenuWait;
    private HashSet<string> _dyeLabels = new();

    /// <summary>
    /// Opens the game's item context menu for an equipped slot and picks its "Dye" entry (matched by the client's own
    /// texts), which opens the game's dye window on that piece. Dyeing itself stays in the game's window (the player
    /// picks the dye and confirms). If the entry isn't found the context menu is simply left open.
    /// </summary>
    public bool OpenDyeWindow(int equippedSlot, IEnumerable<string> dyeLabels)
        => equippedSlot is >= 0 and < 14 && OpenItemMenuEntry(InventoryType.EquippedItems, equippedSlot, dyeLabels, "tintura");

    private string _menuPurpose = string.Empty;

    /// <summary>
    /// Opens the game's item context menu for an item and picks the entry whose text is one of <paramref name="labels"/>
    /// (the client's own texts). What happens next is the game's own flow (its window / confirmation).
    /// </summary>
    public unsafe bool OpenItemMenuEntry(InventoryType container, int slot, IEnumerable<string> labels, string purpose)
    {
        var agent = AgentInventoryContext.Instance();
        if (agent == null || slot < 0) return false;
        _dyeLabels = labels.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (_dyeLabels.Count == 0) return false;
        _menuPurpose = purpose;
        agent->OpenForItemSlot(container, slot, 0, 0);
        _dyeMenuWait = 1.5f;
        return true;
    }

    private unsafe void TickDyeMenu(float dt)
    {
        if (_dyeMenuWait <= 0f) return;
        _dyeMenuWait -= dt;
        var menu = GetAddon("ContextMenu");
        if (menu == null || !menu->IsVisible) return;

        // ContextMenu: entry labels are string AtkValues from index 7; selecting entry i = callback (0, i, 0, 0, 0).
        for (var i = 7; i < menu->AtkValuesCount; i++)
        {
            var v = menu->AtkValues[i];
            if (v.Type is not (AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString)) continue;
            var text = v.String.ToString()?.Trim();
            if (string.IsNullOrEmpty(text) || !_dyeLabels.Contains(text)) continue;

            var values = stackalloc AtkValue[5];
            values[0] = new AtkValue { Type = AtkValueType.Int, Int = 0 };
            values[1] = new AtkValue { Type = AtkValueType.Int, Int = i - 7 };
            values[2] = new AtkValue { Type = AtkValueType.Int, Int = 0 };
            values[3] = new AtkValue { Type = AtkValueType.Int, Int = 0 };
            values[4] = new AtkValue { Type = AtkValueType.Int, Int = 0 };
            menu->FireCallback(5, values, true);
            _log.Information($"[Gearlight] Menu do item ({_menuPurpose}): entrada '{text}' ({i - 7}) acionada.");
            _dyeMenuWait = 0f;
            return;
        }
    }

    public void Update(float dt)
    {
        TickDyeMenu(dt);
        if (_pendingRefreshTimer > 0f)
        {
            _pendingRefreshTimer -= dt;
            if (_pendingRefreshTimer <= 0f)
            {
                _pendingRefreshTimer = -1f;
                var msg = _pendingToastMessage ?? string.Empty;
                var reload = _pendingRefreshReload3D;
                _pendingToastMessage = null;
                _pendingRefreshReload3D = false;
                OnActionCompleted?.Invoke(msg, reload);
            }
        }

        TickUpgradeScan(dt);
        if (_activeTask == TaskKind.None) return;

        _stepTimer += dt;
        switch (_activeTask)
        {
            case TaskKind.ExtractMateria:
                TickExtract(dt);
                break;
            case TaskKind.MeldMateria:
                TickMeld(dt);
                break;
            case TaskKind.RetrieveMateria:
                TickRetrieve(dt);
                break;
            case TaskKind.EquipRecommended:
                TickEquipRecommended();
                break;
        }
    }

    // ==================== STATE MACHINES ====================

    private void BeginExtractNext()
    {
        if (_extractQueue.Count == 0)
        {
            FinishExtractAll();
            return;
        }

        _extractTargetSlot = _extractQueue.Dequeue();
        _activeTask = TaskKind.ExtractMateria;
        _extractStep = ExtractStep.OpenMenu;
        _extractOpenAskedAt = -1f;
        _log.Information($"[Gearlight] Extração: começando o slot {_extractTargetSlot} ({_extractQueue.Count} na fila).");
        _stepTimer = 0f;
        _waitAfterAnim = 0f;
        BusyStatusText = Loc.T("Extraindo matéria ({0})...", _extractDoneCount + 1);
    }

    private unsafe void TickExtract(float dt)
    {
        var menuAddon = GetAddon("Materialize");
        if (menuAddon != null) HideAddonOffscreen(menuAddon, ref _savedMaterializePos);

        var dlgAddon = GetAddon("MaterializeDialog");
        if (dlgAddon != null) HideAddonOffscreen(dlgAddon, ref _savedMaterializeDlgPos);

        if (_stepTimer > 4.5f)
        {
            AbortTask(Loc.T("Tempo limite atingido ao extrair matéria. Tente novamente."));
            return;
        }

        switch (_extractStep)
        {
            case ExtractStep.OpenMenu:
                if (menuAddon == null)
                {
                    // the action toggles the window and it takes a few frames to appear: ask again only every 1.5 s
                    if (_extractOpenAskedAt < 0f || _stepTimer - _extractOpenAskedAt > 1.5f)
                    {
                        _extractOpenAskedAt = _stepTimer;
                        var am = ActionManager.Instance();
                        if (am != null && !am->UseAction(ActionType.GeneralAction, 14))
                            AgentMaterialize.Instance()->Show();
                    }
                    return;
                }
                _extractOpenAskedAt = -1f;

                if (!menuAddon->IsReady) return;
                _extractStep = ExtractStep.SelectCategory;
                _stepTimer = 0f;
                break;

            case ExtractStep.SelectCategory:
            {
                var agent = AgentMaterialize.Instance();
                if (agent == null || menuAddon == null || !menuAddon->IsReady) return;
                if (agent->Category != 0)
                {
                    if (_stepTimer < 0.06f)
                        FireIntPair(menuAddon, 1, 0, false);
                    return;
                }
                _extractStep = ExtractStep.SelectItem;
                _stepTimer = 0f;
                break;
            }

            case ExtractStep.SelectItem:
            {
                if (dlgAddon != null && dlgAddon->IsReady)
                {
                    _extractStep = ExtractStep.ConfirmDialog;
                    _stepTimer = 0f;
                    return;
                }

                var agent = AgentMaterialize.Instance();
                if (agent == null || menuAddon == null || !menuAddon->IsReady) return;

                if (_stepTimer < 0.08f) return;

                var idx = FindMaterializeSortedIndex(agent, _extractTargetSlot);
                if (idx < 0)
                {
                    BeginExtractNext();
                    return;
                }

                FireIntPair(menuAddon, 2, idx, false);
                _extractStep = ExtractStep.ConfirmDialog;
                _stepTimer = 0f;
                break;
            }

            case ExtractStep.ConfirmDialog:
            {
                if (dlgAddon == null || !dlgAddon->IsReady)
                {
                    if (_stepTimer > 1.4f)
                    {
                        var agent = AgentMaterialize.Instance();
                        if (agent != null && menuAddon != null)
                        {
                            var idx = FindMaterializeSortedIndex(agent, _extractTargetSlot);
                            if (idx >= 0) FireIntPair(menuAddon, 2, idx, false);
                        }
                        _stepTimer = 0f;
                    }
                    return;
                }

                var matDlg = (AddonMaterializeDialog*)dlgAddon;
                // right after the previous extraction the game keeps Yes disabled for a moment: wait for it
                if (matDlg->YesButton != null && !matDlg->YesButton->IsEnabled)
                {
                    if (_stepTimer > 3.5f)
                    {
                        AbortTask(Loc.T("Não foi possível confirmar a extração de matéria."));
                        return;
                    }
                    return;
                }

                FireSingleInt(dlgAddon, 0, true);
                _log.Information($"[Gearlight] Extração: confirmada no slot {_extractTargetSlot}.");
                _extractDoneCount++;
                _extractStep = ExtractStep.WaitFinish;
                _stepTimer = 0f;
                _waitAfterAnim = 0f;
                break;
            }

            case ExtractStep.WaitFinish:
            {
                _waitAfterAnim += dt;
                if (_waitAfterAnim < 0.55f) return;
                var bond = EquippedSpiritbond(_extractTargetSlot);
                var done = bond < 10000;
                if (!done || _condition[ConditionFlag.Casting] || _condition[ConditionFlag.MeldingMateria])
                {
                    if (_stepTimer > 4f)
                    {
                        _log.Warning($"[Gearlight] Extração: o slot {_extractTargetSlot} não terminou (spiritbond {bond}).");
                        AbortTask(Loc.T("Tempo limite atingido ao extrair matéria. Tente novamente."));
                    }
                    return;
                }
                if (_waitAfterAnim < 0.9f) return; // let the game refresh its list before the next click
                BeginExtractNext();
                break;
            }
        }
    }

    private static unsafe int EquippedSpiritbond(int equippedSlot)
    {
        var inv = InventoryManager.Instance();
        var item = inv != null ? inv->GetInventorySlot(InventoryType.EquippedItems, equippedSlot) : null;
        return item != null ? item->SpiritbondOrCollectability : 0;
    }

    private unsafe void FinishExtractAll()
    {
        _log.Information($"[Gearlight] Extração: fim, {_extractDoneCount} extraída(s).");
        RestoreAndCloseAddon("MaterializeDialog", ref _savedMaterializeDlgPos);
        RestoreAndCloseAddon("Materialize", ref _savedMaterializePos);
        HideMaterializeAgent();
        _activeTask = TaskKind.None;
        BusyStatusText = string.Empty;

        var msg = _extractDoneCount > 1
            ? Loc.T("{0} matérias extraídas!", _extractDoneCount)
            : _extractDoneCount == 1
                ? Loc.T("Matéria extraída!")
                : Loc.T("Nenhuma matéria extraída.");
        ScheduleDelayedRefresh(0.35f, false, msg);
    }

    private unsafe void TickMeld(float dt)
    {
        var menuAddon = GetAddon("MateriaAttach");
        if (menuAddon != null) HideAddonOffscreen(menuAddon, ref _savedMeldPos);

        var dlgAddon = GetAddon("MateriaAttachDialog");
        if (dlgAddon != null) HideAddonOffscreen(dlgAddon, ref _savedMeldDlgPos);

        if (_stepTimer > 4.5f)
        {
            AbortTask(Loc.T("Tempo limite atingido no Meld (verifique requisitos do item/Crafter)."));
            return;
        }

        switch (_meldStep)
        {
            case MeldStep.OpenMenu:
                if (menuAddon == null)
                {
                    if (_stepTimer < 0.05f || _stepTimer > 1.2f)
                    {
                        var am = ActionManager.Instance();
                        if (am != null && !am->UseAction(ActionType.GeneralAction, 12))
                            AgentMateriaAttach.Instance()->Show();
                    }
                    return;
                }

                if (!menuAddon->IsReady) return;
                _meldStep = MeldStep.SelectCategory;
                _stepTimer = 0f;
                break;

            case MeldStep.SelectCategory:
            {
                var agent = AgentMateriaAttach.Instance();
                if (agent == null || menuAddon == null || !menuAddon->IsReady) return;
                if (agent->Category != AgentMateriaAttach.FilterCategory.Equipped)
                {
                    if (_stepTimer < 0.06f)
                        FireIntPair(menuAddon, 1, (int)AgentMateriaAttach.FilterCategory.Equipped, false);
                    return;
                }
                _meldStep = MeldStep.SelectItem;
                _stepTimer = 0f;
                break;
            }

            case MeldStep.SelectItem:
            {
                var agent = AgentMateriaAttach.Instance();
                if (agent == null || agent->Data == null || menuAddon == null || !menuAddon->IsReady) return;
                if (_stepTimer < 0.08f) return;

                var itemIdx = FindMateriaAttachItemIndex(agent, _meldTargetSlot);
                if (itemIdx < 0)
                {
                    AbortTask(Loc.T("Este equipamento não está apto para meld no momento."));
                    return;
                }

                _meldExpectedItemIdx = itemIdx;
                FireIntPair(menuAddon, 2, itemIdx, false);
                _meldStep = MeldStep.SelectMateria;
                _stepTimer = 0f;
                break;
            }

            case MeldStep.SelectMateria:
            {
                if (dlgAddon != null && dlgAddon->IsReady)
                {
                    _meldStep = MeldStep.ConfirmDialog;
                    _stepTimer = 0f;
                    return;
                }

                var agent = AgentMateriaAttach.Instance();
                if (agent == null || agent->Data == null || menuAddon == null || !menuAddon->IsReady) return;
                if (_stepTimer < 0.12f) return;

                if (_meldExpectedItemIdx >= 0 && agent->SelectedItemIndex != _meldExpectedItemIdx && _stepTimer < 0.6f)
                    return;

                var matIdx = FindMateriaAttachMateriaIndex(agent, _meldMateriaItemId);
                if (matIdx < 0)
                {
                    AbortTask(Loc.T("Matéria incompatível ou indisponível na bolsa."));
                    return;
                }

                FireIntPair(menuAddon, 3, matIdx, false);
                _meldStep = MeldStep.ConfirmDialog;
                _stepTimer = 0f;
                break;
            }

            case MeldStep.ConfirmDialog:
            {
                if (dlgAddon == null || !dlgAddon->IsReady)
                {
                    if (_stepTimer > 1.4f)
                    {
                        var agent = AgentMateriaAttach.Instance();
                        if (agent != null && agent->Data != null && menuAddon != null)
                        {
                            var matIdx = FindMateriaAttachMateriaIndex(agent, _meldMateriaItemId);
                            if (matIdx >= 0) FireIntPair(menuAddon, 3, matIdx, false);
                        }
                        _stepTimer = 0f;
                    }
                    return;
                }

                var meldBtn = dlgAddon->GetComponentButtonById(35);
                if (meldBtn != null && !meldBtn->IsEnabled)
                {
                    AbortTask(Loc.T("Não é possível engastar esta matéria (verifique classe/nível de Crafter ou overmeld)."));
                    return;
                }

                FireSingleInt(dlgAddon, 0, true);
                _meldStep = MeldStep.WaitFinish;
                _stepTimer = 0f;
                _waitAfterAnim = 0f;
                break;
            }

            case MeldStep.WaitFinish:
                _waitAfterAnim += dt;
                if (_waitAfterAnim < 0.55f || IsPlayerBusyAnimating()) return;
                RestoreAndCloseAddon("MateriaAttachDialog", ref _savedMeldDlgPos);
                RestoreAndCloseAddon("MateriaAttach", ref _savedMeldPos);
                _activeTask = TaskKind.None;
                BusyStatusText = string.Empty;
                ScheduleDelayedRefresh(0.35f, false, Loc.T("Meld concluído!"));
                break;
        }
    }

    private unsafe void TickRetrieve(float dt)
    {
        var dlgAddon = GetAddon("MateriaRetrieveDialog");
        if (dlgAddon != null) HideAddonOffscreen(dlgAddon, ref _savedRetrieveDlgPos);

        if (_stepTimer > 4.0f)
        {
            AbortTask(Loc.T("Tempo limite atingido ao remover matéria."));
            return;
        }

        switch (_retrieveStep)
        {
            case RetrieveStep.ConfirmDialog:
                if (dlgAddon == null || !dlgAddon->IsReady) return;
                var beginBtn = dlgAddon->GetComponentButtonById(17);
                if (beginBtn != null && !beginBtn->IsEnabled)
                {
                    AbortTask(Loc.T("Não foi possível iniciar a remoção da matéria."));
                    return;
                }
                FireSingleInt(dlgAddon, 0, true);
                _retrieveStep = RetrieveStep.WaitFinish;
                _stepTimer = 0f;
                _waitAfterAnim = 0f;
                break;

            case RetrieveStep.WaitFinish:
                _waitAfterAnim += dt;
                if (_waitAfterAnim < 0.55f || IsPlayerBusyAnimating()) return;
                RestoreAndCloseAddon("MateriaRetrieveDialog", ref _savedRetrieveDlgPos);
                _activeTask = TaskKind.None;
                BusyStatusText = string.Empty;
                ScheduleDelayedRefresh(0.35f, false, Loc.T("Matéria removida!"));
                break;
        }
    }

    // ==================== RECOMMENDED GEAR ====================

    /// <summary>
    /// Same as the Character window's "Recommended Gear" button: RecommendEquipModule computes the best gear in the
    /// inventory/Armoury Chest for the job (asynchronously, IsUpdating), then EquipRecommendedGear equips it.
    /// </summary>
    public unsafe void StartEquipRecommended(byte classJobId)
    {
        if (!CanActNow(out var reason))
        {
            OnActionCompleted?.Invoke(reason, false);
            return;
        }

        var module = RecommendEquipModule.Instance();
        if (module == null || !module->SetupForClassJob(classJobId))
        {
            OnActionCompleted?.Invoke(Loc.T("Não foi possível calcular o equipamento recomendado agora."), false);
            return;
        }

        _activeTask = TaskKind.EquipRecommended;
        _stepTimer = 0f;
        BusyStatusText = Loc.T("Calculando equipamento recomendado...");
    }

    private unsafe void TickEquipRecommended()
    {
        var module = RecommendEquipModule.Instance();
        if (module == null)
        {
            _activeTask = TaskKind.None;
            OnActionCompleted?.Invoke(Loc.T("Não foi possível calcular o equipamento recomendado agora."), false);
            return;
        }

        // give the module a moment to start, then wait while it scans the inventory
        if (_stepTimer < 0.15f || (module->IsUpdating && _stepTimer < 4f)) return;

        _activeTask = TaskKind.None;
        BusyStatusText = string.Empty;
        if (module->IsUpdating)
        {
            OnActionCompleted?.Invoke(Loc.T("Tempo limite ao calcular o equipamento recomendado."), false);
            return;
        }

        module->EquipRecommendedGear();
        _log.Information("[Gearlight] Equipamento recomendado equipado.");
        ScheduleDelayedRefresh(0.8f, reload3D: true, Loc.T("Equipamento recomendado equipado!"));
    }

    // ==================== BETTER GEAR SCAN ====================

    /// <summary>
    /// Pieces the game's own Recommended Gear would put on for the current job: (equipment slot, item id) of every
    /// recommended item that isn't worn yet. Null until the first scan finishes. Using the game's module keeps the
    /// "better gear" banner honest: clicking it equips exactly these.
    /// </summary>
    public List<(int Slot, uint ItemId)>? RecommendedSwaps { get; private set; }
    /// <summary>Job the last scan was for (a result for another job is ignored after a job change).</summary>
    public byte RecommendedSwapsJob { get; private set; }
    private byte _scanJob;
    private bool _scanRunning;
    private float _scanTimer;
    private DateTime _lastScanAt = DateTime.MinValue;

    /// <summary>Starts a background scan (at most every 4 s; skipped while another action or the Character window uses the module).</summary>
    public unsafe void RequestUpgradeScan(byte classJobId)
    {
        if (_scanRunning || IsBusy || classJobId == 0 || DateTime.UtcNow - _lastScanAt < TimeSpan.FromSeconds(3)) return;
        if (_condition[ConditionFlag.InCombat]) return;
        _lastScanAt = DateTime.UtcNow;
        var module = RecommendEquipModule.Instance();
        if (module == null || module->IsUpdating || !module->SetupForClassJob(classJobId)) return;
        _scanRunning = true;
        _scanTimer = 0f;
        _scanJob = classJobId;
    }

    private unsafe void TickUpgradeScan(float dt)
    {
        if (!_scanRunning) return;
        _scanTimer += dt;
        var module = RecommendEquipModule.Instance();
        if (module == null) { _scanRunning = false; return; }
        if (_scanTimer < 0.15f || (module->IsUpdating && _scanTimer < 4f)) return;
        _scanRunning = false;
        if (module->IsUpdating) return;

        var swaps = new List<(int, uint)>();
        var items = module->RecommendedItems;
        for (var i = 0; i < items.Length && i < 13; i++)
        {
            if (i == 5) continue; // belt slot, gone from the game
            var it = items[i].Value;
            if (it == null || it->ItemId == 0) continue;
            if (it->Container == InventoryType.EquippedItems) continue; // already worn
            swaps.Add((i, it->ItemId % 1_000_000));
        }
        RecommendedSwaps = swaps;
        RecommendedSwapsJob = _scanJob;
    }

    /// <summary>Forget the last scan (after equipping, so the banner hides until the next scan).</summary>
    public void ClearUpgradeScan()
    {
        RecommendedSwaps = null;
        _lastScanAt = DateTime.MinValue;
    }

    // ==================== HELPERS ====================

    private bool CanActNow(out string reason)
    {
        if (IsBusy)
        {
            reason = Loc.T("Aguarde a ação atual terminar.");
            return false;
        }
        if (_condition[ConditionFlag.InCombat])
        {
            reason = Loc.T("Indisponível em combate.");
            return false;
        }
        if (IsPlayerBusyAnimating())
        {
            reason = Loc.T("Personagem ocupado no momento.");
            return false;
        }
        reason = string.Empty;
        return true;
    }

    private bool IsPlayerBusyAnimating() =>
        _condition[ConditionFlag.MeldingMateria]
        || _condition[ConditionFlag.Casting]
        || _condition[ConditionFlag.Occupied39]
        || _condition[ConditionFlag.Occupied];

    private void ScheduleDelayedRefresh(float delaySeconds, bool reload3D, string? toast = null)
    {
        _pendingRefreshTimer = delaySeconds;
        _pendingRefreshReload3D = reload3D;
        _pendingToastMessage = toast;
    }

    private unsafe AtkUnitBase* GetAddon(string name)
    {
        var ptr = _gameGui.GetAddonByName(name, 1);
        return ptr.Address != 0 ? (AtkUnitBase*)ptr.Address : null;
    }

    private static unsafe void HideAddonOffscreen(AtkUnitBase* addon, ref (short X, short Y, bool Saved) saved)
    {
        if (addon == null) return;
        if (!saved.Saved)
        {
            saved = (addon->X, addon->Y, true);
        }
        addon->SetAlpha(0);
        addon->SetPosition(-4000, -4000);
    }

    private unsafe void RestoreAndCloseAddon(string name, ref (short X, short Y, bool Saved) saved)
    {
        var addon = GetAddon(name);
        if (addon != null)
        {
            addon->SetAlpha(255);
            if (saved.Saved)
                addon->SetPosition(saved.X, saved.Y);
            addon->Close(true);
        }
        saved = default;
    }

    /// <summary>The extraction window, hidden off-screen, must never stay open (it greys out the game's Character window).</summary>
    private static unsafe void HideMaterializeAgent()
    {
        try
        {
            var agent = AgentMaterialize.Instance();
            if (agent != null && agent->IsAgentActive()) agent->Hide();
        }
        catch { /* best effort */ }
    }

    private unsafe void AbortTask(string message)
    {
        _log.Warning($"[Gearlight] Ação de matéria interrompida ({_activeTask}, passo {_extractStep}): {message}");
        RestoreAndCloseAddon("MaterializeDialog", ref _savedMaterializeDlgPos);
        RestoreAndCloseAddon("Materialize", ref _savedMaterializePos);
        if (_activeTask == TaskKind.ExtractMateria) HideMaterializeAgent();
        RestoreAndCloseAddon("MateriaAttachDialog", ref _savedMeldDlgPos);
        RestoreAndCloseAddon("MateriaAttach", ref _savedMeldPos);
        RestoreAndCloseAddon("MateriaRetrieveDialog", ref _savedRetrieveDlgPos);

        _extractQueue.Clear();
        _activeTask = TaskKind.None;
        BusyStatusText = string.Empty;
        OnActionCompleted?.Invoke(message, false);
    }

    private static unsafe int FindMaterializeSortedIndex(AgentMaterialize* agent, int equippedSlot)
    {
        var count = Math.Clamp(agent->ItemCount, 0, 140);
        var sorted = agent->ItemsSorted;
        for (var i = 0; i < count && i < sorted.Length; i++)
        {
            var entry = sorted[i].Value;
            if (entry == null || entry->Item == null) continue;
            if (entry->Item->Container == InventoryType.EquippedItems
                && entry->Item->Slot == equippedSlot
                && entry->Item->SpiritbondOrCollectability >= 10000)
            {
                return i;
            }
        }
        return -1;
    }

    private static unsafe int FindMateriaAttachItemIndex(AgentMateriaAttach* agent, int equippedSlot)
    {
        if (agent->Data == null) return -1;
        var count = Math.Clamp((int)agent->ItemCount, 0, 140);
        var sorted = agent->Data->ItemsSorted;
        for (var i = 0; i < count && i < sorted.Length; i++)
        {
            var entry = sorted[i].Value;
            if (entry == null || entry->Item == null) continue;
            if (entry->Item->Container == InventoryType.EquippedItems && entry->Item->Slot == equippedSlot)
                return i;
        }
        return -1;
    }

    private static unsafe int FindMateriaAttachMateriaIndex(AgentMateriaAttach* agent, uint materiaItemId)
    {
        if (agent->Data == null) return -1;
        var count = Math.Clamp((int)agent->MateriaCount, 0, 140);
        var sorted = agent->Data->MateriaSorted;
        for (var i = 0; i < count && i < sorted.Length; i++)
        {
            var entry = sorted[i].Value;
            if (entry == null || entry->Item == null) continue;
            if (entry->Item->ItemId == materiaItemId || entry->Item->GetBaseItemId() == materiaItemId)
                return i;
        }
        return -1;
    }

    private static unsafe void FireSingleInt(AtkUnitBase* addon, int v0, bool close)
    {
        var values = stackalloc AtkValue[1];
        values[0] = new AtkValue { Type = AtkValueType.Int, Int = v0 };
        addon->FireCallback(1, values, close);
    }

    private static unsafe void FireIntPair(AtkUnitBase* addon, int v0, int v1, bool close)
    {
        var values = stackalloc AtkValue[2];
        values[0] = new AtkValue { Type = AtkValueType.Int, Int = v0 };
        values[1] = new AtkValue { Type = AtkValueType.Int, Int = v1 };
        addon->FireCallback(2, values, close);
    }

    public void Dispose()
    {
        _lifecycle.UnregisterListener(AddonEvent.PostSetup, PlateWindow, OnPlateWindowSetup);
        if (_activeTask != TaskKind.None)
        {
            RestoreAndCloseAddon("MaterializeDialog", ref _savedMaterializeDlgPos);
            RestoreAndCloseAddon("Materialize", ref _savedMaterializePos);
            RestoreAndCloseAddon("MateriaAttachDialog", ref _savedMeldDlgPos);
            RestoreAndCloseAddon("MateriaAttach", ref _savedMeldPos);
            RestoreAndCloseAddon("MateriaRetrieveDialog", ref _savedRetrieveDlgPos);
            _activeTask = TaskKind.None;
        }
    }
}
