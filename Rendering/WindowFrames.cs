using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Gearlight.Rendering;

/// <summary>
/// Decorative window frames (background gallery → frame gallery corner button). Everything is drawn with the draw list
/// at any size — the same code draws the full window and the gallery thumbnails (small <c>s</c>). Glows use
/// <see cref="StageBackdropRenderer.AddSoftGlowRound"/> (continuous gradients, alpha pulses only); animated bits are
/// pure functions of time.
/// </summary>
public static class WindowFrames
{
    private static uint C(Vector4 v) => ImGui.ColorConvertFloat4ToU32(v);
    private static uint C(Vector3 v, float a) => ImGui.ColorConvertFloat4ToU32(new Vector4(v, a));

    /// <summary>Grand Company colours (primary, secondary) for GC 1 Maelstrom, 2 Twin Adder, 3 Immortal Flames.</summary>
    public static (Vector3 A, Vector3 B) GrandCompanyColors(int gc) => gc switch
    {
        1 => (new Vector3(0.86f, 0.20f, 0.17f), new Vector3(0.95f, 0.80f, 0.50f)),
        2 => (new Vector3(0.98f, 0.82f, 0.26f), new Vector3(0.30f, 0.62f, 0.32f)),
        _ => (new Vector3(0.96f, 0.68f, 0.24f), new Vector3(0.62f, 0.14f, 0.10f)),
    };

    /// <summary>Draws a frame inside [min, max] (rounded by <paramref name="radius"/>); <paramref name="s"/> = UI scale.</summary>
    public static void Draw(ImDrawListPtr dl, Vector2 min, Vector2 max, float radius, float s, WindowFrameStyle style, Vector3 jobColor, float alpha = 1f, bool pastEdges = false)
    {
        if (alpha <= 0.01f) return;
        var t = (float)ImGui.GetTime();
        switch (style)
        {
            case WindowFrameStyle.Ornate: Ornate(dl, min, max, radius, s, new Vector3(0.95f, 0.80f, 0.45f), alpha); break;
            case WindowFrameStyle.Crystal: Crystal(dl, min, max, radius, s, t, alpha); break;
            case WindowFrameStyle.JobColor: JobColor(dl, min, max, radius, s, jobColor, alpha); break;
            case WindowFrameStyle.Ember: Ember(dl, min, max, radius, s, t, alpha); break;
            case WindowFrameStyle.Frost: Frost(dl, min, max, radius, s, t, alpha, pastEdges); break;
            case WindowFrameStyle.GcMaelstrom: GrandCompany(dl, min, max, radius, s, 1, alpha); break;
            case WindowFrameStyle.GcTwinAdder: GrandCompany(dl, min, max, radius, s, 2, alpha); break;
            case WindowFrameStyle.GcImmortalFlames: GrandCompany(dl, min, max, radius, s, 3, alpha); break;
            case WindowFrameStyle.Master: Master(dl, min, max, radius, s, t, alpha); break;
            case WindowFrameStyle.Classic:
                dl.AddRect(min, max, C(new Vector4(0.92f, 0.80f, 0.44f, 0.42f * alpha)), radius, ImDrawFlags.None, MathF.Max(1f, s));
                break;
            // Minimal: nothing at all
        }
    }

    // ---------- styles ----------

    private static void Ornate(ImDrawListPtr dl, Vector2 min, Vector2 max, float r, float s, Vector3 gold, float a)
    {
        StageBackdropRenderer.AddSoftGlowRound(dl, min, max, r, 22f * s, new Vector4(gold, 0.10f * a), inward: true);
        dl.AddRect(min, max, C(gold, 0.85f * a), r, ImDrawFlags.None, MathF.Max(1f, 1.4f * s));
        var inset = MathF.Round(5f * s);
        CornerBrackets(dl, min, max, r, s, gold, a, 6f, 38f, curls: true);
        EdgeCrest(dl, new Vector2((min.X + max.X) * 0.5f, min.Y + inset), s, gold, a, down: true);
        EdgeCrest(dl, new Vector2((min.X + max.X) * 0.5f, max.Y - inset), s, gold, a, down: false);
    }

    private static void Crystal(ImDrawListPtr dl, Vector2 min, Vector2 max, float r, float s, float t, float a)
    {
        var ice = new Vector3(0.70f, 0.90f, 1f);
        StageBackdropRenderer.AddSoftGlowRound(dl, min, max, r, 26f * s, new Vector4(ice, 0.16f * a), inward: true);
        dl.AddRect(min, max, C(ice, 0.75f * a), r, ImDrawFlags.None, MathF.Max(1f, 1.4f * s));
        // two lights travelling around the edge
        for (var k = 0; k < 2; k++)
        {
            // runs just inside the border (inset path, same rounding): its halo stays inside the window's rounded
            // corners instead of being cut square by the window's clip rect
            var lin = MathF.Max(1f, 2.5f * s);
            var p = PerimeterPoint(min + new Vector2(lin), max - new Vector2(lin), MathF.Max(0f, r - lin), (t * 0.045f + k * 0.5f) % 1f);
            StageBackdropRenderer.AddSoftGlowRound(dl, p - new Vector2(1f), p + new Vector2(1f), 1f, 13f * s, new Vector4(0.85f, 0.97f, 1f, 0.55f * a));
            dl.AddCircleFilled(p, MathF.Max(1.2f, 1.8f * s), C(Vector3.One, 0.9f * a), 12);
        }
    }

    private static void JobColor(ImDrawListPtr dl, Vector2 min, Vector2 max, float r, float s, Vector3 col, float a)
    {
        StageBackdropRenderer.AddSoftGlowRound(dl, min, max, r, 30f * s, new Vector4(col, 0.22f * a), inward: true);
        dl.AddRect(min, max, C(col, 0.90f * a), r, ImDrawFlags.None, MathF.Max(1f, 1.6f * s));
        CornerBrackets(dl, min, max, r, s, Vector3.Lerp(col, Vector3.One, 0.35f), a, 6f, 30f, curls: false);
    }

    private static void Ember(ImDrawListPtr dl, Vector2 min, Vector2 max, float r, float s, float t, float a)
    {
        var fire = new Vector3(1f, 0.48f, 0.14f);
        var flicker = 0.75f + 0.15f * MathF.Sin(t * 5.3f) + 0.10f * MathF.Sin(t * 11.7f + 1.3f);
        // the burnt edges themselves are a texture (FrameEffectTextures); here only the heat and the sparks
        if (WindowShape.Active == null) // a shaped (burnt) window has no rounded edge to glow along
            StageBackdropRenderer.AddSoftGlowRound(dl, min, max, r, 28f * s, new Vector4(fire, 0.12f * flicker * a), inward: true);
        // sparks drifting up from the bottom edge (pure functions of time)
        var w = max.X - min.X;
        for (var i = 0; i < 18; i++)
        {
            var seed = i * 12.9898f;
            var life = 2.2f + 1.4f * Frac(MathF.Sin(seed) * 437.5f);
            var ph = Frac(t / life + Frac(MathF.Sin(seed * 1.7f) * 913.1f));
            var x = min.X + w * Frac(MathF.Sin(seed * 3.1f) * 241.7f) + MathF.Sin(t * 2f + i) * 6f * s;
            var y = max.Y - 3f * s - ph * 34f * s;
            var fade = MathF.Sin(ph * MathF.PI);
            dl.AddCircleFilled(new Vector2(x, y), MathF.Max(1f, 1.4f * s), C(new Vector3(1f, 0.72f, 0.30f), 0.75f * fade * a), 8);
        }
    }

    private static void Frost(ImDrawListPtr dl, Vector2 min, Vector2 max, float r, float s, float t, float a, bool pastEdges)
    {
        // cold air, snow piled on top, icicles below and glints
        var frost = new Vector3(0.82f, 0.93f, 1f);
        var ice = new Vector3(0.62f, 0.84f, 1f);
        // cold air: a wide faint halo plus a tight frosted rim hugging the border
        StageBackdropRenderer.AddSoftGlowRound(dl, min, max, r, 34f * s, new Vector4(ice, 0.13f * a), inward: true);
        StageBackdropRenderer.AddSoftGlowRound(dl, min, max, r, 7f * s, new Vector4(frost, 0.20f * a), inward: true);
        var h = (max.Y - min.Y) * 0.18f;
        var clear = C(frost, 0f);
        var mist = C(frost, 0.07f * a);
        StageBackdropRenderer.AddGradientRectRoundSafe(dl, min, new Vector2(max.X, min.Y + h), mist, mist, clear, clear, min, max);

        // a glossy ice rim, snow piled on the top edge (hanging past it) and icicles under the bottom edge
        if (pastEdges) dl.PushClipRect(min - new Vector2(80f * s), max + new Vector2(80f * s), false);
        IceBand(dl, min, max, r, s, a);
        IceLedge(dl, min, max, s, t, a);
        SnowCap(dl, min, max, s, t, a);
        if (pastEdges) dl.PopClipRect();

        // glints: brief four-point sparkles here and there along the border
        var lin = 3f * s;
        for (var g = 0; g < 9; g++)
        {
            var f = Frac(0.07f + g * 0.1137f + MathF.Sin(g * 3.7f) * 0.03f);
            var flash = MathF.Pow(MathF.Max(0f, MathF.Sin(t * (0.9f + 0.17f * g) + g * 2.4f)), 12f);
            if (flash < 0.02f) continue;
            var p = PerimeterPoint(min + new Vector2(lin), max - new Vector2(lin), MathF.Max(0f, r - lin), f);
            p = new Vector2(MathF.Round(p.X) + 0.5f, MathF.Round(p.Y) + 0.5f);
            StageBackdropRenderer.AddSoftGlowRound(dl, p - new Vector2(1f), p + new Vector2(1f), 1f, 6f * s, new Vector4(frost, 0.5f * flash * a));
            var arm = (2f + 3.5f * flash) * s;
            dl.AddLine(p - new Vector2(arm, 0f), p + new Vector2(arm, 0f), C(Vector3.One, 0.9f * flash * a), 1f);
            dl.AddLine(p - new Vector2(0f, arm), p + new Vector2(0f, arm), C(Vector3.One, 0.9f * flash * a), 1f);
        }
    }

    private static void GrandCompany(ImDrawListPtr dl, Vector2 min, Vector2 max, float r, float s, int gc, float a)
    {
        var (pa, pb) = GrandCompanyColors(gc);
        StageBackdropRenderer.AddSoftGlowRound(dl, min, max, r, 28f * s, new Vector4(pa, 0.18f * a), inward: true);
        dl.AddRect(min, max, C(pa, 0.92f * a), r, ImDrawFlags.None, MathF.Max(1f, 2f * s));
        CornerBrackets(dl, min, max, r, s, pb, a, 7f, 34f, curls: false);
    }

    private static void Master(ImDrawListPtr dl, Vector2 min, Vector2 max, float r, float s, float t, float a)
    {
        var gold = new Vector3(1f, 0.86f, 0.52f);
        StageBackdropRenderer.AddSoftGlowRound(dl, min, max, r, 30f * s, new Vector4(gold, 0.16f * a), inward: true);
        dl.AddRect(min, max, C(gold, 0.95f * a), r, ImDrawFlags.None, MathF.Max(1f, 2f * s));
        var inset = MathF.Round(4f * s);
        CornerBrackets(dl, min, max, r, s, gold, a, 6f, 44f, curls: false);
        // shimmer running along the top edge
        // (only along the straight part, fading at its ends: over the rounded corners it got cut square)
        var ph = t * 0.12f % 1f;
        var x0 = min.X + r + 40f * s;
        var x1 = max.X - r - 40f * s;
        if (x1 > x0)
        {
            var x = x0 + (x1 - x0) * ph;
            var edgeFade = MathF.Sin(ph * MathF.PI);
            StageBackdropRenderer.AddSoftGlowRound(dl, new Vector2(x - 30f * s, min.Y + 2f * s), new Vector2(x + 30f * s, min.Y + 3f * s), 0.5f, 8f * s, new Vector4(1f, 0.95f, 0.8f, 0.35f * edgeFade * a));
        }
        // star crest at the top
        // fully inside the window (centred on the edge, the window clipped its top point)
        var c = new Vector2((min.X + max.X) * 0.5f, MathF.Round(min.Y + inset + 9f * s));
        StageBackdropRenderer.AddSoftGlowRound(dl, c - new Vector2(1f), c + new Vector2(1f), 1f, 18f * s, new Vector4(gold, 0.35f * a));
        Star(dl, c, 7f * s, C(gold, a));
        dl.AddLine(c - new Vector2(16f * s, 0f), c - new Vector2(60f * s, 0f), C(gold, 0.7f * a), MathF.Max(1f, 1.2f * s));
        dl.AddLine(c + new Vector2(16f * s, 0f), c + new Vector2(60f * s, 0f), C(gold, 0.7f * a), MathF.Max(1f, 1.2f * s));
    }

    // ---------- snow & ice (Frost) ----------

    private static readonly Vector3 SnowTop = new(0.99f, 1f, 1f);
    private static readonly Vector3 SnowMid = new(0.90f, 0.96f, 1f);
    private static readonly Vector3 SnowLow = new(0.64f, 0.83f, 1f);
    private static readonly Vector3 IceLight = new(0.80f, 0.93f, 1f);
    private static readonly Vector3 IceMid = new(0.48f, 0.76f, 0.98f);
    private static readonly Vector3 IceDeep = new(0.28f, 0.55f, 0.90f);
    private static readonly Vector3 IceLine = new(0.16f, 0.38f, 0.74f);

    /// <summary>Deterministic 0..1 per (index, seed): every lump, drip and icicle gets its own size and shape.</summary>
    private static float Rnd(int i, int seed)
    {
        var v = (uint)(i * 374761393 + seed * 668265263);
        v = (v ^ (v >> 13)) * 1274126177u;
        v ^= v >> 16;
        return (v & 0xFFFFFF) / 16777216f;
    }

    /// <summary>Smooth bumpy profile in 0..1 along an edge (sum of sines; positions in UI-scaled px).</summary>
    private static float Bumps(float x, float s, float seed)
        => 0.5f + 0.25f * MathF.Sin(x / s * 0.047f + seed) + 0.15f * MathF.Sin(x / s * 0.113f + seed * 2.3f) + 0.10f * MathF.Sin(x / s * 0.27f + seed * 4.1f);

    /// <summary>A thick glossy band of ice along the window edge (half outside), outlined, with a highlight.</summary>
    private static void IceBand(ImDrawListPtr dl, Vector2 min, Vector2 max, float r, float s, float a)
    {
        var th = MathF.Max(2f, 6f * s);
        var h = th * 0.5f;
        dl.AddRect(min, max, C(IceMid, 0.96f * a), r, ImDrawFlags.None, th);
        dl.AddRect(min - new Vector2(h), max + new Vector2(h), C(IceLine, 0.95f * a), r + h, ImDrawFlags.None, MathF.Max(1f, 1.3f * s));
        dl.AddRect(min + new Vector2(h), max - new Vector2(h), C(IceDeep, 0.85f * a), MathF.Max(0f, r - h), ImDrawFlags.None, MathF.Max(1f, 1.1f * s));
        // gloss along the outer side of the left edge and the bottom (the top is under the snow)
        var gl = C(IceLight, 0.85f * a);
        var gw = MathF.Max(1f, 1.6f * s);
        dl.AddLine(new Vector2(min.X - h * 0.3f, min.Y + r + 30f * s), new Vector2(min.X - h * 0.3f, min.Y + (max.Y - min.Y) * 0.42f), gl, gw);
        dl.AddLine(new Vector2(min.X + r + 20f * s, max.Y + h * 0.3f), new Vector2(min.X + (max.X - min.X) * 0.30f, max.Y + h * 0.3f), gl, gw);
        dl.AddLine(new Vector2(max.X + h * 0.3f, min.Y + (max.Y - min.Y) * 0.55f), new Vector2(max.X + h * 0.3f, max.Y - r - 40f * s), C(IceLight, 0.55f * a), gw);
    }

    /// <summary>
    /// One icicle hanging from <paramref name="root"/>: a tapering body (optionally bent, optionally ending in a
    /// drop), light at the root and deeper blue at the tip, outlined, with a shine down its left side.
    /// </summary>
    private static void Icicle(ImDrawListPtr dl, Vector2 root, float len, float hw, float bend, bool bulb, float s, float a,
        Vector3? rootCol = null, Vector3? tipCol = null)
    {
        var colA = rootCol ?? IceLight;
        var colB = tipCol ?? IceDeep;
        const int segs = 9;
        Span<Vector2> left = stackalloc Vector2[segs + 1];
        Span<Vector2> right = stackalloc Vector2[segs + 1];
        var bulbR = bulb ? MathF.Max(hw * 0.55f, 1.6f * s) : 0f;
        for (var i = 0; i <= segs; i++)
        {
            var t = i / (float)segs;
            var cx = root.X + bend * len * 0.22f * t * t;
            var y = root.Y + t * len;
            // full and rounded, flaring at the root so it melts into the ice above
            var w = hw * MathF.Sqrt(1f - t) * (1f - 0.25f * t) + hw * 0.7f * MathF.Pow(1f - t, 8f);
            if (bulb) w = MathF.Max(w, bulbR * MathF.Sqrt(MathF.Max(0f, 1f - MathF.Pow((t - 0.86f) / 0.14f, 2f))));
            left[i] = new Vector2(cx - w, y);
            right[i] = new Vector2(cx + w, y);
        }
        var uv = ImGui.GetFontTexUvWhitePixel();
        dl.PrimReserve(segs * 6, segs * 6);
        for (var i = 0; i < segs; i++)
        {
            var c0 = C(Vector3.Lerp(colA, colB, MathF.Pow(i / (float)segs, 0.8f)), (rootCol != null ? 1f : 0.95f) * a);
            var c1 = C(Vector3.Lerp(colA, colB, MathF.Pow((i + 1) / (float)segs, 0.8f)), (rootCol != null ? 1f : 0.95f) * a);
            dl.PrimVtx(left[i], uv, c0); dl.PrimVtx(right[i], uv, c0); dl.PrimVtx(right[i + 1], uv, c1);
            dl.PrimVtx(left[i], uv, c0); dl.PrimVtx(right[i + 1], uv, c1); dl.PrimVtx(left[i + 1], uv, c1);
        }
        // outline: down the left side, back up the right
        Span<Vector2> outline = stackalloc Vector2[(segs + 1) * 2];
        for (var i = 0; i <= segs; i++) outline[i] = left[i];
        for (var i = 0; i <= segs; i++) outline[segs + 1 + i] = right[segs - i];
        dl.AddPolyline(ref outline[1], outline.Length - 2, C(IceLine, 0.95f * a), ImDrawFlags.None, MathF.Max(1f, 1.3f * s));
        // shine
        var sh = C(Vector3.One, 0.85f * a);
        var p0 = Vector2.Lerp(left[1], right[1], 0.3f);
        var p1 = Vector2.Lerp(left[(int)(segs * 0.6f)], right[(int)(segs * 0.6f)], 0.3f);
        dl.AddLine(p0, p1, sh, MathF.Max(1f, 1.3f * s));
        if (bulb)
        {
            var tipC = Vector2.Lerp(left[segs - 1], right[segs - 1], 0.3f);
            dl.AddCircleFilled(tipC, MathF.Max(0.8f, bulbR * 0.3f), sh, 8);
        }
    }

    /// <summary>
    /// Cartoon snow piled on the top edge: round lumps of different sizes standing above the window, wrapping over
    /// both corners, its underside just inside with drips of different shapes; white on
    /// top shading to pale blue, outlined, with glossy highlights on the lumps.
    /// </summary>
    private static void SnowCap(ImDrawListPtr dl, Vector2 min, Vector2 max, float s, float t, float a)
    {
        var x0 = min.X - 7f * s;
        var x1 = max.X + 7f * s;
        var w = max.X - min.X;
        // lumps: round bumps along the top
        var lumps = new List<(float X, float W, float H)>();
        var li = 0;
        for (var x = x0 + 10f * s; x < x1 - 10f * s; li++)
        {
            var lw = (34f + 70f * Rnd(li, 11)) * s;
            lumps.Add((x + lw * 0.5f, lw * 0.62f, (7f + 11f * Rnd(li, 12)) * s));
            x += lw * (0.55f + 0.3f * Rnd(li, 13));
        }
        // drips on the underside: few, all different, none near the close button
        var drips = new List<(float X, float W, float L, bool Bulb)>();
        var di = 0;
        for (var x = 50f * s + 60f * s * Rnd(0, 21); x < w - 110f * s; di++)
        {
            var big = Rnd(di, 22) < 0.35f;
            drips.Add((min.X + x, (big ? 6f + 4f * Rnd(di, 23) : 3.5f + 3f * Rnd(di, 23)) * s,
                (big ? 14f + 16f * Rnd(di, 24) : 5f + 9f * Rnd(di, 24)) * s, Rnd(di, 25) < 0.45f));
            x += (70f + 150f * Rnd(di, 26)) * s;
        }

        var step = MathF.Max(1f, 2f * s);
        var n = (int)((x1 - x0) / step) + 1;
        var top = new Vector2[n];
        var bot = new Vector2[n];
        for (var i = 0; i < n; i++)
        {
            var x = MathF.Min(x0 + i * step, x1);
            // top: the highest lump over this column
            var bump = 4f * s;
            foreach (var l in lumps)
            {
                var u = (x - l.X) / l.W;
                if (MathF.Abs(u) < 1f) bump = MathF.Max(bump, l.H * MathF.Sqrt(1f - u * u));
            }
            // ends: the pile rounds over the corner and hangs down the side a little
            var end = MathF.Min(x - x0, x1 - x);
            var endR = 16f * s;
            var e = end >= endR ? 1f : MathF.Sqrt(MathF.Max(0f, 1f - MathF.Pow(1f - end / endR, 2f)));
            var yt = min.Y - 2f * s - (bump + 4f * s) * e + (1f - e) * 10f * s;
            var hang = end < 26f * s ? MathF.Pow(1f - end / (26f * s), 1.6f) * 16f * s : 0f;
            var yb = min.Y + (4f + 2.5f * Rnd((int)(x / (9f * s)), 31)) * s * 0.6f + 2f * s + hang;
            foreach (var d in drips)
            {
                var u = (x - d.X) / d.W;
                if (MathF.Abs(u) < 1f) yb += d.L * MathF.Pow(1f - u * u, 0.6f);
            }
            // the very end closes round: the underside curls up to meet the top
            var close = MathF.Sqrt(Math.Clamp(end / (7f * s), 0f, 1f));
            yb = yt + (MathF.Max(yb, yt + 2f * s) - yt) * close;
            top[i] = new Vector2(x, yt);
            bot[i] = new Vector2(x, yb);
        }
        // smooth the underside so the per-column jitter reads as soft snow, not noise
        for (var pass = 0; pass < 2; pass++)
            for (var i = 1; i + 1 < n; i++)
                bot[i].Y = (bot[i - 1].Y + bot[i].Y * 2f + bot[i + 1].Y) * 0.25f;

        // shadow on the window under the snow
        for (var i = 0; i + 1 < n; i++)
            dl.AddLine(bot[i] + new Vector2(0f, 3f * s), bot[i + 1] + new Vector2(0f, 3f * s), C(new Vector3(0.04f, 0.12f, 0.28f), 0.25f * a), 5f * s);

        // body: per column, white top → pale middle → blue underside
        var uv = ImGui.GetFontTexUvWhitePixel();
        uint cT = C(SnowTop, a), cM = C(SnowMid, a), cB = C(SnowLow, a);
        dl.PrimReserve((n - 1) * 12, (n - 1) * 12);
        for (var i = 0; i + 1 < n; i++)
        {
            Vector2 a0 = top[i], a1 = top[i + 1], b0 = bot[i], b1 = bot[i + 1];
            var m0 = Vector2.Lerp(a0, b0, 0.55f);
            var m1 = Vector2.Lerp(a1, b1, 0.55f);
            dl.PrimVtx(a0, uv, cT); dl.PrimVtx(a1, uv, cT); dl.PrimVtx(m1, uv, cM);
            dl.PrimVtx(a0, uv, cT); dl.PrimVtx(m1, uv, cM); dl.PrimVtx(m0, uv, cM);
            dl.PrimVtx(m0, uv, cM); dl.PrimVtx(m1, uv, cM); dl.PrimVtx(b1, uv, cB);
            dl.PrimVtx(m0, uv, cM); dl.PrimVtx(b1, uv, cB); dl.PrimVtx(b0, uv, cB);
        }
        // drops at the end of some drips
        foreach (var d in drips)
        {
            if (!d.Bulb) continue;
            var i = Math.Clamp((int)((d.X - x0) / step), 0, n - 1);
            var tip = bot[i];
            var br = MathF.Max(1.5f, d.W * 0.5f);
            dl.AddCircleFilled(tip + new Vector2(0f, br * 0.3f), br, cB, 16);
            dl.AddCircle(tip + new Vector2(0f, br * 0.3f), br, C(IceLine, 0.9f * a), 16, MathF.Max(1f, 1.2f * s));
            dl.AddCircleFilled(tip + new Vector2(-br * 0.35f, -br * 0.1f), MathF.Max(0.8f, br * 0.28f), C(Vector3.One, 0.9f * a), 8);
        }

        // outline
        var th = MathF.Max(1f, 1.4f * s);
        dl.AddPolyline(ref top[0], n, C(new Vector3(0.50f, 0.72f, 0.94f), a), ImDrawFlags.None, th);
        dl.AddPolyline(ref bot[0], n, C(IceLine, 0.95f * a), ImDrawFlags.None, th);

        // gloss: a curved stroke on the upper-left of the bigger lumps
        var hl = C(Vector3.One, 0.95f * a);
        for (var k = 0; k < lumps.Count; k++)
        {
            var l = lumps[k];
            if (l.H < 10f * s || l.X > max.X - 40f * s) continue;
            dl.PathClear();
            for (var j = 0; j <= 6; j++)
            {
                var u = -0.75f + j * 0.08f;
                var x = l.X + u * l.W;
                dl.PathLineTo(new Vector2(x, min.Y - 2f * s - (l.H * MathF.Sqrt(1f - u * u) + 4f * s) + 3.2f * s));
            }
            dl.PathStroke(hl, ImDrawFlags.None, MathF.Max(1f, 2f * s));
            dl.AddCircleFilled(new Vector2(l.X + l.W * 0.05f, min.Y - 2f * s - l.H - 0.5f * s), MathF.Max(0.8f, 1.2f * s), hl, 8);
        }
        // a glint now and then on a drip
        for (var k = 0; k < drips.Count; k++)
        {
            var glint = MathF.Pow(MathF.Max(0f, MathF.Sin(t * 0.7f + k * 1.9f)), 16f);
            if (glint < 0.05f) continue;
            var i = Math.Clamp((int)((drips[k].X - x0) / step), 0, n - 1);
            var p = bot[i] - new Vector2(0f, 3f * s);
            StageBackdropRenderer.AddSoftGlowRound(dl, p - new Vector2(1f), p + new Vector2(1f), 1f, 5f * s, new Vector4(1f, 1f, 1f, 0.6f * glint * a));
        }
    }

    /// <summary>
    /// A melting ice lip under the bottom edge (wavy, past the window) with a few groups of full, rounded icicles
    /// growing out of it (some bent, some ending in a drop); a drop falls from a tip now and then.
    /// </summary>
    private static void IceLedge(ImDrawListPtr dl, Vector2 min, Vector2 max, float s, float t, float a)
    {
        var w = max.X - min.X;
        // icicle spots first: the lip bulges down a little around each group
        var groups = new List<(float X, float Hw, float Len, float Bend, bool Bulb, int Id)>();
        var idx = 0;
        for (var x = 40f * s + 60f * s * Rnd(1, 41); x < w - 40f * s; idx++)
        {
            var feature = Rnd(idx, 42) < 0.4f;
            var cluster = 1 + (int)(Rnd(idx, 43) * 2.6f);
            var cx = min.X + x;
            for (var c = 0; c < cluster; c++)
            {
                var j = idx * 7 + c;
                var main = c == 0 || (c == 1 && cluster == 3);
                var len = (feature && main ? 24f + 20f * Rnd(j, 44) : 9f + 12f * Rnd(j, 44)) * s;
                var hw = (feature && main ? 7f + 3f * Rnd(j, 45) : 4.5f + 2.5f * Rnd(j, 45)) * s;
                groups.Add((cx, hw, len, (Rnd(j, 46) - 0.5f) * 0.9f, Rnd(j, 47) < 0.35f, j));
                cx += hw * 1.7f + 1.5f * s;
            }
            x = cx - min.X + (90f + 160f * Rnd(idx, 51)) * s;
        }

        // the lip: wavy underside, deeper where icicles hang
        var x0 = min.X + 6f * s;
        var x1 = max.X - 6f * s;
        var step = MathF.Max(1f, 2f * s);
        var n = (int)((x1 - x0) / step) + 1;
        var top = new Vector2[n];
        var bot = new Vector2[n];
        for (var i = 0; i < n; i++)
        {
            var x = MathF.Min(x0 + i * step, x1);
            var d = 3f * s + 2.5f * s * Bumps(x - min.X, s, 2.9f);
            foreach (var g in groups)
            {
                var u = (x - g.X) / (g.Hw * 2.2f);
                if (MathF.Abs(u) < 1f) d = MathF.Max(d, 3f * s + 3f * s * (1f - u * u));
            }
            var end = MathF.Min(x - x0, x1 - x) / (14f * s);
            if (end < 1f) d *= MathF.Sqrt(end);
            top[i] = new Vector2(x, max.Y - 1f * s);
            bot[i] = new Vector2(x, max.Y + d);
        }
        var uv = ImGui.GetFontTexUvWhitePixel();
        uint cT = C(IceLight, 0.95f * a), cB = C(IceMid, 0.95f * a);
        dl.PrimReserve((n - 1) * 6, (n - 1) * 6);
        for (var i = 0; i + 1 < n; i++)
        {
            dl.PrimVtx(top[i], uv, cT); dl.PrimVtx(top[i + 1], uv, cT); dl.PrimVtx(bot[i + 1], uv, cB);
            dl.PrimVtx(top[i], uv, cT); dl.PrimVtx(bot[i + 1], uv, cB); dl.PrimVtx(bot[i], uv, cB);
        }

        // icicles out of the lip (their root sits inside it, so they read as one piece of ice)
        foreach (var g in groups)
        {
            var i = Math.Clamp((int)((g.X - x0) / step), 0, n - 1);
            var root = new Vector2(g.X, bot[i].Y - 2.5f * s);
            Icicle(dl, root, g.Len, g.Hw, g.Bend, g.Bulb, s, a, IceMid, IceDeep);
            var period = 4f + 6f * Rnd(g.Id, 48);
            var ph = Frac(t / period + Rnd(g.Id, 49));
            if (ph < 0.12f)
            {
                var fall = ph / 0.12f;
                var dp = new Vector2(g.X + g.Bend * g.Len * 0.22f, root.Y + g.Len + 2f * s + fall * fall * 30f * s);
                dl.AddCircleFilled(dp, MathF.Max(1f, 1.6f * s), C(IceLight, (1f - fall) * 0.9f * a), 8);
            }
        }
        // the lip's outline goes last, so it runs over the icicle roots and only their sides stay outlined
        dl.AddPolyline(ref bot[0], n, C(IceLine, 0.95f * a), ImDrawFlags.None, MathF.Max(1f, 1.3f * s));
        // redraw each icicle body's top so the lip outline doesn't cut across it
        foreach (var g in groups)
        {
            var i = Math.Clamp((int)((g.X - x0) / step), 0, n - 1);
            var y = bot[i].Y;
            var hw = g.Hw * 0.85f;
            dl.AddRectFilledMultiColor(new Vector2(g.X - hw, y - 2.5f * s), new Vector2(g.X + hw, y + 2.5f * s),
                cB, cB, C(Vector3.Lerp(IceMid, IceDeep, 0.15f), 0.95f * a), C(Vector3.Lerp(IceMid, IceDeep, 0.15f), 0.95f * a));
        }
    }

    // ---------- pieces ----------

    private static IEnumerable<(Vector2 C, float Dx, float Dy)> Corners(Vector2 min, Vector2 max, float inset) =>
    [
        (new Vector2(min.X + inset, min.Y + inset), 1f, 1f), (new Vector2(max.X - inset, min.Y + inset), -1f, 1f),
        (new Vector2(min.X + inset, max.Y - inset), 1f, -1f), (new Vector2(max.X - inset, max.Y - inset), -1f, -1f),
    ];

    /// <summary>
    /// Corner brackets that follow the window's rounded corners: an arc around each corner running into a straight
    /// arm along both edges, inset from the edge (and, with <paramref name="curls"/>, a shorter second one inside it).
    /// </summary>
    private static void CornerBrackets(ImDrawListPtr dl, Vector2 min, Vector2 max, float r, float s, Vector3 col, float a, float inset, float arm, bool curls)
    {
        var th = MathF.Max(1f, 1.5f * s);
        CornerArcs(dl, min, max, r, MathF.Round(inset * s), arm * s, C(col, 0.9f * a), th);
        if (curls)
            CornerArcs(dl, min, max, r, MathF.Round(inset * s + 3f * s), arm * s * 0.55f, C(col, 0.45f * a), MathF.Max(1f, s));
    }

    private static void CornerArcs(ImDrawListPtr dl, Vector2 min, Vector2 max, float r, float inset, float arm, uint col, float th)
    {
        // the inset path keeps the window's rounding (an offset curve: radius shrinks by the inset)
        var rr = MathF.Max(0f, r - inset);
        foreach (var (c, dx, dy) in Corners(min, max, inset))
        {
            var center = c + new Vector2(dx * rr, dy * rr);
            var aV = MathF.Atan2(0f, -dx);
            var aH = MathF.Atan2(-dy, 0f);
            if (aH - aV > MathF.PI) aH -= MathF.Tau;
            else if (aV - aH > MathF.PI) aH += MathF.Tau;
            dl.PathClear();
            dl.PathLineTo(c + new Vector2(0f, dy * (rr + arm)));
            if (rr > 0.5f) dl.PathArcTo(center, rr, aV, aH, 10);
            else dl.PathLineTo(c);
            dl.PathLineTo(c + new Vector2(dx * (rr + arm), 0f));
            dl.PathStroke(col, ImDrawFlags.None, th);
        }
    }

    /// <summary>Diamond with short lines either side, centred on an edge.</summary>
    private static void EdgeCrest(ImDrawListPtr dl, Vector2 c, float s, Vector3 col, float a, bool down)
    {
        var c32 = C(col, 0.9f * a);
        var th = MathF.Max(1f, 1.2f * s);
        StageBackdropRenderer.DrawDiamondFilled(dl, c, MathF.Max(2.5f, 4f * s), c32);
        dl.AddLine(c - new Vector2(9f * s, 0f), c - new Vector2(42f * s, 0f), c32, th);
        dl.AddLine(c + new Vector2(9f * s, 0f), c + new Vector2(42f * s, 0f), c32, th);
        var dy = down ? 1f : -1f;
        StageBackdropRenderer.DrawDiamondFilled(dl, c + new Vector2(0f, 7f * s * dy), MathF.Max(1.5f, 1.8f * s), C(col, 0.6f * a));
    }

    private static void Snowflake(ImDrawListPtr dl, Vector2 c, float r, Vector3 col, float a, float s)
    {
        var c32 = C(col, 0.85f * a);
        var th = MathF.Max(1f, 1.1f * s);
        for (var i = 0; i < 6; i++)
        {
            var ang = i * MathF.PI / 3f;
            var d = new Vector2(MathF.Cos(ang), MathF.Sin(ang));
            dl.AddLine(c, c + d * r, c32, th);
            var m = c + d * r * 0.6f;
            var n1 = new Vector2(MathF.Cos(ang + 0.7f), MathF.Sin(ang + 0.7f));
            var n2 = new Vector2(MathF.Cos(ang - 0.7f), MathF.Sin(ang - 0.7f));
            dl.AddLine(m, m + n1 * r * 0.3f, c32, th);
            dl.AddLine(m, m + n2 * r * 0.3f, c32, th);
        }
    }

    private static void Star(ImDrawListPtr dl, Vector2 c, float r, uint col)
    {
        // 5 points as triangles around a filled pentagon
        Span<Vector2> outer = stackalloc Vector2[5];
        Span<Vector2> inner = stackalloc Vector2[5];
        for (var i = 0; i < 5; i++)
        {
            var ao = -MathF.PI / 2f + i * MathF.PI * 2f / 5f;
            var ai = ao + MathF.PI / 5f;
            outer[i] = c + new Vector2(MathF.Cos(ao), MathF.Sin(ao)) * r;
            inner[i] = c + new Vector2(MathF.Cos(ai), MathF.Sin(ai)) * r * 0.42f;
        }
        dl.AddConvexPolyFilled(ref inner[0], 5, col);
        for (var i = 0; i < 5; i++)
            dl.AddTriangleFilled(outer[i], inner[i], inner[(i + 4) % 5], col);
    }

    /// <summary>
    /// Point on the rounded rect's edge at fraction <paramref name="f"/> of its perimeter (clockwise from the top edge),
    /// following the corner arcs so a light running around it stays on the border.
    /// </summary>
    private static Vector2 PerimeterPoint(Vector2 min, Vector2 max, float r, float f)
    {
        r = MathF.Max(0f, MathF.Min(r, MathF.Min(max.X - min.X, max.Y - min.Y) * 0.5f));
        var sw = max.X - min.X - 2f * r;
        var sh = max.Y - min.Y - 2f * r;
        var arc = MathF.PI * 0.5f * r;
        var d = f * 2f * (sw + sh + 2f * arc);
        // top edge, top-right arc, right edge, bottom-right arc, bottom edge, bottom-left arc, left edge, top-left arc
        if (d < sw) return new Vector2(min.X + r + d, min.Y);
        d -= sw;
        if (d < arc) return Arc(new Vector2(max.X - r, min.Y + r), r, -MathF.PI * 0.5f + d / MathF.Max(r, 1e-3f));
        d -= arc;
        if (d < sh) return new Vector2(max.X, min.Y + r + d);
        d -= sh;
        if (d < arc) return Arc(new Vector2(max.X - r, max.Y - r), r, d / MathF.Max(r, 1e-3f));
        d -= arc;
        if (d < sw) return new Vector2(max.X - r - d, max.Y);
        d -= sw;
        if (d < arc) return Arc(new Vector2(min.X + r, max.Y - r), r, MathF.PI * 0.5f + d / MathF.Max(r, 1e-3f));
        d -= arc;
        if (d < sh) return new Vector2(min.X, max.Y - r - d);
        d -= sh;
        return Arc(new Vector2(min.X + r, min.Y + r), r, MathF.PI + MathF.Min(d, arc) / MathF.Max(r, 1e-3f));
    }

    private static Vector2 Arc(Vector2 c, float r, float ang) => c + new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * r;

    private static float Frac(float v) => v - MathF.Floor(v);
}
