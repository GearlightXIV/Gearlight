using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Gearlight.Rendering;

/// <summary>
/// Pixel-art primitives for tiny icons (roughly 14 px and below). Only whole-pixel filled rectangles: ImGui draws
/// those without anti-aliasing fringes, so they stay sharp. Vector shapes (AddQuadFilled, 1 px strokes, rounded
/// corners) get smeared by anti-aliasing at that size and looked low-res. Use these for every small glyph.
/// </summary>
public static class PixelGlyphs
{
    /// <summary>Largest diamond radius drawn as pixel art; bigger ones keep the smooth vector shape.</summary>
    public const float MaxPixelDiamondRadius = 6f;

    /// <summary>1 px rectangle outline from x0,y0 (inclusive) to x1,y1 (exclusive), whole pixels.</summary>
    public static void Rect(ImDrawListPtr dl, float x0, float y0, float x1, float y1, uint col)
    {
        x0 = MathF.Round(x0); y0 = MathF.Round(y0); x1 = MathF.Round(x1); y1 = MathF.Round(y1);
        dl.AddRectFilled(new Vector2(x0, y0), new Vector2(x1, y0 + 1f), col);
        dl.AddRectFilled(new Vector2(x0, y1 - 1f), new Vector2(x1, y1), col);
        dl.AddRectFilled(new Vector2(x0, y0), new Vector2(x0 + 1f, y1), col);
        dl.AddRectFilled(new Vector2(x1 - 1f, y0), new Vector2(x1, y1), col);
    }

    /// <summary>Solid diamond, one pixel row at a time.</summary>
    public static void Diamond(ImDrawListPtr dl, Vector2 c, float r, uint col)
    {
        var cx = MathF.Round(c.X);
        var cy = MathF.Round(c.Y);
        var ri = Math.Max(1, (int)MathF.Round(r));
        for (var dy = -ri; dy <= ri; dy++)
        {
            var half = ri - Math.Abs(dy);
            dl.AddRectFilled(new Vector2(cx - half, cy + dy), new Vector2(cx + half + 1f, cy + dy + 1f), col);
        }
    }

    /// <summary>Diamond outline (1 px), one pixel pair per row.</summary>
    public static void DiamondOutline(ImDrawListPtr dl, Vector2 c, float r, uint col)
    {
        var cx = MathF.Round(c.X);
        var cy = MathF.Round(c.Y);
        var ri = Math.Max(1, (int)MathF.Round(r));
        for (var dy = -ri; dy <= ri; dy++)
        {
            var half = ri - Math.Abs(dy);
            dl.AddRectFilled(new Vector2(cx - half, cy + dy), new Vector2(cx - half + 1f, cy + dy + 1f), col);
            if (half > 0) dl.AddRectFilled(new Vector2(cx + half, cy + dy), new Vector2(cx + half + 1f, cy + dy + 1f), col);
        }
    }
}
