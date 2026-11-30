using Gearlight.Localization;
using System.Numerics;
using Gearlight.Rendering;
using Gearlight.Services;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;

namespace Gearlight.Windows;

/// <summary>Aba de atributos do personagem.</summary>
public sealed partial class ArmoryWindow
{
    private void DrawStatsTab(float dScale)
    {
        DrawFf80DrawerHeader("STATUS", dScale);

        var s = _currentStats;
        if (s == null)
        {
            ImGui.TextColored(ColTextDim, Loc.T("Dados de atributos indisponíveis."));
            return;
        }

        if (ImGui.BeginChild("##StatsScroll", Vector2.Zero, false))
        {
            var dl = ImGui.GetWindowDrawList();
            var lineH = ImGui.GetTextLineHeight();
            var sumH = MathF.Max(MathF.Round(44f * dScale), MathF.Round(lineH * 2f + 12f * dScale));
            var availW = ImGui.GetContentRegionAvail().X;
            var sumPos = ImGui.GetCursorScreenPos();
            var sumMax = sumPos + new Vector2(availW, sumH);

            dl.AddRectFilled(sumPos, sumMax, ImGui.ColorConvertFloat4ToU32(ColBgCardSelected), 7f);
            dl.AddRect(sumPos, sumMax, ImGui.ColorConvertFloat4ToU32(ColGlassHairlineGold), 7f);

            var padX = MathF.Round(10f * dScale);
            using (_fonts.MiedingerMedium.Push())
                StageBackdropRenderer.AddScaledTextShadow(dl, sumPos + new Vector2(padX, MathF.Round(5.5f * dScale)), ImGui.GetFontSize(),
                    ImGui.ColorConvertFloat4ToU32(ColGold), $"{s.JobName.ToUpperInvariant()}  ·  LV {s.Level}", 0.4f);
            dl.AddText(new Vector2(sumPos.X + padX, sumMax.Y - lineH - MathF.Round(5.5f * dScale)),
                ImGui.ColorConvertFloat4ToU32(ColIvory), Loc.T("Item Level Médio: {0}", s.AverageItemLevel));
            ImGui.Dummy(new Vector2(availW, sumH + 3f * dScale));

            DrawStatSection(Loc.T("Principais"), [
                ("HP", s.Hp), ("MP", s.Mp), ("Strength", s.Strength),
                ("Dexterity", s.Dexterity), ("Vitality", s.Vitality),
                ("Intelligence", s.Intelligence), ("Mind", s.Mind),
            ], dScale);

            DrawStatSection(Loc.T("Combate & Substats"), [
                ("Critical Hit", s.CriticalHit), ("Direct Hit", s.DirectHit),
                ("Determination", s.Determination), ("Skill Speed", s.SkillSpeed),
                ("Spell Speed", s.SpellSpeed), ("Tenacity", s.Tenacity), ("Piety", s.Piety),
            ], dScale);

            DrawStatSection(Loc.T("Defesa"), [("Defense", s.Defense), ("Magic Defense", s.MagicDefense)], dScale);

            if (s.Craftsmanship > 0 || s.Gathering > 0)
            {
                DrawStatSection("Crafting & Gathering", [
                    ("Craftsmanship", s.Craftsmanship), ("Control", s.Control),
                    ("Gathering", s.Gathering), ("Perception", s.Perception),
                ], dScale);
            }
        }
        ImGui.EndChild();
    }

    private void DrawStatSection(string header, (string Label, int Value)[] rows, float dScale)
    {
        DrawFf80SectionDivider(header, dScale);

        var dl = ImGui.GetWindowDrawList();
        var availW = ImGui.GetContentRegionAvail().X;
        var pos = ImGui.GetCursorScreenPos();
        var lineH = ImGui.GetTextLineHeight();
        var rowH = MathF.Max(MathF.Round(21f * dScale), MathF.Round(lineH + 6f * dScale));
        var totalH = rowH * rows.Length;
        var max = pos + new Vector2(availW, totalH);

        dl.AddRectFilled(pos, max, ImGui.ColorConvertFloat4ToU32(ColBgCard), 7f);
        dl.AddRect(pos, max, ImGui.ColorConvertFloat4ToU32(ColBorder), 7f);

        var padX = MathF.Round(12f * dScale);
        for (var i = 0; i < rows.Length; i++)
        {
            var rMin = new Vector2(pos.X, pos.Y + i * rowH);
            var rMax = new Vector2(max.X, rMin.Y + rowH);
            if (i % 2 == 1)
            {
                dl.AddRectFilled(rMin + new Vector2(1, 0), rMax - new Vector2(1, 0),
                    ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0.032f)),
                    i == rows.Length - 1 ? 7f : 0f,
                    i == rows.Length - 1 ? ImDrawFlags.RoundCornersBottom : ImDrawFlags.None);
            }
            if (i > 0)
            {
                dl.AddLine(new Vector2(rMin.X + 8f, rMin.Y), new Vector2(rMax.X - 8f, rMin.Y),
                    ImGui.ColorConvertFloat4ToU32(new Vector4(0.94f, 0.95f, 0.99f, 0.07f)), 1.0f);
            }

            // Stat name in Miedinger (uppercase, like the slot labels) and the number in Miedinger too, as the game does.
            var (label, value) = rows[i];
            using (_fonts.MiedingerSmall.Push())
            {
                var mh = ImGui.GetTextLineHeight();
                var textY = MathF.Round(rMin.Y + (rowH - mh) * 0.5f);
                dl.AddText(new Vector2(MathF.Round(rMin.X + padX), textY), ImGui.ColorConvertFloat4ToU32(ColGoldMuted with { W = 0.9f }), label.ToUpperInvariant());
                var valStr = value.ToString("N0");
                var valW = ImGui.CalcTextSize(valStr).X;
                dl.AddText(new Vector2(MathF.Round(rMax.X - padX - valW), textY), ImGui.ColorConvertFloat4ToU32(ColIvory), valStr);
            }
        }

        ImGui.Dummy(new Vector2(availW, totalH + MathF.Round(4f * dScale)));
    }
}
