using System.Numerics;
using Dalamud.Bindings.ImGui;
using Gearlight.Localization;

namespace Gearlight.Windows;

/// <summary>
/// Lighting &amp; Camera gallery (main screen button next to the background gallery): preset cards with previews drawn
/// from the real preset values — a lit sphere for lighting, a framing silhouette for camera — like the background gallery.
/// </summary>
public sealed partial class ArmoryWindow
{
    private int _lightingTab; // 0 = Lighting, 1 = Camera

    private static readonly (LightingPreset Preset, string Name)[] LightingCards =
    [
        (LightingPreset.ForestHeroic, "Floresta Heroica"),
        (LightingPreset.GoldenRegal, "Ouro Imperial"),
        (LightingPreset.DramaticRim, "Rim Light Dramática"),
        (LightingPreset.NaturalStudio, "Estúdio Natural"),
        (LightingPreset.MoltenFlame, "Brasas & Sombras"),
        (LightingPreset.Custom, "Personalizada"),
    ];

    private static readonly (CameraPreset Preset, string Name)[] CameraCards =
    [
        (CameraPreset.HeroicFullBody, "Corpo Inteiro"),
        (CameraPreset.LowAngleEpic, "Ângulo Épico"),
        (CameraPreset.UpperBody, "Retrato / Busto"),
        (CameraPreset.WeaponShowcase, "Foco na Arma"),
    ];

    private void DrawLightingCameraGallery(float dScale)
    {
        DrawFf80DrawerHeader(Loc.T("ILUMINAÇÃO & CÂMERA"), dScale);
        DrawUnderlineTabs("lightTab", [Loc.T("Iluminação"), Loc.T("Câmera")], ref _lightingTab, dScale);

        ImGui.PushStyleColor(ImGuiCol.ChildBg, ColGlassWell);
        if (ImGui.BeginChild("##LightingGalleryGrid", Vector2.Zero, false))
        {
            if (_lightingTab == 0) DrawLightingCards(dScale);
            else DrawCameraCards(dScale);
        }
        ImGui.EndChild();
        ImGui.PopStyleColor();
    }

    // ---------- lighting ----------

    private void DrawLightingCards(float dScale)
    {
        BeginGrid();
        foreach (var (preset, name) in LightingCards)
        {
            var values = _stageRenderer.GetLightingValues(preset);
            if (DrawGalleryCard($"##light_{preset}", Loc.T(name), _config.Lighting == preset, 16f / 10f,
                    (dl, a, b) => DrawLightingPreview(dl, a, b, values.DirColor, values.DirBrightness, values.DirVertical,
                        values.DirHorizontal, values.AmbColor, values.AmbBrightness), dScale))
            {
                if (preset == LightingPreset.Custom && _config.Lighting != LightingPreset.Custom)
                    CopyLightingPresetToCustom(_config.Lighting);
                _config.Lighting = preset;
                _config.Save();
                _stageRenderer.ApplyLighting();
            }
        }
        EndGrid();

        if (_config.Lighting == LightingPreset.Custom)
        {
            ImGui.Spacing();
            DrawCustomLightingEditor();
        }
    }

    /// <summary>Lit sphere preview: ambient-colored backdrop + sphere shaded toward the key light (rim crescent when back-lit).</summary>
    private static void DrawLightingPreview(ImDrawListPtr dl, Vector2 a, Vector2 b, Vector3 dirCol, float dirBright, short vert, short horiz, Vector3 ambCol, float ambBright)
    {
        var top = ImGui.ColorConvertFloat4ToU32(new Vector4(ambCol * (0.30f * ambBright + 0.05f), 1f));
        var bottom = ImGui.ColorConvertFloat4ToU32(new Vector4(ambCol * (0.10f * ambBright + 0.02f), 1f));
        dl.AddRectFilledMultiColor(a, b, top, top, bottom, bottom);

        var h = horiz * MathF.PI / 180f;
        var v = vert * MathF.PI / 180f;
        var front = MathF.Cos(h);                                     // > 0: light in front of the character
        var light2D = new Vector2(-MathF.Sin(h), -MathF.Sin(v));      // screen-space direction the light comes from
        if (light2D.LengthSquared() > 1e-4f) light2D = Vector2.Normalize(light2D);

        var size = b - a;
        var r = MathF.Min(size.X, size.Y) * 0.30f;
        var c = new Vector2(a.X + size.X * 0.5f, a.Y + size.Y * 0.44f);

        // soft floor shadow, opposite the light
        var shadowC = new Vector2(c.X - light2D.X * r * 0.35f, c.Y + r * 1.02f);
        for (var i = 3; i >= 1; i--)
            dl.AddCircleFilled(shadowC, r * 0.32f * i, ImGui.ColorConvertFloat4ToU32(new Vector4(0f, 0f, 0f, 0.07f)), 24);

        var dark = ambCol * (0.18f + 0.30f * ambBright);
        var lit = Vector3.Min(dirCol * (0.55f + 0.55f * dirBright) + ambCol * 0.18f, Vector3.One);

        if (front >= 0f)
        {
            // concentric layers drifting toward the light = diffuse falloff + highlight
            const int layers = 14;
            for (var i = 0; i < layers; i++)
            {
                var t = i / (float)(layers - 1);
                var lr = r * (1f - t * 0.82f);
                var lc = c + light2D * r * 0.42f * t * (0.6f + 0.4f * front);
                var col = Vector3.Lerp(dark, lit, MathF.Pow(t, 0.8f));
                dl.AddCircleFilled(lc, lr, ImGui.ColorConvertFloat4ToU32(new Vector4(col, 1f)), 40);
            }
        }
        else
        {
            // back-lit: dark body with a bright rim crescent on the light side
            dl.AddCircleFilled(c, r, ImGui.ColorConvertFloat4ToU32(new Vector4(lit, 1f)), 40);
            dl.AddCircleFilled(c - light2D * r * 0.16f, r * 0.97f, ImGui.ColorConvertFloat4ToU32(new Vector4(dark, 1f)), 40);
        }

        dl.AddCircle(c, r, ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0.10f)), 40, 1f);
    }

    // ---------- camera ----------

    private void DrawCameraCards(float dScale)
    {
        var customCamera = _stageRenderer.HasUserCamera;
        if (customCamera)
            ImGui.TextColored(ColTextDim, Loc.T("Câmera ajustada manualmente. Escolha um enquadramento para voltar a um preset."));

        BeginGrid();
        foreach (var (preset, name) in CameraCards)
        {
            if (DrawGalleryCard($"##cam_{preset}", Loc.T(name), !customCamera && _config.CameraPreset == preset, 16f / 10f,
                    (dl, a, b) => DrawCameraPreview(dl, a, b, preset), dScale))
            {
                _stageRenderer.ApplyCameraPreset(preset);
                _config.Save();
            }
        }
        EndGrid();
    }

    /// <summary>Framing silhouette + viewfinder corners for each camera preset.</summary>
    private void DrawCameraPreview(ImDrawListPtr dl, Vector2 a, Vector2 b, CameraPreset preset)
    {
        var size = b - a;
        var bgTop = ImGui.ColorConvertFloat4ToU32(new Vector4(0.10f, 0.12f, 0.17f, 1f));
        var bgBot = ImGui.ColorConvertFloat4ToU32(new Vector4(0.04f, 0.05f, 0.08f, 1f));
        dl.AddRectFilledMultiColor(a, b, bgTop, bgTop, bgBot, bgBot);

        var fig = ImGui.ColorConvertFloat4ToU32(new Vector4(0.86f, 0.88f, 0.93f, 0.92f));
        var gold = ImGui.ColorConvertFloat4ToU32(ColGold);
        var cx = a.X + size.X * 0.5f;

        switch (preset)
        {
            case CameraPreset.HeroicFullBody:
                DrawFigure(dl, new Vector2(cx, b.Y - size.Y * 0.16f), size.Y * 0.66f, fig, 1f);
                break;
            case CameraPreset.LowAngleEpic:
                // low horizon + figure towering from below (wider stance, smaller head)
                dl.AddLine(new Vector2(a.X, b.Y - size.Y * 0.14f), new Vector2(b.X, b.Y - size.Y * 0.14f),
                    ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0.12f)), 1f);
                DrawFigure(dl, new Vector2(cx, b.Y - size.Y * 0.08f), size.Y * 0.86f, fig, 1.35f);
                break;
            case CameraPreset.UpperBody:
                var headR = size.Y * 0.17f;
                var headC = new Vector2(cx, a.Y + size.Y * 0.40f);
                dl.AddCircleFilled(headC, headR, fig, 32);
                dl.AddRectFilled(new Vector2(cx - headR * 2.3f, headC.Y + headR * 1.35f), new Vector2(cx + headR * 2.3f, b.Y + 4f), fig, headR * 1.2f, ImDrawFlags.RoundCornersTop);
                dl.AddRectFilled(new Vector2(cx - headR * 0.45f, headC.Y + headR * 0.8f), new Vector2(cx + headR * 0.45f, headC.Y + headR * 1.5f), fig);
                break;
            case CameraPreset.WeaponShowcase:
                var foot = new Vector2(a.X + size.X * 0.42f, b.Y - size.Y * 0.14f);
                DrawFigure(dl, foot, size.Y * 0.62f, fig, 1f);
                var hand = foot + new Vector2(size.Y * 0.14f, -size.Y * 0.36f);
                dl.AddLine(hand + new Vector2(-size.Y * 0.08f, size.Y * 0.10f), hand + new Vector2(size.Y * 0.30f, -size.Y * 0.34f), gold, 3f);
                dl.AddLine(hand + new Vector2(-size.Y * 0.03f, -size.Y * 0.03f), hand + new Vector2(size.Y * 0.05f, size.Y * 0.05f), gold, 2.5f);
                break;
        }

        // viewfinder corners
        var m = MathF.Round(size.Y * 0.09f);
        var l = MathF.Round(size.Y * 0.12f);
        var vf = ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0.35f));
        foreach (var (corner, dx, dy) in new[] { (a + new Vector2(m, m), 1f, 1f), (new Vector2(b.X - m, a.Y + m), -1f, 1f), (new Vector2(a.X + m, b.Y - m), 1f, -1f), (b - new Vector2(m, m), -1f, -1f) })
        {
            dl.AddLine(corner, corner + new Vector2(l * dx, 0f), vf, 1.2f);
            dl.AddLine(corner, corner + new Vector2(0f, l * dy), vf, 1.2f);
        }
    }

    /// <summary>Simple standing silhouette; <paramref name="spread"/> widens the stance for low-angle shots.</summary>
    private static void DrawFigure(ImDrawListPtr dl, Vector2 foot, float height, uint col, float spread)
    {
        var headR = height * (spread > 1.1f ? 0.075f : 0.09f);
        var headC = foot - new Vector2(0f, height - headR);
        var shoulderY = headC.Y + headR * 1.5f;
        var hipY = foot.Y - height * 0.45f;
        var halfW = height * 0.13f * (spread > 1.1f ? 1.15f : 1f);

        dl.AddCircleFilled(headC, headR, col, 24);
        dl.AddRectFilled(new Vector2(foot.X - halfW, shoulderY), new Vector2(foot.X + halfW, hipY), col, halfW * 0.5f);
        var legW = MathF.Max(2f, height * 0.05f);
        dl.AddLine(new Vector2(foot.X - halfW * 0.45f, hipY), new Vector2(foot.X - halfW * 0.6f * spread, foot.Y), col, legW);
        dl.AddLine(new Vector2(foot.X + halfW * 0.45f, hipY), new Vector2(foot.X + halfW * 0.6f * spread, foot.Y), col, legW);
        var armW = MathF.Max(1.5f, height * 0.04f);
        dl.AddLine(new Vector2(foot.X - halfW, shoulderY + 2f), new Vector2(foot.X - halfW * 1.5f, hipY + height * 0.04f), col, armW);
        dl.AddLine(new Vector2(foot.X + halfW, shoulderY + 2f), new Vector2(foot.X + halfW * 1.5f, hipY + height * 0.04f), col, armW);
    }

    // ---------- main-screen entry point (bottom-left, stacked above the background gallery button) ----------

    private void DrawLightingGalleryCornerButton(ImDrawListPtr dl, Vector2 min, Vector2 max, float cScale, float r)
    {
        var c = new Vector2(min.X + 32f * cScale, max.Y - 30f * cScale - r * 2f - 10f * cScale);
        ImGui.SetCursorScreenPos(c - new Vector2(r));
        var click = ImGui.InvisibleButton("##CornerLighting", new Vector2(r * 2f));
        var hov = ImGui.IsItemHovered();
        var open = _activeDrawer == OverlayDrawer.Lighting;
        if (click) _activeDrawer = open ? OverlayDrawer.None : OverlayDrawer.Lighting;
        if (hov) ImGui.SetTooltip(Loc.T("Iluminação & câmera"));

        dl.AddCircleFilled(c, r, ImGui.ColorConvertFloat4ToU32(new Vector4(0.04f, 0.05f, 0.08f, hov || open ? 0.88f : 0.62f)), 32);
        dl.AddCircle(c, r, ImGui.ColorConvertFloat4ToU32(hov || open ? ColGold : new Vector4(0.92f, 0.94f, 0.98f, 0.65f)), 32, 1.3f * cScale);

        // sun glyph
        var col = ImGui.ColorConvertFloat4ToU32(hov || open ? ColGold : ColIvory);
        dl.AddCircleFilled(c, 3.6f * cScale, col, 16);
        for (var i = 0; i < 8; i++)
        {
            var ang = i * MathF.PI * 0.25f;
            var dir = new Vector2(MathF.Cos(ang), MathF.Sin(ang));
            dl.AddLine(c + dir * 5.8f * cScale, c + dir * 8.6f * cScale, col, 1.5f * cScale);
        }
    }
}
