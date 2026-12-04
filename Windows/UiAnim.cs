using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Gearlight.Windows;

/// <summary>
/// Small UI animations (hover / selection easing, appear fades). Immediate-mode: each value is keyed by an ImGui id
/// and stepped with the frame's delta time. <see cref="Reduced"/> (Settings → "Reduce animations", and the clean
/// frames of a whole-window photo) makes everything snap to its target.
/// </summary>
internal static class UiAnim
{
    public static bool Reduced;

    private static readonly Dictionary<uint, (float Linear, int Frame)> Values = new();
    private static int _lastPrune;

    /// <summary>
    /// Moves the value for <paramref name="id"/> toward <paramref name="target"/> (0..1) in <paramref name="seconds"/>
    /// and returns it smoothstep-eased. An id not drawn in the last frames starts at its target (no animation when
    /// something merely reappears).
    /// </summary>
    public static float Approach(uint id, float target, float seconds = 0.10f)
    {
        var frame = ImGui.GetFrameCount();
        if (Reduced || seconds <= 0f)
        {
            Values[id] = (target, frame);
            return target;
        }

        if (!Values.TryGetValue(id, out var e) || frame - e.Frame > 2)
            e = (target, frame);
        var step = ImGui.GetIO().DeltaTime / seconds;
        var v = e.Linear < target ? MathF.Min(target, e.Linear + step) : MathF.Max(target, e.Linear - step);
        Values[id] = (v, frame);
        Prune(frame);
        return v * v * (3f - 2f * v);
    }

    public static float Hover(uint id, bool hovered, float seconds = 0.10f) => Approach(id, hovered ? 1f : 0f, seconds);

    public static Vector4 Lerp(Vector4 a, Vector4 b, float t) => Vector4.Lerp(a, b, t);

    /// <summary>Ease-out cubic of a 0..1 progress.</summary>
    public static float EaseOut(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        var u = 1f - t;
        return 1f - u * u * u;
    }

    /// <summary>
    /// Fades (alpha × <paramref name="alpha"/>) and moves every vertex added to <paramref name="dl"/> since
    /// <paramref name="startVtx"/>: animates a group of draw calls without touching how they are drawn. Hit boxes
    /// don't move, so keep offsets small and short.
    /// </summary>
    public static unsafe void FadeVerts(ImDrawListPtr dl, int startVtx, float alpha, Vector2 offset = default)
    {
        if (alpha >= 0.999f && offset == Vector2.Zero) return;
        var buf = dl.VtxBuffer;
        var data = buf.Data;
        if (data == null) return;
        var a = Math.Clamp(alpha, 0f, 1f);
        for (var i = Math.Max(0, startVtx); i < buf.Size; i++)
        {
            ref var v = ref data[i];
            v.Pos += offset;
            var col = v.Col;
            var ca = (uint)MathF.Round(((col >> 24) & 0xFF) * a);
            v.Col = (col & 0x00FFFFFF) | (ca << 24);
        }
    }

    /// <summary>Fades a window's draw list and those of all its child windows (scroll areas inside a drawer).</summary>
    public static void FadeWindowTree(ImGuiWindowPtr window, float alpha)
    {
        if (window.IsNull || alpha >= 0.999f) return;
        FadeVerts(window.DrawList, 0, alpha);
        var children = window.DC.ChildWindows;
        for (var i = 0; i < children.Size; i++)
            FadeWindowTree(children[i], alpha);
    }

    private static void Prune(int frame)
    {
        if (frame - _lastPrune < 600) return;
        _lastPrune = frame;
        foreach (var k in Values.Where(kv => frame - kv.Value.Frame > 600).Select(kv => kv.Key).ToList())
            Values.Remove(k);
    }
}
