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

            var lv = s.Level;
            DrawStatSection(Loc.T("Principais"), [
                new("HP", s.Hp), new("MP", s.Mp),
                new("Strength", s.Strength), new("Dexterity", s.Dexterity), new("Vitality", s.Vitality),
                new("Intelligence", s.Intelligence), new("Mind", s.Mind),
            ], dScale);

            DrawStatSection(Loc.T("Combate & Substats"), [
                new("Critical Hit", s.CriticalHit, [(Loc.T("Chance de crítico"), StatMath.CritRate(s.CriticalHit, lv)), (Loc.T("Dano crítico"), StatMath.CritDamage(s.CriticalHit, lv))]),
                new("Direct Hit", s.DirectHit, [(Loc.T("Chance de direct hit"), StatMath.DirectHit(s.DirectHit, lv))]),
                new("Determination", s.Determination, [(Loc.T("Aumento de dano"), StatMath.Determination(s.Determination, lv))]),
                new("Skill Speed", s.SkillSpeed, [(Loc.T("GCD"), StatMath.Gcd(s.SkillSpeed, lv)), (Loc.T("Redução de recast"), StatMath.SpeedReduction(s.SkillSpeed, lv))]),
                new("Spell Speed", s.SpellSpeed, [(Loc.T("GCD"), StatMath.Gcd(s.SpellSpeed, lv)), (Loc.T("Redução de recast"), StatMath.SpeedReduction(s.SpellSpeed, lv))]),
                new("Tenacity", s.Tenacity, [(Loc.T("Aumento de dano"), StatMath.TenacityDamage(s.Tenacity, lv)), (Loc.T("Mitigação"), StatMath.TenacityMitigation(s.Tenacity, lv))]),
                new("Piety", s.Piety, [(Loc.T("MP por tick"), StatMath.Piety(s.Piety, lv))]),
            ], dScale);

            DrawStatSection(Loc.T("Defesa"), [
                new("Defense", s.Defense, [(Loc.T("Mitigação física"), StatMath.Mitigation(s.Defense, lv))]),
                new("Magic Defense", s.MagicDefense, [(Loc.T("Mitigação mágica"), StatMath.Mitigation(s.MagicDefense, lv))]),
            ], dScale);

            if (s.Craftsmanship > 0 || s.Gathering > 0)
            {
                DrawStatSection(Loc.T("Crafting & Gathering"), [
                    new("Craftsmanship", s.Craftsmanship), new("Control", s.Control),
                    new("Gathering", s.Gathering), new("Perception", s.Perception),
                ], dScale);
            }
        }
        ImGui.EndChild();
    }

    /// <summary>A stat row, with optional derived values shown under it (crit chance, GCD, mitigation...).</summary>
    private sealed record StatRowItem(string Label, int Value, List<(string Label, StatMath.Derived D)>? Derived = null, bool ShowTier = true);

    /// <summary>Short "what is this for" text shown on hover, per stat.</summary>
    private static string? StatDescription(string label) => label switch
    {
        "HP" => Loc.T("Pontos de vida. Se chegarem a zero, você é nocauteado."),
        "MP" => Loc.T("Pontos de magia, gastos por magias e algumas habilidades."),
        "Strength" => Loc.T("Atributo principal de tanks e jobs corpo a corpo de força: aumenta o dano físico."),
        "Dexterity" => Loc.T("Atributo principal de jobs de destreza (Ninja, Viper e longo alcance físico): aumenta o dano físico."),
        "Vitality" => Loc.T("Aumenta o HP máximo."),
        "Intelligence" => Loc.T("Atributo principal dos casters: aumenta o dano mágico."),
        "Mind" => Loc.T("Atributo principal dos healers: aumenta a cura e o dano mágico deles."),
        "Critical Hit" => Loc.T("Aumenta a chance de acerto crítico e o dano dos críticos."),
        "Direct Hit" => Loc.T("Aumenta a chance de direct hit, que causa 25% a mais de dano."),
        "Determination" => Loc.T("Aumenta todo o dano causado e a cura feita, o tempo todo."),
        "Skill Speed" => Loc.T("Reduz o GCD das weaponskills e aumenta o dano de efeitos contínuos físicos."),
        "Spell Speed" => Loc.T("Reduz o tempo de conjuração e o GCD das magias, e aumenta o dano de efeitos contínuos mágicos."),
        "Tenacity" => Loc.T("Só para tanks: aumenta o dano causado e reduz o dano recebido."),
        "Piety" => Loc.T("Aumenta a regeneração natural de MP (útil para healers)."),
        "Defense" => Loc.T("Reduz o dano físico recebido."),
        "Magic Defense" => Loc.T("Reduz o dano mágico recebido."),
        "Craftsmanship" => Loc.T("Aumenta o progresso das ações de síntese."),
        "Control" => Loc.T("Aumenta a qualidade ganha nas ações de toque."),
        "Gathering" => Loc.T("Aumenta a chance de sucesso ao coletar."),
        "Perception" => Loc.T("Aumenta a chance de itens HQ e o rendimento ao coletar."),
        _ => null,
    };

    private void DrawStatSection(string header, StatRowItem[] rows, float dScale)
    {
        DrawFf80SectionDivider(header, dScale);

        var dl = ImGui.GetWindowDrawList();
        var availW = ImGui.GetContentRegionAvail().X;
        var pos = ImGui.GetCursorScreenPos();
        var lineH = ImGui.GetTextLineHeight();
        var rowH = MathF.Max(MathF.Round(21f * dScale), MathF.Round(lineH + 6f * dScale));
        var subH = MathF.Round(lineH + 2f * dScale);
        var totalH = rows.Sum(r => rowH + (r.Derived?.Count ?? 0) * subH);
        var max = pos + new Vector2(availW, totalH);

        dl.AddRectFilled(pos, max, ImGui.ColorConvertFloat4ToU32(ColBgCard), 7f);
        dl.AddRect(pos, max, ImGui.ColorConvertFloat4ToU32(ColBorder), 7f);

        var padX = MathF.Round(12f * dScale);
        var y = pos.Y;
        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            var blockH = rowH + (row.Derived?.Count ?? 0) * subH;
            var rMin = new Vector2(pos.X, y);
            var rMax = new Vector2(max.X, y + blockH);
            if (i > 0)
                dl.AddLine(new Vector2(rMin.X + 8f, rMin.Y), new Vector2(rMax.X - 8f, rMin.Y),
                    ImGui.ColorConvertFloat4ToU32(new Vector4(0.94f, 0.95f, 0.99f, 0.07f)), 1.0f);
            var hovered = ImGui.IsMouseHoveringRect(rMin, rMax);
            if (hovered)
                dl.AddRectFilled(rMin + new Vector2(1, 0), rMax - new Vector2(1, 0), ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0.04f)));

            // stat name + value (Miedinger, as the game shows numbers)
            using (_fonts.MiedingerSmall.Push())
            {
                var mh = ImGui.GetTextLineHeight();
                var textY = MathF.Round(y + (rowH - mh) * 0.5f);
                dl.AddText(new Vector2(MathF.Round(rMin.X + padX), textY), ImGui.ColorConvertFloat4ToU32(ColGoldMuted with { W = 0.9f }), row.Label.ToUpperInvariant());
                var valStr = row.Value.ToString("N0");
                var valW = ImGui.CalcTextSize(valStr).X;
                dl.AddText(new Vector2(MathF.Round(rMax.X - padX - valW), textY), ImGui.ColorConvertFloat4ToU32(ColIvory), valStr);
            }

            // derived values, indented and dimmer
            var sy = y + rowH - 2f * dScale;
            foreach (var (label, d) in row.Derived ?? [])
            {
                dl.AddText(new Vector2(MathF.Round(rMin.X + padX + 10f * dScale), MathF.Round(sy)), ImGui.ColorConvertFloat4ToU32(ColTextDim), label);
                var w = ImGui.CalcTextSize(d.Text).X;
                dl.AddText(new Vector2(MathF.Round(rMax.X - padX - w), MathF.Round(sy)), ImGui.ColorConvertFloat4ToU32(ColIvory with { W = 0.8f }), d.Text);
                sy += subH;
            }

            if (hovered)
                DrawStatTooltip(row.Label, StatDescription(row.Label), row.ShowTier && row.Derived is { Count: > 0 } ds ? ds[0].D : null);
            y += blockH;
        }

        ImGui.Dummy(new Vector2(availW, totalH + MathF.Round(4f * dScale)));
    }

    /// <summary>
    /// Hover help for a stat: its name, a short explanation of what it does, then (for tiered substats)
    /// "You are wasting N points. To reach the next tier you need M points." with the numbers in yellow.
    /// </summary>
    private static void DrawStatTooltip(string name, string? description, StatMath.Derived? tier)
    {
        if (description == null && tier == null) return;
        var yellow = new Vector4(1f, 0.86f, 0.36f, 1f);
        ImGui.BeginTooltip();
        ImGui.PushTextWrapPos(ImGui.GetFontSize() * 22f);
        ImGui.TextColored(ColGold, name);
        if (description != null) ImGui.TextUnformatted(description);
        if (tier is { } d)
        {
            ImGui.Separator();
            TextWithNumber(Loc.T("Você está desperdiçando {0} pontos."), d.Wasted, yellow);
            TextWithNumber(Loc.T("Para o próximo degrau faltam {0} pontos."), d.ToNext, yellow);
        }
        ImGui.PopTextWrapPos();
        ImGui.EndTooltip();
    }

    private static void TextWithNumber(string template, int number, Vector4 numberColor)
    {
        var parts = template.Split("{0}");
        ImGui.TextUnformatted(parts[0]);
        ImGui.SameLine(0, 0);
        ImGui.TextColored(numberColor, number.ToString("N0"));
        if (parts.Length > 1)
        {
            ImGui.SameLine(0, 0);
            ImGui.TextUnformatted(parts[1]);
        }
    }
}
