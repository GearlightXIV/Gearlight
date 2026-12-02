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

    private DateTime _showcaseNextCheckUtc;
    private volatile string? _showcaseUploadedOk;   // "key|hash" set by the upload callback (thread pool)
    private volatile bool _showcaseUploadFailed;
    private DateTime? _showcaseLastUploadUtc;
    private object? _showcaseAppliedFor;            // the InspectSnapshot whose showcase was handled
    private string? _showcaseStatus;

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
        if (_showcaseUploadFailed)
        {
            _showcaseUploadFailed = false;
            _showcaseStatus = Loc.T("Não foi possível enviar a vitrine agora; tento de novo em instantes.");
        }

        if (!_config.ShowcaseShare || Showcase == null || _inspect != null || DateTime.UtcNow < _showcaseNextCheckUtc) return;
        _showcaseNextCheckUtc = DateTime.UtcNow.AddMinutes(10);
        if (_gameData.LocalIdentity() is not { } me) return;

        var key = ShowcaseService.Key(me.Name, me.World);
        var doc = BuildShowcaseDoc();
        var json = JsonConvert.SerializeObject(doc);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        if (_config.ShowcaseUploadedHash.TryGetValue(key, out var last) && last == hash) return;

        if (!_config.ShowcaseSecrets.TryGetValue(key, out var secret))
        {
            secret = ShowcaseService.NewSecret();
            _config.ShowcaseSecrets[key] = secret;
            _config.Save();
        }
        Showcase.Upload(me.Name, me.World, secret, doc, ok =>
        {
            if (ok) _showcaseUploadedOk = $"{key}|{hash}";
            else _showcaseUploadFailed = true;
        });
    }

    /// <summary>The window closed: the user is done with the stage, send the showcase now if it changed.</summary>
    private void ShowcaseOnWindowClosed()
    {
        if (_config.ShowcaseShare) _showcaseNextCheckUtc = DateTime.UtcNow.AddSeconds(2);
    }

    /// <summary>The user's scene for every job they set up on the stage (custom images and .pose files stay local).</summary>
    private ShowcaseDoc BuildShowcaseDoc()
    {
        _stageRenderer.FlushJobStage();
        var doc = new ShowcaseDoc();
        var jobs = _config.StageByJob.Keys
            .Union(_config.PreferredPoseByJob.Keys)
            .Union(_config.PreferredEmoteTimelineByJob.Keys)
            .Where(j => j != 0);
        foreach (var job in jobs)
        {
            var st = _config.StageByJob.GetValueOrDefault(job);
            var pose = _config.PreferredPoseByJob.TryGetValue(job, out var p) && p > 0
                ? p
                : _config.AutoBattleStance ? _gameData.GetDefaultBattlePose(job) : (ushort)1;
            var bgChoice = _config.BackgroundPerJob ? _config.BackgroundByJob.GetValueOrDefault(job) : JobBackgroundChoice.Capture(_config);
            ShowcaseBackground? bg = null;
            if (bgChoice != null && bgChoice.Theme != StageTheme.CustomImage)
                bg = new ShowcaseBackground
                {
                    Theme = (int)bgChoice.Theme,
                    Region = bgChoice.RegionId,
                    CharaCard = bgChoice.CharaCardId,
                    Banner = bgChoice.BannerBgId,
                    PanX = bgChoice.PanX,
                    Particles = (int)(bgChoice.Particles ?? _config.GetEffectiveParticles()),
                };
            doc.Jobs[job.ToString()] = new ShowcaseJob
            {
                Pose = pose,
                EmoteTimeline = _config.PreferredEmoteTimelineByJob.GetValueOrDefault(job),
                Expression = st?.ExpressionId ?? 0,
                Paused = st?.Paused ?? false,
                PoseTime = st?.PoseTime ?? 0f,
                WeaponDrawn = st?.WeaponDrawn ?? true,
                WeaponHidden = st?.WeaponHidden ?? false,
                Background = bg,
            };
        }
        return doc;
    }

    /// <summary>While examining: fetch the player's showcase once and apply it for the job they are on.</summary>
    private void TickInspectShowcase()
    {
        if (_inspect is not { } ins || Showcase == null || !_config.ShowcaseView || ReferenceEquals(_showcaseAppliedFor, ins)) return;
        var (state, doc) = Showcase.Get(ins.Name, ins.World);
        if (state == ShowcaseService.State.Loading) return;
        if (state != ShowcaseService.State.Found || doc == null
            || !doc.Jobs.TryGetValue(ins.Gearset.ClassJobId.ToString(), out var job))
        {
            _showcaseAppliedFor = ins; // no showcase for this player / job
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
