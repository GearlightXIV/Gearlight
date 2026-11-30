using System.Numerics;
using Dalamud.Bindings.ImGui;
using Gearlight.Localization;
using Gearlight.Rendering;

namespace Gearlight.Windows;

/// <summary>
/// First-run tips: a small card over the stage listing the non-obvious controls (camera drag, right-click on pieces,
/// Ctrl+Z, photo, /gearlight &lt;job&gt;). Shown until the user dismisses it once (<c>Configuration.SeenWelcomeTips</c>).
/// </summary>
public sealed partial class ArmoryWindow
{
    private void DrawWelcomeTips(ImDrawListPtr dl, Vector2 min, Vector2 size, float uiScale)
    {
        if (_config.SeenWelcomeTips) return;

        string[] tips =
        [
            Loc.T("Arraste no palco para girar a câmera; botão direito arrastado move; roda do mouse dá zoom; duplo clique reseta."),
            Loc.T("Clique direito numa peça: tintura, experimentar no palco, matérias, reparo."),
            Loc.T("FOTO (barra de baixo) salva uma imagem em alta resolução, sem a interface."),
            Loc.T("Ctrl+Z desfaz mudanças no palco (pose, expressão, câmera, luz, fundo)."),
            Loc.T("/gearlight war abre direto num job. Configurações ficam no fim do Studio 3D."),
        ];

        var s = Math.Clamp(uiScale, 0.9f, 1.3f);
        var w = MathF.Round(MathF.Min(420f * s, size.X * 0.42f));
        var pad = MathF.Round(14f * s);
        var lineGap = MathF.Round(6f * s);
        var textW = w - pad * 2f - 14f * s;

        float titleH;
        using (_fonts.MiedingerMedium.Push()) titleH = ImGui.GetTextLineHeight();
        var tipsH = tips.Sum(t => ImGui.CalcTextSize(t, false, textW).Y) + lineGap * (tips.Length - 1);
        var btnH = MathF.Round(24f * s);
        var h = pad + titleH + MathF.Round(10f * s) + tipsH + MathF.Round(12f * s) + btnH + pad;

        var cMin = new Vector2(MathF.Round(min.X + (size.X - w) * 0.5f), MathF.Round(min.Y + (size.Y - h) * 0.5f));
        var cMax = cMin + new Vector2(w, h);
        dl.AddRectFilled(cMin, cMax, ImGui.ColorConvertFloat4ToU32(new Vector4(0.03f, 0.04f, 0.06f, 0.92f)), 12f);
        dl.AddRect(cMin, cMax, ImGui.ColorConvertFloat4ToU32(ColGold with { W = 0.45f }), 12f, ImDrawFlags.None, 1.2f);

        var y = cMin.Y + pad;
        using (_fonts.MiedingerMedium.Push())
            StageBackdropRenderer.AddScaledTextShadow(dl, new Vector2(cMin.X + pad, y), ImGui.GetFontSize(),
                ImGui.ColorConvertFloat4ToU32(ColGold), Loc.T("BEM-VINDO À GEARLIGHT"), 0.4f);
        y += titleH + MathF.Round(10f * s);

        foreach (var tip in tips)
        {
            StageBackdropRenderer.DrawDiamondFilled(dl, new Vector2(cMin.X + pad + 3f * s, y + ImGui.GetTextLineHeight() * 0.5f), 2.4f * s,
                ImGui.ColorConvertFloat4ToU32(ColGoldMuted));
            dl.AddText(ImGui.GetFont(), ImGui.GetFontSize(), new Vector2(cMin.X + pad + 14f * s, y),
                ImGui.ColorConvertFloat4ToU32(ColIvory), tip, textW);
            y += ImGui.CalcTextSize(tip, false, textW).Y + lineGap;
        }

        var bw = MathF.Round(120f * s);
        ImGui.SetCursorScreenPos(new Vector2(cMax.X - pad - bw, cMax.Y - pad - btnH));
        if (DrawFf80MiedingerButton("##WelcomeOk", Loc.T("Entendi"), new Vector2(bw, btnH), primaryGold: true, dScale: s))
        {
            _config.SeenWelcomeTips = true;
            _config.Save();
        }
    }
}
