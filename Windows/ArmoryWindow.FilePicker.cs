using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ImGuiFileDialog;
using Gearlight.Localization;
using Gearlight.Services;

namespace Gearlight.Windows;

/// <summary>Studio 3D: click-to-browse pickers (custom background image, stage photo folder; no typing paths).</summary>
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

    /// <summary>Settings: where the FOTO button saves (open / change / reset to Pictures/Gearlight).</summary>
    private void DrawPhotoFolderSetting()
    {
        var folder = StagePhotoService.PhotoFolder;
        var isDefault = string.IsNullOrWhiteSpace(_config.PhotoFolderPath);

        var full = _config.PhotoFullWindow;
        if (ImGui.Checkbox(Loc.T("Foto da janela inteira (com nome, job e nível)"), ref full)) { _config.PhotoFullWindow = full; _config.Save(); }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(Loc.T("Ligado: o botão FOTO salva a janela como está, sem botões, menus nem slots de equipamento.\nDesligado: só o palco 3D, na resolução do supersampling."));

        if (_config.PhotoFullWindow)
        {
            ImGui.Indent(18f);
            var gear = _config.PhotoShowGear;
            if (ImGui.Checkbox(Loc.T("Mostrar os slots de equipamento na foto"), ref gear)) { _config.PhotoShowGear = gear; _config.Save(); }
            ImGui.Unindent(18f);
        }

        ImGui.TextColored(ColTextDim, Loc.T("Pasta das fotos"));
        ImGui.PushStyleColor(ImGuiCol.Text, ColIvory);
        ImGui.PushStyleVar(ImGuiStyleVar.ButtonTextAlign, new System.Numerics.Vector2(0f, 0.5f));
        var change = ImGui.Button($"{TruncateText(folder, ImGui.GetContentRegionAvail().X - 16f)}##PhotoFolderPick", new System.Numerics.Vector2(-1, 0));
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(folder + "\n" + Loc.T("Clique para escolher outra pasta."));
        if (change) OpenPhotoFolderDialog();

        var w = isDefault
            ? -1f
            : MathF.Floor((ImGui.GetContentRegionAvail().X - 6f) * 0.5f);
        if (ImGui.Button(Loc.T("Abrir pasta") + "##PhotoFolderOpen", new System.Numerics.Vector2(w, 0)))
            OpenPhotoFolder();
        if (!isDefault)
        {
            ImGui.SameLine(0, 6f);
            if (ImGui.Button(Loc.T("Usar a pasta padrão") + "##PhotoFolderReset", new System.Numerics.Vector2(-1, 0)))
                SetPhotoFolder(string.Empty);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(StagePhotoService.DefaultPhotoFolder);
        }
    }

    private void OpenPhotoFolderDialog()
    {
        var current = StagePhotoService.PhotoFolder;
        var startDir = Directory.Exists(current) ? current : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        _fileDialog.OpenFolderDialog(
            Loc.T("Escolher pasta das fotos"),
            (ok, path) =>
            {
                if (!ok || string.IsNullOrWhiteSpace(path)) return;
                SetPhotoFolder(path);
            },
            startDir,
            false);
    }

    private void SetPhotoFolder(string path)
    {
        // the default folder is stored as empty so it follows Pictures if Windows moves it
        if (!string.IsNullOrWhiteSpace(path) &&
            string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)), Path.TrimEndingDirectorySeparator(StagePhotoService.DefaultPhotoFolder), StringComparison.OrdinalIgnoreCase))
            path = string.Empty;
        _config.PhotoFolderPath = path;
        StagePhotoService.CustomFolder = path;
        _config.Save();
    }
}
