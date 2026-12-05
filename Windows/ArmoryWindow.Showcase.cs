using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Dalamud.Bindings.ImGui;
using Gearlight.Localization;
using Gearlight.Rendering;
using Gearlight.Services;
using Newtonsoft.Json;

namespace Gearlight.Windows;

/// <summary>
/// Vitrine (showcase, beta): opt-in sharing of the user's stage scene per job (pose / emote, expression, paused frame,
/// weapon, game background, particles) through the Gearlight server, and showing the shared scene of players the user
/// examines. Both are off until turned on in Settings. See <see cref="ShowcaseService"/>.
/// </summary>
public sealed partial class ArmoryWindow
{
    /// <summary>Set by the plugin.</summary>
    public ShowcaseService? Showcase { get; set; }

    /// <summary>Set by the plugin: builds an Examine snapshot of the local player for self-previewing the showcase.</summary>
    public Func<InspectSnapshot?>? BuildLocalInspectSnapshot { get; set; }

    private DateTime _showcaseNextCheckUtc;
    private volatile string? _showcaseUploadedOk;   // "key|hash" set by the upload callback (thread pool)
    private volatile int _showcaseUploadFailCode;   // 0 = none, -1 = transient/network, >0 = HTTP status code
    private DateTime? _showcaseLastUploadUtc;
    private object? _showcaseAppliedFor;            // the InspectSnapshot whose showcase was handled
    private bool _showcasePreviewingSelf;
    private volatile string? _showcaseStatus;

    /// <summary>
    /// Framework tick: uploads the user's showcase when it changed — at most every 10 minutes, and when the window
    /// closes (the server's free plan has a small daily write budget shared by everyone).
    /// </summary>
    private void TickShowcaseUpload()
    {
        if (_showcaseUploadedOk is { } done)
        {
            _showcaseUploadedOk = null;
            var parts = done.Split('|');
            _config.ShowcaseUploadedHash[parts[0]] = parts[1];
            _config.Save();
            _showcaseLastUploadUtc = DateTime.Now;
            _showcaseStatus = null;
        }
        var failCode = Interlocked.Exchange(ref _showcaseUploadFailCode, 0);
        if (failCode != 0)
        {
            if (failCode == 403)
            {
                _showcaseStatus = Loc.T("Vitrine recusada pelo servidor (chave diferente de um envio anterior).");
                _showcaseNextCheckUtc = DateTime.UtcNow.AddMinutes(60);
            }
            else if (failCode == 413)
            {
                _showcaseStatus = Loc.T("Vitrine grande demais para o servidor.");
                _showcaseNextCheckUtc = DateTime.UtcNow.AddMinutes(60);
            }
            else
            {
                _showcaseStatus = Loc.T("Não foi possível enviar a vitrine agora; tento de novo em instantes.");
            }
        }

        if (!_config.ShowcaseShare || Showcase == null || _inspect != null || _tryOnMode || DateTime.UtcNow < _showcaseNextCheckUtc) return;
        _showcaseNextCheckUtc = DateTime.UtcNow.AddMinutes(10);
        TryUploadShowcase(force: false);
    }

    /// <summary>Builds and uploads the user's showcase if it changed (or always when <paramref name="force"/> is true).</summary>
    private void TryUploadShowcase(bool force)
    {
        if (Showcase == null || _inspect != null || _tryOnMode || _gameData.LocalIdentity() is not { } me) return;

        var key = ShowcaseService.Key(me.Name, me.World);
        var doc = BuildShowcaseDoc();
        var json = JsonConvert.SerializeObject(doc);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        if (!force && _config.ShowcaseUploadedHash.TryGetValue(key, out var last) && last == hash) return;

        if (force && _config.ShowcaseUploadedHash.TryGetValue(key, out var lastForce) && lastForce == hash)
        {
            _showcaseStatus = Loc.T("Vitrine já está atualizada.");
            return;
        }

        if (!_config.ShowcaseSecrets.TryGetValue(key, out var secret))
        {
            secret = ShowcaseService.NewSecret();
            _config.ShowcaseSecrets[key] = secret;
            _config.Save();
        }
        var started = Showcase.Upload(me.Name, me.World, secret, doc, (ok, status) =>
        {
            if (ok) _showcaseUploadedOk = $"{key}|{hash}";
            else _showcaseUploadFailCode = status.HasValue ? (int)status.Value : -1;
        });
        if (started && force) _showcaseStatus = Loc.T("Enviando vitrine...");
    }

    /// <summary>The window closed: the user is done with the stage, send the showcase now if it changed.</summary>
    private void ShowcaseOnWindowClosed()
    {
        if (_config.ShowcaseShare) _showcaseNextCheckUtc = DateTime.UtcNow.AddSeconds(2);
    }

    private static float Round2(float v) => MathF.Round(v, 2);
    private static float Round3(float v) => MathF.Round(v, 3);
    private static float WrapAngle(float rad)
    {
        if (!float.IsFinite(rad)) return 0f;
        rad %= MathF.Tau;
        if (rad > MathF.PI) rad -= MathF.Tau;
        if (rad < -MathF.PI) rad += MathF.Tau;
        return rad;
    }

    /// <summary>The user's scene for every job they set up on the stage (custom images and .pose files stay local).</summary>
    private ShowcaseDoc BuildShowcaseDoc()
    {
        _stageRenderer.FlushJobStage();
        var doc = new ShowcaseDoc();
        var activeStageJob = _inspect == null && !_stageRenderer.InspectMode ? _stageRenderer.ActiveClassJobId : 0u;
        var jobs = _config.StageByJob.Keys
            .Union(_config.PreferredPoseByJob.Keys)
            .Union(_config.PreferredEmoteTimelineByJob.Keys)
            .Union(_config.BackgroundByJob.Keys);
        if (activeStageJob != 0) jobs = jobs.Append(activeStageJob);

        var liveCamera = activeStageJob != 0 ? _stageRenderer.CaptureLiveCamera() : null;
        var currentZoneRegion = _gameData.GetLoadingImageIdForTerritory(_clientState.TerritoryType);

        foreach (var job in jobs.Where(j => j != 0).Distinct().OrderBy(j => j))
        {
            var st = _config.StageByJob.GetValueOrDefault(job);
            var pose = _config.PreferredPoseByJob.TryGetValue(job, out var p) && p > 0
                ? p
                : _config.AutoBattleStance ? _gameData.GetDefaultBattlePose(job) : (ushort)1;
            // the job on stage right now: exactly what is on screen (the per-job copy is saved a moment later)
            var onStage = job == activeStageJob;
            var bgChoice = !_config.BackgroundPerJob || onStage
                ? JobBackgroundChoice.Capture(_config)
                : _config.BackgroundByJob.GetValueOrDefault(job);
            ShowcaseBackground? bg = null;
            if (bgChoice != null && bgChoice.Theme != StageTheme.CustomImage)
            {
                // If the owner follows their current zone, resolve the actual visible region ID so viewers don't get a stale ID.
                var regionId = bgChoice.Theme == StageTheme.FfxivRegion && bgChoice.FollowCurrentZone && currentZoneRegion > 0
                    ? currentZoneRegion
                    : bgChoice.RegionId;
                bg = new ShowcaseBackground
                {
                    Theme = (int)bgChoice.Theme,
                    Region = regionId,
                    CharaCard = bgChoice.CharaCardId,
                    Banner = bgChoice.BannerBgId,
                    Duty = bgChoice.DutyId,
                    Sightseeing = bgChoice.SightseeingId,
                    PanX = Round3(bgChoice.PanX),
                    Brightness = Round2(_config.BackgroundBrightness),
                    Blur = _config.BackgroundBlurRadius,
                    Particles = (int)(bgChoice.Particles ?? _config.GetEffectiveParticles()),
                };
            }

            var camSnap = (onStage ? liveCamera : null)
                ?? st?.Camera
                ?? CharacterStageRenderer.PresetToCameraSnapshot(st?.CameraPreset ?? _config.CameraPreset);
            var cam = new ShowcaseCamera
            {
                Yaw = Round3(WrapAngle(camSnap.OrbitYaw)),
                Pitch = Round3(camSnap.OrbitPitch),
                DistRatio = Round3(camSnap.OrbitDistanceRatio),
                Zoom = Round2(camSnap.CameraZoom),
                PanX = Round3(camSnap.PanX),
                PanYRatio = Round3(camSnap.PanYRatio),
            };

            ShowcaseGaze? gaze = null;
            if (st != null && st.GazeMode != 0)
                gaze = new ShowcaseGaze
                {
                    Mode = st.GazeMode,
                    X = Round3(st.GazeX),
                    Y = Round3(st.GazeY),
                    Head = st.GazeHead,
                };

            var paused = st?.Paused ?? false;
            var emoteTl = _config.PreferredEmoteTimelineByJob.GetValueOrDefault(job);
            var lighting = st?.Lighting ?? _config.Lighting;

            doc.Jobs[job.ToString()] = new ShowcaseJob
            {
                Pose = pose,
                EmoteTimeline = emoteTl,
                Expression = st?.ExpressionId ?? 0,
                FacialEmote = st?.FacialEmoteTimelineId ?? 0,
                Paused = paused,
                PoseTime = paused ? Round3(st?.PoseTime ?? 0f) : 0f,
                EmoteElapsed = paused && emoteTl != 0 ? Round2(st?.EmoteElapsed ?? 0f) : 0f,
                WeaponDrawn = st?.WeaponDrawn ?? true,
                WeaponHidden = st?.WeaponHidden ?? false,
                HideHeadgear = st is { UseHeadgearOverride: true } && st.HideHeadgearOverride,
                CloseVisor = st is { CloseVisorOverride: true } ? true : null,
                Lighting = lighting != LightingPreset.Custom ? (int)lighting : null,
                CustomLight = lighting == LightingPreset.Custom ? CharacterStageRenderer.PackLighting(_stageRenderer.GetLightingValues(LightingPreset.Custom)) : null,
                Camera = cam,
                Gaze = gaze,
                Background = bg,
                Frame = (int)ShareableFrame(bgChoice?.Frame ?? _config.WindowFrame, job),
            };
        }
        return doc;
    }

    /// <summary>While examining: fetch the player's showcase once and apply it for the job they are on.</summary>
    private void TickInspectShowcase()
    {
        if (_inspect is not { } ins || Showcase == null || (!_config.ShowcaseView && !_showcasePreviewingSelf) || ReferenceEquals(_showcaseAppliedFor, ins)) return;
        var (state, doc) = Showcase.Get(ins.Name, ins.World);
        if (state == ShowcaseService.State.Loading) return;
        if (state != ShowcaseService.State.Found || doc == null
            || !doc.Jobs.TryGetValue(ins.Gearset.ClassJobId.ToString(), out var job))
        {
            _showcaseAppliedFor = ins; // no showcase for this player / job
            if (_showcasePreviewingSelf)
            {
                ShowToast(state == ShowcaseService.State.Failed
                    ? Loc.T("Não foi possível buscar a vitrine no servidor agora.")
                    : Loc.T("Nenhuma vitrine salva no servidor para este job ainda."));
            }
            return;
        }
        if (_stageRenderer.ApplyInspectShowcase(job)) _showcaseAppliedFor = ins;
    }

    /// <summary>Small "SHOWCASE" tag in the Examine card when the player's shared scene is on stage.</summary>
    private void DrawInspectShowcaseTag(ImDrawListPtr dl, Vector2 pos, string name, float s)
    {
        if (!_stageRenderer.InspectShowcaseActive) return;
        using (_fonts.MiedingerSmall.Push())
        {
            var label = Loc.T("Vitrine").ToUpperInvariant();
            var ts = ImGui.CalcTextSize(label);
            var d = MathF.Round(3f * s);
            StageBackdropRenderer.DrawDiamondFilled(dl, new Vector2(pos.X + d, pos.Y + ts.Y * 0.5f), d, ImGui.ColorConvertFloat4ToU32(ColGold));
            dl.AddText(new Vector2(MathF.Round(pos.X + d * 2f + 5f * s), MathF.Round(pos.Y)), ImGui.ColorConvertFloat4ToU32(ColGold), label);
            if (ImGui.IsMouseHoveringRect(pos, pos + new Vector2(ts.X + d * 2f + 5f * s, ts.Y)))
                ImGui.SetTooltip(Loc.T("Cena compartilhada por {0}: a pose, o fundo e as partículas que essa pessoa escolheu.", name));
        }
    }

    /// <summary>Settings: the two showcase switches, what is sent, and removing it from the server.</summary>
    private void DrawShowcaseSettings(float dScale)
    {
        DrawFf80SectionDivider(Loc.T("VITRINE (BETA)"), dScale);
        var share = _config.ShowcaseShare;
        if (ImGui.Checkbox(Loc.T("Compartilhar minha cena com quem me examinar"), ref share))
        {
            _config.ShowcaseShare = share;
            _config.Save();
            _showcaseNextCheckUtc = DateTime.UtcNow.AddSeconds(3);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(Loc.T("Quem usa a Gearlight e examinar você vê a sua pose, fundo e partículas de cada job.\nSuas imagens e arquivos .pose não são enviados."));

        var view = _config.ShowcaseView;
        if (ImGui.Checkbox(Loc.T("Ver a cena de quem eu examino"), ref view))
        {
            _config.ShowcaseView = view;
            _config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(Loc.T("Ao examinar alguém que compartilha a vitrine, mostra a pose, o fundo e as partículas dessa pessoa."));

        if (_showcaseStatus != null) ImGui.TextColored(ColTextDim, _showcaseStatus);
        else if (_config.ShowcaseShare && _showcaseLastUploadUtc is { } at)
            ImGui.TextColored(ColTextDim, Loc.T("Vitrine atualizada às {0}.", at.ToString("HH:mm")));

        if (_config.ShowcaseShare && Showcase != null && _inspect == null && !_tryOnMode)
        {
            if (DrawFf80ActionButton("##ShowcaseUploadNow", Loc.T("Atualizar vitrine agora"), new Vector2(-1f, ImGui.GetFrameHeight()), primaryGold: true, dScale))
            {
                _showcaseNextCheckUtc = DateTime.UtcNow.AddMinutes(10);
                TryUploadShowcase(force: true);
            }
            if (BuildLocalInspectSnapshot != null
                && DrawFf80ActionButton("##ShowcasePreviewSelf", Loc.T("Ver como os outros me veem"), new Vector2(-1f, ImGui.GetFrameHeight()), primaryGold: false, dScale))
            {
                if (BuildLocalInspectSnapshot() is { } selfSnap)
                {
                    Showcase.Invalidate(selfSnap.Name, selfSnap.World);
                    CloseGameInspectWindow?.Invoke();
                    _showcasePreviewingSelf = true;
                    ShowInspect(selfSnap, remember: false, selfPreview: true);
                }
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(Loc.T("Busca a sua vitrine direto do servidor e abre o modo Examine na sua própria personagem."));
        }

        if (Showcase != null && _gameData.LocalIdentity() is { } me && _config.ShowcaseSecrets.TryGetValue(ShowcaseService.Key(me.Name, me.World), out var secret))
        {
            if (DrawFf80ActionButton("##ShowcaseDelete", Loc.T("Apagar minha vitrine do servidor"), new Vector2(-1f, ImGui.GetFrameHeight()), primaryGold: false, dScale))
            {
                var key = ShowcaseService.Key(me.Name, me.World);
                _config.ShowcaseShare = false;
                _config.ShowcaseUploadedHash.Remove(key);
                _config.Save();
                Showcase.Delete(me.Name, me.World, secret, ok =>
                    _showcaseStatus = ok ? Loc.T("Vitrine apagada do servidor.") : Loc.T("Não foi possível apagar agora; tente de novo."));
            }
        }
    }
}
