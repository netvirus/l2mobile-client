namespace L2Net;

/// <summary>An item row of a trade or a private store: object id (or the buy order id), item, count, enchant, price
/// (store), market price, wanted count (buy lists).</summary>
public sealed record MarketItem(int ObjectId, int Item, long Count, int Enchant, long Price, long Market, long Wanted);

/// <summary>
/// Trade and private stores with the formats of this HF server (L2Server Trade.cpp / User.cpp, read raw: the 414
/// schema differs). ItemInfo row 74 bytes (checked on the bytes of PrivateStoreSellManageList): d oid, d item,
/// d slot, Q count, h type2, h custom1, h equipped, d body part, h enchant, h custom2, d augment, d mana, d time,
/// h 1, 8h attributes, 3h enchant options, d 0.
/// Trade item row 54 bytes: h 0, d oid, d item, Q count, h type2, h custom1, d body part, h enchant, h 0, h custom2,
/// 8h, 3h.
/// </summary>
/// <summary>A row of the NPC shop: object id (my item), item id, count (stock / mine), enchant, ItemInfo type2 (0 weapon, 1 armor, 2 jewel,
/// 3 quest, 4 adena, 5 other), unit price (refund: the price of the whole row) and the refund index.</summary>
public sealed record ShopRow(int ObjectId, int Item, long Count, int Enchant, int Type2, long Price, int Index);

/// <summary>One MultiSell exchange: products (receive) and ingredients (pay).</summary>
public sealed record MultiSellEntry(int ExchangeId, int Enchant, List<(int Item, long Count, int Enchant)> Produced, List<(int Item, long Count, int Enchant)> Consumed);

public sealed class Market
{
    // trade
    public bool TradeOpen;
    public int TradePartner;
    public List<MarketItem> Tradable { get; } = new();
    public List<MarketItem> TradeMine { get; } = new();
    public List<MarketItem> TradeTheirs { get; } = new();
    public bool MineOk, TheirsOk;
    public int TradeResult;            // 1 done, -1 cancelled, 0 open

    // my store set-up: 0 none, 1 sell, 2 package sell, 3 buy
    public int ManageMode;
    public long Adena;
    public List<MarketItem> Candidates { get; } = new();   // what can be put up (sell: inventory, buy: items)
    public List<MarketItem> Listed { get; } = new();       // what is in the store now

    // a store of another player: 1 sell (I buy), 2 package, 3 buy (I sell)
    public int ViewMode;
    public int ViewOwner;
    public List<MarketItem> ViewItems { get; } = new();

    // my workshop set-up (RecipeShopManageList 0xDE): dwarven (0) / common (1), my recipes, the made-for-a-fee list
    public bool WorkshopOpen;
    public int WorkshopKind;
    public List<int> Recipes { get; } = new();
    public List<(int Recipe, long Price)> WorkshopRows { get; } = new();

    public int Version;

    // NPC shop (ExBuySellList FE B7 00, sent twice: mode 0 the buy list, mode 1 my items to sell and the refund list)
    // GF87 classic BuyList 0x07 / SellList 0x06 also fill these (ShopClassic=true → no D0 76 close).
    public bool ShopOpen, ShopClassic;
    public int ShopToken, ShopVersion, ShopInfoSize;
    public long ShopAdena;
    public List<ShopRow> ShopBuy { get; } = new();
    public List<ShopRow> ShopSell { get; } = new();
    public List<ShopRow> ShopRefund { get; } = new();

    // MultiSellList 0xD0 (GF): list id + pages of exchanges (keep / give item rows).
    public bool MultiSellOpen;
    public int MultiSellListId, MultiSellPage, MultiSellLast, MultiSellVersion;
    public List<MultiSellEntry> MultiSell { get; } = new();

    /// <summary>Apply a decoded MultiSellList packet (Protocol fields).</summary>
    public void OnMultiSell(Packet p)
    {
        var f = p.Fields;
        MultiSellListId = (int)(Protocol.AsLong(f.GetValueOrDefault("List ID")) ?? 0);
        MultiSellPage = (int)(Protocol.AsLong(f.GetValueOrDefault("Page")) ?? 0);
        MultiSellLast = (int)(Protocol.AsLong(f.GetValueOrDefault("Last page")) ?? 0);
        MultiSell.Clear();
        static List<(int, long, int)> Items(Dictionary<string, object> row, string loop, string idKey)
        {
            var list = new List<(int, long, int)>();
            if (row.GetValueOrDefault("list:" + loop) is not List<Dictionary<string, object>> rows) return list;
            foreach (var r in rows)
                list.Add((
                    (int)(Protocol.AsLong(r.GetValueOrDefault(idKey)) ?? 0),
                    Protocol.AsLong(r.GetValueOrDefault("Quantity")) ?? 0,
                    (int)(Protocol.AsLong(r.GetValueOrDefault("Enchant level")) ?? 0)));
            return list;
        }
        foreach (var row in p.FirstList())
        {
            int id = (int)(Protocol.AsLong(row.GetValueOrDefault("Exchange ID")) ?? 0);
            int ench = (int)(Protocol.AsLong(row.GetValueOrDefault("Enchant level")) ?? 0);
            MultiSell.Add(new MultiSellEntry(id, ench, Items(row, "produced", "Receivable"), Items(row, "consumed", "Consumable")));
        }
        MultiSellOpen = MultiSell.Count > 0 || MultiSellListId != 0;
        MultiSellVersion++;
    }

    /// <summary>
    /// ExBuySellList of this server (L2Server User::ShowBuySellList): 'chdQdhb' mode 0 = adena, token, count, rows (ItemInfo + Q unit
    /// price); 'chdhbhbc' mode 1 = sell count, rows (ItemInfo + Q unit price), refund count, rows (ItemInfo + d index + Q price), window
    /// type. The ItemInfo size is taken from the packet length (rows are equal), so a change of the layout does not break it.
    /// </summary>
    public void OnShop(byte[] d, Action<string>? log = null)
    {
        try
        {
            int mode = D(d, 3);
            ShopClassic = false;
            if (mode == 0)
            {
                ShopAdena = Q(d, 7);
                ShopToken = D(d, 15);
                // this server's list has the item count of my bag (d) before the row count (h): rows from 25; without it from 21
                bool ok = false;
                foreach (int skip in new[] { 4, 0 })
                {
                    int n = H(d, 19 + skip), o = 21 + skip;
                    if (n < 0 || o > d.Length) continue;
                    int rest = d.Length - o;
                    if (n == 0 ? rest == 0 : rest % n == 0)
                    {
                        int stride = n == 0 ? 0 : rest / n;
                        ShopBuy.Clear();
                        for (int i = 0; i < n; i++, o += stride) ShopBuy.Add(ShopRowAt(d, o, 0, Q(d, o + stride - 8)));
                        if (n > 0) ShopInfoSize = stride - 8;
                        ok = true;
                        break;
                    }
                }
                if (!ok) { log?.Invoke($"shop: buy list does not fit, len={d.Length}"); return; }
                ShopOpen = true;
            }
            else
            {
                // sell: d bag count, h rows, rows (ItemInfo + Q price), h refund rows (ItemInfo + d index + Q price), c window type
                // (older layout without the bag count: rows from 9)
                bool ok = false;
                foreach (int skip in new[] { 4, 0 })
                {
                    int s = H(d, 7 + skip), start = 9 + skip, size = -1;
                    if (s < 0) continue;
                    var candidates = new List<int>();
                    if (ShopInfoSize > 0) candidates.Add(ShopInfoSize);
                    candidates.Add(InfoSize);
                    for (int c = 40; c <= 140; c++) candidates.Add(c);
                    foreach (int c in candidates)
                    {
                        int o = start + s * (c + 8);
                        if (o + 2 > d.Length) continue;
                        int r = H(d, o);
                        if (r >= 0 && r <= 200 && o + 2 + r * (c + 12) + 1 == d.Length) { size = c; break; }
                    }
                    if (size < 0) continue;
                    ShopInfoSize = size;
                    ShopSell.Clear();
                    ShopRefund.Clear();
                    int p = start;
                    for (int i = 0; i < s; i++, p += size + 8) ShopSell.Add(ShopRowAt(d, p, 0, Q(d, p + size)));
                    int refunds = H(d, p);
                    p += 2;
                    for (int i = 0; i < refunds; i++, p += size + 12) ShopRefund.Add(ShopRowAt(d, p, D(d, p + size), Q(d, p + size + 4)));
                    ok = true;
                    break;
                }
                if (!ok) { log?.Invoke($"shop: sell/refund packet does not fit, len={d.Length}"); return; }
                ShopOpen = true;
            }
            ShopVersion++;
        }
        catch (ArgumentException e) { log?.Invoke("shop: " + e.Message); }
    }

    private static ShopRow ShopRowAt(byte[] d, int o, int index, long price) => new(D(d, o), D(d, o + 4), Q(d, o + 12), H(d, o + 30), H(d, o + 20), price, index);

    /// <summary>GF BuyList 0x07: Q adena, d listId, h n, rows (type1 H + oid D + item D + count Q + type2 H + custom1 H
    /// + body D + enchant H + 0 H + named H + price Q + 8× element H) = 56 B/row.</summary>
    public void OnClassicBuyList(byte[] d, Action<string>? log = null)
    {
        try
        {
            if (d.Length < 15 || d[0] != 0x07) { log?.Invoke($"buylist: short len={d.Length}"); return; }
            ShopAdena = Q(d, 1);
            ShopToken = D(d, 9);
            int n = H(d, 13) & 0xFFFF, o = 15;
            if (n < 0 || n > 400) { log?.Invoke($"buylist: bad n={n}"); return; }
            int rest = d.Length - o;
            int stride = n == 0 ? 0 : rest / Math.Max(1, n);
            // Prefer the GF 56-byte row; otherwise accept an exact equal split of the remainder.
            if (n > 0 && o + n * 56 <= d.Length) stride = 56;
            else if (n > 0 && (rest % n != 0 || stride < 28)) { log?.Invoke($"buylist: n={n} len={d.Length} rest={rest}"); return; }
            ShopBuy.Clear();
            ShopSell.Clear();
            ShopRefund.Clear();
            for (int i = 0; i < n; i++, o += stride)
            {
                int oid = D(d, o + 2), item = D(d, o + 6);
                long count = Q(d, o + 10);
                int type2 = H(d, o + 18), ench = H(d, o + 22);
                // price sits after named H (offset 28) on the 56-byte GF row; on shorter rows it is the last Q/D
                long price = stride >= 36 ? Q(d, o + 28) : (stride >= 32 ? D(d, o + stride - 4) : 0);
                ShopBuy.Add(new ShopRow(oid, item, count, ench, type2, price, 0));
            }
            ShopClassic = true;
            ShopOpen = true;
            ShopVersion++;
            log?.Invoke($"buylist classic token={ShopToken} n={ShopBuy.Count} adena={ShopAdena} stride={stride}");
        }
        catch (Exception e) { log?.Invoke("buylist: " + e.Message); }
    }

    /// <summary>GF SellList 0x06: d adena, d listId, h n, rows without element block (32 B).</summary>
    public void OnClassicSellList(byte[] d, Action<string>? log = null)
    {
        try
        {
            if (d.Length < 11 || d[0] != 0x06) { log?.Invoke($"selllist: short len={d.Length}"); return; }
            ShopAdena = D(d, 1);
            ShopToken = D(d, 5);
            int n = H(d, 9) & 0xFFFF, o = 11;
            const int stride = 32;
            if (n < 0 || n > 400 || o + n * stride > d.Length)
            {
                log?.Invoke($"selllist: n={n} len={d.Length}");
                return;
            }
            ShopSell.Clear();
            // keep ShopBuy from a prior BuyList if the merchant sent both; refund unused on classic
            ShopRefund.Clear();
            for (int i = 0; i < n; i++, o += stride)
                ShopSell.Add(new ShopRow(D(d, o + 2), D(d, o + 6), D(d, o + 10), H(d, o + 20), H(d, o + 14), D(d, o + 28), 0));
            ShopClassic = true;
            ShopOpen = true;
            ShopVersion++;
            log?.Invoke($"selllist classic token={ShopToken} n={ShopSell.Count}");
        }
        catch (Exception e) { log?.Invoke("selllist: " + e.Message); }
    }

    private static long Q(byte[] d, int o) => BitConverter.ToInt64(d, o);
    private static int D(byte[] d, int o) => BitConverter.ToInt32(d, o);
    private static int H(byte[] d, int o) => BitConverter.ToInt16(d, o);

    private static MarketItem Info(byte[] d, int o) => new(D(d, o), D(d, o + 4), Q(d, o + 12), H(d, o + 30), 0, 0, 0);
    private const int InfoSize = 74, TradeSize = 54;

    /// <summary>Handles a raw packet of trade or stores; false when it is not one.</summary>
    public bool OnRaw(byte[] d)
    {
        try
        {
            switch (d[0])
            {
                case 0x14:   // TradeStart: d partner, h count, ItemInfo rows (what I can offer)
                {
                    TradePartner = D(d, 1);
                    int n = H(d, 5), o = 7;
                    Tradable.Clear();
                    for (int i = 0; i < n && o + InfoSize <= d.Length; i++, o += InfoSize) Tradable.Add(Info(d, o));
                    TradeMine.Clear();
                    TradeTheirs.Clear();
                    MineOk = TheirsOk = false;
                    TradeOpen = true;
                    TradeResult = 0;
                    break;
                }
                case 0x1A:   // TradeOwnAdd
                case 0x1B:   // TradeOtherAdd
                {
                    var list = d[0] == 0x1A ? TradeMine : TradeTheirs;
                    int n = H(d, 1), o = 3;
                    for (int i = 0; i < n && o + TradeSize <= d.Length; i++, o += TradeSize)
                    {
                        var it = new MarketItem(D(d, o + 2), D(d, o + 6), Q(d, o + 10), H(d, o + 26), 0, 0, 0);
                        int k = list.FindIndex(x => x.ObjectId == it.ObjectId);
                        if (k >= 0) list[k] = it with { Count = list[k].Count + it.Count }; else list.Add(it);
                        if (d[0] == 0x1A)
                        {
                            int t = Tradable.FindIndex(x => x.ObjectId == it.ObjectId);
                            if (t >= 0) { var left = Tradable[t].Count - it.Count; if (left > 0) Tradable[t] = Tradable[t] with { Count = left }; else Tradable.RemoveAt(t); }
                        }
                    }
                    MineOk = TheirsOk = false;
                    break;
                }
                case 0x1C:   // TradeDone: d result (1 done, 0 cancelled)
                    TradeOpen = false;
                    TradeResult = D(d, 1) == 1 ? 1 : -1;
                    break;
                case 0x53:   // TradePressOwnOk
                    MineOk = true;
                    break;
                case 0x82:   // TradePressOtherOk
                    TheirsOk = true;
                    break;
                case 0xA0:   // PrivateStoreSellManageList: d me, d package, Q adena, d n, (Info + Q market), d m, (Info + QQ price market)
                {
                    ManageMode = D(d, 5) != 0 ? 2 : 1;
                    Adena = Q(d, 9);
                    int o = 17, n = D(d, o);
                    o += 4;
                    Candidates.Clear();
                    for (int i = 0; i < n && o + InfoSize + 8 <= d.Length; i++, o += InfoSize + 8) Candidates.Add(Info(d, o) with { Market = Q(d, o + InfoSize) });
                    int m = D(d, o);
                    o += 4;
                    Listed.Clear();
                    for (int i = 0; i < m && o + InfoSize + 16 <= d.Length; i++, o += InfoSize + 16) Listed.Add(Info(d, o) with { Price = Q(d, o + InfoSize), Market = Q(d, o + InfoSize + 8) });
                    break;
                }
                case 0xBD:   // PrivateStoreBuyManageList: d me, Q adena, d n, (Info + Q market), d m, (Info + QQQ price market count)
                {
                    ManageMode = 3;
                    Adena = Q(d, 5);
                    int o = 13, n = D(d, o);
                    o += 4;
                    Candidates.Clear();
                    for (int i = 0; i < n && o + InfoSize + 8 <= d.Length; i++, o += InfoSize + 8) Candidates.Add(Info(d, o) with { Market = Q(d, o + InfoSize) });
                    int m = D(d, o);
                    o += 4;
                    Listed.Clear();
                    for (int i = 0; i < m && o + InfoSize + 24 <= d.Length; i++, o += InfoSize + 24)
                        Listed.Add(Info(d, o) with { Price = Q(d, o + InfoSize), Market = Q(d, o + InfoSize + 8), Count = Q(d, o + InfoSize + 16) });
                    break;
                }
                case 0xA1:   // PrivateStoreSellList: d seller, d package, Q my adena, d n, (Info + QQ price market)
                {
                    ViewOwner = D(d, 1);
                    ViewMode = D(d, 5) != 0 ? 2 : 1;
                    Adena = Q(d, 9);
                    int n = D(d, 17), o = 21;
                    ViewItems.Clear();
                    for (int i = 0; i < n && o + InfoSize + 16 <= d.Length; i++, o += InfoSize + 16) ViewItems.Add(Info(d, o) with { Price = Q(d, o + InfoSize), Market = Q(d, o + InfoSize + 8) });
                    break;
                }
                case 0xBE:   // PrivateStoreBuyList: d buyer, Q my adena, d n, (Info + d order + QQQ price market wanted)
                {
                    ViewOwner = D(d, 1);
                    ViewMode = 3;
                    Adena = Q(d, 5);
                    int n = D(d, 13), o = 17;
                    ViewItems.Clear();
                    for (int i = 0; i < n && o + InfoSize + 28 <= d.Length; i++, o += InfoSize + 28)
                    {
                        var info = Info(d, o);
                        // the row's object id is mine (what I can sell), the order id names the buyer's line
                        ViewItems.Add(new MarketItem(D(d, o + InfoSize), info.Item, info.Count, info.Enchant, Q(d, o + InfoSize + 4), Q(d, o + InfoSize + 12), Q(d, o + InfoSize + 20)));
                    }
                    break;
                }
                case 0xDE:   // RecipeShopManageList: d kind, d mp, d max mp, d n, (d recipe, d index), d m, (d recipe, d 0, Q fee)
                {
                    WorkshopKind = D(d, 1);
                    int o = 13, n = D(d, o);
                    o += 4;
                    Recipes.Clear();
                    for (int i = 0; i < n && o + 8 <= d.Length; i++, o += 8) Recipes.Add(D(d, o));
                    WorkshopRows.Clear();
                    if (o + 4 <= d.Length)
                    {
                        int m = D(d, o);
                        o += 4;
                        for (int i = 0; i < m && o + 16 <= d.Length; i++, o += 16) WorkshopRows.Add((D(d, o), Q(d, o + 8)));
                    }
                    WorkshopOpen = true;
                    break;
                }
                default:
                    return false;
            }
        }
        catch (ArgumentException)
        {
            return true;
        }
        Version++;
        return true;
    }
}
