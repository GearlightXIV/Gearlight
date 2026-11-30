using System.Numerics;
using Dalamud.Bindings.ImGui;
using Gearlight.Localization;
using Gearlight.Rendering;
using Gearlight.Services;

namespace Gearlight.Windows;

/// <summary>
/// Class overview: every job of the account on one screen, combat jobs on the left (tanks, healers, melee, ranged,
/// casters; two columns) and crafters / gatherers on the right. Icon, name, level (MAX in gold) and an EXP bar; jobs not
/// unlocked yet are dimmed. Clicking a job with a gearset switches to it (right-click only previews); the current job has
/// a gold mark. Opened from the left menu (CLASSES).
/// </summary>
public sealed partial class ArmoryWindow
{
    private bool _classOverviewOpen;
    private List<JobOverviewEntry>? _jobsOverview;
    private DateTime _jobsOverviewAt = DateTime.MinValue;

    private static readonly (JobOverviewGroup Group, string Label)[] CombatGroups =
    [
        (JobOverviewGroup.Tank, "TANKS"), (JobOverviewGroup.Healer, "HEALERS"), (JobOverviewGroup.Melee, "MELEE"),
        (JobOverviewGroup.Ranged, "RANGED"), (JobOverviewGroup.Caster, "CASTERS"),
    ];

    private void DrawClassOverview(ImDrawListPtr dl, Vector2 min, Vector2 size, float uiScale)
    {
        if (!_classOverviewOpen) return;
        if (_activeDrawer != OverlayDrawer.None || _jobsOpen) // a drawer was opened some other way: it wins
        {
            _classOverviewOpen = false;
            return;
        }
        if (_jobsOverview == null || DateTime.UtcNow - _jobsOverviewAt > TimeSpan.FromSeconds(3))
        {
            _jobsOverview = _gameData.GetJobsOverview();
            _jobsOverviewAt = DateTime.UtcNow;
        }
        var jobs = _jobsOverview;
        var s = Math.Clamp(uiScale * 0.68f, 0.96f, 1.12f);

        // dim the stage behind
        dl.AddRectFilled(min, min + size, ImGui.ColorConvertFloat4ToU32(new Vector4(0.01f, 0.02f, 0.04f, 0.55f)), StageBackdropRenderer.WindowCornerRadius);

        // Combat groups in two sub-columns: tanks, healers, ranged | melee, casters (14 / 15 rows with every job),
        // so the 7 melee jobs don't stack under tanks + healers and run off the panel.
        var combat = CombatGroups
            .Select(g => (g.Group, g.Label, List: jobs.Where(j => j.Group == g.Group).ToList()))
            .Where(g => g.List.Count > 0).ToList();
        var rightColumns = 0;
        for (var i = 0; i < combat.Count; i++)
            if (combat[i].Group is JobOverviewGroup.Melee or JobOverviewGroup.Caster) rightColumns |= 1 << i;
        var crafters = jobs.Where(j => j.Group == JobOverviewGroup.Crafter).ToList();
        var gatherers = jobs.Where(j => j.Group == JobOverviewGroup.Gatherer).ToList();

        var rowH = MathF.Round(34f * s);
        var headH = MathF.Round(22f * s);
        float ColumnHeight(IEnumerable<int> counts) => counts.Sum(n => headH + n * rowH + 4f * s);
        float NeededHeight() => MathF.Max(
            MathF.Max(ColumnHeight(combat.Where((_, i) => (rightColumns & (1 << i)) == 0).Select(g => g.List.Count)),
                      ColumnHeight(combat.Where((_, i) => (rightColumns & (1 << i)) != 0).Select(g => g.List.Count))),
            ColumnHeight(new[] { crafters.Count, gatherers.Count }) + 4f * s);

        var pad = MathF.Round(18f * s);
        var headerH = MathF.Round(40f * s);
        var w = MathF.Round(MathF.Min(size.X * 0.74f, 1020f * s));
        var maxH = MathF.Round(size.Y * 0.86f);
        var needed = NeededHeight();
        var avail = maxH - pad * 2f - headerH;
        if (needed > avail)
        {
            // small windows: tighten the rows instead of letting the last jobs fall off the panel
            var f = Math.Clamp(avail / needed, 0.66f, 1f);
            rowH = MathF.Floor(rowH * f);
            headH = MathF.Floor(headH * MathF.Max(f, 0.8f));
            needed = NeededHeight();
        }
        var h = MathF.Round(MathF.Min(maxH, pad * 2f + headerH + needed));
        var pMin = new Vector2(MathF.Round(min.X + (size.X - w) * 0.5f), MathF.Round(min.Y + (size.Y - h) * 0.46f));
        var pMax = pMin + new Vector2(w, h);
        dl.AddRectFilled(pMin, pMax, ImGui.ColorConvertFloat4ToU32(new Vector4(0.03f, 0.04f, 0.07f, 0.94f)), 12f);
        dl.AddRect(pMin, pMax, ImGui.ColorConvertFloat4ToU32(ColGold with { W = 0.40f }), 12f, ImDrawFlags.None, 1.2f);

        // header: title, "n/m at max", close
        var maxed = jobs.Count(j => j.Exp is { CanGainExp: false } && j.Level > 0);
        using (_fonts.JupiterHeader.Push())
        {
            var fs = ImGui.GetFontSize();
            StageBackdropRenderer.DrawDiamondFilled(dl, new Vector2(pMin.X + pad + 3f * s, pMin.Y + pad + fs * 0.5f), 3f * s, ImGui.ColorConvertFloat4ToU32(ColGold));
            StageBackdropRenderer.AddScaledTextShadow(dl, new Vector2(pMin.X + pad + 12f * s, pMin.Y + pad), fs,
                ImGui.ColorConvertFloat4ToU32(ColGold), Loc.T("CLASSES & JOBS"), 0.4f);
        }
        using (_fonts.MiedingerSmall.Push())
        {
            var t = Loc.T("{0} NO NÍVEL MÁXIMO", maxed);
            var ts = ImGui.CalcTextSize(t);
            dl.AddText(new Vector2(MathF.Round(pMax.X - pad - 30f * s - ts.X), MathF.Round(pMin.Y + pad + 3f * s)), ImGui.ColorConvertFloat4ToU32(ColGoldMuted), t);
        }
        var closeR = MathF.Round(10f * s);
        var closeC = new Vector2(pMax.X - pad + 2f * s, pMin.Y + pad + 9f * s);
        ImGui.SetCursorScreenPos(closeC - new Vector2(closeR));
        if (ImGui.InvisibleButton("##ClassOverviewClose", new Vector2(closeR * 2f))) _classOverviewOpen = false;
        var closeHov = ImGui.IsItemHovered();
        var xCol = ImGui.ColorConvertFloat4ToU32(closeHov ? ColGold : ColIvory);
        dl.AddCircle(closeC, closeR, ImGui.ColorConvertFloat4ToU32(closeHov ? ColGold : ColIvory with { W = 0.4f }), 24, 1f);
        var xh = 3.3f * s;
        dl.AddLine(closeC + new Vector2(-xh, -xh), closeC + new Vector2(xh, xh), xCol, 1.3f * s);
        dl.AddLine(closeC + new Vector2(xh, -xh), closeC + new Vector2(-xh, xh), xCol, 1.3f * s);

        // body: combat (2 sub-columns) | divider | crafters & gatherers
        var top = pMin.Y + pad + headerH;
        var bodyW = w - pad * 2f;
        var gap = MathF.Round(18f * s);     // between the two combat sub-columns
        var divGap = MathF.Round(36f * s);  // around the divider: the same breathing room on both sides
        var colW = MathF.Floor((bodyW - gap - divGap) / 3f);
        var leftX = pMin.X + pad;
        var rightX = leftX + colW * 2f + gap + divGap;
        var divX = MathF.Round(rightX - divGap * 0.5f);
        dl.AddLine(new Vector2(divX, top), new Vector2(divX, pMax.Y - pad), ImGui.ColorConvertFloat4ToU32(ColGold with { W = 0.22f }), 1f);

        var yA = top;
        var yB = top;
        for (var i = 0; i < combat.Count; i++)
        {
            if ((rightColumns & (1 << i)) == 0)
                yA = DrawOverviewGroup(dl, combat[i].Label, combat[i].List, leftX, yA, colW, rowH, headH, s);
            else
                yB = DrawOverviewGroup(dl, combat[i].Label, combat[i].List, leftX + colW + gap, yB, colW, rowH, headH, s);
        }

        var y = DrawOverviewGroup(dl, Loc.T("CRAFTERS"), crafters, rightX, top, colW, rowH, headH, s);
        DrawOverviewGroup(dl, Loc.T("GATHERERS"), gatherers, rightX, y + 4f * s, colW, rowH, headH, s);
    }

    private float DrawOverviewGroup(ImDrawListPtr dl, string label, List<JobOverviewEntry> list, float x, float y, float w, float rowH, float headH, float s)
    {
        using (_fonts.MiedingerSmall.Push())
        {
            dl.AddText(new Vector2(MathF.Round(x), MathF.Round(y + 3f * s)), ImGui.ColorConvertFloat4ToU32(ColGoldMuted), label);
            var lw = ImGui.CalcTextSize(label).X;
            dl.AddLine(new Vector2(x + lw + 8f * s, y + headH * 0.5f), new Vector2(x + w, y + headH * 0.5f),
                ImGui.ColorConvertFloat4ToU32(ColGold with { W = 0.18f }), 1f);
        }
        y += headH;
        foreach (var job in list)
        {
            DrawOverviewRow(dl, job, new Vector2(x, y), w, rowH - 4f * s, s);
            y += rowH;
        }
        return y + 4f * s;
    }

    /// <summary>Two stacked cards (the game's glamour plate symbol), drawn in outline.</summary>
    private static void DrawPlateGlyph(ImDrawListPtr dl, Vector2 min, Vector2 size, uint col, float s)
    {
        var off = MathF.Round(MathF.Max(2f, size.X * 0.28f));
        var back = min + new Vector2(off, -off * 0.6f);
        dl.AddRect(back, back + size, col, 1.5f * s, ImDrawFlags.None, 1f);
        dl.AddRectFilled(min, min + size, ImGui.ColorConvertFloat4ToU32(new Vector4(0.03f, 0.04f, 0.07f, 1f)), 1.5f * s);
        dl.AddRect(min, min + size, col, 1.5f * s, ImDrawFlags.None, 1f);
    }

    private void DrawOverviewRow(ImDrawListPtr dl, JobOverviewEntry job, Vector2 pos, float w, float h, float s)
    {
        var max = pos + new Vector2(w, h);
        ImGui.SetCursorScreenPos(pos);
        var clicked = ImGui.InvisibleButton($"##ov_{job.ClassJobId}", new Vector2(w, h), ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight);
        var rightClicked = clicked && ImGui.IsMouseReleased(ImGuiMouseButton.Right);
        var hov = ImGui.IsItemHovered();
        var unlocked = job.Level > 0;
        var isMax = unlocked && job.Exp is { CanGainExp: false };
        var gs = _gearsets.FirstOrDefault(g => g.ClassJobId == job.ClassJobId && g.IsEquipped)
                 ?? _gearsets.FirstOrDefault(g => g.ClassJobId == job.ClassJobId);
        var roleCol = GameDataService.GetJobColor(job.ClassJobId, job.Group switch
        {
            JobOverviewGroup.Tank => JobRoleCategory.Tank,
            JobOverviewGroup.Healer => JobRoleCategory.Healer,
            JobOverviewGroup.Crafter or JobOverviewGroup.Gatherer => JobRoleCategory.CrafterGatherer,
            _ => JobRoleCategory.Dps,
        });

        var isCurrent = gs is { IsEquipped: true };
        if (hov && unlocked)
            dl.AddRectFilled(pos, max, ImGui.ColorConvertFloat4ToU32(new Vector4(roleCol.X, roleCol.Y, roleCol.Z, 0.14f)), 5f * s);
        if (isCurrent) // the job being played: soft gold plate + a small diamond left of the icon
        {
            dl.AddRectFilled(pos, max, ImGui.ColorConvertFloat4ToU32(ColGold with { W = 0.07f }), 5f * s);
            StageBackdropRenderer.DrawDiamondFilled(dl, new Vector2(pos.X - 5f * s, pos.Y + h * 0.5f), 2.6f * s, ImGui.ColorConvertFloat4ToU32(ColGold));
        }
        var alpha = unlocked ? 1f : 0.32f;

        var iconSz = h - 4f * s;
        var iMin = new Vector2(pos.X + 2f * s, pos.Y + 2f * s);
        if (_textureProvider.TryGetIcon(job.IconId) is { } icon)
            dl.AddImage(icon.Handle, iMin, iMin + new Vector2(iconSz), Vector2.Zero, Vector2.One, ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, alpha)));

        var tx = iMin.X + iconSz + 8f * s;
        using (_fonts.MiedingerSmall.Push())
        {
            var lvl = !unlocked ? "-" : isMax ? "MAX" : job.Level.ToString(); // Miedinger has no em dash
            var ls = ImGui.CalcTextSize(lvl);
            dl.AddText(new Vector2(MathF.Round(max.X - 4f * s - ls.X), MathF.Round(pos.Y + 2f * s)),
                ImGui.ColorConvertFloat4ToU32(isMax ? ColGold : ColIvory with { W = alpha }), lvl);
            // linked glamour plate: small plate glyph + number, quiet, left of the level
            var plateW = 0f;
            if (gs is { GlamourPlateLink: > 0 } pg)
            {
                var num = pg.GlamourPlateLink.ToString();
                var ns = ImGui.CalcTextSize(num);
                var nx = max.X - 4f * s - ls.X - 12f * s - ns.X;
                var plateCol = ImGui.ColorConvertFloat4ToU32(new Vector4(0.86f, 0.88f, 0.92f, 0.55f * alpha));
                dl.AddText(new Vector2(MathF.Round(nx), MathF.Round(pos.Y + 2f * s)), plateCol, num);
                var gh = MathF.Round(ImGui.GetTextLineHeight() * 0.72f);
                var gw = MathF.Round(gh * 0.78f);
                var gMin = new Vector2(MathF.Round(nx - 4f * s - gw), MathF.Round(pos.Y + 2f * s + (ImGui.GetTextLineHeight() - gh) * 0.5f));
                DrawPlateGlyph(dl, gMin, new Vector2(gw, gh), plateCol, s);
                plateW = max.X - 4f * s - gMin.X;
            }
            var name = TruncateText(job.Name.ToUpperInvariant(), max.X - tx - MathF.Max(ls.X, plateW) - 12f * s, "...");
            dl.AddText(new Vector2(MathF.Round(tx), MathF.Round(pos.Y + 2f * s)),
                ImGui.ColorConvertFloat4ToU32((hov && unlocked ? ColGold : Vector4.Lerp(ColIvory, roleCol, 0.25f)) with { W = alpha }), name);
        }

        // EXP bar (full and gold at max level)
        var barY = MathF.Round(max.Y - 5f * s);
        var bx0 = tx;
        var bx1 = max.X - 4f * s;
        var frac = isMax ? 1f : job.Exp is { CanGainExp: true, ExpToNext: > 0 } e ? Math.Clamp(e.CurrentExp / (float)e.ExpToNext, 0f, 1f) : 0f;
        dl.AddRectFilled(new Vector2(bx0, barY), new Vector2(bx1, barY + 3f * s), ImGui.ColorConvertFloat4ToU32(new Vector4(0f, 0f, 0f, 0.5f)), 1.5f * s);
        if (frac > 0f)
            dl.AddRectFilled(new Vector2(bx0, barY), new Vector2(bx0 + (bx1 - bx0) * frac, barY + 3f * s),
                ImGui.ColorConvertFloat4ToU32(isMax ? ColGold with { W = 0.85f } : roleCol with { W = 0.9f }), 1.5f * s);

        if (hov)
        {
            var tip = !unlocked ? Loc.T("{0}: ainda não desbloqueado.", job.Name)
                : isMax ? Loc.T("{0} — Nível {1} (máximo)", job.Name, job.Level)
                : Loc.T("{0} — Nível {1}\nEXP: {2:N0} / {3:N0}", job.Name, job.Level, job.Exp?.CurrentExp ?? 0, job.Exp?.ExpToNext ?? 0);
            if (gs is { GlamourPlateLink: > 0 }) tip += "\n" + Loc.T("Vinculado ao Glamour Plate {0}.", gs.GlamourPlateLink);
            if (isCurrent) tip += "\n" + Loc.T("Job atual.");
            else if (gs != null && gs.Id != GameDataService.NoGearsetId)
                tip += "\n" + Loc.T("Clique para trocar para {0} (gearset '{1}').", job.Name, gs.Name) + "\n" + Loc.T("Botão direito: só ver o gearset.");
            else if (unlocked) tip += "\n" + Loc.T("Sem gearset: troque de job pelo jogo e crie um com o botão +.");
            ImGui.SetTooltip(tip);
            if (gs != null) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        }
        if (clicked && gs != null)
        {
            if (isCurrent || gs.Id == GameDataService.NoGearsetId)
            {
                _selectedGearsetId = gs.Id;
                _stageRenderer.LoadLocalPlayer();
            }
            else if (rightClicked)
            {
                _selectedGearsetId = gs.Id;
                _stageRenderer.LoadGearsetPreview(gs);
            }
            else EquipAndSelect(gs); // switch job right here
            _classOverviewOpen = false;
        }
    }
}
