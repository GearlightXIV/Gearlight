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
    // the menu font at larger window sizes: built by Dalamud from the bigger Jupiter glyphs at these exact pixel sizes,
    // so the menu is never stretched (Jupiter23 is ~31 px; a big window asked ~39 px and it came out blurry)
    private readonly IFontHandle _jupiterMenu36, _jupiterMenu42;
    // Miedinger between its 24 px and 48 px game sizes (the HUD name asked ~32 px on a big window and was stretched)
    private readonly IFontHandle _miedinger30, _miedinger36;
    private IFontHandle Miedinger30 => LatinOnlyFontsUnusable ? AxisMedium : _miedinger30;
    private IFontHandle Miedinger36 => LatinOnlyFontsUnusable ? AxisLarge : _miedinger36;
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
        _jupiterMenu36 = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamily.Jupiter, 36f));
        _jupiterMenu42 = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamily.Jupiter, 42f));
        _miedinger30 = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamily.MiedingerMid, 30f));
        _miedinger36 = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamily.MiedingerMid, 36f));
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
    public IFontHandle PickAxis(float pixelSize)
    {
        // Native pixel sizes: AxisSmall=16, AxisBody=18.67, AxisMedium=24, AxisLarge=48
        if (pixelSize < 17.33f) return AxisSmall;
        if (pixelSize < 21.33f) return AxisBody;
        if (pixelSize < 36.0f) return AxisMedium;
        return AxisLarge;
    }

    /// <summary>The menu (Jupiter) font whose native pixel size is closest to <paramref name="pixelSize"/>.</summary>
    public IFontHandle PickJupiterMenu(float pixelSize)
    {
        if (LatinOnlyFontsUnusable) return PickAxis(pixelSize);
        // Native pixel sizes: _jupiterMenu=30.67, _jupiterMenu36=36, _jupiterMenu42=42
        if (pixelSize < 33.33f) return _jupiterMenu;
        if (pixelSize < 39.0f) return _jupiterMenu36;
        return _jupiterMenu42;
    }

    /// <summary>Miedinger font whose native pixel size is closest to <paramref name="pixelSize"/>.</summary>
    public IFontHandle PickMiedinger(float pixelSize)
    {
        if (LatinOnlyFontsUnusable) return PickAxis(pixelSize);
        // Native pixel sizes: Small=16, Medium=18.67, Header=24, M30=30, M36=36, Large=48
        if (pixelSize < 17.33f) return MiedingerSmall;
        if (pixelSize < 21.33f) return MiedingerMedium;
        if (pixelSize < 27.0f) return MiedingerHeader;
        if (pixelSize < 33.0f) return Miedinger30;
        if (pixelSize < 42.0f) return Miedinger36;
        return MiedingerLarge;
    }

    public void Dispose()
    {
        _jupiterDial.Dispose();
        _jupiterTitle.Dispose();
        _jupiterMenu.Dispose();
        _jupiterHeader.Dispose();
        _jupiterMenu36.Dispose();
        _jupiterMenu42.Dispose();
        _miedinger30.Dispose();
        _miedinger36.Dispose();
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
