using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;
using Gearlight.Services;

namespace Gearlight.Rendering;

/// <summary>
/// Item icons (soul crystals, tools) come with a grey rounded backdrop baked into the texture — the very same pixels in
/// every item icon (the game ships no backdrop-less versions). This builds a copy with that backdrop removed:
/// <list type="bullet">
/// <item>Backdrop template = per-pixel <b>mode</b> over ~950 item icons. The backdrop pixels are bit-identical wherever
/// an icon doesn't cover them, so the most frequent value is the backdrop even under the object (a median over soul
/// crystals alone picked their common drop shadow instead). Built once per session on a background thread; until it
/// is ready <see cref="Get"/> returns the plain icon.</item>
/// <item>Flood fill from the borders through template-matching pixels (colour matching alone ate dark crystals like
/// Black Mage's), drop-shadow rings, small detached pieces dropped, and known-background matting on the 3 px edge.</item>
/// </list>
/// </summary>
public sealed class IconCutoutCache : IDisposable
{
    private static readonly (uint From, uint To)[] TemplateIconRanges =
        [(26001, 26100), (20001, 20400), (30001, 30400), (40001, 40400)];

    private readonly ITextureProvider _textureProvider;
    private readonly GameDataService _gameData;
    private readonly Dictionary<uint, IDalamudTextureWrap?> _cache = new();
    private readonly Dictionary<uint, System.Numerics.Vector2> _contentCenter = new();
    private readonly Dictionary<(int, int), Task<byte[]?>> _templates = new();
    private readonly Dictionary<uint, (byte[] Src, int W, int H)> _pendingPixels = new();
    private readonly CancellationTokenSource _cts = new();

    public IconCutoutCache(ITextureProvider textureProvider, GameDataService gameData)
    {
        _textureProvider = textureProvider;
        _gameData = gameData;
    }

    public IDalamudTextureWrap? Get(uint iconId)
    {
        if (iconId == 0) return null;
        if (_cache.TryGetValue(iconId, out var wrap)) return wrap;
        try
        {
            if (!_pendingPixels.TryGetValue(iconId, out var raw))
            {
                if (_gameData.GetIconPixels(iconId) is not (byte[] src, int w, int h)) return Remember(iconId, null);
                raw = (src, w, h);
                _pendingPixels[iconId] = raw;
            }
            var template = GetTemplate(raw.W, raw.H);
            if (!template.IsCompleted) return _textureProvider.TryGetIcon(iconId); // plain icon while the template builds (no re-decompression!)
            _pendingPixels.Remove(iconId);
            var px = (byte[])raw.Src.Clone();
            if (template.IsCompletedSuccessfully && template.Result is { } tpl)
            {
                RemoveBackdrop(px, tpl, raw.W, raw.H);
                if (ContentCenter(px, raw.W, raw.H) is { } cc) _contentCenter[iconId] = cc;
            }
            wrap = _textureProvider.CreateFromRaw(RawImageSpecification.Bgra32(raw.W, raw.H), px, $"Gearlight_Cutout_{iconId}");
        }
        catch
        {
            _pendingPixels.Remove(iconId);
            wrap = null;
        }
        return Remember(iconId, wrap);
    }

    /// <summary>
    /// Centre of the visible (cut-out) part of the icon, in 0..1 of the icon. The emblems sit at different heights
    /// inside their item icon (crafter crystals low, tools diagonal), so callers centre on this, not on the icon box.
    /// (0.5, 0.5) when unknown (plain icon while the template builds).
    /// </summary>
    public System.Numerics.Vector2 GetContentCenter(uint iconId) =>
        _contentCenter.TryGetValue(iconId, out var c) ? c : new System.Numerics.Vector2(0.5f, 0.5f);

    private static System.Numerics.Vector2? ContentCenter(byte[] bgra, int w, int h)
    {
        int minX = w, minY = h, maxX = -1, maxY = -1;
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            if (bgra[(y * w + x) * 4 + 3] < 48) continue;
            if (x < minX) minX = x;
            if (x > maxX) maxX = x;
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;
        }
        if (maxX < 0) return null;
        return new System.Numerics.Vector2((minX + maxX + 1) * 0.5f / w, (minY + maxY + 1) * 0.5f / h);
    }

    private IDalamudTextureWrap? Remember(uint iconId, IDalamudTextureWrap? wrap)
    {
        _cache[iconId] = wrap;
        return wrap;
    }

    private Task<byte[]?> GetTemplate(int w, int h)
    {
        if (!_templates.TryGetValue((w, h), out var task))
            _templates[(w, h)] = task = Task.Run(() => BuildTemplate(w, h, _cts.Token), _cts.Token);
        return task;
    }

    private byte[]? BuildTemplate(int w, int h, CancellationToken ct)
    {
        var samples = new List<byte[]>();
        foreach (var (from, to) in TemplateIconRanges)
            for (var id = from; id < to; id++)
            {
                if (ct.IsCancellationRequested) return null;
                if (_gameData.GetIconPixels(id) is (byte[] px, int sw, int sh) && sw == w && sh == h)
                    samples.Add(px);
            }
        if (samples.Count < 50 || ct.IsCancellationRequested) return null;

        var tpl = new byte[w * h * 4];
        var counts = new Dictionary<uint, int>();
        for (var q = 0; q < w * h; q++)
        {
            counts.Clear();
            uint best = 0;
            var bestCount = 0;
            foreach (var px in samples)
            {
                var v = BitConverter.ToUInt32(px, q * 4);
                var c = counts[v] = counts.GetValueOrDefault(v) + 1;
                if (c > bestCount) { bestCount = c; best = v; }
            }
            BitConverter.GetBytes(best).CopyTo(tpl, q * 4);
        }
        return tpl;
    }

    private static bool IsBackdrop(byte[] px, byte[] tpl, int i)
    {
        if (px[i + 3] < 24) return true;
        int b = px[i], g = px[i + 1], r = px[i + 2];
        if (px[i + 3] < 200) // anti-aliased edge of the rounded backdrop
            return Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) <= 26;
        return Math.Abs(b - tpl[i]) <= 10 && Math.Abs(g - tpl[i + 1]) <= 10 && Math.Abs(r - tpl[i + 2]) <= 10
               && Math.Abs(px[i + 3] - tpl[i + 3]) <= 40;
    }

    /// <summary>Smallest alpha for which (c − b) / alpha + b stays within 0..255.</summary>
    private static float MinAlpha(float c, float b) =>
        c > b ? (c - b) / MathF.Max(1f, 255f - b) : (b - c) / MathF.Max(1f, b);

    private static int Lum(byte[] px, int i) => (px[i] + px[i + 1] * 2 + px[i + 2]) / 4;

    private static bool IsDarkenedBackdrop(byte[] px, byte[] tpl, int i)
    {
        var k = MathF.Min(1.05f, (float)Lum(px, i) / Math.Max(1, Lum(tpl, i)));
        if (k < 0.25f) return false;
        return MathF.Abs(px[i] - tpl[i] * k) <= 12 && MathF.Abs(px[i + 1] - tpl[i + 1] * k) <= 12
               && MathF.Abs(px[i + 2] - tpl[i + 2] * k) <= 12;
    }

    private static void RemoveBackdrop(byte[] px, byte[] tpl, int w, int h)
    {
        var removed = new bool[w * h];
        var queue = new Queue<int>();
        void Seed(int x, int y)
        {
            var p = y * w + x;
            if (removed[p] || !IsBackdrop(px, tpl, p * 4)) return;
            removed[p] = true;
            queue.Enqueue(p);
        }
        for (var x = 0; x < w; x++) { Seed(x, 0); Seed(x, h - 1); }
        for (var y = 0; y < h; y++) { Seed(0, y); Seed(w - 1, y); }

        Span<(int dx, int dy)> dirs = stackalloc (int, int)[] { (1, 0), (-1, 0), (0, 1), (0, -1) };
        while (queue.Count > 0)
        {
            var p = queue.Dequeue();
            int x = p % w, y = p / w;
            foreach (var (dx, dy) in dirs)
            {
                int nx = x + dx, ny = y + dy;
                if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                var n = ny * w + nx;
                if (removed[n] || !IsBackdrop(px, tpl, n * 4)) continue;
                removed[n] = true;
                queue.Enqueue(n);
            }
        }

        // The object's drop shadow is the backdrop darkened (template * k): peel it off in a few thin rings next to the
        // removed area. Unbounded, this would eat dark crystals (Black Mage); 6 px is enough for the shadow.
        var ring = new List<int>();
        for (var pass = 0; pass < 6; pass++)
        {
            ring.Clear();
            for (var y = 1; y < h - 1; y++)
            for (var x = 1; x < w - 1; x++)
            {
                var p = y * w + x;
                if (removed[p] || !(removed[p - 1] || removed[p + 1] || removed[p - w] || removed[p + w])) continue;
                if (IsDarkenedBackdrop(px, tpl, p * 4)) ring.Add(p);
            }
            if (ring.Count == 0) break;
            foreach (var p in ring) removed[p] = true;
        }

        // Isolated specks left in the removed area (kept pixels with 5+ of 8 neighbours removed).
        for (var pass = 0; pass < 3; pass++)
        {
            ring.Clear();
            for (var y = 1; y < h - 1; y++)
            for (var x = 1; x < w - 1; x++)
            {
                var p = y * w + x;
                if (removed[p]) continue;
                var n = 0;
                for (var dy = -1; dy <= 1; dy++)
                for (var dx = -1; dx <= 1; dx++)
                    if ((dx != 0 || dy != 0) && removed[p + dy * w + dx]) n++;
                if (n >= 5) ring.Add(p);
            }
            if (ring.Count == 0) break;
            foreach (var p in ring) removed[p] = true;
        }

        DropDetachedPieces(removed, w, h);

        for (var p = 0; p < removed.Length; p++)
            if (removed[p]) px[p * 4 + 3] = 0;

        // Soft edge: within 3 px of the cut, edge pixels are the object blended with the backdrop — their alpha follows
        // how far they are from the (darkened) backdrop, so no grey fringe is left.
        var dist = new byte[w * h];
        for (var p = 0; p < dist.Length; p++) dist[p] = removed[p] ? (byte)0 : byte.MaxValue;
        for (var r = 1; r <= 3; r++)
        for (var y = 1; y < h - 1; y++)
        for (var x = 1; x < w - 1; x++)
        {
            var p = y * w + x;
            if (dist[p] != byte.MaxValue) continue;
            var prev = r - 1;
            if (dist[p - 1] == prev || dist[p + 1] == prev || dist[p - w] == prev || dist[p + w] == prev) dist[p] = (byte)r;
        }
        for (var p = 0; p < dist.Length; p++)
        {
            if (dist[p] is < 1 or > 3) continue;
            var i = p * 4;
            var k = Math.Clamp((float)Lum(px, i) / Math.Max(1, Lum(tpl, i)), 0.25f, 1.05f);
            var d = MathF.Max(MathF.Abs(px[i] - tpl[i] * k), MathF.Max(MathF.Abs(px[i + 1] - tpl[i + 1] * k), MathF.Abs(px[i + 2] - tpl[i + 2] * k)));
            var a = Math.Clamp((d - 8f) / 50f, 0f, 1f);
            if (dist[p] == 1) a *= 0.8f;

            // Known-background matting: the backdrop colour here is known (template * k), so un-mix it —
            // pixel = a·object + (1−a)·backdrop → object = backdrop + (pixel − backdrop) / a. Alpha is at least the
            // smallest value that keeps the recovered colour in range. Edges get the crystal's own colour, not grey.
            float bgB = tpl[i] * k, bgG = tpl[i + 1] * k, bgR = tpl[i + 2] * k;
            a = MathF.Max(a, MathF.Max(MinAlpha(px[i], bgB), MathF.Max(MinAlpha(px[i + 1], bgG), MinAlpha(px[i + 2], bgR))));
            if (a > 0.02f)
            {
                px[i] = (byte)Math.Clamp(bgB + (px[i] - bgB) / a, 0f, 255f);
                px[i + 1] = (byte)Math.Clamp(bgG + (px[i + 1] - bgG) / a, 0f, 255f);
                px[i + 2] = (byte)Math.Clamp(bgR + (px[i + 2] - bgR) / a, 0f, 255f);
            }
            px[i + 3] = (byte)(px[i + 3] * a);
        }
    }

    /// <summary>Keeps only sizeable connected pieces of the object (drops stray sparkles/specks detached from it).</summary>
    private static void DropDetachedPieces(bool[] removed, int w, int h)
    {
        var comp = new int[w * h];
        Array.Fill(comp, -1);
        var sizes = new List<int>();
        var queue = new Queue<int>();
        for (var start = 0; start < comp.Length; start++)
        {
            if (removed[start] || comp[start] >= 0) continue;
            var id = sizes.Count;
            var size = 0;
            comp[start] = id;
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                var p = queue.Dequeue();
                size++;
                int x = p % w, y = p / w;
                if (x > 0) Visit(p - 1);
                if (x < w - 1) Visit(p + 1);
                if (y > 0) Visit(p - w);
                if (y < h - 1) Visit(p + w);
            }
            sizes.Add(size);

            void Visit(int n)
            {
                if (removed[n] || comp[n] >= 0) return;
                comp[n] = id;
                queue.Enqueue(n);
            }
        }
        if (sizes.Count < 2) return;
        var minKeep = sizes.Max() * 0.08f;
        for (var p = 0; p < comp.Length; p++)
            if (comp[p] >= 0 && sizes[comp[p]] < minKeep) removed[p] = true;
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
        _pendingPixels.Clear();
        foreach (var w in _cache.Values) w?.Dispose();
        _cache.Clear();
    }
}
