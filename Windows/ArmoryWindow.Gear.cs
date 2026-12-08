using Gearlight.Localization;
using System.Numerics;
using Gearlight.Rendering;
using Gearlight.Services;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;

namespace Gearlight.Windows;

/// <summary>Gear helpers shared by the stage slots: equip, item context menu and slot tooltip.</summary>
public sealed partial class ArmoryWindow
{
    private GearsetInfo? _pendingEquipGearset;

    private void EquipAndSelect(GearsetInfo gs)
    {
        // Defer native EquipGearset + CharaView reload from ImGui Draw() (DX11 Present) to Framework.Update.
        _pendingEquipGearset = gs;
    }

    private void TickPendingEquip()
    {
        if (_pendingEquipGearset is not { } gs) return;
        _pendingEquipGearset = null;
        if (!IsOpen) return;
        if (_gameData.EquipGearset(gs.Id, gs.GlamourPlateLink))
        {
            // job switched: close the menus so the new job is shown on a clean stage
            _jobsOpen = false;
            _activeDrawer = OverlayDrawer.None;
            _classOverviewOpen = false;
            _selectedGearsetId = gs.Id;
            ClearPendingDyes();
            RefreshData();
            _stageRenderer.LoadLocalPlayer();
        }
        else
        {
            ShowToast(Loc.T("Não foi possível equipar agora (em combate ou ocupado)."));
        }
    }

    private void DrawItemContextMenuContents(GearSlotInfo slot, GearsetInfo? selectedGearset, bool isEquipped)
    {
        ImGui.TextColored(ColGold, slot.ItemName);
        ImGui.Separator();

        if (isEquipped)
        {
            if (ImGui.MenuItem(Loc.T("Meld (Engastar / Remover Matéria)")))
            {
                _meldSelectedSlot = slot.SlotIndex;
                _activeDrawer = OverlayDrawer.Meld;
            }

            var sbReady = slot.Spiritbond >= 10000;
            if (ImGui.MenuItem(sbReady ? Loc.T("Extrair Matéria [100% PRONTO!]") : Loc.T("Extrair Matéria")))
                _activeDrawer = OverlayDrawer.Extract;

            var condPct = slot.Condition > 0 ? Math.Min(199, slot.Condition / 300) : 100;
            if (ImGui.MenuItem(Loc.T("Reparar ({0}%)", condPct)))
                _activeDrawer = OverlayDrawer.Repair;

            if (selectedGearset != null && ImGui.MenuItem(Loc.T("Glamour Plates")))
                _activeDrawer = OverlayDrawer.Plates;

            ImGui.Separator();
        }

        // the palette opens in its own popup beside the slot (as in Try On): a submenu always opened to the right of
        // this menu, i.e. over the character. Only on the player's own equipped gear (not Examine / unequipped / plates).
        var dyeShown = slot.GlamourId != 0 ? slot.GlamourId : slot.ItemId;
        if (_inspect == null && isEquipped && _previewingPlateNumber == 0 && _gameData.GetItemDyeCount(dyeShown) > 0 && ImGui.MenuItem(Loc.T("Tingir")))
        {
            _gearDyeSlot = slot.SlotIndex;
            _gearDyeEquipped = isEquipped;
            _openGearDyeNextFrame = true;
        }
        if (_inspect == null && isEquipped && _previewingPlateNumber == 0 && ImGui.MenuItem(Loc.T("Aplicar Glamour")))
        {
            _castGlamourSlot = slot.SlotIndex;
            _castGlamourSearch = string.Empty;
            _castGlamourCandidates = null;
            _castGlamourSelected = null;
            _openCastGlamourNextFrame = true;
        }

        // Try On on our own stage (never the game's Try On window).
        // When inspecting someone else, try on the piece they are visually wearing (glamour + dyes) on our own character.
        if (_inspect != null)
        {
            var tryId = slot.GlamourId != 0 ? slot.GlamourId : slot.ItemId;
            var tryName = slot.GlamourId != 0 && !string.IsNullOrWhiteSpace(slot.GlamourName) ? slot.GlamourName : slot.ItemName;
            if (ImGui.MenuItem(Loc.T("Experimentar no palco")))
                TryOnOnStage(tryId, tryName, slot.Stain0Id, slot.Stain1Id);
        }
        else if (ImGui.MenuItem(slot.GlamourId != 0 ? Loc.T("Experimentar no palco (sem glamour)") : Loc.T("Experimentar no palco")))
        {
            TryOnOnStage(slot.ItemId, slot.ItemName);
        }

        if (ImGui.MenuItem(Loc.T("Procurar Item (Item Search)")))
            _gameData.SearchForItem(slot.ItemId);
        if (ImGui.MenuItem(Loc.T("Copiar Nome do Item")))
        {
            ImGui.SetClipboardText(slot.ItemName);
            ShowToast(Loc.T("Copiado: {0}", slot.ItemName));
        }

        DrawItemLinksMenu(slot.GlamourId != 0 ? slot.GlamourId : slot.ItemId);

        if (!isEquipped && selectedGearset != null && _inspect == null)
        {
            ImGui.Separator();
            if (ImGui.MenuItem(Loc.T("Equipar Gearset '{0}'", selectedGearset.Name)))
                EquipAndSelect(selectedGearset);
        }
    }

    // Dye: hovering a colour previews it; a click keeps it on the piece (pending, also after the popup closes) until it
    // is applied through the game's dye window or undone. Several pieces can wait at once (bar at the top).
    private readonly Dictionary<int, DyePreviewState> _dyePreview = new();
    private int _dyeReadySerial = -1;
    private readonly Queue<int> _dyeApplyQueue = new();
    private int _dyeApplyTotal;
    private double _dyeApplyNextAt;
    private int _dyeChannel;
    private int _dyeMenuFrame = -10;

    private sealed class DyePreviewState(uint item, byte orig0, byte orig1)
    {
        public uint Item { get; } = item;
        public byte Orig0 { get; } = orig0;
        public byte Orig1 { get; } = orig1;
        public byte Pick0 { get; set; } = orig0;  // clicked choice (kept while the menu is open)
        public byte Pick1 { get; set; } = orig1;
        public byte Shown0 { get; set; } = orig0; // what the stage shows right now (hover or pick)
        public byte Shown1 { get; set; } = orig1;
        public bool Pending => (Pick0, Pick1) != (Orig0, Orig1);
    }

    private int _gearDyeSlot = -1;
    private bool _gearDyeEquipped;
    private bool _openGearDyeNextFrame;

    /// <summary>
    /// "Preview dye" popup of a worn / previewed slot, beside the slot and clamped inside the window (left of the left
    /// column, right of the right one), like Try On's dye popup. Called from the slot's drawing every frame.
    /// </summary>
    private void DrawGearDyePopup(GearSlotInfo slot, Vector2 capMin, Vector2 capMax, bool isLeftSide)
    {
        SyncPendingDye(slot);
        if (_openGearDyeNextFrame && _gearDyeSlot == slot.SlotIndex)
        {
            _openGearDyeNextFrame = false;
            ImGui.OpenPopup("##GearDyePopup");
        }
        if (_gearDyeSlot != slot.SlotIndex) return;

        var winMin = ImGui.GetWindowPos();
        var winMax = winMin + ImGui.GetWindowSize();
        var margin = 10f;
        var estW = MathF.Round(380f * ImGuiHelpers.GlobalScale);
        var estH = MathF.Round(470f * ImGuiHelpers.GlobalScale);
        var midY = Math.Clamp((capMin.Y + capMax.Y) * 0.5f, winMin.Y + estH * 0.5f + margin, MathF.Max(winMin.Y + estH * 0.5f + margin, winMax.Y - estH * 0.5f - margin));
        var desiredX = isLeftSide ? capMin.X - 10f - estW : capMax.X + 10f;
        var clampedX = Math.Clamp(desiredX, winMin.X + margin, MathF.Max(winMin.X + margin, winMax.X - estW - margin));
        ImGui.SetNextWindowPos(new Vector2(clampedX, midY), ImGuiCond.Always, new Vector2(0f, 0.5f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 10f);
        ImGui.PushStyleColor(ImGuiCol.PopupBg, new Vector4(0.035f, 0.042f, 0.062f, 0.96f));
        ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(0.92f, 0.85f, 0.66f, 0.34f));
        if (!ImGui.BeginPopup("##GearDyePopup"))
        {
            ImGui.PopStyleColor(2);
            ImGui.PopStyleVar();
            if (!_openGearDyeNextFrame) _gearDyeSlot = -1;
            return;
        }
        try
        {
            ImGui.TextColored(ColGoldMuted, slot.ItemName);
            ImGui.Separator();
            DrawDyePreviewContents(slot, _gearDyeEquipped);
        }
        finally
        {
            ImGui.EndPopup();
            ImGui.PopStyleColor(2);
            ImGui.PopStyleVar();
        }
    }

    /// <summary>"Preview dye" palette: hover a colour to see it on the 3D stage, click to keep it while the popup is
    /// open. Nothing is applied to the real gear: closing it puts the original dyes back.</summary>
    private void DrawDyePreviewContents(GearSlotInfo slot, bool isEquipped)
    {
        var shown = slot.GlamourId != 0 ? slot.GlamourId : slot.ItemId;
        var channels = _gameData.GetItemDyeCount(shown);
        if (channels == 0) return;
        _dyeMenuFrame = ImGui.GetFrameCount();

        if (!_dyePreview.TryGetValue(slot.SlotIndex, out var st))
        {
            // worn piece: its live dyes (a gearset's saved dyes can lag behind a dye done in the game)
            var live = isEquipped ? _careSlots?.FirstOrDefault(c => c.SlotIndex == slot.SlotIndex) : null;
            var (o0, o1) = live != null && (live.GlamourId != 0 ? live.GlamourId : live.ItemId) == shown
                ? (live.Stain0Id, live.Stain1Id) : (slot.Stain0Id, slot.Stain1Id);
            _dyePreview[slot.SlotIndex] = st = new DyePreviewState(shown, o0, o1);
        }

        if (channels >= 2)
        {
            DrawUnderlineTabs("dyeChannel", [Loc.T("Canal 1"), Loc.T("Canal 2")], ref _dyeChannel, Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        }
        else _dyeChannel = 0;

        (byte, byte)? hover = null;
        (byte, byte) With(byte id) => _dyeChannel == 0 ? (id, st.Pick1) : (st.Pick0, id);

        // Every dye at once (the user prefers seeing them all): swatches big enough to judge the colour (15 px was too
        // small), up to 15 per row, each shade group starting on its own row.
        var sw = MathF.Round(21f * ImGuiHelpers.GlobalScale);
        const int perRow = 15;
        var gridW = perRow * sw + (perRow - 1) * 2f;
        var palette = _gameData.GetStainPalette();
        byte lastShade = 255;
        var col = 0;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(2f, 2f));
        foreach (var stain in palette)
        {
            if (stain.Shade != lastShade || col == perRow)
            {
                if (stain.Shade != lastShade && lastShade != 255) ImGui.Dummy(new Vector2(1f, 1f)); // small gap between shades
                lastShade = stain.Shade;
                col = 0;
            }
            else ImGui.SameLine(0, 2f);
            var selected = (_dyeChannel == 0 ? st.Pick0 : st.Pick1) == stain.Id;
            if (selected) ImGui.PushStyleColor(ImGuiCol.Border, ColGold);
            if (ImGui.ColorButton($"{stain.Name}##dye{stain.Id}", stain.Color, ImGuiColorEditFlags.NoTooltip | (selected ? ImGuiColorEditFlags.None : ImGuiColorEditFlags.NoBorder), new Vector2(sw)))
                (st.Pick0, st.Pick1) = With(stain.Id);
            if (selected) ImGui.PopStyleColor();
            if (OwnedDye(stain.Id) > 0) DrawOwnedDyeCorner(ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
            if (ImGui.IsItemHovered()) hover = With(stain.Id);
            col++;
        }
        ImGui.PopStyleVar();
        // the dye under the mouse (or the picked one); owning it shows as the gold corner on its swatch
        var infoId = hover is { } hv ? (_dyeChannel == 0 ? hv.Item1 : hv.Item2) : (_dyeChannel == 0 ? st.Pick0 : st.Pick1);
        var infoName = palette.FirstOrDefault(x => x.Id == infoId)?.Name;
        ImGui.TextColored(ColGoldMuted, infoId == 0 || infoName == null ? Loc.T("Sem tintura") : infoName);

        ImGui.Separator();
        if (ImGui.Selectable(Loc.T("Sem tintura"), false, ImGuiSelectableFlags.DontClosePopups))
            (st.Pick0, st.Pick1) = With(0);
        if (ImGui.IsItemHovered()) hover = With(0);
        if (ImGui.Selectable(Loc.T("Tintura original"), false, ImGuiSelectableFlags.DontClosePopups))
            (st.Pick0, st.Pick1) = (st.Orig0, st.Orig1);

        ImGui.Separator();
        if (!st.Pending)
        {
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + gridW);
            ImGui.TextColored(ColTextDim, slot.SlotIndex < 2
                ? Loc.T("Clique em uma cor para ver na arma. Dá para pintar várias peças e aplicar tudo no fim.")
                : Loc.T("Passe o mouse para ver a cor; clique para pintar a peça. Dá para pintar várias peças e aplicar tudo no fim."));
            ImGui.PopTextWrapPos();
            // legend: a sample swatch with the same corner
            var ls = MathF.Round(13f * ImGuiHelpers.GlobalScale);
            var lp = ImGui.GetCursorScreenPos() + new Vector2(0f, MathF.Round((ImGui.GetTextLineHeight() - ls) * 0.5f));
            var ldl = ImGui.GetWindowDrawList();
            ldl.AddRectFilled(lp, lp + new Vector2(ls), 0xFF7A6A58);
            DrawOwnedDyeCorner(lp, lp + new Vector2(ls));
            ImGui.Dummy(new Vector2(ls, ImGui.GetTextLineHeight()));
            ImGui.SameLine(0, 6f);
            ImGui.TextColored(ColTextDim, Loc.T("canto dourado = você tem essa tintura"));
        }
        else
        {
            var missing = MissingDyeNames(st);
            if (missing.Count > 0)
                ImGui.TextColored(new Vector4(1f, 0.6f, 0.45f, 1f), Loc.T("Você não tem: {0}", string.Join(", ", missing)));
            var bw = MathF.Round((gridW - 6f) * 0.5f);
            var bh = MathF.Round(26f * ImGuiHelpers.GlobalScale);
            var canApply = isEquipped && missing.Count == 0 && !DyeApplyRunning;
            ImGui.BeginDisabled(!canApply);
            if (DrawFf80MiedingerButton("##dyeApplyOne", Loc.T("Aplicar"), new Vector2(bw, bh), true, ImGuiHelpers.GlobalScale))
                StartDyeApply([slot.SlotIndex]);
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(!isEquipped ? Loc.T("Só dá para tingir as peças que você está usando.")
                    : missing.Count > 0 ? Loc.T("Falta tintura no inventário.")
                    : Loc.T("Abre a janela de tintura do jogo nesta peça. Lá você confirma a cor (a tintura é gasta)."));
            ImGui.SameLine(0, 6f);
            if (DrawFf80MiedingerButton("##dyeUndoOne", Loc.T("Desfazer"), new Vector2(bw, bh), false, ImGuiHelpers.GlobalScale))
                (st.Pick0, st.Pick1) = (st.Orig0, st.Orig1);
        }

        // Weapons require a CharaView rebuild to show new dyes, so preview them on click rather than on every hover swatch.
        var want = slot.SlotIndex < 2 ? (st.Pick0, st.Pick1) : (hover ?? (st.Pick0, st.Pick1));
        if (want != (st.Shown0, st.Shown1))
        {
            (st.Shown0, st.Shown1) = want;
            if (slot.SlotIndex < 2 && want == (st.Orig0, st.Orig1))
                _stageRenderer.RevertTryOn(slot.SlotIndex);
            else
                _stageRenderer.PreviewDye(slot.SlotIndex, st.Item, want.Item1, want.Item2);
        }
    }

    /// <summary>Drops all pending dyes and cancels any queued "Apply all" batch (leaving mode, switching jobs, closing).</summary>
    private void ClearPendingDyes()
    {
        if (!_tryOnMode && _inspect == null)
        {
            foreach (var (slot, st) in _dyePreview)
                if ((st.Shown0, st.Shown1) != (st.Orig0, st.Orig1))
                {
                    if (slot < 2) _stageRenderer.RevertTryOn(slot);
                    else _stageRenderer.PreviewDye(slot, st.Item, st.Orig0, st.Orig1);
                }
        }
        _dyePreview.Clear();
        _dyeApplyQueue.Clear();
        _dyeApplyTotal = 0;
        _gearDyeSlot = -1;
        _openGearDyeNextFrame = false;
    }

    /// <summary>
    /// Call every frame. With the dye popup closed every piece shows its picked colour (a hover preview goes back to the
    /// pick), pieces with nothing picked are dropped, and after a stage rebuild the pending colours are put back.
    /// </summary>
    private void RevertDyePreviewWhenClosed()
    {
        if (_inspect != null || _tryOnMode)
        {
            if (_dyePreview.Count > 0 || _dyeApplyTotal > 0) ClearPendingDyes();
            _dyeReadySerial = _stageRenderer.StageReadySerial;
            return;
        }
        TickDyeApplyQueue();
        if (_dyePreview.Count == 0) { _dyeReadySerial = _stageRenderer.StageReadySerial; return; }
        var rebuilt = _dyeReadySerial != _stageRenderer.StageReadySerial;
        _dyeReadySerial = _stageRenderer.StageReadySerial;
        var popupOpen = ImGui.GetFrameCount() - _dyeMenuFrame <= 1;
        foreach (var slot in _dyePreview.Keys.ToList())
        {
            var st = _dyePreview[slot];
            if (popupOpen && slot == _gearDyeSlot && !rebuilt) continue; // the popup drives it
            if ((rebuilt && slot >= 2) || (st.Shown0, st.Shown1) != (st.Pick0, st.Pick1))
            {
                (st.Shown0, st.Shown1) = (st.Pick0, st.Pick1);
                if (slot < 2 && (st.Pick0, st.Pick1) == (st.Orig0, st.Orig1))
                    _stageRenderer.RevertTryOn(slot);
                else
                    _stageRenderer.PreviewDye(slot, st.Item, st.Pick0, st.Pick1);
            }
            if (!st.Pending && !(popupOpen && slot == _gearDyeSlot)) _dyePreview.Remove(slot);
        }
    }

    /// <summary>
    /// A pending piece whose item changed (other gearset / job / Try On) is dropped; one whose real dyes now match the
    /// pick was dyed in the game: done.
    /// </summary>
    private void SyncPendingDye(GearSlotInfo slot)
    {
        if (!_dyePreview.TryGetValue(slot.SlotIndex, out var st)) return;
        var shown = slot.GlamourId != 0 ? slot.GlamourId : slot.ItemId;
        if (shown != st.Item)
        {
            _dyePreview.Remove(slot.SlotIndex);
            return;
        }
        // dyed for real: the worn piece (read live every 2 s) now carries the picked colours
        var live = _careSlots?.FirstOrDefault(c => c.SlotIndex == slot.SlotIndex);
        if (st.Pending && live != null && (live.GlamourId != 0 ? live.GlamourId : live.ItemId) == st.Item
            && (live.Stain0Id, live.Stain1Id) == (st.Pick0, st.Pick1))
            _dyePreview.Remove(slot.SlotIndex);
    }

    /// <summary>Dye items needed per stain id (one per changed channel; removing a dye needs none).</summary>
    private static Dictionary<byte, int> DyeNeeds(IEnumerable<DyePreviewState> states)
    {
        var need = new Dictionary<byte, int>();
        foreach (var st in states)
        {
            if (st.Pick0 != st.Orig0 && st.Pick0 != 0) need[st.Pick0] = need.GetValueOrDefault(st.Pick0) + 1;
            if (st.Pick1 != st.Orig1 && st.Pick1 != 0) need[st.Pick1] = need.GetValueOrDefault(st.Pick1) + 1;
        }
        return need;
    }

    private Dictionary<byte, int> _dyeBatchMissing = new();
    private string _dyeBatchMissingKey = string.Empty;
    private double _dyeBatchMissingAt = -10;

    private Dictionary<byte, int> ComputeMissingCached(IReadOnlyDictionary<byte, int> needs)
    {
        if (needs.Count == 0) return new Dictionary<byte, int>();
        var key = string.Join(",", needs.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}:{kv.Value}"));
        var now = ImGui.GetTime();
        if (key != _dyeBatchMissingKey || now - _dyeBatchMissingAt > 1.0)
        {
            _dyeBatchMissing = _gameData.ComputeMissingDyeBatch(needs);
            _dyeBatchMissingKey = key;
            _dyeBatchMissingAt = now;
        }
        return _dyeBatchMissing;
    }

    /// <summary>Names of the dyes the inventory doesn't hold enough of for these pieces ("Name (x2)" when two are needed).</summary>
    private List<string> MissingDyeNames(IEnumerable<DyePreviewState> states)
    {
        var palette = _gameData.GetStainPalette();
        var needs = DyeNeeds(states);
        var deficits = ComputeMissingCached(needs);
        var list = new List<string>();
        foreach (var (id, deficit) in deficits)
        {
            var name = palette.FirstOrDefault(x => x.Id == id)?.Name ?? $"#{id}";
            list.Add(deficit > 1 ? $"{name} (x{deficit})" : name);
        }
        return list;
    }

    private List<string> MissingDyeNames(DyePreviewState st) => MissingDyeNames([st]);

    private string DyeNames(DyePreviewState st)
    {
        var palette = _gameData.GetStainPalette();
        var ids = new List<byte>();
        if (st.Pick0 != st.Orig0) ids.Add(st.Pick0);
        if (st.Pick1 != st.Orig1) ids.Add(st.Pick1);
        return string.Join(" + ", ids.Select(id => id == 0 ? Loc.T("Sem tintura") : palette.FirstOrDefault(x => x.Id == id)?.Name ?? $"#{id}"));
    }

    private readonly Dictionary<byte, int> _dyeOwned = new();
    private double _dyeOwnedAt = -10;

    /// <summary>Dye items of this colour in the inventory (refreshed once a second while the palette is open).</summary>
    private int OwnedDye(byte stainId)
    {
        var now = ImGui.GetTime();
        if (now - _dyeOwnedAt > 1.0) { _dyeOwned.Clear(); _dyeOwnedAt = now; }
        if (!_dyeOwned.TryGetValue(stainId, out var n)) _dyeOwned[stainId] = n = _gameData.CountDyeItems(stainId);
        return n;
    }

    /// <summary>
    /// Gold corner (pixel stair, dark edge) at the top-right of a swatch whose dye the player has. Darkening the missing
    /// ones made the colours hard to judge, and a 2 px dot couldn't be seen.
    /// </summary>
    private static void DrawOwnedDyeCorner(Vector2 min, Vector2 max)
    {
        var dl = ImGui.GetWindowDrawList();
        var x1 = MathF.Round(max.X);
        var y0 = MathF.Round(min.Y);
        var n = Math.Max(5, (int)MathF.Round((max.X - min.X) * 0.42f));
        for (var i = 0; i < n; i++) // dark outline one pixel larger
            dl.AddRectFilled(new Vector2(x1 - (n + 1 - i), y0 + i), new Vector2(x1, y0 + i + 1), 0xE0000000);
        dl.AddRectFilled(new Vector2(x1 - 1, y0 + n), new Vector2(x1, y0 + n + 1), 0xE0000000);
        var gold = ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 0.84f, 0.38f, 1f));
        for (var i = 0; i < n; i++)
            dl.AddRectFilled(new Vector2(x1 - (n - i), y0 + i), new Vector2(x1, y0 + i + 1), gold);
    }

    /// <summary>A bar asking for an action (Apply / Undo...) sits at the top centre: the HP/MP bars give way to it.</summary>
    private bool TopActionBarShown => _inspect == null && !_tryOnMode && _dyePreview.Values.Any(v => v.Pending);

    private bool DyeApplyRunning => _dyeApplyQueue.Count > 0 || _dyeApplyTotal > 0;

    /// <summary>
    /// Applies pending colours one piece at a time through the game's own dye window (the player confirms the colour
    /// there; Gearlight sends nothing itself). The next piece opens once the game's dye window has closed.
    /// </summary>
    private void StartDyeApply(IEnumerable<int> slots)
    {
        _dyeApplyQueue.Clear();
        foreach (var s in slots) _dyeApplyQueue.Enqueue(s);
        _dyeApplyTotal = _dyeApplyQueue.Count;
        _dyeApplyNextAt = 0;
        ImGui.CloseCurrentPopup();
    }

    private unsafe void TickDyeApplyQueue()
    {
        if (_dyeApplyTotal == 0) return;
        if (!IsOpen || _inspect != null || _tryOnMode || _previewingPlateNumber > 0)
        {
            _dyeApplyQueue.Clear();
            _dyeApplyTotal = 0;
            return;
        }
        var colorant = FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentColorant.Instance();
        var gameWindowOpen = colorant != null && colorant->AgentInterface.IsAgentActive();
        var now = ImGui.GetTime();
        if (gameWindowOpen) { _dyeApplyNextAt = now + 0.6; return; } // wait for the player to finish in the game
        if (now < _dyeApplyNextAt) return;
        // next piece that still needs it (verify the currently equipped item still matches st.Item)
        var invMgr = FFXIVClientStructs.FFXIV.Client.Game.InventoryManager.Instance();
        var eqContainer = invMgr != null ? invMgr->GetInventoryContainer(FFXIVClientStructs.FFXIV.Client.Game.InventoryType.EquippedItems) : null;
        while (_dyeApplyQueue.Count > 0)
        {
            var slot = _dyeApplyQueue.Dequeue();
            if (!_dyePreview.TryGetValue(slot, out var st) || !st.Pending) continue;
            if (eqContainer != null && slot >= 0 && slot < eqContainer->Size)
            {
                var eq = eqContainer->GetInventorySlot(slot);
                if (eq == null || eq->ItemId == 0) continue;
                var liveShown = (eq->GlamourId != 0 ? eq->GlamourId : eq->ItemId) % 1_000_000;
                if (liveShown != st.Item % 1_000_000) continue;
            }
            if (MissingDyeNames(st).Count > 0) continue;
            if (_gearActions.OpenDyeWindow(slot, _gameData.GetDyeMenuLabels()))
            {
                var n = _dyeApplyTotal - _dyeApplyQueue.Count;
                ShowToast(Loc.T("Peça {0}/{1}: na janela do jogo, escolha {2} e confirme.", n, _dyeApplyTotal, DyeNames(st)));
                _dyeApplyNextAt = now + 2.0; // give the game time to open its window
                return;
            }
        }
        _dyeApplyTotal = 0;
    }

    /// <summary>
    /// Slim bar at the top while pieces wait with a picked colour: the picked colours as small swatches, "N piece(s)",
    /// what dye is missing, and compact Apply all (gold only when it can run) / Undo all buttons.
    /// </summary>
    private void DrawPendingDyeBar(Vector2 winMin, Vector2 winMax, float uiScale)
    {
        if (_inspect != null || _tryOnMode) return;
        var pending = _dyePreview.Where(kv => kv.Value.Pending).OrderBy(kv => kv.Key).ToList();
        if (pending.Count == 0) return;
        var pendingStates = pending.Select(kv => kv.Value).ToList();
        var missingMap = ComputeMissingCached(DyeNeeds(pendingStates));
        var missing = MissingDyeNames(pendingStates);
        var canApply = missing.Count == 0 && !DyeApplyRunning;
        var dl = ImGui.GetWindowDrawList();
        var s = uiScale;
        uint U(Vector4 v) => ImGui.ColorConvertFloat4ToU32(v);

        // the new colours, one swatch per changed channel (max 8)
        var palette = _gameData.GetStainPalette();
        var swatches = new List<(byte Id, Vector4 Col, string Name, bool Missing)>();
        void AddSwatch(byte id)
        {
            var opt = palette.FirstOrDefault(x => x.Id == id);
            swatches.Add(id == 0
                ? ((byte)0, new Vector4(0.25f, 0.25f, 0.28f, 1f), Loc.T("Sem tintura"), false)
                : (id, opt?.Color ?? Vector4.One, opt?.Name ?? $"#{id}", missingMap.ContainsKey(id)));
        }
        foreach (var (_, st) in pending)
        {
            if (st.Pick0 != st.Orig0) AddSwatch(st.Pick0);
            if (st.Pick1 != st.Orig1) AddSwatch(st.Pick1);
        }
        if (swatches.Count > 8) swatches = swatches.Take(8).ToList();

        // short text; the names of the missing dyes are on the swatches (red outline + tooltip) and on hover here
        var label = Loc.T("{0} peça(s) com tinta nova", pending.Count);
        var missText = missing.Count > 0 ? Loc.T("falta {0} tintura(s)", missing.Count) : null;
        var ts = ImGui.CalcTextSize(label);
        var ms = missText != null ? ImGui.CalcTextSize(missText) : Vector2.Zero;
        var pad = MathF.Round(10f * s);
        var gap = MathF.Round(8f * s);
        var sw = MathF.Round(12f * s);
        var bh = MathF.Round(24f * s);
        float BtnW(string t) { using (_fonts.MiedingerSmall.Push()) return MathF.Round(ImGui.CalcTextSize(t.ToUpperInvariant()).X + 26f * s); }
        var applyLbl = Loc.T("Aplicar tudo");
        var undoLbl = Loc.T("Desfazer tudo");
        var aw = BtnW(applyLbl);
        var uw = BtnW(undoLbl);
        var swW = swatches.Count * sw + (swatches.Count - 1) * 3f;
        var textW = ts.X + (missText != null ? gap + ms.X : 0f);
        var w = pad + swW + gap + textW + gap * 2f + aw + 6f * s + uw + pad;
        var h = MathF.Round(bh + 10f * s);
        var min = new Vector2(MathF.Round((winMin.X + winMax.X - w) * 0.5f), MathF.Round(winMin.Y + 28f * s)); // where the HP/MP bars sit (they give way to it)
        var max = min + new Vector2(w, h);

        // glass panel, same rounding and gold hairline as the drawers' cards (the pill + top line looked detached)
        var r = MathF.Round(8f * s);
        dl.AddRectFilled(min, max, U(new Vector4(0.035f, 0.042f, 0.062f, 0.92f)), r);
        dl.AddRect(min + new Vector2(0.5f), max - new Vector2(0.5f), U(ColGlassHairlineGold), r);

        var cy = MathF.Round(min.Y + h * 0.5f);
        var x = min.X + pad;
        foreach (var (id, c, name, miss) in swatches)
        {
            var smin = new Vector2(MathF.Round(x), MathF.Round(cy - sw * 0.5f));
            var smax = smin + new Vector2(sw);
            dl.AddRectFilled(smin, smax, U(c), 3f);
            dl.AddRect(smin - new Vector2(0.5f), smax + new Vector2(0.5f),
                U(miss ? new Vector4(1f, 0.45f, 0.38f, 1f) : new Vector4(1f, 1f, 1f, 0.35f)), 3f, ImDrawFlags.None, miss ? 2f : 1f);
            if (ImGui.IsMouseHoveringRect(smin, smax))
            {
                var tip = miss ? Loc.T("{0} (você não tem)", name) : name;
                if (miss)
                {
                    var mp = FormatDyeMarketPrice(id, out _);
                    if (!string.IsNullOrEmpty(mp)) tip += "\n" + mp;
                }
                ImGui.SetTooltip(tip);
            }
            x += sw + 4f;
        }
        x -= 1f;
        x += gap - 3f;
        dl.AddText(new Vector2(MathF.Round(x), MathF.Round(cy - ts.Y * 0.5f)), U(ColIvory), label);
        x += ts.X;
        if (missText != null)
        {
            x += gap;
            var mp = new Vector2(MathF.Round(x), MathF.Round(cy - ms.Y * 0.5f));
            dl.AddText(mp, U(new Vector4(1f, 0.6f, 0.45f, 1f)), missText);
            if (ImGui.IsMouseHoveringRect(mp, mp + ms))
            {
                var lines = new List<string> { Loc.T("Você não tem:") };
                long totalGil = 0;
                var pricedCount = 0;
                foreach (var (stainId, deficit) in missingMap)
                {
                    var nm = palette.FirstOrDefault(x => x.Id == stainId)?.Name ?? $"#{stainId}";
                    var qty = deficit > 1 ? $"{nm} ×{deficit}" : nm;
                    var priceText = FormatDyeMarketPrice(stainId, out var unit);
                    if (unit > 0) { totalGil += (long)unit * deficit; pricedCount++; }
                    lines.Add(string.IsNullOrEmpty(priceText) ? $"• {qty}" : $"• {qty} — {priceText}");
                }
                if (pricedCount > 0 && missingMap.Count > 1)
                    lines.Add(Loc.T("Total estimado: ~{0} gil", totalGil.ToString("N0")));
                ImGui.SetTooltip(string.Join("\n", lines));
            }
        }

        var by = MathF.Round(cy - bh * 0.5f);
        ImGui.SetCursorScreenPos(new Vector2(max.X - pad - uw - 6f * s - aw, by));
        ImGui.BeginDisabled(!canApply);
        if (DrawFf80MiedingerButton("##dyeApplyAll", applyLbl, new Vector2(aw, bh), canApply, s))
            StartDyeApply(pending.Select(kv => kv.Key));
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(missing.Count > 0 ? Loc.T("Falta tintura no inventário.")
                : DyeApplyRunning ? Loc.T("Aplicando: confirme cada peça na janela do jogo.")
                : Loc.T("Abre a janela de tintura do jogo em cada peça, uma de cada vez. Lá você confirma a cor (a tintura é gasta)."));
        ImGui.SetCursorScreenPos(new Vector2(max.X - pad - uw, by));
        if (DrawFf80MiedingerButton("##dyeUndoAll", undoLbl, new Vector2(uw, bh), false, s))
        {
            _dyeApplyQueue.Clear();
            _dyeApplyTotal = 0;
            foreach (var (_, st) in pending) (st.Pick0, st.Pick1) = (st.Orig0, st.Orig1);
        }
    }

    /// <summary>Shows an item on the 3D stage character (the game's Try On window is not used).</summary>
    private void TryOnOnStage(uint itemId, string itemName, byte stain0 = 0, byte stain1 = 0)
    {
        var slot = _gameData.GetEquipSlotIndex(itemId);
        if (slot < 0)
        {
            ShowToast(Loc.T("Não dá para experimentar este item no palco agora."));
            return;
        }
        if (_inspect != null)
        {
            // While inspecting someone else, the stage displays the game's Examine CharaView (read-only):
            // switch to our own character in Try On mode and apply this piece (+ its dyes) as soon as it loads.
            _pendingTryOnLook = new WardrobeLook
            {
                Name = itemName,
                Pieces = [new WardrobePiece { Slot = slot, ItemId = itemId % 1_000_000, Stain0 = stain0, Stain1 = stain1 }],
            };
            _tryOnReturnInspect = _inspect;
            ExitInspect(keepGameWindow: true);
            EnterTryOnMode();
            return;
        }
        if (!_stageRenderer.TryOnStage(itemId, slot, stain0, stain1))
        {
            ShowToast(Loc.T("Não dá para experimentar este item no palco agora."));
            return;
        }
    }

    private int _castGlamourSlot = -1;
    private bool _openCastGlamourNextFrame;
    private string _castGlamourSearch = string.Empty;
    private List<GlamourCandidate>? _castGlamourCandidates;
    private GlamourCandidate? _castGlamourSelected;
    private uint _castGlamourPreviewedId;
    private const uint GlamourPrismItemId = 21800;

    /// <summary>
    /// Gearlight's own Cast Glamour popup beside the slot: browse your Armoury Chest and Inventory items for that slot,
    /// hover to preview live on the 3D stage, and apply via Glamourer or open the game's Cast Glamour to spend a Prism.
    /// </summary>
    private void DrawCastGlamourPopup(GearSlotInfo slot, GearsetInfo gearset, float uiScale, Vector2 capMin, Vector2 capMax, bool isLeftSide)
    {
        if (_openCastGlamourNextFrame && _castGlamourSlot == slot.SlotIndex)
        {
            _openCastGlamourNextFrame = false;
            ImGui.OpenPopup("##CastGlamourPopup");
        }
        if (_castGlamourSlot != slot.SlotIndex) return;

        var s = Math.Clamp(uiScale * 0.68f, 0.96f, 1.08f);
        var winMin = ImGui.GetWindowPos();
        var winMax = winMin + ImGui.GetWindowSize();
        var w = MathF.Round(390f * s);
        var h = MathF.Min(MathF.Round(410f * s), winMax.Y - winMin.Y - 24f * s);
        var margin = MathF.Round(10f * s);
        var x = isLeftSide ? capMax.X + 8f * s - w : capMin.X - 8f * s;
        x = Math.Clamp(x, winMin.X + margin, winMax.X - w - margin);
        var y = Math.Clamp((capMin.Y + capMax.Y) * 0.5f - h * 0.5f, winMin.Y + margin, winMax.Y - h - margin);
        ImGui.SetNextWindowPos(new Vector2(x, y), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new Vector2(w, h), ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 10f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10f, 10f) * s);
        ImGui.PushStyleColor(ImGuiCol.PopupBg, new Vector4(0.035f, 0.042f, 0.062f, 0.96f));
        ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(0.92f, 0.85f, 0.66f, 0.34f));
        if (!ImGui.BeginPopup("##CastGlamourPopup", ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            ImGui.PopStyleColor(2);
            ImGui.PopStyleVar(2);
            if (_castGlamourPreviewedId != 0)
            {
                _stageRenderer.RevertTryOn(slot.SlotIndex);
                _castGlamourPreviewedId = 0;
            }
            _castGlamourSlot = -1;
            _castGlamourCandidates = null;
            _castGlamourSelected = null;
            return;
        }

        _castGlamourCandidates ??= _gameData.GetGlamourCandidates(slot.SlotIndex, gearset.ClassJobId, slot.ItemId);
        var prisms = _gameData.CountInventoryItem(GlamourPrismItemId);

        // Header: slot on the left (truncated cleanly) + Glamour Prism count on the right
        var dl0 = ImGui.GetWindowDrawList();
        var hp = ImGui.GetCursorScreenPos();
        using (_fonts.MiedingerSmall.Push())
        {
            var th = ImGui.GetTextLineHeight();
            var availHdr = ImGui.GetContentRegionAvail().X;
            var prismText = $"PRISM: {prisms}";
            var ps = ImGui.CalcTextSize(prismText);
            var titleMaxW = MathF.Max(60f, availHdr - ps.X - 22f * s);
            var title = TruncateText($"{Loc.T("APLICAR GLAMOUR")} · {slot.SlotName.ToUpperInvariant()}", titleMaxW, "...");
            StageBackdropRenderer.DrawDiamondFilled(dl0, new Vector2(hp.X + 3.5f * s, hp.Y + th * 0.5f), 2.8f * s, ImGui.ColorConvertFloat4ToU32(ColGold));
            dl0.AddText(new Vector2(MathF.Round(hp.X + 11f * s), MathF.Round(hp.Y)), ImGui.ColorConvertFloat4ToU32(ColGold), title);
            dl0.AddText(new Vector2(MathF.Round(hp.X + availHdr - ps.X), MathF.Round(hp.Y)),
                ImGui.ColorConvertFloat4ToU32(prisms > 0 ? ColTextDim : new Vector4(1f, 0.48f, 0.40f, 1f)), prismText);
            ImGui.Dummy(new Vector2(1f, th + 6f * s));
        }

        ImGui.SetNextItemWidth(-1f);
        if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
        ImGui.InputTextWithHint("##CastGlamSearch", Loc.T("Buscar peça no inventário / Armoury..."), ref _castGlamourSearch, 48);

        var q = _castGlamourSearch.Trim();
        var filtered = q.Length == 0
            ? _castGlamourCandidates
            : _castGlamourCandidates.Where(c => c.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        var footerH = MathF.Round(38f * s);
        uint hoveredId = 0;
        byte hoveredS0 = 0, hoveredS1 = 0;

        ImGui.PushStyleColor(ImGuiCol.ChildBg, ColGlassWell);
        if (ImGui.BeginChild("##CastGlamList", new Vector2(0f, -footerH), false))
        {
            if (filtered.Count == 0)
            {
                ImGui.TextWrapped(Loc.T("Nenhuma peça compatível no inventário ou Armoury Chest para este slot."));
            }
            else
            {
                var dl = ImGui.GetWindowDrawList();
                var rowH = MathF.Round(34f * s);
                var availW = ImGui.GetContentRegionAvail().X;
                foreach (var c in filtered)
                {
                    var pos = ImGui.GetCursorScreenPos();
                    var selected = _castGlamourSelected?.Container == c.Container && _castGlamourSelected?.Slot == c.Slot;
                    if (ImGui.InvisibleButton($"##cg_{c.Container}_{c.Slot}", new Vector2(availW, rowH)))
                    {
                        _castGlamourSelected = c;
                        if (_castGlamourPreviewedId != c.ItemId)
                        {
                            _stageRenderer.TryOnStage(c.ItemId, slot.SlotIndex, c.Stain0, c.Stain1);
                            _castGlamourPreviewedId = c.ItemId;
                        }
                    }
                    var hov = ImGui.IsItemHovered();
                    if (hov)
                    {
                        hoveredId = c.ItemId;
                        hoveredS0 = c.Stain0;
                        hoveredS1 = c.Stain1;
                        ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                    }
                    var max = pos + new Vector2(availW, rowH);
                    if (selected || hov)
                        dl.AddRectFilled(pos, max, ImGui.ColorConvertFloat4ToU32(selected
                            ? new Vector4(0.32f, 0.25f, 0.11f, 0.55f)
                            : new Vector4(0.24f, 0.20f, 0.12f, 0.36f)), 4f * s);
                    if (selected)
                        dl.AddRect(pos, max, ImGui.ColorConvertFloat4ToU32(ColGold with { W = 0.70f }), 4f * s);

                    var rarityCol = GameDataService.GetRarityColor(c.Rarity);
                    var iconSz = rowH - 6f * s;
                    var iMin = pos + new Vector2(4f * s, 3f * s);
                    if (_textureProvider.TryGetIcon(c.IconId, false, false) is { } ic)
                        dl.AddImageRounded(ic.Handle, iMin, iMin + new Vector2(iconSz), Vector2.Zero, Vector2.One, 0xFFFFFFFF, 3f * s, ImDrawFlags.RoundCornersAll);
                    dl.AddRect(iMin, iMin + new Vector2(iconSz), ImGui.ColorConvertFloat4ToU32(rarityCol with { W = 0.7f }), 3f * s);

                    var tx = iMin.X + iconSz + 8f * s;
                    var lineH = ImGui.GetTextLineHeight();
                    var nameY = MathF.Round(pos.Y + rowH * 0.5f - lineH + 1f * s);
                    dl.PushClipRect(new Vector2(tx, pos.Y), max - new Vector2(6f * s, 0f), true);
                    dl.AddText(new Vector2(MathF.Round(tx), nameY), ImGui.ColorConvertFloat4ToU32(hov || selected ? ColGold : rarityCol), c.Name);
                    dl.AddText(new Vector2(MathF.Round(tx), nameY + lineH), ImGui.ColorConvertFloat4ToU32(ColTextDim), $"ILV {c.ItemLevel} · {c.Location}");
                    dl.PopClipRect();
                }
            }
        }
        ImGui.EndChild();
        ImGui.PopStyleColor();

        // Live 3D preview of hovered (or selected) item
        var wantId = hoveredId != 0 ? hoveredId : (_castGlamourSelected?.ItemId ?? 0u);
        var wantS0 = hoveredId != 0 ? hoveredS0 : (_castGlamourSelected?.Stain0 ?? (byte)0);
        var wantS1 = hoveredId != 0 ? hoveredS1 : (_castGlamourSelected?.Stain1 ?? (byte)0);
        if (wantId != _castGlamourPreviewedId)
        {
            if (wantId != 0) _stageRenderer.TryOnStage(wantId, slot.SlotIndex, wantS0, wantS1);
            else _stageRenderer.RevertTryOn(slot.SlotIndex);
            _castGlamourPreviewedId = wantId;
        }

        // Footer actions
        ImGui.Spacing();
        var availFooter = ImGui.GetContentRegionAvail().X;
        var btnH = MathF.Round(24f * s);
        var gap = MathF.Round(6f * s);
        var btnW = MathF.Floor((availFooter - gap) * 0.5f);

        ImGui.BeginDisabled(_castGlamourSelected == null);
        if (DrawFf80MiedingerButton("##cgGlamourer", "Glamourer", new Vector2(btnW, btnH), primaryGold: false, dScale: s)
            && _castGlamourSelected is { } picked)
        {
            _stageRenderer.RevertTryOn(slot.SlotIndex);
            _castGlamourPreviewedId = 0;
            var res = _stageRenderer.ApplyLookWithGlamourer([(slot.SlotIndex, picked.ItemId, picked.Stain0, picked.Stain1)]);
            ShowToast(res < 0
                ? Loc.T("Glamourer não encontrado: instale ou ative o Glamourer para usar isto.")
                : Loc.T("Glamour aplicado via Glamourer: {0}.", picked.Name));
            if (res >= 0) ImGui.CloseCurrentPopup();
        }
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(Loc.T("Aplica visualmente via Glamourer na hora, sem gastar Glamour Prism."));
        ImGui.SameLine(0, gap);

        var canApplyPrism = _castGlamourSelected != null && prisms > 0 && !_gearActions.IsBusy;
        ImGui.BeginDisabled(!canApplyPrism);
        if (DrawFf80MiedingerButton("##cgGame", Loc.T("Aplicar (1 Prism)"), new Vector2(btnW, btnH), primaryGold: canApplyPrism, dScale: s)
            && _castGlamourSelected is { } pickedPrism)
        {
            _stageRenderer.MarkSlotManuallyChanged(slot.SlotIndex);
            if (_gearActions.CastGlamourHeadless(slot.SlotIndex, pickedPrism.ItemId, pickedPrism.IconId, pickedPrism.Name, _gameData.GetCastGlamourMenuLabels()))
            {
                // Keep the 3D preview visible while the prism casts so the weapon doesn't flash back to the old look before the reload.
                _castGlamourPreviewedId = 0;
            }
            else
            {
                _stageRenderer.RevertTryOn(slot.SlotIndex);
                _castGlamourPreviewedId = 0;
                ShowToast(Loc.T("Não foi possível aplicar o glamour agora."));
            }
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(prisms <= 0
                ? Loc.T("Você não tem Glamour Prism no inventário.")
                : _castGlamourSelected == null
                    ? Loc.T("Selecione uma peça na lista acima para aplicar o Glamour.")
                    : Loc.T("Aplica o Glamour de verdade neste equipamento (gasta 1 Glamour Prism)."));

        ImGui.EndPopup();
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar(2);
    }

    private int _equipPickerSlot = -1;
    private float _equipPickerMaxListH = 330f;
    private List<EquipCandidate>? _equipPickerCandidates;

    /// <summary>
    /// "Swap this piece" popup: every piece from the inventory / Armoury Chest that fits the slot, highest item level
    /// first, with the item level difference to the worn piece, where it is, and a BiS mark. Clicking equips it.
    /// </summary>
    private void DrawEquipPicker(GearSlotInfo slot, GearsetInfo gearset, SlotBisComparison? bisComp, float uiScale,
        Vector2 capMin, Vector2 capMax, bool isLeftSide)
    {
        var s = Math.Clamp(uiScale * 0.68f, 0.96f, 1.08f);
        // Open beside the slot, towards the character, and always inside the plugin window (the list scrolls when
        // there isn't room for every piece).
        var winMin = ImGui.GetWindowPos();
        var winMax = winMin + ImGui.GetWindowSize();
        var w = MathF.Round(380f * s);
        var margin = MathF.Round(10f * s);
        var maxH = MathF.Max(160f * s, winMax.Y - winMin.Y - margin * 2f);
        var count = _equipPickerCandidates?.Count ?? 6;
        var estH = MathF.Min(maxH, 120f * s + MathF.Max(1, count) * 50f * s);
        var x = isLeftSide ? capMax.X + 14f * s : capMin.X - w - 14f * s;
        x = Math.Clamp(x, winMin.X + margin, winMax.X - w - margin);
        var y = Math.Clamp(capMin.Y - 8f * s, winMin.Y + margin, winMax.Y - estH - margin);
        _equipPickerMaxListH = MathF.Max(60f * s, estH - 120f * s);
        ImGui.SetNextWindowPos(new Vector2(x, y), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new Vector2(w, 0f), ImGuiCond.Always);
        ImGui.SetNextWindowSizeConstraints(Vector2.Zero, new Vector2(w, maxH));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 10f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10f, 10f) * s);
        ImGui.PushStyleColor(ImGuiCol.PopupBg, new Vector4(0.035f, 0.042f, 0.062f, 0.96f));
        ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(0.92f, 0.85f, 0.66f, 0.34f));
        if (!ImGui.BeginPopup("##EquipPicker"))
        {
            ImGui.PopStyleColor(2);
            ImGui.PopStyleVar(2);
            if (_equipPickerSlot == slot.SlotIndex) _equipPickerSlot = -1;
            return;
        }

        _equipPickerCandidates ??= _gameData.GetEquipCandidates(slot.SlotIndex, gearset.ClassJobId, gearset.JobLevel);
        var list = _equipPickerCandidates;
        var bisId = bisComp?.ExpectedSlot?.ItemId ?? 0;

        // header: diamond + slot name, then the worn piece as a small "EQUIPPED" card to compare against
        var dl0 = ImGui.GetWindowDrawList();
        var hp = ImGui.GetCursorScreenPos();
        using (_fonts.MiedingerSmall.Push())
        {
            var th = ImGui.GetTextLineHeight();
            StageBackdropRenderer.DrawDiamondFilled(dl0, new Vector2(hp.X + 3.5f * s, hp.Y + th * 0.5f), 2.8f * s, ImGui.ColorConvertFloat4ToU32(ColGold));
            dl0.AddText(new Vector2(MathF.Round(hp.X + 11f * s), MathF.Round(hp.Y)), ImGui.ColorConvertFloat4ToU32(ColGold), slot.SlotName.ToUpperInvariant());
            var hint = Loc.T("ESCOLHA UMA PEÇA");
            var hw = ImGui.CalcTextSize(hint).X;
            dl0.AddText(new Vector2(MathF.Round(hp.X + ImGui.GetContentRegionAvail().X - hw), MathF.Round(hp.Y)), ImGui.ColorConvertFloat4ToU32(ColTextDim), hint);
            ImGui.Dummy(new Vector2(1f, th + 6f * s));
        }
        if (slot.ItemId > 0)
            DrawEquipPickerCard("##eqCur", slot.IconId, slot.IsHq, slot.ItemName, slot.Rarity, slot.ItemLevel, 0, null, slot.Materias,
                _gameData.GetMateriaSlotCount(slot.ItemId), slot.ItemId == bisId, current: true, s);
        var lp = ImGui.GetCursorScreenPos();
        var lw = ImGui.GetContentRegionAvail().X;
        dl0.AddLine(new Vector2(lp.X, lp.Y + 3f * s), new Vector2(lp.X + lw * 0.6f, lp.Y + 3f * s), ImGui.ColorConvertFloat4ToU32(ColGold with { W = 0.45f }), 1f);
        dl0.AddLine(new Vector2(lp.X + lw * 0.6f, lp.Y + 3f * s), new Vector2(lp.X + lw, lp.Y + 3f * s), ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0.10f)), 1f);
        ImGui.Dummy(new Vector2(1f, 8f * s));

        if (list.Count == 0)
        {
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + 340f * s);
            ImGui.TextColored(ColTextDim, Loc.T("Nenhuma outra peça para este slot no inventário ou no Armoury Chest."));
            ImGui.PopTextWrapPos();
        }
        else
        {
            // EndChild must follow BeginChild even when it returns false (ImGui asserts otherwise)
            if (ImGui.BeginChild("##EquipPickerList", new Vector2(0, MathF.Min(list.Count * 50f * s, _equipPickerMaxListH)), false))
            {
                foreach (var c in list)
                {
                    if (DrawEquipPickerCard($"##eq_{c.Container}_{c.Slot}", c.IconId, c.IsHq, c.Name, c.Rarity, c.ItemLevel,
                            (int)c.ItemLevel - (int)slot.ItemLevel, c.Location, c.Materias, c.SafeSlots, c.ItemId == bisId, current: false, s))
                    {
                        _stageRenderer.MarkSlotManuallyChanged(slot.SlotIndex);
                        _gearActions.EquipItem(c.Container, c.Slot, slot.SlotIndex);
                        _equipPickerSlot = -1;
                        ImGui.CloseCurrentPopup();
                    }
                    else if (_lastPickerCardHovered)
                    {
                        DrawEquipDeltaTooltip(slot, c, gearset);
                    }
                }
            }
            ImGui.EndChild();
        }
        ImGui.EndPopup();
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar(2);
    }

    private bool _lastPickerCardHovered;

    /// <summary>Base stats + melded materia of a piece, summed per stat (materia caps ignored).</summary>
    private Dictionary<string, (int Value, uint Id)> PieceStatTotals(uint itemId, bool hq, IEnumerable<MateriaInfo> materias)
    {
        var d = new Dictionary<string, (int Value, uint Id)>();
        foreach (var st in _gameData.GetItemStats(itemId, hq))
            d[st.Name] = (d.GetValueOrDefault(st.Name).Value + st.Value, st.Id);
        foreach (var m in materias)
        {
            if (string.IsNullOrWhiteSpace(m.StatName) || m.Value == 0) continue;
            var cur = d.GetValueOrDefault(m.StatName);
            d[m.StatName] = (cur.Value + m.Value, cur.Id != 0 ? cur.Id : m.BaseParamId);
        }
        return d;
    }

    /// <summary>
    /// Hovering a candidate in the swap picker: what changes against the worn piece — item level, each stat (base +
    /// materia) and, when skill/spell speed moves, the GCD it gives at the current level.
    /// </summary>
    private void DrawEquipDeltaTooltip(GearSlotInfo slot, EquipCandidate c, GearsetInfo gearset)
    {
        var cur = slot.ItemId > 0 ? PieceStatTotals(slot.ItemId, slot.IsHq, slot.Materias) : new();
        var next = PieceStatTotals(c.ItemId, c.IsHq, c.Materias);
        var rows = cur.Keys.Union(next.Keys)
            .Select(k => (Name: k, Id: next.GetValueOrDefault(k).Id != 0 ? next.GetValueOrDefault(k).Id : cur.GetValueOrDefault(k).Id,
                          Delta: next.GetValueOrDefault(k).Value - cur.GetValueOrDefault(k).Value))
            .Where(r => r.Delta != 0)
            .OrderBy(r => StatOrder(r.Id))
            .ToList();
        var ilvDiff = (int)c.ItemLevel - (int)slot.ItemLevel;

        var up = new Vector4(0.50f, 0.92f, 0.56f, 1f);
        var down = new Vector4(1f, 0.52f, 0.46f, 1f);
        ImGui.BeginTooltip();
        ImGui.TextColored(ColGold, c.Name);
        if (slot.ItemId > 0)
            ImGui.TextColored(ColTextDim, Loc.T("Comparado com: {0}", slot.ItemName));
        ImGui.Separator();
        if (ilvDiff != 0)
            ImGui.TextColored(ilvDiff > 0 ? up : down, $"{(ilvDiff > 0 ? "+" : "")}{ilvDiff}  {Loc.T("Item Level")}");
        if (rows.Count == 0)
            ImGui.TextColored(ColTextDim, Loc.T("Mesmos atributos."));
        foreach (var r in rows)
            ImGui.TextColored(r.Delta > 0 ? up : down, $"{(r.Delta > 0 ? "+" : "")}{r.Delta}  {r.Name}");

        // GCD: only meaningful for the character's current job and live stats
        if (_currentStats is { } st && gearset.ClassJobId == GetCurrentClassJobFast())
        {
            foreach (var (id, total) in new[] { (45u, st.SkillSpeed), (46u, st.SpellSpeed) })
            {
                var r = rows.FirstOrDefault(x => x.Id == id);
                if (r.Delta == 0) continue;
                var before = StatMath.Gcd(total, st.Level).Text;
                var after = StatMath.Gcd(total + r.Delta, st.Level).Text;
                if (before != after)
                    ImGui.TextColored(r.Delta > 0 ? up : down, Loc.T("GCD: {0} → {1}", before, after));
            }
        }
        if (c.Materias.Count > 0 || slot.Materias.Count > 0)
            ImGui.TextColored(ColTextDim, Loc.T("Inclui as matérias engastadas."));
        ImGui.EndTooltip();
    }

    /// <summary>Main stats first, then the substats in the character panel's order.</summary>
    private static int StatOrder(uint baseParamId) => baseParamId switch
    {
        1 => 0, 2 => 1, 3 => 2, 4 => 3, 5 => 4,          // STR DEX VIT INT MND
        27 => 10, 22 => 11, 44 => 12, 45 => 13, 46 => 14, 19 => 15, 6 => 16, // CRT DH DET SKS SPS TEN PIE
        _ => 50 + (int)baseParamId,
    };

    /// <summary>
    /// One glass card of the swap picker: rarity accent + framed icon, name, item level with a ▲/▼ difference badge,
    /// a location chip, materia diamonds and a BIS badge. Returns true when clicked (never for the worn piece).
    /// </summary>
    private bool DrawEquipPickerCard(string id, uint iconId, bool hq, string name, byte rarity, uint ilvl, int diff, string? location,
        List<MateriaInfo> materias, int safeSlots, bool isBis, bool current, float s)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var w = ImGui.GetContentRegionAvail().X;
        var h = MathF.Round(46f * s);
        var max = pos + new Vector2(w, h);
        var clicked = ImGui.InvisibleButton(id, new Vector2(w, h)) && !current;
        var hov = ImGui.IsItemHovered() && !current;
        _lastPickerCardHovered = hov;
        ImGui.Dummy(new Vector2(1f, 4f * s));
        var rarityCol = GameDataService.GetRarityColor(rarity);

        dl.AddRectFilled(pos, max, ImGui.ColorConvertFloat4ToU32(current ? new Vector4(0.10f, 0.12f, 0.18f, 0.70f)
            : hov ? new Vector4(0.30f, 0.24f, 0.12f, 0.45f) : new Vector4(0.08f, 0.10f, 0.15f, 0.55f)), 6f * s);
        dl.AddRect(pos, max, ImGui.ColorConvertFloat4ToU32(hov ? ColGold : current ? ColGold with { W = 0.30f } : new Vector4(1f, 1f, 1f, 0.08f)),
            6f * s, ImDrawFlags.None, hov ? 1.4f : 1f);
        dl.AddRectFilled(new Vector2(pos.X, pos.Y + 7f * s), new Vector2(pos.X + 3f * s, max.Y - 7f * s), ImGui.ColorConvertFloat4ToU32(rarityCol), 1.5f * s);

        var iconSz = h - 10f * s;
        var iMin = new Vector2(pos.X + 9f * s, pos.Y + 5f * s);
        dl.AddRectFilled(iMin - new Vector2(2f * s), iMin + new Vector2(iconSz + 2f * s), ImGui.ColorConvertFloat4ToU32(rarityCol with { W = 0.20f }), 5f * s);
        if (_textureProvider.TryGetIcon(iconId, hq, true) is { } icon)
            dl.AddImageRounded(icon.Handle, iMin, iMin + new Vector2(iconSz), Vector2.Zero, Vector2.One, 0xFFFFFFFF, 4f * s, ImDrawFlags.RoundCornersAll);
        dl.AddRect(iMin, iMin + new Vector2(iconSz), ImGui.ColorConvertFloat4ToU32(rarityCol with { W = 0.85f }), 4f * s);

        var tx = iMin.X + iconSz + 10f * s;
        var right = max.X - 8f * s;
        float badgeW = 0f;
        float locationX = tx, locationY = max.Y;
        using (_fonts.MiedingerSmall.Push())
        {
            var lineH = ImGui.GetTextLineHeight();
            // top right: EQUIPPED / BIS badge
            var badge = current ? Loc.T("EQUIPADO") : isBis ? "BIS" : null;
            if (badge != null)
            {
                var bs = ImGui.CalcTextSize(badge);
                var bMin = new Vector2(MathF.Round(right - bs.X - 12f * s), MathF.Round(pos.Y + 5f * s));
                var bMax = bMin + new Vector2(bs.X + 12f * s, bs.Y + 2f * s);
                var bcol = isBis ? ColGold : ColIvory;
                dl.AddRectFilled(bMin, bMax, ImGui.ColorConvertFloat4ToU32(isBis ? new Vector4(0.36f, 0.27f, 0.08f, 0.85f) : new Vector4(0.15f, 0.17f, 0.22f, 0.85f)), 4f * s);
                dl.AddRect(bMin, bMax, ImGui.ColorConvertFloat4ToU32(bcol with { W = 0.6f }), 4f * s);
                dl.AddText(new Vector2(bMin.X + 6f * s, bMin.Y + 1f * s), ImGui.ColorConvertFloat4ToU32(bcol), badge);
                badgeW = bMax.X - bMin.X + 6f * s;
            }

            // bottom row: ilvl, ▲/▼ diff badge, location chip
            var by = MathF.Round(max.Y - lineH - 5f * s);
            var ilvTxt = $"ILV {ilvl}";
            dl.AddText(new Vector2(MathF.Round(tx), by), ImGui.ColorConvertFloat4ToU32(ColIvory), ilvTxt);
            var x = tx + ImGui.CalcTextSize(ilvTxt).X + 8f * s;
            if (diff != 0)
            {
                var up = diff > 0;
                var col = up ? new Vector4(0.50f, 0.92f, 0.56f, 1f) : new Vector4(1f, 0.52f, 0.46f, 1f);
                var dt = up ? $"+{diff}" : $"{diff}";
                var ds = ImGui.CalcTextSize(dt);
                var tri = 4f * s;
                var dMin = new Vector2(MathF.Round(x), by - 1f);
                var dMax = dMin + new Vector2(ds.X + tri * 2f + 12f * s, ds.Y + 2f);
                dl.AddRectFilled(dMin, dMax, ImGui.ColorConvertFloat4ToU32(col with { W = 0.16f }), (dMax.Y - dMin.Y) * 0.5f);
                var tc = new Vector2(dMin.X + 6f * s + tri, (dMin.Y + dMax.Y) * 0.5f);
                if (up) dl.AddTriangleFilled(tc + new Vector2(0, -tri), tc + new Vector2(tri, tri * 0.7f), tc + new Vector2(-tri, tri * 0.7f), ImGui.ColorConvertFloat4ToU32(col));
                else dl.AddTriangleFilled(tc + new Vector2(-tri, -tri * 0.7f), tc + new Vector2(tri, -tri * 0.7f), tc + new Vector2(0, tri), ImGui.ColorConvertFloat4ToU32(col));
                dl.AddText(new Vector2(tc.X + tri + 4f * s, dMin.Y + 1f), ImGui.ColorConvertFloat4ToU32(col), dt);
                x = dMax.X + 8f * s;
            }
            locationX = x;
            locationY = by;
        }
        if (location != null)
        {
            // small and quiet, in the regular font, ending before the materia diamonds
            var room = right - Math.Max(safeSlots, materias.Count) * 9f * s - 8f * s - locationX;
            if (room > 30f * s)
                AddTextFit(dl, new Vector2(MathF.Round(locationX), MathF.Round(locationY + 1f)), ImGui.ColorConvertFloat4ToU32(ColTextDim), location, room);
        }

        // name (rarity colour), then materia diamonds at the right of the bottom row
        var nameMax = right - badgeW - tx;
        AddTextFit(dl, new Vector2(MathF.Round(tx), MathF.Round(pos.Y + 5f * s)), ImGui.ColorConvertFloat4ToU32(rarityCol), name, nameMax);
        var total = Math.Max(safeSlots, materias.Count);
        var r = 3.2f * s;
        var step = 9f * s;
        var mx = right - (total - 1) * step;
        var my = MathF.Round(max.Y - 11f * s);
        for (var i = 0; i < total; i++)
        {
            var c = new Vector2(MathF.Round(mx + i * step), my);
            if (i < materias.Count)
            {
                StageBackdropRenderer.DrawDiamondFilled(dl, c, r + 1f, ImGui.ColorConvertFloat4ToU32(new Vector4(0f, 0f, 0f, 0.6f)));
                StageBackdropRenderer.DrawDiamondFilled(dl, c, r, ImGui.ColorConvertFloat4ToU32(MateriaColor(materias[i].StatName)));
            }
            else
                dl.AddQuad(c + new Vector2(0, -r), c + new Vector2(r, 0), c + new Vector2(0, r), c + new Vector2(-r, 0), ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0.45f)), 1f);
        }

        if (hov)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            if (materias.Count > 0)
                ImGui.SetTooltip(string.Join("\n", materias.Select(m => $"{m.StatName} +{m.Value}")));
        }
        return clicked;
    }

    private void DrawGearSlotTooltip(GearSlotInfo slot, bool isEquipped, SlotBisComparison? bisComp)
    {
        var rarityCol = GameDataService.GetRarityColor(slot.Rarity);
        using (_fonts.AxisBody.Push())
        {
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(6f, 4f));
            ImGui.BeginTooltip();
            ImGui.TextColored(rarityCol, slot.IsHq ? $"{slot.ItemName} (HQ)" : slot.ItemName);
        ImGui.TextColored(ColTextDim, $"{slot.SlotName}  •  Item Level {slot.ItemLevel}");

        if (slot.IsMissing)
            ImGui.TextColored(new Vector4(1f, 0.35f, 0.35f, 1f), Loc.T("Item ausente no inventário/Armory Chest"));
        if (!string.IsNullOrEmpty(slot.GlamourName))
            ImGui.TextColored(ColGlamour, $"Glamour: {slot.GlamourName}");
        if (!string.IsNullOrEmpty(slot.Stain0Name) || !string.IsNullOrEmpty(slot.Stain1Name))
        {
            var dyes = string.Join(" / ", new[] { slot.Stain0Name, slot.Stain1Name }.Where(x => !string.IsNullOrEmpty(x)));
            ImGui.TextColored(ColGold, Loc.T("Tinturas: {0}", dyes));
        }

        if (slot.BaseStats.Count > 0)
        {
            ImGui.Separator();
            foreach (var st in slot.BaseStats)
                ImGui.TextUnformatted($"{st.Name}: +{st.Value}");
        }

        if (slot.Materias.Count > 0)
        {
            ImGui.Separator();
            ImGui.TextColored(ColGold, Loc.T("Matérias Equipadas:"));
            foreach (var mat in slot.Materias)
            {
                var mc = mat.IsOvermeld ? new Vector4(1.0f, 0.45f, 0.45f, 1.0f) : new Vector4(0.45f, 0.95f, 0.62f, 1.0f);
                ImGui.TextColored(mc, $"• {mat.StatName} +{mat.Value} ({mat.Name})");
            }
        }

        if (bisComp?.ExpectedSlot != null)
        {
            ImGui.Separator();
            ImGui.TextColored(ColGold, Loc.T("Referência BiS (The Balance / XivGear):"));
            if (bisComp.Status == BisMatchStatus.ItemAndMeldsBis)
                ImGui.TextColored(new Vector4(0.35f, 0.96f, 0.56f, 1f), Loc.T("Peça BiS com matérias ideais!"));
            else if (bisComp.Status == BisMatchStatus.ItemBisMeldsDiffer)
                ImGui.TextColored(new Vector4(1.0f, 0.84f, 0.36f, 1f), Loc.T("Peça BiS! Ajuste recomendado nas matérias:"));
            else
                ImGui.TextColored(new Vector4(1.0f, 0.58f, 0.48f, 1f), Loc.T("BiS Ideal: {0} (i{1})", bisComp.ExpectedSlot.ItemName, bisComp.ExpectedSlot.ItemLevel));

            if (bisComp.MeldChecklist.Count > 0 && bisComp.Status != BisMatchStatus.ItemAndMeldsBis)
            {
                foreach (var (mat, hasIt) in bisComp.MeldChecklist)
                {
                    var col = hasIt ? new Vector4(0.42f, 0.92f, 0.58f, 1f) : new Vector4(0.95f, 0.76f, 0.38f, 1f);
                    ImGui.TextColored(col, $"  {(hasIt ? "[OK]" : Loc.T("[MELD]"))} {mat.ShortStat} ({mat.Name})");
                }
            }
        }

        if (isEquipped && (slot.Condition > 0 || slot.Spiritbond > 0))
        {
            ImGui.Separator();
            if (slot.Condition > 0)
            {
                var condPct = Math.Min(199, slot.Condition / 300);
                ImGui.TextColored(condPct < 25 ? new Vector4(1f, 0.40f, 0.35f, 1f) : ColTextDim, Loc.T("Durabilidade: {0}%", condPct));
            }
            var sbPct = Math.Min(100, slot.Spiritbond / 100);
            if (slot.Spiritbond >= 10000)
                ImGui.TextColored(new Vector4(1f, 0.92f, 0.48f, 1f), Loc.T("Spiritbond: 100% — Pronto para Extrair Matéria!"));
            else if (sbPct > 0)
                ImGui.TextColored(ColTextDim, $"Spiritbond: {sbPct}%");
        }

        DrawMarketPriceLine(slot.GlamourId != 0 ? slot.GlamourId : slot.ItemId);

        ImGui.Spacing();
        if (isEquipped && _inspect == null)
            ImGui.TextColored(new Vector4(0.55f, 0.60f, 0.68f, 0.9f), Loc.T("Clique: trocar por outra peça do inventário"));
        ImGui.TextColored(new Vector4(0.55f, 0.60f, 0.68f, 0.9f), Loc.T("Clique direito: Menu de ações do item"));
        ImGui.EndTooltip();
        ImGui.PopStyleVar();
        }
    }


    /// <summary>Small 5-point star used by the Recommended Gear button.</summary>
    private static void DrawStarGlyph(ImDrawListPtr dl, Vector2 c, float r, uint col)
    {
        var pts = new Vector2[10];
        for (var i = 0; i < 10; i++)
        {
            var a = -MathF.PI / 2f + i * MathF.PI / 5f;
            var rr = i % 2 == 0 ? r : r * 0.45f;
            pts[i] = c + new Vector2(MathF.Cos(a), MathF.Sin(a)) * rr;
        }
        // concave fill = triangle fan from the center (each outer point with its two neighbouring inner points)
        for (var i = 0; i < 10; i += 2)
        {
            dl.AddTriangleFilled(c, pts[(i + 9) % 10], pts[i], col);
            dl.AddTriangleFilled(c, pts[i], pts[(i + 1) % 10], col);
        }
    }
}
