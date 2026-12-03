using Gearlight.Localization;
using System.Numerics;
using Gearlight.Rendering;
using Gearlight.Services;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;

namespace Gearlight.Windows;

/// <summary>Drawer BiS: checklist por slot contra The Balance / XivGear / Etro.</summary>
public sealed partial class ArmoryWindow
{
    private void DrawBisTab(GearsetInfo? selectedGearset, float dScale)
    {
        DrawFf80DrawerHeader(Loc.T("BiS GUIDE"), dScale,
            selectedGearset != null ? Loc.T("Atualizar") : null,
            selectedGearset != null ? () =>
            {
                _bisService.RefreshJob(_bisService.KeyForJob(selectedGearset.ClassJobId));
            }
            : null);

        if (selectedGearset == null)
        {
            ImGui.TextColored(ColTextDim, Loc.T("Selecione um gearset para consultar o BiS."));
            return;
        }

        // English abbreviation, whatever the client language (the gearset's own one differs in German / French)
        var jobAbbr = _bisService.KeyForJob(selectedGearset.ClassJobId);
        if (_customBisUrlForJob != jobAbbr)
        {
            _customBisUrlForJob = jobAbbr;
            _customBisUrlInput = _config.CustomBisUrlByJob.TryGetValue(jobAbbr, out var saved) ? saved : string.Empty;
        }

        if (!_bisService.SupportsBis(jobAbbr))
        {
            ImGui.TextColored(ColTextDim, Loc.T("O comparador automático de BiS cobre Jobs de combate. ({0} é DoH/DoL)", selectedGearset.JobName));
            return;
        }

        if (!_config.ShowBisBadges && _bisService.RequiresOnlineFetch(jobAbbr))
        {
            ImGui.TextWrapped(Loc.T("A consulta online de BiS (The Balance / XivGear) está desligada nas configurações."));
            ImGui.Spacing();
            if (DrawFf80ActionButton("##EnableOnlineBis", Loc.T("Ativar BiS online (The Balance / XivGear)"), new Vector2(-1f, MathF.Round(28f * dScale)), primaryGold: true, dScale))
            {
                _config.ShowBisBadges = true;
                _config.Save();
                _bisService.GetOrStartFetch(jobAbbr);
            }
            return;
        }

        var sheet = _bisService.GetOrStartFetch(jobAbbr);
        if (sheet == null) return;

        if (ImGui.BeginChild("##BisScroll", Vector2.Zero, false))
        {
            if (sheet.State == BisLoadState.Loading)
            {
                ImGui.TextColored(ColGold, sheet.StatusMessage);
            }
            else if (sheet.State == BisLoadState.Loaded && sheet.Sets.Count > 0)
            {
                ImGui.TextColored(ColTextDim, Loc.T("Fonte: {0}", sheet.SourceLabel));

                var selIdx = _bisService.GetSelectedSetIndex(sheet);
                var setNames = sheet.Sets.Select(s => s.Name).ToArray();
                ImGui.SetNextItemWidth(-1);
                if (ImGui.Combo("##BisSetCombo", ref selIdx, setNames, setNames.Length))
                    _bisService.SelectSetIndex(jobAbbr, selIdx);

                var summary = _bisService.CompareGearset(selectedGearset, sheet);
                if (summary != null)
                {
                    // Sweeping FFXIV 8.0 golden progress gauge (matches bottom showcase track!)
                    var pct = summary.TotalItems > 0 ? Math.Clamp(summary.ItemsMatched / (float)summary.TotalItems, 0f, 1f) : 0f;
                    var dl = ImGui.GetWindowDrawList();
                    var gPos = ImGui.GetCursorScreenPos();
                    var gW = ImGui.GetContentRegionAvail().X;
                    var lineH = ImGui.GetTextLineHeight();
                    var barH = MathF.Round(7f * dScale);
                    var padY = MathF.Round(4f * dScale);
                    var gH = lineH + barH + padY * 3f;

                    var leftLbl = Loc.T("Peças BiS: {0}/{1}", summary.ItemsMatched, summary.TotalItems);
                    var rightLbl = Loc.T("Matérias: {0}/{1}", summary.MeldsMatched, summary.TotalMelds);
                    dl.AddText(gPos + new Vector2(0, padY * 0.5f), ImGui.ColorConvertFloat4ToU32(ColIvory), leftLbl);
                    var rDim = ImGui.CalcTextSize(rightLbl);
                    dl.AddText(new Vector2(gPos.X + gW - rDim.X, gPos.Y + padY * 0.5f), ImGui.ColorConvertFloat4ToU32(ColGold), rightLbl);

                    var trMin = new Vector2(gPos.X, gPos.Y + lineH + padY * 1.4f);
                    var trMax = new Vector2(gPos.X + gW, trMin.Y + barH);
                    dl.AddRectFilled(trMin, trMax, ImGui.ColorConvertFloat4ToU32(ColGlassWell), barH * 0.5f);
                    dl.AddRect(trMin, trMax, ImGui.ColorConvertFloat4ToU32(ColBorder), barH * 0.5f);
                    if (pct > 0.01f)
                    {
                        var fillEndX = trMin.X + gW * pct;
                        var barCol = pct >= 0.99f ? new Vector4(0.32f, 0.88f, 0.54f, 0.95f) : ColGold;
                        dl.AddRectFilled(trMin, new Vector2(fillEndX, trMax.Y), ImGui.ColorConvertFloat4ToU32(barCol), barH * 0.5f);
                        StageBackdropRenderer.DrawDiamondFilled(dl, new Vector2(fillEndX, trMin.Y + barH * 0.5f),
                            3.0f * dScale, ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 0.94f, 0.62f, 1f)));
                    }
                    ImGui.Dummy(new Vector2(gW, gH));

                    if (!string.IsNullOrEmpty(summary.ActiveSet.FoodName))
                    {
                        var foodWrap = summary.ActiveSet.FoodIconId > 0
                            ? _textureProvider.TryGetIcon(summary.ActiveSet.FoodIconId, true, true)
                            : null;
                        var fPos = ImGui.GetCursorScreenPos();
                        var fW = ImGui.GetContentRegionAvail().X;
                        var fIconSz = MathF.Round(22f * dScale);
                        var fH = MathF.Max(fIconSz + MathF.Round(10f * dScale), lineH + MathF.Round(10f * dScale));
                        dl.AddRectFilled(fPos, fPos + new Vector2(fW, fH), ImGui.ColorConvertFloat4ToU32(ColBgCard), 6f);
                        dl.AddRect(fPos, fPos + new Vector2(fW, fH), ImGui.ColorConvertFloat4ToU32(ColBorder), 6f);
                        var fx = fPos.X + MathF.Round(8f * dScale);
                        if (foodWrap != null)
                        {
                            var fIconMin = new Vector2(fx, fPos.Y + (fH - fIconSz) * 0.5f);
                            dl.AddImage(foodWrap.Handle, fIconMin, fIconMin + new Vector2(fIconSz, fIconSz));
                            fx += fIconSz + MathF.Round(8f * dScale);
                        }
                        AddTextFit(dl, new Vector2(fx, fPos.Y + (fH - lineH) * 0.5f), ImGui.ColorConvertFloat4ToU32(ColGold),
                            Loc.T("Comida Ideal: {0} (HQ)", summary.ActiveSet.FoodName), Math.Max(40f, fPos.X + fW - fx - 8f));
                        ImGui.Dummy(new Vector2(fW, fH + 2f));
                    }

                    DrawFf80Hairline(dScale);

                    foreach (var slotIdx in GameDataService.VisibleSlotIndices)
                    {
                        if (!summary.BySlot.TryGetValue(slotIdx, out var comp) || comp.ExpectedSlot == null) continue;
                        var eqSlot = selectedGearset.Slots.FirstOrDefault(s => s.SlotIndex == slotIdx);
                        DrawBisChecklistCard(comp.ExpectedSlot, eqSlot, comp, dScale);
                    }
                }
            }
            else
            {
                ImGui.TextWrapped(sheet.StatusMessage);
            }

            DrawFf80Hairline(dScale);
            if (ImGui.CollapsingHeader(Loc.T("Importar BiS por Link (XivGear / Etro)")))
            {
                ImGui.TextWrapped(Loc.T("Cole um link do XivGear (xivgear.app) ou Etro (etro.gg) para usar um BiS personalizado para este Job:"));
                ImGui.SetNextItemWidth(-1);
                ImGui.InputTextWithHint("##CustomBisUrl", Loc.T("https://xivgear.app/?page=sl|... ou https://etro.gg/gearset/..."), ref _customBisUrlInput, 256);

                var availW = ImGui.GetContentRegionAvail().X;
                var gap = MathF.Round(6f * dScale);
                var btnW = MathF.Floor((availW - gap) * 0.5f);
                var btnH = MathF.Round(26f * dScale);
                if (DrawFf80ActionButton("##LoadBisLink", Loc.T("Carregar Link"), new Vector2(btnW, btnH), primaryGold: true, dScale))
                {
                    _bisService.SetCustomUrlAndReload(jobAbbr, _customBisUrlInput);
                }
                ImGui.SameLine(0, gap);
                if (DrawFf80ActionButton("##ResetBisLink", Loc.T("Usar Padrão"), new Vector2(btnW, btnH), primaryGold: false, dScale))
                {
                    _customBisUrlInput = string.Empty;
                    _bisService.SetCustomUrlAndReload(jobAbbr, string.Empty);
                }
            }
        }
        ImGui.EndChild();
    }

    /// <summary>Tooltip lines: BiS item's base stats minus the equipped piece's (item level first).</summary>
    private void DrawStatComparison(BisSlotRef bisSlot, GearSlotInfo equipped)
    {
        var bisStats = _gameData.GetItemStats(bisSlot.ItemId, isHq: false);
        var names = bisStats.Select(x => x.Name).Concat(equipped.BaseStats.Select(x => x.Name)).Distinct().ToList();
        var good = new Vector4(0.45f, 0.95f, 0.62f, 1f);
        var bad = new Vector4(1f, 0.52f, 0.46f, 1f);

        ImGui.Spacing();
        ImGui.TextColored(ColGold, Loc.T("Comparado ao equipado:"));
        var dIlv = (int)bisSlot.ItemLevel - (int)equipped.ItemLevel;
        if (dIlv != 0) ImGui.TextColored(dIlv > 0 ? good : bad, $"  {dIlv:+#;-#} {Loc.T("Nível do item")}");
        var any = dIlv != 0;
        foreach (var name in names)
        {
            var d = (bisStats.FirstOrDefault(x => x.Name == name)?.Value ?? 0) - (equipped.BaseStats.FirstOrDefault(x => x.Name == name)?.Value ?? 0);
            if (d == 0) continue;
            ImGui.TextColored(d > 0 ? good : bad, $"  {d:+#;-#} {name}");
            any = true;
        }
        if (!any) ImGui.TextColored(ColTextDim, "  " + Loc.T("Mesmos atributos base."));
        ImGui.TextColored(ColTextDim, "  " + Loc.T("(atributos base, sem matérias)"));
    }

    private void DrawBisChecklistCard(BisSlotRef bisSlot, GearSlotInfo? equippedSlot, SlotBisComparison comp, float dScale)
    {
        var lineH = ImGui.GetTextLineHeight();
        var cardH = MathF.Max(MathF.Round(56f * dScale), MathF.Round(lineH * 3f + 16f * dScale));
        var availW = ImGui.GetContentRegionAvail().X;
        var pos = ImGui.GetCursorScreenPos();
        var max = pos + new Vector2(availW, cardH);
        var dl = ImGui.GetWindowDrawList();

        ImGui.InvisibleButton($"##bisSlot_{bisSlot.SlotIndex}", new Vector2(availW, cardH));
        var hovered = ImGui.IsItemHovered();

        if (ImGui.BeginPopupContextItem($"##bisCtx_{bisSlot.SlotIndex}"))
        {
            ImGui.TextColored(ColGold, bisSlot.ItemName);
            ImGui.Separator();
            if (ImGui.MenuItem(Loc.T("Experimentar no palco"))) TryOnOnStage(bisSlot.ItemId, bisSlot.ItemName);
            if (ImGui.MenuItem(Loc.T("Procurar Item (Item Search)"))) _gameData.SearchForItem(bisSlot.ItemId);
            if (ImGui.MenuItem(Loc.T("Copiar Nome do Item BiS")))
            {
                ImGui.SetClipboardText(bisSlot.ItemName);
                ShowToast(Loc.T("Copiado: {0}", bisSlot.ItemName));
            }
            ImGui.EndPopup();
        }

        var accentCol = comp.Status switch
        {
            BisMatchStatus.ItemAndMeldsBis => new Vector4(0.32f, 0.90f, 0.56f, 0.95f),
            BisMatchStatus.ItemBisMeldsDiffer => new Vector4(0.95f, 0.78f, 0.34f, 0.95f),
            _ => new Vector4(0.92f, 0.44f, 0.44f, 0.72f),
        };
        var borderCol = comp.Status switch
        {
            BisMatchStatus.ItemAndMeldsBis => new Vector4(0.28f, 0.85f, 0.50f, 0.55f),
            BisMatchStatus.ItemBisMeldsDiffer => new Vector4(0.95f, 0.76f, 0.28f, 0.55f),
            _ => hovered ? ColGlassHairlineGold : ColBorder,
        };

        dl.AddRectFilled(pos, max, ImGui.ColorConvertFloat4ToU32(hovered ? ColBgCardHover : ColBgCard), 7f);
        dl.AddRect(pos, max, ImGui.ColorConvertFloat4ToU32(borderCol), 7f, ImDrawFlags.None, hovered || comp.Status != BisMatchStatus.NotBis ? 1.15f : 0.9f);

        // Sleek inset 2.5px status accent line
        var insetY = MathF.Round(8f * dScale);
        var barX = pos.X + MathF.Round(5f * dScale);
        dl.AddLine(new Vector2(barX, pos.Y + insetY), new Vector2(barX, max.Y - insetY),
            ImGui.ColorConvertFloat4ToU32(accentCol), 2.2f);

        var iconSz = MathF.Round(34f * dScale);
        var iconMin = new Vector2(pos.X + MathF.Round(12f * dScale), pos.Y + (cardH - iconSz) * 0.5f);
        var iconMax = iconMin + new Vector2(iconSz, iconSz);
        var rarityCol = GameDataService.GetRarityColor(bisSlot.Rarity);
        dl.AddRectFilled(iconMin, iconMax, ImGui.ColorConvertFloat4ToU32(new Vector4(0.03f, 0.04f, 0.06f, 0.85f)), 5f);
        if (bisSlot.IconId > 0)
        {
            var wrap = _textureProvider.TryGetIcon(bisSlot.IconId, false, true);
            if (wrap != null) dl.AddImage(wrap.Handle, iconMin + new Vector2(1, 1), iconMax - new Vector2(1, 1));
        }
        dl.AddRect(iconMin, iconMax, ImGui.ColorConvertFloat4ToU32(rarityCol), 5f, ImDrawFlags.None, 1.25f);

        var textX = iconMax.X + MathF.Round(9f * dScale);
        var rightPad = MathF.Round(7f * dScale);
        var line1Y = pos.Y + MathF.Round(4.5f * dScale);
        var line2Y = line1Y + lineH + MathF.Round(1.5f * dScale);
        var line3Y = max.Y - lineH - MathF.Round(4.5f * dScale);

        // Missing from this gearset but owned somewhere (inventory, Armoury Chest, dresser...): say where instead of "missing".
        var owned = comp.Status == BisMatchStatus.NotBis ? _gameData.FindItemLocations(bisSlot.ItemId) : [];
        var (statusTag, tagFg, tagBg) = comp.Status switch
        {
            BisMatchStatus.ItemAndMeldsBis => ("BiS OK", new Vector4(0.45f, 1.0f, 0.65f, 1f), new Vector4(0.12f, 0.42f, 0.24f, 0.56f)),
            BisMatchStatus.ItemBisMeldsDiffer => ("Meld", new Vector4(1.0f, 0.88f, 0.44f, 1f), new Vector4(0.46f, 0.34f, 0.10f, 0.56f)),
            _ when owned.Count > 0 => (Loc.T("Você tem"), new Vector4(0.56f, 0.80f, 1.0f, 1f), new Vector4(0.12f, 0.24f, 0.42f, 0.56f)),
            _ => (Loc.T("Falta"), new Vector4(0.98f, 0.56f, 0.52f, 1f), new Vector4(0.42f, 0.14f, 0.14f, 0.44f)),
        };

        var tagW = DrawFf80BadgePill(dl, new Vector2(max.X - rightPad, line1Y - 1f), statusTag,
            tagFg, tagBg, new Vector4(tagFg.X, tagFg.Y, tagFg.Z, 0.52f), dScale);
        var maxNameW = Math.Max(50f, max.X - rightPad - tagW - 8f * dScale - textX);
        AddTextFit(dl, new Vector2(textX, line1Y), ImGui.ColorConvertFloat4ToU32(rarityCol), bisSlot.ItemName, maxNameW);
        // slot names are stored as pt-BR source keys (also in cached BiS sheets): translate when shown
        var slotLabel = Loc.T(bisSlot.SlotName);
        var line2 = owned.Count > 0 ? $"{slotLabel} • i{bisSlot.ItemLevel} • {string.Join(", ", owned)}" : $"{slotLabel} • i{bisSlot.ItemLevel}";
        AddTextFit(dl, new Vector2(textX, line2Y), ImGui.ColorConvertFloat4ToU32(ColTextDim), line2, Math.Max(40f, max.X - rightPad - textX));

        var meldsText = comp.MeldChecklist.Count > 0
            ? string.Join("  |  ", comp.MeldChecklist.Select(m => $"{(m.Equipped ? "✓" : "•")} {m.Materia.ShortStat}"))
            : Loc.T("Sem matérias (ou Relic stats)");
        var meldsCol = comp.Status == BisMatchStatus.ItemAndMeldsBis
            ? new Vector4(0.45f, 0.92f, 0.62f, 1f)
            : new Vector4(0.88f, 0.80f, 0.58f, 1f);
        AddTextFit(dl, new Vector2(textX, line3Y), ImGui.ColorConvertFloat4ToU32(meldsCol), meldsText, Math.Max(40f, max.X - rightPad - textX));

        if (hovered && !ImGui.IsPopupOpen($"##bisCtx_{bisSlot.SlotIndex}"))
        {
            ImGui.BeginTooltip();
            ImGui.TextColored(rarityCol, $"{bisSlot.ItemName} (i{bisSlot.ItemLevel})");
            ImGui.TextColored(ColTextDim, Loc.T(bisSlot.SlotName));
            if (equippedSlot != null && equippedSlot.ItemId > 0)
            {
                ImGui.Separator();
                var same = equippedSlot.ItemId == bisSlot.ItemId;
                ImGui.TextColored(same ? new Vector4(0.4f, 0.95f, 0.6f, 1f) : new Vector4(1f, 0.55f, 0.45f, 1f),
                    same ? Loc.T("Você já está usando esta peça BiS!") : Loc.T("Equipado atual: {0} (i{1})", equippedSlot.ItemName, equippedSlot.ItemLevel));
                if (!same) DrawStatComparison(bisSlot, equippedSlot);
            }
            var where = _gameData.FindItemLocations(bisSlot.ItemId);
            if (where.Count > 0)
            {
                ImGui.Separator();
                ImGui.TextColored(new Vector4(0.56f, 0.80f, 1.0f, 1f), Loc.T("Você tem esta peça em: {0}", string.Join(", ", where)));
            }
            if (comp.MeldChecklist.Count > 0)
            {
                ImGui.Separator();
                ImGui.TextColored(ColGold, Loc.T("Matérias Recomendadas:"));
                foreach (var (m, hasIt) in comp.MeldChecklist)
                {
                    var mc = hasIt ? new Vector4(0.42f, 0.95f, 0.60f, 1f) : new Vector4(0.96f, 0.78f, 0.38f, 1f);
                    ImGui.TextColored(mc, $"• {(hasIt ? "[OK]" : Loc.T("[FALTA]"))} {m.ShortStat} — {m.Name}");
                }
            }
            ImGui.Spacing();
            ImGui.TextColored(ColTextDim, Loc.T("Clique direito: Experimentar no palco / Procurar / Copiar"));
            ImGui.EndTooltip();
        }
    }
}
