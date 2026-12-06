using System.Numerics;
using Dalamud.Bindings.ImGui;
using Gearlight.Localization;
using Gearlight.Rendering;

namespace Gearlight.Windows;

/// <summary>
/// Guided tour: shown once to everyone (new installs, and existing users when <see cref="TourVersion"/> goes up),
/// replayable from Studio 3D → Settings. Each step dims the window except the real element it talks about (anchors
/// recorded while that element is drawn this frame, <see cref="_tourAnchors"/>) and shows a card beside it with
/// Back / Next / Skip. A step whose element isn't on screen just shows its card centred.
/// </summary>
public sealed partial class ArmoryWindow
{
    /// <summary>Bump when the tour gets new steps worth showing again to people who saw the old one.</summary>
    private const int TourVersion = 2;

    private int _tourStep = -1;                 // -1 = not running
    private double _tourAutoStartAt = -1;       // first-run delay so the layout (anchors) exists before it starts
    private readonly Dictionary<string, (Vector2 Min, Vector2 Max)> _tourAnchors = new();
    private (Vector2 Min, Vector2 Max)? _tourSpot; // animated spotlight rect
    private float _tourCardH = 200f;

    /// <summary>
    /// Steps of the running tour: all of them on a first run / replay; only the "what's new" ones (Since &gt; the version
    /// seen, plus the News intro and the closing card) for someone who already saw an older tour.
    /// </summary>
    private (string? Anchor, string Title, string Body)[] _tourActive = [];

    private enum TourShow { Full, NewsOnly, Both }

    private static readonly (string? Anchor, string Title, string Body, int Since, TourShow Show)[] AllTourSteps =
    [
        (null, "NOVIDADES DA GEARLIGHT",
            "Desde a última vez que você viu o tour, a Gearlight ganhou algumas coisas. Uma olhada rápida:", 2, TourShow.NewsOnly),
        (null, "BEM-VINDO À GEARLIGHT",
            "Sua personagem em 3D, com o equipamento em volta. Este tour rápido mostra onde fica cada coisa. Dá para pular a qualquer momento.", 1, TourShow.Full),
        ("stage", "PALCO 3D",
            "Arraste para girar a câmera, arraste com o botão direito para mover e use a roda do mouse para zoom. Duplo clique volta a câmera ao normal.", 1, TourShow.Full),
        ("slot", "SEUS EQUIPAMENTOS",
            "Clique numa peça para trocá-la por outra da bolsa ou do Armoury, vendo a diferença de atributos. Clique direito: tingir, experimentar, matérias e reparo. Os losangos são as matérias; a barrinha, a durabilidade. Uma peça brilhando tem matéria pronta para extrair, e com pouca durabilidade aparece o aviso REPARO no topo.", 1, TourShow.Full),
        ("nav", "MENU",
            "Jobs (prévia e troca de job), Classes (todos os níveis), Glamour (placas), Try On (provador), Cleanup (arrumar o Armoury), Repair (reparo, extração e meld de matérias), Status e Profile. Com a lista de Jobs aberta, a roda do mouse rola este menu.", 1, TourShow.Full),
        ("hud", "SEU PERSONAGEM",
            "Nome, job, nível e item level. Clique no ILV para ver o BiS do job. Quando houver uma peça melhor na bolsa, aparece o aviso BETTER GEAR: um clique equipa.", 1, TourShow.Full),
        ("strip", "POSE E FOTO",
            "Escolha poses, emotes e expressões, pause num quadro, defina para onde a personagem olha, salve câmeras e tire FOTO em alta resolução, sem a interface.", 1, TourShow.Full),
        ("corners", "LUZ, FUNDO E PARTÍCULAS",
            "Estes botões abrem as galerias de iluminação e de fundos; as partículas ficam na de fundos. Cada job lembra a sua escolha.", 1, TourShow.Full),
        ("tryon", "PROVADOR E EXAMINE",
            "No Try On, vista qualquer peça do jogo, com tinturas, e salve looks. Ao examinar alguém no jogo, a pessoa aparece aqui: dá para levar o glamour dela para o provador ou copiar como texto.", 1, TourShow.Full),
        ("slot", "TINGIR",
            "Clique direito numa peça → Tingir. Passe o mouse nas cores para ver no palco; um clique deixa a cor pendente, e dá para pintar várias peças. A barra no topo aplica tudo pela janela de tintura do jogo (você confirma cada peça) ou desfaz. O cantinho dourado marca as tintas que você tem.", 2, TourShow.NewsOnly),
        (null, "VITRINE (BETA)",
            "Compartilhe a cena de cada job (pose, câmera, luz, fundo e partículas): quem também usa a Gearlight e examinar você vê a sua vitrine. Vem desligada; ative em Studio 3D → Configurações.", 2, TourShow.Both),
        (null, "JANELAS DO JOGO",
            "Quando uma janela do jogo (inventário, personagem, tintura...) abre por cima da Gearlight, ela fica transparente e deixa os cliques passarem até a janela fechar. Dá para desligar em Studio 3D → Configurações.", 2, TourShow.Both),
        (null, "PRONTO!",
            "Ctrl+Z desfaz mudanças no palco e /gearlight war abre direto num job. As configurações ficam no fim do Studio 3D (engrenagem, canto inferior direito), onde também dá para rever este tour.", 1, TourShow.Both),
    ];

    /// <summary>Records where a tour target was drawn this frame.</summary>
    private void TourAnchor(string key, Vector2 min, Vector2 max)
    {
        if (_tourStep >= 0 && !_tourAnchors.ContainsKey(key)) _tourAnchors[key] = (min, max);
    }

    private void StartTour(bool newsOnly = false)
    {
        var seen = _config.TourVersionSeen;
        _tourActive = AllTourSteps
            .Where(t => newsOnly ? t.Show != TourShow.Full && (t.Since > seen || t == AllTourSteps[^1]) : t.Show != TourShow.NewsOnly)
            .Select(t => (t.Anchor, t.Title, t.Body))
            .ToArray();
        if (_tourActive.Length == 0) { EndTour(); return; }
        if (_tryOnMode) ExitTryOnMode();
        _activeDrawer = OverlayDrawer.None;
        _jobsOpen = false;
        _classOverviewOpen = false;
        _tourSpot = null;
        _tourStep = 0;
    }

    private void EndTour()
    {
        _tourStep = -1;
        _tourSpot = null;
        if (_config.TourVersionSeen < TourVersion)
        {
            _config.TourVersionSeen = TourVersion;
            _config.Save();
        }
    }

    /// <summary>
    /// While the tour runs, an invisible button over the whole window submitted before anything else: ImGui gives the
    /// hover to the first item under the mouse, so nothing on the stage reacts (the card is a child window, unaffected).
    /// </summary>
    // steps whose highlighted element can be tried during the tour (the rest of the window stays inert)
    private static bool TourStepInteractive(string? anchor) => anchor is "stage" or "slot" or "hud";

    private Vector2? _tourRealMouse;

    /// <summary>
    /// Hides the mouse from the window's own drawing while the tour runs (outside the highlighted element of an
    /// interactive step): many tooltips / hovers check the mouse position directly, which the blocker button can't
    /// stop. <see cref="TourRestoreMouse"/> puts it back before the tour card and at the end of Draw.
    /// </summary>
    private void TourHideMouse()
    {
        _tourRealMouse = null;
        if (_tourStep < 0) return;
        var io = ImGui.GetIO();
        var m = io.MousePos;
        var anchor = _tourActive[Math.Clamp(_tourStep, 0, _tourActive.Length - 1)].Anchor;
        if (TourStepInteractive(anchor) && (ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId)
            || (_tourSpot is { } sp && m.X >= sp.Min.X && m.Y >= sp.Min.Y && m.X <= sp.Max.X && m.Y <= sp.Max.Y)))
            return;
        _tourRealMouse = m;
        io.MousePos = new Vector2(-100000f, -100000f);
    }

    private void TourRestoreMouse()
    {
        if (_tourRealMouse is not { } m) return;
        ImGui.GetIO().MousePos = m;
        _tourRealMouse = null;
    }

    private void TourInputBlocker(Vector2 min, Vector2 size)
    {
        if (_tourStep < 0) return;
        var max = min + size;
        // an interactive step leaves its spotlight free (e.g. the camera can be tried right away)
        if (TourStepInteractive(_tourActive[Math.Clamp(_tourStep, 0, _tourActive.Length - 1)].Anchor) && _tourSpot is { } sp)
        {
            var sMin = Vector2.Clamp(sp.Min, min, max);
            var sMax = Vector2.Clamp(sp.Max, min, max);
            void Block(string id, Vector2 a, Vector2 b)
            {
                if (b.X - a.X < 1f || b.Y - a.Y < 1f) return;
                ImGui.SetCursorScreenPos(a);
                ImGui.InvisibleButton(id, b - a);
            }
            Block("##TourBlockT", min, new Vector2(max.X, sMin.Y));
            Block("##TourBlockB", new Vector2(min.X, sMax.Y), max);
            Block("##TourBlockL", new Vector2(min.X, sMin.Y), new Vector2(sMin.X, sMax.Y));
            Block("##TourBlockR", new Vector2(sMax.X, sMin.Y), new Vector2(max.X, sMax.Y));
            return;
        }
        ImGui.SetCursorScreenPos(min);
        ImGui.InvisibleButton("##TourInputBlocker", size);
    }

    /// <summary>Called at the start of the window's Draw: auto-starts the tour once, clears last frame's anchors.</summary>
    private void TickTour()
    {
        _tourAnchors.Clear();
        if (_tourStep >= 0 || _config.TourVersionSeen >= TourVersion || _inspect != null || _tryOnMode) return;
        var now = ImGui.GetTime();
        if (_tourAutoStartAt < 0) _tourAutoStartAt = now + 1.2;
        else if (now >= _tourAutoStartAt) StartTour(newsOnly: _config.TourVersionSeen > 0);
    }

    /// <summary>Last thing drawn in the window: the dimmed spotlight on the main draw list and the step card (modal).</summary>
    private void DrawTour(ImDrawListPtr dl, Vector2 min, Vector2 max, float uiScale)
    {
        if (_tourStep < 0) return;
        if (_inspect != null) { _tourStep = -1; return; } // an Examine took over: resume another time
        var step = _tourActive[Math.Clamp(_tourStep, 0, _tourActive.Length - 1)];
        var s = Math.Clamp(uiScale, 0.9f, 1.3f);
        uint C(Vector4 v) => ImGui.ColorConvertFloat4ToU32(v);

        // spotlight: eases towards the target, or fades to a full dim when the step has no element
        (Vector2 Min, Vector2 Max)? target = step.Anchor != null && _tourAnchors.TryGetValue(step.Anchor, out var a)
            ? (a.Min - new Vector2(8f * s), a.Max + new Vector2(8f * s))
            : null;
        if (target is { } t)
        {
            var k = Math.Clamp(ImGui.GetIO().DeltaTime * 12f, 0f, 1f);
            _tourSpot = _tourSpot is { } cur ? (Vector2.Lerp(cur.Min, t.Min, k), Vector2.Lerp(cur.Max, t.Max, k)) : t;
        }
        else _tourSpot = null;

        var dim = C(new Vector4(0f, 0f, 0f, 0.64f));
        var r = StageBackdropRenderer.WindowCornerRadius;
        if (_tourSpot is { } sp)
        {
            // whole pixels, and no anti-aliased fringe on the dim pieces: their soft edges overlapped at the seams
            // (darker lines across the window, mostly while the spotlight moves)
            var sMin = Vector2.Max(new Vector2(MathF.Round(sp.Min.X), MathF.Round(sp.Min.Y)), min);
            var sMax = Vector2.Min(new Vector2(MathF.Round(sp.Max.X), MathF.Round(sp.Max.Y)), max);
            var flags = dl.Flags;
            dl.Flags &= ~ImDrawListFlags.AntiAliasedFill;
            dl.AddRectFilled(min, new Vector2(max.X, sMin.Y), dim, r, ImDrawFlags.RoundCornersTop);
            dl.AddRectFilled(new Vector2(min.X, sMax.Y), max, dim, r, ImDrawFlags.RoundCornersBottom);
            dl.AddRectFilled(new Vector2(min.X, sMin.Y), new Vector2(sMin.X, sMax.Y), dim);
            dl.AddRectFilled(new Vector2(sMax.X, sMin.Y), new Vector2(max.X, sMax.Y), dim);
            dl.Flags = flags;
            var pulse = 0.5f + 0.5f * MathF.Sin((float)ImGui.GetTime() * 3f);
            for (var i = 3; i >= 1; i--)
            {
                var g = i * 2.5f * s;
                dl.AddRect(sMin - new Vector2(g), sMax + new Vector2(g), C(ColGold with { W = (0.05f + 0.05f * pulse) * (4 - i) }), 8f + g, ImDrawFlags.None, 2f * s);
            }
            dl.AddRect(sMin, sMax, C(ColGold with { W = 0.85f }), 8f, ImDrawFlags.None, 1.5f * s);
        }
        else dl.AddRectFilled(min, max, dim, r, ImDrawFlags.RoundCornersAll);

        // card: beside the spotlight (right, left, below, above), always inside the window
        var cardW = MathF.Round(380f * s);
        var gap = 18f * s;
        var margin = 14f * s;
        Vector2 pos;
        if (_tourSpot is { } p)
        {
            var midY = (p.Min.Y + p.Max.Y) * 0.5f - _tourCardH * 0.5f;
            if (p.Max.X + gap + cardW <= max.X - margin) pos = new Vector2(p.Max.X + gap, midY);
            else if (p.Min.X - gap - cardW >= min.X + margin) pos = new Vector2(p.Min.X - gap - cardW, midY);
            else if (p.Max.Y + gap + _tourCardH <= max.Y - margin) pos = new Vector2((p.Min.X + p.Max.X - cardW) * 0.5f, p.Max.Y + gap);
            else pos = new Vector2((p.Min.X + p.Max.X - cardW) * 0.5f, p.Min.Y - gap - _tourCardH);
        }
        else pos = new Vector2((min.X + max.X - cardW) * 0.5f, (min.Y + max.Y - _tourCardH) * 0.5f);
        pos = new Vector2(Math.Clamp(pos.X, min.X + margin, max.X - margin - cardW), Math.Clamp(pos.Y, min.Y + margin, max.Y - margin - _tourCardH));

        // The card is a child of this window (above its draw list, takes input normally); the rest of the window
        // is blocked by TourInputBlocker. A modal popup was tried: its dim covers the whole game screen and its colour
        // is read when ImGui renders, after any style push.
        ImGui.SetCursorScreenPos(new Vector2(MathF.Round(pos.X), MathF.Round(pos.Y)));
        ImGui.PushStyleColor(ImGuiCol.ChildBg, new Vector4(0.035f, 0.042f, 0.062f, 0.97f));
        ImGui.PushStyleColor(ImGuiCol.Border, ColGold with { W = 0.55f });
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 12f);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 1.2f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(16f, 14f) * s);
        if (ImGui.BeginChild("##GearlightTourCard", new Vector2(cardW, MathF.Round(_tourCardH)), true,
                ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.AlwaysUseWindowPadding))
        {
            var cdl = ImGui.GetWindowDrawList();
            var total = _tourActive.Length;

            // step counter + progress dots
            using (_fonts.MiedingerSmall.Push())
            {
                var counter = Loc.T("PASSO {0}/{1}", _tourStep + 1, total);
                ImGui.TextColored(ColTextDim, counter);
                var cp = ImGui.GetItemRectMax();
                var dotR = 2.6f * s;
                var dx = 10f * s;
                var right = ImGui.GetWindowPos().X + ImGui.GetWindowSize().X - 16f * s;
                for (var i = 0; i < total; i++)
                {
                    var c = new Vector2(right - (total - 1 - i) * dx, cp.Y - ImGui.GetTextLineHeight() * 0.5f);
                    if (i == _tourStep) StageBackdropRenderer.DrawDiamondFilled(cdl, c, dotR * 1.5f, C(ColGold));
                    else cdl.AddCircleFilled(c, dotR * 0.7f, C(i < _tourStep ? ColGold with { W = 0.6f } : new Vector4(1f, 1f, 1f, 0.22f)), 8);
                }
            }
            ImGui.Dummy(new Vector2(1f, 2f * s));

            using (_fonts.MiedingerMedium.Push())
            {
                var tp = ImGui.GetCursorScreenPos();
                StageBackdropRenderer.AddScaledTextShadow(cdl, tp, ImGui.GetFontSize(), C(ColGold), Loc.T(step.Title), 0.4f);
                ImGui.Dummy(new Vector2(1f, ImGui.GetTextLineHeight() + 4f * s));
            }

            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + cardW - 32f * s);
            ImGui.TextColored(ColIvory, Loc.T(step.Body));
            ImGui.PopTextWrapPos();
            ImGui.Dummy(new Vector2(1f, 8f * s));

            // Skip (quiet link) on the left, Back / Next on the right
            var btnH = MathF.Round(24f * s);
            var nextLabel = _tourStep == total - 1 ? Loc.T("Concluir") : Loc.T("Próximo");
            var backLabel = Loc.T("Voltar");
            float W(string l) { using (_fonts.MiedingerSmall.Push()) return MathF.Round(ImGui.CalcTextSize(l.ToUpperInvariant()).X + 26f * s); }
            var rowY = ImGui.GetCursorScreenPos().Y;
            var left = ImGui.GetCursorScreenPos().X;
            var rightEdge = ImGui.GetWindowPos().X + ImGui.GetWindowSize().X - 16f * s;

            var finished = _tourStep == total - 1;
            if (!finished)
            {
                using (_fonts.MiedingerSmall.Push())
                {
                    var skip = Loc.T("Pular tour").ToUpperInvariant();
                    var ss = ImGui.CalcTextSize(skip);
                    var sp2 = new Vector2(left, MathF.Round(rowY + (btnH - ss.Y) * 0.5f));
                    ImGui.SetCursorScreenPos(sp2 - new Vector2(2f));
                    var skipClicked = ImGui.InvisibleButton("##TourSkip", ss + new Vector2(4f));
                    var hov = ImGui.IsItemHovered();
                    cdl.AddText(sp2, C(hov ? ColGold : ColTextDim), skip);
                    if (hov) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                    if (skipClicked) EndTour();
                }
            }

            var nextW = W(nextLabel);
            ImGui.SetCursorScreenPos(new Vector2(rightEdge - nextW, rowY));
            var next = DrawFf80MiedingerButton("##TourNext", nextLabel, new Vector2(nextW, btnH), primaryGold: true, dScale: s);
            if (_tourStep > 0)
            {
                var backW = W(backLabel);
                ImGui.SetCursorScreenPos(new Vector2(rightEdge - nextW - 6f * s - backW, rowY));
                if (DrawFf80MiedingerButton("##TourBack", backLabel, new Vector2(backW, btnH), primaryGold: false, dScale: s))
                    _tourStep--;
            }
            ImGui.SetCursorScreenPos(new Vector2(left, rowY + btnH));
            ImGui.Dummy(new Vector2(1f, 1f));

            if (!_passThrough && !ImGui.GetIO().WantTextInput)
            {
                if (ImGui.IsKeyPressed(ImGuiKey.RightArrow) || ImGui.IsKeyPressed(ImGuiKey.Enter)) next = true;
                if (ImGui.IsKeyPressed(ImGuiKey.LeftArrow) && _tourStep > 0) _tourStep--;
            }
            if (next)
            {
                if (finished) EndTour();
                else _tourStep++;
            }

            // fit the card to its content (used next frame)
            _tourCardH = ImGui.GetCursorPosY() + 14f * s;
        }
        ImGui.EndChild();
        ImGui.PopStyleVar(3);
        ImGui.PopStyleColor(2);
    }
}
