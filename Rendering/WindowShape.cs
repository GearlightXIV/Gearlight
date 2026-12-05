using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Gearlight.Rendering;

/// <summary>
/// A non-rectangular window outline (e.g. the burnt-paper frame): a polygon that is star-shaped around the window
/// centre, stored as a radius per angle. While <see cref="Active"/> is set, the full-window layers (background, stage
/// image, scrims, gradients) are drawn clipped to it through <see cref="DrawImage"/> / <see cref="DrawGradient"/>
/// (each fan triangle centre→edge is clipped against the layer's rect), so the game shows through where the edge
/// was "eaten". The ImGui window itself stays a rectangle (input, popups).
/// </summary>
public sealed class WindowShape
{
    /// <summary>Radii in build pixels (window of <see cref="W"/>×<see cref="H"/>) around its centre, angle i/N·2π.</summary>
    public sealed record Polar(int W, int H, float[] R);

    /// <summary>The shape the current window draw is clipped to (null = plain rounded rectangle).</summary>
    public static WindowShape? Active { get; set; }

    private readonly Vector2 _center;
    private readonly Vector2[] _pts;
    private readonly Vector2 _scale;
    private readonly Vector2 _min;
    private readonly Polar _polar;
    public Vector2 SafeMin { get; }
    public Vector2 SafeMax { get; }

    public WindowShape(Polar polar, Vector2 min, Vector2 max)
    {
        _polar = polar;
        _min = min;
        _scale = new Vector2((max.X - min.X) / polar.W, (max.Y - min.Y) / polar.H);
        var c = new Vector2(polar.W * 0.5f, polar.H * 0.5f);
        _center = min + c * _scale;
        var n = polar.R.Length;
        _pts = new Vector2[n];
        var safe = 1f;
        for (var i = 0; i < n; i++)
        {
            var (s, co) = MathF.SinCos(i * MathF.Tau / n);
            _pts[i] = min + (c + new Vector2(co, s) * polar.R[i]) * _scale;
            // distance from the centre to the window rect along this ray: the rect shrunk by `safe` stays inside
            var rho = MathF.Min(MathF.Abs(co) > 1e-4f ? c.X / MathF.Abs(co) : float.MaxValue, MathF.Abs(s) > 1e-4f ? c.Y / MathF.Abs(s) : float.MaxValue);
            safe = MathF.Min(safe, polar.R[i] / rho);
        }
        safe = MathF.Max(0f, safe - 0.01f);
        var half = (max - min) * 0.5f * safe;
        SafeMin = _center - half;
        SafeMax = _center + half;
    }

    public bool InsideSafe(Vector2 a, Vector2 b) => a.X >= SafeMin.X && a.Y >= SafeMin.Y && b.X <= SafeMax.X && b.Y <= SafeMax.Y;

    /// <summary>Whether a screen point is inside the outline.</summary>
    public bool Contains(Vector2 p)
    {
        var q = (p - _min) / _scale - new Vector2(_polar.W * 0.5f, _polar.H * 0.5f);
        var n = _polar.R.Length;
        var ang = MathF.Atan2(q.Y, q.X);
        if (ang < 0f) ang += MathF.Tau;
        var f = ang / MathF.Tau * n;
        var i0 = (int)f % n;
        var r = _polar.R[i0] + (_polar.R[(i0 + 1) % n] - _polar.R[i0]) * (f - MathF.Floor(f));
        return q.Length() <= r;
    }

    /// <summary>An image over [a, b] clipped to the outline.</summary>
    public void DrawImage(ImDrawListPtr dl, ImTextureID tex, Vector2 a, Vector2 b, Vector2 uv0, Vector2 uv1, uint col)
    {
        dl.PushTextureID(tex);
        Emit(dl, a, b, p => uv0 + (p - a) / (b - a) * (uv1 - uv0), _ => col);
        dl.PopTextureID();
    }

    /// <summary>A four-corner gradient over [a, b] clipped to the outline (font atlas white pixel).</summary>
    public void DrawGradient(ImDrawListPtr dl, Vector2 a, Vector2 b, uint cTL, uint cTR, uint cBR, uint cBL)
    {
        Vector4 tl = ImGui.ColorConvertU32ToFloat4(cTL), tr = ImGui.ColorConvertU32ToFloat4(cTR);
        Vector4 br = ImGui.ColorConvertU32ToFloat4(cBR), bl = ImGui.ColorConvertU32ToFloat4(cBL);
        var uv = ImGui.GetFontTexUvWhitePixel();
        Emit(dl, a, b, _ => uv, p =>
        {
            var u = Math.Clamp((p.X - a.X) / MathF.Max(1e-3f, b.X - a.X), 0f, 1f);
            var v = Math.Clamp((p.Y - a.Y) / MathF.Max(1e-3f, b.Y - a.Y), 0f, 1f);
            return ImGui.ColorConvertFloat4ToU32(Vector4.Lerp(Vector4.Lerp(tl, tr, u), Vector4.Lerp(bl, br, u), v));
        });
    }

    /// <summary>Fills (polygon ∩ [a, b]): each fan triangle clipped against the rect, emitted as a triangle fan.</summary>
    private void Emit(ImDrawListPtr dl, Vector2 a, Vector2 b, Func<Vector2, Vector2> uvAt, Func<Vector2, uint> colAt)
    {
        Span<Vector2> poly = stackalloc Vector2[10];
        Span<Vector2> tmp = stackalloc Vector2[10];
        var n = _pts.Length;
        for (var i = 0; i < n; i++)
        {
            var p1 = _pts[i];
            var p2 = _pts[(i + 1) % n];
            var lo = Vector2.Min(_center, Vector2.Min(p1, p2));
            var hi = Vector2.Max(_center, Vector2.Max(p1, p2));
            if (hi.X <= a.X || hi.Y <= a.Y || lo.X >= b.X || lo.Y >= b.Y) continue;
            poly[0] = _center; poly[1] = p1; poly[2] = p2;
            var cnt = 3;
            cnt = Clip(poly, cnt, tmp, 0, a.X, false); cnt = Clip(tmp, cnt, poly, 0, b.X, true);
            cnt = Clip(poly, cnt, tmp, 1, a.Y, false); cnt = Clip(tmp, cnt, poly, 1, b.Y, true);
            if (cnt < 3) continue;
            dl.PrimReserve((cnt - 2) * 3, (cnt - 2) * 3);
            for (var k = 1; k < cnt - 1; k++)
            {
                dl.PrimVtx(poly[0], uvAt(poly[0]), colAt(poly[0]));
                dl.PrimVtx(poly[k], uvAt(poly[k]), colAt(poly[k]));
                dl.PrimVtx(poly[k + 1], uvAt(poly[k + 1]), colAt(poly[k + 1]));
            }
        }
    }

    /// <summary>Sutherland–Hodgman against one axis-aligned line (keep ≥ v, or ≤ v when <paramref name="keepBelow"/>).</summary>
    private static int Clip(Span<Vector2> src, int n, Span<Vector2> dst, int axis, float v, bool keepBelow)
    {
        var m = 0;
        for (var i = 0; i < n; i++)
        {
            var p = src[i];
            var q = src[(i + 1) % n];
            var pv = axis == 0 ? p.X : p.Y;
            var qv = axis == 0 ? q.X : q.Y;
            var pin = keepBelow ? pv <= v : pv >= v;
            var qin = keepBelow ? qv <= v : qv >= v;
            if (pin) dst[m++] = p;
            if (pin != qin)
            {
                var t = (v - pv) / (qv - pv);
                dst[m++] = p + (q - p) * t;
            }
        }
        return m;
    }
}
