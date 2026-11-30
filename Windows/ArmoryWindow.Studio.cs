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
            if (ImGui.Checkbox(Loc.T("Partículas"), ref animPart)) { _config.AnimateParticles = animPart; _config.Save(); }
            ImGui.SameLine();
            var turn = _config.AutoTurntable;
            if (ImGui.Checkbox(Loc.T("Giro 360° Auto"), ref turn)) { _config.AutoTurntable = turn; _config.Save(); }


            DrawFf80SectionDivider(Loc.T("ILUMINAÇÃO & CÂMERA"), dScale);
            if (DrawFf80ActionButton("##OpenLightingGallery", Loc.T("Abrir iluminação & câmera"), new Vector2(ImGui.GetContentRegionAvail().X, MathF.Round(ImGui.GetFrameHeight())), primaryGold: true, dScale))
                _activeDrawer = OverlayDrawer.Lighting;

            DrawFf80SectionDivider(Loc.T("POSE & EXPRESSÃO"), dScale);

            DrawFacialExpressionCombo();

            // 3 sleek underline tabs: Retratos (BannerTimeline) | Emotes (Mods Penumbra) | .pose (Brio/Anamnesis/Ktisis)
            var dlStudio = ImGui.GetWindowDrawList();
            var tabAvailW = ImGui.GetContentRegionAvail().X;
            string[] poseTabs = [Loc.T("Retratos"), Loc.T("Emotes (Mods)"), ".pose (Brio/Ana)"];
            var pTabW = MathF.Floor(tabAvailW / poseTabs.Length);
            var pTabH = MathF.Round(ImGui.GetTextLineHeight() + 8f * dScale);
            for (var ti = 0; ti < poseTabs.Length; ti++)
            {
                if (ti > 0) ImGui.SameLine(0, 0);
                var tPos = ImGui.GetCursorScreenPos();
                var w = ti == poseTabs.Length - 1 ? Math.Max(pTabW, tabAvailW - pTabW * (poseTabs.Length - 1)) : pTabW;
                if (ImGui.InvisibleButton($"##poseModeTab_{ti}", new Vector2(w, pTabH)))
                    _poseTabMode = ti;
                var hov = ImGui.IsItemHovered();
                var act = _poseTabMode == ti;
                if (act || hov)
                {
                    dlStudio.AddRectFilled(tPos, tPos + new Vector2(w, pTabH),
                        ImGui.ColorConvertFloat4ToU32(new Vector4(ColGold.X, ColGold.Y, ColGold.Z, act ? 0.14f : 0.08f)), 4f);
                }
                var ts = ImGui.CalcTextSize(poseTabs[ti]);
                dlStudio.AddText(new Vector2(tPos.X + (w - ts.X) * 0.5f, tPos.Y + (pTabH - ts.Y) * 0.5f - 1f),
                    ImGui.ColorConvertFloat4ToU32(act ? ColGold : hov ? ColIvory : ColTextDim), poseTabs[ti]);
                if (act)
                {
                    var lineY = tPos.Y + pTabH - 1.5f;
                    dlStudio.AddLine(new Vector2(tPos.X + 5f * dScale, lineY), new Vector2(tPos.X + w - 5f * dScale, lineY),
                        ImGui.ColorConvertFloat4ToU32(ColGold), 2.0f);
                }
            }

            if (_poseTabMode == 0)
            {
                var animTime = _stageRenderer.CurrentAnimTime;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.SliderFloat("##AnimTime", ref animTime, 0f, 6.0f, Loc.T("Frame da Pose: %.2fs")))
                    _stageRenderer.SetPoseTime(animTime);

                ImGui.SetNextItemWidth(-1);
                ImGui.InputTextWithHint("##PoseSearch", Loc.T("Filtrar poses de batalha / retratos..."), ref _poseSearch, 48);

                var jobId = selectedGearset?.ClassJobId ?? _stageRenderer.ActiveClassJobId;
                var poses = _gameData.GetPosesForJob(jobId);
                ImGui.PushStyleColor(ImGuiCol.ChildBg, ColGlassWell);
                ImGui.PushStyleColor(ImGuiCol.Border, ColBorder);
                if (ImGui.BeginChild("##PoseList", new Vector2(0, MathF.Round(122f * dScale)), true))
                {
                    foreach (var p in poses)
                    {
                        if (!string.IsNullOrWhiteSpace(_poseSearch) && !p.Name.Contains(_poseSearch, StringComparison.OrdinalIgnoreCase)) continue;
                        var label = p.IsBattleRelated ? Loc.T("[Batalha] {0}", p.Name) : p.Name;
                        var selected = _stageRenderer.ActiveEmoteTimelineId == 0
                                       && !_customPose.HasActivePose
                                       && p.RowId == _stageRenderer.ActivePoseId;
                        if (ImGui.Selectable($"{label}##pose_{p.RowId}", selected))
                            _stageRenderer.SetPose(p.RowId);
                    }
                }
                ImGui.EndChild();
                ImGui.PopStyleColor(2);
            }
            else if (_poseTabMode == 1)
            {
                ImGui.TextColored(ColTextDim, Loc.T("Mods do Penumbra (.pap/.tmb) em emotes funcionam aqui:"));
                ImGui.SetNextItemWidth(-1);
                ImGui.InputTextWithHint("##EmoteSearch", Loc.T("Buscar emote (/dance, /beesknees, /sit)..."), ref _poseSearch, 48);

                ImGui.PushStyleColor(ImGuiCol.ChildBg, ColGlassWell);
                ImGui.PushStyleColor(ImGuiCol.Border, ColBorder);
                if (ImGui.BeginChild("##EmoteModList", new Vector2(0, MathF.Round(140f * dScale)), true))
                {
                    foreach (var em in _gameData.EmoteTimelines)
                    {
                        if (!string.IsNullOrWhiteSpace(_poseSearch)
                            && !em.Name.Contains(_poseSearch, StringComparison.OrdinalIgnoreCase)
                            && !em.Command.Contains(_poseSearch, StringComparison.OrdinalIgnoreCase))
                            continue;

                        var label = string.IsNullOrWhiteSpace(em.Command) ? em.Name : $"{em.Name}  ({em.Command})";
                        var selected = _stageRenderer.ActiveEmoteTimelineId == em.TimelineId && !_customPose.HasActivePose;
                        if (ImGui.Selectable($"{label}##em_{em.TimelineId}", selected))
                            _stageRenderer.SetEmoteTimeline(em.TimelineId);
                    }
                }
                ImGui.EndChild();
                ImGui.PopStyleColor(2);
            }
            else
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

            DrawFf80SectionDivider(Loc.T("MODS & OPÇÕES"), dScale);
            var mirrorGlam = _config.MirrorGlamourerOutfit;
            if (ImGui.Checkbox(Loc.T("Espelhar roupa/visual do Glamourer"), ref mirrorGlam))
            {
                _config.MirrorGlamourerOutfit = mirrorGlam;
                _config.Save();
                if (selectedGearset != null) _stageRenderer.LoadGearsetPreview(selectedGearset);
                else _stageRenderer.LoadLocalPlayer();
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
        DrawFf80SectionDivider(Loc.T("CONFIGURAÇÕES"), dScale);
        var languages = Loc.Available;
        var langIdx = Math.Max(0, languages.ToList().FindIndex(l => l.Code.Equals(Loc.CurrentCode, StringComparison.OrdinalIgnoreCase)));
        var langNames = languages.Select(l => l.Name).ToArray();
        ImGui.SetNextItemWidth(-1);
        if (ImGui.Combo("##UiLanguage", ref langIdx, langNames, langNames.Length))
        {
            _config.UiLanguage = languages[langIdx].Code;
            Loc.SetLanguage(_config.UiLanguage);
            _config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Idioma / Language");

        var useInspect = _config.UseGearlightInspect;
        if (ImGui.Checkbox(Loc.T("Abrir o Inspect (Examine) na Gearlight"), ref useInspect)) { _config.UseGearlightInspect = useInspect; _config.Save(); }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(Loc.T("Ao examinar alguém, a Gearlight mostra o personagem em 3D com os equipamentos no lugar da janela do jogo."));

        var hotkey = _config.EnableOpenHotkey;
        if (ImGui.Checkbox(Loc.T("Atalho Ctrl+C para abrir/fechar"), ref hotkey)) { _config.EnableOpenHotkey = hotkey; _config.Save(); }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(Loc.T("Ctrl+C abre ou fecha a Gearlight. Ignorado enquanto você digita no chat, então copiar texto continua funcionando.\nDesligado por padrão: outros plugins também usam Ctrl+C."));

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
