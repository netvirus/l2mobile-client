namespace L2Net;

/// <summary>NPC and item names (spec/npcnames.tsv, spec/itemnames.tsv, exported by tools/export_names.py).</summary>
public static class Names
{
    private static Dictionary<int, (string Name, int Level)>? _npcs;
    private static Dictionary<int, string>? _items;

    private static Dictionary<int, (string Name, int Level)> NpcTable()
    {
        if (_npcs is not null) return _npcs;
        _npcs = new Dictionary<int, (string, int)>();
        foreach (var parts in Lines("L2Net.npcnames.tsv"))
            if (parts.Length >= 3 && int.TryParse(parts[0], out int id)) _npcs[id] = (parts[1], int.TryParse(parts[2], out int l) ? l : 0);
        return _npcs;
    }

    private static Dictionary<int, string> ItemTable()
    {
        if (_items is not null) return _items;
        _items = new Dictionary<int, string>();
        foreach (var parts in Lines("L2Net.itemnames.tsv"))
            if (parts.Length >= 2 && int.TryParse(parts[0], out int id)) _items[id] = parts[1];
        return _items;
    }

    private static IEnumerable<string[]> Lines(string resource)
    {
        using var stream = typeof(Names).Assembly.GetManifestResourceStream(resource);
        if (stream is null) yield break;
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line) yield return line.Split('\t');
    }

    /// <summary>Names of another client language (assets/icons/npcnames.en.tsv, itemnames.en.tsv: id, name) over the
    /// built-in ones; NPC levels stay.</summary>
    public static void UseNames(string? npcFile, string? itemFile)
    {
        // back to the built-in (Russian) names first, then the other language over them
        _npcs = null;
        _items = null;
        if (npcFile is not null && File.Exists(npcFile))
            foreach (var line in File.ReadLines(npcFile))
            {
                var p = line.Split('	');
                if (p.Length >= 2 && int.TryParse(p[0], out int id) && p[1].Length > 0)
                    NpcTable()[id] = (p[1], NpcTable().TryGetValue(id, out var o) ? o.Level : 0);
            }
        if (itemFile is not null && File.Exists(itemFile))
            foreach (var line in File.ReadLines(itemFile))
            {
                var p = line.Split('	');
                if (p.Length >= 2 && int.TryParse(p[0], out int id) && p[1].Length > 0) ItemTable()[id] = p[1];
            }
    }

    /// <summary>NpcInfo carries the template id + 1000000.</summary>
    public static int NpcId(int template) => template >= 1000000 ? template - 1000000 : template;

    public static string Npc(int template) =>
        NpcTable().TryGetValue(NpcId(template), out var n) && n.Name.Length > 0 ? n.Name : $"NPC {NpcId(template)}";

    public static int NpcLevel(int template) => NpcTable().TryGetValue(NpcId(template), out var n) ? n.Level : 0;

    public static string Item(int itemId) => ItemTable().TryGetValue(itemId, out var name) ? name : $"предмет {itemId}";
}
