using Gearlight.Localization;
using System.Numerics;
using Gearlight.Services;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using FFXIVClientStructs.FFXIV.Client.System.Memory;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;

namespace Gearlight.Rendering;

public sealed unsafe class CharacterStageRenderer : IDisposable
{
    private readonly IClientState _clientState;
    private readonly IObjectTable _objectTable;
    private readonly ICondition _condition;
    private readonly IPluginLog _log;
    private readonly GameDataService _gameData;
    private readonly ProceduralBackgroundTexture _bgTexture;
    private readonly ModIntegrationService _modIntegration;
    private readonly CustomPoseService _customPose;
    private readonly Configuration _config;
    private readonly CharaViewSupersampler _supersampler;

    private CharaViewPortrait* _charaView;
    private CharaViewCharacterData* _ownedCharData;
    private bool _isSetup;
    private bool _stylePending;
    private bool _modsSynced;
    private int _postModReapplyTicks;
    /// <summary>
    /// False from Setup until the stage finished restoring its look (camera calibrated, paused frame re-reached, post-mod
    /// reapply done). While false the live camera / animation time are in flux and must not be saved over the job's.
    /// </summary>
    private bool _sceneSettled;
    /// <summary>Stage look fully restored (240 frames at most, so it never stays "loading" forever).</summary>
    public bool SceneSettled => (_sceneSettled || _ticksSinceSetup > 240) && _restoreEmoteRemaining <= 0f && _pausedEmotePropWarmupTicks == 0;
    private int _emotePropRestartTicks;
    // Paused banner emote (e.g. Drink Tea, Paint It): let the emote tick unpaused briefly after SetPose so the game
    // spawns its hand prop (WeaponSlot 2) before SetPoseTimed + ToggleAnimationPlayback(true) freezes it.
    private int _pausedEmotePropWarmupTicks;
    private int _pausedEmotePropWarmupGuard;
    // Live paused-frame restore hold: SetPose / ToggleDrawWeapon / SetItemSlotData (e.g. leaving Try On) can reset
    // CharaViewPortrait's timeline to 0 one or more frames later; re-enforce the exact paused time until it settles.
    private float _pendingRestorePoseTime;
    private int _pendingRestorePoseTicks;

    private bool NeedsPausedEmotePropWarmup =>
        !InspectMode && !_tryOnStanding && _isPaused && !_customPose.HasActivePose
        && _activeEmoteTimelineId != 0 && _emoteBannerPose != 0;

    private void ArmPausedEmotePropWarmup()
    {
        _pausedEmotePropWarmupTicks = 12;
        _pausedEmotePropWarmupGuard = 45;
        _pauseStableFrames = 0;
    }
    private WeaponModelId _savedMainHand;
    private WeaponModelId _savedOffHand;
    private int _loadedSettleFrames;
    private int _ticksSinceSetup;
    private bool _loggedDiag;
    private bool _disposed;
    private uint _activeSlotIndex;

    private int? _previewingGearsetId;
    private uint _activeClassJobId;
    private ushort _activePoseId;
    private ushort _activeEmoteTimelineId;
    private float _currentAnimTime;
    private bool _isPaused;
    private int _pauseSyncCooldown;
    private float _hibernatedSeconds;
    private bool _wasWindowOpen;

    // Scene persistence (survives plugin reloads / game restarts): see SaveSceneSnapshot / StageSceneSnapshot.
    private StageSceneSnapshot? _userCamera;  // null = camera preset; set as soon as the user orbits/pans/zooms
    private float _emoteElapsed;              // seconds the body emote has played (to re-reach a paused frame)
    private float _restoreEmoteRemaining;
    private int _customizePlusSyncTicks;
    private uint _backgroundJobId;
    private (StageTheme, ushort, bool, ushort, ushort, uint, uint, string, int, int, int)? _backgroundJobKey;
    private int _backgroundSaveCountdown;
    private uint _stageJobId; // job whose stage state is currently loaded into the fields below     // > 0 while replaying an emote up to its saved paused frame
    private const float HibernateTimeoutSeconds = 15f * 60f;
    private bool _weaponDrawn;
    private bool _weaponHidden;
    private bool _inspectWeaponDrawn;
    private bool _inspectWeaponHidden;
    private bool _inspectHelmHidden;
    private bool _inspectVisorClosed;
    private byte _expressionId;
    private ushort _facialTimelineId;
    private int _facialSlot = -1;
    private int _facialReplayCooldown;
    private ulong _lastLocalSignature;
    private DateTime _lastModReloadUtc = DateTime.UtcNow; // changes before the plugin started don't count
    private int _glamourerPollTicks;
    private int _lastGlamourerHash;

    // True 360° unclamped upright spherical orbit camera state (strictly level horizon, zero roll!)
    private bool _cameraCalibrated;
    private Vector3 _baseOrigin = Vector3.Zero;
    private float _charHeight = 1.45f;
    private float _orbitYaw = 0.22f;
    private float _frontYaw; // yaw at which the camera looks at the character's face (presets are relative to it)
    private float _orbitPitch = 0.02f;
    // Auto turntable: pauses for a few seconds after the user drags the camera; turning it off returns to the home angle.
    private bool _turntableOn;
    private float _turntableHomeYaw;
    private DateTime _lastManualOrbitUtc = DateTime.MinValue;
    private float _orbitDistance = 1.45f;
    private float _cameraZoom = 96f; // 0 = farthest, 200 = closest (FFXIV native CharaViewPortrait zoom!)
    private float _panX;
    private float _panY;
    private float _stageAspect = 0.95f;
    private bool _hasStageAspect;

    // Width/height of the centered hero column on wide windows. Vanilla CharaView renders 0.6; the supersampler builds
    // its targets at this aspect (and the camera matches it), so a wider column shows more around the character
    // (weapons, zoom) without stretching. 0.76 cut wide weapons off; 1.0 = square.
    public const float HeroColumnAspect = 1.0f;
    /// <summary>Column width the gear arcs are laid out around (kept at the original size so the layout doesn't spread).</summary>
    public const float GearLayoutAspect = 0.76f;

    /// <summary>
    /// The stage is only building its model (no error or waiting reason): the window shows nothing then instead of a
    /// "Loading 3D model" line — the background and HUD are already up and the character just appears.
    /// </summary>
    public bool IsLoadingModel => _charaView != null && _isSetup && (_stylePending || _charaView->State < 6 || !_cameraCalibrated);

    public bool IsReady
    {
        get
        {
            if (!_isSetup || _charaView == null || _charaView->State != 6)
                return false;
            if (_charaView->CharacterLoaded || _charaView->CharaViewPortraitCharacterLoaded)
                return true;
            // Some active-job setups reach State == 6 with Character+DrawObject already spawned before CharacterLoaded flips
            var ch = _charaView->GetCharacter();
            return ch != null && ch->GameObject.DrawObject != null && _ticksSinceSetup >= 8;
        }
    }
    public bool IsLoading => _isSetup && _charaView != null && !IsReady;
    public string StatusText { get; private set; } = Loc.T("Inicializando palco 3D...");
    public uint ActiveClassJobId => _activeClassJobId;
    public ushort ActivePoseId => _activePoseId;
    public ushort ActiveEmoteTimelineId => _activeEmoteTimelineId;
    public string? ActiveCustomPosePath => _customPose.ActivePose?.FilePath;
    public string? ActiveCustomPoseName => _customPose.ActivePose?.Name;
    public float CurrentAnimTime => _currentAnimTime;
    public bool IsPaused => _isPaused;

    // ---------- gaze (head / eye direction, as in the game's portrait editor) ----------
    private int _gazeMode;            // 0 natural, 1 camera, 2 manual
    private Vector2 _gazeManual;      // manual direction, -1..1 on both axes (x = right, y = up)
    private bool _gazeHead = true;
    private int _gazeTicks;
    public int GazeMode => _gazeMode;
    public Vector2 GazeManual => _gazeManual;
    public bool GazeHead => _gazeHead;

    /// <summary>Sets where the character looks; applied right away and kept (poses / emotes reset it).</summary>
    public void SetGaze(int mode, Vector2 manual, bool head)
    {
        _gazeMode = Math.Clamp(mode, 0, 2);
        _gazeManual = Vector2.Clamp(manual, new Vector2(-1f), new Vector2(1f));
        _gazeHead = head;
        _gazeTicks = 0;
        ApplyGaze(force: true);
    }

    /// <summary>Gaze direction for the current mode (camera: the orbit angles relative to the character's front).</summary>
    private Vector2 CurrentGazeDirection()
    {
        // the game's X axis is mirrored from the screen (pad right = look to the screen's right)
        if (_gazeMode == 2) return new Vector2(-_gazeManual.X, _gazeManual.Y);
        var yaw = WrapAngle(_orbitYaw - _frontYaw);
        // the game's eye/head X axis runs opposite to our orbit yaw (tested: looking at the camera was mirrored)
        return new Vector2(Math.Clamp(-yaw, -1f, 1f), Math.Clamp(_orbitPitch, -1f, 1f));
    }

    private void ApplyGaze(bool force = false)
    {
        if (_charaView == null || !IsReady || (InspectMode && !_inspectShowcaseActive)) return;
        // every frame: the animation drives the head each frame and would win over a value set only now and then
        _gazeTicks++;
        if (_gazeMode == 0)
        {
            if (!force) return;
            _charaView->ResetEyeDirection();
            _charaView->ResetHeadDirection();
            return;
        }
        var d = CurrentGazeDirection();
        _charaView->SetEyeDirection(d.X, d.Y);
        if (_gazeHead) _charaView->SetHeadDirection(d.X, d.Y);
        else _charaView->ResetHeadDirection();
        if (force) _log.Information($"[Gearlight] Olhar: modo={_gazeMode}, dir=({d.X:F2}, {d.Y:F2}), cabeça={_gazeHead}.");
    }
    public bool WeaponDrawn => InspectMode ? _inspectWeaponDrawn : _weaponDrawn;
    public bool WeaponHidden => InspectMode ? _inspectWeaponHidden : _weaponHidden;
    // without Gearlight's own toggle the headgear / visor follows the gearset / Glamourer: report what the stage was built with
    public bool EffectiveHeadgearHidden => InspectMode ? _inspectHelmHidden
        : _config.UseHeadgearOverride ? _config.HideHeadgearOverride : _builtHeadgearHidden;
    private bool _builtHeadgearHidden;
    private bool _builtVisorClosed;
    public bool EffectiveVisorClosed => InspectMode ? _inspectVisorClosed : (_config.CloseVisorOverride || _builtVisorClosed);
    public int? PreviewingGearsetId => _previewingGearsetId;

    /// <summary>True while a CharaView scene exists (also while hibernating with the window closed).</summary>
    public bool IsSceneAlive => _isSetup && _charaView != null;
    public bool ExpectsSplitHeroColumn => _config.WidescreenStage && _stageAspect > HeroColumnAspect + 0.05f;
    public float LayoutHeroAspect => ExpectsSplitHeroColumn ? Math.Min(_stageAspect, HeroColumnAspect) : _stageAspect;
    public bool UsesSplitHeroColumn => ExpectsSplitHeroColumn && _bgTexture.HasSplitHeroBackground;
    public float ActiveHeroAspect => LayoutHeroAspect;
    public IDalamudTextureWrap? FullBackgroundWrap => _bgTexture.FullBackgroundWrap;
    /// <summary>A new background is being built (off-thread) and not shown yet.</summary>
    public bool BackgroundBuilding => _bgTexture.IsBuilding;

    public CharacterStageRenderer(
        IClientState clientState,
        IObjectTable objectTable,
        ICondition condition,
        IPluginLog log,
        GameDataService gameData,
        ProceduralBackgroundTexture bgTexture,
        ModIntegrationService modIntegration,
        CustomPoseService customPose,
        Configuration config)
    {
        _clientState = clientState;
        _objectTable = objectTable;
        _condition = condition;
        _log = log;
        _gameData = gameData;
        _bgTexture = bgTexture;
        _modIntegration = modIntegration;
        _customPose = customPose;
        _config = config;
        _supersampler = new CharaViewSupersampler(log);

        _weaponDrawn = config.AutoDrawWeapon;
        _isPaused = config.PauseAnimation;
        _expressionId = config.SelectedExpressionId;
        _facialTimelineId = config.SelectedFacialEmoteTimelineId;
        if (config.SavedScene is { } scene)
        {
            if (scene.OrbitDistanceRatio > 0f) _userCamera = scene;
            _currentAnimTime = scene.PoseTime;
            _emoteElapsed = scene.EmoteElapsed;
        }
    }

    public bool IsSafeToRender()
    {
        if (!_clientState.IsLoggedIn || _objectTable.LocalPlayer == null)
        {
            StatusText = Loc.T("Entre com um personagem para visualizar a Armaria 3D.");
            return false;
        }

        if (_condition[ConditionFlag.BetweenAreas]
            || _condition[ConditionFlag.BetweenAreas51]
            || _condition[ConditionFlag.WatchingCutscene]
            || _condition[ConditionFlag.WatchingCutscene78]
            || _condition[ConditionFlag.OccupiedInCutSceneEvent])
        {
            StatusText = Loc.T("Palco 3D pausado durante transição ou cutscene.");
            return false;
        }

        var bannerParty = AgentBannerParty.Instance();
        if (bannerParty != null && bannerParty->IsAddonShown())
        {
            StatusText = Loc.T("Palco 3D pausado durante retratos de grupo.");
            return false;
        }

        // If using Slot 3 (DyePreview), pause safely when the vanilla Dye Preview addon is open
        if (_config.CharaViewSlotId == 3)
        {
            var colorant = AgentColorant.Instance();
            if (colorant != null && colorant->IsAddonShown())
            {
                StatusText = Loc.T("Palco 3D pausado enquanto a janela de Tintura está aberta.");
                return false;
            }
        }

        return true;
    }

    private uint ResolveSafeSlotIndex()
    {
        // Allowed safe slots: 2 (TryOn), 3 (DyePreview — default, native Penumbra mods, never hits 'C'!), 4 (Portrait), 5-7 (BannerParty).
        // Slot 0 (Character 'C') and Slot 1 (Examine) are forbidden so pressing C or examining never collides!
        return Math.Clamp(_config.CharaViewSlotId, 2u, 7u);
    }

    public void Update(bool windowOpen, float deltaTime)
    {
        if (_disposed) return;
        _bgTexture.TickDeferredReleases();
        TickInspectBgReleases();
        if (!windowOpen) _framesRenderedSinceOpen = 0;

        var safe = IsSafeToRender();
        var safeToRender = windowOpen && safe;

        // Native N× supersampling: swap the CharaView render targets only while our stage is visible.
        _supersampler.Update(_config.CharaViewSupersampleScale, safeToRender && _hasStageAspect, ExpectsSplitHeroColumn ? HeroColumnAspect : CharaViewSupersampler.BaseAspect);
        // The render targets were swapped (supersampling switched on/off or rebuilt, e.g. reopening right after closing,
        // when the old set was still waiting to be freed): the new ones start empty (black) -> wait for fresh frames.
        var ssState = (_supersampler.IsActive, _supersampler.ActiveScale);
        if (ssState != _lastSupersampleState)
        {
            _lastSupersampleState = ssState;
            _framesRenderedSinceOpen = 0;
        }

        if (!safe)
        {
            // Cutscenes, zone transitions, group portraits, vanilla Dye window (slot 3): always release cleanly.
            if (_isSetup) ReleaseView();
            _hibernatedSeconds = 0f;
            return;
        }

        if (!windowOpen)
        {
            if (_wasWindowOpen)
            {
                _wasWindowOpen = false;
                if (_isSetup) SaveSceneSnapshot();
            }
            if (_customPose.HasLiveSource || _posePropHidden)
            {
                _customPose.SetLiveSource(null);
                SetPosePropHidden(false);
                _liveWeight = 0f;
            }

            // Hibernate instead of destroying: closing the window keeps the exact scene (paused emote frame, pose,
            // facial expression, camera) so reopening shows it unchanged. Released only after a long idle period.
            if (_isSetup)
            {
                _hibernatedSeconds += Math.Max(0f, deltaTime);
                if (_hibernatedSeconds >= HibernateTimeoutSeconds)
                {
                    _log.Information("[Gearlight] Palco 3D hibernado por muito tempo; liberando o CharaView.");
                    ReleaseView();
                    _hibernatedSeconds = 0f;
                }
            }
            return;
        }

        _hibernatedSeconds = 0f;
        _wasWindowOpen = true;

        try
        {
            // If preferred slot became occupied by vanilla Character/TryOn window, switch slot cleanly
            var desiredSlot = ResolveSafeSlotIndex();
            if (_isSetup && desiredSlot != _activeSlotIndex)
            {
                LoadLocalPlayerInternal();
            }

            // A Penumbra mod changed / the player was redrawn: rebuild the live character (0.6 s after the last change,
            // so toggling several mods only reloads once)
            if (_objectTable.LocalPlayer is { } lp) _modIntegration.LocalPlayerAddress = lp.Address;
            // Glamourer face / hair changed by hand: poll its live state about once a second
            if (_isSetup && _previewingGearsetId == null && !InspectMode && ++_glamourerPollTicks >= 60)
            {
                _glamourerPollTicks = 0;
                var gh = _modIntegration.LiveGlamourerCustomizeHash();
                if (gh != 0 && _lastGlamourerHash != 0 && gh != _lastGlamourerHash)
                    _modIntegration.MarkAppearanceChanged();
                if (gh != 0) _lastGlamourerHash = gh;
            }
            var modsChanged = _modIntegration.PenumbraChangedUtc;
            if (_isSetup && _previewingGearsetId == null && !InspectMode && modsChanged > _lastModReloadUtc
                && modsChanged <= _lastLiveLoadUtc)
            {
                // the change happened before the last live rebuild started (a job change rebuilds right away and
                // Glamourer reacts to the same change): that rebuild already read it, don't load a second time
                _lastModReloadUtc = modsChanged;
            }
            else if (_isSetup && _previewingGearsetId == null && !InspectMode && modsChanged > _lastModReloadUtc
                && DateTime.UtcNow - modsChanged > TimeSpan.FromSeconds(0.6))
            {
                // a mod setting change always rebuilds (new files); a redraw / Glamourer change only when the
                // character data differs (Glamourer re-applies a job's automation just after a job change, which
                // the rebuild for that job already included)
                var modFiles = _modIntegration.ModSettingsChangedUtc > _lastModReloadUtc;
                _lastModReloadUtc = modsChanged;
                _log.Information("[Gearlight] Penumbra/Glamourer mudou: recarregando o palco.");
                _onlyIfLookChanged = !modFiles;
                try { LoadLocalPlayerInternal(); }
                finally { _onlyIfLookChanged = false; }
            }

            // Auto-detect equipment or job change when showing live player
            var localSig = ComputeLocalPlayerSignature();
            if (_isSetup && _previewingGearsetId == null && localSig != 0 && localSig != _lastLocalSignature)
            {
                // Not right away: Glamourer / Penumbra redraw the player a moment after a gear change and that
                // reloaded the stage a second time ("Loading 3D model" twice). Both go through the 0.6 s debounce
                // above, so one reload covers them.
                _lastLocalSignature = localSig;
                _modIntegration.MarkAppearanceChanged();
            }

            if (!_isSetup)
            {
                _lastLocalSignature = localSig;
                LoadLocalPlayerInternal();
            }

            if (_charaView == null || !_isSetup) return;

            SyncJobBackground();

            var fw = Framework.Instance();
            var frameIndex = fw != null ? (uint)fw->FrameCounter : (uint)++_ticksSinceSetup;
            _ticksSinceSetup++;

            // Bind our seamless painterly background texture directly into OffscreenRenderingManager
            ApplyOffscreenBackground();

            if (_posePropHidden) SetPosePropHidden(true);
            _charaView->Render(frameIndex);
            _framesRenderedSinceOpen++;
            SamplePauseStability();
            UpdateGameInspectView();

            // Enforce strictly level upright camera (Vector_1 = (0,1,0), zero roll!) every frame once calibrated
            if (_cameraCalibrated)
            {
                EnforceUprightSceneCamera();
            }

            if (IsReady && _charaView->GetCharacter() != null)
            {
                if (_stylePending)
                {
                    _loadedSettleFrames++;
                    var neededSettle = _tryOnHoldingFrame && _holdIsTryOn ? 2 : 4;
                    if (_loadedSettleFrames >= neededSettle)
                    {
                        var chara = _charaView->GetCharacter();

                        // 1. Save equipped weapon models so they are ALWAYS preserved even if casual Glamourer outfit hides weapons
                        if (chara != null)
                        {
                            _savedMainHand = chara->DrawData.Weapon(DrawDataContainer.WeaponSlot.MainHand).ModelId;
                            _savedOffHand = chara->DrawData.Weapon(DrawDataContainer.WeaponSlot.OffHand).ModelId;
                            if (_savedMainHand.Id == 0 && _objectTable.LocalPlayer != null && _objectTable.LocalPlayer.Address != nint.Zero)
                            {
                                var localChara = (Character*)_objectTable.LocalPlayer.Address;
                                _savedMainHand = localChara->DrawData.Weapon(DrawDataContainer.WeaponSlot.MainHand).ModelId;
                                _savedOffHand = localChara->DrawData.Weapon(DrawDataContainer.WeaponSlot.OffHand).ModelId;
                            }
                        }

                        // 2. Apply camera, pose, weapon, background & lighting cleanly (Glamourer was ALREADY patched into CharaViewCharacterData BEFORE Setup!)
                        ApplyAllVisualSettings();
                        _stylePending = false;
                        StatusText = string.Empty;

                        // 3. Strictly read-only Penumbra check (zero post-Setup actor mutations -> 100% native weapons & zero flicker!)
                        if (!_modsSynced && chara != null)
                        {
                            _modsSynced = true;
                            _modIntegration.QueryPreviewCollection(chara);
                            _customizePlusSyncTicks = 0; // apply Customize+ right after the model settles
                            _postModReapplyTicks = _tryOnHoldingFrame && _holdIsTryOn ? 2 : 4;
                        }
                    }
                }
                else
                {
                    ApplyGaze();
                    if (_postModReapplyTicks > 0)
                    {
                        _postModReapplyTicks--;
                        if (_postModReapplyTicks == 0)
                        {
                            // SetPose inside restarts the animation from 0: put a paused frame back where it was
                            var keepTime = _currentAnimTime;
                            ForceWeaponAndPoseState(logDiag: true, resetWeaponDraw: true);
                            if (NeedsPausedEmotePropWarmup)
                            {
                                _currentAnimTime = keepTime;
                                ArmPausedEmotePropWarmup();
                                _charaView->ToggleAnimationPlayback(false);
                            }
                            else if (_isPaused && !_tryOnStanding && keepTime > 0.01f)
                            {
                                _currentAnimTime = keepTime;
                                RestorePausedFrame();
                            }
                            else if (_tryOnResumeTime is { } resume && !_isPaused && CurrentPortraitPose > 0 && !_customPose.HasActivePose
                                     && (_resumePoseId == 0 || _resumePoseId == CurrentPortraitPose))
                            {
                                // Try On weapon rebuild: carry on from the frame shown before it (the held image
                                // cross-fades into the same moment instead of the animation starting over)
                                _charaView->SetPoseTimed(CurrentPortraitPose, resume);
                                _charaView->ToggleAnimationPlayback(false);
                                _currentAnimTime = resume;
                            }
                            _tryOnResumeTime = null;
                            _resumePoseId = 0;
                            _sceneSettled = true;
                            if (!(_tryOnHoldingFrame && _holdIsTryOn)) _emotePropRestartTicks = 60;
                        }
                    }

                    // Paused banner emote warmup: wait briefly for the timeline to start and spawn its hand prop
                    // (e.g. Drink Tea cup in WeaponSlot 2) before seeking to the saved frame and freezing it.
                    if (_pausedEmotePropWarmupTicks > 0 && _postModReapplyTicks == 0)
                    {
                        var chWarm = _charaView->GetCharacter();
                        var hasTimeline = chWarm != null && chWarm->Timeline.TimelineSequencer.GetSlotTimeline(0) != 0;
                        var hasProp = chWarm != null && chWarm->DrawData.Weapon((DrawDataContainer.WeaponSlot)2).ModelId.Id != 0;
                        if (hasProp && _pausedEmotePropWarmupTicks > 3) _pausedEmotePropWarmupTicks = 3;
                        if (hasTimeline || --_pausedEmotePropWarmupGuard <= 0)
                            _pausedEmotePropWarmupTicks--;
                        if (_pausedEmotePropWarmupTicks <= 0)
                        {
                            _pausedEmotePropWarmupTicks = 0;
                            if (_isPaused && !_tryOnStanding && !InspectMode && !_customPose.HasActivePose)
                            {
                                if (_currentAnimTime > 0.01f) RestorePausedFrame();
                                else _charaView->ToggleAnimationPlayback(true);
                                _pauseStableFrames = 0;
                            }
                        }
                    }

                    // Re-enforce a restored paused frame for several frames after SetPose / SetItemSlotData / rebuilds
                    // so async CharaViewPortrait pose/equipment reloads never snap the timeline back to 0.
                    if (_pendingRestorePoseTicks > 0 && _postModReapplyTicks == 0 && _pausedEmotePropWarmupTicks == 0)
                    {
                        if (_isPaused && !InspectMode && !_tryOnStanding && !_customPose.HasActivePose
                            && CurrentPortraitPose > 0 && _pendingRestorePoseTime > 0.01f)
                        {
                            if (MathF.Abs(_charaView->GetAnimationTime() - _pendingRestorePoseTime) > 0.04f
                                || !_charaView->IsAnimationPaused())
                            {
                                _charaView->SetPoseTimed(CurrentPortraitPose, _pendingRestorePoseTime);
                                _charaView->ToggleAnimationPlayback(true);
                                _currentAnimTime = _pendingRestorePoseTime;
                            }
                            _pendingRestorePoseTicks--;
                        }
                        else
                        {
                            _pendingRestorePoseTicks = 0;
                        }
                    }

                    // Emote props/lights (Cheer pom-poms, glowsticks...) are spawned at the start of the loop; on the
                    // first loop after opening their resources weren't loaded yet, so they only showed on the next one.
                    // Restart the emote once, ~1 s after the stage settled.
                    if (_emotePropRestartTicks > 0 && --_emotePropRestartTicks == 0
                        && _activeEmoteTimelineId != 0 && _emoteBannerPose != 0 && !_isPaused && !_customPose.HasActivePose)
                    {
                        _charaView->SetPose(_emoteBannerPose);
                    }

                    TickPendingModels();

                    if (_config.AutoTurntable)
                    {
                        if (!_turntableOn) { _turntableOn = true; _turntableHomeYaw = _orbitYaw; }
                        if (DateTime.UtcNow - _lastManualOrbitUtc > TimeSpan.FromSeconds(3))
                        {
                            var secondsPerTurn = Math.Clamp(_config.TurntableSecondsPerTurn, 5, 120);
                            var dir = _config.TurntableReverse ? -1f : 1f;
                            _orbitYaw += Math.Clamp(deltaTime, 0f, 0.05f) * MathF.Tau / secondsPerTurn * dir;
                            PushSphericalCamera();
                        }
                    }
                    else if (_turntableOn)
                    {
                        _turntableOn = false;
                        _orbitYaw = _turntableHomeYaw;
                        PushSphericalCamera();
                    }

                    var activeChara = _charaView->GetCharacter();
                    SyncCustomPoseTargets(activeChara);
                    if (_activeEmoteTimelineId > 0 && _emoteBannerPose == 0 && !_customPose.HasActivePose && activeChara != null)
                    {
                        if (!_emoteViaController) activeChara->Timeline.BaseOverride = _activeEmoteTimelineId;
                        EnforceBodyEmote(activeChara);
                    }
                    if (WeaponHidden && activeChara != null)
                    {
                        ApplyWeaponVisibilityToCharacter(activeChara, drawn: false);
                    }

                    if (_modsSynced && --_customizePlusSyncTicks <= 0)
                    {
                        // GameObject.ObjectIndex (e.g. 443) — NOT ClientObjectIndex, which is the CharaView slot (3)
                        // and would point Customize+ at an unrelated actor in the object table.
                        var stageChara = _charaView->GetCharacter();
                        if (stageChara != null)
                            _modIntegration.SyncCustomizePlus(stageChara->GameObject.ObjectIndex, _config.MirrorCustomizePlus && (!InspectMode || _inspectSelfPreview));
                        _customizePlusSyncTicks = 90; // ~1.5 s: follows live edits made in Customize+
                    }

                    TrackEmoteTime(deltaTime);
                    EnforceAnimationPauseState();
                    EnforceFacialEmote(activeChara);
                    // While the stage is still restoring (equipping a gearset reloads it several times in a row, or leaving
                    // Try On is still settling SetItemSlotData) the timeline may read 0: keep the frame we're restoring.
                    if (SceneSettled && _pendingRestorePoseTicks == 0) _currentAnimTime = _charaView->GetAnimationTime();
                    HoldOneShotPoseEnd(activeChara);
                    StatusText = string.Empty;
                }
            }
            else
            {
                StatusText = Loc.T("Carregando modelo 3D... (Estado {0}/6)", _charaView->State);
            }

            if (!_loggedDiag && (_ticksSinceSetup == 45 || (_cameraCalibrated && !_stylePending)))
            {
                _loggedDiag = true;
                StageReadySerial++;
                var ch = _charaView->GetCharacter();
                var cam = _charaView->Camera;
                var nativeFov = cam != null && cam->RenderCamera != null ? cam->RenderCamera->FoV : -1f;
                var hasCh = ch != null;
                var hasDraw = ch != null && ch->GameObject.DrawObject != null;
                _log.Information(
                    $"[Gearlight] Ready diag: State={_charaView->State}, Loaded={_charaView->CharacterLoaded}/{_charaView->CharaViewPortraitCharacterLoaded}, " +
                    $"Copied={_charaView->CharacterDataCopied}/{_charaView->CharaViewPortraitCharacterDataCopied}, Vis={_charaView->CharacterVisible}, " +
                    $"HasCh={hasCh}, HasDraw={hasDraw}, ObjId={_charaView->ClientObjectId}, Race={_charaView->Race}, CharH={_charHeight:F2}, " +
                    $"NativeFoV={nativeFov:F3}, Pose={_activePoseId}, ImgRot={_charaView->ImageRotation}, " +
                    $"CamPos={(cam != null ? cam->Position.ToString() : "null")}, " +
                    $"Mods={_modIntegration.GetModsStatusSummary()}");
            }
        }
        catch (Exception ex)
        {
            _log.Error(ex, "Erro durante atualização do CharaViewPortrait");
            StatusText = Loc.T("Erro ao renderizar personagem 3D. Clique em Atualizar.");
            ReleaseView();
        }
    }

    private FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Texture* _lastBoundStageBg;

    private void ApplyOffscreenBackground()
    {
        if (_charaView == null || !_isSetup || !_hasStageAspect) return;

        var desiredHeroAspect = ExpectsSplitHeroColumn
            ? HeroColumnAspect
            : _stageAspect;

        // Built (off-thread) as soon as it's wanted, even while the model is still loading: it used to wait for the
        // CharaView to reach state 4, so a job's background came in well after its gear (later still with heavy
        // mods). Only binding it to the stage needs the CharaView that far.
        var bgConfig = InspectMode
            ? (_showcaseBgConfig ?? GetInspectDefaultBgConfig())
            : _config; // examined player: their showcase bg, else the current zone's region artwork (never the viewer's own)
        var kTex = _bgTexture.EnsureForConfig(bgConfig, _stageAspect, desiredHeroAspect, _clientState.TerritoryType);
        if (_charaView->State < 4) return;

        var idx = (int)_charaView->ClientObjectIndex;
        var orm = OffscreenRenderingManager.Instance();
        if (orm == null || idx < 0 || idx >= orm->BackgroundTextures.Length) return;

        if (kTex != null)
        {
            _charaView->BackgroundState = 0;
            orm->BackgroundTextures[idx] = kTex;
            _lastBoundStageBg = kTex;
        }
        else if (_lastBoundStageBg != null && orm->BackgroundTextures[idx].Value == _lastBoundStageBg)
        {
            orm->BackgroundTextures[idx] = null;
            _lastBoundStageBg = null;
        }
    }

    /// <summary>
    /// Per-job backgrounds: switching job loads that job's saved background (or a thematic default the first time);
    /// any background change the user makes afterwards is saved for the active job. Detecting changes by comparing
    /// the config each frame means every Studio control (combo, random, search, custom image) is covered.
    /// </summary>
    private void SyncJobBackground()
    {
        if (InspectMode) return;
        var job = _activeClassJobId;
        if (job == 0) return;
        if (!_config.BackgroundPerJob)
        {
            // one background for every job: leave it alone, and re-sync as if new when per-job comes back on
            _backgroundJobId = 0;
            return;
        }

        if (job != _backgroundJobId)
        {
            _backgroundJobId = job;
            var choice = _config.BackgroundByJob.TryGetValue(job, out var saved)
                ? saved
                : JobBackgroundDefaults.For(job, _gameData);
            var before = JobBackgroundChoice.Capture(_config).Key;
            choice.ApplyTo(_config);
            _backgroundJobKey = choice.Key;
            if (!_config.BackgroundByJob.ContainsKey(job)) _config.BackgroundByJob[job] = choice;
            _config.Save();
            if (before != choice.Key) RefreshBackground();
            return;
        }

        var now = JobBackgroundChoice.Capture(_config);
        if (now.Key != _backgroundJobKey)
        {
            _backgroundJobKey = now.Key;
            _config.BackgroundByJob[job] = now;
            _backgroundSaveCountdown = 30; // debounce: sliders change every frame while dragged
            return;
        }

        if (_backgroundSaveCountdown > 0 && --_backgroundSaveCountdown == 0)
            _config.Save();
    }

    public void RefreshBackground()
    {
        if (_charaView == null || !_isSetup) return;

        // every theme (portrait backdrops included) goes through our offscreen background texture
        _charaView->BackgroundState = 0;
        _charaView->BannerBg = 0;
        ApplyOffscreenBackground();
    }

    /// <summary>True while the stage shows an inspected player (Gearlight Inspect) instead of the local character.</summary>
    public bool InspectMode { get; private set; }
    private bool _inspectSelfPreview; // true when previewing our own uploaded showcase ("Ver como os outros me veem")

    /// <summary>
    /// Shows an inspected player: their appearance (customize data copied from the actor), job and examined gear.
    /// The local player's Glamourer automation, Customize+ profile and per-job stage state are not applied.
    /// </summary>
    private (bool Paused, byte Expression, ushort Facial, float Time, float Elapsed, StageSceneSnapshot? Camera,
        int GazeMode, Vector2 GazeManual, bool GazeHead, ushort ActivePoseId, ushort ActiveEmoteId, ushort EmoteBannerPose, bool EmoteDrawsWeapon)? _inspectStash;

    /// <summary>Entering Inspect: park the local character's pause / expression / facial emote / gaze / frame so the
    /// inspected player shows neutral until their showcase (if any) loads.</summary>
    private void StashForInspect()
    {
        // When _stageJobId == 0 (e.g. BACK from Try On after PrepareScene restored StageByJob), skip stashing the
        // temporary Try On stance so exiting Inspect later reloads the real job scene from StageByJob.
        if (_stageJobId != 0)
        {
            _inspectStash ??= (_isPaused, _expressionId, _facialTimelineId, _currentAnimTime, _emoteElapsed, _userCamera,
                _gazeMode, _gazeManual, _gazeHead, _activePoseId, _activeEmoteTimelineId, _emoteBannerPose, _emoteDrawsWeapon);
        }
        else
        {
            _inspectStash = null;
        }
        // the examined player starts on neutral full-body framing, not on your character's angle (without mutating _config.CameraPreset)
        if (_cameraCalibrated) ApplyCameraPreset(CameraPreset.HeroicFullBody);
        _userCamera = null;
        _isPaused = true; // neutral and still: paused on the pose's first frame
        _expressionId = 0;
        _facialTimelineId = 0;
        _currentAnimTime = 0f;
        _emoteElapsed = 0f;
        _restoreEmoteRemaining = 0f;
        _gazeMode = 0;
        _gazeManual = Vector2.Zero;
        _gazeHead = true;
        _activeEmoteTimelineId = 0;
        _emoteBannerPose = 0;
        _emoteDrawsWeapon = false;
    }

    /// <summary>Leaving Inspect: give the local character its stage look back.</summary>
    /// <summary>Object index of the stage actor (CharaView slot n is screen actor 440 + n; slot 3 = 443).</summary>
    private int StageObjectIndex => 440 + (int)ResolveSafeSlotIndex();

    private void RestoreFromInspect()
    {
        ClearInspectShowcase();
        if (InspectMode) _modIntegration.ClearInspectCollection(StageObjectIndex);
        InspectMode = false;
        _inspectSelfPreview = false;
        if (_inspectStash is not { } st) return;
        (_isPaused, _expressionId, _facialTimelineId, _currentAnimTime, _emoteElapsed, _userCamera,
            _gazeMode, _gazeManual, _gazeHead, _activePoseId, _activeEmoteTimelineId, _emoteBannerPose, _emoteDrawsWeapon) = st;
        _inspectStash = null;
    }

    public void LoadInspectPreview(InspectSnapshot inspect, bool selfPreview = false)
    {
        if (!IsSafeToRender()) return;
        // Flush the local player's current paused frame / camera / gaze into StageByJob BEFORE entering InspectMode
        // so Examine -> Copy Glamour -> Exit always recovers the exact saved frame even if paused just before Examine.
        if (!InspectMode && !_tryOnStanding && _stageJobId != 0) StoreJobStage(_stageJobId);
        ClearInspectShowcase(); // another player: their own showcase (if any) is applied once the stage is up
        InspectMode = true; // MUST be set before StashForInspect() so ApplyCameraPreset never mutates _config.CameraPreset!
        RefreshBackground(); // switch off the viewer's own background immediately (current zone until/unless Showcase overrides)
        StashForInspect();
        _inspectSelfPreview = selfPreview;
        _inspectWeaponDrawn = false;
        _inspectWeaponHidden = false;
        _inspectHelmHidden = false;
        _inspectVisorClosed = false;
        _inspectLoadedUtc = DateTime.UtcNow;
        // Reset per-target Examine camera/frame state so examining Player B right after Player A starts fresh
        _gameInspectReady = false;
        _gameInspectFrames = 0;
        _gameInspectZoom = 1f;
        _gameInspectOrigPos = null;
        _gameInspectLensLogged = false;
        _gameInspectOrthoBase = 0f;
        _gameInspectNativeLookY = null;
        _gameInspectRedrawPending = !selfPreview; // each examined player: let Penumbra resolve them again once they show
        _inspectTargetEntityId = inspect.EntityId;
        _gameInspectRedrawFrames = 0;
        _gameInspectLookPending = false;
        _gameInspectBodySwapTried = false;
        _previewingGearsetId = GameDataService.InspectGearsetId; // also stops the "local gear changed" auto-reload
        try
        {
            var gs = inspect.Gearset;
            var gearsetId = gs.Id;
            if (selfPreview)
            {
                var gsMod = RaptureGearsetModule.Instance();
                if (gsMod != null) gearsetId = gsMod->CurrentGearsetIndex;
            }
            var data = BuildCleanCharacterData(gs.ClassJobId, gearsetId, gs.Slots, gs.GlassesId0, gs.GlassesId1,
                gs.HeadgearVisible, gs.WeaponsVisible, gs.VisorEnabled,
                applyGlamourerAutomation: selfPreview,
                inspect: true,
                forceLiveGlamourer: selfPreview);
            if (data == null) return;
            if (!selfPreview)
            {
                data->CustomizeData = inspect.Customize;
                data->HideVieraEars = inspect.HideVieraEars;
            }
            // (mods: the stage shows the game's own Examine CharaView when available, see UpdateGameInspectView;
            // a temporary Penumbra collection on our DyePreview actor is ignored, Penumbra maps it to the local player)
            SetupPortraitWithData(data, gs.ClassJobId);
        }
        catch (Exception ex)
        {
            _log.Error(ex, "[Gearlight] Inspect: falha ao montar o personagem inspecionado.");
        }
    }

    public void LoadLocalPlayer()
    {
        NoteLoad(LoadLocalPlayer);
        RestoreFromInspect();
        _previewingGearsetId = null;
        if (IsSafeToRender())
        {
            _lastLocalSignature = ComputeLocalPlayerSignature();
            LoadLocalPlayerInternal();
        }
    }

    public void LoadGearsetPreview(GearsetInfo gearset)
    {
        if (!IsSafeToRender()) return;
        NoteLoad(() => LoadGearsetPreview(gearset));
        RestoreFromInspect();

        if (gearset.IsEquipped)
        {
            LoadLocalPlayer();
            return;
        }

        _previewingGearsetId = gearset.Id;
        try
        {
            // A gearset linked to a Glamour Plate gets that plate applied when equipped, so preview it that way too
            // (the gearset's own glamour ids are usually empty then). Needs the plates loaded this session.
            if (gearset.GlamourPlateLink > 0)
            {
                var (loaded, _, plates) = _gameData.GetGlamourPlatesInfo();
                var linked = loaded ? plates.FirstOrDefault(pl => pl.PlateNumber == gearset.GlamourPlateLink) : null;
                if (linked != null)
                    gearset = gearset with { Slots = OverlayPlateOnSlots(gearset, linked) };
                else
                    _log.Information($"[Gearlight] Gearset {gearset.Id} vinculado à Plate {gearset.GlamourPlateLink}, mas as plates ainda não foram carregadas nesta sessão; prévia sem a plate.");
            }

            var data = BuildCharacterDataForGearset(gearset);
            if (data == null)
            {
                StatusText = Loc.T("Não foi possível montar os dados do Gearset.");
                return;
            }

            SetupPortraitWithData(data, gearset.ClassJobId);
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"Erro ao pré-visualizar gearset {gearset.Id}");
            StatusText = Loc.T("Falha ao pré-visualizar Gearset.");
        }
    }

    /// <summary>
    /// Gearset slots with a Glamour Plate's pieces applied on top (as the game does when the plate is applied):
    /// empty plate slots keep the gearset piece; only weapons are checked against the job.
    /// </summary>
    private List<GearSlotInfo> OverlayPlateOnSlots(GearsetInfo gearset, GlamourPlateInfo plate)
    {
        var previewSlots = new List<GearSlotInfo>(gearset.Slots);
        foreach (var pItem in plate.Items)
        {
            var equipSlot = pItem.SlotIdx < 5 ? pItem.SlotIdx : pItem.SlotIdx + 1;
            if (equipSlot < 0 || equipSlot >= 13) continue;
            // Plates are job-agnostic. Only weapons must match the job (another job's weapon breaks the
            // stance/animation); armor and accessories always show, so the preview matches the plate.
            if (equipSlot <= 1 && !_gameData.IsItemEquippableByJob(pItem.ItemId, gearset.ClassJobId))
            {
                _log.Debug($"[Gearlight] Plate {plate.PlateNumber}: arma {pItem.ItemId} ({pItem.ItemName}) não serve no job {gearset.ClassJobId}; mantendo a do gearset.");
                continue;
            }

            var existingIdx = previewSlots.FindIndex(s => s.SlotIndex == equipSlot);
            if (existingIdx >= 0)
            {
                var cur = previewSlots[existingIdx];
                previewSlots[existingIdx] = cur with
                {
                    ItemId = cur.ItemId != 0 ? cur.ItemId : pItem.ItemId, // empty slots are skipped by the builder
                    GlamourId = pItem.ItemId,
                    Stain0Id = pItem.Stain0Id,
                    Stain1Id = pItem.Stain1Id,
                };
            }
            else
            {
                previewSlots.Add(new GearSlotInfo(
                    SlotIndex: equipSlot,
                    SlotName: equipSlot < GameDataService.SlotNames.Length ? Loc.T(GameDataService.SlotNames[equipSlot]) : $"Slot {equipSlot}",
                    ItemId: pItem.ItemId,
                    IsHq: false,
                    ItemName: pItem.ItemName,
                    IconId: pItem.IconId,
                    ItemLevel: 1,
                    Rarity: 1,
                    GlamourId: pItem.ItemId,
                    GlamourName: pItem.ItemName,
                    Stain0Id: pItem.Stain0Id,
                    Stain0Name: null,
                    Stain0Color: pItem.Stain0Color,
                    Stain1Id: pItem.Stain1Id,
                    Stain1Name: null,
                    Stain1Color: pItem.Stain1Color,
                    Materias: new List<MateriaInfo>(),
                    BaseStats: new List<StatLine>(),
                    Condition: 0,
                    Spiritbond: 0,
                    IsMissing: false));
            }
        }
        return previewSlots;
    }

    public void LoadGlamourPlatePreview(GearsetInfo gearset, GlamourPlateInfo plate)
    {
        if (!IsSafeToRender()) return;
        NoteLoad(() => LoadGlamourPlatePreview(gearset, plate));
        RestoreFromInspect();

        _previewingGearsetId = gearset.Id;
        try
        {
            var previewSlots = OverlayPlateOnSlots(gearset, plate);

            var data = BuildCleanCharacterData(
                gearset.ClassJobId,
                gearset.Id,
                previewSlots,
                gearset.GlassesId0,
                gearset.GlassesId1,
                gearset.HeadgearVisible,
                gearset.WeaponsVisible,
                gearset.VisorEnabled,
                glamourerAppearanceOnly: true); // plate gear wins; Glamourer face/hair/makeup designs still apply

            if (data == null)
            {
                StatusText = Loc.T("Não foi possível montar a prévia da Glamour Plate.");
                return;
            }

            SetupPortraitWithData(data, gearset.ClassJobId);
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"Erro ao pré-visualizar Glamour Plate {plate.PlateNumber}");
            StatusText = Loc.T("Falha ao pré-visualizar Glamour Plate.");
        }
    }

    private DateTime _lastLiveLoadUtc;
    private bool _onlyIfLookChanged;   // the reload running now may be skipped when the character data is unchanged
    private int _setupDataHash;        // hash of the CharaViewCharacterData the stage was last set up with
    private Guid _setupCollection;     // the player's Penumbra collection at that setup

    private static int HashCharacterData(CharaViewCharacterData* data)
    {
        var h = new HashCode();
        h.AddBytes(new ReadOnlySpan<byte>(data, sizeof(CharaViewCharacterData)));
        return h.ToHashCode();
    }

    private void LoadLocalPlayerInternal()
    {
        NoteLoad(LoadLocalPlayer); // also reached from automatic reloads (job change, Glamourer/Penumbra changes)
        _lastLiveLoadUtc = DateTime.UtcNow;
        try
        {
            var local = _objectTable.LocalPlayer;
            if (local == null)
            {
                StatusText = Loc.T("Aguardando dados do personagem...");
                return;
            }

            var jobId = (byte)local.ClassJob.RowId;
            var gsMod = RaptureGearsetModule.Instance();
            var activeGsId = gsMod != null ? gsMod->CurrentGearsetIndex : -1;
            ushort glasses0 = 0, glasses1 = 0;
            bool headgearVisible = true, weaponsVisible = true, visorEnabled = false;

            if (gsMod != null && activeGsId >= 0 && gsMod->IsValidGearset(activeGsId))
            {
                var entry = gsMod->GetGearset(activeGsId);
                if (entry != null)
                {
                    if (entry->GlassesIds.Length > 0) glasses0 = entry->GlassesIds[0];
                    if (entry->GlassesIds.Length > 1) glasses1 = entry->GlassesIds[1];
                    headgearVisible = (entry->Flags & RaptureGearsetModule.GearsetFlag.HeadgearVisible) != 0;
                    weaponsVisible = (entry->Flags & RaptureGearsetModule.GearsetFlag.WeaponsVisible) != 0;
                    visorEnabled = (entry->Flags & RaptureGearsetModule.GearsetFlag.VisorEnabled) != 0;
                }
            }

            // facewear the character wears now (the gearset may not have been saved since it was changed)
            if (_gameData.GetLiveGlasses() is { } liveGlasses) (glasses0, glasses1) = liveGlasses;

            var liveSlots = _gameData.ReadLiveEquippedSlots();
            TrackManualSlotSwaps(jobId, liveSlots);
            var data = BuildCleanCharacterData(
                jobId, activeGsId, liveSlots,
                glasses0, glasses1,
                headgearVisible, weaponsVisible, visorEnabled);

            if (data == null)
            {
                StatusText = Loc.T("Aguardando dados do personagem...");
                return;
            }

            if (_onlyIfLookChanged && _charaView != null && _isSetup && HashCharacterData(data) == _setupDataHash
                && _modIntegration.PlayerCollectionId() == _setupCollection)
            {
                IMemorySpace.Free(data, (ulong)sizeof(CharaViewCharacterData));
                _tryOnHoldingFrame = false; // NoteLoad started holding for a rebuild that isn't needed
                _log.Information("[Gearlight] ... visual igual ao do palco: nada a recarregar.");
                return;
            }

            SetupPortraitWithData(data, jobId);
        }
        catch (Exception ex)
        {
            _log.Error(ex, "Erro ao inicializar CharaViewPortrait do jogador local");
            StatusText = Loc.T("Não foi possível carregar o personagem 3D.");
        }
    }

    private readonly HashSet<int> _manualSwappedSlots = new();
    private readonly Dictionary<int, (uint ItemId, uint GlamourId)> _lastSeenEquipped = new();
    private uint _lastSeenEquippedJob;

    /// <summary>True when any equipped slot was swapped while the window stayed open on the same job.</summary>
    public bool HasManualSwappedSlots => _manualSwappedSlots.Count > 0;

    /// <summary>Marks a slot as manually changed so Glamourer automation won't overwrite it until job switch or window reopen.</summary>
    public void MarkSlotManuallyChanged(int slot)
    {
        if (slot is >= 0 and < 14) _manualSwappedSlots.Add(slot);
    }

    /// <summary>Clears manual slot overrides (called on job change and window close so Glamourer automation re-applies).</summary>
    public void ClearManualSwappedSlots()
    {
        _manualSwappedSlots.Clear();
        _lastSeenEquipped.Clear();
        _lastSeenEquippedJob = 0;
    }

    private void TrackManualSlotSwaps(uint jobId, List<GearSlotInfo> liveSlots)
    {
        if (jobId == 0) return;
        if (jobId != _lastSeenEquippedJob)
        {
            // Job changed (or first load after open): re-enable Glamourer automation for every slot.
            _manualSwappedSlots.Clear();
            _lastSeenEquipped.Clear();
            _lastSeenEquippedJob = jobId;
            foreach (var s in liveSlots)
                _lastSeenEquipped[s.SlotIndex] = (s.ItemId, s.GlamourId);
            return;
        }
        foreach (var s in liveSlots)
        {
            if (_lastSeenEquipped.TryGetValue(s.SlotIndex, out var prev)
                && (prev.ItemId != s.ItemId || prev.GlamourId != s.GlamourId))
            {
                _manualSwappedSlots.Add(s.SlotIndex);
            }
            _lastSeenEquipped[s.SlotIndex] = (s.ItemId, s.GlamourId);
        }
    }

    private CharaViewCharacterData* BuildCharacterDataForGearset(GearsetInfo gearset)
    {
        return BuildCleanCharacterData(
            gearset.ClassJobId,
            gearset.Id,
            gearset.Slots,
            gearset.GlassesId0,
            gearset.GlassesId1,
            gearset.HeadgearVisible,
            gearset.WeaponsVisible,
            gearset.VisorEnabled);
    }

    /// <summary>
    /// Single unified, proven CharaViewCharacterData builder used for BOTH the currently active job
    /// and all previewed gearsets — cleanly resets ItemIds/Stains/Glasses from base IDs (stripping HQ offsets)
    /// and patches active Glamourer Automation designs BEFORE Setup()!
    /// </summary>
    private CharaViewCharacterData* BuildCleanCharacterData(
        byte classJobId,
        int gearsetId,
        List<GearSlotInfo> slots,
        ushort glasses0,
        ushort glasses1,
        bool headgearVisible,
        bool weaponsVisible,
        bool visorEnabled,
        bool applyGlamourerAutomation = true,
        bool glamourerAppearanceOnly = false,
        bool inspect = false,
        bool forceLiveGlamourer = false)
    {
        if (!inspect) SwitchJobStage(classJobId); // must run before headgear/visor overrides are read below
        _tryOnSlots.Clear();
        _triedItems.Clear();
        _tryOnOriginals.Clear();
        _tryOnModelOriginals.Clear();
        _pendingModels.Clear();
        _stageBaseArmor = null;
        if (inspect) { _weaponTryOn.Clear(); _reloadCurrent = null; }
        var data = CharaViewCharacterData.CreateFromLocalPlayer();
        if (data == null) return null;

        try
        {
            data->ClassJobId = classJobId;
            data->HeadgearHidden = _config.UseHeadgearOverride && !inspect
                ? _config.HideHeadgearOverride
                : !headgearVisible;
            data->WeaponHidden = inspect ? !weaponsVisible : _weaponHidden;
            data->VisorClosed = (!inspect && _config.CloseVisorOverride) || visorEnabled;

            var itemIds = data->ItemIds;
            var stain0 = data->ItemStain0Ids;
            var stain1 = data->ItemStain1Ids;

            for (var i = 0; i < itemIds.Length; i++)
            {
                itemIds[i] = 0;
                stain0[i] = 0;
                stain1[i] = 0;
            }

            foreach (var slot in slots)
            {
                if (slot.SlotIndex < 0 || slot.SlotIndex >= itemIds.Length) continue;
                if (slot.ItemId == 0) continue;

                itemIds[slot.SlotIndex] = slot.GlamourId != 0 ? slot.GlamourId : slot.ItemId;
                stain0[slot.SlotIndex] = slot.Stain0Id;
                stain1[slot.SlotIndex] = slot.Stain1Id;
            }

            if (data->GlassesIds.Length > 0) data->GlassesIds[0] = glasses0;
            if (data->GlassesIds.Length > 1) data->GlassesIds[1] = glasses1;

            if (applyGlamourerAutomation && _config.MirrorGlamourerOutfit && _objectTable.LocalPlayer != null)
            {
                _modIntegration.PatchCharacterDataFromGlamourerAutomation(
                    data,
                    _objectTable.LocalPlayer.Name.TextValue,
                    _objectTable.LocalPlayer.HomeWorld.RowId,
                    gearsetId,
                    classJobId,
                    _config.UseHeadgearOverride,
                    _config.HideHeadgearOverride,
                    _config.CloseVisorOverride,
                    _weaponHidden,
                    appearanceOnly: glamourerAppearanceOnly,
                    liveAppearance: forceLiveGlamourer || (_previewingGearsetId == null && !glamourerAppearanceOnly), // worn look: Glamourer's live face/hair
                    liveGear: !inspect && _previewingGearsetId == null && !glamourerAppearanceOnly); // and the gear changed by hand in Glamourer

                // Keep slots the player swapped/glamoured while Gearlight stayed open on this job instead of
                // overwriting them with Glamourer automation (switching jobs or closing/reopening re-applies automation).
                if (!inspect && _previewingGearsetId == null && !glamourerAppearanceOnly && _manualSwappedSlots.Count > 0)
                {
                    foreach (var slot in slots)
                    {
                        if (!_manualSwappedSlots.Contains(slot.SlotIndex) || slot.SlotIndex < 0 || slot.SlotIndex >= itemIds.Length)
                            continue;
                        itemIds[slot.SlotIndex] = slot.ItemId == 0 ? 0u : (slot.GlamourId != 0 ? slot.GlamourId : slot.ItemId);
                        stain0[slot.SlotIndex] = slot.ItemId == 0 ? (byte)0 : slot.Stain0Id;
                        stain1[slot.SlotIndex] = slot.ItemId == 0 ? (byte)0 : slot.Stain1Id;
                    }
                }
            }

            // weapons tried on in the Try On drawer (they can't be swapped live, see _weaponTryOn)
            foreach (var (wslot, w) in _weaponTryOn)
            {
                itemIds[wslot] = w.Item;
                stain0[wslot] = w.Stain0;
                stain1[wslot] = w.Stain1;
                _tryOnSlots.Add(wslot);
                _triedItems[wslot] = w;
            }

            if (!inspect)
            {
                _builtHeadgearHidden = data->HeadgearHidden;
                _builtVisorClosed = data->VisorClosed;
            }
            var itemsDiag = string.Join(",", itemIds.ToArray());
            _log.Information($"[Gearlight] BuildCleanCharacterData(Job={classJobId}, GS={gearsetId}, active={_previewingGearsetId == null}): Items=[{itemsDiag}] Gl=[{glasses0},{glasses1}]");

            return data;
        }
        catch
        {
            IMemorySpace.Free(data, (ulong)sizeof(CharaViewCharacterData));
            throw;
        }
    }

    private void SetupPortraitWithData(CharaViewCharacterData* charData, uint classJobId)
    {
        ReleaseView(forRebuild: true);

        var uiSpace = IMemorySpace.GetUISpace();
        if (uiSpace == null)
        {
            IMemorySpace.Free(charData, (ulong)sizeof(CharaViewCharacterData));
            return;
        }

        var ptr = (CharaViewPortrait*)uiSpace->Malloc((ulong)sizeof(CharaViewPortrait), 8);
        if (ptr == null)
        {
            IMemorySpace.Free(charData, (ulong)sizeof(CharaViewCharacterData));
            return;
        }

        try
        {
            IMemorySpace.Memset(ptr, 0, (ulong)sizeof(CharaViewPortrait));
            ptr->Ctor();
        }
        catch
        {
            IMemorySpace.Free(ptr, (ulong)sizeof(CharaViewPortrait));
            IMemorySpace.Free(charData, (ulong)sizeof(CharaViewCharacterData));
            throw;
        }

        _charaView = ptr;
        _ownedCharData = charData;
        _setupDataHash = HashCharacterData(charData);
        _setupCollection = _modIntegration.PlayerCollectionId();
        // another job: its background and gear change right away, so the old character (drawn over the old
        // background) is not held; it fades out and the new one fades in when it's loaded
        if (_tryOnHoldingFrame && !_holdIsTryOn && _activeClassJobId != 0 && classJobId != _activeClassJobId)
            _tryOnHoldingFrame = false;
        _activeClassJobId = classJobId;

        _activeSlotIndex = ResolveSafeSlotIndex();
        _charaView->Setup(_activeSlotIndex, _ownedCharData, null, 0, 0);
        _log.Information($"[Gearlight] Setup(slot={_activeSlotIndex}): State={_charaView->State}, ObjId={_charaView->ClientObjectId}, ObjIdx={_charaView->ClientObjectIndex}");

        if (InspectMode)
        {
            // examined players stand still in the neutral pose (the moving battle stance was distracting)
            _activePoseId = 1; // "Standing 1"
        }
        else if (_tryOnStanding)
        {
            _activePoseId = 1; // Try On's temporary standing pose survives its rebuilds (weapon swaps)
        }
        else if (_config.PreferredPoseByJob.TryGetValue(classJobId, out var savedPose) && savedPose > 0)
        {
            _activePoseId = savedPose;
        }
        else if (_config.AutoBattleStance)
        {
            _activePoseId = _gameData.GetDefaultBattlePose(classJobId);
        }
        else
        {
            _activePoseId = 1;
        }

        _isSetup = true;
        _stylePending = true;
        _modsSynced = false;
        _sceneSettled = false;
        _cameraCalibrated = false;
        _loadedSettleFrames = 0;
        _holdEndPose = 0; _hePose = 0; _chainedPose = 0;
        _pausedEmotePropWarmupTicks = 0;
        _pendingRestorePoseTicks = 0;
        _ticksSinceSetup = 0;
        _loggedDiag = false;
        StatusText = Loc.T("Carregando modelo 3D...");
    }

    private void ApplyAllVisualSettings()
    {
        if (_charaView == null || !_isSetup) return;

        try
        {
            _charaView->ToggleCharacterVisibility(true);
            _charaView->ToggleGearVisibility(
                EffectiveHeadgearHidden,
                WeaponHidden,
                EffectiveVisorClosed,
                false);
            _charaView->ToggleDrawWeapon(WeaponDrawnNow);

            var poseToApply = !InspectMode && _tryOnStanding ? (ushort)1 : _activePoseId;
            if (poseToApply > 0)
            {
                _charaView->SetPose(poseToApply);
            }

            if (_expressionId > 0)
            {
                _charaView->SetExpression(_expressionId);
            }

            if (!InspectMode && _tryOnStanding && !_holdIsTryOn && _gazeMode != 0)
            {
                _gazeMode = 0;
                _gazeManual = Vector2.Zero;
                _gazeHead = true;
                _charaView->ResetEyeDirection();
                _charaView->ResetHeadDirection();
            }

            _charaView->ToggleAnimationPlayback(!InspectMode && _tryOnStanding ? false : _isPaused);

            if (!InspectMode && !_tryOnStanding && _activeClassJobId > 0
                && _config.PreferredCustomPosePathByJob.TryGetValue(_activeClassJobId, out var savedPosePath)
                && !string.IsNullOrWhiteSpace(savedPosePath)
                && File.Exists(savedPosePath)
                && _customPose.LoadPoseFile(savedPosePath))
            {
                _activeEmoteTimelineId = 0;
                _charaView->ToggleAnimationPlayback(true);
                SyncCustomPoseTargets(_charaView->GetCharacter());
            }
            else if (!InspectMode && !_tryOnStanding && _activeClassJobId > 0
                && _config.PreferredEmoteTimelineByJob.TryGetValue(_activeClassJobId, out var savedEmote)
                && savedEmote > 0)
            {
                _customPose.ClearActivePose();
                _activeEmoteTimelineId = savedEmote;
                var ch = _charaView->GetCharacter();
                if (ch != null) BeginBodyEmote(ch, savedEmote);
            }
            else
            {
                _customPose.ClearActivePose();
                _activeEmoteTimelineId = 0;
            }

            RefreshBackground();
            ApplyLighting();
            CalibrateCameraAndApplyPreset(InspectMode || _tryOnStanding ? CameraPreset.HeroicFullBody : _config.CameraPreset);
            if (NeedsPausedEmotePropWarmup)
            {
                ArmPausedEmotePropWarmup();
                _charaView->ToggleAnimationPlayback(false);
            }
            else if (InspectMode || !_tryOnStanding)
            {
                RestorePausedFrame();
            }
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "Aviso ao aplicar estilo inicial ao CharaViewPortrait");
        }
    }

    private void CalibrateCameraAndApplyPreset(CameraPreset preset)
    {
        if (_charaView == null || !_isSetup) return;

        var keepCamera = _userCamera; // ApplyCameraPreset below clears it

        _charaView->ResetCamera();
        _charaView->ImageRotation = 0;

        var chara = _charaView->GetCharacter();
        var defTarget = _charaView->CameraTarget;
        var baseX = chara != null ? chara->GameObject.Position.X : defTarget.X;
        var baseY = chara != null ? chara->GameObject.Position.Y : 0f;
        var baseZ = chara != null ? chara->GameObject.Position.Z : defTarget.Z;

        _baseOrigin = new Vector3(baseX, baseY, baseZ);

        // Camera yaw is world-absolute, but the stage actor isn't always facing the same way (depends on pose/actor
        // placement) — a fixed yaw could frame its back. The game's default CharaView camera (just reset above)
        // always frames the face, so its direction defines "front"; fall back to the actor's own rotation.
        var defCam = _charaView->CameraPosition;
        var dx = defCam.X - defTarget.X;
        var dz = defCam.Z - defTarget.Z;
        var rotYaw = chara != null ? chara->GameObject.Rotation : 0f;
        _frontYaw = dx * dx + dz * dz > 0.01f ? MathF.Atan2(dx, dz) : rotYaw;
        _log.Information($"[Gearlight] Câmera: frente={_frontYaw:F2} rad (câmera padrão), rotação do ator={rotYaw:F2} rad.");

        // Estimate actual standing height from Race + Sex + Tribe + CustomizeData.Height (0..100).
        // Female Au Ra (1.46-1.59m) vs Male Au Ra (2.03-2.17m) and min-height Lalafell (0.87m) differ hugely;
        // using an overestimated height pushed shorter races' feet down toward the bottom pose bar.
        _charHeight = EstimateCharacterHeight(chara, _charaView->Race);

        _cameraCalibrated = true;
        ApplyCameraPreset(preset);

        if (keepCamera != null && (!_tryOnStanding || _holdIsTryOn))
        {
            ApplyCameraSnapshot(keepCamera);
            _userCamera = keepCamera;
        }
        else if (_tryOnStanding)
        {
            _orbitYaw = _frontYaw; // Try On frames the character straight on
            _turntableHomeYaw = _orbitYaw;
            PushSphericalCamera();
        }
    }

    private const float FullBodyCenterOffset = 0.52f;

    private static float EstimateCharacterHeight(Character* chara, uint fallbackRace)
    {
        var race = fallbackRace;
        byte sex = 0;
        byte tribe = 0;
        byte heightByte = 50;
        if (chara != null)
        {
            var cust = chara->DrawData.CustomizeData;
            if (cust.Race is >= 1 and <= 8)
            {
                race = cust.Race;
                sex = cust.Sex;
                tribe = cust.Tribe;
                heightByte = cust.Height;
            }
        }
        var female = sex == 1;
        var highlander = race == 1 && tribe == 2;
        var (minH, maxH) = race switch
        {
            1 when highlander => female ? (1.73f, 1.88f) : (1.85f, 2.00f), // Hyur Highlander
            1                 => female ? (1.57f, 1.70f) : (1.68f, 1.82f), // Hyur Midlander
            2                 => female ? (1.83f, 1.98f) : (1.94f, 2.10f), // Elezen
            3                 => (0.87f, 0.97f),                           // Lalafell
            4                 => female ? (1.50f, 1.62f) : (1.59f, 1.73f), // Miqo'te
            5                 => female ? (1.92f, 2.23f) : (2.13f, 2.30f), // Roegadyn
            6                 => female ? (1.46f, 1.59f) : (2.03f, 2.17f), // Au Ra
            7                 => female ? (1.86f, 2.01f) : (1.96f, 2.13f), // Hrothgar
            8                 => female ? (1.79f, 1.91f) : (1.72f, 1.86f), // Viera
            _                 => (1.60f, 1.70f),
        };
        var t = Math.Clamp(heightByte / 100f, 0f, 1f);
        return minH + (maxH - minH) * t;
    }

    public void ApplyCameraPreset(CameraPreset preset)
    {
        if (!InspectMode) _config.CameraPreset = preset;
        _userCamera = null;
        if (_charaView == null || !_isSetup) return;

        if (!_cameraCalibrated)
        {
            CalibrateCameraAndApplyPreset(preset);
            return;
        }

        _charaView->ImageRotation = 0;
        _panX = 0f;

        // Center character cleanly above the bottom pose/emote bar (lower LookAt target lifts feet off the bottom)
        var centerOffset = FullBodyCenterOffset;
        switch (preset)
        {
            case CameraPreset.HeroicFullBody:
                _orbitYaw = _frontYaw + 0.22f;
                _orbitPitch = 0.02f;
                _cameraZoom = 96f;
                _orbitDistance = _charHeight * 1.58f;
                _panY = _charHeight * centerOffset;
                break;

            case CameraPreset.LowAngleEpic:
                _orbitYaw = _frontYaw + 0.30f;
                _orbitPitch = -0.10f;
                _cameraZoom = 104f;
                _orbitDistance = _charHeight * 1.44f;
                _panY = _charHeight * centerOffset;
                break;

            case CameraPreset.UpperBody:
                _orbitYaw = _frontYaw + 0.14f;
                _orbitPitch = 0.03f;
                _cameraZoom = 152f;
                _orbitDistance = _charHeight * 1.05f;
                _panY = _charHeight * 0.77f;
                break;

            case CameraPreset.WeaponShowcase:
                _orbitYaw = _frontYaw + -0.48f;
                _orbitPitch = -0.02f;
                _cameraZoom = 90f;
                _orbitDistance = _charHeight * 1.52f;
                _panY = _charHeight * centerOffset;
                break;
        }

        _charaView->SetCameraZoom((byte)Math.Clamp((int)_cameraZoom, 0, 200));
        _turntableHomeYaw = _orbitYaw;
        PushSphericalCamera();
    }

    /// <summary>
    /// Puts a scene's pose, emote or .pose file, paused frame and camera back live without rebuilding the stage
    /// (leaving Try On): instant switch with zero loading delay, and emote hand props (cup, book...) come back too —
    /// a rebuild lost them.
    /// </summary>
    public void RestorePoseAndCamera(SavedStageScene scene)
    {
        if (!string.IsNullOrWhiteSpace(scene.CustomPosePath) && File.Exists(scene.CustomPosePath))
        {
            ApplyCustomPoseFile(scene.CustomPosePath, saveAsPreferred: true);
        }
        else if (scene.EmoteTimelineId > 0)
        {
            SetEmoteTimeline(scene.EmoteTimelineId, saveAsPreferred: true);
            if (scene.State.Paused)
            {
                if (_emoteBannerPose > 0)
                {
                    _isPaused = true;
                    _config.PauseAnimation = true;
                    _currentAnimTime = scene.State.PoseTime;
                    ArmPausedEmotePropWarmup();
                }
                else if (_emoteBannerPose == 0 && scene.State.EmoteElapsed > 0.05f)
                {
                    _isPaused = true;
                    _config.PauseAnimation = true;
                    _emoteElapsed = scene.State.EmoteElapsed;
                    _restoreEmoteRemaining = scene.State.EmoteElapsed;
                }
                else
                    SetPaused(true);
            }
        }
        else if (scene.PoseId > 0)
        {
            // Set _isPaused and _currentAnimTime BEFORE SetPose so ForceWeaponAndPoseState inside SetPose already
            // keeps animation playback paused instead of toggling playback on for a frame.
            _isPaused = scene.State.Paused;
            _config.PauseAnimation = scene.State.Paused;
            _currentAnimTime = scene.State.Paused ? scene.State.PoseTime : 0f;
            SetPose(scene.PoseId, saveAsPreferred: true);
            if (scene.State.Paused)
            {
                _isPaused = true;
                _config.PauseAnimation = true;
                _currentAnimTime = scene.State.PoseTime;
                if (scene.State.PoseTime > 0.01f)
                {
                    SetPoseTime(scene.State.PoseTime);
                    _pendingRestorePoseTime = scene.State.PoseTime;
                    _pendingRestorePoseTicks = 30;
                }
                else
                {
                    SetPaused(true);
                }
            }
        }
        ApplyCameraPreset(scene.CameraPreset);
        if (scene.State.Camera is { } cam && _cameraCalibrated)
        {
            ApplyCameraSnapshot(cam);
            _userCamera = cam;
        }
        SetGaze(scene.State.GazeMode, new Vector2(scene.State.GazeX, scene.State.GazeY), scene.State.GazeHead);
        if (_activeClassJobId != 0) StoreJobStage(_activeClassJobId);
        _log.Information($"[Gearlight] RestorePoseAndCamera: pose={scene.PoseId}, emote={scene.EmoteTimelineId}, paused={scene.State.Paused}, time={scene.State.PoseTime:F2}s, tryOn={TryOnCount}.");
    }

    /// <summary>Turns the camera to face the character straight on (keeps distance, height and zoom).</summary>
    public void FaceFront()
    {
        if (_charaView == null || !_isSetup || !_cameraCalibrated) return;
        _orbitYaw = _frontYaw;
        _turntableHomeYaw = _orbitYaw;
        PushSphericalCamera();
    }

    private (Vector3 CamPos, Vector3 TargetPos) ComputeCameraVectors()
    {
        var cosPitch = MathF.Cos(_orbitPitch);
        var sinPitch = MathF.Sin(_orbitPitch);
        var sinYaw = MathF.Sin(_orbitYaw);
        var cosYaw = MathF.Cos(_orbitYaw);

        var rightX = cosYaw;
        var rightZ = -sinYaw;

        var target = new Vector3(
            _baseOrigin.X + rightX * _panX,
            _baseOrigin.Y + _panY,
            _baseOrigin.Z + rightZ * _panX);

        var cam = new Vector3(
            target.X + sinYaw * cosPitch * _orbitDistance,
            target.Y + sinPitch * _orbitDistance,
            target.Z + cosYaw * cosPitch * _orbitDistance);

        return (cam, target);
    }

    private void PushSphericalCamera()
    {
        if (_charaView == null || !_isSetup) return;

        var (cam, target) = ComputeCameraVectors();
        _charaView->ImageRotation = 0;
        _charaView->CameraTarget = new Vector4(target.X, target.Y, target.Z, 0f);
        _charaView->CameraPosition = new Vector4(cam.X, cam.Y, cam.Z, 0f);
        EnforceUprightSceneCamera();
    }

    public void SetStageAspectRatio(float aspect)
    {
        if (aspect > 0.35f && aspect < 4.0f)
        {
            _stageAspect = Math.Clamp(aspect, 0.4f, 3.6f);
            _hasStageAspect = true;
        }
    }

    private void ApplyWeaponVisibilityToCharacter(Character* ch, bool drawn)
    {
        if (ch == null) return;
        ref var mh = ref ch->DrawData.Weapon(DrawDataContainer.WeaponSlot.MainHand);
        ref var oh = ref ch->DrawData.Weapon(DrawDataContainer.WeaponSlot.OffHand);

        ch->DrawData.IsWeaponHidden = !drawn;
        ch->DrawData.HideWeapons(!drawn);
        mh.IsHidden = !drawn;
        if (mh.DrawData.DrawObject != null)
            mh.DrawData.DrawObject->IsVisible = drawn;

        if (oh.ModelId.Id != 0)
        {
            oh.IsHidden = !drawn;
            if (oh.DrawData.DrawObject != null)
                oh.DrawData.DrawObject->IsVisible = drawn;
        }
    }

    private void ForceWeaponAndPoseState(bool logDiag = false, bool reapplyPose = true, bool resetWeaponDraw = false)
    {
        if (_charaView == null || !_isSetup) return;

        var ch = _charaView->GetCharacter();

        // SetPose must run BEFORE weapon draw/visibility overrides because battle stances auto-draw weapons.
        if (reapplyPose && CurrentPortraitPose > 0 && !_customPose.HasActivePose)
        {
            _charaView->SetPose(CurrentPortraitPose);
        }

        _charaView->ToggleGearVisibility(
            EffectiveHeadgearHidden,
            hideWeapon: WeaponHidden,
            EffectiveVisorClosed,
            false);

        if (WeaponHidden && !reapplyPose)
        {
            // hiding the weapon: leave drawn / sheathed alone — re-drawing first played the "take the weapon" movement
            // before it disappeared
        }
        else if (WeaponDrawnNow)
        {
            // On initial scene settle, toggle false -> true so CharaViewPortrait cleanly attaches the weapon into hands.
            // On live pose switches, skip the false pulse so the character doesn't briefly play the draw-weapon motion.
            if (resetWeaponDraw)
                _charaView->ToggleDrawWeapon(false);
            _charaView->ToggleDrawWeapon(true);
        }
        else
        {
            _charaView->ToggleDrawWeapon(false);
        }
        ApplyWeaponVisibilityToCharacter(ch, drawn: !WeaponHidden);

        _charaView->ToggleAnimationPlayback((!InspectMode && _tryOnStanding) || _pausedEmotePropWarmupTicks > 0 ? false : _isPaused);

        if (logDiag && ch != null)
        {
            ref var mh = ref ch->DrawData.Weapon(DrawDataContainer.WeaponSlot.MainHand);
            var mhDraw = mh.DrawData.DrawObject;
            var charaDrawObj = ch->GameObject.DrawObject;
            var charaFlags = charaDrawObj != null ? charaDrawObj->Object.ObjectFlags : 0UL;
            _log.Information(
                $"[Gearlight] Weapon diag (post-apply): SavedMH={_savedMainHand.Id}/{_savedMainHand.Type}/{_savedMainHand.Variant}, " +
                $"CurrMH={mh.ModelId.Id}/{mh.ModelId.Type}/{mh.ModelId.Variant}, " +
                $"CharaFlags=0x{charaFlags:X}, MH.Flags=0x{(mhDraw != null ? mhDraw->Object.ObjectFlags : 0):X}, " +
                $"MH.Vis={(mhDraw != null ? mhDraw->IsVisible : false)}, MH.State={mh.State}, IsWepHidden={ch->DrawData.IsWeaponHidden}");

            // Which timeline drives each animation slot (0 = body, 2 = face/expression): helps diagnose poses whose face
            // (e.g. a battle stance shout) doesn't show on the stage.
            var seq = &ch->Timeline.TimelineSequencer;
            var slots = new List<string>();
            for (uint s = 0; s < 14; s++)
            {
                var tl = seq->GetSlotTimeline(s);
                if (tl != 0) slots.Add($"{s}:{tl}({_gameData.GetActionTimelineKey(tl)})");
            }
            _log.Information($"[Gearlight] Timeline slots: pose={_activePoseId}, expr={_expressionId}, facial={_facialTimelineId} -> [{string.Join(", ", slots)}]");
        }
    }

    /// <summary>
    /// Directly writes Position, LookAtVector, strictly vertical Up vector (0,1,0), and widescreen AspectRatio
    /// onto the native Scene/Render Camera so the 3D showcase fills 100% of the wide center panel with zero distortion or clipping!
    /// </summary>
    private void EnforceUprightSceneCamera()
    {
        if (_charaView == null || !_isSetup) return;

        _charaView->ImageRotation = 0;
        var sceneCam = _charaView->Camera;
        if (sceneCam == null) return;

        var (cam, target) = ComputeCameraVectors();
        sceneCam->Position = cam;
        sceneCam->LookAtVector = target;
        sceneCam->Vector_1 = new Vector3(0f, 1f, 0f);

        var rc = sceneCam->RenderCamera;
        var renderAspect = UsesSplitHeroColumn ? ActiveHeroAspect : _stageAspect;
        if (_config.WidescreenStage && rc != null && renderAspect > 0.55f && renderAspect < 2.4f)
        {
            rc->AspectRatio = renderAspect;
            if (MathF.Abs(rc->ProjectionMatrix.M22) > 0.001f)
                rc->ProjectionMatrix.M11 = rc->ProjectionMatrix.M22 / renderAspect;
            if (MathF.Abs(rc->ProjectionMatrix2.M22) > 0.001f)
                rc->ProjectionMatrix2.M11 = rc->ProjectionMatrix2.M22 / renderAspect;
        }
    }

    public void Orbit(float deltaYaw, float deltaPitch)
    {
        if (_charaView == null || !IsReady) return;
        _orbitYaw -= deltaYaw;
        _lastManualOrbitUtc = DateTime.UtcNow;
        _turntableHomeYaw = _orbitYaw;
        _orbitPitch = Math.Clamp(_orbitPitch + deltaPitch, -0.78f, 0.88f);
        PushSphericalCamera();
        _userCamera = CaptureCamera();
    }

    public void Pan(float deltaX, float deltaY)
    {
        if (_charaView == null || !IsReady) return;
        var scale = Math.Max(0.4f, _orbitDistance * 0.45f);
        _panX = Math.Clamp(_panX + deltaX * scale, -1.2f, 1.2f);
        _panY = Math.Clamp(_panY + deltaY * scale, 0.05f, _charHeight * 1.35f);
        PushSphericalCamera();
        _userCamera = CaptureCamera();
    }

    public void Zoom(float deltaDistance)
    {
        // Examining through the game's window in orthographic mode (no showcase perspective camera):
        // the wheel zooms Examine's OrthoHeight directly. In Showcase perspective mode, let the wheel drive
        // _cameraZoom + _orbitDistance natively so Examine matches CharaViewPortrait 1:1.
        if (InspectMode && _gameInspectReady && !_inspectShowcaseHasCamera)
        {
            _gameInspectZoom = Math.Clamp(_gameInspectZoom * MathF.Exp(-deltaDistance * 1.2f), 0.45f, 4.0f);
            return;
        }
        if (_charaView == null || !IsReady) return;
        // Adjust both native CameraZoom (0..200) and orbit distance smoothly on mouse wheel!
        _cameraZoom = Math.Clamp(_cameraZoom - deltaDistance * 36f, 0f, 195f);
        _charaView->SetCameraZoom((byte)Math.Clamp((int)_cameraZoom, 0, 200));

        var minDist = Math.Max(0.45f, _charHeight * 0.65f);
        var maxDist = Math.Max(2.8f, _charHeight * 3.0f);
        _orbitDistance = Math.Clamp(_orbitDistance + deltaDistance * (_charHeight * 0.35f), minDist, maxDist);
        PushSphericalCamera();
        _userCamera = CaptureCamera();
    }

    public void ResetCamera()
    {
        ApplyCameraPreset(_config.CameraPreset);
    }

    /// <summary>Try On → Glamourer: the look on the player's own character (see ModIntegrationService).</summary>
    public int ApplyLookWithGlamourer(IEnumerable<(int Slot, uint ItemId, byte Stain0, byte Stain1)> pieces)
        => _modIntegration.ApplyLookWithGlamourer(pieces);

    private bool _tryOnStanding;
    private bool _skipShutdownSave;

    /// <summary>The scene on stage is temporary (Try On) and the real one was already put back: don't save on shutdown.</summary>
    public void SkipShutdownSave() => _skipShutdownSave = true;

    /// <summary>
    /// Try On's temporary standing pose + straight-on camera: kept through stage rebuilds (weapon try-ons rebuild the
    /// stage, which otherwise loads the job's saved pose / emote / .pose). Ends when the user picks a pose themselves.
    /// </summary>
    public void SetTryOnStanding(bool on) => _tryOnStanding = on;

    public void SetPose(ushort bannerTimelineId, bool saveAsPreferred = true)
    {
        if (saveAsPreferred) _tryOnStanding = false; // the user picked a pose
        _pausedEmotePropWarmupTicks = 0;
        _pendingRestorePoseTicks = 0;
        _emotePropRestartTicks = 0;
        _holdEndPose = 0; _hePose = 0; _chainedPose = 0; // picking a pose (even the same one) plays it again
        if (_activeEmoteTimelineId != 0 && _charaView != null && IsReady)
            StopBodyEmote(_charaView->GetCharacter(), _activeEmoteTimelineId);
        _activePoseId = bannerTimelineId;
        _activeEmoteTimelineId = 0;
        _emoteBannerPose = 0;
        _emoteDrawsWeapon = false;
        _customPose.ClearActivePose();

        if (saveAsPreferred && _activeClassJobId > 0)
        {
            _config.PreferredPoseByJob[_activeClassJobId] = bannerTimelineId;
            _config.PreferredCustomPosePathByJob.Remove(_activeClassJobId);
            _config.PreferredEmoteTimelineByJob.Remove(_activeClassJobId);
            _config.Save();
        }

        if (_charaView != null && IsReady)
        {
            var ch = _charaView->GetCharacter();
            if (ch != null)
            {
                if (ch->Mode is CharacterModes.EmoteLoop or CharacterModes.InPositionLoop || ch->EmoteController.IsEmoting())
                    StopBodyEmote(ch, 0);
                ch->Timeline.BaseOverride = 0;
            }
            ForceWeaponAndPoseState(reapplyPose: true);
        }
    }

    public void SetEmoteTimeline(ushort actionTimelineId, bool saveAsPreferred = true)
    {
        if (saveAsPreferred) _tryOnStanding = false;
        _pausedEmotePropWarmupTicks = 0;
        _pendingRestorePoseTicks = 0;
        _emotePropRestartTicks = 0;
        _customPose.ClearActivePose();
        var prevEmote = _activeEmoteTimelineId;
        _activeEmoteTimelineId = actionTimelineId;
        _isPaused = false;
        _config.PauseAnimation = false;
        _emoteElapsed = 0f;
        _restoreEmoteRemaining = 0f;

        if (saveAsPreferred && _activeClassJobId > 0)
        {
            _config.PreferredEmoteTimelineByJob[_activeClassJobId] = actionTimelineId;
            _config.PreferredCustomPosePathByJob.Remove(_activeClassJobId);
            _config.Save();
        }

        if (_charaView != null && IsReady)
        {
            _charaView->ToggleAnimationPlayback(false);
            var ch = _charaView->GetCharacter();
            if (ch != null)
            {
                var wasController = _emoteViaController && _emoteBannerPose == 0;
                if (prevEmote != 0 || ch->Mode is CharacterModes.EmoteLoop or CharacterModes.InPositionLoop || ch->EmoteController.IsEmoting())
                    StopBodyEmote(ch, prevEmote);
                BeginBodyEmote(ch, actionTimelineId, wasController);
            }
        }
    }

    private bool _emoteViaController;

    // One-shot portrait poses are looped by the preview. Draw Weapon (event_bt_active, ~1.7 s) restarting looked
    // wrong, so when its body timeline ends it moves on to its follow-up pose instead.
    private ushort _holdEndPose;   // pose currently held on its last frame (0 = none)
    private ushort _hePose;
    private float _hePrev, _heMax;
    private bool _heOneShot;
    // One-shot poses the game follows with another animation (world /draw: event_bt_active -> b_pose01_start/loop,
    // which is portrait pose 9 = emote 93). The chosen pose stays the saved one; the follow-up only plays after it.
    private static readonly Dictionary<ushort, ushort> PoseFollowUps = new() { [122] = 9 };
    private ushort _chainedPose;

    private void HoldOneShotPoseEnd(Character* ch)
    {
        var pose = CurrentPortraitPose;
        if (ch == null || pose == 0 || _isPaused || _activeEmoteTimelineId != 0 || _customPose.HasActivePose)
        {
            if (pose != _holdEndPose) _holdEndPose = 0;
            _hePose = 0;
            return;
        }
        if (_holdEndPose == pose) return;
        // Other one-shot poses (Joy…) keep repeating like the game's portrait preview; only poses with a follow-up
        // are tracked.
        if (_chainedPose != 0 || !PoseFollowUps.ContainsKey(pose)) { _hePose = 0; return; }
        if (_hePose != pose) { _hePose = pose; _hePrev = _heMax = 0f; _heOneShot = false; }

        // A one-shot ends (the body slot is empty for a frame) before the preview starts it again; that is when the
        // follow-up starts. (ActionTimeline.IsLoop didn't tell them apart: event_bt_active reads as a loop.)
        var body = ch->Timeline.TimelineSequencer.GetSlotTimeline(0);
        var t = _charaView->GetAnimationTime();
        if (body != 0)
        {
            _heOneShot = true; // seen playing
            if (t > _heMax) _heMax = t;
        }
        else if (_heOneShot && _heMax > 0.5f && PoseFollowUps.TryGetValue(pose, out var next))
        {
            // like the game: after /draw's weapon draw the character settles into its battle stance (b_pose01)
            _chainedPose = next;
            _charaView->SetPose(next);
            if (!_weaponHidden) _charaView->ToggleDrawWeapon(true);
            _hePose = 0;
            _log.Information($"[Gearlight] Pose {pose} terminou: seguindo para a pose {next}.");
        }
        _hePrev = t;
    }

    /// <summary>
    /// Plays a body emote the way /emote does: EmoteController.PlayEmote (intro + loop + face/upper-body layers), built
    /// with the game's own PlayEmoteOption vtable, no target and DisableLogMessage (no "You dance." in chat). Falls back
    /// to BaseOverride + raw timeline playback if the controller refuses.
    /// </summary>
    private ushort _emoteBannerPose; // portrait pose playing the active emote (0 = emote controller path)
    private bool _emoteDrawsWeapon;  // the active emote draws the weapon (Emote.DrawsWeapon): keep it drawn meanwhile

    /// <summary>Weapon drawn on the stage: the user's choice for poses that allow weapons, or whether the emote itself draws the weapon.</summary>
    private bool WeaponDrawnNow => _activeEmoteTimelineId != 0
        ? _emoteDrawsWeapon
        : (InspectMode ? _inspectWeaponDrawn : _weaponDrawn)
          && (_activePoseId == 0 || _gameData.BannerPoseAllowsWeaponDraw(_activePoseId));

    /// <summary>Portrait pose currently driving the body: the emote's own pose while one is active, else the chosen pose.</summary>
    private ushort CurrentPortraitPose => InspectMode && _inspectShowcaseActive
        ? (_activeEmoteTimelineId != 0 ? _emoteBannerPose : _inspectShowcasePose)
        : !InspectMode && _tryOnStanding ? (ushort)1
        : _activeEmoteTimelineId != 0 ? _emoteBannerPose
        : _chainedPose != 0 ? _chainedPose : _activePoseId;

    /// <summary>
    /// Starts a body emote. Emotes that exist as portrait poses (most of them, e.g. /blowkiss = pose 36) are played
    /// with SetPose: the portrait system loops them natively. Driving them through EmoteController on the stage actor
    /// fought the portrait pose (one-shots were cancelled on the next frame). The rest use the emote controller.
    /// </summary>
    private void BeginBodyEmote(Character* ch, ushort timelineId, bool wasController = false)
    {
        var emoteId = _gameData.GetEmoteIdForTimeline(timelineId);
        _emoteBannerPose = emoteId != 0 ? _gameData.GetBannerPoseForEmote(emoteId) : (ushort)0;
        _emoteDrawsWeapon = emoteId != 0 && _gameData.EmoteDrawsWeapon(emoteId);
        _emoteSlot = -1;
        _emoteReplayCooldown = 0;
        _emotePlayedFrames = 0;
        _emoteCtrlAttempted = false;
        if (_emoteBannerPose != 0)
        {
            _emoteViaController = false;
            ch->Timeline.BaseOverride = 0;
            if (!_weaponHidden && !_emoteDrawsWeapon)
                _charaView->ToggleDrawWeapon(false);
            _charaView->SetPose(_emoteBannerPose);
            // Emotes that draw the weapon (e.g. Draw Weapon) loop a draw animation: with the stage's weapon sheathed
            // the preview put it away again mid-loop (battle_end), restarting the emote over and over.
            if (!_weaponHidden && _emoteDrawsWeapon)
                _charaView->ToggleDrawWeapon(true);
            return;
        }
        // Non-banner body emote (played via EmoteController / TimelineSequencer): sheath the weapon first when the
        // emote doesn't draw it so Standing 1 doesn't flash a brief weapon-draw reach before PlayEmote takes over.
        ch->Timeline.BaseOverride = 0;
        if (!_emoteDrawsWeapon)
            _charaView->ToggleDrawWeapon(false);
        if (wasController)
        {
            // Already in neutral Standing 1 from the previous controller emote: switch directly without re-running SetPose(1).
            _emoteViaController = true;
            var ok = emoteId != 0 && PlayEmoteById(ch, (ushort)emoteId);
            _emoteCtrlAttempted = ok;
            _emoteReplayCooldown = ok ? 10 : 1;
            return;
        }
        // Coming from a banner emote (e.g. Drink Tea) or animated pose (e.g. Battle Stance): put CharaViewPortrait into
        // neutral Standing 1 first so the old pose doesn't keep looping over it or respawning props, then launch 2 frames later.
        _charaView->SetPose(1);
        _emoteViaController = true;
        _emoteReplayCooldown = 2;
    }

    /// <summary>EmoteController.PlayEmote with the game's own option vtable, no target, no chat log line.</summary>
    private bool PlayEmoteById(Character* ch, ushort emoteId)
    {
        try
        {
            var options = new EmoteController.PlayEmoteOption
            {
                VirtualTable = EmoteController.PlayEmoteOption.StaticVirtualTablePointer,
                TargetId = 0xE0000000,
                DisableLogMessage = true,
            };
            if (options.VirtualTable != null && ch->EmoteController.PlayEmote(emoteId, &options))
                return true;
            _log.Information($"[Gearlight] PlayEmote({emoteId}) recusado pelo jogo (vtable={(nint)options.VirtualTable:X}).");
        }
        catch (Exception ex)
        {
            _log.Warning(ex, $"[Gearlight] PlayEmote({emoteId}) falhou.");
        }
        return false;
    }

    private void StartBodyEmote(Character* ch, ushort timelineId)
    {
        _emoteViaController = false;
        var emoteId = _gameData.GetEmoteIdForTimeline(timelineId);
        if (emoteId != 0 && PlayEmoteById(ch, (ushort)emoteId))
        {
            ch->Timeline.BaseOverride = 0;
            _emoteViaController = true;
            _emoteCtrlAttempted = true;
            return;
        }

        ch->Timeline.BaseOverride = timelineId;
        ch->Timeline.TimelineSequencer.PlayTimeline(timelineId, null);
    }

    private int _emoteSlot = -1;
    private int _emoteReplayCooldown;
    private int _emotePlayedFrames;
    private bool _emoteCtrlAttempted;


    /// <summary>
    /// Keeps the body emote playing on the stage actor. The portrait pose drives the base slot, so BaseOverride alone
    /// isn't enough: the timeline is played through the sequencer, its slot discovered at runtime, and one-shot emotes
    /// are replayed when they end (paused stages are left alone so the frozen frame stays).
    /// </summary>
    private void EnforceBodyEmote(Character* ch)
    {
        var id = _activeEmoteTimelineId;
        if (id == 0 || _emoteBannerPose != 0 || (_isPaused && _restoreEmoteRemaining <= 0f)) return;

        if (_emoteViaController)
        {
            // One-shot emotes (/wave, /blowkiss) end; looping ones (/dance) keep IsEmoting() true. A finished emote
            // is replayed on the very next frame (waiting showed the portrait pose in between); the cooldown only
            // throttles retries when the game refuses to start it.
            // "Playing" = ANY timeline slot (0..13) runs one of THIS emote's timelines (some emotes like Blow Bubbles
            // use slot 1/2 rather than slot 0). Checking every slot prevents cutting off non-slot-0 emotes mid-animation.
            var tlSet = _gameData.GetEmoteTimelineSet(id);
            var ours = false;
            var seqCtrl = &ch->Timeline.TimelineSequencer;
            for (uint s = 0; s < 14; s++)
            {
                var cur = (ushort)seqCtrl->GetSlotTimeline(s);
                if (cur != 0 && tlSet.Contains(cur)) { ours = true; break; }
            }
            var wantEmoteId = _gameData.GetEmoteIdForTimeline(id);
            if (ch->EmoteController.IsEmoting() && (ours || (wantEmoteId != 0 && ch->EmoteController.EmoteId == wantEmoteId)))
            {
                _emotePlayedFrames++;
                _emoteReplayCooldown = 0;
                return;
            }
            // Ended after really playing: replay at once (no pose flash). Cut off right away / refused: wait a bit.
            var endedNaturally = _emotePlayedFrames > 10;
            var cancelledImmediately = _emoteCtrlAttempted && _emotePlayedFrames <= 3 && ch->Mode == CharacterModes.Normal;
            _emotePlayedFrames = 0;
            if (cancelledImmediately)
            {
                // CharaViewPortrait's Pose 1 cancels one-shot emotes when Mode == Normal (e.g. Blown Away):
                // switch to EmoteLoop + BaseOverride + PlayTimeline so CharaViewPortrait stops resetting slot 0 to idle.
                _emoteCtrlAttempted = false;
                _emoteViaController = false;
                ch->SetMode(CharacterModes.EmoteLoop, 0);
                ch->Timeline.BaseOverride = id;
                ch->Timeline.TimelineSequencer.PlayTimeline(id, null);
                _emoteReplayCooldown = 15;
                return;
            }
            if (!endedNaturally && _emoteReplayCooldown > 0) { _emoteReplayCooldown--; return; }

            StartBodyEmote(ch, id);
            _emoteReplayCooldown = 20;
            return;
        }

        var seq = &ch->Timeline.TimelineSequencer;
        if (_emoteSlot >= 0 && seq->GetSlotTimeline((uint)_emoteSlot) == id) return;

        for (uint s = 0; s < 14; s++)
        {
            if (seq->GetSlotTimeline(s) != id) continue;
            _emoteSlot = (int)s;
            return;
        }

        if (_emoteReplayCooldown > 0)
        {
            _emoteReplayCooldown--;
            return;
        }

        seq->PlayTimeline(id, null);
        _emoteReplayCooldown = 15;
    }

    private void StopBodyEmote(Character* ch, ushort timelineId)
    {
        if (ch == null) return;
        _emoteViaController = false;
        ch->Timeline.BaseOverride = 0;
        // Persistent emotes (Ranger poses, dances, /sit, /read...) put the character in EmoteLoop / InPositionLoop:
        // SetMode(Normal, 0) exits the emote loop cleanly so CharaViewPortrait.SetPose works immediately again.
        if (ch->Mode is CharacterModes.EmoteLoop or CharacterModes.InPositionLoop || ch->EmoteController.IsEmoting())
        {
            ch->SetMode(CharacterModes.Normal, 0);
            ch->EmoteController.EmoteId = 0;
        }
        var seq = &ch->Timeline.TimelineSequencer;
        var tlSet = timelineId != 0 ? _gameData.GetEmoteTimelineSet(timelineId) : null;
        for (uint s = 0; s < 14; s++)
        {
            var cur = (ushort)seq->GetSlotTimeline(s);
            if (cur != 0 && (cur == timelineId || (tlSet != null && tlSet.Contains(cur))))
                seq->SetSlotTimeline(s, 0);
        }
        _emoteSlot = -1;
        _emotePlayedFrames = 0;
        _emoteReplayCooldown = 0;
    }

    public bool ApplyCustomPoseFile(string filePath, bool saveAsPreferred = true)
    {
        if (!_customPose.LoadPoseFile(filePath)) return false;
        if (saveAsPreferred) _tryOnStanding = false;
        _pausedEmotePropWarmupTicks = 0;


        _activeEmoteTimelineId = 0;
        if (saveAsPreferred && _activeClassJobId > 0)
        {
            _config.PreferredCustomPosePathByJob[_activeClassJobId] = filePath;
            _config.PreferredEmoteTimelineByJob.Remove(_activeClassJobId);
            _config.Save();
        }

        if (_charaView != null && IsReady)
        {
            var ch = _charaView->GetCharacter();
            if (ch != null) ch->Timeline.BaseOverride = 0;
            _charaView->ToggleAnimationPlayback(true);
            SyncCustomPoseTargets(ch);
        }

        return true;
    }

    public void ClearCustomPose()
    {
        _customPose.ClearActivePose();
        if (_activeClassJobId > 0)
        {
            _config.PreferredCustomPosePathByJob.Remove(_activeClassJobId);
            _config.Save();
        }

        if (_charaView != null && IsReady)
        {
            ForceWeaponAndPoseState(reapplyPose: true);
        }
    }

    /// <summary>
    /// While materia is extracted: the stage actor copies the player's bones from the world every frame, so it shows
    /// the extraction movement (the CharaView actor never plays action animations itself, only portrait poses / emotes).
    /// </summary>
    // Live pose timing: it blends in when the extraction starts, keeps following the character after the task ends
    // until it is back in the stance it had before (the game's "finish" animation runs a little longer — stopping at the
    // task's end looked abrupt), then blends back to the stage's own pose.
    private float _liveWeight;
    private float _liveAfter;          // seconds since the extraction task ended
    private ushort _liveIdleTimeline;  // the character's body timeline right before the extraction
    private bool _liveSawAction;       // the character left that stance at least once (the animation really started)
    private bool _liveArmed;           // a repair was just sent: waiting for the character's animation to start
    private const float LiveBlendIn = 0.25f, LiveBlendOut = 0.6f, LiveMaxAfter = 4f; // a failed meld animates longer

    private static CharacterBase* AsCharacterBase(DrawObject* d)
        => d != null && d->Object.GetObjectType() == ObjectType.CharacterBase ? (CharacterBase*)d : null;

    /// <param name="extracting">A materia action is running: copy the bones right away.</param>
    /// <param name="armedForAction">An action that may animate was just sent (repair): copy the bones only once the
    /// character's body timeline leaves its stance, so nothing changes on the stage if no animation plays.</param>
    public void SetLivePoseFromPlayer(bool extracting, bool armedForAction = false)
    {
        var lp = _objectTable.LocalPlayer;
        var world = lp != null && lp.Address != nint.Zero ? (Character*)lp.Address : null;
        var body = world != null ? AsCharacterBase(world->GameObject.DrawObject) : null;
        if (body == null || !IsReady || InspectMode)
        {
            if (_customPose.HasLiveSource) _customPose.SetLiveSource(null);
            SetPosePropHidden(false);
            _liveWeight = 0f;
            return;
        }

        var dt = Math.Clamp(ImGui.GetIO().DeltaTime, 0f, 0.1f);
        var worldBody = (ushort)world->Timeline.TimelineSequencer.GetSlotTimeline(0);
        if (!armedForAction) _liveArmed = false;
        else if (!extracting && !_customPose.HasLiveSource)
        {
            if (!_liveArmed)
            {
                _liveArmed = true;
                _liveIdleTimeline = worldBody; // the stance before the action
                return;
            }
            if (worldBody == _liveIdleTimeline) return; // not animating (yet): the stage keeps its own pose
            _liveSawAction = true;
            _liveAfter = 0f;
            _log.Information($"[Gearlight] Palco: copiando os ossos do personagem (reparo, timeline {worldBody}, postura {_liveIdleTimeline}).");
            _customPose.SetLiveSource(body, 0f, null); // starts at weight 0, blended in below
        }
        bool follow;
        if (extracting)
        {
            if (!_customPose.HasLiveSource)
            {
                _liveIdleTimeline = worldBody; // the stance it will come back to
                _liveSawAction = false;
                _log.Information($"[Gearlight] Palco: copiando os ossos do personagem (ação de matéria, postura inicial {worldBody}).");
            }
            _liveAfter = 0f;
            follow = true;
            if (worldBody != _liveIdleTimeline) _liveSawAction = true;
        }
        else
        {
            if (!_customPose.HasLiveSource) return;
            _liveAfter += dt;
            if (worldBody != _liveIdleTimeline) _liveSawAction = true;
            // keep following while the character is still animating (not back in its stance) — and, when the task
            // ended before the animation even started (a meld can), wait up to 2 s for it — within the safety limit
            follow = _liveAfter < LiveMaxAfter && (worldBody != _liveIdleTimeline || (!_liveSawAction && _liveAfter < 2f));
        }

        _liveWeight = follow
            ? MathF.Min(1f, _liveWeight + dt / LiveBlendIn)
            : MathF.Max(0f, _liveWeight - dt / LiveBlendOut);

        // the stage pose's hand prop (e.g. "Paint It"'s brush) sits in the third weapon slot: hide it while the
        // stage copies the materia action, show it again after
        var propToHide = SetPosePropHidden(follow || _liveWeight > 0f);

        if (!follow && _liveWeight <= 0f)
        {
            SetPosePropHidden(false);
            _customPose.SetLiveSource(null);
            _log.Information($"[Gearlight] Palco: cópia dos ossos terminada ({_liveAfter:F1} s depois do fim da extração).");
            return;
        }
        _customPose.SetLiveSource(body, SmoothStep(_liveWeight), propToHide);
    }

    private static float SmoothStep(float x) => x * x * (3f - 2f * x);

    private bool _posePropHidden;
    private FFXIVClientStructs.FFXIV.Common.Math.Vector3 _savedPropScale = new(1f, 1f, 1f);
    private bool _hasSavedPropScale;

    private FFXIVClientStructs.FFXIV.Client.Graphics.Scene.DrawObject* SetPosePropHidden(bool hidden)
    {
        if (_charaView == null) return null;
        var ch = _charaView->GetCharacter();
        if (ch == null) return null;

        // System/Unk weapon slot (slot 2): emote hand props like "Paint It"'s brush (do not touch MainHand/OffHand weapons).
        ref var propSlot = ref ch->DrawData.Weapon((DrawDataContainer.WeaponSlot)2);
        var prop = propSlot.DrawData.DrawObject;
        if (hidden)
        {
            if (prop != null)
            {
                if (!_hasSavedPropScale)
                {
                    var curScale = prop->Object.Scale;
                    _savedPropScale = (curScale.X > 0.01f || curScale.Y > 0.01f || curScale.Z > 0.01f)
                        ? curScale
                        : new FFXIVClientStructs.FFXIV.Common.Math.Vector3(1f, 1f, 1f);
                    _hasSavedPropScale = true;
                }
                propSlot.IsHidden = true;
                prop->IsVisible = false;
                prop->Object.Scale = new FFXIVClientStructs.FFXIV.Common.Math.Vector3(0f, 0f, 0f);
            }
            _posePropHidden = true;
            return prop;
        }
        else if (_posePropHidden)
        {
            propSlot.IsHidden = false;
            if (prop != null)
            {
                prop->Object.Scale = _hasSavedPropScale
                    ? _savedPropScale
                    : new FFXIVClientStructs.FFXIV.Common.Math.Vector3(1f, 1f, 1f);
                prop->IsVisible = true;
            }
            _hasSavedPropScale = false;
            _posePropHidden = false;
        }
        return null;
    }

    private void SyncCustomPoseTargets(Character* ch)
    {
        var body = ch != null ? AsCharacterBase(ch->GameObject.DrawObject) : null;
        if (ch == null || body == null)
        {
            _customPose.ClearTargetCharacterBase();
            return;
        }

        var mhDraw = AsCharacterBase(ch->DrawData.Weapon(DrawDataContainer.WeaponSlot.MainHand).DrawData.DrawObject);
        var ohDraw = AsCharacterBase(ch->DrawData.Weapon(DrawDataContainer.WeaponSlot.OffHand).DrawData.DrawObject);
        _customPose.SetTargetCharacterBase(
            body,
            mhDraw,
            ohDraw,
            _config.CustomPoseApplyPosition,
            _config.CustomPoseApplyScale);
    }

    public void SetPoseTime(float seconds)
    {
        if (_charaView == null || !IsReady) return;
        _pausedEmotePropWarmupTicks = 0;
        _pendingRestorePoseTicks = 0;
        _isPaused = true;
        _config.PauseAnimation = true;
        _charaView->SetPoseTimed(CurrentPortraitPose, Math.Max(0f, seconds));
        _charaView->ToggleAnimationPlayback(true);
        _currentAnimTime = seconds;
    }

    /// <summary>
    /// CharaViewPortrait::ToggleAnimationPlayback only applies immediately when the character timeline is ready; otherwise it just
    /// stores a pending request (+0x407/+0x408) that only the vanilla agent update consumes — so a click could be silently lost.
    /// Re-sync every frame until the real state (IsAnimationPaused) matches what we want.
    /// </summary>
    private void EnforceAnimationPauseState()
    {
        if (_charaView == null) return;

        var wantPaused = (_isPaused && _restoreEmoteRemaining <= 0f) || _customPose.HasActivePose
                         || (_holdEndPose != 0 && _holdEndPose == CurrentPortraitPose && _activeEmoteTimelineId == 0);
        if ((!InspectMode && _tryOnStanding) || _pausedEmotePropWarmupTicks > 0) wantPaused = false;
        // Examine showcase: our hidden actor must animate (its bones drive the game's Examine actor), whatever the
        // user's own pause state is; paused non-banner emotes replay until _restoreEmoteRemaining hits 0, then pause.
        if (InspectMode && _inspectShowcaseActive) wantPaused = _showcasePaused && _restoreEmoteRemaining <= 0f;
        // "Resume" on the portrait restarts its pose timeline, which cancels a running emote (one-shots like
        // /blowkiss were cut on the next frame). While an emote is active and we want playback, leave it alone —
        // SetPaused(false) already resumes explicitly.
        if (!wantPaused && _activeEmoteTimelineId != 0) { _pauseSyncCooldown = 0; return; }
        if (_charaView->IsAnimationPaused() == wantPaused)
        {
            _pauseSyncCooldown = 0;
            return;
        }

        if (_pauseSyncCooldown > 0)
        {
            _pauseSyncCooldown--;
            return;
        }

        _charaView->ToggleAnimationPlayback(wantPaused);
        _pauseSyncCooldown = 3;
    }

    private StageSceneSnapshot CaptureCamera() => new()
    {
        OrbitYaw = _orbitYaw - _frontYaw,
        OrbitPitch = _orbitPitch,
        OrbitDistanceRatio = _orbitDistance / Math.Max(0.3f, _charHeight),
        CameraZoom = _cameraZoom,
        PanX = _panX,
        PanYRatio = _panY / Math.Max(0.3f, _charHeight),
    };

    private void ApplyCameraSnapshot(StageSceneSnapshot c)
    {
        if (_charaView == null) return;
        _orbitYaw = _frontYaw + WrapAngle(c.OrbitYaw);
        _orbitPitch = Math.Clamp(c.OrbitPitch, -0.78f, 0.88f);
        _orbitDistance = Math.Clamp(c.OrbitDistanceRatio * _charHeight, Math.Max(0.45f, _charHeight * 0.65f), Math.Max(2.8f, _charHeight * 3.0f));
        _cameraZoom = Math.Clamp(c.CameraZoom, 0f, 195f);
        _panX = Math.Clamp(c.PanX, -1.2f, 1.2f);
        _panY = Math.Clamp(c.PanYRatio * _charHeight, 0.05f, _charHeight * 1.35f);
        _charaView->SetCameraZoom((byte)Math.Clamp((int)_cameraZoom, 0, 200));
        _turntableHomeYaw = _orbitYaw;
        PushSphericalCamera();
    }

    /// <summary>Persists camera + exact paused frame so the scene survives plugin reloads and game restarts.</summary>
    private void SaveSceneSnapshot()
    {
        if (InspectMode || _tryOnStanding) return; // the scene on stage is someone else's or Try On's temporary stance
        var snap = _userCamera != null ? CaptureCamera() : new StageSceneSnapshot();
        snap.PoseTime = _currentAnimTime;
        snap.EmoteElapsed = _emoteElapsed;
        _config.SavedScene = snap;
        StoreJobStage(_stageJobId);
        _config.Save();
    }

    /// <summary>
    /// Saves the outgoing job's stage look and loads the incoming one. A job seen for the first time inherits the
    /// current look (lighting, camera, weapon...) but starts unpaused and with a neutral face, since its pose is different.
    /// </summary>
    private void SwitchJobStage(uint job)
    {
        if (job == 0 || job == _stageJobId) return;

        if (_stageJobId != 0) StoreJobStage(_stageJobId);

        if (_config.StageByJob.TryGetValue(job, out var s))
        {
            _expressionId = s.ExpressionId;
            _facialTimelineId = s.FacialEmoteTimelineId;
            _isPaused = s.Paused;
            _currentAnimTime = s.PoseTime;
            _emoteElapsed = s.EmoteElapsed;
            _weaponDrawn = s.WeaponDrawn;
            _weaponHidden = s.WeaponHidden;
            _userCamera = s.Camera;
            if (s.CameraPreset.HasValue) _config.CameraPreset = s.CameraPreset.Value;
            _config.Lighting = s.Lighting;
            _config.UseHeadgearOverride = s.UseHeadgearOverride;
            _config.HideHeadgearOverride = s.HideHeadgearOverride;
            _config.CloseVisorOverride = s.CloseVisorOverride;
            _gazeMode = s.GazeMode;
            _gazeManual = new Vector2(s.GazeX, s.GazeY);
            _gazeHead = s.GazeHead;
            _sceneLocked = s.Locked;
        }
        else
        {
            // a job seen for the first time: neutral face (an expression only fits the pose it was picked for)
            _expressionId = 0;
            _sceneLocked = false;
            _facialTimelineId = 0;
            if (_stageJobId != 0)
            {
                _isPaused = false;
                _currentAnimTime = 0f;
                _emoteElapsed = 0f;
            }
            // else: very first job of the session keeps the rest of the legacy global state restored from SavedScene.
        }

        _restoreEmoteRemaining = 0f;
        _facialSlot = -1;
        _config.SelectedExpressionId = _expressionId;
        _config.SelectedFacialEmoteTimelineId = _facialTimelineId;
        _config.PauseAnimation = _isPaused;
        _config.AutoDrawWeapon = _weaponDrawn;
        _stageJobId = job;
        StoreJobStage(job);
        _config.Save();
    }

    /// <summary>Snapshot of the current stage (active job) as a named scene.</summary>
    public SavedStageScene? CaptureScene(string name, bool persist = true)
    {
        var job = _activeClassJobId;
        if (job == 0) return null;
        if (persist) StoreJobStage(job);
        // When persist=true during _tryOnStanding (e.g. Examine -> Copy Glamour sets TryOnStanding before
        // EnterTryOnMode calls CaptureScene), StoreJobStage above is a no-op so _config.StageByJob still holds the
        // job's real saved scene (including paused emote/pose time). Always read that instead of the temporary Standing 1 state!
        var st = persist && _config.StageByJob.TryGetValue(job, out var stored)
            ? stored
            : BuildJobStageState(job);
        var poseId = _config.PreferredPoseByJob.TryGetValue(job, out var prefPose) && prefPose > 0
            ? prefPose
            : (_tryOnStanding && _config.AutoBattleStance
                ? _gameData.GetDefaultBattlePose(job)
                : _activePoseId);
        return new SavedStageScene
        {
            Name = name,
            ClassJobId = job,
            PoseId = poseId,
            EmoteTimelineId = _config.PreferredEmoteTimelineByJob.GetValueOrDefault(job),
            CustomPosePath = _config.PreferredCustomPosePathByJob.GetValueOrDefault(job),
            CameraPreset = _config.CameraPreset,
            State = Clone(st),
            Background = JobBackgroundChoice.Capture(_config),
        };
    }

    /// <summary>
    /// Writes a saved scene into the active job's stage settings; the caller then reloads the preview, and the normal
    /// rebuild path (SwitchJobStage + preferred pose/emote + paused-frame restore) brings it back exactly.
    /// </summary>
    public bool PrepareScene(SavedStageScene scene)
    {
        var job = _activeClassJobId;
        if (job == 0 || scene.ClassJobId != job) return false;

        _config.StageByJob[job] = Clone(scene.State);
        if (scene.PoseId > 0) _config.PreferredPoseByJob[job] = scene.PoseId;
        else _config.PreferredPoseByJob.Remove(job);
        if (scene.EmoteTimelineId > 0) _config.PreferredEmoteTimelineByJob[job] = scene.EmoteTimelineId;
        else _config.PreferredEmoteTimelineByJob.Remove(job);
        if (!string.IsNullOrWhiteSpace(scene.CustomPosePath)) _config.PreferredCustomPosePathByJob[job] = scene.CustomPosePath;
        else _config.PreferredCustomPosePathByJob.Remove(job);
        _config.CameraPreset = scene.CameraPreset;
        scene.Background.ApplyTo(_config);
        _config.BackgroundByJob[job] = scene.Background;

        _stageJobId = 0; // next build loads StageByJob[job] without first overwriting it with the current look
        _config.Save();
        return true;
    }

    private static JobStageState Clone(JobStageState s) => new()
    {
        ExpressionId = s.ExpressionId,
        FacialEmoteTimelineId = s.FacialEmoteTimelineId,
        Paused = s.Paused,
        PoseTime = s.PoseTime,
        EmoteElapsed = s.EmoteElapsed,
        WeaponDrawn = s.WeaponDrawn,
        WeaponHidden = s.WeaponHidden,
        Camera = s.Camera,
        CameraPreset = s.CameraPreset,
        Lighting = s.Lighting,
        UseHeadgearOverride = s.UseHeadgearOverride,
        HideHeadgearOverride = s.HideHeadgearOverride,
        CloseVisorOverride = s.CloseVisorOverride,
        GazeMode = s.GazeMode,
        GazeX = s.GazeX,
        GazeY = s.GazeY,
        GazeHead = s.GazeHead,
        Locked = s.Locked,
    };

    /// <summary>Live camera snapshot for the active job on stage (whether preset or user-adjusted).</summary>
    public StageSceneSnapshot? CaptureLiveCamera()
        => !InspectMode && _charaView != null && _isSetup && _cameraCalibrated ? CaptureCamera() : null;

    /// <summary>Applies a saved camera snapshot immediately onto the active stage.</summary>
    public void ApplyLiveCamera(StageSceneSnapshot snap)
    {
        if (InspectMode || _charaView == null || !_isSetup || !_cameraCalibrated) return;
        ApplyCameraSnapshot(snap);
        _userCamera = CaptureCamera();
    }

    /// <summary>Canonical camera snapshot for one of the four built-in presets.</summary>
    public static StageSceneSnapshot PresetToCameraSnapshot(CameraPreset preset) => preset switch
    {
        CameraPreset.LowAngleEpic   => new() { OrbitYaw =  0.30f, OrbitPitch = -0.10f, OrbitDistanceRatio = 1.44f, CameraZoom = 104f, PanX = 0f, PanYRatio = FullBodyCenterOffset },
        CameraPreset.UpperBody      => new() { OrbitYaw =  0.14f, OrbitPitch =  0.03f, OrbitDistanceRatio = 1.05f, CameraZoom = 152f, PanX = 0f, PanYRatio = 0.77f },
        CameraPreset.WeaponShowcase => new() { OrbitYaw = -0.48f, OrbitPitch = -0.02f, OrbitDistanceRatio = 1.52f, CameraZoom =  90f, PanX = 0f, PanYRatio = FullBodyCenterOffset },
        _                           => new() { OrbitYaw =  0.22f, OrbitPitch =  0.02f, OrbitDistanceRatio = 1.58f, CameraZoom =  96f, PanX = 0f, PanYRatio = FullBodyCenterOffset },
    };

    private bool _sceneLocked;

    /// <summary>
    /// The job's scene is locked (padlock on the bottom bar): the camera can't be orbited / panned / zoomed / reset and
    /// the pose, emote, pause, expression and gaze controls are disabled, so a composition the user likes can't be
    /// changed by accident. Saved per job. Never applies to someone examined.
    /// </summary>
    public bool SceneLocked => _sceneLocked && !InspectMode;

    public void SetSceneLocked(bool locked)
    {
        _sceneLocked = locked;
        if (!InspectMode && _stageJobId != 0) StoreJobStage(_stageJobId);
        _config.Save();
    }

    /// <summary>Saves the current job's stage look into the configuration now (before reading it, e.g. for the showcase).</summary>
    public void FlushJobStage()
    {
        if (!InspectMode && !_tryOnStanding && _stageJobId != 0) StoreJobStage(_stageJobId);
    }

    private void StoreJobStage(uint job)
    {
        if (job == 0 || InspectMode || _tryOnStanding) return; // the scene on stage is someone else's or Try On's temporary stance
        _config.StageByJob[job] = BuildJobStageState(job);
    }

    private JobStageState BuildJobStageState(uint job)
    {
        var settled = SceneSettled;
        var prev = _config.StageByJob.GetValueOrDefault(job);
        var keepPrev = !settled && prev != null && job == _stageJobId;
        var poseTime = keepPrev && _isPaused ? prev!.PoseTime : _currentAnimTime;
        if (settled && _isPaused && _charaView != null && IsReady && _activeEmoteTimelineId == 0 && poseTime <= 0.001f)
            poseTime = _charaView->GetAnimationTime();
        return new JobStageState
        {
            ExpressionId = _expressionId,
            FacialEmoteTimelineId = _facialTimelineId,
            Paused = _isPaused,
            PoseTime = poseTime,
            EmoteElapsed = keepPrev && _isPaused ? prev!.EmoteElapsed : _emoteElapsed,
            WeaponDrawn = _weaponDrawn,
            WeaponHidden = _weaponHidden,
            Camera = _userCamera != null && _isSetup && _cameraCalibrated && settled ? CaptureCamera() : _userCamera,
            CameraPreset = _config.CameraPreset,
            Lighting = _config.Lighting,
            UseHeadgearOverride = _config.UseHeadgearOverride,
            HideHeadgearOverride = _config.HideHeadgearOverride,
            CloseVisorOverride = _config.CloseVisorOverride,
            GazeMode = _gazeMode,
            GazeX = _gazeManual.X,
            GazeY = _gazeManual.Y,
            GazeHead = _gazeHead,
            Locked = _sceneLocked,
        };
    }

    private void TrackEmoteTime(float deltaTime)
    {
        var dt = Math.Clamp(deltaTime, 0f, 0.1f);
        if (_restoreEmoteRemaining > 0f)
        {
            _restoreEmoteRemaining -= dt;
            return;
        }

        if (_activeEmoteTimelineId > 0 && !_customPose.HasActivePose && !_isPaused)
            _emoteElapsed += dt;
    }

    /// <summary>
    /// After a reload, re-reaches the frame the user paused on: banner poses jump straight to the saved time; body emotes
    /// (no seek API) are replayed for the seconds they had played, then the pause re-engages automatically.
    /// </summary>
    private void RestorePausedFrame()
    {
        if (_charaView == null || !_isPaused || _customPose.HasActivePose) return;

        if (_activeEmoteTimelineId > 0 && _emoteBannerPose == 0)
        {
            if (_emoteElapsed > 0.05f)
            {
                _restoreEmoteRemaining = _emoteElapsed;
                _charaView->ToggleAnimationPlayback(false);
            }
            return;
        }

        if (CurrentPortraitPose > 0 && _currentAnimTime > 0.01f)
        {
            var t = _currentAnimTime;
            _charaView->SetPoseTimed(CurrentPortraitPose, t);
            _charaView->ToggleAnimationPlayback(true);
            _currentAnimTime = t;
            _pendingRestorePoseTime = t;
            _pendingRestorePoseTicks = 20;
        }
    }

    /// <summary>
    /// Live dye preview on one equipment slot (CharaViewCharacterData index 0..13): swaps the item's stains in place
    /// with <c>SetItemSlotData</c>, no rebuild. Only a preview: the next reload shows the real dyes again.
    /// </summary>
    private readonly HashSet<int> _tryOnSlots = new();
    // what each tried-on armor slot showed before the first try-on (restored by RevertTryOn); cleared with _tryOnSlots
    private readonly Dictionary<int, CharaViewItem> _tryOnOriginals = new();
    private readonly Dictionary<int, EquipmentModelId> _tryOnModelOriginals = new();
    // the stage's own armor models, read once per stage load before the first try-on: re-reading a slot later can catch
    // the vanilla item the game put back on an undo, and a second undo then "restored" vanilla (tested)
    private EquipmentModelId[]? _stageBaseArmor;

    // Weapons can't be swapped live: the new weapon object loads with the right model but CharaView never draws it
    // (stays invisible whatever we toggle, tested). A tried weapon goes into the character data and the stage is
    // rebuilt (like a Glamour Plate preview); the armor pieces tried on before are put back once it is ready.
    private readonly Dictionary<int, (uint Item, byte Stain0, byte Stain1)> _weaponTryOn = new();
    private Action? _reloadCurrent;        // re-runs the last Load* call (live player / gearset / plate preview)
    private bool _tryOnRebuild;            // true while that reload runs for a weapon try-on (keeps _weaponTryOn)
    private float? _tryOnResumeTime;      // animation time before a Try On weapon rebuild / same-look reload (playing poses resume there)
    private ushort _resumePoseId;         // pose that time belongs to (0 = Try On: same pose by construction)
    private bool _tryOnHoldingFrame;       // true while a rebuild (Try On weapon, job / gearset / look change) hasn't rendered cleanly yet
    private bool _holdIsTryOn;             // that rebuild is a Try On weapon swap (shorter settle, animation resumes)
    private DateTime _tryOnHoldStartedUtc;
    private int _tryOnReapplySettle;
    private List<(int Slot, uint Item, byte Stain0, byte Stain1, uint Glamour)>? _reapplyTryOns;

    /// <summary>
    /// True while the stage is being rebuilt (Try On weapon, job / gearset / plate switch, Glamourer or Penumbra
    /// change) so the window holds the previous rendered frame and cross-fades it out instead of blinking to the
    /// "Loading 3D model" screen.
    /// </summary>
    public bool IsHoldingTryOnFrame =>
        (_tryOnHoldingFrame && DateTime.UtcNow - _tryOnHoldStartedUtc < HoldLimit) || DateTime.UtcNow < _briefHoldUntilUtc;

    private DateTime _briefHoldUntilUtc;

    /// <summary>
    /// Keeps the last rendered frame on screen for a moment (same hold + cross-fade as rebuilds) while the scene is
    /// switched in place, e.g. Try On's standing pose: for a frame or two the actor showed its previous pose.
    /// Capped at 1.5 s; <paramref name="replace"/> sets the end even if that is sooner (the awaited change has landed).
    /// </summary>
    public void HoldFrameBriefly(double seconds, bool replace = false)
    {
        var until = DateTime.UtcNow.AddSeconds(Math.Clamp(seconds, 0, 1.5));
        if (replace || until > _briefHoldUntilUtc) _briefHoldUntilUtc = until;
    }

    // never hold longer than this, even if the new stage doesn't come up (the loading screen shows instead)
    private TimeSpan HoldLimit => TimeSpan.FromSeconds(_holdIsTryOn ? 2.5 : 10.0);

    /// <summary>Called by every Load*: remembers how to rebuild this preview; a new preview drops tried weapons.</summary>
    private void NoteLoad(Action reload)
    {
        _reloadCurrent = reload;
        if (!_tryOnRebuild)
        {
            _weaponTryOn.Clear();
            _reapplyTryOns = null;
            // a stage that is showing a finished frame keeps showing it while the new one loads; a reload that
            // comes while one is still loading (a job change reloads twice in a row) keeps the frame already held
            var holdingNow = _tryOnHoldingFrame && DateTime.UtcNow - _tryOnHoldStartedUtc < HoldLimit;
            _tryOnHoldingFrame = !InspectMode && (holdingNow
                || (_charaView != null && _isSetup && IsReady && _sceneSettled && !_stylePending && _cameraCalibrated && !HoldingForPause));
            _holdIsTryOn = false;
            if (_tryOnHoldingFrame)
            {
                // a playing pose carries on from the moment shown (equipping a piece, Recommended Gear, a Glamourer
                // change...) instead of starting over; a second reload in a row keeps the time already taken
                if (!holdingNow)
                {
                    _tryOnHoldStartedUtc = DateTime.UtcNow;
                    _tryOnResumeTime = !_isPaused && _charaView != null && IsReady && CurrentPortraitPose > 0 && !_customPose.HasActivePose
                        ? _charaView->GetAnimationTime()
                        : null;
                    _resumePoseId = CurrentPortraitPose;
                }
                else if (DateTime.UtcNow - _tryOnHoldStartedUtc > TimeSpan.FromSeconds(2)) _tryOnHoldStartedUtc = DateTime.UtcNow.AddSeconds(-2);
                _tryOnReapplySettle = 2;
            }
        }
    }

    /// <summary>
    /// A model the stage actor must show. SetItemSlotData only queues its own model change (applied a few frames later),
    /// which would wipe a model loaded right away; so these are applied once the game's change lands and re-checked for
    /// a while. Key = DrawData equipment index (0..9).
    /// </summary>
    private sealed class PendingModel
    {
        public EquipmentModelId Armor;
        public int Watch = 60;   // frames it stays enforced
        public int Loads;
    }
    private readonly Dictionary<int, PendingModel> _pendingModels = new();

    /// <summary>CharaView equipment slot (2..12, no belt) -> DrawDataContainer equipment slot index; -1 for weapons.</summary>
    private static int ArmorModelIndex(int slot) => slot switch
    {
        >= 2 and <= 4 => slot - 2,
        >= 6 and <= 12 => slot - 3,
        _ => -1,
    };

    /// <summary>Slots currently showing a "try on" item instead of the loaded look (cleared by any reload).</summary>
    public int TryOnCount => _tryOnSlots.Count > 0 ? _tryOnSlots.Count : (_reapplyTryOns?.Count ?? 0);

    public bool IsTriedOn(int slot) => _tryOnSlots.Contains(slot);

    // What was tried on each slot (item, dyes), kept by us: CharaView's own item list isn't laid out by slot index
    // (reading it showed a helmet in the main-hand slot), so the Try On UI and the rebuild re-apply use this.
    private readonly Dictionary<int, (uint Item, byte Stain0, byte Stain1)> _triedItems = new();

    public (uint Item, byte Stain0, byte Stain1)? GetTriedItem(int slot)
        => _tryOnSlots.Contains(slot) && _triedItems.TryGetValue(slot, out var t) ? t : null;

    /// <summary>Diagnostic: how CharaView lays out its item list (index, SlotId, item, glamour).</summary>
    public void LogStageItems()
    {
        if (_charaView == null || !IsReady) return;
        var items = _charaView->Items;
        var parts = new List<string>();
        for (var i = 0; i < items.Length; i++)
            parts.Add($"{i}:s{items[i].SlotId}/{items[i].ItemId}/{items[i].GlamourItemId}");
        _log.Information($"[Gearlight] Provador: itens do CharaView = [{string.Join(", ", parts)}]");
    }

    /// <summary>CharaView's entry for an equipment slot: the one whose SlotId matches, else the slot's index.</summary>
    private CharaViewItem ItemForSlot(int slot)
    {
        var items = _charaView->Items;
        for (var i = 0; i < items.Length; i++)
            if (items[i].SlotId == slot && (items[i].ItemId != 0 || items[i].GlamourItemId != 0)) return items[i];
        return items[slot];
    }

    /// <summary>
    /// Puts an item on the stage character — our own Try On instead of the game's window. Armor changes live;
    /// itemId 0 leaves an armor slot empty. A weapon rebuilds the stage (armor pieces tried on are kept).
    /// </summary>
    public bool TryOnStage(uint itemId, int slot, byte stain0 = 0, byte stain1 = 0, uint glamourId = 0)
        => TryOnBatch([(slot, glamourId != 0 ? glamourId : itemId, stain0, stain1)]);

    /// <summary>Several pieces at once (a saved look): at most one stage rebuild for the weapons.</summary>
    public bool TryOnBatch(IReadOnlyList<(int Slot, uint Item, byte Stain0, byte Stain1)> pieces)
    {
        var weapons = pieces.Where(p => p.Slot is 0 or 1 && p.Item != 0).ToList();
        var armor = pieces.Where(p => p.Slot is >= 2 and <= 12 && p.Slot != 5).ToList();

        // a rebuild is already on its way: queue the armor for when it is ready
        if (_reapplyTryOns != null && weapons.Count == 0)
        {
            foreach (var a in armor)
            {
                _reapplyTryOns.RemoveAll(x => x.Slot == a.Slot);
                _reapplyTryOns.Add((a.Slot, a.Item, a.Stain0, a.Stain1, 0));
            }
            return armor.Count > 0;
        }
        if (_charaView == null || !IsReady) return false;

        if (weapons.Count > 0)
        {
            if (_reloadCurrent == null) return false;
            foreach (var w in weapons) _weaponTryOn[w.Slot] = (w.Item % 1_000_000, w.Stain0, w.Stain1);
            var keep = CurrentArmorTryOns();
            foreach (var a in armor)
            {
                keep.RemoveAll(x => x.Slot == a.Slot);
                keep.Add((a.Slot, a.Item, a.Stain0, a.Stain1, 0));
            }
            RebuildForTryOn(keep);
            return true;
        }

        var any = false;
        foreach (var a in armor) any |= TryOnArmor(a.Item, a.Slot, a.Stain0, a.Stain1, 0);
        return any;
    }

    private List<(int Slot, uint Item, byte Stain0, byte Stain1, uint Glamour)> CurrentArmorTryOns()
    {
        var list = new List<(int, uint, byte, byte, uint)>();
        if (_charaView == null) return list;
        foreach (var (slot, t) in _triedItems)
            if (slot >= 2 && _tryOnSlots.Contains(slot))
                list.Add((slot, t.Item, t.Stain0, t.Stain1, 0));
        return list;
    }

    private void RebuildForTryOn(List<(int Slot, uint Item, byte Stain0, byte Stain1, uint Glamour)> reapply)
    {
        if (_reloadCurrent == null) return;
        _log.Information($"[Gearlight] Provador: palco remontado para a arma ({string.Join(", ", _weaponTryOn.Select(w => $"{w.Key}:{w.Value.Item}"))}), {reapply.Count} peça(s) reaplicada(s) depois.");
        var isRevertAll = reapply.Count == 0 && _weaponTryOn.Count == 0;
        _tryOnHoldingFrame = true;
        _holdIsTryOn = !isRevertAll;
        _tryOnHoldStartedUtc = DateTime.UtcNow;
        _tryOnResumeTime = (reapply.Count > 0 || _weaponTryOn.Count > 0) && _charaView != null && IsReady && !_isPaused
            ? _charaView->GetAnimationTime()
            : null;
        _resumePoseId = 0;
        _tryOnReapplySettle = 1;
        _tryOnRebuild = true;
        try { _reloadCurrent(); }
        finally { _tryOnRebuild = false; }
        _reapplyTryOns = reapply;
    }

    /// <summary>Per frame once the stage is ready: puts back the armor tried on before a weapon rebuild.</summary>
    private void TickReapplyTryOns()
    {
        if (_reapplyTryOns != null && _charaView != null && IsReady && !_stylePending && _sceneSettled)
        {
            var list = _reapplyTryOns;
            _reapplyTryOns = null;
            foreach (var p in list) TryOnArmor(p.Item, p.Slot, p.Stain0, p.Stain1, p.Glamour);
            if (list.Count > 0) _tryOnReapplySettle = 4;
        }

        if (_tryOnHoldingFrame)
        {
            var held = DateTime.UtcNow - _tryOnHoldStartedUtc;
            if (held > HoldLimit)
            {
                _tryOnHoldingFrame = false;
                _log.Information($"[Gearlight] Palco: troca demorou mais de {HoldLimit.TotalSeconds:0} s; mostrando sem esperar o modelo terminar.");
            }
            else if (_reapplyTryOns == null && _charaView != null && IsReady && !_stylePending && _sceneSettled && _cameraCalibrated && !HoldingForPause)
            {
                // heavy mods keep streaming files after the scene is up: wait briefly for the character's model to report
                // loaded (check both CharaView and CharaViewPortrait flags so it doesn't stall for seconds)
                var modelLoaded = _charaView->CharacterLoaded || _charaView->CharaViewPortraitCharacterLoaded || _holdIsTryOn || held > TimeSpan.FromSeconds(1.8);
                if (!modelLoaded) { }
                else if (_tryOnReapplySettle > 0) _tryOnReapplySettle--;
                else
                {
                    _tryOnHoldingFrame = false;
                    if (!_holdIsTryOn)
                        _log.Information($"[Gearlight] Palco: troca pronta em {held.TotalSeconds:0.0} s (modelo carregado: {_charaView->CharacterLoaded}).");
                }
            }
        }
    }

    private bool TryOnArmor(uint itemId, int slot, byte stain0, byte stain1, uint glamourId)
    {
        if (_charaView == null || !IsReady || slot is < 2 or > 12 || slot == 5) return false;
        var ch = _charaView->GetCharacter();
        if (ch != null && _stageBaseArmor == null)
        {
            _stageBaseArmor = new EquipmentModelId[10];
            for (var i = 0; i < 10; i++) _stageBaseArmor[i] = ShownArmor(ch, i);
        }
        if (!_tryOnOriginals.ContainsKey(slot))
        {
            _tryOnOriginals[slot] = ItemForSlot(slot);
            if (_stageBaseArmor != null && ArmorModelIndex(slot) is >= 0 and var mi)
                _tryOnModelOriginals[slot] = _stageBaseArmor[mi];
        }
        _charaView->SetItemSlotData((byte)slot, itemId % 1_000_000, stain0, stain1, glamourId % 1_000_000, false);
        _pendingModels.Remove(ArmorModelIndex(slot)); // the item's own model is wanted now
        _tryOnSlots.Add(slot);
        _triedItems[slot] = (itemId % 1_000_000, stain0, stain1);
        return true;
    }

    /// <summary>
    /// The armor model the actor's 3D model really shows. Glamourer changes the model (Human.EquipmentModels), not the
    /// game object's DrawData: a design that leaves the legs empty under a full-body outfit still reads as the leg item
    /// there, or the other way around.
    /// </summary>
    private static EquipmentModelId ShownArmor(Character* ch, int index)
    {
        var model = (CharacterBase*)ch->GameObject.DrawObject;
        return model != null && model->GetModelType() == CharacterBase.ModelType.Human
            ? ((Human*)model)->EquipmentModels[index]
            : ch->DrawData.EquipmentModelIds[index];
    }

    private static bool SameArmor(EquipmentModelId a, EquipmentModelId b)
        => a.Id == b.Id && a.Variant == b.Variant && a.Stain0 == b.Stain0 && a.Stain1 == b.Stain1;

    /// <summary>Per frame: puts the original (modded) armor model back once the game's own undo change lands.</summary>
    private void TickPendingModels()
    {
        TickReapplyTryOns();
        if (_pendingModels.Count == 0 || _charaView == null) return;
        var ch = _charaView->GetCharacter();
        if (ch == null) return;
        foreach (var (key, p) in _pendingModels.ToArray())
        {
            if (--p.Watch <= 0 || p.Loads >= 4)
            {
                _pendingModels.Remove(key);
                if (p.Loads >= 4)
                {
                    // the model didn't stick: rebuild the stage (keeps the other tried pieces), like the undo arrow
                    _log.Warning($"[Gearlight] Provador: o modelo {key} não ficou no palco após {p.Loads} tentativas; remontando o palco.");
                    if (_reloadCurrent != null) { RebuildForTryOn(CurrentArmorTryOns()); return; }
                }
                continue;
            }
            if (SameArmor(ShownArmor(ch, key), p.Armor)) continue;
            var model = p.Armor;
            ch->DrawData.LoadEquipment((DrawDataContainer.EquipmentSlot)key, &model, true);
            p.Loads++;
            _log.Information($"[Gearlight] Provador: modelo original recolocado no slot {key}: {model.Id}/{model.Variant} (tentativa {p.Loads}).");
        }
    }

    /// <summary>Puts back what the slot showed before it was tried on.</summary>
    public void RevertTryOn(int slot)
    {
        if (slot < 2)
        {
            if (_weaponTryOn.Remove(slot)) RebuildForTryOn(CurrentArmorTryOns());
            return;
        }
        if (_charaView == null || !IsReady || !_tryOnOriginals.TryGetValue(slot, out var o)) return;
        // the game puts the item back (a few frames later); the exact original model (mods/Glamourer) replaces it the
        // same frame the game's change lands. Loading the model without SetItemSlotData left the slot empty (tested).
        var hasModel = _tryOnModelOriginals.Remove(slot, out var model);
        _log.Information($"[Gearlight] Provador: desfazer slot {slot}: modelo original {model.Id}/{model.Variant}.");
        _tryOnOriginals.Remove(slot);
        _tryOnSlots.Remove(slot);
        _triedItems.Remove(slot);
        if (hasModel && model.Id == 0 && _reloadCurrent != null)
        {
            // the stage showed no model there (a Glamourer design leaving the legs empty under a full-body outfit):
            // an empty model loaded by hand never sticks (the game swaps it, tested), only a rebuild gets it right
            RebuildForTryOn(CurrentArmorTryOns());
            return;
        }
        _charaView->SetItemSlotData((byte)slot, o.ItemId % 1_000_000, o.Stain0Id, o.Stain1Id, o.GlamourItemId % 1_000_000, o.ApplyCompanyCrest);
        if (hasModel) _pendingModels[ArmorModelIndex(slot)] = new PendingModel { Armor = model };
    }

    public void RevertAllTryOn()
    {
        _reapplyTryOns = null;
        var needsRebuild = _weaponTryOn.Count > 0
            || _tryOnSlots.Any(s => _tryOnModelOriginals.TryGetValue(s, out var m) && m.Id == 0);
        if (needsRebuild && _reloadCurrent != null)
        {
            // One rebuild without tried weapons or queued armor drops every tried piece at once
            // (reverting slot-by-slot when an original slot was empty 0/0 used to trigger a rebuild on the first slot
            // while the remaining slots were still in _tryOnSlots, queuing all remaining copied pieces to reapply!).
            _weaponTryOn.Clear();
            _tryOnSlots.Clear();
            _triedItems.Clear();
            _tryOnOriginals.Clear();
            _tryOnModelOriginals.Clear();
            _pendingModels.Clear();
            RebuildForTryOn(new List<(int, uint, byte, byte, uint)>());
            _reapplyTryOns = null;
            return;
        }
        foreach (var slot in _tryOnSlots.ToArray()) RevertTryOn(slot);
    }

    /// <summary>What the stage shows in an equipment slot (0..13) right now; null when the stage isn't ready.</summary>
    public CharaViewItem? GetStageItem(int slot)
        => _charaView != null && IsReady && slot is >= 0 and <= 13 ? ItemForSlot(slot) : null;

    /// <summary>Goes up each time a (re)built stage is ready: live-only changes (pending dyes) are put back then.</summary>
    public int StageReadySerial { get; private set; }

    public void PreviewDye(int slot, uint displayItemId, byte stain0, byte stain1)
    {
        if (_charaView == null || !IsReady || slot < 0 || slot > 13 || displayItemId == 0) return;
        if (slot < 2)
        {
            // Weapons can't be updated in-place on CharaView without disappearing: rebuild via _weaponTryOn.
            TryOnStage(displayItemId, slot, stain0, stain1);
            return;
        }
        _charaView->SetItemSlotData((byte)slot, displayItemId % 1_000_000, stain0, stain1, 0, false);
    }

    public void SetPaused(bool paused)
    {
        _pausedEmotePropWarmupTicks = 0;
        _pendingRestorePoseTicks = 0;
        _holdEndPose = 0; _hePose = 0;
        _isPaused = paused;
        _config.PauseAnimation = paused;
        _restoreEmoteRemaining = 0f;
        SaveSceneSnapshot(); // also saves the config
        if (_charaView != null && IsReady)
        {
            _charaView->ToggleAnimationPlayback(paused);
        }
    }

    public void SetWeaponDrawn(bool drawn)
    {
        if (InspectMode)
        {
            _inspectWeaponDrawn = drawn;
            if (drawn) _inspectWeaponHidden = false;
            ApplyInspectWeaponAndGear(animateDraw: true);
            return;
        }
        _weaponDrawn = drawn;
        if (drawn) _weaponHidden = false;
        _config.AutoDrawWeapon = drawn;
        SaveWeaponStateForJob();
        _config.Save();
        if (_charaView != null && IsReady)
        {
            ForceWeaponAndPoseState(reapplyPose: false);
        }
    }

    public void SetWeaponHidden(bool hidden)
    {
        if (InspectMode)
        {
            _inspectWeaponHidden = hidden;
            ApplyInspectWeaponAndGear(animateDraw: false);
            return;
        }
        _weaponHidden = hidden;
        SaveWeaponStateForJob();
        _config.Save();
        if (_charaView != null && IsReady)
        {
            ForceWeaponAndPoseState(reapplyPose: false);
        }
    }

    /// <summary>Drawn / hidden weapon kept per job right away (not only when the job changes or the window closes).</summary>
    private void SaveWeaponStateForJob()
    {
        var job = _activeClassJobId;
        if (job == 0 || InspectMode) return;
        if (!_config.StageByJob.TryGetValue(job, out var st))
        {
            StoreJobStage(job);
            return;
        }
        st.WeaponDrawn = _weaponDrawn;
        st.WeaponHidden = _weaponHidden;
    }

    private void ApplyInspectWeaponAndGear(bool animateDraw)
    {
        if (_inspectSelfPreview) return;
        var agent = AgentInspect.Instance();
        if (agent == null || !agent->AgentInterface.IsAgentActive()) return;
        if (_inspectTargetEntityId != 0 && agent->RequestEntityId != _inspectTargetEntityId && agent->CurrentEntityId != _inspectTargetEntityId) return;
        var cv = (CharaView*)&agent->CharaView;
        var ch = cv->State >= 6 ? cv->GetCharacter() : null;
        if (ch == null) return;

        ch->DrawData.HideHeadgear(0, _inspectHelmHidden);
        if (!_inspectHelmHidden)
        {
            var headId = ch->DrawData.EquipmentModelIds[0];
            if (headId.Value != 0)
            {
                var model = (CharacterBase*)ch->GameObject.DrawObject;
                if (model != null && model->GetModelType() == CharacterBase.ModelType.Human
                    && ((Human*)model)->EquipmentModels[0].Value != headId.Value)
                {
                    ch->DrawData.LoadEquipment(DrawDataContainer.EquipmentSlot.Head, &headId, true);
                }
            }
        }
        ch->DrawData.SetVisor(_inspectVisorClosed);
        if (animateDraw)
        {
            ch->Timeline.OverallSpeed = 1f;
            _gameInspectFrames = -35; // give ~55 frames (~0.9 s) for the draw/sheathe animation to complete and settle
            cv->ToggleDrawWeapon(_inspectWeaponDrawn);
        }
        ApplyWeaponVisibilityToCharacter(ch, drawn: !_inspectWeaponHidden);
    }

    public void SetExpression(byte expressionId)
    {
        // Portrait (BannerFacial) expressions and facial emotes drive the same face: picking one clears the other.
        if (_facialTimelineId != 0) StopFacialEmote();

        _expressionId = expressionId;
        _config.SelectedExpressionId = expressionId;
        _config.Save();
        if (_charaView != null && IsReady)
        {
            _charaView->SetExpression(expressionId);
            // The portrait only picks the expression up when its pose (re)starts — with a looping pose/emote it showed
            // only on the next loop. Re-apply the pose at the current animation time so it takes effect right away
            // without a visible restart (and keep the paused state).
            var pose = CurrentPortraitPose;
            if (pose > 0 && !_customPose.HasActivePose)
            {
                var t = _charaView->GetAnimationTime();
                _charaView->SetPoseTimed(pose, Math.Max(0f, t));
                _charaView->ToggleAnimationPlayback(!InspectMode && _tryOnStanding ? false : _isPaused);
            }
        }
    }

    public ushort ActiveFacialTimelineId => _facialTimelineId;
    public byte ExpressionId => _expressionId;

    /// <summary>Layers a facial expression emote (/smile, /grin...) over the current pose/emote; 0 clears it.</summary>
    public void SetFacialEmote(ushort timelineId)
    {
        if (timelineId == 0)
        {
            StopFacialEmote();
            _config.Save();
            if (_charaView != null && IsReady) _charaView->SetExpression(_expressionId);
            return;
        }

        if (_facialTimelineId != 0 && _facialTimelineId != timelineId) StopFacialEmote();

        if (_expressionId != 0)
        {
            _expressionId = 0;
            _config.SelectedExpressionId = 0;
            if (_charaView != null && IsReady) _charaView->SetExpression(0);
        }

        _facialTimelineId = timelineId;
        _facialSlot = -1;
        _facialReplayCooldown = 0;
        _config.SelectedFacialEmoteTimelineId = timelineId;
        _config.Save();

        // A facial emote should be visible even when the body is paused on a perfect frame: play it once right away.
        var ch = _charaView != null && IsReady ? _charaView->GetCharacter() : null;
        if (ch != null) ch->Timeline.TimelineSequencer.PlayTimeline(timelineId, null);
    }

    private void StopFacialEmote()
    {
        var ch = _charaView != null && IsReady ? _charaView->GetCharacter() : null;
        if (ch != null && _facialTimelineId != 0)
        {
            var seq = &ch->Timeline.TimelineSequencer;
            for (uint s = 0; s < 14; s++)
                if (seq->GetSlotTimeline(s) == _facialTimelineId)
                    seq->SetSlotTimeline(s, 0);
        }

        _facialTimelineId = 0;
        _facialSlot = -1;
        _config.SelectedFacialEmoteTimelineId = 0;
    }

    /// <summary>
    /// Keeps the facial emote on the face. The sequencer slot is discovered at runtime (wherever the timeline landed), so
    /// we don't depend on ActionTimeline.Slot matching the sequencer index; when the one-shot animation ends it is replayed.
    /// </summary>
    private void EnforceFacialEmote(Character* ch)
    {
        if (_facialTimelineId == 0 || ch == null || _isPaused) return;

        var seq = &ch->Timeline.TimelineSequencer;
        if (_facialSlot >= 0 && seq->GetSlotTimeline((uint)_facialSlot) == _facialTimelineId) return;

        for (uint s = 0; s < 14; s++)
        {
            if (seq->GetSlotTimeline(s) != _facialTimelineId) continue;
            _facialSlot = (int)s;
            return;
        }

        if (_facialReplayCooldown > 0)
        {
            _facialReplayCooldown--;
            return;
        }

        seq->PlayTimeline(_facialTimelineId, null);
        _facialReplayCooldown = 20;
    }

    public void SetGearVisibilityLive(bool hideHeadgear, bool closeVisor)
    {
        if (InspectMode)
        {
            _inspectHelmHidden = hideHeadgear;
            _inspectVisorClosed = closeVisor;
            ApplyInspectWeaponAndGear(animateDraw: false);
            return;
        }
        _builtHeadgearHidden = hideHeadgear;
        if (_charaView == null || !IsReady) return;
        _charaView->ToggleGearVisibility(hideHeadgear, _weaponHidden, closeVisor, false);
    }

    /// <summary>Directional + ambient lighting values for a preset (Custom reads the user's saved values).</summary>
    public (Vector3 DirColor, float DirBrightness, short DirVertical, short DirHorizontal, Vector3 AmbColor, float AmbBrightness)
        GetLightingValues(LightingPreset preset)
    {
        return preset switch
        {
            LightingPreset.ForestHeroic => (
                new Vector3(1.00f, 0.87f, 0.66f), 0.96f, (short)22, (short)-36,
                new Vector3(0.32f, 0.62f, 0.58f), 0.78f),
            LightingPreset.GoldenRegal => (
                new Vector3(1.00f, 0.91f, 0.72f), 1.00f, (short)28, (short)30,
                new Vector3(0.48f, 0.38f, 0.30f), 0.72f),
            LightingPreset.DramaticRim => (
                new Vector3(0.84f, 0.76f, 1.00f), 1.00f, (short)12, (short)-135,
                new Vector3(0.28f, 0.25f, 0.42f), 0.62f),
            LightingPreset.NaturalStudio => (
                new Vector3(1.00f, 0.98f, 0.96f), 0.90f, (short)25, (short)20,
                new Vector3(0.90f, 0.92f, 0.96f), 0.90f),
            LightingPreset.MoltenFlame => (
                new Vector3(1.00f, 0.58f, 0.25f), 1.00f, (short)-15, (short)-42,
                new Vector3(0.48f, 0.18f, 0.16f), 0.66f),
            _ => (
                _config.CustomDirLightColor,
                _config.CustomDirLightBrightness,
                (short)Math.Clamp(_config.CustomDirLightVerticalAngle, -180, 180),
                (short)Math.Clamp(_config.CustomDirLightHorizontalAngle, -180, 180),
                _config.CustomAmbLightColor,
                _config.CustomAmbLightBrightness),
        };
    }

    /// <summary>Lighting values as the showcase's compact int array (colours 0-255, brightness 0-100, angles).</summary>
    public static int[] PackLighting((Vector3 DirColor, float DirBrightness, short DirVertical, short DirHorizontal, Vector3 AmbColor, float AmbBrightness) v)
    {
        static int C(float f) => Math.Clamp((int)MathF.Round(f * 255f), 0, 255);
        static int B(float f) => Math.Clamp((int)MathF.Round(f * 100f), 0, 100);
        return [C(v.DirColor.X), C(v.DirColor.Y), C(v.DirColor.Z), B(v.DirBrightness), v.DirVertical, v.DirHorizontal,
            C(v.AmbColor.X), C(v.AmbColor.Y), C(v.AmbColor.Z), B(v.AmbBrightness)];
    }

    private static (Vector3, float, short, short, Vector3, float)? UnpackLighting(int[]? a)
    {
        if (a is not { Length: 10 }) return null;
        static float C(int i) => Math.Clamp(i, 0, 255) / 255f;
        static float B(int i) => Math.Clamp(i, 0, 100) / 100f;
        return (new Vector3(C(a[0]), C(a[1]), C(a[2])), B(a[3]), (short)Math.Clamp(a[4], -180, 180), (short)Math.Clamp(a[5], -180, 180),
            new Vector3(C(a[6]), C(a[7]), C(a[8])), B(a[9]));
    }

    /// <summary>The examined player's shared lighting (custom values or preset), null when they shared none.</summary>
    private (Vector3 DirColor, float DirBrightness, short DirVertical, short DirHorizontal, Vector3 AmbColor, float AmbBrightness)? ShowcaseLightValues =>
        _showcaseCustomLight ?? (_showcaseLighting is { } p ? GetLightingValues(p) : null);

    public void ApplyLighting()
    {
        if (_charaView == null || !_isSetup) return;

        var (dirColor, dirBright, dirVert, dirHoriz, ambColor, ambBright) =
            InspectMode && ShowcaseLightValues is { } sv ? sv : GetLightingValues(_config.Lighting);

        _charaView->SetDirectionalLightingColor(
            (uint)Math.Clamp((int)(dirColor.X * 255f), 0, 255),
            (uint)Math.Clamp((int)(dirColor.Y * 255f), 0, 255),
            (uint)Math.Clamp((int)(dirColor.Z * 255f), 0, 255));
        _charaView->SetDirectionalLightingBrightness((byte)Math.Clamp((int)(dirBright * 100f), 0, 100));
        _charaView->SetDirectionalLightingAngle(dirVert, dirHoriz);

        _charaView->SetAmbientLightingColor(
            (uint)Math.Clamp((int)(ambColor.X * 255f), 0, 255),
            (uint)Math.Clamp((int)(ambColor.Y * 255f), 0, 255),
            (uint)Math.Clamp((int)(ambColor.Z * 255f), 0, 255));
        _charaView->SetAmbientLightingBrightness((byte)Math.Clamp((int)(ambBright * 100f), 0, 100));
    }

    // ---------- Examine through the game's own CharaView ----------
    // Penumbra resolves the game's Examine screen actor to the examined player (their synced collection, or none);
    // our DyePreview actor always resolves to the local player. So while inspecting, the stage shows the render of
    // the (hidden) game Examine window: our background is bound to its slot, its camera follows ours and its
    // animation is frozen on a neutral standing frame. Falls back to our own actor if that window isn't there.
    private bool _gameInspectReady;
    private int _gameInspectFrames;
    private uint _gameInspectSlot;
    private int _gameInspectBgSlot = -1;
    private FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Texture* _gameInspectBoundBg;
    private readonly List<(nint Tex, int FramesLeft)> _inspectBgPendingRelease = new();
    private Vector3? _gameInspectOrigPos;
    private bool _gameInspectLensLogged;
    private bool _gameInspectRedrawPending;
    private uint _inspectTargetEntityId;
    private int _gameInspectRedrawFrames;
    private bool _gameInspectBodySwapTried; // logged once per examined player when the world body differs
    private bool _gameInspectLookPending;
    private int _gameInspectDiagFrames;
    private int _gameInspectLookSettle;
    private DateTime _inspectLoadedUtc;
    private int _gameInspectLookFrames;
    private float _gameInspectOrthoBase;
    private float _gameInspectZoom = 1f;
    /// <summary>Height the game's Examine camera looked at (its own full-body framing) and our target height then.</summary>
    private float? _gameInspectNativeLookY;
    private float _gameInspectRefTargetY;

    /// <summary>UV rectangle of the stage texture to show (always the whole texture: no image zoom).</summary>
    public (Vector2 Uv0, Vector2 Uv1) DisplayUv => (Vector2.Zero, Vector2.One);
    private FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Texture* _gameInspectPrevBg;

    private void TickInspectBgReleases()
    {
        for (var i = _inspectBgPendingRelease.Count - 1; i >= 0; i--)
        {
            var (tex, frames) = _inspectBgPendingRelease[i];
            if (frames <= 1)
            {
                _inspectBgPendingRelease.RemoveAt(i);
                if (tex != nint.Zero)
                {
                    try { ((FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Texture*)tex)->DecRef(); }
                    catch { /* ignore on shutdown */ }
                }
            }
            else
            {
                _inspectBgPendingRelease[i] = (tex, frames - 1);
            }
        }
    }

    private void FlushInspectBgReleases()
    {
        if (_gameInspectBoundBg != null)
        {
            var bound = _gameInspectBoundBg;
            _gameInspectBoundBg = null;
            try { bound->DecRef(); } catch { /* ignore */ }
        }
        foreach (var (tex, _) in _inspectBgPendingRelease)
        {
            if (tex != nint.Zero)
            {
                try { ((FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Texture*)tex)->DecRef(); }
                catch { /* ignore */ }
            }
        }
        _inspectBgPendingRelease.Clear();
    }

    /// <summary>Gives the game's Examine slot its own background back. Call BEFORE the game window closes.</summary>
    public void RestoreGameInspectBackground()
    {
        if (_gameInspectBgSlot >= 0)
        {
            var orm = OffscreenRenderingManager.Instance();
            if (orm != null && _gameInspectBgSlot < orm->BackgroundTextures.Length
                && orm->BackgroundTextures[_gameInspectBgSlot].Value == _gameInspectBoundBg)
            {
                orm->BackgroundTextures[_gameInspectBgSlot] = _gameInspectPrevBg;
            }
            if (_gameInspectBoundBg != null)
            {
                _inspectBgPendingRelease.Add(((nint)_gameInspectBoundBg, 8));
                _gameInspectBoundBg = null;
            }
            _gameInspectBgSlot = -1;
            _gameInspectPrevBg = null;
        }
        _gameInspectReady = false;
        _gameInspectZoom = 1f;
        _gameInspectOrigPos = null;
        _gameInspectLensLogged = false;
        _gameInspectOrthoBase = 0f;
        _gameInspectNativeLookY = null;
        var agent = AgentInspect.Instance();
        if (agent != null && agent->AgentInterface.IsAgentActive())
        {
            var cv = (CharaView*)&agent->CharaView;
            var ch = cv->State >= 6 ? cv->GetCharacter() : null;
            if (ch != null && _showcaseChEmoteTriggered) ch->Timeline.BaseOverride = 0;
            if (_gameInspectLightApplied) RestoreGameInspectLighting(cv);
            if (_gameInspectPerspActive && cv->Camera != null && cv->Camera->RenderCamera != null)
            {
                var rc = cv->Camera->RenderCamera;
                rc->IsOrtho = _gameInspectOrigOrtho;
                if (_gameInspectOrigFov > 0.01f) rc->FoV = _gameInspectOrigFov;
                if (_gameInspectOrigNear > 0f) rc->NearPlane = _gameInspectOrigNear;
                if (_gameInspectOrigFar > 0f) rc->FarPlane = _gameInspectOrigFar;
                if (_gameInspectOrthoBase > 0.01f) rc->OrthoHeight = _gameInspectOrthoBase;
            }
        }
        _gameInspectPerspActive = false;
        _gameInspectPerspLogged = false;
        _gameInspectOrigSaved = false;
        _customPose.SetMirrorGaze(false, false, Vector2.Zero);
        _customPose.SetMirrorScaleSource(null);
        _showcaseCameraSnap = null;
        _inspectShowcaseHasCamera = false;
        _showcaseLoadedProp = default;
        _showcaseChEmoteTriggered = false;
        _showcaseChPropFreezeTicks = 0;
    }

    private bool _inspectShowcaseActive;
    private ushort _inspectShowcasePose;       // portrait pose our hidden actor plays for the examined player's showcase (0 when non-banner emote)
    private bool _showcasePaused;
    private float _showcaseTime;
    private int _showcaseSeekTick;
    private StageSceneSnapshot? _showcaseCameraSnap;
    private bool _gameInspectOrigSaved;
    private bool _gameInspectOrigOrtho = true;
    private float _gameInspectOrigFov;
    private float _gameInspectOrigNear;
    private float _gameInspectOrigFar;
    private bool _gameInspectPerspActive;
    private bool _gameInspectPerspLogged;
    private bool _inspectShowcaseHasCamera;    // showcase provided explicit camera framing: use owner's exact perspective camera & PanY above feet
    private WeaponModelId _showcaseLoadedProp; // emote prop (WeaponSlot 2, e.g. /tea cup) loaded onto the game's Examine actor
    private bool _showcaseChEmoteTriggered;    // true once we played the emote/timeline on the Examine actor so it spawns props natively
    private int _showcaseChPropFreezeTicks;    // countdown once ch's prop spawned so its timeline freezes immediately (no stray looping VFX)
    private readonly HashSet<nint> _showcaseVfxBefore = new(); // VFX objects in the world before the emote was played on ch
    private bool _showcaseVfxLogged;
    private LightingPreset? _showcaseLighting;
    private (Vector3 DirColor, float DirBrightness, short DirVertical, short DirHorizontal, Vector3 AmbColor, float AmbBrightness)? _showcaseCustomLight;
    private nint _lightShim;          // fake CharaViewPortrait: only +0x18 (CameraManager) and +0x354..+0x35F are touched
    private bool _gameInspectLightLogged;
    private bool _gameInspectLightApplied;
    private int _lightShimChecked;    // 0 = not yet, 1 = setters look as expected, -1 = disabled this session

    /// <summary>
    /// The shared lighting on the game's own Examine CharaView. Only CharaViewPortrait has lighting setters, but they
    /// just store the values at +0x354..+0x35F and forward them to the CameraManager at +0x18, whose +0x10 is the
    /// CharaView slot: the light lives in a per-slot table (checked in the 7.x client: 0x9D7790 / 0x9D7880 → 0x269730 /
    /// 0x269650, 64-byte stride). The base CharaView has the same CameraManager at +0x18, so the setters run on a small
    /// stand-in block holding that pointer — never on the agent's CharaView itself (it has no fields at +0x354).
    /// </summary>
    private void ApplyShowcaseLightingTo(CharaView* cv)
    {
        if (ShowcaseLightValues is not { } v || cv == null || cv->CameraManager == 0) return;
        if (!LightShimSafe()) return;
        var slot = *(int*)(cv->CameraManager + 0x10);
        if (slot < 0 || slot > 15)
        {
            _lightShimChecked = -1;
            _log.Warning($"[Gearlight] Vitrine: iluminação no Examine desativada nesta sessão (slot inesperado {slot}).");
            return;
        }
        if (_lightShim == 0)
        {
            _lightShim = System.Runtime.InteropServices.Marshal.AllocHGlobal(0x400);
            new Span<byte>((void*)_lightShim, 0x400).Clear();
        }
        ((CharaView*)_lightShim)->CameraManager = cv->CameraManager;
        var p = (CharaViewPortrait*)_lightShim;
        static uint C(float f) => (uint)Math.Clamp((int)(f * 255f), 0, 255);
        p->SetDirectionalLightingColor(C(v.DirColor.X), C(v.DirColor.Y), C(v.DirColor.Z));
        p->SetDirectionalLightingBrightness((byte)Math.Clamp((int)(v.DirBrightness * 100f), 0, 100));
        p->SetDirectionalLightingAngle(v.DirVertical, v.DirHorizontal);
        p->SetAmbientLightingColor(C(v.AmbColor.X), C(v.AmbColor.Y), C(v.AmbColor.Z));
        p->SetAmbientLightingBrightness((byte)Math.Clamp((int)(v.AmbBrightness * 100f), 0, 100));
        _gameInspectLightApplied = true;
        if (!_gameInspectLightLogged)
        {
            _gameInspectLightLogged = true;
            _log.Information($"[Gearlight] Vitrine: iluminação aplicada no Examine do jogo (slot {slot}, custom={_showcaseCustomLight != null}, preset={_showcaseLighting}).");
        }
    }

    /// <summary>Resets Examine's per-slot lighting back to neutral white when leaving a Showcase so it never bleeds into the next player.</summary>
    private void RestoreGameInspectLighting(CharaView* cv)
    {
        _gameInspectLightApplied = false;
        if (cv == null || cv->CameraManager == 0 || _lightShim == 0 || !LightShimSafe()) return;
        ((CharaView*)_lightShim)->CameraManager = cv->CameraManager;
        var p = (CharaViewPortrait*)_lightShim;
        p->SetDirectionalLightingColor(255, 255, 255);
        p->SetDirectionalLightingBrightness(100);
        p->SetDirectionalLightingAngle(0, 0);
        p->SetAmbientLightingColor(255, 255, 255);
        p->SetAmbientLightingBrightness(100);
    }

    /// <summary>
    /// Patch guard for the stand-in block: each lighting setter must still store into the 0x340..0x3F0 range (inside our
    /// 0x400 bytes) and then load the CameraManager from +0x18 (<c>mov rcx, [rcx+18h]</c>). If a game patch changes that,
    /// the shim could write past our block or forward a wrong pointer, so showcase lighting on Examine turns itself off.
    /// </summary>
    private static readonly byte[] MovRcxCameraManager = [0x48, 0x8B, 0x49, 0x18]; // mov rcx, [rcx+18h]
    private bool LightShimSafe()
    {
        if (_lightShimChecked != 0) return _lightShimChecked > 0;
        var ok = true;
        try
        {
            foreach (var a in new[]
            {
                CharaViewPortrait.Addresses.SetDirectionalLightingColor.Value, CharaViewPortrait.Addresses.SetDirectionalLightingBrightness.Value,
                CharaViewPortrait.Addresses.SetDirectionalLightingAngle.Value, CharaViewPortrait.Addresses.SetAmbientLightingColor.Value,
                CharaViewPortrait.Addresses.SetAmbientLightingBrightness.Value,
            })
            {
                if (a == 0) { ok = false; break; }
                var code = new ReadOnlySpan<byte>((void*)a, 0x20);
                var mov = code.IndexOf(MovRcxCameraManager);
                if (mov < 4) { ok = false; break; }
                var stores = 0;
                for (var i = 0; i + 4 <= mov; i++)
                {
                    var d = BitConverter.ToUInt32(code.Slice(i, 4));
                    if (d >= 0x340 && d < 0x3F0) stores++;
                    else if (d >= 0x3F0 && d < 0x10000) { ok = false; break; }
                }
                if (!ok || stores == 0) { ok = false; break; }
            }
        }
        catch { ok = false; }
        _lightShimChecked = ok ? 1 : -1;
        if (!ok) _log.Warning("[Gearlight] Vitrine: iluminação no Examine desativada nesta sessão (funções de luz do jogo mudaram).");
        return ok;
    }
    private Configuration? _showcaseBgConfig;  // their background while it is shown (never saved)
    private Configuration? _inspectDefaultBgConfig;
    private ParticleStyle? _showcaseParticles;
    private WindowFrameStyle? _showcaseFrame;
    /// <summary>The examined player's showcase window frame (null = none shared).</summary>
    public WindowFrameStyle? InspectFrame => InspectMode ? _showcaseFrame : null;

    private Configuration GetInspectDefaultBgConfig()
    {
        _inspectDefaultBgConfig ??= new Configuration
        {
            Theme = StageTheme.FfxivRegion,
            FollowCurrentZoneBg = true,
            SelectedRegionBgId = 18,
            BackgroundPanX = 0f,
            BackgroundBrightness = 0.88f,
            BackgroundBlurRadius = 6,
        };
        _inspectDefaultBgConfig.WidescreenStage = _config.WidescreenStage;
        return _inspectDefaultBgConfig;
    }

    private static float WrapAngle(float rad)
    {
        if (!float.IsFinite(rad)) return 0f;
        rad %= MathF.Tau;
        if (rad > MathF.PI) rad -= MathF.Tau;
        if (rad < -MathF.PI) rad += MathF.Tau;
        return rad;
    }

    /// <summary>Particles while examining: the examined player's showcase particles, or None (never the viewer's own).</summary>
    public ParticleStyle? InspectParticles => InspectMode ? (_showcaseParticles ?? ParticleStyle.None) : null;

    /// <summary>Theme currently shown on stage (examined player's showcase theme or current-zone region while inspecting, else the user's own).</summary>
    public StageTheme EffectiveTheme => InspectMode
        ? (_showcaseBgConfig?.Theme ?? StageTheme.FfxivRegion)
        : _config.Theme;

    /// <summary>True while an examined player's shared scene is applied.</summary>
    public bool InspectShowcaseActive => InspectMode && _inspectShowcaseActive;

    /// <summary>
    /// Applies an examined player's shared scene (Vitrine). Our stage actor — built with their look — plays their pose
    /// or emote, expression, facial emote, gaze and paused frame; its bones are mirrored onto the game's Examine actor,
    /// which renders with their mods (CustomPoseService.SetMirror). The weapon isn't a bone: the game's own draw on the
    /// Examine CharaView puts it in the hands. Camera/zoom, background and particles are shown without touching the
    /// user's settings. Returns false while the stage isn't ready (try again next frame).
    /// </summary>
    public bool ApplyInspectShowcase(ShowcaseJob job)
    {
        // Wait until ForceWeaponAndPoseState (_sceneSettled) and camera calibration finished so nothing overwrites the showcase.
        if (!InspectMode || _charaView == null || !IsReady || _stylePending || !_sceneSettled || !_cameraCalibrated) return false;
        // When the game's Examine view is showing this target, wait until it is ready and ApplyWorldLook finished.
        var agent = AgentInspect.Instance();
        var gameInspectAlive = agent != null && agent->AgentInterface.IsAgentActive()
            && (_inspectTargetEntityId == 0 || agent->RequestEntityId == _inspectTargetEntityId || agent->CurrentEntityId == _inspectTargetEntityId);
        if (gameInspectAlive && (!_gameInspectReady || _gameInspectRedrawPending || _gameInspectLookPending)
            && DateTime.UtcNow - _inspectLoadedUtc < TimeSpan.FromSeconds(6)) return false;

        var ch = _charaView->GetCharacter();
        _inspectShowcaseActive = true;
        _inspectShowcasePose = 0;
        _holdEndPose = 0; _hePose = 0; _chainedPose = 0;
        _activeEmoteTimelineId = 0;
        _emoteBannerPose = 0;
        _emoteDrawsWeapon = false;
        _emoteViaController = false;
        _restoreEmoteRemaining = 0f;
        _showcaseSeekTick = 0;

        _expressionId = job.Expression;
        _facialTimelineId = job.FacialEmote;
        _facialSlot = -1;
        _facialReplayCooldown = 0;
        _isPaused = job.Paused;
        _showcasePaused = job.Paused;
        _currentAnimTime = Math.Max(0f, job.PoseTime);
        _showcaseTime = _currentAnimTime;
        _emoteElapsed = Math.Max(0f, job.EmoteElapsed);

        _charaView->SetExpression(job.Expression);

        var emotePlayed = false;
        if (job.EmoteTimeline != 0)
        {
            var emoteId = _gameData.GetEmoteIdForTimeline(job.EmoteTimeline);
            var bannerPose = emoteId != 0 ? _gameData.GetBannerPoseForEmote(emoteId) : (ushort)0;
            if (bannerPose != 0)
            {
                _activeEmoteTimelineId = job.EmoteTimeline;
                _emoteBannerPose = bannerPose;
                _emoteDrawsWeapon = _gameData.EmoteDrawsWeapon(emoteId);
                _inspectShowcasePose = bannerPose;
                _activePoseId = bannerPose;
                _charaView->SetPose(bannerPose);
                if (job.Paused && _showcaseTime > 0.01f) _charaView->SetPoseTimed(bannerPose, _showcaseTime);
                _charaView->ToggleAnimationPlayback(job.Paused);
                emotePlayed = true;
            }
            else if (ch != null)
            {
                // Non-banner body emote (e.g. /dance, /beesknees): drive via EmoteController / TimelineSequencer.
                _activeEmoteTimelineId = job.EmoteTimeline;
                _emoteDrawsWeapon = emoteId != 0 && _gameData.EmoteDrawsWeapon(emoteId);
                _activePoseId = job.Pose > 0 ? job.Pose : (ushort)1;
                _charaView->SetPose(_activePoseId); // lets SetExpression latch before the body emote starts
                BeginBodyEmote(ch, job.EmoteTimeline);
                if (job.Paused && _emoteElapsed > 0.05f)
                {
                    _restoreEmoteRemaining = _emoteElapsed;
                    _charaView->ToggleAnimationPlayback(false);
                }
                else
                {
                    _charaView->ToggleAnimationPlayback(job.Paused);
                }
                emotePlayed = true;
            }
        }

        if (!emotePlayed)
        {
            var pose = job.Pose > 0 ? job.Pose : (ushort)1;
            _inspectShowcasePose = pose;
            _activePoseId = pose;
            _charaView->SetPose(pose);
            if (job.Paused && _showcaseTime > 0.01f) _charaView->SetPoseTimed(pose, _showcaseTime);
            _charaView->ToggleAnimationPlayback(job.Paused);
        }

        if (job.FacialEmote != 0 && ch != null)
            ch->Timeline.TimelineSequencer.PlayTimeline(job.FacialEmote, null);

        // Weapon / headgear / visor (on both our _charaView fallback and the game's Examine CharaView)
        // Non-weapon emotes (/tea, /joy, /dance...) must NOT force ToggleDrawWeapon(true) on AgentInspect, or the
        // weapon sticks straight through the emote hand.
        var allowsWeapon = _activeEmoteTimelineId != 0
            ? _emoteDrawsWeapon
            : _gameData.BannerPoseAllowsWeaponDraw(_inspectShowcasePose);
        _inspectWeaponDrawn = allowsWeapon && (job.WeaponDrawn || _emoteDrawsWeapon);
        _inspectWeaponHidden = job.WeaponHidden;
        if (job.HideHeadgear is { } hideHelm) _inspectHelmHidden = hideHelm;
        if (job.CloseVisor is { } closeVisor) _inspectVisorClosed = closeVisor;

        _charaView->ToggleGearVisibility(_inspectHelmHidden, _inspectWeaponHidden, _inspectVisorClosed, false);
        if (_inspectWeaponDrawn)
        {
            _charaView->ToggleDrawWeapon(false);
            _charaView->ToggleDrawWeapon(true);
        }
        else
        {
            _charaView->ToggleDrawWeapon(false);
        }
        ApplyWeaponVisibilityToCharacter(ch, drawn: !_inspectWeaponHidden);
        ApplyInspectWeaponAndGear(animateDraw: true); // syncs drawn/sheathed state on the game's Examine CharaView

        // Camera & Zoom FIRST (so camera-gaze Mode == 1 below immediately uses the Showcase camera angles!)
        _showcaseCameraSnap = null;
        _inspectShowcaseHasCamera = false;
        _gameInspectPerspLogged = false;
        if (job.Camera is { } cam && cam.DistRatio > 0.05f)
        {
            var snap = new StageSceneSnapshot
            {
                OrbitYaw = WrapAngle(cam.Yaw),
                OrbitPitch = Math.Clamp(cam.Pitch, -0.78f, 0.88f),
                OrbitDistanceRatio = Math.Clamp(cam.DistRatio, 0.45f, 3.2f),
                CameraZoom = Math.Clamp(cam.Zoom, 0f, 195f),
                PanX = Math.Clamp(cam.PanX, -1.2f, 1.2f),
                PanYRatio = Math.Clamp(cam.PanYRatio, 0.05f, 1.35f),
            };
            _showcaseCameraSnap = snap;
            ApplyCameraSnapshot(snap);
            _inspectShowcaseHasCamera = true;
        }

        // Gaze (after Camera so Mode == 1 aims at the Showcase camera immediately)
        if (job.Gaze is { } gz && gz.Mode != 0)
        {
            _gazeMode = Math.Clamp(gz.Mode, 0, 2);
            _gazeManual = new Vector2(Math.Clamp(gz.X, -1f, 1f), Math.Clamp(gz.Y, -1f, 1f));
            _gazeHead = gz.Head;
        }
        else
        {
            _gazeMode = 0;
            _gazeManual = Vector2.Zero;
            _gazeHead = true;
        }
        ApplyGaze(force: true);

        // Lighting (applied to our _charaView fallback)
        _showcaseLighting = job.Lighting is { } l && Enum.IsDefined(typeof(LightingPreset), l) && (LightingPreset)l != LightingPreset.Custom
            ? (LightingPreset)l
            : null;
        _showcaseCustomLight = UnpackLighting(job.CustomLight);
        _showcaseFrame = Enum.IsDefined(typeof(WindowFrameStyle), job.Frame) ? (WindowFrameStyle)job.Frame : null;
        _gameInspectLightLogged = false;
        ApplyLighting();

        // Background & Particles (FollowCurrentZoneBg MUST be false so viewer's current zone doesn't override owner's region!)
        if (job.Background is { } bg && Enum.IsDefined(typeof(StageTheme), bg.Theme) && (StageTheme)bg.Theme != StageTheme.CustomImage)
        {
            _showcaseBgConfig = new Configuration
            {
                Theme = (StageTheme)bg.Theme,
                FollowCurrentZoneBg = false,
                SelectedRegionBgId = bg.Region,
                SelectedCharaCardBgId = bg.CharaCard,
                SelectedBannerBgId = bg.Banner,
                SelectedDutyBgId = bg.Duty,
                SelectedSightseeingBgId = bg.Sightseeing,
                BackgroundPanX = Math.Clamp(bg.PanX, -1f, 1f),
                BackgroundBrightness = bg.Brightness.HasValue ? Math.Clamp(bg.Brightness.Value, 0.25f, 1.35f) : _config.BackgroundBrightness,
                BackgroundBlurRadius = bg.Blur.HasValue ? Math.Clamp(bg.Blur.Value, 0, 18) : _config.BackgroundBlurRadius,
                WidescreenStage = _config.WidescreenStage,
            };
            _showcaseParticles = Enum.IsDefined(typeof(ParticleStyle), bg.Particles) ? (ParticleStyle)bg.Particles : ParticleStyle.None;
            RefreshBackground();
        }

        _log.Information($"[Gearlight] Vitrine aplicada: pose={_inspectShowcasePose}, emote={_activeEmoteTimelineId}, arma={(_inspectWeaponDrawn ? "sacada" : "guardada")}(perm={allowsWeapon}), expr={job.Expression}, facial={job.FacialEmote}, pausada={job.Paused}({_showcaseTime:F2}s/{_emoteElapsed:F2}s), yaw={(_orbitYaw - _frontYaw):F2}, pitch={_orbitPitch:F2}, pan=({_panX:F2},{_panY / Math.Max(0.3f, _charHeight):F2}), fundo={(job.Background != null ? $"{(StageTheme)job.Background.Theme}/{job.Background.Region}" : "padrão")}.");
        return true;
    }

    public void ClearInspectShowcase()
    {
        if (!_inspectShowcaseActive && _inspectShowcasePose == 0 && _showcaseBgConfig == null && _showcaseParticles == null && _showcaseLighting == null && _showcaseCustomLight == null && _showcaseFrame == null) return;
        _inspectShowcaseActive = false;
        _inspectShowcasePose = 0;
        _showcasePaused = false;
        _showcaseTime = 0f;
        if (_showcaseChEmoteTriggered || _gameInspectLightApplied)
        {
            var agent = AgentInspect.Instance();
            if (agent != null && agent->AgentInterface.IsAgentActive())
            {
                var cv = (CharaView*)&agent->CharaView;
                var ch = cv->State >= 6 ? cv->GetCharacter() : null;
                if (ch != null && _showcaseChEmoteTriggered) ch->Timeline.BaseOverride = 0;
                if (_gameInspectLightApplied) RestoreGameInspectLighting(cv);
            }
            else
            {
                _gameInspectLightApplied = false;
            }
        }
        _showcaseCameraSnap = null;
        _inspectShowcaseHasCamera = false;
        _gameInspectPerspLogged = false;
        _showcaseLoadedProp = default;
        _showcaseChEmoteTriggered = false;
        _showcaseChPropFreezeTicks = 0;
        _showcaseVfxBefore.Clear();
        _showcaseVfxLogged = false;
        _showcaseLighting = null;
        _showcaseCustomLight = null;
        _customPose.SetMirrorGaze(false, false, Vector2.Zero);
        _customPose.SetMirrorScaleSource(null);
        _customPose.SetMirror(null, null);
        var hadBg = _showcaseBgConfig != null;
        _showcaseBgConfig = null;
        _showcaseParticles = null;
        _showcaseFrame = null;
        if (hadBg) RefreshBackground();
    }

    /// <summary>All VFX objects currently in the render world (walked from the scene root; capped).</summary>
    private static void WalkWorldVfx(Action<nint> visit)
    {
        var world = World.Instance();
        if (world == null) return;
        var stack = new Stack<(nint Obj, int Depth)>();
        var root = (FFXIVClientStructs.FFXIV.Client.Graphics.Scene.Object*)world;
        if (root->ChildObject != null) stack.Push(((nint)root->ChildObject, 0));
        var budget = 20000;
        while (stack.Count > 0 && budget > 0)
        {
            var (firstPtr, depth) = stack.Pop();
            var first = (FFXIVClientStructs.FFXIV.Client.Graphics.Scene.Object*)firstPtr;
            var o = first;
            do
            {
                if (--budget <= 0) break;
                if (o->GetObjectType() == ObjectType.VfxObject) visit((nint)o);
                if (o->ChildObject != null && depth < 6) stack.Push(((nint)o->ChildObject, depth + 1));
                o = o->NextSiblingObject;
            } while (o != null && o != first);
        }
    }

    private static void SnapshotWorldVfx(HashSet<nint> into)
    {
        into.Clear();
        WalkWorldVfx(p => into.Add(p));
    }

    /// <summary>
    /// Playing the shared emote on the game's Examine actor (needed to spawn its hand prop) also spawns the emote's VFX
    /// (All Saints' Charm's star...), which then froze in place with the timeline. Hide every VFX that appeared since
    /// then near that actor; our own stage never shows emote VFX either.
    /// </summary>
    private void HideShowcaseEmoteVfx(Character* ch)
    {
        var body = AsCharacterBase(ch->GameObject.DrawObject);
        if (body == null) return;
        var center = body->DrawObject.Object.Position;
        var hidden = 0;
        WalkWorldVfx(p =>
        {
            if (_showcaseVfxBefore.Contains(p)) return;
            var v = (FFXIVClientStructs.FFXIV.Client.Graphics.Scene.VfxObject*)p;
            if (Vector3.DistanceSquared(v->DrawObject.Object.Position, center) > 6f * 6f) return;
            v->IsVisible = false;
            v->DrawObject.Object.Scale = Vector3.Zero;
            v->Color = v->Color with { W = 0f };
            hidden++;
        });
        if (hidden > 0 && !_showcaseVfxLogged)
        {
            _showcaseVfxLogged = true;
            _log.Information($"[Gearlight] Vitrine: {hidden} VFX do emote escondidos no Examine.");
        }
    }

    private void UpdateGameInspectView()
    {
        if (!InspectMode)
        {
            ClearInspectShowcase();
            RestoreGameInspectBackground();
            _gameInspectFrames = 0;
            return;
        }
        if (_inspectSelfPreview)
        {
            _customPose.SetMirror(null, null);
            _gameInspectReady = false;
            return;
        }
        var agent = AgentInspect.Instance();
        if (agent == null || !agent->AgentInterface.IsAgentActive())
        {
            _customPose.SetMirror(null, null);
            _gameInspectReady = false;
            return;
        }
        // the game's Examine may be showing someone else (a player reopened from the history): use our own actor then
        if (_inspectTargetEntityId != 0 && agent->RequestEntityId != _inspectTargetEntityId && agent->CurrentEntityId != _inspectTargetEntityId)
        {
            _customPose.SetMirror(null, null);
            _gameInspectReady = false;
            return;
        }
        var cv = (CharaView*)&agent->CharaView;
        var ch = cv->State >= 6 ? cv->GetCharacter() : null;
        var own = _charaView != null ? _charaView->GetCharacter() : null;
        if (cv->State >= 6) ApplyShowcaseLightingTo(cv);
        // showcase: our (hidden) actor plays the shared pose/emote, its bones, weapons and emote prop (e.g. /tea cup)
        // drive the game's Examine actor (which renders with their synced mods)
        if (_inspectShowcaseActive && ch != null && own != null && ch->GameObject.DrawObject != null && own->GameObject.DrawObject != null)
        {
            // Sync emote prop (WeaponSlot 2: teacup, brush, glowsticks, book...) from our stage actor onto the Examine actor.
            // A raw LoadWeapon on CharaView after Setup is skipped by CharaView's render pass; playing the emote/timeline
            // natively on the Examine actor spawns, attaches, and renders the prop (and its VFX) properly while CopyLivePose
            // locks 100% of the body/face/prop bones to our hidden actor's exact frame!
            ref var ownProp = ref own->DrawData.Weapon((DrawDataContainer.WeaponSlot)2);
            var propWid = ownProp.Weapon != null && ownProp.Weapon->ModelSetId != 0
                ? new WeaponModelId
                {
                    Id = ownProp.Weapon->ModelSetId,
                    Type = ownProp.Weapon->SecondaryId,
                    Variant = (byte)ownProp.Weapon->Variant,
                    Stain0 = ownProp.Weapon->Stain0,
                    Stain1 = ownProp.Weapon->Stain1,
                }
                : (ownProp.ModelId.Id != 0 && ownProp.ModelId.Type != 0 ? ownProp.ModelId : default);
            ref var chProp = ref ch->DrawData.Weapon((DrawDataContainer.WeaponSlot)2);
            var ownPropDraw = ownProp.DrawData.DrawObject;
            var chPropDraw = chProp.DrawData.DrawObject;
            var ownPropVis = propWid.Id != 0 && !ownProp.IsHidden && ownPropDraw != null && (ownPropDraw->Flags & 0x01) != 0;
            if (ownPropVis && !_showcaseChEmoteTriggered)
            {
                _showcaseChEmoteTriggered = true;
                _showcaseChPropFreezeTicks = 0;
                SnapshotWorldVfx(_showcaseVfxBefore);
                _showcaseVfxLogged = false;
                _showcaseLoadedProp = propWid;
                ch->Timeline.OverallSpeed = 1f;
                _gameInspectFrames = -25; // let the emote timeline tick long enough to spawn & attach the prop natively
                var emoteId = _activeEmoteTimelineId != 0
                    ? (ushort)_gameData.GetEmoteIdForTimeline(_activeEmoteTimelineId)
                    : _gameData.GetEmoteIdForBannerPose(_inspectShowcasePose);
                var ownBodyTl = (ushort)own->Timeline.TimelineSequencer.GetSlotTimeline(0);
                var playedEmote = emoteId != 0 && PlayEmoteById(ch, emoteId);
                if (!playedEmote && ownBodyTl != 0)
                {
                    ch->Timeline.BaseOverride = ownBodyTl;
                    ch->Timeline.TimelineSequencer.PlayTimeline(ownBodyTl, null);
                }
                _log.Information($"[Gearlight] Vitrine prop: disparado no Examine (prop={propWid.Id}/{propWid.Type}/{propWid.Variant}, emoteId={emoteId}, playedEmote={playedEmote}, bodyTl={ownBodyTl}).");
            }
            // Once ch's emote prop has spawned and attached, freeze ch's timeline right away (CopyLivePose drives all
            // body + prop bones from own; leaving ch's timeline running caused paused emotes like All Saints' Charm to
            // keep looping and firing star/sparkle VFX out of nowhere, or /tea cups to despawn and respawn).
            if (_showcaseChEmoteTriggered && chPropDraw != null && _gameInspectFrames <= 20)
            {
                if (++_showcaseChPropFreezeTicks >= 2)
                    _gameInspectFrames = 21;
            }
            if (_showcaseChEmoteTriggered) HideShowcaseEmoteVfx(ch);
            if (chPropDraw != null)
            {
                chProp.IsHidden = !ownPropVis;
                chPropDraw->Flags = ownPropVis ? (byte)(chPropDraw->Flags | 0x01) : (byte)(chPropDraw->Flags & ~0x01);
            }

            // Mirror MainHand / OffHand visibility from own (if an emote prop like /tea hides the weapon, hide it on Examine too!)
            ref var ownMh = ref own->DrawData.Weapon(DrawDataContainer.WeaponSlot.MainHand);
            ref var ownOh = ref own->DrawData.Weapon(DrawDataContainer.WeaponSlot.OffHand);
            ref var chMh = ref ch->DrawData.Weapon(DrawDataContainer.WeaponSlot.MainHand);
            ref var chOh = ref ch->DrawData.Weapon(DrawDataContainer.WeaponSlot.OffHand);
            var ownMhDraw = ownMh.DrawData.DrawObject;
            var ownOhDraw = ownOh.DrawData.DrawObject;
            var chMhDraw = chMh.DrawData.DrawObject;
            var chOhDraw = chOh.DrawData.DrawObject;
            var wantMhVis = !_inspectWeaponHidden && !ownPropVis && !ownMh.IsHidden && (ownMhDraw == null || (ownMhDraw->Flags & 0x01) != 0);
            if (chMhDraw != null)
            {
                chMh.IsHidden = !wantMhVis;
                chMhDraw->Flags = wantMhVis ? (byte)(chMhDraw->Flags | 0x01) : (byte)(chMhDraw->Flags & ~0x01);
            }
            if (chOh.ModelId.Id != 0 && chOhDraw != null)
            {
                var wantOhVis = !_inspectWeaponHidden && !ownPropVis && !ownOh.IsHidden && (ownOhDraw == null || (ownOhDraw->Flags & 0x01) != 0);
                chOh.IsHidden = !wantOhVis;
                chOhDraw->Flags = wantOhVis ? (byte)(chOhDraw->Flags | 0x01) : (byte)(chOhDraw->Flags & ~0x01);
            }

            _customPose.SetMirror(
                AsCharacterBase(own->GameObject.DrawObject), AsCharacterBase(ch->GameObject.DrawObject),
                AsCharacterBase(ownMhDraw), AsCharacterBase(chMhDraw),
                AsCharacterBase(ownOhDraw), AsCharacterBase(chOhDraw),
                AsCharacterBase(ownPropDraw), AsCharacterBase(chPropDraw));

            // Mirror Customize+ bone scales from the live world player (synced via Lightless/Mare) onto the Examine actor.
            CharacterBase* worldBody = null;
            if (_inspectTargetEntityId != 0)
            {
                var worldObj = _objectTable.SearchByEntityId(_inspectTargetEntityId);
                if (worldObj != null && worldObj.Address != nint.Zero)
                    worldBody = AsCharacterBase(((Character*)worldObj.Address)->GameObject.DrawObject);
            }
            _customPose.SetMirrorScaleSource(worldBody);

            // Apply Showcase Gaze directly onto ch's Havok bones (j_kubi, j_kao, j_f_eye_l/r) inside CopyLivePose:
            // AgentInspect's base CharaView never ticks portrait LookAtController/LookAtIkUpdater.
            // Mirror head turning ONLY when own's CharaViewPortrait actually enabled its head LookAt group ("base"):
            // on paused poses like Victory, FFXIV itself keeps "base" off and only turns the eyes!
            if (_gazeMode != 0)
            {
                var ownHeadEnabled = false;
                var ownBodyG = AsCharacterBase(own->GameObject.DrawObject);
                if (_gazeHead && ownBodyG != null && ownBodyG->Skeleton != null && ownBodyG->Skeleton->LookAtIkModule != null)
                {
                    var ownIk = ownBodyG->Skeleton->LookAtIkModule;
                    for (var g = 0; g < (int)ownIk->GroupCount; g++)
                    {
                        var jn = (ownIk->Groups != null && ownIk->Groups[g] != null && ownIk->PartialSkeletonCount > 0)
                            ? ownIk->Groups[g][0].GroupIdString
                            : string.Empty;
                        if ((jn.Equals("base", StringComparison.OrdinalIgnoreCase)
                             || jn.Contains("head", StringComparison.OrdinalIgnoreCase)
                             || jn.Contains("neck", StringComparison.OrdinalIgnoreCase))
                            && ownBodyG->IsLookAtEnabled(g))
                        {
                            ownHeadEnabled = true;
                            break;
                        }
                    }
                }
                _customPose.SetMirrorGaze(true, _gazeHead && ownHeadEnabled, CurrentGazeDirection());
            }
            else
            {
                _customPose.SetMirrorGaze(false, false, Vector2.Zero);
            }

            // a paused banner showcase holds its exact frame: seek back whenever the frame drifts
            if (_showcasePaused && _inspectShowcasePose != 0 && _showcaseTime > 0.01f && _charaView != null && ++_showcaseSeekTick % 10 == 0
                && MathF.Abs(_charaView->GetAnimationTime() - _showcaseTime) > 0.05f)
            {
                _charaView->SetPoseTimed(_inspectShowcasePose, _showcaseTime);
                _charaView->ToggleAnimationPlayback(true);
            }
        }
        else
        {
            _customPose.SetMirrorGaze(false, false, Vector2.Zero);
            _customPose.SetMirrorScaleSource(null);
            _customPose.SetMirror(null, null);
        }
        if (ch == null || own == null || !_cameraCalibrated || cv->Camera == null)
        {
            _gameInspectReady = false;
            return;
        }
        _gameInspectSlot = cv->ClientObjectIndex;

        // our background in its slot (its render is opaque: without it the backdrop is the game's grey). The game's
        // own value goes back before its window closes (RestoreGameInspectBackground), and we keep an extra refcount
        // while bound, releasing replaced textures after 8 frames once no command list can reference them.
        var orm = OffscreenRenderingManager.Instance();
        var idx = (int)cv->ClientObjectIndex;
        var bg = _bgTexture.HeroSliceKernelTexture != null ? _bgTexture.HeroSliceKernelTexture : _bgTexture.KernelTexture;
        if (orm != null && bg != null && idx >= 0 && idx < orm->BackgroundTextures.Length)
        {
            if (_gameInspectBgSlot < 0)
            {
                _gameInspectBgSlot = idx;
                _gameInspectPrevBg = orm->BackgroundTextures[idx].Value;
            }
            if (bg != _gameInspectBoundBg)
            {
                bg->IncRef();
                orm->BackgroundTextures[idx] = bg;
                if (_gameInspectBoundBg != null)
                    _inspectBgPendingRelease.Add(((nint)_gameInspectBoundBg, 8));
                _gameInspectBoundBg = bg;
            }
            else
            {
                orm->BackgroundTextures[idx] = bg;
            }
        }

        // Neutral and still: once the idle / weapon-draw / prop-spawn warmup finishes, freeze ch's own timeline.
        // During Showcase, CopyLivePose drives 100% of ch's body/face/gaze/prop bones from own; freezing OverallSpeed
        // stops ch's own timeline from looping and firing stray emote VFX (e.g. All Saints' Charm sparkles) while paused.
        if (++_gameInspectFrames > 20)
            ch->Timeline.OverallSpeed = 0f;

        // same camera as our stage, moved/rotated from our actor onto theirs
        var (cam, target) = ComputeCameraVectors();
        var ourPos = (Vector3)own->GameObject.Position;
        var theirPos = _gameInspectOrigPos ??= (Vector3)ch->GameObject.Position;
        var rot = ch->GameObject.Rotation - own->GameObject.Rotation;
        Vector3 Map(Vector3 v)
        {
            var d = v - ourPos;
            var c = MathF.Cos(rot);
            var sn = MathF.Sin(rot);
            return theirPos + new Vector3(d.X * c + d.Z * sn, d.Y, -d.X * sn + d.Z * c);
        }
        var sceneCam = cv->Camera;
        var rc = sceneCam->RenderCamera;
        var ourRc = _charaView->Camera != null ? _charaView->Camera->RenderCamera : null;

        // Showcase with explicit camera: switch Examine's RenderCamera to true perspective matching our CharaViewPortrait
        // 1:1 (same FoV, Near/Far planes, distance, and pitch) so head/crown perspective, pickaxe/weapon foreshortening,
        // and zoom match the owner's screen identically! Normal Examine (no Showcase camera) keeps native OrthoHeight.
        var useShowcasePersp = _inspectShowcaseHasCamera && rc != null && ourRc != null && ourRc->FoV > 0.05f;
        if (rc != null)
        {
            if (!_gameInspectOrigSaved)
            {
                _gameInspectOrigSaved = true;
                _gameInspectOrigOrtho = rc->IsOrtho;
                _gameInspectOrigFov = rc->FoV;
                _gameInspectOrigNear = rc->NearPlane;
                _gameInspectOrigFar = rc->FarPlane;
            }
            if (!_gameInspectLensLogged)
            {
                _gameInspectLensLogged = true;
                _log.Information($"[Gearlight] Inspect: câmera do Examine ortho={rc->IsOrtho}, OrthoHeight={rc->OrthoHeight:F3}, FoV={rc->FoV:F3}, ZoomRatio={cv->ZoomRatio:F3}, chRot={ch->GameObject.Rotation:F2}, ownRot={own->GameObject.Rotation:F2}.");
            }
            if (rc->IsOrtho && rc->OrthoHeight > 0.01f && _gameInspectOrthoBase <= 0f)
                _gameInspectOrthoBase = rc->OrthoHeight;
            if (useShowcasePersp)
            {
                _gameInspectPerspActive = true;
                rc->IsOrtho = false;
                rc->FoV = ourRc->FoV;
                rc->FoV_2 = ourRc->FoV_2;
                rc->NearPlane = ourRc->NearPlane;
                rc->FarPlane = ourRc->FarPlane;
                rc->StandardZ = ourRc->StandardZ;
                rc->FiniteFarPlane = ourRc->FiniteFarPlane;
                rc->ProjectionMatrix = ourRc->ProjectionMatrix;
                rc->ProjectionMatrix2 = ourRc->ProjectionMatrix2;
                if (!_gameInspectPerspLogged && _gameInspectFrames >= 5)
                {
                    _gameInspectPerspLogged = true;
                    _log.Information($"[Gearlight] Vitrine perspectiva no Examine: camZoom={_cameraZoom:F1}, FoV={rc->FoV:F3}, ourM22={MathF.Abs(ourRc->ProjectionMatrix.M22):F3}, ourM22_2={MathF.Abs(ourRc->ProjectionMatrix2.M22):F3}, dist={_orbitDistance:F2}(h={_charHeight:F2}), near={rc->NearPlane:F3}, far={rc->FarPlane:F1}.");
                }
            }
            else if (rc->IsOrtho && rc->OrthoHeight > 0.01f)
            {
                rc->OrthoHeight = _gameInspectOrthoBase / _gameInspectZoom;
            }
        }
        if (!useShowcasePersp)
        {
            var nativeDist = Vector3.Distance(sceneCam->Position, sceneCam->LookAtVector);
            if (nativeDist < 0.05f || nativeDist > 50f) nativeDist = 5f;
            cam = target + Vector3.Normalize(cam - target) * nativeDist;
        }
        if (_gameInspectOrigPos is { } op && Vector3.DistanceSquared((Vector3)ch->GameObject.Position, op) > 1e-6f)
            ch->SetPosition(op.X, op.Y, op.Z); // undo the actor move of the previous attempt

        // Height: for normal Examine (no showcase camera), anchor to the examined character's centered full-body height
        // (vanilla Examine aims high for shorter races like Lalafell / female Au Ra, pushing their feet near the bottom).
        // When a Showcase supplies explicit camera framing, use the owner's exact PanY directly above their feet.
        if (_gameInspectNativeLookY == null)
        {
            var nativeY = sceneCam->LookAtVector.Y;
            var idealY = theirPos.Y + _charHeight * 0.53f;
            var maxLift = MathF.Max(0.06f, _gameInspectOrthoBase * 0.08f);
            _gameInspectNativeLookY = Math.Clamp(idealY, nativeY - maxLift, nativeY);
            var neutralTarget = new Vector3(_baseOrigin.X, _baseOrigin.Y + _charHeight * FullBodyCenterOffset, _baseOrigin.Z);
            _gameInspectRefTargetY = Map(neutralTarget).Y; // in their space (actors may stand at different heights)
        }
        if (!_inspectShowcaseHasCamera)
        {
            var dy = _gameInspectNativeLookY.Value - _gameInspectRefTargetY;
            target.Y += dy;
            cam.Y += dy;
        }

        sceneCam->Position = Map(cam);
        sceneCam->LookAtVector = Map(target);
        sceneCam->Vector_1 = new Vector3(0f, 1f, 0f);

        // aspect only (same as our own camera), so the wider hero column isn't stretched
        var renderAspect = UsesSplitHeroColumn ? ActiveHeroAspect : _stageAspect;
        if (_config.WidescreenStage && rc != null && renderAspect > 0.55f && renderAspect < 2.4f)
        {
            rc->AspectRatio = renderAspect;
            if (MathF.Abs(rc->ProjectionMatrix.M22) > 0.001f)
                rc->ProjectionMatrix.M11 = rc->ProjectionMatrix.M22 / renderAspect;
            if (MathF.Abs(rc->ProjectionMatrix2.M22) > 0.001f)
                rc->ProjectionMatrix2.M11 = rc->ProjectionMatrix2.M22 / renderAspect;
        }
        if (!_gameInspectReady) _log.Information($"[Gearlight] Inspect: mostrando o CharaView do Examine do jogo (slot {cv->ClientObjectIndex}).");
        _gameInspectReady = true;

        // Mods of the examined player: Penumbra resolves this actor (441) to the examined player's (synced) collection,
        // but caches that per actor address, and this actor is never destroyed: a lookup made before the player's name
        // arrived (or a previous examined player) sticks. A moment after it shows: clear that cache, then reload the
        // model's parts in place (Penumbra refuses to redraw window actors) with the look the player has in the world.
        // Sync plugins (Mare, Lightless...) apply a modded hairstyle / Glamourer outfit on that actor, the Examine data
        // only has the server's look.
        if (_gameInspectRedrawPending && ++_gameInspectRedrawFrames == 8)
        {
            _gameInspectRedrawPending = false;
            var reset = _modIntegration.ResetPenumbraObjectCache(force: true);
            _gameInspectLookPending = true;
            _gameInspectLookFrames = 0;
            var world = _inspectTargetEntityId != 0 ? _objectTable.SearchByEntityId(_inspectTargetEntityId) : null;
            _log.Information($"[Gearlight] Inspect diag Penumbra: cache renovado={reset}; Examine({ch->GameObject.ObjectIndex}) = {_modIntegration.DescribeCollection(ch->GameObject.ObjectIndex)}; "
                             + (world != null ? $"jogador no mundo({world.ObjectIndex}) = {_modIntegration.DescribeCollection(world.ObjectIndex)}" : "jogador não está no mundo perto"));
        }
        if (_gameInspectLookPending && ++_gameInspectLookFrames >= 2)
        {
            _gameInspectLookPending = false;
            var world = _inspectTargetEntityId != 0 ? _objectTable.SearchByEntityId(_inspectTargetEntityId) : null;
            _gameInspectDiagFrames = 150;
            _gameInspectLookSettle = 6; // a few frames for the reloaded parts to show
            ApplyWorldLook(ch, world != null && world.Address != nint.Zero ? (Character*)world.Address : null);
        }
        if (_gameInspectLookSettle > 0) _gameInspectLookSettle--;
        if (_gameInspectDiagFrames > 0 && --_gameInspectDiagFrames == 0)
        {
            var world = _inspectTargetEntityId != 0 ? _objectTable.SearchByEntityId(_inspectTargetEntityId) : null;
            _ = world;
            _log.Information($"[Gearlight] Inspect diag mods: modelo do Examine: {_modIntegration.DescribeDrawObject((nint)ch->GameObject.DrawObject)}.");
        }
    }

    /// <summary>
    /// The world body differs (a sync plugin changed race / body): the Examine keeps the server's body. Tried and dropped:
    /// CharaView.SetModelData (keeps the old model), clearing CharacterDataCopied/Loaded (the game doesn't reload), and
    /// DisableDraw/EnableDraw with the world data (right body, but the CharaView pass never draws that model — it vanished).
    /// </summary>
    private bool TrySwapGameInspectBody(Character* worldChara, Human* worldHuman)
    {
        _gameInspectBodySwapTried = true;
        _log.Information($"[Gearlight] Inspect: corpo do mundo diferente (raça {worldHuman->Customize.Race}): o Examine mostra o corpo do servidor.");
        return false;
    }

    /// <summary>
    /// Reloads the examined model's face, hair, tail/ears and every gear slot in place, so their files go through
    /// Penumbra again. With the player in the world nearby, their live look (customize + armor) is used.
    /// </summary>
    private void ApplyWorldLook(Character* ch, Character* worldChara)
    {
        try
        {
            var model = (CharacterBase*)ch->GameObject.DrawObject;
            if (model == null || model->GetModelType() != CharacterBase.ModelType.Human) return;
            var human = (Human*)model;
            // the world player's MODEL, not its game-object data: Glamourer (what sync plugins drive) changes the
            // model in place (e.g. hairstyle 8 on the model while the character data still says 2)
            var worldModel = worldChara != null ? (CharacterBase*)worldChara->GameObject.DrawObject : null;
            var worldHuman = worldModel != null && worldModel->GetModelType() == CharacterBase.ModelType.Human ? (Human*)worldModel : null;
            var cust = worldHuman != null ? worldHuman->Customize
                       : worldChara != null ? worldChara->DrawData.CustomizeData : ch->DrawData.CustomizeData;
            var cur = ch->DrawData.CustomizeData;
            var sameBody = cur.Race == cust.Race && cur.Sex == cust.Sex && cur.Tribe == cust.Tribe && cur.BodyType == cust.BodyType;
            // Sync plugins can change the race / body (Glamourer through Lightless, Mare...): the Examine data only has
            // the server's body. That needs a new model: ask the game's Examine CharaView to load one with the world
            // model's look (once per examined player), then this runs again on the new model.
            if (!sameBody && worldHuman != null && !_gameInspectBodySwapTried && TrySwapGameInspectBody(worldChara, worldHuman))
                return;
            if (!sameBody) cust = cur; // the body couldn't be rebuilt: keep the examined model's own face / hair

            var colDesc = _modIntegration.DescribeCollection(ch->GameObject.ObjectIndex);
            var isIndividualCol = colDesc.Contains("individual=True", StringComparison.Ordinal);
            // Sync plugins (Lightless, Mare...) assign a non-Default temporary collection where individual=False;
            // still force-reload equipment slots so Penumbra resolves every modded piece through that collection.
            var hasModCol = isIndividualCol || (colDesc.Contains("válida=True", StringComparison.Ordinal) && !colDesc.StartsWith("Default", StringComparison.OrdinalIgnoreCase));
            var custChanged = !cur.Data.SequenceEqual(cust.Data);
            var customizeOk = true;
            if (custChanged || hasModCol)
            {
                ch->DrawData.CustomizeData = cust;
                // zeroed ids = "changed": the game reloads those parts (Glamourer forces hair the same way)
                human->HairId = 0;
                human->FaceId = 0;
                human->TailEarId = 0;
                var data = stackalloc byte[0x80];
                new Span<byte>(data, 0x80).Clear();
                *(CustomizeData*)data = cust;
                customizeOk = human->UpdateDrawData((Human.DrawData*)data, true);
                var updatedH = EstimateCharacterHeight(ch, cust.Race);
                if (MathF.Abs(updatedH - _charHeight) > 0.005f)
                {
                    _charHeight = updatedH;
                    if (_inspectShowcaseHasCamera && _showcaseCameraSnap != null)
                        ApplyCameraSnapshot(_showcaseCameraSnap);
                }
            }

            EquipmentModelId headFinal = default;
            for (var i = 0; i < 10; i++)
            {
                var id = worldHuman != null ? worldHuman->EquipmentModels[i]
                         : worldChara != null ? worldChara->DrawData.EquipmentModelIds[i] : ch->DrawData.EquipmentModelIds[i];
                // Headgear hidden on the world actor (e.g. /displayhead off or Glamourer Hat: Show=false) zeroes out
                // worldHuman->EquipmentModels[0] while DrawData.EquipmentModelIds[0] still holds the actual head item.
                // Preserve the head item so Examine / Showcase can show it whenever headgear is visible on stage!
                if (i == 0 && id.Value == 0)
                {
                    if (worldChara != null && worldChara->DrawData.EquipmentModelIds[0].Value != 0)
                        id = worldChara->DrawData.EquipmentModelIds[0];
                    else if (ch->DrawData.EquipmentModelIds[0].Value != 0)
                        id = ch->DrawData.EquipmentModelIds[0];
                }
                if (i == 0)
                {
                    headFinal = id;
                    if (id.Value != 0 && !_inspectHelmHidden && ch->DrawData.IsHatHidden)
                        ch->DrawData.HideHeadgear(0, false);
                }
                if (!hasModCol && ch->DrawData.EquipmentModelIds[i].Value == id.Value && (i != 0 || human->EquipmentModels[0].Value == id.Value)) continue;
                ch->DrawData.LoadEquipment((DrawDataContainer.EquipmentSlot)i, &id, true);
            }
            // Facewear / Glasses: copy from the world actor too (Glamourer/synced glasses aren't in EquipmentModels[0..9]).
            ushort gl0 = 0;
            if (worldChara != null)
            {
                for (var g = 0; g < 2 && g < worldChara->DrawData.GlassesIds.Length && g < ch->DrawData.GlassesIds.Length; g++)
                {
                    var gid = worldChara->DrawData.GlassesIds[g];
                    if (g == 0) gl0 = gid;
                    if (ch->DrawData.GlassesIds[g] != gid || (hasModCol && gid != 0))
                        ch->DrawData.SetGlasses(g, gid);
                    if (worldHuman != null)
                    {
                        var gm = worldHuman->GlassesModels[g];
                        if (gm.Value != 0 && (human->GlassesModels[g].Value != gm.Value || hasModCol))
                            human->SetGlassesSlotModel((uint)g, &gm);
                    }
                }
            }
            // weapons: Glamourer (sync) swaps the world player's weapon models without touching its game data, so they
            // are read from the weapon models themselves and loaded the way Glamourer does (skip game object)
            var weapons = 0;
            if (worldChara != null)
            {
                for (var w = 0; w < 2; w++)
                {
                    var slot = (DrawDataContainer.WeaponSlot)w;
                    var wm = worldChara->DrawData.Weapon(slot).Weapon;
                    if (wm == null) continue;
                    var wid = new WeaponModelId { Id = wm->ModelSetId, Type = wm->SecondaryId, Variant = (byte)wm->Variant, Stain0 = wm->Stain0, Stain1 = wm->Stain1 };
                    var cur2 = ch->DrawData.Weapon(slot).ModelId;
                    if (cur2.Id == wid.Id && cur2.Type == wid.Type && cur2.Variant == wid.Variant && cur2.Stain0 == wid.Stain0 && cur2.Stain1 == wid.Stain1) continue;
                    ch->DrawData.LoadWeapon(slot, wid, 1, 0, 1, 0, false);
                    weapons++;
                }
            }
            var worldScaleInfo = "";
            if (worldModel != null && worldModel->Skeleton != null && worldModel->Skeleton->PartialSkeletonCount > 0
                && worldModel->Skeleton->PartialSkeletons != null && worldModel->Skeleton->PartialSkeletons[0].HavokPoses.Length > 0)
            {
                var wp = worldModel->Skeleton->PartialSkeletons[0].GetHavokPose(0);
                var wl = wp != null ? wp->GetSyncedPoseLocalSpace() : null;
                if (wp != null && wp->Skeleton != null && wl != null && wl->Data != null)
                {
                    var parts = new List<string>();
                    for (var b = 0; b < Math.Min(wp->Skeleton->Bones.Length, wl->Length); b++)
                    {
                        var bn = wp->Skeleton->Bones[b].Name.String;
                        if (bn is "n_root" or "j_kosi" or "j_kao")
                        {
                            var sc = wl->Data[b].Scale;
                            parts.Add($"{bn}=({sc.X:F2},{sc.Y:F2},{sc.Z:F2})");
                        }
                    }
                    if (parts.Count > 0) worldScaleInfo = $", scales=[{string.Join(" ", parts)}]";
                }
            }
            _log.Information($"[Gearlight] Inspect: modelo recarregado ({weapons} arma(s) trocada(s), rosto/cabelo={customizeOk}, head={headFinal.Id}/{headFinal.Variant}(hatHid={ch->DrawData.IsHatHidden},gl={gl0}), custH={cust.Height}->h={_charHeight:F2}{worldScaleInfo}, visual do mundo={(worldChara != null ? (sameBody ? "sim" : "corpo diferente") : "não, jogador longe")}).");
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "[Gearlight] Inspect: falha ao recarregar o modelo examinado.");
        }
    }

    /// <summary>
    /// A paused scene is being restored: the game only pauses the animation once its timeline is ready, so for a few
    /// frames the pose would visibly play. The stage stays hidden (background only, no message) until the pause holds,
    /// for at most ~2 s.
    /// </summary>
    public bool HoldingForPause =>
        // Examine: hidden until the examined model got its world look (height, hair, outfit), so it doesn't pop
        // (and, for a moment, until the game's Examine view takes over from our own actor; never for long)
        (InspectMode && DateTime.UtcNow - _inspectLoadedUtc < TimeSpan.FromSeconds(2.5)
         && (!_gameInspectReady || _gameInspectRedrawPending || _gameInspectLookPending || _gameInspectLookSettle > 0))
        || (_isSetup && _framesRenderedSinceOpen < 2) // just (re)opened: the target still holds an old / empty (black) frame
        || (_isSetup && _supersampler.WaitingToActivate) // high-res targets about to come in: show the character once, not twice
        || _charaView != null && _isSetup && _isPaused && !InspectMode && !_customPose.HasActivePose && _ticksSinceSetup < 180
        && (_pauseStableFrames < 4 || _restoreEmoteRemaining > 0f || _postModReapplyTicks > 0 || _pausedEmotePropWarmupTicks > 0);

    // The game reports "paused" as soon as it is asked, before the timeline (slower on a cold start / plugin reload)
    // actually stops: count frames where the animation time really doesn't move.
    private float _pauseSampleTime = -1f;
    private int _framesRenderedSinceOpen;
    private (bool, float) _lastSupersampleState;
    private int _pauseStableFrames;

    private void SamplePauseStability()
    {
        if (_charaView == null || !_isSetup || _stylePending) { _pauseStableFrames = 0; _pauseSampleTime = -1f; return; }
        var t = _charaView->GetAnimationTime();
        if (_isPaused && MathF.Abs(t - _pauseSampleTime) < 0.0005f) _pauseStableFrames++;
        else _pauseStableFrames = 0;
        _pauseSampleTime = t;
    }

    public bool TryGetRenderTexture(out ImTextureID textureId, out Vector2 textureSize)
    {
        textureId = ImTextureID.Null;
        textureSize = Vector2.Zero;

        if (InspectMode && _gameInspectReady)
        {
            if (HoldingForPause) return false; // world look still being applied (see HoldingForPause)
            var grtm = RenderTargetManager.Instance();
            var gtex = grtm != null ? grtm->GetCharaViewTexture(_gameInspectSlot) : null;
            if (gtex != null && gtex->D3D11ShaderResourceView != null && gtex->ActualWidth > 0 && gtex->ActualHeight > 0)
            {
                textureId = new ImTextureID(gtex->D3D11ShaderResourceView);
                textureSize = new Vector2(gtex->ActualWidth, gtex->ActualHeight);
                return true;
            }
        }

        if (_charaView == null || !_isSetup || _charaView->State < 6 || !_cameraCalibrated || _stylePending)
            return false;
        if (HoldingForPause || IsHoldingTryOnFrame) return false;

        var rtm = RenderTargetManager.Instance();
        if (rtm == null) return false;

        var idx = _charaView->ClientObjectIndex;
        var tex = rtm->GetCharaViewTexture(idx);
        if (tex == null && idx < (uint)rtm->CharaViewTextures.Length)
            tex = rtm->CharaViewTextures[(int)idx].Value;

        if (tex == null || tex->D3D11ShaderResourceView == null)
            return false;

        if (tex->ActualWidth == 0 || tex->ActualHeight == 0)
            return false;

        textureId = new ImTextureID(tex->D3D11ShaderResourceView);
        textureSize = new Vector2(tex->ActualWidth, tex->ActualHeight);
        return true;
    }

    public string SupersamplingStatus => _supersampler.IsActive
        ? $"{_supersampler.ActiveScale:0.#}x"
        : _supersampler.DisabledReason != null ? Loc.T("indisponível") : Loc.T("desligado");

    public string? SupersamplingDisabledReason => _supersampler.DisabledReason;
    public string? GlamourerWarning => _modIntegration.GlamourerWarning;

    /// <summary>True when the user orbited/panned/zoomed away from the camera preset.</summary>
    public bool HasUserCamera => _userCamera != null;

    public string GetRenderDebugInfo()
    {
        if (_charaView == null || !_isSetup) return Loc.T("Inativo");
        if (TryGetRenderTexture(out _, out var size))
            return $"Slot {_charaView->ClientObjectIndex} (Obj {_charaView->ClientObjectId}) • {(int)size.X}x{(int)size.Y} ({(UsesSplitHeroColumn ? "HeroCol" : "Full")}) • SSAA: {SupersamplingStatus} • Mods: {_modIntegration.GetModsStatusSummary()}";
        return Loc.T("Estado {0}/6 • Slot {1} (Obj {2})", _charaView->State, _charaView->ClientObjectIndex, _charaView->ClientObjectId);
    }

    private ulong ComputeLocalPlayerSignature()
    {
        var local = _objectTable.LocalPlayer;
        if (local == null) return 0;

        ulong hash = 14695981039346656037UL;
        void Mix(ulong v) { hash ^= v; hash *= 1099511628211UL; }

        Mix(local.ClassJob.RowId);
        if (_gameData.GetLiveGlasses() is { } glasses) Mix(glasses.Item1);
        var invMgr = FFXIVClientStructs.FFXIV.Client.Game.InventoryManager.Instance();
        var eq = invMgr != null ? invMgr->GetInventoryContainer(FFXIVClientStructs.FFXIV.Client.Game.InventoryType.EquippedItems) : null;
        if (eq != null)
        {
            for (var i = 0; i < 14 && i < eq->Size; i++)
            {
                var item = eq->GetInventorySlot(i);
                if (item == null) continue;
                Mix(item->ItemId);
                Mix(item->GlamourId);
                Mix(item->GetStain(0));
                Mix(item->GetStain(1));
            }
        }

        return hash;
    }

    private void ClearOffscreenBackgroundSlot()
    {
        if (_charaView == null) return;
        var idx = (int)_charaView->ClientObjectIndex;
        var orm = OffscreenRenderingManager.Instance();
        if (orm != null && idx >= 0 && idx < orm->BackgroundTextures.Length)
        {
            var cur = orm->BackgroundTextures[idx].Value;
            if (cur != null && (cur == _bgTexture.KernelTexture || cur == _bgTexture.HeroSliceKernelTexture || cur == _lastBoundStageBg))
            {
                orm->BackgroundTextures[idx] = null;
            }
        }
        _lastBoundStageBg = null;
    }

    public void ReleaseView(bool forRebuild = false)
    {
        if (!forRebuild && !InspectMode) RestoreGameInspectBackground();
        _modIntegration.ClearCustomizePlus();
        _customPose.ClearTargetCharacterBase();
        ClearOffscreenBackgroundSlot();
        _isSetup = false;
        _stylePending = false;
        _modsSynced = false;
        _cameraCalibrated = false;
        _loadedSettleFrames = 0;
        _holdEndPose = 0; _hePose = 0; _chainedPose = 0;
        if (!forRebuild && !_tryOnRebuild) _tryOnHoldingFrame = false;

        if (_charaView != null)
        {
            try
            {
                _charaView->Release();
                _charaView->Dtor(0);
                IMemorySpace.Free(_charaView, (ulong)sizeof(CharaViewPortrait));
            }
            catch (Exception ex)
            {
                _log.Error(ex, "Erro ao liberar CharaViewPortrait");
            }
            finally
            {
                _charaView = null;
            }
        }

        if (_ownedCharData != null)
        {
            try
            {
                IMemorySpace.Free(_ownedCharData, (ulong)sizeof(CharaViewCharacterData));
            }
            catch (Exception ex)
            {
                _log.Error(ex, "Erro ao liberar CharaViewCharacterData");
            }
            finally
            {
                _ownedCharData = null;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_isSetup && !_skipShutdownSave) SaveSceneSnapshot();
        ClearInspectShowcase();
        if (_lightShim != 0) { System.Runtime.InteropServices.Marshal.FreeHGlobal(_lightShim); _lightShim = 0; }
        _customPose.SetLiveSource(null);
        SetPosePropHidden(false);
        RestoreGameInspectBackground();
        ReleaseView();
        FlushInspectBgReleases();
        _supersampler.Dispose();
        _modIntegration.Dispose();
        _bgTexture.Dispose();
    }
}
