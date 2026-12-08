using Gearlight.Localization;
using System.Numerics;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace Gearlight.Services;

public enum JobRoleCategory
{
    All = 0,
    Tank = 1,
    Healer = 2,
    Dps = 3,
    CrafterGatherer = 4,
}

public sealed record GearsetInfo(
    int Id,
    string Name,
    byte ClassJobId,
    string JobAbbreviation,
    string JobName,
    int JobLevel,
    short ItemLevel,
    uint JobIconId,
    JobRoleCategory Role,
    byte GlamourPlateLink,
    bool IsEquipped,
    bool HeadgearVisible,
    bool WeaponsVisible,
    bool VisorEnabled,
    List<GearSlotInfo> Slots,
    ushort GlassesId0,
    ushort GlassesId1);

public sealed record GearSlotInfo(
    int SlotIndex,
    string SlotName,
    uint ItemId,
    bool IsHq,
    string ItemName,
    uint IconId,
    uint ItemLevel,
    byte Rarity,
    uint GlamourId,
    string? GlamourName,
    byte Stain0Id,
    string? Stain0Name,
    Vector4? Stain0Color,
    byte Stain1Id,
    string? Stain1Name,
    Vector4? Stain1Color,
    List<MateriaInfo> Materias,
    List<StatLine> BaseStats,
    ushort Condition,
    ushort Spiritbond,
    bool IsMissing);

public sealed record MateriaInfo(string Name, string StatName, int Value, bool IsOvermeld, uint ItemId = 0, uint BaseParamId = 0);
/// <summary>One stat of a piece; Id = BaseParam row (0 when unknown).</summary>
public sealed record StatLine(string Name, int Value, uint Id = 0);

public sealed record StainOption(byte Id, string Name, Vector4 Color, byte Shade, byte SubOrder);

public enum CleanupKind
{
    Outdated,   // every gearset that could wear it has something at least as good in that slot
    Upgrade,    // better than what some gearset wears there (keep it!)
    NoGearset,  // no gearset for any job that can wear it
}

/// <summary>A piece in the Armoury Chest / inventory that no gearset uses.</summary>
public sealed record CleanupItem(
    InventoryType Container, int ContainerSlot, uint ItemId, bool Hq, string Name, uint Icon, byte Rarity,
    int ItemLevel, int EquipSlot, int MateriaCount, bool ArmoireEligible, bool Duplicate, CleanupKind Kind, string Reason,
    bool InDresser = false, bool InArmoire = false);

/// <summary>How full one Armoury Chest page is (EquipSlot = CharaView slot of that page).</summary>
public sealed record ArmouryPage(InventoryType Type, int EquipSlot, int Used, int Size);

public sealed record CleanupReport(List<CleanupItem> Items, List<ArmouryPage> Pages, int InGearsets);

/// <summary>Any wearable item of the game, for the Try On wardrobe (Slot = CharaView equipment slot 0..12).</summary>
public sealed record WardrobeItem(uint Id, string Name, uint Icon, int Slot, uint ClassJobCategory, byte EquipRestriction, int ItemLevel, int DyeCount, byte Rarity)
{
    public string NameLower { get; } = Name.ToLowerInvariant();
}

/// <summary>A piece in the inventory / Armoury Chest that can go into an equipment slot.</summary>
public sealed record EquipCandidate(InventoryType Container, int Slot, uint ItemId, bool IsHq, string Name, uint IconId,
    uint ItemLevel, byte Rarity, string Location, List<MateriaInfo> Materias, int SafeSlots);
/// <summary>A piece in the bags / Armoury Chest with a higher item level than what the slot has now.</summary>
public sealed record GearUpgrade(string SlotName, uint OldItemLevel, string NewName, uint NewItemLevel);
public sealed record PoseOption(ushort RowId, string Name, byte Category, bool IsBattleRelated, uint IconId = 0);
public sealed record ExpressionOption(byte RowId, string Name, uint IconId = 0);
public sealed record BannerBgOption(ushort RowId, string Name, uint ImageIconId);
public sealed record RegionBgOption(ushort RowId, string Name, string TexPath);
public sealed record CharaCardBgOption(ushort RowId, string Name, uint ImageIconId);
public sealed record DutyBgOption(uint RowId, string Name, uint ImageIconId, byte ContentTypeId, byte Level);
public sealed record SightseeingBgOption(uint RowId, string Name, string ZoneName, uint ImageIconId);
public sealed record JobExpInfo(int Level, int MaxLevel, bool CanGainExp, int CurrentExp, int ExpToNext, uint RestedExp);

/// <summary>Group of a job in the class overview (left = combat, right = crafters / gatherers).</summary>
public enum JobOverviewGroup { Tank, Healer, Melee, Ranged, Caster, Crafter, Gatherer }

public sealed record JobOverviewEntry(uint ClassJobId, string Name, string Abbreviation, uint IconId, JobOverviewGroup Group, int Level, JobExpInfo? Exp);

public sealed record RepairSlotStatus(
    int SlotIndex,
    string SlotName,
    uint ItemId,
    string ItemName,
    uint IconId,
    byte Rarity,
    int ConditionPct,
    bool NeedsRepair,
    uint DarkMatterItemId,
    string DarkMatterName,
    int DarkMatterOwned,
    string RepairJobAbbr,
    int RequiredJobLevel,
    int PlayerJobLevel,
    bool CanSelfRepair);

public sealed record InventoryMateriaOption(
    uint ItemId,
    string Name,
    uint IconId,
    ushort MateriaId,
    byte Grade,
    string StatName,
    int StatValue,
    uint RequiredItemLevel,
    int Quantity,
    bool IsOvermeldRestricted,
    uint BaseParamId = 0);

/// <summary>Who a piece (or a materia's stat) is for: combat jobs, crafters or gatherers.</summary>
public enum GearDiscipline { Combat, Crafter, Gatherer }

public sealed record SlotMeldCapabilities(
    int SafeSlots,
    int MaxSlots,
    bool AllowsOvermeld,
    uint ItemLevel,
    int CurrentMateriaCount,
    bool CanMeldMore);

public sealed record GlamourCandidate(
    InventoryType Container,
    int Slot,
    uint ItemId,
    string Name,
    uint IconId,
    uint ItemLevel,
    byte Rarity,
    string Location,
    byte Stain0,
    byte Stain1);

public sealed record GlamourPlateSlotPreview(
    int SlotIdx,
    uint ItemId,
    string ItemName,
    uint IconId,
    byte Stain0Id,
    Vector4? Stain0Color,
    byte Stain1Id,
    Vector4? Stain1Color);

public sealed record GlamourPlateInfo(
    byte PlateNumber,
    bool ItemsLoaded,
    List<GlamourPlateSlotPreview> Items);

public sealed record EmoteTimelineOption(
    ushort TimelineId,
    string Name,
    string Command,
    uint IconId = 0,
    uint EmoteId = 0);

/// <summary>Facial expression emote (/smile, /grin...): played on its own ActionTimeline slot so it layers over any body pose.</summary>
public sealed record FacialEmoteOption(
    ushort TimelineId,
    byte Slot,
    string Name,
    string Command,
    uint IconId = 0);

public sealed record PlayerProfileInfo(
    string Name,
    string HomeWorld,
    ushort TitleId,
    string Title,
    bool TitleIsPrefix,
    string FreeCompanyTag,
    string RaceName,
    string TribeName,
    string GuardianName,
    uint GuardianIconId,
    byte BirthMonth,
    byte BirthDay,
    string StartTownName,
    uint StartTownIconId,
    byte GrandCompanyId,
    string GrandCompanyName,
    byte GrandCompanyRank,
    string GrandCompanyRankName,
    uint GrandCompanyRankIconId,
    short PlayerCommendations,
    bool IsMentor,
    bool IsBattleMentor,
    bool IsTradeMentor,
    string MentorName = "",
    uint MentorIconId = 0);

public sealed record TribeReputationInfo(
    byte TribeId,
    string Name,
    uint IconId,
    byte Rank,
    byte MaxRank,
    string RankName,
    ushort CurrentReputation,
    ushort NeededReputation,
    string ExpansionName,
    byte ExpansionId,
    byte DisplayOrder,
    bool IsUnlocked);

public sealed record CharacterStatsSnapshot(
    string Name,
    string WorldName,
    uint ClassJobId,
    string JobName,
    string JobAbbreviation,
    int Level,
    int AverageItemLevel,
    int Hp,
    int Mp,
    int Strength,
    int Dexterity,
    int Vitality,
    int Intelligence,
    int Mind,
    int CriticalHit,
    int DirectHit,
    int Determination,
    int SkillSpeed,
    int SpellSpeed,
    int Tenacity,
    int Piety,
    int Defense,
    int MagicDefense,
    int Craftsmanship,
    int Control,
    int Gathering,
    int Perception);

public sealed class GameDataService
{
    private readonly IDataManager _dataManager;
    private readonly ExcelSheet<Glasses>? _glasses;
    private readonly IPlayerState _playerState;
    private readonly IObjectTable _objectTable;
    private readonly IPluginLog _log;

    private readonly ExcelSheet<Item>? _items;
    private readonly ExcelSheet<ClassJob>? _classJobs;
    private readonly ExcelSheet<ClassJobCategory>? _classJobCategories;
    private readonly ExcelSheet<Stain>? _stains;
    private readonly ExcelSheet<BaseParam>? _baseParams;
    private readonly ExcelSheet<Materia>? _materias;
    private readonly ExcelSheet<BannerTimeline>? _bannerTimelines;
    private readonly ExcelSheet<BannerBg>? _bannerBgs;
    private readonly ExcelSheet<BannerFacial>? _bannerFacials;
    private readonly ExcelSheet<LoadingImage>? _loadingImages;
    private readonly ExcelSheet<TerritoryType>? _territories;
    private readonly ExcelSheet<CharaCardBase>? _charaCardBases;
    private readonly ExcelSheet<ContentFinderCondition>? _contentFinderConditions;
    private readonly ExcelSheet<Adventure>? _adventures;
    private readonly ExcelSheet<ParamGrow>? _paramGrow;
    private readonly ExcelSheet<Lumina.Excel.Sheets.Action>? _actions;
    private readonly ExcelSheet<Emote>? _emotes;
    private readonly ExcelSheet<ActionTimeline>? _actionTimelines;
    private readonly ExcelSheet<Title>? _titles;
    private readonly ExcelSheet<BeastTribe>? _beastTribes;
    private readonly ExcelSheet<BeastReputationRank>? _beastRanks;
    private readonly ExcelSheet<GrandCompanyRank>? _gcRanks;

    public List<ExpressionOption> Expressions { get; } = new();
    public List<BannerBgOption> BannerBackgrounds { get; } = new();
    public List<RegionBgOption> RegionBackgrounds { get; } = new();
    public List<CharaCardBgOption> CharaCardBackgrounds { get; } = new();
    public List<DutyBgOption> DutyBackgrounds { get; } = new();
    public List<SightseeingBgOption> SightseeingBackgrounds { get; } = new();
    public List<EmoteTimelineOption> EmoteTimelines { get; } = new();
    public List<FacialEmoteOption> FacialEmotes { get; } = new();
    private readonly Dictionary<ushort, uint> _emoteIdByTimeline = new();

    /// <summary>Emote row for a body emote's loop ActionTimeline (saved preferences store the timeline id).</summary>
    public uint GetEmoteIdForTimeline(ushort timelineId) => _emoteIdByTimeline.TryGetValue(timelineId, out var id) ? id : 0u;
    private const uint ExpressionsEmoteCategory = 3;

    private readonly Dictionary<uint, List<PoseOption>> _poseCache = new();
    private readonly Dictionary<uint, ushort> _defaultBattlePoseCache = new();
    private readonly Dictionary<uint, (ushort MateriaId, byte Grade, string StatName, int Value, uint IconId, uint RequiredIlvl, uint BaseParamId)> _materiaByItemId = new();

    public static readonly string[] SlotNames =
    [
        "Arma Principal",
        "Arma Secundária",
        "Cabeça",
        "Peito",
        "Mãos",
        "Cinto",
        "Pernas",
        "Pés",
        "Brincos",
        "Colar",
        "Pulseira",
        "Anel Dir.",
        "Anel Esq.",
        "Pedra de Alma",
    ];

    // Display order skipping Belt (index 5)
    public static readonly int[] VisibleSlotIndices = [0, 1, 2, 3, 4, 6, 7, 8, 9, 10, 11, 12, 13];

    public GameDataService(IDataManager dataManager, IPlayerState playerState, IObjectTable objectTable, IPluginLog log)
    {
        _dataManager = dataManager;
        _playerState = playerState;
        _objectTable = objectTable;
        _log = log;

        _items = _dataManager.GetExcelSheet<Item>();
        _classJobs = _dataManager.GetExcelSheet<ClassJob>();
        _classJobCategories = _dataManager.GetExcelSheet<ClassJobCategory>();
        _stains = _dataManager.GetExcelSheet<Stain>();
        _baseParams = _dataManager.GetExcelSheet<BaseParam>();
        _materias = _dataManager.GetExcelSheet<Materia>();
        _bannerTimelines = _dataManager.GetExcelSheet<BannerTimeline>();
        _glasses = _dataManager.GetExcelSheet<Glasses>();
        _bannerBgs = _dataManager.GetExcelSheet<BannerBg>();
        _bannerFacials = _dataManager.GetExcelSheet<BannerFacial>();
        _loadingImages = _dataManager.GetExcelSheet<LoadingImage>();
        _territories = _dataManager.GetExcelSheet<TerritoryType>();
        _charaCardBases = _dataManager.GetExcelSheet<CharaCardBase>();
        _contentFinderConditions = _dataManager.GetExcelSheet<ContentFinderCondition>();
        _adventures = _dataManager.GetExcelSheet<Adventure>();
        _paramGrow = _dataManager.GetExcelSheet<ParamGrow>();
        _actions = _dataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>();
        _emotes = _dataManager.GetExcelSheet<Emote>();
        _actionTimelines = _dataManager.GetExcelSheet<ActionTimeline>();
        _titles = _dataManager.GetExcelSheet<Title>();
        _beastTribes = _dataManager.GetExcelSheet<BeastTribe>();
        _beastRanks = _dataManager.GetExcelSheet<BeastReputationRank>();
        _gcRanks = _dataManager.GetExcelSheet<GrandCompanyRank>();

        LoadStaticOptions();
    }

    private static readonly Dictionary<uint, string> CuratedRegionNames = new()
    {
        [3] = "Gridania & Black Shroud",
        [2] = "Limsa Lominsa & La Noscea",
        [4] = "Ul'dah & Thanalan",
        [5] = "Coerthas & Ishgard",
        [6] = "Mor Dhona & Crystal Tower",
        [7] = "The Sea of Clouds & Azys Lla",
        [8] = "Dravania & Churning Mists",
        [9] = "Gyr Abania & Rhalgr's Reach",
        [10] = "The Ruby Sea & Yanxia",
        [11] = "Kugane",
        [12] = "Ala Mhigo & The Lochs",
        [13] = "Lakeland & Grand Cosmos",
        [14] = "Kholusia & Mt. Gulg",
        [15] = "Amh Araeng",
        [16] = "Il Mheg",
        [17] = "The Rak'tika Greatwood",
        [18] = "The Tempest & Amaurot",
        [19] = "The Crystarium",
        [20] = "Eulmore",
        [21] = "Garlemald",
        [22] = "Old Sharlayan",
        [23] = "Thavnair",
        [24] = "Radz-at-Han",
        [25] = "Labyrinthos & Mothercrystal",
        [26] = "Mare Lamentorum (Lua)",
        [27] = "Elpis",
        [28] = "Ultima Thule",
        [29] = "Urqopacha",
        [30] = "Kozama'uka",
        [31] = "Yak T'el",
        [32] = "Shaaloani",
        [33] = "Heritage Found",
        [34] = "Living Memory & Alexandria",
        [35] = "Tuliyollal",
        [36] = "Solution Nine",
        [37] = "Jeuno & Occult Crescent",
        [1] = "Eorzea Clássica",
    };

    private void LoadStaticOptions()
    {
        Expressions.Add(new ExpressionOption(0, "Padrão (Neutra)")); // pt-BR key, translated at display time
        if (_bannerFacials != null)
        {
            foreach (var row in _bannerFacials)
            {
                if (row.RowId == 0) continue;
                var emoteName = row.Emote.ValueNullable?.Name.ExtractText();
                if (string.IsNullOrWhiteSpace(emoteName)) continue;
                if (row.RowId <= byte.MaxValue)
                {
                    Expressions.Add(new ExpressionOption((byte)row.RowId, emoteName, row.Emote.ValueNullable?.Icon ?? 0u));
                }
            }
        }

        if (_bannerBgs != null)
        {
            foreach (var row in _bannerBgs)
            {
                if (row.RowId == 0 || row.Image <= 0) continue;
                var name = row.Name.ExtractText();
                if (string.IsNullOrWhiteSpace(name))
                    name = Loc.T("Cenário #{0}", row.RowId);
                BannerBackgrounds.Add(new BannerBgOption((ushort)row.RowId, name, (uint)row.Image));
            }
        }

        if (_loadingImages != null)
        {
            // Fallback zone names from TerritoryType for any future patch LoadingImages
            var fallbackNames = new Dictionary<uint, string>();
            if (_territories != null)
            {
                foreach (var tt in _territories)
                {
                    var liId = tt.LoadingImage.RowId;
                    if (liId == 0 || fallbackNames.ContainsKey(liId)) continue;
                    var place = tt.PlaceName.ValueNullable?.Name.ExtractText();
                    var region = tt.PlaceNameRegion.ValueNullable?.Name.ExtractText();
                    var best = !string.IsNullOrWhiteSpace(place) ? place : region;
                    if (!string.IsNullOrWhiteSpace(best))
                        fallbackNames[liId] = best;
                }
            }

            foreach (var row in _loadingImages)
            {
                var fn = row.FileName.ExtractText();
                if (string.IsNullOrWhiteSpace(fn)) continue;

                var stdPath = $"ui/loadingimage/{fn}.tex";
                var hrPath = $"ui/loadingimage/{fn}_hr1.tex";
                // Prefer standard 1920x1080 .tex first (4x faster decode than 4K _hr1, identically sharp at 896x960!)
                var texPath = _dataManager.FileExists(stdPath) ? stdPath
                            : _dataManager.FileExists(hrPath) ? hrPath
                            : string.Empty;
                if (string.IsNullOrEmpty(texPath)) continue;

                var label = CuratedRegionNames.TryGetValue(row.RowId, out var curated)
                    ? Loc.T(curated)
                    : fallbackNames.TryGetValue(row.RowId, out var fb) ? fb : Loc.T("Região #{0}", row.RowId);

                RegionBackgrounds.Add(new RegionBgOption((ushort)row.RowId, label, texPath));
            }

            // Order nicely from iconic regions (Gridania/Limsa/Ul'dah/Ishgard -> Expansions)
            RegionBackgrounds.Sort((a, b) => a.RowId.CompareTo(b.RowId));
        }

        if (_charaCardBases != null)
        {
            foreach (var row in _charaCardBases)
            {
                if (row.RowId == 0 || row.Image <= 0) continue;
                var name = row.Name.ExtractText();
                if (string.IsNullOrWhiteSpace(name))
                    name = Loc.T("Placa #{0}", row.RowId);
                CharaCardBackgrounds.Add(new CharaCardBgOption((ushort)row.RowId, name, (uint)row.Image));
            }
        }

        if (_contentFinderConditions != null)
        {
            var seenDutyImgs = new HashSet<uint>();
            foreach (var row in _contentFinderConditions)
            {
                if (row.RowId == 0 || row.Image == 0) continue;
                var name = row.Name.ExtractText().Trim();
                if (string.IsNullOrWhiteSpace(name) || name.Contains('●')) continue;
                var ctName = row.ContentType.ValueNullable?.Name.ExtractText() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(ctName) || ctName.Contains('●')) continue;
                if (!seenDutyImgs.Add(row.Image)) continue;

                // Many ARR/HW duty names start with lowercase "the " in game data; capitalize first letter for cards.
                if (char.IsLower(name[0]))
                    name = char.ToUpperInvariant(name[0]) + name[1..];

                DutyBackgrounds.Add(new DutyBgOption(
                    row.RowId,
                    name,
                    row.Image,
                    (byte)Math.Min(row.ContentType.RowId, 255u),
                    row.ClassJobLevelRequired));
            }
            // Show newest / highest-level expansion duties first
            DutyBackgrounds.Sort((a, b) =>
            {
                var cmp = b.Level.CompareTo(a.Level);
                return cmp != 0 ? cmp : b.RowId.CompareTo(a.RowId);
            });
        }

        if (_adventures != null)
        {
            var seenVistaImgs = new HashSet<uint>();
            foreach (var row in _adventures)
            {
                if (row.IconDiscovered <= 0) continue;
                var iconId = (uint)row.IconDiscovered;
                var name = row.Name.ExtractText().Trim();
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (!seenVistaImgs.Add(iconId)) continue;
                var zone = row.PlaceName.ValueNullable?.Name.ExtractText().Trim() ?? string.Empty;
                SightseeingBackgrounds.Add(new SightseeingBgOption(row.RowId, name, zone, iconId));
            }
        }

        if (_materias != null && _items != null)
        {
            foreach (var row in _materias)
            {
                if (row.RowId == 0) continue;
                var statName = row.BaseParam.ValueNullable?.Name.ExtractText() ?? "Stat";
                for (byte g = 0; g < row.Item.Count && g < row.Value.Count; g++)
                {
                    var matItemId = row.Item[g].RowId;
                    if (matItemId == 0) continue;
                    var itemRow = _items.GetRowOrDefault(matItemId);
                    if (!itemRow.HasValue) continue;
                    _materiaByItemId[matItemId] = (
                        (ushort)row.RowId,
                        g,
                        statName,
                        row.Value[g],
                        (uint)itemRow.Value.Icon,
                        itemRow.Value.LevelItem.RowId,
                        row.BaseParam.RowId);
                }
            }
        }

        if (_emotes != null)
        {
            var seenEmotes = new HashSet<ushort>();
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in _emotes)
            {
                if (row.RowId == 0) continue;
                var name = row.Name.ExtractText();
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (row.ActionTimeline.Count == 0) continue;
                // Rows without an icon are internal variants (e.g. the extra "Change Pose" rows) that players never
                // see in the emote list; same-name duplicates are skipped too.
                if (row.Icon == 0) continue;
                if (!seenNames.Add(name)) continue;
                var cmd = row.TextCommand.ValueNullable?.Command.ExtractText() ?? string.Empty;

                // EmoteCategory 3 = "Expressions" (/smile, /grin, /pout...): facial timelines on their own slot.
                // Applying them through BaseOverride (body slot) does nothing visible, so they get their own list.
                if (row.EmoteCategory.RowId == ExpressionsEmoteCategory)
                {
                    ushort faceTl = 0;
                    for (var i = 0; i < row.ActionTimeline.Count && faceTl == 0; i++)
                        faceTl = (ushort)row.ActionTimeline[i].RowId;
                    if (faceTl == 0 || !seenEmotes.Add(faceTl)) continue;
                    var slot = _actionTimelines?.GetRowOrDefault(faceTl)?.Slot ?? (byte)0;
                    FacialEmotes.Add(new FacialEmoteOption(faceTl, slot, name, cmd, row.Icon));
                    continue;
                }

                var tlId = (ushort)row.ActionTimeline[0].RowId;
                if (tlId == 0 || !seenEmotes.Add(tlId)) continue;
                EmoteTimelines.Add(new EmoteTimelineOption(tlId, name, cmd, row.Icon, row.RowId));
                _emoteIdByTimeline[tlId] = row.RowId;
            }
            EmoteTimelines.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            var vfxScan = EmoteTimelines.Select(e => e.TimelineId).ToList();
            Task.Run(() => ScanEmoteVfx(vfxScan));
            FacialEmotes.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        }
    }

    private Dictionary<uint, ushort>? _bannerPoseByEmote;

    /// <summary>
    /// Portrait pose (BannerTimeline, type 11 = emote) that plays this emote, or 0. Most body emotes have one (224 of
    /// 268); played through SetPose the portrait system loops them natively, without fighting the emote controller.
    /// </summary>
    /// <summary>Emote that draws the weapon (Emote sheet flag): the stage must have it drawn or it gets re-sheathed mid-loop.</summary>
    public bool EmoteDrawsWeapon(uint emoteId)
        => _dataManager.GetExcelSheet<Lumina.Excel.Sheets.Emote>()?.GetRowOrDefault(emoteId)?.DrawsWeapon ?? false;

    /// <summary>
    /// True when a BannerTimeline portrait pose allows drawing the weapon in hand. Emote portrait poses (Type == 11,
    /// e.g. /tea, /joy, /dance) only draw weapons if their Emote row has DrawsWeapon == true; forcing ToggleDrawWeapon
    /// on non-weapon emotes in Examine jams the weapon horizontally through the emote hand.
    /// </summary>
    public bool BannerPoseAllowsWeaponDraw(ushort bannerTimelineId)
    {
        if (bannerTimelineId == 0 || _bannerTimelines == null) return false;
        var row = _bannerTimelines.GetRowOrDefault(bannerTimelineId);
        if (row == null) return true;
        if (row.Value.Type == 11)
            return row.Value.AdditionalData.RowId != 0 && EmoteDrawsWeapon(row.Value.AdditionalData.RowId);
        return true;
    }

    /// <summary>Emote row id for a BannerTimeline emote pose (Type == 11), or 0.</summary>
    public ushort GetEmoteIdForBannerPose(ushort bannerTimelineId)
    {
        if (bannerTimelineId == 0 || _bannerTimelines == null) return 0;
        var row = _bannerTimelines.GetRowOrDefault(bannerTimelineId);
        return row != null && row.Value.Type == 11 ? (ushort)row.Value.AdditionalData.RowId : (ushort)0;
    }

    public ushort GetBannerPoseForEmote(uint emoteId)
    {
        if (_bannerPoseByEmote == null)
        {
            _bannerPoseByEmote = new Dictionary<uint, ushort>();
            if (_bannerTimelines != null)
                foreach (var row in _bannerTimelines)
                    if (row.Type == 11 && row.AdditionalData.RowId != 0)
                        _bannerPoseByEmote.TryAdd(row.AdditionalData.RowId, (ushort)row.RowId);
            // Some emotes have two rows with the same name: targeted first (bannerPose=0, e.g. Dote #146,
            // All Saints' Charm #267) and untargeted second (real BannerTimeline pose: #147->37, #268->287).
            // Link the same-name sibling so the emote plays natively through CharaViewPortrait without fighting EmoteController.
            if (_emotes != null)
            {
                var bpByName = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase);
                foreach (var (eid, bp) in _bannerPoseByEmote)
                {
                    var nm = _emotes.GetRowOrDefault(eid)?.Name.ExtractText();
                    if (!string.IsNullOrWhiteSpace(nm)) bpByName.TryAdd(nm, bp);
                }
                foreach (var e in _emotes)
                {
                    if (e.RowId == 0 || _bannerPoseByEmote.ContainsKey(e.RowId)) continue;
                    var nm = e.Name.ExtractText();
                    if (!string.IsNullOrWhiteSpace(nm) && bpByName.TryGetValue(nm, out var bp))
                        _bannerPoseByEmote.TryAdd(e.RowId, bp);
                }
            }
        }
        return _bannerPoseByEmote.TryGetValue(emoteId, out var pose) ? pose : (ushort)0;
    }

    private readonly Dictionary<ushort, HashSet<ushort>> _emoteTimelineSets = new();

    /// <summary>
    /// Every ActionTimeline an emote can put on the body (loop, intro, sitting/ground variants, and same-name
    /// untargeted siblings), keyed by its main timeline. Used to tell "our emote is playing" apart from a fallback.
    /// </summary>
    public HashSet<ushort> GetEmoteTimelineSet(ushort mainTimelineId)
    {
        if (_emoteTimelineSets.TryGetValue(mainTimelineId, out var set)) return set;
        set = new HashSet<ushort> { mainTimelineId };
        var emoteId = GetEmoteIdForTimeline(mainTimelineId);
        if (emoteId != 0 && _emotes?.GetRowOrDefault(emoteId) is { } row)
        {
            for (var i = 0; i < row.ActionTimeline.Count; i++)
                if (row.ActionTimeline[i].RowId != 0) set.Add((ushort)row.ActionTimeline[i].RowId);
            var nm = row.Name.ExtractText();
            if (!string.IsNullOrWhiteSpace(nm))
            {
                foreach (var sib in _emotes)
                {
                    if (sib.RowId == 0 || sib.RowId == emoteId) continue;
                    if (!string.Equals(sib.Name.ExtractText(), nm, StringComparison.OrdinalIgnoreCase)) continue;
                    for (var i = 0; i < sib.ActionTimeline.Count; i++)
                        if (sib.ActionTimeline[i].RowId != 0) set.Add((ushort)sib.ActionTimeline[i].RowId);
                }
            }
        }
        _emoteTimelineSets[mainTimelineId] = set;
        return set;
    }

    private volatile HashSet<ushort> _emotesWithVfx = new();

    /// <summary>True when the emote's timelines spawn visual effects (which the 3D stage can't show).</summary>
    public bool EmoteHasVfx(ushort mainTimelineId) => _emotesWithVfx.Contains(mainTimelineId);

    /// <summary>
    /// Background scan: an emote has VFX when its action timeline (.tmb) or animation (.pap, with its embedded
    /// timeline; Hyur midlander male as the reference skeleton) contains a C012 "VFX" node.
    /// </summary>
    private void ScanEmoteVfx(List<ushort> mainTimelines)
    {
        try
        {
            var marker = "C012"u8.ToArray();
            var result = new HashSet<ushort>();
            foreach (var main in mainTimelines)
            {
                // own list (not the main-thread GetEmoteTimelineSet cache): this runs on a worker thread
                var timelines = new List<uint> { main };
                var emoteId = _emoteIdByTimeline.TryGetValue(main, out var eid) ? eid : 0u;
                if (emoteId != 0 && _emotes?.GetRowOrDefault(emoteId) is { } row)
                    for (var i = 0; i < row.ActionTimeline.Count; i++)
                        if (row.ActionTimeline[i].RowId != 0) timelines.Add(row.ActionTimeline[i].RowId);
                foreach (var tl in timelines.Distinct())
                {
                    var key = GetActionTimelineKey(tl);
                    if (key == "?" || string.IsNullOrEmpty(key)) continue;
                    var hit = false;
                    foreach (var path in new[] { $"chara/action/{key}.tmb", $"chara/human/c0101/animation/a0001/bt_common/{key}.pap" })
                    {
                        var data = _dataManager.GetFile(path)?.Data;
                        if (data != null && data.AsSpan().IndexOf(marker) >= 0) { hit = true; break; }
                    }
                    if (hit) { result.Add(main); break; }
                }
            }
            _emotesWithVfx = result;
            _log.Debug($"[Gearlight] Emotes com efeitos visuais: {result.Count}/{mainTimelines.Count}");
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "[Gearlight] Falha ao detectar emotes com efeitos visuais");
        }
    }

    public string GetActionTimelineKey(uint timelineId) =>
        _actionTimelines?.GetRowOrDefault(timelineId)?.Key.ExtractText() ?? "?";

    public ushort GetLoadingImageIdForTerritory(uint territoryTypeId)
    {
        if (territoryTypeId == 0 || _territories == null) return 0;
        var tt = _territories.GetRowOrDefault(territoryTypeId);
        if (!tt.HasValue) return 0;
        var liId = tt.Value.LoadingImage.RowId;
        if (liId == 0 || !RegionBackgrounds.Any(r => r.RowId == liId)) return 0;
        return (ushort)liId;
    }

    public string GetRegionNameById(ushort regionId)
    {
        return RegionBackgrounds.FirstOrDefault(r => r.RowId == regionId)?.Name ?? Loc.T("Região #{0}", regionId);
    }

    /// <summary>The player's current Grand Company (1 Maelstrom, 2 Twin Adder, 3 Immortal Flames; 0 = none / not loaded).</summary>
    public byte CurrentGrandCompanyId
    {
        get
        {
            try { return _playerState.IsLoaded ? (byte)_playerState.GrandCompany.RowId : (byte)0; }
            catch { return 0; }
        }
    }

    /// <summary>The job's signature colour (as on the Jobs list).</summary>
    public Vector3 GetJobAccentColor(uint classJobId)
    {
        var role = _classJobs?.GetRowOrDefault(classJobId)?.Role ?? 0;
        var c = GetJobColor(classJobId, GetRoleCategory(classJobId, role));
        return new Vector3(c.X, c.Y, c.Z);
    }

    public unsafe JobExpInfo? GetJobExpInfo(uint classJobId)
    {
        if (classJobId == 0) return null;
        var ps = PlayerState.Instance();
        if (ps == null) return null;

        var level = ps->GetClassJobLevel((int)classJobId, false);
        var cjRow = _classJobs?.GetRowOrDefault(classJobId);
        var isLimited = cjRow?.IsLimitedJob ?? false;
        var maxLevel = isLimited ? 80 : (ps->MaxLevel > 0 ? (int)ps->MaxLevel : 100);

        if (level <= 0 || level >= maxLevel)
        {
            return new JobExpInfo(level, maxLevel, false, 0, 0, ps->BaseRestedExperience);
        }

        var expIdx = cjRow?.ExpArrayIndex ?? -1;
        var currentExp = expIdx >= 0 && expIdx < ps->ClassJobExperience.Length
            ? ps->ClassJobExperience[expIdx]
            : 0;
        var expToNext = _paramGrow?.GetRowOrDefault((uint)level)?.ExpToNext ?? 0;

        if (expToNext <= 0)
        {
            return new JobExpInfo(level, maxLevel, false, 0, 0, ps->BaseRestedExperience);
        }

        return new JobExpInfo(level, maxLevel, true, Math.Max(0, currentExp), expToNext, ps->BaseRestedExperience);
    }

    /// <summary>
    /// Every job of the account for the class overview: combat jobs (rows with a JobIndex) plus crafters and gatherers,
    /// with their shared class/job level and EXP. Ordered like the game's own lists (UIPriority).
    /// </summary>
    public List<JobOverviewEntry> GetJobsOverview()
    {
        var list = new List<JobOverviewEntry>();
        if (_classJobs == null) return list;
        foreach (var row in _classJobs.OrderBy(r => r.UIPriority))
        {
            var id = row.RowId;
            if (row.ExpArrayIndex < 0) continue;
            JobOverviewGroup group;
            if (id is >= 8 and <= 15) group = JobOverviewGroup.Crafter;
            else if (id is >= 16 and <= 18) group = JobOverviewGroup.Gatherer;
            else if (row.JobIndex == 0) continue; // base classes share their job's level: show the job only
            else group = row.Role switch
            {
                1 => JobOverviewGroup.Tank,
                4 => JobOverviewGroup.Healer,
                2 => JobOverviewGroup.Melee,
                _ => row.PrimaryStat == 2 ? JobOverviewGroup.Ranged : JobOverviewGroup.Caster,
            };
            var exp = GetJobExpInfo(id);
            list.Add(new JobOverviewEntry(id, CapitalizeJob(row.Name.ExtractText()), row.Abbreviation.ExtractText().ToUpperInvariant(),
                GetJobIconId(id), group, exp?.Level ?? 0, exp));
        }
        return list;
    }

    public static JobRoleCategory GetRoleCategory(uint classJobId, byte role)
    {
        // DoH (8..15) and DoL (16..18)
        if (classJobId is >= 8 and <= 18)
            return JobRoleCategory.CrafterGatherer;

        return role switch
        {
            1 => JobRoleCategory.Tank,
            4 => JobRoleCategory.Healer,
            2 or 3 => JobRoleCategory.Dps,
            _ => JobRoleCategory.CrafterGatherer,
        };
    }

    private static readonly (InventoryType Type, string Label)[] OwnedContainers =
    [
        (InventoryType.EquippedItems, "Equipado"),
        (InventoryType.Inventory1, "Inventário"), (InventoryType.Inventory2, "Inventário"),
        (InventoryType.Inventory3, "Inventário"), (InventoryType.Inventory4, "Inventário"),
        (InventoryType.ArmoryMainHand, "Armoury Chest"), (InventoryType.ArmoryOffHand, "Armoury Chest"),
        (InventoryType.ArmoryHead, "Armoury Chest"), (InventoryType.ArmoryBody, "Armoury Chest"),
        (InventoryType.ArmoryHands, "Armoury Chest"), (InventoryType.ArmoryLegs, "Armoury Chest"),
        (InventoryType.ArmoryFeets, "Armoury Chest"), (InventoryType.ArmoryEar, "Armoury Chest"),
        (InventoryType.ArmoryNeck, "Armoury Chest"), (InventoryType.ArmoryWrist, "Armoury Chest"),
        (InventoryType.ArmoryRings, "Armoury Chest"),
        (InventoryType.SaddleBag1, "Saddlebag"), (InventoryType.SaddleBag2, "Saddlebag"),
        (InventoryType.PremiumSaddleBag1, "Saddlebag"), (InventoryType.PremiumSaddleBag2, "Saddlebag"),
        (InventoryType.RetainerPage1, "Retainer"), (InventoryType.RetainerPage2, "Retainer"),
        (InventoryType.RetainerPage3, "Retainer"), (InventoryType.RetainerPage4, "Retainer"),
        (InventoryType.RetainerPage5, "Retainer"), (InventoryType.RetainerPage6, "Retainer"),
        (InventoryType.RetainerPage7, "Retainer"), (InventoryType.RetainerEquippedItems, "Retainer"),
    ];

    private Dictionary<uint, uint>? _cabinetByItem;
    private readonly Dictionary<uint, List<string>> _locationCache = new();
    private DateTime _locationCacheAt = DateTime.MinValue;

    /// <summary>
    /// Where the player has this item (localized labels, distinct): equipped, inventory, Armoury Chest, saddlebag,
    /// the last opened retainer, Glamour Dresser and Armoire. Saddlebag / retainer / dresser are only known after the
    /// game loaded them this session (opened once). Cached for a second. Main thread.
    /// </summary>
    private HashSet<uint>? _ownedIds;
    private DateTime _ownedIdsAt = DateTime.MinValue;

    /// <summary>
    /// Every item id the player has anywhere <see cref="FindItemLocations"/> looks (containers, Glamour Dresser,
    /// Armoire), in one pass — for filtering thousands of items at once. Cached for 2 s. Main thread.
    /// </summary>
    public unsafe HashSet<uint> GetOwnedItemIds()
    {
        if (_ownedIds != null && DateTime.UtcNow - _ownedIdsAt < TimeSpan.FromSeconds(2)) return _ownedIds;
        var set = new HashSet<uint>();
        try
        {
            var inv = InventoryManager.Instance();
            if (inv != null)
                foreach (var (type, _) in OwnedContainers)
                {
                    var c = inv->GetInventoryContainer(type);
                    if (c == null || !c->IsLoaded) continue;
                    for (var i = 0; i < c->Size; i++)
                    {
                        var slot = c->GetInventorySlot(i);
                        if (slot != null && slot->ItemId != 0) set.Add(slot->ItemId % 1_000_000);
                    }
                }
            var mirage = MirageManager.Instance();
            if (mirage != null)
                foreach (var id in mirage->PrismBoxItemIds)
                    if (id != 0) set.Add(id % 500_000);
            EnsureCabinetMap();
            var ui = UIState.Instance();
            if (ui != null && ui->Cabinet.IsCabinetLoaded())
                foreach (var (item, cabinetId) in _cabinetByItem!)
                    if (ui->Cabinet.IsItemInCabinet(cabinetId)) set.Add(item);
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "[Gearlight] Owned item scan failed.");
        }
        _ownedIds = set;
        _ownedIdsAt = DateTime.UtcNow;
        return set;
    }

    public unsafe List<string> FindItemLocations(uint itemId)
    {
        if (DateTime.UtcNow - _locationCacheAt > TimeSpan.FromSeconds(1))
        {
            _locationCache.Clear();
            _locationCacheAt = DateTime.UtcNow;
        }
        if (_locationCache.TryGetValue(itemId, out var cached)) return cached;

        var labels = new List<string>();
        void Add(string label)
        {
            var l = Loc.T(label);
            if (!labels.Contains(l)) labels.Add(l);
        }

        try
        {
            var inv = InventoryManager.Instance();
            if (inv != null && itemId > 0)
            {
                foreach (var (type, label) in OwnedContainers)
                {
                    var c = inv->GetInventoryContainer(type);
                    if (c == null || !c->IsLoaded) continue;
                    for (var i = 0; i < c->Size; i++)
                    {
                        var slot = c->GetInventorySlot(i);
                        if (slot != null && slot->ItemId % 1_000_000 == itemId)
                        {
                            Add(label);
                            break;
                        }
                    }
                }
            }

            var mirage = MirageManager.Instance();
            if (mirage != null)
                foreach (var id in mirage->PrismBoxItemIds)
                    if (id != 0 && id % 500_000 == itemId)
                    {
                        Add("Glamour Dresser");
                        break;
                    }

            EnsureCabinetMap();
            var ui = UIState.Instance();
            if (ui != null && _cabinetByItem!.TryGetValue(itemId, out var cabinetId)
                && ui->Cabinet.IsCabinetLoaded() && ui->Cabinet.IsItemInCabinet(cabinetId))
                Add("Armoire");
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "[Gearlight] Item location lookup failed.");
        }

        _locationCache[itemId] = labels;
        return labels;
    }

    private void EnsureCabinetMap()
    {
        if (_cabinetByItem != null) return;
        _cabinetByItem = new Dictionary<uint, uint>();
        var cabinet = _dataManager.GetExcelSheet<Lumina.Excel.Sheets.Cabinet>();
        if (cabinet != null)
            foreach (var row in cabinet)
                if (row.Item.RowId != 0) _cabinetByItem[row.Item.RowId] = row.RowId;
    }

    /// <summary>
    /// Where a piece can come from for a Glamour Plate: its Glamour Dresser (prism box) index or its Armoire (cabinet)
    /// id; null when it is in neither. The Dresser is only known after its window was opened once this session.
    /// </summary>
    public unsafe (AgentMiragePrismMiragePlateData.ItemSource Source, uint SourceId)? FindGlamourSource(uint itemId)
    {
        itemId %= 1_000_000;
        if (itemId == 0) return null;
        try
        {
            var mirage = MirageManager.Instance();
            if (mirage != null)
            {
                var ids = mirage->PrismBoxItemIds;
                for (var i = 0; i < ids.Length; i++)
                    if (ids[i] != 0 && ids[i] % 500_000 == itemId)
                        return (AgentMiragePrismMiragePlateData.ItemSource.PrismBox, (uint)i);
            }
            EnsureCabinetMap();
            var ui = UIState.Instance();
            if (ui != null && _cabinetByItem!.TryGetValue(itemId, out var cabinetId)
                && ui->Cabinet.IsCabinetLoaded() && ui->Cabinet.IsItemInCabinet(cabinetId))
                return (AgentMiragePrismMiragePlateData.ItemSource.Cabinet, cabinetId);
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "[Gearlight] Glamour source lookup failed.");
        }
        return null;
    }

    private static readonly (InventoryType Type, int Slot)[] ArmouryPages =
    [
        (InventoryType.ArmoryMainHand, 0), (InventoryType.ArmoryOffHand, 1), (InventoryType.ArmoryHead, 2),
        (InventoryType.ArmoryBody, 3), (InventoryType.ArmoryHands, 4), (InventoryType.ArmoryLegs, 6),
        (InventoryType.ArmoryFeets, 7), (InventoryType.ArmoryEar, 8), (InventoryType.ArmoryNeck, 9),
        (InventoryType.ArmoryWrist, 10), (InventoryType.ArmoryRings, 11),
    ];

    /// <summary>
    /// Armoury Chest (+ inventory) cleanup: every piece no gearset uses, sorted into outdated / upgrade / no gearset,
    /// plus how full each Armoury page is. A gearset "uses" as many copies of an item as it holds (two identical
    /// rings). Main thread.
    /// </summary>
    public unsafe CleanupReport BuildCleanupReport()
    {
        var items = new List<CleanupItem>();
        var pages = new List<ArmouryPage>();
        var inv = InventoryManager.Instance();
        var module = RaptureGearsetModule.Instance();
        var ps = PlayerState.Instance();
        if (inv == null || module == null || _items == null) return new CleanupReport(items, pages, 0);
        EnsureCabinetMap();

        // gearsets: job, level and item level per slot; copies of each item they use (HQ counts as its own key)
        var sets = new List<(byte Job, int Level, int[] Ilvl)>();
        var used = new Dictionary<uint, int>();
        for (var i = 0; i < 100; i++)
        {
            if (!module->IsValidGearset(i)) continue;
            var e = module->GetGearset(i);
            if (e == null || (e->Flags & RaptureGearsetModule.GearsetFlag.Exists) == 0) continue;
            var ilvl = new int[14];
            var counts = new Dictionary<uint, int>();
            var gsItems = e->Items;
            for (var s = 0; s < 14 && s < gsItems.Length; s++)
            {
                var raw = gsItems[s].ItemId;
                if (raw == 0) continue;
                counts[raw] = counts.GetValueOrDefault(raw) + 1;
                ilvl[s] = (int)(_items.GetRowOrDefault(raw % 1_000_000)?.LevelItem.RowId ?? 0);
            }
            foreach (var (k, n) in counts) used[k] = Math.Max(used.GetValueOrDefault(k), n);
            sets.Add((e->ClassJob, ps != null ? ps->GetClassJobLevel(e->ClassJob, false) : 0, ilvl));
        }

        var containers = ArmouryPages.Select(p => p.Type)
            .Concat([InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4]);
        var owned = new Dictionary<uint, int>();
        var entries = new List<(InventoryType Type, int Slot, uint Key, uint BaseId, bool Hq, int Materia)>();
        foreach (var type in containers)
        {
            var c = inv->GetInventoryContainer(type);
            if (c == null || !c->IsLoaded) continue;
            var count = 0;
            for (var i = 0; i < c->Size; i++)
            {
                var it = c->GetInventorySlot(i);
                if (it == null || it->ItemId == 0) continue;
                count++;
                var baseId = it->ItemId % 1_000_000;
                var hq = it->IsHighQuality() || it->ItemId >= 1_000_000;
                if (type is >= InventoryType.Inventory1 and <= InventoryType.Inventory4 && GetEquipSlotIndex(baseId) is < 0 or 13)
                    continue; // only gear from the bags
                var key = baseId + (hq ? 1_000_000u : 0u);
                owned[key] = owned.GetValueOrDefault(key) + 1;
                var mat = 0;
                for (byte m = 0; m < 5; m++) if (it->GetMateriaId(m) != 0) mat++;
                entries.Add((type, i, key, baseId, hq, mat));
            }
            var page = Array.FindIndex(ArmouryPages, p => p.Type == type);
            if (page >= 0) pages.Add(new ArmouryPage(type, ArmouryPages[page].Slot, count, c->Size));
        }

        // copies kept for glamour: Glamour Dresser (only known once its window was opened this session) and Armoire
        var dresser = new HashSet<uint>();
        var mirage = MirageManager.Instance();
        if (mirage != null)
            foreach (var id in mirage->PrismBoxItemIds)
                if (id != 0) dresser.Add(id % 500_000);
        var cabinetUi = UIState.Instance();
        var cabinetLoaded = cabinetUi != null && cabinetUi->Cabinet.IsCabinetLoaded();

        var seen = new Dictionary<uint, int>();
        var inGearsets = 0;
        foreach (var (type, slot, key, baseId, hq, mat) in entries)
        {
            seen[key] = seen.GetValueOrDefault(key) + 1;
            if (seen[key] <= used.GetValueOrDefault(key))
            {
                inGearsets++;
                continue;
            }
            if (_items.GetRowOrDefault(baseId) is not { } row) continue;
            var equipSlot = GetEquipSlotIndex(baseId);
            if (equipSlot is < 0 or 13) continue;
            var itemIlvl = (int)row.LevelItem.RowId;
            var levelEquip = row.LevelEquip;

            // gearsets whose job can wear it, and what they have in that slot (rings: the weaker of the two)
            CleanupKind kind;
            string reason;
            var wearers = sets.Where(s => IsJobInCategoryRow(row.ClassJobCategory.RowId, s.Job)).ToList();
            if (wearers.Count == 0)
            {
                kind = CleanupKind.NoGearset;
                reason = Loc.T("Nenhum gearset de um job que pode usar esta peça.");
            }
            else
            {
                int SlotIlvl(int[] il) => equipSlot is 11 or 12 ? Math.Min(il[11], il[12]) : il[equipSlot];
                var better = wearers.Where(s => itemIlvl > SlotIlvl(s.Ilvl)).ToList();
                if (better.Count > 0)
                {
                    kind = CleanupKind.Upgrade;
                    var b = better.OrderBy(s => SlotIlvl(s.Ilvl)).First();
                    reason = b.Level < levelEquip
                        ? Loc.T("Melhor que o gearset de {0} (ILV {1}), quando ele chegar ao nível {2}.", JobAbbr(b.Job), SlotIlvl(b.Ilvl), levelEquip)
                        : Loc.T("Melhor que o gearset de {0} (ILV {1} nesse slot).", JobAbbr(b.Job), SlotIlvl(b.Ilvl));
                }
                else
                {
                    kind = CleanupKind.Outdated;
                    var jobs = string.Join(", ", wearers.Select(s => JobAbbr(s.Job)).Distinct().Take(4));
                    reason = Loc.T("Superada: {0} já usa ILV {1}+ nesse slot.", jobs, wearers.Min(s => SlotIlvl(s.Ilvl)));
                }
            }

            items.Add(new CleanupItem(type, slot, baseId, hq, row.Name.ExtractText(), row.Icon, row.Rarity, itemIlvl,
                equipSlot, mat, _cabinetByItem!.ContainsKey(baseId), owned.GetValueOrDefault(key) > 1, kind, reason,
                InDresser: dresser.Contains(baseId),
                InArmoire: cabinetLoaded && _cabinetByItem.TryGetValue(baseId, out var cab) && cabinetUi->Cabinet.IsItemInCabinet(cab)));
        }

        items.Sort((a, b) => a.Kind != b.Kind ? a.Kind.CompareTo(b.Kind) : a.ItemLevel.CompareTo(b.ItemLevel));
        return new CleanupReport(items, pages, inGearsets);
    }

    /// <summary>
    /// Full name of the local player's Free Company (the HUD shows only its tag); null when not in one or the game
    /// hasn't loaded the FC info yet.
    /// </summary>
    public unsafe string? GetLocalFreeCompanyName()
    {
        try
        {
            var info = InfoModule.Instance();
            if (info == null) return null;
            var fc = (InfoProxyFreeCompany*)info->GetInfoProxyById(InfoProxyId.FreeCompany);
            if (fc == null || fc->Id == 0) return null;
            var name = fc->NameString;
            return string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        }
        catch
        {
            return null;
        }
    }

    private string JobAbbr(byte job) => _classJobs?.GetRowOrDefault(job)?.Abbreviation.ExtractText() is { Length: > 0 } a ? a : "?";

    private List<string>? _discardLabels;

    /// <summary>The item context menu's "Discard" entry in the client language (Addon rows whose English text is "Discard").</summary>
    public IReadOnlyList<string> GetDiscardMenuLabels()
    {
        if (_discardLabels != null) return _discardLabels;
        _discardLabels = new List<string>();
        try
        {
            var en = _dataManager.GetExcelSheet<Addon>(Dalamud.Game.ClientLanguage.English);
            var local = _dataManager.GetExcelSheet<Addon>();
            if (en != null && local != null)
                foreach (var row in en)
                    if (row.Text.ExtractText() == "Discard"
                        && local.GetRowOrDefault(row.RowId) is { } l && l.Text.ExtractText() is { Length: > 0 } t && !_discardLabels.Contains(t))
                        _discardLabels.Add(t);
            _log.Information($"[Gearlight] Limpeza: rótulos de descarte = {string.Join(" | ", _discardLabels)}");
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "[Gearlight] Limpeza: rótulo de descarte não encontrado.");
        }
        return _discardLabels;
    }

    /// <summary>Raw BGRA pixels of an icon (hi-res when available), or null. Also called from a background thread (IconCutoutCache template).</summary>
    public (byte[] Bgra, int Width, int Height)? GetIconPixels(uint iconId)
    {
        if (iconId == 0) return null;
        var folder = iconId / 1000 * 1000;
        var tex = _dataManager.GetFile<Lumina.Data.Files.TexFile>($"ui/icon/{folder:D6}/{iconId:D6}_hr1.tex")
                  ?? _dataManager.GetFile<Lumina.Data.Files.TexFile>($"ui/icon/{folder:D6}/{iconId:D6}.tex");
        if (tex == null) return null;
        int w = tex.Header.Width, h = tex.Header.Height;
        var px = tex.ImageData;
        if (w <= 0 || h <= 0 || px == null || px.Length < w * h * 4) return null;
        return (px, w, h);
    }

    private readonly Dictionary<uint, uint> _jobEmblemCache = new();

    /// <summary>
    /// Job "emblem" icon: the job's Soul Crystal; classes without one (base classes, crafters, gatherers) use their
    /// starting main-hand weapon/tool instead. 0 when nothing is available.
    /// </summary>
    public uint GetJobEmblemIcon(uint classJobId)
    {
        if (_jobEmblemCache.TryGetValue(classJobId, out var cached)) return cached;
        uint icon = 0;
        var row = _classJobs?.GetRowOrDefault(classJobId);
        if (row is { } cj)
        {
            icon = cj.ItemSoulCrystal.ValueNullable?.Icon ?? 0;
            if (icon == 0) icon = cj.ItemStartingWeaponMainHand.ValueNullable?.Icon ?? 0;
        }
        _jobEmblemCache[classJobId] = icon;
        return icon;
    }

    /// <summary>Signature accent color per job (identity in the Jobs list); falls back to the role color.</summary>
    public static Vector4 GetJobColor(uint classJobId, JobRoleCategory role)
    {
        Vector3? c = classJobId switch
        {
            1 or 19 => new(0.55f, 0.78f, 1.00f),  // Gladiator / Paladin — azure
            3 or 21 => new(0.88f, 0.28f, 0.22f),  // Marauder / Warrior — crimson
            32 => new(0.70f, 0.24f, 0.56f),       // Dark Knight — dark magenta
            37 => new(0.32f, 0.74f, 0.80f),       // Gunbreaker — steel teal
            6 or 24 => new(0.82f, 0.96f, 0.72f),  // Conjurer / White Mage — white-green
            28 => new(0.36f, 0.82f, 0.72f),       // Scholar — teal
            33 => new(0.98f, 0.82f, 0.40f),       // Astrologian — gold
            40 => new(0.45f, 0.86f, 0.98f),       // Sage — cyan
            2 or 20 => new(0.98f, 0.62f, 0.24f),  // Pugilist / Monk — orange
            4 or 22 => new(0.44f, 0.52f, 0.98f),  // Lancer / Dragoon — indigo
            29 or 30 => new(0.86f, 0.24f, 0.40f), // Rogue / Ninja — crimson pink
            34 => new(0.96f, 0.40f, 0.26f),       // Samurai — vermilion
            39 => new(0.64f, 0.36f, 0.90f),       // Reaper — purple
            41 => new(0.44f, 0.84f, 0.40f),       // Viper — serpent green
            5 or 23 => new(0.64f, 0.84f, 0.34f),  // Archer / Bard — leaf green
            31 => new(0.82f, 0.68f, 0.40f),       // Machinist — brass
            38 => new(0.98f, 0.56f, 0.72f),       // Dancer — rose
            7 or 25 => new(0.60f, 0.40f, 0.94f),  // Thaumaturge / Black Mage — arcane violet
            26 or 27 => new(0.32f, 0.82f, 0.48f), // Arcanist / Summoner — emerald
            35 => new(0.94f, 0.28f, 0.34f),       // Red Mage — red
            36 => new(0.34f, 0.58f, 0.98f),       // Blue Mage — blue
            42 => new(0.96f, 0.72f, 0.88f),       // Pictomancer — pastel pink
            8 => new(0.76f, 0.56f, 0.34f),        // Carpenter — wood
            9 => new(0.90f, 0.48f, 0.24f),        // Blacksmith — forge
            10 => new(0.70f, 0.74f, 0.80f),       // Armorer — steel
            11 => new(0.98f, 0.80f, 0.38f),       // Goldsmith — gold
            12 => new(0.74f, 0.52f, 0.34f),       // Leatherworker — leather
            13 => new(0.88f, 0.72f, 0.94f),       // Weaver — silk
            14 => new(0.52f, 0.88f, 0.74f),       // Alchemist — potion
            15 => new(0.98f, 0.70f, 0.42f),       // Culinarian — warm
            16 => new(0.66f, 0.68f, 0.74f),       // Miner — stone
            17 => new(0.52f, 0.84f, 0.42f),       // Botanist — green
            18 => new(0.38f, 0.68f, 0.96f),       // Fisher — water
            _ => null,
        };
        return c is { } v ? new Vector4(v, 1f) : GetRoleColor(role);
    }

    public static Vector4 GetRoleColor(JobRoleCategory role) => role switch
    {
        JobRoleCategory.Tank => new Vector4(0.28f, 0.56f, 0.96f, 1.0f),
        JobRoleCategory.Healer => new Vector4(0.28f, 0.80f, 0.48f, 1.0f),
        JobRoleCategory.Dps => new Vector4(0.88f, 0.30f, 0.32f, 1.0f),
        JobRoleCategory.CrafterGatherer => new Vector4(0.76f, 0.58f, 0.96f, 1.0f),
        _ => new Vector4(0.86f, 0.72f, 0.40f, 1.0f),
    };

    public static Vector4 GetRarityColor(byte rarity) => rarity switch
    {
        2 => new Vector4(0.36f, 0.88f, 0.45f, 1.0f), // Uncommon Green
        3 => new Vector4(0.35f, 0.66f, 1.00f, 1.0f), // Rare Blue
        4 => new Vector4(0.74f, 0.48f, 1.00f, 1.0f), // Relic / Ultimate Purple
        7 => new Vector4(1.00f, 0.53f, 0.78f, 1.0f), // Aetherial Pink
        _ => new Vector4(0.86f, 0.86f, 0.88f, 1.0f), // Common
    };

    public static uint GetJobIconId(uint classJobId) => classJobId > 0 ? 62100u + classJobId : 62100u;

    public unsafe List<GearsetInfo> GetGearsets()
    {
        var list = new List<GearsetInfo>();
        var module = RaptureGearsetModule.Instance();
        if (module == null) return list;

        var playerState = PlayerState.Instance();
        var currentId = module->CurrentGearsetIndex;
        var liveJob = playerState != null ? playerState->CurrentClassJobId : (byte)0;

        for (var i = 0; i < 100; i++)
        {
            if (!module->IsValidGearset(i)) continue;
            var entry = module->GetGearset(i);
            if (entry == null) continue;
            if ((entry->Flags & RaptureGearsetModule.GearsetFlag.Exists) == 0) continue;

            var name = entry->NameString;
            if (string.IsNullOrWhiteSpace(name)) name = $"Gearset #{i + 1}";

            var classJobId = entry->ClassJob;
            var jobRow = _classJobs?.GetRowOrDefault(classJobId);
            var jobAbbr = jobRow?.Abbreviation.ExtractText() ?? "ADV";
            var jobName = jobRow?.Name.ExtractText() ?? "Adventurer";
            var role = jobRow.HasValue ? GetRoleCategory(classJobId, jobRow.Value.Role) : JobRoleCategory.Dps;

            var jobLevel = 0;
            if (playerState != null && classJobId > 0)
            {
                jobLevel = playerState->GetClassJobLevel(classJobId, false);
            }

            uint iconId = GetJobIconId(classJobId);
            var nativeIcon = module->GetClassJobIconForGearset(i);
            if (nativeIcon > 0) iconId = (uint)nativeIcon;

            // equipping another job's weapon by hand keeps the old gearset index: it only counts as worn on its own job
            var isEquipped = i == currentId && (liveJob == 0 || classJobId == liveJob);
            var slots = isEquipped ? ReadLiveEquippedSlots() : ReadGearsetSlots(entry);

            var glasses0 = entry->GlassesIds.Length > 0 ? entry->GlassesIds[0] : (ushort)0;
            var glasses1 = entry->GlassesIds.Length > 1 ? entry->GlassesIds[1] : (ushort)0;
            if (isEquipped && GetLiveGlasses() is { } liveGlasses) (glasses0, glasses1) = liveGlasses;

            list.Add(new GearsetInfo(
                Id: i,
                Name: name,
                ClassJobId: classJobId,
                JobAbbreviation: jobAbbr.ToUpperInvariant(),
                JobName: CapitalizeJob(jobName),
                JobLevel: jobLevel,
                ItemLevel: entry->ItemLevel,
                JobIconId: iconId,
                Role: role,
                GlamourPlateLink: entry->GlamourSetLink,
                IsEquipped: isEquipped,
                HeadgearVisible: (entry->Flags & RaptureGearsetModule.GearsetFlag.HeadgearVisible) != 0,
                WeaponsVisible: (entry->Flags & RaptureGearsetModule.GearsetFlag.WeaponsVisible) != 0,
                VisorEnabled: (entry->Flags & RaptureGearsetModule.GearsetFlag.VisorEnabled) != 0,
                Slots: slots,
                GlassesId0: glasses0,
                GlassesId1: glasses1));
        }

        // Playing a job that has no gearset (e.g. a freshly unlocked one): show the worn gear as a provisional entry
        // so the stage, HUD and "create gearset" button reflect what the player is actually wearing.
        if (liveJob > 0 && !list.Any(g => g.IsEquipped))
        {
            var (jobName, jobAbbr, iconId, role) = GetJobInfo(liveJob);
            var slots = ReadLiveEquippedSlots();
            var (liveG0, liveG1) = GetLiveGlasses() ?? ((ushort)0, (ushort)0);
            var gear = slots.Where(sl => sl.ItemId != 0 && sl.SlotIndex != 5 && sl.SlotIndex != 13).ToList();
            var ilv = gear.Sum(sl => (int)sl.ItemLevel);
            if (!slots.Any(sl => sl.SlotIndex == 1 && sl.ItemId != 0))
                ilv += (int)(slots.FirstOrDefault(sl => sl.SlotIndex == 0)?.ItemLevel ?? 0);
            list.Add(new GearsetInfo(
                Id: NoGearsetId,
                Name: Loc.T("Sem gearset"),
                ClassJobId: liveJob,
                JobAbbreviation: jobAbbr,
                JobName: jobName,
                JobLevel: playerState->GetClassJobLevel(liveJob, false),
                ItemLevel: (short)(ilv / 12),
                JobIconId: iconId,
                Role: role,
                GlamourPlateLink: 0,
                IsEquipped: true,
                HeadgearVisible: true,
                WeaponsVisible: true,
                VisorEnabled: false,
                Slots: slots,
                GlassesId0: liveG0,
                GlassesId1: liveG1));
        }

        return list;
    }

    /// <summary>Id of the provisional entry shown when the current job has no gearset.</summary>
    public const int NoGearsetId = -200;

    /// <summary>Creates a gearset from the worn gear (like the game's "+" button). Returns the new id or -1.</summary>
    public unsafe int CreateGearsetFromWorn()
    {
        try
        {
            var module = RaptureGearsetModule.Instance();
            if (module == null) return -1;
            return module->CreateGearset();
        }
        catch (Exception ex)
        {
            _log.Error(ex, "Falha ao criar gearset");
            return -1;
        }
    }

    public unsafe bool EquipGearset(int gearsetId, byte glamourPlateLink = 0)
    {
        try
        {
            var module = RaptureGearsetModule.Instance();
            if (module == null || !module->IsValidGearset(gearsetId)) return false;
            var result = module->EquipGearset(gearsetId, glamourPlateLink);
            _log.Debug($"EquipGearset({gearsetId}, plate={glamourPlateLink}) -> {result}");
            return result == 0;
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"Falha ao equipar gearset {gearsetId}");
            return false;
        }
    }

    public unsafe bool UpdateGearset(int gearsetId)
    {
        try
        {
            var module = RaptureGearsetModule.Instance();
            if (module == null || !module->IsValidGearset(gearsetId)) return false;
            // The return value isn't documented (0 for gearset 0, so "== 0" only ever worked there): check the
            // result instead — the saved gearset now matches what is worn.
            var ret = module->UpdateGearset(gearsetId);
            var left = GetUnsavedGearsetChanges(gearsetId).ChangedSlots;
            _log.Information($"[Gearlight] Gearset {gearsetId} salvo (retorno {ret}, peças ainda diferentes: {left}).");
            return left == 0;
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"Falha ao atualizar gearset {gearsetId}");
            return false;
        }
    }

    /// <summary>
    /// Cheap per-frame-safe check: how many slots of the currently worn gear differ (by base item id) from what is
    /// saved in <paramref name="gearsetId"/>, plus a hash of the live item ids (to notice any swap and refresh the UI).
    /// </summary>
    public unsafe (int ChangedSlots, long LiveSignature) GetUnsavedGearsetChanges(int gearsetId)
    {
        try
        {
            var module = RaptureGearsetModule.Instance();
            var invMgr = InventoryManager.Instance();
            if (module == null || invMgr == null || gearsetId < 0 || !module->IsValidGearset(gearsetId)) return (0, 0);
            var entry = module->GetGearset(gearsetId);
            var container = invMgr->GetInventoryContainer(InventoryType.EquippedItems);
            if (entry == null || container == null) return (0, 0);

            var items = entry->Items;
            var changed = 0;
            long sig = 17;
            for (var slot = 0; slot < 14 && slot < items.Length; slot++)
            {
                if (slot == 5) continue; // belt (removed from the game)
                var inv = slot < container->Size ? container->GetInventorySlot(slot) : null;
                var live = inv != null ? inv->ItemId % 1_000_000 : 0u;
                var saved = items[slot].ItemId % 1_000_000;
                sig = sig * 31 + live;
                if (live != saved) changed++;
            }
            if (GetLiveGlasses() is { } g)
            {
                sig = sig * 31 + g.Item1;
                var savedGlasses = entry->GlassesIds.Length > 0 ? entry->GlassesIds[0] : (ushort)0;
                if (g.Item1 != savedGlasses) changed++;
            }
            return (changed, sig);
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "Falha ao comparar gearset com o equipamento atual");
            return (0, 0);
        }
    }

    public List<GearSlotInfo> ReadLiveEquippedSlots() => ReadContainerSlots(InventoryType.EquippedItems);

    /// <summary>
    /// Facewear the local player is wearing right now (read from the character, so it is right even when the gearset
    /// wasn't saved after changing it). Null when not logged in.
    /// </summary>
    public unsafe (ushort, ushort)? GetLiveGlasses()
    {
        var local = _objectTable.LocalPlayer;
        if (local == null || local.Address == IntPtr.Zero) return null;
        var chara = (FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)local.Address;
        var ids = chara->DrawData.GlassesIds;
        return (ids.Length > 0 ? ids[0] : (ushort)0, ids.Length > 1 ? ids[1] : (ushort)0);
    }

    /// <summary>Name and icon of a facewear (Glasses sheet). Null for 0 / unknown ids.</summary>
    public (string Name, uint IconId)? GetGlassesInfo(ushort glassesId)
    {
        if (glassesId == 0 || _glasses?.GetRowOrDefault(glassesId) is not { } row) return null;
        var name = row.Name.ExtractText();
        if (string.IsNullOrWhiteSpace(name)) name = row.Singular.ExtractText();
        return (Capitalize(name), (uint)Math.Max(0, row.Icon));
    }

    /// <summary>Facewear the player has unlocked (Facewear collection), in the game's order.</summary>
    public unsafe List<(ushort Id, string Name, uint IconId)> GetUnlockedFacewear()
    {
        var list = new List<(ushort, string, uint)>();
        var ps = PlayerState.Instance();
        if (ps == null || _glasses == null) return list;
        foreach (var row in _glasses)
        {
            if (row.RowId == 0 || row.RowId > ushort.MaxValue || row.Icon <= 0) continue;
            var id = (ushort)row.RowId;
            if (!ps->IsGlassesUnlocked(id)) continue;
            if (GetGlassesInfo(id) is { } info) list.Add((id, info.Name, info.IconId));
        }
        return list;
    }

    /// <summary>
    /// Puts on a facewear (or takes it off with 0) through the game's own text command (/facewear "name"), the same
    /// as typing it in chat: no game window opens. The name comes from the Glasses sheet in the client language.
    /// </summary>
    public unsafe bool EquipFacewear(ushort glassesId)
    {
        try
        {
            string command;
            // There's no "remove" command: /facewear only equips. Sending the worn facewear's name again is tried as a
            // toggle (as /fashion does for accessories); the caller checks whether it actually came off.
            if (glassesId == 0)
            {
                var worn = GetLiveGlasses()?.Item1 ?? 0;
                if (worn == 0) return true;
                glassesId = worn;
            }
            {
                if (_glasses?.GetRowOrDefault(glassesId) is not { } row) return false;
                var name = row.Name.ExtractText().Replace("\"", string.Empty).Trim();
                if (name.Length == 0) return false;
                command = $"/facewear \"{name}\"";
            }
            var ui = FFXIVClientStructs.FFXIV.Client.UI.UIModule.Instance();
            if (ui == null) return false;
            var str = FFXIVClientStructs.FFXIV.Client.System.String.Utf8String.FromString(command);
            ui->ProcessChatBoxEntry(str, IntPtr.Zero, false);
            str->Dtor(true);
            return true;
        }
        catch (Exception ex)
        {
            _log.Error(ex, "Falha ao trocar o facewear");
            return false;
        }
    }

    /// <summary>
    /// Live HP and the job's second resource of the local player: MP for combat jobs, CP for crafters, GP for gatherers
    /// (as the game's own bars). Null when not logged in.
    /// </summary>
    public (uint Hp, uint MaxHp, uint Res, uint MaxRes, string ResLabel)? GetLocalVitals()
    {
        if (_objectTable.LocalPlayer is not Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter pc) return null;
        var job = pc.ClassJob.RowId;
        if (job is >= 8 and <= 15) return (pc.CurrentHp, pc.MaxHp, pc.CurrentCp, pc.MaxCp, "CP");
        if (job is >= 16 and <= 18) return (pc.CurrentHp, pc.MaxHp, pc.CurrentGp, pc.MaxGp, "GP");
        return (pc.CurrentHp, pc.MaxHp, pc.CurrentMp, pc.MaxMp, "MP");
    }

    /// <summary>Gearset id used for the synthetic gearset of an inspected player (Gearlight Inspect).</summary>
    public const int InspectGearsetId = -100;

    /// <summary>Name, abbreviation, icon and role of a class/job.</summary>
    public (string Name, string Abbreviation, uint IconId, JobRoleCategory Role) GetJobInfo(uint classJobId)
    {
        var row = _classJobs?.GetRowOrDefault(classJobId);
        var name = CapitalizeJob(row?.Name.ExtractText() ?? "Adventurer");
        var abbr = (row?.Abbreviation.ExtractText() ?? "ADV").ToUpperInvariant();
        var role = row.HasValue ? GetRoleCategory(classJobId, row.Value.Role) : JobRoleCategory.Dps;
        return (name, abbr, GetJobIconId(classJobId), role);
    }

    /// <summary>The 14 equipment slots of an equipment-shaped container (EquippedItems, Examine...).</summary>
    public unsafe List<GearSlotInfo> ReadContainerSlots(InventoryType type)
    {
        var result = new List<GearSlotInfo>(14);
        var invMgr = InventoryManager.Instance();
        var container = invMgr != null ? invMgr->GetInventoryContainer(type) : null;

        for (var slot = 0; slot < 14; slot++)
        {
            if (slot == 5)
            {
                result.Add(CreateEmptySlot(slot));
                continue;
            }

            var invItem = container != null && slot < container->Size ? container->GetInventorySlot(slot) : null;
            if (invItem == null || invItem->ItemId == 0)
            {
                result.Add(CreateEmptySlot(slot));
                continue;
            }

            var rawId = invItem->ItemId;
            var isHq = invItem->IsHighQuality() || rawId >= 1_000_000;
            var baseItemId = rawId >= 1_000_000 ? rawId - 1_000_000 : rawId;
            var glamourId = invItem->GlamourId >= 1_000_000 ? invItem->GlamourId - 1_000_000 : invItem->GlamourId;

            var stain0 = invItem->GetStain(0);
            var stain1 = invItem->GetStain(1);

            var materias = new List<MateriaInfo>();
            var baseItem = _items?.GetRowOrDefault(baseItemId);
            var safeSlots = baseItem?.MateriaSlotCount ?? 0;

            for (byte m = 0; m < 5; m++)
            {
                var matId = invItem->GetMateriaId(m);
                if (matId == 0) continue;
                var grade = invItem->GetMateriaGrade(m);
                materias.Add(BuildMateriaInfo(matId, grade, m >= safeSlots));
            }

            result.Add(BuildSlotInfo(
                slot, baseItemId, isHq, glamourId, stain0, stain1,
                materias, invItem->Condition, invItem->SpiritbondOrCollectability, false));
        }

        return result;
    }

    private unsafe List<GearSlotInfo> ReadGearsetSlots(RaptureGearsetModule.GearsetEntry* entry)
    {
        var result = new List<GearSlotInfo>(14);
        var itemsSpan = entry->Items;

        for (var slot = 0; slot < 14; slot++)
        {
            if (slot == 5 || slot >= itemsSpan.Length)
            {
                result.Add(CreateEmptySlot(slot));
                continue;
            }

            var gsItem = itemsSpan[slot];
            if (gsItem.ItemId == 0)
            {
                result.Add(CreateEmptySlot(slot));
                continue;
            }

            var isHq = gsItem.ItemId >= 1_000_000;
            var baseItemId = isHq ? gsItem.ItemId - 1_000_000 : gsItem.ItemId;
            var glamourId = gsItem.GlamourId >= 1_000_000 ? gsItem.GlamourId - 1_000_000 : gsItem.GlamourId;
            var isMissing = (gsItem.Flags & RaptureGearsetModule.GearsetItemFlag.ItemMissing) != 0;

            var materias = new List<MateriaInfo>();
            var baseItem = _items?.GetRowOrDefault(baseItemId);
            var safeSlots = baseItem?.MateriaSlotCount ?? 0;

            for (var m = 0; m < 5 && m < gsItem.Materia.Length; m++)
            {
                var matId = gsItem.Materia[m];
                if (matId == 0) continue;
                var grade = m < gsItem.MateriaGrades.Length ? gsItem.MateriaGrades[m] : (byte)0;
                materias.Add(BuildMateriaInfo(matId, grade, m >= safeSlots));
            }

            result.Add(BuildSlotInfo(
                slot, baseItemId, isHq, glamourId, gsItem.Stain0Id, gsItem.Stain1Id,
                materias, 30000, 0, isMissing));
        }

        return result;
    }

    private GearSlotInfo BuildSlotInfo(
        int slot, uint itemId, bool isHq, uint glamourId, byte stain0, byte stain1,
        List<MateriaInfo> materias, ushort condition, ushort spiritbond, bool isMissing)
    {
        var item = _items?.GetRowOrDefault(itemId);
        var itemName = item?.Name.ExtractText() ?? $"Item #{itemId}";
        var iconId = (uint)(item?.Icon ?? 0);
        var ilvl = item?.LevelItem.RowId ?? 0;
        var rarity = item?.Rarity ?? 1;

        string? glamName = null;
        if (glamourId > 0 && glamourId != itemId)
        {
            glamName = _items?.GetRowOrDefault(glamourId)?.Name.ExtractText();
        }

        var (s0Name, s0Col) = ResolveStain(stain0);
        var (s1Name, s1Col) = ResolveStain(stain1);

        var stats = GetItemStats(itemId, isHq);

        return BuildSlotInfoCore(slot, itemId, isHq, itemName, iconId, ilvl, rarity, glamourId, glamName,
            stain0, s0Name, s0Col, stain1, s1Name, s1Col, materias, stats, condition, spiritbond, isMissing);
    }

    /// <summary>Base stats of an item (HQ bonus included when <paramref name="isHq"/>), no materia.</summary>
    /// <summary>The logged-in character's name and home world (null while not loaded).</summary>
    public (string Name, string World)? LocalIdentity()
    {
        if (!_playerState.IsLoaded || string.IsNullOrWhiteSpace(_playerState.CharacterName)) return null;
        var world = _playerState.HomeWorld.ValueNullable?.Name.ExtractText();
        return string.IsNullOrWhiteSpace(world) ? null : (_playerState.CharacterName, world);
    }

    public List<StatLine> GetItemStats(uint itemId, bool isHq)
    {
        var stats = new List<StatLine>();
        var item = _items?.GetRowOrDefault(itemId);
        if (item.HasValue)
        {
            var it = item.Value;
            for (var i = 0; i < it.BaseParam.Count && i < it.BaseParamValue.Count; i++)
            {
                var val = it.BaseParamValue[i];
                if (val == 0) continue;
                var bpName = it.BaseParam[i].ValueNullable?.Name.ExtractText();
                if (!string.IsNullOrWhiteSpace(bpName))
                    stats.Add(new StatLine(bpName, val, it.BaseParam[i].RowId));
            }

            if (isHq)
            {
                for (var i = 0; i < it.BaseParamSpecial.Count && i < it.BaseParamValueSpecial.Count; i++)
                {
                    var bonus = it.BaseParamValueSpecial[i];
                    if (bonus == 0) continue;
                    var bpName = it.BaseParamSpecial[i].ValueNullable?.Name.ExtractText();
                    if (string.IsNullOrWhiteSpace(bpName)) continue;

                    var existingIdx = stats.FindIndex(s => s.Name == bpName);
                    if (existingIdx >= 0)
                        stats[existingIdx] = stats[existingIdx] with { Value = stats[existingIdx].Value + bonus };
                    else
                        stats.Add(new StatLine(bpName, bonus, it.BaseParamSpecial[i].RowId));
                }
            }
        }
        return stats;
    }

    private GearSlotInfo BuildSlotInfoCore(
        int slot, uint itemId, bool isHq, string itemName, uint iconId, uint ilvl, byte rarity, uint glamourId, string? glamName,
        byte stain0, string? s0Name, Vector4? s0Col, byte stain1, string? s1Name, Vector4? s1Col,
        List<MateriaInfo> materias, List<StatLine> stats, ushort condition, ushort spiritbond, bool isMissing)
    {
        return new GearSlotInfo(
            SlotIndex: slot,
            SlotName: slot < SlotNames.Length ? Loc.T(SlotNames[slot]) : $"Slot {slot}",
            ItemId: itemId,
            IsHq: isHq,
            ItemName: itemName,
            IconId: iconId,
            ItemLevel: ilvl,
            Rarity: rarity,
            GlamourId: glamourId,
            GlamourName: glamName,
            Stain0Id: stain0,
            Stain0Name: s0Name,
            Stain0Color: s0Col,
            Stain1Id: stain1,
            Stain1Name: s1Name,
            Stain1Color: s1Col,
            Materias: materias,
            BaseStats: stats,
            Condition: condition,
            Spiritbond: spiritbond,
            IsMissing: isMissing);
    }

    /// <summary>
    /// A slot as the Try On mode shows it: the tried item (no materia / condition: it isn't a real piece), or an empty
    /// slot when <paramref name="itemId"/> is 0.
    /// </summary>
    public GearSlotInfo BuildPreviewSlot(int slot, uint itemId, byte stain0, byte stain1)
        => itemId == 0 ? CreateEmptySlot(slot)
            : BuildSlotInfo(slot, itemId % 1_000_000, false, 0, stain0, stain1, new List<MateriaInfo>(), 0, 0, false);

    private static GearSlotInfo CreateEmptySlot(int slot) => new(
        SlotIndex: slot,
        SlotName: slot < SlotNames.Length ? Loc.T(SlotNames[slot]) : $"Slot {slot}",
        ItemId: 0,
        IsHq: false,
        ItemName: Loc.T("Vazio"),
        IconId: 0,
        ItemLevel: 0,
        Rarity: 0,
        GlamourId: 0,
        GlamourName: null,
        Stain0Id: 0,
        Stain0Name: null,
        Stain0Color: null,
        Stain1Id: 0,
        Stain1Name: null,
        Stain1Color: null,
        Materias: new List<MateriaInfo>(),
        BaseStats: new List<StatLine>(),
        Condition: 0,
        Spiritbond: 0,
        IsMissing: false);

    private List<StainOption>? _stainPalette;

    private Dictionary<byte, List<uint>>? _dyeItemsByStain;

    /// <summary>
    /// How many dye items that can give this colour the player carries (inventory), or -1 if none is known. Two kinds:
    /// the Spectrum dyes from the Stain sheet's Item column (Standard Spectrum covers 85 colours, Wide Spectrum #1/#2 the
    /// rest) and the older one-colour dyes (Dye category items whose AdditionalData is the stain id, e.g. "Snow White
    /// Dye", "General-purpose Pure White Dye"), which players still have.
    /// </summary>
    private HashSet<uint>? _spectrumDyeItems;

    private void EnsureDyeMap()
    {
        if (_dyeItemsByStain != null) return;
        var map = new Dictionary<byte, List<uint>>();
        void Add(uint stain, uint item)
        {
            if (stain is 0 or > 255 || item == 0) return;
            if (!map.TryGetValue((byte)stain, out var l)) map[(byte)stain] = l = new List<uint>();
            if (!l.Contains(item)) l.Add(item);
        }
        var spectrum = new HashSet<uint>();
        if (_stains != null)
            foreach (var row in _stains)
                foreach (var it in row.Item)
                {
                    Add(row.RowId, it.RowId);
                    if (it.RowId != 0) spectrum.Add(it.RowId);
                }
        if (_items != null)
            foreach (var item in _items)
                if (item.ItemUICategory.RowId == 55 && !spectrum.Contains(item.RowId))
                    Add(item.AdditionalData.RowId, item.RowId);
        _spectrumDyeItems = spectrum;
        _dyeItemsByStain = map;
    }

    public unsafe int CountDyeItems(byte stainId)
    {
        EnsureDyeMap();
        if (!_dyeItemsByStain!.TryGetValue(stainId, out var items)) return -1;
        var inv = InventoryManager.Instance();
        if (inv == null) return 0;
        var n = 0;
        foreach (var id in items)
            n += inv->GetInventoryItemCount(id, false, false, false, 0) + inv->GetInventoryItemCount(id, true, false, false, 0);
        return n;
    }

    /// <summary>True when the item can be sold/bought on the Market Board.</summary>
    public bool IsItemTradable(uint itemId)
    {
        var baseId = itemId % 1_000_000;
        if (baseId == 0 || _items == null) return false;
        var row = _items.GetRowOrDefault(baseId);
        return row != null && !row.Value.IsUntradable;
    }

    /// <summary>First Market Board-tradable dye item ID for a stain (or 0 if untradable/unknown).</summary>
    public uint GetTradableDyeItemId(byte stainId)
    {
        EnsureDyeMap();
        if (!_dyeItemsByStain!.TryGetValue(stainId, out var items)) return 0;
        // Prefer tradable single-colour dye first, then tradable Spectrum dye
        foreach (var id in items)
            if ((_spectrumDyeItems == null || !_spectrumDyeItems.Contains(id)) && IsItemTradable(id))
                return id;
        foreach (var id in items)
            if (IsItemTradable(id))
                return id;
        return 0;
    }

    /// <summary>Home (or current) World name for Universalis aggregated lookups, e.g. "Behemoth".</summary>
    public string GetPlayerMarketWorldName()
    {
        var w = _playerState.HomeWorld.ValueNullable?.Name.ExtractText();
        if (!string.IsNullOrWhiteSpace(w)) return w;
        return _playerState.CurrentWorld.ValueNullable?.Name.ExtractText() ?? string.Empty;
    }

    /// <summary>Resolves a World row ID (returned by Universalis) to its readable name.</summary>
    public string GetWorldName(uint worldId)
    {
        if (worldId == 0) return string.Empty;
        return _dataManager.GetExcelSheet<Lumina.Excel.Sheets.World>()?.GetRowOrDefault(worldId)?.Name.ExtractText() ?? string.Empty;
    }

    /// <summary>
    /// Checks a batch of needed dyes (stainId -> count) against the player's real inventory without double-counting
    /// shared Spectrum dye bottles across different colours. Returns the deficit per stainId (only stains with deficit > 0).
    /// </summary>
    public unsafe Dictionary<byte, int> ComputeMissingDyeBatch(IReadOnlyDictionary<byte, int> needed)
    {
        var missing = new Dictionary<byte, int>();
        if (needed.Count == 0) return missing;
        EnsureDyeMap();
        var inv = InventoryManager.Instance();
        if (inv == null) return missing;

        var remainingItemStock = new Dictionary<uint, int>();
        int GetStock(uint itemId)
        {
            if (remainingItemStock.TryGetValue(itemId, out var s)) return s;
            s = inv->GetInventoryItemCount(itemId, false, false, false, 0) + inv->GetInventoryItemCount(itemId, true, false, false, 0);
            remainingItemStock[itemId] = s;
            return s;
        }

        // Consume single-colour legacy dyes first so shared Spectrum bottles stay available for colours without legacy dyes.
        foreach (var (stainId, count) in needed)
        {
            if (count <= 0 || !_dyeItemsByStain!.TryGetValue(stainId, out var items)) continue;
            var rem = count;
            foreach (var id in items)
            {
                if (_spectrumDyeItems != null && _spectrumDyeItems.Contains(id)) continue;
                var avail = GetStock(id);
                var take = Math.Min(rem, avail);
                remainingItemStock[id] = avail - take;
                rem -= take;
                if (rem <= 0) break;
            }
            if (rem > 0)
            {
                foreach (var id in items)
                {
                    if (_spectrumDyeItems == null || !_spectrumDyeItems.Contains(id)) continue;
                    var avail = GetStock(id);
                    var take = Math.Min(rem, avail);
                    remainingItemStock[id] = avail - take;
                    rem -= take;
                    if (rem <= 0) break;
                }
            }
            if (rem > 0) missing[stainId] = rem;
        }
        return missing;
    }

    /// <summary>Every dye the game offers (Stain sheet rows with a name), ordered by shade group like the game's dye window.</summary>
    public IReadOnlyList<StainOption> GetStainPalette()
    {
        if (_stainPalette != null) return _stainPalette;
        _stainPalette = new List<StainOption>();
        if (_stains != null)
        {
            foreach (var row in _stains)
            {
                if (row.RowId == 0 || row.RowId > 255) continue;
                var name = row.Name.ExtractText();
                if (string.IsNullOrWhiteSpace(name)) continue;
                var c = row.Color;
                _stainPalette.Add(new StainOption((byte)row.RowId, name,
                    new Vector4(((c >> 16) & 0xFF) / 255f, ((c >> 8) & 0xFF) / 255f, (c & 0xFF) / 255f, 1f), row.Shade, row.SubOrder));
            }
            _stainPalette = _stainPalette.OrderBy(x => x.Shade == 0 ? 99 : x.Shade).ThenBy(x => x.SubOrder).ThenBy(x => x.Id).ToList();
        }
        return _stainPalette;
    }

    private List<string>? _dyeMenuLabels;

    /// <summary>The item context menu's "Dye" label in the client language (Addon rows used by the game for it).</summary>
    public IReadOnlyList<string> GetDyeMenuLabels()
    {
        if (_dyeMenuLabels != null) return _dyeMenuLabels;
        _dyeMenuLabels = new List<string>();
        var sheet = _dataManager.GetExcelSheet<Addon>();
        if (sheet != null)
            foreach (var id in new uint[] { 4695, 4706, 5739, 11448, 11944 })
                if (sheet.GetRowOrDefault(id) is { } row && row.Text.ExtractText() is { Length: > 0 } t && !_dyeMenuLabels.Contains(t))
                    _dyeMenuLabels.Add(t);
        return _dyeMenuLabels;
    }

    private List<string>? _castGlamourMenuLabels;

    /// <summary>The item context menu's "Cast Glamour" label in the client language.</summary>
    public IReadOnlyList<string> GetCastGlamourMenuLabels()
        => _castGlamourMenuLabels ??= ["Cast Glamour", "武具投影", "Projizieren", "Projeter un mirage"];

    /// <summary>CharaView equipment slot (0..12) an item goes in, from its EquipSlotCategory; -1 if not wearable.</summary>
    public int GetEquipSlotIndex(uint itemId)
    {
        var cat = _items?.GetRowOrDefault(itemId % 1_000_000)?.EquipSlotCategory.ValueNullable;
        return cat is { } c ? SlotFromCategory(c) : -1;
    }

    private static int SlotFromCategory(EquipSlotCategory c)
    {
        if (c.MainHand == 1) return 0;
        if (c.OffHand == 1) return 1;
        if (c.Head == 1) return 2;
        if (c.Body == 1) return 3;
        if (c.Gloves == 1) return 4;
        if (c.Legs == 1) return 6;
        if (c.Feet == 1) return 7;
        if (c.Ears == 1) return 8;
        if (c.Neck == 1) return 9;
        if (c.Wrists == 1) return 10;
        if (c.FingerR == 1) return 11;
        if (c.FingerL == 1) return 12;
        if (c.SoulCrystal == 1) return 13;
        return -1;
    }

    private volatile List<WardrobeItem>? _wardrobe;
    private Task? _wardrobeTask;

    /// <summary>
    /// Every wearable item with a model (newest first), for the Try On wardrobe. Built once on a background thread:
    /// null until it is ready.
    /// </summary>
    public IReadOnlyList<WardrobeItem>? GetWardrobeIndex()
    {
        if (_wardrobe != null) return _wardrobe;
        _wardrobeTask ??= Task.Run(() =>
        {
            var list = new List<WardrobeItem>();
            try
            {
                if (_items != null)
                    foreach (var row in _items)
                    {
                        if (row.ModelMain == 0) continue;
                        if (row.EquipSlotCategory.ValueNullable is not { } cat) continue;
                        var slot = SlotFromCategory(cat);
                        if (slot is < 0 or 5 or 13) continue;
                        var name = row.Name.ExtractText();
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        list.Add(new WardrobeItem(row.RowId, name, row.Icon, slot, row.ClassJobCategory.RowId,
                            (byte)row.EquipRestriction.RowId, (int)row.LevelItem.RowId, row.DyeCount, row.Rarity));
                    }
                list.Sort((a, b) => b.Id.CompareTo(a.Id));
            }
            catch (Exception ex)
            {
                _log.Warning(ex, "[Gearlight] Provador: falha ao montar a lista de itens.");
            }
            _wardrobe = list;
        });
        return null;
    }

    private volatile Dictionary<uint, List<string>>? _itemSources;
    private Task? _itemSourcesTask;

    /// <summary>
    /// How to obtain an item, from the game's own data (localized lines): crafted (class + level), sold for gil,
    /// exchanged in a special shop (shop + cost), achievement reward. Dungeon/raid drops and the Mog Station are not
    /// in the game files. The shop/achievement index is built once on a background thread: null until it is ready.
    /// </summary>
    public List<string>? GetItemSources(uint itemId)
    {
        itemId %= 1_000_000;
        var index = _itemSources;
        if (index == null)
        {
            _itemSourcesTask ??= Task.Run(BuildItemSources);
            return null;
        }
        var list = new List<string>();

        // crafted: RecipeLookup row = item id
        var lookup = _dataManager.GetExcelSheet<RecipeLookup>()?.GetRowOrDefault(itemId);
        if (lookup is { } rl)
        {
            foreach (var (abbr, rec) in new[] { ("CRP", rl.CRP), ("BSM", rl.BSM), ("ARM", rl.ARM), ("GSM", rl.GSM),
                         ("LTW", rl.LTW), ("WVR", rl.WVR), ("ALC", rl.ALC), ("CUL", rl.CUL) })
            {
                if (rec.RowId == 0 || rec.ValueNullable is not { } r) continue;
                var lv = r.RecipeLevelTable.ValueNullable?.ClassJobLevel ?? 0;
                list.Add(Loc.T("Craft: {0} nível {1}", abbr, lv));
            }
        }
        if (index.TryGetValue(itemId, out var more)) list.AddRange(more);
        return list;
    }

    private void BuildItemSources()
    {
        var map = new Dictionary<uint, List<string>>();
        void Add(uint item, string line)
        {
            if (item == 0) return;
            if (!map.TryGetValue(item, out var l)) map[item] = l = new List<string>();
            if (!l.Contains(line) && l.Count < 6) l.Add(line);
        }
        try
        {
            // gil vendors
            var gil = _dataManager.GetSubrowExcelSheet<GilShopItem>();
            if (gil != null)
                foreach (var row in gil)
                    foreach (var sub in row)
                    {
                        var id = sub.Item.RowId;
                        if (id == 0 || _items?.GetRowOrDefault(id) is not { } it) continue;
                        Add(id, Loc.T("Vendedor: {0} gil", it.PriceMid.ToString("N0")));
                    }

            // special shops (tomestones, scrips, gems, seals...): shop name + cost
            var tomestoneItems = new Dictionary<uint, uint>(); // Tomestones row -> tomestone item
            var tsi = _dataManager.GetExcelSheet<TomestonesItem>();
            if (tsi != null)
                foreach (var t in tsi)
                    if (t.Tomestones.RowId != 0 && t.Item.RowId != 0) tomestoneItems[t.Tomestones.RowId] = t.Item.RowId;

            var shops = _dataManager.GetExcelSheet<SpecialShop>();
            if (shops != null)
                foreach (var shop in shops)
                {
                    var shopName = shop.Name.ExtractText().Trim();
                    foreach (var entry in shop.Item)
                    {
                        string? cost = null;
                        foreach (var c in entry.ItemCosts)
                        {
                            if (c.CurrencyCost == 0 || c.ItemCost.RowId == 0) continue;
                            var costId = c.ItemCost.RowId;
                            if (shop.UseCurrencyType == 16 && costId < 100 && tomestoneItems.TryGetValue(costId, out var tid)) costId = tid;
                            var costName = _items?.GetRowOrDefault(costId)?.Name.ExtractText();
                            if (string.IsNullOrWhiteSpace(costName)) continue;
                            cost = $"{c.CurrencyCost:N0} {costName}";
                            break;
                        }
                        foreach (var r in entry.ReceiveItems)
                        {
                            if (r.Item.RowId == 0) continue;
                            var line = cost != null
                                ? (shopName.Length > 0 ? Loc.T("Troca: {0} ({1})", cost, shopName) : Loc.T("Troca: {0}", cost))
                                : Loc.T("Loja: {0}", shopName.Length > 0 ? shopName : "?");
                            Add(r.Item.RowId, line);
                        }
                    }
                }

            // Grand Company seal shops
            var gc = _dataManager.GetSubrowExcelSheet<GCScripShopItem>();
            if (gc != null)
                foreach (var row in gc)
                    foreach (var sub in row)
                        if (sub.Item.RowId != 0 && sub.CostGCSeals > 0)
                            Add(sub.Item.RowId, Loc.T("Grand Company: {0} selos", sub.CostGCSeals.ToString("N0")));

            // quest rewards (fixed and optional)
            var quests = _dataManager.GetExcelSheet<Quest>();
            if (quests != null)
                foreach (var q in quests)
                {
                    string? qName = null;
                    foreach (var r in q.Reward)
                        if (r.RowId != 0 && r.Is<Item>())
                            Add(r.RowId, Loc.T("Quest: {0}", qName ??= q.Name.ExtractText()));
                    foreach (var r in q.OptionalItemReward)
                        if (r.RowId != 0)
                            Add(r.RowId, Loc.T("Quest: {0}", qName ??= q.Name.ExtractText()));
                }

            // achievement rewards
            var ach = _dataManager.GetExcelSheet<Lumina.Excel.Sheets.Achievement>();
            if (ach != null)
                foreach (var a in ach)
                    if (a.Item.RowId != 0)
                        Add(a.Item.RowId, Loc.T("Conquista: {0}", a.Name.ExtractText()));
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "[Gearlight] Provador: falha ao montar as origens dos itens.");
        }
        _itemSources = map;
    }

    /// <summary>The local player's cast in progress (materia extraction is one): elapsed and total seconds.</summary>
    public (float Current, float Total)? GetLocalCast()
    {
        if (_objectTable.LocalPlayer is not { } pc || !pc.IsCasting || pc.TotalCastTime <= 0f) return null;
        return (pc.CurrentCastTime, pc.TotalCastTime);
    }

    /// <summary>Local player's sex from the customize data (0 = male, 1 = female); null when unknown.</summary>
    public byte? GetLocalSex()
    {
        if (_objectTable.LocalPlayer is not { } pc) return null;
        var c = pc.Customize;
        return c.Length > 1 ? c[1] : null;
    }

    /// <summary>Items restricted to one sex (EquipRestriction 2 = male, 3 = female); race-specific rows are not filtered.</summary>
    public static bool FitsSex(byte equipRestriction, byte? sex) => equipRestriction switch
    {
        2 => sex != 1,
        3 => sex != 0,
        _ => true,
    };

    /// <summary>Main model of an item (armor: id = low 16 bits, variant = next 8 bits); 0 if unknown.</summary>
    public ulong GetItemModelMain(uint itemId) => _items?.GetRowOrDefault(itemId % 1_000_000)?.ModelMain ?? 0;

    /// <summary>Secondary model (weapons: the off-hand part of a two-part weapon, e.g. a bow's quiver); 0 if none.</summary>
    public ulong GetItemModelSub(uint itemId) => _items?.GetRowOrDefault(itemId % 1_000_000)?.ModelSub ?? 0;

    private static InventoryType? ArmouryFor(int equipSlot) => equipSlot switch
    {
        0 => InventoryType.ArmoryMainHand, 1 => InventoryType.ArmoryOffHand, 2 => InventoryType.ArmoryHead,
        3 => InventoryType.ArmoryBody, 4 => InventoryType.ArmoryHands, 6 => InventoryType.ArmoryLegs,
        7 => InventoryType.ArmoryFeets, 8 => InventoryType.ArmoryEar, 9 => InventoryType.ArmoryNeck,
        10 => InventoryType.ArmoryWrist, 11 or 12 => InventoryType.ArmoryRings, _ => null,
    };

    /// <summary>
    /// Pieces the player could put in <paramref name="equipSlot"/> right now: from the inventory and that slot's
    /// Armoury Chest page, fitting the slot, usable by the job and allowed at the current level. Highest item level first.
    /// </summary>
    public unsafe List<EquipCandidate> GetEquipCandidates(int equipSlot, uint classJobId, int level)
    {
        var result = new List<EquipCandidate>();
        var inv = InventoryManager.Instance();
        if (inv == null) return result;
        var containers = new List<(InventoryType Type, string Label)>
        {
            (InventoryType.Inventory1, "Inventário"), (InventoryType.Inventory2, "Inventário"),
            (InventoryType.Inventory3, "Inventário"), (InventoryType.Inventory4, "Inventário"),
        };
        if (ArmouryFor(equipSlot) is { } armoury) containers.Insert(0, (armoury, "Armoury Chest"));

        foreach (var (type, label) in containers)
        {
            var c = inv->GetInventoryContainer(type);
            if (c == null || !c->IsLoaded) continue;
            for (var i = 0; i < c->Size; i++)
            {
                var it = c->GetInventorySlot(i);
                if (it == null || it->ItemId == 0) continue;
                var id = it->ItemId % 1_000_000;
                var target = GetEquipSlotIndex(id);
                var fits = target == equipSlot || (equipSlot is 11 or 12 && target is 11 or 12);
                if (!fits) continue;
                var row = _items?.GetRowOrDefault(id);
                if (row is not { } r || r.LevelEquip > level || !IsItemEquippableByJob(id, classJobId)) continue;
                var materias = new List<MateriaInfo>();
                for (byte m = 0; m < 5; m++)
                {
                    var matId = it->GetMateriaId(m);
                    if (matId != 0) materias.Add(BuildMateriaInfo(matId, it->GetMateriaGrade(m), m >= r.MateriaSlotCount));
                }
                result.Add(new EquipCandidate(type, i, id, it->IsHighQuality(), r.Name.ExtractText(), r.Icon, r.LevelItem.RowId, r.Rarity,
                    Loc.T(label), materias, r.MateriaSlotCount));
            }
        }
        return result.OrderByDescending(x => x.ItemLevel).ThenBy(x => x.Name).ToList();
    }

    /// <summary>Counts an item (e.g. Glamour Prism 21800) across the player's inventory bags.</summary>
    public unsafe int CountInventoryItem(uint itemId)
    {
        var inv = InventoryManager.Instance();
        if (inv == null || itemId == 0) return 0;
        return inv->GetInventoryItemCount(itemId, false, false, false, 0)
             + inv->GetInventoryItemCount(itemId, true, false, false, 0);
    }

    /// <summary>
    /// Pieces in the player's Armoury Chest and Inventory that can be glamoured onto <paramref name="equipSlot"/>.
    /// </summary>
    public unsafe List<GlamourCandidate> GetGlamourCandidates(int equipSlot, uint classJobId, uint excludeItemId)
    {
        var result = new List<GlamourCandidate>();
        var inv = InventoryManager.Instance();
        if (inv == null) return result;
        var sex = GetLocalSex();
        var containers = new List<(InventoryType Type, string Label)>
        {
            (InventoryType.Inventory1, "Inventário"), (InventoryType.Inventory2, "Inventário"),
            (InventoryType.Inventory3, "Inventário"), (InventoryType.Inventory4, "Inventário"),
        };
        if (ArmouryFor(equipSlot) is { } armoury) containers.Insert(0, (armoury, "Armoury Chest"));

        foreach (var (type, label) in containers)
        {
            var c = inv->GetInventoryContainer(type);
            if (c == null || !c->IsLoaded) continue;
            for (var i = 0; i < c->Size; i++)
            {
                var it = c->GetInventorySlot(i);
                if (it == null || it->ItemId == 0) continue;
                var id = it->ItemId % 1_000_000;
                if (id == excludeItemId) continue;
                var target = GetEquipSlotIndex(id);
                var fits = target == equipSlot || (equipSlot is 11 or 12 && target is 11 or 12);
                if (!fits) continue;
                var row = _items?.GetRowOrDefault(id);
                if (row is not { } r || !FitsSex((byte)r.EquipRestriction.RowId, sex)) continue;
                if (equipSlot <= 1 && classJobId > 0 && !IsItemEquippableByJob(id, classJobId)) continue;
                result.Add(new GlamourCandidate(type, i, id, r.Name.ExtractText(), r.Icon, r.LevelItem.RowId, r.Rarity,
                    Loc.T(label), it->GetStain(0), it->GetStain(1)));
            }
        }
        return result.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>
    /// Turns the game's Recommended Gear picks (slot, item id) into readable upgrades: slot name, worn item level and
    /// the new piece. Rings are compared against the lower worn ring.
    /// </summary>
    public List<GearUpgrade> DescribeGearSwaps(IEnumerable<(int Slot, uint ItemId)> swaps)
    {
        var result = new List<GearUpgrade>();
        var worn = ReadLiveEquippedSlots();
        foreach (var (slot, itemId) in swaps)
        {
            if (_items?.GetRowOrDefault(itemId) is not { } row) continue;
            GearSlotInfo? cur;
            if (slot is 11 or 12)
                cur = worn.Where(w => w.SlotIndex is 11 or 12).OrderBy(w => w.ItemId > 0 ? w.ItemLevel : 0u).FirstOrDefault();
            else
                cur = worn.FirstOrDefault(w => w.SlotIndex == slot);
            var oldIlv = cur is { ItemId: > 0 } ? cur.ItemLevel : 0u;
            result.Add(new GearUpgrade(cur?.SlotName ?? string.Empty, oldIlv, row.Name.ExtractText(), row.LevelItem.RowId));
        }
        return result;
    }

    /// <summary>
    /// Playing a base class (Archer, Marauder...) while that class's job soul crystal sits in the Armoury Chest or the
    /// inventory: the job it unlocks and where the crystal is. Null otherwise (already a job, DoH/DoL, or no crystal).
    /// </summary>
    public unsafe (uint JobId, string JobName, InventoryType Container, int Slot)? FindUnequippedSoulCrystal()
    {
        var ps = PlayerState.Instance();
        var inv = InventoryManager.Instance();
        if (ps == null || inv == null || _classJobs == null) return null;
        var current = (uint)ps->CurrentClassJobId;
        var currentRow = _classJobs.GetRowOrDefault(current);
        if (currentRow is not { } cur || cur.JobIndex != 0 || current is >= 8 and <= 18) return null; // not a base combat class

        foreach (var job in _classJobs)
        {
            if (job.JobIndex == 0 || job.ClassJobParent.RowId != current || job.RowId == current) continue;
            var crystal = job.ItemSoulCrystal.RowId;
            if (crystal == 0) continue;
            foreach (var type in new[] { InventoryType.ArmorySoulCrystal, InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4 })
            {
                var c = inv->GetInventoryContainer(type);
                if (c == null || !c->IsLoaded) continue;
                for (var i = 0; i < c->Size; i++)
                {
                    var it = c->GetInventorySlot(i);
                    if (it != null && it->ItemId % 1_000_000 == crystal)
                        return (job.RowId, CapitalizeJob(job.Name.ExtractText()), type, i);
                }
            }
        }
        return null;
    }

    /// <summary>Safe materia slots of an item (0 when it can't take materia).</summary>
    public int GetMateriaSlotCount(uint itemId) => _items?.GetRowOrDefault(itemId % 1_000_000)?.MateriaSlotCount ?? 0;

    /// <summary>How many dye channels the item has (0, 1 or 2).</summary>
    public int GetItemDyeCount(uint itemId) => _items?.GetRowOrDefault(itemId % 1_000_000)?.DyeCount ?? 0;

    private (string? Name, Vector4? Color) ResolveStain(byte stainId)
    {
        if (stainId == 0 || _stains == null) return (null, null);
        var row = _stains.GetRowOrDefault(stainId);
        if (!row.HasValue) return (null, null);
        var c = row.Value.Color;
        var r = ((c >> 16) & 0xFF) / 255f;
        var g = ((c >> 8) & 0xFF) / 255f;
        var b = (c & 0xFF) / 255f;
        return (row.Value.Name.ExtractText(), new Vector4(r, g, b, 1.0f));
    }

    private MateriaInfo BuildMateriaInfo(ushort materiaId, byte grade, bool isOvermeld)
    {
        var row = _materias?.GetRowOrDefault(materiaId);
        if (!row.HasValue) return new MateriaInfo($"Materia #{materiaId}", "Stat", 0, isOvermeld, 0);

        var statName = row.Value.BaseParam.ValueNullable?.Name.ExtractText() ?? "Stat";
        var val = grade < row.Value.Value.Count ? row.Value.Value[grade] : 0;
        var matItemId = grade < row.Value.Item.Count ? row.Value.Item[grade].RowId : 0u;
        var matItemName = grade < row.Value.Item.Count
            ? row.Value.Item[grade].ValueNullable?.Name.ExtractText() ?? statName
            : statName;

        return new MateriaInfo(matItemName, statName, val, isOvermeld, matItemId, row.Value.BaseParam.RowId);
    }

    // === Native FFXIV Character ('C') Item Actions ===

    public unsafe bool OpenMateriaAttachWindow()
    {
        try
        {
            var agent = AgentMateriaAttach.Instance();
            if (agent == null) return false;
            agent->Show();
            return true;
        }
        catch (Exception ex)
        {
            _log.Error(ex, "Falha ao abrir janela de Meld (MateriaAttach)");
            return false;
        }
    }

    public unsafe bool OpenExtractMateriaWindow()
    {
        try
        {
            var agent = AgentMaterialize.Instance();
            if (agent == null) return false;
            agent->Show();
            return true;
        }
        catch (Exception ex)
        {
            _log.Error(ex, "Falha ao abrir janela de Extrair Matéria (Materialize)");
            return false;
        }
    }

    public unsafe bool OpenRepairWindow()
    {
        try
        {
            var agent = AgentRepair.Instance();
            if (agent == null) return false;
            agent->Show();
            return true;
        }
        catch (Exception ex)
        {
            _log.Error(ex, "Falha ao abrir janela de Reparo");
            return false;
        }
    }

    public sealed record TitleOption(ushort Id, string Name, bool IsPrefix);

    /// <summary>
    /// Titles the player has unlocked (gendered names), sorted by name; null while the server hasn't sent the list yet
    /// (a request is issued the first time).
    /// </summary>
    public unsafe List<TitleOption>? GetUnlockedTitles()
    {
        var ui = UIState.Instance();
        if (ui == null || _titles == null) return null;
        var list = &ui->TitleList;
        if (!list->DataReceived)
        {
            if (!list->DataRequested && !list->DataPending) list->RequestTitleList();
            return null;
        }

        var ps = PlayerState.Instance();
        var isFemale = ps != null && ps->Sex == 1;
        var result = new List<TitleOption>();
        foreach (var row in _titles)
        {
            if (row.RowId == 0 || !list->IsTitleUnlocked((ushort)row.RowId)) continue;
            var name = isFemale ? row.Feminine.ExtractText() : row.Masculine.ExtractText();
            if (string.IsNullOrWhiteSpace(name)) name = row.Masculine.ExtractText();
            if (string.IsNullOrWhiteSpace(name)) continue;
            result.Add(new TitleOption((ushort)row.RowId, name, row.IsPrefix));
        }
        result.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        return result;
    }

    /// <summary>Changes the active title (0 = none), exactly like picking it in the game's title list.</summary>
    public unsafe void SetTitle(ushort titleId)
    {
        var ui = UIState.Instance();
        if (ui != null) ui->TitleController.SendTitleIdUpdate(titleId);
    }

    /// <summary>The player's own Search Info comment (Social → Search Info), as the game keeps it; empty if none.</summary>
    public unsafe string GetLocalSearchComment()
    {
        try
        {
            var proxy = FFXIVClientStructs.FFXIV.Client.UI.Info.InfoProxyDetail.Instance();
            if (proxy == null) return string.Empty;
            return DecodeGameText(proxy->SearchComment.AsSpan(), "Search Info").Trim();
        }
        catch
        {
            return string.Empty;
        }
    }

    private string? _lastLoggedGameText;

    /// <summary>
    /// Game text (SeString bytes) to plain text with real line breaks: the NewLine payload (02 10 01 03) and CR/LF
    /// become \n, other payloads are skipped. Logs the raw bytes once per distinct text that has any (to check how the
    /// game stores line breaks).
    /// </summary>
    public string DecodeGameText(ReadOnlySpan<byte> bytes, string what)
    {
        var sb = new System.Text.StringBuilder();
        var run = new List<byte>();
        var hadPayload = false;
        void Flush()
        {
            if (run.Count == 0) return;
            sb.Append(System.Text.Encoding.UTF8.GetString(run.ToArray()));
            run.Clear();
        }
        for (var i = 0; i < bytes.Length; i++)
        {
            var b = bytes[i];
            if (b == 0x02 && i + 2 < bytes.Length)
            {
                // SeString payload: 02 <type> <packed-len> <data...> 03
                // Single-byte packed lengths 0x01..0xEF encode length = (byte - 1); scanning directly for 0x03 would
                // stop early on a length-2 payload (len byte = 0x03) or embedded 0x03 bytes inside Auto-Translate IDs.
                hadPayload = true;
                Flush();
                var type = bytes[i + 1];
                if (type == 0x10) sb.Append('\n');
                var lenByte = bytes[i + 2];
                if (lenByte >= 1 && lenByte < 0xF0)
                {
                    var endIdx = i + 2 + lenByte; // points at the terminating 0x03 (lenByte - 1 data bytes + 0x03)
                    i = endIdx < bytes.Length ? endIdx : bytes.Length;
                }
                else
                {
                    var end = bytes[(i + 3)..].IndexOf((byte)0x03);
                    i = end < 0 ? bytes.Length : i + 3 + end;
                }
                continue;
            }
            if (b == (byte)'\r') { Flush(); sb.Append('\n'); if (i + 1 < bytes.Length && bytes[i + 1] == (byte)'\n') i++; continue; }
            if (b == 0) break;
            run.Add(b);
        }
        Flush();
        var text = sb.ToString();
        if ((hadPayload || text.Contains('\n')) && text != _lastLoggedGameText)
        {
            _lastLoggedGameText = text;
            var nul = bytes.IndexOf((byte)0);
            var slice = nul >= 0 ? bytes[..nul] : bytes;
            _log.Debug($"[Gearlight] {what}: bytes {Convert.ToHexString(slice)}");
        }
        return text;
    }


    /// <summary>Longest Search Info comment the plugin sends (the game's own field limit).</summary>
    public const int SearchCommentMaxChars = 60;

    /// <summary>Trims text to at most <paramref name="maxRunes"/> Unicode scalar values without splitting surrogate pairs.</summary>
    public static string TruncateRunes(string text, int maxRunes)
    {
        if (string.IsNullOrEmpty(text) || maxRunes <= 0) return string.Empty;
        var count = 0;
        var idx = 0;
        while (idx < text.Length)
        {
            var step = char.IsHighSurrogate(text[idx]) && idx + 1 < text.Length && char.IsLowSurrogate(text[idx + 1]) ? 2 : 1;
            if (count >= maxRunes) return text[..idx];
            count++;
            idx += step;
        }
        return text;
    }

    /// <summary>
    /// Changes the player's Search Info comment through the game's own text command (/searchcomment), so the game
    /// sends it with the player's other search settings untouched. An empty text sends the bare command.
    /// </summary>
    public unsafe bool SetSearchComment(string text)
    {
        try
        {
            // Strip raw control characters (especially 0x02/0x03 SeString markers) before building the chat command,
            // and enforce both the 60-character limit (by Unicode rune) and the 192-byte InfoProxyDetail UTF-8 buffer cap.
            var normalized = (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
            var sbClean = new System.Text.StringBuilder(normalized.Length);
            foreach (var ch in normalized)
                if (ch == '\n' || ch >= ' ') sbClean.Append(ch);
            var clean = TruncateRunes(sbClean.ToString().Trim(), SearchCommentMaxChars);
            var lines = clean.Split('\n').Select(l => l.TrimEnd()).ToArray();
            var body = string.Join("\u0002\u0010\u0001\u0003", lines);
            while (System.Text.Encoding.UTF8.GetByteCount(body) > 188 && clean.Length > 0)
            {
                clean = TruncateRunes(clean, clean.EnumerateRunes().Count() - 1);
                lines = clean.Split('\n').Select(l => l.TrimEnd()).ToArray();
                body = string.Join("\u0002\u0010\u0001\u0003", lines);
            }
            var command = body.Length > 0 ? "/searchcomment " + body : "/searchcomment";
            if (lines.Length > 1)
                _log.Debug($"[Gearlight] Search Info com {lines.Length} linhas: comando {Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(command))}");
            var ui = FFXIVClientStructs.FFXIV.Client.UI.UIModule.Instance();
            if (ui == null) return false;
            var str = FFXIVClientStructs.FFXIV.Client.System.String.Utf8String.FromString(command);
            if (str == null) return false;
            try
            {
                ui->ProcessChatBoxEntry(str, IntPtr.Zero, false);
            }
            finally
            {
                str->Dtor(true);
            }
            _log.Information($"[Gearlight] Search Info alterada pelo /searchcomment ({clean.EnumerateRunes().Count()} caracteres).");
            return true;
        }
        catch (Exception ex)
        {
            _log.Error(ex, "Falha ao mudar a Search Info");
            return false;
        }
    }

    /// <summary>Opens the game's title list (Character → Titles).</summary>
    public unsafe bool OpenTitleList()
    {
        try
        {
            var agent = AgentModule.Instance()->GetAgentByInternalId(AgentId.CharacterTitle);
            if (agent == null) return false;
            agent->Show();
            return true;
        }
        catch (Exception ex)
        {
            _log.Error(ex, "Falha ao abrir a lista de títulos");
            return false;
        }
    }

    /// <summary>Closes the game's plate editor/selector window (used after loading plate data in the background).</summary>
    public unsafe void CloseGlamourPlateEditor()
    {
        try
        {
            var agent = AgentMiragePrismMiragePlate.Instance();
            if (agent != null && agent->IsAgentActive()) agent->Hide();
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "Falha ao fechar o editor de Glamour Plates");
        }
    }

    public unsafe bool OpenGlamourPlatesForGearset(int gearsetId, byte glamourPlateLink)
    {
        try
        {
            var agent = AgentMiragePrismMiragePlate.Instance();
            if (agent == null) return false;
            agent->OpenForGearset(gearsetId, glamourPlateLink, 0);
            return true;
        }
        catch (Exception ex)
        {
            _log.Error(ex, "Falha ao abrir Glamour Plates");
            return false;
        }
    }

    public unsafe bool SearchForItem(uint itemId)
    {
        try
        {
            if (itemId == 0) return false;
            var finder = ItemFinderModule.Instance();
            if (finder == null) return false;
            finder->SearchForItem(itemId, true);
            return true;
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"Falha ao procurar item {itemId}");
            return false;
        }
    }

    public unsafe CharacterStatsSnapshot? GetCurrentPlayerStats(List<GearSlotInfo> equippedSlots)
    {
        if (!_playerState.IsLoaded) return null;
        var ps = PlayerState.Instance();
        if (ps == null) return null;

        var jobRow = _playerState.ClassJob.ValueNullable;
        var jobId = jobRow?.RowId ?? ps->CurrentClassJobId;
        var jobName = CapitalizeJob(jobRow?.Name.ExtractText() ?? "Adventurer");
        var jobAbbr = (jobRow?.Abbreviation.ExtractText() ?? "ADV").ToUpperInvariant();
        var worldName = _playerState.HomeWorld.ValueNullable?.Name.ExtractText() ?? "";

        // Calculate average item level across the 12 combat slots (MainHand counts x2 if no OffHand)
        int totalIlvl = 0;
        var mainHand = equippedSlots.FirstOrDefault(s => s.SlotIndex == 0);
        var offHand = equippedSlots.FirstOrDefault(s => s.SlotIndex == 1);
        if (mainHand != null && mainHand.ItemId > 0)
        {
            totalIlvl += (int)mainHand.ItemLevel;
            if (offHand == null || offHand.ItemId == 0)
                totalIlvl += (int)mainHand.ItemLevel;
            else
                totalIlvl += (int)offHand.ItemLevel;
        }
        foreach (var idx in new[] { 2, 3, 4, 6, 7, 8, 9, 10, 11, 12 })
        {
            var s = equippedSlots.FirstOrDefault(x => x.SlotIndex == idx);
            if (s != null && s.ItemId > 0) totalIlvl += (int)s.ItemLevel;
        }
        var avgIlvl = totalIlvl / 12;

        return new CharacterStatsSnapshot(
            Name: _playerState.CharacterName,
            WorldName: worldName,
            ClassJobId: jobId,
            JobName: jobName,
            JobAbbreviation: jobAbbr,
            Level: _playerState.Level,
            AverageItemLevel: avgIlvl,
            Hp: ps->GetAttributeByIndex(PlayerAttribute.HealthPoints),
            Mp: ps->GetAttributeByIndex(PlayerAttribute.MagicPoints),
            Strength: ps->GetAttributeByIndex(PlayerAttribute.Strength),
            Dexterity: ps->GetAttributeByIndex(PlayerAttribute.Dexterity),
            Vitality: ps->GetAttributeByIndex(PlayerAttribute.Vitality),
            Intelligence: ps->GetAttributeByIndex(PlayerAttribute.Intelligence),
            Mind: ps->GetAttributeByIndex(PlayerAttribute.Mind),
            CriticalHit: ps->GetAttributeByIndex(PlayerAttribute.CriticalHit),
            DirectHit: ps->GetAttributeByIndex(PlayerAttribute.DirectHitRate),
            Determination: ps->GetAttributeByIndex(PlayerAttribute.Determination),
            SkillSpeed: ps->GetAttributeByIndex(PlayerAttribute.SkillSpeed),
            SpellSpeed: ps->GetAttributeByIndex(PlayerAttribute.SpellSpeed),
            Tenacity: ps->GetAttributeByIndex(PlayerAttribute.Tenacity),
            Piety: ps->GetAttributeByIndex(PlayerAttribute.Piety),
            Defense: ps->GetAttributeByIndex(PlayerAttribute.Defense),
            MagicDefense: ps->GetAttributeByIndex(PlayerAttribute.MagicDefense),
            Craftsmanship: ps->GetAttributeByIndex(PlayerAttribute.Craftsmanship),
            Control: ps->GetAttributeByIndex(PlayerAttribute.Control),
            Gathering: ps->GetAttributeByIndex(PlayerAttribute.Gathering),
            Perception: ps->GetAttributeByIndex(PlayerAttribute.Perception));
    }

    public List<PoseOption> GetPosesForJob(uint classJobId)
    {
        if (_poseCache.TryGetValue(classJobId, out var cached))
            return cached;

        var list = new List<PoseOption>();
        if (_bannerTimelines != null)
        {
            foreach (var row in _bannerTimelines)
            {
                if (row.RowId == 0) continue;

                // RowId 0 on AcceptClassJobCategory means unrestricted (ALL jobs — includes Battle Stance & Victory!)
                if (row.AcceptClassJobCategory.RowId > 0 && classJobId > 0)
                {
                    var cat = row.AcceptClassJobCategory.ValueNullable;
                    if (cat.HasValue && !IsJobInCategory(cat.Value, classJobId))
                        continue;
                }

                var catVal = row.AcceptClassJobCategory.RowId > 0 ? row.AcceptClassJobCategory.ValueNullable : null;
                var name = row.Name.ExtractText();
                var additionalId = row.AdditionalData.RowId;

                var isJobAction = false;
                var isEmoteBattle = false;

                // Resolve supplemental names from Action / Emote regardless of subtle Type differences
                if (string.IsNullOrWhiteSpace(name) && additionalId > 0)
                {
                    var emoteName = _emotes?.GetRowOrDefault(additionalId)?.Name.ExtractText();
                    var actionName = _actions?.GetRowOrDefault(additionalId)?.Name.ExtractText();

                    if (row.Type == 2 && !string.IsNullOrWhiteSpace(actionName))
                    {
                        name = actionName;
                        isJobAction = true;
                    }
                    else if (!string.IsNullOrWhiteSpace(emoteName))
                    {
                        name = emoteName;
                        isEmoteBattle = additionalId is 113 or 114; // /bstance (113) or /vpose (114)
                    }
                    else if (!string.IsNullOrWhiteSpace(actionName))
                    {
                        name = actionName;
                        isJobAction = true;
                    }
                }

                if (string.IsNullOrWhiteSpace(name)) continue;

                var jobSpecific = catVal.HasValue && IsJobSpecificCategory(catVal.Value);
                var lower = name.ToLowerInvariant();
                var isGroundedBattleStance = isEmoteBattle
                    || lower.Contains("battle stance")
                    || lower.Contains("kampfhaltung")
                    || lower.Contains("posture de combat")
                    || lower.Contains("draw weapon")
                    || lower.Contains("victory");

                var isBattle = isGroundedBattleStance || isJobAction || jobSpecific;
                var displayName = isJobAction ? $"{name} (Skill)" : name;

                var iconId = row.Icon > 0 ? (uint)row.Icon : 0u;
                if (iconId == 0 && additionalId > 0)
                    iconId = isJobAction
                        ? (uint)(_actions?.GetRowOrDefault(additionalId)?.Icon ?? 0)
                        : _emotes?.GetRowOrDefault(additionalId)?.Icon ?? 0u;
                list.Add(new PoseOption((ushort)row.RowId, displayName, row.Category, isBattle, iconId));
            }
        }

        // Prioritize: Exact Battle Stance -> Category 1 (Job Battle Stances) -> Victory/Draw Weapon -> Job Skills -> Standing/Emotes
        list = list
            .OrderByDescending(p => p.Name.Contains("Battle Stance", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(p => p.Category == 1 && !p.Name.StartsWith("Standing", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(p => p.Name.Contains("Victory", StringComparison.OrdinalIgnoreCase)
                                   || p.Name.Contains("Draw Weapon", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(p => p.IsBattleRelated && !p.Name.EndsWith("(Skill)", StringComparison.Ordinal))
            .ThenByDescending(p => p.IsBattleRelated)
            .ThenBy(p => p.RowId)
            .ToList();

        _poseCache[classJobId] = list;
        return list;
    }

    public ushort GetDefaultBattlePose(uint classJobId)
    {
        if (_defaultBattlePoseCache.TryGetValue(classJobId, out var cached))
            return cached;

        var poses = GetPosesForJob(classJobId);

        var battleStance = poses.FirstOrDefault(p =>
            p.Name.Contains("Battle Stance", StringComparison.OrdinalIgnoreCase)
            || p.Name.Contains("Kampfhaltung", StringComparison.OrdinalIgnoreCase)
            || p.Name.Contains("Posture de combat", StringComparison.OrdinalIgnoreCase)
            || p.Name.Contains("戦う", StringComparison.OrdinalIgnoreCase));

        var cat1Battle = poses.FirstOrDefault(p =>
            p.Category == 1 && !p.Name.StartsWith("Standing", StringComparison.OrdinalIgnoreCase));

        var groundedCombat = poses.FirstOrDefault(p =>
            p.Name.Contains("Draw Weapon", StringComparison.OrdinalIgnoreCase)
            || p.Name.Contains("Victory", StringComparison.OrdinalIgnoreCase));

        var standing = poses.FirstOrDefault(p =>
            p.Name.StartsWith("Standing", StringComparison.OrdinalIgnoreCase));

        var chosen = battleStance?.RowId
            ?? cat1Battle?.RowId
            ?? groundedCombat?.RowId
            ?? standing?.RowId
            ?? poses.FirstOrDefault()?.RowId
            ?? (ushort)1;

        var topNames = string.Join(", ", poses.Take(12).Select(p => $"{p.RowId}[c{p.Category}]:{p.Name}"));
        _log.Information($"[Gearlight] Job {classJobId} poses ({poses.Count} total) top12=[{topNames}] -> default={chosen}");

        _defaultBattlePoseCache[classJobId] = chosen;
        return chosen;
    }

    // === Native Data Queries for Gearlight Self-Repair / Meld / Extract / Plates UI ===

    public unsafe uint GetFreeInventorySlots()
    {
        var inv = InventoryManager.Instance();
        return inv != null ? inv->GetEmptySlotsInBag() : 0u;
    }

    public unsafe List<RepairSlotStatus> GetEquippedRepairStatus()
    {
        var result = new List<RepairSlotStatus>();
        var live = ReadLiveEquippedSlots();
        var invMgr = InventoryManager.Instance();
        var playerState = PlayerState.Instance();

        foreach (var slotIdx in VisibleSlotIndices)
        {
            if (slotIdx == 13) continue; // Soul Crystal
            var slot = live.FirstOrDefault(s => s.SlotIndex == slotIdx);
            if (slot == null || slot.ItemId == 0) continue;

            var condPct = Math.Min(199, slot.Condition / 300);
            var needsRepair = slot.Condition < 30000;

            uint dmId = 0;
            var dmName = "Dark Matter";
            int dmOwned = 0;
            var jobAbbr = "—";
            int reqLv = 1;
            int playerLv = 0;

            var itemRow = _items?.GetRowOrDefault(slot.ItemId);
            if (itemRow.HasValue)
            {
                var it = itemRow.Value;
                var repairItemId = it.ItemRepair.ValueNullable?.Item.RowId ?? 0;
                if (repairItemId > 0)
                {
                    dmId = repairItemId;
                    dmName = _items?.GetRowOrDefault(repairItemId)?.Name.ExtractText() ?? "Dark Matter";
                    if (invMgr != null)
                        dmOwned = invMgr->GetInventoryItemCount(dmId, false, false, false, 0);
                }

                var cjId = it.ClassJobRepair.RowId;
                if (cjId > 0)
                {
                    jobAbbr = (_classJobs?.GetRowOrDefault(cjId)?.Abbreviation.ExtractText() ?? "DoH").ToUpperInvariant();
                    reqLv = Math.Max(1, it.LevelEquip - 10);
                    if (playerState != null)
                        playerLv = playerState->GetClassJobLevel((int)cjId, false);
                }
            }

            var canSelf = needsRepair && dmId > 0 && dmOwned > 0 && playerLv >= reqLv;
            result.Add(new RepairSlotStatus(
                SlotIndex: slot.SlotIndex,
                SlotName: slot.SlotName,
                ItemId: slot.ItemId,
                ItemName: slot.ItemName,
                IconId: slot.IconId,
                Rarity: slot.Rarity,
                ConditionPct: condPct,
                NeedsRepair: needsRepair,
                DarkMatterItemId: dmId,
                DarkMatterName: dmName,
                DarkMatterOwned: dmOwned,
                RepairJobAbbr: jobAbbr,
                RequiredJobLevel: reqLv,
                PlayerJobLevel: playerLv,
                CanSelfRepair: canSelf));
        }

        return result;
    }

    /// <summary>Crafter / gatherer / combat piece, from the jobs its ClassJobCategory allows.</summary>
    public GearDiscipline GetItemDiscipline(uint itemId)
    {
        var cat = _items?.GetRowOrDefault(itemId % 1_000_000)?.ClassJobCategory.RowId ?? 0;
        if (cat > 1)
        {
            if (IsJobInCategoryRow(cat, 8)) return GearDiscipline.Crafter;   // CRP
            if (IsJobInCategoryRow(cat, 16)) return GearDiscipline.Gatherer; // MIN
        }
        return GearDiscipline.Combat;
    }

    /// <summary>Crafter (Craftsmanship 70, Control 71, CP 11) / gatherer (Gathering 72, Perception 73, GP 10) / combat stat.</summary>
    public static GearDiscipline StatDiscipline(uint baseParamId) => baseParamId switch
    {
        70 or 71 or 11 => GearDiscipline.Crafter,
        72 or 73 or 10 => GearDiscipline.Gatherer,
        _ => GearDiscipline.Combat,
    };

    public unsafe List<InventoryMateriaOption> GetInventoryMaterias()
    {
        var counts = new Dictionary<uint, int>();
        var invMgr = InventoryManager.Instance();
        if (invMgr == null) return new List<InventoryMateriaOption>();

        InventoryType[] bags =
        [
            InventoryType.Inventory1,
            InventoryType.Inventory2,
            InventoryType.Inventory3,
            InventoryType.Inventory4,
        ];

        foreach (var bag in bags)
        {
            var container = invMgr->GetInventoryContainer(bag);
            if (container == null) continue;
            for (var i = 0; i < container->Size; i++)
            {
                var item = container->GetInventorySlot(i);
                if (item == null || item->ItemId == 0) continue;
                var baseId = item->GetBaseItemId();
                if (!_materiaByItemId.ContainsKey(baseId)) continue;
                var qty = Math.Max(1, item->Quantity);
                counts[baseId] = counts.GetValueOrDefault(baseId) + qty;
            }
        }

        var result = new List<InventoryMateriaOption>(counts.Count);
        foreach (var (itemId, qty) in counts)
        {
            if (!_materiaByItemId.TryGetValue(itemId, out var info)) continue;
            var name = _items?.GetRowOrDefault(itemId)?.Name.ExtractText() ?? $"Materia #{itemId}";
            var restricted = info.Grade is 5 or 7 or 9 or 11;
            result.Add(new InventoryMateriaOption(
                ItemId: itemId,
                Name: name,
                IconId: info.IconId,
                MateriaId: info.MateriaId,
                Grade: info.Grade,
                StatName: info.StatName,
                StatValue: info.Value,
                RequiredItemLevel: info.RequiredIlvl,
                Quantity: qty,
                IsOvermeldRestricted: restricted,
                BaseParamId: info.BaseParamId));
        }

        return result
            .OrderByDescending(m => m.Grade)
            .ThenBy(m => m.StatName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public SlotMeldCapabilities GetSlotMeldCapabilities(GearSlotInfo slot)
    {
        if (slot.ItemId == 0)
            return new SlotMeldCapabilities(0, 0, false, 0, 0, false);

        var row = _items?.GetRowOrDefault(slot.ItemId);
        var safe = (int)(row?.MateriaSlotCount ?? 0);
        var overmeld = row?.IsAdvancedMeldingPermitted ?? false;
        var max = safe == 0 ? 0 : (overmeld ? 5 : safe);
        var ilvl = row?.LevelItem.RowId ?? slot.ItemLevel;
        var count = slot.Materias.Count;
        return new SlotMeldCapabilities(safe, max, overmeld, ilvl, count, count < max);
    }

    /// <summary>
    /// Official FFXIV materia melding success rate (0..100%) for the next slot on a piece.
    /// Safe slots are always 100%; forbidden (overmeld) slots 1..4 depend on materia grade (I..XII).
    /// Returns 0 when an even-grade (VI/VIII/X/XII) materia is blocked past the 1st overmeld slot.
    /// </summary>
    public static int GetMeldSuccessChance(int grade, int currentMateriaCount, int safeSlots, bool isOvermeldRestricted)
    {
        if (currentMateriaCount < safeSlots)
            return 100;

        var overmeldIndex = currentMateriaCount - safeSlots; // 0 = 1st overmeld, 1 = 2nd, 2 = 3rd, 3 = 4th
        if (overmeldIndex < 0 || overmeldIndex > 3)
            return 0;
        if (overmeldIndex > 0 && isOvermeldRestricted)
            return 0;

        return grade switch
        {
            1 => overmeldIndex switch { 0 => 45, 1 => 24, 2 => 14, _ => 8 },
            2 => overmeldIndex switch { 0 => 35, 1 => 19, 2 => 11, _ => 7 },
            3 => overmeldIndex switch { 0 => 29, 1 => 16, 2 => 10, _ => 6 },
            4 => overmeldIndex switch { 0 => 24, 1 => 14, 2 => 8, _ => 6 },
            _ => overmeldIndex switch { 0 => 17, 1 => 10, 2 => 7, _ => 5 },
        };
    }

    public unsafe (bool Loaded, bool CanApplyNow, List<GlamourPlateInfo> Plates) GetGlamourPlatesInfo()
    {
        var canApply = FFXIVClientStructs.FFXIV.Client.UI.UIGlobals.CanApplyGlamourPlates(true);
        var mm = MirageManager.Instance();
        var loaded = mm != null && mm->GlamourPlatesLoaded;
        var plateSpan = mm != null ? mm->GlamourPlates : default;
        var count = loaded && plateSpan.Length > 0 ? Math.Min(20, plateSpan.Length) : 20;

        var list = new List<GlamourPlateInfo>(count);
        for (var i = 0; i < count; i++)
        {
            var previews = new List<GlamourPlateSlotPreview>();
            if (loaded && i < plateSpan.Length)
            {
                var plate = plateSpan[i];
                var itemIds = plate.ItemIds;
                var stain0Ids = plate.Stain0Ids;
                var stain1Ids = plate.Stain1Ids;

                for (var s = 0; s < itemIds.Length; s++)
                {
                    var rawId = itemIds[s];
                    if (rawId == 0) continue;
                    var itemId = rawId >= 1_000_000 ? rawId - 1_000_000 : rawId;
                    var itemRow = _items?.GetRowOrDefault(itemId);
                    var itemName = itemRow?.Name.ExtractText() ?? $"Item #{itemId}";
                    var iconId = (uint)(itemRow?.Icon ?? 0);
                    var st0 = s < stain0Ids.Length ? stain0Ids[s] : (byte)0;
                    var st1 = s < stain1Ids.Length ? stain1Ids[s] : (byte)0;
                    var (_, col0) = ResolveStain(st0);
                    var (_, col1) = ResolveStain(st1);

                    previews.Add(new GlamourPlateSlotPreview(s, itemId, itemName, iconId, st0, col0, st1, col1));
                }
            }

            list.Add(new GlamourPlateInfo((byte)(i + 1), loaded, previews));
        }

        return (loaded, canApply, list);
    }

    private static bool IsJobSpecificCategory(ClassJobCategory c)
    {
        int count = 0;
        if (c.GLA) count++; if (c.PGL) count++; if (c.MRD) count++; if (c.LNC) count++;
        if (c.ARC) count++; if (c.CNJ) count++; if (c.THM) count++; if (c.PLD) count++;
        if (c.MNK) count++; if (c.WAR) count++; if (c.DRG) count++; if (c.BRD) count++;
        if (c.WHM) count++; if (c.BLM) count++; if (c.ACN) count++; if (c.SMN) count++;
        if (c.SCH) count++; if (c.ROG) count++; if (c.NIN) count++; if (c.MCH) count++;
        if (c.DRK) count++; if (c.AST) count++; if (c.SAM) count++; if (c.RDM) count++;
        if (c.BLU) count++; if (c.GNB) count++; if (c.DNC) count++; if (c.RPR) count++;
        if (c.SGE) count++; if (c.VPR) count++; if (c.PCT) count++;
        return count is > 0 and <= 4;
    }

    public bool IsItemEquippableByJob(uint itemId, uint classJobId)
    {
        if (itemId == 0) return true;
        var row = _items?.GetRowOrDefault(itemId);
        if (!row.HasValue) return true;
        return IsJobInCategoryRow(row.Value.ClassJobCategory.RowId, classJobId);
    }

    public bool IsJobInCategoryRow(uint categoryRowId, uint classJobId)
    {
        if (categoryRowId <= 1) return true;
        if (classJobId == 0 || _classJobCategories == null) return false;
        var row = _classJobCategories.GetRowOrDefault(categoryRowId);
        return row.HasValue && IsJobInCategory(row.Value, classJobId);
    }

    private static bool IsJobInCategory(ClassJobCategory c, uint jobId) => jobId switch
    {
        1 => c.GLA,
        2 => c.PGL,
        3 => c.MRD,
        4 => c.LNC,
        5 => c.ARC,
        6 => c.CNJ,
        7 => c.THM,
        8 => c.CRP,
        9 => c.BSM,
        10 => c.ARM,
        11 => c.GSM,
        12 => c.LTW,
        13 => c.WVR,
        14 => c.ALC,
        15 => c.CUL,
        16 => c.MIN,
        17 => c.BTN,
        18 => c.FSH,
        19 => c.PLD,
        20 => c.MNK,
        21 => c.WAR,
        22 => c.DRG,
        23 => c.BRD,
        24 => c.WHM,
        25 => c.BLM,
        26 => c.ACN,
        27 => c.SMN,
        28 => c.SCH,
        29 => c.ROG,
        30 => c.NIN,
        31 => c.MCH,
        32 => c.DRK,
        33 => c.AST,
        34 => c.SAM,
        35 => c.RDM,
        36 => c.BLU,
        37 => c.GNB,
        38 => c.DNC,
        39 => c.RPR,
        40 => c.SGE,
        41 => c.VPR,
        42 => c.PCT,
        _ => c.ADV,
    };

    private static string Capitalize(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return s;
        return char.ToUpperInvariant(s[0]) + s[1..];
    }

    /// <summary>Job names: every word starts uppercase (the game's English names are lowercase: "dark knight").</summary>
    private static string CapitalizeJob(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return s;
        var chars = s.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
            if (i == 0 || chars[i - 1] == ' ' || chars[i - 1] == '-')
                chars[i] = char.ToUpperInvariant(chars[i]);
        return new string(chars);
    }

    public unsafe PlayerProfileInfo? GetPlayerProfileInfo()
    {
        if (!_playerState.IsLoaded) return null;

        var nativePs = PlayerState.Instance();
        var local = _objectTable.LocalPlayer;
        var chara = local != null ? (Character*)local.Address : null;
        var isFemale = nativePs != null
            ? nativePs->Sex == 1
            : _playerState.Sex.ToString().Equals("Female", StringComparison.OrdinalIgnoreCase);

        ushort titleId = chara != null ? chara->TitleId : (ushort)0;
        var titleName = string.Empty;
        var titleIsPrefix = false;
        if (titleId > 0 && _titles?.GetRowOrDefault(titleId) is { } titleRow)
        {
            titleName = isFemale ? titleRow.Feminine.ExtractText() : titleRow.Masculine.ExtractText();
            if (string.IsNullOrWhiteSpace(titleName))
                titleName = titleRow.Masculine.ExtractText();
            titleIsPrefix = titleRow.IsPrefix;
        }

        var fcTag = chara != null
            ? chara->FreeCompanyTagString.Trim('\0', ' ')
            : string.Empty;

        var raceName = isFemale
            ? (_playerState.Race.ValueNullable?.Feminine.ExtractText() ?? string.Empty)
            : (_playerState.Race.ValueNullable?.Masculine.ExtractText() ?? string.Empty);
        if (string.IsNullOrWhiteSpace(raceName))
            raceName = _playerState.Race.ValueNullable?.Masculine.ExtractText() ?? string.Empty;

        var tribeName = isFemale
            ? (_playerState.Tribe.ValueNullable?.Feminine.ExtractText() ?? string.Empty)
            : (_playerState.Tribe.ValueNullable?.Masculine.ExtractText() ?? string.Empty);
        if (string.IsNullOrWhiteSpace(tribeName))
            tribeName = _playerState.Tribe.ValueNullable?.Masculine.ExtractText() ?? string.Empty;

        var guardianName = _playerState.GuardianDeity.ValueNullable?.Name.ExtractText() ?? string.Empty;
        var guardianIcon = (uint)(_playerState.GuardianDeity.ValueNullable?.Icon ?? 0);

        var startTownName = _playerState.StartTown.ValueNullable?.Name.ExtractText() ?? string.Empty;
        var startTownIcon = (uint)Math.Max(0, _playerState.StartTown.ValueNullable?.Icon ?? 0);

        var gcId = (byte)_playerState.GrandCompany.RowId;
        var gcName = _playerState.GrandCompany.ValueNullable?.Name.ExtractText() ?? string.Empty;
        if (gcId == 0 || string.IsNullOrWhiteSpace(gcName))
            gcName = Loc.T("Sem Grand Company");

        byte gcRank = gcId > 0 && nativePs != null ? nativePs->GetGrandCompanyRank() : (byte)0;
        var gcRankName = ResolveGrandCompanyRankName(gcId, gcRank, isFemale);
        uint gcRankIcon = 0;
        if (gcId > 0 && gcRank > 0 && _gcRanks?.GetRowOrDefault(gcRank) is { } gcRankRow)
        {
            var rawIcon = gcId switch
            {
                1 => gcRankRow.IconMaelstrom,
                2 => gcRankRow.IconSerpents,
                3 => gcRankRow.IconFlames,
                _ => 0,
            };
            if (rawIcon > 0) gcRankIcon = (uint)rawIcon;
        }

        var (mentorName, mentorIcon) = ResolveMentorStatus();
        return new PlayerProfileInfo(
            Name: _playerState.CharacterName,
            HomeWorld: _playerState.HomeWorld.ValueNullable?.Name.ExtractText() ?? string.Empty,
            TitleId: titleId,
            Title: titleName,
            TitleIsPrefix: titleIsPrefix,
            FreeCompanyTag: fcTag,
            RaceName: raceName,
            TribeName: tribeName,
            GuardianName: guardianName,
            GuardianIconId: guardianIcon,
            BirthMonth: _playerState.BirthMonth,
            BirthDay: _playerState.BirthDay,
            StartTownName: startTownName,
            StartTownIconId: startTownIcon,
            GrandCompanyId: gcId,
            GrandCompanyName: gcName,
            GrandCompanyRank: gcRank,
            GrandCompanyRankName: gcRankName,
            GrandCompanyRankIconId: gcRankIcon,
            PlayerCommendations: _playerState.PlayerCommendations,
            IsMentor: _playerState.IsMentor,
            IsBattleMentor: _playerState.IsBattleMentor,
            IsTradeMentor: _playerState.IsTradeMentor,
            MentorName: mentorName,
            MentorIconId: mentorIcon);
    }

    /// <summary>
    /// The status badge of the Profile card: the mentor / New Adventurer (sprout) / Returner / Trial Adventurer online
    /// status the player is displaying; for a mentor displaying something else, the crown their qualifications give
    /// (both = Mentor). Name and icon come from the OnlineStatus sheet (client language).
    /// OnlineStatus rows: 27 Mentor, 28 PvE Mentor, 29 Trade Mentor, 30 PvP Mentor, 31 Returner, 32 New Adventurer, 44 Trial Adventurer.
    /// </summary>
    private (string Name, uint Icon) ResolveMentorStatus()
    {
        uint row = _objectTable.LocalPlayer?.OnlineStatus.RowId ?? 0;
        if (row is not (27 or 28 or 29 or 30 or 31 or 32 or 44))
        {
            if (!_playerState.IsMentor) return (string.Empty, 0);
            row = _playerState.IsBattleMentor && _playerState.IsTradeMentor ? 27u
                : _playerState.IsBattleMentor ? 28u
                : _playerState.IsTradeMentor ? 29u : 27u;
        }
        var st = _dataManager.GetExcelSheet<Lumina.Excel.Sheets.OnlineStatus>()?.GetRowOrDefault(row);
        return st is { } s ? (s.Name.ExtractText(), s.Icon) : (string.Empty, 0);
    }

    private string ResolveGrandCompanyRankName(byte gcId, byte rank, bool isFemale)
    {
        if (gcId == 0 || rank == 0) return string.Empty;

        string? text = null;
        switch (gcId)
        {
            case 1 when isFemale:
                if (_dataManager.GetExcelSheet<GCRankLimsaFemaleText>()?.GetRowOrDefault(rank) is { } r1f)
                    text = PickRankText(r1f.Singular.ExtractText(), r1f.NameRank.ExtractText());
                break;
            case 1:
                if (_dataManager.GetExcelSheet<GCRankLimsaMaleText>()?.GetRowOrDefault(rank) is { } r1m)
                    text = PickRankText(r1m.Singular.ExtractText(), r1m.NameRank.ExtractText());
                break;
            case 2 when isFemale:
                if (_dataManager.GetExcelSheet<GCRankGridaniaFemaleText>()?.GetRowOrDefault(rank) is { } r2f)
                    text = PickRankText(r2f.Singular.ExtractText(), r2f.NameRank.ExtractText());
                break;
            case 2:
                if (_dataManager.GetExcelSheet<GCRankGridaniaMaleText>()?.GetRowOrDefault(rank) is { } r2m)
                    text = PickRankText(r2m.Singular.ExtractText(), r2m.NameRank.ExtractText());
                break;
            case 3 when isFemale:
                if (_dataManager.GetExcelSheet<GCRankUldahFemaleText>()?.GetRowOrDefault(rank) is { } r3f)
                    text = PickRankText(r3f.Singular.ExtractText(), r3f.NameRank.ExtractText());
                break;
            case 3:
                if (_dataManager.GetExcelSheet<GCRankUldahMaleText>()?.GetRowOrDefault(rank) is { } r3m)
                    text = PickRankText(r3m.Singular.ExtractText(), r3m.NameRank.ExtractText());
                break;
        }

        return string.IsNullOrWhiteSpace(text) ? $"Rank {rank}" : text;

        static string? PickRankText(string? singular, string? nameRank)
            => !string.IsNullOrWhiteSpace(singular) ? singular : nameRank;
    }

    public unsafe List<TribeReputationInfo> GetTribeReputations()
    {
        var list = new List<TribeReputationInfo>();
        if (!_playerState.IsLoaded || _beastTribes == null) return list;

        var nativePs = PlayerState.Instance();
        foreach (var row in _beastTribes)
        {
            if (row.RowId == 0) continue;
            var name = row.Name.ExtractText();
            if (string.IsNullOrWhiteSpace(name)) continue;

            var tribeId = (byte)row.RowId;
            var rank = nativePs != null ? nativePs->GetBeastTribeRank(tribeId) : (byte)0;
            var curr = nativePs != null ? nativePs->GetBeastTribeCurrentReputation(tribeId) : (ushort)0;
            var needed = nativePs != null ? nativePs->GetBeastTribeNeededReputation(tribeId) : (ushort)0;
            var expId = (byte)row.Expansion.RowId;
            var expName = expId switch
            {
                0 => "A Realm Reborn",
                1 => "Heavensward",
                2 => "Stormblood",
                3 => "Shadowbringers",
                4 => "Endwalker",
                5 => "Dawntrail",
                _ => Loc.T("Expansão {0}", expId),
            };

            var rankName = ResolveTribeRankName(rank, needed, row.MaxRank);
            var iconId = row.IconReputation > 0 ? row.IconReputation : row.Icon;

            list.Add(new TribeReputationInfo(
                TribeId: tribeId,
                Name: Capitalize(name),
                IconId: iconId,
                Rank: rank,
                MaxRank: row.MaxRank,
                RankName: rankName,
                CurrentReputation: curr,
                NeededReputation: needed,
                ExpansionName: expName,
                ExpansionId: expId,
                DisplayOrder: row.DisplayOrder,
                IsUnlocked: rank > 0));
        }

        list.Sort((a, b) =>
        {
            var u = b.IsUnlocked.CompareTo(a.IsUnlocked);
            if (u != 0) return u;
            var e = b.ExpansionId.CompareTo(a.ExpansionId);
            return e != 0 ? e : a.DisplayOrder.CompareTo(b.DisplayOrder);
        });

        return list;
    }

    private string ResolveTribeRankName(byte rank, ushort neededRep, byte maxRank)
    {
        if (rank == 0) return Loc.T("Bloqueada");
        if (_beastRanks == null) return $"Rank {rank}/{maxRank}";

        if (neededRep > 0)
        {
            foreach (var r in _beastRanks)
            {
                if (r.RequiredReputation == neededRep)
                {
                    var txt = r.Name.ExtractText();
                    if (!string.IsNullOrWhiteSpace(txt)) return txt;
                }
            }
        }

        var fallbackIdx = (uint)Math.Max(0, rank - 1);
        var row = _beastRanks.GetRowOrDefault(fallbackIdx);
        var fallback = row?.Name.ExtractText();
        return !string.IsNullOrWhiteSpace(fallback) ? fallback : $"Rank {rank}/{maxRank}";
    }
}
