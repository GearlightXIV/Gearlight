using Dalamud.Interface.GameFonts;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Plugin;

namespace Gearlight.Rendering;

/// <summary>
/// Manages official built-in Final Fantasy XIV fonts at their exact 1:1 native pixel sizes
/// (zero bitmap upscaling blur!) for authentic Square Enix 8.0 typography:
/// - Jupiter45 / Jupiter23: Iconic FFXIV serif display & menu font (ADVENTURER ACTIVITY / MISSIONS / big dial number)
/// - MiedingerMid18 / 14 / 12: Iconic FFXIV wide uppercase HUD font (CELLICA FLAME / REAPER / MAIN ARM / GEAR PROGRESS)
/// - Axis14: Iconic FFXIV crisp UI body font (action links, status captions)
/// </summary>
public sealed class FfFonts : IDisposable
{
    public IFontHandle JupiterDial { get; }
    public IFontHandle JupiterTitle { get; }
    public IFontHandle JupiterMenu { get; }
    public IFontHandle JupiterHeader { get; }
    public IFontHandle MiedingerLarge { get; }
    public IFontHandle MiedingerHeader { get; }
    public IFontHandle MiedingerMedium { get; }
    public IFontHandle MiedingerSmall { get; }
    public IFontHandle AxisLarge { get; }
    public IFontHandle AxisMedium { get; }
    public IFontHandle AxisBody { get; }
    public IFontHandle AxisSmall { get; }

    public FfFonts(IDalamudPluginInterface pi)
    {
        var atlas = pi.UiBuilder.FontAtlas;
        JupiterDial = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.Jupiter90));
        JupiterTitle = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.Jupiter45));
        JupiterMenu = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.Jupiter23));
        JupiterHeader = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.Jupiter20));
        MiedingerLarge = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.MiedingerMid36));
        MiedingerHeader = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.MiedingerMid18));
        MiedingerMedium = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.MiedingerMid14));
        MiedingerSmall = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.MiedingerMid12));
        AxisLarge = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.Axis36));
        AxisMedium = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.Axis18));
        AxisBody = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.Axis14));
        AxisSmall = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.Axis12));
    }

    // Game font sizes are in points; their pixel size is pt * 4/3 (Axis12 = 16px, Axis14 = 18.67px, Axis18 = 24px...).
    private const float PtToPx = 4f / 3f;

    /// <summary>Axis font whose native pixel size is closest to <paramref name="pixelSize"/> (drawn 1:1 when close).</summary>
    public IFontHandle PickAxis(float pixelSize) => Nearest(pixelSize,
        (AxisSmall, 12f), (AxisBody, 14f), (AxisMedium, 18f), (AxisLarge, 36f));

    /// <summary>Miedinger font whose native pixel size is closest to <paramref name="pixelSize"/>.</summary>
    public IFontHandle PickMiedinger(float pixelSize) => Nearest(pixelSize,
        (MiedingerSmall, 12f), (MiedingerMedium, 14f), (MiedingerHeader, 18f), (MiedingerLarge, 36f));

    private static IFontHandle Nearest(float pixelSize, params (IFontHandle Font, float Pt)[] fonts)
    {
        var best = fonts[0];
        foreach (var f in fonts)
            if (MathF.Abs(f.Pt * PtToPx - pixelSize) < MathF.Abs(best.Pt * PtToPx - pixelSize))
                best = f;
        return best.Font;
    }

    public void Dispose()
    {
        JupiterDial.Dispose();
        JupiterTitle.Dispose();
        JupiterMenu.Dispose();
        JupiterHeader.Dispose();
        MiedingerLarge.Dispose();
        MiedingerHeader.Dispose();
        MiedingerMedium.Dispose();
        MiedingerSmall.Dispose();
        AxisLarge.Dispose();
        AxisMedium.Dispose();
        AxisBody.Dispose();
        AxisSmall.Dispose();
    }
}
