using System.Linq;
namespace L2Net;

// What the client knows about its character and the world, updated from every decoded server packet.
// Port of the parts of L2Bot/l2bot/world.py a client needs. Access from other threads under lock (World.Sync).

public enum ObjectKind { Npc, Player, Item }

public sealed class WorldObject
{
    public int ObjectId;
    public ObjectKind Kind;
    /// <summary>What it has selected (TargetSelected): the client turns the head toward it.</summary>
    public int Target;
    public string Name = "";
    public string Title = "";
    public int Template;       // NPC id, class id or item id
    public int Race, Sex, BaseClass;  // players
    /// <summary>Item ids worn by a player (CharInfo paperdoll: under, head, rhand, lhand, gloves, chest, legs, feet,
    /// cloak, rhand, hair, hair2, bracelets, decorations, belt).</summary>
    public int[] Paperdoll = Array.Empty<int>();
    public int Agathion, WeaponEnchant, HairStyle, HairColor, Face;
    public long Abnormal;          // visual effects bitmask (stun, sleep, poison, stealth...)
    public bool Hero;              // hero aura (CharInfo Hero / hero glow)
    public bool NameFromTable;     // the name came from the client table (renamed when the language changes)
    public bool Noble;             // CharInfo Noble
    /// <summary>PvP flag (CharInfo): 0 none, 1 flagged (pink name), 2 the flag is about to end (the name blinks); karma (chaotic: red).</summary>
    public int PvpFlag, Karma;
    public DateTime BlinkSince;    // since when the flag shows 2
    /// <summary>A flagged or chaotic player: attackable without Ctrl.</summary>
    public bool Hostile => PvpFlag > 0 || Karma > 0;
    public void SetPvpFlag(int flag)
    {
        if (flag == 2 && PvpFlag != 2) BlinkSince = DateTime.UtcNow;
        PvpFlag = flag;
    }
    public long Special;           // special visual effects (invincible, air stun, stigma, freezing...)
    public int Team, CursedLevel;  // event / duel team circle (1 blue, 2 red); cursed weapon level
    public int SetEnchant;         // armor set enchant (ExMobileSetEnchant): the set glow
    public bool Fighting;          // in combat (AutoAttackStart..Stop): the battle stance
    public int Level;          // NPC level from the server npcdata
    public int X, Y, Z;
    public int DestX, DestY, DestZ;
    public bool Moving;
    public int Heading;
    public bool Attackable;
    public bool Sitting;
    /// <summary>Private store: 0 none, 1 sell, 3 buy, 5 manufacture, 8 package sell; its message (over the head).</summary>
    public int StoreType;
    public string StoreMsg = "";
    public bool Running = true;
    public bool Dead;
    public long Hp, MaxHp;
    public long Count;
    public double CollisionRadius = 10, CollisionHeight = 20;
    /// <summary>The speed it moves at now: running or walking (NpcInfo/CharInfo Running, ChangeMoveType).</summary>
    public double RunSpeed = 120;
    public double FullRunSpeed = 120, WalkSpeed = 80;
    public DateTime MoveStarted;

    /// <summary>Speeds of an info packet (units per second): the drawn movement must match the server's, or a walking
    /// NPC drawn at running speed runs ahead and is pulled back by every next move.</summary>
    public void SetSpeeds(double run, double walk, bool running)
    {
        FullRunSpeed = Math.Max(1, run);
        WalkSpeed = Math.Max(1, walk);
        Running = running;
        RunSpeed = Running ? FullRunSpeed : WalkSpeed;
    }
}

public sealed class Me
{
    public int ObjectId;
    public int PvpFlag, Karma;   // UserInfo: the flag (0 / 1 / 2 blinking) and karma
    public DateTime BlinkSince;
    public void SetPvpFlag(int flag)
    {
        if (flag == 2 && PvpFlag != 2) BlinkSince = DateTime.UtcNow;
        PvpFlag = flag;
    }
    public string Name = "";
    public int Level, Class, Race, Sex;
    public int X, Y, Z;
    public int DestX, DestY, DestZ;
    public bool Moving;
    public DateTime MoveStarted;
    public long Hp, MaxHp, Mp, MaxMp, Cp, MaxCp, Xp, Sp;
    public double RunSpeed = 120;
    public double FullRunSpeed = 120, WalkSpeed = 80;
    public bool Running = true;
    public bool Dead, Sitting;
    public int StoreType;
    public string StoreMsg = "";
    /// <summary>Where the dead character may restart (Die packet): village, clan hall, castle, siege camp, fortress, in place.</summary>
    public bool CanVillage = true, CanClanHall, CanCastle, CanSiegeCamp, CanFortress, CanFixed;
    public int Target;
}

/// <summary>A shortcut of the character's bar: Type 1 item (Id = item object id), 2 skill, 3 action, 4 macro.</summary>
public sealed record Shortcut(int Type, int Id, int Level);

public sealed class PartyMember
{
    public int ObjectId, Level, Class;
    public string Name = "";
    public long Cp, MaxCp, Hp, MaxHp, Mp, MaxMp;
    public int Vitality;
}

/// <summary>A chat line; Type -1 is a system message (Color: its colour from SystemMsg, "#rrggbb").</summary>
public sealed record ChatLine(DateTime Time, int Type, string Sender, string Text, string? Color = null);

public sealed class World
{
    private static readonly Dictionary<long, string> Attr = new()
    {
        [1] = "level", [2] = "xp", [9] = "hp", [10] = "max_hp", [11] = "mp", [12] = "max_mp", [13] = "sp", [33] = "cp", [34] = "max_cp",
    };

    /// <summary>Bits mapped in AbnormalFx — ignore unknown high garbage from a bad CharInfo fit.</summary>
    private const long AbnormalVisualMask =
        0x00000001 | 0x00000002 | 0x00000004 | 0x00000008 | 0x00000010 | 0x00000020 | 0x00000040 | 0x00000080 |
        0x00000100 | 0x00000200 | 0x00000400 | 0x00000800 | 0x00001000 | 0x00004000 | 0x00020000 | 0x00040000 |
        0x00080000 | 0x00200000 | 0x00400000 | 0x00800000 | 0x01000000 | 0x08000000 | 0x10000000 | 0x20000000 |
        0x40000000 | unchecked((long)0x80000000);
    private const long SpecialVisualMask = 0x0001 | 0x0002 | 0x0004 | 0x0100 | 0x0400;

    public readonly object Sync = new();
    public Me Me { get; } = new();
    public Dictionary<int, WorldObject> Objects { get; } = new();
    public List<ChatLine> Chat { get; } = new();
    public Dictionary<int, (int Item, long Count, bool Equipped)> Inventory { get; } = new();
    public Dictionary<int, int> Skills { get; } = new();
    /// <summary>Shortcut bar: slot = page * 12 + index (10 pages).</summary>
    public Dictionary<int, Shortcut> Shortcuts { get; } = new();
    /// <summary>Creatures in combat (AutoAttackStart .. AutoAttackStop, the server's own combat timer): the battle
    /// stance. A target alone is not combat.</summary>
    public HashSet<int> InCombat { get; } = new();
    /// <summary>Melee hits to show on their targets (Attack): attacker, target, with a soulshot.</summary>
    public List<(int Attacker, int Target, bool Soulshot)> Hits { get; } = new();
    /// <summary>Tattoos (HennaInfo): available slots and the henna ids worn.</summary>
    public (int Slots, List<int> Hennas) Hennas = (3, new());
    /// <summary>Classes of the character (ExSubjobInfo): slot, class, level, type (0 main, 1 dual, 2 sub); current class.</summary>
    public List<(int Slot, int Class, int Level, int Type)> Subjobs { get; } = new();
    public int SubjobCurrent = -1;
    /// <summary>Armor set enchant of other players (ExMobileSetEnchant): the set glow.</summary>
    public Dictionary<int, int> SetEnchants { get; } = new();
    /// <summary>Full ItemList/InventoryUpdate rows by item object id (body part, type, enchant...).</summary>
    public Dictionary<int, Dictionary<string, object>> ItemRows { get; } = new();
    public HashSet<int> PassiveSkills { get; } = new();
    /// <summary>All fields of the last UserInfo (stats for the status window).</summary>
    public Dictionary<string, object> MeInfo { get; private set; } = new();
    public string PledgeName = "", PledgeLeader = "";
    public int PledgeLevel;
    public List<(string Name, int Level, int Class, bool Online)> PledgeMembers { get; } = new();
    /// <summary>Clan units (0 main, -1 academy, 100 / 200 royal guards, 1001.. knights): name, leader, members.</summary>
    public SortedDictionary<int, (string Name, string Leader, List<(string Name, int Level, int Class, bool Online)> Members)> PledgeUnits { get; } = new();
    /// <summary>Clan ranks (PledgePowerGradeList): rank -> members; privileges of a rank (ManagePledgePower).</summary>
    public SortedDictionary<int, int> PledgeGrades { get; } = new();
    public Dictionary<int, int> PledgeGradePrivileges { get; } = new();
    public int PledgeVersion;
    /// <summary>Mail: received and sent lists (id, subject, the other side, unread, attachments), the open letter,
    /// and counters of the client's arrival / sending animations.</summary>
    public List<(int Id, string Subject, string Who, bool Unread, bool Items)> MailInbox { get; } = new();
    public List<(int Id, string Subject, string Who, bool Unread, bool Items)> MailSent { get; } = new();
    public (int Id, bool Sent, string Who, string Subject, string Text, List<(int Item, long Count)> Items, int Version) MailOpen;
    public int MailVersion, MailArrived, MailSentNotice;
    /// <summary>Per letter of the lists: days left before it expires, and whether the attachments are cash on delivery.</summary>
    public Dictionary<int, (int Days, bool Trade)> MailInfo { get; } = new();
    /// <summary>The last mail list packet as it was decoded (diagnostics of the mailbox): text, version.</summary>
    public (string Text, int Version) MailLists = ("", 0);
    /// <summary>Skills to learn (AcquireSkillList from a trainer): list type, rows; Version grows per list.</summary>
    public (int Type, List<(int Skill, int Level, int MaxLevel, long Sp, bool Items)> Rows, int Version) Learn = (0, new(), 0);

    /// <summary>ExEnchantSkillInfo: the skill, its HF level, whether a next step exists, whether it is enchanted, the HF levels
    /// of the route steps that can be taken now.</summary>
    public (int Skill, int Level, bool HasNext, bool Enchanted, List<int> Routes, int Version) EnchantInfo = (0, 0, false, false, new(), 0);
    /// <summary>ExEnchantSkillInfoDetail: what one step costs (SP, chance in percent, items).</summary>
    public (int Skill, int Level, long Sp, int Chance, List<(int Item, long Count)> Items, int Version) EnchantDetail = (0, 0, 0, 0, new(), 0);
    /// <summary>ExEnchantSkillResult: the last attempt (1 succeeded).</summary>
    public (bool Ok, int Version) EnchantResult;

    /// <summary>Item enchant (ChooseInventoryItem 0x7C + RequestEnchantItem): scroll item id, selected weapon oid, result.</summary>
    public bool ItemEnchantOpen;
    public int ItemEnchantScroll, ItemEnchantTarget, ItemEnchantVersion;
    public (int Outcome, int Item, long Count, int Version) ItemEnchantResult;

    public void OnEnchantSkill(byte[] body)
    {
        var r = new PacketReader(body, 3);
        switch (body[1])
        {
            case 0x2A:
            {
                int skill = r.D(), level = r.D(), next = r.D(), enchanted = r.D(), count = r.D();
                var routes = new List<int>();
                for (int i = 0; i < count && r.Left >= 4; i++) routes.Add(r.D());
                lock (Sync) EnchantInfo = (skill, level, next != 0, enchanted != 0, routes, EnchantInfo.Version + 1);
                break;
            }
            case 0x5E:
            {
                r.D();   // the command type
                int skill = r.D(), level = r.D(), sp = r.D(), chance = r.D(), count = r.D();
                var items = new List<(int, long)>();
                for (int i = 0; i < count && r.Left >= 8; i++) items.Add((r.D(), r.D()));
                lock (Sync) EnchantDetail = (skill, level, sp, chance, items, EnchantDetail.Version + 1);
                break;
            }
            default:
                lock (Sync) EnchantResult = (r.D() == 1, EnchantResult.Version + 1);
                break;
        }
    }

    /// <summary>Grows when the server's own list of learnable skills (the skill tab, FE F9) arrives.</summary>
    public int LearnTabVersion;

    /// <summary>FE F9: "d count", then per skill "d id, d level, d sp, h min level, d items (d item, Q amount), d replaced
    /// (d id, d level)". The Learn rows are replaced without a new Version (that one opens the skill window for a trainer).</summary>
    /// <summary>What learning a skill needs beyond SP (FE F9): the character level, items, and the skills it replaces.</summary>
    public readonly Dictionary<(int Skill, int Level), (int MinLevel, List<(int Item, long Count)> Items, List<(int Skill, int Level)> Replaced)> LearnExtra = new();

    public void OnLearnableSkills(byte[] body)
    {
        var r = new PacketReader(body, 3);
        int count = r.D();
        var rows = new List<(int, int, int, long, bool)>();
        var extra = new Dictionary<(int, int), (int, List<(int, long)>, List<(int, int)>)>();
        for (int i = 0; i < count && r.Left >= 18; i++)
        {
            int id = r.D(), level = r.D(), sp = r.D();
            int minLevel = r.H();
            int items = r.D();
            var itemList = new List<(int, long)>();
            for (int k = 0; k < items && r.Left >= 12; k++) itemList.Add((r.D(), r.Q()));
            int replaced = r.D();
            var replaceList = new List<(int, int)>();
            for (int k = 0; k < replaced && r.Left >= 8; k++) replaceList.Add((r.D(), r.D()));
            rows.Add((id, level, level, sp, items > 0));
            extra[(id, level)] = (minLevel, itemList, replaceList);
        }
        lock (Sync)
        {
            Learn = (0, rows, Learn.Version);
            LearnExtra.Clear();
            foreach (var kv in extra) LearnExtra[kv.Key] = kv.Value;
            LearnTabVersion++;
        }
    }

    /// <summary>Sounds the server asks for (PlaySound): name, type, the object it comes from (0: none), place.</summary>
    public List<(string Name, int Type, int Source, int X, int Y, int Z)> Sounds { get; } = new();
    /// <summary>Trade and private stores (raw HF formats, Market.cs).</summary>
    public Market Market { get; } = new();
    /// <summary>Augmentation steps answered by the server: item accepted, life stone and the gemstones it needs,
    /// gemstones accepted, result (success, effects); removal price; Version grows with every answer.</summary>
    public (bool ItemOk, int GemItem, long GemCount, bool GemsOk, int Result, int Effect1, int Effect2, long CancelPrice, int Version) Augment;
    /// <summary>Friends (L2FriendList / L2Friend / L2FriendStatus): name -> online, level, class.</summary>
    public SortedDictionary<string, (bool Online, int Level, int Class)> Friends { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>A friend or clan invitation waiting for an answer: kind ("friend", "clan"), who / which clan.</summary>
    public (string Kind, string From, int Version) Invite;
    public List<(int Quest, int State)> Quests { get; } = new();
    /// <summary>One-time quest flags of the QuestList (128 bytes, a bit per quest id): set once the quest was taken.</summary>
    /// <summary>How many old chat lines were dropped from the front: the view counts lines from the start of the session.</summary>
    public int ChatRemoved;
    /// <summary>True once the server sent the quest list (the first one is the state at login, not a new quest).</summary>
    public bool QuestsReceived;
    /// <summary>The monsters (npc ids) each quest counts kills of, as the server answered the log request (the quest arrow over them).</summary>
    public readonly Dictionary<int, HashSet<int>> QuestHunts = new();
    public byte[] QuestFlags = new byte[128];
    public bool QuestTaken(int quest) =>
        Quests.Exists(q => q.Quest == quest) || (quest >= 0 && quest / 8 < QuestFlags.Length && (QuestFlags[quest / 8] & (1 << (quest % 8))) != 0);
    /// <summary>Macro command: Type 1 skill, 3 action/chat text, 4 bar shortcut, 6 delay (ms in Id).</summary>
    public readonly record struct MacroCmd(int Type, int Id, int Aux, string Text);
    public Dictionary<int, (string Name, string Acronym, int Icon, List<MacroCmd> Commands)> Macros { get; } = new();
    /// <summary>Active effects (buffs, debuffs): skill, level, end time.</summary>
    public List<(int Skill, int Level, DateTime Until)> Effects { get; } = new();
    /// <summary>The last NPC dialog (NpcHtmlMessage); Version grows with every new page.</summary>
    public (int Npc, string Html, int Version) Dialog;

    /// <summary>The last tutorial window (TutorialShowHtml 0xA6, "S html": what the server's .premium and other voiced
    /// commands show); Version grows with every one.</summary>
    public (string Html, int Version) Tutorial;

    public void OnTutorial(byte[] body)
    {
        // "S html" after the opcode; this server's 0xA6 has a dword (the page type) before the string: try both starts
        string html = "";
        foreach (int start in new[] { 5, 1 })
        {
            int end = start;
            while (end + 1 < body.Length && (body[end] != 0 || body[end + 1] != 0)) end += 2;
            string text = System.Text.Encoding.Unicode.GetString(body, start, Math.Max(0, end - start));
            if (text.Contains('<')) { html = text; break; }
        }
        DebugLog?.Invoke("tutorial html (" + body.Length + " bytes, first " + Convert.ToHexString(body.AsSpan(0, Math.Min(12, body.Length))) + "): " + html.Replace((char)10, (char)32));
        lock (Sync) Tutorial = (html, Tutorial.Version + 1);
    }
    public int Vitality;            // ExVitalityPointInfo (GoD: 0..140000)
    /// <summary>Game time in minutes of the day (ClientSetTime), -1 until the server sends it.</summary>
    public double GameMinutes = -1;
    public DateTime GameTimeAt;
    public double GameTimeSpeed = 6;
    /// <summary>The last community board page (ShowBoard); Version grows with every page.</summary>
    public (string Html, int Version) Board;
    public bool BoardOpen;
    /// <summary>Bypasses of the board's top buttons (home, favorites, region, clan, memo, mail, friends, add favorite).</summary>
    public string[] BoardButtons = Array.Empty<string>();
    private string _boardParts = "";
    /// <summary>A party invitation waiting for an answer (AskJoinParty): who invites; Version grows per invitation.</summary>
    public (string From, int Version) PartyInvite;
    public int PartyLeader;
    /// <summary>Grows with every teleport of the character (dialogs close).</summary>
    public int Teleports;
    /// <summary>Animation events for the view: attack (Skill = 0), skill use (Skill, HitMs), social action (Social).</summary>
    public List<(int Actor, int Skill, int HitMs, int Social, int Target)> Actions { get; } = new();
    /// <summary>MagicSkillLaunched: everyone a skill landed on (a party / clan buff: all members in range).</summary>
    public List<(int Actor, int Skill, int[] Targets)> Launched { get; } = new();
    /// <summary>Shots on automatic use (ExAutoSoulShot): item ids.</summary>
    public HashSet<int> AutoShots { get; } = new();
    public bool Premium;            // ExBR_PremiumState
    /// <summary>Party members (PartySmallWindow*), their effects (PartySpelled).</summary>
    public Dictionary<int, PartyMember> Party { get; } = new();
    public Dictionary<int, List<(int Skill, int Level, DateTime Until)>> PartyEffects { get; } = new();
    /// <summary>Skill id -> when it can be used again (from our own MagicSkillUse).</summary>
    public Dictionary<int, DateTime> SkillReady { get; } = new();
    public ManualResetEventSlim InWorld { get; } = new();

    /// <summary>Raised under the lock: "chat", "die", "revive", "teleport", "target", "system".</summary>
    public event Action<string, object?>? Changed;

    /// <summary>PetInfo (0xB2) as our server sends it - the HF form (L2Server CSummon::SendSummonInfo), not the 414
    /// one: c, d type, d object id, d NPC class + 1000000, d enemy, d x y z heading, d 0, d cast speed, d attack speed,
    /// d 8 speeds, f move mult, f attack mult, f collision radius, f collision height, d 3 items, c stop, c run, c combat,
    /// c dead, c info type, d nick index, S nick, d master index, S master, d 1, d pvp, d karma, d food, d max food,
    /// d hp, d max hp, d mp, d max mp, d sp, d level, ...</summary>
    public void OnHfPetInfo(byte[] body)
    {
        var r = new PacketReader(body);
        r.C();
        r.D();
        int oid = r.D(), cls = r.D(), enemy = r.D();
        int x = r.D(), y = r.D(), z = r.D(), heading = r.D();
        r.D(); r.D(); r.D();
        int run = r.D(), walk = r.D();
        for (int i = 0; i < 6; i++) r.D();
        // Same NetPro doubles as CharInfo move-mult / collision on this GF build.
        double mult = r.F(); r.F();
        double radius = r.F(), height = r.F();
        r.D(); r.D(); r.D();
        r.C(); bool running = r.C() != 0; r.C(); bool dead = r.C() != 0; int infoType = r.C();
        r.D(); string nick = r.S(); r.D(); r.S();
        r.D(); r.D(); r.D(); r.D(); r.D();
        long hp = r.D(), maxHp = r.D(), mp = r.D(), maxMp = r.D();
        r.D();
        int level = r.D();
        lock (Sync)
        {
            var o = Obj(oid, ObjectKind.Npc);
            o.Template = cls;
            o.Name = nick;
            if (o.Name.Length == 0) { o.Name = Names.Npc(o.Template); o.NameFromTable = true; }
            o.X = o.DestX = x; o.Y = o.DestY = y; o.Z = o.DestZ = z;
            o.Heading = heading;
            o.Moving = false;
            o.Attackable = enemy != 0;
            o.Dead = dead;
            o.Hp = hp; o.MaxHp = maxHp;
            o.Level = level;
            o.CollisionRadius = Math.Max(4, radius);
            o.CollisionHeight = Math.Max(8, height);
            mult = Math.Max(0.1, mult);
            o.SetSpeeds(run * mult, walk * mult, running);
            // PetInfo goes to the master only: this is my summon (the pet window under my status)
            MyPet = oid;
            PetMp = (mp, maxMp);
            if (infoType == 1) PetAppeared++;   // just summoned: the summon effect on it
        }
        PetInfos++;
        Changed?.Invoke("object", oid);
    }

    /// <summary>Grows with every summon/pet info: a summon appeared or changed (its shots can be switched on).</summary>
    public int PetInfos;
    /// <summary>My summon or pet (0: none), its MP, and a counter of fresh summonings (the summon effect).</summary>
    public int MyPet;
    public (long Mp, long MaxMp) PetMp;
    public int PetAppeared;

    /// <summary>Attack (0x33) as our server sends it, the HF form (CCreatureController::ActionBroadcastAttack): c,
    /// d attacker, d target, d damage, c flags (0x80 miss, 0x40 shield, 0x20 crit, 0x10 soulshot), d x y z, h count,
    /// count x (d target, d damage, c flags), d target x y z. The 414 table reads a soulshot byte after the target.</summary>
    public void OnHfAttack(byte[] body)
    {
        // only the exact HF length (40 + 9 per extra target); our server sends the 414 form to the mobile client
        if (body.Length < 28 || body.Length != 40 + 9 * BitConverter.ToInt16(body, 26)) throw new FormatException("not the HF Attack");
        var r = new PacketReader(body);
        r.C();
        int attacker = r.D(), target = r.D();
        r.D();
        int flags = r.C();
        r.D(); r.D(); r.D();
        int n = r.H();
        var more = new List<(int Target, int Flags)>();
        for (int i = 0; i < n && r.Left >= 9; i++) { int t = r.D(); r.D(); more.Add((t, r.C())); }
        lock (Sync)
        {
            Actions.Add((attacker, 0, 0, 0, target));
            if (Objects.TryGetValue(attacker, out var a)) a.Target = target;
            if ((flags & 0x80) == 0) Hits.Add((attacker, target, (flags & 0x10) != 0));
            foreach (var (t, fl) in more) if ((fl & 0x80) == 0) Hits.Add((attacker, t, (fl & 0x10) != 0));
            AttackLog?.Invoke($"{DateTime.Now:HH:mm:ss.fff} attacker={attacker} target={target} flags={flags:X2} me={Me.ObjectId} pet={MyPet}");
        }
    }

    /// <summary>Desktop check: every attack seen (who hit whom), to find what makes me swing.</summary>
    /// <summary>Private store cells allowed (ExStorageMaxCount): sell, buy.</summary>
    public int StoreSellSlots, StoreBuySlots;
    public static Action<string>? AttackLog;
    /// <summary>Debug: every received packet is logged until then (a test action on the desktop).</summary>
    public static DateTime TraceUntil;

    /// <summary>The open letter's money (cash on delivery when Trade, else sent with it) and attachment object ids.</summary>
    public (long Money, bool Trade, bool Returnable, List<int> ItemOids) MailOpenExtra = (0, false, false, new());

    /// <summary>Mail packets in the HF form (FE + h sub-opcode):
    /// AA ExShowReceivedPostList: d time, d count, rows d id, S title, S sender, d trade, d expire, d unread, d returnable,
    ///    d has items, d returned, d sender type, d recorded id;
    /// AC ExShowSentPostList: d time, d count, rows d id, S title, S receiver, d trade, d expire, d unread, d returnable,
    ///    d has items;
    /// AB ExReplyReceivedPost: d id, d trade, d returned, S sender, S title, S text, d items, items, q money,
    ///    d returnable, d sender type, d recorded id;
    /// AD ExReplySentPost: d id, d trade, S receiver, S title, S text, d items, items, q money, d process.
    /// An item: d object id, d item, d slot, q count, h type2, h blessed, h equipped, d body part, h enchant, h damaged,
    /// h variation 1, h variation 2, d duration, d period; h x8 elements; h x3 enchant option; d DB id (72 bytes).</summary>
    private void OnHfMail(string name, byte[] raw)
    {
        AttackLog?.Invoke($"{DateTime.Now:HH:mm:ss.fff} mail in {name} len={raw.Length}");
        var r = new PacketReader(raw);
        r.C(); r.H();
        if (name is "ExShowReceivedPostList" or "ExShowSentPostList")
        {
            bool sent = name == "ExShowSentPostList";
            // the GoD form has one more 'd' (0) after the count (server: "the 414 head is time, count and one more d"): the
            // layout that uses the packet exactly is the right one
            List<(int, string, string, bool, bool)>? list = null;
            var info = new Dictionary<int, (int, bool)>();
            foreach (bool extra in new[] { true, false })
            {
                try
                {
                    var q = new PacketReader(raw);
                    q.C(); q.H();
                    int serverTime = q.D();
                    int n = q.D();
                    if (extra) q.D();
                    var rows = new List<(int, string, string, bool, bool)>();
                    info.Clear();
                    for (int i = 0; i < n; i++)
                    {
                        int id = q.D(); string title = q.S(), who = q.S();
                        int tradeFlag = q.D(), expire = q.D();
                        int daysLeft = expire > serverTime ? (expire - serverTime + 86399) / 86400 : expire is > 0 and < 400 ? expire : 0;
                        info[id] = (daysLeft, tradeFlag != 0);
                        bool unread = q.D() != 0;
                        q.D();
                        bool items = q.D() != 0;
                        if (!sent) { q.D(); q.D(); if (!extra) q.D(); }   // returned, sender type (+ recorded id in the HF form)
                        rows.Add((id, title, who, unread, items));
                    }
                    if (q.Left == 0) { list = rows; break; }
                }
                catch (Exception) { }
            }
            if (list is null) throw new InvalidDataException("mail list layout");
            var target = sent ? MailSent : MailInbox;
            target.Clear();
            target.AddRange(list);
            foreach (var kv in info) MailInfo[kv.Key] = kv.Value;
            MailLists = ($"{name} ok", MailLists.Version + 1);
            MailVersion++;
            return;
        }
        bool sentPost = name == "ExReplySentPost";
        r.D();   // the sender type first (the 162 form, which the server sends this client; attacks.log)
        int mail = r.D();
        bool trade = r.D() != 0;
        if (!sentPost) r.D();
        string other = r.S(), subject = r.S(), text = r.S();
        int count = r.D();
        var mailItems = new List<(int, long)>();
        var oids = new List<int>();
        for (int i = 0; i < count; i++)
        {
            // an attachment is 78 bytes here: d oid, d item, d slot, q count, then flags, enchant, variations,
            // duration (-9999 at +40), elements, enchant options and the DB id (seen on a sent letter's bytes)
            int oid = r.D(), item = r.D();
            r.D();
            long amount = r.Q();
            r.Skip(78 - 20);
            mailItems.Add((item, amount));
            oids.Add(oid);
        }
        long money = r.Q();
        bool returnable = !sentPost && r.Left >= 4 && r.D() != 0;
        DebugLog?.Invoke($"mail letter {mail}: items={count} money={money} trade={trade} left={r.Left}");
        MailOpen = (mail, sentPost, other, subject, text, mailItems, MailOpen.Version + 1);
        MailOpenExtra = (money, trade, returnable, oids);
        MailVersion++;
    }

    /// <summary>PetStatusUpdate (0xB6, HF form): c, d type, d id, d x y z, S nick, d food, d max food, d hp, d max hp,
    /// d mp, d max mp, d level, q q q.</summary>
    public void OnHfPetStatus(byte[] body)
    {
        var r = new PacketReader(body);
        r.C(); r.D();
        int oid = r.D(); r.D(); r.D(); r.D(); r.S(); r.D(); r.D();
        long hp = r.D(), maxHp = r.D(), mp = r.D(), maxMp = r.D();
        int level = r.D();
        lock (Sync)
        {
            if (Objects.TryGetValue(oid, out var o)) { o.Hp = hp; o.MaxHp = maxHp; o.Level = level; o.Dead = hp <= 0; }
            if (oid == MyPet) PetMp = (mp, maxMp);
        }
    }

    /// <summary>MagicSkillLaunched (0x54): caster, skill, level, the target count and the targets - the server's own
    /// list of who the skill took (party, party_pledge: the clan too). It comes in the GoD form 'cdddddd' + d[n]
    /// (a leading skill index); the HF form 'cdddd' + d[n] is read too.</summary>
    public void OnSkillLaunched(byte[] body)
    {
        int D(int at) => System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(at));
        int actor, skill, count, first;
        if (body.Length >= 21 && D(17) is >= 0 and <= 500 && body.Length == 21 + 4 * D(17)) { actor = D(5); skill = D(9); count = D(17); first = 21; }
        else if (body.Length >= 17 && D(13) is >= 0 and <= 500 && body.Length == 17 + 4 * D(13)) { actor = D(1); skill = D(5); count = D(13); first = 17; }
        else throw new System.IO.InvalidDataException("launched");
        var targets = new int[count];
        for (int i = 0; i < count; i++) targets[i] = D(first + 4 * i);
        lock (Sync) Launched.Add((actor, skill, targets));
    }

    /// <summary>Turns a system message (id, parameters) into its text and colour; set by the app (it has the tables).</summary>
    public static Func<int, List<object>, (string Text, string Color)>? FormatSystemMessage;

    /// <summary>SystemMessage (0x62) in the HF form: c, d id, d count, then each parameter as d type and its value
    /// (0 text, 1 number, 2 npc, 3 item, 4 skill + level, 5 castle, 6 long, 7 x y z, 8 item, 9 element,
    /// 10 instance, 11 npc string, 12 player, 13 system string). A line of the System chat tab.</summary>
    /// <summary>A question of the server with Yes / No (ConfirmDlg 0xF3: a resurrection, a summon, a teleport request...): the
    /// message id, its text, the one who asks (his object id), the time to answer (ms); Version grows with each.</summary>
    public (int Message, string Text, int Requester, int TimeMs, int Version) Confirm;

    public void OnConfirmDlg(byte[] body)
    {
        var r = new PacketReader(body);
        r.C();
        int id = r.D(), count = r.D();
        var args = new List<object>();
        for (int i = 0; i < count && i < 10; i++)
        {
            int type = r.D();
            object v = type switch
            {
                0 or 12 => r.S(),
                6 => r.Q(),
                4 => (r.D(), r.D()),
                7 => (r.D(), r.D(), r.D()),
                1 or 2 or 3 or 5 or 8 or 9 or 10 or 11 or 13 or 15 => (object)r.D(),
                _ => throw new System.IO.InvalidDataException($"confirm param type {type}"),
            };
            args.Add(type == 2 ? ("npc", v) : type == 3 || type == 8 ? ("item", v) : type == 4 ? ("skill", v) : type == 13 ? ("sysstring", v) : type == 9 ? ("element", v) : type == 5 ? ("castle", v) : v);
        }
        int time = r.D(), requester = r.D();
        var (text, _) = FormatSystemMessage?.Invoke(id, args) ?? ($"#{id}", "#b09b79");
        lock (Sync) Confirm = (id, text, requester, time, Confirm.Version + 1);
        DebugLog?.Invoke($"confirm dialog {id} from {requester} ({time} ms): {text}");
    }

    public void OnSystemMessage(byte[] body)
    {
        var r = new PacketReader(body);
        r.C();
        int id = r.D(), count = r.D();
        var args = new List<object>();
        for (int i = 0; i < count && i < 10; i++)
        {
            int type = r.D();
            // Unknown GF param types: skip one dword and keep the message (throwing dropped the whole line → "#id").
            object v = type switch
            {
                0 or 12 => r.S(),
                6 => r.Q(),
                4 => (r.D(), r.D()),
                7 => (r.D(), r.D(), r.D()),
                1 or 2 or 3 or 5 or 8 or 9 or 10 or 11 or 13 or 14 or 15 or 16 => (object)r.D(),
                _ => r.Left >= 4 ? (object)r.D() : 0,
            };
            args.Add(type == 2 ? ("npc", v) : type == 3 || type == 8 ? ("item", v) : type == 4 ? ("skill", v) : type == 13 ? ("sysstring", v) : type == 9 ? ("element", v) : type == 5 ? ("castle", v) : v);
        }
        var (text, color) = FormatSystemMessage?.Invoke(id, args) ?? ($"#{id}", "#b09b79");
        lock (Sync)
        {
            var line = new ChatLine(DateTime.Now, -1, "", text, color);
            Chat.Add(line);
            if (Chat.Count > 200) { Chat.RemoveAt(0); ChatRemoved++; }
        }
    }

    /// <summary>The message of a private store (PrivateStoreMsg 0xA2 sell, PrivateStoreBuyMsg 0xBF, RecipeShopMsg
    /// 0xE1, ExPrivateStorePackageMsg FE 80): d object id, S message - shown over the seller's head.</summary>
    public void OnStoreMsg(byte[] body, int at)
    {
        var r = new PacketReader(body, at);
        int oid = r.D();
        string msg = r.S();
        lock (Sync)
        {
            if (oid == Me.ObjectId) Me.StoreMsg = msg;
            else if (Objects.TryGetValue(oid, out var o)) o.StoreMsg = msg;
        }
    }

    /// <summary>My teleport bookmarks (ExGetBookMarkInfo FE 84: d 0, d slots, d count, rows 'ddddSdS' id, x, y, z,
    /// title, icon, icon text); Version grows with each list.</summary>
    public List<(int Id, int X, int Y, int Z, string Title, int Icon)> Bookmarks { get; } = new();
    public int BookmarkSlots, BookmarkVersion;

    public void OnBookmarks(byte[] body)
    {
        var r = new PacketReader(body, 3);
        r.D();
        int slots = r.D(), count = r.D();
        var list = new List<(int, int, int, int, string, int)>();
        for (int i = 0; i < count; i++)
        {
            int id = r.D(), x = r.D(), y = r.D(), z = r.D();
            string title = r.S();
            int icon = r.D();
            r.S();
            list.Add((id, x, y, z, title, icon));
        }
        lock (Sync)
        {
            Bookmarks.Clear();
            Bookmarks.AddRange(list);
            BookmarkSlots = slots;
            BookmarkVersion++;
        }
    }

    /// <summary>Party matching rooms (ListPartyWaiting 0x9C 'cdd' page, count, rows 'dSddddSd' + members 'dS').</summary>
    public List<(int Id, string Title, int Location, int MinLevel, int MaxLevel, int MaxMembers, string Leader, List<string> Members)> PartyRooms { get; } = new();
    public int PartyRoomsVersion, PartyRoomsPage;

    public void OnPartyRooms(byte[] body)
    {
        var r = new PacketReader(body, 1);
        int page = r.D(), count = r.D();
        var rooms = new List<(int, string, int, int, int, int, string, List<string>)>();
        for (int i = 0; i < count && r.Left > 0; i++)
        {
            int id = r.D();
            string title = r.S();
            int loc = r.D(), min = r.D(), max = r.D(), limit = r.D();
            string leader = r.S();
            int n = r.D();
            var members = new List<string>();
            for (int k = 0; k < n; k++) { r.D(); members.Add(r.S()); }
            rooms.Add((id, title, loc, min, max, limit, leader, members));
        }
        lock (Sync)
        {
            PartyRooms.Clear();
            PartyRooms.AddRange(rooms);
            PartyRoomsPage = page;
            PartyRoomsVersion++;
        }
    }

    /// <summary>PetDelete (0xB7): c, d type, d id - the summon is gone (unsummoned, dead and gone).</summary>
    public void OnPetDelete(byte[] body)
    {
        var r = new PacketReader(body);
        r.C(); r.D();
        int oid = r.D();
        lock (Sync)
        {
            if (oid == MyPet) MyPet = 0;
            Objects.Remove(oid);
        }
    }

    private WorldObject Obj(int oid, ObjectKind kind)
    {
        if (!Objects.TryGetValue(oid, out var o))
        {
            o = new WorldObject { ObjectId = oid, Kind = kind };
            Objects[oid] = o;
        }
        return o;
    }

    private static int I(Dictionary<string, object> f, string key) => (int)(Protocol.AsLong(f.GetValueOrDefault(key)) ?? 0);

    /// <summary>Stable GF/GoD UserInfo head: dddd X/Y/Z/Vehicle, d ObjectId, S Name. Used when the schema is !Ok.</summary>
    private void ApplyUserInfoHead(byte[] raw)
    {
        if (raw.Length < 22 || raw[0] != 0x32) return;
        try
        {
            var r = new PacketReader(raw, 1);
            int x = r.D(), y = r.D(), z = r.D();
            r.D(); // vehicle
            int oid = r.D();
            string name = r.S();
            if (Me.ObjectId == 0) Me.ObjectId = oid;
            if (string.IsNullOrEmpty(Me.Name) && name.Length > 0) Me.Name = name;
            if (Me.X == 0 && Me.Y == 0) { Me.X = x; Me.Y = y; Me.Z = z; }
        }
        catch (Exception) { /* keep whatever Protocol decoded */ }
    }

    /// <summary>Debug sink (watch mode on the PC): packets that failed to decode and servitor packets.</summary>
    public static Action<string>? DebugLog;

    public void OnPacket(Packet p)
    {
        if (p.Name.Contains("Quest", StringComparison.OrdinalIgnoreCase)) DebugLog?.Invoke($"quest packet {p.Name}");
        if (DebugLog is not null && (!p.Ok || p.Name is "PetInfo" or "PetStatusUpdate"))
            DebugLog($"{p.Opcode} {p.Name} ok={p.Ok} {p.Error} " + string.Join(" ", p.Fields.Select(kv => $"{kv.Key}={kv.Value}")));
        if (p.Raw.Length > 2 && p.Raw[0] == 0x7B)
        {
            // ShowBoard: c window (1 show, 0 close), then UTF-16 strings: 8 top button bypasses (home, favorites, region,
            // clan, memo, mail, friends, add favorite) and the page in up to three parts "101"+html, "102"+html,
            // "103"+html; the client joins them and shows the page at "103".
            var strs = new List<string>();
            int i = 2;
            while (i + 1 < p.Raw.Length)
            {
                int start = i;
                while (i + 1 < p.Raw.Length && (p.Raw[i] != 0 || p.Raw[i + 1] != 0)) i += 2;
                strs.Add(System.Text.Encoding.Unicode.GetString(p.Raw, start, i - start));
                i += 2;
            }
            lock (Sync)
            {
                if (p.Raw[1] == 0) { Board = ("", Board.Version + 1); BoardOpen = false; return; }
                if (strs.Count >= 8) BoardButtons = strs.Take(8).ToArray();
                // a page is either one packet (the server's own menu, send mode 2) or three parts "101", "102",
                // "103" (CParseHTML::SendHTML); the parts are joined and shown at 103
                string page = strs.Count > 8 ? strs[8] : "";
                static string Body(string s) => s.Length > 3 && s[3] == '' ? s[4..] : s[3..];
                if (page.StartsWith("101")) _boardParts = Body(page);
                else if (page.StartsWith("102")) _boardParts += Body(page);
                else if (page.StartsWith("103"))
                {
                    _boardParts += Body(page);
                    BoardOpen = true;
                    Board = (_boardParts, Board.Version + 1);
                }
                else if (page.Length > 0)
                {
                    BoardOpen = true;
                    Board = (page, Board.Version + 1);
                }
            }
            return;
        }
        // ExQuestNpcLogList (FE:C5 'chdcb': quest, count, rows d npc, c type, d kills): the monsters of a hunting quest, raw
        if (p.Raw.Length >= 8 && p.Raw[0] == 0xFE && p.Raw[1] == 0xC5 && p.Raw[2] == 0x00)
        {
            int quest = BitConverter.ToInt32(p.Raw, 3), count = p.Raw[7];
            var npcs = new HashSet<int>();
            for (int i = 0, at = 8; i < count && at + 9 <= p.Raw.Length; i++, at += 9) npcs.Add(BitConverter.ToInt32(p.Raw, at));
            DebugLog?.Invoke($"quest {quest} hunts: {string.Join(",", npcs)} (len {p.Raw.Length}, count byte {count}) hex {Convert.ToHexString(p.Raw, 0, Math.Min(p.Raw.Length, 48))}");
            lock (Sync) QuestHunts[quest] = npcs;
            return;
        }
        // GF87 classic NPC BuyList 0x07 / SellList 0x06 (Grabner etc.): not ExBuySellList FE B7
        if (p.Raw.Length > 1 && p.Raw[0] == 0x07)
        {
            lock (Sync) Market.OnClassicBuyList(p.Raw, DebugLog);
            return;
        }
        if (p.Raw.Length > 1 && p.Raw[0] == 0x06)
        {
            lock (Sync) Market.OnClassicSellList(p.Raw, DebugLog);
            return;
        }
        // NPC shop (ExBuySellList of this server): its own layout, read raw
        if (p.Raw.Length > 7 && p.Raw[0] == 0xFE && p.Raw[1] == 0xB7 && p.Raw[2] == 0x00)
        {
            DebugLog?.Invoke($"shop packet len={p.Raw.Length} hex={Convert.ToHexString(p.Raw, 0, Math.Min(p.Raw.Length, 120))}");
            lock (Sync) Market.OnShop(p.Raw, DebugLog);
            return;
        }
        // ChooseInventoryItem 0x7C: enchant scroll (959…) — open bag pick mode
        if (p.Name == "ChooseInventoryItem" || (p.Raw.Length >= 5 && p.Raw[0] == 0x7C))
        {
            int scroll = p.Ok ? I(p.Fields, "Scroll") : (p.Raw.Length >= 5 ? BitConverter.ToInt32(p.Raw, 1) : 0);
            lock (Sync)
            {
                ItemEnchantScroll = scroll;
                ItemEnchantTarget = 0;
                ItemEnchantOpen = scroll != 0;
                ItemEnchantVersion++;
            }
            DebugLog?.Invoke($"ChooseInventoryItem scroll={scroll}");
            return;
        }
        // Item EnchantResult 0x87
        if (p.Name == "EnchantResult" || (p.Raw.Length >= 5 && p.Raw[0] == 0x87 && p.Name != "ExEnchantSkillResult"))
        {
            try
            {
                var r = new PacketReader(p.Raw);
                r.C();
                int outcome = r.D(), item = r.Left >= 4 ? r.D() : 0;
                long count = r.Left >= 8 ? r.Q() : 0;
                lock (Sync)
                {
                    ItemEnchantResult = (outcome, item, count, ItemEnchantResult.Version + 1);
                    ItemEnchantOpen = false;
                    ItemEnchantTarget = 0;
                    ItemEnchantVersion++;
                }
                DebugLog?.Invoke($"EnchantResult outcome={outcome} item={item} count={count}");
            }
            catch (Exception e) { DebugLog?.Invoke("EnchantResult " + e.Message); }
            return;
        }
        // GF MultiSellList (S→C 0xD0): schema decode; open the exchange window
        if (p.Name == "MultiSellList")
        {
            if (!p.Ok)
                DebugLog?.Invoke($"MultiSellList fail {p.Error} len={p.Raw.Length}");
            else
            {
                lock (Sync) Market.OnMultiSell(p);
                DebugLog?.Invoke($"MultiSellList id={Market.MultiSellListId} entries={Market.MultiSell.Count} page={Market.MultiSellPage}");
            }
            return;
        }
        // party windows: the members' fields come first, a tail the schema does not know must not drop the member
        if (p.Raw.Length > 0 && p.Raw[0] is 0x14 or 0x1A or 0x1B or 0x1C or 0x53 or 0x82 or 0xA0 or 0xA1 or 0xBD or 0xBE or 0xDE)
        {
            lock (Sync) if (Market.OnRaw(p.Raw)) return;
        }
        if (p.Raw.Length > 20 && p.Raw[0] == 0x5A && !p.Ok)
        {
            // PledgeShowMemberListAll of this server: d subunit, d pledge, d unit, S name, S leader, some ints / an
            // alliance name (the count differs from the schema), d member count, members (S name, d level, d class,
            // d sex, d race, d object id, d sponsor): the count is found where the members fill the rest exactly
            lock (Sync) ParsePledgeMembers(p.Raw);
            return;
        }
        if (p.Name.Contains("Post", StringComparison.OrdinalIgnoreCase)) DebugLog?.Invoke($"post packet {p.Name} len={p.Raw.Length} hex={Convert.ToHexString(p.Raw, 0, Math.Min(p.Raw.Length, 160))}");
        // mail comes in the HF form (L2Server ReplyLoadReceivedPostList / ReplyOpenPost), read by the server's format
        if (p.Name is "ExShowReceivedPostList" or "ExShowSentPostList" or "ExReplyReceivedPost" or "ExReplySentPost")
        {
            try { lock (Sync) OnHfMail(p.Name, p.Raw); return; }
            catch (Exception e)
            {
                AttackLog?.Invoke($"{DateTime.Now:HH:mm:ss.fff} mail {p.Name} {e.Message} len={p.Raw.Length} hex={Convert.ToHexString(p.Raw)}");
                lock (Sync) MailLists = ($"{p.Name}: {e.Message}", MailLists.Version + 1);
            }
        }
        // GF87: allow partial decode through for the enter-world critical set. Schemas are CT2-aligned,
        // but leftover/short still happens on server variants — dropping them leaves an empty world.
        if (!p.Ok)
        {
            bool allowPartial = p.Name is "Say2" or "UserInfo" or "ItemList" or "InventoryUpdate"
                or "SkillList" or "NpcInfo" or "CharInfo" or "ShortCutInit" or "StatusUpdate"
                or "AbnormalStatusUpdate" or "QuestList" or "NpcHtmlMessage" or "ExNpcQuestHtmlMessage"
                or "MagicSkillUse" or "BuyList" or "SellList" or "ChooseInventoryItem" or "EnchantResult";
            if (!allowPartial && !(p.Name.StartsWith("PartySmallWindow") && p.Fields.ContainsKey("Object ID")))
                return;
            if (allowPartial && p.Name is not "Say2" and not "UserInfo")
                DebugLog?.Invoke($"{p.Name} layout mismatch ({p.Error}); applying partial fields");
        }
        var f = p.Fields;
        lock (Sync)
        {
            switch (p.Name)
            {
                case "RelationChanged":
                    // per actor: relation bits (2 = guilty: flagged, 4 = chaotic), attackable, karma ("Reputation"), in PvP
                    foreach (var row in p.FirstList())
                    {
                        int oid = I(row, "Actor OID"), relation = I(row, "Relationship"), karma = I(row, "Reputation");
                        bool flagged = (relation & 2) != 0, enemy = I(row, "Attackable") != 0;
                        if (oid == Me.ObjectId) { Me.SetPvpFlag(flagged ? Math.Max(1, Me.PvpFlag) : 0); Me.Karma = karma; }
                        else if (Objects.TryGetValue(oid, out var ro) && ro.Kind == ObjectKind.Player)
                        {
                            ro.SetPvpFlag(flagged ? Math.Max(1, ro.PvpFlag) : 0);
                            ro.Karma = karma;
                            ro.Attackable = enemy;
                        }
                    }
                    break;
                case "UserInfo":
                    MeInfo = new Dictionary<string, object>(f);
                    Me.ObjectId = I(f, "Object ID");
                    Me.Name = p.Str("Name");
                    Me.Level = I(f, "Level");
                    Me.X = I(f, "X"); Me.Y = I(f, "Y"); Me.Z = I(f, "Z");
                    Me.Hp = I(f, "HP"); Me.MaxHp = I(f, "Max HP");
                    Me.Mp = I(f, "MP"); Me.MaxMp = I(f, "Max MP");
                    Me.Cp = I(f, "CP"); Me.MaxCp = I(f, "Max CP");
                    // GF layout mismatch used to leave Max MP=0 while MP came from StatusUpdate.
                    if (Me.MaxMp <= 0 && Me.Mp > 0) Me.MaxMp = Me.Mp;
                    if (Me.MaxHp <= 0 && Me.Hp > 0) Me.MaxHp = Me.Hp;
                    if (Me.MaxCp <= 0 && Me.Cp > 0) Me.MaxCp = Me.Cp;
                    Me.Sp = I(f, "SP"); Me.Xp = p.Long("XP");
                    Me.Class = I(f, "Class"); Me.Race = I(f, "Race"); Me.Sex = I(f, "Sex");
                    // Class is after the NetPro doubles; fall back to Base class if the width was wrong.
                    if (Me.Class is < 0 or > 200) Me.Class = I(f, "Base class");
                    Me.FullRunSpeed = Math.Max(1, I(f, "Run speed") * Math.Max(0.1, p.Dbl("Move mult")));
                    Me.WalkSpeed = Math.Max(1, I(f, "Walk speed") * Math.Max(0.1, p.Dbl("Move mult")));
                    Me.RunSpeed = Me.Running ? Me.FullRunSpeed : Me.WalkSpeed;
                    Me.SetPvpFlag(I(f, "PvP flag")); Me.Karma = I(f, "Karma");
                    Me.StoreType = I(f, "Private store");
                    if (Me.StoreType == 0) Me.StoreMsg = "";
                    if (!p.Ok)
                    {
                        // Partial GF decode: still seed coords/name from the stable head when missing.
                        ApplyUserInfoHead(p.Raw);
                        DebugLog?.Invoke($"UserInfo layout mismatch ({p.Error}); entered with partial fields");
                    }
                    InWorld.Set();
                    break;
                case "StatusUpdate":
                {
                    int oid = I(f, "Object ID");
                    foreach (var row in p.FirstList())
                    {
                        if (!Attr.TryGetValue(Protocol.AsLong(row.GetValueOrDefault("Attribute")) ?? 0, out var attr)) continue;
                        long value = Protocol.AsLong(row.GetValueOrDefault("Value")) ?? 0;
                        if (oid == Me.ObjectId)
                        {
                            switch (attr)
                            {
                                case "level": Me.Level = (int)value; break;
                                case "xp": Me.Xp = value; break;
                                case "hp": Me.Hp = value; break;
                                case "max_hp": Me.MaxHp = value; break;
                                case "mp": Me.Mp = value; break;
                                case "max_mp": Me.MaxMp = value; break;
                                case "cp": Me.Cp = value; break;
                                case "max_cp": Me.MaxCp = value; break;
                                case "sp": Me.Sp = value; break;
                            }
                        }
                        else if (Objects.TryGetValue(oid, out var o))
                        {
                            if (attr == "hp") o.Hp = value;
                            if (attr == "max_hp") o.MaxHp = value;
                        }
                    }
                    break;
                }
                case "NpcInfo":
                {
                    var o = Obj(I(f, "Object ID"), ObjectKind.Npc);
                    o.Template = I(f, "NPC ID");
                    o.Name = p.Str("Name");
                    if (o.Name.Length == 0) { o.Name = Names.Npc(o.Template); o.NameFromTable = true; }
                    o.Title = p.Str("Title");
                    o.Level = Names.NpcLevel(o.Template);
                    o.X = o.DestX = I(f, "X"); o.Y = o.DestY = I(f, "Y"); o.Z = o.DestZ = I(f, "Z");
                    o.Heading = I(f, "Heading");
                    o.Moving = false;
                    o.Attackable = I(f, "Attackable") != 0;
                    // Dead is a bool byte after the move-mult doubles; only trust 0/1 (shifted reads looked "dead").
                    o.Dead = I(f, "Dead") == 1;
                    o.Hp = I(f, "HP"); o.MaxHp = I(f, "Max HP");
                    if (o.Dead && o.MaxHp > 0 && o.Hp > 0) o.Dead = false;
                    o.Abnormal = Protocol.AsLong(f.GetValueOrDefault("Abnormal")) ?? Protocol.AsLong(f.GetValueOrDefault("Abnormal effect")) ?? 0;
                    o.Special = Protocol.AsLong(f.GetValueOrDefault("Special effect")) ?? 0;
                    o.Team = I(f, "Team");
                    o.CollisionRadius = Math.Max(4, p.Dbl("Collision radius"));
                    o.CollisionHeight = Math.Max(8, p.Dbl("Collision height"));
                    { double mult = Math.Max(0.1, p.Dbl("Move mult")); o.SetSpeeds(I(f, "Run speed") * mult, I(f, "Walk speed") * mult, !f.ContainsKey("Running") || I(f, "Running") != 0); }
                    break;
                }
                case "CharInfo":
                {
                    var o = Obj(I(f, "Object ID"), ObjectKind.Player);
                    o.Name = p.Str("Name");
                    o.Title = p.Str("Title");
                    o.X = o.DestX = I(f, "X"); o.Y = o.DestY = I(f, "Y"); o.Z = o.DestZ = I(f, "Z");
                    o.Heading = I(f, "Heading");
                    o.Moving = false;
                    o.Dead = I(f, "Dead") == 1;
                    o.Template = I(f, "Class");
                    o.Race = I(f, "Race"); o.Sex = I(f, "Sex"); o.BaseClass = I(f, "Base class");
                    // Class sits after the NetPro doubles; a bad float width used to flip mystic/fighter bodies on every CharInfo.
                    if (o.Template is < 0 or > 200) o.Template = o.BaseClass;
                    o.Agathion = I(f, "Agathion"); o.WeaponEnchant = I(f, "Weapon enchant");
                    o.Abnormal = (Protocol.AsLong(f.GetValueOrDefault("Abnormal")) ?? 0) & AbnormalVisualMask;
                    o.Hero = f.Where(kv => kv.Key.StartsWith("Hero")).Any(kv => (Protocol.AsLong(kv.Value) ?? 0) != 0);
                    o.Special = (Protocol.AsLong(f.GetValueOrDefault("Special effect")) ?? 0) & SpecialVisualMask;
                    o.Team = I(f, "Team");
                    if (o.Team is < 0 or > 2) o.Team = 0;
                    o.CursedLevel = I(f, "Cursed weapon");
                    if (o.CursedLevel is < 0 or > 15) o.CursedLevel = 0;
                    o.Noble = I(f, "Noble") != 0;
                    o.SetPvpFlag(I(f, "PvP flag")); o.Karma = I(f, "Karma");
                    o.HairStyle = I(f, "Hair style"); o.HairColor = I(f, "Hair color"); o.Face = I(f, "Face");
                    if (f.GetValueOrDefault("Paperdoll item") is List<object> doll)
                        o.Paperdoll = doll.Select(v => (int)(Protocol.AsLong(v) ?? 0)).ToArray();
                    o.CollisionRadius = Math.Max(4, p.Dbl("Collision radius"));
                    o.CollisionHeight = Math.Max(8, p.Dbl("Collision height"));
                    // Bad float decode used to yield tiny heights → nameplate under the model.
                    if (o.CollisionHeight < 16) o.CollisionHeight = 23;
                    { double mult = Math.Max(0.1, p.Dbl("Move mult")); o.SetSpeeds(I(f, "Run speed") * mult, I(f, "Walk speed") * mult, !f.ContainsKey("Running") || I(f, "Running") != 0); }
                    // a seller sits in his store
                    o.StoreType = I(f, "Private store");
                    if (o.StoreType == 0) o.StoreMsg = "";
                    // Standing is a bool after the doubles; only 0 means sit (garbage != 0 used to look seated).
                    if (f.ContainsKey("Standing"))
                    {
                        int standing = I(f, "Standing");
                        o.Sitting = standing == 0;
                        if (standing is not (0 or 1)) o.Sitting = false;
                    }
                    if (o.StoreType != 0) o.Sitting = true;
                    break;
                }
                case "SpawnItem":
                {
                    var o = Obj(I(f, "Item OID"), ObjectKind.Item);
                    o.Template = I(f, "Item"); o.Count = p.Long("Amount"); o.Name = Names.Item(o.Template);
                    o.X = o.DestX = I(f, "Location X"); o.Y = o.DestY = I(f, "Location Y"); o.Z = o.DestZ = I(f, "Location Z");
                    break;
                }
                case "DropItem":
                {
                    var o = Obj(I(f, "Item OID"), ObjectKind.Item);
                    o.Template = I(f, "Item"); o.Count = p.Long("Amount"); o.Name = Names.Item(o.Template);
                    o.X = o.DestX = I(f, "Destination X"); o.Y = o.DestY = I(f, "Destination Y"); o.Z = o.DestZ = I(f, "Destination Z");
                    break;
                }
                case "GetItem":
                    Objects.Remove(I(f, "Item OID"));
                    break;
                case "DeleteObject":
                {
                    int oid = I(f, "OID");
                    Objects.Remove(oid);
                    if (oid == Me.Target) { Me.Target = 0; Changed?.Invoke("target", 0); }
                    break;
                }
                case "MoveToLocation":
                {
                    int oid = I(f, "Actor OID");
                    int dx = I(f, "Destination X"), dy = I(f, "Destination Y"), dz = I(f, "Destination Z");
                    int cx = I(f, "Current X"), cy = I(f, "Current Y"), cz = I(f, "Current Z");
                    if (oid == Me.ObjectId)
                    {
                        Me.X = cx; Me.Y = cy; Me.Z = cz;
                        Me.DestX = dx; Me.DestY = dy; Me.DestZ = dz;
                        Me.Moving = true; Me.MoveStarted = DateTime.UtcNow;
                    }
                    else if (Objects.TryGetValue(oid, out var o))
                    {
                        // the next leg of a route: go on from where it is drawn when that is near the server's point,
                        // instead of jumping back (the server's "current" lags behind the drawn position a little)
                        var (px, py, pz) = Interpolate(o.X, o.Y, o.Z, o.DestX, o.DestY, o.DestZ, o.Moving, o.MoveStarted, o.RunSpeed);
                        CorrectGait(o, px, py, cx, cy);
                        bool near = o.Moving && (px - cx) * (px - cx) + (py - cy) * (py - cy) < 120.0 * 120.0;
                        o.X = near ? (int)px : cx; o.Y = near ? (int)py : cy; o.Z = near ? (int)pz : cz;
                        o.DestX = dx; o.DestY = dy; o.DestZ = dz;
                        o.Moving = true; o.MoveStarted = DateTime.UtcNow;
                    }
                    break;
                }
                case "MoveToPawn":
                {
                    // moving toward a creature (talk, attack, follow): run to the target's position, stopping at the
                    // follow distance, like a move to a location
                    int oid = I(f, "Follower OID");
                    int cx = I(f, "Current follower X"), cy = I(f, "Current follower Y"), cz = I(f, "Current follower Z");
                    int tx = I(f, "Current target X"), ty = I(f, "Current target Y"), tz = I(f, "Current target Z");
                    double len = Math.Sqrt((double)(tx - cx) * (tx - cx) + (double)(ty - cy) * (ty - cy));
                    double stop = Math.Max(0, Math.Min(len, I(f, "Follow distance")));
                    int dx = len > 1 ? (int)(tx - (tx - cx) / len * stop) : cx, dy = len > 1 ? (int)(ty - (ty - cy) / len * stop) : cy;
                    WorldObject? who = oid == Me.ObjectId ? null : Objects.GetValueOrDefault(oid);
                    if (oid == Me.ObjectId)
                    {
                        Me.X = cx; Me.Y = cy; Me.Z = cz;
                        Me.DestX = dx; Me.DestY = dy; Me.DestZ = tz;
                        Me.Moving = true; Me.MoveStarted = DateTime.UtcNow;
                    }
                    else if (who is not null)
                    {
                        var (wx, wy, _) = Interpolate(who.X, who.Y, who.Z, who.DestX, who.DestY, who.DestZ, who.Moving, who.MoveStarted, who.RunSpeed);
                        CorrectGait(who, wx, wy, cx, cy);
                        who.X = cx; who.Y = cy; who.Z = cz;
                        who.DestX = dx; who.DestY = dy; who.DestZ = tz;
                        who.Moving = true; who.MoveStarted = DateTime.UtcNow;
                    }
                    break;
                }
                case "StopMove":
                case "ValidateLocation":
                    SetPos(I(f, "Actor OID"), I(f, "Location X"), I(f, "Location Y"), I(f, "Location Z"));
                    break;
                case "TeleportToLocation":
                {
                    int oid = I(f, "Actor OID");
                    SetPos(oid, I(f, "Destination X"), I(f, "Destination Y"), I(f, "Destination Z"));
                    if (oid == Me.ObjectId)
                    {
                        Teleports++;
                        InCombat.Clear();   // a teleport (restart in town too) ends combat; the server sends no stop then
                        Objects.Clear();
                        Changed?.Invoke("teleport", null);
                    }
                    break;
                }
                case "Die":
                {
                    // the dead are out of combat (no AutoAttackStop follows a death)
                    InCombat.Remove(I(f, "Object ID"));
                    if (Objects.TryGetValue(I(f, "Object ID"), out var fallen)) fallen.Fighting = false;
                    int oid = I(f, "Object ID");
                    if (oid == Me.ObjectId)
                    {
                        // Own Die: 'c d(object) d(village) d(clan hall) d(castle) d(siege camp) d(0) d(item) d(fortress)'.
                        var raw = p.Raw;
                        int D(int i) => raw.Length >= 1 + 4 * (i + 1) ? BitConverter.ToInt32(raw, 1 + 4 * i) : 0;
                        Me.CanVillage = raw.Length < 9 || D(1) != 0;
                        Me.CanClanHall = D(2) != 0; Me.CanCastle = D(3) != 0; Me.CanSiegeCamp = D(4) != 0;
                        Me.CanFixed = D(6) != 0; Me.CanFortress = D(7) != 0;
                        Me.Dead = true;
                        Changed?.Invoke("die", oid);
                    }
                    else if (Objects.TryGetValue(oid, out var o)) { o.Dead = true; o.Moving = false; }
                    break;
                }
                case "Revive":
                {
                    int oid = I(f, "Revived OID");
                    if (oid == Me.ObjectId) { Me.Dead = false; Changed?.Invoke("revive", oid); }
                    else if (Objects.TryGetValue(oid, out var o)) o.Dead = false;
                    break;
                }
                case "ExStorageMaxCount":
                    // the server's limits: private store cells grow with the trade skill (sell / buy)
                    StoreSellSlots = I(f, "Private sell");
                    StoreBuySlots = I(f, "Private buy");
                    break;
                case "ChangeWaitType":
                    if (I(f, "Actor OID") == Me.ObjectId) Me.Sitting = I(f, "Waiting mode") == 0;
                    else if (Objects.TryGetValue(I(f, "Actor OID"), out var sitter)) sitter.Sitting = I(f, "Waiting mode") == 0;
                    break;
                case "MyTargetSelected":
                    Me.Target = I(f, "Target OID");
                    Changed?.Invoke("target", Me.Target);
                    break;
                case "TargetUnselected":
                    if (I(f, "Canceller OID") == Me.ObjectId) { Me.Target = 0; Changed?.Invoke("target", 0); }
                    else if (Objects.TryGetValue(I(f, "Canceller OID"), out var cancel)) cancel.Target = 0;
                    break;
                case "TargetSelected":
                    if (Objects.TryGetValue(I(f, "Selector OID"), out var selector)) selector.Target = I(f, "Target OID");
                    break;
                case "Say2":
                {
                    // NetPro2: Talker S, Message d (sysmsg id), Message#2 S when id < 0.
                    string sender = p.Str("Talker");
                    string text = f.ContainsKey("Message#2") ? p.Str("Message#2")
                        : f.GetValueOrDefault("Message") is string ms ? ms
                        : "";
                    if (text.Length == 0 && Protocol.AsLong(f.GetValueOrDefault("Message")) is long smid && smid > 0)
                    {
                        var (resolved, color) = FormatSystemMessage?.Invoke((int)smid, new List<object>()) ?? ($"#{smid}", "#b09b79");
                        text = resolved;
                        if (I(f, "Talker OID") != 0 && Objects.TryGetValue(I(f, "Talker OID"), out var talker0) && sender.Length == 0) sender = talker0.Name;
                        // L2OFF GM "HTML: path.htm" admin spam — never show in chat.
                        if (sender.Equals("HTML", StringComparison.OrdinalIgnoreCase)) break;
                        var sysLine = new ChatLine(DateTime.Now, I(f, "Chat"), sender, text, color);
                        DebugLog?.Invoke($"say2 sysmsg {smid} from '{sender}': {text}");
                        Chat.Add(sysLine);
                        if (Chat.Count > 200) { Chat.RemoveAt(0); ChatRemoved++; }
                        Changed?.Invoke("chat", sysLine);
                        break;
                    }
                    if (I(f, "Talker OID") != 0 && Objects.TryGetValue(I(f, "Talker OID"), out var talker) && sender.Length == 0) sender = talker.Name;
                    // L2OFF GM "HTML: path.htm" admin notify spam.
                    if (sender.Equals("HTML", StringComparison.OrdinalIgnoreCase)) break;
                    var line = new ChatLine(DateTime.Now, I(f, "Chat"), sender, text);
                    DebugLog?.Invoke($"say2 type {line.Type} from '{sender}': {text} | raw {Convert.ToHexString(p.Raw, 0, Math.Min(p.Raw.Length, 60))}");
                    Chat.Add(line);
                    if (Chat.Count > 200) { Chat.RemoveAt(0); ChatRemoved++; }
                    Changed?.Invoke("chat", line);
                    break;
                }
                case "ItemList":
                    Inventory.Clear();
                    ItemRows.Clear();
                    foreach (var row in p.FirstList())
                    {
                        ItemRows[I(row, "Object ID")] = row;
                        Inventory[I(row, "Object ID")] = (I(row, "Item ID"), Protocol.AsLong(row.GetValueOrDefault("Count")) ?? 0, I(row, "Equipped") != 0);
                    }
                    break;
                case "ExQuestItemList":
                {
                    // the quest items come in a list of their own (not in ItemList): they sit in the same bag, their rows have Type2 3
                    foreach (var qoid in ItemRows.Where(kv => (Protocol.AsLong(kv.Value.GetValueOrDefault("Type2")) ?? 0) == 3).Select(kv => kv.Key).ToList())
                    {
                        ItemRows.Remove(qoid);
                        Inventory.Remove(qoid);
                    }
                    int added = 0;
                    foreach (var row in p.FirstList())
                    {
                        ItemRows[I(row, "Object ID")] = row;
                        Inventory[I(row, "Object ID")] = (I(row, "Item ID"), Protocol.AsLong(row.GetValueOrDefault("Count")) ?? 0, false);
                        added++;
                    }
                    DebugLog?.Invoke($"quest items: {added}");
                    break;
                }
                case "PledgeShowMemberListAll":
                    PledgeVersion++;
                    if (I(f, "Subunit") == 0)
                    {
                        PledgeName = p.Str("Name");
                        PledgeLeader = p.Str("Leader name");
                        PledgeLevel = I(f, "Level");
                        PledgeMembers.Clear();
                        foreach (var row in p.FirstList())
                            PledgeMembers.Add((row.GetValueOrDefault("Name") as string ?? "", I(row, "Level"), I(row, "Class"), I(row, "Member OID") != 0));
                    }
                    break;
                case "HennaInfo":
                {
                    var worn = new List<int>();
                    foreach (var row in p.FirstList()) if (I(row, "Henna") > 0) worn.Add(I(row, "Henna"));
                    Hennas = (Math.Max(0, I(f, "Available slots")), worn);
                    break;
                }
                case "ExSubjobInfo":
                    Subjobs.Clear();
                    foreach (var row in p.FirstList()) Subjobs.Add((I(row, "Slot number"), I(row, "Class"), I(row, "Level"), I(row, "Type")));
                    SubjobCurrent = I(f, "Current class");
                    break;
                case "QuestList":
                    Quests.Clear(); QuestsReceived = true;
                    foreach (var row in p.FirstList()) Quests.Add((I(row, "Quest"), I(row, "State")));
                    DebugLog?.Invoke("quest list: " + string.Join(", ", Quests.Select(q => $"{q.Quest}/{q.State}")));
                    if (p.Raw.Length >= 131) Array.Copy(p.Raw, p.Raw.Length - 128, QuestFlags = new byte[128], 0, 128);
                    break;
                case "MacroList":
                    foreach (var m in f.ContainsKey("Macro ID") ? new List<Dictionary<string, object>> { f } : p.FirstList())
                    {
                        int mid = I(m, "Macro ID");
                        if (mid == 0) continue;
                        var cmds = new List<MacroCmd>();
                        if (m.TryGetValue("list:cmd_cnt", out var rawCmds) && rawCmds is List<Dictionary<string, object>> cmdRows)
                        {
                            foreach (var c in cmdRows)
                            {
                                int type = I(c, "Type");
                                cmds.Add(type switch
                                {
                                    1 => new MacroCmd(1, I(c, "Skill"), 0, ""),
                                    3 => new MacroCmd(3, 0, 0, c.GetValueOrDefault("Command") as string ?? ""),
                                    4 => new MacroCmd(4, I(c, "Tab"), I(c, "Slot"), ""),
                                    6 => new MacroCmd(6, I(c, "Delay"), 0, ""),
                                    _ => new MacroCmd(type, I(c, "Skill"), I(c, "Tab"), c.GetValueOrDefault("Command") as string ?? ""),
                                });
                            }
                        }
                        Macros[mid] = (m.GetValueOrDefault("Name") as string ?? "", m.GetValueOrDefault("Acronym") as string ?? "", I(m, "Icon"), cmds);
                    }
                    break;
                case "AbnormalStatusUpdate":
                    Effects.Clear();
                    foreach (var row in p.FirstList())
                    {
                        int left = I(row, "Time left");
                        Effects.Add((I(row, "Skill"), I(row, "Level"), left < 0 ? DateTime.MaxValue : DateTime.Now.AddSeconds(left)));
                    }
                    break;
                case "ChangeMoveType":
                    if (I(f, "Actor OID") == Me.ObjectId)
                    {
                        Me.Running = I(f, "Movement mode") != 0;
                        Me.RunSpeed = Me.Running ? Me.FullRunSpeed : Me.WalkSpeed;
                    }
                    else if (Objects.TryGetValue(I(f, "Actor OID"), out var mover)) mover.SetSpeeds(mover.FullRunSpeed, mover.WalkSpeed, I(f, "Movement mode") != 0);
                    break;
                case "ClientSetTime":
                    GameMinutes = I(f, "Game time since server start") % 1440;
                    GameTimeSpeed = Math.Max(1, I(f, "Game time speed multiplier"));
                    GameTimeAt = DateTime.UtcNow;
                    break;
                case "ShowBoard":
                {
                    string html = "";
                    foreach (var v in f.Values) if (v is string s && s.Length > html.Length) html = s;
                    if (f.GetValueOrDefault("Board item") is List<object> items)
                        foreach (var v in items) if (v is string s && s.Length > html.Length) html = s;
                    if (html.Length > 0) Board = (html, Board.Version + 1);
                    break;
                }
                case "PetInfo":
                {
                    // our server sends the HF form (type, object id, NPC class + 1000000, attackable...), which the 414
                    // names "Summon OID", "Pet OID", "Servitor": the class is the field holding an NPC id
                    int petOid = I(f, "Pet OID"), servitor = I(f, "Servitor");
                    bool hfForm = petOid >= 1000000 && servitor < 1000000;
                    int oid = I(f, "Summon OID") != 0 ? I(f, "Summon OID") : petOid;
                    if (oid == 0) break;
                    var o = Obj(oid, ObjectKind.Npc);
                    o.Template = hfForm ? petOid : servitor;
                    o.Name = p.Str("Name");
                    if (o.Name.Length == 0) { o.Name = Names.Npc(o.Template); o.NameFromTable = true; }
                    o.Title = p.Str("Title");
                    o.X = o.DestX = I(f, "Location X"); o.Y = o.DestY = I(f, "Location Y"); o.Z = o.DestZ = I(f, "Location Z");
                    o.Heading = I(f, "Heading");
                    o.Moving = false;
                    o.Attackable = I(f, "Attackable") != 0;
                    o.Dead = I(f, "Lying dead") == 1;
                    o.Hp = I(f, "Current HP"); o.MaxHp = I(f, "Maximum HP");
                    if (o.Dead && o.MaxHp > 0 && o.Hp > 0) o.Dead = false;
                    o.Level = I(f, "Level");
                    o.CollisionRadius = Math.Max(4, p.Dbl("Collision radius"));
                    o.CollisionHeight = Math.Max(8, p.Dbl("Collision height"));
                    { double mult = Math.Max(0.1, p.Dbl("Movement speed multiplier")); o.SetSpeeds(I(f, "Running speed (on ground)") * mult, I(f, "Walking speed (on ground)") * mult, true); }
                    break;
                }
                case "ExShowReceivedPostList":
                case "ExShowSentPostList":
                {
                    bool sent = p.Name == "ExShowSentPostList";
                    var list = sent ? MailSent : MailInbox;
                    list.Clear();
                    foreach (var row in p.FirstList())
                        list.Add((I(row, "ID"), row.GetValueOrDefault("Subject") as string ?? "",
                            (sent ? row.GetValueOrDefault("Recipient") : row.GetValueOrDefault("Sender")) as string ?? "",
                            I(row, "Unread") != 0, I(row, "Had attachment(s)") != 0));
                    MailVersion++;
                    break;
                }
                case "ExReplyReceivedPost":
                case "ExReplySentPost":
                {
                    var items = new List<(int, long)>();
                    foreach (var row in p.FirstList()) items.Add((I(row, "Item"), Protocol.AsLong(row.GetValueOrDefault("Quantity")) ?? 0));
                    MailOpen = (I(f, "ID"), p.Name == "ExReplySentPost", p.Str(p.Name == "ExReplySentPost" ? "Recipient" : "Recipient"),
                        p.Str("Subject"), p.Str("Message"), items, MailOpen.Version + 1);
                    MailVersion++;
                    break;
                }
                case "ExNoticePostArrived":
                    MailArrived++;
                    break;
                case "ExNoticePostSent":
                    MailSentNotice++;
                    break;
                case "PledgePowerGradeList":
                    PledgeGrades.Clear();
                    foreach (var row in p.FirstList()) PledgeGrades[I(row, "Ranking")] = I(row, "Members");
                    PledgeVersion++;
                    break;
                case "ManagePledgePower":
                    PledgeGradePrivileges[I(f, "Ranking")] = I(f, "Privileges");
                    PledgeVersion++;
                    break;
                case "ExPutItemResultForVariationMake":
                    Augment = Augment with { ItemOk = I(f, "Item accepted") != 0, Version = Augment.Version + 1 };
                    break;
                case "ExPutIntensiveResultForVariationMake":
                    Augment = Augment with { GemItem = I(f, "Required gemstone"), GemCount = Protocol.AsLong(f.GetValueOrDefault("Required quantity")) ?? 0, Version = Augment.Version + 1 };
                    break;
                case "ExPutCommissionResultForVariationMake":
                    Augment = Augment with { GemsOk = true, Version = Augment.Version + 1 };
                    break;
                case "ExVariationResult":
                    Augment = Augment with { Result = I(f, "Success") != 0 ? 1 : -1, Effect1 = I(f, "Augmentation effect (1)"), Effect2 = I(f, "Augmentation effect (2)"), Version = Augment.Version + 1 };
                    break;
                case "ExPutItemResultForVariationCancel":
                    Augment = Augment with { CancelPrice = Protocol.AsLong(f.GetValueOrDefault("Removal price")) ?? 0, Version = Augment.Version + 1 };
                    break;
                case "ExVariationCancelResult":
                    Augment = Augment with { Result = I(f, "Success") != 0 ? 2 : -2, Version = Augment.Version + 1 };
                    break;
                case "AcquireSkillList":
                {
                    var rows = new List<(int, int, int, long, bool)>();
                    foreach (var row in p.FirstList())
                        rows.Add((I(row, "Skill"), I(row, "Level"), I(row, "Max level"), Protocol.AsLong(row.GetValueOrDefault("Required SP")) ?? 0, I(row, "Requires items") != 0));
                    Learn = (I(f, "List type"), rows, Learn.Version + 1);
                    break;
                }
                case "PlaySound":
                    Sounds.Add((p.Str("File"), I(f, "Type"), I(f, "3D (bind to object)") != 0 ? I(f, "Source OID") : 0, I(f, "Location X"), I(f, "Location Y"), I(f, "Location Z")));
                    break;
                case "ExAutoSoulShot":
                    if (I(f, "Enabled") != 0) AutoShots.Add(I(f, "Shot")); else AutoShots.Remove(I(f, "Shot"));
                    break;
                case "ExVitalityPointInfo":
                    Vitality = I(f, "Vitality");
                    break;
                case "ExBR_PremiumState":
                    if (I(f, "Actor OID") == Me.ObjectId) Premium = I(f, "Active") != 0;
                    break;
                case "L2FriendList":
                case "FriendList":
                    Friends.Clear();
                    foreach (var row in p.FirstList())
                        if (row.GetValueOrDefault("Name") is string fn && fn.Length > 0)
                            Friends[fn] = (I(row, "Online") != 0, I(row, "Level"), I(row, "Class"));
                    DebugLog?.Invoke($"friend list: {Friends.Count} friends, {Friends.Values.Count(x => x.Online)} online; first row: " +
                        string.Join(", ", p.FirstList().Take(1).SelectMany(rw => rw.Select(kv => $"{kv.Key}={kv.Value}"))));
                    break;
                case "L2Friend":
                    if (p.Str("Name") is { Length: > 0 } fname)
                    {
                        if (I(f, "Action") == 3) Friends.Remove(fname);
                        else Friends[fname] = (I(f, "Online") != 0, Friends.GetValueOrDefault(fname).Level, Friends.GetValueOrDefault(fname).Class);
                    }
                    break;
                case "L2FriendStatus":
                    DebugLog?.Invoke($"friend status: {p.Str("Name")} online={I(f, "Online")}");
                    if (p.Str("Name") is { Length: > 0 } sname && Friends.TryGetValue(sname, out var fr)) Friends[sname] = (I(f, "Online") != 0, fr.Level, fr.Class);
                    break;
                case "FriendAddRequest":
                    Invite = ("friend", p.Str("Invitor name"), Invite.Version + 1);
                    break;
                case "TradeRequest":
                    Invite = ("trade", Objects.TryGetValue(I(f, "Requestor OID"), out var trader) ? trader.Name : "?", Invite.Version + 1);
                    break;
                case "AskJoinPledge":
                    Invite = ("clan", p.Str("Pledge name"), Invite.Version + 1);
                    break;
                case "AskJoinParty":
                    PartyInvite = (p.Str("Invitor name"), PartyInvite.Version + 1);
                    DebugLog?.Invoke($"party: invitation from {PartyInvite.From}");
                    break;
                case "PartySmallWindowAll":
                    PartyLeader = I(f, "Leader ID");
                    Party.Clear();
                    foreach (var row in p.FirstList()) UpdateMember(row);
                    DebugLog?.Invoke($"party: {Party.Count} members, leader {PartyLeader}");
                    break;
                case "PartySmallWindowAdd":
                case "PartySmallWindowUpdate":
                    UpdateMember(f);
                    break;
                case "PartySmallWindowDelete":
                    Party.Remove(I(f, "Member OID"));
                    PartyEffects.Remove(I(f, "Member OID"));
                    break;
                case "PartySmallWindowDeleteAll":
                    Party.Clear();
                    PartyEffects.Clear();
                    break;
                case "PartySpelled":
                {
                    var list = new List<(int, int, DateTime)>();
                    foreach (var row in p.FirstList())
                    {
                        int left = I(row, "Time left");
                        list.Add((I(row, "Skill"), I(row, "Level"), left <= 0 ? DateTime.MaxValue : DateTime.Now.AddSeconds(left)));
                    }
                    PartyEffects[I(f, "Member OID")] = list;
                    break;
                }
                case "ExNpcQuestHtmlMessage":   // the page of a quest (the "Quest" button of an NPC): shown like any dialog page
                case "NpcHtmlMessage":
                    Dialog = (I(f, "NPC OID"), p.Str("Message"), Dialog.Version + 1);
                    break;
                case "ShortCutInit":
                    Shortcuts.Clear();
                    foreach (var row in p.FirstList())
                    {
                        int type = I(row, "Type");
                        int id = type switch
                        {
                            1 => I(row, "Item object"), 2 => I(row, "Skill ID"), 3 => I(row, "Action"), 4 => I(row, "Macro"), _ => 0,
                        };
                        Shortcuts[I(row, "Slot")] = new Shortcut(type, id, I(row, "Level"));
                    }
                    break;
                case "ShortCutRegister":
                {
                    int type = I(f, "Type");
                    int id = type switch { 1 => I(f, "Item OID"), 2 => I(f, "Skill"), 3 => I(f, "Action"), 4 => I(f, "Macro ID"), _ => 0 };
                    Shortcuts[I(f, "Slot")] = new Shortcut(type, id, I(f, "Level"));
                    break;
                }
                case "ShortCutDelete":
                    Shortcuts.Remove(I(f, "Slot"));
                    break;
                case "InventoryUpdate":
                    foreach (var row in p.FirstList())
                    {
                        int oid = I(row, "Object ID");
                        if (I(row, "Change") == 3) { Inventory.Remove(oid); ItemRows.Remove(oid); continue; }
                        AttackLog?.Invoke($"{DateTime.Now:HH:mm:ss.fff} invupd oid={oid} item={I(row, "Item ID")} change={I(row, "Change")} equipped={I(row, "Equipped")} body={I(row, "Body part"):X} enchant={I(row, "Enchant")} was={(ItemRows.TryGetValue(oid, out var old) ? $"{I(old, "Equipped")}/{I(old, "Body part"):X}/{I(old, "Enchant")}" : "-")}");
                        ItemRows[oid] = row;
                        Inventory[oid] = (I(row, "Item ID"), Protocol.AsLong(row.GetValueOrDefault("Count")) ?? 0, I(row, "Equipped") != 0);
                    }
                    break;
                case "Attack":
                    AttackLog?.Invoke($"{DateTime.Now:HH:mm:ss.fff} attacker={I(f, "Attacker ID")} target={I(f, "Target ID")} ss={I(f, "Soulshot")} flags={I(f, "Flags"):X} me={Me.ObjectId} pet={MyPet}");
                    Actions.Add((I(f, "Attacker ID"), 0, 0, 0, I(f, "Target ID")));
                    if (Objects.TryGetValue(I(f, "Attacker ID"), out var attacker)) attacker.Target = I(f, "Target ID");
                    {
                        // the hit on each target, 414 hit flags: 0x01 miss (no hit), 0x02 shield, 0x04 critical,
                        // 0x08 soulshot (attacks.log: a mob's misses 1, the golem's shot hits 8); the "Soulshot"
                        // byte is always 1 and says nothing
                        int fl = I(f, "Flags");
                        if ((fl & 0x01) == 0) Hits.Add((I(f, "Attacker ID"), I(f, "Target ID"), (fl & 0x08) != 0));
                        foreach (var row in p.FirstList())
                            if (I(row, "Target ID") != 0 && (I(row, "Flags") & 0x01) == 0) Hits.Add((I(f, "Attacker ID"), I(row, "Target ID"), (I(row, "Flags") & 0x08) != 0));
                    }
                    break;
                case "AutoAttackStart":
                    InCombat.Add(I(f, "Actor OID"));
                    if (Objects.TryGetValue(I(f, "Actor OID"), out var fighter)) fighter.Fighting = true;
                    break;
                case "AutoAttackStop":
                    InCombat.Remove(I(f, "Actor OID"));
                    if (Objects.TryGetValue(I(f, "Actor OID"), out var calm)) calm.Fighting = false;
                    break;
                case "SocialAction":
                    Actions.Add((I(f, "Object ID"), 0, 0, I(f, "Action"), 0));
                    break;
                case "MagicSkillUse":
                    AttackLog?.Invoke($"{DateTime.Now:HH:mm:ss.fff} skill={I(f, "Skill ID")} caster={I(f, "Caster ID")} target={I(f, "Target ID")} hit={I(f, "Hit time")} reuseGroup={I(f, "Reuse group")} reuse={I(f, "Reuse delay")} me={Me.ObjectId} pet={MyPet}");
                    Actions.Add((I(f, "Caster ID"), I(f, "Skill ID"), I(f, "Hit time"), 0, I(f, "Target ID")));
                    if (Objects.TryGetValue(I(f, "Caster ID"), out var caster) && I(f, "Target ID") != I(f, "Caster ID")) caster.Target = I(f, "Target ID");
                    if (I(f, "Caster ID") == Me.ObjectId && I(f, "Reuse delay") > 0)
                        SkillReady[I(f, "Skill ID")] = DateTime.Now.AddMilliseconds(I(f, "Reuse delay"));
                    break;
                case "SkillCoolTime":
                    // the server's list of my skills cooling down: seconds left (also sent after a use and at login)
                    foreach (var row in p.FirstList())
                    {
                        int left = I(row, "Remaining time");
                        if (left > 0) SkillReady[I(row, "Skill")] = DateTime.Now.AddSeconds(left);
                    }
                    AttackLog?.Invoke($"{DateTime.Now:HH:mm:ss.fff} cooltime " + string.Join(" ", p.FirstList().Select(r => $"{I(r, "Skill")}:{I(r, "Remaining time")}/{I(r, "Cooldown time")}")));
                    break;
                case "SkillList":
                    Skills.Clear();
                    PassiveSkills.Clear();
                    foreach (var row in p.FirstList())
                    {
                        Skills[I(row, "Skill ID")] = I(row, "Level");
                        if (I(row, "Passive") != 0) PassiveSkills.Add(I(row, "Skill ID"));
                    }
                    break;
            }
        }
    }

    private void UpdateMember(Dictionary<string, object> r)
    {
        int oid = I(r, "Object ID");
        if (oid == 0 || oid == Me.ObjectId) return;
        if (!Party.TryGetValue(oid, out var m)) Party[oid] = m = new PartyMember { ObjectId = oid };
        if (r.GetValueOrDefault("Name") is string n && n.Length > 0) m.Name = n;
        m.Cp = I(r, "CP"); m.MaxCp = I(r, "Max CP"); m.Hp = I(r, "HP"); m.MaxHp = I(r, "Max HP");
        m.Mp = I(r, "MP"); m.MaxMp = I(r, "Max MP"); m.Level = I(r, "Level"); m.Class = I(r, "Class");
        if (r.ContainsKey("Vitality")) m.Vitality = I(r, "Vitality");
    }

    private static int RawStr(byte[] d, int o, out string s)
    {
        int i = o;
        while (i + 1 < d.Length && (d[i] != 0 || d[i + 1] != 0)) i += 2;
        s = System.Text.Encoding.Unicode.GetString(d, o, Math.Max(0, i - o));
        return i + 2;
    }

    private void ParsePledgeMembers(byte[] d)
    {
        int unit = d.Length >= 13 ? BitConverter.ToInt32(d, 9) : 0;
        int o = 1 + 12;
        o = RawStr(d, o, out var name);
        o = RawStr(d, o, out var leader);
        int level = o + 8 <= d.Length ? BitConverter.ToInt32(d, o + 4) : 0;
        for (int start = o; start + 4 <= d.Length && start < o + 120; start += 2)
        {
            int count = BitConverter.ToInt32(d, start);
            if (count < 0 || count > 300) continue;
            var members = new List<(string, int, int, bool)>();
            int q = start + 4;
            bool ok = true;
            for (int k = 0; k < count && ok; k++)
            {
                if (q + 2 > d.Length) { ok = false; break; }
                q = RawStr(d, q, out var mn);
                if (mn.Length == 0 || q + 24 > d.Length) { ok = false; break; }
                int lvl = BitConverter.ToInt32(d, q), cls = BitConverter.ToInt32(d, q + 4), oid = BitConverter.ToInt32(d, q + 16);
                if (lvl < 1 || lvl > 99 || cls < 0 || cls > 200) { ok = false; break; }
                members.Add((mn, lvl, cls, oid != 0));
                q += 24;
            }
            if (!ok || q != d.Length) continue;
            StoreUnit(unit, name, leader, level, members);
            return;
        }
        StoreUnit(unit, name, leader, level, new List<(string, int, int, bool)>());
    }

    /// <summary>The main clan fills the clan fields; every unit (academy, guards, knights) keeps its own list.</summary>
    private void StoreUnit(int unit, string name, string leader, int level, List<(string, int, int, bool)> members)
    {
        PledgeUnits[unit] = (name, leader, members);
        if (unit == 0)
        {
            PledgeName = name;
            PledgeLeader = leader;
            PledgeLevel = level;
            PledgeMembers.Clear();
            PledgeMembers.AddRange(members);
        }
        PledgeVersion++;
    }

    /// <summary>Names from the client tables again after a language change (NPC without a server name, items).</summary>
    public void RenameFromTables()
    {
        lock (Sync)
            foreach (var o in Objects.Values)
            {
                if (o.Kind == ObjectKind.Item) o.Name = Names.Item(o.Template);
                else if (o.Kind == ObjectKind.Npc && o.NameFromTable) o.Name = Names.Npc(o.Template);
            }
    }

    /// <summary>True once a move started at `started` has reached its destination (the server sends no stop).</summary>
    public static bool Arrived(int x, int y, int dx, int dy, bool moving, DateTime started, double speed)
    {
        if (!moving) return true;
        double distance = Math.Sqrt((double)(dx - x) * (dx - x) + (double)(dy - y) * (dy - y));
        return distance < 1 || (DateTime.UtcNow - started).TotalSeconds * speed >= distance;
    }

    private void SetPos(int oid, int x, int y, int z)
    {
        if (oid == Me.ObjectId)
        {
            Me.X = x; Me.Y = y; Me.Z = z; Me.Moving = false;
        }
        else if (Objects.TryGetValue(oid, out var o))
        {
            o.X = x; o.Y = y; o.Z = z; o.Moving = false;
        }
    }

    /// <summary>Position now, interpolated along the current move (the server sends only start and destination).</summary>
    /// <summary>Walk or run as the server really moves it: on the next leg of a move, when the server's point is well
    /// ahead of the drawn one along the way, the creature runs (it was drawn walking and fell behind, then jumped); when
    /// it is well behind, it walks. Keeps the drawn speed - and the legs' animation - in step with the server.</summary>
    private static void CorrectGait(WorldObject o, double px, double py, int cx, int cy)
    {
        if (!o.Moving) return;
        double dirX = o.DestX - o.X, dirY = o.DestY - o.Y, len = Math.Sqrt(dirX * dirX + dirY * dirY);
        if (len < 1) return;
        double ahead = ((cx - px) * dirX + (cy - py) * dirY) / len;   // server point minus drawn point, along the way
        if (ahead > 40 && !o.Running) o.SetSpeeds(o.FullRunSpeed, o.WalkSpeed, true);
        else if (ahead < -60 && o.Running && o.WalkSpeed < o.FullRunSpeed * 0.9) o.SetSpeeds(o.FullRunSpeed, o.WalkSpeed, false);
    }

    public static (double X, double Y, double Z) Interpolate(int x, int y, int z, int dx, int dy, int dz, bool moving, DateTime started, double speed)
    {
        if (!moving) return (x, y, z);
        double distance = Math.Sqrt((double)(dx - x) * (dx - x) + (double)(dy - y) * (dy - y));
        // a destination far below or above what the walk can climb (a wrong order: the ground under a temple) must not drag the
        // drawn character through the floor: the height change is limited to the walk's slope
        double limit = distance * 0.8 + 64;
        double rise = Math.Clamp(dz - z, -limit, limit);
        if (distance < 1) return (dx, dy, z + rise);
        double t = Math.Min(1.0, (DateTime.UtcNow - started).TotalSeconds * speed / distance);
        return (x + (dx - x) * t, y + (dy - y) * t, z + rise * t);
    }
}
