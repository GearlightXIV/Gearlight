using Gearlight.Localization;
using System.Numerics;
using Gearlight.Rendering;
using Gearlight.Services;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;

namespace Gearlight.Windows;

/// <summary>
/// Full-bleed Final Fantasy XIV 8.0-inspired Celestial Armory Showcase:
/// - Zero clunky title bar or rigid boxes: the entire window is a live 16:9 3D Hero Stage over official FFXIV map artwork!
/// - Top-Left: Majestic golden "GEARLIGHT" title + borderless vertical text navigation (JOBS / EQUIPAMENTOS / STATUS / BiS GUIDE / ESTÚDIO 3D)
/// - Mid-Left: Circular "ITEM LEVEL" dial gauge with golden BiS progress arc
/// - Center: 3D Hero framed by 12 frosted-glass radial gear slots with hairline connectors, golden BiS checkmarks, tooltips & native right-click menus!
/// - Top-Right: Framed live FFXIV Map Banner Card + borderless Character/Job/Lv header + quick native star actions (Meld / Extrair / Reparar / Plates)
/// - Bottom: job EXP bar (hidden at max level), floating pose bar, background gallery (🖼) and Studio (⚙) corner icons; close (✕) top-right.
/// - Floating translucent smoked-glass overlay drawers slide smoothly on demand whenever you click a navigation item!
/// </summary>
public sealed partial class ArmoryWindow : Window, IDisposable
{
    private enum OverlayDrawer
    {
        None = 0,
        Jobs = 1,
        Gear = 2,
        Stats = 3,
        Bis = 4,
        Studio = 5,
        Meld = 6,
        Extract = 7,
        Repair = 8,
        Plates = 9,
        Profile = 10,
        Backgrounds = 11,
        Lighting = 12,
        ClassOverview = 13, // not a drawer: the full class overview panel (left menu "CLASSES")
        Wardrobe = 14,
        Cleanup = 15,
        Frames = 16,
    }

    private readonly Configuration _config;
    private readonly HonorificBridge _honorific;
    private readonly GameDataService _gameData;
    private readonly GearActionService _gearActions;
    private readonly CustomPoseService _customPose;
    private readonly BisService _bisService;
    private readonly CharacterStageRenderer _stageRenderer;
    private readonly StageBackdropRenderer _backdropRenderer;
    private readonly FxaaPostProcessor _fxaa;
    private readonly FfFonts _fonts;
    private readonly ITextureProvider _textureProvider;
    private readonly IconCutoutCache _iconCutouts;
    private readonly StagePhotoService _photo;
    private volatile string? _pendingPhotoToast;
    private bool _supersampleWarned;
    private float _navGlamourCenterY; // vertical centre of the left menu's GLAMOUR row (the try-on icon lines up with it)
    private float _vitalsBottom;      // bottom of the top-centre HP/MP bars (0 when hidden)
    private readonly IClientState _clientState;

    private List<GearsetInfo> _gearsets = new();
    private List<CustomPoseFileEntry>? _cachedPoseFiles;
    private CharacterStatsSnapshot? _currentStats;
    private PlayerProfileInfo? _currentProfile;
    private List<TribeReputationInfo> _tribeReputations = new();
    private int _selectedGearsetId = -1;
    private int _meldSelectedSlot = 0;
    private byte _previewingPlateNumber;
    private int _profileTabMode = 0;
    private int _repFilterMode = 0;
    private string _gearsetSearch = string.Empty;
    private string _meldSearch = string.Empty;
    private string _poseSearch = string.Empty;
    private string _repSearch = string.Empty;
    private string _poseFolderDraft = string.Empty;
    private string _bgSearch = string.Empty;
    private string _customBisUrlInput = string.Empty;
    private string _customBisUrlForJob = string.Empty;
    private JobRoleCategory _roleFilter = JobRoleCategory.All;
    private OverlayDrawer _activeDrawer = OverlayDrawer.None; // right-hand drawer (Glamour, Status, Profile, BiS...)
    private bool _jobsOpen;                                      // left Jobs drawer: can stay open next to the right one
    private OverlayDrawer _drawingDrawer;                        // drawer whose content is being drawn (header ✕ target)
    private bool AnyDrawerOpen => _jobsOpen || _activeDrawer != OverlayDrawer.None;
    private float _refreshCooldown;
    private int _lastEquippedGearsetId = -1;
    private string? _toastMessage;
    private float _toastTimer;

    // Color Palette (FFXIV 8.0 Frosted Crystal Glass + Champagne Gold)
    private static readonly Vector4 ColDrawerBg = new(0.032f, 0.040f, 0.058f, 0.72f);
    private static readonly Vector4 ColBgCard = new(0.11f, 0.13f, 0.17f, 0.28f);
    private static readonly Vector4 ColBgCardHover = new(0.20f, 0.22f, 0.28f, 0.44f);
    private static readonly Vector4 ColBgCardSelected = new(0.30f, 0.23f, 0.11f, 0.46f);
    private static readonly Vector4 ColGlassWell = new(0.03f, 0.04f, 0.065f, 0.42f);
    private static readonly Vector4 ColGlassHairlineGold = new(0.92f, 0.80f, 0.44f, 0.42f);
    private static readonly Vector4 ColGold = new(0.95f, 0.79f, 0.38f, 1.0f);
    private static readonly Vector4 ColGoldMuted = new(0.76f, 0.62f, 0.32f, 0.86f);
    private static readonly Vector4 ColIvory = new(0.97f, 0.97f, 0.95f, 0.98f);
    private static readonly Vector4 ColTextDim = new(0.74f, 0.78f, 0.85f, 0.92f);
    private static readonly Vector4 ColGlamour = new(0.84f, 0.64f, 1.00f, 1.0f);
    private static readonly Vector4 ColBorder = new(0.94f, 0.95f, 0.99f, 0.17f);

    private static readonly (int SlotIdx, string Label)[] LeftArcSlots =
    [
        (0, "MAIN ARM"),
        (2, "HEAD"),
        (3, "BODY"),
        (4, "HANDS"),
        (6, "LEGS"),
        (7, "FEET"),
    ];

    private static readonly (int SlotIdx, string Label)[] RightArcSlots =
    [
        (1,  "OFF ARM"),
        (8,  "EARS"),
        (9,  "NECK"),
        (10, "WRISTS"),
        (11, "RIGHT RING"),
        (12, "LEFT RING"),
    ];

    public ArmoryWindow(
        Configuration config,
        GameDataService gameData,
        GearActionService gearActions,
        CustomPoseService customPose,
        BisService bisService,
        CharacterStageRenderer stageRenderer,
        StageBackdropRenderer backdropRenderer,
        FxaaPostProcessor fxaa,
        FfFonts fonts,
        ITextureProvider textureProvider,
        IClientState clientState,
        HonorificBridge honorific,
        StagePhotoService photo)
        : base("Gearlight###GearlightMain")
    {
        _photo = photo;
        _honorific = honorific;
        _config = config;
        StagePhotoService.CustomFolder = config.PhotoFolderPath ?? string.Empty;
        _gameData = gameData;
        _gearActions = gearActions;
        _customPose = customPose;
        _bisService = bisService;
        _stageRenderer = stageRenderer;
        _backdropRenderer = backdropRenderer;
        _fxaa = fxaa;
        _fonts = fonts;
        _textureProvider = textureProvider;
        _iconCutouts = new IconCutoutCache(textureProvider, gameData);
        _clientState = clientState;

        _poseFolderDraft = string.IsNullOrWhiteSpace(_config.CustomPoseFolder)
            ? _customPose.DefaultPoseFolder
            : _config.CustomPoseFolder;
        _gearActions.OnActionCompleted += OnGearActionCompleted;

        Size = new Vector2(1340, 760);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(1100, 620), // below this the stage, gear arcs and HUD run into each other
            MaximumSize = new Vector2(3840, 2160),
        };
        // Full-bleed borderless FF 8.0 showcase window (draggable via top drag zone or empty canvas, ESC or ✕ closes!)
        Flags = ImGuiWindowFlags.NoTitleBar
              | ImGuiWindowFlags.NoScrollbar
              | ImGuiWindowFlags.NoScrollWithMouse;
        RespectCloseHotkey = false; // ESC is handled step by step by HandleEscape (drawers first, then the window)
    }

    public override void OnOpen()
    {
        ResetOpenAnimations();
        if (_inspect != null) // opened by Gearlight Inspect: show the inspected player
        {
            if (!_stageRenderer.InspectMode || !_stageRenderer.IsSceneAlive) _stageRenderer.LoadInspectPreview(_inspect);
            return;
        }
        if (_reloadLocalOnOpen) // last session ended in Inspect: the hibernated scene is someone else
        {
            _reloadLocalOnOpen = false;
            _previewingPlateNumber = 0;
            RefreshData(selectEquipped: true);
            _stageRenderer.LoadLocalPlayer();
            return;
        }

        // The stage hibernates while the window is closed (see CharacterStageRenderer.Update): when it is still alive,
        // keep the exact scene (paused frame, emote, camera, gearset / glamour plate preview) instead of reloading.
        if (_stageRenderer.IsSceneAlive)
        {
            RefreshData(selectEquipped: false);
            return;
        }

        _previewingPlateNumber = 0;
        RefreshData(selectEquipped: true);
        _stageRenderer.LoadLocalPlayer();
    }

    private bool _popupOpenLastFrame;

    /// <summary>
    /// ESC, one step at a time: popups / menus close themselves (ImGui), then the class overview, the right-hand
    /// drawer, the Jobs drawer, and then the window (in Examine too: closing ends it, like the game's own window).
    /// </summary>
    public bool HandleEscape()
    {
        if (!IsOpen || _popupOpenLastFrame || _passThrough) return false;
        if (_tourStep >= 0) { EndTour(); return true; }
        if (_classOverviewOpen) { _classOverviewOpen = false; return true; }
        if (_activeDrawer != OverlayDrawer.None) { _activeDrawer = OverlayDrawer.None; return true; }
        if (_jobsOpen) { CloseJobsDrawer(); return true; }
        if (_tryOnMode) { ExitTryOnMode(); return true; }
        IsOpen = false;
        return true;
    }

    public override void OnClose()
    {
        ShowcaseOnWindowClosed();
        _gearActions.RestoreGamePrompt();
        ClearPendingDyes();
        _pendingEquipGearset = null;
        _passThrough = false;
        _passThroughBy = null;
        _passAlpha = 1f;
        Flags &= ~ImGuiWindowFlags.NoInputs;
        _searchEditing = false;
        _searchDraft = string.Empty;
        _pendingTryOnLook = null;
        if (_tryOnReturnInspect != null)
        {
            _tryOnReturnInspect = null;
            _stageRenderer.ClearInspectShowcase();
            CloseGameInspectWindow?.Invoke();
        }
        _activeDrawer = OverlayDrawer.None;
        _jobsOpen = false;
        _classOverviewOpen = false;
        var hadTryOn = _tryOnMode || _stageRenderer.TryOnCount > 0;
        var hadManualSwaps = _stageRenderer.HasManualSwappedSlots;
        _stageRenderer.ClearManualSwappedSlots();
        if (_tryOnMode) ExitTryOnMode(); // leaving Try On undoes the tried pieces
        else if (_stageRenderer.TryOnCount > 0) _stageRenderer.RevertAllTryOn();
        if (hadTryOn || hadManualSwaps)
        {
            // drop the hibernated render target so reopening fades in clean (with Glamourer automation restored)
            _reloadLocalOnOpen = true;
            _stageRenderer.ReleaseView();
        }
        if (_inspect != null)
        {
            _inspect = null;
            _showcasePreviewingSelf = false;
            _reloadLocalOnOpen = true;
            _stageRenderer.ClearInspectShowcase();
            _stageRenderer.RestoreGameInspectBackground();
            CloseGameInspectWindow?.Invoke();
        }
    }

    public void RefreshData(bool selectEquipped = false)
    {
        if (!_clientState.IsLoggedIn) return;
        _gearsets = _gameData.GetGearsets();
        var liveSlots = _gameData.ReadLiveEquippedSlots();
        _currentStats = _gameData.GetCurrentPlayerStats(liveSlots);
        _currentProfile = _gameData.GetPlayerProfileInfo();
        _tribeReputations = _gameData.GetTribeReputations();

        if (selectEquipped || _selectedGearsetId < 0 || !_gearsets.Any(g => g.Id == _selectedGearsetId))
        {
            var eq = _gearsets.FirstOrDefault(g => g.IsEquipped) ?? _gearsets.FirstOrDefault();
            _selectedGearsetId = eq?.Id ?? -1;
        }
    }

    private void ShowToast(string message)
    {
        _toastMessage = message;
        _toastTimer = 2.8f;
        _toastShownAt = ImGui.GetTime();
    }

    private double _toastShownAt;

    /// <summary>
    /// Bottom message (meld / repair / extract results, saved photo...) in the drawers' look: smoked glass, gold
    /// hairline, a gold glint with diamonds on top, a diamond before the text in the game's Axis font. Rises and fades
    /// in, fades out at the end.
    /// </summary>
    private void DrawToast(ImDrawListPtr dl, Vector2 min, Vector2 max, Vector2 size, float uiScale)
    {
        var msg = _toastMessage!;
        var outFade = Math.Clamp(_toastTimer / 0.4f, 0f, 1f);
        var enter = UiAnim.Reduced ? 1f : UiAnim.EaseOut((float)((ImGui.GetTime() - _toastShownAt) / 0.22));
        var a = outFade * enter;
        if (a <= 0.01f) return;

        var fs = MathF.Round(15f * MathF.Min(uiScale, 1.3f));
        using (_fonts.PickAxis(fs).Push())
        {
            var ts = StageBackdropRenderer.CalcScaledTextSize(msg, fs);
            var padX = MathF.Round(16f * uiScale);
            var padY = MathF.Round(7f * uiScale);
            var dia = MathF.Round(3f * uiScale);
            var diaGap = MathF.Round(9f * uiScale);
            var w = MathF.Round(ts.X + padX * 2f + dia * 2f + diaGap);
            var h = MathF.Round(ts.Y + padY * 2f);
            var rise = MathF.Round((1f - enter) * 8f * uiScale);
            var tMin = new Vector2(MathF.Round(min.X + (size.X - w) * 0.5f), MathF.Round(max.Y - 82f * Math.Min(uiScale, 1.2f) - h + rise));
            var tMax = tMin + new Vector2(w, h);
            uint C(Vector4 c) => ImGui.ColorConvertFloat4ToU32(c with { W = c.W * a });

            // soft shadow, glass, top sheen, gold hairline
            dl.AddRectFilled(tMin - new Vector2(3f, 2f), tMax + new Vector2(3f, 4f), C(new Vector4(0f, 0f, 0f, 0.30f)), 9f);
            dl.AddRectFilled(tMin, tMax, C(new Vector4(0.035f, 0.042f, 0.062f, 0.90f)), 7f);
            dl.AddRectFilled(tMin + new Vector2(1f, 1f), new Vector2(tMax.X - 1f, tMin.Y + h * 0.45f), C(new Vector4(0.98f, 0.95f, 0.88f, 0.045f)), 7f, ImDrawFlags.RoundCornersTop);
            dl.AddRect(tMin, tMax, C(new Vector4(0.92f, 0.85f, 0.66f, 0.38f)), 7f, ImDrawFlags.None, 1f);

            // gold glint along the top edge, diamonds at its ends (same as the drawers)
            var gl = new Vector2(MathF.Round(tMin.X + w * 0.18f), tMin.Y);
            var gr = new Vector2(MathF.Round(tMax.X - w * 0.18f), tMin.Y);
            dl.AddLine(gl, gr, C(new Vector4(0.95f, 0.81f, 0.42f, 0.60f)), 1.2f);
            StageBackdropRenderer.DrawDiamondFilled(dl, gl, 2.2f * uiScale, C(ColGold));
            StageBackdropRenderer.DrawDiamondFilled(dl, gr, 2.2f * uiScale, C(ColGold));

            // diamond bullet + message
            var midY = (tMin.Y + tMax.Y) * 0.5f;
            StageBackdropRenderer.DrawDiamondFilled(dl, new Vector2(MathF.Round(tMin.X + padX + dia), MathF.Round(midY)), dia, C(ColGold));
            StageBackdropRenderer.AddScaledTextShadow(dl,
                new Vector2(MathF.Round(tMin.X + padX + dia * 2f + diaGap), MathF.Round(midY - ts.Y * 0.5f)),
                fs, C(new Vector4(0.97f, 0.96f, 0.92f, 1f)), msg, 0.55f * a);
        }
    }

    public override void PreDraw()
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, StageBackdropRenderer.WindowCornerRadius);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 8f);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 5f);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 7f);
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarRounding, 6f);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8, 6));

        // no ImGui window background: Draw paints its own (DrawOuterAtmosphere, same colour and rounding, first thing
        // every frame). ImGui's anti-aliased fill sat ~0.5 px outside the gold border's curve and showed as a dark
        // sliver at the rounded corners.
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.PopupBg, new Vector4(0.042f, 0.050f, 0.072f, 0.94f));
        // no ImGui border: Draw draws one smooth gold line itself (StageBackdropRenderer.DrawWindowBorder)
        ImGui.PushStyleColor(ImGuiCol.Border, Vector4.Zero); // the border is drawn by Draw (StageBackdropRenderer.DrawWindowBorder)
        ImGui.PushStyleColor(ImGuiCol.FrameBg, new Vector4(0.09f, 0.11f, 0.16f, 0.92f));
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, new Vector4(0.14f, 0.17f, 0.24f, 0.96f));
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.12f, 0.15f, 0.21f, 0.86f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.22f, 0.26f, 0.34f, 0.96f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.36f, 0.28f, 0.13f, 1.0f));
        ImGui.PushStyleColor(ImGuiCol.SliderGrab, ColGold);
        ImGui.PushStyleColor(ImGuiCol.SliderGrabActive, new Vector4(1.0f, 0.86f, 0.48f, 1.0f));
        ImGui.PushStyleColor(ImGuiCol.CheckMark, ColGold);
        ImGui.PushStyleColor(ImGuiCol.Header, new Vector4(0.22f, 0.18f, 0.11f, 0.95f));
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, new Vector4(0.30f, 0.24f, 0.14f, 0.98f));
        ImGui.PushStyleColor(ImGuiCol.HeaderActive, new Vector4(0.38f, 0.30f, 0.16f, 1.0f));
    }

    public override void PostDraw()
    {
        _popupOpenLastFrame = ImGui.IsPopupOpen(string.Empty, ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel);
        ImGui.PopStyleColor(14);
        ImGui.PopStyleVar(7);
    }

    public override void Draw()
    {
        // Restore inner breathing room for all child tooltips, right-click popups, and overlays while keeping main window full-bleed
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12f, 9f));
        // drawers / popups keep the gold hairline even when the window frame hid the window's own border (PreDraw)
        ImGui.PushStyleColor(ImGuiCol.Border, ColGlassHairlineGold);
        // Default text in the game's Axis font instead of Dalamud's (softer, looked low-res next to the game fonts).
        // Sized from the font Dalamud uses now, so a larger Dalamud font scale keeps larger text. Explicit font pushes
        // (Miedinger, Jupiter...) still win; tooltips and popups inherit this one.
        var baseFont = _fonts.PickAxis(ImGui.GetFontSize()).Push();
        try
        {
            var dt = ImGui.GetIO().DeltaTime;
        _backdropRenderer.AdvanceTime(dt);
        TickUiAnimations();
        TickPassThrough(ImGui.GetWindowPos(), ImGui.GetWindowPos() + ImGui.GetWindowSize());

        if (!_supersampleWarned && _stageRenderer.SupersamplingDisabledReason != null)
        {
            _supersampleWarned = true; // once per session: the stage still works, just without the extra sharpness
            ShowToast(Loc.T("Supersampling desativado nesta sessão (incompatível com esta versão do jogo). Detalhes no Studio 3D."));
        }

        if (_pendingPhotoToast is { } photoToast) // set by the photo worker thread
        {
            _pendingPhotoToast = null;
            ShowToast(photoToast);
        }

        if (_toastTimer > 0f)
        {
            _toastTimer -= dt;
            if (_toastTimer <= 0f) _toastMessage = null;
        }

        _refreshCooldown -= dt;
        if (_refreshCooldown <= 0f)
        {
            _refreshCooldown = 0.5f;
            var currentGsId = GetActiveGearsetIndexFast();
            var currentJob = GetCurrentClassJobFast();
            if (_gearsets.Count == 0)
            {
                _lastEquippedGearsetId = currentGsId;
                _lastClassJobId = currentJob;
                RefreshData(selectEquipped: false);
            }
            else if (_lastClassJobId == 0)
            {
                // first reading after load: just remember it (don't wipe a hibernated scene)
                _lastEquippedGearsetId = currentGsId;
                _lastClassJobId = currentJob;
            }
            else if (currentGsId != _lastEquippedGearsetId || currentJob != _lastClassJobId)
            {
                // Job/gearset changed through the game's own UI: follow it (select the new gearset, drop any
                // Try On / Examine / gearset / plate preview and reload the stage with the live character).
                _lastEquippedGearsetId = currentGsId;
                _lastClassJobId = currentJob;
                _previewingPlateNumber = 0;
                _platesFocus = 0;
                if (_tryOnMode) ExitTryOnMode();
                if (_inspect != null) ExitInspect();
                else
                {
                    RefreshData(selectEquipped: true);
                    _stageRenderer.LoadLocalPlayer();
                }
            }

            // Worn gear vs. the saved gearset: drives the "save gearset" mini button, and refreshes the slots when
            // a piece is swapped through the game's own UI.
            var (changedSlots, liveSig) = _gameData.GetUnsavedGearsetChanges(currentGsId);
            // the gearset index can be another job's (weapon swapped by hand): then there's nothing to "save", only to create
            _unsavedGearsetSlots = _gearsets.Any(g => g.IsEquipped && g.Id != GameDataService.NoGearsetId) ? changedSlots : 0;
            if (_lastLiveGearSignature != 0 && liveSig != 0 && liveSig != _lastLiveGearSignature)
                RefreshData(selectEquipped: false);
            _lastLiveGearSignature = liveSig;
        }

        TickPlateLoad();

        var min = ImGui.GetWindowPos();
        var size = ImGui.GetWindowSize();
        var max = min + size;
        // Scale from the height AND the width (the layout is designed for ~1300x740): with the height alone a narrow
        // window kept full-size elements and they piled up. A little below 1 on small windows; not lower, or text
        // would be drawn too far from the game fonts' native sizes (blurry).
        var uiScale = Math.Clamp(MathF.Min(size.Y / 740f, size.X / 1300f), 0.9f, 1.75f);
        var dl = ImGui.GetWindowDrawList();

        WindowShape.Active = null;
        if (!_clientState.IsLoggedIn)
        {
            _backdropRenderer.DrawOuterAtmosphere(dl, min, max, _config.Theme);
            StageBackdropRenderer.DrawWindowBorder(dl, min, max);
            DrawCenteredMessage(dl, min, size, Loc.T("Entre com um personagem no FFXIV para usar a Gearlight."));
            DrawCornerCircleButtons(dl, min, max, uiScale);
            return;
        }

        var selectedGearset = _gearsets.FirstOrDefault(g => g.Id == _selectedGearsetId)
                              ?? _gearsets.FirstOrDefault(g => g.IsEquipped)
                              ?? _gearsets.FirstOrDefault();
        if (_inspect != null) selectedGearset = _inspect.Gearset;
        else selectedGearset = GearsetWithBackground(selectedGearset);
        TickTour();
        TickInspectShowcase();
        UpdateGamepad(min, max, selectedGearset);
        TourInputBlocker(min, size);
        TourHideMouse();
        TickPendingTryOnLook(selectedGearset);
        TickStageUndo(selectedGearset);
        RevertDyePreviewWhenClosed();

        // === LAYER 1: FULL-BLEED 16:9 3D CHARACTER + OFFICIAL FFXIV MAP ARTWORK ===
        // a shaped frame (burnt paper) clips every full-window layer up to the frame itself
        WindowShape.Active = CurrentWindowShape(min, max);
        _backdropRenderer.DrawOuterAtmosphere(dl, min, max, _stageRenderer.EffectiveTheme);
        var stageAspect = size.X / Math.Max(1f, size.Y);
        _stageRenderer.SetStageAspectRatio(stageAspect);
        _stageLayers.Clear();

        // the stage image fades in when it comes up with nothing held before it (first load, no "Loading" text)
        _stageShownFor = _stageRenderer.IsLoadingModel && !_stageRenderer.IsHoldingTryOnFrame ? 0f : _stageShownFor + ImGui.GetIO().DeltaTime;

        // Try On weapon rebuild: copy the last frame aside when it starts, cross-fade it away when the new one is up
        var holding = _stageRenderer.IsHoldingTryOnFrame;
        if (holding && !_wasHoldingFrame) _fxaa.SnapshotOutput();
        var heldTex = _fxaa.HeldOutput;
        if (!holding && _wasHoldingFrame) _heldFade = heldTex.IsNull ? 0f : HeldFadeSeconds;
        else if (!holding && _heldFade > 0f) _heldFade = MathF.Max(0f, _heldFade - ImGui.GetIO().DeltaTime);
        _wasHoldingFrame = holding;

        if (_stageRenderer.ExpectsSplitHeroColumn)
        {
            if (_stageRenderer.FullBackgroundWrap is { } fullBgWrap)
            {
                StageBackdropRenderer.AddImageShaped(dl, fullBgWrap.Handle, min, max, Vector2.Zero, Vector2.One, 0xFFFFFFFF,
                    StageBackdropRenderer.WindowCornerRadius);
                _stageLayers.Add((fullBgWrap.Handle, min, max, Vector2.Zero, Vector2.One));
            }

            if (_stageRenderer.UsesSplitHeroColumn && _stageRenderer.TryGetRenderTexture(out var rawTexId, out var texSize))
            {
                var heroW = MathF.Min(size.X, size.Y * _stageRenderer.LayoutHeroAspect);
                var heroMin = new Vector2(min.X + (size.X - heroW) * 0.5f, min.Y);
                var heroMax = new Vector2(heroMin.X + heroW, max.Y);
                var texId = _fxaa.Process(
                    rawTexId,
                    texSize,
                    heroMax - heroMin,
                    _config.EnableFxaa,
                    _config.FxaaPasses,
                    featherHorizontalEdges: true);
                var appear = StageAppearColor();
                StageBackdropRenderer.AddImageShaped(dl, texId, heroMin, heroMax, _stageRenderer.DisplayUv.Uv0, _stageRenderer.DisplayUv.Uv1, appear,
                    heroW >= size.X - 1f ? StageBackdropRenderer.WindowCornerRadius : 0f);
                _stageLayers.Add((texId, heroMin, heroMax, _stageRenderer.DisplayUv.Uv0, _stageRenderer.DisplayUv.Uv1));
                if (_heldFade > 0f && !heldTex.IsNull)
                    DrawHeldStageFrame(dl, heldTex, heroMin, heroMax, heroW >= size.X - 1f, _heldFade / HeldFadeSeconds);
            }
            else if (_stageRenderer.IsHoldingTryOnFrame && !heldTex.IsNull)
            {
                // stage rebuild: keep the last frame up instead of blinking (fades out over the new render); also while
                // a job's own background is still being built (no hero slice yet)
                var heroW = MathF.Min(size.X, size.Y * _stageRenderer.LayoutHeroAspect);
                var heroMin = new Vector2(min.X + (size.X - heroW) * 0.5f, min.Y);
                DrawHeldStageFrame(dl, heldTex, heroMin, new Vector2(heroMin.X + heroW, max.Y), heroW >= size.X - 1f, 1f);
            }
            else
            {
                var msg = string.IsNullOrWhiteSpace(_stageRenderer.StatusText)
                    ? Loc.T("Carregando modelo 3D...")
                    : _stageRenderer.StatusText;
                if (!_stageRenderer.HoldingForPause && !_stageRenderer.IsLoadingModel && !string.IsNullOrWhiteSpace(_stageRenderer.StatusText)) DrawCenteredMessage(dl, min, size, msg);
            }
        }
        else if (_stageRenderer.TryGetRenderTexture(out var rawTexId, out var texSize))
        {
            var texId = _fxaa.Process(
                rawTexId,
                texSize,
                size,
                _config.EnableFxaa,
                _config.FxaaPasses,
                featherHorizontalEdges: false);
            StageBackdropRenderer.AddImageShaped(dl, texId, min, max, _stageRenderer.DisplayUv.Uv0, _stageRenderer.DisplayUv.Uv1, StageAppearColor(),
                StageBackdropRenderer.WindowCornerRadius);
            _stageLayers.Add((texId, min, max, _stageRenderer.DisplayUv.Uv0, _stageRenderer.DisplayUv.Uv1));
            if (_heldFade > 0f && !heldTex.IsNull)
                DrawHeldStageFrame(dl, heldTex, min, max, true, _heldFade / HeldFadeSeconds);
        }
        else if (_stageRenderer.IsHoldingTryOnFrame && !heldTex.IsNull)
        {
            DrawHeldStageFrame(dl, heldTex, min, max, true, 1f);
        }
        else
        {
            var msg = string.IsNullOrWhiteSpace(_stageRenderer.StatusText)
                ? Loc.T("Carregando modelo 3D...")
                : _stageRenderer.StatusText;
            if (!_stageRenderer.HoldingForPause && !_stageRenderer.IsLoadingModel && !string.IsNullOrWhiteSpace(_stageRenderer.StatusText)) DrawCenteredMessage(dl, min, size, msg);
        }

        // full-screen panels (CLASSES): blur the stage itself, before the menu / HUD are drawn over it
        if (_classOverviewOpen) DrawStageBlur(dl, min, max, MathF.Round(14f * uiScale));

        // === LAYER 2: ATMOSPHERIC SCRIMS + BOKEH STARDUST ===
        var stageCenter = new Vector2(min.X + size.X * 0.50f, min.Y + size.Y * 0.44f);
        var gearRingR = MathF.Min(size.X * 0.27f, size.Y * 0.36f);
        TourAnchor("stage", new Vector2(stageCenter.X - gearRingR * 0.66f, min.Y + size.Y * 0.06f),
            new Vector2(stageCenter.X + gearRingR * 0.66f, max.Y - size.Y * 0.11f));

        _backdropRenderer.DrawForegroundAtmosphere(dl, min, max, _config, _stageRenderer.InspectParticles);
        DrawWindowFrame(dl, min, max, uiScale);
        WindowShape.Active = null;

        // Pre-fetch BiS summary for the active/previewed job
        GearsetBisSummary? stageBis = null;
        // (Examine too: the examined player's gear against the BiS set picked for that job)
        if (selectedGearset != null && _config.ShowBisBadges && _bisService.SupportsBis(_bisService.KeyForJob(selectedGearset.ClassJobId)))
        {
            var sheet = _bisService.GetOrStartFetch(_bisService.KeyForJob(selectedGearset.ClassJobId));
            stageBis = _bisService.CompareGearset(selectedGearset, sheet);
        }

        // full-window photo: a few frames with only the scene + the identity HUD (no buttons, menus, slots or drawers);
        // the capture is requested in the middle one, so it gets a clean frame whether Dalamud grabs this frame or the next
        if (_photoCleanFrames > 0)
        {
            if (selectedGearset != null && _config.PhotoShowGear && !_classOverviewOpen) // optional: the gear slots, without their buttons
                DrawFf80RadialGearArcs(dl, min, size, stageCenter, gearRingR,
                    _tryOnMode ? BuildTryOnGearset(selectedGearset) : selectedGearset, _tryOnMode ? null : stageBis, uiScale);
            if (selectedGearset != null && !_tryOnMode && !_classOverviewOpen)
                DrawFf80RightColumnHud(dl, min, max, selectedGearset, stageBis, uiScale);
            if (_photoCleanFrames == 2)
                _photo.CaptureWindow(min, size, StageBackdropRenderer.WindowCornerRadius, _photoLabel, OnPhotoSaved);
            _photoCleanFrames--;
            return;
        }

        // === LAYER 3: FULL-CANVAS 3D ORBIT / PAN / ZOOM HITBOX (yields to open drawers and foreground UI!) ===
        var orbitLeft = min.X;
        var orbitRight = min.X + size.X;
        _jobsDrawerRect = null;
        if (_jobsOpen)
        {
            var (dPos, dSize, _, _) = ComputeDrawerLayout(OverlayDrawer.Jobs, min, size, uiScale);
            orbitLeft = MathF.Max(orbitLeft, dPos.X + dSize.X);
            _jobsDrawerRect = (dPos, dPos + dSize);
        }
        _activeDrawerRect = null;
        if (_activeDrawer != OverlayDrawer.None)
        {
            var (dPos, dSize, _, _) = ComputeDrawerLayout(_activeDrawer, min, size, uiScale);
            orbitRight = MathF.Min(orbitRight, dPos.X);
            _activeDrawerRect = (dPos, dPos + dSize);
        }

        ImGui.SetCursorScreenPos(new Vector2(orbitLeft, min.Y + 42f));
        ImGui.InvisibleButton(
            "##StageOrbitCanvas",
            new Vector2(Math.Max(40f, orbitRight - orbitLeft), Math.Max(40f, size.Y - 122f)),
            ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight);
        ImGui.SetItemAllowOverlap();

        if (ImGui.IsItemActive())
        {
            var delta = ImGui.GetIO().MouseDelta;
            if (StageLocked) { }
            else if (ImGui.IsMouseDragging(ImGuiMouseButton.Left))
                _stageRenderer.Orbit(delta.X * 0.015f, delta.Y * 0.009f);
            else if (ImGui.IsMouseDragging(ImGuiMouseButton.Right))
                _stageRenderer.Pan(-delta.X * 0.0022f, delta.Y * 0.0022f);
        }
        if (ImGui.IsItemHovered())
        {
            var wheel = ImGui.GetIO().MouseWheel;
            var overNav = _navScrollRect is { } nr && ImGui.IsMouseHoveringRect(nr.Min, nr.Max, false);
            if (MathF.Abs(wheel) > 0.001f && !overNav && !StageLocked) // the wheel over a scrollable menu scrolls the menu
                _stageRenderer.Zoom(-wheel * 0.28f);
            if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left) && !StageLocked)
                _stageRenderer.ResetCamera();
        }

        // === LAYER 4: TOP-LEFT BORDERLESS NAVIGATION MENU ===
        if (_inspect != null) DrawInspectPanel(dl, min, uiScale);
        else DrawFf80LeftNavMenu(dl, min + new Vector2(30f * uiScale, 26f * uiScale), uiScale);

        // === LAYER 6: 12 CURVED RADIAL FROSTED-GLASS GEAR SLOTS FLANKING THE 3D HERO ===
        if (selectedGearset != null)
        {
            // Try On mode: the slots show the tried pieces only (blank until one is picked)
            DrawFf80RadialGearArcs(dl, min, size, stageCenter, gearRingR,
                _tryOnMode ? BuildTryOnGearset(selectedGearset) : selectedGearset, _tryOnMode ? null : stageBis, uiScale);
        }

        // === LAYER 7: BORDERLESS HERO IDENTITY ===
        // (hidden in Try On mode and behind the CLASSES panel: nothing there is used then)
        if (selectedGearset != null && _activeDrawer == OverlayDrawer.None && !_tryOnMode && !_classOverviewOpen)
        {
            DrawFf80RightColumnHud(dl, min, max, selectedGearset, stageBis, uiScale);
        }
        if (selectedGearset is { IsEquipped: true } && !_tryOnMode && !_classOverviewOpen)
        {
            DrawPendingDyeBar(min, max, uiScale);
        }

        // === LAYER 8: BOTTOM JOB EXP BAR (only while the job can still level; hidden at max level) ===
        if (selectedGearset != null)
        {
            var expInfo = _gameData.GetJobExpInfo(selectedGearset.ClassJobId);
            var trackY = max.Y - MathF.Round(72f * MathF.Min(uiScale, 1.18f));
            var trackLeft = min.X + 76f * MathF.Min(uiScale, 1.35f);
            var trackRight = max.X - 76f * MathF.Min(uiScale, 1.35f);

            _expTrackTop = 0f;
            if (_inspect == null && !_classOverviewOpen && expInfo != null && expInfo.CanGainExp)
            {
                _expTrackTop = trackY - MathF.Round(20f * MathF.Min(uiScale, 1.2f)); // "EXP LV n" label sits above the line
                var expPct = expInfo.ExpToNext > 0 ? Math.Clamp(expInfo.CurrentExp / (float)expInfo.ExpToNext, 0f, 1f) : 0f;
                _backdropRenderer.DrawFf80BottomExpTrack(dl, trackLeft, trackRight, trackY, expInfo, uiScale,
                    AnimatedExpPct(selectedGearset.ClassJobId, expPct));

                ImGui.SetCursorScreenPos(new Vector2(trackLeft, trackY - 24f * uiScale));
                ImGui.InvisibleButton("##BottomExpTrackHit", new Vector2(MathF.Max(120f, trackRight - trackLeft), 38f * uiScale));
                if (ImGui.IsItemHovered())
                {
                    var pct = expInfo.CurrentExp / (float)expInfo.ExpToNext * 100f;
                    var rem = Math.Max(0, expInfo.ExpToNext - expInfo.CurrentExp);
                    var restedStr = expInfo.RestedExp > 0 ? Loc.T("\nBônus Descansado (Rested): +{0:N0} EXP", expInfo.RestedExp) : string.Empty;
                    ImGui.SetTooltip(Loc.T("{0} — Nível {1} / {2}\nEXP: {3:N0} / {4:N0} ({5:F1}%)\nFaltam: {6:N0} EXP para Lv.{7}{8}", selectedGearset.JobName, expInfo.Level, expInfo.MaxLevel, expInfo.CurrentExp, expInfo.ExpToNext, pct, rem, expInfo.Level + 1, restedStr));
                }
            }

            if (_inspect == null && !_classOverviewOpen) DrawMinimalBottomPoseStrip(dl, min, max, size, selectedGearset, uiScale);
            else DrawTryOnBackIcon(dl, min, size, selectedGearset, uiScale);
        }

        // materia extraction: a game-like progress bar on the stage (the stage actor can't play the extraction
        // animation: its portrait pose overrides any other body timeline every frame, tested)
        // materia actions (extract, meld — success or failure, retrieve): the stage copies the character's bones, so it
        // performs whatever animation the game plays; extraction also gets a progress bar
        _stageRenderer.SetLivePoseFromPlayer(_gearActions.IsMateriaAnimating && _inspect == null,
            _gearActions.IsRepairAnimWindow && _inspect == null && !_tryOnMode); // repair: only if the character animates
        DrawActionCastBar(dl, min, max, uiScale); // only while extracting (and its short fade-out)

        // === LAYER 9: BOTTOM-LEFT CLOSE (✕) & BOTTOM-RIGHT STUDIO GEAR (⚙) CIRCLE BUTTONS ===
        DrawCornerCircleButtons(dl, min, max, uiScale);
        if (_inspect == null) DrawClassOverview(dl, min, size, uiScale);
        if (_inspect == null && _backdropRenderer.LastItemLevelRect is { } ilvRect && _backdropRenderer.LastHudRightX > 0f)
            TourAnchor("hud", new Vector2(_backdropRenderer.LastHudRightX - 340f * uiScale, min.Y + 16f * uiScale),
                new Vector2(_backdropRenderer.LastHudRightX + 6f * uiScale, ilvRect.Max.Y + 4f * uiScale));

        // === LAYER 10: TOAST — only for things the screen doesn't already show (errors, saved file, copied text) ===
        // Small and quiet, just above the bottom pose bar, fading out.
        if (!string.IsNullOrEmpty(_toastMessage))
            DrawToast(dl, min, max, size, uiScale);

        // === LAYER 11: SLEEK FLOATING SMOKED-GLASS OVERLAY DRAWER (ON DEMAND!) ===
        if (_jobsOpen)
            DrawOverlayDrawer(OverlayDrawer.Jobs, min, size, selectedGearset, uiScale);
        if (_activeDrawer != OverlayDrawer.None)
            DrawOverlayDrawer(_activeDrawer, min, size, selectedGearset, uiScale);

        if (_previewingPlateNumber > 0 && _activeDrawer != OverlayDrawer.Plates)
        {
            RestoreFromPlatePreview(selectedGearset);
        }

        // === LAYER 12: the game's yes/no prompts open behind this window: mirror them on top ===
        DrawGamePromptMirror(min, size, uiScale);

        // === LAYER 13: guided tour (first run / replay) over everything ===
        TourRestoreMouse();
        DrawTour(dl, min, max, uiScale);
        DrawGamepadPointer();
        }
        finally
        {
            TourRestoreMouse(); // never leave the mouse hidden for whatever draws after us
            ApplyPassThrough();
            baseFont.Dispose();
            ImGui.PopStyleColor();
            ImGui.PopStyleVar();
        }
    }

    private (Vector2 Min, Vector2 Max)? _jobsDrawerRect;
    private float _expTrackTop; // top of the EXP bar + label this frame; 0 when hidden (max level)
    private int _navScroll;     // left menu rows scrolled away (only while the Jobs drawer covers its lower entries)
    private (Vector2 Min, Vector2 Max)? _navScrollRect;

    /// <summary>
    /// Hide/show button for the HP/MP bars, in the mini toggle style of the gear-slot buttons: right of the bars, on
    /// their line; when hidden it sits where the bars were and only shows while the mouse is over that spot. Same setting as the checkbox in Settings.
    /// </summary>
    private void DrawVitalsToggle(ImDrawListPtr dl, float cx, float top, float halfW, float uiScale)
    {
        // same square mini toggle as the weapon / headgear / visor buttons beside the gear slots
        var sz = MathF.Round(21f * uiScale);
        var shown = _config.ShowVitals;
        // on the bars' line (last drawn position; estimated before the first draw)
        var barMid = _backdropRenderer.LastVitalsBarMidY > top ? _backdropRenderer.LastVitalsBarMidY : top + 25f * uiScale;
        var pos = shown
            ? new Vector2(MathF.Round(cx + halfW + 12f * uiScale), MathF.Round(barMid - sz * 0.5f))
            : new Vector2(MathF.Round(cx - sz * 0.5f), MathF.Round(barMid - sz * 0.5f));
        if (!shown)
        {
            // hidden bars: the button stays invisible until the mouse comes to where the bars were
            var m = ImGui.GetMousePos();
            if (m.X < cx - halfW || m.X > cx + halfW || m.Y < top - 12f * uiScale || m.Y > barMid + 16f * uiScale) return;
        }

        if (DrawSlotMiniToggle(dl, "##vitalsToggle", pos, sz, !shown,
                shown ? Loc.T("Esconder HP/MP") : Loc.T("Mostrar HP/MP"),
                (d, c, gs, col) => DrawEyeToggleGlyph(d, c, gs, col, !shown)))
        {
            _config.ShowVitals = !shown;
            _config.Save();
        }
    }

    /// <summary>Eye outline (crossed out when the thing it stands for is hidden), in the mini toggle style.</summary>
    /// <summary>The scene lock is on (and not in Try On, whose own pose / camera are temporary anyway).</summary>
    private bool StageLocked => _stageRenderer.SceneLocked && !_tryOnMode && _inspect == null;

    /// <summary>Four-pointed sparkle (Glamourer's "magic" look applied on the character).</summary>
    private static void DrawSparkleGlyph(ImDrawListPtr dl, Vector2 c, float sz, uint col)
    {
        var r = sz * 0.30f;
        var k = r * 0.28f;
        dl.AddQuadFilled(c + new Vector2(0, -r), c + new Vector2(k, 0), c + new Vector2(0, r), c + new Vector2(-k, 0), col);
        dl.AddQuadFilled(c + new Vector2(-r, 0), c + new Vector2(0, -k), c + new Vector2(r, 0), c + new Vector2(0, k), col);
        var s2 = c + new Vector2(r * 0.85f, -r * 0.85f);
        var r2 = r * 0.35f;
        dl.AddQuadFilled(s2 + new Vector2(0, -r2), s2 + new Vector2(r2 * 0.3f, 0), s2 + new Vector2(0, r2), s2 + new Vector2(-r2 * 0.3f, 0), col);
        dl.AddQuadFilled(s2 + new Vector2(-r2, 0), s2 + new Vector2(0, -r2 * 0.3f), s2 + new Vector2(r2, 0), s2 + new Vector2(0, r2 * 0.3f), col);
    }

    /// <summary>Coat hanger: hook, shoulders and the bar.</summary>
    private static void DrawHangerGlyph(ImDrawListPtr dl, Vector2 c, float sz, uint col)
    {
        var t = MathF.Max(1.6f, MathF.Round(sz * 0.08f));
        var w = sz * 0.30f;
        var top = c.Y - sz * 0.10f;
        var bar = c.Y + sz * 0.16f;
        // hook
        dl.PathArcTo(new Vector2(c.X, c.Y - sz * 0.22f), sz * 0.07f, MathF.PI * 0.95f, MathF.PI * 2.4f, 10);
        dl.PathStroke(col, ImDrawFlags.None, t);
        dl.AddLine(new Vector2(c.X, c.Y - sz * 0.15f), new Vector2(c.X, top), col, t);
        // shoulders and bar
        dl.AddLine(new Vector2(c.X, top), new Vector2(c.X - w, bar), col, t);
        dl.AddLine(new Vector2(c.X, top), new Vector2(c.X + w, bar), col, t);
        dl.AddLine(new Vector2(MathF.Round(c.X - w), MathF.Round(bar)), new Vector2(MathF.Round(c.X + w), MathF.Round(bar)), col, t);
    }

    /// <summary>Pixel-snapped padlock: a body and its shackle, open (lifted to one side) when unlocked.</summary>
    private static void DrawPadlockGlyph(ImDrawListPtr dl, Vector2 c, float sz, uint col, bool locked)
    {
        var w = MathF.Round(sz * 0.46f);
        var h = MathF.Round(sz * 0.32f);
        var bodyMin = new Vector2(MathF.Round(c.X - w * 0.5f), MathF.Round(c.Y - h * 0.15f));
        var bodyMax = bodyMin + new Vector2(w, h);
        dl.AddRectFilled(bodyMin, bodyMax, col, MathF.Max(1f, sz * 0.05f));
        var t = MathF.Max(1.6f, MathF.Round(sz * 0.085f));
        var r = MathF.Round(w * 0.30f);
        var cx = c.X + (locked ? 0f : r * 0.9f);
        var top = bodyMin.Y - r * (locked ? 0.95f : 1.25f);
        // shackle: two legs and an arch
        dl.AddLine(new Vector2(cx - r, bodyMin.Y), new Vector2(cx - r, top), col, t);
        if (locked) dl.AddLine(new Vector2(cx + r, bodyMin.Y), new Vector2(cx + r, top), col, t);
        else dl.AddLine(new Vector2(cx + r, top + r * 0.6f), new Vector2(cx + r, top), col, t);
        dl.PathArcTo(new Vector2(cx, top), r, MathF.PI, MathF.Tau, 10);
        dl.PathStroke(col, ImDrawFlags.None, t);
        // keyhole
        var hole = ImGui.ColorConvertFloat4ToU32(new Vector4(0.05f, 0.06f, 0.09f, 0.9f));
        dl.AddRectFilled(new Vector2(MathF.Round(c.X - 0.5f), MathF.Round(bodyMin.Y + h * 0.3f)), new Vector2(MathF.Round(c.X + 1.5f), MathF.Round(bodyMin.Y + h * 0.75f)), hole);
    }

    private static void DrawEyeToggleGlyph(ImDrawListPtr dl, Vector2 c, float sz, uint col, bool hidden)
    {
        var w = sz * 0.30f;
        var h = sz * 0.36f;
        var t = MathF.Max(1.2f, sz * 0.075f);
        dl.AddBezierQuadratic(c - new Vector2(w, 0f), c - new Vector2(0f, h), c + new Vector2(w, 0f), col, t, 12);
        dl.AddBezierQuadratic(c - new Vector2(w, 0f), c + new Vector2(0f, h), c + new Vector2(w, 0f), col, t, 12);
        dl.AddCircleFilled(c, sz * 0.075f, col, 10);
        if (hidden)
            dl.AddLine(c + new Vector2(-w * 1.05f, -w * 0.9f), c + new Vector2(w * 1.05f, w * 0.9f), col, t * 1.15f);
    }

    private void DrawFf80LeftNavMenu(ImDrawListPtr dl, Vector2 startPos, float uiScale)
    {
        (OverlayDrawer Drawer, string Label, int Count)[] items =
        [
            (OverlayDrawer.Jobs, "JOBS", _gearsets.Count),
            (OverlayDrawer.ClassOverview, Loc.T("CLASSES"), -1),
            (OverlayDrawer.Plates, "GLAMOUR", -1),
            (OverlayDrawer.Wardrobe, Loc.T("PROVADOR"), -1),
            (OverlayDrawer.Cleanup, Loc.T("LIMPEZA"), -1),
            (OverlayDrawer.Repair, Loc.T("REPARAR"), -1),
            (OverlayDrawer.Stats, "STATUS", -1),
            (OverlayDrawer.Profile, Loc.T("PERFIL"), -1),
        ];

        var fontSize = MathF.Round(24f * uiScale);
        var rowStep = MathF.Round(26f * uiScale);

        // The open Jobs drawer covers the lower entries: the mouse wheel over the menu scrolls them into the rows
        // still visible above it (a small ▲ / ▼ shows there is more).
        var visibleRows = items.Length;
        if (_jobsOpen && _jobsDrawerRect is { } jd && jd.Min.Y > startPos.Y)
            visibleRows = Math.Clamp((int)((jd.Min.Y - startPos.Y - 2f * uiScale) / rowStep), 1, items.Length);
        var maxScroll = items.Length - visibleRows;
        _navScrollRect = null;
        if (maxScroll <= 0) _navScroll = 0;
        else
        {
            var areaMin = startPos - new Vector2(8f * uiScale, 4f * uiScale);
            var areaMax = startPos + new Vector2(240f * uiScale, visibleRows * rowStep);
            _navScrollRect = (areaMin, areaMax);
            var wheel = ImGui.GetIO().MouseWheel;
            if (MathF.Abs(wheel) > 0.001f && _tourStep < 0 && ImGui.IsMouseHoveringRect(areaMin, areaMax, false))
                _navScroll -= Math.Sign(wheel);
            _navScroll = Math.Clamp(_navScroll, 0, maxScroll);
            var arrowCol = ImGui.ColorConvertFloat4ToU32(ColGold with { W = 0.75f });
            var ax = startPos.X - 14f * uiScale;
            var tri = 3.5f * uiScale;
            if (_navScroll > 0)
            {
                var c = new Vector2(ax, startPos.Y + fontSize * 0.5f);
                dl.AddTriangleFilled(c + new Vector2(-tri, tri * 0.6f), c + new Vector2(tri, tri * 0.6f), c + new Vector2(0f, -tri * 0.8f), arrowCol);
            }
            if (_navScroll < maxScroll)
            {
                var c = new Vector2(ax, startPos.Y + (visibleRows - 1) * rowStep + fontSize * 0.5f);
                dl.AddTriangleFilled(c + new Vector2(-tri, -tri * 0.6f), c + new Vector2(tri, -tri * 0.6f), c + new Vector2(0f, tri * 0.8f), arrowCol);
            }
        }

        var navMaxW = 0f;
        using (_fonts.PickJupiterMenu(fontSize).Push())
        {
            for (var i = 0; i < items.Length; i++)
            {
                var (drawer, label, count) = items[i];
                var row = i - _navScroll;
                if (row < 0) continue; // scrolled out above
                var active = drawer switch
                {
                    OverlayDrawer.Jobs => _jobsOpen,
                    OverlayDrawer.ClassOverview => _classOverviewOpen,
                    OverlayDrawer.Wardrobe => _tryOnMode, // not a drawer: toggles the Try On mode on the stage
                    _ => _activeDrawer == drawer,
                };
                var pos = startPos + new Vector2(0f, row * rowStep);
                var dim = new Vector2(MeasureTitleWithCount(label, count, fontSize), fontSize);
                if (row < visibleRows) navMaxW = MathF.Max(navMaxW, dim.X);
                if (drawer == OverlayDrawer.Wardrobe)
                    TourAnchor("tryon", pos - new Vector2(6f * uiScale, 3f * uiScale), pos + new Vector2(dim.X + 14f * uiScale, fontSize + 3f * uiScale));
                if (drawer == OverlayDrawer.Plates) _navGlamourCenterY = pos.Y + fontSize * 0.5f;

                ImGui.SetCursorScreenPos(pos - new Vector2(4f * uiScale, 2f * uiScale));
                var clicked = ImGui.InvisibleButton($"##nav80_{drawer}", new Vector2(dim.X + 28f * uiScale, rowStep - 1f));
                if (row < visibleRows) PadTarget(ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
                var hovered = ImGui.IsItemHovered();

                if (clicked)
                {
                    if (drawer == OverlayDrawer.Wardrobe)
                    {
                        if (_tryOnMode) ExitTryOnMode();
                        else EnterTryOnMode();
                    }
                    else if (drawer == OverlayDrawer.ClassOverview)
                    {
                        // the overview takes the whole stage: close the drawers around it
                        if (!active && _tryOnMode) ExitTryOnMode();
                        _classOverviewOpen = !_classOverviewOpen;
                        if (_classOverviewOpen) { _jobsOpen = false; _activeDrawer = OverlayDrawer.None; }
                    }
                    else
                    {
                        // another menu entry leaves Try On (only one of them is active at a time)
                        if (!active && _tryOnMode) ExitTryOnMode();
                        _classOverviewOpen = false;
                        if (drawer == OverlayDrawer.Jobs) { if (_jobsOpen) CloseJobsDrawer(); else _jobsOpen = true; } // Jobs stays open beside the others
                        else _activeDrawer = active ? OverlayDrawer.None : drawer;
                    }
                }

                var textCol = active
                    ? ColGold
                    : hovered
                        ? new Vector4(1.0f, 0.92f, 0.64f, 0.98f)
                        : new Vector4(0.92f, 0.92f, 0.90f, 0.80f);

                // Menu entries the open Jobs drawer covers: drawn soft and blurred, as if seen through its frosted
                // glass, instead of crisp text cutting across the drawer's header.
                if (_jobsDrawerRect is { } jr && pos.Y + fontSize > jr.Min.Y && pos.X < jr.Max.X && pos.X + dim.X > jr.Min.X)
                {
                    DrawBlurredTitle(dl, pos, fontSize, label, count, uiScale);
                    continue;
                }

                var offsetX = (active || hovered) ? 10f * uiScale : 0f;
                if (active || hovered)
                {
                    StageBackdropRenderer.DrawDiamondFilled(
                        dl, new Vector2(pos.X + 2f * uiScale, pos.Y + fontSize * 0.50f),
                        (active ? 3.8f : 2.8f) * uiScale,
                        ImGui.ColorConvertFloat4ToU32(ColGold));

                    dl.AddLine(
                        new Vector2(pos.X + offsetX, pos.Y + fontSize - 1f),
                        new Vector2(pos.X + offsetX + dim.X + 8f * uiScale, pos.Y + fontSize - 1f),
                        ImGui.ColorConvertFloat4ToU32(new Vector4(ColGold.X, ColGold.Y, ColGold.Z, active ? 0.78f : 0.42f)),
                        1.1f * uiScale);
                }

                DrawTitleWithCount(dl, new Vector2(pos.X + offsetX, pos.Y), fontSize,
                    ImGui.ColorConvertFloat4ToU32(textCol), label, count, 0.38f);
            }
        }
        TourAnchor("nav", startPos - new Vector2(8f * uiScale, 4f * uiScale),
            startPos + new Vector2(navMaxW + 20f * uiScale, MathF.Min(items.Length, visibleRows) * rowStep));
    }

    // Jupiter (the title font) has old-style figures: digits sink below the caps like lowercase letters. Counts next
    // to Jupiter titles are drawn in Miedinger (the game's numeral font), smaller and sitting on the caps' baseline.
    private float CountFontSize(float titleSize) => MathF.Round(titleSize * 0.66f);
    private float CountGap(float titleSize) => MathF.Round(titleSize * 0.2f);

    /// <summary>Width of <see cref="DrawTitleWithCount"/>; call with the Jupiter title font pushed.</summary>
    private float MeasureTitleWithCount(string label, int count, float fontSize)
    {
        var w = StageBackdropRenderer.CalcScaledTextSize(label, fontSize).X;
        if (count < 0) return w;
        var nSize = CountFontSize(fontSize);
        using (_fonts.PickMiedinger(nSize).Push())
            w += CountGap(fontSize) + StageBackdropRenderer.CalcScaledTextSize($"({count})", nSize).X;
        return w;
    }

    /// <summary>Jupiter title + optional "(n)" in Miedinger on the same baseline. Call with the Jupiter font pushed.</summary>
    /// <summary>Faux blur: the title drawn faintly at a ring of small offsets (no shadow), so it reads as out of focus.</summary>
    private void DrawBlurredTitle(ImDrawListPtr dl, Vector2 pos, float fontSize, string label, int count, float uiScale)
    {
        var col = ImGui.ColorConvertFloat4ToU32(new Vector4(0.92f, 0.92f, 0.90f, 0.06f));
        var r = 2.2f * uiScale;
        for (var k = 0; k < 10; k++)
        {
            var a = k * MathF.PI * 2f / 10f;
            var rr = k % 2 == 0 ? r : r * 0.5f;
            DrawTitleWithCount(dl, pos + new Vector2(MathF.Cos(a) * rr, MathF.Sin(a) * rr), fontSize, col, label, count, 0f);
        }
    }

    private void DrawTitleWithCount(ImDrawListPtr dl, Vector2 pos, float fontSize, uint col, string label, int count, float shadowAlpha)
    {
        StageBackdropRenderer.AddScaledTextShadow(dl, pos, fontSize, col, label, shadowAlpha);
        if (count < 0) return;
        // Vertically centre the (smaller) number on the capitals: bottom-aligned it reads as sitting low. Cap height is
        // estimated from each font's Ascent (glyph boxes of the game fonts include padding, so Y0/Y1 aren't usable).
        const float capOfAscent = 0.72f;
        var labelSz = StageBackdropRenderer.CalcScaledTextSize(label, fontSize);
        var titleAscent = ImGui.GetFont().Ascent * labelSz.Y / ImGui.GetFontSize();
        var capCenter = pos.Y + titleAscent * (1f - capOfAscent * 0.5f);
        var nSize = CountFontSize(fontSize);
        using (_fonts.PickMiedinger(nSize).Push())
        {
            var num = $"({count})";
            var nAscent = ImGui.GetFont().Ascent * StageBackdropRenderer.CalcScaledTextSize(num, nSize).Y / ImGui.GetFontSize();
            StageBackdropRenderer.AddScaledTextShadow(dl,
                new Vector2(pos.X + labelSz.X + CountGap(fontSize), capCenter - nAscent * (1f - capOfAscent * 0.5f)), nSize, col, num, shadowAlpha);
        }
    }

    private void DrawFf80RightColumnHud(
        ImDrawListPtr dl,
        Vector2 min,
        Vector2 max,
        GearsetInfo selectedGearset,
        GearsetBisSummary? stageBis,
        float uiScale)
    {
        var topRight = new Vector2(max.X - 76f * uiScale, min.Y + 28f * uiScale); // room for the ✕ in the corner

        // Item level (+ BiS once the job is at max level) lives on the HUD's "LV" row; hover uses last frame's rect.
        var exp = _gameData.GetJobExpInfo(selectedGearset.ClassJobId);
        var bis = exp == null || !exp.CanGainExp ? stageBis : null;
        var bisText = bis != null && bis.TotalItems > 0 ? $"BIS {bis.ItemsMatched}/{bis.TotalItems}" : null;
        var ilvRect = _backdropRenderer.LastItemLevelRect;
        var ilvHovered = _photoCleanFrames == 0 && ilvRect is { } r0 && ImGui.IsMouseHoveringRect(r0.Min, r0.Max) && ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
        var inspecting = _inspect != null;
        var charName = _inspect?.Name ?? _currentStats?.Name ?? _currentProfile?.Name ?? Loc.T("Aventureiro");

        // the HP/MP bars (top centre) the identity block must not run into
        var heroAvoidX = float.MinValue;
        var heroAvoidBottom = 0f;
        if (!inspecting && !_tryOnMode && !TopActionBarShown && selectedGearset.IsEquipped && _config.ShowVitals && _gameData.GetLocalVitals() is { MaxHp: > 0 } v0)
        {
            heroAvoidX = min.X + (max.X - min.X) * 0.5f + ((v0.MaxRes > 0 ? 364f : 160f) * 0.5f + 48f) * uiScale; // + eye toggle
            heroAvoidBottom = min.Y + 28f * uiScale + 32f * uiScale;
        }
        _backdropRenderer.DrawFf80TopRightHero(
            dl, topRight,
            charName,
            selectedGearset.JobIconId,
            selectedGearset.JobName,
            selectedGearset.JobLevel,
            selectedGearset.Role,
            uiScale,
            inspecting ? null : _honorific.LocalTitle?.Text ?? _currentProfile?.Title,
            inspecting ? _inspect!.FreeCompanyTag : _currentProfile?.FreeCompanyTag,
            inspecting ? null : _honorific.LocalTitle?.Color,
            inspecting ? null : Loc.T("Sem título"),
            AnimatedItemLevel(selectedGearset),
            bisText,
            bis != null && bis.TotalItems > 0 && bis.ItemsMatched >= bis.TotalItems,
            ilvHovered && !inspecting,
            heroAvoidX,
            heroAvoidBottom);

        if (_photoCleanFrames > 0) return; // photo: just the identity (no tooltips, HP/MP, buttons or chips)

        // hovering the «FC tag»: the Free Company's full name (both local player and inspected player)
        if (_backdropRenderer.LastFcTagRect is { } fcRect && ImGui.IsMouseHoveringRect(fcRect.Min, fcRect.Max))
        {
            var fcFull = inspecting ? _inspect!.FreeCompanyName : _gameData.GetLocalFreeCompanyName();
            if (!string.IsNullOrWhiteSpace(fcFull))
                ImGui.SetTooltip(fcFull);
        }

        // Live HP/MP centred at the top of the stage — only for the worn gear (a previewed gearset would have
        // different numbers) and never while inspecting someone else.
        _vitalsBottom = 0f;
        // (hidden in Try On mode and while an action bar such as the pending dyes' Apply / Undo takes that spot,
        // eye toggle included — it popped up under the bar's buttons)
        if (!inspecting && !_tryOnMode && !TopActionBarShown && selectedGearset.IsEquipped && _gameData.GetLocalVitals() is { } vitals && vitals.MaxHp > 0)
        {
            var vCx = min.X + (max.X - min.X) * 0.5f;
            var vTop = min.Y + 28f * uiScale;
            if (_config.ShowVitals)
            {
                _backdropRenderer.DrawVitalsCentered(dl, vCx, vTop, vitals, uiScale);
                _vitalsBottom = vTop + 32f * uiScale; // text + bar + glow
            }
            // same widths as DrawVitalsCentered: 160 per bar, 44 between them
            DrawVitalsToggle(dl, vCx, vTop, (vitals.MaxRes > 0 ? 364f : 160f) * uiScale * 0.5f, uiScale);
        }

        if (inspecting) return; // the rest (BiS link, title picker, equip, gear care) is about the local character

        if (_backdropRenderer.LastItemLevelRect is { } ilv)
        {
            ImGui.SetCursorScreenPos(ilv.Min);
            if (ImGui.InvisibleButton("##HudItemLevel", ilv.Max - ilv.Min))
                _activeDrawer = _activeDrawer == OverlayDrawer.Bis ? OverlayDrawer.None : OverlayDrawer.Bis;
            if (ImGui.IsItemHovered())
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                ImGui.SetTooltip(bis != null
                    ? Loc.T("Item Level {0}\nBiS: {1}/{2} peças • {3}/{4} matérias\nClique para abrir o Guia BiS", selectedGearset.ItemLevel, bis.ItemsMatched, bis.TotalItems, bis.MeldsMatched, bis.TotalMelds)
                    : Loc.T("Item Level {0}\nClique para abrir Atributos / BiS", selectedGearset.ItemLevel));
            }
        }

        DrawTitleMenu();

        // Previewing another gearset: compact gold "▶ EQUIP WAR" pill on the job row, left of the job icon
        // (same Miedinger typography as the HUD; no extra row, so it never crowds the gear slots below).
        if (!selectedGearset.IsEquipped)
        {
            var (rowLeft, rowY, rowH) = _backdropRenderer.LastJobRow;
            using (_fonts.MiedingerSmall.Push())
            {
                var label = Loc.T("EQUIPAR {0}", selectedGearset.JobAbbreviation).ToUpperInvariant();
                var ts = ImGui.CalcTextSize(label);
                var tri = MathF.Round(7f * uiScale);
                var pillH = MathF.Round(MathF.Max(ts.Y + 6f * uiScale, rowH));
                var pillW = MathF.Round(ts.X + tri + 26f * uiScale);
                var pMin = new Vector2(MathF.Round(rowLeft - 14f * uiScale - pillW), MathF.Round(rowY + (rowH - pillH) * 0.5f));
                var pMax = pMin + new Vector2(pillW, pillH);

                ImGui.SetCursorScreenPos(pMin);
                var clicked = ImGui.InvisibleButton("##HudEquipGs", pMax - pMin);
                var hov = ImGui.IsItemHovered();
                var active = ImGui.IsItemActive();
                dl.AddRectFilled(pMin, pMax, ImGui.ColorConvertFloat4ToU32(active
                    ? new Vector4(0.52f, 0.36f, 0.09f, 0.95f)
                    : hov ? new Vector4(0.78f, 0.56f, 0.16f, 0.95f) : new Vector4(0.40f, 0.29f, 0.09f, 0.78f)), pillH * 0.5f);
                dl.AddRect(pMin, pMax, ImGui.ColorConvertFloat4ToU32(ColGold), pillH * 0.5f, ImDrawFlags.None, 1.1f * uiScale);
                var tc = new Vector2(pMin.X + 12f * uiScale + tri * 0.5f, (pMin.Y + pMax.Y) * 0.5f);
                var txtCol = ImGui.ColorConvertFloat4ToU32(hov ? new Vector4(1f, 0.98f, 0.92f, 1f) : new Vector4(1f, 0.90f, 0.62f, 1f));
                dl.AddTriangleFilled(tc + new Vector2(-tri * 0.45f, -tri * 0.55f), tc + new Vector2(-tri * 0.45f, tri * 0.55f), tc + new Vector2(tri * 0.55f, 0f), txtCol);
                dl.AddText(new Vector2(MathF.Round(tc.X + tri * 0.5f + 6f * uiScale), MathF.Round((pMin.Y + pMax.Y - ts.Y) * 0.5f)), txtCol, label);
                if (hov)
                {
                    ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                    ImGui.SetTooltip(Loc.T("Equipar o gearset '{0}'", selectedGearset.Name));
                }
                if (clicked) EquipAndSelect(selectedGearset);
            }
        }
        else
        {
            DrawGearCareChips(dl, uiScale);
        }
    }

    private GearsetInfo? _shownGearset;
    private DateTime _gearsetWaitSince;

    /// <summary>
    /// The gearset the slots and HUD show. On a switch to another job the previous one stays until that job's
    /// background is up (at most 1.5 s), so gear and background change together; the character fades in after.
    /// </summary>
    private GearsetInfo? GearsetWithBackground(GearsetInfo? selected)
    {
        if (selected == null || _shownGearset == null || _shownGearset.ClassJobId == selected.ClassJobId)
        {
            _shownGearset = selected;
            _gearsetWaitSince = default;
            return selected;
        }
        if (_gearsetWaitSince == default) _gearsetWaitSince = DateTime.UtcNow;
        var stageNotThereYet = _stageRenderer.ActiveClassJobId != selected.ClassJobId || _stageRenderer.BackgroundBuilding;
        if (stageNotThereYet && DateTime.UtcNow - _gearsetWaitSince < TimeSpan.FromSeconds(1.5))
            return _shownGearset;
        _shownGearset = selected;
        _gearsetWaitSince = default;
        return selected;
    }

    private float _stageShownFor = 1f;
    private const float StageAppearSeconds = 0.30f;

    /// <summary>Tint for the stage image: fades in over <see cref="StageAppearSeconds"/> after a load without a held frame.</summary>
    private uint StageAppearColor()
    {
        var a = Math.Clamp(_stageShownFor / StageAppearSeconds, 0f, 1f);
        return ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, a * a * (3f - 2f * a)));
    }

    private bool _wasHoldingFrame;
    private float _heldFade;
    private const float HeldFadeSeconds = 0.22f;

    /// <summary>The frame copied before a Try On weapon rebuild, over the stage at <paramref name="alpha"/>.</summary>
    private void DrawHeldStageFrame(ImDrawListPtr dl, ImTextureID heldTex, Vector2 a, Vector2 b, bool rounded, float alpha)
    {
        var col = ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, Math.Clamp(alpha, 0f, 1f)));
        var uv = _stageRenderer.DisplayUv;
        StageBackdropRenderer.AddImageShaped(dl, heldTex, a, b, uv.Uv0, uv.Uv1, col, rounded ? StageBackdropRenderer.WindowCornerRadius : 0f);
        if (alpha >= 0.999f) _stageLayers.Add((heldTex, a, b, uv.Uv0, uv.Uv1));
    }

    private void DrawFf80RadialGearArcs(
        ImDrawListPtr dl,
        Vector2 stageMin,
        Vector2 stageSize,
        Vector2 center,
        float gearRingR,
        GearsetInfo gearset,
        GearsetBisSummary? bisSummary,
        float uiScale)
    {
        var capsuleW = MathF.Round(92f * uiScale);
        var capsuleH = MathF.Round(44f * uiScale);

        // First row starts below the top-right identity HUD (title, name, job, LV ≈ 140px) so OFF ARM never overlaps it.
        var topY = stageMin.Y + MathF.Max(150f * uiScale, stageSize.Y * 0.14f);
        // Bottom row clears the pose strip / EXP bar / corner buttons (the old item-level dial no longer needs room).
        var botY = stageMin.Y + stageSize.Y - MathF.Max(140f * uiScale, stageSize.Y * 0.185f);
        // Examine: the player's search comment sits under the HUD; start the rows below it (never squeezing them
        // below the minimum spacing)
        if (_inspect != null && _inspectCommentBottom > 0f)
            topY = MathF.Min(MathF.Max(topY, _inspectCommentBottom + capsuleH * 0.5f + 14f * uiScale), botY - 230f);
        if (botY - topY < 230f) return;

        var heroHalfW = MathF.Min(stageSize.X, stageSize.Y * MathF.Min(_stageRenderer.LayoutHeroAspect, CharacterStageRenderer.GearLayoutAspect)) * 0.5f;
        var spreadX = MathF.Max(stageSize.X * 0.185f, heroHalfW * 0.76f);
        var curveDepth = MathF.Min(64f * uiScale, stageSize.X * 0.042f);
        var innerRingX = heroHalfW * 0.42f;

        // Gear slots only show on the clean stage: any open drawer hides both columns.
        if (AnyDrawerOpen || _classOverviewOpen) return; // the CLASSES panel covers the stage too
        var hideLeftArc = false;
        var hideRightArc = false;
        TickSlotAppear(gearset);

        for (var i = 0; i < 6; i++)
        {
            var t = i / 5f;
            var y = topY + (botY - topY) * t;
            var arch = 1f - MathF.Pow((t - 0.5f) * 2f, 2f);

            if (!hideLeftArc)
            {
                var def = LeftArcSlots[i];
                var slot = gearset.Slots.FirstOrDefault(s => s.SlotIndex == def.SlotIdx);
                if (slot != null)
                {
                    var capRightX = center.X - spreadX - arch * curveDepth + capsuleW * 0.5f;
                    var minSafeX = stageMin.X + MathF.Min(stageSize.X * 0.18f, 195f * uiScale);
                    var capMin = new Vector2(MathF.Max(minSafeX, capRightX - capsuleW), y - capsuleH * 0.5f);
                    var anchorX = center.X - innerRingX - arch * (curveDepth * 0.48f);
                    SlotBisComparison? comp = null;
                    bisSummary?.BySlot.TryGetValue(slot.SlotIndex, out comp);
                    var v0 = dl.VtxBuffer.Size;
                    var ap = SlotAppear(i * 2);
                    DrawSingleRadialGearNode(dl, capMin, new Vector2(capsuleW, capsuleH), def.Label, isLeftSide: true, anchorX, slot, gearset, comp, uiScale);
                    UiAnim.FadeVerts(dl, v0, ap, new Vector2(-(1f - ap) * 14f * uiScale, 0f)); // slides in from the edge
                }
            }

            if (!hideRightArc)
            {
                var def = RightArcSlots[i];
                var slot = gearset.Slots.FirstOrDefault(s => s.SlotIndex == def.SlotIdx);
                if (slot != null)
                {
                    var capLeftX = center.X + spreadX + arch * curveDepth - capsuleW * 0.5f;
                    var maxSafeX = stageMin.X + stageSize.X - MathF.Min(stageSize.X * 0.18f, 195f * uiScale) - capsuleW;
                    var capMin = new Vector2(MathF.Min(maxSafeX, capLeftX), y - capsuleH * 0.5f);
                    var anchorX = center.X + innerRingX + arch * (curveDepth * 0.48f);
                    SlotBisComparison? comp = null;
                    bisSummary?.BySlot.TryGetValue(slot.SlotIndex, out comp);
                    var v0 = dl.VtxBuffer.Size;
                    var ap = SlotAppear(i * 2 + 1);
                    DrawSingleRadialGearNode(dl, capMin, new Vector2(capsuleW, capsuleH), def.Label, isLeftSide: false, anchorX, slot, gearset, comp, uiScale);
                    UiAnim.FadeVerts(dl, v0, ap, new Vector2((1f - ap) * 14f * uiScale, 0f));
                }
            }
        }
    }

    /// <summary>
    /// Thin durability bar along the bottom of a slot capsule (worn gear only: previews have no real condition).
    /// Green above 50%, amber down to 20%, red below.
    /// </summary>
    private static void DrawSlotCondition(ImDrawListPtr dl, Vector2 capMin, Vector2 capMax, GearSlotInfo slot, bool isEquipped, float uiScale)
    {
        if (!isEquipped || slot.ItemId == 0) return;
        var pct = Math.Clamp(slot.Condition / 300f, 0f, 100f);
        var col = pct > 50f ? new Vector4(0.56f, 0.86f, 0.38f, 1f)
            : pct > 20f ? new Vector4(1.00f, 0.74f, 0.30f, 1f)
            : new Vector4(1.00f, 0.34f, 0.30f, 1f);
        var inset = MathF.Round(5f * uiScale);
        var h = MathF.Max(2f, MathF.Round(2.5f * uiScale));
        var y = capMax.Y - h - 1f;
        var x0 = capMin.X + inset;
        var x1 = capMax.X - inset;
        dl.AddRectFilled(new Vector2(x0, y), new Vector2(x1, y + h), ImGui.ColorConvertFloat4ToU32(new Vector4(0f, 0f, 0f, 0.55f)), h * 0.5f);
        dl.AddRectFilled(new Vector2(x0, y), new Vector2(x0 + (x1 - x0) * pct / 100f, y + h), ImGui.ColorConvertFloat4ToU32(col), h * 0.5f);
    }

    /// <summary>
    /// Row of small diamonds under a slot capsule: one per materia slot. Filled = melded (colour follows the stat,
    /// gold outline when it's an overmeld), hollow = free safe slot.
    /// </summary>
    private void DrawSlotMateria(ImDrawListPtr dl, Vector2 capMin, Vector2 capMax, GearSlotInfo slot, bool isLeftSide, float uiScale)
    {
        if (slot.ItemId == 0) return;
        var safe = _gameData.GetMateriaSlotCount(slot.ItemId);
        var total = Math.Max(safe, slot.Materias.Count);
        if (total == 0) return;

        var r = 3.4f * uiScale;
        var step = MathF.Round(10f * uiScale);
        var y = capMax.Y + MathF.Round(6f * uiScale);
        var width = (total - 1) * step;
        // aligned with the capsule edge that faces the character (where the eye already is)
        var x = isLeftSide ? capMax.X - 6f * uiScale - width : capMin.X + 6f * uiScale;
        for (var i = 0; i < total; i++)
        {
            var c = new Vector2(MathF.Round(x + i * step), y);
            if (i < slot.Materias.Count)
            {
                var m = slot.Materias[i];
                StageBackdropRenderer.DrawDiamondFilled(dl, c, r + 1f, ImGui.ColorConvertFloat4ToU32(new Vector4(0f, 0f, 0f, 0.6f)));
                StageBackdropRenderer.DrawDiamondFilled(dl, c, r, ImGui.ColorConvertFloat4ToU32(MateriaColor(m.StatName)));
                if (m.IsOvermeld)
                    PixelGlyphs.DiamondOutline(dl, c, r + 2f, ImGui.ColorConvertFloat4ToU32(ColGold));
            }
            else
            {
                PixelGlyphs.DiamondOutline(dl, c, r, ImGui.ColorConvertFloat4ToU32(new Vector4(0.94f, 0.95f, 0.98f, 0.55f)));
            }
        }

        // Summed, abbreviated stats under the diamonds ("CRT +108  DH +54"), each in its materia colour.
        if (!_config.ShowMateriaStats || slot.Materias.Count == 0) return;
        var sums = slot.Materias.Where(m => m.Value > 0)
            .GroupBy(m => (m.BaseParamId, m.StatName))
            .Select(g => (Abbr: MateriaAbbreviation(g.Key.BaseParamId, g.Key.StatName), Value: g.Sum(m => m.Value), Col: MateriaColor(g.Key.StatName)))
            .OrderByDescending(t => t.Value).ToList();
        if (sums.Count == 0) return;
        using (_fonts.MiedingerSmall.Push())
        {
            var gap = MathF.Round(7f * uiScale);
            var parts = sums.Select(t => (Text: $"{t.Abbr} +{t.Value}", t.Col)).ToList();
            var totalW = parts.Sum(t => ImGui.CalcTextSize(t.Text).X) + gap * (parts.Count - 1);
            var ty = MathF.Round(y + r + 3f * uiScale);
            var tx = isLeftSide ? capMax.X - 4f * uiScale - totalW : capMin.X + 4f * uiScale;
            foreach (var (text, col) in parts)
            {
                var pos = new Vector2(MathF.Round(tx), ty);
                dl.AddText(pos + new Vector2(1f, 1f), ImGui.ColorConvertFloat4ToU32(new Vector4(0f, 0f, 0f, 0.7f)), text);
                dl.AddText(pos, ImGui.ColorConvertFloat4ToU32(col with { W = 0.92f }), text);
                tx += ImGui.CalcTextSize(text).X + gap;
            }
        }
    }

    /// <summary>Short stat label for the slot materia summary (same in every language; falls back to the stat name).</summary>
    private static string MateriaAbbreviation(uint baseParamId, string statName) => baseParamId switch
    {
        27 => "CRT",
        22 => "DH",
        44 => "DET",
        45 => "SKS",
        46 => "SPS",
        19 => "TEN",
        6 => "PIE",
        70 => "CMS",
        71 => "CTL",
        11 => "CP",
        72 => "GTH",
        73 => "PCP",
        10 => "GP",
        _ => statName.Length <= 4 ? statName.ToUpperInvariant() : statName[..3].ToUpperInvariant(),
    };

    private static readonly Vector4[] MateriaPalette =
    [
        new(0.96f, 0.42f, 0.40f, 1f), new(0.40f, 0.72f, 1.00f, 1f), new(0.56f, 0.88f, 0.46f, 1f), new(1.00f, 0.80f, 0.36f, 1f),
        new(0.80f, 0.56f, 1.00f, 1f), new(0.36f, 0.90f, 0.86f, 1f), new(1.00f, 0.58f, 0.82f, 1f), new(0.96f, 0.96f, 0.96f, 1f),
    ];

    /// <summary>Stable colour per materia stat (the same stat always gets the same colour), whatever the client language.</summary>
    private static Vector4 MateriaColor(string statName)
    {
        var h = 0u;
        foreach (var ch in statName) h = h * 31 + ch;
        return MateriaPalette[h % (uint)MateriaPalette.Length];
    }

    /// <summary>Bright pulsing golden halo around a mini button that needs attention (save / create gearset).</summary>
    private static void DrawAttentionGlow(ImDrawListPtr dl, Vector2 pos, float size, float uiScale, Vector2? rectSize = null)
    {
        if (rectSize is { } rs)
        {
            var p2 = 0.5f + 0.5f * MathF.Sin((float)ImGui.GetTime() * 4f);
            var rr = rs.Y * 0.5f;
            StageBackdropRenderer.AddSoftGlowRound(dl, pos, pos + rs, rr, 12f * uiScale, ColGold with { W = 0.22f + 0.18f * p2 });
            return;
        }
        var pulse = 0.5f + 0.5f * MathF.Sin((float)ImGui.GetTime() * 4f);
        var round = MathF.Round(size * 0.28f);
        // soft outer glow, breathing (alpha only: a pulsing size showed rings)
        StageBackdropRenderer.AddSoftGlowRound(dl, pos, pos + new Vector2(size), round, 13f * uiScale, ColGold with { W = 0.26f + 0.20f * pulse });
        dl.AddRectFilled(pos, pos + new Vector2(size), ImGui.ColorConvertFloat4ToU32(ColGold with { W = 0.18f + 0.22f * pulse }), round);
        dl.AddRect(pos - new Vector2(2f * uiScale), pos + new Vector2(size + 2f * uiScale), ImGui.ColorConvertFloat4ToU32(ColGold with { W = 0.55f + 0.45f * pulse }), round + 2f * uiScale, ImDrawFlags.None, 1.6f * uiScale);
    }

    private static void DrawPlusGlyph(ImDrawListPtr dl, Vector2 c, float size, uint col)
    {
        var h = size * 0.26f;
        dl.AddLine(c - new Vector2(h, 0), c + new Vector2(h, 0), col, MathF.Max(1.6f, size * 0.09f));
        dl.AddLine(c - new Vector2(0, h), c + new Vector2(0, h), col, MathF.Max(1.6f, size * 0.09f));
    }

    private void CreateGearsetFromWorn()
    {
        var id = _gameData.CreateGearsetFromWorn();
        if (id < 0)
        {
            ShowToast(Loc.T("Não foi possível criar o gearset (limite de gearsets atingido?)."));
            return;
        }
        _selectedGearsetId = id;
        RefreshData(selectEquipped: true);
    }

    private void DrawSingleRadialGearNode(
        ImDrawListPtr dl,
        Vector2 capMin,
        Vector2 capSize,
        string slotLabel,
        bool isLeftSide,
        float anchorX,
        GearSlotInfo slot,
        GearsetInfo gearset,
        SlotBisComparison? bisComp,
        float uiScale)
    {
        TourAnchor("slot", capMin, capMin + capSize);
        PadTarget(capMin, capMin + capSize);
        var capMax = capMin + capSize;
        var midY = capMin.Y + capSize.Y * 0.5f;
        var isEquipped = gearset.IsEquipped;

        ImGui.SetCursorScreenPos(capMin);
        var slotClicked = ImGui.InvisibleButton($"##radSlot_{slot.SlotIndex}", capSize);
        var hovered = _photoCleanFrames == 0 && ImGui.IsItemHovered(); // photo: never drawn highlighted
        var hv = UiAnim.Hover(ImGuiP.GetItemID(), hovered, 0.12f); // eased hover glow
        if (_photoCleanFrames > 0) slotClicked = false;
        if (_tryOnMode)
        {
            // Try On mode: left click lists every item for this slot, right click dyes / undoes the tried piece
            if (slotClicked || (_openPickerNextFrame && _wardrobePickerSlot == slot.SlotIndex))
            {
                _openPickerNextFrame = false;
                _wardrobePickerSlot = slot.SlotIndex;
                _wardrobePickerSearch = string.Empty;
                ImGui.OpenPopup("##WardrobePicker");
            }
            if (_wardrobePickerSlot == slot.SlotIndex)
                DrawWardrobePicker(slot.SlotIndex, gearset.ClassJobId, uiScale, capMin, capMin + capSize, isLeftSide);
            if (_openDyeNextFrame && _wardrobeDyeSlot == slot.SlotIndex)
            {
                _openDyeNextFrame = false;
                ImGui.OpenPopup("##WardrobeDyePopup");
            }
            if (_wardrobeDyeSlot == slot.SlotIndex)
                DrawWardrobeDyePopup(slot, capMin, capMin + capSize, isLeftSide);
            if (ImGui.BeginPopupContextItem($"##radCtx_{slot.SlotIndex}"))
            {
                DrawTryOnSlotMenu(slot);
                ImGui.EndPopup();
            }
        }
        else
        {
            // left click: swap the piece (worn gear only; previews and inspected players aren't yours to change)
            if (slotClicked && isEquipped && _inspect == null && slot.SlotIndex != 13)
            {
                _equipPickerSlot = slot.SlotIndex;
                _equipPickerCandidates = null;
                ImGui.OpenPopup("##EquipPicker");
            }
            if (_equipPickerSlot == slot.SlotIndex) DrawEquipPicker(slot, gearset, bisComp, uiScale, capMin, capMin + capSize, isLeftSide);

            if (slot.ItemId > 0 && ImGui.BeginPopupContextItem($"##radCtx_{slot.SlotIndex}"))
            {
                DrawItemContextMenuContents(slot, gearset, isEquipped);
                ImGui.EndPopup();
            }
            DrawGearDyePopup(slot, capMin, capMin + capSize, isLeftSide);
            DrawCastGlamourPopup(slot, gearset, uiScale, capMin, capMin + capSize, isLeftSide);
        }

        // 1. Hairline glowing white/gold connector line + diamond anchor pointing toward the 3D Hero!
        var lineStart = isLeftSide ? new Vector2(capMax.X + 4f * uiScale, midY) : new Vector2(capMin.X - 4f * uiScale, midY);
        var lineEnd = new Vector2(anchorX, midY);
        var validLine = isLeftSide ? (lineEnd.X > lineStart.X + 10f) : (lineEnd.X < lineStart.X - 10f);
        if (validLine)
        {
            dl.AddLine(lineStart, lineEnd,
                ImGui.ColorConvertFloat4ToU32(UiAnim.Lerp(new Vector4(0.96f, 0.97f, 1.0f, 0.44f), ColGold, hv)),
                (1.2f + 0.6f * hv) * uiScale);

            StageBackdropRenderer.DrawDiamondFilled(dl, lineEnd, (3.4f + 1.2f * hv) * uiScale,
                ImGui.ColorConvertFloat4ToU32(UiAnim.Lerp(new Vector4(0.98f, 0.98f, 1.0f, 0.85f), ColGold, hv)));
        }

        // 2. Crisp uppercase slot label beside capsule in nearest native Miedinger font!
        var lblSz = MathF.Round(14.5f * uiScale);
        Vector2 lblPos;
        float labelMidY;
        using (_fonts.PickMiedinger(lblSz).Push())
        {
            var lblDim = StageBackdropRenderer.CalcScaledTextSize(slotLabel, lblSz);
            // Miedinger is caps-only: the letters sit in the upper part of the line box, so their visual centre is a
            // little above the box centre (the mini buttons were centred on the box and looked low next to the label)
            labelMidY = midY - MathF.Round(lblDim.Y * 0.10f);
            lblPos = isLeftSide
                ? new Vector2(capMin.X - lblDim.X - 12f * uiScale, midY - lblDim.Y * 0.5f)
                : new Vector2(capMax.X + 12f * uiScale, midY - lblDim.Y * 0.5f);
            StageBackdropRenderer.AddScaledTextShadow(dl, lblPos, lblSz,
                ImGui.ColorConvertFloat4ToU32(UiAnim.Lerp(ColIvory, ColGold, hv)), slotLabel, 0.46f);
        }

        // 2b. Inline quick-action buttons beside Weapon (Main Arm), Headgear (Head) and Body (Recommended Gear)
        if (isLeftSide && _photoCleanFrames == 0 && (slot.SlotIndex is 0 or 2 or 3))
        {
            var miniSz = MathF.Round(21f * uiScale);
            var miniGap = MathF.Round(5f * uiScale);
            var miniY = MathF.Round(labelMidY - miniSz * 0.5f);
            var cursorX = lblPos.X - 9f * uiScale - miniSz;

            if (slot.SlotIndex == 0)
            {
                var wepHidden = _stageRenderer.WeaponHidden;
                if (DrawSlotMiniToggle(dl, "##inlineHideWep", new Vector2(cursorX, miniY), miniSz, wepHidden,
                    wepHidden ? Loc.T("Arma: Oculta (clique para mostrar)") : Loc.T("Arma: Visível (clique para ocultar)"),
                    (d, c, s, col) => DrawSwordToggleGlyph(d, c, s, col, wepHidden)))
                {
                    _stageRenderer.SetWeaponHidden(!wepHidden);
                }
            }
            else if (slot.SlotIndex == 2)
            {
                var helmHidden = _stageRenderer.EffectiveHeadgearHidden;
                var visorClosed = _stageRenderer.EffectiveVisorClosed;
                if (DrawSlotMiniToggle(dl, "##inlineHideHelm", new Vector2(cursorX, miniY), miniSz, helmHidden,
                    helmHidden ? Loc.T("Elmo: Oculto (clique para mostrar)") : Loc.T("Elmo: Visível (clique para ocultar)"),
                    (d, c, s, col) => DrawHelmToggleGlyph(d, c, s, col, helmHidden)))
                {
                    var nextHide = !helmHidden;
                    if (_inspect == null)
                    {
                        // an explicit choice either way: "show" must also beat a Glamourer design / gearset that hides it
                        _config.UseHeadgearOverride = true;
                        _config.HideHeadgearOverride = nextHide;
                        _config.Save();
                    }
                    _stageRenderer.SetGearVisibilityLive(nextHide, visorClosed);
                }

                if (DrawSlotMiniToggle(dl, "##inlineVisor", new Vector2(cursorX - miniSz - miniGap, miniY), miniSz, visorClosed,
                    visorClosed ? Loc.T("Visor: Alternado (clique para restaurar)") : Loc.T("Visor: Padrão (clique para ajustar visor)"),
                    (d, c, s, col) => DrawVisorToggleGlyph(d, c, s, col, visorClosed)))
                {
                    var nextVisor = !visorClosed;
                    if (_inspect == null)
                    {
                        _config.CloseVisorOverride = nextVisor;
                        _config.Save();
                    }
                    _stageRenderer.SetGearVisibilityLive(helmHidden, nextVisor);
                }

                if (_inspect == null)
                    DrawFacewearSlot(dl, cursorX - miniSz - miniGap * 2f, labelMidY, gearset, uiScale);
            }
            else if (slot.SlotIndex == 3 && _tryOnMode && _inspect == null)
            {
                // Try On: build the look on a Glamour Plate (the game's editor opens if needed; the player saves it there)
                var plateTip = Loc.T("Montar as peças experimentadas numa Glamour Plate: com o editor de placas aberto no Glamour Dresser, as que estão no Dresser ou no Armoire entram na placa. Depois confira e clique em Save na janela do jogo.");
                if (DrawSlotMiniToggle(dl, "##inlineTryOnPlate", new Vector2(cursorX, miniY), miniSz, _gearActions.IsPlateEditorOpen, plateTip,
                        (d, c, s, col) => DrawHangerGlyph(d, c, s, col)))
                {
                    StartBuildLookOnPlate(gearset);
                }

                // Try On -> Glamourer: wear the look on your own character, anywhere (visual only)
                var glamTip = Loc.T("Vestir este look na sua personagem pelo Glamourer: só visual, em qualquer lugar e com qualquer peça. Para desfazer, use o Glamourer.");
                if (DrawSlotMiniToggle(dl, "##inlineTryOnGlamourer", new Vector2(cursorX - miniSz - miniGap, miniY), miniSz, false, glamTip,
                        (d, c, s, col) => DrawSparkleGlyph(d, c, s, col)))
                {
                    ApplyLookWithGlamourer();
                }
            }
            else if (slot.SlotIndex == 3 && !_tryOnMode && _inspect == null)
            {
                // Recommended Gear (game feature): equips the best inventory gear for the job you're currently on.
                var canRecommend = gearset.IsEquipped && !_gearActions.IsBusy;
                var tip = !gearset.IsEquipped
                    ? Loc.T("Disponível só para o gearset/job equipado agora.")
                    : _gearActions.IsBusy ? _gearActions.BusyStatusText
                    : Loc.T("Equipamento recomendado: equipa o melhor equipamento do seu inventário para o job atual (como o botão da janela de Personagem).");
                if (DrawSlotMiniToggle(dl, "##inlineRecommend", new Vector2(cursorX, miniY), miniSz, false, tip,
                        (d, c, s, col) => DrawStarGlyph(d, c, s * 0.30f, canRecommend ? col : ImGui.ColorConvertFloat4ToU32(ColTextDim)))
                    && canRecommend)
                {
                    _gearActions.StartEquipRecommended((byte)gearset.ClassJobId);
                }

                // Save gearset: only shows up when the worn gear differs from what the gearset has saved.
                if (gearset.IsEquipped && _unsavedGearsetSlots > 0)
                {
                    var saveTip = Loc.T("Salvar gearset '{0}': {1} peça(s) diferente(s) do que está salvo.", gearset.Name, _unsavedGearsetSlots);
                    var savePos = new Vector2(cursorX - miniSz - miniGap, miniY);
                    DrawAttentionGlow(dl, savePos, miniSz, uiScale);
                    if (DrawSlotMiniToggle(dl, "##inlineSaveGs", savePos, miniSz, true, saveTip, DrawSaveGlyph))
                    {
                        if (_gameData.UpdateGearset(gearset.Id))
                        {
                            _unsavedGearsetSlots = 0;
                            RefreshData();
                        }
                        else ShowToast(Loc.T("Não foi possível salvar o gearset."));
                    }
                }

                // This job has no gearset yet (e.g. just unlocked): offer to create one from what is worn.
                if (gearset.Id == GameDataService.NoGearsetId)
                {
                    var createPos = new Vector2(cursorX - miniSz - miniGap, miniY);
                    DrawAttentionGlow(dl, createPos, miniSz, uiScale);
                    if (DrawSlotMiniToggle(dl, "##inlineCreateGs", createPos, miniSz, true,
                            Loc.T("{0} ainda não tem gearset. Clique para criar um com o que você está vestindo.", gearset.JobName), DrawPlusGlyph))
                        CreateGearsetFromWorn();
                }
            }
        }

        // 3. Signature FF 8.0 Light Frosted Crystal-Glass Capsule!
        var isFullBis = bisComp?.Status == BisMatchStatus.ItemAndMeldsBis;
        var isPartialBis = bisComp?.Status == BisMatchStatus.ItemBisMeldsDiffer;
        var sbReady = isEquipped && slot.ItemId > 0 && slot.Spiritbond >= 10000;

        var glassFill = UiAnim.Lerp(new Vector4(0.72f, 0.80f, 0.90f, 0.20f), new Vector4(0.76f, 0.84f, 0.94f, 0.34f), hv);
        var glassBorder = UiAnim.Lerp(isFullBis
                ? new Vector4(0.42f, 0.92f, 0.58f, 0.92f) // green = done
                : sbReady
                    ? new Vector4(1.0f, 0.94f, 0.58f, 0.90f)
                    : new Vector4(0.94f, 0.96f, 1.0f, 0.66f), ColGold, hv);

        var rounding = MathF.Round(5f * uiScale);
        if (sbReady)
        {
            // 100% spiritbond: soft pulsing green-gold aura around the piece (right-click → extract materia)
            var p2 = 0.5f + 0.5f * MathF.Sin((float)ImGui.GetTime() * 3f);
            var aura = new Vector4(0.48f, 0.92f, 0.70f, 1f);
            StageBackdropRenderer.AddSoftGlowRound(dl, capMin, capMax, rounding, 14f * uiScale, aura with { W = 0.42f + 0.28f * p2 });
        }
        dl.AddRectFilled(capMin, capMax, ImGui.ColorConvertFloat4ToU32(glassFill), rounding);
        dl.AddRect(capMin, capMax, ImGui.ColorConvertFloat4ToU32(glassBorder), rounding, ImDrawFlags.None, (isFullBis ? 1.6f : 1.1f + 0.5f * hv) * uiScale);

        // Split capsule: Status Square (left) + Crisp Item Icon (right, square aspect filling capsule height!)
        var pad = MathF.Round(4f * uiScale);
        var iconSz = capSize.Y - pad * 2f;
        var statusMin = capMin + new Vector2(pad, pad);
        var statusMax = new Vector2(capMax.X - iconSz - pad * 2f, capMax.Y - pad);
        var iconMin = new Vector2(capMax.X - iconSz - pad, capMin.Y + pad);
        var iconMax = capMax - new Vector2(pad, pad);

        // Item level square. BiS pieces keep their number, coloured instead of replaced by a mark: green for item + melds
        // matching the BiS, blue when only the item matches (melds differ).
        {
            // green = BiS done (item + melds), blue = BiS item, melds still to change (yellow read as a warning)
            var fill = isFullBis ? new Vector4(0.24f, 0.72f, 0.40f, 0.34f)
                : isPartialBis ? new Vector4(0.26f, 0.52f, 0.86f, 0.26f)
                : new Vector4(0.84f, 0.88f, 0.94f, 0.24f);
            dl.AddRectFilled(statusMin, statusMax, ImGui.ColorConvertFloat4ToU32(fill), 3f * uiScale);
            if (isFullBis)
                dl.AddRect(statusMin, statusMax, ImGui.ColorConvertFloat4ToU32(new Vector4(0.48f, 0.96f, 0.62f, 0.85f)), 3f * uiScale, ImDrawFlags.None, 1.1f * uiScale);
            // empty slot: blank in Try On, a dash otherwise (Miedinger has no "—": it drew "?")
            var txt = slot.ItemLevel > 0 ? slot.ItemLevel.ToString() : _tryOnMode ? string.Empty : "-";
            var txtCol = isFullBis ? new Vector4(0.56f, 1f, 0.68f, 1f)
                : isPartialBis ? new Vector4(0.58f, 0.80f, 1f, 1f)
                : ColIvory;
            var ilvSz = MathF.Round(13f * uiScale);
            using (_fonts.PickMiedinger(ilvSz).Push())
            {
                var ts = StageBackdropRenderer.CalcScaledTextSize(txt, ilvSz);
                StageBackdropRenderer.AddScaledTextShadow(dl,
                    new Vector2((statusMin.X + statusMax.X - ts.X) * 0.5f, (statusMin.Y + statusMax.Y - ts.Y) * 0.5f),
                    ilvSz, ImGui.ColorConvertFloat4ToU32(txtCol), txt, 0.75f);
            }
        }

        DrawSlotCondition(dl, capMin, capMax, slot, isEquipped, uiScale);
        DrawSlotMateria(dl, capMin, capMax, slot, isLeftSide, uiScale);

        // Item Icon
        dl.AddRectFilled(iconMin, iconMax, ImGui.ColorConvertFloat4ToU32(new Vector4(0.04f, 0.05f, 0.08f, 0.85f)), 3f * uiScale);
        if (slot.IconId > 0)
        {
            var wrap = _textureProvider.TryGetIcon(slot.IconId, slot.IsHq, true);
            if (wrap != null)
                dl.AddImage(wrap.Handle, iconMin + new Vector2(1, 1), iconMax - new Vector2(1, 1));
            var rarityCol = GameDataService.GetRarityColor(slot.Rarity);
            dl.AddRect(iconMin, iconMax, ImGui.ColorConvertFloat4ToU32(new Vector4(rarityCol.X, rarityCol.Y, rarityCol.Z, 0.78f)), 3f * uiScale, ImDrawFlags.None, 1.2f * uiScale);
        }

        if (sbReady)
        {
            // Tucked cleanly inside the top-right corner of the icon so it never overlaps the bottom durability bar or sticks out of the frame.
            var sbPt = new Vector2(iconMax.X - 5.5f * uiScale, iconMin.Y + 5.5f * uiScale);
            dl.AddCircleFilled(sbPt, 3.8f * uiScale, ImGui.ColorConvertFloat4ToU32(new Vector4(0.05f, 0.06f, 0.09f, 0.92f)), 10);
            dl.AddCircleFilled(sbPt, 2.4f * uiScale, ImGui.ColorConvertFloat4ToU32(new Vector4(1.0f, 0.92f, 0.52f, 1.0f)), 10);
        }

        if (hovered && !ImGui.IsPopupOpen($"##radCtx_{slot.SlotIndex}") && !ImGui.IsPopupOpen("##WardrobePicker"))
        {
            if (_tryOnMode)
            {
                if (slot.ItemId > 0) DrawItemSourcesTooltip(slot.ItemId, slot.ItemName);
                else ImGui.SetTooltip(Loc.T("Clique para escolher uma peça para {0}.", WardrobeSlotName(slot.SlotIndex)));
            }
            else if (slot.ItemId > 0)
                DrawGearSlotTooltip(slot, isEquipped, bisComp);
        }
    }

    private void DrawMinimalBottomPoseStrip(ImDrawListPtr dl, Vector2 min, Vector2 max, Vector2 size, GearsetInfo selectedGearset, float uiScale)
    {
        DrawTryOnBackIcon(dl, min, size, selectedGearset, uiScale);

        var pScale = Math.Clamp(uiScale * 0.68f, 0.96f, 1.08f);
        var stripH = MathF.Round(30f * pScale);
        var btnH = MathF.Round(22f * pScale);
        var padX = MathF.Round(10f * pScale);
        var padY = MathF.Round((stripH - btnH) * 0.5f);
        var gap = MathF.Round(6f * pScale);
        var radius = stripH * 0.5f;

        var jobId = selectedGearset.ClassJobId;
        var poses = _gameData.GetPosesForJob(jobId);
        var activePose = poses.FirstOrDefault(p => p.RowId == _stageRenderer.ActivePoseId);
        var activeEmote = _stageRenderer.ActiveEmoteTimelineId != 0 && !_customPose.HasActivePose
            ? _gameData.EmoteTimelines.FirstOrDefault(e => e.TimelineId == _stageRenderer.ActiveEmoteTimelineId)
            : null;

        // Size every piece from its text in the (wide) Miedinger font, so nothing gets cut.
        var pauseLabel = Loc.T("Pausar").ToUpperInvariant();
        var playLabel = Loc.T("Reproduzir").ToUpperInvariant();
        var camLabel = Loc.T("Câmera").ToUpperInvariant();
        var photoLabel = Loc.T("Foto").ToUpperInvariant();
        var gazeLabel = Loc.T("Olhar").ToUpperInvariant();
        var poseLabel = (activeEmote?.Name ?? activePose?.Name ?? Loc.T("Postura de Batalha")).ToUpperInvariant();
        float pauseW, camW, photoW, comboW, gazeW;
        using (_fonts.MiedingerSmall.Push())
        {
            var btnPad = 2f * MathF.Round(12f * pScale);
            pauseW = MathF.Round(MathF.Max(ImGui.CalcTextSize(pauseLabel).X, ImGui.CalcTextSize(playLabel).X) + btnPad);
            camW = MathF.Round(ImGui.CalcTextSize(camLabel).X + btnPad);
            photoW = MathF.Round(ImGui.CalcTextSize(photoLabel).X + btnPad);
            gazeW = MathF.Round(ImGui.CalcTextSize(gazeLabel).X + btnPad);
            var poseChrome = btnH + 6f * pScale + 14f * pScale + 14f * pScale; // icon + arrow + padding
            comboW = MathF.Round(Math.Clamp(ImGui.CalcTextSize(poseLabel).X + poseChrome, 180f * pScale, 300f * pScale));
        }
        var stripW = padX * 2f + gap * 4f + pauseW + gazeW + camW + photoW + comboW;

        var sMin = new Vector2(MathF.Round(min.X + (size.X - stripW) * 0.5f), max.Y - stripH - MathF.Round(14f * Math.Min(uiScale, 1.2f)));
        var sMax = sMin + new Vector2(stripW, stripH);

        // hide/show eye, like the HP/MP one: right of the strip; when hidden it only shows while the mouse is there
        {
            var eyeSz = MathF.Round(21f * uiScale);
            var shown = _config.ShowPoseStrip;
            var midY = (sMin.Y + sMax.Y) * 0.5f;
            var eyePos = shown
                ? new Vector2(MathF.Round(sMax.X + 8f * pScale), MathF.Round(midY - eyeSz * 0.5f))
                : new Vector2(MathF.Round((sMin.X + sMax.X - eyeSz) * 0.5f), MathF.Round(midY - eyeSz * 0.5f));
            var m = ImGui.GetMousePos();
            var near = m.X >= sMin.X - 12f && m.X <= sMax.X + eyeSz + 20f && m.Y >= sMin.Y - 12f && m.Y <= sMax.Y + 12f;
            if ((shown || near) && DrawSlotMiniToggle(dl, "##poseStripToggle", eyePos, eyeSz, !shown,
                    shown ? Loc.T("Esconder barra de pose") : Loc.T("Mostrar barra de pose"),
                    (d, c, gs, col) => DrawEyeToggleGlyph(d, c, gs, col, !shown)))
            {
                _config.ShowPoseStrip = !shown;
                _config.Save();
            }
            if (!shown) return;
        }
        TourAnchor("strip", sMin, sMax);

        dl.AddRectFilled(sMin, sMax, ImGui.ColorConvertFloat4ToU32(new Vector4(0.04f, 0.05f, 0.075f, 0.60f)), radius);
        dl.AddRect(sMin, sMax, ImGui.ColorConvertFloat4ToU32(new Vector4(0.92f, 0.84f, 0.58f, 0.34f)), radius, ImDrawFlags.None, 1.0f);

        // padlock: left of the strip, mirroring the eye on its right
        var locked = StageLocked;
        if (!_tryOnMode)
        {
            var lockSz = MathF.Round(21f * uiScale);
            var lockPos = new Vector2(MathF.Round(sMin.X - 8f * pScale - lockSz), MathF.Round((sMin.Y + sMax.Y - lockSz) * 0.5f));
            if (DrawSlotMiniToggle(dl, "##sceneLock", lockPos, lockSz, locked,
                    locked ? Loc.T("Cena travada: clique para destravar.") : Loc.T("Travar a cena: câmera, pose, pausa, expressão e olhar não mudam por acidente."),
                    (d, c, gs, col) => DrawPadlockGlyph(d, c, gs, col, locked)))
            {
                _stageRenderer.SetSceneLocked(!locked);
                locked = !locked;
            }
        }

        using (_fonts.AxisBody.Push())
        {
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 12f);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8f * pScale, MathF.Round((btnH - ImGui.GetFontSize()) * 0.5f)));
            ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(0.94f, 0.95f, 0.99f, 0.16f));
            ImGui.PushStyleColor(ImGuiCol.FrameBg, new Vector4(0.08f, 0.10f, 0.14f, 0.42f));
            ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, new Vector4(0.16f, 0.18f, 0.24f, 0.58f));
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.10f, 0.12f, 0.17f, 0.36f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.24f, 0.20f, 0.12f, 0.62f));
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.36f, 0.28f, 0.13f, 0.78f));

            var disabledPushed = false;
            try
            {
                ImGui.SetCursorScreenPos(sMin + new Vector2(padX, padY));

                // locked: pose, pause, gaze and camera are disabled (the photo still works)
                if (locked) { ImGui.BeginDisabled(); disabledPushed = true; }
                DrawQuickPosePicker(poses, activePose, activeEmote, comboW, btnH, pScale);

                using (_fonts.MiedingerSmall.Push()) // match the slot labels / HUD typography
                {
                    ImGui.SameLine(0, gap);
                    var paused = _stageRenderer.IsPaused;
                    if (ImGui.Button((paused ? playLabel : pauseLabel) + "##stripPause", new Vector2(pauseW, btnH)))
                        _stageRenderer.SetPaused(!paused);

                    ImGui.SameLine(0, gap);
                    var gazeOn = _stageRenderer.GazeMode != 0;
                    if (gazeOn) ImGui.PushStyleColor(ImGuiCol.Text, ColGold);
                    if (ImGui.Button(gazeLabel + "##stripGaze", new Vector2(gazeW, btnH)))
                        ImGui.OpenPopup("##GazePopup");
                    if (gazeOn) ImGui.PopStyleColor();
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip(Loc.T("Para onde o personagem olha (cabeça e olhos)."));
                    var gazeBtnMin = ImGui.GetItemRectMin();
                    var gazeBtnMax = ImGui.GetItemRectMax();
                    DrawGazePopup(pScale, gazeBtnMin, gazeBtnMax);

                    ImGui.SameLine(0, gap);
                    if (ImGui.Button(camLabel + "##stripCam", new Vector2(camW, btnH)))
                        _stageRenderer.ResetCamera();
                    if (disabledPushed) { ImGui.EndDisabled(); disabledPushed = false; }

                    ImGui.SameLine(0, gap);
                    if (ImGui.Button((_photo.Busy ? "..." : photoLabel) + "##stripPhoto", new Vector2(photoW, btnH)))
                        TakeStagePhoto(selectedGearset);
                    if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) OpenPhotoFolder();
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(_config.PhotoFullWindow
                            ? Loc.T("Salva uma foto da janela com o cenário, o personagem, o nome, o job e o nível, sem botões nem menus.\nClique direito: abrir a pasta das fotos")
                            : Loc.T("Salva uma foto do personagem em alta resolução, sem a interface.\nClique direito: abrir a pasta das fotos"));
                }
            }
            finally
            {
                if (disabledPushed) ImGui.EndDisabled();
                ImGui.PopStyleColor(6);
                ImGui.PopStyleVar(3);
            }
        }
    }

    /// <summary>
    /// Gaze popup: Natural / Camera / Manual, a drag pad for the manual direction and "head follows".
    /// </summary>
    private void DrawGazePopup(float s, Vector2 btnMin, Vector2 btnMax)
    {
        // open above the bottom bar, centred on the button, and kept inside the plugin window
        var winMin = ImGui.GetWindowPos();
        var winMax = winMin + ImGui.GetWindowSize();
        var popW = MathF.Round(360f * s); // room for the three mode buttons in the game font
        var x = Math.Clamp((btnMin.X + btnMax.X) * 0.5f - popW * 0.5f, winMin.X + 8f, winMax.X - popW - 8f);
        ImGui.SetNextWindowPos(new Vector2(x, btnMin.Y - 8f * s), ImGuiCond.Always, new Vector2(0f, 1f));
        ImGui.SetNextWindowSize(new Vector2(popW, 0f), ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 10f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10f, 10f) * s);
        ImGui.PushStyleColor(ImGuiCol.PopupBg, new Vector4(0.035f, 0.042f, 0.062f, 0.96f));
        ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(0.92f, 0.85f, 0.66f, 0.34f));
        if (!ImGui.BeginPopup("##GazePopup"))
        {
            ImGui.PopStyleColor(2);
            ImGui.PopStyleVar(2);
            return;
        }

        var mode = _stageRenderer.GazeMode;
        var manual = _stageRenderer.GazeManual;
        var head = _stageRenderer.GazeHead;
        var changed = false;

        using (_fonts.MiedingerSmall.Push())
            ImGui.TextColored(ColGold, Loc.T("Olhar").ToUpperInvariant());

        string[] modes = [Loc.T("Natural"), Loc.T("Câmera"), Loc.T("Manual")];
        if (DrawUnderlineTabs("gazeMode", modes, ref mode, s)) changed = true;

        if (mode == 2)
        {
            // drag pad (Manual only): a circle with a dot for the direction
            var padSz = MathF.Round(150f * s);
            var p0 = ImGui.GetCursorScreenPos() + new Vector2(MathF.Round((ImGui.GetContentRegionAvail().X - padSz) * 0.5f), 4f * s);
            ImGui.SetCursorScreenPos(p0);
            ImGui.InvisibleButton("##gazePad", new Vector2(padSz, padSz));
            var dl = ImGui.GetWindowDrawList();
            var c = p0 + new Vector2(padSz * 0.5f);
            var r = padSz * 0.5f - 4f * s;
            dl.AddCircleFilled(c, r, ImGui.ColorConvertFloat4ToU32(new Vector4(0.08f, 0.10f, 0.15f, 0.85f)), 48);
            dl.AddCircle(c, r, ImGui.ColorConvertFloat4ToU32(ColGold with { W = 0.45f }), 48, 1.2f);
            dl.AddLine(c - new Vector2(r, 0), c + new Vector2(r, 0), ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0.10f)), 1f);
            dl.AddLine(c - new Vector2(0, r), c + new Vector2(0, r), ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0.10f)), 1f);
            if (ImGui.IsItemActive())
            {
                var m = (ImGui.GetMousePos() - c) / r;
                if (m.Length() > 1f) m = Vector2.Normalize(m);
                manual = new Vector2(m.X, -m.Y);
                changed = true;
            }
            var dot = c + new Vector2(manual.X, -manual.Y) * r;
            dl.AddCircleFilled(dot, 6f * s, ImGui.ColorConvertFloat4ToU32(ColGold), 16);
            dl.AddCircle(dot, 9f * s, ImGui.ColorConvertFloat4ToU32(ColGold with { W = 0.5f }), 16, 1f);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(Loc.T("Arraste para escolher a direção."));
        }
        else
        {
            ImGui.Spacing();
            ImGui.TextColored(ColTextDim, mode == 1 ? Loc.T("Olhando para a câmera") : Loc.T("Olhar da própria animação"));
            ImGui.Spacing();
        }

        if (mode != 0 && ImGui.Checkbox(Loc.T("Virar a cabeça junto"), ref head)) changed = true;

        if (changed) _stageRenderer.SetGaze(mode, manual, head);
        ImGui.EndPopup();
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar(2);
    }

    private void TakeStagePhoto(GearsetInfo gs)
    {
        if (_photo.Busy || _photoCleanFrames > 0) return;
        if (_config.PhotoFullWindow)
        {
            _photoLabel = gs.JobAbbreviation;
            _photoCleanFrames = 3;
            return;
        }
        if (!_stageRenderer.TryGetRenderTexture(out var texId, out var texSize))
        {
            ShowToast(Loc.T("O palco 3D ainda não está pronto."));
            return;
        }
        _photo.Capture(texId, texSize, gs.JobAbbreviation, OnPhotoSaved);
    }

    private int _photoCleanFrames; // > 0: full-window photo in progress, the window draws only the scene + identity
    private string _photoLabel = string.Empty;

    /// <summary>Photo worker thread callback: the toast is shown by the next Draw.</summary>
    private void OnPhotoSaved(string? path) =>
        _pendingPhotoToast = path != null
            ? Loc.T("Foto salva: {0}", Path.GetFileName(path))
            : Loc.T("Não foi possível salvar a foto.");

    private static void OpenPhotoFolder()
    {
        try
        {
            Directory.CreateDirectory(StagePhotoService.PhotoFolder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(StagePhotoService.PhotoFolder) { UseShellExecute = true });
        }
        catch
        {
            // ignore: no shell / folder access
        }
    }

    /// <summary>
    /// Bottom-left circular Close button (✕) and bottom-right circular Studio/Settings Gear button (⚙),
    /// directly inspired by the bottom corners of the FFXIV 8.0 concept screen!
    /// </summary>
    private void DrawCornerCircleButtons(ImDrawListPtr dl, Vector2 min, Vector2 max, float uiScale = 1f)
    {
        var cScale = MathF.Min(uiScale, 1.35f);
        var r = MathF.Round(17f * cScale);

        // Top-Right: Close Circle (✕) — where players expect it; the identity HUD sits just left of it
        var closeC = new Vector2(max.X - 30f * cScale, min.Y + 30f * cScale);
        if (DrawGlassIconButton(dl, "##CornerClose80", closeC, CornerButtonSize(cScale), false, Loc.T("Fechar Gearlight (ESC)"), DrawCloseGlyph))
            IsOpen = false;

        if (_inspect != null) return; // inspecting someone: only the close button

        // Bottom-Left: background gallery (🖼)
        DrawBackgroundGalleryCornerButton(dl, min, max, cScale, r);
        DrawLightingGalleryCornerButton(dl, min, max, cScale, r);
        if (FramesEnabled) DrawFrameGalleryCornerButton(dl, min, max, cScale);
        {
            var bsz = CornerButtonSize(cScale);
            var bc = new Vector2(min.X + 32f * cScale, max.Y - 30f * cScale);
            TourAnchor("corners", new Vector2(bc.X - bsz * 0.5f, bc.Y - (bsz + 8f * cScale) * (FramesEnabled ? 2f : 1f) - bsz * 0.5f), new Vector2(bc.X + bsz * 0.5f, bc.Y + bsz * 0.5f));
        }

        // Bottom-Right: Studio / Settings Gear Circle (⚙)
        var gearC = new Vector2(max.X - 32f * cScale, max.Y - 30f * cScale);
        var studioOpen = _activeDrawer == OverlayDrawer.Studio;
        if (DrawGlassIconButton(dl, "##CornerStudio80", gearC, CornerButtonSize(cScale), studioOpen,
                Loc.T("Abrir Estúdio 3D (Mapas, Luzes, Poses, AA)"), DrawGearGlyph))
            _activeDrawer = studioOpen ? OverlayDrawer.None : OverlayDrawer.Studio;
    }

    /// <summary>Size of the window-corner icon buttons (close, studio, galleries).</summary>
    private static float CornerButtonSize(float cScale) => MathF.Round(30f * cScale);

    private (Vector2 Pos, Vector2 Size, float DScale, bool IsLeft) ComputeDrawerLayout(OverlayDrawer drawer, Vector2 min, Vector2 size, float uiScale)
    {
        var dScale = Math.Clamp(uiScale * 0.68f, 0.96f, 1.08f);
        var isLeft = drawer == OverlayDrawer.Jobs;
        var drawerW = isLeft
            ? Math.Clamp(size.X * 0.24f, MathF.Round(360f * dScale), MathF.Round(440f * dScale)) // job grid + hero card
            : drawer is OverlayDrawer.Backgrounds or OverlayDrawer.Lighting or OverlayDrawer.Frames or OverlayDrawer.Plates or OverlayDrawer.Wardrobe or OverlayDrawer.Cleanup
                ? Math.Clamp(size.X * 0.30f, MathF.Round(420f * dScale), MathF.Round(560f * dScale)) // thumbnail grid
                : Math.Clamp(size.X * 0.21f, MathF.Round(325f * dScale), MathF.Round(375f * dScale));
        // Both sides start below the nav menu / close ✕ row, so left and right drawers line up and the right one
        // doesn't crowd the window's close button.
        var topOff = MathF.Round(144f * uiScale);
        var botOff = MathF.Round(124f * MathF.Min(uiScale, 1.25f));
        var drawerH = Math.Max(240f, size.Y - topOff - botOff);

        var marginX = MathF.Round(26f * dScale);
        var pos = isLeft
            ? new Vector2(min.X + marginX, min.Y + topOff)
            : new Vector2(min.X + size.X - drawerW - marginX, min.Y + topOff);

        return (pos, new Vector2(drawerW, drawerH), dScale, isLeft);
    }

    /// <summary>
    /// Sleek FFXIV 8.0 frosted crystal-glass floating overlay drawer on the Left (JOBS) or Right (EQUIPAMENTOS / STATUS / BiS / ESTÚDIO 3D).
    /// </summary>
    private void DrawOverlayDrawer(OverlayDrawer drawer, Vector2 min, Vector2 size, GearsetInfo? selectedGearset, float uiScale)
    {
        var (pos, dSize, dScale, _) = ComputeDrawerLayout(drawer, min, size, uiScale);
        _drawingDrawer = drawer;
        // opening: slides in from its side and fades in (the Jobs drawer from the left, the others from the right)
        var appear = DrawerAppear(drawer);
        pos.X = MathF.Round(pos.X + (1f - appear) * 26f * dScale * (drawer == OverlayDrawer.Jobs ? -1f : 1f));
        var drawerW = dSize.X;
        var posMax = pos + dSize;

        // Paint layered FFXIV 8.0 frosted crystal-glass shell behind the transparent child container
        var parentDl = ImGui.GetWindowDrawList();
        var shellVtx = parentDl.VtxBuffer.Size;
        parentDl.AddRectFilled(pos - new Vector2(3f, 2f), posMax + new Vector2(3f, 4f),
            ImGui.ColorConvertFloat4ToU32(new Vector4(0f, 0f, 0f, 0.28f)), 12f);
        parentDl.AddRectFilled(pos, posMax, ImGui.ColorConvertFloat4ToU32(ColDrawerBg), 10f);
        parentDl.AddRectFilled(pos + new Vector2(1f, 1f), new Vector2(posMax.X - 1f, pos.Y + MathF.Round(42f * dScale)),
            ImGui.ColorConvertFloat4ToU32(new Vector4(0.98f, 0.95f, 0.88f, 0.045f)), 10f, ImDrawFlags.RoundCornersTop);
        parentDl.AddRect(pos, posMax,
            ImGui.ColorConvertFloat4ToU32(new Vector4(0.92f, 0.85f, 0.66f, 0.34f)), 10f, ImDrawFlags.None, 1.0f);

        var glintL = new Vector2(pos.X + drawerW * 0.16f, pos.Y);
        var glintR = new Vector2(posMax.X - drawerW * 0.16f, pos.Y);
        parentDl.AddLine(glintL, glintR, ImGui.ColorConvertFloat4ToU32(new Vector4(0.95f, 0.81f, 0.42f, 0.56f)), 1.2f);
        StageBackdropRenderer.DrawDiamondFilled(parentDl, glintL, 2.2f * dScale, ImGui.ColorConvertFloat4ToU32(ColGold));
        StageBackdropRenderer.DrawDiamondFilled(parentDl, glintR, 2.2f * dScale, ImGui.ColorConvertFloat4ToU32(ColGold));
        UiAnim.FadeVerts(parentDl, shellVtx, appear);

        using (_fonts.AxisBody.Push())
        {
            ImGui.SetCursorScreenPos(pos);

            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(MathF.Round(12f * dScale), MathF.Round(10f * dScale)));
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(MathF.Round(6f * dScale), MathF.Round(5f * dScale)));
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(MathF.Round(7f * dScale), MathF.Round(4f * dScale)));
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 6f);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);
            ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, MathF.Round(4.5f * dScale));
            ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarRounding, 4f);
            ImGui.PushStyleVar(ImGuiStyleVar.GrabRounding, 4f);

            ImGui.PushStyleColor(ImGuiCol.ChildBg, new Vector4(0f, 0f, 0f, 0f));
            ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(0.94f, 0.95f, 0.99f, 0.16f));
            ImGui.PushStyleColor(ImGuiCol.FrameBg, new Vector4(0.045f, 0.058f, 0.085f, 0.46f));
            ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, new Vector4(0.095f, 0.115f, 0.165f, 0.62f));
            ImGui.PushStyleColor(ImGuiCol.FrameBgActive, new Vector4(0.17f, 0.145f, 0.095f, 0.72f));
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.10f, 0.12f, 0.17f, 0.38f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.22f, 0.19f, 0.12f, 0.62f));
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.34f, 0.26f, 0.13f, 0.78f));
            ImGui.PushStyleColor(ImGuiCol.Header, new Vector4(0.20f, 0.17f, 0.10f, 0.52f));
            ImGui.PushStyleColor(ImGuiCol.HeaderHovered, new Vector4(0.29f, 0.23f, 0.13f, 0.68f));
            ImGui.PushStyleColor(ImGuiCol.HeaderActive, new Vector4(0.38f, 0.30f, 0.15f, 0.82f));
            ImGui.PushStyleColor(ImGuiCol.ScrollbarBg, new Vector4(0f, 0f, 0f, 0f));
            ImGui.PushStyleColor(ImGuiCol.ScrollbarGrab, new Vector4(0.90f, 0.80f, 0.52f, 0.28f));
            ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabHovered, new Vector4(0.96f, 0.83f, 0.46f, 0.60f));
            ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabActive, new Vector4(0.98f, 0.86f, 0.48f, 0.86f));
            ImGui.PushStyleColor(ImGuiCol.PopupBg, new Vector4(0.042f, 0.050f, 0.072f, 0.95f));

            try
            {
                if (ImGui.BeginChild(drawer == OverlayDrawer.Jobs ? "##FloatingOverlayDrawerJobs" : "##FloatingOverlayDrawer", dSize, false, ImGuiWindowFlags.AlwaysUseWindowPadding))
                {
                    switch (drawer)
                    {
                        case OverlayDrawer.Jobs:
                            DrawGearsetSidebar(selectedGearset, dScale);
                            break;
                        case OverlayDrawer.Stats:
                            DrawStatsTab(dScale);
                            break;
                        case OverlayDrawer.Bis:
                            DrawBisTab(selectedGearset, dScale);
                            break;
                        case OverlayDrawer.Studio:
                            DrawStudioTab(selectedGearset, dScale);
                            break;
                        case OverlayDrawer.Meld:
                            DrawMeldDrawer(selectedGearset, dScale);
                            break;
                        case OverlayDrawer.Extract:
                            DrawExtractDrawer(dScale);
                            break;
                        case OverlayDrawer.Repair:
                            DrawRepairDrawer(dScale);
                            break;
                        case OverlayDrawer.Plates:
                            DrawPlatesDrawer(selectedGearset, dScale);
                            break;
                        case OverlayDrawer.Profile:
                            DrawProfileDrawer(dScale);
                            break;
                        case OverlayDrawer.Cleanup:
                            DrawCleanupDrawer(dScale);
                            break;
                        case OverlayDrawer.Backgrounds:
                            DrawBackgroundGallery(dScale);
                            break;
                        case OverlayDrawer.Lighting:
                            DrawLightingCameraGallery(dScale);
                            break;
                        case OverlayDrawer.Frames:
                            DrawFrameGallery(dScale);
                            break;
                    }
                    if (appear < 1f) UiAnim.FadeWindowTree(ImGuiP.GetCurrentWindow(), appear); // content + its scroll areas
                }
            }
            finally
            {
                ImGui.EndChild();
                ImGui.PopStyleColor(16);
                ImGui.PopStyleVar(8);
            }
        }
    }

    // ==================== FFXIV 8.0 DRAWER PRIMITIVES ====================

    private void DrawFf80DrawerHeader(string title, float dScale, string? actionLabel = null, Action? onAction = null, int count = -1)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var availW = ImGui.GetContentRegionAvail().X;
        var h = MathF.Round(24f * dScale);
        var midY = pos.Y + h * 0.5f;

        // Glowing left diamond + crisp 1:1 native Jupiter20 title (supports Portuguese accents, zero bitmap blur)
        StageBackdropRenderer.DrawDiamondFilled(dl, new Vector2(pos.X + 4f * dScale, midY), 2.8f * dScale, ImGui.ColorConvertFloat4ToU32(ColGold));
        using (_fonts.JupiterHeader.Push())
        {
            var titleSz = ImGui.GetFontSize();
            var titleDim = ImGui.CalcTextSize(title);
            DrawTitleWithCount(dl, new Vector2(pos.X + 12f * dScale, midY - titleDim.Y * 0.52f),
                titleSz, ImGui.ColorConvertFloat4ToU32(ColGold), title, count, 0.38f);
        }

        // Far-right sleek circular close button (✕)
        var closeR = MathF.Round(11f * dScale);
        var closeC = new Vector2(pos.X + availW - closeR, midY);
        if (DrawGlassIconButton(dl, "##drawerClose80", closeC, closeR * 2f, false, null, DrawCloseGlyph))
        {
            if (_drawingDrawer == OverlayDrawer.Jobs) CloseJobsDrawer();
            else _activeDrawer = OverlayDrawer.None;
        }

        // Optional right-aligned frosted action pill ("Atualizar") left of close circle
        if (!string.IsNullOrEmpty(actionLabel))
        {
            using (_fonts.MiedingerSmall.Push())
            {
                var actLabel = actionLabel.ToUpperInvariant();
                var actDim = ImGui.CalcTextSize(actLabel);
                var pillW = MathF.Round(actDim.X + 18f * dScale);
                var pillH = MathF.Round(20f * dScale);
                var pillMin = new Vector2(MathF.Round(closeC.X - closeR - 7f * dScale - pillW), MathF.Round(midY - pillH * 0.5f));
                ImGui.SetCursorScreenPos(pillMin);
                if (DrawFf80ActionButton("##drawerAct80", actLabel, new Vector2(pillW, pillH), primaryGold: false, dScale))
                {
                    onAction?.Invoke();
                }
            }
        }

        // Tapered champagne-gold underline + diamond + layout advance
        var lineY = pos.Y + h + 3f * dScale;
        var midX = pos.X + availW * 0.56f;
        dl.AddLine(new Vector2(pos.X, lineY), new Vector2(midX, lineY),
            ImGui.ColorConvertFloat4ToU32(new Vector4(ColGold.X, ColGold.Y, ColGold.Z, 0.68f)), 1.1f);
        dl.AddLine(new Vector2(midX, lineY), new Vector2(pos.X + availW, lineY),
            ImGui.ColorConvertFloat4ToU32(new Vector4(0.94f, 0.95f, 0.99f, 0.14f)), 1.0f);
        StageBackdropRenderer.DrawDiamondFilled(dl, new Vector2(pos.X + 2f, lineY), 2.0f * dScale, ImGui.ColorConvertFloat4ToU32(ColGold));

        ImGui.SetCursorScreenPos(new Vector2(pos.X, lineY + 5f * dScale));
        ImGui.Dummy(new Vector2(availW, 1f));
    }

    private static void DrawFf80Hairline(float dScale, float alpha = 0.20f)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var availW = ImGui.GetContentRegionAvail().X;
        var padY = MathF.Round(4f * dScale);
        var y = pos.Y + padY;
        dl.AddLine(new Vector2(pos.X, y), new Vector2(pos.X + availW, y),
            ImGui.ColorConvertFloat4ToU32(new Vector4(0.94f, 0.92f, 0.84f, alpha)), 1.0f);
        ImGui.Dummy(new Vector2(availW, padY * 2f + 1f));
    }

    private void DrawFf80SectionDivider(string title, float dScale)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var availW = ImGui.GetContentRegionAvail().X;
        var lineH = ImGui.GetTextLineHeight();
        var h = MathF.Round(lineH + 6f * dScale);
        var midY = pos.Y + h * 0.5f;

        // Section titles in Miedinger, like the HUD / slot labels.
        StageBackdropRenderer.DrawDiamondFilled(dl, new Vector2(pos.X + 3.5f * dScale, midY), 2.4f * dScale, ImGui.ColorConvertFloat4ToU32(ColGoldMuted));
        var txtX = pos.X + 11f * dScale;
        var titleStr = title.ToUpperInvariant();
        Vector2 ts;
        using (_fonts.MiedingerSmall.Push())
        {
            ts = ImGui.CalcTextSize(titleStr);
            dl.AddText(new Vector2(MathF.Round(txtX), MathF.Round(midY - ts.Y * 0.5f)), ImGui.ColorConvertFloat4ToU32(ColGoldMuted), titleStr);
        }

        var lineStartX = txtX + ts.X + 8f * dScale;
        if (lineStartX < pos.X + availW - 8f)
        {
            dl.AddLine(new Vector2(lineStartX, midY), new Vector2(pos.X + availW, midY),
                ImGui.ColorConvertFloat4ToU32(new Vector4(0.92f, 0.84f, 0.62f, 0.22f)), 1.0f);
        }

        ImGui.Dummy(new Vector2(availW, h));
    }

    /// <summary>Segmented tab / filter button: same frame as <see cref="DrawFf80ActionButton"/>, Miedinger uppercase label.</summary>
    private bool DrawFf80TabButton(string id, string label, Vector2 size, float dScale, bool highlighted)
        => DrawFf80MiedingerButton(id, label, size, false, dScale, highlighted);

    /// <summary><see cref="DrawFf80ActionButton"/> with a Miedinger uppercase label (drawer actions, tabs, filters).</summary>
    private bool DrawFf80MiedingerButton(string id, string label, Vector2 size, bool primaryGold, float dScale, bool highlighted = false)
    {
        using (_fonts.MiedingerSmall.Push())
            return DrawFf80ActionButton(id, label.ToUpperInvariant(), size, primaryGold, dScale, highlighted);
    }

    private static bool DrawFf80ActionButton(string id, string label, Vector2 size, bool primaryGold, float dScale, bool highlighted = false)
    {
        var pos = ImGui.GetCursorScreenPos();
        if (size.X < 0f) size.X = ImGui.GetContentRegionAvail().X + size.X + 1f;
        var max = pos + size;
        PadTarget(pos, max);
        var dl = ImGui.GetWindowDrawList();

        var clicked = ImGui.InvisibleButton(id, size);
        var hovered = ImGui.IsItemHovered();
        var active = ImGui.IsItemActive();

        // hover and selection ease in/out (tabs glide to gold instead of switching in one frame)
        var itemId = ImGuiP.GetItemID();
        var hv = UiAnim.Hover(itemId, hovered);
        var sel = primaryGold ? 1f : UiAnim.Approach(itemId ^ 0x7E1Bu, highlighted ? 1f : 0f, 0.15f);

        var plainBg = active ? new Vector4(0.22f, 0.20f, 0.16f, 0.64f) : UiAnim.Lerp(new Vector4(0.10f, 0.12f, 0.17f, 0.34f), new Vector4(0.18f, 0.21f, 0.28f, 0.52f), hv);
        var goldBg = primaryGold
            ? (active ? new Vector4(0.56f, 0.42f, 0.15f, 0.86f) : UiAnim.Lerp(new Vector4(0.38f, 0.28f, 0.10f, 0.62f), new Vector4(0.50f, 0.37f, 0.13f, 0.78f), hv))
            : UiAnim.Lerp(new Vector4(0.32f, 0.24f, 0.09f, 0.54f), new Vector4(0.42f, 0.32f, 0.12f, 0.72f), hv);
        var bg = UiAnim.Lerp(plainBg, goldBg, sel);

        var border = UiAnim.Lerp(UiAnim.Lerp(ColBorder, ColGlassHairlineGold, hv),
            new Vector4(ColGold.X, ColGold.Y, ColGold.Z, 0.62f + 0.30f * hv), sel);

        var fg = UiAnim.Lerp(UiAnim.Lerp(new Vector4(0.90f, 0.91f, 0.94f, 0.94f), ColIvory, hv), ColGold, sel);

        dl.AddRectFilled(pos, max, ImGui.ColorConvertFloat4ToU32(bg), 6f);
        dl.AddRect(pos, max, ImGui.ColorConvertFloat4ToU32(border), 6f, ImDrawFlags.None, primaryGold ? 1.0f + 0.3f * hv : 1.0f);

        var maxTextW = Math.Max(16f, size.X - 10f * dScale);
        var display = TruncateText(label, maxTextW);
        var ts = ImGui.CalcTextSize(display);
        var tp = new Vector2(pos.X + (size.X - ts.X) * 0.5f, pos.Y + (size.Y - ts.Y) * 0.5f);
        dl.AddText(tp, ImGui.ColorConvertFloat4ToU32(fg), display);
        if (display != label) ShowFullTextOnHover(tp, ts, label);

        return clicked;
    }

    private static float DrawFf80BadgePill(ImDrawListPtr dl, Vector2 rightTop, string text, Vector4 fg, Vector4 bg, Vector4 border, float dScale)
    {
        var ts = ImGui.CalcTextSize(text);
        var padX = MathF.Round(6f * dScale);
        var padY = MathF.Round(2f * dScale);
        var w = ts.X + padX * 2f;
        var h = ts.Y + padY * 2f;
        var bMax = new Vector2(rightTop.X, rightTop.Y + h);
        var bMin = new Vector2(rightTop.X - w, rightTop.Y);
        dl.AddRectFilled(bMin, bMax, ImGui.ColorConvertFloat4ToU32(bg), 5f);
        dl.AddRect(bMin, bMax, ImGui.ColorConvertFloat4ToU32(border), 5f, ImDrawFlags.None, 1.0f);
        dl.AddText(new Vector2(bMin.X + padX, bMin.Y + padY), ImGui.ColorConvertFloat4ToU32(fg), text);
        return w;
    }

    // ==================== DRAWER CONTENTS (JOBS / GEAR / BiS / STATS / STUDIO 3D) ====================

    private static string FormatEorzeanNameDay(byte month, byte day)
    {
        if (month == 0 || day == 0) return "—";
        string[] moons =
        [
            Loc.T("1ª Lua Astral"), Loc.T("1ª Lua Umbral"),
            Loc.T("2ª Lua Astral"), Loc.T("2ª Lua Umbral"),
            Loc.T("3ª Lua Astral"), Loc.T("3ª Lua Umbral"),
            Loc.T("4ª Lua Astral"), Loc.T("4ª Lua Umbral"),
            Loc.T("5ª Lua Astral"), Loc.T("5ª Lua Umbral"),
            Loc.T("6ª Lua Astral"), Loc.T("6ª Lua Umbral"),
        ];
        var mName = month <= moons.Length ? moons[month - 1] : Loc.T("Lua {0}", month);
        return Loc.T("{0}º Sol da {1}", day, mName);
    }

    // ==================== INLINE RADIAL SLOT MINI TOGGLES ====================

    /// <summary>
    /// Facewear (glasses) slot, a small glass square left of the head toggles. Facewear isn't an inventory item (it
    /// comes from the Facewear collection), so clicking opens the game's Facewear window instead of a swap list.
    /// </summary>
    private DateTime? _facewearRemoveCheckAt;

    private void DrawFacewearSlot(ImDrawListPtr dl, float rightX, float midY, GearsetInfo gearset, float uiScale)
    {
        // "remove" is a guess (the game has no command for it): tell the player if the facewear is still on
        if (_facewearRemoveCheckAt is { } at && DateTime.UtcNow >= at)
        {
            _facewearRemoveCheckAt = null;
            if (_gameData.GetLiveGlasses() is { Item1: > 0 })
                ShowToast(Loc.T("O jogo não deixou tirar o facewear por aqui. Tire pela janela de Facewear do jogo."));
        }
        var sz = MathF.Round(27f * uiScale);
        var pos = new Vector2(MathF.Round(rightX - sz), MathF.Round(midY - sz * 0.5f));
        var info = _gameData.GetGlassesInfo(gearset.GlassesId0);
        var canChange = gearset.IsEquipped && _inspect == null;

        ImGui.SetCursorScreenPos(pos);
        var clicked = ImGui.InvisibleButton("##facewearSlot", new Vector2(sz, sz));
        var hovered = ImGui.IsItemHovered();
        var max = pos + new Vector2(sz, sz);
        var rounding = MathF.Round(4f * uiScale);

        dl.AddRectFilled(pos, max, ImGui.ColorConvertFloat4ToU32(hovered
            ? new Vector4(0.76f, 0.84f, 0.94f, 0.34f) : new Vector4(0.72f, 0.80f, 0.90f, 0.20f)), rounding);
        var inset = MathF.Round(2.5f * uiScale);
        if (info is { } fw && _textureProvider.TryGetIcon(fw.IconId, false, true) is { } wrap)
            dl.AddImageRounded(wrap.Handle, pos + new Vector2(inset), max - new Vector2(inset), Vector2.Zero, Vector2.One,
                0xFFFFFFFF, MathF.Max(1f, rounding - 1f), ImDrawFlags.RoundCornersAll);
        else
            DrawGlassesGlyph(dl, pos + new Vector2(sz * 0.5f), sz, ImGui.ColorConvertFloat4ToU32(new Vector4(0.86f, 0.88f, 0.92f, hovered ? 0.9f : 0.45f)));
        dl.AddRect(pos, max, ImGui.ColorConvertFloat4ToU32(hovered ? ColGold : new Vector4(0.94f, 0.96f, 1.0f, 0.66f)),
            rounding, ImDrawFlags.None, (hovered ? 1.5f : 1.1f) * uiScale);

        if (hovered)
        {
            if (canChange) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            ImGui.BeginTooltip();
            ImGui.TextColored(ColGold, Loc.T("Facewear"));
            ImGui.TextUnformatted(info?.Name ?? Loc.T("Nenhum"));
            if (canChange)
                ImGui.TextColored(ColTextDim, Loc.T("Clique para trocar."));
            ImGui.EndTooltip();
        }
        if (clicked && canChange)
        {
            _facewearList = null;
            ImGui.OpenPopup("##FacewearPicker");
        }
        DrawFacewearPicker(pos, sz, gearset.GlassesId0, uiScale);
    }

    private List<(ushort Id, string Name, uint IconId)>? _facewearList;

    /// <summary>
    /// Facewear picker: grid of the unlocked facewear plus "remove", opened beside the slot inside the plugin window.
    /// Equips through /facewear (no game window); the stage reloads by itself when the worn facewear changes.
    /// </summary>
    private void DrawFacewearPicker(Vector2 slotPos, float slotSz, ushort currentId, float uiScale)
    {
        var s = Math.Clamp(uiScale * 0.68f, 0.96f, 1.08f);
        var cell = MathF.Round(44f * s);
        var gap = MathF.Round(6f * s);
        const int cols = 7;
        var pad = MathF.Round(10f * s);
        var w = cols * cell + (cols - 1) * gap + pad * 2f;
        var winMin = ImGui.GetWindowPos();
        var winMax = winMin + ImGui.GetWindowSize();
        var margin = MathF.Round(10f * s);
        var maxH = MathF.Max(200f * s, winMax.Y - winMin.Y - margin * 2f);
        var count = (_facewearList?.Count ?? 14) + 1;
        var rows = (count + cols - 1) / cols;
        var estH = MathF.Min(maxH, 70f * s + rows * (cell + gap) + pad * 2f);
        var x = Math.Clamp(slotPos.X, winMin.X + margin, winMax.X - w - margin);
        var y = Math.Clamp(slotPos.Y + slotSz + 8f * s, winMin.Y + margin, winMax.Y - estH - margin);
        ImGui.SetNextWindowPos(new Vector2(x, y), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new Vector2(w, 0f), ImGuiCond.Always);
        ImGui.SetNextWindowSizeConstraints(Vector2.Zero, new Vector2(w, maxH));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 10f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(pad, pad));
        ImGui.PushStyleColor(ImGuiCol.PopupBg, new Vector4(0.035f, 0.042f, 0.062f, 0.96f));
        ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(0.92f, 0.85f, 0.66f, 0.34f));
        if (!ImGui.BeginPopup("##FacewearPicker"))
        {
            ImGui.PopStyleColor(2);
            ImGui.PopStyleVar(2);
            return;
        }

        _facewearList ??= _gameData.GetUnlockedFacewear();
        var list = _facewearList;
        var dl = ImGui.GetWindowDrawList();

        // header: diamond + FACEWEAR, the worn one's name on the right
        var hp = ImGui.GetCursorScreenPos();
        using (_fonts.MiedingerSmall.Push())
        {
            var th = ImGui.GetTextLineHeight();
            StageBackdropRenderer.DrawDiamondFilled(dl, new Vector2(hp.X + 3.5f * s, hp.Y + th * 0.5f), 2.8f * s, ImGui.ColorConvertFloat4ToU32(ColGold));
            dl.AddText(new Vector2(MathF.Round(hp.X + 11f * s), MathF.Round(hp.Y)), ImGui.ColorConvertFloat4ToU32(ColGold), Loc.T("Facewear").ToUpperInvariant());
            ImGui.Dummy(new Vector2(1f, th + 4f * s));
        }
        var curName = _gameData.GetGlassesInfo(currentId)?.Name ?? Loc.T("Nenhum");
        ImGui.TextColored(ColTextDim, curName);
        var lp = ImGui.GetCursorScreenPos();
        var lw = ImGui.GetContentRegionAvail().X;
        dl.AddLine(new Vector2(lp.X, lp.Y + 3f * s), new Vector2(lp.X + lw * 0.6f, lp.Y + 3f * s), ImGui.ColorConvertFloat4ToU32(ColGold with { W = 0.45f }), 1f);
        dl.AddLine(new Vector2(lp.X + lw * 0.6f, lp.Y + 3f * s), new Vector2(lp.X + lw, lp.Y + 3f * s), ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0.10f)), 1f);
        ImGui.Dummy(new Vector2(1f, 8f * s));

        if (list.Count == 0)
            ImGui.TextColored(ColTextDim, Loc.T("Você ainda não desbloqueou nenhum facewear."));

        ushort? pick = null;
        var listH = MathF.Max(cell, estH - 70f * s - pad * 2f);
        if (ImGui.BeginChild("##FacewearGrid", new Vector2(0, MathF.Min(rows * (cell + gap), listH)), false))
        {
            var cdl = ImGui.GetWindowDrawList();
            for (var i = 0; i <= list.Count; i++)
            {
                if (i % cols != 0) ImGui.SameLine(0f, gap);
                var isNone = i == 0;
                var id = isNone ? (ushort)0 : list[i - 1].Id;
                var p = ImGui.GetCursorScreenPos();
                var clicked = ImGui.InvisibleButton($"##fw_{id}", new Vector2(cell, cell));
                var hov = ImGui.IsItemHovered();
                var cur = id == currentId;
                var max = p + new Vector2(cell, cell);
                var r = MathF.Round(6f * s);
                cdl.AddRectFilled(p, max, ImGui.ColorConvertFloat4ToU32(hov ? new Vector4(0.30f, 0.24f, 0.12f, 0.45f)
                    : cur ? new Vector4(0.10f, 0.12f, 0.18f, 0.80f) : new Vector4(0.08f, 0.10f, 0.15f, 0.55f)), r);
                if (isNone)
                {
                    var c = p + new Vector2(cell * 0.5f);
                    var col = ImGui.ColorConvertFloat4ToU32(new Vector4(0.86f, 0.88f, 0.92f, hov ? 0.95f : 0.55f));
                    DrawGlassesGlyph(cdl, c, cell * 0.9f, col);
                    cdl.AddLine(c + new Vector2(-cell * 0.26f, cell * 0.26f), c + new Vector2(cell * 0.26f, -cell * 0.26f), col, MathF.Max(1f, 1.4f * s));
                }
                else if (_textureProvider.TryGetIcon(list[i - 1].IconId, false, true) is { } wrap)
                {
                    var ins = MathF.Round(3f * s);
                    cdl.AddImageRounded(wrap.Handle, p + new Vector2(ins), max - new Vector2(ins), Vector2.Zero, Vector2.One, 0xFFFFFFFF, r - 2f, ImDrawFlags.RoundCornersAll);
                }
                cdl.AddRect(p, max, ImGui.ColorConvertFloat4ToU32(hov || cur ? ColGold : new Vector4(1f, 1f, 1f, 0.10f)), r, ImDrawFlags.None, (cur ? 1.6f : 1.1f) * s);
                if (hov)
                {
                    ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                    ImGui.SetTooltip(isNone ? Loc.T("Tirar o facewear") : list[i - 1].Name);
                }
                if (clicked && !cur) pick = id;
            }
        }
        ImGui.EndChild();

        if (pick is { } chosen)
        {
            if (!_gameData.EquipFacewear(chosen))
                ShowToast(Loc.T("Não foi possível trocar o facewear."));
            else if (chosen == 0)
                _facewearRemoveCheckAt = DateTime.UtcNow.AddSeconds(1.5);
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar(2);
    }

    /// <summary>Small pair of round lenses, for an empty facewear slot.</summary>
    private static void DrawGlassesGlyph(ImDrawListPtr dl, Vector2 c, float sz, uint col)
    {
        var r = sz * 0.15f;
        var dx = sz * 0.19f;
        var th = MathF.Max(1f, sz * 0.055f);
        dl.AddCircle(c + new Vector2(-dx, 0f), r, col, 16, th);
        dl.AddCircle(c + new Vector2(dx, 0f), r, col, 16, th);
        dl.AddLine(c + new Vector2(-dx + r, -r * 0.2f), c + new Vector2(dx - r, -r * 0.2f), col, th);
    }

    /// <summary>
    /// Every icon button of the window: a square frosted-glass button (the gear-slot mini toggle look) centred on
    /// <paramref name="center"/>, snapped to whole pixels. <paramref name="active"/> = gold (open / on).
    /// </summary>
    private static bool DrawGlassIconButton(ImDrawListPtr dl, string id, Vector2 center, float size, bool active,
        string? tooltip, Action<ImDrawListPtr, Vector2, float, uint> glyph)
    {
        size = MathF.Round(size);
        var pos = new Vector2(MathF.Round(center.X - size * 0.5f), MathF.Round(center.Y - size * 0.5f));
        var clicked = DrawSlotMiniToggle(dl, id, pos, size, active, tooltip ?? string.Empty, glyph);
        if (ImGui.IsItemHovered()) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        return clicked;
    }

    // Icon glyphs are drawn on the pixel grid: whole-pixel centre, whole-pixel sizes and 2 px strokes. Fractional
    // positions and 1.3–1.4 px strokes got spread over two pixel rows by anti-aliasing and looked low-res/blurry.

    /// <summary>Stroke width for a glyph in a button of <paramref name="sz"/> px: 2 px, 1 px on very small buttons.</summary>
    private static float GlyphStroke(float sz) => sz >= 18f ? 2f : 1f;

    /// <summary>Glyph centre snapped so a stroke of width <paramref name="t"/> lands on whole pixels.</summary>
    private static Vector2 SnapGlyphCenter(Vector2 c, float t)
        => t % 2f == 0f ? new Vector2(MathF.Round(c.X), MathF.Round(c.Y)) : new Vector2(MathF.Floor(c.X) + 0.5f, MathF.Floor(c.Y) + 0.5f);

    /// <summary>✕ glyph.</summary>
    private static void DrawCloseGlyph(ImDrawListPtr dl, Vector2 c, float sz, uint col)
    {
        var t = GlyphStroke(sz);
        c = SnapGlyphCenter(c, t);
        var h = MathF.Round(sz * 0.17f);
        dl.AddLine(c + new Vector2(-h, -h), c + new Vector2(h, h), col, t);
        dl.AddLine(c + new Vector2(h, -h), c + new Vector2(-h, h), col, t);
    }

    /// <summary>Cog glyph (Studio 3D).</summary>
    private static void DrawGearGlyph(ImDrawListPtr dl, Vector2 c, float sz, uint col)
    {
        var t = GlyphStroke(sz);
        c = SnapGlyphCenter(c, t);
        var r = MathF.Round(sz * 0.15f);
        dl.AddCircle(c, r, col, 32, t);
        var r0 = r + t * 0.5f;
        var r1 = MathF.Round(sz * 0.27f);
        for (var i = 0; i < 8; i++)
        {
            var a = i * (MathF.PI * 0.25f);
            var dir = new Vector2(MathF.Cos(a), MathF.Sin(a));
            dl.AddLine(c + dir * r0, c + dir * r1, col, t);
        }
    }

    /// <summary>Sun glyph (lighting & camera gallery).</summary>
    private static void DrawSunGlyph(ImDrawListPtr dl, Vector2 c, float sz, uint col)
    {
        var t = GlyphStroke(sz);
        c = SnapGlyphCenter(c, t);
        dl.AddCircleFilled(c, MathF.Round(sz * 0.11f), col, 32);
        var r0 = MathF.Round(sz * 0.18f);
        var r1 = MathF.Round(sz * 0.27f);
        for (var i = 0; i < 8; i++)
        {
            var ang = i * MathF.PI * 0.25f;
            var dir = new Vector2(MathF.Cos(ang), MathF.Sin(ang));
            dl.AddLine(c + dir * r0, c + dir * r1, col, t);
        }
    }

    /// <summary>Landscape glyph: frame, mountains and sun (background gallery).</summary>
    private static void DrawLandscapeGlyph(ImDrawListPtr dl, Vector2 c, float sz, uint col)
    {
        // busier than the other glyphs (frame + mountains + sun): thinner strokes or it reads as heavy
        var t = 1f;
        c = new Vector2(MathF.Round(c.X), MathF.Round(c.Y));
        var hw = MathF.Round(sz * 0.24f);
        var hh = MathF.Round(sz * 0.18f);
        var fMin = c - new Vector2(hw, hh);
        var fMax = c + new Vector2(hw, hh);
        // frame: 1 px rects stacked (AddRect puts 1 px strokes on pixel centres), so it stays sharp at 2 px
        for (var i = 0; i < t; i++)
            dl.AddRect(fMin + new Vector2(i), fMax - new Vector2(i), col, 2f, ImDrawFlags.None, 1f);
        var inset = t;
        var pts = new[]
        {
            new Vector2(fMin.X + inset, fMax.Y - inset), c + new Vector2(-MathF.Round(sz * 0.09f), -MathF.Round(sz * 0.03f)),
            c + new Vector2(0f, MathF.Round(sz * 0.06f)), c + new Vector2(MathF.Round(sz * 0.09f), -MathF.Round(sz * 0.06f)),
            new Vector2(fMax.X - inset, fMax.Y - inset),
        };
        dl.AddPolyline(ref pts[0], pts.Length, col, ImDrawFlags.None, 1.5f);
        dl.AddCircleFilled(c + new Vector2(MathF.Round(sz * 0.12f), -MathF.Round(sz * 0.08f)), MathF.Max(1.2f, sz * 0.04f), col, 16);
    }

    /// <summary>Curved "undo" arrow: ~260° arc with an arrow head at its start.</summary>
    private static void DrawUndoGlyph(ImDrawListPtr dl, Vector2 c, float sz, uint col)
    {
        var t = GlyphStroke(sz);
        c = SnapGlyphCenter(c, t);
        var ar = MathF.Round(sz * 0.24f);
        const float a0 = MathF.PI * 1.15f, a1 = MathF.PI * 2.6f;
        dl.PathArcTo(c, ar, a0, a1, 32);
        dl.PathStroke(col, ImDrawFlags.None, t);
        var tip = c + new Vector2(MathF.Cos(a0), MathF.Sin(a0)) * ar;
        var tangent = Vector2.Normalize(new Vector2(MathF.Sin(a0), -MathF.Cos(a0)));
        var normal = new Vector2(-tangent.Y, tangent.X);
        var head = MathF.Round(sz * 0.14f);
        dl.AddTriangleFilled(tip + tangent * head, tip - normal * head * 0.9f, tip + normal * head * 0.9f, col);
    }

    /// <summary>Rounded-rectangle path with fixed corner segments (smooth at any size), for PathFillConvex / PathStroke.</summary>
    private static void PathRoundedRect(ImDrawListPtr dl, Vector2 a, Vector2 b, float r)
    {
        const int seg = 10;
        r = MathF.Max(0f, MathF.Min(r, MathF.Min(b.X - a.X, b.Y - a.Y) * 0.5f));
        dl.PathArcTo(new Vector2(a.X + r, a.Y + r), r, MathF.PI, MathF.PI * 1.5f, seg);
        dl.PathArcTo(new Vector2(b.X - r, a.Y + r), r, MathF.PI * 1.5f, MathF.PI * 2f, seg);
        dl.PathArcTo(new Vector2(b.X - r, b.Y - r), r, 0f, MathF.PI * 0.5f, seg);
        dl.PathArcTo(new Vector2(a.X + r, b.Y - r), r, MathF.PI * 0.5f, MathF.PI, seg);
    }

    private static bool DrawSlotMiniToggle(
        ImDrawListPtr dl,
        string id,
        Vector2 pos,
        float sz,
        bool isActive,
        string tooltip,
        Action<ImDrawListPtr, Vector2, float, uint> drawGlyph)
    {
        ImGui.SetCursorScreenPos(pos);
        var clicked = ImGui.InvisibleButton(id, new Vector2(sz, sz));
        PadTarget(pos, pos + new Vector2(sz, sz));
        var hovered = ImGui.IsItemHovered();
        var itemId = ImGuiP.GetItemID();
        var hv = UiAnim.Hover(itemId, hovered);
        var on = UiAnim.Approach(itemId ^ 0x5A17u, isActive ? 1f : 0f, 0.15f);

        var fill = UiAnim.Lerp(
            UiAnim.Lerp(new Vector4(0.08f, 0.10f, 0.14f, 0.46f), new Vector4(0.24f, 0.28f, 0.36f, 0.64f), hv),
            UiAnim.Lerp(new Vector4(0.30f, 0.23f, 0.09f, 0.66f), new Vector4(0.42f, 0.32f, 0.12f, 0.82f), hv), on);
        var border = UiAnim.Lerp(UiAnim.Lerp(new Vector4(0.94f, 0.96f, 1.0f, 0.46f), ColGlassHairlineGold, hv), ColGold, on);
        var glyphCol = UiAnim.Lerp(UiAnim.Lerp(new Vector4(0.86f, 0.88f, 0.92f, 0.86f), ColIvory, hv), ColGold, on);

        // Drawn as explicit paths: 1 px border on pixel centres and corners with enough segments. AddRect with a
        // 1.3 px stroke and ImGui's automatic corner tessellation looked blurry with broken-looking corners.
        pos = new Vector2(MathF.Round(pos.X), MathF.Round(pos.Y));
        sz = MathF.Round(sz);
        var rounding = MathF.Round(sz * 0.24f);
        PathRoundedRect(dl, pos, pos + new Vector2(sz, sz), rounding);
        dl.PathFillConvex(ImGui.ColorConvertFloat4ToU32(fill));
        PathRoundedRect(dl, pos + new Vector2(0.5f), pos + new Vector2(sz - 0.5f), rounding - 0.5f);
        dl.PathStroke(ImGui.ColorConvertFloat4ToU32(border), ImDrawFlags.Closed, 1f);
        var emph = MathF.Max(hv, on);
        if (emph > 0.01f)
        {
            // emphasis: a faint second ring just inside instead of a thicker (blurry) stroke
            PathRoundedRect(dl, pos + new Vector2(1.5f), pos + new Vector2(sz - 1.5f), MathF.Max(0f, rounding - 1.5f));
            dl.PathStroke(ImGui.ColorConvertFloat4ToU32(border with { W = border.W * 0.35f * emph }), ImDrawFlags.Closed, 1f);
        }

        drawGlyph(dl, pos + new Vector2(sz * 0.5f, sz * 0.5f), sz, ImGui.ColorConvertFloat4ToU32(glyphCol));

        if (hovered && !string.IsNullOrEmpty(tooltip))
            ImGui.SetTooltip(tooltip);

        return clicked;
    }

    private static void DrawSwordToggleGlyph(ImDrawListPtr dl, Vector2 c, float sz, uint col, bool hidden = false)
    {
        var r = sz * 0.28f;
        var t = MathF.Max(1.3f, sz * 0.085f);
        if (!hidden)
        {
            // Diagonal blade bottom-left to top-right
            dl.AddLine(c + new Vector2(-r, r), c + new Vector2(r, -r), col, t);
            // Crossguard
            dl.AddLine(c + new Vector2(-r * 0.72f, r * 0.05f), c + new Vector2(-r * 0.05f, r * 0.72f), col, t);
            return;
        }

        // Hidden state: upright dimmed sword with a crisp diagonal slash + subtle cutout so it reads unmistakably as "hidden".
        var vCol = ImGui.ColorConvertU32ToFloat4(col);
        var dimCol = ImGui.ColorConvertFloat4ToU32(vCol with { W = vCol.W * 0.45f });
        var vR = sz * 0.29f;
        // Upright blade + horizontal crossguard
        dl.AddLine(c + new Vector2(0f, vR), c + new Vector2(0f, -vR), dimCol, t);
        dl.AddLine(c + new Vector2(-vR * 0.62f, vR * 0.42f), c + new Vector2(vR * 0.62f, vR * 0.42f), dimCol, t);
        // Dark cutout behind the slash so the slash separates cleanly from the sword
        var sR = sz * 0.30f;
        dl.AddLine(c + new Vector2(-sR, -sR), c + new Vector2(sR, sR), ImGui.ColorConvertFloat4ToU32(new Vector4(0.05f, 0.06f, 0.09f, 0.90f)), t * 2.1f);
        dl.AddLine(c + new Vector2(-sR, -sR), c + new Vector2(sR, sR), col, t * 1.1f);
    }

    /// <summary>Floppy-disk "save" glyph.</summary>
    private static void DrawSaveGlyph(ImDrawListPtr dl, Vector2 c, float sz, uint col)
    {
        var r = sz * 0.27f;
        var t = MathF.Max(1.2f, sz * 0.075f);
        var tl = c - new Vector2(r, r);
        var br = c + new Vector2(r, r);
        // body with a clipped top-right corner
        var cut = r * 0.45f;
        Vector2[] body = [tl, new(br.X - cut, tl.Y), new(br.X, tl.Y + cut), br, new(tl.X, br.Y)];
        for (var i = 0; i < body.Length; i++) dl.AddLine(body[i], body[(i + 1) % body.Length], col, t);
        // shutter (top) and label (bottom)
        dl.AddRectFilled(new Vector2(c.X - r * 0.50f, tl.Y + t * 0.5f), new Vector2(c.X + r * 0.30f, tl.Y + r * 0.62f), col);
        dl.AddRect(new Vector2(c.X - r * 0.58f, c.Y + r * 0.18f), new Vector2(c.X + r * 0.58f, br.Y - t * 0.5f), col, 1f, ImDrawFlags.None, t * 0.85f);
    }

    private static void DrawHelmToggleGlyph(ImDrawListPtr dl, Vector2 c, float sz, uint col, bool hidden)
    {
        var r = sz * 0.24f;
        var t = MathF.Max(1.2f, sz * 0.075f);
        dl.AddCircle(c, r, col, 14, t);
        dl.AddLine(c + new Vector2(-r * 0.55f, r * 0.1f), c + new Vector2(r * 0.55f, r * 0.1f), col, t);
        if (hidden)
            dl.AddLine(c + new Vector2(-r * 1.15f, -r * 1.15f), c + new Vector2(r * 1.15f, r * 1.15f), col, t * 1.15f);
    }

    private static void DrawVisorToggleGlyph(ImDrawListPtr dl, Vector2 c, float sz, uint col, bool toggled)
    {
        var w = sz * 0.28f;
        var h = sz * 0.16f;
        var t = MathF.Max(1.2f, sz * 0.075f);
        dl.AddRect(c - new Vector2(w, h), c + new Vector2(w, h), col, 2.5f, ImDrawFlags.None, t);
        var eyeY = toggled ? c.Y : c.Y - h * 0.2f;
        dl.AddLine(new Vector2(c.X - w * 0.55f, eyeY), new Vector2(c.X + w * 0.55f, eyeY), col, t);
    }

    private static void DrawFf80BusyBanner(string text, float dScale)
    {
        var dl = ImGui.GetWindowDrawList();
        var availW = ImGui.GetContentRegionAvail().X;
        var pos = ImGui.GetCursorScreenPos();
        var h = MathF.Round(ImGui.GetTextLineHeight() + 10f * dScale);
        dl.AddRectFilled(pos, pos + new Vector2(availW, h), ImGui.ColorConvertFloat4ToU32(ColBgCardSelected), 6f);
        dl.AddRect(pos, pos + new Vector2(availW, h), ImGui.ColorConvertFloat4ToU32(ColGold), 6f);
        dl.AddText(pos + new Vector2(10f * dScale, 5f * dScale), ImGui.ColorConvertFloat4ToU32(ColGold), text);
        ImGui.Dummy(new Vector2(availW, h + 2f));
    }

    private uint _lastClassJobId;
    private int _unsavedGearsetSlots;
    private long _lastLiveGearSignature;

    private static unsafe uint GetCurrentClassJobFast()
    {
        var ps = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState.Instance();
        return ps != null ? ps->CurrentClassJobId : 0u;
    }

    private static unsafe int GetActiveGearsetIndexFast()
    {
        var mod = FFXIVClientStructs.FFXIV.Client.UI.Misc.RaptureGearsetModule.Instance();
        return mod != null ? mod->CurrentGearsetIndex : -1;
    }

    /// <param name="ellipsis">Use "..." for game fonts without the "…" glyph (Miedinger).</param>
    private static string TruncateText(string text, float maxWidth, string ellipsis = "…")
    {
        if (ImGui.CalcTextSize(text).X <= maxWidth) return text;
        for (var len = text.Length - 1; len > 1; len--)
        {
            var candidate = text[..len].TrimEnd() + ellipsis;
            if (ImGui.CalcTextSize(candidate).X <= maxWidth)
                return candidate;
        }
        return ellipsis;
    }

    // Any text cut to fit (TruncateText) shows in full when hovered: use these instead of drawing a truncated string.

    /// <summary>DrawList text cut to <paramref name="maxWidth"/>; hovering it shows the whole text when it was cut.</summary>
    private static void AddTextFit(ImDrawListPtr dl, Vector2 pos, uint col, string text, float maxWidth, string ellipsis = "…")
    {
        var shown = TruncateText(text, maxWidth, ellipsis);
        dl.AddText(pos, col, shown);
        if (shown != text) ShowFullTextOnHover(pos, ImGui.CalcTextSize(shown), text);
    }

    /// <summary>ImGui.TextColored cut to <paramref name="maxWidth"/>; hovering it shows the whole text when it was cut.</summary>
    private static void TextColoredFit(Vector4 col, string text, float maxWidth, string ellipsis = "…")
    {
        var shown = TruncateText(text, maxWidth, ellipsis);
        ImGui.TextColored(col, shown);
        if (shown != text && ImGui.IsItemHovered()) ImGui.SetTooltip(text);
    }

    /// <summary>Tooltip with <paramref name="full"/> when the mouse is over a cut text drawn at pos/size.</summary>
    private static void ShowFullTextOnHover(Vector2 pos, Vector2 size, string full)
    {
        if (ImGui.IsMouseHoveringRect(pos, pos + size) && ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows | ImGuiHoveredFlags.AllowWhenBlockedByActiveItem))
            ImGui.SetTooltip(full);
    }

    // The stage images drawn this frame (background + character render), for the blur behind full-screen panels.
    private readonly List<(ImTextureID Tex, Vector2 Min, Vector2 Max, Vector2 Uv0, Vector2 Uv1)> _stageLayers = new();

    /// <summary>
    /// Blurs the stage behind a panel: the stage images drawn again at two rings of small offsets, tap k at alpha
    /// 1/(k+1) over the sharp one, which leaves an even average of all the taps (a cheap box-ish blur on the GPU).
    /// </summary>
    private void DrawStageBlur(ImDrawListPtr dl, Vector2 winMin, Vector2 winMax, float radius)
    {
        if (_stageLayers.Count == 0 || radius < 1f) return;
        var taps = new List<Vector2>();
        foreach (var (r, n) in new[] { (radius * 0.5f, 8), (radius, 8) })
            for (var i = 0; i < n; i++)
            {
                var a = (i + (r < radius ? 0.5f : 0f)) * MathF.Tau / n;
                taps.Add(new Vector2(MathF.Cos(a), MathF.Sin(a)) * r);
            }
        dl.PushClipRect(winMin, winMax, true);
        for (var k = 0; k < taps.Count; k++)
        {
            var alpha = 1f / (k + 2); // base image = tap 0 (alpha 1), already drawn
            var col = ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, alpha));
            foreach (var (tex, lMin, lMax, uv0, uv1) in _stageLayers)
                StageBackdropRenderer.AddImageShaped(dl, tex, lMin + taps[k], lMax + taps[k], uv0, uv1, col,
                    StageBackdropRenderer.WindowCornerRadius);
        }
        dl.PopClipRect();
    }

    private static void DrawCenteredMessage(ImDrawListPtr dl, Vector2 min, Vector2 size, string text)
    {
        var ts = StageBackdropRenderer.CalcScaledTextSize(text, 15f);
        var boxMin = min + (size - ts) * 0.5f - new Vector2(18, 12);
        var boxMax = min + (size + ts) * 0.5f + new Vector2(18, 12);
        dl.AddRectFilled(boxMin, boxMax, ImGui.ColorConvertFloat4ToU32(new Vector4(0.04f, 0.05f, 0.08f, 0.84f)), 8f);
        dl.AddRect(boxMin, boxMax, ImGui.ColorConvertFloat4ToU32(ColGoldMuted), 8f);
        StageBackdropRenderer.AddScaledTextShadow(dl, min + (size - ts) * 0.5f, 15f, ImGui.ColorConvertFloat4ToU32(ColGold), text);
    }

    public void OnLogout()
    {
        ReleasePadButtons();
        SetPadBlocking(false);
        _padMode = false;

        if (_tryOnMode)
        {
            if (_tryOnSceneStash is { } stash)
            {
                _stageRenderer.SetTryOnStanding(false);
                _stageRenderer.PrepareScene(stash);
            }
            _tryOnMode = false;
            _tryOnSceneStash = null;
            _tryOnReturnInspect = null;
            _pendingTryOnLook = null;
            _wardrobePickerSlot = -1;
            _wardrobeDyeSlot = -1;
        }
        if (_inspect != null)
        {
            _inspect = null;
            _showcasePreviewingSelf = false;
            _stageRenderer.ClearInspectShowcase();
            _stageRenderer.RestoreGameInspectBackground();
            CloseGameInspectWindow?.Invoke();
        }

        _activeDrawer = OverlayDrawer.None;
        _jobsOpen = false;
        _classOverviewOpen = false;
        _previewingPlateNumber = 0;
        _platesFocus = 0;
        _autoPlateLoadTried = false;
        _reopenAfterGamePrompt = false;
        _tourStep = -1;
        _tourSpot = null;

        _gearsets.Clear();
        _shownGearset = null;
        _selectedGearsetId = -1;
        _lastClassJobId = 0;
        _lastEquippedGearsetId = -1;
        _lastLiveGearSignature = 0;
        _unsavedGearsetSlots = 0;
        _currentStats = null;
        _currentProfile = null;
        _tribeReputations.Clear();
        _facewearList = null;
        _cleanup = null;
        _jobsOverview = null;
        _careSlots = null;
        _gearUpgrades = null;
        _gearUpgradesSource = null;
        _unequippedSoul = null;
        _undoStack.Clear();
        _undoCurrent = null;
        _undoCurrentKey = null;
        _showcaseAppliedFor = null;
        _showcaseLastUploadUtc = null;
        _showcaseStatus = null;
        _wasHoldingFrame = false;
        _heldFade = 0f;
    }

    public void Dispose()
    {
        static void TryDispose(Action action) { try { action(); } catch { /* best effort on unload */ } }

        TryDispose(() => Showcase?.Dispose());
        TryDispose(() => _frameEffects?.Dispose());
        TryDispose(ReleasePadButtons);
        TryDispose(() => SetPadBlocking(false));
        TryDispose(() => _gearActions.OnActionCompleted -= OnGearActionCompleted);
        TryDispose(_onlineSources.Dispose);
        TryDispose(_marketPrices.Dispose);
        TryDispose(_fxaa.Dispose);
        TryDispose(_iconCutouts.Dispose);
        // Unloaded (plugin reload / game exit) while in Try On: its standing pose, framing and anything picked there
        // are temporary. Put the job's scene captured on entering back into the config first; otherwise the stage
        // saves the Try On scene over it when it shuts down.
        TryDispose(() =>
        {
            if (_tryOnMode && _tryOnSceneStash is { } stash)
            {
                _stageRenderer.SetTryOnStanding(false);
                _stageRenderer.PrepareScene(stash);
                _stageRenderer.SkipShutdownSave();
            }
        });
        TryDispose(_stageRenderer.Dispose);
        TryDispose(_backdropRenderer.Dispose);
    }
}
