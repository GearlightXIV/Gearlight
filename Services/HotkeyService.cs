using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace Gearlight.Services;

/// <summary>
/// Global Ctrl+C shortcut that toggles the Gearlight window. Ignored while typing (game chat / any text field or
/// ImGui input), so Ctrl+C keeps copying text normally there.
/// </summary>
public sealed unsafe class HotkeyService
{
    private readonly IKeyState _keyState;
    private readonly Configuration _config;
    private readonly Action _toggle;
    private bool _latched;

    public HotkeyService(IKeyState keyState, Configuration config, Action toggle)
    {
        _keyState = keyState;
        _config = config;
        _toggle = toggle;
    }

    public void Update()
    {
        var cDown = _keyState[VirtualKey.C];
        if (!cDown)
        {
            _latched = false;
            return;
        }

        if (_latched || !_config.EnableOpenHotkey) return;

        var ctrl = _keyState[VirtualKey.CONTROL];
        if (!ctrl || _keyState[VirtualKey.SHIFT] || _keyState[VirtualKey.MENU]) return;
        if (IsTyping()) return;

        _latched = true;
        _keyState[VirtualKey.C] = false; // consume so the game's own C keybind doesn't also react
        _toggle();
    }

    private static bool IsTyping()
    {
        if (ImGui.GetIO().WantTextInput) return true;
        var atk = RaptureAtkModule.Instance();
        return atk != null && atk->AtkModule.IsTextInputActive();
    }
}
