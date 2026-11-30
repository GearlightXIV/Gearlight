using System.Numerics;
using Dalamud.Bindings.ImGui;
using Gearlight.Localization;
using Gearlight.Rendering;
using Gearlight.Services;

namespace Gearlight.Windows;

/// <summary>
/// Gearlight Inspect: the game's Examine opens here instead — the inspected player in 3D, their gear around the stage
/// and an info card (name, world, job, item level, FC, search comment). Everything that only makes sense for the
/// local character (jobs, glamour, BiS, studio, poses, equip/save, EXP) is hidden while inspecting.
/// </summary>
public sealed partial class ArmoryWindow
{
    private InspectSnapshot? _inspect;
    private bool _reloadLocalOnOpen;

    /// <summary>Called by the plugin when the game's Examine data has been captured.</summary>
    public void ShowInspect(InspectSnapshot snapshot)
    {
        _inspect = snapshot;
        _activeDrawer = OverlayDrawer.None;
        _jobsOpen = false;
        IsOpen = true;
        _stageRenderer.LoadInspectPreview(snapshot);
    }

    /// <summary>Set by the plugin: closes the hidden game Examine window kept open while Gearlight shows it.</summary>
    public Action? CloseGameInspectWindow { get; set; }

    private void ExitInspect()
    {
        if (_inspect == null) return;
        _inspect = null;
        _stageRenderer.RestoreGameInspectBackground(); // before the game window (and its slot) closes
        CloseGameInspectWindow?.Invoke();
        RefreshData(selectEquipped: true);
        _stageRenderer.LoadLocalPlayer();
    }

    /// <summary>
    /// Top-left while inspecting, borderless like the navigation menu it replaces: a small "◂ MY CHARACTER" link and
    /// the player's search comment (identity, job, level and item level are on the right-hand HUD).
    /// </summary>
    private void DrawInspectPanel(ImDrawListPtr dl, Vector2 min, float uiScale)
    {
        if (_inspect is not { } ins) return;
        var s = Math.Clamp(uiScale, 1f, 1.4f);
        var x = MathF.Round(min.X + 30f * uiScale);
        var y = MathF.Round(min.Y + 26f * uiScale);
        var maxW = MathF.Round(240f * s);
        var gs = ins.Gearset;

        // back link first, as the top line (where the menu's first item sits)
        using (_fonts.MiedingerSmall.Push())
        {
            var label = Loc.T("Meu personagem").ToUpperInvariant();
            var ts = ImGui.CalcTextSize(label);
            var tri = MathF.Round(5f * s);
            ImGui.SetCursorScreenPos(new Vector2(x - 2f, y - 2f));
            var clicked = ImGui.InvisibleButton("##InspectExit", new Vector2(ts.X + tri + 12f * s, ts.Y + 4f));
            var hov = ImGui.IsItemHovered();
            var col = ImGui.ColorConvertFloat4ToU32(hov ? ColGold : ColIvory with { W = 0.75f });
            var mid = y + ts.Y * 0.5f;
            dl.AddTriangleFilled(new Vector2(x + tri, mid - tri), new Vector2(x + tri, mid + tri), new Vector2(x, mid), col);
            dl.AddText(new Vector2(x + tri + 6f * s, y), col, label);
            if (hov)
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                ImGui.SetTooltip(Loc.T("Voltar ao meu personagem"));
            }
            if (clicked) ExitInspect();
            y += ts.Y + 10f * s;
        }

        // Name, job, level, item level and FC are already on the right-hand HUD; only the search comment is extra.
        var lineH = ImGui.GetTextLineHeight();
        if (ins.SearchComment != null)
        {
            // one line (keeps clear of the first gear slot); the full text in a tooltip
            var comment = ins.SearchComment.Replace('\n', ' ');
            var shown = TruncateText(comment, maxW);
            StageBackdropRenderer.AddScaledTextShadow(dl, new Vector2(x, y), ImGui.GetFontSize(), ImGui.ColorConvertFloat4ToU32(ColIvory with { W = 0.70f }), shown, 0.45f);
            if (ImGui.IsMouseHoveringRect(new Vector2(x, y), new Vector2(x + maxW, y + lineH)))
                ImGui.SetTooltip(comment);
        }
    }
}
