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

        if (_inspect != null) ExitInspect();
        if (_tryOnMode) ExitTryOnMode();
        _classOverviewOpen = false;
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
    private int _bannerFrame;
    private double _bannerShownAt;

    private void DrawGearUpgradeBanner(ImDrawListPtr dl, float uiScale)
    {
        if (_gearUpgrades is not { Count: > 0 } ups) return;
        // entrance: rises and fades in when it shows up (or the window reopens with it)
        var frame = ImGui.GetFrameCount();
        if (frame - _bannerFrame > 2) _bannerShownAt = ImGui.GetTime();
        _bannerFrame = frame;
        var enter = UiAnim.Reduced ? 1f : UiAnim.EaseOut((float)((ImGui.GetTime() - _bannerShownAt) / 0.35));
        var bannerVtx = dl.VtxBuffer.Size;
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
            // just above the EXP bar; with no EXP bar (max level) at the same height, as if it were there (lower,
            // just over the bottom buttons, it sat in the dark scrim and looked tucked away)
            var winBottom = winMin.Y + winSize.Y;
            var expTop = winBottom - MathF.Round(72f * MathF.Min(uiScale, 1.18f)) - MathF.Round(20f * MathF.Min(uiScale, 1.2f));
            var bottom = (_expTrackTop > 0f ? _expTrackTop : expTop) - MathF.Round(10f * uiScale);
            var pMin = new Vector2(MathF.Round(winMin.X + (winSize.X - w) * 0.5f), MathF.Round(bottom - h));
            var pMax = pMin + new Vector2(w, h);

            ImGui.SetCursorScreenPos(pMin);
            clicked = ImGui.InvisibleButton("##gearUpgradeBanner", pMax - pMin);
            hov = ImGui.IsItemHovered();
            var hv = UiAnim.Hover(ImGuiP.GetItemID(), hov, 0.12f);
            var pulse = 0.5f + 0.5f * MathF.Sin((float)ImGui.GetTime() * 3.4f);
            for (var i = 3; i >= 1; i--)
            {
                var g = (i * 3f + pulse * 3.5f) * uiScale;
                dl.AddRectFilled(pMin - new Vector2(g), pMax + new Vector2(g), ImGui.ColorConvertFloat4ToU32(yellow with { W = 0.04f + 0.06f * pulse }), h * 0.5f + g);
            }
            dl.AddRectFilled(pMin, pMax, ImGui.ColorConvertFloat4ToU32(new Vector4(0.24f, 0.20f, 0.03f, 0.86f + 0.10f * hv)), h * 0.5f);

            // a soft light sweep across the banner every few seconds
            if (!UiAnim.Reduced)
            {
                const float period = 3.6f, sweep = 0.9f;
                var ph = (float)((ImGui.GetTime() - _bannerShownAt + 0.4) % period) / sweep;
                if (ph < 1f)
                {
                    var bandW = h * 1.6f;
                    var cx = pMin.X - bandW + (pMax.X - pMin.X + bandW * 2f) * ph;
                    var clear = ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 0.97f, 0.80f, 0f));
                    var lit = ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 0.97f, 0.80f, 0.22f));
                    dl.PushClipRect(pMin + new Vector2(2f), pMax - new Vector2(2f), true);
                    dl.AddRectFilledMultiColor(new Vector2(cx - bandW, pMin.Y), new Vector2(cx, pMax.Y), clear, lit, lit, clear);
                    dl.AddRectFilledMultiColor(new Vector2(cx, pMin.Y), new Vector2(cx + bandW, pMax.Y), lit, clear, clear, lit);
                    dl.PopClipRect();
                }
            }
            dl.AddRect(pMin, pMax, ImGui.ColorConvertFloat4ToU32(yellow with { W = 0.85f + 0.15f * hv }), h * 0.5f, ImDrawFlags.None, 1.4f * uiScale);

            // up chevron, then the label
            var cc = new Vector2(pMin.X + padX + chev * 0.5f, (pMin.Y + pMax.Y) * 0.5f);
            var col = ImGui.ColorConvertFloat4ToU32(yellow);
            dl.AddTriangleFilled(cc + new Vector2(-chev * 0.5f, chev * 0.3f), cc + new Vector2(chev * 0.5f, chev * 0.3f), cc + new Vector2(0f, -chev * 0.45f), col);
            StageBackdropRenderer.AddScaledTextShadow(dl, new Vector2(cc.X + chev * 0.5f + 8f * uiScale, pMin.Y + (h - ts.Y) * 0.5f), fs, col, label, 0.6f);
            UiAnim.FadeVerts(dl, bannerVtx, enter, new Vector2(0f, MathF.Round((1f - enter) * 10f * uiScale)));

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
    private bool _reopenAfterGamePrompt;
    private OverlayDrawer _drawerBeforeGamePrompt;

    /// <summary>Called every framework tick even while closed: reopens Gearlight once the player finishes answering a game prompt opened via "Show".</summary>
    public void TickBackground()
    {
        TickShowcaseUpload();
        if (!_reopenAfterGamePrompt) return;
        if (IsOpen)
        {
            _reopenAfterGamePrompt = false;
            return;
        }
        if (!_gearActions.HasOpenGamePrompt)
        {
            _reopenAfterGamePrompt = false;
            IsOpen = true;
            _activeDrawer = _drawerBeforeGamePrompt;
        }
    }

    private void DrawGamePromptMirror(Vector2 min, Vector2 size, float uiScale)
    {
        var prompt = _gearActions.ReadGamePrompt(hideOffscreen: true);
        if (prompt == null) return;

        var s = Math.Clamp(uiScale, 0.9f, 1.3f);
        var padX = MathF.Round(16f * s);
        var padY = MathF.Round(14f * s);
        var gap = MathF.Round(10f * s);
        var btnH = MathF.Round(26f * s);

        // Reflow FFXIV's narrow hard-wrapped lines and collapse any double spaces so text flows cleanly.
        var cleanText = System.Text.RegularExpressions.Regex.Replace(prompt.Text.Replace("\r\n", "\n"), @"[ \t]*\n[ \t]*", " ");
        cleanText = System.Text.RegularExpressions.Regex.Replace(cleanText, @" {2,}", " ").Trim();

        var w = MathF.Round(Math.Clamp(380f * s, 300f * s, size.X * 0.48f));
        var innerW = w - padX * 2f;

        float titleH;
        string titleText = Loc.T("O jogo está perguntando:").TrimEnd(':').ToUpperInvariant();
        using (_fonts.MiedingerSmall.Push())
            titleH = ImGui.GetTextLineHeight();

        Vector2 textSz;
        using (_fonts.AxisSmall.Push())
            textSz = ImGui.CalcTextSize(cleanText, false, innerW);

        var showLabel = Loc.T("Mostrar");
        float showBtnW;
        using (_fonts.MiedingerSmall.Push())
            showBtnW = MathF.Round(ImGui.CalcTextSize(showLabel.ToUpperInvariant()).X + 18f * s);
        var showBtnH = MathF.Round(MathF.Max(titleH + 6f * s, 20f * s));
        var headerH = MathF.Max(titleH, showBtnH);

        var h = MathF.Round(padY + headerH + 8f * s + 1f + gap + textSz.Y + gap * 1.4f + btnH + padY);

        // Place cleanly above the bottom EXP track & pose strip so the character's face and EXP line stay unobstructed.
        var posY = Math.Clamp(min.Y + size.Y - h - MathF.Round(126f * s), min.Y + MathF.Round(48f * s), min.Y + size.Y - h - MathF.Round(20f * s));
        var pos = new Vector2(MathF.Round(min.X + (size.X - w) * 0.5f), MathF.Round(posY));
        var cardMax = pos + new Vector2(w, h);
        var rounding = MathF.Round(12f * s);

        // Soft outer shadow on parent draw list
        var parentDl = ImGui.GetWindowDrawList();
        parentDl.AddRectFilled(pos - new Vector2(5f * s, 3f * s), cardMax + new Vector2(5f * s, 7f * s),
            ImGui.ColorConvertFloat4ToU32(new Vector4(0f, 0f, 0f, 0.48f)), rounding + 4f * s);

        ImGui.SetCursorScreenPos(pos);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, new Vector4(0.03f, 0.04f, 0.06f, 0.94f));
        ImGui.PushStyleColor(ImGuiCol.Border, ColGold with { W = 0.48f });
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, rounding);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 1.2f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(padX, padY));
        try
        {
            if (ImGui.BeginChild("##gamePromptMirror", new Vector2(w, h), true, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.AlwaysUseWindowPadding))
            {
                var cDl = ImGui.GetWindowDrawList();
                // Subtle top gold sheen inside the card
                cDl.AddLine(new Vector2(pos.X + rounding, pos.Y + 1f), new Vector2(cardMax.X - rounding, pos.Y + 1f),
                    ImGui.ColorConvertFloat4ToU32(new Vector4(ColGold.X, ColGold.Y, ColGold.Z, 0.35f)), 1f);

                var headerPos = ImGui.GetCursorScreenPos();

                // Gold diamond + Miedinger uppercase title (matching Gearlight drawers & Welcome card)
                StageBackdropRenderer.DrawDiamondFilled(cDl, new Vector2(headerPos.X + 4f * s, headerPos.Y + headerH * 0.5f), 3.0f * s,
                    ImGui.ColorConvertFloat4ToU32(ColGold));
                using (_fonts.MiedingerSmall.Push())
                {
                    StageBackdropRenderer.AddScaledTextShadow(cDl,
                        new Vector2(headerPos.X + 13f * s, MathF.Round(headerPos.Y + (headerH - titleH) * 0.5f)),
                        ImGui.GetFontSize(), ImGui.ColorConvertFloat4ToU32(ColGold), titleText, 0.4f);
                }

                // Native Miedinger "Show" button right-aligned in the header
                var showPos = new Vector2(MathF.Round(headerPos.X + innerW - showBtnW), MathF.Round(headerPos.Y + (headerH - showBtnH) * 0.5f));
                ImGui.SetCursorScreenPos(showPos);
                var showClicked = DrawFf80MiedingerButton("##gpShow", showLabel, new Vector2(showBtnW, showBtnH), primaryGold: false, dScale: s);
                if (ImGui.IsItemHovered())
                {
                    ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                    ImGui.SetTooltip(Loc.T("Fecha a Gearlight para responder na janela do jogo."));
                }
                if (showClicked)
                {
                    _drawerBeforeGamePrompt = _activeDrawer;
                    _reopenAfterGamePrompt = true;
                    _gearActions.RestoreGamePrompt();
                    IsOpen = false;
                }

                // Hairline divider
                var divY = MathF.Round(headerPos.Y + headerH + 7f * s);
                cDl.AddLine(new Vector2(headerPos.X, divY), new Vector2(headerPos.X + innerW, divY),
                    ImGui.ColorConvertFloat4ToU32(new Vector4(ColGold.X, ColGold.Y, ColGold.Z, 0.24f)), 1f);

                // Body question text in Gearlight's AxisSmall font
                using (_fonts.AxisSmall.Push())
                {
                    cDl.AddText(ImGui.GetFont(), ImGui.GetFontSize(), new Vector2(headerPos.X, divY + gap),
                        ImGui.ColorConvertFloat4ToU32(ColIvory), cleanText, innerW);
                }

                // Balanced 50/50 native Miedinger Yes / No buttons
                var btnGap = MathF.Round(10f * s);
                var btnW = MathF.Floor((innerW - btnGap) * 0.5f);
                var btnY = MathF.Round(cardMax.Y - padY - btnH);
                var yesLabel = string.IsNullOrEmpty(prompt.Yes) ? Loc.T("Sim") : prompt.Yes;
                var noLabel = string.IsNullOrEmpty(prompt.No) ? Loc.T("Não") : prompt.No;

                ImGui.SetCursorScreenPos(new Vector2(headerPos.X, btnY));
                if (!prompt.YesEnabled) ImGui.BeginDisabled();
                if (DrawFf80MiedingerButton("##gpYes", yesLabel, new Vector2(btnW, btnH), primaryGold: true, dScale: s))
                    _gearActions.AnswerGamePrompt(prompt, true);
                if (ImGui.IsItemHovered()) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                if (!prompt.YesEnabled)
                {
                    ImGui.EndDisabled();
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        ImGui.SetTooltip(Loc.T("Marque a caixa de confirmação na janela do jogo (botão Mostrar)."));
                }

                ImGui.SetCursorScreenPos(new Vector2(headerPos.X + btnW + btnGap, btnY));
                if (DrawFf80MiedingerButton("##gpNo", noLabel, new Vector2(btnW, btnH), primaryGold: false, dScale: s))
                    _gearActions.AnswerGamePrompt(prompt, false);
                if (ImGui.IsItemHovered()) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            }
        }
        finally
        {
            ImGui.EndChild();
            ImGui.PopStyleVar(3);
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
        if (_tryOnMode && _inspect == null)
        {
            DrawTryOnBar(dl, min, size, gs, uiScale); // Try On mode: its own bar (looks, undo all, exit) instead
            return;
        }
        if (_stageRenderer.TryOnCount == 0) return;

        var s = MathF.Min(uiScale, 1.35f);
        // Small and white, centred above the character on the left menu's GLAMOUR row.
        var r = MathF.Round(14.5f * s);
        var cy = _navGlamourCenterY > min.Y ? _navGlamourCenterY : min.Y + 52f * s; // same row as the left menu's GLAMOUR
        if (_vitalsBottom > 0f) cy = MathF.Max(cy, _vitalsBottom + MathF.Round(14.5f * s) + 8f * s); // below the HP/MP bars
        var c = new Vector2(MathF.Round(min.X + size.X * 0.5f), MathF.Round(cy));
        var clicked = DrawGlassIconButton(dl, "##TryOnBack", c, r * 2f, false,
            Loc.T("Tira as peças experimentadas e volta ao visual do gearset."), DrawUndoGlyph);
        if (clicked)
        {
            if (_inspect != null) _stageRenderer.LoadInspectPreview(_inspect);
            else if (gs.IsEquipped) _stageRenderer.LoadLocalPlayer();
            else _stageRenderer.LoadGearsetPreview(gs);
        }
    }

    // ---------- cast bar (materia extraction) ----------

    private float _castShown;      // bar fill drawn (eases towards the target)
    private float _castFade;       // 1 while extracting; fades out after the last piece
    private string _castLabel = string.Empty;

    /// <summary>
    /// Progress bar above the pose strip while materia is extracted, in the style of the HP/MP bars: diamond +
    /// Miedinger title and percentage, glass track with a gold hairline, gradient fill with gloss and a diamond at the
    /// value. When a piece finishes it fills up to 100% smoothly and fades out (the game ends the extraction before
    /// the estimated time, which left it at half).
    /// </summary>
    private void DrawActionCastBar(ImDrawListPtr dl, Vector2 min, Vector2 max, float uiScale)
    {
        var dt = ImGui.GetIO().DeltaTime;
        var extracting = _gearActions.IsExtracting && _inspect == null;
        float target;
        if (extracting)
        {
            _castFade = 1f;
            if (_gearActions.BusyStatusText.Length > 0) _castLabel = _gearActions.BusyStatusText;
            var cast = _gameData.GetLocalCast();
            target = cast is { } c ? Math.Clamp(c.Current / c.Total, 0f, 1f) : _gearActions.ExtractProgress ?? 0f;
            if (target < _castShown - 0.5f) _castShown = 0f; // a new piece began (Extract All): restart from empty
        }
        else
        {
            if (_castFade <= 0f) return;
            target = 1f; // finished: complete the bar at a steady pace (no jump), then fade
            if (_castShown >= 0.995f) _castFade = MathF.Max(0f, _castFade - dt * 1.6f); // ~0.6 s fade
        }
        if (extracting) _castShown += (target - _castShown) * MathF.Min(1f, dt * 8f);
        else _castShown = MathF.Min(1f, _castShown + dt * 0.35f); // the last ~10% in ~0.3 s
        if (_castFade <= 0f) return;

        var a = _castFade;
        var s = MathF.Min(uiScale, 1.3f);
        var gold = new Vector4(0.95f, 0.80f, 0.42f, 1f);
        var label = (_castLabel.Length > 0 ? _castLabel : Loc.T("Extraindo matéria...")).ToUpperInvariant();
        var pct = $"{_castShown * 100f:F0}%";
        // wide enough for the title and the percentage side by side ("EXTRACTING MATERIA (1)..." ran into it)
        float titleW, pctMaxW;
        using (_fonts.PickMiedinger(MathF.Round(15.5f * uiScale)).Push())
        {
            titleW = StageBackdropRenderer.CalcScaledTextSize(label, MathF.Round(15.5f * uiScale)).X;
            pctMaxW = StageBackdropRenderer.CalcScaledTextSize("100%", MathF.Round(15.5f * uiScale)).X;
        }
        var barW = MathF.Round(MathF.Max(300f * s, 11f * s + titleW + 24f * s + pctMaxW));
        var barH = MathF.Max(5f, MathF.Round(6f * uiScale));
        var cx = (min.X + max.X) * 0.5f;
        var x = MathF.Round(cx - barW * 0.5f);
        var barY = MathF.Round(max.Y - 112f * s);
        var textSz = MathF.Round(15.5f * uiScale); // same size as the HP/MP labels

        using (_fonts.PickMiedinger(textSz).Push())
        {
            var lh = StageBackdropRenderer.CalcScaledTextSize(label, textSz);
            var ty = MathF.Round(barY - lh.Y - 9f * s); // clear of the bar and its glow
            StageBackdropRenderer.DrawDiamondFilled(dl, new Vector2(x + 3.5f * s, ty + lh.Y * 0.5f), 3f * s, ImGui.ColorConvertFloat4ToU32(gold with { W = a }));
            StageBackdropRenderer.AddScaledTextShadow(dl, new Vector2(x + 11f * s, ty), textSz, ImGui.ColorConvertFloat4ToU32(gold with { W = a }), label, 0.6f);
            var pw = StageBackdropRenderer.CalcScaledTextSize(pct, textSz).X;
            StageBackdropRenderer.AddScaledTextShadow(dl, new Vector2(x + barW - pw, ty), textSz,
                ImGui.ColorConvertFloat4ToU32(new Vector4(0.97f, 0.97f, 0.95f, 0.95f * a)), pct, 0.6f);
        }

        // glass track
        var r = barH * 0.5f;
        var tMin = new Vector2(x, barY);
        var tMax = new Vector2(x + barW, barY + barH);
        dl.AddRectFilled(tMin - new Vector2(1f), tMax + new Vector2(1f), ImGui.ColorConvertFloat4ToU32(new Vector4(0.02f, 0.03f, 0.05f, 0.62f * a)), r + 1f);

        var frac = Math.Clamp(_castShown, 0f, 1f);
        if (frac > 0.002f)
        {
            var fMax = new Vector2(x + MathF.Max(barH, barW * frac), barY + barH);
            for (var g = 3; g >= 1; g--) // soft glow
                dl.AddRectFilled(tMin - new Vector2(g * 1.5f * s), fMax + new Vector2(g * 1.5f * s),
                    ImGui.ColorConvertFloat4ToU32(gold with { W = 0.07f * a }), r + g * 1.5f * s);
            var dark = ImGui.ColorConvertFloat4ToU32(new Vector4(gold.X * 0.55f, gold.Y * 0.55f, gold.Z * 0.55f, a));
            var bright = ImGui.ColorConvertFloat4ToU32(gold with { W = a });
            dl.PushClipRect(tMin, fMax, true);
            dl.AddRectFilledMultiColor(tMin, fMax, dark, bright, bright, dark);
            dl.PopClipRect();
            dl.AddLine(new Vector2(x + r, barY + 1f), new Vector2(fMax.X - r, barY + 1f), ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0.38f * a)), 1f);
            StageBackdropRenderer.DrawDiamondFilled(dl, new Vector2(fMax.X, barY + barH * 0.5f), barH * 0.85f, ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0.95f * a)));
        }
        else
        {
            // waiting for the game to start the piece: a soft pulse on the empty track
            var p = 0.5f + 0.5f * MathF.Sin((float)ImGui.GetTime() * 4f);
            dl.AddRectFilled(tMin, tMax, ImGui.ColorConvertFloat4ToU32(gold with { W = (0.06f + 0.10f * p) * a }), r);
        }
        dl.AddRect(tMin - new Vector2(1f), tMax + new Vector2(1f), ImGui.ColorConvertFloat4ToU32(gold with { W = 0.42f * a }), r + 1f, ImDrawFlags.None, 1f);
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
        if (_inspect != null || _tryOnMode) return;
        var io = ImGui.GetIO();
        if (io.KeyCtrl && !io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Z, false) && !StageLocked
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
    /// <summary><see cref="UndoKey"/> without pose / emote / pause and camera: what else of the scene changed.</summary>
    private string UndoKeyBesidesPose(SavedStageScene s)
    {
        var st = s.State;
        // no expression: Try On's live exit puts the face back itself (it is neutral while trying on)
        return JsonSerializer.Serialize(new
        {
            st.WeaponDrawn, st.WeaponHidden, st.Lighting, st.UseHeadgearOverride, st.HideHeadgearOverride, st.CloseVisorOverride,
            Bg = s.Background.Key.ToString(),
        });
    }

    private string UndoKey(SavedStageScene s)
    {
        var st = s.State;
        return JsonSerializer.Serialize(new
        {
            s.PoseId, s.EmoteTimelineId, s.CustomPosePath, s.CameraPreset,
            st.ExpressionId, st.FacialEmoteTimelineId, st.Paused,
            Time = st.Paused ? MathF.Round(st.PoseTime, 2) : 0f,
            st.WeaponDrawn, st.WeaponHidden, st.Lighting, st.UseHeadgearOverride, st.HideHeadgearOverride, st.CloseVisorOverride,
            Camera = _config.AutoTurntable || st.Camera == null ? null : JsonSerializer.Serialize(st.Camera),
            Bg = s.Background.Key.ToString(),
        });
    }
}
