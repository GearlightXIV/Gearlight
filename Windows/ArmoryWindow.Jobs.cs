using System.Numerics;
using Dalamud.Bindings.ImGui;
using Gearlight.Localization;
using Gearlight.Rendering;
using Gearlight.Services;

namespace Gearlight.Windows;

/// <summary>
/// JOBS drawer: a hero card for the selected gearset, role filter pills, and a list grouped by role where every row
/// has the job's own identity — its Soul Crystal (or starting tool) as emblem and a signature job color gradient. Click = 3D preview, double-click = equip.
/// </summary>
public sealed partial class ArmoryWindow
{
    private static readonly (JobRoleCategory Role, string Name)[] RoleSections =
    [
        (JobRoleCategory.Tank, "TANQUES"),
        (JobRoleCategory.Healer, "CURANDEIROS"),
        (JobRoleCategory.Dps, "DPS"),
        (JobRoleCategory.CrafterGatherer, "ARTESÃOS & COLETORES"),
    ];

    private void DrawGearsetSidebar(GearsetInfo? selectedGearset, float dScale)
    {
        // Previews of plate-linked gearsets need the plates in memory: load them silently once per session.
        if (_gearsets.Any(g => g.GlamourPlateLink > 0)) TryAutoLoadPlates();

        // one row per job: jobs with several gearsets (ultimate / daily / ...) show the chosen one, right-click picks
        var byJob = _gearsets.GroupBy(g => g.ClassJobId).ToDictionary(g => (uint)g.Key, g => g.ToList());

        DrawFf80DrawerHeader("JOBS", dScale, Loc.T("Atualizar"), () =>
        {
            RefreshData(selectEquipped: false);
            if (selectedGearset != null) _stageRenderer.LoadGearsetPreview(selectedGearset);
            else _stageRenderer.LoadLocalPlayer();
        }, count: byJob.Count);

        if (selectedGearset != null) DrawJobHeroCard(selectedGearset, dScale);

        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##GearsetSearch", Loc.T("Buscar gearset ou job..."), ref _gearsetSearch, 64);
        DrawRolePills(dScale);

        if (ImGui.BeginChild("##JobList", Vector2.Zero, false))
        {
            foreach (var (role, name) in RoleSections)
            {
                if (_roleFilter != JobRoleCategory.All && _roleFilter != role) continue;
                var list = byJob.Values
                    .Where(all => all[0].Role == role && all.Any(MatchesGearsetSearch))
                    .Select(all => (Shown: GearsetShownForJob(all), All: all))
                    .OrderBy(x => _gearsets.IndexOf(x.Shown))
                    .ToList();
                if (list.Count == 0) continue;

                DrawRoleSectionHeader(Loc.T(name), list.Count, GameDataService.GetRoleColor(role), dScale);
                foreach (var (gs, all) in list)
                    DrawJobRow(gs, gs.Id == _selectedGearsetId, dScale, all);
                ImGui.Dummy(new Vector2(1f, MathF.Round(4f * dScale)));
            }
        }
        ImGui.EndChild();
    }

    /// <summary>The gearset a job's row shows: the selected one, else the worn one, else the user's pick, else the first.</summary>
    private GearsetInfo GearsetShownForJob(List<GearsetInfo> all)
    {
        if (all.FirstOrDefault(g => g.Id == _selectedGearsetId) is { } sel) return sel;
        if (all.FirstOrDefault(g => g.IsEquipped) is { } eq) return eq;
        if (_config.GearsetChoiceByJob.TryGetValue(all[0].ClassJobId, out var id) && all.FirstOrDefault(g => g.Id == id) is { } pick)
            return pick;
        return all[0];
    }

    /// <summary>
    /// Closes the Jobs drawer. A job only previewed there (not equipped) goes away with it: the stage and HUD go
    /// back to what the character wears.
    /// </summary>
    private void CloseJobsDrawer()
    {
        _jobsOpen = false;
        if (_inspect != null || _tryOnMode) return;
        var equipped = _gearsets.FirstOrDefault(g => g.IsEquipped);
        if (equipped == null || equipped.Id == _selectedGearsetId) return;
        _selectedGearsetId = equipped.Id;
        _replayPreviewAfterPlates = -1;
        _stageRenderer.LoadLocalPlayer();
    }

    private void SelectGearset(GearsetInfo gs)
    {
        _selectedGearsetId = gs.Id;
        _stageRenderer.LoadGearsetPreview(gs);
        // clicked before the plates finished loading: redo the preview with the plate once they arrive
        _replayPreviewAfterPlates = PlateLoadInProgress && gs.GlamourPlateLink > 0 && !gs.IsEquipped ? gs.Id : -1;
    }

    private bool MatchesGearsetSearch(GearsetInfo g) =>
        string.IsNullOrWhiteSpace(_gearsetSearch)
        || g.Name.Contains(_gearsetSearch, StringComparison.OrdinalIgnoreCase)
        || g.JobName.Contains(_gearsetSearch, StringComparison.OrdinalIgnoreCase)
        || g.JobAbbreviation.Contains(_gearsetSearch, StringComparison.OrdinalIgnoreCase);

    private bool IsMaxLevel(GearsetInfo gs)
    {
        var exp = _gameData.GetJobExpInfo(gs.ClassJobId);
        var maxLevel = exp?.MaxLevel > 0 ? exp.MaxLevel : 100;
        return gs.JobLevel >= maxLevel || exp is { CanGainExp: false };
    }

    // ---------- shared visuals ----------

    /// <summary>Soul crystal (or tool) emblem, backdrop removed; falls back to the job icon.</summary>
    private void DrawJobEmblem(ImDrawListPtr dl, Vector2 c, float size, GearsetInfo gs, Vector4 jobCol, bool strong)
    {
        // Item icons carry a grey backdrop: use the cut-out copy so only the crystal/tool shows over the glow.
        var emblemId = _gameData.GetJobEmblemIcon(gs.ClassJobId);
        var cut = _iconCutouts.Get(emblemId);
        var icon = cut ?? _textureProvider.TryGetIcon(gs.JobIconId);
        if (icon == null) return;
        // centre the visible emblem, not the icon box (crafter crystals sit low in their item icon, tools diagonal)
        var cc = cut != null ? _iconCutouts.GetContentCenter(emblemId) : new Vector2(0.5f, 0.5f);
        var min = new Vector2(MathF.Round(c.X - size * cc.X), MathF.Round(c.Y - size * cc.Y));
        dl.AddImage(icon.Handle, min, min + new Vector2(size));
    }

    /// <summary>
    /// "Equip" on the job card, in the job's colour: a glass bar tinted by the job, "EQUIP" + the job abbreviation
    /// centred, a gold frame that glows on hover with a light sweep, and a ▶ on the right. (No emblem: the card
    /// already shows the big one.)
    /// </summary>
    private bool DrawJobEquipButton(string id, GearsetInfo gs, Vector2 size, float s)
    {
        var dl = ImGui.GetWindowDrawList();
        var min = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton(id, size);
        var hov = ImGui.IsItemHovered();
        var held = ImGui.IsItemActive();
        var max = min + size;
        var r = MathF.Round(size.Y * 0.5f);
        var jobCol = GameDataService.GetJobColor(gs.ClassJobId, gs.Role);
        var t = (float)ImGui.GetTime();
        uint C(Vector4 v) => ImGui.ColorConvertFloat4ToU32(v);

        // outer glow (hover pulses)
        if (hov)
        {
            var pulse = 0.5f + 0.5f * MathF.Sin(t * 4f);
            for (var i = 3; i >= 1; i--)
            {
                var g = (i * 2f + pulse * 1.5f) * s;
                dl.AddRectFilled(min - new Vector2(g), max + new Vector2(g), C(ColGold with { W = 0.035f + 0.03f * pulse }), r + g);
            }
        }

        // body: dark glass, then the job colour from the left fading out, and a soft top highlight
        var press = held ? 0.75f : 1f;
        dl.AddRectFilled(min, max, C(new Vector4(0.04f, 0.045f, 0.065f, 0.92f)), r);
        var tintL = C(new Vector4(jobCol.X * 0.62f * press, jobCol.Y * 0.62f * press, jobCol.Z * 0.62f * press, hov ? 0.85f : 0.70f));
        var tintR = C(new Vector4(jobCol.X * 0.20f, jobCol.Y * 0.20f, jobCol.Z * 0.20f, 0.0f));
        dl.PushClipRect(min, max, true);
        // gradients can't be rounded: the straight middle takes the gradient, the left cap is a solid half-round
        // of its starting colour (the right end has faded out already)
        dl.AddRectFilledMultiColor(new Vector2(min.X + r, min.Y), new Vector2(max.X - r, max.Y), tintL, tintR, tintR, tintL);
        dl.AddRectFilled(min, new Vector2(min.X + r, max.Y), tintL, r, ImDrawFlags.RoundCornersLeft);
        dl.AddRectFilled(new Vector2(min.X + 2f, min.Y + 2f), new Vector2(max.X - 2f, min.Y + size.Y * 0.45f),
            C(new Vector4(1f, 1f, 1f, hov ? 0.10f : 0.06f)), r - 2f, ImDrawFlags.RoundCornersTop);
        if (hov)
        {
            // light sweep across the bar
            var sweep = (t * 0.9f % 1.6f) / 1.6f;
            var sx = min.X - size.Y + (size.X + size.Y * 2f) * sweep;
            var w = size.Y * 0.9f;
            dl.AddQuadFilled(new Vector2(sx, max.Y), new Vector2(sx + w * 0.45f, max.Y), new Vector2(sx + w * 0.45f + size.Y * 0.6f, min.Y),
                new Vector2(sx + size.Y * 0.6f, min.Y), C(new Vector4(1f, 0.96f, 0.85f, 0.13f)));
        }
        dl.PopClipRect();
        dl.AddRect(min, max, C(ColGold with { W = hov ? 0.95f : 0.62f }), r, ImDrawFlags.None, (hov ? 1.5f : 1.1f) * s);


        // "EQUIP  SGE", the abbreviation brighter and in the job colour
        using (_fonts.MiedingerSmall.Push())
        {
            var verb = Loc.T("EQUIPAR").ToUpperInvariant();
            var abbr = gs.JobAbbreviation.ToUpperInvariant();
            var gap = MathF.Round(7f * s);
            var vs = ImGui.CalcTextSize(verb);
            var abs = ImGui.CalcTextSize(abbr);
            var textW = vs.X + gap + abs.X;
            var left = min.X + r + 4f * s;
            var right = max.X - r - 12f * s;
            var x = MathF.Round(left + MathF.Max(0f, (right - left - textW) * 0.5f));
            var y = MathF.Round((min.Y + max.Y - vs.Y) * 0.5f);
            StageBackdropRenderer.AddScaledTextShadow(dl, new Vector2(x, y), ImGui.GetFontSize(),
                C(hov ? new Vector4(1f, 0.97f, 0.88f, 1f) : new Vector4(1f, 0.90f, 0.62f, 1f)), verb, 0.55f);
            StageBackdropRenderer.AddScaledTextShadow(dl, new Vector2(x + vs.X + gap, y), ImGui.GetFontSize(),
                C(Vector4.Lerp(new Vector4(1f, 1f, 1f, 1f), jobCol, 0.45f)), abbr, 0.55f);
        }

        // ▶ on the right, nudged forward on hover
        var tri = MathF.Round(5f * s);
        var tc = new Vector2(max.X - r - 2f * s + (hov ? 2f * s : 0f), (min.Y + max.Y) * 0.5f);
        dl.AddTriangleFilled(tc + new Vector2(-tri * 0.6f, -tri), tc + new Vector2(-tri * 0.6f, tri), tc + new Vector2(tri * 0.8f, 0f),
            C(ColGold with { W = hov ? 1f : 0.8f }));

        if (hov)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            ImGui.SetTooltip(Loc.T("Equipar o gearset '{0}'", gs.Name));
        }
        return clicked;
    }

    private static void DrawJobGradient(ImDrawListPtr dl, Vector2 min, Vector2 max, Vector4 jobCol, float strength)
    {
        var left = ImGui.ColorConvertFloat4ToU32(new Vector4(jobCol.X * 0.55f, jobCol.Y * 0.55f, jobCol.Z * 0.55f, strength));
        var right = ImGui.ColorConvertFloat4ToU32(new Vector4(0.03f, 0.04f, 0.06f, 0.55f));
        dl.AddRectFilledMultiColor(min, max, left, right, right, left);
    }

    private float DrawLevelBadge(ImDrawListPtr dl, Vector2 rightTop, GearsetInfo gs, float dScale)
    {
        // Small Miedinger tag (the game's numeral font), text centred in a softly rounded rectangle.
        var max = IsMaxLevel(gs);
        var text = max ? "MAX" : $"LV {gs.JobLevel}";
        using var font = _fonts.MiedingerSmall.Push();
        var ts = ImGui.CalcTextSize(text);
        var w = MathF.Round(ts.X + 14f * dScale);
        var h = MathF.Round(18f * dScale);
        var min = new Vector2(MathF.Round(rightTop.X - w), MathF.Round(rightTop.Y));
        var col = max ? ColGold : ColIvory;
        var r = 4f * dScale;
        dl.AddRectFilled(min, min + new Vector2(w, h),
            ImGui.ColorConvertFloat4ToU32(max ? new Vector4(0.24f, 0.18f, 0.06f, 0.70f) : new Vector4(0.05f, 0.06f, 0.09f, 0.70f)), r);
        dl.AddRect(min, min + new Vector2(w, h), ImGui.ColorConvertFloat4ToU32(col with { W = max ? 0.55f : 0.30f }), r);
        dl.AddText(new Vector2(MathF.Round(min.X + (w - ts.X) * 0.5f), MathF.Round(min.Y + (h - ts.Y) * 0.5f)),
            ImGui.ColorConvertFloat4ToU32(col with { W = max ? 1f : 0.85f }), text);
        return w;
    }

    // ---------- hero card ----------

    private void DrawJobHeroCard(GearsetInfo gs, float dScale)
    {
        var dl = ImGui.GetWindowDrawList();
        var w = ImGui.GetContentRegionAvail().X;
        var h = MathF.Round(108f * dScale);
        var pos = ImGui.GetCursorScreenPos();
        var max = pos + new Vector2(w, h);
        var jobCol = GameDataService.GetJobColor(gs.ClassJobId, gs.Role);

        dl.AddRectFilled(pos, max, ImGui.ColorConvertFloat4ToU32(new Vector4(0.03f, 0.04f, 0.06f, 0.85f)), 10f);
        DrawJobGradient(dl, pos, max, jobCol, 0.55f);
        dl.AddRect(pos, max, ImGui.ColorConvertFloat4ToU32(gs.IsEquipped ? ColGold with { W = 0.80f } : jobCol with { W = 0.60f }), 10f, ImDrawFlags.None, 1.3f);

        var emblem = MathF.Round(62f * dScale);
        var c = new Vector2(pos.X + 14f * dScale + emblem * 0.5f, pos.Y + h * 0.5f);
        DrawJobEmblem(dl, c, emblem, gs, jobCol, strong: true);

        var tx = c.X + emblem * 0.5f + 14f * dScale;
        var ty = pos.Y + 12f * dScale;
        var textW = max.X - tx - 10f * dScale;
        using (_fonts.MiedingerHeader.Push())
        {
            var job = TruncateText(gs.JobName.ToUpperInvariant(), textW - 60f * dScale);
            StageBackdropRenderer.AddScaledTextShadow(dl, new Vector2(tx, ty), ImGui.GetFontSize(),
                ImGui.ColorConvertFloat4ToU32(Vector4.Lerp(ColIvory, jobCol, 0.35f)), job);
            if (job != gs.JobName.ToUpperInvariant()) ShowFullTextOnHover(new Vector2(tx, ty), ImGui.CalcTextSize(job), gs.JobName);
            ty += ImGui.GetFontSize() + 3f * dScale;
        }
        DrawLevelBadge(dl, new Vector2(max.X - 10f * dScale, pos.Y + 10f * dScale), gs, dScale);

        // Linked plate: same Miedinger "PLATE n" tag as the job rows, right-aligned on the sub line.
        var plateW = 0f;
        if (gs.GlamourPlateLink > 0)
        {
            var lineH = ImGui.GetTextLineHeight();
            using (_fonts.MiedingerSmall.Push())
            {
                var tag = $"PLATE {gs.GlamourPlateLink}";
                var ps = ImGui.CalcTextSize(tag);
                plateW = ps.X + 12f * dScale;
                dl.AddText(new Vector2(MathF.Round(max.X - 10f * dScale - ps.X), MathF.Round(ty + (lineH - ps.Y) * 0.5f)),
                    ImGui.ColorConvertFloat4ToU32(ColGlamour with { W = 0.95f }), tag);
            }
        }

        var sub = GearsetSubtitle(gs);
        AddTextFit(dl, new Vector2(MathF.Round(tx), MathF.Round(ty)), ImGui.ColorConvertFloat4ToU32(gs.IsEquipped ? ColGold : ColGoldMuted), sub, textW - plateW);

        var btnH = MathF.Round((gs.IsEquipped || gs.Id == GameDataService.NoGearsetId ? 24f : 28f) * dScale);
        ImGui.SetCursorScreenPos(new Vector2(tx, max.Y - btnH - 10f * dScale));
        var btnW = max.X - tx - 10f * dScale;
        if (gs.Id == GameDataService.NoGearsetId)
        {
            if (DrawFf80ActionButton("##CreateGsBtn", Loc.T("Criar gearset com o equipamento atual"), new Vector2(btnW, btnH), primaryGold: true, dScale))
                CreateGearsetFromWorn();
        }
        else if (gs.IsEquipped)
        {
            if (DrawFf80ActionButton("##SaveGsBtn", Loc.T("Salvar Mudanças no Gearset"), new Vector2(btnW, btnH), primaryGold: false, dScale)
                && _gameData.UpdateGearset(gs.Id))
            {
                RefreshData();
            }
        }
        else if (DrawJobEquipButton("##EquipGsBtn", gs, new Vector2(btnW, MathF.Round(28f * dScale)), dScale))
        {
            EquipAndSelect(gs);
        }

        ImGui.SetCursorScreenPos(new Vector2(pos.X, max.Y + 8f * dScale));
    }

    // ---------- role pills (width proportional to their text, so nothing is cut) ----------

    private void DrawRolePills(float dScale)
    {
        (JobRoleCategory Role, string Label)[] pills =
        [
            (JobRoleCategory.All, Loc.T("Todos")), (JobRoleCategory.Tank, "Tank"), (JobRoleCategory.Healer, "Heal"),
            (JobRoleCategory.Dps, "DPS"), (JobRoleCategory.CrafterGatherer, "DoH/L"),
        ];
        var dl = ImGui.GetWindowDrawList();
        var availW = ImGui.GetContentRegionAvail().X;
        var gap = MathF.Round(4f * dScale);
        var dot = 6f * dScale;
        var texts = pills.Select(p => $"{p.Label} {(p.Role == JobRoleCategory.All ? _gearsets.Count : _gearsets.Count(g => g.Role == p.Role))}").ToArray();
        var natural = texts.Select(t => ImGui.CalcTextSize(t).X + dot + 14f * dScale).ToArray();
        var scale = (availW - gap * (pills.Length - 1)) / natural.Sum();
        var pillH = MathF.Round(ImGui.GetTextLineHeight() + 8f * dScale);

        for (var i = 0; i < pills.Length; i++)
        {
            if (i > 0) ImGui.SameLine(0, gap);
            var role = pills[i].Role;
            var col = role == JobRoleCategory.All ? ColGold : GameDataService.GetRoleColor(role);
            var w = MathF.Floor(natural[i] * scale);
            var pos = ImGui.GetCursorScreenPos();
            if (ImGui.InvisibleButton($"##rolePill_{role}", new Vector2(w, pillH))) _roleFilter = role;
            var hov = ImGui.IsItemHovered();
            var act = _roleFilter == role;
            var max = pos + new Vector2(w, pillH);

            dl.AddRectFilled(pos, max, ImGui.ColorConvertFloat4ToU32(col with { W = act ? 0.26f : hov ? 0.14f : 0.06f }), pillH * 0.5f);
            dl.AddRect(pos, max, ImGui.ColorConvertFloat4ToU32(col with { W = act ? 0.85f : 0.30f }), pillH * 0.5f, ImDrawFlags.None, act ? 1.3f : 1f);
            var ts = ImGui.CalcTextSize(texts[i]);
            var startX = pos.X + (w - ts.X - dot - 4f * dScale) * 0.5f;
            dl.AddCircleFilled(new Vector2(startX + dot * 0.5f, pos.Y + pillH * 0.5f), dot * 0.45f, ImGui.ColorConvertFloat4ToU32(col), 12);
            dl.AddText(new Vector2(MathF.Round(startX + dot + 4f * dScale), MathF.Round(pos.Y + (pillH - ts.Y) * 0.5f)),
                ImGui.ColorConvertFloat4ToU32(act || hov ? ColIvory : ColTextDim), texts[i]);
        }
        ImGui.Dummy(new Vector2(1f, MathF.Round(2f * dScale)));
    }

    private void DrawRoleSectionHeader(string name, int count, Vector4 col, float dScale)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos() + new Vector2(2f, 4f * dScale);
        var w = ImGui.GetContentRegionAvail().X;
        StageBackdropRenderer.DrawDiamondFilled(dl, pos + new Vector2(4f * dScale, ImGui.GetTextLineHeight() * 0.5f), 3.2f * dScale, ImGui.ColorConvertFloat4ToU32(col));
        var label = $"{name}  {count}";
        dl.AddText(new Vector2(MathF.Round(pos.X + 12f * dScale), MathF.Round(pos.Y)), ImGui.ColorConvertFloat4ToU32(col), label);
        var lx = pos.X + 12f * dScale + ImGui.CalcTextSize(label).X + 8f * dScale;
        var ly = pos.Y + ImGui.GetTextLineHeight() * 0.5f;
        if (lx < pos.X + w - 4f)
        {
            var a = ImGui.ColorConvertFloat4ToU32(col with { W = 0.55f });
            var z = ImGui.ColorConvertFloat4ToU32(col with { W = 0f });
            dl.AddRectFilledMultiColor(new Vector2(lx, ly), new Vector2(pos.X + w - 4f, ly + 1f), a, z, z, a);
        }
        ImGui.Dummy(new Vector2(w, ImGui.GetTextLineHeight() + 10f * dScale));
    }

    // ---------- list row ----------

    private void DrawJobRow(GearsetInfo gs, bool selected, float dScale, List<GearsetInfo>? jobGearsets = null)
    {
        var w = ImGui.GetContentRegionAvail().X;
        var h = MathF.Round(56f * dScale);
        var pos = ImGui.GetCursorScreenPos();
        var max = pos + new Vector2(w, h);
        ImGui.InvisibleButton($"##jobRow_{gs.Id}", new Vector2(w, h));
        var hov = ImGui.IsItemHovered();
        if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
            SelectGearset(gs);
        var others = jobGearsets is { Count: > 1 } ? jobGearsets : null;
        if (others != null && ImGui.BeginPopupContextItem($"##jobRowCtx_{gs.Id}"))
        {
            ImGui.TextColored(ColGoldMuted, Loc.T("Gearsets de {0}", gs.JobName));
            ImGui.Separator();
            foreach (var g in others)
            {
                var label = $"{(string.IsNullOrWhiteSpace(g.Name) ? g.JobName : g.Name)}  ·  iLv {g.ItemLevel}"
                            + (g.GlamourPlateLink > 0 ? $"  ·  PLATE {g.GlamourPlateLink}" : string.Empty)
                            + (g.IsEquipped ? $"  ({Loc.T("equipado")})" : string.Empty);
                if (ImGui.MenuItem($"{label}##gsPick{g.Id}", string.Empty, g.Id == gs.Id))
                {
                    _config.GearsetChoiceByJob[g.ClassJobId] = g.Id;
                    _config.Save();
                    SelectGearset(g);
                }
            }
            ImGui.EndPopup();
        }
        if (hov && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left) && _config.DoubleClickToEquip && !gs.IsEquipped)
            EquipAndSelect(gs);
        ImGui.Dummy(new Vector2(1f, MathF.Round(4f * dScale)));
        if (!ImGui.IsRectVisible(pos, max)) return;

        var dl = ImGui.GetWindowDrawList();
        var jobCol = GameDataService.GetJobColor(gs.ClassJobId, gs.Role);

        dl.AddRectFilled(pos, max, ImGui.ColorConvertFloat4ToU32(new Vector4(0.03f, 0.04f, 0.06f, 0.80f)), 8f);
        DrawJobGradient(dl, pos, max, jobCol, hov || selected ? 0.52f : 0.32f);

        // (no left accent bar: users read it as a status; the job colour is in the gradient, the equipped one has a gold border)
        var border = gs.IsEquipped ? ColGold with { W = 0.85f } : selected ? jobCol with { W = 0.85f } : hov ? new Vector4(0.97f, 0.97f, 0.95f, 0.40f) : jobCol with { W = 0.18f };
        dl.AddRect(pos, max, ImGui.ColorConvertFloat4ToU32(border), 8f, ImDrawFlags.None, gs.IsEquipped || selected ? 1.5f : 1f);

        var emblem = MathF.Round(40f * dScale);
        var c = new Vector2(pos.X + 12f * dScale + emblem * 0.5f, pos.Y + h * 0.5f);
        DrawJobEmblem(dl, c, emblem, gs, jobCol, strong: hov || selected || gs.IsEquipped);

        var tx = c.X + emblem * 0.5f + 12f * dScale;
        var badgeW = DrawLevelBadge(dl, new Vector2(max.X - 8f * dScale, pos.Y + 8f * dScale), gs, dScale);
        var textW = max.X - tx - badgeW - 16f * dScale;

        using (_fonts.MiedingerMedium.Push())
        {
            var job = TruncateText(gs.JobName.ToUpperInvariant(), textW);
            StageBackdropRenderer.AddScaledTextShadow(dl, new Vector2(tx, pos.Y + 8f * dScale), ImGui.GetFontSize(),
                ImGui.ColorConvertFloat4ToU32(gs.IsEquipped ? ColGold : Vector4.Lerp(ColIvory, jobCol, 0.30f)), job);
            if (job != gs.JobName.ToUpperInvariant()) ShowFullTextOnHover(new Vector2(tx, pos.Y + 8f * dScale), ImGui.CalcTextSize(job), gs.JobName);
        }

        // Linked glamour plate: a readable "PLATE n" tag (it used to be an unexplained purple dot).
        var subY = MathF.Round(max.Y - ImGui.GetTextLineHeight() - 7f * dScale);
        var plateW = 0f;
        if (gs.GlamourPlateLink > 0)
        {
            using (_fonts.MiedingerSmall.Push())
            {
                var tag = $"PLATE {gs.GlamourPlateLink}";
                var ps = ImGui.CalcTextSize(tag);
                plateW = ps.X + 12f * dScale;
                dl.AddText(new Vector2(MathF.Round(max.X - 8f * dScale - ps.X), MathF.Round(max.Y - ps.Y - 8f * dScale)),
                    ImGui.ColorConvertFloat4ToU32(ColGlamour with { W = hov || selected ? 0.95f : 0.70f }), tag);
            }
        }

        var sub = GearsetSubtitle(gs);
        if (others != null) sub += $"  ·  {Loc.T("{0} gearsets", others.Count)}"; // more than one for this job
        AddTextFit(dl, new Vector2(MathF.Round(tx), subY), ImGui.ColorConvertFloat4ToU32(others != null ? ColGoldMuted : ColTextDim), sub, max.X - tx - 10f * dScale - plateW);

        if (hov && !ImGui.IsPopupOpen($"##jobRowCtx_{gs.Id}"))
        {
            var tip = gs.IsEquipped
                ? Loc.T("{0} ({1} Lv.{2})\nGearset atualmente equipado.", gs.Name, gs.JobName, gs.JobLevel)
                : Loc.T("{0} ({1} Lv.{2})\nClique: Pré-visualizar em 3D\nDuplo clique: Equipar Gearset", gs.Name, gs.JobName, gs.JobLevel);
            if (GearsetNameRepeatsJob(gs))
            {
                // "Paladin (Paladin Lv.100)" → "Paladin Lv.100": the first line only, every language keeps its own rest
                var nl = tip.IndexOf('\n');
                tip = $"{gs.JobName} Lv.{gs.JobLevel}" + (nl >= 0 ? tip[nl..] : string.Empty);
            }
            if (gs.GlamourPlateLink > 0) tip += "\n" + Loc.T("Vinculado ao Glamour Plate {0}.", gs.GlamourPlateLink);
            if (others != null) tip += "\n" + Loc.T("Botão direito: escolher outro gearset deste job ({0}).", others.Count);
            ImGui.SetTooltip(tip);
        }
    }

    /// <summary>"Gearset name · iLv N" under a job title; the name is left out when it only repeats the job ("Monk").</summary>
    private static string GearsetSubtitle(GearsetInfo gs)
        => GearsetNameRepeatsJob(gs) ? $"iLv {gs.ItemLevel}" : $"{gs.Name.Trim()}  ·  iLv {gs.ItemLevel}";

    /// <summary>The gearset is just named after its job ("Monk", "MNK") or has no name: no need to show it twice.</summary>
    private static bool GearsetNameRepeatsJob(GearsetInfo gs)
    {
        var name = gs.Name.Trim();
        return name.Length == 0
               || string.Equals(name, gs.JobName, StringComparison.CurrentCultureIgnoreCase)
               || string.Equals(name, gs.JobAbbreviation, StringComparison.CurrentCultureIgnoreCase);
    }
}
