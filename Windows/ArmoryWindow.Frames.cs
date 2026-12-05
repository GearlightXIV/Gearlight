using System.Numerics;
using Dalamud.Bindings.ImGui;
using Gearlight.Localization;
using Gearlight.Rendering;

namespace Gearlight.Windows;

/// <summary>
/// Window frames: a gallery (corner button above the lighting one) of decorative frames drawn around the whole window
/// (so they are in full-window photos too). Saved per job with the background. Some unlock from the player's game
/// progress: their Grand Company's frame, and the Master frame for a job at the level cap.
/// </summary>
public sealed partial class ArmoryWindow
{
    private static readonly (WindowFrameStyle Style, string Name)[] FrameCards =
    [
        (WindowFrameStyle.Classic, "Clássica"),
        (WindowFrameStyle.Ornate, "Ornamentada"),
        (WindowFrameStyle.Crystal, "Cristal"),
        (WindowFrameStyle.JobColor, "Cor do job"),
        (WindowFrameStyle.Ember, "Brasas"),
        (WindowFrameStyle.Frost, "Geada"),
        (WindowFrameStyle.GcMaelstrom, "Maelstrom"),
        (WindowFrameStyle.GcTwinAdder, "Order of the Twin Adder"),
        (WindowFrameStyle.GcImmortalFlames, "Immortal Flames"),
        (WindowFrameStyle.Master, "Mestre"),
    ];

    private FrameEffectTextures? _frameEffects;

    private static FrameEffect? EffectOf(WindowFrameStyle s) => s switch
    {
        WindowFrameStyle.Ember => FrameEffect.Burn,
        _ => null,
    };

    private (WindowShape.Polar Polar, Vector2 Min, Vector2 Max, WindowShape Shape)? _shapeCache;

    /// <summary>The outline the window takes this frame (burnt paper), or null for the plain rounded rectangle.</summary>
    private WindowShape? CurrentWindowShape(Vector2 min, Vector2 max)
    {
        if (EffectOf(EffectiveFrame()) != FrameEffect.Burn) return null;
        var polar = ShapeFor(FrameEffect.Burn, min, max, thumb: false);
        if (polar == null) return null;
        return CachedShape(polar, min, max);
    }

    private WindowShape.Polar? ShapeFor(FrameEffect fx, Vector2 min, Vector2 max, bool thumb)
    {
        _frameEffects ??= new FrameEffectTextures(_textureProvider);
        return _frameEffects.Get(fx, (int)MathF.Round(max.X - min.X), (int)MathF.Round(max.Y - min.Y), thumb)?.Shape;
    }

    private WindowShape CachedShape(WindowShape.Polar polar, Vector2 min, Vector2 max)
    {
        if (_shapeCache is { } c && ReferenceEquals(c.Polar, polar) && c.Min == min && c.Max == max) return c.Shape;
        var shape = new WindowShape(polar, min, max);
        _shapeCache = (polar, min, max, shape);
        return shape;
    }

    /// <summary>Burnt edges under a frame's line work (glow layer flickers).</summary>
    private void DrawFrameEffect(ImDrawListPtr dl, Vector2 min, Vector2 max, WindowFrameStyle style, float rounding, bool thumb)
    {
        if (EffectOf(style) is not { } fx) return;
        _frameEffects ??= new FrameEffectTextures(_textureProvider);
        if (_frameEffects.Get(fx, (int)MathF.Round(max.X - min.X), (int)MathF.Round(max.Y - min.Y), thumb) is not { } tex) return;
        var t = (float)ImGui.GetTime();
        var glow = 0.72f + 0.16f * MathF.Sin(t * 5.3f) + 0.12f * MathF.Sin(t * 11.7f + 1.3f);
        // the base layer follows the window's outline; the glow is drawn whole, straddling the cut edge
        StageBackdropRenderer.AddImageShaped(dl, tex.Base.Handle, min, max, Vector2.Zero, Vector2.One, 0xFFFFFFFF, rounding);
        dl.AddImageRounded(tex.Glow.Handle, min, max, Vector2.Zero, Vector2.One,
            ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, Math.Clamp(glow, 0f, 1f))), rounding, ImDrawFlags.RoundCornersAll);
    }

    /// <summary>Frame drawn this frame (read in PreDraw for the ImGui border, which only the classic frame keeps).</summary>
    private WindowFrameStyle _shownFrame = WindowFrameStyle.Classic;

    /// <summary>Why a frame is locked for the current job, or null when it can be used.</summary>
    /// <summary>
    /// Window frames are switched off for now (to be redone): no gallery button, the window keeps the classic border,
    /// nothing is shared in the showcase. Flip to bring them back.
    /// </summary>
    private static readonly bool FramesEnabled = false;

    private string? FrameLockReason(WindowFrameStyle style) => FrameLockReason(style, _stageRenderer.ActiveClassJobId);

    /// <summary>The frame shared in the showcase for a job: its pick if unlocked for that job, else the classic one.</summary>
    private WindowFrameStyle ShareableFrame(WindowFrameStyle style, uint job)
        => FramesEnabled && style != WindowFrameStyle.Minimal && FrameLockReason(style, job) == null ? style : WindowFrameStyle.Classic;

    private string? FrameLockReason(WindowFrameStyle style, uint job)
    {
        switch (style)
        {
            case WindowFrameStyle.GcMaelstrom or WindowFrameStyle.GcTwinAdder or WindowFrameStyle.GcImmortalFlames:
                var gc = style - WindowFrameStyle.GcMaelstrom + 1;
                return _gameData.CurrentGrandCompanyId == gc ? null : Loc.T("Desbloqueia para quem é dessa Grand Company.");
            case WindowFrameStyle.Master:
                var info = job != 0 ? _gameData.GetJobExpInfo(job) : null;
                return info is { } i && i.Level >= i.MaxLevel ? null : Loc.T("Desbloqueia com este job no nível máximo.");
            default:
                return null;
        }
    }

    /// <summary>The frame actually shown: the job's pick, or the classic one while it is locked (or while examining someone).</summary>
    private WindowFrameStyle EffectiveFrame()
    {
        if (!FramesEnabled) return WindowFrameStyle.Classic;
        // examining someone: their showcase frame (checked on their side before sharing), classic otherwise
        if (_inspect != null) return _stageRenderer.InspectFrame is { } sf && sf != WindowFrameStyle.Minimal && Enum.IsDefined(sf) ? sf : WindowFrameStyle.Classic;
        var f = _config.WindowFrame;
        // "no frame" was dropped from the gallery (it looked the same as the classic hairline)
        return f != WindowFrameStyle.Minimal && Enum.IsDefined(f) && FrameLockReason(f) == null ? f : WindowFrameStyle.Classic;
    }

    /// <summary>Draws the window frame (after the stage and atmosphere, under the UI; part of full-window photos).</summary>
    private void DrawWindowFrame(ImDrawListPtr dl, Vector2 min, Vector2 max, float uiScale)
    {
        _shownFrame = EffectiveFrame();
        if (_shownFrame == WindowFrameStyle.Classic) return; // classic = the ImGui border
        DrawFrameEffect(dl, min, max, _shownFrame, StageBackdropRenderer.WindowCornerRadius, thumb: false);
        var job = _inspect?.Gearset.ClassJobId ?? _stageRenderer.ActiveClassJobId;
        WindowFrames.Draw(dl, min, max, StageBackdropRenderer.WindowCornerRadius, MathF.Min(uiScale, 1.4f), _shownFrame,
            job != 0 ? _gameData.GetJobAccentColor(job) : new Vector3(0.95f, 0.80f, 0.45f), pastEdges: true);
    }

    private void DrawFrameGallery(float dScale)
    {
        DrawFf80DrawerHeader(Loc.T("MOLDURAS"), dScale);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, ColGlassWell);
        var footerH = ImGui.GetTextLineHeightWithSpacing() * 2f + MathF.Round(6f * dScale);
        if (ImGui.BeginChild("##FrameGalleryGrid", new Vector2(0, -footerH), false))
        {
            var job = _stageRenderer.ActiveClassJobId;
            var accent = job != 0 ? _gameData.GetJobAccentColor(job) : new Vector3(0.95f, 0.80f, 0.45f);
            BeginGrid();
            foreach (var (style, name) in FrameCards)
            {
                var lockReason = FrameLockReason(style);
                var label = Loc.T(name);
                var tip = lockReason == null ? label : $"{label}\n{lockReason}";
                if (DrawGalleryCard($"##frame_{style}", label, _config.WindowFrame == style && lockReason == null, 16f / 10f,
                        (dl, a, b) => DrawFramePreview(dl, a, b, style, accent, lockReason != null, dScale), dScale, tip)
                    && lockReason == null)
                {
                    _config.WindowFrame = style;
                    _config.Save();
                }
            }
            EndGrid();
        }
        ImGui.EndChild();
        ImGui.PopStyleColor();
        DrawFrameFooter();
    }

    private void DrawFrameFooter()
    {
        ImGui.PushTextWrapPos();
        ImGui.TextColored(ColTextDim, _config.BackgroundPerJob
            ? Loc.T("Cada job lembra a sua moldura, junto com o fundo.")
            : Loc.T("A mesma moldura em todos os jobs (veja \"Fundo diferente para cada job\" na galeria de fundos)."));
        ImGui.PopTextWrapPos();
    }

    private void DrawFramePreview(ImDrawListPtr dl, Vector2 a, Vector2 b, WindowFrameStyle style, Vector3 accent, bool locked, float dScale)
    {
        // a dusky scene behind the frame
        var top = ImGui.ColorConvertFloat4ToU32(new Vector4(0.16f, 0.20f, 0.28f, 1f));
        var bot = ImGui.ColorConvertFloat4ToU32(new Vector4(0.05f, 0.06f, 0.09f, 1f));
        var inset = MathF.Round(5f * dScale);
        var fMin = a + new Vector2(inset);
        var fMax = b - new Vector2(inset);
        // a shaped frame (burnt paper) shapes the card's little window too
        var prevShape = WindowShape.Active;
        WindowShape.Active = EffectOf(style) == FrameEffect.Burn && ShapeFor(FrameEffect.Burn, fMin, fMax, thumb: true) is { } polar
            ? new WindowShape(polar, fMin, fMax)
            : null;
        try
        {
            if (WindowShape.Active != null)
                StageBackdropRenderer.AddGradientRectRoundSafe(dl, fMin, fMax, top, top, bot, bot, fMin, fMax);
            else
                dl.AddRectFilledMultiColor(a + new Vector2(1f), b - new Vector2(1f), top, top, bot, bot);
            var c = new Vector2((a.X + b.X) * 0.5f, b.Y - (b.Y - a.Y) * 0.16f);
            DrawFigure(dl, c, (b.Y - a.Y) * 0.58f, ImGui.ColorConvertFloat4ToU32(new Vector4(0.62f, 0.68f, 0.80f, 0.55f)), 1f);
            DrawFrameEffect(dl, fMin, fMax, style, 6f, thumb: true);
            WindowFrames.Draw(dl, fMin, fMax, 6f, 0.42f * dScale, style, accent);
        }
        finally
        {
            WindowShape.Active = prevShape;
        }
        if (!locked) return;
        dl.AddRectFilled(a, b, ImGui.ColorConvertFloat4ToU32(new Vector4(0.02f, 0.02f, 0.04f, 0.55f)), 6f);
        var lc = new Vector2((a.X + b.X) * 0.5f, a.Y + (b.Y - a.Y) * 0.42f);
        DrawPadlockGlyph(dl, lc, MathF.Round(22f * dScale), ImGui.ColorConvertFloat4ToU32(new Vector4(0.95f, 0.88f, 0.70f, 0.95f)), true);
    }

    // ---------- main-screen entry point (bottom-left, above the lighting gallery button) ----------

    private void DrawFrameGalleryCornerButton(ImDrawListPtr dl, Vector2 min, Vector2 max, float cScale)
    {
        var size = CornerButtonSize(cScale);
        var c = new Vector2(min.X + 32f * cScale, max.Y - 30f * cScale - (size + 8f * cScale) * 2f);
        var open = _activeDrawer == OverlayDrawer.Frames;
        if (DrawGlassIconButton(dl, "##CornerFrames", c, size, open, Loc.T("Molduras"), DrawFrameGlyph))
            _activeDrawer = open ? OverlayDrawer.None : OverlayDrawer.Frames;
    }

    /// <summary>Picture-frame glyph: a square with corner ticks.</summary>
    private static void DrawFrameGlyph(ImDrawListPtr dl, Vector2 c, float sz, uint col)
    {
        var t = GlyphStroke(sz);
        c = SnapGlyphCenter(c, t);
        var h = MathF.Round(sz * 0.14f);
        dl.AddRect(c - new Vector2(h), c + new Vector2(h), col, 0f, ImDrawFlags.None, t);
        var k = MathF.Round(sz * 0.08f);
        var i = MathF.Round(sz * 0.07f);
        foreach (var (p, dx, dy) in new[] { (c + new Vector2(-h - i, -h - i), 1f, 1f), (c + new Vector2(h + i, -h - i), -1f, 1f), (c + new Vector2(-h - i, h + i), 1f, -1f), (c + new Vector2(h + i, h + i), -1f, -1f) })
        {
            dl.AddLine(p, p + new Vector2(k * dx, 0f), col, t);
            dl.AddLine(p, p + new Vector2(0f, k * dy), col, t);
        }
    }
}
