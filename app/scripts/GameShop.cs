using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using L2Net;

// The NPC shop ("Store") as the GoD client has it: tabs Buy / Sell / Redeem, the list on the left (what the merchant sells, my
// items, what I sold lately), the cart on the right (up to 32 rows), my adena and weight, the total price, the action button and
// Cancel. A tap on a cell on the left puts it into the cart (a stack asks the count on the number pad), a tap in the cart takes it
// out. Formats: L2Net/Market.cs (OnShop), requests GameClient.ShopBuy / ShopSell / ShopRefund / ShopClose.

public partial class GameView
{
    private const string ShopWindow = "NPC shop";
    private const int ShopMaxRows = 32;
    private int _shopSeen = -1, _shopTab;
    private bool _shopShown;
    private ulong _shopQuietUntil, _shopDealUntil;
    private long _lastAdena = -1;
    private string _bagSig = "";
    private double _bagCheckAt;
    private readonly List<(ShopRow Row, long Count)> _shopCart = new();

    /// <summary>Opens the window with the server's list, refreshes it when the list changes, tells the server when it is closed.</summary>
    private void UpdateShop()
    {
        int version;
        bool open;
        lock (_world.Sync) { version = _world.Market.ShopVersion; open = _world.Market.ShopOpen; }
        if (_shopShown && _windows.TryGetValue(ShopWindow, out var sw) && !sw.Visible)
        {
            // closed by the player (the cross): the server forgets the deal
            _shopShown = false;
            lock (_world.Sync) _world.Market.ShopOpen = false;
            Safe(() => _client!.ShopClose());
            return;
        }
        if (Time.GetTicksMsec() < _shopQuietUntil)
        {
            // the server's answers to the deal just made (new lists) do not bring the window back
            _shopSeen = version;
            lock (_world.Sync) _world.Market.ShopOpen = false;
            return;
        }
        if (version == _shopSeen || !open) return;
        _shopSeen = version;
        _shopCart.Clear();
        ShowMarketWindow(ShopWindow, new Vector2(560, 470), FillShop);
        _shopShown = true;
    }

    private ScrollContainer? _shopLeftScroll, _shopRightScroll;
    private int _shopLeftPos, _shopRightPos;
    private readonly List<ScrollContainer> _cellScrolls = new();

    /// <summary>Puts a list back where it was once the new window has its size (the layout is not there in the same frame).</summary>
    private void RestoreScroll(ScrollContainer? sc, int pos)
    {
        if (sc is null || pos <= 0) return;
        GetTree().CreateTimer(0.05).Timeout += () => { if (IsInstanceValid(sc)) sc.ScrollVertical = pos; };
    }

    private void CloseShop()
    {
        _shopLeftPos = _shopRightPos = 0;
        if (_windows.TryGetValue(ShopWindow, out var w)) w.Visible = false;   // UpdateShop sends the close
    }

    /// <summary>The grade mark of an icon: D, C, B, A, S (S80 / S84 are S); nothing for the rest.</summary>
    private static string GradeLetter(int item) => ItemGrade(item) switch { 1 => "D", 2 => "C", 3 => "B", 4 => "A", >= 5 => "S", _ => "" };

    /// <summary>The grade letter (D C B A S) in the top left corner of an item's cell (the bag and the doll), as on the client's icons.</summary>
    private static Control WithGrade(Control slot, int item)
    {
        string g = GradeLetter(item);
        if (g.Length == 0) return slot;
        var l = L2Ui.Label(g, L2Ui.Small, new Color(1f, 0.92f, 0.55f), true);
        l.Position = new Vector2(3, 1);
        l.MouseFilter = Control.MouseFilterEnum.Ignore;
        slot.AddChild(l);
        return slot;
    }

    /// <summary>The open bag follows the server's list (a bought thing shows at once, with no reopening), and a deal that moved adena makes
    /// the sound of money.</summary>
    private void UpdateBagWatch()
    {
        double now = Time.GetTicksMsec() / 1000.0;
        if (now - _bagCheckAt < 0.25) return;
        _bagCheckAt = now;
        long adena;
        string sig;
        lock (_world.Sync)
        {
            adena = _world.Inventory.Values.Where(i => i.Item == 57).Sum(i => i.Count);
            sig = _world.Inventory.Count + "/" + _world.Inventory.Values.Sum(i => i.Count) + "/" + _world.Inventory.Values.Count(i => i.Equipped);
        }
        if (_lastAdena >= 0 && adena != _lastAdena && Time.GetTicksMsec() < _shopDealUntil) Audio.Instance?.Play("itemdrop_money");
        _lastAdena = adena;
        if (sig != _bagSig)
        {
            _bagSig = sig;
            if (_windows.TryGetValue("Inventory", out var iw) && iw.Visible) Fill("Inventory", iw);
        }
    }

    private long MyAdena() => _world.Inventory.Values.Where(i => i.Item == 57).Sum(i => i.Count);

    private static string Adena(long n) => n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);

    private void FillShop(L2Window w)
    {
        w.Title = "Store";
        var m = _world.Market;
        var list = _shopTab switch { 0 => m.ShopBuy, 1 => m.ShopSell, _ => m.ShopRefund };
        // the tabs
        var tabs = new HBoxContainer();
        tabs.AddThemeConstantOverride("separation", 2);
        w.Body.AddChild(tabs);
        string[] names = { "Buy", "Sell", "Redeem" };
        for (int i = 0; i < names.Length; i++)
        {
            int tab = i;
            var b = new Button { Text = Lang.T(names[i]), ToggleMode = true, ButtonPressed = i == _shopTab, CustomMinimumSize = new Vector2(70, 22), FocusMode = Control.FocusModeEnum.None };
            b.AddThemeFontSizeOverride("font_size", L2Ui.Small);
            b.AddThemeStyleboxOverride("normal", L2Ui.Box("tab_df_tab_unselected", 8, 6));
            b.AddThemeStyleboxOverride("hover", L2Ui.Box("tab_df_tab_unselected_over", 8, 6));
            b.AddThemeStyleboxOverride("pressed", L2Ui.Box("tab_df_tab_selected", 8, 6));
            b.AddThemeStyleboxOverride("hover_pressed", L2Ui.Box("tab_df_tab_selected", 8, 6));
            b.AddThemeColorOverride("font_pressed_color", L2Ui.Gold);
            b.AddThemeColorOverride("font_color", L2Ui.Dim);
            b.Pressed += () => { if (_shopTab == tab) return; _shopTab = tab; _shopCart.Clear(); _shopLeftPos = _shopRightPos = 0; Fill2(ShopWindow, w, FillShop); };
            tabs.AddChild(b);
        }
        tabs.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        tabs.AddChild(L2Ui.Label($"({_shopCart.Count}/{ShopMaxRows})", L2Ui.Small, L2Ui.Dim));

        // the lists keep their scroll position when the window is rebuilt after a choice (and start at the top on a new tab or a new shop)
        if (_shopLeftScroll is not null && IsInstanceValid(_shopLeftScroll)) _shopLeftPos = _shopLeftScroll.ScrollVertical;
        if (_shopRightScroll is not null && IsInstanceValid(_shopRightScroll)) _shopRightPos = _shopRightScroll.ScrollVertical;
        const int cell = 38, columns = 6;
        Control Cells(out GridContainer grid)
        {
            var scroll = new ScrollContainer { CustomMinimumSize = new Vector2(columns * (cell + 1) + 14, 6 * (cell + 1) + 2), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, ScrollDeadzone = 12 };
            var bg = new PanelContainer();
            bg.AddThemeStyleboxOverride("panel", L2Ui.Box("groupbox_df", 3, 3));
            bg.AddChild(scroll);
            _cellScrolls.Add(scroll);
            grid = new GridContainer { Columns = columns };
            grid.AddThemeConstantOverride("h_separation", 1);
            grid.AddThemeConstantOverride("v_separation", 1);
            scroll.AddChild(grid);
            return bg;
        }
        string Tip(ShopRow r, long count = 0)
        {
            string name = (r.Enchant > 0 ? $"+{r.Enchant} " : "") + Names.Item(r.Item);
            long unit = _shopTab == 2 ? r.Price / Math.Max(1, r.Count) : r.Price;
            string t = $"{name}\n{Lang.T("Price")}: {Adena(unit)} {Lang.T("adena")}";
            if (_shopTab != 0 && r.Count > 1) t += $"\n{Lang.T("Quantity")}: {Adena(r.Count)}";
            return t;
        }

        var columnsRow = new HBoxContainer();
        columnsRow.AddThemeConstantOverride("separation", 6);
        w.Body.AddChild(columnsRow);
        var left = new VBoxContainer();
        columnsRow.AddChild(left);
        left.AddChild(L2Ui.Label(_shopTab switch { 0 => "Shop lists", 1 => "Inventory", _ => Lang.T("Sold") }, L2Ui.Font, L2Ui.Text));
        _cellScrolls.Clear();
        left.AddChild(Cells(out var leftGrid));
        _shopLeftScroll = _cellScrolls[0];
        columnsRow.AddChild(L2Ui.Label("➤", L2Ui.TitleFont, L2Ui.Dim).With(l => l.VerticalAlignment = VerticalAlignment.Center));
        var right = new VBoxContainer();
        columnsRow.AddChild(right);
        right.AddChild(L2Ui.Label(_shopTab switch { 0 => "Buy", 1 => "Sell", _ => "Redeem" }, L2Ui.Font, L2Ui.Text));
        right.AddChild(Cells(out var rightGrid));
        _shopRightScroll = _cellScrolls[1];

        // the list: a tap puts the item into the cart
        // sale and buy-back: what is already in the cart leaves the list (a whole stack) or shows what is left of it
        if (_shopTab != 0) list = list.Where(r => r.Count - _shopCart.Where(c => c.Row == r).Sum(c => c.Count) > 0).ToList();
        int rows = Math.Max(36, (list.Count + columns - 1) / columns * columns);
        for (int i = 0; i < rows; i++)
        {
            if (i >= list.Count) { leftGrid.AddChild(L2Ui.Slot(null, "", null, cell)); continue; }
            var r = list[i];
            long inCart = _shopCart.Where(c => c.Row == r).Sum(c => c.Count);
            long left_ = _shopTab == 0 ? r.Count : r.Count - inCart;
            string corner = GradeLetter(r.Item);   // only the grade on the icon (counts are in the tooltip and on the pad)
            leftGrid.AddChild(L2Ui.Slot(ItemIcon(r.Item), corner, left_ > 0 || _shopTab == 0 ? DoubleTap(() => ShopAdd(w, r)) : null, cell, Tip(r) + "\n" + Lang.T("Double tap: choose")));
        }
        // the cart: a tap takes the row out
        for (int i = 0; i < 36; i++)
        {
            if (i >= _shopCart.Count) { rightGrid.AddChild(L2Ui.Slot(null, "", null, cell)); continue; }
            var (r, count) = _shopCart[i];
            int index = i;
            rightGrid.AddChild(L2Ui.Slot(ItemIcon(r.Item), GradeLetter(r.Item), DoubleTap(() => { _shopCart.RemoveAt(index); Fill2(ShopWindow, w, FillShop); }), cell, Tip(r) + $"\n{Lang.T("Quantity")}: {Adena(count)}"));
        }

        RestoreScroll(_shopLeftScroll, _shopLeftPos);
        RestoreScroll(_shopRightScroll, _shopRightPos);

        // adena and weight (left), the total price (right)
        var info = new HBoxContainer();
        info.AddThemeConstantOverride("separation", 6);
        w.Body.AddChild(info);
        var mine = new VBoxContainer { CustomMinimumSize = new Vector2(columns * (cell + 1) + 14, 0) };
        info.AddChild(mine);
        var adenaRow = new HBoxContainer();
        adenaRow.AddChild(L2Ui.Label(Lang.T("adena"), L2Ui.Font, L2Ui.Text).With(l => l.CustomMinimumSize = new Vector2(46, 0)));
        adenaRow.AddChild(new TextureRect { Texture = ItemIcon(57), CustomMinimumSize = new Vector2(14, 14), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter });
        adenaRow.AddChild(L2Ui.Label(Adena(MyAdena()), L2Ui.Font, Colors.White));
        mine.AddChild(adenaRow);
        var weightRow = new HBoxContainer();
        weightRow.AddChild(L2Ui.Label(Lang.T("Weight"), L2Ui.Font, L2Ui.Text).With(l => l.CustomMinimumSize = new Vector2(46, 0)));
        var weight = L2Ui.Gauge("exp", 150, 12);
        long wv = Info("Weight"), wm = Math.Max(1, Info("Max weight"));
        L2Ui.SetWeightGauge(weight, wv, wm, $"{wv * 100.0 / wm:0.##}%");
        weightRow.AddChild(weight);
        mine.AddChild(weightRow);
        long total = _shopCart.Sum(c => _shopTab == 2 ? c.Row.Price : c.Row.Price * c.Count);
        var price = new HBoxContainer();
        price.AddChild(L2Ui.Label(Lang.T("Price"), L2Ui.Font, L2Ui.Text).With(l => l.CustomMinimumSize = new Vector2(46, 0)));
        price.AddChild(new TextureRect { Texture = ItemIcon(57), CustomMinimumSize = new Vector2(14, 14), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter });
        bool tooMuch = _shopTab != 1 && total > MyAdena();
        price.AddChild(L2Ui.Label(Adena(total), L2Ui.Font, tooMuch ? new Color(1f, 0.4f, 0.35f) : Colors.White));
        info.AddChild(price);

        var buttons = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        buttons.AddThemeConstantOverride("separation", 10);
        w.Body.AddChild(buttons);
        var go = L2Ui.Button(_shopTab switch { 0 => "Buy", 1 => "Sell", _ => "Redeem" }, () => ShopConfirm(w), 120);
        go.Disabled = _shopCart.Count == 0 || tooMuch;
        buttons.AddChild(go);
        buttons.AddChild(L2Ui.Button(Lang.T("Cancel"), CloseShop, 120));
    }

    /// <summary>A choice in a shop takes a double tap (a single tap only shows the item): the second tap within half a second does it.</summary>
    private static Action DoubleTap(Action act)
    {
        double last = -1;
        return () =>
        {
            double now = Time.GetTicksMsec() / 1000.0;
            if (last >= 0 && now - last < 0.5) { last = -1; act(); }
            else last = now;
        };
    }

    /// <summary>A cell of the list into the cart; stacks ask the count.</summary>
    private void ShopAdd(L2Window w, ShopRow r)
    {
        if (_shopCart.Count >= ShopMaxRows) { ShowNotice(Lang.T("The cart is full.")); return; }
        long max;
        lock (_world.Sync)
        {
            long inCart = _shopCart.Where(c => c.Row == r).Sum(c => c.Count);
            max = _shopTab == 0 ? (r.Count > 1 && r.Count < 1_000_000_000 ? r.Count - inCart : 99_999_999) : r.Count - inCart;
        }
        if (_shopTab == 2) max = r.Count;   // a buy-back takes the whole row
        World.DebugLog?.Invoke($"shop add: item {r.Item} stock {r.Count} type2 {r.Type2} tab {_shopTab} max {max} cart {_shopCart.Count}");
        if (max < 1) return;
        bool stack = _shopTab == 0 ? r.Type2 >= 3 : r.Count > 1;
        if (_shopTab == 2) stack = false;
        if (stack && max > 1)
        {
            string prompt = (_shopTab == 0 ? "Buy: " : "Sell: ") + Names.Item(r.Item);
            AskCountPad(prompt, max, r.Item, c => ShopPut(w, r, c));
        }
        else ShopPut(w, r, _shopTab == 2 ? r.Count : 1);
    }

    private void ShopPut(L2Window w, ShopRow r, long count)
    {
        // one item is one cell: a ring bought twice takes two cells; only a stack (arrows, potions: it asks the count) is one cell of many
        bool stack = _shopTab == 0 ? r.Type2 >= 3 : _shopTab == 1 && r.Count > 1;
        int at = _shopCart.FindIndex(c => c.Row == r);
        if (_shopTab == 2) { if (at < 0) _shopCart.Add((r, count)); }
        else if (at >= 0 && stack) _shopCart[at] = (r, _shopCart[at].Count + count);
        else if (_shopCart.Count < ShopMaxRows) _shopCart.Add((r, count));
        else ShowNotice(Lang.T("The cart is full."));
        Fill2(ShopWindow, w, FillShop);
    }

    /// <summary>Buy / sell / buy back what is in the cart; the server answers with the changed lists.</summary>
    private void ShopConfirm(L2Window w)
    {
        if (_shopCart.Count == 0) return;
        int token;
        lock (_world.Sync) token = _world.Market.ShopToken;
        var cart = _shopCart.ToList();
        _shopCart.Clear();
        int tab = _shopTab;
        World.DebugLog?.Invoke($"shop: tab {tab}, {cart.Count} rows [{string.Join(", ", cart.Select(c => c.Row.Item + "x" + c.Count))}], token {token}");
        long adenaBefore = MyAdena();
        GetTree().CreateTimer(2.0).Timeout += () => World.DebugLog?.Invoke($"shop result: adena {adenaBefore} -> {MyAdena()}");
        Safe(() =>
        {
            if (tab == 0) _client!.ShopBuy(token, cart.Select(c => (c.Row.Item, c.Count)).ToList());
            else if (tab == 1) _client!.ShopSell(token, cart.Select(c => (c.Row.ObjectId, c.Row.Item, c.Count)).ToList());
            else _client!.ShopRefund(token, cart.Select(c => c.Row.Index).ToList());
        });
        _shopLeftPos = _shopRightPos = 0;
        _shopQuietUntil = Time.GetTicksMsec() + 2500;
        _shopDealUntil = Time.GetTicksMsec() + 8000;
        foreach (double after in new[] { 0.6, 1.5, 3.0 })   // the bag as the server has it now (the answer to the deal can take a moment)
            GetTree().CreateTimer(after).Timeout += () => Safe(() => _client!.RequestItemList());
        // the deal is done: the window closes (UpdateShop tells the server), the next one is opened by talking to the NPC again
        w.Visible = false;
    }

    // ------------------------------------------------------------------ Item enchant (ChooseInventoryItem / scroll 959)
    private int _itemEnchSeen = -1, _itemEnchResultSeen;

    private void UpdateItemEnchant()
    {
        int ver, resultVer;
        bool open;
        int scroll;
        (int Outcome, int Item, long Count, int Version) result;
        lock (_world.Sync)
        {
            ver = _world.ItemEnchantVersion;
            open = _world.ItemEnchantOpen;
            scroll = _world.ItemEnchantScroll;
            result = _world.ItemEnchantResult;
            resultVer = result.Version;
        }
        if (resultVer != _itemEnchResultSeen && resultVer > 0)
        {
            _itemEnchResultSeen = resultVer;
            // Outcome: 0 success, 1 fail destroy, 2 fail keep, 3 blessed fail… — treat 0 as ok.
            ShowNotice(result.Outcome == 0 ? Lang.T("Enchant succeeded.") : Lang.T("Enchant failed."));
        }
        if (ver == _itemEnchSeen) return;
        _itemEnchSeen = ver;
        if (!open) return;
        ShowNotice(Lang.T("Select items.") + (scroll != 0 ? $" ({Names.Item(scroll)})" : ""));
        if (_windows.TryGetValue("Inventory", out var inv) && inv.Visible) Fill("Inventory", inv);
        else OpenWindow("Inventory");
    }

    // ------------------------------------------------------------------ MultiSell (GF 0xD0)
    private const string MultiSellWindow = "MultiSell";
    private int _msSeen = -1;
    private bool _msShown;

    private void UpdateMultiSell()
    {
        int version;
        bool open;
        lock (_world.Sync) { version = _world.Market.MultiSellVersion; open = _world.Market.MultiSellOpen; }
        if (_msShown && _windows.TryGetValue(MultiSellWindow, out var mw) && !mw.Visible)
        {
            _msShown = false;
            lock (_world.Sync) _world.Market.MultiSellOpen = false;
            return;
        }
        if (version == _msSeen || !open) return;
        _msSeen = version;
        ShowMarketWindow(MultiSellWindow, new Vector2(520, 480), FillMultiSell);
        _msShown = true;
    }

    private void FillMultiSell(L2Window w)
    {
        List<MultiSellEntry> entries;
        int listId;
        lock (_world.Sync)
        {
            entries = _world.Market.MultiSell.ToList();
            listId = _world.Market.MultiSellListId;
        }
        w.Body.AddChild(L2Ui.Label($"List {listId}  ({entries.Count})", L2Ui.Small, L2Ui.Dim));
        var scroll = new ScrollContainer { CustomMinimumSize = new Vector2(0, 380), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        var box = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        box.AddThemeConstantOverride("separation", 4);
        scroll.AddChild(box);
        w.Body.AddChild(scroll);
        foreach (var e in entries)
        {
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 6);
            int recv = e.Produced.Count > 0 ? e.Produced[0].Item : 0;
            long recvN = e.Produced.Count > 0 ? e.Produced[0].Count : 0;
            int pay = e.Consumed.Count > 0 ? e.Consumed[0].Item : 0;
            long payN = e.Consumed.Count > 0 ? e.Consumed[0].Count : 0;
            row.AddChild(L2Ui.Slot(ItemIcon(recv), recvN > 1 ? Adena(recvN) : "", null, 36, Names.Item(recv)));
            row.AddChild(L2Ui.Label("←", L2Ui.Font, L2Ui.Gold));
            row.AddChild(L2Ui.Slot(ItemIcon(pay), payN > 1 ? Adena(payN) : "", null, 36, Names.Item(pay)));
            string tip = string.Join("\n",
                e.Produced.Select(p => $"+ {Names.Item(p.Item)} x{p.Count}")
                .Concat(e.Consumed.Select(c => $"- {Names.Item(c.Item)} x{c.Count}")));
            int ex = e.ExchangeId;
            var go = L2Ui.Button(Lang.T("Trade"), () =>
            {
                AskCountPad(Lang.T("Quantity"), 9999, recv, n =>
                {
                    if (n <= 0) return;
                    Safe(() => _client!.MultiSellChoose(listId, ex, n, e.Enchant));
                });
            }, 90);
            go.TooltipText = tip;
            row.AddChild(go);
            box.AddChild(row);
        }
    }
}
