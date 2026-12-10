using System;
using System.Collections.Generic;
using System.IO;

namespace L2Net;

/// <summary>
/// Hard-wired GF87 (OFF / CT2) parsers for packets whose GoD-414 schemas keep failing on Vanganth.
/// Tries several chronicle-era item row layouts and picks the one that consumes the body cleanly.
/// </summary>
public static class GfWire
{
    public enum ItemRowLayout
    {
        FreyaNoType1,
        HfTimeBeforeElem,
        EpilogueType1,
        GodUsableAppearance,
        /// <summary>Vanganth OFF GF ItemList: leading type1 H, elements+time, NO 3× enchant-option H (64 B/row).</summary>
        Ct2Type1NoOpt,
        /// <summary>Same trailer as Ct2Type1NoOpt but without leading type1 (62 B/row).</summary>
        Ct2NoType1NoOpt,
    }

    public readonly record struct ItemRow(int ObjectId, int ItemId, int Slot, long Count, int Type2, int Equipped, int BodyPart, int Enchant, int Augment, int Mana, int Change);

    /// <summary>Parse ItemList (0x11) or InventoryUpdate (0x21). Picks the layout that yields the most valid rows
    /// with little leftover (OFF trailers vary; exact left=0 was too strict and dropped real bags).</summary>
    public static (List<ItemRow> Rows, ItemRowLayout Layout, string Detail)? TryParseItems(byte[] body, bool inventoryUpdate)
    {
        if (body.Length < 3) return null;
        (List<ItemRow> Rows, ItemRowLayout Layout, string Detail, int Score)? best = null;
        foreach (ItemRowLayout layout in Enum.GetValues<ItemRowLayout>())
        {
            try
            {
                var r = new PacketReader(body);
                r.C(); // opcode
                int changePlaceholder = -1;
                int windowOrCount;
                int count;
                if (inventoryUpdate)
                {
                    count = r.H() & 0xFFFF;
                    windowOrCount = count;
                }
                else
                {
                    windowOrCount = r.H() & 0xFFFF; // show window
                    count = r.H() & 0xFFFF;
                }
                if (count < 0 || count > 400) continue;
                var rows = new List<ItemRow>(count);
                bool ok = true;
                for (int i = 0; i < count; i++)
                {
                    int change = inventoryUpdate ? (r.H() & 0xFFFF) : changePlaceholder;
                    if (!TryReadItemRow(r, layout, out var row)) { ok = false; break; }
                    if (inventoryUpdate) row = row with { Change = change };
                    // Sanity: object/item ids must look like L2 ids.
                    if (row.ObjectId == 0 || row.ItemId <= 0 || row.ItemId > 2_000_000) { ok = false; break; }
                    rows.Add(row);
                }
                if (!ok || rows.Count == 0 && count != 0) continue;
                // ItemList trailing restricted block: H count [=0] or H count + C mode + D*items
                if (!inventoryUpdate && r.Position < body.Length)
                {
                    int left = body.Length - r.Position;
                    if (left == 2) r.H();
                    else if (left >= 3)
                    {
                        int at = r.Position;
                        int blocked = r.H() & 0xFFFF;
                        if (blocked >= 0 && blocked <= 200 && r.Position + 1 + blocked * 4 <= body.Length)
                        {
                            r.C();
                            for (int i = 0; i < blocked; i++) r.D();
                        }
                        else r.Position = at; // leave leftover; score will prefer cleaner fits
                    }
                }
                int leftover = body.Length - r.Position;
                if (leftover < 0 || leftover > 32) continue;
                // Prefer: all rows + little leftover. Exact consume still wins.
                int score = rows.Count * 1000 - leftover * 10 + (leftover == 0 ? 50 : 0);
                var detail = $"n={rows.Count}/{count} win/cnt={windowOrCount} left={leftover}";
                if (best is null || score > best.Value.Score)
                    best = (rows, layout, detail, score);
            }
            catch (Exception)
            {
                // try next layout
            }
        }
        return best is { } b ? (b.Rows, b.Layout, b.Detail) : null;
    }

    private static bool TryReadItemRow(PacketReader r, ItemRowLayout layout, out ItemRow row)
    {
        row = default;
        try
        {
            int type1 = 0;
            if (layout is ItemRowLayout.EpilogueType1 or ItemRowLayout.Ct2Type1NoOpt) type1 = r.H() & 0xFFFF;
            int oid = r.D();
            int itemId = r.D();
            int slot = r.D();
            long count = r.Q();
            int type2 = r.H() & 0xFFFF;
            int c1 = r.H() & 0xFFFF;
            int equipped = r.H() & 0xFFFF;
            int body = r.D();
            int enchant = r.H() & 0xFFFF;
            int c2 = r.H() & 0xFFFF;
            int aug = r.D();
            int mana = r.D();
            int time;
            if (layout == ItemRowLayout.HfTimeBeforeElem)
            {
                time = r.D();
                r.H(); r.H(); // atk elem
                for (int i = 0; i < 6; i++) r.H();
                for (int i = 0; i < 3; i++) r.H();
            }
            else if (layout == ItemRowLayout.GodUsableAppearance)
            {
                time = r.D();
                r.H(); // usable
                r.H(); r.H();
                for (int i = 0; i < 6; i++) r.H();
                for (int i = 0; i < 3; i++) r.H();
                r.D(); // appearance
            }
            else if (layout is ItemRowLayout.Ct2Type1NoOpt or ItemRowLayout.Ct2NoType1NoOpt)
            {
                // Vanganth GF OFF: attack element + 6 defence + time, no enchant-option shorts (row 64/62).
                r.H(); r.H();
                for (int i = 0; i < 6; i++) r.H();
                time = r.D();
            }
            else
            {
                // Freya / Epilogue: elements then time then enchant options
                r.H(); r.H();
                for (int i = 0; i < 6; i++) r.H();
                time = r.D();
                for (int i = 0; i < 3; i++) r.H();
            }
            _ = type1; _ = c1; _ = c2; _ = time;
            row = new ItemRow(oid, itemId, slot, count, type2, equipped, body, enchant, aug, mana, -1);
            return true;
        }
        catch (EndOfStreamException)
        {
            return false;
        }
    }

    /// <summary>Say2 0x4A. NetPro uses Talker S + Message d (sysmsg id; S only when id &lt; 0).
    /// Vanganth L2OFF GM HTML notify often uses classic oid+type+S name+S text (no sysmsg dword) —
    /// schema then leaves Talker="HTML" and empty text. Try classic first when it fits exactly.
    /// SysMsgId &gt; 0 means resolve via FormatSystemMessage (do not show raw #id).</summary>
    public static (int Oid, int Chat, string Sender, string Text, int SysMsgId)? TryParseSay2(byte[] body)
    {
        if (body.Length < 9 || body[0] != 0x4A) return null;
        // 1) Classic OFF: c, d oid, d chat, S talker, S message — exact consume.
        try
        {
            var r = new PacketReader(body);
            r.C();
            int oid = r.D(), chat = r.D();
            string sender = r.S(), text = r.S();
            if (r.Left == 0 && (sender.Length > 0 || text.Length > 0))
                return (oid, chat, sender, text, 0);
        }
        catch (Exception) { }
        // 2) NetPro: c, d oid, d chat, S talker, d sm [, S message if sm < 0]
        try
        {
            var r = new PacketReader(body);
            r.C();
            int oid = r.D(), chat = r.D();
            string sender = r.S();
            int sm = r.D();
            string text = sm < 0 && r.Left >= 2 ? r.S() : "";
            int sysId = sm > 0 ? sm : 0;
            if (text.Length > 0 || sender.Length > 0 || sysId > 0)
                return (oid, chat, sender, text, sysId);
        }
        catch (Exception) { }
        return null;
    }

    /// <summary>MagicSkillUse 0x48. NetPro has Slot+c+ReuseGroup; many L2OFF GF builds use the shorter
    /// L2J layout (no Slot / no ReuseGroup). Score candidates and pick the sanest skill/hit.</summary>
    public static (int Caster, int Target, int Skill, int HitMs, int Reuse)? TryParseMagicSkillUse(byte[] body)
    {
        if (body.Length < 37 || body[0] != 0x48) return null;
        (int Caster, int Target, int Skill, int HitMs, int Reuse)? best = null;
        int bestScore = int.MinValue;

        void Consider(int caster, int target, int skill, int hit, int reuse)
        {
            if (caster == 0 || skill <= 0 || skill > 100_000) return;
            if (hit is < 0 or > 120_000) return;
            if (reuse is < 0 or > 3_600_000) return;
            // Prefer real skill ids and typical cast times (buffs/heals ~1–6 s).
            int score = 10;
            if (skill is >= 1 and <= 30_000) score += 5;
            if (hit is >= 200 and <= 10_000) score += 3;
            if (hit == 0) score -= 2;
            if (score > bestScore) { bestScore = score; best = (caster, target, skill, hit, reuse); }
        }

        // 1) NetPro: d slot, d caster, d target, c unk, d skill, d lvl, d hit, d rg, d reuse, ddd xyz …
        try
        {
            if (body.Length >= 55)
            {
                var r = new PacketReader(body);
                r.C();
                r.D();
                int caster = r.D(), target = r.D();
                r.C();
                int skill = r.D();
                r.D();
                int hit = r.D();
                r.D();
                int reuse = r.D();
                Consider(caster, target, skill, hit, reuse);
            }
        }
        catch (Exception) { }

        // 2) L2J / Vanganth GF: d caster, d target, d skill, d lvl, d hit, d reuse, ddd xyz
        try
        {
            var r = new PacketReader(body);
            r.C();
            int caster = r.D(), target = r.D(), skill = r.D();
            r.D();
            int hit = r.D(), reuse = r.D();
            Consider(caster, target, skill, hit, reuse);
        }
        catch (Exception) { }

        // 3) Slot without the middle c: d slot, d caster, d target, d skill, d lvl, d hit, d reuse, ddd
        try
        {
            if (body.Length >= 41)
            {
                var r = new PacketReader(body);
                r.C();
                r.D();
                int caster = r.D(), target = r.D(), skill = r.D();
                r.D();
                int hit = r.D(), reuse = r.D();
                Consider(caster, target, skill, hit, reuse);
            }
        }
        catch (Exception) { }

        return best;
    }

    /// <summary>GF CharInfo 0x31 with paperdoll slot-count variants (21 NetPro / 26 HF / 18 older).
    /// Returns null when no layout yields a sane race/sex/collision.</summary>
    public static CharInfoSnap? TryParseCharInfo(byte[] body)
    {
        if (body.Length < 80 || body[0] != 0x31) return null;
        CharInfoSnap? best = null;
        int bestScore = int.MinValue;
        foreach (int doll in new[] { 21, 26, 18 })
        {
            try
            {
                var r = new PacketReader(body);
                r.C();
                int x = r.D(), y = r.D(), z = r.D();
                r.D(); // vehicle / heading-ish
                int oid = r.D();
                string name = r.S();
                int race = r.D(), sex = r.D(), baseClass = r.D();
                if (oid == 0 || name.Length is 0 or > 35) continue;
                if (race is < 0 or > 5 || sex is < 0 or > 1) continue;
                var paper = new int[doll];
                for (int i = 0; i < doll; i++) paper[i] = r.D();
                // skip augments: 2×H per slot (or sometimes 1×D) — try 2H
                for (int i = 0; i < doll * 2 && r.Left >= 2; i++) r.H();
                // talisman + cloak (may be absent on older)
                if (r.Left >= 8) { r.D(); r.D(); }
                if (r.Left < 8) continue;
                int pvp = r.D(), karma = r.D();
                // cast/atk + 8 move speeds
                for (int i = 0; i < 10 && r.Left >= 4; i++) r.D();
                if (r.Left < 16) continue;
                float moveMult = r.E(), atkMult = r.E();
                float colR = r.E(), colH = r.E();
                if (colH is < 8f or > 90f || colR is < 2f or > 50f) continue;
                if (r.Left < 12) continue;
                int face = r.D(), hair = r.D(), color = r.D();
                string title = r.Left >= 2 ? r.S() : "";
                // Best-effort: class id often sits after cubics/abnormal — scan remaining dwords for a plausible class (0..136)
                int cls = baseClass;
                int score = 20 + (colH is >= 16 and <= 40 ? 5 : 0) + (paper.Count(v => v > 0) > 0 ? 3 : 0);
                if (face is < 0 or > 20) score -= 3;
                if (hair is < 0 or > 20) score -= 3;
                if (score > bestScore)
                {
                    bestScore = score;
                    best = new CharInfoSnap(oid, name, title, race, sex, baseClass, cls, paper, colR, colH, face, hair, color, x, y, z, pvp, karma);
                }
            }
            catch (Exception) { }
        }
        return best;
    }

    public readonly record struct CharInfoSnap(
        int ObjectId, string Name, string Title, int Race, int Sex, int BaseClass, int Class,
        int[] Paperdoll, float CollisionRadius, float CollisionHeight,
        int Face, int HairStyle, int HairColor, int X, int Y, int Z, int PvpFlag, int Karma);

    /// <summary>NpcHtmlMessage 0x19: d npcOid, S html, optional trailing dwords (item/quest/response).</summary>
    public static (int NpcOid, string Html)? TryParseNpcHtml(byte[] body)
    {
        if (body.Length < 5 || body[0] != 0x19) return null;
        foreach (int trailDwords in new[] { 2, 1, 0, 3 })
        {
            try
            {
                var r = new PacketReader(body);
                r.C();
                int oid = r.D();
                string html = r.S();
                for (int i = 0; i < trailDwords; i++)
                {
                    if (r.Position + 4 > body.Length) throw new EndOfStreamException();
                    r.D();
                }
                if (r.Position != body.Length) continue;
                if (oid == 0 && html.Length == 0) continue;
                return (oid, html);
            }
            catch (Exception) { }
        }
        // Last resort: oid + string, ignore leftover (partial HTML still usable).
        try
        {
            var r = new PacketReader(body);
            r.C();
            int oid = r.D();
            string html = r.S();
            if (html.Length > 0) return (oid, html);
        }
        catch (Exception) { }
        return null;
    }

    public static void ApplyItemList(World world, List<ItemRow> rows, bool replace)
    {
        lock (world.Sync)
        {
            if (replace)
            {
                world.Inventory.Clear();
                world.ItemRows.Clear();
            }
            foreach (var row in rows)
            {
                if (row.Change == 3)
                {
                    world.Inventory.Remove(row.ObjectId);
                    world.ItemRows.Remove(row.ObjectId);
                    continue;
                }
                var fields = new Dictionary<string, object>
                {
                    ["Object ID"] = row.ObjectId,
                    ["Item ID"] = row.ItemId,
                    ["Slot"] = row.Slot,
                    ["Count"] = row.Count,
                    ["Type2"] = row.Type2,
                    ["Equipped"] = row.Equipped,
                    ["Body part"] = row.BodyPart,
                    ["Enchant"] = row.Enchant,
                    ["Augment"] = row.Augment,
                    ["Mana"] = row.Mana,
                };
                if (row.Change >= 0) fields["Change"] = row.Change;
                world.ItemRows[row.ObjectId] = fields;
                world.Inventory[row.ObjectId] = (row.ItemId, row.Count, row.Equipped != 0);
            }
        }
    }

    /// <summary>SkillList 0x5F: CT2/GoD row variants; keep the largest clean parse (leftover allowed).</summary>
    public static List<(int Id, int Level, bool Passive)>? TryParseSkillList(byte[] body)
    {
        List<(int Id, int Level, bool Passive)>? best = null;
        int bestScore = int.MinValue;
        foreach (bool withReuse in new[] { false, true })
        foreach (bool twoFlags in new[] { true, false }) // disabled+enchantable vs disabled only
        {
            try
            {
                var r = new PacketReader(body);
                r.C();
                int n = r.D();
                if (n < 0 || n > 1000) continue;
                var skills = new List<(int, int, bool)>(n);
                bool ok = true;
                for (int i = 0; i < n; i++)
                {
                    if (r.Left < 12) { ok = false; break; }
                    int passive = r.D();
                    int level = r.D();
                    int id = r.D();
                    if (withReuse)
                    {
                        if (r.Left < 4) { ok = false; break; }
                        r.D();
                    }
                    if (r.Left < 1) { ok = false; break; }
                    r.C();
                    if (twoFlags)
                    {
                        if (r.Left < 1) { ok = false; break; }
                        r.C();
                    }
                    if (id <= 0 || id > 100_000 || level < 0 || level > 1000) { ok = false; break; }
                    skills.Add((id, level, passive != 0));
                }
                if (!ok || skills.Count == 0) continue;
                // Optional trailing "new skill" dword on some chronicles.
                if (r.Left >= 4 && r.Left <= 8) r.D();
                int leftover = r.Left;
                if (leftover < 0 || leftover > 16) continue;
                int score = skills.Count * 100 - leftover + (leftover == 0 ? 20 : 0);
                if (score > bestScore) { bestScore = score; best = skills; }
            }
            catch (Exception) { }
        }
        return best;
    }

    public static void ApplySkillList(World world, List<(int Id, int Level, bool Passive)> skills)
    {
        lock (world.Sync)
        {
            world.Skills.Clear();
            world.PassiveSkills.Clear();
            foreach (var (id, level, passive) in skills)
            {
                world.Skills[id] = level;
                if (passive) world.PassiveSkills.Add(id);
            }
        }
    }
}
