namespace Gearlight.Services;

/// <summary>
/// One job's saved stage background (everything that picks *which* image is shown; brightness/blur stay global).
/// </summary>
[Serializable]
public class JobBackgroundChoice
{
    public StageTheme Theme { get; set; } = StageTheme.FfxivRegion;
    public ushort RegionId { get; set; }
    public bool FollowCurrentZone { get; set; }
    public ushort CharaCardId { get; set; }
    public ushort BannerBgId { get; set; }
    public uint DutyId { get; set; }
    public uint SightseeingId { get; set; }
    public string CustomPath { get; set; } = string.Empty;
    public float PanX { get; set; }
    /// <summary>Stage particles for this job (null = never picked: the classic stardust).</summary>
    public ParticleStyle? Particles { get; set; }
    /// <summary>Window frame for this job (null = never picked: the classic one).</summary>
    public WindowFrameStyle? Frame { get; set; }

    public static JobBackgroundChoice Capture(Configuration c) => new()
    {
        Particles = c.GetEffectiveParticles(),
        Frame = c.WindowFrame,
        Theme = c.Theme,
        RegionId = c.SelectedRegionBgId,
        FollowCurrentZone = c.FollowCurrentZoneBg,
        CharaCardId = c.SelectedCharaCardBgId,
        BannerBgId = c.SelectedBannerBgId,
        DutyId = c.SelectedDutyBgId,
        SightseeingId = c.SelectedSightseeingBgId,
        CustomPath = c.CustomBackgroundPath ?? string.Empty,
        PanX = c.BackgroundPanX,
    };

    public void ApplyTo(Configuration c)
    {
        c.Theme = Theme;
        c.SelectedRegionBgId = RegionId;
        c.FollowCurrentZoneBg = FollowCurrentZone;
        c.SelectedCharaCardBgId = CharaCardId;
        c.SelectedBannerBgId = BannerBgId;
        c.SelectedDutyBgId = DutyId;
        c.SelectedSightseeingBgId = SightseeingId;
        c.CustomBackgroundPath = CustomPath;
        c.BackgroundPanX = PanX;
        c.SetParticles(Particles ?? ParticleStyle.Stardust);
        c.WindowFrame = Frame ?? WindowFrameStyle.Classic;
    }

    public (StageTheme, ushort, bool, ushort, ushort, uint, uint, string, int, int, int) Key
        => (Theme, RegionId, FollowCurrentZone, CharaCardId, BannerBgId, DutyId, SightseeingId, CustomPath, (int)MathF.Round(PanX * 100f), (int)(Particles ?? ParticleStyle.Stardust), (int)(Frame ?? WindowFrameStyle.Classic));
}

/// <summary>
/// One job's stage "look" besides pose/emote/.pose (those already live in Configuration.Preferred*ByJob):
/// facial expression, pause + exact frame, weapon, camera, lighting preset and headgear/visor overrides.
/// </summary>
[Serializable]
public class JobStageState
{
    public byte ExpressionId { get; set; }
    public ushort FacialEmoteTimelineId { get; set; }
    public bool Paused { get; set; }
    public float PoseTime { get; set; }
    public float EmoteElapsed { get; set; }
    public bool WeaponDrawn { get; set; } = true;
    /// <summary>Weapon hidden on the stage (MAIN ARM toggle), independent from drawn / sheathed.</summary>
    public bool WeaponHidden { get; set; }
    public StageSceneSnapshot? Camera { get; set; } // null = camera preset
    public CameraPreset? CameraPreset { get; set; }
    public LightingPreset Lighting { get; set; } = LightingPreset.NaturalStudio;
    public bool UseHeadgearOverride { get; set; }
    public bool HideHeadgearOverride { get; set; }
    public bool CloseVisorOverride { get; set; }
    /// <summary>Where the character looks: 0 = the animation's own gaze, 1 = at the camera, 2 = manual direction.</summary>
    public int GazeMode { get; set; }
    public float GazeX { get; set; }
    public float GazeY { get; set; }
    /// <summary>Head turns with the eyes (otherwise only the eyes move).</summary>
    public bool GazeHead { get; set; } = true;
    /// <summary>Scene locked: camera, pose / emote, pause, expression and gaze can't be changed by accident.</summary>
    public bool Locked { get; set; }
}

/// <summary>
/// A named, user-saved stage scene for one job (Studio 3D → Scenes): pose / emote / .pose, the job stage look
/// (expression, pause + frame, weapon, camera, lighting, headgear) and the background.
/// </summary>
[Serializable]
public class SavedStageScene
{
    public string Name { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public uint ClassJobId { get; set; }
    public ushort PoseId { get; set; }
    public ushort EmoteTimelineId { get; set; }
    public string? CustomPosePath { get; set; }
    public CameraPreset CameraPreset { get; set; }
    public JobStageState State { get; set; } = new();
    public JobBackgroundChoice Background { get; set; } = new();
}

/// <summary>
/// First-time background for each job: the region tied to its story or guild (LoadingImage row ids, see
/// GameDataService.CuratedRegionNames). Used until the player picks something else for that job.
/// </summary>
public static class JobBackgroundDefaults
{
    private static readonly Dictionary<uint, ushort> RegionByJob = new()
    {
        // Tanks
        [1] = 4, [19] = 4,     // Gladiator / Paladin      -> Ul'dah & Thanalan
        [3] = 2, [21] = 2,     // Marauder / Warrior       -> Limsa Lominsa & La Noscea
        [32] = 5,              // Dark Knight              -> Coerthas & Ishgard
        [37] = 19,             // Gunbreaker               -> The Crystarium
        // Healers
        [6] = 3, [24] = 3,     // Conjurer / White Mage    -> Gridania & Black Shroud
        [28] = 22,             // Scholar                  -> Old Sharlayan
        [33] = 26,             // Astrologian              -> Mare Lamentorum (the stars)
        [40] = 23,             // Sage                     -> Thavnair
        // Melee
        [2] = 4, [20] = 12,    // Pugilist / Monk          -> Ul'dah / Ala Mhigo
        [4] = 5, [22] = 5,     // Lancer / Dragoon         -> Coerthas & Ishgard
        [29] = 10, [30] = 10,  // Rogue / Ninja            -> The Ruby Sea & Yanxia
        [34] = 11,             // Samurai                  -> Kugane
        [39] = 21,             // Reaper                   -> Garlemald
        [41] = 31,             // Viper                    -> Yak T'el
        // Ranged
        [5] = 3, [23] = 3,     // Archer / Bard            -> Gridania & Black Shroud
        [31] = 7,              // Machinist                -> The Sea of Clouds & Azys Lla
        [38] = 20,             // Dancer                   -> Eulmore
        // Casters
        [7] = 4, [25] = 4,     // Thaumaturge / Black Mage -> Ul'dah & Thanalan
        [26] = 2, [27] = 2,    // Arcanist / Summoner      -> Limsa Lominsa & La Noscea
        [35] = 9,              // Red Mage                 -> Gyr Abania & Rhalgr's Reach
        [36] = 4,              // Blue Mage                -> Ul'dah & Thanalan
        [42] = 35,             // Pictomancer              -> Tuliyollal
        // Disciples of the Hand / Land (guild cities)
        [8] = 3, [12] = 3, [17] = 3,             // Carpenter, Leatherworker, Botanist -> Gridania
        [9] = 2, [10] = 2, [15] = 2, [18] = 2,   // Blacksmith, Armorer, Culinarian, Fisher -> Limsa
        [11] = 4, [13] = 4, [14] = 4, [16] = 4,  // Goldsmith, Weaver, Alchemist, Miner -> Ul'dah
    };

    public static JobBackgroundChoice For(uint classJobId, GameDataService gameData)
    {
        var region = RegionByJob.TryGetValue(classJobId, out var r) ? r : (ushort)1;
        if (gameData.RegionBackgrounds.Count > 0 && gameData.RegionBackgrounds.All(b => b.RowId != region))
            region = gameData.RegionBackgrounds[0].RowId; // that LoadingImage doesn't exist in this client

        return new JobBackgroundChoice { Theme = StageTheme.FfxivRegion, RegionId = region };
    }
}
