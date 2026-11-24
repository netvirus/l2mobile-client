using System.Collections.Generic;
using System.IO;

/// <summary>Quest steps of the client (QuestName-ru/e.dat via tools/dat/export_quests.py: assets/icons/quests[.en].tsv):
/// names, step texts, map pins, levels, start NPC, items to get. Reloaded when the language changes.</summary>
public static class QuestData
{
    public sealed record StepInfo(int Quest, int Step, string Name, string StepName, string Description, double X, double Y, double Z,
        int LevelMin, int LevelMax, int Npc, double NpcX, double NpcY, double NpcZ, string Short, List<(int Item, int Count)> Items,
        string Restrictions, List<(int Item, long Count)> Rewards);

    private static Dictionary<int, SortedList<int, StepInfo>>? _steps;
    private static string _lang = "";

    /// <summary>The step of a quest for the server's state. The server's journal value is a bit mask of the steps passed: the top bit
    /// (a negative number) marks it, bit n-1 is step n (0x80000001 = step 1, 0x80000003 = step 2, 0x80000007 = step 3); a plain
    /// positive number is the step itself. Not found: the nearest step below, else the first step, never the empty info row.</summary>
    public static StepInfo? Step(int quest, int state)
    {
        Load();
        if (!_steps!.TryGetValue(quest, out var list) || list.Count == 0) return null;
        int step = state < 0 ? BitLength(state & 0x7FFFFFFF) : state;
        if (list.TryGetValue(step, out var s) && step > 0) return s;
        StepInfo? best = null;
        foreach (var (k, v) in list) if (k > 0 && k <= step) best = v;
        if (best is not null) return best;
        foreach (var (k, v) in list) if (k > 0) return v;
        return list.Values[0];
    }

    /// <summary>The step number a journal value stands for (see Step).</summary>
    public static int StepNumber(int state) => state < 0 ? BitLength(state & 0x7FFFFFFF) : state;

    private static int BitLength(int v)
    {
        int n = 0;
        while (v != 0) { n++; v >>= 1; }
        return n;
    }

    private static Dictionary<int, List<(int Quest, int Min, int Max)>>? _starts;

    /// <summary>Does this NPC (template id) have a quest for a character of this level that was not taken yet?
    /// (the client's glowing scroll over the head).</summary>
    public static bool HasQuestFor(int npc, int level, System.Func<int, bool> taken)
    {
        Load();
        if (!_starts!.TryGetValue(npc, out var list)) return false;
        foreach (var (q, min, max) in list)
            if (level >= min && (max <= 0 || level <= max) && !taken(q)) return true;
        return false;
    }

    private static void Load()
    {
        if (_steps is not null && _lang == GameSettings.Language) return;
        _lang = GameSettings.Language;
        _steps = new();
        _starts = new();
        string path = Assets.Localized("icons/quests.tsv");
        if (!File.Exists(path)) return;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        foreach (var line in File.ReadLines(path))
        {
            var p = line.Split('\t');
            if (p.Length < 17 || !int.TryParse(p[0], out int q) || !int.TryParse(p[1], out int st)) continue;
            double D(int i) => double.TryParse(p[i], System.Globalization.NumberStyles.Float, inv, out var v) ? v : 0;
            int I(int i) => int.TryParse(p[i], out var v) ? v : 0;
            var items = new List<(int, int)>();
            foreach (var pair in p[16].Split(',', System.StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = pair.Split(':');
                if (kv.Length == 2 && int.TryParse(kv[0], out int it) && int.TryParse(kv[1], out int c) && it > 0) items.Add((it, c));
            }
            var rewards = new List<(int, long)>();
            if (p.Length > 18)
                foreach (var pair in p[18].Split(',', System.StringSplitOptions.RemoveEmptyEntries))
                {
                    var kv = pair.Split(':');
                    if (kv.Length == 2 && int.TryParse(kv[0], out int ri) && long.TryParse(kv[1], out long rc) && ri > 0) rewards.Add((ri, rc));
                }
            if (st == -1 && I(11) > 0)
            {
                if (!_starts!.TryGetValue(I(11), out var sl)) _starts[I(11)] = sl = new();
                sl.Add((q, I(8), I(9)));
            }
            if (!_steps.TryGetValue(q, out var list)) _steps[q] = list = new SortedList<int, StepInfo>();
            list[st] = new StepInfo(q, st, p[2], p[3], p[4].Replace("\\n", "\n").Trim(), D(5), D(6), D(7), I(8), I(9), I(11), D(12), D(13), D(14), p[15], items, p.Length > 17 ? p[17] : "", rewards);
        }
    }
}
