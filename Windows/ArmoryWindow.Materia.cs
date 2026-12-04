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

        // 1. 6x2 equipped gear slot icon selector (same square icon style & size as Extract/Repair, no extra box behind)
        var lineH = ImGui.GetTextLineHeight();
        var blockH = MathF.Round(lineH * 2f + 2f * dScale);
        var gap = MathF.Round(7f * dScale);
        var maxFitSz = MathF.Floor((availW - gap * 5f) / 6f);
        var iconSz = MathF.Min(maxFitSz, MathF.Max(MathF.Round(34f * dScale), blockH));
        var rowTotalW = iconSz * 6f + gap * 5f;
        var rowOffsetX = MathF.Max(0f, MathF.Round((availW - rowTotalW) * 0.5f));

        void DrawSlotRow((int SlotIdx, string Label)[] rowDefs)
        {
            if (rowOffsetX > 0f) ImGui.SetCursorPosX(ImGui.GetCursorPosX() + rowOffsetX);
            for (var i = 0; i < rowDefs.Length; i++)
            {
                if (i > 0) ImGui.SameLine(0, gap);
                var sIdx = rowDefs[i].SlotIdx;
                var slot = liveSlots.FirstOrDefault(s => s.SlotIndex == sIdx);
                var pos = ImGui.GetCursorScreenPos();
                var max = pos + new Vector2(iconSz, iconSz);

                var clicked = ImGui.InvisibleButton($"##meldPick_{sIdx}", new Vector2(iconSz, iconSz));
                var hov = ImGui.IsItemHovered();
                if (hov && slot != null && slot.ItemId > 0)
                    ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                if (clicked && slot != null && slot.ItemId > 0)
                    _meldSelectedSlot = sIdx;

                var isSel = _meldSelectedSlot == sIdx;
                var rarityCol = slot != null && slot.ItemId > 0 ? GameDataService.GetRarityColor(slot.Rarity) : ColBorder;

                if (slot != null && slot.IconId > 0)
                {
                    var wrap = _textureProvider.TryGetIcon(slot.IconId, slot.IsHq, true);
                    if (wrap != null)
                        dl.AddImageRounded(wrap.Handle, pos, max, Vector2.Zero, Vector2.One, 0xFFFFFFFFu, 4f);
                }
                else
                {
                    dl.AddRectFilled(pos, max, ImGui.ColorConvertFloat4ToU32(ColBgCard), 4f);
                }

                if (isSel)
                {
                    dl.AddRect(pos - new Vector2(1.5f), max + new Vector2(1.5f),
                        ImGui.ColorConvertFloat4ToU32(ColGold with { W = 0.45f }), 5.5f, ImDrawFlags.None, 2.0f);
                }
                dl.AddRect(pos, max, ImGui.ColorConvertFloat4ToU32(isSel ? ColGold : hov ? ColGlassHairlineGold : rarityCol),
                    4f, ImDrawFlags.None, isSel ? 1.6f : 1.0f);

                if (hov && slot != null)
                {
                    ImGui.SetTooltip(slot.ItemId > 0
                        ? Loc.T("{0}\n{1} • i{2} ({3} matérias)", slot.ItemName, slot.SlotName, slot.ItemLevel, slot.Materias.Count)
                        : Loc.T("{0} (Vazio)", slot.SlotName));
                }
            }
        }

        DrawSlotRow(LeftArcSlots);
        ImGui.Dummy(new Vector2(0, MathF.Round(2f * dScale)));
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
        // the piece's stats: base value + what the melded materia add (also stats only materia give)
        var meldBonus = activeSlot.Materias.Where(m => m.Value > 0 && !string.IsNullOrWhiteSpace(m.StatName))
            .GroupBy(m => m.StatName).ToDictionary(g => g.Key, g => g.Sum(m => m.Value));
        var statRows = activeSlot.BaseStats.Select(st => (st.Name, Base: st.Value, Bonus: meldBonus.GetValueOrDefault(st.Name))).ToList();
        foreach (var (stat, bonus) in meldBonus)
            if (statRows.All(r => r.Name != stat)) statRows.Add((stat, 0, bonus));
        var statLines = (statRows.Count + 1) / 2;
        var statsH = statLines > 0 ? MathF.Round(statLines * lineH + 8f * dScale) : 0f;
        var sumH = MathF.Max(MathF.Round(48f * dScale), MathF.Round(lineH * 2f + 16f * dScale)) + statsH;
        var sumPos = ImGui.GetCursorScreenPos();
        var sumMax = sumPos + new Vector2(availW, sumH);
        var activeRarity = GameDataService.GetRarityColor(activeSlot.Rarity);
        dl.AddRectFilled(sumPos, sumMax, ImGui.ColorConvertFloat4ToU32(ColBgCardSelected), 7f);
        dl.AddRect(sumPos, sumMax, ImGui.ColorConvertFloat4ToU32(ColGlassHairlineGold), 7f);

        var headH = sumH - statsH; // name / slots part on top, stats grid below it
        var sumIconSz = MathF.Round(34f * dScale);
        var sIconMin = new Vector2(sumPos.X + MathF.Round(8f * dScale), sumPos.Y + (headH - sumIconSz) * 0.5f);
        var sWrap = activeSlot.IconId > 0
            ? _textureProvider.TryGetIcon(activeSlot.IconId, activeSlot.IsHq, true)
            : null;
        if (sWrap != null) dl.AddImageRounded(sWrap.Handle, sIconMin, sIconMin + new Vector2(sumIconSz, sumIconSz), Vector2.Zero, Vector2.One, 0xFFFFFFFFu, 4f);
        dl.AddRect(sIconMin, sIconMin + new Vector2(sumIconSz, sumIconSz), ImGui.ColorConvertFloat4ToU32(activeRarity), 4f);

        var tx = sIconMin.X + sumIconSz + MathF.Round(9f * dScale);
        var ilvlStr = $"i{caps.ItemLevel}";
        var ilvlW = ImGui.CalcTextSize(ilvlStr).X;
        dl.AddText(new Vector2(sumMax.X - MathF.Round(8f * dScale) - ilvlW, sumPos.Y + MathF.Round(6f * dScale)),
            ImGui.ColorConvertFloat4ToU32(ColGold), ilvlStr);
        AddTextFit(dl, new Vector2(tx, sumPos.Y + MathF.Round(6f * dScale)), ImGui.ColorConvertFloat4ToU32(activeRarity), activeSlot.ItemName, Math.Max(50f, sumMax.X - ilvlW - MathF.Round(16f * dScale) - tx));

        var capDesc = caps.MaxSlots == 0
            ? Loc.T("Sem slots de matéria")
            : caps.AllowsOvermeld
                ? Loc.T("Slots: {0} seguros + {1} overmeld ({2}/5)", caps.SafeSlots, 5 - caps.SafeSlots, activeSlot.Materias.Count)
                : Loc.T("Slots: {0}/{1} seguros", activeSlot.Materias.Count, caps.SafeSlots);
        dl.AddText(new Vector2(tx, sumPos.Y + headH - lineH - MathF.Round(6f * dScale)), ImGui.ColorConvertFloat4ToU32(ColTextDim), capDesc);

        if (statLines > 0)
        {
            // hairline, then two columns: "Perception 1,205 +28" (materia bonus in green)
            var gy = sumPos.Y + headH;
            dl.AddLine(new Vector2(sumPos.X + 10f * dScale, gy), new Vector2(sumMax.X - 10f * dScale, gy),
                ImGui.ColorConvertFloat4ToU32(new Vector4(0.92f, 0.84f, 0.62f, 0.18f)), 1f);
            var colW = (availW - 24f * dScale) * 0.5f;
            var green = new Vector4(0.45f, 0.92f, 0.55f, 1f);
            for (var i = 0; i < statRows.Count; i++)
            {
                var (name, baseVal, bonus) = statRows[i];
                var x0 = sumPos.X + 12f * dScale + (i % 2) * (colW + 4f * dScale);
                var y0 = MathF.Round(gy + 4f * dScale + (i / 2) * lineH);
                var val = baseVal > 0 ? baseVal.ToString("N0") : string.Empty;
                var bon = bonus > 0 ? $"+{bonus}" : string.Empty;
                var bonW = bon.Length > 0 ? ImGui.CalcTextSize(bon).X : 0f;
                var valW = ImGui.CalcTextSize(val).X;
                var right = x0 + colW - 6f * dScale;
                if (bon.Length > 0) dl.AddText(new Vector2(MathF.Round(right - bonW), y0), ImGui.ColorConvertFloat4ToU32(green), bon);
                var valX = right - bonW - (bon.Length > 0 && val.Length > 0 ? 5f * dScale : 0f) - valW;
                if (val.Length > 0) dl.AddText(new Vector2(MathF.Round(valX), y0), ImGui.ColorConvertFloat4ToU32(ColIvory), val);
                AddTextFit(dl, new Vector2(MathF.Round(x0), y0), ImGui.ColorConvertFloat4ToU32(ColTextDim), name, MathF.Max(20f, valX - x0 - 6f * dScale));
            }
        }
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
                var textW = Math.Max(40f, availW - 26f * dScale - (isLast ? remSz + 10f * dScale : 0f));
                AddTextFit(dl, new Vector2(matTxtX, rPos.Y + (rowH - lineH) * 0.5f), ImGui.ColorConvertFloat4ToU32(ColIvory), matLabel, textW);
                if (ImGui.IsMouseHoveringRect(rPos, new Vector2(matTxtX + textW, rMax.Y)) && ImGui.CalcTextSize(matLabel).X > textW)
                    ImGui.SetTooltip(matLabel);

                if (isLast)
                {
                    // same glass button + red pixel trash as Cleanup's discard (was a circled vector trash can)
                    var c = new Vector2(rMax.X - 7f * dScale - remSz * 0.5f, rPos.Y + rowH * 0.5f); // same right margin as the meld buttons
                    if (DrawGlassIconButton(dl, $"##remMat_{activeSlot.SlotIndex}", c, remSz, false, Loc.T("Remover matéria"), DrawDiscardGlyph)
                        && !_gearActions.IsBusy)
                        _gearActions.StartRetrieveMateria(activeSlot.SlotIndex);

                    ImGui.SetCursorScreenPos(new Vector2(rPos.X, rMax.Y));
                    ImGui.Dummy(new Vector2(availW, 1f));
                }
                else
                {
                    ImGui.Dummy(new Vector2(availW, rowH));
                }
            }
        }

        // BiS materia guidance if available (respects ShowBisBadges for online fetches)
        List<BisMateriaRef>? bisExpectedMelds = null;
        if (selectedGearset != null)
        {
            var jobKey = _bisService.KeyForJob(selectedGearset.ClassJobId);
            if (_bisService.SupportsBis(jobKey) && (_config.ShowBisBadges || !_bisService.RequiresOnlineFetch(jobKey)))
            {
                var sheet = _bisService.GetOrStartFetch(jobKey);
                var bisSummary = _bisService.CompareGearset(selectedGearset, sheet);
                if (bisSummary != null && bisSummary.BySlot.TryGetValue(activeSlot.SlotIndex, out var comp) && comp.ExpectedSlot?.Materias.Count > 0)
                {
                    bisExpectedMelds = comp.ExpectedSlot.Materias;
                    var hint = "BiS: " + string.Join("  •  ", bisExpectedMelds.Select(m => m.ShortStat));
                    TextColoredFit(ColGold, hint, availW);
                }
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

        // only materia useful on this piece (crafter / gatherer / combat), unless "show all" is on
        var showAllLabel = Loc.T("Mostrar todas");
        var showAllW = ImGui.CalcTextSize(showAllLabel).X + ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X + 4f;
        ImGui.SetNextItemWidth(MathF.Max(80f, ImGui.GetContentRegionAvail().X - showAllW - ImGui.GetStyle().ItemSpacing.X));
        ImGui.InputTextWithHint("##MeldSearch", Loc.T("Filtrar matérias por nome ou status..."), ref _meldSearch, 48);
        ImGui.SameLine();
        ImGui.Checkbox(showAllLabel, ref _meldShowAll);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(Loc.T("Mostra também matérias que não servem para esta peça (ex.: de crafter numa peça de coleta)."));

        var pieceKind = _gameData.GetItemDiscipline(activeSlot.ItemId);
        var invMaterias = _gameData.GetInventoryMaterias();
        var eligible = invMaterias
            .Where(m => m.RequiredItemLevel <= caps.ItemLevel)
            .Where(m => _meldShowAll || m.BaseParamId == 0 || GameDataService.StatDiscipline(m.BaseParamId) == pieceKind)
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

                    // glass icon button (plugin standard) + success chance percentage badge
                    var btnW = MathF.Round(26f * dScale);
                    var chance = GameDataService.GetMeldSuccessChance(mat.Grade, activeSlot.Materias.Count, caps.SafeSlots, mat.IsOvermeldRestricted);
                    var chanceText = chance > 0 ? $"{chance}%" : string.Empty;
                    var chanceW = chanceText.Length > 0 ? ImGui.CalcTextSize(chanceText).X + 8f * dScale : 0f;
                    var mTxtX = mIconMin.X + mIconSz + MathF.Round(8f * dScale);
                    var maxTxtW = Math.Max(40f, max.X - btnW - chanceW - 14f * dScale - mTxtX);

                    var topColor = blockedDeepOvermeld ? ColTextDim : isBisRec ? ColGold : ColIvory;
                    AddTextFit(cDl, new Vector2(mTxtX, pos.Y + MathF.Round(4f * dScale)), ImGui.ColorConvertFloat4ToU32(topColor), mat.Name, maxTxtW);

                    var tagExtra = blockedDeepOvermeld ? Loc.T(" • Só 1º Overmeld") : isBisRec ? " • BiS" : "";
                    AddTextFit(cDl, new Vector2(mTxtX, max.Y - lineH - MathF.Round(4f * dScale)), ImGui.ColorConvertFloat4ToU32(ColTextDim), $"{mat.StatName} +{mat.StatValue}  (x{mat.Quantity}){tagExtra}", maxTxtW);

                    if (chanceText.Length > 0)
                    {
                        var chanceCol = chance >= 100
                            ? new Vector4(0.45f, 0.92f, 0.55f, 1f)
                            : chance >= 17
                                ? new Vector4(0.95f, 0.76f, 0.34f, 1f)
                                : new Vector4(0.96f, 0.45f, 0.40f, 1f);
                        var cx = max.X - btnW - 12f * dScale - ImGui.CalcTextSize(chanceText).X;
                        cDl.AddText(new Vector2(MathF.Round(cx), MathF.Round(pos.Y + (cardH - lineH) * 0.5f)),
                            ImGui.ColorConvertFloat4ToU32(chanceCol), chanceText);
                    }

                    var meldTip = blockedDeepOvermeld
                        ? Loc.T("Esta matéria só pode ir no 1º slot de overmeld.")
                        : isOvermeldNext
                            ? $"{Loc.T("Overmeld: encaixe extra, pode falhar e gastar a matéria.")} ({chance}%)"
                            : $"{Loc.T("Engastar matéria")} ({chance}%)";
                    if (DrawGlassIconButton(cDl, $"##meldDo_{mat.ItemId}", new Vector2(max.X - btnW * 0.5f - 7f * dScale, pos.Y + cardH * 0.5f), btnW,
                            isBisRec && !blockedDeepOvermeld, meldTip, isOvermeldNext ? DrawOvermeldGlyph : DrawMeldGlyph)
                        && !blockedDeepOvermeld && !_gearActions.IsBusy)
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

                // name + bar lines as one block centred in the card; the icon as tall as the block, so icon, text
                // and button share the card's middle (a 32 px icon left the taller Axis text sticking out above it)
                var blockH = MathF.Round(lineH * 2f + 2f * dScale);
                var blockY = MathF.Round(pos.Y + (cardH - blockH) * 0.5f);
                var iconSz = MathF.Max(MathF.Round(32f * dScale), blockH);
                var iconMin = new Vector2(pos.X + MathF.Round(7f * dScale), MathF.Round(pos.Y + (cardH - iconSz) * 0.5f));
                var wrap = slot.IconId > 0
                    ? _textureProvider.TryGetIcon(slot.IconId, slot.IsHq, true)
                    : null;
                if (wrap != null) cDl.AddImage(wrap.Handle, iconMin, iconMin + new Vector2(iconSz, iconSz));
                cDl.AddRect(iconMin, iconMin + new Vector2(iconSz, iconSz),
                    ImGui.ColorConvertFloat4ToU32(GameDataService.GetRarityColor(slot.Rarity)), 4f);

                var btnW = ready ? MathF.Round(26f * dScale) : 0f; // glass icon button
                var txtX = iconMin.X + iconSz + MathF.Round(8f * dScale);
                var maxTxtW = Math.Max(45f, max.X - (ready ? btnW + 14f * dScale : 10f * dScale) - txtX);

                AddTextFit(cDl, new Vector2(txtX, blockY), ImGui.ColorConvertFloat4ToU32(ready ? ColGold : ColIvory), slot.ItemName, maxTxtW);

                // Sleek Spiritbond progress bar
                // second line: the bar and its percentage on one text line, the bar on the digits' visual middle
                // (glyphs sit a bit below the line box's centre); anchoring the bar to the card bottom left the
                // percentage hanging below it with the Axis font
                var line2Y = blockY + MathF.Round(lineH + 2f * dScale);
                var pctText = $"{pct:F0}%";
                var barW = Math.Max(50f, maxTxtW - ImGui.CalcTextSize("100%").X - 8f * dScale);
                var barH = MathF.Round(5.5f * dScale);
                var barY = MathF.Round(line2Y + lineH * 0.56f - barH * 0.5f);
                cDl.AddRectFilled(new Vector2(txtX, barY), new Vector2(txtX + barW, barY + barH),
                    ImGui.ColorConvertFloat4ToU32(ColGlassWell), barH * 0.5f);
                if (pct > 0.5f)
                {
                    var fillCol = ready ? ColGold : new Vector4(0.68f, 0.80f, 0.98f, 0.85f);
                    cDl.AddRectFilled(new Vector2(txtX, barY), new Vector2(txtX + barW * (pct / 100f), barY + barH),
                        ImGui.ColorConvertFloat4ToU32(fillCol), barH * 0.5f);
                }
                cDl.AddText(new Vector2(MathF.Round(txtX + barW + 6f * dScale), line2Y),
                    ImGui.ColorConvertFloat4ToU32(ready ? ColGold : ColTextDim), pctText);

                if (ready)
                {
                    if (DrawGlassIconButton(cDl, $"##extOne_{slot.SlotIndex}", new Vector2(max.X - btnW * 0.5f - 7f * dScale, pos.Y + cardH * 0.5f), btnW, // centred on the card (looked best)
                            true, Loc.T("Extrair matéria"), DrawExtractGlyph) && !_gearActions.IsBusy)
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
            .FirstOrDefault() ?? Loc.T("Dark Matter: —");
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

                // name + bar lines as one block centred in the card; the icon as tall as the block, so icon, text
                // and button share the card's middle (a 32 px icon left the taller Axis text sticking out above it)
                var blockH = MathF.Round(lineH * 2f + 2f * dScale);
                var blockY = MathF.Round(pos.Y + (cardH - blockH) * 0.5f);
                var iconSz = MathF.Max(MathF.Round(32f * dScale), blockH);
                var iconMin = new Vector2(pos.X + MathF.Round(7f * dScale), MathF.Round(pos.Y + (cardH - iconSz) * 0.5f));
                var wrap = item.IconId > 0
                    ? _textureProvider.TryGetIcon(item.IconId, false, true)
                    : null;
                if (wrap != null) cDl.AddImage(wrap.Handle, iconMin, iconMin + new Vector2(iconSz, iconSz));
                cDl.AddRect(iconMin, iconMin + new Vector2(iconSz, iconSz),
                    ImGui.ColorConvertFloat4ToU32(GameDataService.GetRarityColor(item.Rarity)), 4f);

                var showBtn = item.NeedsRepair;
                var btnW = showBtn ? MathF.Round(26f * dScale) : 0f; // glass icon button
                var txtX = iconMin.X + iconSz + MathF.Round(8f * dScale);
                var maxTxtW = Math.Max(45f, max.X - (showBtn ? btnW + 14f * dScale : 10f * dScale) - txtX);

                AddTextFit(cDl, new Vector2(txtX, blockY), ImGui.ColorConvertFloat4ToU32(ColIvory), item.ItemName, maxTxtW);

                var pctCol = low ? new Vector4(1f, 0.42f, 0.40f, 1f) : item.NeedsRepair ? ColGold : new Vector4(0.45f, 0.96f, 0.62f, 1f);
                var barW = MathF.Round(72f * dScale);
                var barH = MathF.Round(5f * dScale);
                // bar + text on the second text line, the bar on the glyphs' visual middle (see the extract row)
                var line2Y = blockY + MathF.Round(lineH + 2f * dScale);
                var barY = MathF.Round(line2Y + lineH * 0.56f - barH * 0.5f);
                var fillPct = Math.Clamp(item.ConditionPct / 100f, 0f, 1f);
                cDl.AddRectFilled(new Vector2(txtX, barY), new Vector2(txtX + barW, barY + barH),
                    ImGui.ColorConvertFloat4ToU32(ColGlassWell), barH * 0.5f);
                cDl.AddRectFilled(new Vector2(txtX, barY), new Vector2(txtX + barW * fillPct, barY + barH),
                    ImGui.ColorConvertFloat4ToU32(pctCol), barH * 0.5f);

                var reqStr = $"{item.ConditionPct}% • {item.RepairJobAbbr} Lv.{item.RequiredJobLevel}";
                AddTextFit(cDl, new Vector2(MathF.Round(txtX + barW + 7f * dScale), line2Y),
                    ImGui.ColorConvertFloat4ToU32(pctCol), reqStr, Math.Max(30f, maxTxtW - barW - 7f * dScale));

                if (showBtn)
                {
                    if (DrawGlassIconButton(cDl, $"##repOne_{item.SlotIndex}", new Vector2(max.X - btnW * 0.5f - 7f * dScale, pos.Y + cardH * 0.5f), btnW, // centred on the card (looked best)
                            item.CanSelfRepair, Loc.T("Reparar esta peça"), DrawRepairGlyph))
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

    private bool _meldShowAll;

    // ---------- materia action glyphs (glass icon buttons, pixel-snapped like the other glyphs) ----------

    // Simple shapes only: a diamond + arrow + slot bar crammed into 26 px read as a blur (feedback).

    /// <summary>Meld: a materia diamond with a "+" (add materia).</summary>
    private static void DrawMeldGlyph(ImDrawListPtr dl, Vector2 c, float sz, uint col) => DrawMateriaPlusGlyph(dl, c, sz, col);

    /// <summary>Overmeld: the meld glyph in amber (an extra slot that can fail).</summary>
    private static void DrawOvermeldGlyph(ImDrawListPtr dl, Vector2 c, float sz, uint _)
        => DrawMateriaPlusGlyph(dl, c, sz, ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 0.66f, 0.30f, 1f)));

    private static void DrawMateriaPlusGlyph(ImDrawListPtr dl, Vector2 c, float sz, uint col)
    {
        var cx = MathF.Round(c.X);
        var cy = MathF.Round(c.Y);
        PixelGlyphs.Diamond(dl, new Vector2(cx - MathF.Round(sz * 0.07f), cy - MathF.Round(sz * 0.05f)), MathF.Round(sz * 0.21f), col);
        // "+" in the lower-right corner, 2 px strokes
        var px = cx + MathF.Round(sz * 0.20f);
        var py = cy + MathF.Round(sz * 0.18f);
        var h = MathF.Round(sz * 0.12f);
        dl.AddRectFilled(new Vector2(px - h, py - 1f), new Vector2(px + h, py + 1f), col);
        dl.AddRectFilled(new Vector2(px - 1f, py - h), new Vector2(px + 1f, py + h), col);
    }

    /// <summary>Extract: a materia diamond with sparkles around it (a new materia coming out).</summary>
    private static void DrawExtractGlyph(ImDrawListPtr dl, Vector2 c, float sz, uint col)
    {
        var cx = MathF.Round(c.X);
        var cy = MathF.Round(c.Y);
        var r = MathF.Round(sz * 0.19f);
        PixelGlyphs.Diamond(dl, new Vector2(cx, cy), r, col);
        // four 2x2 sparkles on the diagonals, a little away from the diamond's sides
        var d = MathF.Round(r * 0.5f + sz * 0.16f);
        foreach (var (sx, sy) in new[] { (-1f, -1f), (1f, -1f), (-1f, 1f), (1f, 1f) })
        {
            var p = new Vector2(cx + sx * d, cy + sy * d);
            dl.AddRectFilled(p - new Vector2(1f), p + new Vector2(1f), col);
        }
    }

    /// <summary>Repair: a hammer (diagonal handle, head across its top).</summary>
    private static void DrawRepairGlyph(ImDrawListPtr dl, Vector2 c, float sz, uint col)
    {
        var cx = MathF.Round(c.X);
        var cy = MathF.Round(c.Y);
        var k = sz / 26f;
        // handle: from bottom-left to the head
        dl.AddLine(new Vector2(cx - 6f * k, cy + 6f * k), new Vector2(cx + 2f * k, cy - 2f * k), col, 2f);
        // head: a short bar perpendicular to the handle, at its top-right end
        var hc = new Vector2(cx + 3f * k, cy - 3f * k);
        var along = new Vector2(1f, 1f) / MathF.Sqrt(2f);   // across the handle
        dl.AddLine(hc - along * 5f * k, hc + along * 5f * k, col, 4f);
    }

    // quick repair button (beside HANDS): status re-read every 2 s; every 0.25 s while hovered and for a few seconds
    // after a click (the repair lands after the server reply + the repair animation, so the tooltip catches up live)
    private double _quickRepairAt = -10;
    private double _quickRepairFastUntil;
    private bool _quickRepairHovered;
    private (int Need, int SelfRepairable, int MinPct) _quickRepair;

    /// <summary>
    /// Mini button beside the HANDS slot: repairs every worn piece the character can repair themselves (crafter level +
    /// Dark Matter, same as the game's Repair window). Right-click (or nothing repairable yourself) opens the Repair drawer.
    /// </summary>
    private void DrawQuickRepairButton(ImDrawListPtr dl, Vector2 pos, float sz, float uiScale)
    {
        var now = ImGui.GetTime();
        var interval = _quickRepairHovered || now < _quickRepairFastUntil ? 0.25 : 2.0;
        if (now - _quickRepairAt > interval)
        {
            _quickRepairAt = ImGui.GetTime();
            var st = _gameData.GetEquippedRepairStatus();
            _quickRepair = (st.Count(i => i.NeedsRepair), st.Count(i => i.CanSelfRepair),
                st.Count > 0 ? st.Min(i => i.ConditionPct) : 100);
        }
        var (need, self, minPct) = _quickRepair;

        var warn = need > 0 && minPct <= RepairWarnPercent;
        if (warn) DrawAttentionGlow(dl, pos, sz, uiScale);
        var tip = need == 0
            ? Loc.T("Equipamento reparado (menor durabilidade: {0}%).", minPct)
            : self > 0
                ? Loc.T("Reparar tudo: {0} peça(s), menor durabilidade {1}%.\nUsa Dark Matter e o nível de crafter, como a janela Repair do jogo.", self, minPct)
                : Loc.T("{0} peça(s) precisam de reparo, mas falta nível de crafter ou Dark Matter.\nClique para ver os detalhes.", need);
        tip += "\n" + Loc.T("Clique direito: abrir Reparar");

        var glyphTone = need == 0 ? 0 : warn ? 2 : 1;
        var clicked = DrawSlotMiniToggle(dl, "##inlineQuickRepair", pos, sz, false, tip,
            (d, c, s, col) => DrawRepairGlyph(d, c, s, glyphTone switch
            {
                2 => ImGui.ColorConvertFloat4ToU32(minPct <= 10 ? new Vector4(1f, 0.45f, 0.40f, 1f) : new Vector4(1f, 0.74f, 0.36f, 1f)),
                0 => ImGui.ColorConvertFloat4ToU32(ColTextDim),
                _ => col,
            }));
        _quickRepairHovered = ImGui.IsItemHovered();
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
        {
            _activeDrawer = OverlayDrawer.Repair;
            return;
        }
        if (!clicked) return;
        if (need > 0 && self > 0)
        {
            _gearActions.RepairAllEquipped();
            _quickRepairFastUntil = ImGui.GetTime() + 8.0; // keep re-reading until the repair lands
        }
        else if (need > 0) _activeDrawer = OverlayDrawer.Repair;
        else ShowToast(Loc.T("Nada para reparar."));
    }
}
