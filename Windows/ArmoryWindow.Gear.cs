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

            if (selectedGearset != null && ImGui.MenuItem("Glamour Plates"))
                _activeDrawer = OverlayDrawer.Plates;

            ImGui.Separator();
        }

        DrawDyePreviewMenu(slot, isEquipped);

        // Try On on our own stage (never the game's Try On window). With a glamour, this shows the real item underneath.
        if (ImGui.MenuItem(slot.GlamourId != 0 ? Loc.T("Experimentar no palco (sem glamour)") : Loc.T("Experimentar no palco")))
            TryOnOnStage(slot.ItemId, slot.ItemName);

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

    /// <summary>"Preview dye" submenu: hover a colour to see it on the 3D stage, click to keep it while the menu is
    /// open. Nothing is applied to the real gear: closing the menu puts the original dyes back.</summary>
    private void DrawDyePreviewMenu(GearSlotInfo slot, bool isEquipped)
    {
        var shown = slot.GlamourId != 0 ? slot.GlamourId : slot.ItemId;
        var channels = _gameData.GetItemDyeCount(shown);
        if (channels == 0) return;
        if (!ImGui.BeginMenu(Loc.T("Pré-visualizar tintura")))
            return;
        _dyeMenuFrame = ImGui.GetFrameCount();

        if (!_dyePreview.TryGetValue(slot.SlotIndex, out var st))
            _dyePreview[slot.SlotIndex] = st = new DyePreviewState(shown, slot.Stain0Id, slot.Stain1Id);

        if (channels >= 2)
        {
            ImGui.RadioButton(Loc.T("Canal 1"), ref _dyeChannel, 0);
            ImGui.SameLine();
            ImGui.RadioButton(Loc.T("Canal 2"), ref _dyeChannel, 1);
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
        ImGui.EndMenu();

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
    private void TryOnOnStage(uint itemId, string itemName)
    {
        var slot = _gameData.GetEquipSlotIndex(itemId);
        if (slot < 0 || !_stageRenderer.TryOnStage(itemId, slot))
        {
            ShowToast(Loc.T("Não dá para experimentar este item no palco agora."));
            return;
        }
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
                    ImGui.TextColored(col, $"  {(hasIt ? "[OK]" : "[MELD]")} {mat.ShortStat} ({mat.Name})");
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
