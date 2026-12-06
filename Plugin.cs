using Gearlight.Localization;
using Gearlight.Rendering;
using Gearlight.Services;
using Gearlight.Windows;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Newtonsoft.Json;

namespace Gearlight;

public sealed class Plugin : IDalamudPlugin
{
    public const string CommandPrimary = "/gearlight";
    public const string CommandAlias = "/armory";

    public static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    public static IChatGui? ChatGui { get; private set; }

    private readonly ICommandManager _commandManager;
    private readonly IFramework _framework;
    private readonly IClientState _clientState;
    private readonly WindowSystem _windowSystem = new("Gearlight");
    private readonly CustomPoseService _customPoseService;
    private readonly CharacterStageRenderer _stageRenderer;
    private readonly GearActionService _gearActions;
    private readonly BisService _bisService;
    private readonly FfFonts _fonts;
    private readonly ArmoryWindow _armoryWindow;
    private readonly HotkeyService _hotkey;
    private readonly InspectService _inspect;

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commandManager,
        IFramework framework,
        IClientState clientState,
        IObjectTable objectTable,
        IPlayerState playerState,
        IDataManager dataManager,
        ITextureProvider textureProvider,
        ITextureReadbackProvider textureReadback,
        IGameGui gameGui,
        ITargetManager targetManager,
        IAddonLifecycle addonLifecycle,
        IGameInteropProvider gameInterop,
        ISigScanner sigScanner,
        IKeyState keyState,
        IGamepadState gamepadState,
        ICondition condition,
        IToastGui toastGui,
        IChatGui chatGui,
        IPluginLog pluginLog)
    {
        PluginInterface = pluginInterface;
        ChatGui = chatGui;
        _commandManager = commandManager;
        _framework = framework;
        _clientState = clientState;

        var config = pluginInterface.GetPluginConfig() as Configuration;
        if (config == null && MigrateLegacyConfig(pluginInterface, pluginLog) is { } migrated)
        {
            config = migrated;
            config.Save();
        }
        if (config == null)
        {
            // First run: start in the game client's language when we have it (English otherwise).
            config = new Configuration
            {
                UiLanguage = clientState.ClientLanguage switch
                {
                    Dalamud.Game.ClientLanguage.Japanese => "ja",
                    Dalamud.Game.ClientLanguage.German => "de",
                    Dalamud.Game.ClientLanguage.French => "fr",
                    _ => "en",
                },
            };
        }
        config.CharaViewSlotId = 3; // internal: DyePreview slot (native Penumbra support); no longer user-facing
        if (config.Version < 12)
        {
            // Slot 3 (DyePreview / 443): native Penumbra mod support without colliding with Character ('C' = 0), Examine (1), TryOn (2), or Portrait (4)!
            config.CharaViewSlotId = 3;
            config.MirrorGlamourerOutfit = true;
            if (config.Version < 8)
            {
                config.Theme = StageTheme.FfxivRegion;
                config.FollowCurrentZoneBg = true;
                config.SelectedRegionBgId = 18;
                config.BackgroundBrightness = 0.88f;
                config.BackgroundPanX = 0.0f;
                config.Lighting = LightingPreset.NaturalStudio;
            }
            config.EnableFxaa = true;
            config.FxaaPasses = 2;
            config.Version = 12;
            config.Save();
        }

        if (config.Version < 13)
        {
            // v13: native 2x CharaView supersampling (real geometric AA instead of only post-process filtering).
            config.CharaViewSupersampleScale = 2.0f;
            config.Version = 13;
            config.Save();
        }

        if (config.Version < 14)
        {
            // v14: the shortcut became configurable. Configs from before keep the Ctrl+C they had; new ones get Alt+C.
            config.HotkeyModifier = 0;
            config.HotkeyKey = 0x43;
            config.Version = 14;
            config.Save();
        }

        if (config.Version < 15)
        {
            // v15: Alt+C is Discord's "save clip" key. Anyone who never turned the shortcut on moves to Shift+C;
            // a shortcut already in use stays as it is.
            if (!config.EnableOpenHotkey && config.HotkeyModifier == 2 && config.HotkeyKey == 0x43)
                config.HotkeyModifier = 1;
            config.Version = 15;
            config.Save();
        }

        if (config.Version < 16)
        {
            // v16: particle styles are saved per job. Jobs saved before keep what they showed until now.
            var old = config.AnimateParticles ? ParticleStyle.Stardust : ParticleStyle.None;
            foreach (var choice in config.BackgroundByJob.Values)
                choice.Particles ??= old;
            config.Version = 16;
            config.Save();
        }

        if (config.Version < 17)
        {
            // v17: a job seen for the first time used to inherit the previous job's expression, so most jobs ended up
            // with one nobody picked. Back to neutral once; new jobs now start neutral.
            foreach (var st in config.StageByJob.Values)
            {
                st.ExpressionId = 0;
                st.FacialEmoteTimelineId = 0;
            }
            config.SelectedExpressionId = 0;
            config.SelectedFacialEmoteTimelineId = 0;
            config.Version = 17;
            config.Save();
        }

        // Custom background images became a list: keep the one in use in it.
        if (!string.IsNullOrWhiteSpace(config.CustomBackgroundPath)
            && !config.CustomBackgroundPaths.Contains(config.CustomBackgroundPath, StringComparer.OrdinalIgnoreCase))
        {
            config.CustomBackgroundPaths.Insert(0, config.CustomBackgroundPath);
            config.Save();
        }

        // Localization must be ready before any service builds display strings.
        var langDir = Path.Combine(pluginInterface.ConfigDirectory.FullName, "lang");
        try { Directory.CreateDirectory(langDir); } catch { /* optional drop-in folder */ }
        Loc.Initialize(langDir, pluginLog);
        Loc.SetLanguage(config.UiLanguage);

        _disposeLog = pluginLog;
        var gameData = new GameDataService(dataManager, playerState, objectTable, pluginLog);
        _gearActions = new GearActionService(gameGui, condition, addonLifecycle, toastGui, pluginLog);
        _customPoseService = new CustomPoseService(gameInterop, sigScanner, pluginInterface.ConfigDirectory.FullName, pluginLog);
        _bisService = new BisService(dataManager, config, pluginLog);
        _fonts = new FfFonts(pluginInterface);
        var bgTexture = new ProceduralBackgroundTexture(textureProvider, textureReadback, dataManager, gameData, pluginLog);
        var modIntegration = new ModIntegrationService(pluginInterface, gameData, pluginLog);
        _stageRenderer = new CharacterStageRenderer(clientState, objectTable, condition, pluginLog, gameData, bgTexture, modIntegration, _customPoseService, config);
        var backdropRenderer = new StageBackdropRenderer(textureProvider, _fonts);
        var fxaa = new FxaaPostProcessor(pluginLog);

        var honorific = new HonorificBridge(pluginInterface, commandManager);
        var photo = new StagePhotoService(textureProvider, textureReadback, pluginLog);
        _armoryWindow = new ArmoryWindow(config, gameData, _gearActions, _customPoseService, _bisService, _stageRenderer, backdropRenderer, fxaa, _fonts, textureProvider, clientState, honorific, photo);
        _windowSystem.AddWindow(_armoryWindow);
        _armoryWindow.Gamepad = gamepadState;
        _armoryWindow.Showcase = new ShowcaseService(pluginLog);
        _hotkey = new HotkeyService(keyState, config, ToggleMainUi, _armoryWindow.HandleEscape);
        _inspect = new InspectService(gameGui, objectTable, targetManager, addonLifecycle, gameInterop, gameData, config, pluginLog);
        _inspect.Inspected += _armoryWindow.ShowInspect;
        // Penumbra caches each actor's collection by address and the Examine actor is never destroyed: clear that
        // cache before the examined model loads, so it (skeleton included, e.g. IVCS) loads with the right player's mods
        _inspect.GameWindowLoading += () => { if (config.UseGearlightInspect) modIntegration.ResetPenumbraObjectCache(); };
        _armoryWindow.CloseGameInspectWindow = _inspect.CloseGameWindow;
        _armoryWindow.BuildLocalInspectSnapshot = _inspect.BuildLocalSnapshot;

        var cmdInfo = new CommandInfo(OnCommand)
        {
            HelpMessage = Loc.T("Abre a Gearlight (Visualizador 3D de Personagem, Gearsets e Equipamentos). Use /gearlight <job> (ex.: /gearlight war) para abrir direto num job."),
        };
        _commandManager.AddHandler(CommandPrimary, cmdInfo);
        // /armory is the old name, kept working but hidden from the command list so it isn't listed twice.
        _commandManager.AddHandler(CommandAlias, new CommandInfo(OnCommand) { ShowInHelp = false });

        pluginInterface.UiBuilder.Draw += _windowSystem.Draw;
        pluginInterface.UiBuilder.Draw += _armoryWindow.DrawFileDialogs;
        pluginInterface.UiBuilder.OpenMainUi += ToggleMainUi;
        pluginInterface.UiBuilder.OpenConfigUi += ToggleMainUi;
        _framework.Update += OnFrameworkUpdate;
        _clientState.Logout += OnLogout;
    }

    /// <summary>The plugin was called "AetherArmory" before 1.1; its settings live under that InternalName.</summary>
    private const string LegacyInternalName = "AetherArmory";

    /// <summary>
    /// One-time migration from the former name: copies pluginConfigs/AetherArmory.json (settings) and the
    /// pluginConfigs/AetherArmory/ folder (poses, languages). The old files are left untouched as a backup.
    /// </summary>
    private static Configuration? MigrateLegacyConfig(IDalamudPluginInterface pi, IPluginLog log)
    {
        try
        {
            var root = pi.ConfigDirectory.Parent;
            if (root == null) return null;

            var oldFile = Path.Combine(root.FullName, LegacyInternalName + ".json");
            if (!File.Exists(oldFile)) return null;

            var json = File.ReadAllText(oldFile).Replace(
                $"\"{LegacyInternalName}.Configuration, {LegacyInternalName}\"",
                "\"Gearlight.Configuration, Gearlight\"");
            var config = JsonConvert.DeserializeObject<Configuration>(json);
            if (config == null) return null;

            var oldDir = new DirectoryInfo(Path.Combine(root.FullName, LegacyInternalName));
            if (oldDir.Exists) CopyDirectory(oldDir, pi.ConfigDirectory);

            log.Information($"[Gearlight] Configurações migradas de {LegacyInternalName}.");
            return config;
        }
        catch (Exception ex)
        {
            log.Warning(ex, $"[Gearlight] Falha ao migrar configurações de {LegacyInternalName}; usando padrão.");
            return null;
        }
    }

    private static void CopyDirectory(DirectoryInfo source, DirectoryInfo target)
    {
        target.Create();
        foreach (var file in source.GetFiles())
        {
            var dest = Path.Combine(target.FullName, file.Name);
            if (!File.Exists(dest)) file.CopyTo(dest);
        }
        foreach (var sub in source.GetDirectories())
            CopyDirectory(sub, new DirectoryInfo(Path.Combine(target.FullName, sub.Name)));
    }

    private void OnCommand(string command, string args)
    {
        // "/gearlight war" (job abbreviation, job name or gearset name) opens straight on that gearset.
        if (!string.IsNullOrWhiteSpace(args)) _armoryWindow.OpenForQuery(args);
        else ToggleMainUi();
    }

    private void ToggleMainUi()
    {
        _armoryWindow.Toggle();
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        var dt = (float)framework.UpdateDelta.TotalSeconds;
        _hotkey.Update();
        _armoryWindow.TickGamepad();
        _inspect.Update();
        _gearActions.Update(dt);
        _armoryWindow.TickBackground();
        _stageRenderer.Update(_armoryWindow.IsOpen, dt);
    }

    private void OnLogout(int type, int code)
    {
        SafeDispose(_armoryWindow.OnLogout, "janela (logout)");
        SafeDispose(_inspect.OnLogout, "inspect (logout)");
        SafeDispose(_gearActions.OnLogout, "ações de equipamento (logout)");
        SafeDispose(() => _stageRenderer.ReleaseView(), "palco 3D (logout)");
    }

    public void Dispose()
    {
        SafeDispose(() => _framework.Update -= OnFrameworkUpdate, "evento Update");
        SafeDispose(() => _clientState.Logout -= OnLogout, "evento Logout");
        SafeDispose(() => PluginInterface.UiBuilder.Draw -= _windowSystem.Draw, "evento Draw");
        SafeDispose(() => PluginInterface.UiBuilder.Draw -= _armoryWindow.DrawFileDialogs, "evento DrawFileDialogs");
        SafeDispose(() => PluginInterface.UiBuilder.OpenMainUi -= ToggleMainUi, "evento OpenMainUi");
        SafeDispose(() => PluginInterface.UiBuilder.OpenConfigUi -= ToggleMainUi, "evento OpenConfigUi");

        SafeDispose(() => _commandManager.RemoveHandler(CommandPrimary), "comando /gearlight");
        SafeDispose(() => _commandManager.RemoveHandler(CommandAlias), "comando /armory");
        SafeDispose(_windowSystem.RemoveAllWindows, "WindowSystem");

        // each part on its own: one failure must not skip the rest (a skipped hook dispose leaks the hook and the
        // plugin can't be loaded again until the game restarts). Dispose hooks before the stage/window frees actors.
        SafeDispose(_inspect.Dispose, "inspect");
        SafeDispose(_customPoseService.Dispose, "poses custom");
        SafeDispose(_armoryWindow.Dispose, "janela");
        SafeDispose(_gearActions.Dispose, "ações de equipamento");
        SafeDispose(_bisService.Dispose, "BiS");
        SafeDispose(_fonts.Dispose, "fontes");
    }

    private IPluginLog? _disposeLog;

    private void SafeDispose(Action dispose, string what)
    {
        try { dispose(); }
        catch (Exception ex) { _disposeLog?.Error(ex, $"[Gearlight] Falha ao descarregar: {what}."); }
    }
}
