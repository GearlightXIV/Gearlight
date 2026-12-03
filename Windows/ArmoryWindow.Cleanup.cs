using System.Numerics;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game;
using Gearlight.Localization;
using Gearlight.Rendering;
using Gearlight.Services;

namespace Gearlight.Windows;

/// <summary>
/// CLEANUP drawer (main nav): how full each Armoury Chest page is, and every piece no gearset uses, sorted into
/// outdated / no gearset / better than a gearset (<see cref="GameDataService.BuildCleanupReport"/>). "Discard" picks
/// the game's own item menu entry, so the game asks for confirmation (shown by the prompt mirror).
/// </summary>
public sealed partial class ArmoryWindow
{
    private CleanupReport? _cleanup;
    private DateTime _cleanupAt = DateTime.MinValue;
    private CleanupKind _cleanupTab = CleanupKind.Outdated;

    private void DrawCleanupDrawer(float dScale)
    {
        DrawFf80DrawerHeader(Loc.T("LIMPEZA"), dScale);

        // the report is cheap (a few hundred slots) but not free: refresh it every 1.5 s while the drawer is open
        if (_cleanup == null || DateTime.UtcNow - _cleanupAt > TimeSpan.FromSeconds(1.5))
        {
            _cleanup = _gameData.BuildCleanupReport();
            _cleanupAt = DateTime.UtcNow;
        }
        var report = _cleanup;

        DrawFf80SectionDivider(Loc.T("Espaço no Armoury"), dScale);
        DrawArmouryPages(report.Pages, dScale);

        var unused = report.Items.Count;
        ImGui.TextColored(ColTextDim, Loc.T("{0} peças em gearsets · {1} sem uso", report.InGearsets, unused));

        // tabs
        (CleanupKind Kind, string Label)[] tabs =
        [
            (CleanupKind.Outdated, Loc.T("Superadas")),
            (CleanupKind.NoGearset, Loc.T("Sem gearset")),
            (CleanupKind.Upgrade, Loc.T("Melhores")),
        ];
        var availW = ImGui.GetContentRegionAvail().X;
        var gap = MathF.Round(4f * dScale);
        var tabW = MathF.Floor((availW - gap * (tabs.Length - 1)) / tabs.Length);
        var tabH = MathF.Round(ImGui.GetFrameHeight());
        for (var i = 0; i < tabs.Length; i++)
        {
            if (i > 0) ImGui.SameLine(0, gap);
            var n = report.Items.Count(x => x.Kind == tabs[i].Kind);
            if (DrawFf80TabButton($"##cleanTab{i}", $"{tabs[i].Label} ({n})", new Vector2(tabW, tabH), dScale, _cleanupTab == tabs[i].Kind))
                _cleanupTab = tabs[i].Kind;
        }
        ImGui.PushTextWrapPos(0f);
        ImGui.TextColored(ColTextDim, _cleanupTab switch
        {
            CleanupKind.Outdated => Loc.T("Nenhum gearset usa estas peças e todo job que pode vesti-las já tem algo igual ou melhor."),
            CleanupKind.NoGearset => Loc.T("Peças de jobs sem gearset. Podem ser úteis para upar esses jobs."),
            _ => Loc.T("Melhores que o que algum gearset usa nesse slot: vale equipar e salvar o gearset."),
        });
        ImGui.PopTextWrapPos();

        var list = report.Items.Where(x => x.Kind == _cleanupTab).ToList();
        ImGui.PushStyleColor(ImGuiCol.ChildBg, ColGlassWell);
        // inner margin: the first row sat flush against the list's top edge
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(MathF.Round(6f * dScale), MathF.Round(7f * dScale)));
        var listOpen = ImGui.BeginChild("##CleanupList", new Vector2(availW, 0f), false, ImGuiWindowFlags.AlwaysUseWindowPadding);
        ImGui.PopStyleVar();
        if (listOpen)
        {
            if (list.Count == 0)
                ImGui.TextColored(ColTextDim, Loc.T("Nada aqui."));
            foreach (var it in list)
                DrawCleanupRow(it, dScale);
        }
        ImGui.EndChild();
        ImGui.PopStyleColor();
    }

    private void DrawArmouryPages(List<ArmouryPage> pages, float dScale)
    {
        if (pages.Count == 0)
        {
            ImGui.TextColored(ColTextDim, Loc.T("O Armoury ainda não foi carregado."));
            return;
        }
        var dl = ImGui.GetWindowDrawList();
        const int cols = 3;
        var availW = ImGui.GetContentRegionAvail().X;
        var gap = MathF.Round(6f * dScale);
        var cellW = (availW - gap * (cols - 1)) / cols;
        var lineH = ImGui.GetTextLineHeight();
        var cellH = MathF.Round(lineH + 7f * dScale);
        var start = ImGui.GetCursorScreenPos();
        for (var i = 0; i < pages.Count; i++)
        {
            var p = pages[i];
            var pos = start + new Vector2((i % cols) * (cellW + gap), (i / cols) * (cellH + 2f * dScale));
            var fill = p.Size > 0 ? (float)p.Used / p.Size : 0f;
            var col = fill >= 0.9f ? new Vector4(1f, 0.45f, 0.40f, 1f) : fill >= 0.75f ? new Vector4(1f, 0.78f, 0.40f, 1f) : ColTextDim;
            var label = p.EquipSlot == 11 ? Loc.T("Anéis") : WardrobeSlotName(p.EquipSlot);
            var count = $"{p.Used}/{p.Size}";
            var cw = ImGui.CalcTextSize(count).X;
            dl.PushClipRect(pos, pos + new Vector2(cellW - cw - 4f, cellH), true);
            dl.AddText(pos, ImGui.ColorConvertFloat4ToU32(ColTextDim), label);
            dl.PopClipRect();
            dl.AddText(new Vector2(pos.X + cellW - cw, pos.Y), ImGui.ColorConvertFloat4ToU32(col), count);
            var barY = pos.Y + lineH + 2f * dScale;
            dl.AddRectFilled(new Vector2(pos.X, barY), new Vector2(pos.X + cellW, barY + 3f * dScale), ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0.10f)), 2f);
            dl.AddRectFilled(new Vector2(pos.X, barY), new Vector2(pos.X + cellW * Math.Clamp(fill, 0f, 1f), barY + 3f * dScale), ImGui.ColorConvertFloat4ToU32(col with { W = 0.85f }), 2f);
        }
        var rows = (pages.Count + cols - 1) / cols;
        ImGui.Dummy(new Vector2(availW, rows * (cellH + 2f * dScale)));
    }

    private void DrawCleanupRow(CleanupItem it, float dScale)
    {
        ImGui.PushID($"{(int)it.Container}_{it.ContainerSlot}");
        var dl = ImGui.GetWindowDrawList();
        var rowStart = ImGui.GetCursorScreenPos();
        var availW = ImGui.GetContentRegionAvail().X;
        // icon as tall as the two text lines (name + item level), so they line up with it
        var iconSz = MathF.Round(MathF.Max(32f * dScale, ImGui.GetTextLineHeight() * 2f + ImGui.GetStyle().ItemSpacing.Y));
        var rarityCol = GameDataService.GetRarityColor(it.Rarity);

        if (_textureProvider.TryGetIcon(it.Icon, it.Hq, false) is { } icon)
            ImGui.Image(icon.Handle, new Vector2(iconSz));
        else
            ImGui.Dummy(new Vector2(iconSz));
        dl.AddRect(rowStart, rowStart + new Vector2(iconSz), ImGui.ColorConvertFloat4ToU32(rarityCol with { W = 0.7f }), 3f * dScale);

        var canDiscard = it.Kind != CleanupKind.Upgrade;
        var btnSz = MathF.Round(26f * dScale);
        var btnW = canDiscard ? btnSz : 0f;

        // small symbol badges (Armoire / materia / duplicate) beside the discard button; each explains itself on hover
        var badges = new List<(Action<ImDrawListPtr, Vector2, float, uint> Glyph, Vector4 Col, string Tip)>();
        if (it.InArmoire)
            badges.Add((DrawArmoireGlyph, ColGold, Loc.T("Já tem uma cópia guardada no Armoire: descartar esta não perde o visual.")));
        else if (it.ArmoireEligible)
            badges.Add((DrawArmoireGlyph, ColGlamour, Loc.T("Pode ser guardada no Armoire (no quarto da estalagem) sem ocupar espaço.")));
        if (it.InDresser)
            badges.Add((DrawDresserGlyph, ColGlamour, Loc.T("Já tem uma cópia no Glamour Dresser: descartar esta não perde o visual.")));
        if (it.MateriaCount > 0)
            badges.Add((DrawMateriaGlyph, new Vector4(0.55f, 0.85f, 1f, 1f), Loc.T("Tem {0} matéria(s): descartar perde as matérias.", it.MateriaCount)));
        if (it.Duplicate)
            badges.Add((DrawDuplicateGlyph, ColGold, Loc.T("Você tem mais de uma cópia desta peça.")));
        var badgeSz = MathF.Round(20f * dScale);
        var badgeGap = MathF.Round(4f * dScale);
        var badgesW = badges.Count == 0 ? 0f : badges.Count * badgeSz + (badges.Count - 1) * badgeGap + 8f * dScale;

        ImGui.SameLine();
        ImGui.BeginGroup();
        var textW = availW - iconSz - btnW - ImGui.GetStyle().ItemSpacing.X * 3f;
        var textPos = ImGui.GetCursorScreenPos();
        var lineH = ImGui.GetTextLineHeightWithSpacing();
        // name and item level stop before the badges (cut with "…"; the tooltip has the full name)
        var nameW = MathF.Max(20f, textW - badgesW);
        ImGui.PushClipRect(textPos, textPos + new Vector2(textW, lineH), true);
        TextColoredFit(rarityCol, it.Hq ? $"{it.Name} " : it.Name, nameW);
        ImGui.PopClipRect();
        var where = it.Container is >= InventoryType.Inventory1 and <= InventoryType.Inventory4 ? Loc.T("Inventário") : Loc.T("Armoury");
        var line2 = ImGui.GetCursorScreenPos();
        ImGui.PushClipRect(line2, line2 + new Vector2(nameW, lineH), true);
        TextColoredFit(ColTextDim, $"ILV {it.ItemLevel} · {where}", nameW);
        ImGui.PopClipRect();
        ImGui.EndGroup();
        var textHovered = ImGui.IsItemHovered();

        // the two text lines (Axis font) can be taller than the icon: centre badges and the button on the real row
        // height, and start the next row below it (using the icon height made the button sit off-centre / overlap)
        var rowH = MathF.Max(iconSz, ImGui.GetItemRectMax().Y - rowStart.Y);
        var midY = MathF.Round(rowStart.Y + rowH * 0.5f);
        var badgeHovered = false;
        if (badges.Count > 0)
        {
            var bx = rowStart.X + availW - btnW - (canDiscard ? 8f * dScale : 0f) - (badgesW - 8f * dScale);
            foreach (var (glyph, col, tip) in badges)
            {
                var bMin = new Vector2(MathF.Round(bx), MathF.Round(midY - badgeSz * 0.5f));
                var bMax = bMin + new Vector2(badgeSz);
                var hov = ImGui.IsMouseHoveringRect(bMin, bMax);
                // plain symbols (no frame): they're information, only the discard button is a button
                glyph(dl, bMin + new Vector2(badgeSz * 0.5f), badgeSz, ImGui.ColorConvertFloat4ToU32(col with { W = hov ? 1f : 0.85f }));
                if (hov)
                {
                    badgeHovered = true;
                    ImGui.SetTooltip(tip);
                }
                bx += badgeSz + badgeGap;
            }
        }
        if (textHovered && !badgeHovered)
            ImGui.SetTooltip($"{it.Name}\n{it.Reason}");

        if (canDiscard)
        {
            var c = new Vector2(rowStart.X + availW - btnSz * 0.5f, midY);
            if (DrawGlassIconButton(dl, "##discard", c, btnSz, false,
                    Loc.T("Descartar") + "\n" + Loc.T("Usa o \"Descartar\" do próprio jogo: ele pede confirmação antes."), DrawDiscardGlyph))
            {
                if (_gearActions.DiscardItem(it.Container, it.ContainerSlot))
                    ShowToast(Loc.T("Confirme o descarte na pergunta do jogo."));
                else
                    ShowToast(Loc.T("Não deu para abrir o menu deste item."));
                _cleanupAt = DateTime.MinValue;
            }
        }
        ImGui.SetCursorScreenPos(new Vector2(rowStart.X, rowStart.Y + rowH));

        ImGui.Dummy(new Vector2(1f, 3f * dScale));
        ImGui.PopID();
    }

    // Tiny glyphs are pixel art (Rendering/PixelGlyphs.cs): sharp at 10–14 px where vector shapes looked blurry.

    /// <summary>Wardrobe glyph (Armoire): cabinet with two doors and knobs.</summary>
    private static void DrawArmoireGlyph(ImDrawListPtr dl, Vector2 c, float sz, uint col)
    {
        var cx = MathF.Round(c.X);
        var cy = MathF.Round(c.Y);
        var hw = MathF.Round(sz * 0.24f);
        var hh = MathF.Round(sz * 0.30f);
        PixelGlyphs.Rect(dl, cx - hw, cy - hh, cx + hw + 1f, cy + hh + 1f, col);
        dl.AddRectFilled(new Vector2(cx, cy - hh), new Vector2(cx + 1f, cy + hh + 1f), col); // door split
        dl.AddRectFilled(new Vector2(cx - 2f, cy), new Vector2(cx - 1f, cy + 2f), col);       // knobs
        dl.AddRectFilled(new Vector2(cx + 2f, cy), new Vector2(cx + 3f, cy + 2f), col);
    }

    /// <summary>Glamour Dresser glyph: a low chest of three drawers with knobs and little feet (the Armoire is the tall two-door one).</summary>
    private static void DrawDresserGlyph(ImDrawListPtr dl, Vector2 c, float sz, uint col)
    {
        var cx = MathF.Round(c.X);
        var cy = MathF.Round(c.Y) - 1f;
        var hw = MathF.Round(sz * 0.30f);
        var hh = MathF.Round(sz * 0.24f);
        float x0 = cx - hw, x1 = cx + hw + 1f, y0 = cy - hh, y1 = cy + hh + 1f;
        PixelGlyphs.Rect(dl, x0, y0, x1, y1, col);
        var step = (y1 - y0) / 3f;
        for (var d = 0; d < 3; d++)
        {
            var top = MathF.Round(y0 + step * d);
            if (d > 0) dl.AddRectFilled(new Vector2(x0, top), new Vector2(x1, top + 1f), col); // drawer split
            var mid = MathF.Round(y0 + step * (d + 0.5f));
            dl.AddRectFilled(new Vector2(cx - 1f, mid), new Vector2(cx + 2f, mid + 1f), col);  // knob
        }
        dl.AddRectFilled(new Vector2(x0 + 1f, y1), new Vector2(x0 + 2f, y1 + 2f), col);       // feet
        dl.AddRectFilled(new Vector2(x1 - 2f, y1), new Vector2(x1 - 1f, y1 + 2f), col);
    }

    /// <summary>Materia glyph: a solid pixel diamond.</summary>
    private static void DrawMateriaGlyph(ImDrawListPtr dl, Vector2 c, float sz, uint col)
        => PixelGlyphs.Diamond(dl, c, sz * 0.28f, col);

    /// <summary>Duplicate glyph: two overlapping squares (the front one solid-backed so it reads as on top).</summary>
    private static void DrawDuplicateGlyph(ImDrawListPtr dl, Vector2 c, float sz, uint col)
    {
        var cx = MathF.Round(c.X);
        var cy = MathF.Round(c.Y);
        var s = MathF.Round(sz * 0.38f); // square side
        var o = MathF.Round(sz * 0.12f); // offset between them
        var bx = cx - MathF.Round((s + o) * 0.5f);
        var by = cy - MathF.Round((s + o) * 0.5f);
        PixelGlyphs.Rect(dl, bx, by, bx + s, by + s, col);                     // back
        dl.AddRectFilled(new Vector2(bx + o, by + o), new Vector2(bx + o + s, by + o + s), ImGui.ColorConvertFloat4ToU32(new Vector4(0.03f, 0.04f, 0.06f, 1f)));
        PixelGlyphs.Rect(dl, bx + o, by + o, bx + o + s, by + o + s, col);     // front
    }

    /// <summary>Trash can glyph (discard), soft red, pixel art.</summary>
    private static void DrawDiscardGlyph(ImDrawListPtr dl, Vector2 c, float sz, uint _)
    {
        var col = ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 0.60f, 0.54f, 0.95f));
        var cx = MathF.Round(c.X);
        var cy = MathF.Round(c.Y);
        var hw = MathF.Round(sz * 0.17f);  // body half width
        var lidY = cy - MathF.Round(sz * 0.20f);
        var botY = cy + MathF.Round(sz * 0.22f);
        // handle, lid (2 px bar wider than the body)
        dl.AddRectFilled(new Vector2(cx - 2f, lidY - 2f), new Vector2(cx + 2f, lidY), col);
        dl.AddRectFilled(new Vector2(cx - hw - 2f, lidY), new Vector2(cx + hw + 2f, lidY + 2f), col);
        // body outline and two ribs
        PixelGlyphs.Rect(dl, cx - hw, lidY + 3f, cx + hw, botY, col);
        dl.AddRectFilled(new Vector2(cx - 2f, lidY + 6f), new Vector2(cx - 1f, botY - 3f), col);
        dl.AddRectFilled(new Vector2(cx + 1f, lidY + 6f), new Vector2(cx + 2f, botY - 3f), col);
    }
}
