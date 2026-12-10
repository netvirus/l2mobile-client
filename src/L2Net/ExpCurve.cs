namespace L2Net;

/// <summary>Cumulative XP to reach each level (Gracia Final / High Five). CharSelect sends XP but no Level percent.</summary>
public static class ExpCurve
{
    // Index = level. Source: L2J / lineage.wiki High Five table (GF shares 1..78 with Interlude; 79+ HF).
    private static readonly long[] Cum =
    {
        0, 0, 68, 363, 1168, 2884, 6038, 11287, 19423, 31378, 48229,
        71202, 101677, 141192, 191433, 254383, 333296, 431713, 553552, 703239, 885713,
        1106495, 1371270, 1685829, 2057862, 2495817, 3009114, 3608217, 4304724, 5111507, 6043844,
        7118515, 8353850, 9770005, 11388670, 13232575, 15321570, 17686635, 20361470, 23383215, 26792690,
        30634615, 34957840, 39815665, 45266190, 51372615, 58203640, 65833965, 74344690, 83823615, 94365440,
        106071165, 119081390, 133474115, 149375840, 166923565, 186266290, 207566015, 231000740, 256764465, 285066190,
        // 60..70 approximate Interlude/HF (exact HF from wiki from 68+):
        305865000, 328000000, 346827154, 387199547, 429634523, 474207979, 532694979, 606322775, 696381369, 804225364,
        931275828, 1151275834, 1511275834, 2044287599, 3075966164, 4295351949, 5766985062, 7793077345, 10235368963, 13180481103,
    };

    /// <summary>Progress within <paramref name="level"/> as 0..100.</summary>
    public static double Percent(int level, long xp)
    {
        if (level < 1 || level >= Cum.Length - 1 || xp <= 0) return 0;
        long at = Cum[level], next = Cum[level + 1];
        if (next <= at) return 0;
        if (xp <= at) return 0;
        if (xp >= next) return 99.99;
        return 100.0 * (xp - at) / (next - at);
    }
}
