using Gearlight.Localization;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Gearlight.Windows;

/// <summary>Studio 3D: editor for the "Personalizada" lighting preset.</summary>
public sealed partial class ArmoryWindow
{
    private void CopyLightingPresetToCustom(LightingPreset source)
    {
        var v = _stageRenderer.GetLightingValues(source);
        _config.CustomDirLightColor = v.DirColor;
        _config.CustomDirLightBrightness = v.DirBrightness;
        _config.CustomDirLightVerticalAngle = v.DirVertical;
        _config.CustomDirLightHorizontalAngle = v.DirHorizontal;
        _config.CustomAmbLightColor = v.AmbColor;
        _config.CustomAmbLightBrightness = v.AmbBrightness;
    }

    private void DrawCustomLightingEditor()
    {
        var changed = false;
        var commit = false;

        void Track()
        {
            changed |= ImGui.IsItemEdited();
            commit |= ImGui.IsItemDeactivatedAfterEdit();
        }

        ImGui.TextColored(ColGoldMuted, Loc.T("Luz Principal"));

        var dirColor = _config.CustomDirLightColor;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.ColorEdit3("##CustomDirColor", ref dirColor, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.PickerHueWheel))
            _config.CustomDirLightColor = dirColor;
        Track();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(Loc.T("Cor da luz principal (direcional)."));

        var dirBright = (int)MathF.Round(_config.CustomDirLightBrightness * 100f);
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderInt("##CustomDirBright", ref dirBright, 0, 100, Loc.T("Intensidade: %d%%")))
            _config.CustomDirLightBrightness = dirBright / 100f;
        Track();

        var vert = Math.Clamp(_config.CustomDirLightVerticalAngle, -90, 90);
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderInt("##CustomDirVert", ref vert, -90, 90, Loc.T("Altura: %d°")))
            _config.CustomDirLightVerticalAngle = vert;
        Track();

        var horiz = Math.Clamp(_config.CustomDirLightHorizontalAngle, -180, 180);
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderInt("##CustomDirHoriz", ref horiz, -180, 180, Loc.T("Direção: %d°")))
            _config.CustomDirLightHorizontalAngle = horiz;
        Track();

        ImGui.TextColored(ColGoldMuted, Loc.T("Luz Ambiente"));

        var ambColor = _config.CustomAmbLightColor;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.ColorEdit3("##CustomAmbColor", ref ambColor, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.PickerHueWheel))
            _config.CustomAmbLightColor = ambColor;
        Track();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(Loc.T("Cor da luz ambiente (preenchimento das sombras)."));

        var ambBright = (int)MathF.Round(_config.CustomAmbLightBrightness * 100f);
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderInt("##CustomAmbBright", ref ambBright, 0, 100, Loc.T("Intensidade: %d%%")))
            _config.CustomAmbLightBrightness = ambBright / 100f;
        Track();

        if (ImGui.SmallButton(Loc.T("Copiar de Estúdio Natural")))
        {
            CopyLightingPresetToCustom(LightingPreset.NaturalStudio);
            changed = commit = true;
        }

        // Live preview while dragging; write the config file only when the edit finishes.
        if (changed) _stageRenderer.ApplyLighting();
        if (commit) _config.Save();
    }
}
