using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Gearlight.Localization;
using Gearlight.Rendering;
using Gearlight.Services;

namespace Gearlight.Windows;

/// <summary>
/// HUD «title»: click opens a title picker (unlocked titles, search, "no title"); when Honorific is installed a pencil
/// button beside the title opens Honorific's editor for the custom title.
/// </summary>
public sealed partial class ArmoryWindow
{
    private const string TitlePickerId = "##TitlePicker";
    private string _titleSearch = string.Empty;
    private DateTime _titleRefreshAt = DateTime.MinValue;

    private void DrawTitleMenu()
    {
        if (_titleRefreshAt != DateTime.MinValue && DateTime.UtcNow >= _titleRefreshAt)
        {
            _titleRefreshAt = DateTime.MinValue;
            RefreshData(selectEquipped: false); // pick up the new title after the server confirms it
        }

        if (_backdropRenderer.LastTitleRect is not { } rect) return;
        var dl = ImGui.GetWindowDrawList();

        // title hit area
        ImGui.SetCursorScreenPos(rect.Min - new Vector2(4f, 2f));
        var clicked = ImGui.InvisibleButton("##HudTitle", rect.Max - rect.Min + new Vector2(8f, 4f));
        if (ImGui.IsItemHovered())
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            dl.AddLine(new Vector2(rect.Min.X, rect.Max.Y + 1f), new Vector2(rect.Max.X, rect.Max.Y + 1f),
                ImGui.ColorConvertFloat4ToU32(ColGold with { W = 0.6f }), 1f);
            ImGui.SetTooltip(Loc.T("Clique para escolher um título"));
        }
        if (clicked)
        {
            _titleSearch = string.Empty;
            ImGui.OpenPopup(TitlePickerId);
        }

        // pencil (Honorific custom title) to the left of the title
        if (_honorific.IsAvailable)
        {
            var h = rect.Max.Y - rect.Min.Y;
            var sz = MathF.Round(h + 4f);
            var pMin = new Vector2(rect.Min.X - sz - 6f, rect.Min.Y + (h - sz) * 0.5f);
            ImGui.SetCursorScreenPos(pMin);
            var penClicked = ImGui.InvisibleButton("##HudTitleEdit", new Vector2(sz));
            var penHov = ImGui.IsItemHovered();
            var c = pMin + new Vector2(sz * 0.5f);
            dl.AddCircleFilled(c, sz * 0.5f, ImGui.ColorConvertFloat4ToU32(penHov ? new Vector4(0.24f, 0.20f, 0.12f, 0.85f) : new Vector4(0.04f, 0.05f, 0.08f, 0.55f)), 20);
            dl.AddCircle(c, sz * 0.5f, ImGui.ColorConvertFloat4ToU32(penHov ? ColGold : ColGoldMuted with { W = 0.55f }), 20, 1f);
            DrawPencilGlyph(dl, c, sz * 0.30f, ImGui.ColorConvertFloat4ToU32(penHov ? ColGold : ColIvory));
            if (penHov) ImGui.SetTooltip(Loc.T("Editar título personalizado (Honorific)"));
            if (penClicked) _honorific.OpenEditor();
        }

        // picker popup, right-aligned under the title
        // Same frame as the pose/emote picker (rounding, padding, colors).
        var scale = ImGuiHelpers.GlobalScale;
        ImGui.SetNextWindowPos(new Vector2(rect.Max.X, rect.Max.Y + 8f), ImGuiCond.Appearing, new Vector2(1f, 0f));
        ImGui.SetNextWindowSize(new Vector2(MathF.Round(330f * scale), MathF.Round(420f * scale)), ImGuiCond.Appearing);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 12f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10f, 10f) * scale);
        ImGui.PushStyleColor(ImGuiCol.PopupBg, new Vector4(0.035f, 0.042f, 0.062f, 0.96f));
        ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(0.92f, 0.85f, 0.66f, 0.34f));
        if (ImGui.BeginPopup(TitlePickerId, ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoScrollbar))
        {
            DrawTitlePickerContents(scale);
            ImGui.EndPopup();
        }
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar(2);
    }

    private void DrawTitlePickerContents(float scale)
    {
        var titles = _gameData.GetUnlockedTitles();

        // Header like the drawers: gold diamond + Jupiter title, count in Miedinger.
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var headerH = MathF.Round(24f * scale);
        StageBackdropRenderer.DrawDiamondFilled(dl, new Vector2(pos.X + 4f * scale, pos.Y + headerH * 0.5f), 2.8f * scale,
            ImGui.ColorConvertFloat4ToU32(ColGold));
        using (_fonts.JupiterHeader.Push())
        {
            var fs = ImGui.GetFontSize();
            DrawTitleWithCount(dl, new Vector2(pos.X + 12f * scale, pos.Y + (headerH - fs) * 0.5f), fs,
                ImGui.ColorConvertFloat4ToU32(ColGold), Loc.T("TÍTULOS"), titles?.Count ?? -1, 0.38f);
        }
        ImGui.Dummy(new Vector2(1f, headerH + 4f * scale));

        ImGui.SetNextItemWidth(-1);
        if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
        ImGui.InputTextWithHint("##TitleSearch", Loc.T("Buscar título..."), ref _titleSearch, 48);
        ImGui.Dummy(new Vector2(1f, 2f * scale));

        if (titles == null)
        {
            ImGui.TextColored(ColTextDim, Loc.T("Carregando títulos..."));
            return;
        }

        var current = _currentProfile?.TitleId ?? 0;
        if (ImGui.BeginChild("##TitleList", Vector2.Zero, false))
        {
            if (string.IsNullOrWhiteSpace(_titleSearch) && DrawTitleRow("##title_none", Loc.T("— Sem título —"), null, current == 0, scale))
                PickTitle(0);

            foreach (var t in titles)
            {
                if (!string.IsNullOrWhiteSpace(_titleSearch) && !t.Name.Contains(_titleSearch, StringComparison.OrdinalIgnoreCase)) continue;
                if (DrawTitleRow($"##title_{t.Id}", t.Name, t.IsPrefix ? Loc.T("PREFIXO") : Loc.T("SUFIXO"), t.Id == current, scale))
                    PickTitle(t.Id);
            }
        }
        ImGui.EndChild();
    }

    /// <summary>Picker row in the plugin's style: gold hover wash, gold bar + text on the current title, PREFIX/SUFFIX tag.</summary>
    private bool DrawTitleRow(string id, string name, string? tag, bool selected, float scale)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var w = ImGui.GetContentRegionAvail().X;
        var h = MathF.Round(26f * scale);
        var clicked = ImGui.InvisibleButton(id, new Vector2(w, h));
        var hov = ImGui.IsItemHovered();
        var max = pos + new Vector2(w, h);

        if (selected || hov)
            dl.AddRectFilled(pos, max, ImGui.ColorConvertFloat4ToU32(
                selected ? new Vector4(0.30f, 0.24f, 0.12f, 0.42f) : new Vector4(0.92f, 0.85f, 0.66f, 0.08f)), 5f * scale);
        if (selected)
            dl.AddRectFilled(new Vector2(pos.X, pos.Y + 4f * scale), new Vector2(pos.X + 2.5f * scale, max.Y - 4f * scale),
                ImGui.ColorConvertFloat4ToU32(ColGold), 1.5f * scale);
        else
            dl.AddLine(new Vector2(pos.X + 8f * scale, max.Y - 0.5f), new Vector2(max.X - 8f * scale, max.Y - 0.5f),
                ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0.04f)), 1f);

        var tagW = 0f;
        if (tag != null)
        {
            using (_fonts.MiedingerSmall.Push())
            {
                var ts = ImGui.CalcTextSize(tag);
                tagW = ts.X + 10f * scale;
                dl.AddText(new Vector2(MathF.Round(max.X - 8f * scale - ts.X), MathF.Round(pos.Y + (h - ts.Y) * 0.5f)),
                    ImGui.ColorConvertFloat4ToU32(ColGoldMuted with { W = selected || hov ? 0.85f : 0.45f }), tag);
            }
        }

        var textCol = selected ? ColGold : hov ? new Vector4(1.0f, 0.95f, 0.82f, 1f) : ColIvory;
        var label = TruncateText(name, w - 22f * scale - tagW, "...");
        var lh = ImGui.GetTextLineHeight();
        dl.AddText(new Vector2(MathF.Round(pos.X + 12f * scale), MathF.Round(pos.Y + (h - lh) * 0.5f)),
            ImGui.ColorConvertFloat4ToU32(textCol), label);

        if (hov) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        return clicked;
    }

    private void PickTitle(ushort id)
    {
        _gameData.SetTitle(id);
        _titleRefreshAt = DateTime.UtcNow.AddSeconds(1.2);
        ImGui.CloseCurrentPopup();
    }

    /// <summary>Small diagonal pencil glyph.</summary>
    private static void DrawPencilGlyph(ImDrawListPtr dl, Vector2 c, float r, uint col)
    {
        var dir = Vector2.Normalize(new Vector2(1f, -1f));
        var perp = new Vector2(dir.Y, -dir.X) * -1f;
        var tip = c - dir * r * 1.25f;
        var back = c + dir * r * 1.15f;
        var w = r * 0.34f;
        dl.AddQuadFilled(back + perp * w, back - perp * w, tip + dir * r * 0.55f - perp * w, tip + dir * r * 0.55f + perp * w, col);
        dl.AddTriangleFilled(tip + dir * r * 0.55f + perp * w, tip + dir * r * 0.55f - perp * w, tip, col);
    }
}
