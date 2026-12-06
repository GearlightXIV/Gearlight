using System.Numerics;
using Dalamud.Configuration;

namespace Gearlight;

/// <summary>Animated particles drawn over the stage (background gallery → Particles).</summary>
public enum ParticleStyle
{
    None = 0,
    Stardust = 1,
    Snow = 2,
    Embers = 3,
    Petals = 4,
    Fireflies = 5,
    Rain = 6,
    Crystals = 7,
    Leaves = 8,
}

/// <summary>Decorative window frame (frame gallery, saved per job with the background). Values are stored: append only.</summary>
public enum WindowFrameStyle
{
    Classic = 0,
    Ornate = 1,
    Crystal = 2,
    JobColor = 3,
    Minimal = 4,
    Ember = 5,
    Frost = 6,
    GcMaelstrom = 7,
    GcTwinAdder = 8,
    GcImmortalFlames = 9,
    Master = 10,
}

public enum StageTheme
{
    DarkForest = 0,
    AetherGold = 1,
    VoidAbyss = 2,
    IshgardFrost = 3,
    InfernoEmber = 4,
    InGameBannerBg = 5,
    CustomImage = 6,
    FfxivRegion = 7,
    FfxivCharaCard = 8,
    FfxivDuty = 9,
    FfxivSightseeing = 10,
}

public enum LightingPreset
{
    ForestHeroic = 0,
    GoldenRegal = 1,
    DramaticRim = 2,
    NaturalStudio = 3,
    MoltenFlame = 4,
    Custom = 5,
}

public enum CameraPreset
{
    HeroicFullBody = 0,
    LowAngleEpic = 1,
    UpperBody = 2,
    WeaponShowcase = 3,
}

/// <summary>
/// Last 3D stage scene, saved so it survives plugin reloads and game restarts (camera + exact animation frame).
/// Pose / emote / expression / pause themselves are already persisted per job elsewhere in <see cref="Configuration"/>.
/// </summary>
[Serializable]
public class StageSceneSnapshot
{
    public float OrbitYaw { get; set; }
    public float OrbitPitch { get; set; }
    public float OrbitDistanceRatio { get; set; } // distance / character height (safe across races)
    public float CameraZoom { get; set; }
    public float PanX { get; set; }
    public float PanYRatio { get; set; }          // panY / character height

    public float PoseTime { get; set; }           // BannerTimeline time while paused (exact via SetPoseTimed)
    public float EmoteElapsed { get; set; }       // seconds the body emote had played before pausing (replayed on restore)
}

[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 17;

    public StageTheme Theme { get; set; } = StageTheme.FfxivRegion;
    public LightingPreset Lighting { get; set; } = LightingPreset.NaturalStudio;
    public CameraPreset CameraPreset { get; set; } = CameraPreset.HeroicFullBody;

    public bool AutoDrawWeapon { get; set; } = true;
    public bool AutoBattleStance { get; set; } = true;
    public bool MirrorGlamourerOutfit { get; set; } = true;
    public bool MirrorCustomizePlus { get; set; } = true; // apply the player's active Customize+ profile to the stage actor
    public bool FollowCurrentZoneBg { get; set; } = true;
    public ushort SelectedRegionBgId { get; set; } = 18; // The Tempest & Amaurot
    public ushort SelectedCharaCardBgId { get; set; } = 54;
    public uint SelectedDutyBgId { get; set; }
    public uint SelectedSightseeingBgId { get; set; }
    public float BackgroundPanX { get; set; } = 0.0f;
    public float BackgroundBrightness { get; set; } = 0.88f;
    public int BackgroundBlurRadius { get; set; } = 6;
    /// <summary>Master switch for the stage particles (the Studio 3D checkbox; "None" in the gallery turns it off).</summary>
    public bool AnimateParticles { get; set; } = true;
    /// <summary>Particle style picked in the background gallery (kept while particles are switched off).</summary>
    public ParticleStyle ParticleStyle { get; set; } = ParticleStyle.Stardust;
    /// <summary>Particle amount multiplier (0.25 – 2).</summary>
    public float ParticleDensity { get; set; } = 1f;
    /// <summary>Window frame picked in the frame gallery (per job through <c>JobBackgroundChoice</c>).</summary>
    public WindowFrameStyle WindowFrame { get; set; } = WindowFrameStyle.Classic;

    /// <summary>The style actually drawn: None while particles are switched off.</summary>
    public ParticleStyle GetEffectiveParticles() => AnimateParticles ? ParticleStyle : ParticleStyle.None;

    /// <summary>Picks a style; None switches the particles off but remembers the last style.</summary>
    public void SetParticles(ParticleStyle style)
    {
        AnimateParticles = style != ParticleStyle.None;
        if (style != ParticleStyle.None) ParticleStyle = style;
    }
    public bool WidescreenStage { get; set; } = true;
    public bool EnableFxaa { get; set; } = true;
    public int FxaaPasses { get; set; } = 2;
    // Native CharaView supersampling (1.0 = off, 1.5 = 864x1440, 2.0 = 1152x1920). See Rendering/CharaViewSupersampler.cs.
    public float CharaViewSupersampleScale { get; set; } = 2.0f;
    public bool AutoTurntable { get; set; } = false;
    public int TurntableSecondsPerTurn { get; set; } = 20;
    public bool TurntableReverse { get; set; } = false;
    // Try On wardrobe: looks put together on the stage (any item, owned or not)
    public List<WardrobeLook> WardrobeLooks { get; set; } = new();
    /// <summary>Named studio presets (background + lighting + camera), reusable on any job.</summary>
    public List<StudioPreset> StudioPresets { get; set; } = new();
    // opt-in: ask Garland Tools where an item drops (dungeon loot isn't in the game files); off = no network for this
    public bool FetchOnlineItemSources { get; set; } = false;
    /// <summary>Show Market Board minimum prices via Universalis (Data Center + item ID only) on tradable items and missing dyes.</summary>
    public bool ShowMarketPrices { get; set; } = true;
    /// <summary>Showcase (Vitrine): share my stage scene with Gearlight users who examine me.</summary>
    public bool ShowcaseShare { get; set; }
    /// <summary>Showcase: show the shared scene of players I examine.</summary>
    public bool ShowcaseView { get; set; }
    /// <summary>Per character (showcase key): the secret that owns its showcase on the server.</summary>
    public Dictionary<string, string> ShowcaseSecrets { get; set; } = new();
    /// <summary>Per character: hash of the last uploaded document (only changes are sent).</summary>
    public Dictionary<string, string> ShowcaseUploadedHash { get; set; } = new();

    /// <summary>Controller support (experimental): Select + R1 toggles the window, the pad drives a pointer.</summary>
    public bool EnableGamepad { get; set; } = true;
    // bottom pose strip (pose picker, play/pause, gaze, camera, photo): eye toggle beside it hides it
    public bool ShowPoseStrip { get; set; } = true;
    // Jobs list: one row per job; the gearset shown for a job with several (right-click picks), by ClassJob id
    public Dictionary<uint, int> GearsetChoiceByJob { get; set; } = new();
    public bool PauseAnimation { get; set; } = false;
    public bool DoubleClickToEquip { get; set; } = true;
    public string UiLanguage { get; set; } = "en"; // Localization/<code>.json; "pt-BR" = source texts
    /// <summary>Last guided tour version seen (see ArmoryWindow.TourVersion); a higher one shows the tour again.</summary>
    public int TourVersionSeen { get; set; }
    /// <summary>Examine (Inspect) opens in Gearlight instead of the game's window.</summary>
    public bool UseGearlightInspect { get; set; } = true;
    /// <summary>Live HP/MP (CP/GP) bars at the top of the stage.</summary>
    public bool ShowVitals { get; set; } = true;
    /// <summary>Short materia stat summary ("CRT +108  DH +54") under each gear slot's materia diamonds.</summary>
    public bool ShowMateriaStats { get; set; } = false; // opt-in (Settings)
    public bool EnableOpenHotkey { get; set; } = false; // opt-in shortcut that toggles the window
    /// <summary>Shortcut modifier: 0 = Ctrl, 1 = Shift, 2 = Alt (Shift+C for new installs: Ctrl+C is "copy", Alt+C is Discord's clip key).</summary>
    public int HotkeyModifier { get; set; } = 1;
    /// <summary>Shortcut key (Dalamud VirtualKey value); C by default.</summary>
    public int HotkeyKey { get; set; } = 0x43;
    public bool HideHeadgearOverride { get; set; } = false;
    public bool UseHeadgearOverride { get; set; } = false;
    public bool CloseVisorOverride { get; set; } = false;

    public ushort SelectedBannerBgId { get; set; } = 1;
    public byte SelectedExpressionId { get; set; } = 0;
    public StageSceneSnapshot? SavedScene { get; set; }

    // Stage background per ClassJob id (first visit = thematic default, see Services/JobBackgrounds.cs)
    public Dictionary<uint, Gearlight.Services.JobBackgroundChoice> BackgroundByJob { get; set; } = new();

    // Expression, pause/frame, weapon, camera, lighting and headgear per ClassJob id (see Services/JobBackgrounds.cs)
    public Dictionary<uint, Gearlight.Services.JobStageState> StageByJob { get; set; } = new();

    /// <summary>Named scenes saved by the user (Studio 3D → Scenes), per job.</summary>
    public List<Gearlight.Services.SavedStageScene> SavedScenes { get; set; } = new();
    public ushort SelectedFacialEmoteTimelineId { get; set; } = 0; // facial expression emote (/smile...) layered over the pose
    public string CustomBackgroundPath { get; set; } = string.Empty;
    /// <summary>Folder for stage photos (FOTO button); empty = Pictures/Gearlight.</summary>
    public string PhotoFolderPath { get; set; } = string.Empty;
    /// <summary>FOTO saves the whole window (scene + name/job/level, no buttons or menus); false = only the raw 3D stage render.</summary>
    public bool PhotoFullWindow { get; set; } = true;
    /// <summary>Whole-window photo also shows the gear slots (without their mini buttons).</summary>
    public bool PhotoShowGear { get; set; } = false;
    /// <summary>Turns off the UI animations (drawers sliding, slots appearing, hover easing, EXP fill, ILV count, banner sweep).</summary>
    public bool ReduceAnimations { get; set; } = false;
    /// <summary>A game window opened over Gearlight makes it a see-through ghost that lets the mouse through.</summary>
    public bool FadeOverGameMenus { get; set; } = true;
    /// <summary>Every custom image the user added (Backgrounds → Custom); CustomBackgroundPath is the one in use.</summary>
    public List<string> CustomBackgroundPaths { get; set; } = new();
    /// <summary>True: each job remembers its own background. False: one background for every job.</summary>
    public bool BackgroundPerJob { get; set; } = true;

    // Slot 3 (DyePreview / ObjectIndex 443): natively mapped by Penumbra to Your Character (mods work automatically!),
    // and NEVER collides with Character ('C' = 0), Examine (1), TryOn (2), or Portrait Editor (4)!
    public uint CharaViewSlotId { get; set; } = 3;

    // Custom lighting settings (used when Lighting == LightingPreset.Custom)
    public Vector3 CustomDirLightColor { get; set; } = new(1.0f, 0.86f, 0.65f);
    public float CustomDirLightBrightness { get; set; } = 1.0f;
    public int CustomDirLightVerticalAngle { get; set; } = 22;
    public int CustomDirLightHorizontalAngle { get; set; } = -35;
    public Vector3 CustomAmbLightColor { get; set; } = new(0.28f, 0.56f, 0.52f);
    public float CustomAmbLightBrightness { get; set; } = 0.75f;

    // Preferred BannerTimeline pose, custom .pose file, or Emote timeline per ClassJobId
    public Dictionary<uint, ushort> PreferredPoseByJob { get; set; } = new();
    public Dictionary<uint, string> PreferredCustomPosePathByJob { get; set; } = new();
    public Dictionary<uint, ushort> PreferredEmoteTimelineByJob { get; set; } = new();
    public HashSet<ushort> FavoritePoses { get; set; } = new();
    public HashSet<ushort> FavoriteEmotes { get; set; } = new();
    public HashSet<uint> FavoriteTryOnItems { get; set; } = new();
    public string CustomPoseFolder { get; set; } = string.Empty;
    public bool CustomPoseApplyPosition { get; set; } = false;
    public bool CustomPoseApplyScale { get; set; } = false;

    // BiS (The Balance / XivGear / Etro) preferences per Job abbreviation (e.g. "BRD", "PLD")
    public bool ShowBisBadges { get; set; } = true;
    public Dictionary<string, string> CustomBisUrlByJob { get; set; } = new();
    public Dictionary<string, int> SelectedBisSetIndexByJob { get; set; } = new();

    public void Save()
    {
        Plugin.PluginInterface.SavePluginConfig(this);
    }
}

/// <summary>A look saved from the Try On wardrobe: what the stage showed in each equipment slot.</summary>
[Serializable]
public sealed class WardrobeLook
{
    public string Name { get; set; } = string.Empty;
    public List<WardrobePiece> Pieces { get; set; } = new();
}

[Serializable]
public sealed class WardrobePiece
{
    public int Slot { get; set; }
    public uint ItemId { get; set; }
    public uint GlamourId { get; set; }
    public byte Stain0 { get; set; }
    public byte Stain1 { get; set; }
}

/// <summary>Named studio preset (background + lighting + camera), applicable to any job without changing pose/emote.</summary>
[Serializable]
public sealed class StudioPreset
{
    public string Name { get; set; } = string.Empty;

    // Background
    public StageTheme Theme { get; set; } = StageTheme.FfxivRegion;
    public bool FollowCurrentZoneBg { get; set; }
    public ushort SelectedRegionBgId { get; set; } = 18;
    public ushort SelectedCharaCardBgId { get; set; } = 54;
    public uint SelectedDutyBgId { get; set; }
    public uint SelectedSightseeingBgId { get; set; }
    public float BackgroundPanX { get; set; }
    public float BackgroundBrightness { get; set; } = 0.88f;
    public int BackgroundBlurRadius { get; set; } = 6;
    public bool AnimateParticles { get; set; } = true;
    public ParticleStyle ParticleStyle { get; set; } = ParticleStyle.Stardust;
    public float ParticleDensity { get; set; } = 1f;

    // Lighting
    public LightingPreset Lighting { get; set; } = LightingPreset.NaturalStudio;
    public Vector3 CustomDirLightColor { get; set; } = new(1.0f, 0.86f, 0.65f);
    public float CustomDirLightBrightness { get; set; } = 1.0f;
    public int CustomDirLightVerticalAngle { get; set; } = 22;
    public int CustomDirLightHorizontalAngle { get; set; } = -35;
    public Vector3 CustomAmbLightColor { get; set; } = new(0.28f, 0.56f, 0.52f);
    public float CustomAmbLightBrightness { get; set; } = 0.75f;

    // Camera
    public CameraPreset CameraPreset { get; set; } = CameraPreset.HeroicFullBody;
    public StageSceneSnapshot? Camera { get; set; }
}
