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
        CastGlamour = 5,
    }

    private enum CastGlamourStep
    {
        OpenMenu = 0,
        SelectGlamour = 1,
        ConfirmExecute = 2,
        WaitFinish = 3,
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
    private readonly IToastGui _toastGui;
    private readonly IPluginLog _log;

    private TaskKind _activeTask = TaskKind.None;
    private ExtractStep _extractStep;
    private MeldStep _meldStep;
    private RetrieveStep _retrieveStep;
    private CastGlamourStep _castGlamourStep;

    private int _glamourTargetSlot = -1;
    private uint _glamourTargetItemId;
    private uint _glamourTargetIconId;
    private string _glamourTargetName = string.Empty;
    private int _glamourTryPhase;
    private bool _glamourSawPrompt;
    private (short X, short Y, bool Saved) _savedMiragePrismPos;
    private (short X, short Y, bool Saved) _savedMirageExecPos;

    private readonly Queue<int> _extractQueue = new();
    private int _extractTargetSlot = -1;
    private float _extractOpenAskedAt = -1f;
    private int _extractCatPhase;
    private float _meldOpenAskedAt = -1f;
    private float _extractItemTime;      // time spent on the current piece (never reset by retries)
    private int _extractConfirmRetries;  // re-clicks while waiting for the game's confirm dialog
    private int _extractDoneCount;

    private int _meldTargetSlot = -1;
    private uint _meldMateriaItemId;
    private int _meldExpectedItemIdx = -1;
    private int _meldConfirmRetries;
    private int _meldTryPhase;
    private int _meldInitialMateriaCount;
    private int _meldInitialBagQty;
    private float _meldReadyTimer;
    private bool _meldSawPrompt;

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
    private bool _promptRootHidden;
    private float _suppressLiveAnimTimer;
    private float _repairAnimWindow;

    /// <summary>A repair was sent in the last few seconds: the stage copies the character's repair animation if one plays.</summary>
    public bool IsRepairAnimWindow => _repairAnimWindow > 0f;

    // the "repaired" message waits for the character's repair animation to end (it showed while the hands still moved)
    private string? _repairToast;
    private float _repairToastElapsed;
    private uint _repairIdleTimeline;
    private bool _repairSawAnim;
    private uint _repairAnimTimeline; // the first non-stance timeline: the repair animation itself

    private static unsafe uint LocalBodyTimeline()
    {
        var ctrl = FFXIVClientStructs.FFXIV.Client.Game.Control.Control.Instance();
        var lp = ctrl != null ? ctrl->LocalPlayer : null;
        return lp != null ? lp->Character.Timeline.TimelineSequencer.GetSlotTimeline(0) : 0u;
    }

    private void StartRepairToast(string message)
    {
        _repairToast = message;
        _repairToastElapsed = 0f;
        _repairIdleTimeline = LocalBodyTimeline();
        _repairSawAnim = false;
        _repairAnimTimeline = 0;
    }

    private void TickRepairToast(float dt)
    {
        if (_repairToast == null) return;
        _repairToastElapsed += dt;
        var tl = LocalBodyTimeline();
        if (!_repairSawAnim && tl != _repairIdleTimeline)
        {
            _repairSawAnim = true;
            _repairAnimTimeline = tl;
            _log.Information($"[Gearlight] Reparo: animação {tl} começou ({_repairToastElapsed:F2} s, postura {_repairIdleTimeline}).");
        }
        // as soon as the repair animation itself ends (not waiting for the blend back into the stance); no animation
        // within 1 s; or a safety limit
        if ((_repairSawAnim && tl != _repairAnimTimeline) || (!_repairSawAnim && _repairToastElapsed > 1.0f) || _repairToastElapsed > 6f)
        {
            _log.Information($"[Gearlight] Reparo: mensagem depois de {_repairToastElapsed:F2} s (timeline agora {tl}, animação vista: {_repairSawAnim}).");
            var msg = _repairToast;
            _repairToast = null;
            _repairAnimWindow = 0f;
            OnActionCompleted?.Invoke(msg, false);
        }
    }

    public bool IsBusy => _activeTask != TaskKind.None;

    /// <summary>Extracting materia right now (the stage shows a progress bar).</summary>
    public bool IsExtracting => _activeTask == TaskKind.ExtractMateria;

    /// <summary>True while Gearlight is driving Cast Glamour headlessly offscreen.</summary>
    public bool IsCastingGlamour => _activeTask == TaskKind.CastGlamour;

    /// <summary>Any materia action whose animation the stage copies (extract, meld — success or failure — and retrieve).</summary>
    public bool IsMateriaAnimating =>
        _suppressLiveAnimTimer <= 0f
        && !IsGamePromptVisible()
        && (_activeTask == TaskKind.ExtractMateria
            || _activeTask == TaskKind.RetrieveMateria
            || (_activeTask == TaskKind.MeldMateria && _meldStep == MeldStep.WaitFinish && !IsMeldDialogVisible() && (!_meldSawPrompt || _waitAfterAnim >= 0.25f))
            || (_activeTask == TaskKind.None && _condition[ConditionFlag.MeldingMateria] && !IsMeldDialogVisible()));

    /// <summary>True while the game's SelectYesno prompt is currently open.</summary>
    public unsafe bool HasOpenGamePrompt => IsGamePromptVisible();

    private unsafe bool IsMeldDialogVisible()
    {
        var d = GetAddon("MateriaAttachDialog");
        return d != null && d->IsVisible;
    }

    // The extraction isn't a cast (no cast time anywhere). From the click to the end a piece takes about 3.8 s
    // (dalamud.log; with Automaton the whole animation even happens before we see the confirmation), so the bar fills
    // over that from the piece's start and holds at 95% until the game is really done; the window completes it.
    private const float ExtractPieceSeconds = 3.8f;

    /// <summary>0..1 progress of the piece being extracted (time since it started; at most 90% until it ends, so the
    /// last stretch is a visible fill rather than a jump).</summary>
    public float? ExtractProgress => _activeTask == TaskKind.ExtractMateria
        ? Math.Clamp(_extractItemTime / ExtractPieceSeconds, 0f, 0.9f)
        : null;

    // ---------- the game's yes/no prompts (they open behind Gearlight's full-bleed window) ----------

    /// <summary>A visible game yes/no prompt: its text, its button labels and whether "yes" can be pressed now.</summary>
    public sealed record GamePrompt(nint Addon, string Text, string Yes, string No, bool YesEnabled);

    /// <summary>The game's SelectYesno prompt when it is on screen (e.g. "save the gearset without the missing weapon?",
    /// "update the portrait too?"), else null. When <paramref name="hideOffscreen"/> is true, hides SelectYesno's
    /// RootNode while Gearlight mirrors it on top (leaving its position and opacity untouched for instant Show).</summary>
    public unsafe GamePrompt? ReadGamePrompt(bool hideOffscreen = false)
    {
        try
        {
            var a = GetAddon("SelectYesno");
            if (a == null || !a->IsVisible || !a->IsReady)
            {
                if (_promptRootHidden && (a == null || !a->IsVisible))
                {
                    if (a != null && a->RootNode != null) a->RootNode->ToggleVisibility(true);
                    _promptRootHidden = false;
                }
                return null;
            }
            var y = (AddonSelectYesno*)a;
            var text = y->PromptText != null ? Dalamud.Utility.Utf8StringExtensions.ExtractText(y->PromptText->NodeText) : string.Empty;
            if (string.IsNullOrWhiteSpace(text)) return null;
            var yes = ButtonLabel(y->YesButton);
            var no = ButtonLabel(y->NoButton);
            // prompts with a "confirm" checkbox keep their Yes disabled until it is ticked in the game's window
            var yesEnabled = y->YesButton != null && y->YesButton->IsEnabled;
            if (hideOffscreen && a->RootNode != null)
            {
                a->RootNode->ToggleVisibility(false);
                _promptRootHidden = true;
            }
            return new GamePrompt((nint)a, text.Trim(), yes, no, yesEnabled);
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "[Gearlight] Falha ao ler a pergunta do jogo");
            return null;
        }
    }

    /// <summary>Restores the game's SelectYesno window immediately (e.g. on "Show" or window close).</summary>
    public unsafe void RestoreGamePrompt()
    {
        var a = GetAddon("SelectYesno");
        if (a != null)
        {
            if (a->RootNode != null) a->RootNode->ToggleVisibility(true);
            a->SetAlpha(255);
            a->IsVisible = true;
        }
        _promptRootHidden = false;
    }

    private unsafe bool IsGamePromptVisible()
    {
        var a = GetAddon("SelectYesno");
        return a != null && a->IsVisible;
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
        if (_promptRootHidden)
        {
            // Keep RootNode hidden while closing so it never flashes; TickAlphaRestore re-enables it once closed.
            _alphaRestore["SelectYesno"] = 0.25f;
            _promptRootHidden = false;
        }
        _log.Information($"[Gearlight] Pergunta do jogo respondida pela Gearlight: {(yes ? "sim" : "não")}.");
        FireSingleInt(a, yes ? 0 : 1, true);
        if (!yes && _activeTask == TaskKind.MeldMateria)
        {
            _suppressLiveAnimTimer = 1.5f;
            RestoreAndCloseAddon("MateriaAttachDialog", ref _savedMeldDlgPos);
            RestoreAndCloseAddon("MateriaAttach", ref _savedMeldPos);
            HideMateriaAttachAgent();
            _activeTask = TaskKind.None;
            BusyStatusText = string.Empty;
        }
        else if (!yes && _activeTask == TaskKind.CastGlamour)
        {
            RestoreAndCloseAddon("MiragePrismExecute", ref _savedMirageExecPos);
            RestoreAndCloseAddon("MiragePrism", ref _savedMiragePrismPos);
            _activeTask = TaskKind.None;
            BusyStatusText = string.Empty;
        }
    }
    public string BusyStatusText { get; private set; } = string.Empty;

    /// <summary>
    /// Fired when an action finishes or a delayed post-action data refresh settles: (toastMessage, reload3D).
    /// </summary>
    public event Action<string, bool>? OnActionCompleted;

    public GearActionService(IGameGui gameGui, ICondition condition, IAddonLifecycle lifecycle, IToastGui toastGui, IPluginLog log)
    {
        _gameGui = gameGui;
        _condition = condition;
        _lifecycle = lifecycle;
        _toastGui = toastGui;
        _log = log;
        _lifecycle.RegisterListener(AddonEvent.PostSetup, PlateWindow, OnPlateWindowSetup);
        _lifecycle.RegisterListener(AddonEvent.PostSetup, "MiragePrism", OnMirageWindowSetup);
        _lifecycle.RegisterListener(AddonEvent.PostSetup, "MiragePrismExecute", OnMirageWindowSetup);
        _toastGui.ErrorToast += OnErrorToast;
    }

    private unsafe void OnMirageWindowSetup(AddonEvent type, AddonArgs args)
    {
        if (_activeTask != TaskKind.CastGlamour || args.Addon.Address == 0) return;
        var addon = (AtkUnitBase*)args.Addon.Address;
        if (args.AddonName == "MiragePrism")
            HideAddonOffscreen(addon, ref _savedMiragePrismPos);
        else
            HideAddonOffscreen(addon, ref _savedMirageExecPos);
    }

    private void OnErrorToast(ref Dalamud.Game.Text.SeStringHandling.SeString message, ref bool isHandled)
    {
        if (_activeTask == TaskKind.MeldMateria)
            _log.Warning($"[Gearlight] Meld ErrorToast do jogo: '{message.TextValue}'");
        else if (_activeTask == TaskKind.CastGlamour)
            _log.Warning($"[Gearlight] CastGlamour ErrorToast do jogo: '{message.TextValue}'");
    }

    // ---------- filling the game's open Glamour Plate editor (Try On "build this look on a plate") ----------

    /// <summary>The game's Glamour Plate editor is open and visible (opened by the player, not our hidden plate load).</summary>
    public unsafe bool IsPlateEditorOpen
    {
        get
        {
            if (_suppressPlateWindow) return false;
            var agent = AgentMiragePrismMiragePlate.Instance();
            if (agent == null || !agent->AgentInterface.IsAgentActive() || agent->Data == null) return false;
            var addon = GetAddon(PlateWindow);
            // open mode 2 = "Plate Selection" (from the Gear Set list, anywhere): plates can only be picked there,
            // edited only in the editor opened at a Glamour Dresser
            return addon != null && addon->IsVisible && agent->Data->OpenMode != 2;
        }
    }

    /// <summary>
    /// Puts pieces into the plate currently selected in the game's editor, through the same game function as picking
    /// a piece there (slot = Glamour Plate slot 0..11). Nothing is saved: the player checks and clicks Save in the
    /// game's window. Returns how many slots were filled.
    /// </summary>
    public unsafe int FillOpenPlate(IEnumerable<(int PlateSlot, AgentMiragePrismMiragePlateData.ItemSource Source, uint SourceId, uint ItemId, byte Stain0, byte Stain1)> pieces)
    {
        if (!IsPlateEditorOpen) return 0;
        var agent = AgentMiragePrismMiragePlate.Instance();
        var data = agent->Data;
        var previous = data->SelectedItemIndex;
        var filled = 0;
        try
        {
            foreach (var p in pieces)
            {
                if (p.PlateSlot is < 0 or > 11) continue;
                data->SelectedItemIndex = (uint)p.PlateSlot;
                agent->SetSelectedItemData(p.Source, p.SourceId, p.ItemId, p.Stain0, p.Stain1);
                filled++;
            }
        }
        catch (Exception ex)
        {
            _log.Error(ex, "[Gearlight] Falha ao preencher a Glamour Plate.");
        }
        finally
        {
            data->SelectedItemIndex = previous;
        }
        _log.Information($"[Gearlight] Glamour Plate: {filled} peça(s) colocada(s) no editor do jogo (não salvo; modo de abertura {data->OpenMode}).");
        return filled;
    }

    /// <summary>How the open plate window was opened (logged: tells whether it can edit away from a Glamour Dresser).</summary>
    public unsafe uint PlateEditorOpenMode
    {
        get
        {
            var agent = AgentMiragePrismMiragePlate.Instance();
            return agent != null && agent->Data != null ? agent->Data->OpenMode : 0;
        }
    }

    /// <summary>A short message in the game's own toast (Gearlight closes to let the player see the plate window).</summary>
    public void ShowGameToast(string message) => _toastGui.ShowQuest(message);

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
                _repairAnimWindow = 4f;
                ScheduleDelayedRefresh(0.40f, false);
                StartRepairToast(Loc.T("Item reparado!"));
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
                _repairAnimWindow = 4f;
                ScheduleDelayedRefresh(0.40f, false);
                StartRepairToast(Loc.T("Equipamentos reparados!"));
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
        _meldConfirmRetries = 0;
        _meldTryPhase = 0;
        _meldInitialMateriaCount = EquippedMateriaCount(equippedSlot);
        _meldInitialBagQty = InventoryItemCount(materiaItemId);
        _meldOpenAskedAt = -1f;
        _meldReadyTimer = 0f;
        _meldSawPrompt = false;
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

    /// <summary>
    /// Applies a real in-game Glamour (consuming 1 Glamour Prism) to an equipped slot headlessly by driving
    /// MiragePrism and MiragePrismExecute offscreen so the vanilla windows never flash on screen.
    /// </summary>
    public unsafe bool CastGlamourHeadless(int equippedSlot, uint glamourItemId, uint glamourIconId, string glamourItemName, IEnumerable<string> glamourLabels)
    {
        if (equippedSlot is < 0 or >= 14 || glamourItemId == 0 || string.IsNullOrWhiteSpace(glamourItemName))
            return false;
        if (!CanActNow(out var reason))
        {
            OnActionCompleted?.Invoke(reason, false);
            return false;
        }
        var inv = InventoryManager.Instance();
        var cur = inv != null ? inv->GetInventorySlot(InventoryType.EquippedItems, equippedSlot) : null;
        if (cur == null || cur->ItemId == 0)
        {
            OnActionCompleted?.Invoke(Loc.T("Nenhum item equipado neste slot."), false);
            return false;
        }

        _glamourTargetSlot = equippedSlot;
        _glamourTargetItemId = glamourItemId % 1_000_000;
        _glamourTargetIconId = glamourIconId;
        _glamourTargetName = glamourItemName.Trim();
        _glamourTryPhase = 0;
        _glamourSawPrompt = false;
        _savedMiragePrismPos = default;
        _savedMirageExecPos = default;

        if (!OpenItemMenuEntry(InventoryType.EquippedItems, equippedSlot, glamourLabels, "glamour"))
            return false;

        _activeTask = TaskKind.CastGlamour;
        _castGlamourStep = CastGlamourStep.OpenMenu;
        _stepTimer = 0f;
        _waitAfterAnim = 0f;
        BusyStatusText = Loc.T("Aplicando glamour...");
        _log.Information($"[Gearlight] CastGlamour: iniciando slot {equippedSlot} -> '{_glamourTargetName}' ({_glamourTargetItemId}).");
        return true;
    }

    private string _menuPurpose = string.Empty;

    /// <summary>
    /// Discards an item the way the game's own "Discard" does: <c>AgentInventoryContext.DiscardItem</c> opens the
    /// game's "Discard …?" Yes/No (shown on the stage by the prompt mirror); nothing is thrown away until the player
    /// confirms there. Going through the item context menu by its label didn't open for Armoury items (feedback).
    /// </summary>
    public unsafe bool DiscardItem(InventoryType container, int slot)
    {
        var agent = AgentInventoryContext.Instance();
        var inv = InventoryManager.Instance();
        if (agent == null || inv == null || slot < 0) return false;
        var item = inv->GetInventorySlot(container, slot);
        if (item == null || item->ItemId == 0) return false;
        // owner window for the confirmation: an open inventory window if there is one (the game passes its own)
        uint addonId = 0;
        foreach (var name in new[] { "ArmouryBoard", "InventoryExpansion", "InventoryLarge", "Inventory" })
            if (GetAddon(name) is var a && a != null) { addonId = a->Id; break; }
        agent->DiscardItem(item, container, slot, addonId);
        _log.Information($"[Gearlight] Limpeza: descarte pedido para {item->ItemId} ({container} #{slot}), confirmação do jogo aberta.");
        return true;
    }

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
        if (menu == null || !menu->IsVisible || !menu->IsReady || menu->AtkValues == null) return;

        // ContextMenu: entry labels are contiguous string AtkValues starting at the first string >= index 7 (index 8 in 7.x).
        // Using the actual first string index (instead of hardcoded 7) avoids off-by-one shifts that hit the next entry.
        var firstStrIdx = -1;
        for (var i = 7; i < menu->AtkValuesCount; i++)
        {
            var v = menu->AtkValues[i];
            if (v.Type is not (AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString)) continue;
            if (firstStrIdx < 0) firstStrIdx = i;
            var text = v.String.ToString()?.Trim();
            if (string.IsNullOrEmpty(text) || !_dyeLabels.Contains(text)) continue;

            var entryIdx = i - firstStrIdx;
            var values = stackalloc AtkValue[5];
            values[0] = new AtkValue { Type = AtkValueType.Int, Int = 0 };
            values[1] = new AtkValue { Type = AtkValueType.Int, Int = entryIdx };
            values[2] = new AtkValue { Type = AtkValueType.Int, Int = 0 };
            values[3] = new AtkValue { Type = AtkValueType.Int, Int = 0 };
            values[4] = new AtkValue { Type = AtkValueType.Int, Int = 0 };
            menu->FireCallback(5, values, true);
            _log.Information($"[Gearlight] Menu do item ({_menuPurpose}): entrada '{text}' (idx={entryIdx}, atk={i}) acionada.");
            _dyeMenuWait = 0f;
            return;
        }
    }

    public void Update(float dt)
    {
        if (_suppressLiveAnimTimer > 0f) _suppressLiveAnimTimer = MathF.Max(0f, _suppressLiveAnimTimer - dt);
        if (_repairAnimWindow > 0f) _repairAnimWindow = MathF.Max(0f, _repairAnimWindow - dt);
        TickRepairToast(dt);
        TickDyeMenu(dt);
        TickAlphaRestore(dt);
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
            case TaskKind.CastGlamour:
                TickCastGlamour(dt);
                break;
        }
    }

    private unsafe void TickCastGlamour(float dt)
    {
        var mp = GetAddon("MiragePrism");
        if (mp != null) HideAddonOffscreen(mp, ref _savedMiragePrismPos);
        var ex = GetAddon("MiragePrismExecute");
        if (ex != null) HideAddonOffscreen(ex, ref _savedMirageExecPos);
        var itemTip = GetAddon("ItemDetail");
        if (itemTip != null && itemTip->IsVisible) itemTip->IsVisible = false;

        var timeout = _castGlamourStep == CastGlamourStep.WaitFinish ? 6.0f : 3.5f;
        if (_stepTimer > timeout && !(_castGlamourStep == CastGlamourStep.WaitFinish && IsGamePromptVisible()))
        {
            AbortTask(Loc.T("Tempo limite atingido ao aplicar glamour."));
            return;
        }

        switch (_castGlamourStep)
        {
            case CastGlamourStep.OpenMenu:
                if (mp == null || !mp->IsReady || mp->AtkValues == null || mp->AtkValuesCount <= 2314) return;
                _castGlamourStep = CastGlamourStep.SelectGlamour;
                _glamourTryPhase = 0;
                _stepTimer = 0f;
                break;

            case CastGlamourStep.SelectGlamour:
            {
                if (ex != null && ex->IsReady)
                {
                    _castGlamourStep = CastGlamourStep.ConfirmExecute;
                    _stepTimer = 0f;
                    return;
                }
                if (mp == null || !mp->IsReady || mp->AtkValues == null || _stepTimer < 0.06f) return;

                var idx = FindMiragePrismGlamourIndex(mp, _glamourTargetName, out var matchedAtk);
                if (idx < 1)
                {
                    if (_stepTimer < 0.5f) return;
                    _log.Warning($"[Gearlight] CastGlamour: '{_glamourTargetName}' não encontrado na lista de MiragePrism.");
                    AbortTask(Loc.T("Peça não encontrada na lista de Glamour do jogo."));
                    return;
                }

                if (_glamourTryPhase == 0)
                {
                    _glamourTryPhase = 1;
                    var rightList = FindMiragePrismRightList(mp, out var listNodeId, out var listLen);
                    if (rightList != null && idx < listLen)
                    {
                        rightList->SelectItem(idx);
                        rightList->DispatchItemEvent(idx, AtkEventType.ListItemClick);
                        _log.Information($"[Gearlight] CastGlamour: DispatchItemEvent(ListItemClick, idx={idx}) na lista direita (node={listNodeId}, len={listLen}, atk={matchedAtk}).");
                    }
                    else
                    {
                        _log.Warning($"[Gearlight] CastGlamour: lista direita não encontrada ou idx={idx} >= len={listLen} (node={listNodeId}).");
                    }
                }
                else if (_glamourTryPhase == 1 && _stepTimer > 0.40f)
                {
                    _glamourTryPhase = 2;
                    var rightList = FindMiragePrismRightList(mp, out var listNodeId, out var listLen);
                    if (rightList != null && idx < listLen)
                    {
                        rightList->DispatchItemEvent(idx, AtkEventType.ListItemDoubleClick);
                        _log.Information($"[Gearlight] CastGlamour: fallback DispatchItemEvent(ListItemDoubleClick, idx={idx}) (node={listNodeId}).");
                    }
                }
                else if (_glamourTryPhase == 2 && _stepTimer > 0.80f)
                {
                    _glamourTryPhase = 3;
                    var rightList = FindMiragePrismRightList(mp, out var listNodeId, out var listLen);
                    if (rightList != null && idx < listLen && rightList->ItemRendererList != null)
                    {
                        var renderer = rightList->ItemRendererList[idx].AtkComponentListItemRenderer;
                        if (renderer != null && ClickAddonButton(mp, &renderer->AtkComponentButton, out var evtParam))
                            _log.Information($"[Gearlight] CastGlamour: fallback ClickAddonButton(idx={idx}, node={listNodeId}, param={evtParam}).");
                    }
                }
                break;
            }

            case CastGlamourStep.ConfirmExecute:
            {
                if (ex == null || !ex->IsReady || ex->AtkValues == null || ex->AtkValuesCount <= 6) return;
                var v6 = ex->AtkValues[6];
                var execVal = v6.Type == AtkValueType.UInt ? v6.UInt
                    : v6.Type == AtkValueType.Int ? (uint)v6.Int
                    : 0u;
                // AtkValues[6] holds the glamour item's IconId in MiragePrismExecute.
                if (execVal != _glamourTargetIconId && execVal % 1_000_000 != _glamourTargetItemId)
                {
                    _log.Warning($"[Gearlight] CastGlamour: MiragePrismExecute mostra valor {execVal}, esperado icon={_glamourTargetIconId}/item={_glamourTargetItemId} — abortando por segurança.");
                    AbortTask(Loc.T("Não foi possível confirmar a peça escolhida no Glamour."));
                    return;
                }
                if (ex->AtkValuesCount > 21 && ex->AtkValues[21].Type == AtkValueType.Int && ex->AtkValues[21].Int == 0)
                {
                    _log.Warning($"[Gearlight] CastGlamour: MiragePrismExecute indicou canCast=0 para {_glamourTargetItemId}.");
                    AbortTask(Loc.T("Não foi possível aplicar o glamour (verifique nível, classe ou Glamour Prism)."));
                    return;
                }

                FireSingleInt(ex, 0, true);
                _log.Information($"[Gearlight] CastGlamour: confirmado MiragePrismExecute (icon={execVal}, item={_glamourTargetItemId}) via cb(0).");
                _castGlamourStep = CastGlamourStep.WaitFinish;
                _stepTimer = 0f;
                _waitAfterAnim = 0f;
                break;
            }

            case CastGlamourStep.WaitFinish:
            {
                if (IsGamePromptVisible())
                {
                    _glamourSawPrompt = true;
                    _stepTimer = 0f;
                    _waitAfterAnim = 0f;
                    return;
                }
                _waitAfterAnim += dt;
                var inv = InventoryManager.Instance();
                var cur = inv != null ? inv->GetInventorySlot(InventoryType.EquippedItems, _glamourTargetSlot) : null;
                var curGlam = cur != null ? cur->GlamourId % 1_000_000 : 0u;
                var applied = curGlam == _glamourTargetItemId;

                if (_glamourSawPrompt && !applied && _waitAfterAnim >= 0.35f && (ex == null || !ex->IsVisible))
                {
                    _log.Information($"[Gearlight] CastGlamour: cancelado na confirmação do jogo (slot {_glamourTargetSlot}).");
                    RestoreAndCloseAddon("MiragePrismExecute", ref _savedMirageExecPos);
                    RestoreAndCloseAddon("MiragePrism", ref _savedMiragePrismPos);
                    _activeTask = TaskKind.None;
                    BusyStatusText = string.Empty;
                    return;
                }

                if (!applied && _waitAfterAnim < 4.5f) return;

                RestoreAndCloseAddon("MiragePrismExecute", ref _savedMirageExecPos);
                RestoreAndCloseAddon("MiragePrism", ref _savedMiragePrismPos);
                _activeTask = TaskKind.None;
                BusyStatusText = string.Empty;

                if (applied)
                {
                    _log.Information($"[Gearlight] CastGlamour: sucesso no slot {_glamourTargetSlot} -> '{_glamourTargetName}' ({_glamourTargetItemId}) em {_waitAfterAnim:F2} s.");
                    ScheduleDelayedRefresh(0.35f, reload3D: true, Loc.T("Glamour aplicado: {0}.", _glamourTargetName));
                }
                else
                {
                    _log.Warning($"[Gearlight] CastGlamour: sem alteração no slot {_glamourTargetSlot} após {_waitAfterAnim:F2} s (glam={curGlam}, esperado={_glamourTargetItemId}).");
                    OnActionCompleted?.Invoke(Loc.T("Não foi possível aplicar o glamour (verifique nível, classe ou Glamour Prism)."), false);
                }
                break;
            }
        }
    }

    private static unsafe AtkComponentList* FindMiragePrismRightList(AtkUnitBase* mp, out uint nodeId, out int listLen)
    {
        nodeId = 0;
        listLen = 0;
        if (mp == null || mp->UldManager.NodeList == null) return null;
        AtkComponentList* best = null;
        var bestX = float.MinValue;
        for (var i = 0; i < mp->UldManager.NodeListCount; i++)
        {
            var node = mp->UldManager.NodeList[i];
            if (node == null) continue;
            var compNode = node->GetAsAtkComponentNode();
            if (compNode == null || compNode->Component == null) continue;
            if (compNode->Component->GetComponentType() != ComponentType.List) continue;
            var list = (AtkComponentList*)compNode->Component;
            // MiragePrism has two item lists: left (equipped/source) and right (glamour candidates). Pick the rightmost list.
            if (node->X > bestX)
            {
                bestX = node->X;
                best = list;
                nodeId = node->NodeId;
                listLen = list->ListLength;
            }
        }
        return best;
    }

    private static unsafe int FindMiragePrismGlamourIndex(AtkUnitBase* mp, string targetName, out int matchedAtk)
    {
        matchedAtk = -1;
        if (mp == null || mp->AtkValues == null) return -1;
        const int baseIdx = 2313; // 2313 is 'Remove' (list index 0), 2314+ are glamour items (list index 1+)
        var limit = Math.Min((int)mp->AtkValuesCount, 4000);
        var partialIdx = -1;
        var partialAtk = -1;
        for (var k = baseIdx + 1; k < limit; k++)
        {
            var v = mp->AtkValues[k];
            if (v.Type is not (AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString)) continue;
            var rawPtr = (nint)v.String.Value;
            if (rawPtr == 0) continue;
            var text = Dalamud.Memory.MemoryHelper.ReadSeStringNullTerminated(rawPtr).TextValue.Trim();
            if (string.IsNullOrEmpty(text)) continue;
            if (string.Equals(text, targetName, StringComparison.OrdinalIgnoreCase))
            {
                matchedAtk = k;
                return k - baseIdx;
            }
            if (partialIdx < 0 && text.Contains(targetName, StringComparison.OrdinalIgnoreCase))
            {
                partialIdx = k - baseIdx;
                partialAtk = k;
            }
        }
        if (partialIdx >= 1)
        {
            matchedAtk = partialAtk;
            return partialIdx;
        }
        return -1;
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
        _extractCatPhase = 0;
        _extractItemTime = 0f;
        _extractConfirmRetries = 0;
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

        // selecting the piece in the (hidden) extraction list makes the game show that item's tooltip, which popped
        // up behind Gearlight: keep it hidden while extracting (the game shows it again on the next real hover)
        var itemTip = GetAddon("ItemDetail");
        if (itemTip != null && itemTip->IsVisible) itemTip->IsVisible = false;

        // Watchdog per piece that no retry resets: the confirm step re-clicked every 1.4 s and reset _stepTimer, so
        // when the game's dialog never came the task stayed "Extracting…" forever and blocked every other action.
        _extractItemTime += dt;
        if (_stepTimer > 4.5f || _extractItemTime > 12f)
        {
            _log.Warning($"[Gearlight] Extração: tempo esgotado no passo {_extractStep} (slot {_extractTargetSlot}, {_extractItemTime:F1} s).");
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
                        {
                            var matAgent = AgentMaterialize.Instance();
                            if (matAgent != null) matAgent->Show();
                        }
                    }
                    return;
                }
                _extractOpenAskedAt = -1f;

                if (!menuAddon->IsReady) return;
                _extractStep = ExtractStep.SelectCategory;
                _extractCatPhase = 0;
                _stepTimer = 0f;
                break;

            case ExtractStep.SelectCategory:
            {
                var agent = AgentMaterialize.Instance();
                if (agent == null || menuAddon == null || !menuAddon->IsReady) return;
                if (agent->Category != 0)
                {
                    if (_extractCatPhase == 0)
                    {
                        _extractCatPhase = 1;
                        FireIntPair(menuAddon, 1, 0, false);
                    }
                    else if (_extractCatPhase == 1 && _stepTimer > 0.4f)
                    {
                        _extractCatPhase = 2;
                        FireIntPair(menuAddon, 1, 0, false);
                    }
                    return;
                }
                _extractStep = ExtractStep.SelectItem;
                _extractCatPhase = 0;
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
                    // the extraction started without us (a plugin such as Automaton confirms the game's dialog
                    // the moment it opens): the piece's spiritbond already dropped or the character is extracting
                    if (EquippedSpiritbond(_extractTargetSlot) < 10000 || _condition[ConditionFlag.Casting] || _condition[ConditionFlag.MeldingMateria])
                    {
                        _log.Information($"[Gearlight] Extração: confirmada fora da Gearlight (slot {_extractTargetSlot}), acompanhando.");
                        _extractDoneCount++;
                        _extractStep = ExtractStep.WaitFinish;
                        _stepTimer = 0f;
                        _waitAfterAnim = 0f;
                        return;
                    }
                    if (_stepTimer > 1.4f)
                    {
                        if (++_extractConfirmRetries > 3)
                        {
                            _log.Warning($"[Gearlight] Extração: a confirmação do jogo não abriu para o slot {_extractTargetSlot}.");
                            AbortTask(Loc.T("Não foi possível confirmar a extração de matéria."));
                            return;
                        }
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

    private static unsafe int EquippedMateriaCount(int equippedSlot)
    {
        var inv = InventoryManager.Instance();
        var item = inv != null ? inv->GetInventorySlot(InventoryType.EquippedItems, equippedSlot) : null;
        if (item == null || item->ItemId == 0) return 0;
        var count = 0;
        for (var i = 0; i < 5; i++)
            if (item->Materia[i] != 0) count++;
        return count;
    }

    private static unsafe int InventoryItemCount(uint baseItemId)
    {
        var inv = InventoryManager.Instance();
        if (inv == null || baseItemId == 0) return 0;
        InventoryType[] bags = [InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4];
        var total = 0;
        foreach (var bag in bags)
        {
            var c = inv->GetInventoryContainer(bag);
            if (c == null) continue;
            for (var i = 0; i < c->Size; i++)
            {
                var it = c->GetInventorySlot(i);
                if (it != null && it->ItemId != 0 && (it->ItemId == baseItemId || it->GetBaseItemId() == baseItemId))
                    total += Math.Max(1, it->Quantity);
            }
        }
        return total;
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

        // same as extraction: selections in the hidden window pop the item tooltip up behind Gearlight
        var itemTip = GetAddon("ItemDetail");
        if (itemTip != null && itemTip->IsVisible) itemTip->IsVisible = false;

        var timeout = _meldStep == MeldStep.WaitFinish ? 9.0f : 4.5f;
        if (_stepTimer > timeout)
        {
            AbortTask(Loc.T("Tempo limite atingido no Meld (verifique requisitos do item/Crafter)."));
            return;
        }

        switch (_meldStep)
        {
            case MeldStep.OpenMenu:
                if (menuAddon == null)
                {
                    // GeneralAction 13 = Materia Melding (12 is Repair, 14 is Materia Extraction).
                    // The action TOGGLES the window and takes a few frames to appear, so retry at most every 1.5 s.
                    if (_meldOpenAskedAt < 0f || _stepTimer - _meldOpenAskedAt > 1.5f)
                    {
                        _meldOpenAskedAt = _stepTimer;
                        var am = ActionManager.Instance();
                        var status = am != null ? am->GetActionStatus(ActionType.GeneralAction, 13) : uint.MaxValue;
                        var used = am != null && am->UseAction(ActionType.GeneralAction, 13);
                        var agent = AgentMateriaAttach.Instance();
                        if (!used && agent != null) agent->Show();
                        _log.Information($"[Gearlight] Meld: abrindo a janela (GeneralAction 13 status={status}, aceita={used}, agente ativo={(agent != null && agent->IsAgentActive())}).");
                    }
                    return;
                }
                _meldOpenAskedAt = -1f;

                if (!menuAddon->IsReady) return;
                _meldStep = MeldStep.SelectCategory;
                _meldTryPhase = 0;
                _stepTimer = 0f;
                break;

            case MeldStep.SelectCategory:
            {
                var agent = AgentMateriaAttach.Instance();
                if (agent == null || agent->Data == null || menuAddon == null || !menuAddon->IsReady) return;
                if (agent->Category != AgentMateriaAttach.FilterCategory.Equipped)
                {
                    if (_meldTryPhase == 0)
                    {
                        _meldTryPhase = 1;
                        _log.Information($"[Gearlight] Meld: categoria atual={agent->Category} (items={agent->ItemCount}), enviando cb(0, 6) [Equipped].");
                        FireIntPair(menuAddon, 0, (int)AgentMateriaAttach.FilterCategory.Equipped, false);
                    }
                    else if (_meldTryPhase == 1 && _stepTimer > 0.35f)
                    {
                        _meldTryPhase = 2;
                        _log.Information($"[Gearlight] Meld: categoria ainda={agent->Category}, tentando cb(0, 0).");
                        FireIntPair(menuAddon, 0, 0, false);
                    }
                    else if (_meldTryPhase == 2 && _stepTimer > 0.70f)
                    {
                        _meldTryPhase = 3;
                        // Fallback: some clients use 1-indexed dropdown (0=Equipped, 1=Inventory...) via cb(1, 0) or direct category write
                        _log.Information($"[Gearlight] Meld: categoria ainda={agent->Category}, tentando cb(1, 6) e cb(0, 6).");
                        FireIntPair(menuAddon, 1, (int)AgentMateriaAttach.FilterCategory.Equipped, false);
                    }
                    return;
                }
                _log.Information($"[Gearlight] Meld: categoria Equipped pronta (items={agent->ItemCount}, materias={agent->MateriaCount}).");
                _meldStep = MeldStep.SelectItem;
                _meldTryPhase = 0;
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
                    _log.Warning($"[Gearlight] Meld: slot {_meldTargetSlot} não encontrado na lista Equipped (ItemCount={agent->ItemCount}).");
                    AbortTask(Loc.T("Este equipamento não está apto para meld no momento."));
                    return;
                }

                _meldExpectedItemIdx = itemIdx;
                if (_meldTryPhase == 0)
                {
                    _meldTryPhase = 1;
                    FireIntPair(menuAddon, 1, itemIdx, false);
                    _log.Information($"[Gearlight] Meld: tentando selecionar item cb(1, {itemIdx}) (slot {_meldTargetSlot}, SelectedItem={agent->SelectedItemIndex}).");
                    return;
                }
                if (agent->SelectedItemIndex != itemIdx && _meldTryPhase == 1 && _stepTimer > 0.35f)
                {
                    _meldTryPhase = 2;
                    FireIntPair(menuAddon, 2, itemIdx, false);
                    _log.Information($"[Gearlight] Meld: fallback selecionar item cb(2, {itemIdx}) (SelectedItem={agent->SelectedItemIndex}).");
                    return;
                }
                if (agent->SelectedItemIndex != itemIdx && _stepTimer < 0.75f)
                    return;

                _log.Information($"[Gearlight] Meld: item selecionado (slot {_meldTargetSlot} -> idx {itemIdx}, SelectedItem={agent->SelectedItemIndex}, MateriaCount={agent->MateriaCount}).");
                _meldStep = MeldStep.SelectMateria;
                _meldTryPhase = 0;
                _stepTimer = 0f;
                break;
            }

            case MeldStep.SelectMateria:
            {
                if (dlgAddon != null && dlgAddon->IsReady)
                {
                    _meldStep = MeldStep.ConfirmDialog;
                    _meldTryPhase = 0;
                    _meldReadyTimer = 0f;
                    _stepTimer = 0f;
                    return;
                }

                var agent = AgentMateriaAttach.Instance();
                if (agent == null || agent->Data == null || menuAddon == null || !menuAddon->IsReady) return;
                if (_stepTimer < 0.08f) return;

                var matIdx = FindMateriaAttachMateriaIndex(agent, _meldMateriaItemId);
                if (matIdx < 0)
                {
                    _log.Warning($"[Gearlight] Meld: matéria {_meldMateriaItemId} não encontrada (MateriaCount={agent->MateriaCount}, SelectedItem={agent->SelectedItemIndex}).");
                    AbortTask(Loc.T("Matéria incompatível ou indisponível na bolsa."));
                    return;
                }

                if (_meldTryPhase == 0)
                {
                    _meldTryPhase = 1;
                    FireIntPair(menuAddon, 2, matIdx, false);
                    _log.Information($"[Gearlight] Meld: tentando selecionar matéria cb(2, {matIdx}) (item {_meldMateriaItemId}).");
                    return;
                }
                if (_meldTryPhase == 1 && _stepTimer > 0.45f)
                {
                    _meldTryPhase = 2;
                    FireIntPair(menuAddon, 3, matIdx, false);
                    _log.Information($"[Gearlight] Meld: fallback selecionar matéria cb(3, {matIdx}) (item {_meldMateriaItemId}).");
                    _meldStep = MeldStep.ConfirmDialog;
                    _meldTryPhase = 0;
                    _meldReadyTimer = 0f;
                    _stepTimer = 0f;
                    return;
                }
                break;
            }

            case MeldStep.ConfirmDialog:
            {
                if (dlgAddon == null || !dlgAddon->IsReady)
                {
                    // Another plugin (e.g. Automaton / YesAlready) may have confirmed MateriaAttachDialog before we saw it.
                    if (_condition[ConditionFlag.MeldingMateria] || _condition[ConditionFlag.Casting])
                    {
                        _log.Information($"[Gearlight] Meld: confirmado fora da Gearlight (slot {_meldTargetSlot}), acompanhando.");
                        _meldStep = MeldStep.WaitFinish;
                        _meldSawPrompt = false;
                        _stepTimer = 0f;
                        _waitAfterAnim = 0f;
                        return;
                    }
                    if (_stepTimer > 1.4f)
                    {
                        if (++_meldConfirmRetries > 2)
                        {
                            AbortTask(Loc.T("Não é possível engastar esta matéria (verifique classe/nível de Crafter ou overmeld)."));
                            return;
                        }
                        var agent = AgentMateriaAttach.Instance();
                        if (agent != null && agent->Data != null && menuAddon != null)
                        {
                            var matIdx = FindMateriaAttachMateriaIndex(agent, _meldMateriaItemId);
                            if (matIdx >= 0) FireIntPair(menuAddon, 2, matIdx, false);
                        }
                        _stepTimer = 0f;
                    }
                    return;
                }

                // Opening MateriaAttachDialog requests the server to enter ConditionFlag.MeldingMateria (~220 ms RTT).
                // Clicking 'Meld' before MeldingMateria is active causes the game to reject it with
                // "Unable to execute command under normal conditions."
                if (!_condition[ConditionFlag.MeldingMateria])
                {
                    if (_stepTimer < 1.5f) return;
                }
                else
                {
                    _meldReadyTimer += dt;
                    if (_meldReadyTimer < 0.08f) return;
                }

                var meldBtn = dlgAddon->GetComponentButtonById(35);
                if (meldBtn != null && !meldBtn->IsEnabled)
                {
                    if (_stepTimer < 0.6f) return;
                    AbortTask(Loc.T("Não é possível engastar esta matéria (verifique classe/nível de Crafter ou overmeld)."));
                    return;
                }

                var btnLabel = meldBtn != null ? ButtonLabel(meldBtn) : "null";
                uint evtParam = 0;
                var clickedViaEvt = meldBtn != null && ClickAddonButton(dlgAddon, meldBtn, out evtParam);
                if (!clickedViaEvt)
                {
                    FireSingleInt(dlgAddon, 0, true);
                    _log.Information($"[Gearlight] Meld: confirmado via fallback cb(0) no slot {_meldTargetSlot} (btn35='{btnLabel}').");
                }
                else
                {
                    _log.Information($"[Gearlight] Meld: botão '{btnLabel}' (btn35, param={evtParam}) clicado no slot {_meldTargetSlot}.");
                }
                _meldStep = MeldStep.WaitFinish;
                _meldSawPrompt = false;
                _stepTimer = 0f;
                _waitAfterAnim = 0f;
                break;
            }

            case MeldStep.WaitFinish:
            {
                // Overmeld / bind confirmation opens SelectYesno: wait for the player to answer without timing out.
                if (IsGamePromptVisible())
                {
                    _meldSawPrompt = true;
                    _stepTimer = 0f;
                    _waitAfterAnim = 0f;
                    return;
                }
                _waitAfterAnim += dt;
                var curMatCount = EquippedMateriaCount(_meldTargetSlot);
                var curBagQty = InventoryItemCount(_meldMateriaItemId);
                var outcomeSeen = curMatCount > _meldInitialMateriaCount || curBagQty < _meldInitialBagQty;

                // If SelectYesno was closed with No / Escape in the game's own window, FFXIV either keeps
                // MateriaAttachDialog open (ready to retry) or drops MeldingMateria with no item/bag change:
                // cancel cleanly instead of waiting 6.5 s or triggering a phantom stage animation.
                if (_meldSawPrompt && !outcomeSeen && _waitAfterAnim >= 0.25f
                    && ((dlgAddon != null && dlgAddon->IsVisible) || !IsPlayerBusyAnimating()))
                {
                    _log.Information($"[Gearlight] Meld: cancelado na confirmação do jogo (slot {_meldTargetSlot}).");
                    _suppressLiveAnimTimer = 1.5f;
                    RestoreAndCloseAddon("MateriaAttachDialog", ref _savedMeldDlgPos);
                    RestoreAndCloseAddon("MateriaAttach", ref _savedMeldPos);
                    HideMateriaAttachAgent();
                    _activeTask = TaskKind.None;
                    BusyStatusText = string.Empty;
                    return;
                }

                // Melding takes ~3.0-4.0 s in FFXIV and closing MateriaAttach early cancels it mid-glow!
                // Wait until the item/bag actually updates (or 6.5 s safety cap), then let the animation finish cleanly.
                if (!outcomeSeen)
                {
                    if (_waitAfterAnim < 6.5f) return;
                }
                else if (IsPlayerBusyAnimating())
                {
                    return;
                }

                RestoreAndCloseAddon("MateriaAttachDialog", ref _savedMeldDlgPos);
                RestoreAndCloseAddon("MateriaAttach", ref _savedMeldPos);
                HideMateriaAttachAgent();
                _activeTask = TaskKind.None;
                BusyStatusText = string.Empty;

                string resultMsg;
                if (curMatCount > _meldInitialMateriaCount)
                {
                    _log.Information($"[Gearlight] Meld: sucesso no slot {_meldTargetSlot} ({_waitAfterAnim:F1} s, matérias {_meldInitialMateriaCount} -> {curMatCount}, bolsa {_meldInitialBagQty} -> {curBagQty}).");
                    resultMsg = Loc.T("Meld concluído!");
                }
                else if (curBagQty < _meldInitialBagQty)
                {
                    _log.Information($"[Gearlight] Meld: overmeld falhou no slot {_meldTargetSlot} ({_waitAfterAnim:F1} s, matéria perdida, bolsa {_meldInitialBagQty} -> {curBagQty}).");
                    resultMsg = Loc.T("Overmeld falhou — matéria perdida.");
                }
                else
                {
                    var dlgStillOpen = GetAddon("MateriaAttachDialog") != null;
                    var menuStillOpen = GetAddon("MateriaAttach") != null;
                    _log.Warning($"[Gearlight] Meld: sem alteração no slot {_meldTargetSlot} após {_waitAfterAnim:F1} s (matérias={curMatCount}, bolsa={curBagQty}, dlgOpen={dlgStillOpen}, menuOpen={menuStillOpen}, busy={IsPlayerBusyAnimating()}).");
                    resultMsg = Loc.T("Meld não realizado (verifique os requisitos ou tente novamente).");
                }
                ScheduleDelayedRefresh(0.35f, false, resultMsg);
                break;
            }
        }
    }

    private unsafe void TickRetrieve(float dt)
    {
        var dlgAddon = GetAddon("MateriaRetrieveDialog");
        if (dlgAddon != null) HideAddonOffscreen(dlgAddon, ref _savedRetrieveDlgPos);

        var timeout = _retrieveStep == RetrieveStep.WaitFinish ? 9.0f : 4.5f;
        if (_stepTimer > timeout)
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
        if (module == null || module->IsUpdating)
        {
            OnActionCompleted?.Invoke(Loc.T("Não foi possível calcular o equipamento recomendado agora."), false);
            return;
        }
        _scanRunning = false;
        if (!module->SetupForClassJob(classJobId))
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
        if (!saved.Saved && addon->X > -2000 && addon->Y > -2000)
        {
            saved = (addon->X, addon->Y, true);
        }
        addon->SetAlpha(0);
        addon->SetPosition(-4000, -4000);
    }

    /// <summary>
    /// Closes a game window we kept hidden, putting its position back first (the game remembers it). It stays
    /// invisible while it closes — making it opaque before closing flashed it on screen for a frame (feedback) — and
    /// its opacity is restored a moment later, once closed, so it opens normally next time.
    /// </summary>
    private unsafe void RestoreAndCloseAddon(string name, ref (short X, short Y, bool Saved) saved)
    {
        var addon = GetAddon(name);
        if (addon != null)
        {
            addon->IsVisible = false;
            if (saved.Saved)
                addon->SetPosition(saved.X, saved.Y);
            addon->Close(true);
            _alphaRestore[name] = 0.5f;
        }
        saved = default;
    }

    private readonly Dictionary<string, float> _alphaRestore = new();

    /// <summary>Per frame: windows closed by <see cref="RestoreAndCloseAddon"/> get their opacity back once closed.</summary>
    private unsafe void TickAlphaRestore(float dt)
    {
        if (_alphaRestore.Count == 0) return;
        foreach (var name in _alphaRestore.Keys.ToList())
        {
            var left = _alphaRestore[name] - dt;
            if (left > 0f) { _alphaRestore[name] = left; continue; }
            _alphaRestore.Remove(name);
            var addon = GetAddon(name);
            if (addon != null && !addon->IsVisible)
            {
                addon->SetAlpha(255);
                if (addon->RootNode != null) addon->RootNode->ToggleVisibility(true);
            }
        }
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

    private static unsafe void HideMateriaAttachAgent()
    {
        try
        {
            var agent = AgentMateriaAttach.Instance();
            if (agent != null && agent->IsAgentActive()) agent->Hide();
        }
        catch { /* best effort */ }
    }

    private unsafe void AbortTask(string message)
    {
        var stepName = _activeTask switch
        {
            TaskKind.MeldMateria => _meldStep.ToString(),
            TaskKind.RetrieveMateria => _retrieveStep.ToString(),
            TaskKind.CastGlamour => _castGlamourStep.ToString(),
            _ => _extractStep.ToString(),
        };
        _log.Warning($"[Gearlight] Ação interrompida ({_activeTask}, passo {stepName}): {message}");
        RestoreAndCloseAddon("MaterializeDialog", ref _savedMaterializeDlgPos);
        RestoreAndCloseAddon("Materialize", ref _savedMaterializePos);
        if (_activeTask == TaskKind.ExtractMateria) HideMaterializeAgent();
        RestoreAndCloseAddon("MateriaAttachDialog", ref _savedMeldDlgPos);
        RestoreAndCloseAddon("MateriaAttach", ref _savedMeldPos);
        if (_activeTask == TaskKind.MeldMateria) HideMateriaAttachAgent();
        RestoreAndCloseAddon("MateriaRetrieveDialog", ref _savedRetrieveDlgPos);
        RestoreAndCloseAddon("MiragePrismExecute", ref _savedMirageExecPos);
        RestoreAndCloseAddon("MiragePrism", ref _savedMiragePrismPos);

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

    private static unsafe bool ClickAddonButton(AtkUnitBase* addon, AtkComponentButton* btn, out uint evtParam)
    {
        evtParam = 0;
        if (addon == null || btn == null) return false;
        var owner = btn->AtkComponentBase.OwnerNode;
        if (owner == null) return false;

        // First look for the ButtonClick event whose Listener is the addon itself (not the button's internal visual listener).
        AtkEvent* addonEvt = null;
        AtkEvent* anyBtnEvt = null;
        for (var evt = owner->AtkResNode.AtkEventManager.Event; evt != null; evt = evt->NextEvent)
        {
            if (evt->State.EventType != AtkEventType.ButtonClick || evt->Listener == null) continue;
            if (anyBtnEvt == null) anyBtnEvt = evt;
            if (evt->Listener == &addon->AtkEventListener)
            {
                addonEvt = evt;
                break;
            }
        }

        var chosen = addonEvt != null ? addonEvt : anyBtnEvt;
        if (chosen != null)
        {
            evtParam = chosen->Param;
            var data = new AtkEventData();
            chosen->Listener->ReceiveEvent(AtkEventType.ButtonClick, (int)chosen->Param, chosen, &data);
            return true;
        }
        return false;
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

    private unsafe void FlushAlphaRestoreImmediate()
    {
        foreach (var name in _alphaRestore.Keys.ToList())
        {
            var addon = GetAddon(name);
            if (addon != null)
            {
                addon->SetAlpha(255);
                if (addon->RootNode != null) addon->RootNode->ToggleVisibility(true);
            }
        }
        _alphaRestore.Clear();
    }

    private unsafe void CleanupAllPendingUi()
    {
        RestoreGamePrompt();
        if (_suppressPlateWindow || _plateWindowPos != null)
            SuppressPlateWindow = false;

        if (_activeTask != TaskKind.None)
        {
            RestoreAndCloseAddon("MaterializeDialog", ref _savedMaterializeDlgPos);
            RestoreAndCloseAddon("Materialize", ref _savedMaterializePos);
            HideMaterializeAgent();
            RestoreAndCloseAddon("MateriaAttachDialog", ref _savedMeldDlgPos);
            RestoreAndCloseAddon("MateriaAttach", ref _savedMeldPos);
            HideMateriaAttachAgent();
            RestoreAndCloseAddon("MateriaRetrieveDialog", ref _savedRetrieveDlgPos);
            RestoreAndCloseAddon("MiragePrismExecute", ref _savedMirageExecPos);
            RestoreAndCloseAddon("MiragePrism", ref _savedMiragePrismPos);
            _activeTask = TaskKind.None;
            BusyStatusText = string.Empty;
        }
        FlushAlphaRestoreImmediate();
        _extractQueue.Clear();
        _scanRunning = false;
        _pendingRefreshTimer = -1f;
        _pendingToastMessage = null;
        _dyeMenuWait = 0f;
    }

    public void OnLogout()
    {
        CleanupAllPendingUi();
        ClearUpgradeScan();
    }

    public void Dispose()
    {
        _lifecycle.UnregisterListener(AddonEvent.PostSetup, PlateWindow, OnPlateWindowSetup);
        _lifecycle.UnregisterListener(AddonEvent.PostSetup, "MiragePrism", OnMirageWindowSetup);
        _lifecycle.UnregisterListener(AddonEvent.PostSetup, "MiragePrismExecute", OnMirageWindowSetup);
        _toastGui.ErrorToast -= OnErrorToast;
        CleanupAllPendingUi();
    }
}
