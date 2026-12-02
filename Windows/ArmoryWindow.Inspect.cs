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
    public void ShowInspect(InspectSnapshot snapshot) => ShowInspect(snapshot, remember: true, selfPreview: false);

    private void ShowInspect(InspectSnapshot snapshot, bool remember, bool selfPreview = false)
    {
        if (remember)
        {
            RememberInspect(snapshot);
            _showcasePreviewingSelf = false;
        }
        _inspect = snapshot;
        _showcaseAppliedFor = null; // allow showcase to re-apply when returning from Try On or reopening from history
        _activeDrawer = OverlayDrawer.None;
        _jobsOpen = false;
        IsOpen = true;
        _stageRenderer.LoadInspectPreview(snapshot, selfPreview: selfPreview);
    }

    /// <summary>Set by the plugin: closes the hidden game Examine window kept open while Gearlight shows it.</summary>
    public Action? CloseGameInspectWindow { get; set; }

    private void ExitInspect(bool keepGameWindow = false)
    {
        if (_inspect == null) return;
        _inspect = null;
        _showcasePreviewingSelf = false;
        _stageRenderer.ClearInspectShowcase(); // clear bone mirror BEFORE the game Examine actor is closed
        _stageRenderer.RestoreGameInspectBackground(); // before the game window (and its slot) closes
        if (!keepGameWindow) CloseGameInspectWindow?.Invoke();
        RefreshData(selectEquipped: true);
        _stageRenderer.LoadLocalPlayer();
    }

    /// <summary>
    /// Top-left while inspecting, borderless like the navigation menu it replaces: a small "◂ MY CHARACTER" link and
    /// "Copy glamour"; the search comment is drawn under the right-hand identity HUD.
    /// </summary>
    private void DrawInspectPanel(ImDrawListPtr dl, Vector2 min, float uiScale)
    {
        if (_inspect is not { } ins) return;
        var s = Math.Clamp(uiScale, 1f, 1.4f);
        var x = MathF.Round(min.X + 30f * uiScale);
        var y = MathF.Round(min.Y + 26f * uiScale);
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

        // "Copy Glamour" button: switches to our own character in Try On mode wearing the inspected player's glamour & dyes.
        var copyLabel = Loc.T("Copiar glamour");
        float copyW;
        using (_fonts.MiedingerSmall.Push())
            copyW = MathF.Round(ImGui.CalcTextSize(copyLabel.ToUpperInvariant()).X + 22f * s);
        var copyH = MathF.Round(24f * s);
        ImGui.SetCursorScreenPos(new Vector2(x, y));
        var copyClicked = DrawFf80MiedingerButton("##InspectCopyGlam", copyLabel, new Vector2(copyW, copyH), primaryGold: true, dScale: s);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            ImGui.SetTooltip(Loc.T("Experimentar o glamour e tinturas de {0} na sua personagem (abre no Provador).", ins.Name));
        }
        if (copyClicked)
        {
            StartCopyInspectGlamour(ins);
            return;
        }

        // "copy as text": a quiet link beside the button
        using (_fonts.MiedingerSmall.Push())
        {
            var label = Loc.T("Copiar lista").ToUpperInvariant();
            var ts = ImGui.CalcTextSize(label);
            var lp = new Vector2(MathF.Round(x + copyW + 12f * s), MathF.Round(y + (copyH - ts.Y) * 0.5f));
            ImGui.SetCursorScreenPos(lp - new Vector2(2f, 2f));
            var clicked = ImGui.InvisibleButton("##InspectCopyText", ts + new Vector2(4f, 4f));
            var hov = ImGui.IsItemHovered();
            dl.AddText(lp, ImGui.ColorConvertFloat4ToU32(hov ? ColGold : ColIvory with { W = 0.75f }), label);
            if (hov)
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                ImGui.SetTooltip(Loc.T("Copia as peças e tinturas de {0} como texto, para colar no Discord.", ins.Name));
            }
            if (clicked) CopyGlamourText(ins.Name, InspectPieces(ins));
        }
        y += copyH + 10f * s;
        DrawInspectShowcaseTag(dl, new Vector2(x, y), ins.Name, s);

        // Name, job, level, item level and FC are on the right-hand HUD; the search comment goes right under them,
        // right-aligned, up to a few lines ("…" + full text on hover). The right-hand gear slots move down to make room
        // (DrawFf80RadialGearArcs reads _inspectCommentBottom). The HUD rect is last frame's.
        _inspectCommentBottom = 0f;
        if (!string.IsNullOrWhiteSpace(ins.SearchComment) && _backdropRenderer.LastItemLevelRect is { } hud)
        {
            using (_fonts.PickAxis(18.7f * s).Push())
            {
                var comment = ins.SearchComment.Replace("\r", "").Replace("\n", " ").Trim();
                var width = MathF.Round(320f * s);
                var lines = WrapText(comment, width, MaxCommentLines, out var cut);
                var lineH = ImGui.GetTextLineHeight();
                var right = _backdropRenderer.LastHudRightX > 0f ? _backdropRenderer.LastHudRightX : hud.Max.X; // same edge as the HUD lines
                var top = MathF.Round(hud.Max.Y + 8f * s);
                var col = ImGui.ColorConvertFloat4ToU32(ColIvory with { W = 0.78f });
                for (var i = 0; i < lines.Count; i++)
                {
                    var w = ImGui.CalcTextSize(lines[i]).X;
                    StageBackdropRenderer.AddScaledTextShadow(dl, new Vector2(MathF.Round(right - w), top + i * lineH), ImGui.GetFontSize(), col, lines[i], 0.5f);
                }
                _inspectCommentBottom = top + lines.Count * lineH;
                if (cut && ImGui.IsMouseHoveringRect(new Vector2(right - width, top), new Vector2(right, top + lines.Count * lineH)))
                    ImGui.SetTooltip(comment);
            }
        }
    }

    private const int MaxCommentLines = 3;

    // ---------- examined this session ----------

    private const int InspectHistoryMax = 10;
    private readonly List<(InspectSnapshot Snap, DateTime At)> _inspectHistory = [];

    /// <summary>Keeps the last players examined this session (newest first, one entry per player).</summary>
    private void RememberInspect(InspectSnapshot snap)
    {
        _inspectHistory.RemoveAll(h => h.Snap.Name == snap.Name && h.Snap.World == snap.World);
        _inspectHistory.Insert(0, (snap, DateTime.Now));
        if (_inspectHistory.Count > InspectHistoryMax) _inspectHistory.RemoveRange(InspectHistoryMax, _inspectHistory.Count - InspectHistoryMax);
    }

    /// <summary>
    /// Reopens an examined player from the history, even after they left: the stage rebuilds them from the saved
    /// look and gear (without their mods — those only show while the game's own Examine of them is open).
    /// </summary>
    private void ReopenInspect(InspectSnapshot snap)
    {
        if (_inspect != null && !ReferenceEquals(_inspect, snap))
        {
            // the game's hidden Examine window belongs to the player shown now: close it first
            _stageRenderer.RestoreGameInspectBackground();
            CloseGameInspectWindow?.Invoke();
        }
        if (_tryOnMode) ExitTryOnMode();
        _classOverviewOpen = false;
        ShowInspect(snap);
    }

    private void DrawInspectHistoryPopup()
    {
        ImGui.PushStyleColor(ImGuiCol.PopupBg, new Vector4(0.035f, 0.042f, 0.062f, 0.96f));
        ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(0.92f, 0.85f, 0.66f, 0.34f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 10f);
        if (!ImGui.BeginPopup("##InspectHistoryPopup"))
        {
            ImGui.PopStyleVar();
            ImGui.PopStyleColor(2);
            return;
        }
        using (_fonts.MiedingerSmall.Push())
            ImGui.TextColored(ColGold, Loc.T("Examinados nesta sessão").ToUpperInvariant());
        ImGui.Separator();
        InspectSnapshot? open = null;
        var w = MathF.Round(330f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        foreach (var (snap, at) in _inspectHistory)
        {
            var gs = snap.Gearset;
            var line = $"{snap.Name}  ·  {gs.JobAbbreviation} {gs.JobLevel}  ·  ILV {gs.ItemLevel}";
            var current = _inspect != null && ReferenceEquals(_inspect, snap);
            if (ImGui.Selectable($"{line}##insph{snap.Name}{snap.World}", current, ImGuiSelectableFlags.None, new Vector2(w, 0f)) && !current)
                open = snap;
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(Loc.T("{0} ({1}) · examinado às {2}. Clique para abrir de novo.", snap.Name, snap.World, at.ToString("HH:mm")));
        }
        ImGui.EndPopup();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor(2);
        if (open != null) ReopenInspect(open);
    }

    /// <summary>Bottom of the inspect search comment this frame (0 = none); the gear slots start below it.</summary>
    private float _inspectCommentBottom;

    /// <summary>
    /// Word-wraps <paramref name="text"/> to <paramref name="maxW"/> with the current font (words longer than a line,
    /// like links, are split by character). Past <paramref name="maxLines"/> the last line ends in "…".
    /// </summary>
    private static List<string> WrapText(string text, float maxW, int maxLines, out bool cut)
    {
        var lines = new List<string>();
        var line = "";
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var w = word;
            while (true)
            {
                var candidate = line.Length == 0 ? w : line + " " + w;
                if (ImGui.CalcTextSize(candidate).X <= maxW) { line = candidate; break; }
                if (line.Length > 0) { lines.Add(line); line = ""; continue; }
                // a single word wider than the line: take as many characters as fit
                var n = 1;
                while (n < w.Length && ImGui.CalcTextSize(w[..(n + 1)]).X <= maxW) n++;
                lines.Add(w[..n]);
                w = w[n..];
                if (w.Length == 0) break;
            }
        }
        if (line.Length > 0) lines.Add(line);

        cut = lines.Count > maxLines;
        if (cut)
        {
            lines.RemoveRange(maxLines, lines.Count - maxLines);
            lines[^1] = TruncateText(lines[^1] + " …", maxW);
            if (!lines[^1].EndsWith('…')) lines[^1] = lines[^1].TrimEnd() + "…";
        }
        return lines;
    }

    private void StartCopyInspectGlamour(InspectSnapshot ins)
    {
        _pendingTryOnLook = new WardrobeLook { Name = ins.Name, Pieces = InspectPieces(ins) };
        _wardrobeLookName = ins.Name;
        _tryOnReturnInspect = ins;
        ExitInspect(keepGameWindow: true);
        EnterTryOnMode();
    }

    /// <summary>The inspected player's look as Try On pieces (glamour shown, dyes; empty armor slots cleared).</summary>
    private static List<WardrobePiece> InspectPieces(InspectSnapshot ins)
    {
        var pieces = new List<WardrobePiece>();
        foreach (var slotIdx in WardrobeSlots)
        {
            if (slotIdx == 2 && !ins.Gearset.HeadgearVisible)
            {
                pieces.Add(new WardrobePiece { Slot = 2, ItemId = 0 });
                continue;
            }
            var slot = ins.Gearset.Slots.FirstOrDefault(s => s.SlotIndex == slotIdx);
            if (slot == null || slot.ItemId == 0)
            {
                // Empty armor slot on the inspected player: clear our own slot in Try On too so the look matches.
                if (slotIdx >= 2 && slotIdx <= 7)
                    pieces.Add(new WardrobePiece { Slot = slotIdx, ItemId = 0 });
                continue;
            }
            var shownId = (slot.GlamourId != 0 ? slot.GlamourId : slot.ItemId) % 1_000_000;
            pieces.Add(new WardrobePiece
            {
                Slot = slotIdx,
                ItemId = shownId,
                Stain0 = slot.Stain0Id,
                Stain1 = slot.Stain1Id,
            });
        }

        return pieces;
    }
}
