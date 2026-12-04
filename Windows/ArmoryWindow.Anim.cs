using System.Numerics;
using Dalamud.Bindings.ImGui;
using Gearlight.Services;

namespace Gearlight.Windows;

/// <summary>
/// Window-level animations: drawers sliding in, gear slots appearing one after another on a job / gearset switch,
/// the EXP bar filling and the item level counting up. Helpers live in <see cref="UiAnim"/>.
/// </summary>
public sealed partial class ArmoryWindow
{
    private const float DrawerAppearSeconds = 0.16f;
    private const float SlotAppearSeconds = 0.18f;
    private const float SlotStaggerSeconds = 0.025f;

    // drawers: [0] = left Jobs drawer, [1] = right-hand drawer
    private readonly OverlayDrawer[] _drawerAnimFor = [OverlayDrawer.None, OverlayDrawer.None];
    private readonly int[] _drawerAnimFrame = [0, 0];
    private readonly double[] _drawerAnimStart = [0, 0];

    /// <summary>Called every frame before drawing: animations snap while reduced or during a photo's clean frames.</summary>
    private void TickUiAnimations() => UiAnim.Reduced = _config.ReduceAnimations || _photoCleanFrames > 0;

    /// <summary>0..1 (eased) appear progress of a drawer; restarts when it opens or another drawer takes its place.</summary>
    private float DrawerAppear(OverlayDrawer drawer)
    {
        var slot = drawer == OverlayDrawer.Jobs ? 0 : 1;
        var frame = ImGui.GetFrameCount();
        var now = ImGui.GetTime();
        if (_drawerAnimFor[slot] != drawer || frame - _drawerAnimFrame[slot] > 2)
        {
            _drawerAnimFor[slot] = drawer;
            _drawerAnimStart[slot] = now;
        }
        _drawerAnimFrame[slot] = frame;
        if (UiAnim.Reduced) return 1f;
        return UiAnim.EaseOut((float)((now - _drawerAnimStart[slot]) / DrawerAppearSeconds));
    }

    // gear slots: appear in order after a switch of job / gearset / plate (not on hover, not on every redraw)
    private string? _slotAnimKey;
    private double _slotAnimStart = -10;
    private int _slotAnimFrame;

    /// <summary>Marks the start of the slots' appear sequence when what they show changes (or the window reopens).</summary>
    private void TickSlotAppear(GearsetInfo gearset)
    {
        var key = $"{gearset.Id}:{gearset.ClassJobId}:{_previewingPlateNumber}:{_tryOnMode}:{_inspect?.Name}";
        var frame = ImGui.GetFrameCount();
        if (key != _slotAnimKey || frame - _slotAnimFrame > 2)
        {
            // the very first draw of a session counts as a switch too (window opened)
            _slotAnimKey = key;
            _slotAnimStart = ImGui.GetTime();
        }
        _slotAnimFrame = frame;
    }

    /// <summary>Appear progress (0..1, eased) of the slot drawn <paramref name="order"/>-th.</summary>
    private float SlotAppear(int order)
    {
        if (UiAnim.Reduced) return 1f;
        var t = (ImGui.GetTime() - _slotAnimStart - order * SlotStaggerSeconds) / SlotAppearSeconds;
        return UiAnim.EaseOut((float)t);
    }

    // EXP bar fill and item level count-up
    private float _expShownPct = -1f;
    private uint _expShownJob;
    private float _ilvShown = -1f;
    private string? _ilvShownKey;

    /// <summary>The EXP fill drawn this frame: fills from empty when the window opens, glides when the EXP changes.</summary>
    private float AnimatedExpPct(uint jobId, float target)
    {
        if (UiAnim.Reduced || _expShownPct < 0f)
        {
            // first frame after opening: start empty (unless animations are reduced)
            _expShownPct = UiAnim.Reduced ? target : 0f;
            _expShownJob = jobId;
            return _expShownPct;
        }
        if (jobId != _expShownJob)
        {
            _expShownJob = jobId;
            _expShownPct = 0f; // another job: fill from empty like on open
        }
        if (target < _expShownPct - 0.5f) _expShownPct = 0f; // level up: start over instead of draining
        var k = 1f - MathF.Exp(-ImGui.GetIO().DeltaTime * 6f);
        _expShownPct += (target - _expShownPct) * k;
        if (MathF.Abs(target - _expShownPct) < 0.0005f) _expShownPct = target;
        return _expShownPct;
    }

    /// <summary>The item level drawn this frame: counts up/down to a new value of the same gearset (e.g. after equipping a better piece).</summary>
    private int AnimatedItemLevel(GearsetInfo gs)
    {
        var target = gs.ItemLevel;
        var key = $"{gs.Id}:{gs.ClassJobId}:{_inspect?.Name}";
        if (UiAnim.Reduced || _ilvShown < 0f || key != _ilvShownKey)
        {
            _ilvShownKey = key;
            _ilvShown = target;
            return target;
        }
        var k = 1f - MathF.Exp(-ImGui.GetIO().DeltaTime * 5f);
        _ilvShown += (target - _ilvShown) * k;
        if (MathF.Abs(target - _ilvShown) < 0.5f) _ilvShown = target;
        return (int)MathF.Round(_ilvShown);
    }

    /// <summary>Window reopened: the EXP bar fills again and the slots appear again.</summary>
    private void ResetOpenAnimations()
    {
        _expShownPct = -1f;
        _slotAnimKey = null;
    }
}
