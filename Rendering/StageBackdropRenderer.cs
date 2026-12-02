using Gearlight.Localization;
using System.Numerics;
using Gearlight.Services;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;

namespace Gearlight.Rendering;

public sealed class StageBackdropRenderer
{
    private struct Particle
    {
        public float X;
        public float Y;
        public float SpeedY;
        public float DriftAmp;
        public float Phase;
        public float Radius;
        public float Alpha;
        public bool IsBokeh;
    }

    private readonly Particle[] _particles = new Particle[54];
    private readonly ITextureProvider _textureProvider;
    private readonly FfFonts _fonts;
    private float _time;

    public StageBackdropRenderer(ITextureProvider textureProvider, FfFonts fonts)
    {
        _textureProvider = textureProvider;
        _fonts = fonts;
        var rng = new Random(1337);
        for (var i = 0; i < _particles.Length; i++)
        {
            var isBokeh = i % 4 == 0;
            _particles[i] = new Particle
            {
                X = (float)rng.NextDouble(),
                Y = (float)rng.NextDouble(),
                SpeedY = (isBokeh ? 0.008f : 0.016f) + (float)rng.NextDouble() * 0.028f,
                DriftAmp = 0.006f + (float)rng.NextDouble() * 0.018f,
                Phase = (float)(rng.NextDouble() * Math.PI * 2.0),
                Radius = isBokeh ? (3.2f + (float)rng.NextDouble() * 4.5f) : (1.1f + (float)rng.NextDouble() * 2.0f),
                Alpha = isBokeh ? (0.14f + (float)rng.NextDouble() * 0.24f) : (0.28f + (float)rng.NextDouble() * 0.55f),
                IsBokeh = isBokeh,
            };
        }
    }

    public void AdvanceTime(float dt)
    {
        _time += Math.Clamp(dt, 0f, 0.05f);
    }

    /// <summary>
    /// Size the text is actually drawn at: the pushed font's native size when the request is within ±15% of it
    /// (1:1 glyphs, no resampling blur), otherwise the requested size.
    /// </summary>
    public static float EffectiveFontSize(float fontSize)
    {
        var native = ImGui.GetFontSize();
        return native > 0.01f && MathF.Abs(fontSize / native - 1f) <= 0.15f ? native : fontSize;
    }

    public static Vector2 CalcScaledTextSize(string text, float fontSize)
    {
        var baseSize = ImGui.GetFontSize();
        var scale = baseSize > 0.01f ? EffectiveFontSize(fontSize) / baseSize : 1f;
        return ImGui.CalcTextSize(text) * scale;
    }

    public static void AddScaledTextShadow(ImDrawListPtr dl, Vector2 pos, float fontSize, uint col, string text, float shadowAlpha = 0.48f)
    {
        var font = ImGui.GetFont();
        var size = EffectiveFontSize(fontSize);
        pos = new Vector2(MathF.Round(pos.X), MathF.Round(pos.Y)); // whole pixels: no half-texel smearing
        var off = MathF.Round(Math.Clamp(size * 0.045f, 1.0f, 1.6f));
        var shadow = ImGui.ColorConvertFloat4ToU32(new Vector4(0f, 0f, 0f, shadowAlpha));
        dl.AddText(font, size, pos + new Vector2(off, off), shadow, text);
        dl.AddText(font, size, pos, col, text);
    }

    /// <summary>Rounded corner radius of the main window; every layer touching the window edges must respect it.</summary>
    public const float WindowCornerRadius = 14f;

    public void DrawOuterAtmosphere(ImDrawListPtr dl, Vector2 min, Vector2 max, StageTheme theme)
    {
        var size = max - min;
        if (size.X < 4f || size.Y < 4f) return;

        var top = ImGui.ColorConvertFloat4ToU32(new Vector4(0.03f, 0.04f, 0.06f, 1.0f));
        var bot = ImGui.ColorConvertFloat4ToU32(new Vector4(0.02f, 0.03f, 0.05f, 1.0f));
        AddGradientRectRoundSafe(dl, min, max, top, top, bot, bot, min, max);
    }

    /// <summary>
    /// AddRectFilledMultiColor that respects the window's rounded corners (ImGui can't round gradients): the rect is
    /// cut along the corner-radius lines; corner cells become quarter-rounds, the rest keep the bilinear gradient.
    /// </summary>
    public static void AddGradientRectRoundSafe(
        ImDrawListPtr dl, Vector2 a, Vector2 b, uint cTL, uint cTR, uint cBR, uint cBL, Vector2 winMin, Vector2 winMax)
    {
        var r = WindowCornerRadius;
        float[] xs = [a.X, winMin.X + r, winMax.X - r, b.X];
        float[] ys = [a.Y, winMin.Y + r, winMax.Y - r, b.Y];
        var xCuts = xs.Where(x => x >= a.X && x <= b.X).Distinct().OrderBy(x => x).ToArray();
        var yCuts = ys.Where(y => y >= a.Y && y <= b.Y).Distinct().OrderBy(y => y).ToArray();

        Vector4 tl = ImGui.ColorConvertU32ToFloat4(cTL), tr = ImGui.ColorConvertU32ToFloat4(cTR);
        Vector4 br = ImGui.ColorConvertU32ToFloat4(cBR), bl = ImGui.ColorConvertU32ToFloat4(cBL);
        uint At(float x, float y)
        {
            var u = (b.X - a.X) > 0.001f ? (x - a.X) / (b.X - a.X) : 0f;
            var v = (b.Y - a.Y) > 0.001f ? (y - a.Y) / (b.Y - a.Y) : 0f;
            var top = Vector4.Lerp(tl, tr, u);
            var bottom = Vector4.Lerp(bl, br, u);
            return ImGui.ColorConvertFloat4ToU32(Vector4.Lerp(top, bottom, v));
        }

        for (var yi = 0; yi < yCuts.Length - 1; yi++)
        {
            for (var xi = 0; xi < xCuts.Length - 1; xi++)
            {
                float x0 = xCuts[xi], x1 = xCuts[xi + 1], y0 = yCuts[yi], y1 = yCuts[yi + 1];
                if (x1 - x0 < 0.01f || y1 - y0 < 0.01f) continue;
                var left = x1 <= winMin.X + r + 0.01f;
                var right = x0 >= winMax.X - r - 0.01f;
                var top = y1 <= winMin.Y + r + 0.01f;
                var bottom = y0 >= winMax.Y - r - 0.01f;
                if ((left || right) && (top || bottom))
                {
                    // Corner cell: solid quarter-round matching the window's own corner curve (gradient is
                    // imperceptible over a radius-sized cell), so the shading continues right into the corner.
                    var corner = (top, left) switch
                    {
                        (true, true) => ImDrawFlags.RoundCornersTopLeft,
                        (true, false) => ImDrawFlags.RoundCornersTopRight,
                        (false, true) => ImDrawFlags.RoundCornersBottomLeft,
                        _ => ImDrawFlags.RoundCornersBottomRight,
                    };
                    dl.AddRectFilled(new Vector2(x0, y0), new Vector2(x1, y1), At((x0 + x1) * 0.5f, (y0 + y1) * 0.5f), r, corner);
                    continue;
                }
                dl.AddRectFilledMultiColor(new Vector2(x0, y0), new Vector2(x1, y1), At(x0, y0), At(x1, y0), At(x1, y1), At(x0, y1));
            }
        }
    }

    public void DrawForegroundAtmosphere(ImDrawListPtr dl, Vector2 min, Vector2 max, Configuration config)
    {
        var size = max - min;
        if (size.X < 4f || size.Y < 4f) return;

        dl.PushClipRect(min, max, true);

        // Soft edge scrims (top, bottom, subtle side framing) so crisp FF 8.0 borderless text always pops cleanly!
        var topScrim = ImGui.ColorConvertFloat4ToU32(new Vector4(0.02f, 0.03f, 0.05f, 0.64f));
        var botScrim = ImGui.ColorConvertFloat4ToU32(new Vector4(0.02f, 0.03f, 0.05f, 0.78f));
        var sideScrim = ImGui.ColorConvertFloat4ToU32(new Vector4(0.02f, 0.03f, 0.05f, 0.42f));
        var clear = ImGui.ColorConvertFloat4ToU32(new Vector4(0.02f, 0.03f, 0.05f, 0.0f));

        AddGradientRectRoundSafe(dl, min, new Vector2(max.X, min.Y + size.Y * 0.19f), topScrim, topScrim, clear, clear, min, max);
        AddGradientRectRoundSafe(dl, new Vector2(min.X, max.Y - size.Y * 0.25f), max, clear, clear, botScrim, botScrim, min, max);
        AddGradientRectRoundSafe(dl, min, new Vector2(min.X + size.X * 0.20f, max.Y), sideScrim, clear, clear, sideScrim, min, max);
        AddGradientRectRoundSafe(dl, new Vector2(max.X - size.X * 0.20f, min.Y), max, clear, sideScrim, sideScrim, clear, min, max);

        if (config.AnimateParticles)
        {
            DrawStardustAndBokeh(dl, min, max, config.Theme);
        }

        // Crisp 1px burnished-gold outer window hairline
        dl.AddRect(min + new Vector2(0.5f, 0.5f), max - new Vector2(0.5f, 0.5f),
            ImGui.ColorConvertFloat4ToU32(new Vector4(0.84f, 0.70f, 0.38f, 0.42f)), WindowCornerRadius, ImDrawFlags.RoundCornersAll, 1.0f);

        dl.PopClipRect();
    }

    /// <summary>
    /// Top-Left grand FF 8.0 burnished-gold title ("GEARLIGHT") + sweeping tapered gold underline!
    /// </summary>
    public void DrawFf80TopLeftTitle(ImDrawListPtr dl, Vector2 topLeft, float stageWidth)
    {
        var goldBright = new Vector4(0.94f, 0.78f, 0.34f, 0.98f);
        var goldMuted = new Vector4(0.84f, 0.66f, 0.26f, 0.50f);

        // Exact 1:1 native Jupiter45 (zero scaling blur, silky Square Enix serif!)
        const float titleFontSize = 45f;
        const string title = "GEARLIGHT";
        using (_fonts.JupiterTitle.Push())
        {
            AddScaledTextShadow(dl, topLeft, titleFontSize, ImGui.ColorConvertFloat4ToU32(goldBright), title, 0.52f);
        }

        // Sweeping tapered gold horizontal rule directly under the grand title (exact 8.0 proportions!)
        var lineY = topLeft.Y + titleFontSize + 1f;
        var lineStart = topLeft.X - 6f;
        var lineMid = lineStart + MathF.Min(440f, stageWidth * 0.35f);
        var lineEnd = lineStart + MathF.Min(660f, stageWidth * 0.52f);

        dl.AddLine(new Vector2(lineStart, lineY), new Vector2(lineMid, lineY),
            ImGui.ColorConvertFloat4ToU32(new Vector4(goldBright.X, goldBright.Y, goldBright.Z, 0.85f)), 1.4f);
        dl.AddLine(new Vector2(lineMid, lineY), new Vector2(lineEnd, lineY),
            ImGui.ColorConvertFloat4ToU32(new Vector4(goldMuted.X, goldMuted.Y, goldMuted.Z, 0.12f)), 1.0f);
    }

    /// <summary>Screen rect of the «title» line drawn by the last DrawFf80TopRightHero call (for click handling).</summary>
    public (Vector2 Min, Vector2 Max)? LastTitleRect { get; private set; }

    /// <summary>Screen rect of the «FC tag» from the last DrawFf80TopRightHero call (hover → full FC name).</summary>
    public (Vector2 Min, Vector2 Max)? LastFcTagRect { get; private set; }

    /// <summary>
    /// Top-right borderless identity block: «title», name «FC», job, and "ILV · BIS │ LV" row.
    /// </summary>

    public void DrawFf80TopRightHero(
        ImDrawListPtr dl,
        Vector2 topRight,
        string characterName,
        uint jobIconId,
        string jobName,
        int jobLevel,
        JobRoleCategory role,
        float uiScale = 1f,
        string? title = null,
        string? fcTag = null,
        Vector4? titleColor = null,
        string? titlePlaceholder = null,
        int itemLevel = 0,
        string? bisText = null,
        bool bisComplete = false,
        bool itemLevelHovered = false,
        float avoidLeftX = float.MinValue,
        float avoidBottomY = 0f)
    {
        LastTitleRect = null;
        LastFcTagRect = null;
        var gold = new Vector4(0.95f, 0.80f, 0.42f, 0.96f);
        var goldSoft = new Vector4(0.96f, 0.85f, 0.54f, 0.92f);
        var ivory = new Vector4(0.98f, 0.98f, 0.96f, 0.98f);
        var roleCol = GameDataService.GetRoleColor(role);

        var heroY = topRight.Y;
        var rightX = topRight.X;
        LastHudRightX = rightX;

        // The HP/MP bars sit at the top centre. A long name + FC tag (or a long title) on a narrow window would run
        // into them: measure the block first and, if it doesn't fit beside them, start it just below the bars.
        if (avoidBottomY > heroY)
        {
            var need = 0f;
            var tStr = !string.IsNullOrWhiteSpace(title) ? title : titlePlaceholder;
            if (!string.IsNullOrWhiteSpace(tStr))
            {
                var tSz = MathF.Round(13.5f * uiScale);
                using (_fonts.PickAxis(tSz).Push()) need = CalcScaledTextSize($"«{tStr}»", tSz).X;
            }
            var nSz = MathF.Round(21f * uiScale);
            float rowW;
            using (_fonts.PickMiedinger(nSz).Push()) rowW = CalcScaledTextSize(characterName.ToUpperInvariant(), nSz).X;
            if (!string.IsNullOrWhiteSpace(fcTag))
            {
                var fSz = MathF.Round(13f * uiScale);
                using (_fonts.PickAxis(fSz).Push()) rowW += CalcScaledTextSize($"«{fcTag}»", fSz).X + 8f * uiScale;
            }
            need = MathF.Max(need, rowW);
            if (rightX - need < avoidLeftX) heroY = MathF.Round(avoidBottomY + 6f * uiScale);
        }

        var titleW = 0f;
        var hasTitle = !string.IsNullOrWhiteSpace(title);
        if (hasTitle || !string.IsNullOrWhiteSpace(titlePlaceholder))
        {
            var titleStr = $"\u00AB{(hasTitle ? title : titlePlaceholder)}\u00BB";
            var titleSz = MathF.Round(13.5f * uiScale);
            using (_fonts.PickAxis(titleSz).Push())
            {
                var tDim = CalcScaledTextSize(titleStr, titleSz);
                titleW = hasTitle ? tDim.X : 0f;
                var tPos = new Vector2(rightX - tDim.X, heroY);
                var col = hasTitle ? (titleColor ?? goldSoft) : goldSoft with { W = 0.35f };
                AddScaledTextShadow(dl, tPos, titleSz, ImGui.ColorConvertFloat4ToU32(col), titleStr, 0.48f);
                LastTitleRect = (tPos, tPos + tDim);
                heroY += tDim.Y + 2f * uiScale;
            }
        }

        var nameUpper = characterName.ToUpperInvariant();
        var jobUpper = jobName.ToUpperInvariant();
        var lvStr = $"LV {jobLevel}";

        var nameSz = MathF.Round(21f * uiScale);
        var jobSz = MathF.Round(15.5f * uiScale);
        var lvSz = MathF.Round(15.5f * uiScale);

        Vector2 nameDim;
        using (_fonts.PickMiedinger(nameSz).Push())
        {
            nameDim = CalcScaledTextSize(nameUpper, nameSz);
            AddScaledTextShadow(dl, new Vector2(rightX - nameDim.X, heroY), nameSz,
                ImGui.ColorConvertFloat4ToU32(ivory), nameUpper, 0.50f);
        }

        var fcTotalW = 0f;
        if (!string.IsNullOrWhiteSpace(fcTag))
        {
            var fcStr = $"\u00AB{fcTag}\u00BB";
            var fcSz = MathF.Round(13f * uiScale);
            using (_fonts.PickAxis(fcSz).Push())
            {
                var fcDim = CalcScaledTextSize(fcStr, fcSz);
                fcTotalW = fcDim.X + 8f * uiScale;
                var fcPos = new Vector2(rightX - nameDim.X - fcTotalW, heroY + (nameDim.Y - fcDim.Y) * 0.55f);
                AddScaledTextShadow(dl, fcPos, fcSz, ImGui.ColorConvertFloat4ToU32(new Vector4(0.78f, 0.86f, 0.96f, 0.88f)), fcStr, 0.46f);
                LastFcTagRect = (fcPos, fcPos + fcDim);
            }
        }

        // Crisp horizontal white-gold hairline rule + glowing diamond
        var ruleY = heroY + nameDim.Y + 5f * uiScale;
        var ruleLen = MathF.Max(180f * uiScale, MathF.Max(nameDim.X + fcTotalW, titleW) + 28f * uiScale);
        dl.AddLine(new Vector2(rightX - ruleLen, ruleY), new Vector2(rightX - ruleLen * 0.45f, ruleY),
            ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0.14f)), 1.0f);
        dl.AddLine(new Vector2(rightX - ruleLen * 0.45f, ruleY), new Vector2(rightX - 4f * uiScale, ruleY),
            ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 0.96f, 0.84f, 0.80f)), 1.2f * uiScale);
        DrawDiamondFilled(dl, new Vector2(rightX - 2f * uiScale, ruleY), 3.0f * uiScale, ImGui.ColorConvertFloat4ToU32(gold));

        var row2Y = ruleY + 7f * uiScale;
        using (_fonts.PickMiedinger(jobSz).Push())
        {
            var jobDim = CalcScaledTextSize(jobUpper, jobSz);
            var lvDim = CalcScaledTextSize(lvStr, lvSz);

            AddScaledTextShadow(dl, new Vector2(rightX - jobDim.X, row2Y), jobSz,
                ImGui.ColorConvertFloat4ToU32(ivory), jobUpper, 0.48f);

            var iconSz = MathF.Round(20f * uiScale);
            var tex = _textureProvider.TryGetIcon(jobIconId, false, true);
            var jobRowLeft = rightX - jobDim.X;
            if (tex != null)
            {
                var iMin = new Vector2(rightX - jobDim.X - iconSz - 6f * uiScale, row2Y + (jobDim.Y - iconSz) * 0.5f);
                dl.AddImage(tex.Handle, iMin, iMin + new Vector2(iconSz, iconSz));
                jobRowLeft = iMin.X;
            }
            LastJobRow = (jobRowLeft, row2Y, jobDim.Y);

            var row3Y = row2Y + jobDim.Y + 4f * uiScale;
            AddScaledTextShadow(dl, new Vector2(rightX - lvDim.X, row3Y), lvSz,
                ImGui.ColorConvertFloat4ToU32(new Vector4(0.92f, 0.93f, 0.96f, 0.92f)), lvStr, 0.48f);
            DrawDiamondFilled(dl, new Vector2(rightX - lvDim.X - 10f * uiScale, row3Y + lvDim.Y * 0.5f), 2.8f * uiScale,
                ImGui.ColorConvertFloat4ToU32(roleCol));

            // Item level (+ BiS once at max level) on the same row, left of "LV": "ILV 730 · BIS 3/11 │ LV 100"
            LastItemLevelRect = null;
            if (itemLevel > 0)
            {
                var x = rightX - lvDim.X - 22f * uiScale;
                var sepCol = ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 0.96f, 0.84f, 0.38f));
                dl.AddLine(new Vector2(x, row3Y + 3f * uiScale), new Vector2(x, row3Y + lvDim.Y - 3f * uiScale), sepCol, 1f);
                x -= 10f * uiScale;
                var right = x;

                if (!string.IsNullOrEmpty(bisText))
                {
                    var bisDim = CalcScaledTextSize(bisText, lvSz);
                    x -= bisDim.X;
                    AddScaledTextShadow(dl, new Vector2(x, row3Y), lvSz,
                        ImGui.ColorConvertFloat4ToU32(bisComplete ? gold : new Vector4(0.84f, 0.87f, 0.93f, 0.86f)), bisText, 0.48f);
                    x -= 14f * uiScale;
                    DrawDiamondFilled(dl, new Vector2(x + 7f * uiScale, row3Y + lvDim.Y * 0.5f), 2.2f * uiScale, sepCol);
                }

                var ilvStr = $"ILV {itemLevel}";
                var ilvDim = CalcScaledTextSize(ilvStr, lvSz);
                x -= ilvDim.X;
                AddScaledTextShadow(dl, new Vector2(x, row3Y), lvSz,
                    ImGui.ColorConvertFloat4ToU32(itemLevelHovered ? ivory : gold), ilvStr, 0.48f);
                LastItemLevelRect = (new Vector2(x - 4f * uiScale, row3Y - 2f * uiScale), new Vector2(right, row3Y + lvDim.Y + 2f * uiScale));
            }

        }
    }

    /// <summary>
    /// Live vitals centred at the top of the stage, in the HUD's frosted-glass style: for each resource a diamond bullet +
    /// label, the value on the right, and a glass track with a gold hairline holding a gradient fill with a gloss line,
    /// a soft glow and a white diamond at the current value. A small gold ornament sits between HP and MP.
    /// Colours follow the game (HP green, MP pink, CP purple, GP blue).
    /// </summary>
    /// <summary>Vertical centre of the HP/MP bars from the last draw (the hide button sits on that line).</summary>
    public float LastVitalsBarMidY { get; private set; }

    public void DrawVitalsCentered(ImDrawListPtr dl, float centerX, float y, (uint Hp, uint MaxHp, uint Res, uint MaxRes, string ResLabel) v, float uiScale)
    {
        if (v.MaxHp == 0) return;
        var textSz = MathF.Round(15.5f * uiScale); // same size as the HUD's "ILV · LV" row, so the numbers match
        var barW = MathF.Round(160f * uiScale);
        var barH = MathF.Max(5f, MathF.Round(6f * uiScale));
        var gap = MathF.Round(44f * uiScale);
        var gold = new Vector4(0.95f, 0.80f, 0.42f, 1f);
        var resCol = v.ResLabel switch
        {
            "CP" => new Vector4(0.72f, 0.55f, 0.95f, 1f),
            "GP" => new Vector4(0.42f, 0.70f, 1.00f, 1f),
            _ => new Vector4(0.96f, 0.50f, 0.78f, 1f),
        };
        // HP colour follows how hurt you are: green above 50%, easing to amber down to 25%, red below (pulsing).
        var hpFrac = Math.Clamp(v.Hp / (float)v.MaxHp, 0f, 1f);
        var green = new Vector4(0.58f, 0.88f, 0.38f, 1f);
        var amber = new Vector4(1.00f, 0.72f, 0.28f, 1f);
        var red = new Vector4(1.00f, 0.32f, 0.30f, 1f);
        var hpCol = hpFrac >= 0.5f ? green
            : hpFrac >= 0.25f ? Vector4.Lerp(amber, green, (hpFrac - 0.25f) / 0.25f)
            : red;
        var hpCritical = hpFrac < 0.25f;
        var items = new List<(string Label, uint Cur, uint Max, Vector4 Col)> { ("HP", v.Hp, v.MaxHp, hpCol) };
        if (v.MaxRes > 0) items.Add((v.ResLabel, v.Res, v.MaxRes, resCol));
        var pulse = hpCritical ? 0.5f + 0.5f * MathF.Sin((float)ImGui.GetTime() * 5f) : 0f;

        var total = items.Count * barW + (items.Count - 1) * gap;
        var x = MathF.Round(centerX - total * 0.5f);
        float barY = 0f;
        using (_fonts.PickMiedinger(textSz).Push())
        {
            for (var idx = 0; idx < items.Count; idx++)
            {
                var (label, cur, max, col) = items[idx];
                var num = cur.ToString("N0");
                var numDim = CalcScaledTextSize(num, textSz);
                var labDim = CalcScaledTextSize(label, textSz);
                var mid = y + numDim.Y * 0.5f;

                // label with a diamond bullet, value on the right
                DrawDiamondFilled(dl, new Vector2(x + 3.5f * uiScale, mid), 3f * uiScale, ImGui.ColorConvertFloat4ToU32(col));
                AddScaledTextShadow(dl, new Vector2(x + 11f * uiScale, y), textSz, ImGui.ColorConvertFloat4ToU32(col), label, 0.6f);
                var numCol = idx == 0 && hpCritical ? new Vector4(1f, 0.62f, 0.58f, 1f) : new Vector4(0.97f, 0.97f, 0.95f, 0.95f);
                AddScaledTextShadow(dl, new Vector2(x + barW - numDim.X, y), textSz, ImGui.ColorConvertFloat4ToU32(numCol), num, 0.6f);

                // glass track with a gold hairline
                barY = MathF.Round(y + numDim.Y + 4f * uiScale);
                LastVitalsBarMidY = barY + barH * 0.5f;
                var tMin = new Vector2(x, barY);
                var tMax = new Vector2(x + barW, barY + barH);
                var r = barH * 0.5f;
                dl.AddRectFilled(tMin - new Vector2(1f), tMax + new Vector2(1f), ImGui.ColorConvertFloat4ToU32(new Vector4(0.02f, 0.03f, 0.05f, 0.62f)), r + 1f);

                var frac = max > 0 ? Math.Clamp(cur / (float)max, 0f, 1f) : 0f;
                if (frac > 0f)
                {
                    var fMax = new Vector2(x + MathF.Max(barH, barW * frac), barY + barH);
                    var glowA = idx == 0 && hpCritical ? 0.08f + 0.10f * pulse : 0.07f; // critical HP: pulsing glow
                    for (var g = 3; g >= 1; g--) // soft glow
                        dl.AddRectFilled(tMin - new Vector2(g * 1.5f * uiScale), fMax + new Vector2(g * 1.5f * uiScale),
                            ImGui.ColorConvertFloat4ToU32(col with { W = glowA }), r + g * 1.5f * uiScale);
                    var dark = ImGui.ColorConvertFloat4ToU32(new Vector4(col.X * 0.55f, col.Y * 0.55f, col.Z * 0.55f, 1f));
                    var bright = ImGui.ColorConvertFloat4ToU32(col);
                    dl.PushClipRect(tMin, fMax, true);
                    dl.AddRectFilledMultiColor(tMin, fMax, dark, bright, bright, dark);
                    dl.PopClipRect();
                    // gloss line along the top
                    dl.AddLine(new Vector2(x + r, barY + 1f), new Vector2(fMax.X - r, barY + 1f),
                        ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0.38f)), 1f);
                    // white diamond at the current value
                    DrawDiamondFilled(dl, new Vector2(fMax.X, barY + barH * 0.5f), barH * 0.85f, ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, 0.95f)));
                }
                dl.AddRect(tMin - new Vector2(1f), tMax + new Vector2(1f), ImGui.ColorConvertFloat4ToU32(gold with { W = 0.42f }), r + 1f, ImDrawFlags.None, 1f);

                // gold ornament between the bars
                if (idx < items.Count - 1)
                {
                    var oc = new Vector2(x + barW + gap * 0.5f, barY + barH * 0.5f);
                    var line = ImGui.ColorConvertFloat4ToU32(gold with { W = 0.55f });
                    dl.AddLine(oc - new Vector2(gap * 0.32f, 0f), oc - new Vector2(6f * uiScale, 0f), line, 1f);
                    dl.AddLine(oc + new Vector2(6f * uiScale, 0f), oc + new Vector2(gap * 0.32f, 0f), line, 1f);
                    DrawDiamondFilled(dl, oc, 3.6f * uiScale, ImGui.ColorConvertFloat4ToU32(gold));
                }
                x += barW + gap;
            }
        }
    }


    /// <summary>Screen rect of the "ILV … · BIS …" segment from the last DrawFf80TopRightHero call (click → BiS).</summary>
    public (Vector2 Min, Vector2 Max)? LastItemLevelRect { get; private set; }

    /// <summary>Right edge every identity HUD line is aligned to (last draw).</summary>
    public float LastHudRightX { get; private set; }

    /// <summary>Left edge (job icon), top and height of the job row from the last DrawFf80TopRightHero call.</summary>
    public (float LeftX, float Y, float Height) LastJobRow { get; private set; }

    /// <summary>
    /// Sweeping FF 8.0 golden EXPERIENCE bar along the bottom for jobs still leveling (with Rested XP shimmer & >>>> chevrons!).
    /// </summary>
    public void DrawFf80BottomExpTrack(
        ImDrawListPtr dl,
        float leftX,
        float rightX,
        float barY,
        JobExpInfo exp,
        float uiScale = 1f)
    {
        var ivory = new Vector4(0.97f, 0.97f, 0.95f, 0.95f);
        var goldLeft = new Vector4(0.86f, 0.50f, 0.10f, 0.98f);
        var goldRight = new Vector4(0.98f, 0.78f, 0.24f, 0.98f);
        var restedCol = new Vector4(0.32f, 0.72f, 0.98f, 0.42f);

        // Left track label ("EXP LV 90 >>") in nearest native Miedinger font
        var label = $"EXP LV {exp.Level}";
        var lblSz = MathF.Round(14.5f * uiScale);
        Vector2 lblDim;
        using (_fonts.PickMiedinger(lblSz).Push())
        {
            lblDim = CalcScaledTextSize(label, lblSz);
            AddScaledTextShadow(dl, new Vector2(leftX, barY - lblDim.Y * 0.5f + 5f * uiScale), lblSz,
                ImGui.ColorConvertFloat4ToU32(ivory), label, 0.48f);
        }

        var trackLeft = leftX + MathF.Max(130f * uiScale, lblDim.X + 26f * uiScale);
        var trackRight = rightX - 38f * uiScale;
        var trackW = trackRight - trackLeft;
        if (trackW < 160f || exp.ExpToNext <= 0) return;

        var chX = leftX + lblDim.X + 8f * uiScale;
        var chY = barY + 5f * uiScale;
        for (var k = 0; k < 2; k++)
        {
            var x = chX + k * (5.5f * uiScale);
            dl.AddLine(new Vector2(x - 2.2f * uiScale, chY - 3.8f * uiScale), new Vector2(x + 2.2f * uiScale, chY), ImGui.ColorConvertFloat4ToU32(goldRight), 1.4f * uiScale);
            dl.AddLine(new Vector2(x + 2.2f * uiScale, chY), new Vector2(x - 2.2f * uiScale, chY + 3.8f * uiScale), ImGui.ColorConvertFloat4ToU32(goldRight), 1.4f * uiScale);
        }

        var pct = Math.Clamp(exp.CurrentExp / (float)exp.ExpToNext, 0f, 1f);
        var remaining = Math.Max(0, exp.ExpToNext - exp.CurrentExp);

        // Crisp EXP readout right above the golden track in nearest native Axis font
        var readSz = MathF.Round(15f * uiScale);
        var leftReadout = $"{exp.CurrentExp:N0} / {exp.ExpToNext:N0} EXP   ({pct * 100f:F1}%)";
        var rightReadout = Loc.T("Faltam {0:N0} EXP para Lv.{1}", remaining, exp.Level + 1);
        using (_fonts.PickAxis(readSz).Push())
        {
            AddScaledTextShadow(dl, new Vector2(trackLeft, barY - readSz - 6f * uiScale), readSz,
                ImGui.ColorConvertFloat4ToU32(ivory), leftReadout, 0.48f);
            var rDim = CalcScaledTextSize(rightReadout, readSz);
            if (trackLeft + CalcScaledTextSize(leftReadout, readSz).X + rDim.X + 24f < trackRight)
            {
                AddScaledTextShadow(dl, new Vector2(trackRight - rDim.X, barY - readSz - 6f * uiScale), readSz,
                    ImGui.ColorConvertFloat4ToU32(new Vector4(0.95f, 0.84f, 0.52f, 0.92f)), rightReadout, 0.48f);
            }
        }

        // Main sweeping golden horizontal bar
        var barH = MathF.Round(10f * uiScale);
        dl.AddRectFilled(
            new Vector2(trackLeft, barY),
            new Vector2(trackRight, barY + barH),
            ImGui.ColorConvertFloat4ToU32(new Vector4(0.10f, 0.12f, 0.16f, 0.74f)), 2f);
        dl.AddRect(
            new Vector2(trackLeft, barY),
            new Vector2(trackRight, barY + barH),
            ImGui.ColorConvertFloat4ToU32(new Vector4(0.94f, 0.90f, 0.78f, 0.32f)), 2f);

        // Subtle blue-cyan Rested XP bonus preview beyond current XP (authentic FFXIV touch!)
        if (exp.RestedExp > 0)
        {
            var restedPct = Math.Clamp((exp.CurrentExp + exp.RestedExp) / (float)exp.ExpToNext, pct, 1f);
            if (restedPct > pct + 0.004f)
            {
                dl.AddRectFilled(
                    new Vector2(trackLeft + trackW * pct, barY + 1f),
                    new Vector2(trackLeft + trackW * restedPct, barY + barH - 1f),
                    ImGui.ColorConvertFloat4ToU32(restedCol), 1f);
            }
        }

        if (pct > 0.005f)
        {
            var fillEnd = trackLeft + trackW * pct;
            var cL = ImGui.ColorConvertFloat4ToU32(goldLeft);
            var cR = ImGui.ColorConvertFloat4ToU32(goldRight);
            dl.AddRectFilledMultiColor(new Vector2(trackLeft, barY), new Vector2(fillEnd, barY + barH), cL, cR, cR, cL);
            dl.AddLine(new Vector2(fillEnd - 2f * uiScale, barY), new Vector2(fillEnd + 2f * uiScale, barY + barH),
                ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 0.98f, 0.85f, 0.95f)), 2.2f * uiScale);
        }

        // 5 glowing chevron arrows >>>> at the right end of the track
        for (var i = 0; i < 5; i++)
        {
            var cx = trackRight + 8f * uiScale + i * (5.6f * uiScale);
            var cy = barY + barH * 0.5f;
            var alpha = 0.22f + i * 0.17f;
            var col = ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 0.96f, 0.86f, alpha));
            dl.AddLine(new Vector2(cx - 2.6f * uiScale, cy - 4.4f * uiScale), new Vector2(cx + 2.2f * uiScale, cy), col, 1.3f * uiScale);
            dl.AddLine(new Vector2(cx + 2.2f * uiScale, cy), new Vector2(cx - 2.6f * uiScale, cy + 4.4f * uiScale), col, 1.3f * uiScale);
        }
    }

    private static int CountBisRange(GearsetBisSummary summary, int[] slotIndices, out int total)
    {
        int matched = 0;
        total = 0;
        foreach (var idx in slotIndices)
        {
            if (!summary.BySlot.TryGetValue(idx, out var comp)) continue;
            total++;
            if (comp.Status is BisMatchStatus.ItemAndMeldsBis or BisMatchStatus.ItemBisMeldsDiffer)
                matched++;
        }
        return matched;
    }

    public static void DrawDiamondFilled(ImDrawListPtr dl, Vector2 c, float r, uint col)
    {
        // small diamonds (menu bullets, section titles, slot connectors...) as pixel art: sharp instead of smeared
        if (r <= PixelGlyphs.MaxPixelDiamondRadius)
        {
            PixelGlyphs.Diamond(dl, c, r, col);
            return;
        }
        dl.AddQuadFilled(
            new Vector2(c.X, c.Y - r),
            new Vector2(c.X + r, c.Y),
            new Vector2(c.X, c.Y + r),
            new Vector2(c.X - r, c.Y),
            col);
    }

    private void DrawStardustAndBokeh(ImDrawListPtr dl, Vector2 min, Vector2 max, StageTheme theme)
    {
        var size = max - min;
        var colBase = theme switch
        {
            StageTheme.VoidAbyss => new Vector4(0.84f, 0.52f, 1.00f, 1f),
            StageTheme.IshgardFrost => new Vector4(0.84f, 0.94f, 1.00f, 1f),
            StageTheme.InfernoEmber => new Vector4(1.00f, 0.66f, 0.28f, 1f),
            _ => new Vector4(1.00f, 0.96f, 0.84f, 1f),
        };

        var fallDown = theme == StageTheme.IshgardFrost;

        for (var i = 0; i < _particles.Length; i++)
        {
            var p = _particles[i];
            var yNorm = fallDown
                ? (p.Y + _time * p.SpeedY) % 1.0f
                : 1.0f - ((p.Y + _time * p.SpeedY) % 1.0f);

            var xNorm = p.X + MathF.Sin(_time * 0.75f + p.Phase) * p.DriftAmp;
            var pos = new Vector2(min.X + xNorm * size.X, min.Y + yNorm * size.Y);

            var edgeFade = MathF.Sin(yNorm * MathF.PI);
            var twinkle = 0.75f + 0.25f * MathF.Sin(_time * 2.2f + p.Phase);
            var alpha = p.Alpha * edgeFade * twinkle;
            if (alpha <= 0.02f) continue;

            if (p.IsBokeh)
            {
                dl.AddCircleFilled(pos, p.Radius * 1.9f,
                    ImGui.ColorConvertFloat4ToU32(new Vector4(colBase.X, colBase.Y, colBase.Z, alpha * 0.14f)), 16);
                dl.AddCircleFilled(pos, p.Radius,
                    ImGui.ColorConvertFloat4ToU32(new Vector4(colBase.X, colBase.Y, colBase.Z, alpha * 0.32f)), 16);
            }
            else
            {
                dl.AddCircleFilled(pos, p.Radius * 2.1f,
                    ImGui.ColorConvertFloat4ToU32(new Vector4(colBase.X, colBase.Y, colBase.Z, alpha * 0.18f)), 10);
                dl.AddCircleFilled(pos, p.Radius,
                    ImGui.ColorConvertFloat4ToU32(new Vector4(colBase.X, colBase.Y, colBase.Z, alpha * 0.82f)), 10);
            }
        }
    }
}
