using Gearlight.Rendering;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Gearlight.Localization;
using Gearlight.Services;

namespace Gearlight.Windows;

/// <summary>
/// Bottom-strip pose/emote picker: a combo-like button that opens an icon grid (Portrait poses | Emotes) with search,
/// hover tooltips (name + command) and the active entry outlined in gold. Icons load only while visible.
/// </summary>
public sealed partial class ArmoryWindow
{
    private const string QuickPosePopupId = "##QuickPosePopup";
    private string _quickPoseSearch = string.Empty;
    private int _quickPoseTab; // 0 = poses, 1 = emotes, 2 = facial expressions
    private bool _quickPoseFavOnly;

    private void DrawQuickPosePicker(List<PoseOption> poses, PoseOption? activePose, EmoteTimelineOption? activeEmote, float width, float height, float uiScale)
    {
        var label = activeEmote?.Name ?? activePose?.Name ?? Loc.T("Postura de Batalha");
        var iconId = activeEmote?.IconId ?? activePose?.IconId ?? 0u;

        // Trigger: looks like the old combo, with the current icon on the left.
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton("##QuickPoseTrigger", new Vector2(width, height));
        var hov = ImGui.IsItemHovered();
        var dl = ImGui.GetWindowDrawList();
        var max = pos + new Vector2(width, height);
        var radius = height * 0.5f;
        dl.AddRectFilled(pos, max, ImGui.ColorConvertFloat4ToU32(hov ? new Vector4(0.16f, 0.18f, 0.24f, 0.58f) : new Vector4(0.08f, 0.10f, 0.14f, 0.42f)), radius);
        dl.AddRect(pos, max, ImGui.ColorConvertFloat4ToU32(new Vector4(0.94f, 0.95f, 0.99f, hov ? 0.30f : 0.16f)), radius, ImDrawFlags.None, 1f);

        var textX = pos.X + 10f * uiScale;
        if (iconId > 0 && _textureProvider.TryGetIcon(iconId) is { } icon)
        {
            var isz = height - 4f;
            var iMin = new Vector2(pos.X + 4f, pos.Y + 2f);
            dl.AddImageRounded(icon.Handle, iMin, iMin + new Vector2(isz), Vector2.Zero, Vector2.One, 0xFFFFFFFF, isz * 0.5f, ImDrawFlags.RoundCornersAll);
            textX = iMin.X + isz + 6f * uiScale;
        }
        var arrowW = 14f * uiScale;
        using (_fonts.MiedingerSmall.Push()) // same wide uppercase game font as the slot labels / HUD
        {
            var text = TruncateText(label.ToUpperInvariant(), max.X - arrowW - textX - 6f, "...");
            var ts = ImGui.CalcTextSize(text);
            var tp = new Vector2(MathF.Round(textX), MathF.Round(pos.Y + (height - ts.Y) * 0.5f));
            dl.AddText(tp, ImGui.ColorConvertFloat4ToU32(ColIvory), text);
            if (text != label.ToUpperInvariant()) ShowFullTextOnHover(tp, ts, label);
        }
        var ac = new Vector2(max.X - arrowW * 0.75f, pos.Y + height * 0.5f);
        dl.AddTriangleFilled(ac + new Vector2(-4f, -2f) * uiScale, ac + new Vector2(4f, -2f) * uiScale, ac + new Vector2(0f, 3f) * uiScale,
            ImGui.ColorConvertFloat4ToU32(ColTextDim));

        if (clicked)
        {
            _quickPoseTab = activeEmote != null ? 1 : 0;
            _quickPoseSearch = string.Empty;
            ImGui.OpenPopup(QuickPosePopupId);
        }

        // Popup grid, anchored right above the strip (wide enough so all 3 tabs never clip in any language).
        var dScale = Math.Clamp(uiScale * 0.68f, 0.96f, 1.08f);
        float tabsMinW;
        using (_fonts.MiedingerSmall.Push())
        {
            string[] tabLabels = [Loc.T("Poses de Retrato"), Loc.T("Emotes"), Loc.T("Expressões")];
            tabsMinW = tabLabels.Sum(t => ImGui.CalcTextSize(t.ToUpperInvariant()).X)
                       + MathF.Round(10f * dScale) * 2f * tabLabels.Length
                       + MathF.Round(5f * dScale) * (tabLabels.Length - 1)
                       + MathF.Round(24f * uiScale);
        }
        var popupSize = new Vector2(MathF.Round(MathF.Max(452f * uiScale, tabsMinW)), MathF.Round(392f * uiScale));
        ImGui.SetNextWindowPos(new Vector2(pos.X + width * 0.5f, pos.Y - 10f * uiScale), ImGuiCond.Always, new Vector2(0.5f, 1f));
        ImGui.SetNextWindowSize(popupSize, ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 12f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10f, 10f) * uiScale);
        ImGui.PushStyleColor(ImGuiCol.PopupBg, new Vector4(0.035f, 0.042f, 0.062f, 0.96f));
        ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(0.92f, 0.85f, 0.66f, 0.34f));
        if (ImGui.BeginPopup(QuickPosePopupId, ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoScrollbar))
        {
            DrawQuickPoseGrid(poses, activePose, activeEmote, uiScale);
            ImGui.EndPopup();
        }
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar(2);
    }

    private void DrawQuickPoseGrid(List<PoseOption> poses, PoseOption? activePose, EmoteTimelineOption? activeEmote, float uiScale)
    {
        var dScale = Math.Clamp(uiScale * 0.68f, 0.96f, 1.08f);
        DrawUnderlineTabs("qpTab", [Loc.T("Poses de Retrato"), Loc.T("Emotes"), Loc.T("Expressões")], ref _quickPoseTab, dScale);

        var favBtnW = _quickPoseTab != 2 ? MathF.Round(ImGui.GetFrameHeight() + 6f * uiScale) : 0f;
        ImGui.SetNextItemWidth(favBtnW > 0f ? -(favBtnW + 4f * uiScale) : -1f);
        if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
        ImGui.InputTextWithHint("##QuickPoseSearch", Loc.T("Buscar pose ou emote (/dance, /sit)..."), ref _quickPoseSearch, 48);
        if (favBtnW > 0f)
        {
            ImGui.SameLine(0, 4f * uiScale);
            var fPos = ImGui.GetCursorScreenPos();
            var fSize = new Vector2(favBtnW, ImGui.GetFrameHeight());
            if (ImGui.InvisibleButton("##QuickPoseFavOnly", fSize))
                _quickPoseFavOnly = !_quickPoseFavOnly;
            var fHov = ImGui.IsItemHovered();
            var fdl = ImGui.GetWindowDrawList();
            fdl.AddRectFilled(fPos, fPos + fSize, ImGui.ColorConvertFloat4ToU32(_quickPoseFavOnly
                ? new Vector4(0.32f, 0.25f, 0.10f, 0.90f)
                : fHov ? new Vector4(0.18f, 0.20f, 0.26f, 0.85f) : new Vector4(0.10f, 0.12f, 0.16f, 0.85f)), 6f);
            fdl.AddRect(fPos, fPos + fSize, ImGui.ColorConvertFloat4ToU32(_quickPoseFavOnly ? ColGold : new Vector4(0.92f, 0.85f, 0.66f, fHov ? 0.45f : 0.20f)), 6f);
            DrawStarGlyph(fdl, fPos + fSize * 0.5f, 6f * uiScale, ImGui.ColorConvertFloat4ToU32(_quickPoseFavOnly ? ColGold : ColTextDim));
            if (fHov)
                ImGui.SetTooltip(_quickPoseFavOnly ? Loc.T("Mostrando só favoritos (clique para ver todos)") : Loc.T("Filtrar só favoritos"));
        }
        var q = _quickPoseSearch.Trim();
        bool Match(string a, string b = "") =>
            q.Length == 0 || a.Contains(q, StringComparison.OrdinalIgnoreCase) || b.Contains(q, StringComparison.OrdinalIgnoreCase);

        if (!ImGui.BeginChild("##QuickPoseGridScroll", Vector2.Zero, false))
        {
            ImGui.EndChild();
            return;
        }

        var cell = MathF.Round(46f * uiScale);
        var gap = MathF.Round(6f * uiScale);
        var cols = Math.Max(1, (int)((ImGui.GetContentRegionAvail().X + gap) / (cell + gap)));
        var col = 0;

        void Cell(string id, string name, string command, uint icon, bool selected, Action onPick, bool hasVfx = false, bool isFavorite = false, Action? onToggleFavorite = null)
        {
            if (col > 0) ImGui.SameLine(0, gap);
            if (DrawIconCell(id, name, command, icon, selected, cell, hasVfx, isFavorite, onToggleFavorite)) onPick();
            col = (col + 1) % cols;
        }

        if (_quickPoseTab == 0)
        {
            var shownCount = 0;
            foreach (var p in poses.Where(p => Match(p.Name) && (!_quickPoseFavOnly || _config.FavoritePoses.Contains(p.RowId))))
            {
                shownCount++;
                var rowId = p.RowId;
                var fav = _config.FavoritePoses.Contains(rowId);
                Cell($"##qp_{p.RowId}", p.Name, string.Empty, p.IconId,
                    activeEmote == null && !_customPose.HasActivePose && p.RowId == activePose?.RowId,
                    () => _stageRenderer.SetPose(rowId),
                    isFavorite: fav,
                    onToggleFavorite: () => { if (!_config.FavoritePoses.Add(rowId)) _config.FavoritePoses.Remove(rowId); _config.Save(); });
            }
            if (shownCount == 0 && _quickPoseFavOnly)
                ImGui.TextWrapped(Loc.T("Nenhum favorito ainda (clique direito em um ícone para favoritar)."));
        }
        else if (_quickPoseTab == 2)
        {
            // Portrait expressions and facial emotes drive the same face (choosing one clears the other).
            var facialId = _stageRenderer.ActiveFacialTimelineId;
            ImGui.TextColored(ColGoldMuted, Loc.T("Retrato"));
            foreach (var ex in _gameData.Expressions)
            {
                var exName = Loc.T(ex.Name);
                if (!Match(exName)) continue;
                var rowId = ex.RowId;
                Cell($"##qx_{ex.RowId}", exName, string.Empty, ex.RowId == 0 ? NoneIconSentinel : ex.IconId,
                    facialId == 0 && ex.RowId == _config.SelectedExpressionId,
                    () => _stageRenderer.SetExpression(rowId));
            }

            if (col != 0) { ImGui.NewLine(); col = 0; }
            ImGui.Spacing();
            ImGui.TextColored(ColGoldMuted, Loc.T("Emotes de Rosto"));
            foreach (var fe in _gameData.FacialEmotes.Where(f => Match(f.Name, f.Command)))
            {
                var tl = fe.TimelineId;
                Cell($"##qf_{fe.TimelineId}", fe.Name, fe.Command, fe.IconId, fe.TimelineId == facialId,
                    () => _stageRenderer.SetFacialEmote(tl));
            }
        }
        else
        {
            var shownCount = 0;
            foreach (var e in _gameData.EmoteTimelines.Where(e => Match(e.Name, e.Command) && (!_quickPoseFavOnly || _config.FavoriteEmotes.Contains(e.TimelineId))))
            {
                shownCount++;
                var tl = e.TimelineId;
                var fav = _config.FavoriteEmotes.Contains(tl);
                Cell($"##qe_{e.TimelineId}", e.Name, e.Command, e.IconId,
                    e.TimelineId == activeEmote?.TimelineId,
                    () => _stageRenderer.SetEmoteTimeline(tl),
                    _gameData.EmoteHasVfx(e.TimelineId),
                    isFavorite: fav,
                    onToggleFavorite: () => { if (!_config.FavoriteEmotes.Add(tl)) _config.FavoriteEmotes.Remove(tl); _config.Save(); });
            }
            if (shownCount == 0 && _quickPoseFavOnly)
                ImGui.TextWrapped(Loc.T("Nenhum favorito ainda (clique direito em um ícone para favoritar)."));
        }

        ImGui.EndChild();
    }

    /// <summary>Icon id meaning "draw the ⊘ none glyph" (default / neutral options have no game icon).</summary>
    private const uint NoneIconSentinel = uint.MaxValue;

    /// <summary>One icon tile: game icon (or initials), gold outline when selected, hover lift + tooltip.</summary>
    private bool DrawIconCell(string id, string name, string command, uint iconId, bool selected, float size, bool hasVfx = false, bool isFavorite = false, Action? onToggleFavorite = null)
    {
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton(id, new Vector2(size));
        var hov = ImGui.IsItemHovered();
        if (onToggleFavorite != null && ImGui.IsItemClicked(ImGuiMouseButton.Right))
            onToggleFavorite();
        var max = pos + new Vector2(size);
        if (!ImGui.IsRectVisible(pos, max)) return clicked;

        var dl = ImGui.GetWindowDrawList();
        const float round = 8f;
        dl.AddRectFilled(pos, max, ImGui.ColorConvertFloat4ToU32(hov ? new Vector4(0.20f, 0.20f, 0.26f, 0.95f) : new Vector4(0.09f, 0.10f, 0.14f, 0.92f)), round);

        var inset = 3f;
        if (iconId == NoneIconSentinel)
        {
            // ⊘ "none": ring + diagonal slash, like the game's empty/none choices
            var c = pos + new Vector2(size * 0.5f);
            var r = size * 0.24f;
            var t = MathF.Max(1.5f, size * 0.055f);
            var col = ImGui.ColorConvertFloat4ToU32(hov || selected ? ColIvory : ColTextDim);
            dl.AddCircle(c, r, col, 32, t);
            var d = r * 0.7071f;
            dl.AddLine(c + new Vector2(-d, d), c + new Vector2(d, -d), col, t);
        }
        else if (iconId > 0 && _textureProvider.TryGetIcon(iconId) is { } icon)
        {
            dl.AddImageRounded(icon.Handle, pos + new Vector2(inset), max - new Vector2(inset), Vector2.Zero, Vector2.One,
                hov || selected ? 0xFFFFFFFF : ImGui.ColorConvertFloat4ToU32(new Vector4(0.86f, 0.86f, 0.86f, 1f)), round - 2f, ImDrawFlags.RoundCornersAll);
        }
        else
        {
            var initials = string.Concat(name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(w => char.ToUpperInvariant(w[0])));
            var ts = ImGui.CalcTextSize(initials);
            dl.AddText(new Vector2(MathF.Round(pos.X + (size - ts.X) * 0.5f), MathF.Round(pos.Y + (size - ts.Y) * 0.5f)), ImGui.ColorConvertFloat4ToU32(ColTextDim), initials);
        }

        var border = selected ? ColGold : hov ? new Vector4(0.97f, 0.97f, 0.95f, 0.70f) : new Vector4(0.92f, 0.85f, 0.66f, 0.18f);
        dl.AddRect(pos, max, ImGui.ColorConvertFloat4ToU32(border), round, ImDrawFlags.None, selected ? 2.2f : 1f);

        if (isFavorite)
        {
            var c = new Vector2(pos.X + 7f, pos.Y + 7f);
            dl.AddCircleFilled(c, 6f, ImGui.ColorConvertFloat4ToU32(new Vector4(0.04f, 0.05f, 0.08f, 0.85f)), 12);
            DrawStarGlyph(dl, c, 4.6f, ImGui.ColorConvertFloat4ToU32(ColGold));
        }

        if (hasVfx)
        {
            // ✦ corner badge: this emote has visual effects the 3D stage can't show
            var c = new Vector2(max.X - 7f, pos.Y + 7f);
            dl.AddCircleFilled(c, 6f, ImGui.ColorConvertFloat4ToU32(new Vector4(0.04f, 0.05f, 0.08f, 0.85f)), 12);
            DrawStarGlyph(dl, c, 4.6f, ImGui.ColorConvertFloat4ToU32(ColGold));
        }

        if (hov)
        {
            var tip = string.IsNullOrWhiteSpace(command) ? name : $"{name}\n{command}";
            if (hasVfx) tip += "\n" + Loc.T("Os efeitos visuais deste emote não aparecem no palco 3D.");
            if (onToggleFavorite != null)
                tip += "\n" + (isFavorite ? Loc.T("Clique direito: remover dos favoritos") : Loc.T("Clique direito: favoritar"));
            ImGui.SetTooltip(tip);
        }
        return clicked;
    }
}
