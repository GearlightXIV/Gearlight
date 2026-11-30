using System.Numerics;
using Dalamud.Bindings.ImGui;
using Gearlight.Localization;
using Gearlight.Rendering;
using Gearlight.Services;

namespace Gearlight.Windows;

/// <summary>
/// GLAMOUR drawer (main nav): status chips, a 2-column grid of plate cards (4×3 item mosaic with dye dots, LINKED /
/// PREVIEW badges) and a detail panel for the focused plate (12 slots with names and dyes + Apply / Link / Restore).
/// Clicking a card previews it in 3D.
/// </summary>
public sealed partial class ArmoryWindow
{
    private byte _platesFocus; // plate shown in the detail panel (0 = none)

    // The game only has plate contents in memory after its plate window was opened once this session.
    // "Load plates" opens that window, waits for MirageManager.GlamourPlatesLoaded and closes it again.
    private DateTime _plateLoadDeadline = DateTime.MinValue;
    private bool PlateLoadInProgress => DateTime.UtcNow < _plateLoadDeadline;
    private bool _autoPlateLoadTried;          // automatic load (Jobs or Glamour drawer) happens at most once per session
    private int _replayPreviewAfterPlates = -1; // gearset preview to redo once the plates arrive

    /// <summary>Opens the game's plate window so the plates get loaded; <see cref="TickPlateLoad"/> closes it.</summary>
    private void TryAutoLoadPlates()
    {
        if (_autoPlateLoadTried || PlateLoadInProgress || !_clientState.IsLoggedIn) return;
        _autoPlateLoadTried = true;
        if (_gameData.GetGlamourPlatesInfo().Loaded) return;
        var real = _gearsets.Where(g => g.Id >= 0).ToList(); // the provisional "no gearset" entry can't open plates
        var gs = real.FirstOrDefault(g => g.IsEquipped) ?? real.FirstOrDefault();
        if (gs != null) StartHiddenPlateLoad(gs);
    }

    /// <summary>Opens the game's plate window invisibly so the plates load into memory (closed again by TickPlateLoad).</summary>
    private bool StartHiddenPlateLoad(GearsetInfo gs)
    {
        _gearActions.SuppressPlateWindow = true;
        if (!_gameData.OpenGlamourPlatesForGearset(gs.Id, gs.GlamourPlateLink))
        {
            _gearActions.SuppressPlateWindow = false;
            return false;
        }
        _plateLoadDeadline = DateTime.UtcNow.AddSeconds(10);
        return true;
    }

    /// <summary>Every frame: closes the (invisible) game's plate window as soon as the plates are in memory.</summary>
    private void TickPlateLoad()
    {
        if (!PlateLoadInProgress)
        {
            _replayPreviewAfterPlates = -1;
            if (_gearActions.SuppressPlateWindow) // timed out: give the window back rather than leave it invisible
                _gearActions.SuppressPlateWindow = false;
            return;
        }
        if (!_gameData.GetGlamourPlatesInfo().Loaded) return;

        _plateLoadDeadline = DateTime.MinValue;
        // its own position back (a later manual open looks normal) but still transparent: closing it while visible
        // showed the game's window for a blink
        _gearActions.EndPlateSuppressionHidden();
        _gameData.CloseGlamourPlateEditor();
        if (_replayPreviewAfterPlates >= 0 && _replayPreviewAfterPlates == _selectedGearsetId
            && _gearsets.FirstOrDefault(g => g.Id == _replayPreviewAfterPlates) is { } gs)
            _stageRenderer.LoadGearsetPreview(gs);
        _replayPreviewAfterPlates = -1;
    }

    private static readonly Vector4 ColPreviewCyan = new(0.45f, 0.88f, 1.0f, 0.95f);

    private void DrawPlatesDrawer(GearsetInfo? selectedGearset, float dScale)
    {
        DrawFf80DrawerHeader("GLAMOUR", dScale, selectedGearset != null ? "Glamour Dresser" : null, () =>
        {
            if (selectedGearset != null) _gameData.OpenGlamourPlatesForGearset(selectedGearset.Id, selectedGearset.GlamourPlateLink);
        });

        if (selectedGearset == null)
        {
            ImGui.TextColored(ColTextDim, Loc.T("Selecione um gearset para gerenciar Glamour Plates."));
            return;
        }

        var (loaded, canApplyNow, plates) = _gameData.GetGlamourPlatesInfo();
        var linkedPlate = selectedGearset.GlamourPlateLink;

        if (!loaded)
        {
            TryAutoLoadPlates(); // first visit this session: load them on our own (the button stays as a retry)
            DrawPlatesNotLoaded(selectedGearset, dScale);
            return;
        }
        if (_platesFocus == 0) _platesFocus = _previewingPlateNumber > 0 ? _previewingPlateNumber : linkedPlate;

        DrawPlateStatusChips(canApplyNow, linkedPlate, dScale);

        var avail = ImGui.GetContentRegionAvail();
        var detailH = _platesFocus > 0 ? MathF.Round(Math.Min(avail.Y * 0.48f, 300f * dScale)) : MathF.Round(40f * dScale);

        GlamourPlateSlotPreview? hovered = null;
        ImGui.PushStyleColor(ImGuiCol.ChildBg, ColGlassWell);
        if (ImGui.BeginChild("##PlatesGrid", new Vector2(0, Math.Max(80f, avail.Y - detailH)), false))
        {
            var gap = MathF.Round(6f * dScale);
            var colW = MathF.Floor((ImGui.GetContentRegionAvail().X - gap) * 0.5f);
            for (var i = 0; i < plates.Count; i++)
            {
                if (i % 2 == 1) ImGui.SameLine(0, gap);
                var h = DrawPlateCard(plates[i], selectedGearset, linkedPlate, loaded, colW, dScale);
                hovered ??= h;
            }
        }
        ImGui.EndChild();
        ImGui.PopStyleColor();

        if (hovered != null)
            ImGui.SetTooltip(hovered.ItemName);

        var focus = plates.FirstOrDefault(p => p.PlateNumber == _platesFocus);
        if (focus != null) DrawPlateDetail(focus, selectedGearset, linkedPlate, canApplyNow, dScale);
        else ImGui.TextColored(ColTextDim, Loc.T("Clique numa plate para ver em 3D"));
    }

    private void DrawPlatesNotLoaded(GearsetInfo gearset, float dScale)
    {
        var availW = ImGui.GetContentRegionAvail().X;
        ImGui.Spacing();
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + availW);
        ImGui.TextColored(ColIvory, Loc.T("O jogo só carrega o conteúdo das Glamour Plates depois que a janela de plates é aberta uma vez na sessão."));
        ImGui.TextColored(ColTextDim, Loc.T("Clique abaixo para carregar (a janela do jogo abre escondida e fecha sozinha)."));
        ImGui.PopTextWrapPos();
        ImGui.Spacing();

        var busy = PlateLoadInProgress;
        ImGui.BeginDisabled(busy);
        if (DrawFf80MiedingerButton("##LoadPlates", busy ? Loc.T("Carregando plates...") : Loc.T("Carregar plates"),
                new Vector2(availW, MathF.Round(26f * dScale)), primaryGold: true, dScale))
        {
            if (!StartHiddenPlateLoad(gearset))
                ShowToast(Loc.T("Não foi possível abrir a janela de plates do jogo agora."));
        }
        ImGui.EndDisabled();
    }

    private void DrawPlateStatusChips(bool canApplyNow, byte linkedPlate, float dScale)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var h = MathF.Round(ImGui.GetTextLineHeight() + 6f * dScale);

        float Chip(float x, string text, Vector4 fg, Vector4 bg)
        {
            using var font = _fonts.MiedingerSmall.Push();
            text = text.ToUpperInvariant();
            var ts = ImGui.CalcTextSize(text);
            var w = ts.X + 20f * dScale;
            var min = new Vector2(x, pos.Y);
            dl.AddRectFilled(min, min + new Vector2(w, h), ImGui.ColorConvertFloat4ToU32(bg), h * 0.5f);
            dl.AddRect(min, min + new Vector2(w, h), ImGui.ColorConvertFloat4ToU32(fg with { W = 0.55f }), h * 0.5f);
            dl.AddCircleFilled(min + new Vector2(8f * dScale, h * 0.5f), 2.6f * dScale, ImGui.ColorConvertFloat4ToU32(fg), 10);
            dl.AddText(new Vector2(MathF.Round(min.X + 14f * dScale), MathF.Round(pos.Y + (h - ts.Y) * 0.5f)), ImGui.ColorConvertFloat4ToU32(fg), text);
            return x + w + 6f * dScale;
        }

        // only warn when plates can't be applied here (outside a sanctuary); nothing to say otherwise
        var x = canApplyNow ? pos.X : Chip(pos.X, Loc.T("Fora de santuário"),
            new Vector4(1f, 0.72f, 0.38f, 1f), new Vector4(0.05f, 0.07f, 0.09f, 0.85f));
        Chip(x,
            linkedPlate > 0 ? Loc.T("Vinculada: Plate {0:00}", linkedPlate) : Loc.T("Nenhuma plate vinculada"),
            linkedPlate > 0 ? ColGold : ColTextDim,
            new Vector4(0.05f, 0.07f, 0.09f, 0.85f));

        ImGui.Dummy(new Vector2(ImGui.GetContentRegionAvail().X, h + 4f * dScale));
    }

    /// <summary>Plate card: number + badge header and a 4×3 mosaic of the 12 slots. Returns the hovered item, if any.</summary>
    private GlamourPlateSlotPreview? DrawPlateCard(GlamourPlateInfo plate, GearsetInfo gearset, byte linkedPlate, bool loaded, float w, float dScale)
    {
        var pad = MathF.Round(6f * dScale);
        var headerH = MathF.Round(ImGui.GetTextLineHeight() + 4f * dScale);
        var cellGap = MathF.Round(3f * dScale);
        var cell = MathF.Floor((w - pad * 2f - cellGap * 3f) / 4f);
        var h = pad * 2f + headerH + cell * 3f + cellGap * 2f;

        var pos = ImGui.GetCursorScreenPos();
        var max = pos + new Vector2(w, h);
        var clicked = ImGui.InvisibleButton($"##plateCard_{plate.PlateNumber}", new Vector2(w, h));
        var hov = ImGui.IsItemHovered();

        var isLinked = plate.PlateNumber == linkedPlate;
        var isPreview = plate.PlateNumber == _previewingPlateNumber;
        var hasItems = plate.ItemsLoaded && plate.Items.Count > 0;

        if (clicked)
        {
            _platesFocus = plate.PlateNumber;
            if (isPreview) RestoreFromPlatePreview(gearset);
            else if (hasItems)
            {
                _previewingPlateNumber = plate.PlateNumber;
                _stageRenderer.LoadGlamourPlatePreview(gearset, plate);
            }
        }

        if (!ImGui.IsRectVisible(pos, max)) return null;

        var dl = ImGui.GetWindowDrawList();
        var focused = plate.PlateNumber == _platesFocus;
        dl.AddRectFilled(pos, max, ImGui.ColorConvertFloat4ToU32(focused ? ColBgCardSelected : hov ? ColBgCardHover : ColBgCard), 8f);
        var border = isPreview ? ColPreviewCyan : isLinked ? ColGold : hov ? ColGlassHairlineGold : ColBorder;
        dl.AddRect(pos, max, ImGui.ColorConvertFloat4ToU32(border), 8f, ImDrawFlags.None, isPreview || isLinked ? 1.8f : 1f);

        // header: big plate number + badge
        using (_fonts.MiedingerSmall.Push())
        {
            dl.AddText(new Vector2(MathF.Round(pos.X + pad), MathF.Round(pos.Y + pad)),
                ImGui.ColorConvertFloat4ToU32(isPreview ? ColPreviewCyan : isLinked ? ColGold : hasItems ? ColIvory : ColTextDim), $"PLATE {plate.PlateNumber:00}");
            var badgeRight = new Vector2(max.X - pad, pos.Y + pad - 1f);
            if (isPreview)
                DrawFf80BadgePill(dl, badgeRight, Loc.T("PRÉVIA"), new Vector4(0.62f, 0.94f, 1.0f, 1f), new Vector4(0.10f, 0.28f, 0.38f, 0.72f), ColPreviewCyan, dScale);
            else if (isLinked)
                DrawFf80BadgePill(dl, badgeRight, Loc.T("VINCULADA"), ColGold, new Vector4(0.42f, 0.31f, 0.10f, 0.60f), ColGold with { W = 0.65f }, dScale);
        }

        // 4×3 mosaic in slot order
        GlamourPlateSlotPreview? hoveredItem = null;
        var gridTop = pos.Y + pad + headerH;
        var bySlot = plate.Items.ToDictionary(i => i.SlotIdx, i => i);
        for (var s = 0; s < 12; s++)
        {
            var cx = pos.X + pad + (s % 4) * (cell + cellGap);
            var cy = gridTop + (s / 4) * (cell + cellGap);
            var cMin = new Vector2(cx, cy);
            var cMax = cMin + new Vector2(cell);
            dl.AddRectFilled(cMin, cMax, ImGui.ColorConvertFloat4ToU32(new Vector4(0.03f, 0.04f, 0.06f, 0.65f)), 4f);

            if (bySlot.TryGetValue(s, out var item) && _textureProvider.TryGetIcon(item.IconId) is { } wrap)
            {
                dl.AddImageRounded(wrap.Handle, cMin, cMax, Vector2.Zero, Vector2.One, 0xFFFFFFFF, 4f, ImDrawFlags.RoundCornersAll);
                DrawDyeDots(dl, cMax, item, dScale);
                if (ImGui.IsMouseHoveringRect(cMin, cMax)) hoveredItem = item;
            }
        }

        if (!hasItems)
        {
            var msg = loaded ? Loc.T("Vazia") : Loc.T("Carregando itens da Plate...");
            var ts = ImGui.CalcTextSize(msg);
            var mc = new Vector2(pos.X + (w - ts.X) * 0.5f, gridTop + (cell * 3f + cellGap * 2f - ts.Y) * 0.5f);
            dl.AddText(new Vector2(MathF.Round(mc.X), MathF.Round(mc.Y)), ImGui.ColorConvertFloat4ToU32(ColTextDim), msg);
        }

        return hoveredItem;
    }

    private static void DrawDyeDots(ImDrawListPtr dl, Vector2 cellMax, GlamourPlateSlotPreview item, float dScale)
    {
        var r = 2.6f * dScale;
        var x = cellMax.X - r - 2f;
        foreach (var c in new[] { item.Stain0Color, item.Stain1Color })
        {
            if (c is not { } col) continue;
            var p = new Vector2(x, cellMax.Y - r - 2f);
            dl.AddCircleFilled(p, r + 1f, ImGui.ColorConvertFloat4ToU32(new Vector4(0f, 0f, 0f, 0.85f)), 10);
            dl.AddCircleFilled(p, r, ImGui.ColorConvertFloat4ToU32(col), 10);
            x -= r * 2f + 3f;
        }
    }

    /// <summary>Focused plate: 12 slot rows (icon, slot, item, dyes) + Apply / Link / Restore actions.</summary>
    private void DrawPlateDetail(GlamourPlateInfo plate, GearsetInfo gearset, byte linkedPlate, bool canApplyNow, float dScale)
    {
        DrawFf80Hairline(dScale);
        var isLinked = plate.PlateNumber == linkedPlate;
        var isPreview = plate.PlateNumber == _previewingPlateNumber;
        var availW = ImGui.GetContentRegionAvail().X;
        var gap = MathF.Round(5f * dScale);
        var btnH = MathF.Round(24f * dScale);

        // actions
        var bw = MathF.Floor((availW - gap * 2f) / 3f);
        ImGui.BeginDisabled(!canApplyNow);
        if (DrawFf80MiedingerButton($"##plApply_{plate.PlateNumber}", Loc.T("Aplicar"), new Vector2(bw, btnH), canApplyNow, dScale))
            _gearActions.ApplyGlamourPlate(gearset.Id, plate.PlateNumber);
        ImGui.EndDisabled();
        if (!canApplyNow && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(Loc.T("Glamour Plates só podem ser aplicadas em cidades ou áreas de descanso."));
        ImGui.SameLine(0, gap);
        if (DrawFf80MiedingerButton($"##plLink_{plate.PlateNumber}", isLinked ? Loc.T("Desvincular") : Loc.T("Vincular"), new Vector2(bw, btnH), false, dScale, highlighted: isLinked))
            _gearActions.LinkGlamourPlate(gearset.Id, isLinked ? (byte)0 : plate.PlateNumber);
        ImGui.SameLine(0, gap);
        ImGui.BeginDisabled(!isPreview);
        if (DrawFf80MiedingerButton("##plRestore", Loc.T("Visual atual"), new Vector2(bw, btnH), false, dScale))
            RestoreFromPlatePreview(gearset);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(Loc.T("Volta o palco 3D para o visual do gearset (sai da prévia da plate)."));

        // slot list
        if (!ImGui.BeginChild("##PlateDetailList", Vector2.Zero, false)) { ImGui.EndChild(); return; }
        var dl = ImGui.GetWindowDrawList();
        var rowH = MathF.Round(26f * dScale);
        var iconSz = rowH - 4f;
        var bySlot = plate.Items.ToDictionary(i => i.SlotIdx, i => i);
        for (var s = 0; s < 12; s++)
        {
            var pos = ImGui.GetCursorScreenPos();
            var w = ImGui.GetContentRegionAvail().X;
            ImGui.Dummy(new Vector2(w, rowH));
            if (!ImGui.IsRectVisible(pos, pos + new Vector2(w, rowH))) continue;

            var slotName = Loc.T(GameDataService.SlotNames[s < 5 ? s : s + 1]); // 12 plate slots skip the belt
            bySlot.TryGetValue(s, out var item);
            var iMin = pos + new Vector2(0f, 2f);
            dl.AddRectFilled(iMin, iMin + new Vector2(iconSz), ImGui.ColorConvertFloat4ToU32(new Vector4(0.03f, 0.04f, 0.06f, 0.65f)), 4f);
            if (item != null && _textureProvider.TryGetIcon(item.IconId) is { } wrap)
                dl.AddImageRounded(wrap.Handle, iMin, iMin + new Vector2(iconSz), Vector2.Zero, Vector2.One, 0xFFFFFFFF, 4f, ImDrawFlags.RoundCornersAll);

            var tx = iMin.X + iconSz + 8f * dScale;
            var lh = ImGui.GetTextLineHeight();
            var labelW = MathF.Round(78f * dScale);
            using (_fonts.MiedingerSmall.Push())
            {
                var mh = ImGui.GetTextLineHeight();
                dl.AddText(new Vector2(MathF.Round(tx), MathF.Round(pos.Y + (rowH - mh) * 0.5f)), ImGui.ColorConvertFloat4ToU32(ColGoldMuted with { W = 0.9f }),
                    TruncateText(slotName.ToUpperInvariant(), labelW - 4f, "..."));
            }

            var dyeW = 0f;
            if (item != null)
            {
                var dx = pos.X + w - 6f * dScale;
                foreach (var c in new[] { item.Stain1Color, item.Stain0Color })
                {
                    if (c is not { } col) continue;
                    dl.AddCircleFilled(new Vector2(dx, pos.Y + rowH * 0.5f), 5f * dScale, ImGui.ColorConvertFloat4ToU32(col), 14);
                    dl.AddCircle(new Vector2(dx, pos.Y + rowH * 0.5f), 5f * dScale, ImGui.ColorConvertFloat4ToU32(new Vector4(0f, 0f, 0f, 0.7f)), 14, 1f);
                    dx -= 13f * dScale;
                    dyeW += 13f * dScale;
                }
            }

            var name = item?.ItemName ?? Loc.T("— Vazio —");
            dl.AddText(new Vector2(MathF.Round(tx + labelW), MathF.Round(pos.Y + (rowH - lh) * 0.5f)),
                ImGui.ColorConvertFloat4ToU32(item != null ? ColIvory : ColTextDim),
                TruncateText(name, w - (tx - pos.X) - labelW - dyeW - 10f * dScale));
        }
        ImGui.EndChild();
    }
}
