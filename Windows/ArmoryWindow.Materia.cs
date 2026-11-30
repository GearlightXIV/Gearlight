using Gearlight.Localization;
using System.Numerics;
using Gearlight.Rendering;
using Gearlight.Services;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;

namespace Gearlight.Windows;

/// <summary>Drawers Matérias / Extração / Reparo.</summary>
public sealed partial class ArmoryWindow
{
    private void DrawMeldDrawer(GearsetInfo? selectedGearset, float dScale)
    {
        DrawFf80DrawerHeader("MELD", dScale, Loc.T("Fechar"), () => _activeDrawer = OverlayDrawer.None);

        if (_gearActions.IsBusy)
        {
            DrawFf80BusyBanner(_gearActions.BusyStatusText, dScale);
        }

        var liveSlots = _gameData.ReadLiveEquippedSlots();
        var dl = ImGui.GetWindowDrawList();
        var availW = ImGui.GetContentRegionAvail().X;

        // 1. 6x2 equipped gear slot icon selector
        var gap = MathF.Round(4f * dScale);
        var cellSize = MathF.Floor((availW - gap * 5f) / 6f);
        var cellH = MathF.Round(cellSize * 0.78f);
        cellH = Math.Clamp(cellH, MathF.Round(28f * dScale), MathF.Round(38f * dScale));

        void DrawSlotRow((int SlotIdx, string Label)[] rowDefs)
        {
            for (var i = 0; i < rowDefs.Length; i++)
            {
                if (i > 0) ImGui.SameLine(0, gap);
                var sIdx = rowDefs[i].SlotIdx;
                var slot = liveSlots.FirstOrDefault(s => s.SlotIndex == sIdx);
                var pos = ImGui.GetCursorScreenPos();
                var max = pos + new Vector2(cellSize, cellH);

                var clicked = ImGui.InvisibleButton($"##meldPick_{sIdx}", new Vector2(cellSize, cellH));
                var hov = ImGui.IsItemHovered();
                if (clicked && slot != null && slot.ItemId > 0)
                    _meldSelectedSlot = sIdx;

                var isSel = _meldSelectedSlot == sIdx;
                var rarityCol = slot != null && slot.ItemId > 0 ? GameDataService.GetRarityColor(slot.Rarity) : ColBorder;
                var bg = isSel ? ColBgCardSelected : hov ? ColBgCardHover : ColBgCard;
                dl.AddRectFilled(pos, max, ImGui.ColorConvertFloat4ToU32(bg), 5f);
                dl.AddRect(pos, max, ImGui.ColorConvertFloat4ToU32(isSel ? ColGold : hov ? ColGlassHairlineGold : rarityCol),
                    5f, ImDrawFlags.None, isSel ? 1.4f : 0.9f);

                if (slot != null && slot.IconId > 0)
                {
                    var iconSz = MathF.Round(MathF.Min(cellSize, cellH) - 6f * dScale);
                    var iMin = new Vector2(pos.X + (cellSize - iconSz) * 0.5f, pos.Y + (cellH - iconSz) * 0.5f);
                    var wrap = _textureProvider.TryGetIcon(slot.IconId, slot.IsHq, true);
                    if (wrap != null) dl.AddImage(wrap.Handle, iMin, iMin + new Vector2(iconSz, iconSz));
                }

                if (slot != null && slot.Materias.Count > 0)
                {
                    var dotY = max.Y - 3.5f;
                    var dotStart = pos.X + 4f;
                    for (var m = 0; m < slot.Materias.Count; m++)
                    {
                        var mc = slot.Materias[m].IsOvermeld ? new Vector4(0.95f, 0.34f, 0.34f, 1f) : new Vector4(0.32f, 0.92f, 0.56f, 1f);
                        dl.AddCircleFilled(new Vector2(dotStart + m * 5.2f, dotY), 1.8f, ImGui.ColorConvertFloat4ToU32(mc), 8);
                    }
                }

                if (hov && slot != null)
                {
                    ImGui.SetTooltip(slot.ItemId > 0
                        ? Loc.T("{0}\n{1} • i{2} ({3} matérias)", slot.ItemName, slot.SlotName, slot.ItemLevel, slot.Materias.Count)
                        : Loc.T("{0} (Vazio)", slot.SlotName));
                }
            }
        }

        DrawSlotRow(LeftArcSlots);
        DrawSlotRow(RightArcSlots);

        var activeSlot = liveSlots.FirstOrDefault(s => s.SlotIndex == _meldSelectedSlot)
                      ?? liveSlots.FirstOrDefault(s => s.ItemId > 0);
        if (activeSlot == null || activeSlot.ItemId == 0)
        {
            ImGui.TextColored(ColTextDim, Loc.T("Nenhum equipamento válido selecionado."));
            return;
        }
        _meldSelectedSlot = activeSlot.SlotIndex;

        var caps = _gameData.GetSlotMeldCapabilities(activeSlot);
        DrawFf80Hairline(dScale);

        // 2. Selected equipment summary card + slot pips + installed materias + Remove button
        var lineH = ImGui.GetTextLineHeight();
        var sumH = MathF.Max(MathF.Round(48f * dScale), MathF.Round(lineH * 2f + 16f * dScale));
        var sumPos = ImGui.GetCursorScreenPos();
        var sumMax = sumPos + new Vector2(availW, sumH);
        var activeRarity = GameDataService.GetRarityColor(activeSlot.Rarity);
        dl.AddRectFilled(sumPos, sumMax, ImGui.ColorConvertFloat4ToU32(ColBgCardSelected), 7f);
        dl.AddRect(sumPos, sumMax, ImGui.ColorConvertFloat4ToU32(ColGlassHairlineGold), 7f);

        var sumIconSz = MathF.Round(34f * dScale);
        var sIconMin = new Vector2(sumPos.X + MathF.Round(8f * dScale), sumPos.Y + (sumH - sumIconSz) * 0.5f);
        var sWrap = activeSlot.IconId > 0
            ? _textureProvider.TryGetIcon(activeSlot.IconId, activeSlot.IsHq, true)
            : null;
        if (sWrap != null) dl.AddImage(sWrap.Handle, sIconMin, sIconMin + new Vector2(sumIconSz, sumIconSz));
        dl.AddRect(sIconMin, sIconMin + new Vector2(sumIconSz, sumIconSz), ImGui.ColorConvertFloat4ToU32(activeRarity), 4f);

        var tx = sIconMin.X + sumIconSz + MathF.Round(9f * dScale);
        var ilvlStr = $"i{caps.ItemLevel}";
        var ilvlW = ImGui.CalcTextSize(ilvlStr).X;
        dl.AddText(new Vector2(sumMax.X - MathF.Round(8f * dScale) - ilvlW, sumPos.Y + MathF.Round(6f * dScale)),
            ImGui.ColorConvertFloat4ToU32(ColGold), ilvlStr);
        dl.AddText(new Vector2(tx, sumPos.Y + MathF.Round(6f * dScale)), ImGui.ColorConvertFloat4ToU32(activeRarity),
            TruncateText(activeSlot.ItemName, Math.Max(50f, sumMax.X - ilvlW - MathF.Round(16f * dScale) - tx)));

        var capDesc = caps.MaxSlots == 0
            ? Loc.T("Sem slots de matéria")
            : caps.AllowsOvermeld
                ? Loc.T("Slots: {0} seguros + {1} overmeld ({2}/5)", caps.SafeSlots, 5 - caps.SafeSlots, activeSlot.Materias.Count)
                : Loc.T("Slots: {0}/{1} seguros", activeSlot.Materias.Count, caps.SafeSlots);
        dl.AddText(new Vector2(tx, sumMax.Y - lineH - MathF.Round(6f * dScale)), ImGui.ColorConvertFloat4ToU32(ColTextDim), capDesc);
        ImGui.Dummy(new Vector2(availW, sumH));

        // Installed materias + Remover button on last materia
        if (activeSlot.Materias.Count > 0)
        {
            for (var m = 0; m < activeSlot.Materias.Count; m++)
            {
                var mat = activeSlot.Materias[m];
                var isLast = m == activeSlot.Materias.Count - 1;
                var rowH = MathF.Round(lineH + 8f * dScale);
                var rPos = ImGui.GetCursorScreenPos();
                var rMax = rPos + new Vector2(availW, rowH);
                dl.AddRectFilled(rPos, rMax, ImGui.ColorConvertFloat4ToU32(ColBgCard), 5f);
                dl.AddRect(rPos, rMax, ImGui.ColorConvertFloat4ToU32(ColBorder), 5f);

                var dotCol = mat.IsOvermeld ? new Vector4(0.95f, 0.34f, 0.34f, 1f) : new Vector4(0.32f, 0.92f, 0.56f, 1f);
                dl.AddCircleFilled(new Vector2(rPos.X + 10f * dScale, rPos.Y + rowH * 0.5f), 3.4f * dScale,
                    ImGui.ColorConvertFloat4ToU32(dotCol), 10);

                // Remove = compact trash icon (only the last materia can be retrieved), so long names never push it out.
                var remSz = isLast ? rowH - 6f : 0f;
                var matLabel = $"{mat.StatName} +{mat.Value}  ({mat.Name})";
                var matTxtX = rPos.X + 19f * dScale;
                var textW = Math.Max(40f, availW - 26f * dScale - (isLast ? remSz + 6f * dScale : 0f));
                dl.AddText(new Vector2(matTxtX, rPos.Y + (rowH - lineH) * 0.5f), ImGui.ColorConvertFloat4ToU32(ColIvory),
                    TruncateText(matLabel, textW));
                if (ImGui.IsMouseHoveringRect(rPos, new Vector2(matTxtX + textW, rMax.Y)) && ImGui.CalcTextSize(matLabel).X > textW)
                    ImGui.SetTooltip(matLabel);

                if (isLast)
                {
                    var c = new Vector2(rMax.X - 3f - remSz * 0.5f, rPos.Y + rowH * 0.5f);
                    ImGui.SetCursorScreenPos(c - new Vector2(remSz * 0.5f));
                    var clicked = ImGui.InvisibleButton($"##remMat_{activeSlot.SlotIndex}", new Vector2(remSz));
                    var hov = ImGui.IsItemHovered();
                    var busy = _gearActions.IsBusy;
                    var tint = busy ? ColTextDim : hov ? new Vector4(1f, 0.42f, 0.40f, 1f) : ColIvory;
                    dl.AddCircleFilled(c, remSz * 0.5f, ImGui.ColorConvertFloat4ToU32(hov && !busy ? new Vector4(0.45f, 0.10f, 0.10f, 0.55f) : new Vector4(0.08f, 0.09f, 0.13f, 0.75f)), 20);
                    dl.AddCircle(c, remSz * 0.5f, ImGui.ColorConvertFloat4ToU32(tint with { W = 0.55f }), 20, 1f);
                    DrawTrashGlyph(dl, c, remSz * 0.26f, ImGui.ColorConvertFloat4ToU32(tint));
                    if (hov) ImGui.SetTooltip(Loc.T("Remover matéria"));
                    if (clicked && !busy) _gearActions.StartRetrieveMateria(activeSlot.SlotIndex);

                    ImGui.SetCursorScreenPos(new Vector2(rPos.X, rMax.Y));
                    ImGui.Dummy(new Vector2(availW, 1f));
                }
                else
                {
                    ImGui.Dummy(new Vector2(availW, rowH));
                }
            }
        }

        // BiS materia guidance if available
        List<BisMateriaRef>? bisExpectedMelds = null;
        if (selectedGearset != null && _bisService.IsCombatJob(selectedGearset.JobAbbreviation))
        {
            var sheet = _bisService.GetOrStartFetch(selectedGearset.JobAbbreviation);
            var bisSummary = _bisService.CompareGearset(selectedGearset, sheet);
            if (bisSummary != null && bisSummary.BySlot.TryGetValue(activeSlot.SlotIndex, out var comp) && comp.ExpectedSlot?.Materias.Count > 0)
            {
                bisExpectedMelds = comp.ExpectedSlot.Materias;
                var hint = "BiS: " + string.Join("  •  ", bisExpectedMelds.Select(m => m.ShortStat));
                ImGui.TextColored(ColGold, TruncateText(hint, availW));
            }
        }

        DrawFf80SectionDivider(Loc.T("MATÉRIAS NA BOLSA"), dScale);

        if (!caps.CanMeldMore)
        {
            ImGui.TextColored(ColTextDim, caps.MaxSlots == 0
                ? Loc.T("Esta peça não aceita matérias.")
                : Loc.T("Todos os slots desta peça já estão preenchidos."));
            return;
        }

        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##MeldSearch", Loc.T("Filtrar matérias por nome ou status..."), ref _meldSearch, 48);

        var invMaterias = _gameData.GetInventoryMaterias();
        var eligible = invMaterias
            .Where(m => m.RequiredItemLevel <= caps.ItemLevel)
            .Where(m => string.IsNullOrWhiteSpace(_meldSearch)
                     || m.Name.Contains(_meldSearch, StringComparison.OrdinalIgnoreCase)
                     || m.StatName.Contains(_meldSearch, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var isOvermeldNext = activeSlot.Materias.Count >= caps.SafeSlots;
        var isDeepOvermeld = activeSlot.Materias.Count > caps.SafeSlots;

        if (ImGui.BeginChild("##MeldBagScroll", Vector2.Zero, false))
        {
            if (eligible.Count == 0)
            {
                ImGui.TextColored(ColTextDim, Loc.T("Nenhuma matéria compatível encontrada na bolsa."));
            }
            else
            {
                var cDl = ImGui.GetWindowDrawList();
                var cW = ImGui.GetContentRegionAvail().X;
                foreach (var mat in eligible)
                {
                    var cardH = MathF.Max(MathF.Round(42f * dScale), MathF.Round(lineH * 2f + 10f * dScale));
                    var pos = ImGui.GetCursorScreenPos();
                    var max = pos + new Vector2(cW, cardH);

                    var blockedDeepOvermeld = isDeepOvermeld && mat.IsOvermeldRestricted;
                    var isBisRec = bisExpectedMelds != null && bisExpectedMelds.Any(b =>
                        b.ItemId == mat.ItemId || b.Name.Equals(mat.Name, StringComparison.OrdinalIgnoreCase));

                    var cBorder = isBisRec ? new Vector4(ColGold.X, ColGold.Y, ColGold.Z, 0.65f) : ColBorder;
                    cDl.AddRectFilled(pos, max, ImGui.ColorConvertFloat4ToU32(isBisRec ? new Vector4(0.24f, 0.19f, 0.09f, 0.34f) : ColBgCard), 6f);
                    cDl.AddRect(pos, max, ImGui.ColorConvertFloat4ToU32(cBorder), 6f);

                    var mIconSz = MathF.Round(28f * dScale);
                    var mIconMin = new Vector2(pos.X + MathF.Round(7f * dScale), pos.Y + (cardH - mIconSz) * 0.5f);
                    var mWrap = mat.IconId > 0
                        ? _textureProvider.TryGetIcon(mat.IconId, false, true)
                        : null;
                    if (mWrap != null) cDl.AddImage(mWrap.Handle, mIconMin, mIconMin + new Vector2(mIconSz, mIconSz));

                    var btnW = MathF.Round(72f * dScale);
                    var btnH = MathF.Round(24f * dScale);
                    var mTxtX = mIconMin.X + mIconSz + MathF.Round(8f * dScale);
                    var maxTxtW = Math.Max(40f, max.X - btnW - 14f * dScale - mTxtX);

                    var topColor = blockedDeepOvermeld ? ColTextDim : isBisRec ? ColGold : ColIvory;
                    cDl.AddText(new Vector2(mTxtX, pos.Y + MathF.Round(4f * dScale)),
                        ImGui.ColorConvertFloat4ToU32(topColor), TruncateText(mat.Name, maxTxtW));

                    var tagExtra = blockedDeepOvermeld ? Loc.T(" • Só 1º Overmeld") : isBisRec ? " • BiS" : "";
                    cDl.AddText(new Vector2(mTxtX, max.Y - lineH - MathF.Round(4f * dScale)),
                        ImGui.ColorConvertFloat4ToU32(ColTextDim),
                        TruncateText($"{mat.StatName} +{mat.StatValue}  (x{mat.Quantity}){tagExtra}", maxTxtW));

                    ImGui.SetCursorScreenPos(new Vector2(max.X - btnW - MathF.Round(6f * dScale), pos.Y + (cardH - btnH) * 0.5f));
                    var actionLbl = isOvermeldNext ? "Overmeld" : Loc.T("Engastar");
                    if (DrawFf80ActionButton($"##meldDo_{mat.ItemId}", actionLbl, new Vector2(btnW, btnH),
                        isBisRec && !blockedDeepOvermeld, dScale) && !blockedDeepOvermeld && !_gearActions.IsBusy)
                    {
                        _gearActions.StartMeld(activeSlot.SlotIndex, mat.ItemId);
                    }

                    ImGui.SetCursorScreenPos(new Vector2(pos.X, max.Y));
                    ImGui.Dummy(new Vector2(cW, 1f));
                }
            }
        }
        ImGui.EndChild();
    }

    private void DrawExtractDrawer(float dScale)
    {
        DrawFf80DrawerHeader(Loc.T("EXTRAIR MATÉRIA"), dScale, Loc.T("Fechar"), () => _activeDrawer = OverlayDrawer.None);

        if (_gearActions.IsBusy)
        {
            DrawFf80BusyBanner(_gearActions.BusyStatusText, dScale);
        }

        var liveSlots = _gameData.ReadLiveEquippedSlots()
            .Where(s => s.ItemId > 0 && s.SlotIndex != 13)
            .OrderByDescending(s => s.Spiritbond)
            .ToList();
        var readySlots = liveSlots.Where(s => s.Spiritbond >= 10000).Select(s => s.SlotIndex).ToList();
        var freeBags = _gameData.GetFreeInventorySlots();

        var availW = ImGui.GetContentRegionAvail().X;
        var dl = ImGui.GetWindowDrawList();
        var lineH = ImGui.GetTextLineHeight();

        ImGui.TextColored(ColTextDim, Loc.T("Prontos: {0}   •   Espaços livres na bolsa: {1}", readySlots.Count, freeBags));
        var allBtnH = MathF.Round(27f * dScale);
        var allLabel = readySlots.Count > 0 ? Loc.T("Extrair Tudo ({0})", readySlots.Count) : Loc.T("Nenhum item em 100%");
        if (DrawFf80ActionButton("##ExtractAllBtn", allLabel, new Vector2(availW, allBtnH),
            primaryGold: readySlots.Count > 0 && !_gearActions.IsBusy, dScale)
            && readySlots.Count > 0 && !_gearActions.IsBusy)
        {
            _gearActions.StartExtractAll(readySlots);
        }

        DrawFf80Hairline(dScale);

        if (ImGui.BeginChild("##ExtractScroll", Vector2.Zero, false))
        {
            var cDl = ImGui.GetWindowDrawList();
            var cW = ImGui.GetContentRegionAvail().X;
            foreach (var slot in liveSlots)
            {
                var ready = slot.Spiritbond >= 10000;
                var pct = Math.Clamp(slot.Spiritbond / 100f, 0f, 100f);
                var cardH = MathF.Max(MathF.Round(48f * dScale), MathF.Round(lineH * 2f + 16f * dScale));
                var pos = ImGui.GetCursorScreenPos();
                var max = pos + new Vector2(cW, cardH);

                cDl.AddRectFilled(pos, max, ImGui.ColorConvertFloat4ToU32(ready ? ColBgCardSelected : ColBgCard), 7f);
                cDl.AddRect(pos, max, ImGui.ColorConvertFloat4ToU32(ready ? ColGlassHairlineGold : ColBorder), 7f);

                var iconSz = MathF.Round(32f * dScale);
                var iconMin = new Vector2(pos.X + MathF.Round(7f * dScale), pos.Y + (cardH - iconSz) * 0.5f);
                var wrap = slot.IconId > 0
                    ? _textureProvider.TryGetIcon(slot.IconId, slot.IsHq, true)
                    : null;
                if (wrap != null) cDl.AddImage(wrap.Handle, iconMin, iconMin + new Vector2(iconSz, iconSz));
                cDl.AddRect(iconMin, iconMin + new Vector2(iconSz, iconSz),
                    ImGui.ColorConvertFloat4ToU32(GameDataService.GetRarityColor(slot.Rarity)), 4f);

                var btnW = ready ? MathF.Round(66f * dScale) : 0f;
                var btnH = MathF.Round(23f * dScale);
                var txtX = iconMin.X + iconSz + MathF.Round(8f * dScale);
                var maxTxtW = Math.Max(45f, max.X - (ready ? btnW + 14f * dScale : 10f * dScale) - txtX);

                cDl.AddText(new Vector2(txtX, pos.Y + MathF.Round(5f * dScale)),
                    ImGui.ColorConvertFloat4ToU32(ready ? ColGold : ColIvory), TruncateText(slot.ItemName, maxTxtW));

                // Sleek Spiritbond progress bar
                var barW = Math.Max(50f, maxTxtW - 44f * dScale);
                var barH = MathF.Round(5.5f * dScale);
                var barY = max.Y - MathF.Round(12f * dScale);
                cDl.AddRectFilled(new Vector2(txtX, barY), new Vector2(txtX + barW, barY + barH),
                    ImGui.ColorConvertFloat4ToU32(ColGlassWell), barH * 0.5f);
                if (pct > 0.5f)
                {
                    var fillCol = ready ? ColGold : new Vector4(0.68f, 0.80f, 0.98f, 0.85f);
                    cDl.AddRectFilled(new Vector2(txtX, barY), new Vector2(txtX + barW * (pct / 100f), barY + barH),
                        ImGui.ColorConvertFloat4ToU32(fillCol), barH * 0.5f);
                }
                cDl.AddText(new Vector2(txtX + barW + 6f * dScale, barY - lineH * 0.4f),
                    ImGui.ColorConvertFloat4ToU32(ready ? ColGold : ColTextDim), $"{pct:F0}%");

                if (ready)
                {
                    ImGui.SetCursorScreenPos(new Vector2(max.X - btnW - MathF.Round(7f * dScale), pos.Y + (cardH - btnH) * 0.5f));
                    if (DrawFf80ActionButton($"##extOne_{slot.SlotIndex}", Loc.T("Extrair"), new Vector2(btnW, btnH),
                        primaryGold: true, dScale) && !_gearActions.IsBusy)
                    {
                        _gearActions.StartExtractSlot(slot.SlotIndex);
                    }
                    ImGui.SetCursorScreenPos(new Vector2(pos.X, max.Y));
                    ImGui.Dummy(new Vector2(cW, 1f));
                }
                else
                {
                    ImGui.Dummy(new Vector2(cW, cardH));
                }
            }
        }
        ImGui.EndChild();
    }

    private void DrawRepairDrawer(float dScale)
    {
        DrawFf80DrawerHeader(Loc.T("REPARAR"), dScale, Loc.T("Fechar"), () => _activeDrawer = OverlayDrawer.None);

        var items = _gameData.GetEquippedRepairStatus()
            .OrderBy(i => i.ConditionPct)
            .ToList();
        var needRepair = items.Count(i => i.NeedsRepair);
        var canAnySelf = items.Any(i => i.CanSelfRepair);
        var availW = ImGui.GetContentRegionAvail().X;
        var lineH = ImGui.GetTextLineHeight();

        // Dark Matter stock line
        var dmSummary = items
            .Where(i => i.DarkMatterItemId > 0)
            .GroupBy(i => i.DarkMatterName)
            .Select(g => $"{g.Key}: {g.First().DarkMatterOwned}")
            .FirstOrDefault() ?? "Dark Matter: —";
        ImGui.TextColored(ColTextDim, Loc.T("Precisam de reparo: {0}   •   {1}", needRepair, dmSummary));

        var allH = MathF.Round(27f * dScale);
        var allLbl = needRepair == 0 ? Loc.T("Tudo 100%+ Reparado") : Loc.T("Reparar Tudo ({0})", needRepair);
        if (DrawFf80ActionButton("##RepairAllBtn", allLbl, new Vector2(availW, allH),
            primaryGold: canAnySelf, dScale) && needRepair > 0)
        {
            _gearActions.RepairAllEquipped();
        }

        DrawFf80Hairline(dScale);

        if (ImGui.BeginChild("##RepairScroll", Vector2.Zero, false))
        {
            var cDl = ImGui.GetWindowDrawList();
            var cW = ImGui.GetContentRegionAvail().X;
            foreach (var item in items)
            {
                var cardH = MathF.Max(MathF.Round(48f * dScale), MathF.Round(lineH * 2f + 16f * dScale));
                var pos = ImGui.GetCursorScreenPos();
                var max = pos + new Vector2(cW, cardH);

                var low = item.ConditionPct < 30;
                var border = low ? new Vector4(0.95f, 0.34f, 0.34f, 0.72f) : item.NeedsRepair ? ColGlassHairlineGold : ColBorder;
                cDl.AddRectFilled(pos, max, ImGui.ColorConvertFloat4ToU32(ColBgCard), 7f);
                cDl.AddRect(pos, max, ImGui.ColorConvertFloat4ToU32(border), 7f);

                var iconSz = MathF.Round(32f * dScale);
                var iconMin = new Vector2(pos.X + MathF.Round(7f * dScale), pos.Y + (cardH - iconSz) * 0.5f);
                var wrap = item.IconId > 0
                    ? _textureProvider.TryGetIcon(item.IconId, false, true)
                    : null;
                if (wrap != null) cDl.AddImage(wrap.Handle, iconMin, iconMin + new Vector2(iconSz, iconSz));
                cDl.AddRect(iconMin, iconMin + new Vector2(iconSz, iconSz),
                    ImGui.ColorConvertFloat4ToU32(GameDataService.GetRarityColor(item.Rarity)), 4f);

                var showBtn = item.NeedsRepair;
                var btnW = showBtn ? MathF.Round(66f * dScale) : 0f;
                var btnH = MathF.Round(23f * dScale);
                var txtX = iconMin.X + iconSz + MathF.Round(8f * dScale);
                var maxTxtW = Math.Max(45f, max.X - (showBtn ? btnW + 14f * dScale : 10f * dScale) - txtX);

                cDl.AddText(new Vector2(txtX, pos.Y + MathF.Round(4f * dScale)),
                    ImGui.ColorConvertFloat4ToU32(ColIvory), TruncateText(item.ItemName, maxTxtW));

                var pctCol = low ? new Vector4(1f, 0.42f, 0.40f, 1f) : item.NeedsRepair ? ColGold : new Vector4(0.45f, 0.96f, 0.62f, 1f);
                var barW = MathF.Round(72f * dScale);
                var barH = MathF.Round(5f * dScale);
                var barY = max.Y - MathF.Round(11f * dScale);
                var fillPct = Math.Clamp(item.ConditionPct / 100f, 0f, 1f);
                cDl.AddRectFilled(new Vector2(txtX, barY), new Vector2(txtX + barW, barY + barH),
                    ImGui.ColorConvertFloat4ToU32(ColGlassWell), barH * 0.5f);
                cDl.AddRectFilled(new Vector2(txtX, barY), new Vector2(txtX + barW * fillPct, barY + barH),
                    ImGui.ColorConvertFloat4ToU32(pctCol), barH * 0.5f);

                var reqStr = $"{item.ConditionPct}% • {item.RepairJobAbbr} Lv.{item.RequiredJobLevel}";
                cDl.AddText(new Vector2(txtX + barW + 7f * dScale, barY - lineH * 0.45f),
                    ImGui.ColorConvertFloat4ToU32(pctCol), TruncateText(reqStr, Math.Max(30f, maxTxtW - barW - 7f * dScale)));

                if (showBtn)
                {
                    ImGui.SetCursorScreenPos(new Vector2(max.X - btnW - MathF.Round(7f * dScale), pos.Y + (cardH - btnH) * 0.5f));
                    if (DrawFf80ActionButton($"##repOne_{item.SlotIndex}", Loc.T("Reparar"), new Vector2(btnW, btnH),
                        item.CanSelfRepair, dScale))
                    {
                        _gearActions.RepairSlot(item.SlotIndex);
                    }
                    ImGui.SetCursorScreenPos(new Vector2(pos.X, max.Y));
                    ImGui.Dummy(new Vector2(cW, 1f));
                }
                else
                {
                    ImGui.Dummy(new Vector2(cW, cardH));
                }
            }
        }
        ImGui.EndChild();
    }

    private void RestoreFromPlatePreview(GearsetInfo? selectedGearset)
    {
        if (_previewingPlateNumber == 0) return;
        _previewingPlateNumber = 0;
        if (selectedGearset != null) _stageRenderer.LoadGearsetPreview(selectedGearset);
        else _stageRenderer.LoadLocalPlayer();
    }

    /// <summary>Small trash-can glyph centered on <paramref name="c"/> (half-width <paramref name="r"/>).</summary>
    private static void DrawTrashGlyph(ImDrawListPtr dl, Vector2 c, float r, uint col)
    {
        var t = MathF.Max(1.2f, r * 0.22f);
        dl.AddLine(c + new Vector2(-r * 1.15f, -r * 0.85f), c + new Vector2(r * 1.15f, -r * 0.85f), col, t);       // lid
        dl.AddLine(c + new Vector2(-r * 0.35f, -r * 1.15f), c + new Vector2(r * 0.35f, -r * 1.15f), col, t);       // handle
        dl.AddQuad(c + new Vector2(-r * 0.85f, -r * 0.6f), c + new Vector2(r * 0.85f, -r * 0.6f),
            c + new Vector2(r * 0.65f, r * 1.15f), c + new Vector2(-r * 0.65f, r * 1.15f), col, t);              // can
        dl.AddLine(c + new Vector2(0f, -r * 0.3f), c + new Vector2(0f, r * 0.85f), col, t * 0.8f);                 // rib
    }
}
