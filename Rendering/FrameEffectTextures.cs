using System.Numerics;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;

namespace Gearlight.Rendering;

/// <summary>
/// Screen-edge effects for some window frames, painted per pixel into textures (off-thread, at the window's pixel
/// size; a small fixed size for gallery cards): <see cref="FrameEffect.Burn"/> = burnt-paper edges whose outline also
/// shapes the window (<see cref="WindowShape"/>). Each effect has a base layer and a glow layer (drawn with a
/// flickering alpha). Alpha is dithered: smooth translucent gradients band in 8 bits otherwise.
/// </summary>
public enum FrameEffect { Burn }

public sealed class FrameEffectTextures : IDisposable
{
    private sealed class Slot
    {
        public IDalamudTextureWrap? Base, Glow;
        public (int W, int H) Size;
        public Task<(int W, int H, byte[] Base, byte[] Glow, WindowShape.Polar? Shape)>? Build;
        public WindowShape.Polar? Shape;
        public DateTime RetryAfterUtc;
    }

    private const int ThumbW = 384, ThumbH = 240;
    private readonly ITextureProvider _textureProvider;
    private readonly Dictionary<(FrameEffect, bool), Slot> _slots = new();

    public FrameEffectTextures(ITextureProvider textureProvider) => _textureProvider = textureProvider;

    /// <summary>The effect's layers for a window of <paramref name="w"/>×<paramref name="h"/> px (thumb = gallery card); null while building.</summary>
    public (IDalamudTextureWrap Base, IDalamudTextureWrap Glow, WindowShape.Polar? Shape)? Get(FrameEffect effect, int w, int h, bool thumb)
    {
        if (thumb) { w = ThumbW; h = ThumbH; }
        w = Math.Clamp(w, 16, 8192);
        h = Math.Clamp(h, 16, 8192);
        if (!_slots.TryGetValue((effect, thumb), out var slot))
            _slots[(effect, thumb)] = slot = new Slot();

        if (slot.Build is { IsCompleted: true } done)
        {
            slot.Build = null;
            if (done.IsCompletedSuccessfully)
            {
                var (bw, bh, pb, pg, shape) = done.Result;
                IDalamudTextureWrap? b = null;
                IDalamudTextureWrap? g = null;
                try
                {
                    b = _textureProvider.CreateFromRaw(RawImageSpecification.Rgba32(bw, bh), pb, $"Gearlight_{effect}Base");
                    g = _textureProvider.CreateFromRaw(RawImageSpecification.Rgba32(bw, bh), pg, $"Gearlight_{effect}Glow");
                    slot.Base?.Dispose(); slot.Glow?.Dispose();
                    slot.Base = b; slot.Glow = g; slot.Size = (bw, bh); slot.Shape = shape;
                    slot.RetryAfterUtc = DateTime.MinValue;
                }
                catch
                {
                    b?.Dispose();
                    g?.Dispose();
                    slot.RetryAfterUtc = DateTime.UtcNow.AddSeconds(5);
                }
            }
            else
            {
                slot.RetryAfterUtc = DateTime.UtcNow.AddSeconds(5);
            }
        }

        var fits = slot.Base != null && Math.Abs(slot.Size.W - w) <= 2 && Math.Abs(slot.Size.H - h) <= 2;
        if (!fits && slot.Build == null && DateTime.UtcNow >= slot.RetryAfterUtc)
            slot.Build = Task.Run(() => BuildBurn(w, h));
        // a stale size still draws (stretched) until the new one is ready
        return slot.Base != null && slot.Glow != null ? (slot.Base, slot.Glow, slot.Shape) : null;
    }

    public void Dispose()
    {
        foreach (var s in _slots.Values) { s.Base?.Dispose(); s.Glow?.Dispose(); }
        _slots.Clear();
    }

    // ---------- burn ----------

    /// <summary>
    /// Burnt paper, along the edges only (the menus and corner buttons must stay on the panel): a ragged strip a few
    /// pixels deep is burnt away — that outline becomes the window's shape (<see cref="WindowShape"/>, the layers are
    /// clipped to it). Inward from the hole: a glowing line, a black char band, brown scorch, then the scene.
    /// <c>g</c> = how far past the burn line a pixel is (px, ≥ 0 = gone).
    /// </summary>
    private static (int, int, byte[], byte[], WindowShape.Polar?) BuildBurn(int w, int h)
    {
        var m = (float)Math.Min(w, h);
        var k = m / 1080f; // sizes below are for a ~1080 px tall window
        float DEdge(float x, float y) => MathF.Min(MathF.Min(x, w - 1 - x), MathF.Min(y, h - 1 - y));
        float G(float x, float y)
        {
            var nx = x / m; var ny = y / m;
            // depth of the burnt-away strip: wanders along the edge, with deeper bites here and there
            var depth = (3f + 10f * Fbm(nx * 6f, ny * 6f, 777, 3) + 130f * MathF.Max(0f, Fbm(nx * 3.5f, ny * 3.5f, 555, 3) - 0.5f)) * k;
            // shallow near the corners (corner buttons and the close button sit ~15 px in)
            float cx = MathF.Min(x, w - 1 - x), cy = MathF.Min(y, h - 1 - y);
            var nearCorner = SmoothStep(140f * k, 60f * k, MathF.Max(cx, cy));
            depth = MathF.Min(depth, 30f * k + (11f * k - 30f * k) * nearCorner);
            // ragged paper fibres
            depth += (Fbm(nx * 70f, ny * 70f, 913, 2) - 0.5f) * 5f * k;
            return depth - DEdge(x, y);
        }
        var band = 90f * k; // nothing is drawn further in than this

        // the outline: along each ray from the centre, the first point burnt away (or the window edge)
        const int rays = 1440;
        var radii = new float[rays];
        var c = new Vector2(w * 0.5f, h * 0.5f);
        for (var i = 0; i < rays; i++)
        {
            var (sn, cs) = MathF.SinCos(i * MathF.Tau / rays);
            var dir = new Vector2(cs, sn);
            var rho = MathF.Min(MathF.Abs(cs) > 1e-4f ? c.X / MathF.Abs(cs) : float.MaxValue, MathF.Abs(sn) > 1e-4f ? c.Y / MathF.Abs(sn) : float.MaxValue);
            var r = MathF.Max(0f, rho - 50f * k);
            while (r < rho && G(c.X + dir.X * r, c.Y + dir.Y * r) < 0f) r += 0.75f;
            if (r < rho)
            {
                float lo = r - 0.75f, hi = r;
                for (var it = 0; it < 4; it++)
                {
                    var mid = (lo + hi) * 0.5f;
                    if (G(c.X + dir.X * mid, c.Y + dir.Y * mid) < 0f) lo = mid; else hi = mid;
                }
                r = lo;
            }
            radii[i] = MathF.Min(r, rho);
        }

        var pb = new byte[w * h * 4];
        var pg = new byte[w * h * 4];
        var charCol = new Vector3(0.05f, 0.03f, 0.02f);
        var scorch = new Vector3(0.30f, 0.13f, 0.04f);
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                if (DEdge(x, y) > band) continue;
                var g = G(x, y);
                var i = y * w + x;
                var nx = x / m; var ny = y / m;
                var noise = Fbm(nx * 20f, ny * 20f, 31, 3);
                var charW = (6f + 12f * noise) * k;
                var scorchW = (16f + 34f * Fbm(nx * 8f, ny * 8f, 47, 2)) * k;
                var charred = SmoothStep(-charW - 2f * k, -charW + 2f * k, g);
                var scorched = SmoothStep(-charW - scorchW, -charW, g) * (1f - charred);
                var col = Vector3.Lerp(scorch, charCol, charred) * (0.8f + 0.4f * Fbm(nx * 40f, ny * 40f, 33, 2));
                var a = MathF.Min(0.97f, scorched * scorched * 0.75f + charred * 0.93f);
                if (a > 0.002f) Write(pb, i, col, a, (uint)i);

                // glow (drawn unclipped, so it straddles the cut and hides its hard edge): the burning line at the
                // hole, warm heat just inside it, a few embers left in the char
                var rim = MathF.Exp(-MathF.Pow((g + 0.6f * k) / (1.6f * k), 2f)) * (0.75f + 0.45f * Fbm(nx * 18f, ny * 18f, 5, 3));
                var heat = MathF.Exp(-MathF.Pow((g + 5f * k) / (5f * k), 2f)) * 0.3f;
                var spark = g < -2f * k ? charred * MathF.Max(0f, Fbm(nx * 30f, ny * 30f, 61, 3) - 0.64f) * 2.2f : 0f;
                var gl = MathF.Min(1f, rim + heat + spark);
                if (gl > 0.003f)
                {
                    var gc = Vector3.Lerp(new Vector3(0.95f, 0.30f, 0.06f), new Vector3(1f, 0.84f, 0.45f), MathF.Min(1f, rim));
                    Write(pg, i, gc, gl, (uint)i + 0x9E3779B9u);
                }
            }
        return (w, h, pb, pg, new WindowShape.Polar(w, h, radii));
    }

    // ---------- helpers ----------

    private static void Write(byte[] px, int i, Vector3 col, float a, uint seed)
    {
        var d = (Hash(seed * 2u) + Hash(seed * 2u + 1u) - 1f) * 1.5f; // triangular dither, ±1.5 levels
        px[i * 4 + 0] = (byte)Math.Clamp((int)(col.X * 255f + 0.5f), 0, 255);
        px[i * 4 + 1] = (byte)Math.Clamp((int)(col.Y * 255f + 0.5f), 0, 255);
        px[i * 4 + 2] = (byte)Math.Clamp((int)(col.Z * 255f + 0.5f), 0, 255);
        px[i * 4 + 3] = (byte)Math.Clamp((int)(a * 255f + d + 0.5f), 0, 255);
    }

    private static float SmoothStep(float a, float b, float x)
    {
        var t = Math.Clamp((x - a) / (b - a), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static float Hash(uint v)
    {
        v ^= v >> 16; v *= 0x7feb352dU; v ^= v >> 15; v *= 0x846ca68bU; v ^= v >> 16;
        return (v & 0xFFFFFF) / 16777216f;
    }

    private static float Lattice(int x, int y, int seed) => Hash((uint)(x * 73856093) ^ (uint)(y * 19349663) ^ (uint)(seed * 83492791));

    private static float ValueNoise(float x, float y, int seed)
    {
        var ix = (int)MathF.Floor(x); var iy = (int)MathF.Floor(y);
        var fx = x - ix; var fy = y - iy;
        var ux = fx * fx * (3f - 2f * fx); var uy = fy * fy * (3f - 2f * fy);
        var a = Lattice(ix, iy, seed); var b = Lattice(ix + 1, iy, seed);
        var c = Lattice(ix, iy + 1, seed); var d = Lattice(ix + 1, iy + 1, seed);
        return a + (b - a) * ux + (c - a) * uy + (a - b - c + d) * ux * uy;
    }

    private static float Fbm(float x, float y, int seed, int octaves)
    {
        float sum = 0f, amp = 0.5f, norm = 0f;
        for (var o = 0; o < octaves; o++)
        {
            sum += ValueNoise(x, y, seed + o * 101) * amp;
            norm += amp;
            x *= 2.03f; y *= 2.03f; amp *= 0.5f;
        }
        return sum / norm;
    }
}
