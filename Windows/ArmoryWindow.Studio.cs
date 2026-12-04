using Gearlight.Localization;
using System.Numerics;
using Gearlight.Rendering;
using Gearlight.Services;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;

namespace Gearlight.Windows;

/// <summary>Drawer Studio 3D: cenário, AA/supersampling, iluminação, câmera, poses, emotes e .pose.</summary>
public sealed partial class ArmoryWindow
{
    private void DrawStudioTab(GearsetInfo? selectedGearset, float dScale)
    {
        DrawFf80DrawerHeader(Loc.T("ESTÚDIO 3D"), dScale);

        if (ImGui.BeginChild("##StudioScroll", Vector2.Zero, false))
        {
            var gap = MathF.Round(5f * dScale);
            DrawScenesSection(selectedGearset, dScale);
            DrawFf80SectionDivider(Loc.T("CENÁRIO DE FUNDO"), dScale);
            if (DrawFf80ActionButton("##OpenBgGallery", Loc.T("Abrir galeria de fundos"), new Vector2(ImGui.GetContentRegionAvail().X, MathF.Round(ImGui.GetFrameHeight())), primaryGold: true, dScale))
            {
                _activeDrawer = OverlayDrawer.Backgrounds;
                _bgCategorySynced = false;
            }

            var animPart = _config.AnimateParticles;
            if (ImGui.Checkbox(Loc.T("Partículas"), ref animPart)) { _config.AnimateParticles = animPart; if (animPart && _config.ParticleStyle == ParticleStyle.None) _config.ParticleStyle = ParticleStyle.Stardust; _config.Save(); }
            ImGui.SameLine();
            var turn = _config.AutoTurntable;
            if (ImGui.Checkbox(Loc.T("Giro 360° Auto"), ref turn)) { _config.AutoTurntable = turn; _config.Save(); }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(Loc.T("O personagem gira devagar no palco. Arrastar a câmera pausa o giro por alguns segundos; ao desligar, a câmera volta ao ângulo anterior."));
            if (_config.AutoTurntable)
            {
                var secs = Math.Clamp(_config.TurntableSecondsPerTurn, 5, 120);
                ImGui.SetNextItemWidth(MathF.Round(ImGui.GetContentRegionAvail().X * 0.62f));
                if (ImGui.SliderInt("##TurntableSpeed", ref secs, 5, 120, Loc.T("Uma volta a cada %d s")))
                    _config.TurntableSecondsPerTurn = secs;
                if (ImGui.IsItemDeactivatedAfterEdit()) _config.Save();
                ImGui.SameLine();
                var rev = _config.TurntableReverse;
                if (ImGui.Checkbox(Loc.T("Inverter sentido"), ref rev)) { _config.TurntableReverse = rev; _config.Save(); }
            }


            DrawFf80SectionDivider(Loc.T("ILUMINAÇÃO & CÂMERA"), dScale);
            if (DrawFf80ActionButton("##OpenLightingGallery", Loc.T("Abrir iluminação & câmera"), new Vector2(ImGui.GetContentRegionAvail().X, MathF.Round(ImGui.GetFrameHeight())), primaryGold: true, dScale))
                _activeDrawer = OverlayDrawer.Lighting;

            // Portrait poses, emotes and expressions live in the bottom pose picker; only .pose files are set up here.
            DrawFf80SectionDivider(Loc.T("POSE PERSONALIZADA (.pose)"), dScale);
            var poseLocked = StageLocked;
            if (poseLocked)
            {
                ImGui.TextColored(ColTextDim, Loc.T("Cena travada: destrave no cadeado da barra de baixo para mudar a pose."));
                ImGui.BeginDisabled();
            }
            var tabAvailW = ImGui.GetContentRegionAvail().X;
            {
                ImGui.TextColored(_customPose.IsHookActive ? ColGold : new Vector4(1f, 0.45f, 0.42f, 1f),
                    _customPose.IsHookActive
                        ? (_customPose.ActivePose != null
                            ? Loc.T("Pose Ativa: {0} ({1} ossos)", _customPose.ActivePose.Name, _customPose.ActivePose.TotalBoneCount)
                            : Loc.T("Hook Havok ativo • Selecione um arquivo .pose abaixo:"))
                        : Loc.T("Hook Havok indisponível neste patch."));

                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputTextWithHint("##PoseFolderPath", Loc.T("Pasta com arquivos .pose (Brio / Anamnesis / Ktisis)..."), ref _poseFolderDraft, 260))
                {
                    _config.CustomPoseFolder = _poseFolderDraft.Trim();
                    _config.Save();
                    _cachedPoseFiles = null;
                }

                // Quick known-folder preset chips (Gearlight / Brio / Ktisis / Anamnesis)
                var knownFolders = _customPose.DiscoverKnownPoseFolders();
                if (knownFolders.Count > 0)
                {
                    var chipGap = MathF.Round(4f * dScale);
                    for (var fi = 0; fi < knownFolders.Count; fi++)
                    {
                        if (fi > 0) ImGui.SameLine(0, chipGap);
                        var (fLabel, fPath) = knownFolders[fi];
                        var curResolved = _customPose.ResolvePoseFolder(_config.CustomPoseFolder);
                        var isCur = curResolved.Equals(fPath, StringComparison.OrdinalIgnoreCase);
                        var chipW = MathF.Round(ImGui.CalcTextSize(fLabel).X + 14f * dScale);
                        if (DrawFf80ActionButton($"##poseDirChip_{fi}", fLabel, new Vector2(chipW, MathF.Round(20f * dScale)), false, dScale, highlighted: isCur))
                        {
                            _poseFolderDraft = fPath;
                            _config.CustomPoseFolder = fPath;
                            _config.Save();
                            _cachedPoseFiles = null;
                        }
                    }
                }

                var halfBtnW = MathF.Floor((tabAvailW - gap) * 0.5f);
                var pBtnH = MathF.Round(22f * dScale);
                if (DrawFf80ActionButton("##ScanPosesBtn", Loc.T("Atualizar Lista"), new Vector2(halfBtnW, pBtnH), false, dScale))
                    _cachedPoseFiles = _customPose.ScanPoseFiles(_config.CustomPoseFolder);
                ImGui.SameLine(0, gap);
                if (DrawFf80ActionButton("##OpenPoseDirBtn", Loc.T("Abrir Pasta"), new Vector2(halfBtnW, pBtnH), false, dScale))
                {
                    var openPath = _customPose.ResolvePoseFolder(_config.CustomPoseFolder);
                    try
                    {
                        Directory.CreateDirectory(openPath);
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{openPath}\"") { UseShellExecute = true });
                    }
                    catch { /* ignore explorer launch failure */ }
                }

                var applyPos = _config.CustomPoseApplyPosition;
                if (ImGui.Checkbox(Loc.T("Aplicar Posição"), ref applyPos)) { _config.CustomPoseApplyPosition = applyPos; _config.Save(); }
                ImGui.SameLine();
                var applyScl = _config.CustomPoseApplyScale;
                if (ImGui.Checkbox(Loc.T("Aplicar Escala"), ref applyScl)) { _config.CustomPoseApplyScale = applyScl; _config.Save(); }

                _cachedPoseFiles ??= _customPose.ScanPoseFiles(_config.CustomPoseFolder);
                ImGui.SetNextItemWidth(-1);
                ImGui.InputTextWithHint("##CustomPoseSearch", Loc.T("Filtrar arquivos .pose..."), ref _poseSearch, 48);

                ImGui.PushStyleColor(ImGuiCol.ChildBg, ColGlassWell);
                ImGui.PushStyleColor(ImGuiCol.Border, ColBorder);
                if (ImGui.BeginChild("##CustomPoseFileList", new Vector2(0, MathF.Round(112f * dScale)), true))
                {
                    if (_cachedPoseFiles.Count == 0)
                    {
                        ImGui.TextWrapped(Loc.T("Nenhum arquivo .pose encontrado. Coloque arquivos .pose na pasta ou selecione a pasta do Brio/Anamnesis acima."));
                    }
                    else
                    {
                        foreach (var pf in _cachedPoseFiles)
                        {
                            if (!string.IsNullOrWhiteSpace(_poseSearch) && !pf.RelativePath.Contains(_poseSearch, StringComparison.OrdinalIgnoreCase))
                                continue;
                            var isAct = string.Equals(_stageRenderer.ActiveCustomPosePath, pf.FullPath, StringComparison.OrdinalIgnoreCase);
                            if (ImGui.Selectable($"{pf.RelativePath}##cpf_{pf.FullPath}", isAct))
                            {
                                if (!_stageRenderer.ApplyCustomPoseFile(pf.FullPath))
                                    ShowToast(Loc.T("Arquivo .pose inválido ou sem dados de ossos."));
                            }
                        }
                    }
                }
                ImGui.EndChild();
                ImGui.PopStyleColor(2);

                if (_customPose.HasActivePose)
                {
                    if (DrawFf80ActionButton("##ClearCustomPoseBtn", Loc.T("Remover Pose Custom (.pose)"), new Vector2(tabAvailW, pBtnH), false, dScale))
                        _stageRenderer.ClearCustomPose();
                }
            }

            if (poseLocked) ImGui.EndDisabled();

            DrawFf80SectionDivider(Loc.T("MODS & OPÇÕES"), dScale);
            var mirrorGlam = _config.MirrorGlamourerOutfit;
            if (ImGui.Checkbox(Loc.T("Espelhar roupa/visual do Glamourer"), ref mirrorGlam))
            {
                _config.MirrorGlamourerOutfit = mirrorGlam;
                _config.Save();
                if (!_tryOnMode)
                {
                    if (selectedGearset != null) _stageRenderer.LoadGearsetPreview(selectedGearset);
                    else _stageRenderer.LoadLocalPlayer();
                }
            }

            var mirrorCplus = _config.MirrorCustomizePlus;
            if (ImGui.Checkbox(Loc.T("Aplicar perfil do Customize+"), ref mirrorCplus))
            {
                _config.MirrorCustomizePlus = mirrorCplus;
                _config.Save();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(Loc.T("Copia o perfil ativo do Customize+ da sua personagem para o palco 3D (temporário; seus perfis não são alterados)."));

            var autoBattle = _config.AutoBattleStance;
            if (ImGui.Checkbox(Loc.T("Pose de batalha automática"), ref autoBattle)) { _config.AutoBattleStance = autoBattle; _config.Save(); }

            var headOvr = _config.UseHeadgearOverride;
            if (ImGui.Checkbox(Loc.T("Ocultar elmo na prévia"), ref headOvr))
            {
                _config.UseHeadgearOverride = headOvr;
                _config.HideHeadgearOverride = headOvr;
                _config.Save();
                _stageRenderer.SetGearVisibilityLive(headOvr, _config.CloseVisorOverride);
            }

            var visorOvr = _config.CloseVisorOverride;
            if (ImGui.Checkbox(Loc.T("Alternar visor do elmo"), ref visorOvr))
            {
                _config.CloseVisorOverride = visorOvr;
                _config.Save();
                _stageRenderer.SetGearVisibilityLive(_config.UseHeadgearOverride && _config.HideHeadgearOverride, visorOvr);
            }

            DrawStudioSettingsSection(dScale);
        }
        ImGui.EndChild();
    }

    /// <summary>Plugin settings (language, shortcut, anti-aliasing, supersampling) — kept together at the end of Studio 3D.</summary>
    private void DrawStudioSettingsSection(float dScale)
    {
        DrawShowcaseSettings(dScale);
        DrawFf80SectionDivider(Loc.T("CONFIGURAÇÕES"), dScale);
        if (DrawFf80ActionButton("##ReplayTour", Loc.T("Rever o tour da Gearlight"), new Vector2(-1f, ImGui.GetFrameHeight()), primaryGold: false, dScale))
            StartTour();
        var languages = Loc.Available;
        var langIdx = Math.Max(0, languages.ToList().FindIndex(l => l.Code.Equals(Loc.CurrentCode, StringComparison.OrdinalIgnoreCase)));
        var langNames = languages.Select(l => l.Name).ToArray();
        ImGui.SetNextItemWidth(-1);
        if (ImGui.Combo("##UiLanguage", ref langIdx, langNames, langNames.Length))
        {
            _config.UiLanguage = languages[langIdx].Code;
            Loc.SetLanguage(_config.UiLanguage);
            _config.Save();
            _cleanup = null;
            _jobsOverview = null;
            _facewearList = null;
            RefreshData(selectEquipped: false);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Idioma / Language");

        var showBis = _config.ShowBisBadges;
        if (ImGui.Checkbox(Loc.T("Consultar e mostrar BiS online (The Balance / XivGear)"), ref showBis))
        {
            _config.ShowBisBadges = showBis;
            _config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(Loc.T("Busca automaticamente os conjuntos BiS oficiais de combate (The Balance / XivGear) e mostra indicadores nos slots. Quando desligado, nenhuma consulta online de BiS é feita (DoH/DoL usa apenas dados locais do jogo)."));

        DrawOnlineSourcesToggle();
        DrawGamepadSetting();

        var useInspect = _config.UseGearlightInspect;
        if (ImGui.Checkbox(Loc.T("Abrir o Inspect (Examine) na Gearlight"), ref useInspect)) { _config.UseGearlightInspect = useInspect; _config.Save(); }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(Loc.T("Ao examinar alguém, a Gearlight mostra o personagem em 3D com os equipamentos no lugar da janela do jogo."));

        var showVitals = _config.ShowVitals;
        if (ImGui.Checkbox(Loc.T("Mostrar barras de HP/MP"), ref showVitals)) { _config.ShowVitals = showVitals; _config.Save(); }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(Loc.T("Barras de HP e MP (CP/GP para crafters e gatherers) no topo do palco."));

        var matStats = _config.ShowMateriaStats;
        if (ImGui.Checkbox(Loc.T("Mostrar status das matérias nos slots"), ref matStats)) { _config.ShowMateriaStats = matStats; _config.Save(); }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(Loc.T("Resumo curto embaixo de cada peça no palco, por exemplo CRT +108  DH +54."));

        var reduceAnim = _config.ReduceAnimations;
        if (ImGui.Checkbox(Loc.T("Reduzir animações"), ref reduceAnim)) { _config.ReduceAnimations = reduceAnim; _config.Save(); }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(Loc.T("Desliga as animações da interface: gavetas deslizando, slots aparecendo em sequência, brilho suave dos botões, barra de EXP enchendo e o item level contando."));

        var fadeMenus = _config.FadeOverGameMenus;
        if (ImGui.Checkbox(Loc.T("Ficar transparente sob menus do jogo"), ref fadeMenus)) { _config.FadeOverGameMenus = fadeMenus; _config.Save(); }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(Loc.T("Quando uma janela do jogo (Character, Inventory...) abre por baixo do Gearlight, ele fica quase invisível e os cliques passam para o jogo até ela fechar."));

        DrawPhotoFolderSetting();

        var hotkey = _config.EnableOpenHotkey;
        if (ImGui.Checkbox(Loc.T("Atalho para abrir/fechar"), ref hotkey)) { _config.EnableOpenHotkey = hotkey; _config.Save(); }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(Loc.T("Abre ou fecha a Gearlight. Ignorado enquanto você digita no chat ou em qualquer campo de texto."));
        if (_config.EnableOpenHotkey)
        {
            var mods = HotkeyService.Modifiers.Select(m => m.Name).ToArray();
            var modIdx = Math.Clamp(_config.HotkeyModifier, 0, mods.Length - 1);
            var keys = HotkeyService.Keys;
            var keyIdx = Math.Max(0, Array.IndexOf(keys, (Dalamud.Game.ClientState.Keys.VirtualKey)_config.HotkeyKey));
            var half = MathF.Floor((ImGui.GetContentRegionAvail().X - 6f) * 0.5f);
            ImGui.SetNextItemWidth(half);
            if (ImGui.Combo("##HotkeyMod", ref modIdx, mods, mods.Length)) { _config.HotkeyModifier = modIdx; _config.Save(); }
            ImGui.SameLine(0, 6f);
            ImGui.SetNextItemWidth(half);
            var keyNames = keys.Select(HotkeyService.KeyName).ToArray();
            if (ImGui.Combo("##HotkeyKey", ref keyIdx, keyNames, keyNames.Length)) { _config.HotkeyKey = (int)keys[keyIdx]; _config.Save(); }
            if (_config.HotkeyModifier == 0 && keys[keyIdx] is Dalamud.Game.ClientState.Keys.VirtualKey.C or Dalamud.Game.ClientState.Keys.VirtualKey.V or Dalamud.Game.ClientState.Keys.VirtualKey.X)
                ImGui.TextColored(ColTextDim, Loc.T("Ctrl+C/V/X também copiam e colam (fora do chat, o atalho tem prioridade)."));
        }

        var fxaa = _config.EnableFxaa;
        if (ImGui.Checkbox(Loc.T("Anti-Serrilhado & Upscale HD (FXAA + FSR)"), ref fxaa))
        {
            _config.EnableFxaa = fxaa;
            _config.Save();
        }
        if (_config.EnableFxaa)
        {
            var passes = Math.Clamp(_config.FxaaPasses, 1, 3);
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderInt("##AaPasses", ref passes, 1, 3, Loc.T("Nível Anti-Serrilhado: %d"))) { _config.FxaaPasses = passes; _config.Save(); }
        }
        string[] ssNames = [Loc.T("Supersampling desligado"), Loc.T("Supersampling 1.5x (~160 MB de VRAM)"), Loc.T("Supersampling 2x (~290 MB) — Recomendado"), Loc.T("Supersampling 3x Ultra (~650 MB)")];
        float[] ssValues = [1.0f, 1.5f, 2.0f, 3.0f];
        var ssIdx = _config.CharaViewSupersampleScale >= 2.9f ? 3 : _config.CharaViewSupersampleScale >= 1.9f ? 2 : _config.CharaViewSupersampleScale >= 1.4f ? 1 : 0;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.Combo("##CharaViewSupersample", ref ssIdx, ssNames, ssNames.Length))
        {
            _config.CharaViewSupersampleScale = ssValues[ssIdx];
            _config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(Loc.T("Supersampling nativo: o jogo renderiza a personagem em resolução maior e a imagem é reduzida para a tela.\n") +
                             Loc.T("Remove o serrilhado de verdade (sem borrar). Usa ~160 MB (1.5x), ~290 MB (2x) ou ~650 MB (3x Ultra) de VRAM enquanto a Gearlight está aberta."));
        if (_stageRenderer.SupersamplingDisabledReason is { } ssReason)
            ImGui.TextColored(new Vector4(1f, 0.66f, 0.40f, 1f), Loc.T("Supersampling indisponível nesta versão do jogo: {0}", ssReason));
        if (_stageRenderer.GlamourerWarning is { } glamWarn)
            ImGui.TextColored(new Vector4(1f, 0.62f, 0.42f, 1f), Loc.T("Glamourer: {0}. Prévia de gearsets usará o visual sem design.", glamWarn));

        ImGui.TextColored(ColTextDim, $"AA GPU: {_fxaa.ActivePipelineSummary} • {_stageRenderer.GetRenderDebugInfo()}");
    }

    private void OnGearActionCompleted(string message, bool reload3D)
    {
        RefreshData(selectEquipped: false);
        if (reload3D) _stageRenderer.LoadLocalPlayer();
        if (!string.IsNullOrWhiteSpace(message)) ShowToast(message);
    }

    // ==================== CUSTOM FFXIV 8.0 GEAR ACTION DRAWERS (MELD / EXTRACT / REPAIR / PLATES) ====================
}
