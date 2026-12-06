using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Gearlight.Localization;
using Gearlight.Rendering;
using Gearlight.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace Gearlight.Windows;

/// <summary>
/// TRY ON mode (main nav "PROVADOR"): the gear slots around the character turn blank and show only tried pieces.
/// Left-click a slot: every wearable item of the game for it (search, sources, "you have it"); the pick goes on the 3D
/// stage as a preview (<see cref="CharacterStageRenderer.TryOnStage"/>). Right-click: dye / undo / Garland-Teamcraft.
/// A bar at the top holds saved looks (<see cref="Configuration.WardrobeLooks"/>), undo all and exit. Leaving the mode
/// (bar, nav, ESC or closing the window) undoes everything that was tried on.
/// </summary>
public sealed partial class ArmoryWindow
{
    private static readonly int[] WardrobeSlots = [0, 1, 2, 3, 4, 6, 7, 8, 9, 10, 11, 12];

    private bool _tryOnMode;
    private WardrobeLook? _pendingTryOnLook;
    private InspectSnapshot? _tryOnReturnInspect;
    private int _wardrobePickerSlot = -1;
    private string _wardrobePickerSearch = string.Empty;
    private List<WardrobeItem>? _wardrobeResults;
    private string? _wardrobeResultsKey;
    private Dictionary<uint, WardrobeItem>? _wardrobeById;
    private int _wardrobeDyeChannel;
    private string _wardrobeLookName = string.Empty;
    private (string Key, List<GearSlotInfo> Slots)? _tryOnSlotsCache;

    private static string WardrobeSlotName(int slot) => slot switch
    {
        0 => Loc.T("Arma Principal"),
        1 => Loc.T("Arma Secundária"),
        2 => Loc.T("Cabeça"),
        3 => Loc.T("Peito"),
        4 => Loc.T("Mãos"),
        6 => Loc.T("Pernas"),
        7 => Loc.T("Pés"),
        8 => Loc.T("Brincos"),
        9 => Loc.T("Colar"),
        10 => Loc.T("Pulseira"),
        11 => Loc.T("Anel Dir."),
        12 => Loc.T("Anel Esq."),
        _ => "?",
    };

    // ---------- mode ----------

    private double _tryOnEnteredAt;

    // The job's scene (pose, emote, expression, pause, camera, light, background) when Try On started: changes made
    // there are only for Try On, so leaving puts this back instead of keeping them as the job's look.
    private SavedStageScene? _tryOnSceneStash;

    private void EnterTryOnMode()
    {
        ClearPendingDyes();
        _tryOnMode = true;
        _tryOnEnteredAt = ImGui.GetTime();
        // the slots only show on the clean stage
        _activeDrawer = OverlayDrawer.None;
        _jobsOpen = false;
        _classOverviewOpen = false;
        _gameData.GetWardrobeIndex(); // start building the item list now
        _stageRenderer.LogStageItems();
        _tryOnSceneStash = _stageRenderer.CaptureScene("tryon");
        // clothes are easier to judge standing: a plain standing pose, without touching the job's saved pose (the
        // scene captured above comes back on exit; another pose can still be picked while in Try On)
        _tryOnStandingPose = _tryOnSceneStash != null && _inspect == null;
        _tryOnStandingPending = _tryOnStandingPose; // applied once the stage is up (it may still be loading)
        _stageRenderer.SetTryOnStanding(_tryOnStandingPose); // also kept through the rebuilds of weapon try-ons
        // keep the current frame up until the standing pose is in (TickTryOnStandingPose extends it): the switch
        // showed the job's pose for an instant
        if (_tryOnStandingPose && _stageRenderer.IsReady) _stageRenderer.HoldFrameBriefly(1.0);
    }

    private bool _tryOnStandingPending;

    /// <summary>Puts the stage in the standing pose once it is ready (entering Try On from Examine reloads it first).</summary>
    private void TickTryOnStandingPose()
    {
        if (!_tryOnStandingPending || !_tryOnMode) { _tryOnStandingPending = false; return; }
        if (!_stageRenderer.IsReady || !_stageRenderer.SceneSettled || _stageRenderer.HoldingForPause) return;
        _tryOnStandingPending = false;
        if (_stageRenderer.ActivePoseId != StandingPoseId || _stageRenderer.ActiveEmoteTimelineId != 0 || _customPose.HasActivePose)
            _stageRenderer.SetPose(StandingPoseId, saveAsPreferred: false);
        _stageRenderer.HoldFrameBriefly(0.3, replace: true); // a few frames for the pose / camera below to land under the held frame
        // standing, but alive: a paused job scene would freeze it (the paused frame comes back on exit with the scene)
        if (_stageRenderer.IsPaused) _stageRenderer.SetPaused(false);
        // and the default full-body framing (the job's zoom / pan / angle / gaze come back with its scene on exit)
        _stageRenderer.ApplyCameraPreset(CameraPreset.HeroicFullBody);
        _stageRenderer.FaceFront(); // straight on: the preset's slight "heroic" angle isn't what you want to judge clothes
        if (_stageRenderer.GazeMode != 0) _stageRenderer.SetGaze(0, Vector2.Zero, true);
        // neutral face: the job's expression (sad, angry...) was picked for its own pose, not for judging clothes;
        // it comes back with the scene on exit
        if (_stageRenderer.ActiveFacialTimelineId != 0) _stageRenderer.SetFacialEmote(0);
        if (_stageRenderer.ExpressionId != 0) _stageRenderer.SetExpression(0);
    }

    private const ushort StandingPoseId = 1; // "Standing 1"
    private bool _tryOnStandingPose;

    private void TickPendingTryOnLook(GearsetInfo? selectedGearset)
    {
        TickWardrobeDyePreview();
        TickTryOnStandingPose();
        if (_pendingTryOnLook == null || _inspect != null) return;
        if (!_tryOnMode) { _pendingTryOnLook = null; return; }
        if (!_stageRenderer.IsReady || _stageRenderer.HoldingForPause) return;

        var look = _pendingTryOnLook;
        _pendingTryOnLook = null;
        ApplyWardrobeLook(look, selectedGearset?.ClassJobId ?? 0);
        ShowToast(Loc.T("Glamour de {0} vestido no Provador!", look.Name));
    }

    private void ExitTryOnMode()
    {
        _tryOnMode = false;
        _pendingTryOnLook = null;
        if (_tryOnReturnInspect != null)
        {
            _tryOnReturnInspect = null;
            CloseGameInspectWindow?.Invoke();
        }
        _wardrobePickerSlot = -1;
        _hover = null;
        _hoverThisFrame = null;

        // pose / camera / light changed during Try On: put the job's own scene back (one reload, which also drops
        // every tried piece); otherwise just undo the pieces
        var stash = _tryOnSceneStash;
        _tryOnSceneStash = null;
        // the standing pose isn't saved anywhere, so the scene would look unchanged: restore it explicitly
        var forceRestore = _tryOnStandingPose;
        _tryOnStandingPose = false;
        var current = _stageRenderer.CaptureScene("tryon", persist: false);
        _stageRenderer.SetTryOnStanding(false); // before the restore below (a rebuild must load the job's own pose)
        // Only the pose / pause / framing differ (our standing pose, or one picked in Try On): put them back live!
        // Instant with zero rebuild delay, and keeps emote hand props (e.g. Drink Tea's cup) intact.
        if (stash != null && forceRestore && _stageRenderer.IsReady
            && (!string.IsNullOrWhiteSpace(stash.CustomPosePath) || stash.EmoteTimelineId > 0 || stash.PoseId > 0)
            && current != null && UndoKeyBesidesPose(current) == UndoKeyBesidesPose(stash))
        {
            // hold the current frame briefly so the restored expression doesn't flash on Standing 1 before the pose lands
            _stageRenderer.HoldFrameBriefly(0.25, replace: true);
            // the face first: the pose restored next (re)starts and picks the expression up
            if (stash.State.FacialEmoteTimelineId != 0) _stageRenderer.SetFacialEmote(stash.State.FacialEmoteTimelineId);
            else if (_stageRenderer.ExpressionId != stash.State.ExpressionId) _stageRenderer.SetExpression(stash.State.ExpressionId);
            _stageRenderer.RestorePoseAndCamera(stash);
            if (_stageRenderer.TryOnCount > 0) _stageRenderer.RevertAllTryOn();
            _undoQuietUntil = DateTime.UtcNow.AddSeconds(2);
            return;
        }
        if (stash != null && current != null && (forceRestore || UndoKey(current) != UndoKey(stash))
            && _stageRenderer.PrepareScene(stash))
        {
            var gs = _gearsets.FirstOrDefault(g => g.Id == _selectedGearsetId);
            if (gs != null && !gs.IsEquipped) _stageRenderer.LoadGearsetPreview(gs);
            else _stageRenderer.LoadLocalPlayer();
            _undoQuietUntil = DateTime.UtcNow.AddSeconds(2); // don't record the restore as a new undo step
            return;
        }
        if (_stageRenderer.TryOnCount > 0) _stageRenderer.RevertAllTryOn();
    }

    /// <summary>The gearset as Try On shows it: same job, but each slot holds only the tried piece (blank otherwise).</summary>
    private GearsetInfo BuildTryOnGearset(GearsetInfo gs)
    {
        var parts = new List<(int Slot, uint Item, byte S0, byte S1)>();
        foreach (var s in WardrobeSlots)
            if (_stageRenderer.GetTriedItem(s) is { } t)
                parts.Add((s, t.Item, t.Stain0, t.Stain1));
        var key = string.Join(";", parts.Select(p => $"{p.Slot}:{p.Item}:{p.S0}:{p.S1}"));
        if (_tryOnSlotsCache is not { } cache || cache.Key != key)
        {
            var slots = WardrobeSlots.Select(s => parts.FirstOrDefault(p => p.Slot == s) is { Item: > 0 } p
                    ? _gameData.BuildPreviewSlot(s, p.Item, p.S0, p.S1)
                    : _gameData.BuildPreviewSlot(s, 0, 0, 0))
                .ToList();
            _tryOnSlotsCache = cache = (key, slots);
        }
        return gs with { Slots = cache.Slots, IsEquipped = false };
    }

    // ---------- top bar ----------

    /// <summary>Bar centred above the character: "TRY ON" + saved looks, undo all, exit.</summary>
    private void DrawTryOnBar(ImDrawListPtr dl, Vector2 min, Vector2 size, GearsetInfo gs, float uiScale)
    {
        TickHoverPreview(); // the slot list (drawn just before) reported which row the mouse is on
        var s = Math.Clamp(uiScale * 0.68f, 0.96f, 1.08f);
        // at the top, where the HP/MP bars are (hidden in Try On mode)
        var cy = MathF.Round(min.Y + 40f * uiScale);
        var btnH = MathF.Round(22f * s);

        string title, looks, undo, exit;
        string? backInspect = null;
        float titleW;
        using (_fonts.MiedingerSmall.Push())
        {
            title = Loc.T("PROVADOR");
            looks = Loc.T("Looks").ToUpperInvariant();
            undo = Loc.T("Desfazer tudo").ToUpperInvariant();
            exit = Loc.T("Sair").ToUpperInvariant();
            if (_tryOnReturnInspect is { } ret)
            {
                var firstName = ret.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? ret.Name;
                backInspect = Loc.T("Voltar ({0})", firstName).ToUpperInvariant();
            }
            titleW = ImGui.CalcTextSize(title).X;
        }
        float BtnW(string t)
        {
            using (_fonts.MiedingerSmall.Push()) return MathF.Round(ImGui.CalcTextSize(t).X + 20f * s);
        }
        var gap = MathF.Round(6f * s);
        var canUndo = _stageRenderer.TryOnCount > 0;
        var backW = backInspect != null ? BtnW(backInspect) : 0f;
        var totalW = titleW + 14f * s + BtnW(looks) + gap
                     + (canUndo ? BtnW(undo) + gap : 0f)
                     + (backInspect != null ? backW + gap : 0f)
                     + BtnW(exit);
        var pad = MathF.Round(8f * s);
        var barMin = new Vector2(MathF.Round(min.X + size.X * 0.5f - totalW * 0.5f - pad), MathF.Round(cy - btnH * 0.5f - pad * 0.6f));
        var barMax = new Vector2(barMin.X + totalW + pad * 2f, MathF.Round(cy + btnH * 0.5f + pad * 0.6f));
        dl.AddRectFilled(barMin, barMax, ImGui.ColorConvertFloat4ToU32(new Vector4(0.03f, 0.04f, 0.06f, 0.70f)), 8f * s);
        dl.AddRect(barMin, barMax, ImGui.ColorConvertFloat4ToU32(ColGold with { W = 0.35f }), 8f * s);

        var x = barMin.X + pad;
        using (_fonts.MiedingerSmall.Push())
        {
            var th = ImGui.GetTextLineHeight();
            dl.AddText(new Vector2(MathF.Round(x), MathF.Round(cy - th * 0.5f)), ImGui.ColorConvertFloat4ToU32(ColGold), title);
        }
        x += titleW + 14f * s;
        var y = MathF.Round(cy - btnH * 0.5f);

        ImGui.SetCursorScreenPos(new Vector2(x, y));
        if (DrawFf80MiedingerButton("##tryOnLooks", looks, new Vector2(BtnW(looks), btnH), false, s))
            ImGui.OpenPopup("##TryOnLooksPopup");
        DrawTryOnLooksPopup(gs.ClassJobId);
        x += BtnW(looks) + gap;

        if (canUndo)
        {
            ImGui.SetCursorScreenPos(new Vector2(x, y));
            if (DrawFf80MiedingerButton("##tryOnUndoAll", undo, new Vector2(BtnW(undo), btnH), false, s))
                _stageRenderer.RevertAllTryOn();
            x += BtnW(undo) + gap;
        }

        if (backInspect != null && _tryOnReturnInspect is { } returnSnap)
        {
            ImGui.SetCursorScreenPos(new Vector2(x, y));
            if (DrawFf80MiedingerButton("##tryOnBackInspect", backInspect, new Vector2(backW, btnH), false, s, highlighted: true))
            {
                _tryOnMode = false;
                _pendingTryOnLook = null;
                _tryOnReturnInspect = null;
                _wardrobePickerSlot = -1;
                _hover = null;
                _hoverThisFrame = null;
                var backStash = _tryOnSceneStash;
                _tryOnSceneStash = null;
                _tryOnStandingPose = false;
                _stageRenderer.SetTryOnStanding(false);
                // Put the job's real saved scene back in config (and clear _stageJobId) BEFORE re-entering Inspect so
                // StashForInspect doesn't stash Try On's Standing 1 and exiting Inspect later restores the real scene.
                if (backStash != null) _stageRenderer.PrepareScene(backStash);
                ShowInspect(returnSnap);
                return;
            }
            if (ImGui.IsItemHovered())
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                ImGui.SetTooltip(Loc.T("Voltar ao Examine de {0}.", returnSnap.Name));
            }
            x += backW + gap;
        }

        ImGui.SetCursorScreenPos(new Vector2(x, y));
        if (DrawFf80MiedingerButton("##tryOnExit", exit, new Vector2(BtnW(exit), btnH), true, s))
            ExitTryOnMode();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(Loc.T("Sai do Provador e desfaz as peças experimentadas (ESC também)."));

        // just entered the mode: say what to do for a few seconds, then fade out
        var shown = ImGui.GetTime() - _tryOnEnteredAt;
        if (!canUndo && shown < 6.0)
        {
            var alpha = (float)Math.Clamp((6.0 - shown) / 1.5, 0.0, 1.0);
            var hint = Loc.T("Clique num slot para escolher uma peça · botão direito: tingir / desfazer");
            using (_fonts.AxisSmall.Push())
            {
                var hs = ImGui.CalcTextSize(hint);
                var hp = new Vector2(MathF.Round(min.X + size.X * 0.5f - hs.X * 0.5f), MathF.Round(barMax.Y + 6f * s));
                // soft shadow only: a hard 1 px dark copy made small text look smeared
                dl.AddText(hp + new Vector2(0f, 1f), ImGui.ColorConvertFloat4ToU32(new Vector4(0f, 0f, 0f, 0.35f * alpha)), hint);
                dl.AddText(hp, ImGui.ColorConvertFloat4ToU32(ColIvory with { W = 0.85f * alpha }), hint);
            }
        }
    }

    private void DrawTryOnLooksPopup(uint jobId)
    {
        ImGui.PushStyleColor(ImGuiCol.PopupBg, new Vector4(0.035f, 0.042f, 0.062f, 0.96f));
        if (!ImGui.BeginPopup("##TryOnLooksPopup"))
        {
            ImGui.PopStyleColor();
            return;
        }
        var w = MathF.Round(300f * ImGuiHelpers.GlobalScale);
        var btnW = MathF.Round(ImGui.CalcTextSize(Loc.T("Salvar look")).X + ImGui.GetStyle().FramePadding.X * 2f + 4f);
        ImGui.SetNextItemWidth(w - btnW - ImGui.GetStyle().ItemSpacing.X);
        ImGui.InputTextWithHint("##WardrobeLookName", Loc.T("Nome do look..."), ref _wardrobeLookName, 40);
        ImGui.SameLine();
        if (ImGui.Button(Loc.T("Salvar look"), new Vector2(btnW, 0f)))
            SaveWardrobeLook();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(Loc.T("Salva tudo o que o palco mostra agora (peças e tinturas)."));
        if (ImGui.Selectable(Loc.T("Copiar lista do look (texto)"), false, ImGuiSelectableFlags.DontClosePopups, new Vector2(w, 0f)))
            CopyGlamourText(string.IsNullOrWhiteSpace(_wardrobeLookName) ? Loc.T("Look") : _wardrobeLookName, CaptureWardrobePieces());
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(Loc.T("Copia as peças e tinturas do palco como texto, para colar no Discord."));
        if (ImGui.Selectable(Loc.T("Copiar código do look (Gearlight)"), false, ImGuiSelectableFlags.DontClosePopups, new Vector2(w, 0f)))
            CopyLookCode(string.IsNullOrWhiteSpace(_wardrobeLookName) ? Loc.T("Look") : _wardrobeLookName, CaptureWardrobePieces());
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(Loc.T("Copia um código curto (GL1:...) para mandar no Discord e outra pessoa importar direto no Try On."));
        if (ImGui.Selectable(Loc.T("Importar código do look"), false, ImGuiSelectableFlags.DontClosePopups, new Vector2(w, 0f)))
            ImportLookCodeFromClipboard(jobId);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(Loc.T("Lê um código de look (GL1:...) da área de transferência e veste na sua personagem agora."));
        ImGui.Separator();

        if (_config.WardrobeLooks.Count == 0)
            ImGui.TextColored(ColTextDim, Loc.T("Nenhum look salvo ainda."));
        WardrobeLook? remove = null;
        for (var i = 0; i < _config.WardrobeLooks.Count; i++)
        {
            var look = _config.WardrobeLooks[i];
            if (ImGui.Selectable($"{look.Name}##look{i}", false, ImGuiSelectableFlags.DontClosePopups, new Vector2(w, 0f)))
                ApplyWardrobeLook(look, jobId);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(Loc.T("Clique para vestir no palco. Botão direito: mais opções."));
            if (ImGui.BeginPopupContextItem($"##lookCtx{i}"))
            {
                if (ImGui.MenuItem(Loc.T("Substituir pelo look do palco")))
                {
                    look.Pieces = CaptureWardrobePieces();
                    _config.Save();
                    ShowToast(Loc.T("Look \"{0}\" atualizado.", look.Name));
                }
                if (ImGui.MenuItem(Loc.T("Copiar lista do look (texto)"))) CopyGlamourText(look.Name, look.Pieces);
                if (ImGui.MenuItem(Loc.T("Copiar código do look (Gearlight)"))) CopyLookCode(look.Name, look.Pieces);
                if (ImGui.MenuItem(Loc.T("Excluir"))) remove = look;
                ImGui.EndPopup();
            }
        }
        if (remove != null)
        {
            _config.WardrobeLooks.Remove(remove);
            _config.Save();
        }
        ImGui.EndPopup();
        ImGui.PopStyleColor();
    }

    // ---------- slot picker ----------

    /// <summary>
    /// Every wearable item for one slot, beside it (like the equip picker): search, "(nothing)" for armor, a
    /// virtualised list. Picking a piece closes it.
    /// </summary>
    private void DrawWardrobePicker(int slot, uint jobId, float uiScale, Vector2 capMin, Vector2 capMax, bool isLeftSide)
    {
        var s = Math.Clamp(uiScale * 0.68f, 0.96f, 1.08f);
        var winMin = ImGui.GetWindowPos();
        var winMax = winMin + ImGui.GetWindowSize();
        var w = MathF.Round(320f * s);
        var margin = MathF.Round(10f * s);
        var h = MathF.Min(MathF.Round(370f * s), winMax.Y - winMin.Y - margin * 2f);
        // over the slot's own column, hugging the slot (its inner edge lines up with the capsule) and centred on it:
        // opening towards the middle covered the character and hid the hover preview
        var x = isLeftSide ? capMax.X + 8f * s - w : capMin.X - 8f * s;
        x = Math.Clamp(x, winMin.X + margin, winMax.X - w - margin);
        var y = Math.Clamp((capMin.Y + capMax.Y) * 0.5f - h * 0.5f, winMin.Y + margin, winMax.Y - h - margin);
        ImGui.SetNextWindowPos(new Vector2(x, y), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new Vector2(w, h), ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 10f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10f, 10f) * s);
        ImGui.PushStyleColor(ImGuiCol.PopupBg, new Vector4(0.035f, 0.042f, 0.062f, 0.96f));
        ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(0.92f, 0.85f, 0.66f, 0.34f));
        if (!ImGui.BeginPopup("##WardrobePicker"))
        {
            ImGui.PopStyleColor(2);
            ImGui.PopStyleVar(2);
            if (_wardrobePickerSlot == slot) _wardrobePickerSlot = -1;
            return;
        }

        try
        {
            // header: slot name
            var dl0 = ImGui.GetWindowDrawList();
            var hp = ImGui.GetCursorScreenPos();
            using (_fonts.MiedingerSmall.Push())
            {
                var th = ImGui.GetTextLineHeight();
                StageBackdropRenderer.DrawDiamondFilled(dl0, new Vector2(hp.X + 3.5f * s, hp.Y + th * 0.5f), 2.8f * s, ImGui.ColorConvertFloat4ToU32(ColGold));
                dl0.AddText(new Vector2(MathF.Round(hp.X + 11f * s), MathF.Round(hp.Y)), ImGui.ColorConvertFloat4ToU32(ColGold), WardrobeSlotName(slot).ToUpperInvariant());
                ImGui.Dummy(new Vector2(1f, th + 6f * s));
            }

            // the game's Axis font: Dalamud's default font looked soft/low-res at this size next to the game fonts
            using (_fonts.AxisSmall.Push())
            {
                var index = _gameData.GetWardrobeIndex();
                if (index == null)
                {
                    ImGui.TextColored(ColTextDim, Loc.T("Carregando a lista de itens..."));
                }
                else
                {
                    _wardrobeById ??= index.ToDictionary(x => x.Id);
                    if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
                    ImGui.SetNextItemWidth(-1);
                    ImGui.InputTextWithHint("##WardrobeSearch", Loc.T("Buscar item..."), ref _wardrobePickerSearch, 64);

                    DrawWardrobeFilters(s);

                    var sex = _gameData.GetLocalSex();
                    var owned = _filterOwned ? _gameData.GetOwnedItemIds() : null;
                    var key = $"{_wardrobePickerSearch}|{slot}|{jobId}|{sex}|{index.Count}|{_filterOwned}|{_filterDyeable}|{_filterMyJob}|{_filterFavorite}|{_config.FavoriteTryOnItems.Count}|{_wardrobeSort}|{owned?.Count}";
                    if (key != _wardrobeResultsKey)
                    {
                        _wardrobeResultsKey = key;
                        var q = _wardrobePickerSearch.Trim().ToLowerInvariant();
                        IEnumerable<WardrobeItem> query = index.Where(it =>
                                (slot is 11 or 12 ? it.Slot is 11 or 12 : it.Slot == slot)
                                && (q.Length == 0 || it.NameLower.Contains(q))
                                && GameDataService.FitsSex(it.EquipRestriction, sex)
                                // weapons of another job don't fit the stage character's skeleton/pose
                                && (it.Slot > 1 || jobId == 0 || _gameData.IsJobInCategoryRow(it.ClassJobCategory, jobId))
                                && (!_filterDyeable || it.DyeCount > 0)
                                && (!_filterMyJob || jobId == 0 || _gameData.IsJobInCategoryRow(it.ClassJobCategory, jobId))
                                && (!_filterFavorite || _config.FavoriteTryOnItems.Contains(it.Id))
                                && (owned == null || owned.Contains(it.Id)));
                        query = _wardrobeSort switch
                        {
                            1 => query.OrderByDescending(it => it.ItemLevel).ThenByDescending(it => it.Id),
                            2 => query.OrderBy(it => it.Name, StringComparer.CurrentCultureIgnoreCase),
                            _ => query, // the index is newest first
                        };
                        _wardrobeResults = query.ToList();
                    }
                    var results = _wardrobeResults!;
                    ImGui.TextColored(ColTextDim, Loc.T("{0} itens", results.Count));

                    ImGui.PushStyleColor(ImGuiCol.ChildBg, ColGlassWell);
                    try
                    {
                        if (ImGui.BeginChild("##WardrobeList", new Vector2(0f, 0f), false))
                            DrawWardrobeList(results, slot, MathF.Round(34f * s), s);
                    }
                    finally
                    {
                        ImGui.EndChild();
                        ImGui.PopStyleColor();
                    }
                }
            }
            if (_closeWardrobePicker)
            {
                _closeWardrobePicker = false;
                _wardrobePickerSlot = -1;
                ImGui.CloseCurrentPopup();
            }
        }
        finally
        {
            ImGui.EndPopup();
            ImGui.PopStyleColor(2);
            ImGui.PopStyleVar(2);
        }
    }

    // list filters (kept for the session)
    private bool _filterOwned;
    private bool _filterDyeable;
    private bool _filterMyJob;
    private bool _filterFavorite;
    private int _wardrobeSort; // 0 = newest, 1 = item level, 2 = name

    /// <summary>Filter chips (owned / dyeable / my job / favorites) and the sort order, under the search box.</summary>
    private void DrawWardrobeFilters(float s)
    {
        var chipH = MathF.Round(ImGui.GetFrameHeight() * 0.9f);
        var gap = MathF.Round(4f * s);
        bool Chip(string id, string label, bool on, string tip)
        {
            float cw;
            using (_fonts.MiedingerSmall.Push()) cw = MathF.Round(ImGui.CalcTextSize(label.ToUpperInvariant()).X + 16f * s);
            var clicked = DrawFf80TabButton(id, label, new Vector2(cw, chipH), s, on);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
            ImGui.SameLine(0, gap);
            return clicked;
        }
        if (Chip("##fOwned", Loc.T("Tenho"), _filterOwned, Loc.T("Só itens que você tem (inventário, Armoury, saddlebag, Glamour Dresser, Armoire).")))
            _filterOwned = !_filterOwned;
        if (Chip("##fDye", Loc.T("Tingível"), _filterDyeable, Loc.T("Só itens que aceitam tintura.")))
            _filterDyeable = !_filterDyeable;
        if (Chip("##fJob", Loc.T("Meu job"), _filterMyJob, Loc.T("Só o que o job atual pode vestir (o jogo só aplica glamour com peças que o job usa).")))
            _filterMyJob = !_filterMyJob;
        if (Chip("##fFav", Loc.T("Favoritos"), _filterFavorite, Loc.T("Só itens favoritados (clique direito em um item para favoritar).")))
            _filterFavorite = !_filterFavorite;

        string[] sorts = [Loc.T("Mais novos"), Loc.T("ILV"), Loc.T("Nome")];
        if (ImGui.GetContentRegionAvail().X < 90f * s) ImGui.NewLine(); // no room beside the chips (long translations)
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
        if (ImGui.BeginCombo("##wSort", sorts[_wardrobeSort]))
        {
            for (var i = 0; i < sorts.Length; i++)
                if (ImGui.Selectable(sorts[i], i == _wardrobeSort)) _wardrobeSort = i;
            ImGui.EndCombo();
        }
    }

    /// <summary>Virtualised item list: only the visible rows are drawn (and only their icons requested).</summary>
    private void DrawWardrobeList(List<WardrobeItem> results, int slot, float rowH, float dScale)
    {
        // "no piece" row: an armor slot can be left empty on the stage
        var emptyRow = slot >= 2;
        var total = results.Count + (emptyRow ? 1 : 0);
        if (results.Count == 0 && !emptyRow)
        {
            ImGui.TextColored(ColTextDim, Loc.T("Nenhum item encontrado."));
            return;
        }
        var scrollY = ImGui.GetScrollY();
        var viewH = ImGui.GetWindowHeight();
        var first = Math.Max(0, (int)(scrollY / rowH) - 1);
        var last = Math.Min(total, (int)((scrollY + viewH) / rowH) + 2);

        ImGui.Dummy(new Vector2(1f, first * rowH));
        var dl = ImGui.GetWindowDrawList();
        var w = ImGui.GetContentRegionAvail().X;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, Vector2.Zero);
        for (var i = first; i < last; i++)
        {
            if (emptyRow && i == 0)
            {
                DrawWardrobeEmptyRow(dl, slot, w, rowH, dScale);
                continue;
            }
            DrawWardrobeRow(dl, results[i - (emptyRow ? 1 : 0)], slot, i, w, rowH, dScale);
        }
        ImGui.PopStyleVar();
        ImGui.Dummy(new Vector2(1f, (total - last) * rowH));
    }

    private void DrawWardrobeEmptyRow(ImDrawListPtr dl, int slot, float w, float rowH, float dScale)
    {
        var pos = ImGui.GetCursorScreenPos();
        if (ImGui.InvisibleButton("##wardrobeEmpty", new Vector2(w, rowH)))
            CommitTryOn(0, slot);
        var hov = ImGui.IsItemHovered();
        if (hov) _hoverThisFrame = (slot, 0u);
        if (hov) dl.AddRectFilled(pos, pos + new Vector2(w, rowH), ImGui.ColorConvertFloat4ToU32(new Vector4(0.30f, 0.24f, 0.12f, 0.40f)), 4f * dScale);
        var lineH = ImGui.GetTextLineHeight();
        dl.AddText(new Vector2(pos.X + 10f * dScale, MathF.Round(pos.Y + (rowH - lineH) * 0.5f)),
            ImGui.ColorConvertFloat4ToU32(hov ? ColGold : ColTextDim), Loc.T("(Sem peça em {0})", WardrobeSlotName(slot)));
    }

    private void DrawWardrobeRow(ImDrawListPtr dl, WardrobeItem it, int slot, int rowIndex, float w, float rowH, float dScale)
    {
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton($"##wardrobe{it.Id}_{rowIndex}", new Vector2(w, rowH));
        var hov = ImGui.IsItemHovered();
        var onStage = _stageRenderer.GetTriedItem(slot) is { } cur && cur.Item == it.Id;

        var isFav = _config.FavoriteTryOnItems.Contains(it.Id);
        if (clicked) WardrobeTryOn(it, slot);
        if (ImGui.BeginPopupContextItem($"##wardrobeCtx{it.Id}_{rowIndex}"))
        {
            if (ImGui.MenuItem(Loc.T("Experimentar"))) WardrobeTryOn(it, slot);
            if (ImGui.MenuItem(isFav ? Loc.T("Remover dos favoritos") : Loc.T("Favoritar")))
            {
                if (isFav) _config.FavoriteTryOnItems.Remove(it.Id);
                else _config.FavoriteTryOnItems.Add(it.Id);
                _config.Save();
            }
            DrawItemLinksMenu(it.Id, it.Name);
            ImGui.EndPopup();
        }

        var max = pos + new Vector2(w, rowH);
        if (onStage || hov)
            dl.AddRectFilled(pos, max, ImGui.ColorConvertFloat4ToU32(onStage ? new Vector4(0.30f, 0.23f, 0.11f, 0.46f) : new Vector4(0.30f, 0.24f, 0.12f, 0.36f)), 4f * dScale);
        var rarityCol = GameDataService.GetRarityColor(it.Rarity);
        var iconSz = rowH - 6f * dScale;
        var iMin = new Vector2(pos.X + 5f * dScale, pos.Y + 3f * dScale);
        if (_textureProvider.TryGetIcon(it.Icon, false, false) is { } icon)
            dl.AddImageRounded(icon.Handle, iMin, iMin + new Vector2(iconSz), Vector2.Zero, Vector2.One, 0xFFFFFFFF, 3f * dScale, ImDrawFlags.RoundCornersAll);
        dl.AddRect(iMin, iMin + new Vector2(iconSz), ImGui.ColorConvertFloat4ToU32(rarityCol with { W = 0.7f }), 3f * dScale);
        if (isFav)
        {
            var fc = new Vector2(iMin.X + 5f * dScale, iMin.Y + 5f * dScale);
            dl.AddCircleFilled(fc, 5f * dScale, ImGui.ColorConvertFloat4ToU32(new Vector4(0.04f, 0.05f, 0.08f, 0.85f)), 10);
            DrawStarGlyph(dl, fc, 3.8f * dScale, ImGui.ColorConvertFloat4ToU32(ColGold));
        }

        var tx = iMin.X + iconSz + 8f * dScale;
        var lineH = ImGui.GetTextLineHeight();
        var nameY = MathF.Round(pos.Y + rowH * 0.5f - lineH + 1f * dScale);
        dl.PushClipRect(new Vector2(tx, pos.Y), max - new Vector2(6f * dScale, 0f), true);
        dl.AddText(new Vector2(MathF.Round(tx), nameY), ImGui.ColorConvertFloat4ToU32(hov || onStage ? ColGold : rarityCol), it.Name);
        var owned = _gameData.FindItemLocations(it.Id).Count > 0;
        var sub = $"ILV {it.ItemLevel}" + (it.DyeCount > 0 ? $" · {Loc.T("tingível")}" : string.Empty);
        dl.AddText(new Vector2(MathF.Round(tx), nameY + lineH), ImGui.ColorConvertFloat4ToU32(ColTextDim), sub);
        dl.PopClipRect();
        if (owned)
        {
            // "you have it" tag at the right end of the sub line
            var tag = Loc.T("você tem");
            var tw = ImGui.CalcTextSize(tag).X;
            dl.AddText(new Vector2(MathF.Round(max.X - tw - 8f * dScale), nameY + lineH), ImGui.ColorConvertFloat4ToU32(new Vector4(0.55f, 0.90f, 0.55f, 0.95f)), tag);
        }
        if (hov)
        {
            _hoverThisFrame = (slot, it.Id);
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            DrawItemSourcesTooltip(it.Id, it.Name);
        }
    }

    private void WardrobeTryOn(WardrobeItem it, int slot) => CommitTryOn(it.Id, slot);

    /// <summary>A click in the list: keeps the piece (already on the stage when it was being previewed) and closes the list.</summary>
    private void CommitTryOn(uint itemId, int slot)
    {
        var previewed = _hover is { } h && h.Slot == slot && h.Applied == itemId;
        _hover = null; // committed: nothing to put back
        if (!previewed && !_stageRenderer.TryOnStage(itemId, slot))
            ShowToast(Loc.T("Não dá para experimentar este item no palco agora."));
        _closeWardrobePicker = true; // a pick closes the list
    }

    // ---------- hover preview ----------

    // Hovering a row in the slot list shows that piece on the character; leaving without a click puts back what the
    // slot had. Armor changes at once; a weapon rebuilds the stage, so it waits until the mouse rests on it a moment.
    private sealed class HoverPreview
    {
        public int Slot;
        public (uint Item, byte Stain0, byte Stain1)? Previous; // what the slot had before (null = not tried on)
        public uint Target = uint.MaxValue;                    // row under the mouse
        public uint Applied = uint.MaxValue;                   // what the stage shows for the preview
        public double Since;
    }

    private HoverPreview? _hover;
    private (int Slot, uint Item)? _hoverThisFrame;
    private const double WeaponHoverDelay = 0.6;

    /// <summary>Once per frame in Try On mode, after the slot list was drawn.</summary>
    private void TickHoverPreview()
    {
        var want = _hoverThisFrame;
        _hoverThisFrame = null;
        if (want is not { } w)
        {
            if (_hover != null) RestoreHoverPreview();
            return;
        }
        if (_hover != null && _hover.Slot != w.Slot) RestoreHoverPreview();
        _hover ??= new HoverPreview { Slot = w.Slot, Previous = _stageRenderer.GetTriedItem(w.Slot) };
        var now = ImGui.GetTime();
        if (_hover.Target != w.Item)
        {
            _hover.Target = w.Item;
            _hover.Since = now;
        }
        var delay = w.Slot < 2 ? WeaponHoverDelay : 0.0;
        if (_hover.Applied != _hover.Target && now - _hover.Since >= delay && _stageRenderer.TryOnStage(_hover.Target, w.Slot))
            _hover.Applied = _hover.Target;
    }

    private void RestoreHoverPreview()
    {
        var h = _hover;
        _hover = null;
        if (h == null || h.Applied == uint.MaxValue) return;
        if (h.Previous is { } p) _stageRenderer.TryOnStage(p.Item, h.Slot, p.Stain0, p.Stain1);
        else _stageRenderer.RevertTryOn(h.Slot);
    }

    private bool _closeWardrobePicker;

    // ---------- right-click on a slot ----------

    private void DrawTryOnSlotMenu(GearSlotInfo slot)
    {
        ImGui.TextColored(ColGoldMuted, slot.ItemId > 0 ? slot.ItemName : WardrobeSlotName(slot.SlotIndex));
        ImGui.Separator();
        if (ImGui.MenuItem(Loc.T("Escolher peça...")))
        {
            _wardrobePickerSlot = slot.SlotIndex;
            _wardrobePickerSearch = string.Empty;
            ImGui.CloseCurrentPopup();
            _openPickerNextFrame = true;
        }
        var tried = _stageRenderer.IsTriedOn(slot.SlotIndex);
        // the palette is its own popup beside the slot, on the outer side (a submenu opened over the character:
        // ImGui places submenus itself)
        if (slot.ItemId > 0 && _gameData.GetItemDyeCount(slot.ItemId) > 0 && ImGui.MenuItem(Loc.T("Tingir") + "..."))
        {
            _wardrobeDyeSlot = slot.SlotIndex;
            _openDyeNextFrame = true;
            ImGui.CloseCurrentPopup();
        }
        if (tried && ImGui.MenuItem(Loc.T("Desfazer")))
            _stageRenderer.RevertTryOn(slot.SlotIndex);
        if (!tried) ImGui.TextColored(ColTextDim, Loc.T("Nenhuma peça experimentada."));
        DrawItemLinksMenu(slot.ItemId);
    }

    private bool _openPickerNextFrame;
    private bool _openDyeNextFrame;
    private int _wardrobeDyeSlot = -1;

    /// <summary>The dye palette of a slot as a popup beside it, clamped inside the window bounds.</summary>
    private void DrawWardrobeDyePopup(GearSlotInfo slot, Vector2 capMin, Vector2 capMax, bool isLeftSide)
    {
        var winMin = ImGui.GetWindowPos();
        var winMax = winMin + ImGui.GetWindowSize();
        var margin = 10f;
        var estW = MathF.Round(340f * ImGuiHelpers.GlobalScale);
        var estH = MathF.Round(290f * ImGuiHelpers.GlobalScale);
        var midY = Math.Clamp((capMin.Y + capMax.Y) * 0.5f, winMin.Y + estH * 0.5f + margin, MathF.Max(winMin.Y + estH * 0.5f + margin, winMax.Y - estH * 0.5f - margin));
        var desiredX = isLeftSide ? capMin.X - 10f - estW : capMax.X + 10f;
        var clampedX = Math.Clamp(desiredX, winMin.X + margin, MathF.Max(winMin.X + margin, winMax.X - estW - margin));
        ImGui.SetNextWindowPos(new Vector2(clampedX, midY), ImGuiCond.Always, new Vector2(0f, 0.5f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 10f);
        ImGui.PushStyleColor(ImGuiCol.PopupBg, new Vector4(0.035f, 0.042f, 0.062f, 0.96f));
        ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(0.92f, 0.85f, 0.66f, 0.34f));
        if (!ImGui.BeginPopup("##WardrobeDyePopup"))
        {
            ImGui.PopStyleColor(2);
            ImGui.PopStyleVar();
            if (!_openDyeNextFrame && _wardrobeDyeSlot == slot.SlotIndex) _wardrobeDyeSlot = -1;
            return;
        }
        try
        {
            ImGui.TextColored(ColGoldMuted, slot.ItemName);
            ImGui.Separator();
            DrawWardrobeDyeContents(slot.SlotIndex, slot.ItemId, slot.Stain0Id, slot.Stain1Id);
        }
        finally
        {
            ImGui.EndPopup();
            ImGui.PopStyleColor(2);
            ImGui.PopStyleVar();
        }
    }

    // hover preview of a dye: the piece's dyes before the palette opened, what the stage shows now, last frame drawn
    private (int Slot, uint Item, byte S0, byte S1)? _wDyeCommit;
    private (byte, byte)? _wDyeShown;
    private int _wDyeFrame;

    /// <summary>Per frame: the dye palette closed while previewing a hovered dye — put the chosen dyes back.</summary>
    private void TickWardrobeDyePreview()
    {
        if (_wDyeCommit is not { } c || ImGui.GetFrameCount() - _wDyeFrame <= 1) return;
        if (_wDyeShown is { } shown && shown != (c.S0, c.S1) && _tryOnMode)
            _stageRenderer.TryOnStage(c.Item, c.Slot, c.S0, c.S1);
        _wDyeCommit = null;
        _wDyeShown = null;
    }

    /// <summary>
    /// Dye palette for a tried piece (inside the slot's right-click menu): hovering a dye shows it on the piece
    /// (armor and accessories — a weapon's dye rebuilds the stage, so it only changes on click), clicking keeps it,
    /// leaving or closing without a click puts the previous dyes back.
    /// </summary>
    private void DrawWardrobeDyeContents(int slot, uint itemId, byte stain0, byte stain1)
    {
        _wDyeFrame = ImGui.GetFrameCount();
        if (_wDyeCommit is not { } commit || commit.Slot != slot || commit.Item != itemId)
        {
            _wDyeCommit = commit = (slot, itemId, stain0, stain1);
            _wDyeShown = (stain0, stain1);
        }
        stain0 = commit.S0; // what was chosen, not what a hovered preview shows right now
        stain1 = commit.S1;
        if (_gameData.GetItemDyeCount(itemId) >= 2)
        {
            DrawUnderlineTabs("wDyeChannel", [Loc.T("Canal 1"), Loc.T("Canal 2")], ref _wardrobeDyeChannel, Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        }
        else _wardrobeDyeChannel = 0;

        var sw = MathF.Round(15f * ImGuiHelpers.GlobalScale);
        const int perRow = 18;
        var palette = _gameData.GetStainPalette();
        byte lastShade = 255;
        var col = 0;
        var current = _wardrobeDyeChannel == 0 ? stain0 : stain1;
        byte? pick = null;
        byte? hoverId = null;
        string? hoverName = null;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(2f, 2f));
        foreach (var stain in palette)
        {
            if (stain.Shade != lastShade || col == perRow)
            {
                if (stain.Shade != lastShade && lastShade != 255) ImGui.Dummy(new Vector2(1f, 1f));
                lastShade = stain.Shade;
                col = 0;
            }
            else ImGui.SameLine(0, 2f);
            var selected = current == stain.Id;
            if (selected) ImGui.PushStyleColor(ImGuiCol.Border, ColGold);
            if (ImGui.ColorButton($"{stain.Name}##wdye{stain.Id}", stain.Color,
                    ImGuiColorEditFlags.NoTooltip | (selected ? ImGuiColorEditFlags.None : ImGuiColorEditFlags.NoBorder), new Vector2(sw)))
                pick = stain.Id;
            if (selected) ImGui.PopStyleColor();
            if (ImGui.IsItemHovered()) { hoverName = stain.Name; hoverId = stain.Id; }
            col++;
        }
        ImGui.PopStyleVar();
        ImGui.TextColored(ColGoldMuted, hoverName ?? palette.FirstOrDefault(x => x.Id == current)?.Name ?? Loc.T("Sem tintura"));
        ImGui.Separator();
        if (ImGui.Selectable(Loc.T("Sem tintura"), false, ImGuiSelectableFlags.DontClosePopups)) pick = 0;
        if (ImGui.IsItemHovered()) hoverId = 0;

        (byte, byte) With(byte id) => _wardrobeDyeChannel == 0 ? (id, stain1) : (stain0, id);
        if (pick is { } p)
        {
            var (s0, s1) = With(p);
            _stageRenderer.TryOnStage(itemId, slot, s0, s1);
            _wDyeCommit = (slot, itemId, s0, s1);
            _wDyeShown = (s0, s1);
        }
        else if (slot >= 2)
        {
            var want = hoverId is { } h ? With(h) : (stain0, stain1);
            if (_wDyeShown != want)
            {
                _stageRenderer.TryOnStage(itemId, slot, want.Item1, want.Item2);
                _wDyeShown = want;
            }
        }
    }

    // ---------- saved looks ----------

    /// <summary>
    /// Copies a look as plain text for Discord / notes: a title line, then one line per piece with its dyes
    /// ("Head: Item (Dye / Dye)"), in the character panel's slot order.
    /// </summary>
    private void CopyGlamourText(string title, IEnumerable<WardrobePiece> pieces)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(Loc.T("Glamour: {0}", title));
        var any = false;
        foreach (var p in pieces.Where(p => p.ItemId != 0).OrderBy(p => Array.IndexOf(WardrobeSlots, p.Slot)))
        {
            var info = _gameData.BuildPreviewSlot(p.Slot, p.ItemId, p.Stain0, p.Stain1);
            var dyes = new[] { p.Stain0 != 0 ? info.Stain0Name : null, p.Stain1 != 0 ? info.Stain1Name : null }
                .Where(d => !string.IsNullOrWhiteSpace(d)).ToList();
            sb.Append(WardrobeSlotName(p.Slot)).Append(": ").Append(info.ItemName);
            if (dyes.Count > 0) sb.Append(" (").Append(string.Join(" / ", dyes)).Append(')');
            sb.AppendLine();
            any = true;
        }
        if (!any)
        {
            ShowToast(Loc.T("Nada para copiar: nenhuma peça neste look."));
            return;
        }
        ImGui.SetClipboardText(sb.ToString().TrimEnd());
        ShowToast(Loc.T("Lista do glamour copiada!"));
    }

    /// <summary>The pieces picked in Try On (not the gear worn underneath), with their dyes.</summary>
    private List<WardrobePiece> TriedPieces()
    {
        var list = new List<WardrobePiece>();
        foreach (var slot in WardrobeSlots)
            if (_stageRenderer.GetTriedItem(slot) is { } t && t.Item != 0)
                list.Add(new WardrobePiece { Slot = slot, ItemId = t.Item % 1_000_000, Stain0 = t.Stain0, Stain1 = t.Stain1 });
        return list;
    }

    /// <summary>
    /// Hanger click: the game only lets plates be edited in the editor opened at a Glamour Dresser (from anywhere
    /// else it opens "Plate Selection", tested), so with that editor open the tried pieces go in; otherwise it says how.
    /// </summary>
    private void StartBuildLookOnPlate(GearsetInfo gs)
    {
        if (TriedPieces().Count == 0)
        {
            ShowToast(Loc.T("Escolha as peças no Provador primeiro."));
            return;
        }
        if (!_gearActions.IsPlateEditorOpen)
        {
            ShowToast(Loc.T("O jogo só deixa editar Glamour Plates no Glamour Dresser: abra o editor de placas lá e clique no cabide de novo."));
            return;
        }
        BuildLookOnOpenPlate();
    }

    /// <summary>Try On → Glamourer: the stage's look on the player's own character.</summary>
    private void ApplyLookWithGlamourer()
    {
        var pieces = TriedPieces().Select(p => (p.Slot, p.ItemId, p.Stain0, p.Stain1)).ToList();
        if (pieces.Count == 0)
        {
            ShowToast(Loc.T("Escolha as peças no Provador primeiro."));
            return;
        }
        var applied = _stageRenderer.ApplyLookWithGlamourer(pieces);
        ShowToast(applied < 0
            ? Loc.T("Glamourer não encontrado: instale ou ative o Glamourer para usar isto.")
            : Loc.T("Look vestido na sua personagem pelo Glamourer ({0} peças).", applied));
    }

    /// <summary>
    /// Try On → Glamour Plate: every piece shown on the stage goes into the plate selected in the game's open editor,
    /// taken from the Glamour Dresser or the Armoire (pieces in neither are listed as missing). Gearlight then closes so
    /// the player can check the plate and click Save in the game's window — nothing is saved by us.
    /// </summary>
    private void BuildLookOnOpenPlate()
    {
        var plate = new List<(int, AgentMiragePrismMiragePlateData.ItemSource, uint, uint, byte, byte)>();
        var missing = new List<string>();
        foreach (var p in TriedPieces())
        {
            if (p.Slot == 5) continue;
            var plateSlot = p.Slot < 5 ? p.Slot : p.Slot - 1; // the 12 plate slots skip the belt
            if (_gameData.FindGlamourSource(p.ItemId) is { } src)
                plate.Add((plateSlot, src.Source, src.SourceId, p.ItemId, p.Stain0, p.Stain1));
            else
                missing.Add(_gameData.BuildPreviewSlot(p.Slot, p.ItemId, 0, 0).ItemName);
        }
        var filled = _gearActions.FillOpenPlate(plate);
        var missingText = string.Join(", ", missing.Take(3)) + (missing.Count > 3 ? $" +{missing.Count - 3}" : "");
        var msg = missing.Count == 0
            ? Loc.T("Gearlight: {0} peça(s) colocada(s) na placa. Confira e clique em Save.", filled)
            : Loc.T("Gearlight: {0} peça(s) na placa; fora do Dresser/Armoire: {1}. Confira e clique em Save.", filled, missingText);
        _gearActions.ShowGameToast(msg);
        IsOpen = false; // the game's plate window is behind Gearlight
    }

    private List<WardrobePiece> CaptureWardrobePieces()
    {
        var pieces = new List<WardrobePiece>();
        foreach (var slot in WardrobeSlots)
        {
            if (_stageRenderer.GetStageItem(slot) is not { } it) continue;
            // a glamoured piece shows the glamour item; the base dyes win, the glamour's own dyes otherwise
            var shown = it.GlamourItemId != 0 ? it.GlamourItemId : it.ItemId;
            var (s0, s1) = it.Stain0Id != 0 || it.Stain1Id != 0 || it.GlamourItemId == 0
                ? (it.Stain0Id, it.Stain1Id)
                : (it.GlamourStain0Id, it.GlamourStain1Id);
            pieces.Add(new WardrobePiece { Slot = slot, ItemId = shown % 1_000_000, Stain0 = s0, Stain1 = s1 });
        }
        return pieces;
    }

    private void SaveWardrobeLook()
    {
        var pieces = CaptureWardrobePieces();
        if (pieces.Count == 0)
        {
            ShowToast(Loc.T("O palco ainda não está pronto."));
            return;
        }
        var name = _wardrobeLookName.Trim();
        if (name.Length == 0) name = Loc.T("Look {0}", _config.WardrobeLooks.Count + 1);
        var existing = _config.WardrobeLooks.FirstOrDefault(l => string.Equals(l.Name, name, StringComparison.CurrentCultureIgnoreCase));
        if (existing != null) existing.Pieces = pieces;
        else _config.WardrobeLooks.Add(new WardrobeLook { Name = name, Pieces = pieces });
        _config.Save();
        _wardrobeLookName = string.Empty;
        ShowToast(Loc.T("Look \"{0}\" salvo.", name));
    }

    private void ApplyWardrobeLook(WardrobeLook look, uint jobId)
    {
        var skippedWeapon = false;
        var pieces = new List<(int Slot, uint Item, byte Stain0, byte Stain1)>();
        foreach (var p in look.Pieces)
        {
            // weapons only when the current job can hold them (another job's weapon doesn't fit the pose)
            if (p.Slot < 2 && jobId != 0 && p.ItemId != 0 && !_gameData.IsItemEquippableByJob(p.ItemId, jobId))
            {
                skippedWeapon = true;
                continue;
            }
            var cur = _stageRenderer.GetStageItem(p.Slot);
            var curShown = cur is { } c ? (c.GlamourItemId != 0 ? c.GlamourItemId : c.ItemId) % 1_000_000 : 0;
            if (cur is { } c2 && curShown == p.ItemId && c2.Stain0Id == p.Stain0 && c2.Stain1Id == p.Stain1) continue;
            pieces.Add((p.Slot, p.ItemId, p.Stain0, p.Stain1));
        }
        if (pieces.Count > 0) _stageRenderer.TryOnBatch(pieces);
        if (skippedWeapon) ShowToast(Loc.T("A arma do look é de outro job e ficou de fora."));
    }

    // ---------- item sources ----------

    /// <summary>Tooltip for an item: where the player has it and how to obtain it (game data), plus a right-click hint.</summary>
    private void DrawItemSourcesTooltip(uint itemId, string name)
    {
        using var font = _fonts.AxisSmall.Push(); // crisp game font, like the rest of the window
        if (itemId == 0) { ImGui.SetTooltip(name); return; }
        ImGui.BeginTooltip();
        ImGui.TextUnformatted(name);
        var owned = _gameData.FindItemLocations(itemId);
        if (owned.Count > 0)
            ImGui.TextColored(new Vector4(0.55f, 0.90f, 0.55f, 1f), Loc.T("Você tem: {0}", string.Join(", ", owned)));
        var sources = _gameData.GetItemSources(itemId);
        if (sources == null)
            ImGui.TextColored(ColTextDim, Loc.T("Carregando origens..."));
        else if (sources.Count == 0)
        {
            var online = _config.FetchOnlineItemSources || _onlineAsked.Contains(itemId % 1_000_000)
                ? _onlineSources.Get(itemId) : ((OnlineItemSourceService.State, List<string>)?)null;
            if (online is { Item1: OnlineItemSourceService.State.Done, Item2.Count: > 0 } found)
                foreach (var line in found.Item2) ImGui.TextColored(ColGoldMuted, line);
            else
            {
                // only what is known: not in the game files (drops, Mog Station...), and what the online lookup said
                ImGui.TextColored(ColTextDim, online?.Item1 switch
                {
                    OnlineItemSourceService.State.Loading => Loc.T("Buscando no Garland Tools..."),
                    OnlineItemSourceService.State.Done => Loc.T("Origem desconhecida: nem o jogo nem o Garland Tools informam."),
                    OnlineItemSourceService.State.Failed => Loc.T("Não foi possível consultar o Garland Tools."),
                    _ => Loc.T("A origem não está nos dados do jogo."),
                });
            }
        }
        else
            foreach (var line in sources) ImGui.TextColored(ColGoldMuted, line);
        DrawMarketPriceLine(itemId);
        var askable = sources is { Count: 0 } && !_config.FetchOnlineItemSources && !_onlineAsked.Contains(itemId % 1_000_000);
        ImGui.TextColored(ColTextDim, askable
            ? Loc.T("Botão direito: buscar a origem online ou abrir no Garland Tools / Teamcraft")
            : Loc.T("Botão direito: ver no Garland Tools / Teamcraft"));
        ImGui.EndTooltip();
    }

    private readonly OnlineItemSourceService _onlineSources = new();
    private readonly MarketPriceService _marketPrices = new();
    private readonly HashSet<uint> _onlineAsked = []; // items looked up online on request (right-click), this session

    /// <summary>Draws a compact Universalis Market Board minimum price line inside an open ImGui tooltip for tradable items.</summary>
    private void DrawMarketPriceLine(uint itemId)
    {
        if (!_config.ShowMarketPrices || itemId == 0 || !_gameData.IsItemTradable(itemId)) return;
        var world = _gameData.GetPlayerMarketWorldName();
        if (string.IsNullOrWhiteSpace(world)) return;
        var (state, info) = _marketPrices.Get(world, itemId);
        switch (state)
        {
            case MarketPriceService.State.Done when info != null:
                var priceStr = info.MinPrice.ToString("N0");
                var bestWorld = info.WorldId > 0 ? _gameData.GetWorldName(info.WorldId) : world;
                var line = string.IsNullOrWhiteSpace(bestWorld)
                    ? Loc.T("Market Board: {0} gil", priceStr)
                    : Loc.T("Market Board: {0} gil ({1})", priceStr, bestWorld);
                ImGui.TextColored(ColGold, line);
                break;
            case MarketPriceService.State.Loading:
                ImGui.TextColored(ColTextDim, Loc.T("Market Board: buscando..."));
                break;
            case MarketPriceService.State.NoListings:
                ImGui.TextColored(ColTextDim, Loc.T("Market Board: sem anúncios"));
                break;
        }
    }

    /// <summary>Formats a short Market Board price suffix for a missing dye stain, or empty when disabled/untradable.</summary>
    private string FormatDyeMarketPrice(byte stainId, out int unitPrice)
    {
        unitPrice = 0;
        if (!_config.ShowMarketPrices || stainId == 0) return string.Empty;
        var dyeItemId = _gameData.GetTradableDyeItemId(stainId);
        if (dyeItemId == 0) return string.Empty;
        var world = _gameData.GetPlayerMarketWorldName();
        if (string.IsNullOrWhiteSpace(world)) return string.Empty;
        var (state, info) = _marketPrices.Get(world, dyeItemId);
        if (state == MarketPriceService.State.Done && info != null)
        {
            unitPrice = info.MinPrice;
            var priceStr = info.MinPrice.ToString("N0");
            var bestWorld = info.WorldId > 0 ? _gameData.GetWorldName(info.WorldId) : world;
            return string.IsNullOrWhiteSpace(bestWorld)
                ? Loc.T("Market Board: {0} gil", priceStr)
                : Loc.T("Market Board: {0} gil ({1})", priceStr, bestWorld);
        }
        return state == MarketPriceService.State.Loading ? Loc.T("Market Board: buscando...") : string.Empty;
    }

    /// <summary>Opt-in checkboxes (Settings): online drop sources (Garland Tools) and Market Board prices (Universalis).</summary>
    private void DrawOnlineSourcesToggle()
    {
        var on = _config.FetchOnlineItemSources;
        if (ImGui.Checkbox(Loc.T("Buscar drops online automaticamente"), ref on))
        {
            _config.FetchOnlineItemSources = on;
            _config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(Loc.T("Os drops de dungeon/raid não estão nos arquivos do jogo. Com esta opção, ao passar o mouse num item sem origem conhecida, a Gearlight consulta o Garland Tools (garlandtools.org) — só o número do item é enviado. A lista de itens da Mog Station vem dos dados públicos do Teamcraft (GitHub)."));

        var mp = _config.ShowMarketPrices;
        if (ImGui.Checkbox(Loc.T("Mostrar preços do Market Board (Universalis)"), ref mp))
        {
            _config.ShowMarketPrices = mp;
            _config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(Loc.T("Mostra o menor preço no seu Data Center (via universalis.app) em tinturas faltantes e itens negociáveis no Try On / Examinar. Só o Data Center e o ID do item são enviados."));
    }

    /// <summary>Encodes a look's pieces and dyes as a compact shareable string (GL1:base64url) for Discord.</summary>
    private static string EncodeLookCode(string name, List<WardrobePiece> pieces)
    {
        var cleanName = (name ?? string.Empty).Trim();
        if (cleanName.Length > 40) cleanName = cleanName[..40];
        var rows = new List<uint[]>();
        foreach (var p in pieces)
        {
            var id = (p.GlamourId != 0 ? p.GlamourId : p.ItemId) % 1_000_000;
            if (p.Slot < 0 || p.Slot > 12 || id == 0) continue;
            rows.Add([(uint)p.Slot, id, p.Stain0, p.Stain1]);
        }
        var json = Newtonsoft.Json.JsonConvert.SerializeObject(new { v = 1, n = cleanName, p = rows });
        var b64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(json))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return "GL1:" + b64;
    }

    /// <summary>Decodes a GL1:... look code (even if pasted with surrounding text/spaces).</summary>
    private static bool TryDecodeLookCode(string? raw, out WardrobeLook look)
    {
        look = new WardrobeLook();
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var idx = raw.IndexOf("GL1:", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return false;
        var span = raw[(idx + 4)..].Trim();
        var end = 0;
        while (end < span.Length && (char.IsLetterOrDigit(span[end]) || span[end] is '-' or '_' or '+' or '/' or '='))
            end++;
        if (end < 8 || end > 4096) return false;
        try
        {
            var b64 = span[..end].Replace('-', '+').Replace('_', '/');
            var pad = b64.Length % 4;
            if (pad == 2) b64 += "==";
            else if (pad == 3) b64 += "=";
            else if (pad == 1) return false;
            var json = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(b64));
            var obj = Newtonsoft.Json.Linq.JObject.Parse(json);
            if ((int?)obj["v"] != 1) return false;
            var name = ((string?)obj["n"] ?? string.Empty).Trim();
            if (name.Length > 40) name = name[..40];
            if (obj["p"] is not Newtonsoft.Json.Linq.JArray arr || arr.Count == 0 || arr.Count > 16) return false;
            var pieces = new List<WardrobePiece>();
            var seenSlots = new HashSet<int>();
            foreach (var entry in arr)
            {
                if (entry is not Newtonsoft.Json.Linq.JArray row || row.Count < 2) continue;
                var slot = (int)row[0];
                var id = (uint)row[1];
                if (slot < 0 || slot > 12 || id == 0 || id >= 1_000_000 || !seenSlots.Add(slot)) continue;
                var s0 = row.Count > 2 ? (byte)Math.Clamp((int)row[2], 0, 255) : (byte)0;
                var s1 = row.Count > 3 ? (byte)Math.Clamp((int)row[3], 0, 255) : (byte)0;
                pieces.Add(new WardrobePiece { Slot = slot, ItemId = id, Stain0 = s0, Stain1 = s1 });
            }
            if (pieces.Count == 0) return false;
            look = new WardrobeLook { Name = name, Pieces = pieces };
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void CopyLookCode(string name, List<WardrobePiece> pieces)
    {
        if (pieces.Count == 0)
        {
            ShowToast(Loc.T("Nenhuma peça no palco para exportar."));
            return;
        }
        ImGui.SetClipboardText(EncodeLookCode(name, pieces));
        ShowToast(Loc.T("Código do look copiado! Cole no Discord para compartilhar."));
    }

    private void ImportLookCodeFromClipboard(uint jobId)
    {
        string clip;
        try { clip = ImGui.GetClipboardText() ?? string.Empty; }
        catch { clip = string.Empty; }
        if (!TryDecodeLookCode(clip, out var look))
        {
            ShowToast(Loc.T("Copie um código de look válido (GL1:...) antes de importar."));
            return;
        }
        if (!string.IsNullOrWhiteSpace(look.Name))
            _wardrobeLookName = look.Name;
        ApplyWardrobeLook(look, jobId);
        ShowToast(Loc.T("Look \"{0}\" importado ({1} peças).", string.IsNullOrWhiteSpace(look.Name) ? Loc.T("Look") : look.Name, look.Pieces.Count));
    }

    /// <summary>Context-menu entries: link in chat, copy name, online drop sources, Garland Tools / Teamcraft.</summary>
    private void DrawItemLinksMenu(uint itemId, string? itemName = null)
    {
        if (itemId == 0) return;
        var baseId = itemId % 1_000_000;
        var isHq = itemId >= 1_000_000 && itemId < 2_000_000;
        ImGui.Separator();
        if (Plugin.ChatGui != null && ImGui.MenuItem(Loc.T("Linkar no chat")))
        {
            var msg = new Dalamud.Game.Text.SeStringHandling.SeStringBuilder()
                .AddItemLink(baseId, isHq)
                .BuiltString;
            Plugin.ChatGui.Print(msg);
            ShowToast(Loc.T("Link enviado para o chat."));
        }
        if (!string.IsNullOrWhiteSpace(itemName) && ImGui.MenuItem(Loc.T("Copiar Nome do Item")))
        {
            ImGui.SetClipboardText(itemName);
            ShowToast(Loc.T("Copiado: {0}", itemName));
        }
        // drops aren't in the game files: look this piece up online right here (only its number is sent)
        if (_gameData.GetItemSources(itemId) is { Count: 0 })
        {
            var id = baseId;
            if (!_config.FetchOnlineItemSources && !_onlineAsked.Contains(id))
            {
                if (ImGui.MenuItem(Loc.T("Buscar onde conseguir (online)")))
                {
                    _onlineAsked.Add(id);
                    _onlineSources.Get(id); // start now; the item's tooltip shows the result
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(Loc.T("Consulta o Garland Tools (garlandtools.org) para esta peça, só com o número do item, e a lista pública da Mog Station do Teamcraft (GitHub). O resultado aparece no tooltip dela."));
            }
            var auto = _config.FetchOnlineItemSources;
            if (ImGui.MenuItem(Loc.T("Sempre buscar automaticamente"), string.Empty, auto))
            {
                _config.FetchOnlineItemSources = !auto;
                _config.Save();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(Loc.T("Ao passar o mouse numa peça sem origem nos dados do jogo, consulta o Garland Tools sozinho."));
        }
        if (ImGui.MenuItem(Loc.T("Ver no Garland Tools")))
            Dalamud.Utility.Util.OpenLink($"https://www.garlandtools.org/db/#item/{baseId}");
        if (ImGui.MenuItem(Loc.T("Ver no Teamcraft")))
            Dalamud.Utility.Util.OpenLink($"https://ffxivteamcraft.com/db/en/item/{baseId}");
    }
}
