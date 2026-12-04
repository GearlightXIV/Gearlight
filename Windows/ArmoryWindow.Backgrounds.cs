using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Gearlight.Localization;
using Gearlight.Rendering;

namespace Gearlight.Windows;

/// <summary>
/// Background gallery (main screen, bottom-left button): category tabs + thumbnail grid with live previews.
/// Thumbnails are requested only while visible, so the big game textures are loaded lazily and released by Dalamud
/// once scrolled away. Picking a card applies it immediately (and is saved per job by CharacterStageRenderer).
/// </summary>
public sealed partial class ArmoryWindow
{
    private enum BgCategory { Regions, Duties, Sightseeing, Plates, Portraits, Gradients, Custom, Particles }

    private BgCategory _bgCategory = BgCategory.Regions;
    private int _dutyBgFilter; // 0 = All, 1 = Dungeons, 2 = Trials, 3 = Raids, 4 = Other
    private bool _bgCategorySynced;

    private static readonly (StageTheme Theme, string Name, Vector3 Top, Vector3 Mid, Vector3 Glow)[] GradientThemes =
    [
        (StageTheme.DarkForest, "Gradiente: Floresta Sombria", new(0.03f, 0.08f, 0.11f), new(0.11f, 0.34f, 0.30f), new(0.24f, 0.68f, 0.58f)),
        (StageTheme.AetherGold, "Gradiente: Aether Dourado", new(0.06f, 0.05f, 0.10f), new(0.28f, 0.21f, 0.12f), new(0.98f, 0.78f, 0.36f)),
        (StageTheme.VoidAbyss, "Gradiente: Abismo do Void", new(0.05f, 0.02f, 0.10f), new(0.28f, 0.08f, 0.32f), new(0.72f, 0.28f, 0.96f)),
        (StageTheme.IshgardFrost, "Gradiente: Gelo de Ishgard", new(0.03f, 0.06f, 0.13f), new(0.18f, 0.34f, 0.48f), new(0.46f, 0.80f, 1.00f)),
        (StageTheme.InfernoEmber, "Gradiente: Fogo de Ifrit", new(0.08f, 0.02f, 0.02f), new(0.36f, 0.10f, 0.04f), new(1.00f, 0.52f, 0.18f)),
    ];

    private static BgCategory CategoryOf(StageTheme t) => t switch
    {
        StageTheme.FfxivRegion => BgCategory.Regions,
        StageTheme.FfxivDuty => BgCategory.Duties,
        StageTheme.FfxivSightseeing => BgCategory.Sightseeing,
        StageTheme.FfxivCharaCard => BgCategory.Plates,
        StageTheme.InGameBannerBg => BgCategory.Portraits,
        StageTheme.CustomImage => BgCategory.Custom,
        _ => BgCategory.Gradients,
    };

    private static bool SupportsHorizontalPan(StageTheme t)
        => t is StageTheme.FfxivRegion or StageTheme.FfxivDuty or StageTheme.FfxivSightseeing;

    private bool MatchesDutyFilter(Gearlight.Services.DutyBgOption d) => _dutyBgFilter switch
    {
        1 => d.ContentTypeId is 2 or 21 or 30,          // Dungeons, Deep Dungeons, V&C Dungeons
        2 => d.ContentTypeId == 4,                       // Trials
        3 => d.ContentTypeId is 5 or 28 or 37,           // Raids, Alliance Raids, Ultimates, Chaotic
        4 => d.ContentTypeId is not (2 or 4 or 5 or 21 or 28 or 30 or 37), // PvP, Gold Saucer, Field Ops, etc.
        _ => true,
    };

    private void DrawBackgroundGallery(float dScale)
    {
        DrawFf80DrawerHeader(Loc.T("CENÁRIO DE FUNDO"), dScale);

        if (!_bgCategorySynced)
        {
            _bgCategory = CategoryOf(_config.Theme); // open on the tab of the current background
            _bgCategorySynced = true;
        }

        DrawBgCategoryTabs(dScale);

        var gap = MathF.Round(5f * dScale);
        var btnH = MathF.Round(ImGui.GetFrameHeight());
        var randW = MathF.Round(78f * dScale);

        if (_bgCategory is BgCategory.Regions or BgCategory.Duties or BgCategory.Sightseeing or BgCategory.Plates or BgCategory.Portraits)
        {
            ImGui.SetNextItemWidth(-(randW + gap));
            ImGui.InputTextWithHint("##BgGallerySearch", Loc.T("Buscar fundo..."), ref _bgSearch, 48);
            ImGui.SameLine(0, gap);
            if (DrawFf80ActionButton("##BgGalleryRandom", Loc.T("Aleatório"), new Vector2(randW, btnH), primaryGold: false, dScale))
                PickRandomBackground();
        }

        if (_bgCategory == BgCategory.Regions)
        {
            var followZone = _config.FollowCurrentZoneBg;
            if (ImGui.Checkbox(Loc.T("Seguir mapa onde estou agora"), ref followZone))
                ApplyBackground(() => { _config.Theme = StageTheme.FfxivRegion; _config.FollowCurrentZoneBg = followZone; });
        }
        else if (_bgCategory == BgCategory.Duties)
        {
            string[] dutyFilters = [Loc.T("Todos"), Loc.T("Dungeons"), Loc.T("Trials"), Loc.T("Raids"), Loc.T("Outros")];
            DrawUnderlineTabs("dutyFilter", dutyFilters, ref _dutyBgFilter, dScale);
        }

        // Sliders + the per-job checkbox live under the grid; reserve their height so only the grid scrolls and the
        // footer always stays in view.
        var sliderRows = (_bgCategory == BgCategory.Particles ? 1 : SupportsHorizontalPan(_config.Theme) ? 3 : 2) + 1;
        var footerH = sliderRows * (ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.Y) + MathF.Round(6f * dScale);

        ImGui.PushStyleColor(ImGuiCol.ChildBg, ColGlassWell);
        if (ImGui.BeginChild("##BgGalleryGrid", new Vector2(0, -footerH), false))
        {
            switch (_bgCategory)
            {
                case BgCategory.Regions: DrawRegionCards(dScale); break;
                case BgCategory.Duties: DrawDutyCards(dScale); break;
                case BgCategory.Sightseeing: DrawSightseeingCards(dScale); break;
                case BgCategory.Plates: DrawIconCards(_gameData.CharaCardBackgrounds.Select(c => (c.RowId, c.Name, c.ImageIconId)), StageTheme.FfxivCharaCard, dScale); break;
                case BgCategory.Portraits: DrawIconCards(_gameData.BannerBackgrounds.Select(b => (b.RowId, b.Name, b.ImageIconId)), StageTheme.InGameBannerBg, dScale); break;
                case BgCategory.Gradients: DrawGradientCards(dScale); break;
                case BgCategory.Custom: DrawCustomImageCard(dScale); break;
                case BgCategory.Particles: DrawParticleCards(dScale); break;
            }
        }
        ImGui.EndChild();
        ImGui.PopStyleColor();

        if (_bgCategory == BgCategory.Particles) DrawParticleDensitySlider();
        else DrawBackgroundSliders();

        var perJob = _config.BackgroundPerJob;
        if (ImGui.Checkbox(Loc.T("Fundo diferente para cada job"), ref perJob))
        {
            _config.BackgroundPerJob = perJob;
            if (perJob && _stageRenderer.ActiveClassJobId != 0) _config.BackgroundByJob[_stageRenderer.ActiveClassJobId] = Gearlight.Services.JobBackgroundChoice.Capture(_config);
            _config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(Loc.T("Ligado: cada job lembra o seu fundo. Desligado: o mesmo fundo em todos os jobs."));
    }

    private void DrawBgCategoryTabs(float dScale)
    {
        string[] row1 = [Loc.T("Regiões"), Loc.T("Duties"), Loc.T("Vistas"), Loc.T("Placas")];
        string[] row2 = [Loc.T("Retratos"), Loc.T("Gradientes"), Loc.T("Imagem"), Loc.T("Partículas")];
        // both rows share the column widths (alignWith), so the grid lines up
        var idx1 = (int)_bgCategory < 4 ? (int)_bgCategory : -1;
        if (DrawUnderlineTabs("bgTab1", row1, ref idx1, dScale, row2) && idx1 >= 0)
        {
            _bgCategory = (BgCategory)idx1;
            _bgSearch = string.Empty;
        }
        var idx2 = (int)_bgCategory >= 4 ? (int)_bgCategory - 4 : -1;
        if (DrawUnderlineTabs("bgTab2", row2, ref idx2, dScale, row1) && idx2 >= 0)
        {
            _bgCategory = (BgCategory)(idx2 + 4);
            _bgSearch = string.Empty;
        }
    }

    /// <summary>
    /// Tab strip shared by the gallery drawers, in the same style as the Profile tabs (DrawFf80TabButton: Miedinger
    /// uppercase, gold frame when selected); returns true when the tab changed.
    /// </summary>
    /// <param name="alignWith">Labels of a strip stacked with this one: each column fits the longer label of the two, so both line up.</param>
    private bool DrawUnderlineTabs(string id, string[] names, ref int active, float dScale, string[]? alignWith = null)
    {
        var changed = false;
        var availW = ImGui.GetContentRegionAvail().X;
        var gap = MathF.Round(5f * dScale);
        var pad = MathF.Round(10f * dScale); // per side: inside auto-sized popups the strip still gets room for its labels
        var tabH = MathF.Round(22f * dScale);
        float[] textW;
        using (_fonts.MiedingerSmall.Push())
        {
            textW = names.Select((n, i) =>
            {
                var w = ImGui.CalcTextSize(n.ToUpperInvariant()).X;
                if (alignWith is { } other && i < other.Length) w = MathF.Max(w, ImGui.CalcTextSize(other[i].ToUpperInvariant()).X);
                return w;
            }).ToArray();
        }
        availW = MathF.Max(availW, textW.Sum() + pad * 2f * names.Length + gap * (names.Length - 1));
        // Each tab gets its label width plus an equal share of what's left (long labels don't get cut by short ones).
        var room = availW - gap * (names.Length - 1);
        var spare = room - textW.Sum();
        var used = 0f;
        for (var i = 0; i < names.Length; i++)
        {
            if (i > 0) ImGui.SameLine(0, gap);
            var w = i == names.Length - 1 ? room - used
                : MathF.Floor(spare >= 0f ? textW[i] + spare / names.Length : room * textW[i] / textW.Sum());
            used += w;
            if (DrawFf80TabButton($"##{id}_{i}", names[i], new Vector2(w, tabH), dScale, active == i) && active != i)
            {
                active = i;
                changed = true;
            }
        }
        return changed;
    }

    private bool MatchesBgSearch(string name) =>
        string.IsNullOrWhiteSpace(_bgSearch) || name.Contains(_bgSearch, StringComparison.OrdinalIgnoreCase);

    private void ApplyBackground(Action change)
    {
        change();
        _config.Save();
        _stageRenderer.RefreshBackground();
    }

    private void PickRandomBackground()
    {
        switch (_bgCategory)
        {
            case BgCategory.Regions when _gameData.RegionBackgrounds.Count > 0:
                var reg = _gameData.RegionBackgrounds[Random.Shared.Next(_gameData.RegionBackgrounds.Count)];
                ApplyBackground(() => { _config.Theme = StageTheme.FfxivRegion; _config.FollowCurrentZoneBg = false; _config.SelectedRegionBgId = reg.RowId; });
                break;
            case BgCategory.Duties:
                var dutyPool = _gameData.DutyBackgrounds.Where(MatchesDutyFilter).ToList();
                if (dutyPool.Count > 0)
                {
                    var duty = dutyPool[Random.Shared.Next(dutyPool.Count)];
                    ApplyBackground(() => { _config.Theme = StageTheme.FfxivDuty; _config.SelectedDutyBgId = duty.RowId; });
                }
                break;
            case BgCategory.Sightseeing when _gameData.SightseeingBackgrounds.Count > 0:
                var vista = _gameData.SightseeingBackgrounds[Random.Shared.Next(_gameData.SightseeingBackgrounds.Count)];
                ApplyBackground(() => { _config.Theme = StageTheme.FfxivSightseeing; _config.SelectedSightseeingBgId = vista.RowId; });
                break;
            case BgCategory.Plates when _gameData.CharaCardBackgrounds.Count > 0:
                var card = _gameData.CharaCardBackgrounds[Random.Shared.Next(_gameData.CharaCardBackgrounds.Count)];
                ApplyBackground(() => { _config.Theme = StageTheme.FfxivCharaCard; _config.SelectedCharaCardBgId = card.RowId; });
                break;
            case BgCategory.Portraits when _gameData.BannerBackgrounds.Count > 0:
                var ban = _gameData.BannerBackgrounds[Random.Shared.Next(_gameData.BannerBackgrounds.Count)];
                ApplyBackground(() => { _config.Theme = StageTheme.InGameBannerBg; _config.SelectedBannerBgId = ban.RowId; });
                break;
        }
    }

    // ---------- grid ----------

    /// <summary>Lays out cards in a 2-column grid; returns true when the card was clicked.</summary>
    private bool DrawGalleryCard(string id, string label, bool selected, float aspect, Action<ImDrawListPtr, Vector2, Vector2> drawThumb, float dScale, string? tooltip = null)
    {
        var gap = MathF.Round(6f * dScale);
        var colW = MathF.Floor((ImGui.GetContentRegionAvail().X - gap) * 0.5f);
        var cardH = MathF.Round(colW / aspect);

        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton(id, new Vector2(colW, cardH));
        var hov = ImGui.IsItemHovered();
        var max = pos + new Vector2(colW, cardH);
        var dl = ImGui.GetWindowDrawList();
        const float round = 6f;

        if (ImGui.IsRectVisible(pos, max))
        {
            dl.AddRectFilled(pos, max, ImGui.ColorConvertFloat4ToU32(new Vector4(0.06f, 0.07f, 0.10f, 0.9f)), round);
            drawThumb(dl, pos, max);

            // name strip
            var stripH = MathF.Round(ImGui.GetTextLineHeight() + 6f * dScale);
            var clear = ImGui.ColorConvertFloat4ToU32(new Vector4(0f, 0f, 0f, 0f));
            var dark = ImGui.ColorConvertFloat4ToU32(new Vector4(0.01f, 0.015f, 0.03f, 0.82f));
            dl.AddRectFilledMultiColor(new Vector2(pos.X, max.Y - stripH * 1.6f), new Vector2(max.X, max.Y - stripH), clear, clear, dark, dark);
            dl.AddRectFilled(new Vector2(pos.X, max.Y - stripH), max, dark, round, ImDrawFlags.RoundCornersBottom);
            AddTextFit(dl, new Vector2(pos.X + 5f * dScale, max.Y - stripH + 3f * dScale), ImGui.ColorConvertFloat4ToU32(selected ? ColGold : ColIvory), label, colW - 10f * dScale);

            var borderCol = selected ? ColGold : hov ? new Vector4(0.97f, 0.97f, 0.95f, 0.75f) : new Vector4(0.92f, 0.85f, 0.66f, 0.22f);
            dl.AddRect(pos, max, ImGui.ColorConvertFloat4ToU32(borderCol), round, ImDrawFlags.None, selected ? 2.2f : 1f);
            if (selected)
            {
                var c = new Vector2(max.X - 11f * dScale, pos.Y + 11f * dScale);
                dl.AddCircleFilled(c, 8f * dScale, ImGui.ColorConvertFloat4ToU32(ColGold), 16);
                dl.AddPolyline(ref (new[] { c + new Vector2(-4f, 0f) * dScale, c + new Vector2(-1f, 3f) * dScale, c + new Vector2(4f, -3f) * dScale })[0], 3,
                    ImGui.ColorConvertFloat4ToU32(new Vector4(0.05f, 0.05f, 0.07f, 1f)), ImDrawFlags.None, 1.8f * dScale);
            }
        }

        if (hov) ImGui.SetTooltip(tooltip ?? label);

        // 2-column flow
        _galleryColumn ^= 1;
        if (_galleryColumn == 1) ImGui.SameLine(0, gap);
        else ImGui.Dummy(new Vector2(0, gap * 0.25f));
        return clicked;
    }

    private int _galleryColumn;

    private static void DrawCoverImage(ImDrawListPtr dl, IDalamudTextureWrap wrap, Vector2 min, Vector2 max, float rounding)
    {
        // "object-fit: cover": crop the texture to the card's aspect, centered.
        var boxAspect = (max.X - min.X) / Math.Max(1f, max.Y - min.Y);
        var texAspect = wrap.Width / (float)Math.Max(1, wrap.Height);
        Vector2 uv0 = Vector2.Zero, uv1 = Vector2.One;
        if (texAspect > boxAspect)
        {
            var w = boxAspect / texAspect;
            uv0.X = (1f - w) * 0.5f; uv1.X = uv0.X + w;
        }
        else
        {
            var h = texAspect / boxAspect;
            uv0.Y = (1f - h) * 0.5f; uv1.Y = uv0.Y + h;
        }
        dl.AddImageRounded(wrap.Handle, min, max, uv0, uv1, 0xFFFFFFFF, rounding, ImDrawFlags.RoundCornersAll);
    }

    private void DrawLoadingShimmer(ImDrawListPtr dl, Vector2 min, Vector2 max)
    {
        var t = (float)(ImGui.GetTime() % 1.6) / 1.6f;
        var x = min.X + (max.X - min.X) * t;
        var a = ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0f));
        var b = ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0.06f));
        dl.AddRectFilledMultiColor(new Vector2(Math.Max(min.X, x - 30f), min.Y), new Vector2(x, max.Y), a, b, b, a);
    }

    private void BeginGrid() => _galleryColumn = 0;

    private void EndGrid()
    {
        if (_galleryColumn == 1) ImGui.NewLine();
    }

    private void DrawRegionCards(float dScale)
    {
        var autoId = _config.FollowCurrentZoneBg ? _gameData.GetLoadingImageIdForTerritory(_clientState.TerritoryType) : (ushort)0;
        var activeId = _config.Theme == StageTheme.FfxivRegion ? (autoId > 0 ? autoId : _config.SelectedRegionBgId) : (ushort)0;

        BeginGrid();
        foreach (var reg in _gameData.RegionBackgrounds)
        {
            if (!MatchesBgSearch(reg.Name)) continue;
            var path = reg.TexPath;
            if (DrawGalleryCard($"##bgreg_{reg.RowId}", reg.Name, reg.RowId == activeId, 16f / 9f, (dl, a, b) =>
                {
                    var wrap = _textureProvider.GetFromGame(path).GetWrapOrDefault();
                    if (wrap != null) DrawCoverImage(dl, wrap, a, b, 6f);
                    else DrawLoadingShimmer(dl, a, b);
                }, dScale))
            {
                var id = reg.RowId;
                ApplyBackground(() => { _config.Theme = StageTheme.FfxivRegion; _config.FollowCurrentZoneBg = false; _config.SelectedRegionBgId = id; });
            }
        }
        EndGrid();
    }

    private void DrawDutyCards(float dScale)
    {
        var activeId = _config.Theme == StageTheme.FfxivDuty ? _config.SelectedDutyBgId : 0u;

        BeginGrid();
        foreach (var duty in _gameData.DutyBackgrounds)
        {
            if (!MatchesDutyFilter(duty) || !MatchesBgSearch(duty.Name)) continue;
            var iconId = duty.ImageIconId;
            if (DrawGalleryCard($"##bgduty_{duty.RowId}", duty.Name, duty.RowId == activeId, 2.2f, (dl, a, b) =>
                {
                    var wrap = _textureProvider.TryGetIcon(iconId, false, true);
                    if (wrap != null) DrawCoverImage(dl, wrap, a, b, 6f);
                    else DrawLoadingShimmer(dl, a, b);
                }, dScale))
            {
                var id = duty.RowId;
                ApplyBackground(() => { _config.Theme = StageTheme.FfxivDuty; _config.SelectedDutyBgId = id; });
            }
        }
        EndGrid();
    }

    private void DrawSightseeingCards(float dScale)
    {
        var activeId = _config.Theme == StageTheme.FfxivSightseeing ? _config.SelectedSightseeingBgId : 0u;

        BeginGrid();
        foreach (var vista in _gameData.SightseeingBackgrounds)
        {
            if (!MatchesBgSearch(vista.Name) && !MatchesBgSearch(vista.ZoneName)) continue;
            var iconId = vista.ImageIconId;
            var tip = string.IsNullOrWhiteSpace(vista.ZoneName) ? vista.Name : $"{vista.Name} — {vista.ZoneName}";
            if (DrawGalleryCard($"##bgvista_{vista.RowId}", vista.Name, vista.RowId == activeId, 16f / 10f, (dl, a, b) =>
                {
                    var wrap = _textureProvider.TryGetIcon(iconId, false, true);
                    if (wrap != null) DrawCoverImage(dl, wrap, a, b, 6f);
                    else DrawLoadingShimmer(dl, a, b);
                }, dScale, tip))
            {
                var id = vista.RowId;
                ApplyBackground(() => { _config.Theme = StageTheme.FfxivSightseeing; _config.SelectedSightseeingBgId = id; });
            }
        }
        EndGrid();
    }

    private void DrawIconCards(IEnumerable<(ushort RowId, string Name, uint IconId)> items, StageTheme theme, float dScale)
    {
        var activeId = _config.Theme != theme ? (ushort)0
            : theme == StageTheme.FfxivCharaCard ? _config.SelectedCharaCardBgId : _config.SelectedBannerBgId;

        BeginGrid();
        foreach (var (rowId, name, iconId) in items)
        {
            if (!MatchesBgSearch(name)) continue;
            if (DrawGalleryCard($"##bgicon_{theme}_{rowId}", name, rowId == activeId, 16f / 10f, (dl, a, b) =>
                {
                    var wrap = _textureProvider.TryGetIcon(iconId, false, true);
                    if (wrap != null) DrawCoverImage(dl, wrap, a, b, 6f);
                    else DrawLoadingShimmer(dl, a, b);
                }, dScale))
            {
                ApplyBackground(() =>
                {
                    _config.Theme = theme;
                    if (theme == StageTheme.FfxivCharaCard) _config.SelectedCharaCardBgId = rowId;
                    else _config.SelectedBannerBgId = rowId;
                });
            }
        }
        EndGrid();
    }

    private void DrawGradientCards(float dScale)
    {
        BeginGrid();
        foreach (var (theme, name, top, mid, glow) in GradientThemes)
        {
            var label = Loc.T(name);
            if (DrawGalleryCard($"##bggrad_{theme}", label, _config.Theme == theme, 16f / 9f, (dl, a, b) =>
                {
                    var midY = a.Y + (b.Y - a.Y) * 0.62f;
                    var cTop = ImGui.ColorConvertFloat4ToU32(new Vector4(top, 1f));
                    var cMid = ImGui.ColorConvertFloat4ToU32(new Vector4(mid, 1f));
                    dl.AddRectFilledMultiColor(a, new Vector2(b.X, midY), cTop, cTop, cMid, cMid);
                    dl.AddRectFilled(new Vector2(a.X, midY), b, ImGui.ColorConvertFloat4ToU32(new Vector4(top * 0.6f, 1f)), 6f, ImDrawFlags.RoundCornersBottom);
                    var c = new Vector2((a.X + b.X) * 0.5f, a.Y + (b.Y - a.Y) * 0.45f);
                    for (var i = 4; i >= 1; i--)
                        dl.AddCircleFilled(c, (b.Y - a.Y) * 0.12f * i, ImGui.ColorConvertFloat4ToU32(new Vector4(glow, 0.07f)), 32);
                }, dScale))
            {
                ApplyBackground(() => _config.Theme = theme);
            }
        }
        EndGrid();
    }

    private static readonly (ParticleStyle Style, string Name, Vector3 Top, Vector3 Bottom)[] ParticleCards =
    [
        (ParticleStyle.None, "Nenhuma", new(0.07f, 0.08f, 0.11f), new(0.03f, 0.03f, 0.05f)),
        (ParticleStyle.Stardust, "Poeira estelar", new(0.10f, 0.09f, 0.16f), new(0.03f, 0.03f, 0.06f)),
        (ParticleStyle.Snow, "Neve", new(0.12f, 0.17f, 0.26f), new(0.04f, 0.06f, 0.10f)),
        (ParticleStyle.Embers, "Brasas", new(0.08f, 0.03f, 0.03f), new(0.24f, 0.07f, 0.03f)),
        (ParticleStyle.Petals, "Pétalas", new(0.20f, 0.12f, 0.18f), new(0.06f, 0.04f, 0.07f)),
        (ParticleStyle.Fireflies, "Vaga-lumes", new(0.03f, 0.06f, 0.08f), new(0.04f, 0.10f, 0.06f)),
        (ParticleStyle.Rain, "Chuva", new(0.10f, 0.12f, 0.15f), new(0.04f, 0.05f, 0.07f)),
        (ParticleStyle.Crystals, "Cristais de éter", new(0.04f, 0.08f, 0.14f), new(0.02f, 0.03f, 0.07f)),
        (ParticleStyle.Leaves, "Folhas de outono", new(0.16f, 0.10f, 0.05f), new(0.05f, 0.04f, 0.03f)),
    ];

    private void DrawParticleCards(float dScale)
    {
        var current = _config.GetEffectiveParticles();
        BeginGrid();
        foreach (var (style, name, top, bottom) in ParticleCards)
        {
            if (DrawGalleryCard($"##bgpart_{style}", Loc.T(name), current == style, 16f / 9f, (dl, a, b) =>
                {
                    var cTop = ImGui.ColorConvertFloat4ToU32(new Vector4(top, 1f));
                    var cBot = ImGui.ColorConvertFloat4ToU32(new Vector4(bottom, 1f));
                    var mid = new Vector2(b.X, a.Y + (b.Y - a.Y) * 0.7f);
                    dl.AddRectFilled(a, b, cBot, 6f);
                    dl.AddRectFilledMultiColor(a + new Vector2(0f, 3f), mid, cTop, cTop, cBot, cBot);
                    dl.PushClipRect(a, b, true);
                    _backdropRenderer.DrawParticles(dl, a, b, style, _config.Theme, 0.7f, Math.Max(0.55f, dScale * 0.6f));
                    dl.PopClipRect();
                }, dScale))
            {
                _config.SetParticles(style);
                _config.Save();
            }
        }
        EndGrid();
    }

    private void DrawParticleDensitySlider()
    {
        var pct = _config.ParticleDensity * 100f;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##ParticleDensity", ref pct, 25f, 200f, Loc.T("Quantidade de partículas: %.0f%%")))
        {
            _config.ParticleDensity = Math.Clamp(pct / 100f, 0.25f, 2f);
            _config.Save();
        }
    }

    private void DrawCustomImageCard(float dScale)
    {
        BeginGrid();
        string? remove = null;
        var images = _config.CustomBackgroundPaths.Where(File.Exists).ToList();
        for (var i = 0; i < images.Count; i++)
        {
            var path = images[i];
            var inUse = _config.Theme == StageTheme.CustomImage && string.Equals(_config.CustomBackgroundPath, path, StringComparison.OrdinalIgnoreCase);

            // same geometry as DrawGalleryCard, for the remove (x) badge in the card's top-left corner
            var cardPos = ImGui.GetCursorScreenPos();
            var colW = MathF.Floor((ImGui.GetContentRegionAvail().X - MathF.Round(6f * dScale)) * 0.5f);
            var xr = 9f * dScale;
            var xc = cardPos + new Vector2(xr + 5f * dScale, xr + 5f * dScale);
            var overX = colW > 0 && Vector2.Distance(ImGui.GetMousePos(), xc) <= xr + 2f * dScale;

            var cardClicked = DrawGalleryCard($"##bgcustom_{i}", Path.GetFileName(path), inUse, 16f / 9f, (dl, a, b) =>
                {
                    var wrap = _textureProvider.GetFromFile(path).GetWrapOrDefault();
                    if (wrap != null) DrawCoverImage(dl, wrap, a, b, 6f);
                    else DrawLoadingShimmer(dl, a, b);
                }, dScale);

            var xdl = ImGui.GetWindowDrawList();
            var xCol = ImGui.ColorConvertFloat4ToU32(overX ? new Vector4(1f, 0.45f, 0.40f, 1f) : ColIvory);
            xdl.AddCircleFilled(xc, xr, ImGui.ColorConvertFloat4ToU32(new Vector4(0.03f, 0.04f, 0.07f, overX ? 0.95f : 0.75f)), 20);
            xdl.AddCircle(xc, xr, xCol, 20, 1.2f);
            var xh = xr * 0.40f;
            xdl.AddLine(xc + new Vector2(-xh, -xh), xc + new Vector2(xh, xh), xCol, 1.5f * dScale);
            xdl.AddLine(xc + new Vector2(xh, -xh), xc + new Vector2(-xh, xh), xCol, 1.5f * dScale);
            if (overX) ImGui.SetTooltip(Loc.T("Remover esta imagem da Gearlight (o arquivo continua no seu computador)."));

            if (cardClicked && overX) remove = path;
            else if (cardClicked)
                ApplyBackground(() =>
                {
                    _config.CustomBackgroundPath = path;
                    _config.Theme = StageTheme.CustomImage;
                });
        }

        if (remove != null)
        {
            ApplyBackground(() =>
            {
                _config.CustomBackgroundPaths.RemoveAll(x => string.Equals(x, remove, StringComparison.OrdinalIgnoreCase));
                if (string.Equals(_config.CustomBackgroundPath, remove, StringComparison.OrdinalIgnoreCase))
                {
                    // it was the one in use: switch to the next image, or back to the region artwork
                    var next = _config.CustomBackgroundPaths.FirstOrDefault(File.Exists);
                    _config.CustomBackgroundPath = next ?? string.Empty;
                    if (next == null && _config.Theme == StageTheme.CustomImage) _config.Theme = StageTheme.FfxivRegion;
                }
            });
        }

        if (DrawGalleryCard("##bgcustom_pick", Loc.T("Escolher imagem..."), false, 16f / 9f, (dl, a, b) =>
            {
                var c = (a + b) * 0.5f;
                var col = ImGui.ColorConvertFloat4ToU32(ColGoldMuted);
                dl.AddCircle(c - new Vector2(0, 6f * dScale), 13f * dScale, col, 24, 1.5f);
                dl.AddLine(c + new Vector2(-6f, -6f) * dScale, c + new Vector2(6f, -6f) * dScale, col, 2f);
                dl.AddLine(c + new Vector2(0f, -12f) * dScale, c + new Vector2(0f, 0f) * dScale, col, 2f);
            }, dScale))
        {
            OpenCustomBackgroundDialog();
        }
        EndGrid();
    }

    private void DrawBackgroundSliders()
    {
        if (SupportsHorizontalPan(_config.Theme))
        {
            var panPct = _config.BackgroundPanX * 100f;
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##BgPanX", ref panPct, -100f, 100f, Loc.T("Enquadrar Paisagem: %.0f%%")))
                ApplyBackground(() => _config.BackgroundPanX = Math.Clamp(panPct / 100f, -1f, 1f));
        }

        var brightPct = _config.BackgroundBrightness * 100f;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##BgBright", ref brightPct, 40f, 115f, Loc.T("Brilho do Fundo: %.0f%%")))
            ApplyBackground(() => _config.BackgroundBrightness = Math.Clamp(brightPct / 100f, 0.40f, 1.15f));

        var blurRad = _config.BackgroundBlurRadius;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderInt("##BgBlur", ref blurRad, 0, 14, Loc.T("Desfoque do Fundo (Blur): %d")))
            ApplyBackground(() => _config.BackgroundBlurRadius = Math.Clamp(blurRad, 0, 14));
    }

    // ---------- main-screen entry point (bottom-left corner) ----------

    private void DrawBackgroundGalleryCornerButton(ImDrawListPtr dl, Vector2 min, Vector2 max, float cScale, float r)
    {
        var c = new Vector2(min.X + 32f * cScale, max.Y - 30f * cScale);
        var open = _activeDrawer == OverlayDrawer.Backgrounds;
        if (DrawGlassIconButton(dl, "##CornerBackgrounds", c, CornerButtonSize(cScale), open, Loc.T("Galeria de fundos"), DrawLandscapeGlyph))
        {
            _activeDrawer = open ? OverlayDrawer.None : OverlayDrawer.Backgrounds;
            _bgCategorySynced = false;
        }
    }
}
