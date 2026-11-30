using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Gearlight.Localization;
using Gearlight.Rendering;
using Gearlight.Services;

namespace Gearlight.Windows;

/// <summary>
/// Small conveniences: open on a job from the command line, gear-care chips on the HUD (repair / materia ready) and
/// stage undo (Ctrl+Z).
/// </summary>
public sealed partial class ArmoryWindow
{
    // ---------- /gearlight <job | gearset> ----------

    /// <summary>Opens the window on the gearset matching a job abbreviation/name or gearset name. False = not found.</summary>
    public bool OpenForQuery(string query)
    {
        query = query.Trim();
        if (_gearsets.Count == 0) RefreshData();
        var gs = _gearsets.FirstOrDefault(g => g.JobAbbreviation.Equals(query, StringComparison.OrdinalIgnoreCase) && g.IsEquipped)
                 ?? _gearsets.FirstOrDefault(g => g.JobAbbreviation.Equals(query, StringComparison.OrdinalIgnoreCase))
                 ?? _gearsets.FirstOrDefault(g => g.JobName.Equals(query, StringComparison.OrdinalIgnoreCase))
                 ?? _gearsets.FirstOrDefault(g => g.Name.Equals(query, StringComparison.OrdinalIgnoreCase))
                 ?? _gearsets.FirstOrDefault(g => g.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                                                  || g.JobName.StartsWith(query, StringComparison.OrdinalIgnoreCase));
        IsOpen = true;
        if (gs == null)
        {
            ShowToast(Loc.T("Nenhum gearset encontrado para '{0}'.", query));
            return false;
        }

        _selectedGearsetId = gs.Id;
        if (gs.IsEquipped) _stageRenderer.LoadLocalPlayer();
        else _stageRenderer.LoadGearsetPreview(gs);
        return true;
    }

    // ---------- gear care chips (live equipped gear) ----------

    private List<GearSlotInfo>? _careSlots;
    private List<GearUpgrade>? _gearUpgrades;
    private object? _gearUpgradesSource;
    private (uint JobId, string JobName, FFXIVClientStructs.FFXIV.Client.Game.InventoryType Container, int Slot)? _unequippedSoul;
    private DateTime _careReadAt = DateTime.MinValue;
    private const int RepairWarnPercent = 20;

    /// <summary>
    /// Right-aligned on the HUD job row (where the EQUIP pill sits when previewing): "REPAIR 12%" when the equipped gear
    /// is worn down, "MATERIA ×3" when pieces are at 100% spiritbond. Click opens the matching drawer.
    /// </summary>
    private void DrawGearCareChips(ImDrawListPtr dl, float uiScale)
    {
        if (DateTime.UtcNow - _careReadAt > TimeSpan.FromSeconds(2))
        {
            _careReadAt = DateTime.UtcNow;
            _careSlots = _gameData.ReadLiveEquippedSlots();
            _unequippedSoul = _gameData.FindUnequippedSoulCrystal();
            // ask the game's Recommended Gear what it would change (async)
            var wornGs = _gearsets.FirstOrDefault(g => g.IsEquipped);
            if (wornGs != null) _gearActions.RequestUpgradeScan((byte)wornGs.ClassJobId);
        }
        // pick the scan result up the frame it lands, not on the next 2 s pass
        var scan = _gearActions.RecommendedSwaps;
        if (!ReferenceEquals(scan, _gearUpgradesSource))
        {
            _gearUpgradesSource = scan;
            var wornNow = _gearsets.FirstOrDefault(g => g.IsEquipped);
            _gearUpgrades = wornNow != null && _gearActions.RecommendedSwapsJob == wornNow.ClassJobId && scan is { Count: > 0 }
                ? _gameData.DescribeGearSwaps(scan) : null;
        }
        if (_careSlots == null) return;

        var worn = _careSlots.Where(s => s.ItemId > 0 && s.Condition < 30000).ToList();
        var minCond = worn.Count > 0 ? worn.Min(s => s.Condition / 300) : 100;

        var chips = new List<(string Id, string Label, Vector4 Col, string Tip, OverlayDrawer Drawer)>();
        // A base class with its job's soul crystal unequipped (e.g. Archer with the Soul of the Bard in the Armoury)
        if (_unequippedSoul is { } soul)
            chips.Add(("##careSoul", Loc.T("VIRAR {0}", soul.JobName.ToUpperInvariant()), new Vector4(1f, 0.84f, 0.42f, 1f),
                Loc.T("Você tem a soul crystal de {0} guardada.\nClique para equipá-la e virar {0}.", soul.JobName), OverlayDrawer.None));
        // Better gear sitting in the bags / Armoury Chest: a centred banner at the bottom of the stage
        DrawGearUpgradeBanner(dl, uiScale);
        if (minCond <= RepairWarnPercent)
            chips.Add(("##careRepair", Loc.T("REPARO {0}%", minCond),
                minCond <= 10 ? new Vector4(1f, 0.45f, 0.40f, 1f) : new Vector4(1f, 0.74f, 0.36f, 1f),
                Loc.T("Uma peça equipada está com {0}% de durabilidade.\nClique para reparar.", minCond), OverlayDrawer.Repair));
        // pieces ready for materia extraction glow on the stage itself (DrawSingleRadialGearNode), no chip here
        if (chips.Count == 0) return;

        var (rowLeft, rowY, rowH) = _backdropRenderer.LastJobRow;
        var right = rowLeft - 14f * uiScale;
        using (_fonts.MiedingerSmall.Push())
        {
            foreach (var (id, label, col, tip, drawer) in chips)
            {
                var ts = ImGui.CalcTextSize(label);
                var h = MathF.Round(MathF.Max(ts.Y + 6f * uiScale, rowH));
                var w = MathF.Round(ts.X + 18f * uiScale);
                var pMin = new Vector2(MathF.Round(right - w), MathF.Round(rowY + (rowH - h) * 0.5f));
                var pMax = pMin + new Vector2(w, h);
                ImGui.SetCursorScreenPos(pMin);
                var clicked = ImGui.InvisibleButton(id, pMax - pMin);
                var hov = ImGui.IsItemHovered();
                dl.AddRectFilled(pMin, pMax, ImGui.ColorConvertFloat4ToU32(new Vector4(col.X * 0.25f, col.Y * 0.25f, col.Z * 0.25f, hov ? 0.92f : 0.75f)), h * 0.5f);
                dl.AddRect(pMin, pMax, ImGui.ColorConvertFloat4ToU32(col with { W = hov ? 1f : 0.7f }), h * 0.5f, ImDrawFlags.None, 1.1f * uiScale);
                dl.AddText(new Vector2(MathF.Round(pMin.X + (w - ts.X) * 0.5f), MathF.Round(pMin.Y + (h - ts.Y) * 0.5f)),
                    ImGui.ColorConvertFloat4ToU32(col), label);
                if (hov)
                {
                    ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                    ImGui.SetTooltip(tip);
                }
                if (id == "##careSoul") DrawAttentionGlow(dl, pMin, 0f, uiScale, pMax - pMin);
                if (clicked)
                {
                    if (id == "##careSoul" && _unequippedSoul is { } sc)
                    {
                        _gearActions.EquipItem(sc.Container, sc.Slot, 13);
                        _unequippedSoul = null;
                    }
                    else _activeDrawer = _activeDrawer == drawer ? OverlayDrawer.None : drawer;
                }
                right = pMin.X - 6f * uiScale;
            }
        }
    }

    /// <summary>
    /// "BETTER GEAR" banner: bright yellow pill centred above the EXP bar / bottom buttons (over the character's feet,
    /// clear of the face), glowing. Lists the upgrades in its tooltip; a click runs the game's Recommended Gear.
    /// </summary>
    private void DrawGearUpgradeBanner(ImDrawListPtr dl, float uiScale)
    {
        if (_gearUpgrades is not { Count: > 0 } ups) return;
        var winMin = ImGui.GetWindowPos();
        var winSize = ImGui.GetWindowSize();
        var yellow = new Vector4(1f, 0.90f, 0.18f, 1f);
        var label = Loc.T("EQUIPAMENTO MELHOR ×{0}", ups.Count);
        var fs = MathF.Round(16f * uiScale);
        bool clicked, hov;
        using (_fonts.PickMiedinger(fs).Push())
        {
            var ts = StageBackdropRenderer.CalcScaledTextSize(label, fs);
            var chev = MathF.Round(9f * uiScale);
            var padX = MathF.Round(16f * uiScale);
            var h = MathF.Round(ts.Y + 12f * uiScale);
            var w = MathF.Round(padX * 2f + chev + 8f * uiScale + ts.X);
            // just above the EXP bar, or above the bottom buttons when there's no EXP bar (max level)
            var winBottom = winMin.Y + winSize.Y;
            var pScale = Math.Clamp(uiScale * 0.68f, 0.96f, 1.08f);
            var stripTop = winBottom - MathF.Round(30f * pScale) - MathF.Round(14f * Math.Min(uiScale, 1.2f));
            var bottom = (_expTrackTop > 0f ? _expTrackTop : stripTop) - MathF.Round(10f * uiScale);
            var pMin = new Vector2(MathF.Round(winMin.X + (winSize.X - w) * 0.5f), MathF.Round(bottom - h));
            var pMax = pMin + new Vector2(w, h);

            ImGui.SetCursorScreenPos(pMin);
            clicked = ImGui.InvisibleButton("##gearUpgradeBanner", pMax - pMin);
            hov = ImGui.IsItemHovered();
            var pulse = 0.5f + 0.5f * MathF.Sin((float)ImGui.GetTime() * 3.4f);
            for (var i = 3; i >= 1; i--)
            {
                var g = (i * 3f + pulse * 3.5f) * uiScale;
                dl.AddRectFilled(pMin - new Vector2(g), pMax + new Vector2(g), ImGui.ColorConvertFloat4ToU32(yellow with { W = 0.04f + 0.06f * pulse }), h * 0.5f + g);
            }
            dl.AddRectFilled(pMin, pMax, ImGui.ColorConvertFloat4ToU32(new Vector4(0.24f, 0.20f, 0.03f, hov ? 0.96f : 0.86f)), h * 0.5f);
            dl.AddRect(pMin, pMax, ImGui.ColorConvertFloat4ToU32(yellow with { W = hov ? 1f : 0.85f }), h * 0.5f, ImDrawFlags.None, 1.4f * uiScale);

            // up chevron, then the label
            var cc = new Vector2(pMin.X + padX + chev * 0.5f, (pMin.Y + pMax.Y) * 0.5f);
            var col = ImGui.ColorConvertFloat4ToU32(yellow);
            dl.AddTriangleFilled(cc + new Vector2(-chev * 0.5f, chev * 0.3f), cc + new Vector2(chev * 0.5f, chev * 0.3f), cc + new Vector2(0f, -chev * 0.45f), col);
            StageBackdropRenderer.AddScaledTextShadow(dl, new Vector2(cc.X + chev * 0.5f + 8f * uiScale, pMin.Y + (h - ts.Y) * 0.5f), fs, col, label, 0.6f);

        }

        // tooltip in the regular UI font (Miedinger is caps-only and has no arrows)
        if (hov)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            ImGui.BeginTooltip();
            ImGui.TextColored(ColGold, Loc.T("Você tem peças melhores guardadas:"));
            foreach (var u in ups.Take(8))
            {
                ImGui.TextUnformatted($"{u.SlotName}: {u.NewName}");
                ImGui.SameLine();
                ImGui.TextColored(ColTextDim, $"{u.OldItemLevel} » {u.NewItemLevel}");
            }
            if (ups.Count > 8) ImGui.TextColored(ColTextDim, "...");
            ImGui.Spacing();
            ImGui.TextColored(ColTextDim, Loc.T("Clique para equipar o melhor equipamento (Equipamento recomendado do jogo)."));
            ImGui.EndTooltip();
        }
        if (clicked)
        {
            var wornGs = _gearsets.FirstOrDefault(g => g.IsEquipped);
            if (_gearActions.IsBusy) ShowToast(_gearActions.BusyStatusText);
            else if (wornGs != null)
            {
                _gearActions.StartEquipRecommended((byte)wornGs.ClassJobId);
                _gearActions.ClearUpgradeScan();
                _gearUpgrades = null;
                _careReadAt = DateTime.UtcNow; // look again in 2 s, after the game moved the pieces
            }
        }
    }

    // ---------- the game's yes/no prompts ----------

    /// <summary>
    /// The game asks some things in a yes/no window (a gearset whose saved weapon is gone, "update the portrait?" after
    /// saving a gearset...), and that window opens behind Gearlight. Its question is mirrored in a card at the top of
    /// the stage; the buttons press the game's own Yes / No. "Show" closes Gearlight to answer in the game's window
    /// (needed when the prompt has a checkbox to tick first).
    /// </summary>
    private void DrawGamePromptMirror(Vector2 min, Vector2 size, float uiScale)
    {
        var prompt = _gearActions.ReadGamePrompt();
        if (prompt == null) return;

        var w = MathF.Round(MathF.Min(460f * uiScale, size.X * 0.6f));
        var textW = w - 28f * uiScale;
        var textH = ImGui.CalcTextSize(prompt.Text, false, textW).Y;
        var h = MathF.Round(textH + 82f * uiScale);
        var pos = new Vector2(MathF.Round(min.X + (size.X - w) * 0.5f), MathF.Round(min.Y + 64f * uiScale));
        ImGui.SetCursorScreenPos(pos);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, new Vector4(0.035f, 0.045f, 0.065f, 0.94f));
        ImGui.PushStyleColor(ImGuiCol.Border, ColGlassHairlineGold);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 10f * uiScale);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 1.2f);
        try
        {
            if (ImGui.BeginChild("##gamePromptMirror", new Vector2(w, h), true, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.AlwaysUseWindowPadding))
            {
                ImGui.TextColored(ColGold, Loc.T("O jogo está perguntando:"));
                ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + textW);
                ImGui.TextUnformatted(prompt.Text);
                ImGui.PopTextWrapPos();
                ImGui.Spacing();

                var yesLabel = string.IsNullOrEmpty(prompt.Yes) ? Loc.T("Sim") : prompt.Yes;
                var noLabel = string.IsNullOrEmpty(prompt.No) ? Loc.T("Não") : prompt.No;
                if (!prompt.YesEnabled) ImGui.BeginDisabled();
                if (ImGui.Button(yesLabel + "##gpYes", new Vector2(MathF.Round(110f * uiScale), 0f)))
                    _gearActions.AnswerGamePrompt(prompt, true);
                if (!prompt.YesEnabled)
                {
                    ImGui.EndDisabled();
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        ImGui.SetTooltip(Loc.T("Marque a caixa de confirmação na janela do jogo (botão Mostrar)."));
                }
                ImGui.SameLine();
                if (ImGui.Button(noLabel + "##gpNo", new Vector2(MathF.Round(110f * uiScale), 0f)))
                    _gearActions.AnswerGamePrompt(prompt, false);
                ImGui.SameLine();
                if (ImGui.Button(Loc.T("Mostrar") + "##gpShow"))
                    IsOpen = false;
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(Loc.T("Fecha a Gearlight para responder na janela do jogo."));
            }
            ImGui.EndChild();
        }
        finally
        {
            ImGui.PopStyleVar(2);
            ImGui.PopStyleColor(2);
        }
    }

    // ---------- try-on "back" icon ----------

    /// <summary>
    /// While pieces are tried on, a round "undo" icon floats at the top centre of the stage (above the character);
    /// clicking it reloads the gearset's real look.
    /// </summary>
    private void DrawTryOnBackIcon(ImDrawListPtr dl, Vector2 min, Vector2 size, GearsetInfo gs, float uiScale)
    {
        if (_stageRenderer.TryOnCount == 0) return;

        var s = MathF.Min(uiScale, 1.35f);
        // Small and white, centred above the character on the left menu's GLAMOUR row.
        var r = MathF.Round(14.5f * s);
        var cy = _navGlamourCenterY > min.Y ? _navGlamourCenterY : min.Y + 52f * s; // same row as the left menu's GLAMOUR
        if (_vitalsBottom > 0f) cy = MathF.Max(cy, _vitalsBottom + MathF.Round(14.5f * s) + 8f * s); // below the HP/MP bars
        var c = new Vector2(MathF.Round(min.X + size.X * 0.5f), MathF.Round(cy));
        ImGui.SetCursorScreenPos(c - new Vector2(r + 4f));
        var clicked = ImGui.InvisibleButton("##TryOnBack", new Vector2((r + 4f) * 2f));
        var hov = ImGui.IsItemHovered();

        var white = new Vector4(0.97f, 0.97f, 0.95f, 1f);
        var pulse = 0.5f + 0.5f * MathF.Sin((float)ImGui.GetTime() * 3.2f);
        dl.AddCircleFilled(c, r + 2.5f * s + pulse * 2f * s, ImGui.ColorConvertFloat4ToU32(white with { W = 0.05f + pulse * 0.07f }), 32);
        dl.AddCircleFilled(c, r, ImGui.ColorConvertFloat4ToU32(new Vector4(0.04f, 0.05f, 0.08f, hov ? 0.85f : 0.60f)), 32);
        dl.AddCircle(c, r, ImGui.ColorConvertFloat4ToU32(white with { W = hov ? 0.95f : 0.55f }), 32, 1.2f * s);

        // curved "undo" arrow: ~260° arc with an arrow head at its start
        var col = ImGui.ColorConvertFloat4ToU32(white with { W = hov ? 1f : 0.88f });
        var ar = r * 0.48f;
        const float a0 = MathF.PI * 1.15f, a1 = MathF.PI * 2.6f;
        dl.PathArcTo(c, ar, a0, a1, 24);
        dl.PathStroke(col, ImDrawFlags.None, 1.8f * s);
        var tip = c + new Vector2(MathF.Cos(a0), MathF.Sin(a0)) * ar;
        var tangent = Vector2.Normalize(new Vector2(MathF.Sin(a0), -MathF.Cos(a0)));
        var normal = new Vector2(-tangent.Y, tangent.X);
        var head = 3.8f * s;
        dl.AddTriangleFilled(tip + tangent * head, tip - normal * head * 0.9f, tip + normal * head * 0.9f, col);

        if (hov)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            ImGui.SetTooltip(Loc.T("Tira as peças experimentadas e volta ao visual do gearset."));
        }
        if (clicked)
        {
            if (_inspect != null) _stageRenderer.LoadInspectPreview(_inspect);
            else if (gs.IsEquipped) _stageRenderer.LoadLocalPlayer();
            else _stageRenderer.LoadGearsetPreview(gs);
        }
    }

    // ---------- stage undo (Ctrl+Z) ----------

    private readonly List<SavedStageScene> _undoStack = new();
    private SavedStageScene? _undoCurrent;
    private string? _undoCurrentKey;
    private DateTime _undoPollAt = DateTime.MinValue;
    private DateTime _undoQuietUntil = DateTime.MinValue;
    private const int UndoDepth = 25;

    /// <summary>
    /// Every half second, snapshots the stage (same data as a saved scene); when it differs from the last snapshot the
    /// previous one goes on the undo stack. Ctrl+Z re-applies it through the scene path (reload of the preview).
    /// </summary>
    private void TickStageUndo(GearsetInfo? selectedGearset)
    {
        if (_inspect != null) return;
        var io = ImGui.GetIO();
        if (io.KeyCtrl && !io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Z, false)
            && ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows))
            UndoStage(selectedGearset);

        if (!_stageRenderer.IsReady || DateTime.UtcNow < _undoPollAt || DateTime.UtcNow < _undoQuietUntil) return;
        if (ImGui.IsMouseDown(ImGuiMouseButton.Left) || ImGui.IsMouseDown(ImGuiMouseButton.Right)) return; // mid-drag
        _undoPollAt = DateTime.UtcNow.AddSeconds(0.5);

        if (_stageRenderer.CaptureScene("undo") is not { } now) return;
        if (_undoCurrent != null && _undoCurrent.ClassJobId != now.ClassJobId)
        {
            _undoStack.Clear(); // undo is per job: switching job starts over
            _undoCurrent = null;
        }

        var key = UndoKey(now);
        if (_undoCurrent == null)
        {
            _undoCurrent = now;
            _undoCurrentKey = key;
            return;
        }
        if (key == _undoCurrentKey) return;

        _undoStack.Add(_undoCurrent);
        if (_undoStack.Count > UndoDepth) _undoStack.RemoveAt(0);
        _undoCurrent = now;
        _undoCurrentKey = key;
    }

    private void UndoStage(GearsetInfo? selectedGearset)
    {
        if (_undoStack.Count == 0)
        {
            ShowToast(Loc.T("Nada para desfazer."));
            return;
        }
        var previous = _undoStack[^1];
        _undoStack.RemoveAt(_undoStack.Count - 1);
        if (!_stageRenderer.PrepareScene(previous)) return;

        if (selectedGearset != null && !selectedGearset.IsEquipped) _stageRenderer.LoadGearsetPreview(selectedGearset);
        else _stageRenderer.LoadLocalPlayer();
        _undoCurrent = previous;
        _undoCurrentKey = UndoKey(previous);
        _undoQuietUntil = DateTime.UtcNow.AddSeconds(2); // let the reload settle before watching for changes again
    }

    /// <summary>What counts as a change: everything in the scene except timestamps, playback time while playing
    /// and (with the auto turntable on) the camera.</summary>
    private string UndoKey(SavedStageScene s)
    {
        var st = s.State;
        return JsonSerializer.Serialize(new
        {
            s.PoseId, s.EmoteTimelineId, s.CustomPosePath, s.CameraPreset,
            st.ExpressionId, st.FacialEmoteTimelineId, st.Paused,
            Time = st.Paused ? MathF.Round(st.PoseTime, 2) : 0f,
            st.WeaponDrawn, st.Lighting, st.UseHeadgearOverride, st.HideHeadgearOverride, st.CloseVisorOverride,
            Camera = _config.AutoTurntable || st.Camera == null ? null : JsonSerializer.Serialize(st.Camera),
            Bg = s.Background.Key.ToString(),
        });
    }
}
