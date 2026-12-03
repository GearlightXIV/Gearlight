using Gearlight.Localization;
using System.Numerics;
using Gearlight.Rendering;
using Gearlight.Services;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;

namespace Gearlight.Windows;

/// <summary>Drawer Perfil / Reputação.</summary>
public sealed partial class ArmoryWindow
{
    private void DrawProfileDrawer(float dScale)
    {
        DrawFf80DrawerHeader(Loc.T("PERFIL"), dScale, Loc.T("Atualizar"), () =>
        {
            RefreshData(selectEquipped: false);
        });

        var dl = ImGui.GetWindowDrawList();
        var availW = ImGui.GetContentRegionAvail().X;
        var tabW = MathF.Floor((availW - MathF.Round(6f * dScale)) * 0.5f);
        var tabH = MathF.Round(22f * dScale);
        if (DrawFf80TabButton("##profTab0", Loc.T("Perfil"), new Vector2(tabW, tabH), dScale, _profileTabMode == 0))
            _profileTabMode = 0;
        ImGui.SameLine(0, MathF.Round(6f * dScale));
        if (DrawFf80TabButton("##profTab1", Loc.T("Reputação"), new Vector2(tabW, tabH), dScale, _profileTabMode == 1))
            _profileTabMode = 1;

        DrawFf80Hairline(dScale);

        if (_currentProfile == null)
        {
            ImGui.TextColored(ColTextDim, Loc.T("Entre com um personagem para carregar os dados de perfil."));
            return;
        }

        if (_profileTabMode == 0)
        {
            if (!ImGui.BeginChild("##ProfileInfoScroll", Vector2.Zero, false))
            {
                ImGui.EndChild();
                return;
            }

            var p = _currentProfile;
            var cardW = ImGui.GetContentRegionAvail().X;
            var cardPos = ImGui.GetCursorScreenPos();
            var lineH = ImGui.GetTextLineHeight();
            var pad = MathF.Round(9f * dScale);
            var hasTitle = !string.IsNullOrWhiteSpace(p.Title);
            float nameSize;
            using (_fonts.MiedingerMedium.Push()) nameSize = ImGui.GetFontSize();
            // exactly the rows drawn below (title, name, world + mentor pill), no empty band at the bottom
            var heroH = MathF.Round(pad * 2f + (hasTitle ? lineH + 2f : 0f) + MathF.Max(nameSize, lineH) + 3f + lineH + 2f * dScale);
            dl.AddRectFilled(cardPos, cardPos + new Vector2(cardW, heroH), ImGui.ColorConvertFloat4ToU32(ColBgCardSelected), 7f);
            dl.AddRect(cardPos, cardPos + new Vector2(cardW, heroH), ImGui.ColorConvertFloat4ToU32(ColGlassHairlineGold), 7f);

            var y = cardPos.Y + pad;
            if (hasTitle)
            {
                dl.AddText(new Vector2(cardPos.X + pad, y), ImGui.ColorConvertFloat4ToU32(ColGold), $"\u00AB{p.Title}\u00BB");
                y += lineH + 2f;
            }

            var nameX = cardPos.X + pad;
            using (_fonts.MiedingerMedium.Push())
            {
                var nm = TruncateText(p.Name.ToUpperInvariant(), cardW - pad * 2f, "...");
                StageBackdropRenderer.AddScaledTextShadow(dl, new Vector2(nameX, y), ImGui.GetFontSize(), ImGui.ColorConvertFloat4ToU32(ColIvory), nm, 0.4f);
                if (nm != p.Name.ToUpperInvariant()) ShowFullTextOnHover(new Vector2(nameX, y), ImGui.CalcTextSize(nm), p.Name);
                nameX += ImGui.CalcTextSize(nm).X + 8f * dScale;
                y += ImGui.GetFontSize() - lineH; // keep the following rows aligned to the taller name
            }
            if (!string.IsNullOrWhiteSpace(p.FreeCompanyTag))
                dl.AddText(new Vector2(nameX, y), ImGui.ColorConvertFloat4ToU32(ColGoldMuted), $"\u00AB{p.FreeCompanyTag}\u00BB");
            y += lineH + 3f;

            var worldSub = string.IsNullOrWhiteSpace(p.HomeWorld) ? Loc.T("Servidor Desconhecido") : Loc.T("Mundo: {0}", p.HomeWorld);
            dl.AddText(new Vector2(cardPos.X + pad, y), ImGui.ColorConvertFloat4ToU32(ColTextDim), worldSub);
            if (p.IsMentor)
            {
                var mentorLbl = p.IsBattleMentor ? "Mentor PvE" : p.IsTradeMentor ? "Mentor DoH/L" : "Mentor";
                DrawFf80BadgePill(dl, new Vector2(cardPos.X + cardW - pad, y - 2f), mentorLbl,
                    ColGold, new Vector4(0.32f, 0.24f, 0.08f, 0.72f), ColGlassHairlineGold, dScale);
            }
            ImGui.Dummy(new Vector2(cardW, heroH + 3f));

            DrawFf80SectionDivider(Loc.T("Identidade"), dScale);
            DrawProfileKeyValueCard(Loc.T("Raça / Clã"),
                string.IsNullOrWhiteSpace(p.TribeName) ? p.RaceName : $"{p.RaceName} — {p.TribeName}",
                0, ColIvory, dScale);
            DrawProfileKeyValueCard(Loc.T("Dia Natal"), FormatEorzeanNameDay(p.BirthMonth, p.BirthDay),
                0, ColIvory, dScale);
            if (!string.IsNullOrWhiteSpace(p.GuardianName))
                DrawProfileKeyValueCard(Loc.T("Divindade Guardiã"), p.GuardianName, p.GuardianIconId, ColIvory, dScale);
            if (!string.IsNullOrWhiteSpace(p.StartTownName))
                DrawProfileKeyValueCard(Loc.T("Cidade Inicial"), p.StartTownName, p.StartTownIconId, ColIvory, dScale);

            DrawFf80SectionDivider(Loc.T("Aliança & Honrarias"), dScale);
            var gcVal = string.IsNullOrWhiteSpace(p.GrandCompanyRankName)
                ? p.GrandCompanyName
                : $"{p.GrandCompanyName} • {p.GrandCompanyRankName}";
            DrawProfileKeyValueCard(Loc.T("Grand Company"), gcVal, p.GrandCompanyRankIconId, ColGold, dScale);
            DrawProfileKeyValueCard(Loc.T("Comendações"), $"{p.PlayerCommendations:N0}", 0, new Vector4(0.45f, 0.94f, 0.62f, 1f), dScale);

            ImGui.EndChild();
            return;
        }

        // Tab 1: Reputação (Allied / Beast Tribes)
        var unlockedCount = _tribeReputations.Count(t => t.IsUnlocked);
        var fW = MathF.Floor((availW - MathF.Round(6f * dScale)) * 0.5f);
        var fH = MathF.Round(20f * dScale);
        if (DrawFf80TabButton("##repFilt0", Loc.T("Desbloqueadas ({0})", unlockedCount), new Vector2(fW, fH), dScale, _repFilterMode == 0))
            _repFilterMode = 0;
        ImGui.SameLine(0, MathF.Round(6f * dScale));
        if (DrawFf80TabButton("##repFilt1", Loc.T("Todas ({0})", _tribeReputations.Count), new Vector2(fW, fH), dScale, _repFilterMode == 1))
            _repFilterMode = 1;

        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##RepSearch", Loc.T("Buscar sociedade aliada..."), ref _repSearch, 48);
        DrawFf80Hairline(dScale);

        if (ImGui.BeginChild("##ReputationListScroll", Vector2.Zero, false))
        {
            var any = false;
            foreach (var tr in _tribeReputations)
            {
                if (_repFilterMode == 0 && !tr.IsUnlocked) continue;
                if (!string.IsNullOrWhiteSpace(_repSearch) &&
                    !tr.Name.Contains(_repSearch, StringComparison.OrdinalIgnoreCase) &&
                    !tr.ExpansionName.Contains(_repSearch, StringComparison.OrdinalIgnoreCase))
                    continue;

                any = true;
                DrawTribeReputationCard(tr, dScale);
            }

            if (!any)
            {
                ImGui.TextColored(ColTextDim, _repFilterMode == 0
                    ? Loc.T("Nenhuma sociedade desbloqueada ainda. Veja 'Todas' para consultar a lista completa.")
                    : Loc.T("Nenhuma sociedade encontrada."));
            }
        }
        ImGui.EndChild();
    }

    private void DrawProfileKeyValueCard(string label, string value, uint iconId, Vector4 valColor, float dScale)
    {
        var dl = ImGui.GetWindowDrawList();
        var availW = ImGui.GetContentRegionAvail().X;
        var pos = ImGui.GetCursorScreenPos();
        var lineH = ImGui.GetTextLineHeight();
        var padX = MathF.Round(8f * dScale);
        var padY = MathF.Round(5f * dScale);
        var iconSz = iconId > 0 ? MathF.Round(22f * dScale) : 0f;
        float labelH;
        using (_fonts.MiedingerSmall.Push()) labelH = ImGui.GetTextLineHeight();
        var cardH = MathF.Max(labelH + lineH + padY * 2f + 3f, iconSz + padY * 2f);

        dl.AddRectFilled(pos, pos + new Vector2(availW, cardH), ImGui.ColorConvertFloat4ToU32(ColBgCard), 6f);
        dl.AddRect(pos, pos + new Vector2(availW, cardH), ImGui.ColorConvertFloat4ToU32(ColBorder), 6f);

        var textX = pos.X + padX;
        if (iconId > 0)
        {
            var wrap = _textureProvider.TryGetIcon(iconId, false, true);
            if (wrap != null)
            {
                var iMin = new Vector2(textX, pos.Y + (cardH - iconSz) * 0.5f);
                dl.AddImage(wrap.Handle, iMin, iMin + new Vector2(iconSz, iconSz));
            }
            textX += iconSz + MathF.Round(8f * dScale);
        }

        // Field label in Miedinger (like the slot labels), value in the regular UI font.
        using (_fonts.MiedingerSmall.Push())
            dl.AddText(new Vector2(MathF.Round(textX), MathF.Round(pos.Y + padY)), ImGui.ColorConvertFloat4ToU32(ColGoldMuted with { W = 0.85f }), label.ToUpperInvariant());
        AddTextFit(dl, new Vector2(textX, MathF.Round(pos.Y + padY + labelH + 2f)), ImGui.ColorConvertFloat4ToU32(valColor),
            string.IsNullOrWhiteSpace(value) ? "—" : value, Math.Max(40f, pos.X + availW - textX - padX));

        ImGui.Dummy(new Vector2(availW, cardH + 2f));
    }

    private void DrawTribeReputationCard(TribeReputationInfo tr, float dScale)
    {
        var dl = ImGui.GetWindowDrawList();
        var availW = ImGui.GetContentRegionAvail().X;
        var pos = ImGui.GetCursorScreenPos();
        var lineH = ImGui.GetTextLineHeight();
        var pad = MathF.Round(7f * dScale);
        var iconSz = MathF.Round(24f * dScale);
        var barH = MathF.Round(5f * dScale);
        var cardH = MathF.Round(lineH * 2f + barH + pad * 2.2f + 6f);
        var max = pos + new Vector2(availW, cardH);

        dl.AddRectFilled(pos, max, ImGui.ColorConvertFloat4ToU32(tr.IsUnlocked ? ColBgCard : ColGlassWell), 6f);
        dl.AddRect(pos, max, ImGui.ColorConvertFloat4ToU32(tr.IsUnlocked ? ColBorder : new Vector4(1f, 1f, 1f, 0.08f)), 6f);

        var tx = pos.X + pad;
        if (tr.IconId > 0)
        {
            var wrap = _textureProvider.TryGetIcon(tr.IconId, false, true);
            if (wrap != null)
            {
                var iMin = new Vector2(tx, pos.Y + pad);
                dl.AddImage(wrap.Handle, iMin, iMin + new Vector2(iconSz, iconSz));
            }
            tx += iconSz + MathF.Round(8f * dScale);
        }

        var expDim = ImGui.CalcTextSize(tr.ExpansionName);
        var nameCol = tr.IsUnlocked ? ColIvory : ColTextDim;
        AddTextFit(dl, new Vector2(tx, pos.Y + pad - 1f), ImGui.ColorConvertFloat4ToU32(nameCol), tr.Name, Math.Max(40f, max.X - tx - expDim.X - pad * 2f));
        dl.AddText(new Vector2(max.X - pad - expDim.X, pos.Y + pad - 1f),
            ImGui.ColorConvertFloat4ToU32(new Vector4(0.68f, 0.72f, 0.80f, 0.80f)), tr.ExpansionName);

        var isMaxed = tr.IsUnlocked && tr.Rank >= tr.MaxRank && tr.NeededReputation == 0;
        var repRight = !tr.IsUnlocked
            ? Loc.T("Bloqueada")
            : isMaxed
                ? Loc.T("Rank {0}/{1} • Máx", tr.Rank, tr.MaxRank)
                : tr.NeededReputation > 0
                    ? $"{tr.CurrentReputation}/{tr.NeededReputation}"
                    : $"Rank {tr.Rank}/{tr.MaxRank}";

        var rDim = ImGui.CalcTextSize(repRight);
        var rankCol = !tr.IsUnlocked ? ColTextDim : isMaxed ? new Vector4(0.40f, 0.94f, 0.58f, 1f) : ColGold;
        var row2Y = pos.Y + pad + lineH + 1f;
        dl.AddText(new Vector2(tx, row2Y), ImGui.ColorConvertFloat4ToU32(rankCol), tr.RankName);
        dl.AddText(new Vector2(max.X - pad - rDim.X, row2Y),
            ImGui.ColorConvertFloat4ToU32(tr.IsUnlocked ? ColTextDim : new Vector4(0.55f, 0.58f, 0.64f, 0.70f)), repRight);

        var barMin = new Vector2(pos.X + pad, max.Y - pad - barH);
        var barMax = new Vector2(max.X - pad, max.Y - pad);
        var barW = Math.Max(10f, barMax.X - barMin.X);
        dl.AddRectFilled(barMin, barMax, ImGui.ColorConvertFloat4ToU32(ColGlassWell), barH * 0.5f);
        var pct = !tr.IsUnlocked
            ? 0f
            : isMaxed
                ? 1f
                : tr.NeededReputation > 0
                    ? Math.Clamp((float)tr.CurrentReputation / tr.NeededReputation, 0f, 1f)
                    : Math.Clamp((float)tr.Rank / Math.Max(1, (int)tr.MaxRank), 0f, 1f);
        if (pct > 0.005f)
        {
            var fillX = barMin.X + barW * pct;
            var fillCol = isMaxed ? new Vector4(0.32f, 0.88f, 0.54f, 0.92f) : ColGold;
            dl.AddRectFilled(barMin, new Vector2(fillX, barMax.Y), ImGui.ColorConvertFloat4ToU32(fillCol), barH * 0.5f);
        }

        ImGui.Dummy(new Vector2(availW, cardH + 2f));
    }
}
