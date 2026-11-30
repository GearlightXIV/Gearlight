namespace Gearlight.Services;

/// <summary>
/// Derived combat values from the character's attributes (crit chance/damage, determination, direct hit, speed → GCD,
/// tenacity, piety, defenses) and the "tier" math: every substat only pays off in steps, so points above the last step
/// are wasted until the next one. Level modifiers (main/sub/div per level 1–100) are the community-documented values
/// also used by Character Panel Refined.
/// </summary>
public static class StatMath
{
    private static readonly (int Main, int Sub, int Div)[] Levels =
    [
        (20, 56, 56),
        (21, 57, 57),
        (22, 60, 60),
        (24, 62, 62),
        (26, 65, 65),
        (27, 68, 68),
        (29, 70, 70),
        (31, 73, 73),
        (33, 76, 76),
        (35, 78, 78),
        (36, 82, 82),
        (38, 85, 85),
        (41, 89, 89),
        (44, 93, 93),
        (46, 96, 96),
        (49, 100, 100),
        (52, 104, 104),
        (54, 109, 109),
        (57, 113, 113),
        (60, 116, 116),
        (63, 122, 122),
        (67, 127, 127),
        (71, 133, 133),
        (74, 138, 138),
        (78, 144, 144),
        (81, 150, 150),
        (85, 155, 155),
        (89, 162, 162),
        (92, 168, 168),
        (97, 173, 173),
        (101, 181, 181),
        (106, 188, 188),
        (110, 194, 194),
        (115, 202, 202),
        (119, 209, 209),
        (124, 215, 215),
        (128, 223, 223),
        (134, 229, 229),
        (139, 236, 236),
        (144, 244, 244),
        (150, 253, 253),
        (155, 263, 263),
        (161, 272, 272),
        (166, 283, 283),
        (171, 292, 292),
        (177, 302, 302),
        (183, 311, 311),
        (189, 322, 322),
        (196, 331, 331),
        (202, 341, 341),
        (204, 342, 366),
        (205, 344, 392),
        (207, 345, 418),
        (209, 346, 444),
        (210, 347, 470),
        (212, 349, 496),
        (214, 350, 522),
        (215, 351, 548),
        (217, 352, 574),
        (218, 354, 600),
        (224, 355, 630),
        (228, 356, 660),
        (236, 357, 690),
        (244, 358, 720),
        (252, 359, 750),
        (260, 360, 780),
        (268, 361, 810),
        (276, 362, 840),
        (284, 363, 870),
        (292, 364, 900),
        (296, 365, 940),
        (300, 366, 980),
        (305, 367, 1020),
        (310, 368, 1060),
        (315, 370, 1100),
        (320, 372, 1140),
        (325, 374, 1180),
        (330, 376, 1220),
        (335, 378, 1260),
        (340, 380, 1300),
        (345, 382, 1360),
        (350, 384, 1420),
        (355, 386, 1480),
        (360, 388, 1540),
        (365, 390, 1600),
        (370, 392, 1660),
        (375, 394, 1720),
        (380, 396, 1780),
        (385, 398, 1840),
        (390, 400, 1900),
        (395, 402, 1988),
        (400, 404, 2076),
        (405, 406, 2164),
        (410, 408, 2252),
        (415, 410, 2340),
        (420, 412, 2428),
        (425, 414, 2516),
        (430, 416, 2604),
        (435, 418, 2692),
        (440, 420, 2780)
    ];

    public static (int Main, int Sub, int Div) ForLevel(int level) => Levels[Math.Clamp(level, 1, 100) - 1];

    /// <summary>A derived value: what it shows, and the tier around the current stat value.</summary>
    public readonly record struct Derived(string Text, int Wasted, int ToNext);

    // value(x) = floor(k * (x - base) / div + offset); tiers are found by stepping x (they are ~10–200 points wide).
    private static (int Wasted, int ToNext) Tier(int x, Func<int, double> value)
    {
        var v = value(x);
        var lo = x;
        while (lo > 0 && value(lo - 1) == v && x - lo < 5000) lo--;
        var hi = x + 1;
        while (value(hi) == v && hi - x < 5000) hi++;
        return (x - lo, hi - x);
    }

    private static Derived Make(int stat, Func<int, double> value, Func<double, string> fmt)
    {
        var (w, n) = Tier(stat, value);
        return new Derived(fmt(value(stat)), w, n);
    }

    public static Derived CritRate(int crit, int level)
    {
        var (_, sub, div) = ForLevel(level);
        return Make(crit, x => Math.Floor(200d * (x - sub) / div + 50), v => $"{v / 10d:0.0}%");
    }

    public static Derived CritDamage(int crit, int level)
    {
        var (_, sub, div) = ForLevel(level);
        return Make(crit, x => Math.Floor(200d * (x - sub) / div + 1400), v => $"{v / 10d:0.0}%");
    }

    public static Derived Determination(int det, int level)
    {
        var (main, _, div) = ForLevel(level);
        return Make(det, x => Math.Floor(140d * (x - main) / div), v => $"+{v / 10d:0.0}%");
    }

    public static Derived DirectHit(int dh, int level)
    {
        var (_, sub, div) = ForLevel(level);
        return Make(dh, x => Math.Floor(550d * (x - sub) / div), v => $"{v / 10d:0.0}%");
    }

    /// <summary>Recast reduction from skill/spell speed (per mille).</summary>
    public static Derived SpeedReduction(int speed, int level)
    {
        var (_, sub, div) = ForLevel(level);
        return Make(speed, x => Math.Floor(130d * (x - sub) / div), v => $"{v / 10d:0.0}%");
    }

    /// <summary>2.50 s GCD after speed (no haste buffs), in seconds.</summary>
    public static Derived Gcd(int speed, int level)
    {
        var (_, sub, div) = ForLevel(level);
        return Make(speed, x => Math.Floor(Math.Floor((1000d + Math.Ceiling(130d * (sub - x) / div)) * 250d / 100d) * 100d / 1000d),
            v => $"{v / 100d:0.00}s");
    }

    public static Derived TenacityDamage(int ten, int level)
    {
        var (_, sub, div) = ForLevel(level);
        return Make(ten, x => Math.Floor(112d * (x - sub) / div), v => $"+{v / 10d:0.0}%");
    }

    public static Derived TenacityMitigation(int ten, int level)
    {
        var (_, sub, div) = ForLevel(level);
        return Make(ten, x => Math.Floor(200d * (x - sub) / div), v => $"{v / 10d:0.0}%");
    }

    /// <summary>MP regained per tick (base 200 + piety).</summary>
    public static Derived Piety(int pie, int level)
    {
        var (main, _, div) = ForLevel(level);
        return Make(pie, x => Math.Floor(150d * (x - main) / div), v => $"{200 + v:0} MP");
    }

    public static Derived Mitigation(int def, int level)
    {
        var (_, _, div) = ForLevel(level);
        return Make(def, x => Math.Floor(15d * x / div), v => $"{v:0}%");
    }
}
