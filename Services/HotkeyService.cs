using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace Gearlight.Services;

/// <summary>
/// Global shortcut that toggles the Gearlight window: a modifier (Ctrl / Shift / Alt) + a key, both chosen in
/// Settings (<c>HotkeyModifier</c>, <c>HotkeyKey</c>; Shift+C for new installs). Exactly that modifier must be held.
/// Ignored while typing (game chat / any text field or ImGui input), so e.g. Ctrl+C keeps copying text there.
/// </summary>
public sealed unsafe class HotkeyService
{
    public static readonly (string Name, VirtualKey Key)[] Modifiers =
        [("Ctrl", VirtualKey.CONTROL), ("Shift", VirtualKey.SHIFT), ("Alt", VirtualKey.MENU)];

    /// <summary>Keys offered in Settings: A–Z, 0–9 and F1–F12.</summary>
    public static readonly VirtualKey[] Keys =
        Enumerable.Range((int)VirtualKey.A, 26).Concat(Enumerable.Range((int)VirtualKey.KEY_0, 10))
            .Concat(Enumerable.Range((int)VirtualKey.F1, 12)).Select(k => (VirtualKey)k).ToArray();

    public static string KeyName(VirtualKey k) => k switch
    {
        >= VirtualKey.KEY_0 and <= VirtualKey.KEY_9 => ((int)k - (int)VirtualKey.KEY_0).ToString(),
        >= VirtualKey.F1 and <= VirtualKey.F12 => $"F{(int)k - (int)VirtualKey.F1 + 1}",
        _ => ((char)k).ToString(),
    };

    public static string Describe(Configuration c) =>
        $"{Modifiers[Math.Clamp(c.HotkeyModifier, 0, Modifiers.Length - 1)].Name}+{KeyName((VirtualKey)c.HotkeyKey)}";

    private readonly IKeyState _keyState;
    private readonly Configuration _config;
    private readonly Action _toggle;
    private bool _latched;

    public HotkeyService(IKeyState keyState, Configuration config, Action toggle, Func<bool>? escapeCloses = null)
    {
        _keyState = keyState;
        _config = config;
        _toggle = toggle;
        _escapeCloses = escapeCloses;
    }

    private readonly Func<bool>? _escapeCloses;
    private bool _escLatched;
    private DateTime _escCooldownUntilUtc = DateTime.MinValue;
    private DateTime _hotkeyCooldownUntilUtc = DateTime.MinValue;

    /// <summary>
    /// ESC steps back through Gearlight (drawers first, then the window) even when its ImGui window isn't focused (the full-bleed window easily loses focus to the
    /// game UI, and Dalamud only handles ESC for the focused window). Popups / text fields keep ESC for themselves.
    /// </summary>
    private void UpdateEscape()
    {
        if (!_keyState[VirtualKey.ESCAPE])
        {
            _escLatched = false;
            return;
        }
        if (_escLatched || DateTime.UtcNow < _escCooldownUntilUtc) return;
        _escLatched = true;
        if (_escapeCloses == null || IsTyping() || !_escapeCloses()) return;
        _keyState[VirtualKey.ESCAPE] = false; // handled: the game doesn't also open its system menu
        _escCooldownUntilUtc = DateTime.UtcNow.AddMilliseconds(140);
    }

    public void Update()
    {
        UpdateEscape();
        var key = (VirtualKey)_config.HotkeyKey;
        if (!_keyState.IsVirtualKeyValid(key)) return;
        if (!_keyState[key])
        {
            _latched = false;
            return;
        }

        if (_latched || !_config.EnableOpenHotkey || DateTime.UtcNow < _hotkeyCooldownUntilUtc) return;

        var wanted = Modifiers[Math.Clamp(_config.HotkeyModifier, 0, Modifiers.Length - 1)].Key;
        foreach (var (_, mod) in Modifiers)
            if (_keyState[mod] != (mod == wanted)) return; // exactly the chosen modifier
        if (IsTyping()) return;

        _latched = true;
        _keyState[key] = false; // consume so the game's own keybind for that key doesn't also react
        _hotkeyCooldownUntilUtc = DateTime.UtcNow.AddMilliseconds(180);
        _toggle();
    }

    private static bool IsTyping()
    {
        if (ImGui.GetIO().WantTextInput) return true;
        var atk = RaptureAtkModule.Instance();
        return atk != null && atk->AtkModule.IsTextInputActive();
    }
}
