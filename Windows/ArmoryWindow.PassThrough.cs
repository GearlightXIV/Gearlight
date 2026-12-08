using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.UI;
using Gearlight.Localization;

namespace Gearlight.Windows;

/// <summary>
/// Game menus under the window: an ImGui window always draws over the game's UI (Dalamud draws after it), so while a
/// game window the player opened (Character, Inventory, a dye window Gearlight asked for...) overlaps Gearlight, the
/// whole window fades to a ghost and lets the mouse through to the game. It comes back when that window closes.
/// </summary>
public sealed partial class ArmoryWindow
{
    private const float PassThroughAlpha = 0.18f;
    private float _passAlpha = 1f;
    private bool _passThrough;
    private string? _passThroughBy;

    // HUD parts and windows Gearlight drives / keeps hidden itself (headless meld / extract, its prompt mirror, the
    // Examine and plate windows moved off-screen) never count
    private static readonly string[] PassThroughIgnored =
    [
        "ChatLog", "MateriaAttach", "Materializ", "SelectYesno", "SelectOk", "MiragePrismMiragePlate",
        "Tooltip", "ItemDetail", "ActionDetail", "NowLoading", "Fade", "ScreenFrame", "Hud", "NamePlate",
    ];

    /// <summary>Name of a visible game window (one the player can focus) overlapping the rectangle, or null.</summary>
    private unsafe string? GameMenuOver(Vector2 min, Vector2 max)
    {
        var mgr = RaptureAtkUnitManager.Instance();
        if (mgr == null) return null;
        var origin = ImGui.GetMainViewport().Pos;
        var ignoreInspect = _config.UseGearlightInspect || _inspect != null;
        var ignoreGlamour = _gearActions.IsCastingGlamour;
        ref var list = ref mgr->AtkUnitManager.FocusedUnitsList;
        var entries = list.Entries;
        for (var i = 0; i < list.Count && i < entries.Length; i++)
        {
            var u = entries[i].Value;
            if (u == null || !u->IsVisible || u->RootNode == null || !u->RootNode->IsVisible()) continue;
            // windows made of several parts (the inventory's item grids InventoryGrid0E..3E) count through any visible
            // part: the main part's own box can be tiny; the note shows a readable name (FriendlyGameWindowName)
            var name = u->NameString;
            if (string.IsNullOrEmpty(name) || name.StartsWith('_')) continue;
            if (ignoreInspect && name.StartsWith("CharacterInspect", StringComparison.Ordinal)) continue;
            if (ignoreGlamour && (name.StartsWith("MiragePrism", StringComparison.Ordinal) || name == "ContextMenu")) continue;
            var ignored = false;
            foreach (var p in PassThroughIgnored)
                if (name.StartsWith(p, StringComparison.Ordinal)) { ignored = true; break; }
            if (ignored) continue;
            var scale = u->Scale > 0f ? u->Scale : 1f;
            var w = u->RootNode->Width * scale;
            var h = u->RootNode->Height * scale;
            if (w < 8f || h < 8f) continue;
            var uMin = origin + new Vector2(u->X, u->Y);
            var uMax = uMin + new Vector2(w, h);
            if (uMax.X <= min.X || uMin.X >= max.X || uMax.Y <= min.Y || uMin.Y >= max.Y) continue; // off-screen / beside us
            return FriendlyGameWindowName(name);
        }
        return null;
    }

    /// <summary>Readable name for the note at the top (the game's internal window names otherwise).</summary>
    private static string FriendlyGameWindowName(string addon) => addon switch
    {
        _ when addon.StartsWith("Inventory", StringComparison.Ordinal) => Loc.T("Inventário"),
        "ArmouryBoard" => Loc.T("Baú de Armaria"),
        "Character" or "CharacterStatus" or "CharacterProfile" or "CharacterClass" or "CharacterRepute" => Loc.T("Personagem"),
        "CharacterInspect" => Loc.T("Examinar"),
        "ContextMenu" or "AddonContextSub" => Loc.T("Menu"),
        "ColorantColoring" or "ColorantEquipment" => Loc.T("Tintura"),
        _ when addon.StartsWith("MiragePrism", StringComparison.Ordinal) => Loc.T("Glamour"),
        _ => addon,
    };

    /// <summary>Start of Draw: decide whether a game menu is over the window (the flags apply from the next frame).</summary>
    private void TickPassThrough(Vector2 min, Vector2 max)
    {
        string? by = null;
        if (_config.FadeOverGameMenus && _photoCleanFrames <= 0)
        {
            try { by = GameMenuOver(min, max); }
            catch { by = null; }
        }
        _passThroughBy = by;
        _passThrough = by != null;
        if (_passThrough) Flags |= ImGuiWindowFlags.NoInputs;
        else Flags &= ~ImGuiWindowFlags.NoInputs;
        // short game windows (a context menu) barely show; ease both ways
        var target = _passThrough ? PassThroughAlpha : 1f;
        var dt = ImGui.GetIO().DeltaTime;
        var step = dt / (_passThrough ? 0.18f : 0.12f) * (1f - PassThroughAlpha);
        _passAlpha = UiAnim.Reduced ? target
            : _passAlpha < target ? MathF.Min(target, _passAlpha + step) : MathF.Max(target, _passAlpha - step);
    }

    /// <summary>End of Draw: fade everything drawn this frame and keep the drawers (child windows) from taking the mouse.</summary>
    private void ApplyPassThrough()
    {
        if (_passAlpha >= 0.999f && !_passThrough) return;
        var window = ImGuiP.GetCurrentWindow();
        if (window.IsNull) return;
        UiAnim.FadeWindowTree(window, _passAlpha);
        if (!_passThrough) return;
        BlockChildInputs(window);
        CloseOwnedPopups(window);
        // small note at the top so it's clear why the window is a ghost (and which game window does it)
        var dl = ImGui.GetWindowDrawList();
        var text = Loc.T("Gearlight transparente enquanto a janela do jogo \"{0}\" estiver aberta", _passThroughBy ?? "");
        var ts = ImGui.CalcTextSize(text);
        var pos = new Vector2(MathF.Round(window.Pos.X + (window.Size.X - ts.X) * 0.5f), MathF.Round(window.Pos.Y + 14f));
        var a = Math.Clamp((1f - _passAlpha) / (1f - PassThroughAlpha), 0f, 1f);
        dl.AddRectFilled(pos - new Vector2(10f, 5f), pos + ts + new Vector2(10f, 5f), ImGui.ColorConvertFloat4ToU32(new Vector4(0.03f, 0.04f, 0.06f, 0.80f * a)), 6f);
        dl.AddText(pos, ImGui.ColorConvertFloat4ToU32(new Vector4(ColGold.X, ColGold.Y, ColGold.Z, a)), text);
    }

    // child windows don't inherit NoInputs; hover is computed from last frame's flags, so setting them after drawing works
    private static void BlockChildInputs(ImGuiWindowPtr window)
    {
        var children = window.DC.ChildWindows;
        for (var i = 0; i < children.Size; i++)
        {
            var c = children[i];
            c.Flags |= ImGuiWindowFlags.NoInputs;
            BlockChildInputs(c);
        }
    }

    // close any popup opened from this window (or one of its child drawers) so it doesn't sit opaque over the game menu
    private static unsafe void CloseOwnedPopups(ImGuiWindowPtr window)
    {
        var ctx = ImGui.GetCurrentContext();
        if (ctx.IsNull) return;
        var stack = ctx.OpenPopupStack;
        for (var i = 0; i < stack.Size; i++)
        {
            var w = stack[i].Window;
            var parent = w != null ? w->ParentWindow : null;
            if (parent != null && parent->RootWindow == window.Handle)
            {
                ImGuiP.ClosePopupToLevel(i, false);
                return;
            }
        }
    }
}
