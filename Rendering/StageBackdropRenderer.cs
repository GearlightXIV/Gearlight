using Gearlight.Localization;
using System.Numerics;
using Gearlight.Services;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;

namespace Gearlight.Rendering;

public sealed class StageBackdropRenderer : IDisposable
{
    /// <summary>Per-particle random numbers (0..1, Phase 0..2π); each style turns them into its own motion and look.</summary>
    private struct Particle
    {
        public float X, Y, A, B, C, D, Phase;
    }

    private readonly Particle[] _particles = new Particle[220];
    private readonly ITextureProvider _textureProvider;
    private readonly FfFonts _fonts;
    private float _time;

    public StageBackdropRenderer(ITextureProvider textureProvider, FfFonts fonts)
    {
        _textureProvider = textureProvider;
        _fonts = fonts;
        var rng = new Random(1337);
        for (var i = 0; i < _particles.Length; i++)
        {
            _particles[i] = new Particle
            {
                X = (float)rng.NextDouble(),
                Y = (float)rng.NextDouble(),
                A = (float)rng.NextDouble(),
                B = (float)rng.NextDouble(),
                C = (float)rng.NextDouble(),
                D = (float)rng.NextDouble(),
                Phase = (float)(rng.NextDouble() * Math.PI * 2.0),
            };
        }
    }

    public void AdvanceTime(float dt)
    {
        _time += Math.Clamp(dt, 0f, 0.05f);
    }

    /// <summary>
    /// Size the text is actually drawn at: the pushed font's native size when the request is within ±15% of it
    /// (1:1 glyphs, no resampling blur), otherwise the requested size.
    /// </summary>
    public static float EffectiveFontSize(float fontSize)
    {
        var native = ImGui.GetFontSize();
        return native > 0.01f && MathF.Abs(fontSize / native - 1f) <= 0.15f ? native : fontSize;
    }

    public static Vector2 CalcScaledTextSize(string text, float fontSize)
    {
        var baseSize = ImGui.GetFontSize();
        var scale = baseSize > 0.01f ? EffectiveFontSize(fontSize) / baseSize : 1f;
        return ImGui.CalcTextSize(text) * scale;
    }

    public static void AddScaledTextShadow(ImDrawListPtr dl, Vector2 pos, float fontSize, uint col, string text, float shadowAlpha = 0.48f)
    {
        var font = ImGui.GetFont();
        var size = EffectiveFontSize(fontSize);
        pos = new Vector2(MathF.Round(pos.X), MathF.Round(pos.Y)); // whole pixels: no half-texel smearing
        var off = MathF.Round(Math.Clamp(size * 0.045f, 1.0f, 1.6f));
        var shadow = ImGui.ColorConvertFloat4ToU32(new Vector4(0f, 0f, 0f, shadowAlpha));
        dl.AddText(font, size, pos + new Vector2(off, off), shadow, text);
        dl.AddText(font, size, pos, col, text);
    }

    /// <summary>Rounded corner radius of the main window; every layer touching the window edges must respect it.</summary>
    public const float WindowCornerRadius = 14f;

    /// <summary>
    /// Rounding for layers that fill the whole window. ImGui draws the window border half a pixel in, so its corner
    /// arc sits ~0.7 px inside a fill rounded by the same radius from the window's own corner: the dark fill peeked
    /// out past the gold arc. A slightly larger radius keeps every fill's corner under the border.
    /// </summary>
    public const float WindowFillRadius = WindowCornerRadius + 1.5f;

    public void DrawOuterAtmosphere(ImDrawListPtr dl, Vector2 min, Vector2 max, StageTheme theme)
    {
        var size = max - min;
        if (size.X < 4f || size.Y < 4f) return;

        var top = ImGui.ColorConvertFloat4ToU32(new Vector4(0.03f, 0.04f, 0.06f, 1.0f));
        var bot = ImGui.ColorConvertFloat4ToU32(new Vector4(0.02f, 0.03f, 0.05f, 1.0f));
        AddGradientRectRoundSafe(dl, min, max, top, top, bot, bot, min, max);
    }

    // Edge darkening as alpha (0..1) of black: top, bottom, left/right framing.
    private const float ScrimTop = 0.64f, ScrimTopH = 0.19f, ScrimBottom = 0.78f, ScrimBottomH = 0.25f, ScrimSide = 0.42f, ScrimSideW = 0.20f;

    private IDalamudTextureWrap? _scrimTex;
    private (int W, int H) _scrimSize;
    private Task<(int W, int H, byte[] Px)>? _scrimBuild;

    /// <summary>
    /// Darkens the window edges. Drawn as ImGui vertex gradients they had no dither, so over smooth backgrounds
    /// (gradients, plain colours) the 8-bit output showed bands — and rectangles where the side and top/bottom
    /// gradients overlap. So the combined scrim is a black texture with dithered alpha, built off-thread at the
    /// window's pixel size; until it's ready (or after a resize) the plain gradients are drawn.
    /// </summary>
    private void DrawEdgeScrims(ImDrawListPtr dl, Vector2 min, Vector2 max)
    {
        var size = max - min;
        var w = Math.Clamp((int)MathF.Round(size.X), 16, 8192);
        var h = Math.Clamp((int)MathF.Round(size.Y), 16, 8192);

        if (_scrimBuild is { IsCompleted: true } done)
        {
            _scrimBuild = null;
            if (done.IsCompletedSuccessfully)
            {
                var (bw, bh, px) = done.Result;
                try
                {
                    var tex = _textureProvider.CreateFromRaw(RawImageSpecification.Rgba32(bw, bh), px, "Gearlight_EdgeScrim");
                    _scrimTex?.Dispose();
                    _scrimTex = tex;
                    _scrimSize = (bw, bh);
                }
                catch { /* keep the gradients */ }
            }
        }

        var fits = _scrimTex != null && Math.Abs(_scrimSize.W - w) <= 2 && Math.Abs(_scrimSize.H - h) <= 2;
        if (!fits && _scrimBuild == null)
            _scrimBuild = Task.Run(() => (w, h, BuildScrimPixels(w, h)));

        if (fits)
        {
            AddImageShaped(dl, _scrimTex!.Handle, min, max, Vector2.Zero, Vector2.One, 0xFFFFFFFF, WindowCornerRadius);
            return;
        }

        uint A(float a) => ImGui.ColorConvertFloat4ToU32(new Vector4(0f, 0f, 0f, a));
        var clear = A(0f);
        AddGradientRectRoundSafe(dl, min, new Vector2(max.X, min.Y + size.Y * ScrimTopH), A(ScrimTop), A(ScrimTop), clear, clear, min, max);
        AddGradientRectRoundSafe(dl, new Vector2(min.X, max.Y - size.Y * ScrimBottomH), max, clear, clear, A(ScrimBottom), A(ScrimBottom), min, max);
        AddGradientRectRoundSafe(dl, min, new Vector2(min.X + size.X * ScrimSideW, max.Y), A(ScrimSide), clear, clear, A(ScrimSide), min, max);
        AddGradientRectRoundSafe(dl, new Vector2(max.X - size.X * ScrimSideW, min.Y), max, clear, A(ScrimSide), A(ScrimSide), clear, min, max);
    }

    /// <summary>
    /// Black RGBA with the four scrims composited into alpha (same result as drawing them on top of each other) plus
    /// ±2 levels of triangular noise, enough to break the output into a fine dither on mid-bright backgrounds.
    /// </summary>
    private static byte[] BuildScrimPixels(int w, int h)
    {
        var px = new byte[w * h * 4];
        var colKeep = new float[w];
        for (var x = 0; x < w; x++)
        {
            var u = x / (float)(w - 1);
            var left = Math.Max(0f, 1f - u / ScrimSideW) * ScrimSide;
            var right = Math.Max(0f, 1f - (1f - u) / ScrimSideW) * ScrimSide;
            colKeep[x] = (1f - left) * (1f - right);
        }
        for (var y = 0; y < h; y++)
        {
            var v = y / (float)(h - 1);
            var top = Math.Max(0f, 1f - v / ScrimTopH) * ScrimTop;
            var bottom = Math.Max(0f, 1f - (1f - v) / ScrimBottomH) * ScrimBottom;
            var rowKeep = (1f - top) * (1f - bottom);
            for (var x = 0; x < w; x++)
            {
                var a = (1f - rowKeep * colKeep[x]) * 255f;
                var i = (y * w + x) * 4;
                var noise = a > 0.5f ? TriNoise((uint)(y * w + x) ^ 0x9E3779B9u) * 2f : 0f;
                px[i + 3] = (byte)Math.Clamp((int)MathF.Floor(a + 0.5f + noise), 0, 255);
            }
        }
        return px;
    }

    /// <summary>
    /// Soft glow around a rounded rect: one continuous vertex gradient (colour at the edge → transparent at
    /// <paramref name="spread"/>, eased in 3 bands). Stacked translucent rects showed rings and shimmered when their
    /// size pulsed; pulse the colour's alpha instead and keep the spread steady.
    /// </summary>
    public static void AddSoftGlowRound(ImDrawListPtr dl, Vector2 min, Vector2 max, float radius, float spread, Vector4 color, bool inward = false)
    {
        if (spread <= 0.5f || color.W <= 0.002f) return;
        radius = MathF.Max(0f, MathF.Min(radius, MathF.Min(max.X - min.X, max.Y - min.Y) * 0.5f));
        if (inward) spread = MathF.Min(spread, MathF.Min(max.X - min.X, max.Y - min.Y) * 0.5f);
        // Each contour is the shape offset by d (d < 0 = outside): the rounded rect grown / shrunk by |d| with corner
        // radius max(radius - d, 0), so the contour at d = 0 is exactly the shape's edge — inward glows reach right
        // into the rounded corners (a fixed inner radius left an unlit crescent there).
        const int arcSeg = 10;
        const int n = (arcSeg + 1) * 4;
        Span<Vector2> corner = stackalloc Vector2[n];
        Span<Vector2> sign = stackalloc Vector2[n];
        Span<Vector2> normal = stackalloc Vector2[n];
        var cps = new[] { (max, new Vector2(-1f, -1f)), (new Vector2(min.X, max.Y), new Vector2(1f, -1f)),
                          (min, new Vector2(1f, 1f)), (new Vector2(max.X, min.Y), new Vector2(-1f, 1f)) };
        var k0 = 0;
        for (var c = 0; c < 4; c++)
            for (var k = 0; k <= arcSeg; k++)
            {
                var a = (c + k / (float)arcSeg) * MathF.PI * 0.5f;
                corner[k0] = cps[c].Item1;
                sign[k0] = cps[c].Item2;
                normal[k0++] = new Vector2(MathF.Cos(a), MathF.Sin(a));
            }
        static Vector2 P(Vector2 corner, Vector2 sign, Vector2 normal, float radius, float d)
        {
            var rd = MathF.Max(radius - d, 0f);
            return corner + sign * (d + rd) + normal * rd;
        }
        // offsets as fractions of the spread (0 = the edge) and the alpha there (eased falloff)
        Span<float> off = [0f, 0.28f, 0.6f, 1f];
        Span<float> alp = [1f, 0.5f, 0.16f, 0f];
        var dir = inward ? 1f : -1f;
        var uv = ImGui.GetFontTexUvWhitePixel();
        uint Col(float k) => ImGui.ColorConvertFloat4ToU32(color with { W = color.W * k });
        dl.PrimReserve(n * 6 * 3, n * 6 * 3);
        for (var b = 0; b < 3; b++)
        {
            var d0 = dir * off[b] * spread; var d1 = dir * off[b + 1] * spread;
            var c0 = Col(alp[b]); var c1 = Col(alp[b + 1]);
            for (var i = 0; i < n; i++)
            {
                var j = (i + 1) % n;
                var i0 = P(corner[i], sign[i], normal[i], radius, d0); var i1 = P(corner[j], sign[j], normal[j], radius, d0);
                var o0 = P(corner[i], sign[i], normal[i], radius, d1); var o1 = P(corner[j], sign[j], normal[j], radius, d1);
                dl.PrimVtx(i0, uv, c0); dl.PrimVtx(o0, uv, c1); dl.PrimVtx(o1, uv, c1);
                dl.PrimVtx(i0, uv, c0); dl.PrimVtx(o1, uv, c1); dl.PrimVtx(i1, uv, c0);
            }
        }
    }

    /// <summary>
    /// AddRectFilledMultiColor that respects the window's rounded corners (ImGui can't round gradients): the rect is
    /// cut along the corner-radius lines; corner cells become quarter-rounds, the rest keep the bilinear gradient.
    /// </summary>
    /// <summary>
    /// The window's 1 px gold border. It used to be ImGui's window border plus a gold hairline on the same path (two
    /// 42% lines, ~66% together), both with ImGui's coarse fast arcs, which looked jagged at the corners: now one
    /// line of the same strength with finely tessellated corners. ImGui's own border is transparent.
    /// </summary>
    public static void DrawWindowBorder(ImDrawListPtr dl, Vector2 min, Vector2 max)
    {
        var a = min + new Vector2(0.5f);
        var b = max - new Vector2(0.5f);
        var r = WindowCornerRadius;
        dl.PathClear();
        dl.PathArcTo(new Vector2(a.X + r, a.Y + r), r, MathF.PI, MathF.PI * 1.5f, 28);
        dl.PathArcTo(new Vector2(b.X - r, a.Y + r), r, MathF.PI * 1.5f, MathF.PI * 2f, 28);
        dl.PathArcTo(new Vector2(b.X - r, b.Y - r), r, 0f, MathF.PI * 0.5f, 28);
        dl.PathArcTo(new Vector2(a.X + r, b.Y - r), r, MathF.PI * 0.5f, MathF.PI, 28);
        dl.PathStroke(ImGui.ColorConvertFloat4ToU32(new Vector4(0.89f, 0.76f, 0.41f, 0.66f)), ImDrawFlags.Closed, 1f);
    }

    /// <summary>An image layer of the window: rounded normally, clipped to <see cref="WindowShape.Active"/> when a frame shapes the window.</summary>
    public static void AddImageShaped(ImDrawListPtr dl, ImTextureID tex, Vector2 a, Vector2 b, Vector2 uv0, Vector2 uv1, uint col,
        float rounding, ImDrawFlags flags = ImDrawFlags.RoundCornersAll)
    {
        if (rounding == WindowCornerRadius) rounding = WindowFillRadius;
        if (WindowShape.Active is { } shape && !shape.InsideSafe(a, b))
            shape.DrawImage(dl, tex, a, b, uv0, uv1, col);
        else if (rounding > 0f)
            dl.AddImageRounded(tex, a, b, uv0, uv1, col, rounding, flags);
        else
            dl.AddImage(tex, a, b, uv0, uv1, col);
    }

    /// <summary>Hides the vertices drawn since <paramref name="startVtx"/> that fall outside the shaped window (particles).</summary>
    public static unsafe void HideOutsideShape(ImDrawListPtr dl, int startVtx)
    {
        if (WindowShape.Active is not { } shape) return;
        var buf = dl.VtxBuffer;
        var data = buf.Data;
        if (data == null) return;
        for (var i = Math.Max(0, startVtx); i < buf.Size; i++)
        {
            ref var v = ref data[i];
            if (!shape.Contains(v.Pos)) v.Col &= 0x00FFFFFF;
        }
    }

    public static void AddGradientRectRoundSafe(
        ImDrawListPtr dl, Vector2 a, Vector2 b, uint cTL, uint cTR, uint cBR, uint cBL, Vector2 winMin, Vector2 winMax)
    {
        if (WindowShape.Active is { } shape && !shape.InsideSafe(a, b))
        {
            shape.DrawGradient(dl, a, b, cTL, cTR, cBR, cBL);
            return;
        }
        var r = WindowFillRadius;
        Span<float> xCuts = stackalloc float[4];
        Span<float> yCuts = stackalloc float[4];
        static int BuildCuts(Span<float> dst, float lo, float c1, float c2, float hi)
        {
            static void Add(Span<float> d, ref int count, float minV, float maxV, float v)
            {
                if (v < minV || v > maxV) return;
                for (var i = 0; i < count; i++)
                    if (MathF.Abs(d[i] - v) < 0.001f) return;
                var pos = count++;
                while (pos > 0 && d[pos - 1] > v) { d[pos] = d[pos - 1]; pos--; }
                d[pos] = v;
            }
            var n = 0;
            Add(dst, ref n, lo, hi, lo);
            Add(dst, ref n, lo, hi, c1);
            Add(dst, ref n, lo, hi, c2);
            Add(dst, ref n, lo, hi, hi);
            return n;
        }
        var xLen = BuildCuts(xCuts, a.X, winMin.X + r, winMax.X - r, b.X);
        var yLen = BuildCuts(yCuts, a.Y, winMin.Y + r, winMax.Y - r, b.Y);

        Vector4 tl = ImGui.ColorConvertU32ToFloat4(cTL), tr = ImGui.ColorConvertU32ToFloat4(cTR);
        Vector4 br = ImGui.ColorConvertU32ToFloat4(cBR), bl = ImGui.ColorConvertU32ToFloat4(cBL);
        uint At(float x, float y)
        {
            var u = (b.X - a.X) > 0.001f ? (x - a.X) / (b.X - a.X) : 0f;
            var v = (b.Y - a.Y) > 0.001f ? (y - a.Y) / (b.Y - a.Y) : 0f;
            var top = Vector4.Lerp(tl, tr, u);
            var bottom = Vector4.Lerp(bl, br, u);
            return ImGui.ColorConvertFloat4ToU32(Vector4.Lerp(top, bottom, v));
        }

        for (var yi = 0; yi < yLen - 1; yi++)
        {
            for (var xi = 0; xi < xLen - 1; xi++)
            {
                float x0 = xCuts[xi], x1 = xCuts[xi + 1], y0 = yCuts[yi], y1 = yCuts[yi + 1];
                if (x1 - x0 < 0.01f || y1 - y0 < 0.01f) continue;
                var left = x1 <= winMin.X + r + 0.01f;
                var right = x0 >= winMax.X - r - 0.01f;
                var top = y1 <= winMin.Y + r + 0.01f;
                var bottom = y0 >= winMax.Y - r - 0.01f;
                if ((left || right) && (top || bottom))
                {
                    // Corner cell: solid quarter-round matching the window's own corner curve (gradient is
                    // imperceptible over a radius-sized cell), so the shading continues right into the corner.
                    var corner = (top, left) switch
                    {
                        (true, true) => ImDrawFlags.RoundCornersTopLeft,
                        (true, false) => ImDrawFlags.RoundCornersTopRight,
                        (false, true) => ImDrawFlags.RoundCornersBottomLeft,
                        _ => ImDrawFlags.RoundCornersBottomRight,
                    };
                    dl.AddRectFilled(new Vector2(x0, y0), new Vector2(x1, y1), At((x0 + x1) * 0.5f, (y0 + y1) * 0.5f), r, corner);
                    continue;
                }
                dl.AddRectFilledMultiColor(new Vector2(x0, y0), new Vector2(x1, y1), At(x0, y0), At(x1, y0), At(x1, y1), At(x0, y1));
            }
        }
    }

    public void DrawForegroundAtmosphere(ImDrawListPtr dl, Vector2 min, Vector2 max, Configuration config, ParticleStyle? particlesOverride = null)
    {
        var size = max - min;
        if (size.X < 4f || size.Y < 4f) return;

        dl.PushClipRect(min, max, true);

        // Soft edge scrims (top, bottom, subtle side framing) so the borderless text always reads.
        DrawEdgeScrims(dl, min, max);

        var particleVtx = dl.VtxBuffer.Size;
        DrawParticles(dl, min, max, particlesOverride ?? config.GetEffectiveParticles(), config.Theme, config.ParticleDensity, 1f);
        HideOutsideShape(dl, particleVtx);

        // the window's gold border (not on a shaped window: its frame draws the edge)
        if (WindowShape.Active == null)
            DrawWindowBorder(dl, min, max);

        dl.PopClipRect();
    }

    /// <summary>
    /// Top-Left grand FF 8.0 burnished-gold title ("GEARLIGHT") + sweeping tapered gold underline!
    /// </summary>
    public void DrawFf80TopLeftTitle(ImDrawListPtr dl, Vector2 topLeft, float stageWidth)
    {
        var goldBright = new Vector4(0.94f, 0.78f, 0.34f, 0.98f);
        var goldMuted = new Vector4(0.84f, 0.66f, 0.26f, 0.50f);

        // Exact 1:1 native Jupiter45 (zero scaling blur, silky Square Enix serif!)
        const float titleFontSize = 45f;
        const string title = "GEARLIGHT";
        using (_fonts.JupiterTitle.Push())
        {
            AddScaledTextShadow(dl, topLeft, titleFontSize, ImGui.ColorConvertFloat4ToU32(goldBright), title, 0.52f);
        }

        // Sweeping tapered gold horizontal rule directly under the grand title (exact 8.0 proportions!)
        var lineY = topLeft.Y + titleFontSize + 1f;
        var lineStart = topLeft.X - 6f;
        var lineMid = lineStart + MathF.Min(440f, stageWidth * 0.35f);
        var lineEnd = lineStart + MathF.Min(660f, stageWidth * 0.52f);

        dl.AddLine(new Vector2(lineStart, lineY), new Vector2(lineMid, lineY),
            ImGui.ColorConvertFloat4ToU32(new Vector4(goldBright.X, goldBright.Y, goldBright.Z, 0.85f)), 1.4f);
        dl.AddLine(new Vector2(lineMid, lineY), new Vector2(lineEnd, lineY),
            ImGui.ColorConvertFloat4ToU32(new Vector4(goldMuted.X, goldMuted.Y, goldMuted.Z, 0.12f)), 1.0f);
    }

    /// <summary>Screen rect of the «title» line drawn by the last DrawFf80TopRightHero call (for click handling).</summary>
    public (Vector2 Min, Vector2 Max)? LastTitleRect { get; private set; }

    /// <summary>Screen rect of the «FC tag» from the last DrawFf80TopRightHero call (hover → full FC name).</summary>
    public (Vector2 Min, Vector2 Max)? LastFcTagRect { get; private set; }

    /// <summary>
    /// Top-right borderless identity block: «title», name «FC», job, and "ILV · BIS │ LV" row.
    /// </summary>

    public void DrawFf80TopRightHero(
        ImDrawListPtr dl,
        Vector2 topRight,
        string characterName,
        uint jobIconId,
        string jobName,
        int jobLevel,
        JobRoleCategory role,
        float uiScale = 1f,
        string? title = null,
        string? fcTag = null,
        Vector4? titleColor = null,
        string? titlePlaceholder = null,
        int itemLevel = 0,
        string? bisText = null,
        bool bisComplete = false,
        bool itemLevelHovered = false,
        float avoidLeftX = float.MinValue,
        float avoidBottomY = 0f)
    {
        LastTitleRect = null;
        LastFcTagRect = null;
        var gold = new Vector4(0.95f, 0.80f, 0.42f, 0.96f);
        var goldSoft = new Vector4(0.96f, 0.85f, 0.54f, 0.92f);
        var ivory = new Vector4(0.98f, 0.98f, 0.96f, 0.98f);
        var roleCol = GameDataService.GetRoleColor(role);

        var heroY = topRight.Y;
        var rightX = topRight.X;
        LastHudRightX = rightX;

        // The HP/MP bars sit at the top centre. A long name + FC tag (or a long title) on a narrow window would run
        // into them: measure the block first and, if it doesn't fit beside them, start it just below the bars.
        if (avoidBottomY > heroY)
        {
            var need = 0f;
            var tStr = !string.IsNullOrWhiteSpace(title) ? title : titlePlaceholder;
            if (!string.IsNullOrWhiteSpace(tStr))
            {
                var tSz = MathF.Round(13.5f * uiScale);
                using (_fonts.PickAxis(tSz).Push()) need = CalcScaledTextSize($"«{tStr}»", tSz).X;
            }
            var nSz = MathF.Round(21f * uiScale);
            float rowW;
            using (_fonts.PickMiedinger(nSz).Push()) rowW = CalcScaledTextSize(characterName.ToUpperInvariant(), nSz).X;
            if (!string.IsNullOrWhiteSpace(fcTag))
            {
                var fSz = MathF.Round(13f * uiScale);
                using (_fonts.PickAxis(fSz).Push()) rowW += CalcScaledTextSize($"«{fcTag}»", fSz).X + 8f * uiScale;
            }
            need = MathF.Max(need, rowW);
            if (rightX - need < avoidLeftX) heroY = MathF.Round(avoidBottomY + 6f * uiScale);
        }

        var titleW = 0f;
        var hasTitle = !string.IsNullOrWhiteSpace(title);
        if (hasTitle || !string.IsNullOrWhiteSpace(titlePlaceholder))
        {
            var titleStr = $"\u00AB{(hasTitle ? title : titlePlaceholder)}\u00BB";
            var titleSz = MathF.Round(13.5f * uiScale);
            using (_fonts.PickAxis(titleSz).Push())
            {
                var tDim = CalcScaledTextSize(titleStr, titleSz);
                titleW = hasTitle ? tDim.X : 0f;
                var tPos = new Vector2(rightX - tDim.X, heroY);
                var col = hasTitle ? (titleColor ?? goldSoft) : goldSoft with { W = 0.35f };
                AddScaledTextShadow(dl, tPos, titleSz, ImGui.ColorConvertFloat4ToU32(col), titleStr, 0.48f);
                LastTitleRect = (tPos, tPos + tDim);
                heroY += tDim.Y + 2f * uiScale;
            }
        }

        var nameUpper = characterName.ToUpperInvariant();
        var jobUpper = jobName.ToUpperInvariant();
        var lvStr = $"LV {jobLevel}";

        var nameSz = MathF.Round(21f * uiScale);
        var jobSz = MathF.Round(15.5f * uiScale);
        var lvSz = MathF.Round(15.5f * uiScale);

        Vector2 nameDim;
        using (_fonts.PickMiedinger(nameSz).Push())
        {
            nameDim = CalcScaledTextSize(nameUpper, nameSz);
            AddScaledTextShadow(dl, new Vector2(rightX - nameDim.X, heroY), nameSz,
                ImGui.ColorConvertFloat4ToU32(ivory), nameUpper, 0.50f);
        }

        var fcTotalW = 0f;
        if (!string.IsNullOrWhiteSpace(fcTag))
        {
            var fcStr = $"\u00AB{fcTag}\u00BB";
            var fcSz = MathF.Round(13f * uiScale);
            using (_fonts.PickAxis(fcSz).Push())
            {
                var fcDim = CalcScaledTextSize(fcStr, fcSz);
                fcTotalW = fcDim.X + 8f * uiScale;
                var fcPos = new Vector2(rightX - nameDim.X - fcTotalW, heroY + (nameDim.Y - fcDim.Y) * 0.55f);
                AddScaledTextShadow(dl, fcPos, fcSz, ImGui.ColorConvertFloat4ToU32(new Vector4(0.78f, 0.86f, 0.96f, 0.88f)), fcStr, 0.46f);
                LastFcTagRect = (fcPos, fcPos + fcDim);
            }
        }

        // Crisp horizontal white-gold hairline rule + glowing diamond
        var ruleY = heroY + nameDim.Y + 5f * uiScale;
        var ruleLen = MathF.Max(180f * uiScale, MathF.Max(nameDim.X + fcTotalW, titleW) + 28f * uiScale);
        dl.AddLine(new Vector2(rightX - ruleLen, ruleY), new Vector2(rightX - ruleLen * 0.45f, ruleY),
            ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0.14f)), 1.0f);
        dl.AddLine(new Vector2(rightX - ruleLen * 0.45f, ruleY), new Vector2(rightX - 4f * uiScale, ruleY),
            ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 0.96f, 0.84f, 0.80f)), 1.2f * uiScale);
        DrawDiamondFilled(dl, new Vector2(rightX - 2f * uiScale, ruleY), 3.0f * uiScale, ImGui.ColorConvertFloat4ToU32(gold));

        var row2Y = ruleY + 7f * uiScale;
        using (_fonts.PickMiedinger(jobSz).Push())
        {
            var jobDim = CalcScaledTextSize(jobUpper, jobSz);
            var lvDim = CalcScaledTextSize(lvStr, lvSz);

            AddScaledTextShadow(dl, new Vector2(rightX - jobDim.X, row2Y), jobSz,
                ImGui.ColorConvertFloat4ToU32(ivory), jobUpper, 0.48f);

            var iconSz = MathF.Round(20f * uiScale);
            var tex = _textureProvider.TryGetIcon(jobIconId, false, true);
            var jobRowLeft = rightX - jobDim.X;
            if (tex != null)
            {
                var iMin = new Vector2(rightX - jobDim.X - iconSz - 6f * uiScale, row2Y + (jobDim.Y - iconSz) * 0.5f);
                dl.AddImage(tex.Handle, iMin, iMin + new Vector2(iconSz, iconSz));
                jobRowLeft = iMin.X;
            }
            LastJobRow = (jobRowLeft, row2Y, jobDim.Y);

            var row3Y = row2Y + jobDim.Y + 4f * uiScale;
            AddScaledTextShadow(dl, new Vector2(rightX - lvDim.X, row3Y), lvSz,
                ImGui.ColorConvertFloat4ToU32(new Vector4(0.92f, 0.93f, 0.96f, 0.92f)), lvStr, 0.48f);
            DrawDiamondFilled(dl, new Vector2(rightX - lvDim.X - 10f * uiScale, row3Y + lvDim.Y * 0.5f), 2.8f * uiScale,
                ImGui.ColorConvertFloat4ToU32(roleCol));

            // Item level (+ BiS once at max level) on the same row, left of "LV": "ILV 730 · BIS 3/11 │ LV 100"
            LastItemLevelRect = null;
            if (itemLevel > 0)
            {
                var x = rightX - lvDim.X - 22f * uiScale;
                var sepCol = ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 0.96f, 0.84f, 0.38f));
                dl.AddLine(new Vector2(x, row3Y + 3f * uiScale), new Vector2(x, row3Y + lvDim.Y - 3f * uiScale), sepCol, 1f);
                x -= 10f * uiScale;
                var right = x;

                if (!string.IsNullOrEmpty(bisText))
                {
                    var bisDim = CalcScaledTextSize(bisText, lvSz);
                    x -= bisDim.X;
                    AddScaledTextShadow(dl, new Vector2(x, row3Y), lvSz,
                        ImGui.ColorConvertFloat4ToU32(bisComplete ? gold : new Vector4(0.84f, 0.87f, 0.93f, 0.86f)), bisText, 0.48f);
                    x -= 14f * uiScale;
                    DrawDiamondFilled(dl, new Vector2(x + 7f * uiScale, row3Y + lvDim.Y * 0.5f), 2.2f * uiScale, sepCol);
                }

                var ilvStr = $"ILV {itemLevel}";
                var ilvDim = CalcScaledTextSize(ilvStr, lvSz);
                x -= ilvDim.X;
                AddScaledTextShadow(dl, new Vector2(x, row3Y), lvSz,
                    ImGui.ColorConvertFloat4ToU32(itemLevelHovered ? ivory : gold), ilvStr, 0.48f);
                LastItemLevelRect = (new Vector2(x - 4f * uiScale, row3Y - 2f * uiScale), new Vector2(right, row3Y + lvDim.Y + 2f * uiScale));
            }

        }
    }

    /// <summary>
    /// Live vitals centred at the top of the stage, in the HUD's frosted-glass style: for each resource a diamond bullet +
    /// label, the value on the right, and a glass track with a gold hairline holding a gradient fill with a gloss line,
    /// a soft glow and a white diamond at the current value. A small gold ornament sits between HP and MP.
    /// Colours follow the game (HP green, MP pink, CP purple, GP blue).
    /// </summary>
    /// <summary>Vertical centre of the HP/MP bars from the last draw (the hide button sits on that line).</summary>
    public float LastVitalsBarMidY { get; private set; }

    public void DrawVitalsCentered(ImDrawListPtr dl, float centerX, float y, (uint Hp, uint MaxHp, uint Res, uint MaxRes, string ResLabel) v, float uiScale)
    {
        if (v.MaxHp == 0) return;
        var textSz = MathF.Round(15.5f * uiScale); // same size as the HUD's "ILV · LV" row, so the numbers match
        var barW = MathF.Round(160f * uiScale);
        var barH = MathF.Max(5f, MathF.Round(6f * uiScale));
        var gap = MathF.Round(44f * uiScale);
        var gold = new Vector4(0.95f, 0.80f, 0.42f, 1f);
        var resCol = v.ResLabel switch
        {
            "CP" => new Vector4(0.72f, 0.55f, 0.95f, 1f),
            "GP" => new Vector4(0.42f, 0.70f, 1.00f, 1f),
            _ => new Vector4(0.96f, 0.50f, 0.78f, 1f),
        };
        // HP colour follows how hurt you are: green above 50%, easing to amber down to 25%, red below (pulsing).
        var hpFrac = Math.Clamp(v.Hp / (float)v.MaxHp, 0f, 1f);
        var green = new Vector4(0.58f, 0.88f, 0.38f, 1f);
        var amber = new Vector4(1.00f, 0.72f, 0.28f, 1f);
        var red = new Vector4(1.00f, 0.32f, 0.30f, 1f);
        var hpCol = hpFrac >= 0.5f ? green
            : hpFrac >= 0.25f ? Vector4.Lerp(amber, green, (hpFrac - 0.25f) / 0.25f)
            : red;
        var hpCritical = hpFrac < 0.25f;
        var items = new List<(string Label, uint Cur, uint Max, Vector4 Col)> { ("HP", v.Hp, v.MaxHp, hpCol) };
        if (v.MaxRes > 0) items.Add((v.ResLabel, v.Res, v.MaxRes, resCol));
        var pulse = hpCritical ? 0.5f + 0.5f * MathF.Sin((float)ImGui.GetTime() * 5f) : 0f;

        var total = items.Count * barW + (items.Count - 1) * gap;
        var x = MathF.Round(centerX - total * 0.5f);
        float barY = 0f;
        using (_fonts.PickMiedinger(textSz).Push())
        {
            for (var idx = 0; idx < items.Count; idx++)
            {
                var (label, cur, max, col) = items[idx];
                var num = cur.ToString("N0");
                var numDim = CalcScaledTextSize(num, textSz);
                var labDim = CalcScaledTextSize(label, textSz);
                var mid = y + numDim.Y * 0.5f;

                // label with a diamond bullet, value on the right
                DrawDiamondFilled(dl, new Vector2(x + 3.5f * uiScale, mid), 3f * uiScale, ImGui.ColorConvertFloat4ToU32(col));
                AddScaledTextShadow(dl, new Vector2(x + 11f * uiScale, y), textSz, ImGui.ColorConvertFloat4ToU32(col), label, 0.6f);
                var numCol = idx == 0 && hpCritical ? new Vector4(1f, 0.62f, 0.58f, 1f) : new Vector4(0.97f, 0.97f, 0.95f, 0.95f);
                AddScaledTextShadow(dl, new Vector2(x + barW - numDim.X, y), textSz, ImGui.ColorConvertFloat4ToU32(numCol), num, 0.6f);

                // glass track with a gold hairline
                barY = MathF.Round(y + numDim.Y + 4f * uiScale);
                LastVitalsBarMidY = barY + barH * 0.5f;
                var tMin = new Vector2(x, barY);
                var tMax = new Vector2(x + barW, barY + barH);
                var r = barH * 0.5f;
                dl.AddRectFilled(tMin - new Vector2(1f), tMax + new Vector2(1f), ImGui.ColorConvertFloat4ToU32(new Vector4(0.02f, 0.03f, 0.05f, 0.62f)), r + 1f);

                var frac = max > 0 ? Math.Clamp(cur / (float)max, 0f, 1f) : 0f;
                if (frac > 0f)
                {
                    var fMax = new Vector2(x + MathF.Max(barH, barW * frac), barY + barH);
                    var glowA = idx == 0 && hpCritical ? 0.08f + 0.10f * pulse : 0.07f; // critical HP: pulsing glow
                    for (var g = 3; g >= 1; g--) // soft glow
                        dl.AddRectFilled(tMin - new Vector2(g * 1.5f * uiScale), fMax + new Vector2(g * 1.5f * uiScale),
                            ImGui.ColorConvertFloat4ToU32(col with { W = glowA }), r + g * 1.5f * uiScale);
                    var dark = ImGui.ColorConvertFloat4ToU32(new Vector4(col.X * 0.55f, col.Y * 0.55f, col.Z * 0.55f, 1f));
                    var bright = ImGui.ColorConvertFloat4ToU32(col);
                    dl.PushClipRect(tMin, fMax, true);
                    dl.AddRectFilledMultiColor(tMin, fMax, dark, bright, bright, dark);
                    dl.PopClipRect();
                    // gloss line along the top
                    dl.AddLine(new Vector2(x + r, barY + 1f), new Vector2(fMax.X - r, barY + 1f),
                        ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0.38f)), 1f);
                    // white diamond at the current value
                    DrawDiamondFilled(dl, new Vector2(fMax.X, barY + barH * 0.5f), barH * 0.85f, ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0.95f)));
                }
                dl.AddRect(tMin - new Vector2(1f), tMax + new Vector2(1f), ImGui.ColorConvertFloat4ToU32(gold with { W = 0.42f }), r + 1f, ImDrawFlags.None, 1f);

                // gold ornament between the bars
                if (idx < items.Count - 1)
                {
                    var oc = new Vector2(x + barW + gap * 0.5f, barY + barH * 0.5f);
                    var line = ImGui.ColorConvertFloat4ToU32(gold with { W = 0.55f });
                    dl.AddLine(oc - new Vector2(gap * 0.32f, 0f), oc - new Vector2(6f * uiScale, 0f), line, 1f);
                    dl.AddLine(oc + new Vector2(6f * uiScale, 0f), oc + new Vector2(gap * 0.32f, 0f), line, 1f);
                    DrawDiamondFilled(dl, oc, 3.6f * uiScale, ImGui.ColorConvertFloat4ToU32(gold));
                }
                x += barW + gap;
            }
        }
    }


    /// <summary>Screen rect of the "ILV … · BIS …" segment from the last DrawFf80TopRightHero call (click → BiS).</summary>
    public (Vector2 Min, Vector2 Max)? LastItemLevelRect { get; private set; }

    /// <summary>Right edge every identity HUD line is aligned to (last draw).</summary>
    public float LastHudRightX { get; private set; }

    /// <summary>Left edge (job icon), top and height of the job row from the last DrawFf80TopRightHero call.</summary>
    public (float LeftX, float Y, float Height) LastJobRow { get; private set; }

    /// <summary>
    /// Sweeping FF 8.0 golden EXPERIENCE bar along the bottom for jobs still leveling (with Rested XP shimmer & >>>> chevrons!).
    /// </summary>
    public void DrawFf80BottomExpTrack(
        ImDrawListPtr dl,
        float leftX,
        float rightX,
        float barY,
        JobExpInfo exp,
        float uiScale = 1f,
        float? fillPct = null) // drawn fill (animated by the window); the numbers always show the real values
    {
        var ivory = new Vector4(0.97f, 0.97f, 0.95f, 0.95f);
        var goldLeft = new Vector4(0.86f, 0.50f, 0.10f, 0.98f);
        var goldRight = new Vector4(0.98f, 0.78f, 0.24f, 0.98f);
        var restedCol = new Vector4(0.32f, 0.72f, 0.98f, 0.42f);

        // Left track label ("EXP LV 90 >>") in nearest native Miedinger font
        var label = $"EXP LV {exp.Level}";
        var lblSz = MathF.Round(14.5f * uiScale);
        Vector2 lblDim;
        using (_fonts.PickMiedinger(lblSz).Push())
        {
            lblDim = CalcScaledTextSize(label, lblSz);
            AddScaledTextShadow(dl, new Vector2(leftX, barY - lblDim.Y * 0.5f + 5f * uiScale), lblSz,
                ImGui.ColorConvertFloat4ToU32(ivory), label, 0.48f);
        }

        var trackLeft = leftX + MathF.Max(130f * uiScale, lblDim.X + 26f * uiScale);
        var trackRight = rightX - 38f * uiScale;
        var trackW = trackRight - trackLeft;
        if (trackW < 160f || exp.ExpToNext <= 0) return;

        var chX = leftX + lblDim.X + 8f * uiScale;
        var chY = barY + 5f * uiScale;
        for (var k = 0; k < 2; k++)
        {
            var x = chX + k * (5.5f * uiScale);
            dl.AddLine(new Vector2(x - 2.2f * uiScale, chY - 3.8f * uiScale), new Vector2(x + 2.2f * uiScale, chY), ImGui.ColorConvertFloat4ToU32(goldRight), 1.4f * uiScale);
            dl.AddLine(new Vector2(x + 2.2f * uiScale, chY), new Vector2(x - 2.2f * uiScale, chY + 3.8f * uiScale), ImGui.ColorConvertFloat4ToU32(goldRight), 1.4f * uiScale);
        }

        var pct = Math.Clamp(exp.CurrentExp / (float)exp.ExpToNext, 0f, 1f);
        var remaining = Math.Max(0, exp.ExpToNext - exp.CurrentExp);

        // Crisp EXP readout right above the golden track in nearest native Axis font
        var readSz = MathF.Round(15f * uiScale);
        var leftReadout = $"{exp.CurrentExp:N0} / {exp.ExpToNext:N0} EXP   ({pct * 100f:F1}%)";
        var rightReadout = Loc.T("Faltam {0:N0} EXP para Lv.{1}", remaining, exp.Level + 1);
        using (_fonts.PickAxis(readSz).Push())
        {
            AddScaledTextShadow(dl, new Vector2(trackLeft, barY - readSz - 6f * uiScale), readSz,
                ImGui.ColorConvertFloat4ToU32(ivory), leftReadout, 0.48f);
            var rDim = CalcScaledTextSize(rightReadout, readSz);
            if (trackLeft + CalcScaledTextSize(leftReadout, readSz).X + rDim.X + 24f < trackRight)
            {
                AddScaledTextShadow(dl, new Vector2(trackRight - rDim.X, barY - readSz - 6f * uiScale), readSz,
                    ImGui.ColorConvertFloat4ToU32(new Vector4(0.95f, 0.84f, 0.52f, 0.92f)), rightReadout, 0.48f);
            }
        }

        // Main sweeping golden horizontal bar
        var barH = MathF.Round(10f * uiScale);
        dl.AddRectFilled(
            new Vector2(trackLeft, barY),
            new Vector2(trackRight, barY + barH),
            ImGui.ColorConvertFloat4ToU32(new Vector4(0.10f, 0.12f, 0.16f, 0.74f)), 2f);
        dl.AddRect(
            new Vector2(trackLeft, barY),
            new Vector2(trackRight, barY + barH),
            ImGui.ColorConvertFloat4ToU32(new Vector4(0.94f, 0.90f, 0.78f, 0.32f)), 2f);

        // Subtle blue-cyan Rested XP bonus preview beyond current XP (authentic FFXIV touch!)
        var realPct = pct;
        pct = fillPct is { } fp ? Math.Clamp(fp, 0f, 1f) : pct;
        if (exp.RestedExp > 0)
        {
            var restedPct = Math.Clamp((exp.CurrentExp + exp.RestedExp) / (float)exp.ExpToNext, realPct, 1f);
            if (restedPct > pct + 0.004f)
            {
                dl.AddRectFilled(
                    new Vector2(trackLeft + trackW * pct, barY + 1f),
                    new Vector2(trackLeft + trackW * restedPct, barY + barH - 1f),
                    ImGui.ColorConvertFloat4ToU32(restedCol), 1f);
            }
        }

        if (pct > 0.005f)
        {
            var fillEnd = trackLeft + trackW * pct;
            var cL = ImGui.ColorConvertFloat4ToU32(goldLeft);
            var cR = ImGui.ColorConvertFloat4ToU32(goldRight);
            dl.AddRectFilledMultiColor(new Vector2(trackLeft, barY), new Vector2(fillEnd, barY + barH), cL, cR, cR, cL);
            dl.AddLine(new Vector2(fillEnd - 2f * uiScale, barY), new Vector2(fillEnd + 2f * uiScale, barY + barH),
                ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 0.98f, 0.85f, 0.95f)), 2.2f * uiScale);
        }

        // 5 glowing chevron arrows >>>> at the right end of the track
        for (var i = 0; i < 5; i++)
        {
            var cx = trackRight + 8f * uiScale + i * (5.6f * uiScale);
            var cy = barY + barH * 0.5f;
            var alpha = 0.22f + i * 0.17f;
            var col = ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 0.96f, 0.86f, alpha));
            dl.AddLine(new Vector2(cx - 2.6f * uiScale, cy - 4.4f * uiScale), new Vector2(cx + 2.2f * uiScale, cy), col, 1.3f * uiScale);
            dl.AddLine(new Vector2(cx + 2.2f * uiScale, cy), new Vector2(cx - 2.6f * uiScale, cy + 4.4f * uiScale), col, 1.3f * uiScale);
        }
    }

    private static int CountBisRange(GearsetBisSummary summary, int[] slotIndices, out int total)
    {
        int matched = 0;
        total = 0;
        foreach (var idx in slotIndices)
        {
            if (!summary.BySlot.TryGetValue(idx, out var comp)) continue;
            total++;
            if (comp.Status is BisMatchStatus.ItemAndMeldsBis or BisMatchStatus.ItemBisMeldsDiffer)
                matched++;
        }
        return matched;
    }

    public static void DrawDiamondFilled(ImDrawListPtr dl, Vector2 c, float r, uint col)
    {
        // small diamonds (menu bullets, section titles, slot connectors...) as pixel art: sharp instead of smeared
        if (r <= PixelGlyphs.MaxPixelDiamondRadius)
        {
            PixelGlyphs.Diamond(dl, c, r, col);
            return;
        }
        dl.AddQuadFilled(
            new Vector2(c.X, c.Y - r),
            new Vector2(c.X + r, c.Y),
            new Vector2(c.X, c.Y + r),
            new Vector2(c.X - r, c.Y),
            col);
    }

    // ---------- particles ----------

    private static float Frac(float v) => v - MathF.Floor(v);
    private static uint PCol(Vector3 c, float a) => ImGui.ColorConvertFloat4ToU32(new Vector4(c, Math.Clamp(a, 0f, 1f)));
    private static Vector2 Rot(Vector2 v, float c, float s) => new(v.X * c - v.Y * s, v.X * s + v.Y * c);
    private readonly Vector2[] _poly = new Vector2[16];

    private IDalamudTextureWrap? _hazeStage, _hazeThumb;
    private Vector2 _hazeStageSize;
    private bool _hazeStageFailed, _hazeThumbFailed;

    /// <summary>
    /// The embers' warm haze as a texture with the dither baked in: as a plain ImGui gradient it was only ~15 colour
    /// levels over a dark background and showed as bands. The stage copy is built at the on-screen pixel size
    /// (rebuilt when that changes noticeably) so the dither isn't smoothed away by stretching.
    /// </summary>
    private IDalamudTextureWrap? GetHeatHaze(Vector2 size, bool stage)
    {
        if (!stage)
        {
            if (_hazeThumb == null && !_hazeThumbFailed)
            {
                _hazeThumb = BuildHeatHaze(256, 72);
                if (_hazeThumb == null) _hazeThumbFailed = true;
            }
            return _hazeThumb;
        }
        var w = Math.Clamp((int)MathF.Round(size.X), 16, 4096);
        var h = Math.Clamp((int)MathF.Round(size.Y), 16, 2048);
        if ((_hazeStage == null && !_hazeStageFailed) || MathF.Abs(_hazeStageSize.X - w) > 24f || MathF.Abs(_hazeStageSize.Y - h) > 12f)
        {
            _hazeStage?.Dispose();
            _hazeStage = BuildHeatHaze(w, h);
            _hazeStageFailed = _hazeStage == null;
            _hazeStageSize = new Vector2(w, h);
        }
        return _hazeStage;
    }

    private IDalamudTextureWrap? BuildHeatHaze(int w, int h)
    {
        const float maxAlpha = 16f; // in 0..255 levels at the very bottom
        var px = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            var v = y / (float)(h - 1);
            var a = maxAlpha * v * v;
            for (var x = 0; x < w; x++)
            {
                var i = (y * w + x) * 4;
                px[i] = 255; px[i + 1] = 92; px[i + 2] = 22;
                px[i + 3] = (byte)Math.Clamp((int)MathF.Floor(a + 0.5f + TriNoise((uint)(y * w + x))), 0, 255);
            }
        }
        try { return _textureProvider.CreateFromRaw(RawImageSpecification.Rgba32(w, h), px, "Gearlight_EmberHaze"); }
        catch { return null; }
    }

    /// <summary>Triangular-distributed noise in (-1, 1) from an integer seed.</summary>
    private static float TriNoise(uint seed)
    {
        static float Hash(uint v)
        {
            v ^= v >> 16; v *= 0x7feb352dU; v ^= v >> 15; v *= 0x846ca68bU; v ^= v >> 16;
            return (v & 0xFFFFFF) / 16777216f;
        }
        return Hash(seed * 2u) + Hash(seed * 2u + 1u) - 1f;
    }

    public void Dispose()
    {
        _scrimTex?.Dispose();
        _scrimTex = null;
        _hazeStage?.Dispose();
        _hazeThumb?.Dispose();
        _hazeStage = _hazeThumb = null;
    }

    /// <summary>How many particles each style draws at 100% density.</summary>
    private static int BaseParticleCount(ParticleStyle s) => s switch
    {
        ParticleStyle.Stardust => 54,
        ParticleStyle.Snow => 80,
        ParticleStyle.Embers => 75,
        ParticleStyle.Petals => 30,
        ParticleStyle.Fireflies => 26,
        ParticleStyle.Rain => 110,
        ParticleStyle.Crystals => 34,
        ParticleStyle.Leaves => 22,
        _ => 0,
    };

    /// <summary>
    /// Draws one particle style over <paramref name="min"/>..<paramref name="max"/> (the stage, or a gallery thumbnail
    /// with a smaller <paramref name="scale"/>). Positions are functions of time, so nothing is simulated or stored.
    /// </summary>
    public void DrawParticles(ImDrawListPtr dl, Vector2 min, Vector2 max, ParticleStyle style, StageTheme theme, float density, float scale)
    {
        var count = Math.Min(_particles.Length, (int)MathF.Round(BaseParticleCount(style) * Math.Clamp(density, 0.25f, 2f)));
        var size = max - min;
        if (count <= 0 || size.X < 4f || size.Y < 4f) return;
        var t = _time;

        if (style == ParticleStyle.Embers)
        {
            // heat from below: a faint warm haze along the bottom that breathes slowly, where the embers come from
            var hazeMin = new Vector2(min.X, MathF.Round(max.Y - size.Y * 0.28f));
            var haze = GetHeatHaze(max - hazeMin, scale >= 1f);
            if (haze != null)
            {
                var pulse = Math.Clamp((0.82f + 0.12f * MathF.Sin(t * 1.3f) + 0.06f * MathF.Sin(t * 3.7f + 1f)) * Math.Clamp(density, 0.6f, 1.2f), 0f, 1f);
                AddImageShaped(dl, haze.Handle, hazeMin, max, Vector2.Zero, Vector2.One, PCol(Vector3.One, pulse),
                    scale >= 1f ? WindowCornerRadius : 6f, ImDrawFlags.RoundCornersBottom);
            }
        }

        for (var i = 0; i < count; i++)
        {
            var p = _particles[i];
            switch (style)
            {
                case ParticleStyle.Stardust: DrawStardust(dl, min, size, p, i, t, theme, scale); break;
                case ParticleStyle.Snow: DrawSnow(dl, min, size, p, t, scale); break;
                case ParticleStyle.Embers: DrawEmber(dl, min, size, p, t, scale); break;
                case ParticleStyle.Petals: DrawPetal(dl, min, size, p, t, scale); break;
                case ParticleStyle.Fireflies: DrawFirefly(dl, min, size, p, t, scale); break;
                case ParticleStyle.Rain: DrawRaindrop(dl, min, size, p, t, scale); break;
                case ParticleStyle.Crystals: DrawCrystal(dl, min, size, p, t, theme, scale); break;
                case ParticleStyle.Leaves: DrawLeaf(dl, min, size, p, t, scale); break;
            }
        }
    }

    private static Vector3 ThemeTint(StageTheme theme) => theme switch
    {
        StageTheme.VoidAbyss => new Vector3(0.84f, 0.52f, 1.00f),
        StageTheme.IshgardFrost => new Vector3(0.84f, 0.94f, 1.00f),
        StageTheme.InfernoEmber => new Vector3(1.00f, 0.66f, 0.28f),
        _ => new Vector3(1.00f, 0.96f, 0.84f),
    };

    /// <summary>The original look: drifting stardust plus soft bokeh discs, tinted by the background theme.</summary>
    private static void DrawStardust(ImDrawListPtr dl, Vector2 min, Vector2 size, Particle p, int i, float t, StageTheme theme, float scale)
    {
        var bokeh = i % 4 == 0;
        var speed = (bokeh ? 0.008f : 0.016f) + p.A * 0.028f;
        var drift = 0.006f + p.B * 0.018f;
        var radius = (bokeh ? 3.2f + p.C * 4.5f : 1.1f + p.C * 2.0f) * scale;
        var baseAlpha = bokeh ? 0.14f + p.D * 0.24f : 0.28f + p.D * 0.55f;
        var col = ThemeTint(theme);

        var yNorm = theme == StageTheme.IshgardFrost ? Frac(p.Y + t * speed) : 1f - Frac(p.Y + t * speed);
        var xNorm = p.X + MathF.Sin(t * 0.75f + p.Phase) * drift;
        var pos = new Vector2(min.X + xNorm * size.X, min.Y + yNorm * size.Y);
        var alpha = baseAlpha * MathF.Sin(yNorm * MathF.PI) * (0.75f + 0.25f * MathF.Sin(t * 2.2f + p.Phase));
        if (alpha <= 0.02f) return;

        if (bokeh)
        {
            dl.AddCircleFilled(pos, radius * 1.9f, PCol(col, alpha * 0.14f), 16);
            dl.AddCircleFilled(pos, radius, PCol(col, alpha * 0.32f), 16);
        }
        else
        {
            dl.AddCircleFilled(pos, radius * 2.1f, PCol(col, alpha * 0.18f), 10);
            dl.AddCircleFilled(pos, radius, PCol(col, alpha * 0.82f), 10);
        }
    }

    /// <summary>
    /// Snow with parallax: far flakes are small soft specks, nearer ones are six-armed crystals (with side branches)
    /// that turn slowly and tumble; near flakes are bigger, brighter and faster.
    /// </summary>
    private static void DrawSnow(ImDrawListPtr dl, Vector2 min, Vector2 size, Particle p, float t, float scale)
    {
        var depth = p.C;
        var speed = 0.018f + depth * 0.045f + p.A * 0.01f;
        var yNorm = Frac(p.Y + t * speed);
        var xNorm = Frac(p.X + t * 0.004f + MathF.Sin(t * (0.4f + p.B * 0.5f) + p.Phase) * (0.008f + depth * 0.02f));
        var pos = new Vector2(min.X + xNorm * size.X, min.Y + yNorm * size.Y);
        var alpha = (0.35f + depth * 0.5f) * (0.7f + p.D * 0.3f) * Math.Min(1f, MathF.Sin(yNorm * MathF.PI) * 3f);
        if (alpha <= 0.02f) return;

        var col = new Vector3(0.90f, 0.95f, 1.00f);
        if (depth < 0.45f)
        {
            var r = (0.7f + depth * 1.6f) * scale;
            dl.AddCircleFilled(pos, r * 1.8f, PCol(col, alpha * 0.12f), 10);
            dl.AddCircleFilled(pos, r, PCol(col, alpha * 0.7f), 8);
            return;
        }

        var len = (2.5f + depth * 5.5f) * scale;
        var spin = t * (0.3f + p.B * 0.5f) * (p.D > 0.5f ? 1f : -1f) + p.Phase;
        var tumble = 0.55f + 0.45f * MathF.Abs(MathF.Cos(t * (0.5f + p.A * 0.6f) + p.Phase)); // flake tilting in 3D
        var thick = Math.Max(1f, len * 0.13f);
        var c = PCol(col, alpha * 0.9f);
        Vector2 Squash(Vector2 v) => new(v.X, v.Y * tumble);

        dl.AddCircleFilled(pos, len * 1.1f, PCol(col, alpha * 0.08f), 16);
        for (var a = 0; a < 6; a++)
        {
            var (sn, cs) = MathF.SinCos(spin + a * MathF.PI / 3f);
            var dir = new Vector2(cs, sn);
            dl.AddLine(pos, pos + Squash(dir * len), c, thick);
            if (len < 4f) continue; // branches only where they're visible
            var b = dir * (len * 0.55f);
            var branchLen = len * 0.32f;
            var branchThick = Math.Max(1f, thick * 0.8f);
            var baseAngle = spin + a * MathF.PI / 3f;
            var (bsL, bcL) = MathF.SinCos(baseAngle - MathF.PI / 3f);
            dl.AddLine(pos + Squash(b), pos + Squash(b + new Vector2(bcL, bsL) * branchLen), c, branchThick);
            var (bsR, bcR) = MathF.SinCos(baseAngle + MathF.PI / 3f);
            dl.AddLine(pos + Squash(b), pos + Squash(b + new Vector2(bcR, bsR) * branchLen), c, branchThick);
        }
        dl.AddCircleFilled(pos, thick * 0.9f, PCol(Vector3.One, alpha), 8);
    }

    /// <summary>
    /// Embers rising on the heat, two kinds: thin sparks (fast, with a tapered trail that follows the path they just
    /// took — positions are functions of time, so the trail is the same spark sampled a moment earlier) and bigger
    /// glowing flakes (slow, tumbling irregular shapes whose glow breathes). Each one burns out at its own height,
    /// cooling from yellow to deep red and shrinking on the way.
    /// </summary>
    private void DrawEmber(ImDrawListPtr dl, Vector2 min, Vector2 size, Particle p, float t, float scale)
    {
        var flake = p.C >= 0.68f;
        var speed = flake ? 0.03f + p.A * 0.04f : 0.08f + p.A * 0.12f;
        var swayAmp = flake ? 0.02f + p.B * 0.03f : 0.01f + p.B * 0.022f;
        Vector2 At(float tt, out float yNorm, out int wrap)
        {
            var raw = p.Y + tt * speed;
            wrap = (int)MathF.Floor(raw);
            yNorm = 1f - (raw - wrap);
            var x = p.X + MathF.Sin(tt * (1.1f + p.B * 1.4f) + p.Phase) * swayAmp
                        + MathF.Sin(tt * (3.1f + p.C * 2f) + p.Phase * 1.7f) * 0.006f
                        + MathF.Sin(tt * (7.3f + p.D * 3f) + p.Phase * 2.3f) * 0.0018f; // small jitter in the updraft
            return new Vector2(min.X + Frac(x) * size.X, min.Y + yNorm * size.Y);
        }

        var head = At(t, out var y0, out var w0);
        var deathY = 0.10f + p.D * 0.45f;                       // height where this one burns out
        var life = (1f - y0) / (1f - deathY);                    // 0 = just born at the bottom, 1 = gone
        if (life >= 1f) return;
        var fade = Math.Clamp(life * 8f, 0f, 1f) * (1f - life * life * life);
        var flicker = 0.62f + 0.38f * MathF.Sin(t * (7f + p.C * 7f) + p.Phase * 3f) * MathF.Sin(t * 2.3f + p.Phase);
        var alpha = (0.6f + p.D * 0.4f) * fade * flicker;
        if (alpha <= 0.02f) return;

        var hot = Vector3.Lerp(new Vector3(1.00f, 0.62f, 0.18f), new Vector3(1.00f, 0.88f, 0.50f), p.B);
        var cool = new Vector3(0.80f, 0.14f, 0.04f);
        var heat = 1f - life;                                    // cools as it rises
        var now = Vector3.Lerp(cool, hot, heat);

        if (flake)
        {
            var r = (2.0f + p.B * 2.2f) * scale * (0.6f + 0.4f * heat);
            var breathe = 0.5f + 0.5f * MathF.Sin(t * (2f + p.C * 3f) + p.Phase);
            var spin = t * (0.6f + p.B) * (p.A > 0.5f ? 1f : -1f) + p.Phase;
            var tumble = 0.35f + 0.65f * MathF.Abs(MathF.Cos(t * (0.9f + p.D) + p.Phase));
            var (sn, cs) = MathF.SinCos(spin);
            const int n = 6;
            for (var k = 0; k < n; k++)
            {
                var th = MathF.Tau * k / n;
                var rr = r * (0.65f + 0.5f * Frac(MathF.Sin(p.Phase * 12.9898f + k * 78.233f) * 43758.5f)); // jagged outline
                var v = Rot(new Vector2(MathF.Cos(th) * rr, MathF.Sin(th) * rr), cs, sn);
                _poly[k] = head + new Vector2(v.X, v.Y * tumble);
            }
            dl.AddCircleFilled(head, r * 2.6f, PCol(now, alpha * (0.06f + 0.10f * breathe)), 14);
            dl.AddConvexPolyFilled(ref _poly[0], n, PCol(Vector3.Lerp(cool * 0.6f, now, 0.4f + 0.6f * breathe), alpha * 0.95f));
            dl.AddPolyline(ref _poly[0], n, PCol(Vector3.Lerp(now, Vector3.One, 0.25f), alpha * (0.5f + 0.5f * breathe)), ImDrawFlags.Closed, 1f);
            return;
        }

        var w = (0.7f + p.B * 0.9f) * scale * (0.5f + 0.5f * heat);
        const int samples = 10;
        var prev = head;
        for (var k = 1; k <= samples; k++)
        {
            var cur = At(t - k * 0.022f, out _, out var wk);
            if (wk != w0 || Vector2.DistanceSquared(cur, prev) > size.X * size.X * 0.01f) break; // wrapped around
            var f = 1f - (k - 0.5f) / samples;
            var segCol = Vector3.Lerp(cool, now, f);
            dl.AddLine(prev, cur, PCol(segCol, alpha * f * 0.18f), Math.Max(1f, w * 4f * f));   // glow
            dl.AddLine(prev, cur, PCol(segCol, alpha * f * f * 0.9f), Math.Max(1f, w * 1.3f * f)); // core
            prev = cur;
        }
        dl.AddCircleFilled(head, w * 3.2f, PCol(now, alpha * 0.18f), 12);
        dl.AddCircleFilled(head, Math.Max(1f, w), PCol(Vector3.Lerp(now, Vector3.One, 0.55f), alpha), 8);
    }

    /// <summary>Cherry petals drifting down with the wind, spinning and flipping.</summary>
    private void DrawPetal(ImDrawListPtr dl, Vector2 min, Vector2 size, Particle p, float t, float scale)
    {
        var speed = 0.02f + p.A * 0.025f;
        var yNorm = Frac(p.Y + t * speed);
        var xNorm = Frac(p.X + t * (0.012f + p.B * 0.01f) + MathF.Sin(t * (0.6f + p.B * 0.6f) + p.Phase) * 0.03f);
        var pos = new Vector2(min.X + xNorm * size.X, min.Y + yNorm * size.Y);
        var alpha = (0.55f + p.A * 0.35f) * Math.Min(1f, MathF.Sin(yNorm * MathF.PI) * 3f);
        if (alpha <= 0.02f) return;

        var r = (3.5f + p.C * 3f) * scale;
        var flip = 0.25f + 0.75f * MathF.Abs(MathF.Cos(t * (1.3f + p.C) + p.Phase * 2f)); // turning over in 3D
        var angle = t * (0.8f + p.C * 1.6f) * (p.D > 0.5f ? 1f : -1f) + p.Phase;
        var (sn, cs) = MathF.SinCos(angle);
        const int n = 12;
        for (var k = 0; k < n; k++)
        {
            var th = MathF.Tau * k / n;
            var ct = MathF.Cos(th);
            var rr = r * (1f - 0.22f * Math.Max(0f, ct)); // a bit narrower towards the tip
            _poly[k] = pos + Rot(new Vector2(ct * rr, MathF.Sin(th) * rr * 0.62f * flip), cs, sn);
        }
        var col = Vector3.Lerp(new Vector3(1.00f, 0.70f, 0.80f), new Vector3(1.00f, 0.88f, 0.92f), p.D);
        dl.AddConvexPolyFilled(ref _poly[0], n, PCol(col, alpha * (0.6f + 0.4f * flip)));
        dl.AddCircleFilled(pos + Rot(new Vector2(-r * 0.25f, 0f), cs, sn), r * 0.28f * flip, PCol(Vector3.One, alpha * 0.25f), 8);
    }

    /// <summary>Fireflies wandering in the lower part of the scene, slowly lighting up and going dark.</summary>
    private static void DrawFirefly(ImDrawListPtr dl, Vector2 min, Vector2 size, Particle p, float t, float scale)
    {
        var xNorm = Frac(p.X + MathF.Sin(t * (0.11f + p.A * 0.12f) + p.Phase) * 0.05f
                         + MathF.Sin(t * (0.37f + p.B * 0.2f) + p.Phase * 1.9f) * 0.02f);
        var yNorm = 0.28f + p.Y * 0.66f + MathF.Cos(t * (0.09f + p.B * 0.1f) + p.Phase * 1.3f) * 0.04f
                    + MathF.Sin(t * (0.31f + p.A * 0.2f) + p.Phase) * 0.015f;
        var pos = new Vector2(min.X + xNorm * size.X, min.Y + yNorm * size.Y);
        var pulse = Math.Max(0f, MathF.Sin(t * (0.5f + p.C * 0.7f) + p.Phase));
        var alpha = (0.12f + 0.88f * pulse * pulse) * (0.6f + p.D * 0.4f);
        if (alpha <= 0.02f) return;

        var r = (1.3f + p.D * 1.2f) * scale;
        var col = new Vector3(0.86f, 1.00f, 0.48f);
        dl.AddCircleFilled(pos, r * 6.0f, PCol(col, alpha * 0.06f), 16);
        dl.AddCircleFilled(pos, r * 3.0f, PCol(col, alpha * 0.16f), 12);
        dl.AddCircleFilled(pos, r * 1.5f, PCol(col, alpha * 0.45f), 10);
        dl.AddCircleFilled(pos, r, PCol(new Vector3(1.00f, 1.00f, 0.80f), alpha * 0.95f), 8);
    }

    /// <summary>Thin slanted rain streaks; far drops are fainter.</summary>
    private static void DrawRaindrop(ImDrawListPtr dl, Vector2 min, Vector2 size, Particle p, float t, float scale)
    {
        const float slant = 0.18f;
        var speed = 0.9f + p.A * 0.7f;
        var yNorm = Frac(p.Y + t * speed);
        var pos = new Vector2(min.X + (p.X * 1.25f - 0.2f) * size.X + yNorm * size.Y * slant, min.Y + yNorm * size.Y);
        var alpha = (0.12f + p.C * 0.28f) * (0.7f + p.D * 0.3f);
        var len = (14f + p.C * 22f) * scale;
        var dir = Vector2.Normalize(new Vector2(slant, 1f));
        dl.AddLine(pos - dir * len, pos, PCol(new Vector3(0.74f, 0.84f, 1.00f), alpha), p.C > 0.7f ? 1.5f : 1f);
    }

    /// <summary>Aether crystal shards rising and turning, flashing when a facet faces the camera.</summary>
    private void DrawCrystal(ImDrawListPtr dl, Vector2 min, Vector2 size, Particle p, float t, StageTheme theme, float scale)
    {
        var speed = 0.012f + p.A * 0.022f;
        var yNorm = 1f - Frac(p.Y + t * speed);
        var xNorm = Frac(p.X + MathF.Sin(t * (0.5f + p.B * 0.4f) + p.Phase) * 0.015f);
        var pos = new Vector2(min.X + xNorm * size.X, min.Y + yNorm * size.Y);
        var alpha = (0.45f + p.D * 0.4f) * Math.Min(1f, MathF.Sin(yNorm * MathF.PI) * 2f);
        if (alpha <= 0.02f) return;

        var col = theme switch
        {
            StageTheme.VoidAbyss => new Vector3(0.80f, 0.55f, 1.00f),
            StageTheme.InfernoEmber => new Vector3(1.00f, 0.65f, 0.35f),
            StageTheme.IshgardFrost => new Vector3(0.75f, 0.92f, 1.00f),
            _ => new Vector3(0.55f, 0.88f, 1.00f),
        };
        var turn = MathF.Abs(MathF.Cos(t * (0.7f + p.C * 1.2f) + p.Phase)); // spinning around its long axis
        var flash = MathF.Pow(turn, 8f);
        var h = (4f + p.C * 6f) * scale;
        var w = h * 0.5f * (0.15f + 0.85f * turn);
        var (sn, cs) = MathF.SinCos(MathF.Sin(t * 0.4f + p.Phase) * 0.35f);

        var top = pos + Rot(new Vector2(0f, -h), cs, sn);
        var right = pos + Rot(new Vector2(w, -h * 0.15f), cs, sn);
        var bottom = pos + Rot(new Vector2(0f, h * 0.7f), cs, sn);
        var left = pos + Rot(new Vector2(-w, -h * 0.15f), cs, sn);

        dl.AddCircleFilled(pos, h * 1.4f, PCol(col, alpha * (0.06f + 0.16f * flash)), 16);
        _poly[0] = top; _poly[1] = bottom; _poly[2] = left;
        dl.AddConvexPolyFilled(ref _poly[0], 3, PCol(col * 0.75f, alpha * 0.6f));
        _poly[0] = top; _poly[1] = right; _poly[2] = bottom;
        dl.AddConvexPolyFilled(ref _poly[0], 3, PCol(Vector3.Lerp(col, Vector3.One, 0.4f), alpha * 0.7f));
        _poly[0] = top; _poly[1] = right; _poly[2] = bottom; _poly[3] = left;
        dl.AddPolyline(ref _poly[0], 4, PCol(Vector3.Lerp(col, Vector3.One, 0.6f), alpha * 0.8f), ImDrawFlags.Closed, 1f);
        if (flash > 0.3f)
        {
            var len = h * 1.6f * flash;
            var fc = PCol(Vector3.One, alpha * flash);
            dl.AddLine(pos - new Vector2(len, 0f), pos + new Vector2(len, 0f), fc, 1f);
            dl.AddLine(pos - new Vector2(0f, len), pos + new Vector2(0f, len), fc, 1f);
        }
    }

    private static readonly Vector3[] LeafColors =
    [
        new(0.85f, 0.45f, 0.15f),
        new(0.90f, 0.66f, 0.20f),
        new(0.70f, 0.25f, 0.12f),
        new(0.62f, 0.55f, 0.20f),
    ];

    /// <summary>Autumn leaves falling in a zig-zag, rocking from side to side.</summary>
    private void DrawLeaf(ImDrawListPtr dl, Vector2 min, Vector2 size, Particle p, float t, float scale)
    {
        var speed = 0.022f + p.A * 0.02f;
        var yNorm = Frac(p.Y + t * speed);
        var sway = MathF.Sin(t * (0.9f + p.B * 0.6f) + p.Phase);
        var xNorm = Frac(p.X + sway * 0.035f + t * 0.006f);
        var pos = new Vector2(min.X + xNorm * size.X, min.Y + yNorm * size.Y);
        var alpha = (0.6f + p.A * 0.35f) * Math.Min(1f, MathF.Sin(yNorm * MathF.PI) * 3f);
        if (alpha <= 0.02f) return;

        var r = (5f + p.C * 4f) * scale;
        var flip = 0.3f + 0.7f * MathF.Abs(MathF.Cos(t * (0.7f + p.C) + p.Phase));
        var (sn, cs) = MathF.SinCos(sway * 0.9f + p.Phase + (p.C - 0.5f) * 0.6f);
        var len = r * 1.4f;
        var half = r * 0.55f * flip;
        const int side = 7;
        for (var k = 0; k < side; k++) // upper edge, tip to tip
        {
            var u = -1f + 2f * k / (side - 1);
            _poly[k] = pos + Rot(new Vector2(u * len, -half * (1f - u * u)), cs, sn);
        }
        for (var k = 1; k < side - 1; k++) // lower edge, back
        {
            var u = 1f - 2f * k / (side - 1);
            _poly[side - 1 + k] = pos + Rot(new Vector2(u * len, half * (1f - u * u)), cs, sn);
        }
        var col = LeafColors[(int)(p.D * LeafColors.Length) % LeafColors.Length];
        dl.AddConvexPolyFilled(ref _poly[0], side * 2 - 2, PCol(col * (0.75f + 0.25f * flip), alpha));
        dl.AddLine(pos + Rot(new Vector2(-len, 0f), cs, sn), pos + Rot(new Vector2(len * 1.2f, 0f), cs, sn), PCol(col * 0.55f, alpha * 0.8f), 1f);
    }
}
