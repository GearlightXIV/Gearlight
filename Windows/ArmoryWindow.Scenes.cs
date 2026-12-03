using System.Numerics;
using Dalamud.Bindings.ImGui;
using Gearlight.Localization;
using Gearlight.Services;

namespace Gearlight.Windows;

/// <summary>
/// Studio 3D → Scenes: save the current stage (pose/emote/.pose, paused frame, expression, weapon, camera, lighting,
/// headgear, background) under a name for the active job, and bring it back with one click.
/// </summary>
public sealed partial class ArmoryWindow
{
    private string _sceneNameDraft = string.Empty;

    private void DrawScenesSection(GearsetInfo? selectedGearset, float dScale)
    {
        DrawFf80SectionDivider(Loc.T("CENAS SALVAS"), dScale);

        var job = _stageRenderer.ActiveClassJobId;
        if (job == 0)
        {
            ImGui.TextColored(ColTextDim, Loc.T("Carregue um personagem no palco para salvar cenas."));
            return;
        }

        var gap = MathF.Round(5f * dScale);
        var btnW = MathF.Round(96f * dScale);
        var blocked = StageLocked || _tryOnMode;
        if (_tryOnMode)
            ImGui.TextColored(ColTextDim, Loc.T("Saia do Provador (Try On) para salvar ou aplicar cenas."));
        else if (StageLocked)
            ImGui.TextColored(ColTextDim, Loc.T("Cena travada: destrave no cadeado da barra de baixo para aplicar uma cena."));

        if (_tryOnMode) ImGui.BeginDisabled();
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - btnW - gap);
        var enter = ImGui.InputTextWithHint("##SceneName", Loc.T("Nome da cena..."), ref _sceneNameDraft, 40, ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.SameLine(0, gap);
        if (DrawFf80ActionButton("##SaveScene", Loc.T("Salvar cena"), new Vector2(btnW, ImGui.GetFrameHeight()), primaryGold: true, dScale) || enter)
        {
            var name = string.IsNullOrWhiteSpace(_sceneNameDraft)
                ? Loc.T("Cena {0}", _config.SavedScenes.Count(s => s.ClassJobId == job) + 1)
                : _sceneNameDraft.Trim();
            if (_stageRenderer.CaptureScene(name) is { } scene)
            {
                _config.SavedScenes.RemoveAll(s => s.ClassJobId == job && s.Name == name); // same name = overwrite
                _config.SavedScenes.Add(scene);
                _config.Save();
                _sceneNameDraft = string.Empty;
            }
        }
        if (_tryOnMode) ImGui.EndDisabled();

        var scenes = _config.SavedScenes.Where(s => s.ClassJobId == job).OrderByDescending(s => s.CreatedUtc).ToList();
        if (scenes.Count == 0)
        {
            ImGui.TextColored(ColTextDim, Loc.T("Nenhuma cena salva para este job ainda."));
            return;
        }

        SavedStageScene? toDelete = null;
        var rowH = MathF.Round(26f * dScale);
        var delW = rowH;
        foreach (var scene in scenes)
        {
            ImGui.PushID(scene.CreatedUtc.Ticks.ToString());
            if (blocked) ImGui.BeginDisabled();
            if (DrawFf80ActionButton("##applyScene", scene.Name, new Vector2(ImGui.GetContentRegionAvail().X - delW - gap, rowH), primaryGold: false, dScale))
            {
                if (_stageRenderer.PrepareScene(scene))
                {
                    if (selectedGearset != null) _stageRenderer.LoadGearsetPreview(selectedGearset);
                    else _stageRenderer.LoadLocalPlayer();
                }
            }
            if (blocked) ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(Loc.T("Aplicar: pose, quadro pausado, expressão, câmera, iluminação e fundo.\nSalva em {0:g}", scene.CreatedUtc.ToLocalTime()));
            ImGui.SameLine(0, gap);
            if (DrawFf80ActionButton("##delScene", "✕", new Vector2(delW, rowH), primaryGold: false, dScale)) toDelete = scene;
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(Loc.T("Apagar cena"));
            ImGui.PopID();
        }

        if (toDelete != null)
        {
            _config.SavedScenes.Remove(toDelete);
            _config.Save();
        }
    }
}
