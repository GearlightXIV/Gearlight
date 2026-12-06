using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.GamePad;
using Dalamud.Plugin.Services;
using Gearlight.Localization;
using Gearlight.Rendering;
using Gearlight.Services;

namespace Gearlight.Windows;

/// <summary>
/// Controller support (experimental, <c>Configuration.EnableGamepad</c>). Most of the window is drawn by hand, so
/// instead of per-widget focus the controller drives a pointer: the left stick moves the real mouse cursor, the
/// D-pad snaps it to the next control in that direction (targets registered with <see cref="PadTarget"/> while they
/// are drawn), A / X click / right-click through ImGui's input queue — so every existing button, menu, list and
/// popup works as with a mouse. Right stick orbits the camera (scrolls over drawers / popups), L2 / R2 zoom, R3
/// resets, Y pauses, L1 / R1 preview the previous / next job, B goes back, Start closes. Select + R1 toggles the
/// window from anywhere. While in controller mode Dalamud's <see cref="IGamepadState.EnableGamepadNav"/> keeps the
/// game from also reacting (needs "plugin gamepad input" allowed in Dalamud's settings); ImGui's own gamepad
/// navigation is switched back off so it doesn't act twice. Moving the real mouse leaves controller mode.
/// </summary>
public sealed partial class ArmoryWindow
{
    /// <summary>Set by the plugin.</summary>
    public IGamepadState? Gamepad { get; set; }

    private bool _padMode;
    private bool _padBlocking;
    private bool _padHadImGuiNav;
    private GamepadButtons _padPrev;
    private bool _padLeftDown, _padRightDown;
    private bool _padMovedCursor;
    private Vector2 _padCursor;
    // static so the static button helpers can register too (there is one window)
    private static readonly List<(Vector2 Min, Vector2 Max)> _padTargets = new();
    private static bool _padCollect;
    private List<(Vector2 Min, Vector2 Max)> _padTargetsLast = new();
    private (Vector2 Min, Vector2 Max)? _activeDrawerRect;
    private nint _gameHwnd;

    /// <summary>Registers a control the D-pad can jump to this frame (shared button helpers call it).</summary>
    private static void PadTarget(Vector2 min, Vector2 max)
    {
        if (_padCollect && max.X - min.X >= 4f && max.Y - min.Y >= 4f) _padTargets.Add((min, max));
    }

    /// <summary>Framework tick (window open or not): Select + R1 toggles the window; releases the game block when closed.</summary>
    public void TickGamepad()
    {
        var pad = Gamepad;
        if (pad == null) return;
        if (!_config.EnableGamepad || !_clientState.IsLoggedIn)
        {
            ReleasePadButtons();
            SetPadBlocking(false);
            _padMode = false;
            return;
        }
        if (pad.Raw(GamepadButtons.Select) > 0f && pad.Pressed(GamepadButtons.R1) > 0f)
        {
            Toggle();
            if (IsOpen) EnterPadMode();
        }
        if (!IsOpen)
        {
            ReleasePadButtons();
            _padMode = false;
            SetPadBlocking(false);
        }
    }

    private void EnterPadMode()
    {
        _padMode = true;
        _padPrev = Gamepad?.Raw(GamepadButtons.Select) > 0f ? GamepadButtons.Select | GamepadButtons.R1 : GamepadButtons.None;
        _padCursor = ImGui.GetIO().MousePos;
    }

    private void SetPadBlocking(bool on)
    {
        if (Gamepad == null || _padBlocking == on) return;
        Gamepad.EnableGamepadNav = on;
        _padBlocking = on;
        var io = ImGui.GetIO();
        if (on)
        {
            // keep the game from reacting, but not ImGui's own gamepad navigation (it would act on top of ours)
            _padHadImGuiNav = (io.ConfigFlags & ImGuiConfigFlags.NavEnableGamepad) != 0;
            io.ConfigFlags &= ~ImGuiConfigFlags.NavEnableGamepad;
        }
        else if (_padHadImGuiNav)
        {
            io.ConfigFlags |= ImGuiConfigFlags.NavEnableGamepad;
            _padHadImGuiNav = false;
        }
    }

    private GamepadButtons PadRaw()
    {
        var pad = Gamepad!;
        var b = GamepadButtons.None;
        foreach (var btn in AllPadButtons)
            if (pad.Raw(btn) > 0f) b |= btn;
        return b;
    }

    private static readonly GamepadButtons[] AllPadButtons =
    [
        GamepadButtons.DpadUp, GamepadButtons.DpadDown, GamepadButtons.DpadLeft, GamepadButtons.DpadRight,
        GamepadButtons.North, GamepadButtons.South, GamepadButtons.West, GamepadButtons.East,
        GamepadButtons.L1, GamepadButtons.L2, GamepadButtons.L3, GamepadButtons.R1, GamepadButtons.R2, GamepadButtons.R3,
        GamepadButtons.Start, GamepadButtons.Select,
    ];

    /// <summary>Start of the window's Draw: reads the controller and drives pointer, clicks and camera.</summary>
    private void UpdateGamepad(Vector2 min, Vector2 max, GearsetInfo? selectedGearset)
    {
        _padTargetsLast = new List<(Vector2 Min, Vector2 Max)>(_padTargets);
        _padTargets.Clear();
        _padCollect = _padMode;
        var pad = Gamepad;
        if (pad == null || !_config.EnableGamepad || !IsOpen) return;
        if (_passThrough)
        {
            if (_padMode) ReleasePadButtons();
            SetPadBlocking(false);
            return;
        }

        var io = ImGui.GetIO();
        var dt = Math.Clamp(io.DeltaTime, 0f, 0.05f);
        var now = PadRaw();
        var pressed = now & ~_padPrev;
        var released = _padPrev & ~now;
        _padPrev = now;
        var left = Stick(pad.LeftStick);
        var right = Stick(pad.RightStick);

        // any controller input (re)enters controller mode; moving the real mouse leaves it
        if (!_padMode && (now != GamepadButtons.None || left != Vector2.Zero || right != Vector2.Zero))
            EnterPadMode();
        if (_padMode && !_padMovedCursor && Vector2.Distance(io.MousePos, _padCursor) > 6f && now == GamepadButtons.None
            && left == Vector2.Zero && right == Vector2.Zero)
        {
            _padMode = false;
            ReleasePadButtons();
        }
        _padMovedCursor = false;
        SetPadBlocking(_padMode);
        if (!_padMode) return;
        if (_padBlocking && (io.ConfigFlags & ImGuiConfigFlags.NavEnableGamepad) != 0)
            io.ConfigFlags &= ~ImGuiConfigFlags.NavEnableGamepad;

        // Select is the modifier of the open/close combo: nothing else while it is held
        if ((now & GamepadButtons.Select) != 0) return;

        // pointer: left stick (accelerating), D-pad jumps between controls
        var cursor = _padCursor;
        if (left != Vector2.Zero)
        {
            var speed = 1100f * ImGuiHelpersScale();
            cursor += new Vector2(left.X, -left.Y) * left.Length() * speed * dt;
        }
        foreach (var (btn, dir) in new[] { (GamepadButtons.DpadUp, new Vector2(0, -1)), (GamepadButtons.DpadDown, new Vector2(0, 1)),
                                           (GamepadButtons.DpadLeft, new Vector2(-1, 0)), (GamepadButtons.DpadRight, new Vector2(1, 0)) })
        {
            if ((pressed & btn) == 0 && pad.Repeat(btn) <= 0f) continue;
            cursor = SnapPad(cursor, dir);
        }
        cursor = Vector2.Clamp(cursor, min + new Vector2(2f), max - new Vector2(2f));
        if (Vector2.DistanceSquared(cursor, _padCursor) > 0.25f || Vector2.Distance(io.MousePos, cursor) > 1.5f)
            MovePointer(cursor);
        _padCursor = cursor;

        // A = left click (held while held), X = right click
        if ((pressed & GamepadButtons.South) != 0) { io.AddMouseButtonEvent(0, true); _padLeftDown = true; }
        if ((released & GamepadButtons.South) != 0 && _padLeftDown) { io.AddMouseButtonEvent(0, false); _padLeftDown = false; }
        if ((pressed & GamepadButtons.West) != 0) { io.AddMouseButtonEvent(1, true); _padRightDown = true; }
        if ((released & GamepadButtons.West) != 0 && _padRightDown) { io.AddMouseButtonEvent(1, false); _padRightDown = false; }

        // B: close the open popup / drawer, or the window
        if ((pressed & GamepadButtons.East) != 0)
        {
            if (_popupOpenLastFrame)
            {
                // a click on an empty spot of the window closes non-modal popups
                PadClickAt(new Vector2(max.X - 4f, max.Y - 4f));
            }
            else if (!HandleEscape()) IsOpen = false;
        }
        if ((pressed & GamepadButtons.Start) != 0) IsOpen = false;

        // right stick: camera, or scrolling over a drawer / popup; L2 / R2 zoom; R3 resets; Y pauses
        var overPanel = _popupOpenLastFrame
                        || _classOverviewOpen
                        || (_jobsDrawerRect is { } jr && Inside(cursor, jr))
                        || (_activeDrawerRect is { } ar && Inside(cursor, ar));
        if (right != Vector2.Zero && _tourStep < 0)
        {
            if (overPanel) io.AddMouseWheelEvent(0f, right.Y * right.Length() * 14f * dt);
            else if (!StageLocked) _stageRenderer.Orbit(right.X * 2.6f * dt, -right.Y * 1.6f * dt);
        }
        var zoom = pad.Raw(GamepadButtons.L2) - pad.Raw(GamepadButtons.R2);
        if (MathF.Abs(zoom) > 0.01f && !overPanel && _tourStep < 0 && !StageLocked) _stageRenderer.Zoom(zoom * 1.4f * dt);
        if ((pressed & GamepadButtons.R3) != 0 && !overPanel && _tourStep < 0 && !StageLocked) _stageRenderer.ResetCamera();
        if ((pressed & GamepadButtons.North) != 0 && !_classOverviewOpen && _tourStep < 0 && _inspect == null && !StageLocked) _stageRenderer.SetPaused(!_stageRenderer.IsPaused);

        // L1 / R1: previous / next job (preview, like clicking it in the Jobs list)
        if ((pressed & (GamepadButtons.L1 | GamepadButtons.R1)) != 0 && !_classOverviewOpen && _tourStep < 0 && _inspect == null && !_tryOnMode && _gearsets.Count > 1)
        {
            var list = _gearsets.Where(g => g.Id != GameDataService.NoGearsetId).ToList();
            if (list.Count > 1)
            {
                var idx = Math.Max(0, list.FindIndex(g => g.Id == (selectedGearset?.Id ?? -1)));
                idx = (idx + ((pressed & GamepadButtons.R1) != 0 ? 1 : -1) + list.Count) % list.Count;
                SelectGearset(list[idx]);
            }
        }
    }

    /// <summary>End of Draw: the controller pointer, drawn over everything (the game may hide the mouse cursor).</summary>
    private void DrawGamepadPointer()
    {
        if (!_padMode || !IsOpen) return;
        var fg = ImGui.GetForegroundDrawList();
        var p = _padCursor;
        var t = (float)ImGui.GetTime();
        var s = ImGuiHelpersScale();
        var r = 9f * s;
        var pulse = 0.5f + 0.5f * MathF.Sin(t * 4f);
        fg.AddCircle(p, r + 3f * s + pulse * 2f * s, ImGui.ColorConvertFloat4ToU32(ColGold with { W = 0.25f }), 24, 2f * s);
        fg.AddCircle(p, r, ImGui.ColorConvertFloat4ToU32(ColGold with { W = 0.95f }), 24, 2f * s);
        fg.AddCircleFilled(p, 2.5f * s, ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 0.97f, 0.85f, 1f)), 10);
    }

    private void ReleasePadButtons()
    {
        var io = ImGui.GetIO();
        if (_padLeftDown) { io.AddMouseButtonEvent(0, false); _padLeftDown = false; }
        if (_padRightDown) { io.AddMouseButtonEvent(1, false); _padRightDown = false; }
    }

    private void PadClickAt(Vector2 pos)
    {
        MovePointer(pos);
        var io = ImGui.GetIO();
        io.AddMousePosEvent(pos.X, pos.Y);
        io.AddMouseButtonEvent(0, true);
        io.AddMouseButtonEvent(0, false);
        io.AddMousePosEvent(_padCursor.X, _padCursor.Y);
        MovePointer(_padCursor);
    }

    /// <summary>Nearest registered control in a direction (closer along the axis, then less off to the side).</summary>
    private Vector2 SnapPad(Vector2 from, Vector2 dir)
    {
        Vector2? best = null;
        var bestScore = float.MaxValue;
        foreach (var (mn, mx) in _padTargetsLast)
        {
            var c = (mn + mx) * 0.5f;
            var d = c - from;
            var along = Vector2.Dot(d, dir);
            if (along < 10f) continue;
            var side = MathF.Abs(dir.X != 0 ? d.Y : d.X);
            var score = along + side * 2.2f;
            if (score < bestScore) { bestScore = score; best = c; }
        }
        return best ?? from + dir * 60f * ImGuiHelpersScale();
    }

    private static bool Inside(Vector2 p, (Vector2 Min, Vector2 Max) r) => p.X >= r.Min.X && p.Y >= r.Min.Y && p.X <= r.Max.X && p.Y <= r.Max.Y;

    /// <summary>Stick to -1..1 with a dead zone (the game reports about -99..99).</summary>
    private static Vector2 Stick(Vector2 raw)
    {
        var v = raw / 99f;
        var len = v.Length();
        if (len < 0.18f) return Vector2.Zero;
        return v / len * Math.Clamp((len - 0.18f) / 0.82f, 0f, 1f);
    }

    private static float ImGuiHelpersScale() => Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;

    /// <summary>Moves the real mouse cursor (ImGui coordinates are the game window's client area).</summary>
    private void MovePointer(Vector2 pos)
    {
        if (_gameHwnd == 0) _gameHwnd = Process.GetCurrentProcess().MainWindowHandle;
        var pt = new Point { X = (int)MathF.Round(pos.X), Y = (int)MathF.Round(pos.Y) };
        if (_gameHwnd != 0) ClientToScreen(_gameHwnd, ref pt);
        SetCursorPos(pt.X, pt.Y);
        ImGui.GetIO().AddMousePosEvent(pos.X, pos.Y);
        _padMovedCursor = true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint hWnd, ref Point point);

    /// <summary>Settings row: the experimental controller switch and its help.</summary>
    private void DrawGamepadSetting()
    {
        var on = _config.EnableGamepad;
        if (ImGui.Checkbox(Loc.T("Controle (experimental)"), ref on))
        {
            _config.EnableGamepad = on;
            _config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(Loc.T("Select + R1 abre e fecha a Gearlight. Analógico esquerdo move o cursor, D-pad pula entre os botões, A clica, X abre o menu da peça, B volta, Start fecha.\nAnalógico direito gira a câmera, L2/R2 zoom, R3 reseta, Y pausa, L1/R1 troca de job.\nPara o jogo não reagir junto, permita a entrada de controle para plugins nas configurações do Dalamud."));
    }
}
