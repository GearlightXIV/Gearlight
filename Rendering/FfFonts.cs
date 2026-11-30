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
    // Jupiter and Miedinger only have Latin glyphs: with a CJK UI language (Japanese) every handle that would use them
    // returns the Axis font of the closest size instead (the game's Axis has the Japanese glyphs), so text never
    // turns into empty boxes. Switching language at runtime takes effect on the next frame.
    private static bool LatinOnlyFontsUnusable => Gearlight.Localization.Loc.CurrentCode is "ja" or "zh" or "ko";

    private readonly IFontHandle _jupiterDial, _jupiterTitle, _jupiterMenu, _jupiterHeader;
    private readonly IFontHandle _miedingerLarge, _miedingerHeader, _miedingerMedium, _miedingerSmall;

    public IFontHandle JupiterDial => LatinOnlyFontsUnusable ? AxisLarge : _jupiterDial;
    public IFontHandle JupiterTitle => LatinOnlyFontsUnusable ? AxisLarge : _jupiterTitle;
    public IFontHandle JupiterMenu => LatinOnlyFontsUnusable ? AxisMedium : _jupiterMenu;
    public IFontHandle JupiterHeader => LatinOnlyFontsUnusable ? AxisMedium : _jupiterHeader;
    public IFontHandle MiedingerLarge => LatinOnlyFontsUnusable ? AxisLarge : _miedingerLarge;
    public IFontHandle MiedingerHeader => LatinOnlyFontsUnusable ? AxisMedium : _miedingerHeader;
    public IFontHandle MiedingerMedium => LatinOnlyFontsUnusable ? AxisBody : _miedingerMedium;
    public IFontHandle MiedingerSmall => LatinOnlyFontsUnusable ? AxisSmall : _miedingerSmall;
    public IFontHandle AxisLarge { get; }
    public IFontHandle AxisMedium { get; }
    public IFontHandle AxisBody { get; }
    public IFontHandle AxisSmall { get; }

    public FfFonts(IDalamudPluginInterface pi)
    {
        var atlas = pi.UiBuilder.FontAtlas;
        _jupiterDial = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.Jupiter90));
        _jupiterTitle = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.Jupiter45));
        _jupiterMenu = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.Jupiter23));
        _jupiterHeader = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.Jupiter20));
        _miedingerLarge = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.MiedingerMid36));
        _miedingerHeader = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.MiedingerMid18));
        _miedingerMedium = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.MiedingerMid14));
        _miedingerSmall = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.MiedingerMid12));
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
        _jupiterDial.Dispose();
        _jupiterTitle.Dispose();
        _jupiterMenu.Dispose();
        _jupiterHeader.Dispose();
        _miedingerLarge.Dispose();
        _miedingerHeader.Dispose();
        _miedingerMedium.Dispose();
        _miedingerSmall.Dispose();
        AxisLarge.Dispose();
        AxisMedium.Dispose();
        AxisBody.Dispose();
        AxisSmall.Dispose();
    }
}
