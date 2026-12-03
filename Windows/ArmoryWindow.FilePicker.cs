using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ImGuiFileDialog;
using Gearlight.Localization;

namespace Gearlight.Windows;

/// <summary>Studio 3D: click-to-browse picker for the custom background image (no typing paths).</summary>
public sealed partial class ArmoryWindow
{
    private readonly FileDialogManager _fileDialog = new();

    /// <summary>Called by the plugin's UiBuilder.Draw after the window system, so the dialog renders on top.</summary>
    public void DrawFileDialogs() => _fileDialog.Draw();

    private void DrawCustomBackgroundPicker()
    {
        var path = _config.CustomBackgroundPath;
        var hasPath = !string.IsNullOrWhiteSpace(path);
        var label = hasPath ? Path.GetFileName(path) : Loc.T("Clique para escolher uma imagem (PNG/JPG)...");

        ImGui.PushStyleColor(ImGuiCol.Text, hasPath ? ColIvory : ColTextDim);
        ImGui.PushStyleVar(ImGuiStyleVar.ButtonTextAlign, new System.Numerics.Vector2(0f, 0.5f));
        var clicked = ImGui.Button($"{label}##CustomBgPick", new System.Numerics.Vector2(-1, 0));
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();

        if (ImGui.IsItemHovered() && hasPath)
            ImGui.SetTooltip(path);

        if (clicked) OpenCustomBackgroundDialog();
    }

    private void OpenCustomBackgroundDialog()
    {
        var path = _config.CustomBackgroundPath;
        var hasPath = !string.IsNullOrWhiteSpace(path);
        var startDir = hasPath && Directory.Exists(Path.GetDirectoryName(path))
            ? Path.GetDirectoryName(path)!
            : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);

        _fileDialog.OpenFileDialog(
            Loc.T("Escolher imagem de fundo"),
            "Image{.png,.jpg,.jpeg,.bmp,.webp}",
            (ok, files) =>
            {
                if (!ok || files.Count == 0 || _inspect != null) return;
                // add to the list (a new image never replaces the others) and use it
                _config.CustomBackgroundPaths.RemoveAll(x => string.Equals(x, files[0], StringComparison.OrdinalIgnoreCase));
                _config.CustomBackgroundPaths.Insert(0, files[0]);
                _config.CustomBackgroundPath = files[0];
                _config.Theme = StageTheme.CustomImage;
                _config.Save();
                _stageRenderer.RefreshBackground();
            },
            1,
            startDir,
            false);
    }
}
