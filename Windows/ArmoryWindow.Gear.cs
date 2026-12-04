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
    private void EquipAndSelect(GearsetInfo gs)
    {
        if (_gameData.EquipGearset(gs.Id, gs.GlamourPlateLink))
        {
            // job switched: close the menus so the new job is shown on a clean stage
            _jobsOpen = false;
            _activeDrawer = OverlayDrawer.None;
            _classOverviewOpen = false;
            _selectedGearsetId = gs.Id;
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
        // this menu, i.e. over the character
        var dyeShown = slot.GlamourId != 0 ? slot.GlamourId : slot.ItemId;
        if (_gameData.GetItemDyeCount(dyeShown) > 0 && ImGui.MenuItem(Loc.T("Pré-visualizar tintura")))
        {
            _gearDyeSlot = slot.SlotIndex;
            _gearDyeEquipped = isEquipped;
            _openGearDyeNextFrame = true;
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

        if (!isEquipped && selectedGearset != null && _inspect == null)
        {
            ImGui.Separator();
            if (ImGui.MenuItem(Loc.T("Equipar Gearset '{0}'", selectedGearset.Name)))
                EquipAndSelect(selectedGearset);
        }
    }

    // Dye preview is temporary: what's picked shows only while the menu is open; closing it restores the real dyes.
    private readonly Dictionary<int, DyePreviewState> _dyePreview = new();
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
        if (_openGearDyeNextFrame && _gearDyeSlot == slot.SlotIndex)
        {
            _openGearDyeNextFrame = false;
            ImGui.OpenPopup("##GearDyePopup");
        }
        if (_gearDyeSlot != slot.SlotIndex) return;

        var winMin = ImGui.GetWindowPos();
        var winMax = winMin + ImGui.GetWindowSize();
        var margin = 10f;
        var estW = MathF.Round(340f * ImGuiHelpers.GlobalScale);
        var estH = MathF.Round(330f * ImGuiHelpers.GlobalScale);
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
            _dyePreview[slot.SlotIndex] = st = new DyePreviewState(shown, slot.Stain0Id, slot.Stain1Id);

        if (channels >= 2)
        {
            DrawUnderlineTabs("dyeChannel", [Loc.T("Canal 1"), Loc.T("Canal 2")], ref _dyeChannel, Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        }
        else _dyeChannel = 0;

        (byte, byte)? hover = null;
        (byte, byte) With(byte id) => _dyeChannel == 0 ? (id, st.Pick1) : (st.Pick0, id);

        // Every dye at once (the user prefers seeing them all), kept compact: small swatches, up to 18 per row,
        // each shade group starting on its own row.
        var sw = MathF.Round(15f * ImGuiHelpers.GlobalScale);
        const int perRow = 18;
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
            if (ImGui.IsItemHovered()) hover = With(stain.Id);
            col++;
        }
        ImGui.PopStyleVar();
        var hoverName = hover is { } hv ? palette.FirstOrDefault(x => x.Id == (_dyeChannel == 0 ? hv.Item1 : hv.Item2))?.Name : null;
        var pickName = palette.FirstOrDefault(x => x.Id == (_dyeChannel == 0 ? st.Pick0 : st.Pick1))?.Name;
        ImGui.TextColored(ColGoldMuted, hoverName ?? pickName ?? Loc.T("Sem tintura"));

        ImGui.Separator();
        if (ImGui.Selectable(Loc.T("Sem tintura"), false, ImGuiSelectableFlags.DontClosePopups))
            (st.Pick0, st.Pick1) = With(0);
        if (ImGui.IsItemHovered()) hover = With(0);
        if (ImGui.Selectable(Loc.T("Tintura original"), false, ImGuiSelectableFlags.DontClosePopups))
            (st.Pick0, st.Pick1) = (st.Orig0, st.Orig1);
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + gridW);
        ImGui.TextColored(ColTextDim, Loc.T("Só uma prévia: ao fechar o menu, a peça volta à tintura original."));
        ImGui.PopTextWrapPos();

        // Real dyeing goes through the game's own dye window (it spends the dye and the server confirms it).
        if (isEquipped && (st.Pick0, st.Pick1) != (st.Orig0, st.Orig1))
        {
            ImGui.Separator();
            var picks = new List<byte>();
            if (st.Pick0 != st.Orig0 && st.Pick0 != 0) picks.Add(st.Pick0);
            if (st.Pick1 != st.Orig1 && st.Pick1 != 0) picks.Add(st.Pick1);
            var names = picks.Select(id => palette.FirstOrDefault(x => x.Id == id)?.Name ?? $"#{id}").ToList();
            var missing = picks.Where(id => _gameData.CountDyeItems(id) == 0)
                .Select(id => palette.FirstOrDefault(x => x.Id == id)?.Name ?? $"#{id}").ToList();

            var label = names.Count > 0 ? Loc.T("Tingir de verdade: {0}...", string.Join(" + ", names)) : Loc.T("Tingir de verdade...");
            if (ImGui.Selectable(label))
            {
                if (_gearActions.OpenDyeWindow(slot.SlotIndex, _gameData.GetDyeMenuLabels()))
                    ShowToast(names.Count > 0
                        ? Loc.T("Na janela do jogo, escolha {0} e confirme.", string.Join(" + ", names))
                        : Loc.T("Na janela do jogo, escolha a tintura e confirme."));
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(Loc.T("Abre a janela de tintura do jogo nesta peça.\nLá você escolhe a tintura e confirma (a tintura é gasta)."));
            if (missing.Count > 0)
                ImGui.TextColored(new Vector4(1f, 0.6f, 0.45f, 1f), Loc.T("Você não tem: {0}", string.Join(", ", missing)));
        }

        var want = hover ?? (st.Pick0, st.Pick1);
        if (want != (st.Shown0, st.Shown1))
        {
            (st.Shown0, st.Shown1) = want;
            _stageRenderer.PreviewDye(slot.SlotIndex, st.Item, want.Item1, want.Item2);
        }
    }

    /// <summary>Call every frame: once the dye menu is closed, every previewed slot gets its real dyes back.</summary>
    private void RevertDyePreviewWhenClosed()
    {
        if (_dyePreview.Count == 0 || ImGui.GetFrameCount() - _dyeMenuFrame <= 1) return;
        foreach (var (slot, st) in _dyePreview)
            if ((st.Shown0, st.Shown1) != (st.Orig0, st.Orig1))
                _stageRenderer.PreviewDye(slot, st.Item, st.Orig0, st.Orig1);
        _dyePreview.Clear();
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
