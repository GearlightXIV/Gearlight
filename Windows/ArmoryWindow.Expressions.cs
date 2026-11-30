using Gearlight.Localization;
using Dalamud.Bindings.ImGui;

namespace Gearlight.Windows;

/// <summary>Studio 3D: facial expression picker (portrait expressions + facial emotes), shared by every pose tab.</summary>
public sealed partial class ArmoryWindow
{
    private string _facialSearch = string.Empty;

    private void DrawFacialExpressionCombo()
    {
        var facialId = _stageRenderer.ActiveFacialTimelineId;
        string preview;
        if (facialId != 0)
        {
            var fe = _gameData.FacialEmotes.FirstOrDefault(f => f.TimelineId == facialId);
            preview = fe != null ? $"{fe.Name} (emote)" : Loc.T("Emote de rosto");
        }
        else
        {
            var expr = _gameData.Expressions.FirstOrDefault(e => e.RowId == _config.SelectedExpressionId) ?? _gameData.Expressions.FirstOrDefault();
            preview = expr != null ? Loc.T(expr.Name) : Loc.T("Padrão");
        }

        ImGui.SetNextItemWidth(-1);
        if (!ImGui.BeginCombo("##FacialCombo", Loc.T("Expressão Facial: {0}", preview), ImGuiComboFlags.HeightLarge))
        {
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(Loc.T("Expressões de retrato e emotes de rosto (/smile, /grin, /pout...).\nFuncionam junto com qualquer pose, emote ou pausa."));
            return;
        }

        ImGui.SetNextItemWidth(-1);
        if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
        ImGui.InputTextWithHint("##FacialSearch", Loc.T("Buscar expressão..."), ref _facialSearch, 48);
        bool Match(string name, string cmd = "") =>
            string.IsNullOrWhiteSpace(_facialSearch)
            || name.Contains(_facialSearch, StringComparison.OrdinalIgnoreCase)
            || cmd.Contains(_facialSearch, StringComparison.OrdinalIgnoreCase);

        ImGui.TextColored(ColGoldMuted, Loc.T("Retrato"));
        foreach (var ex in _gameData.Expressions)
        {
            var exName = Loc.T(ex.Name);
            if (!Match(exName)) continue;
            var selected = facialId == 0 && ex.RowId == _config.SelectedExpressionId;
            if (ImGui.Selectable($"{exName}##ex_{ex.RowId}", selected))
                _stageRenderer.SetExpression(ex.RowId);
        }

        if (_gameData.FacialEmotes.Count > 0)
        {
            ImGui.Separator();
            ImGui.TextColored(ColGoldMuted, Loc.T("Emotes de Rosto"));
            foreach (var fe in _gameData.FacialEmotes)
            {
                if (!Match(fe.Name, fe.Command)) continue;
                var label = string.IsNullOrWhiteSpace(fe.Command) ? fe.Name : $"{fe.Name}  ({fe.Command})";
                if (ImGui.Selectable($"{label}##fe_{fe.TimelineId}", fe.TimelineId == facialId))
                    _stageRenderer.SetFacialEmote(fe.TimelineId);
            }
        }

        ImGui.EndCombo();
    }
}
