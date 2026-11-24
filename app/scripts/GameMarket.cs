using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using L2Net;

/// <summary>
/// Trade and private stores as the client has them: the trade window (my items, both offers, OK / cancel), the
/// set-up of my store (sell, package sale, buy: items with count and price, a title, start), and a store of another
/// player (buy from a seller, sell to a buyer). Formats: L2Net/Market.cs.
/// </summary>
public partial class GameView
{
    private int _marketSeen = -1;
    private bool _tradeWasOpen;
    private int _manageShown, _viewShown;
    private readonly List<(MarketItem Item, long Count, long Price)> _storeRows = new();
    private readonly List<(MarketItem Item, long Count)> _cart = new();
    private string _storeTitle = "";

    /// <summary>Follows the server: windows open and refresh with its trade and store packets.</summary>
    private void UpdateMarket()
    {
        int version;
        bool open;
        int manage, view, result;
        lock (_world.Sync)
        {
            var m = _world.Market;
            version = m.Version;
            open = m.TradeOpen;
            manage = m.ManageMode;
            view = m.ViewMode;
            result = m.TradeResult;
        }
        if (version == _marketSeen) return;
        _marketSeen = version;
        bool workshop;
        lock (_world.Sync)
        {
            workshop = _world.Market.WorkshopOpen;
            if (workshop)
            {
                _world.Market.WorkshopOpen = false;
                _workshopRows.Clear();
                _workshopRows.AddRange(_world.Market.WorkshopRows);
            }
        }
        if (workshop) ShowMarketWindow("Мастерская", new Vector2(540, 470), FillWorkshop);
        if (open || _tradeWasOpen)
        {
            if (!open)
            {
                // done or cancelled: the client closes the window with a message
                if (_windows.TryGetValue("Обмен", out var tw)) tw.Visible = false;
                ShowNotice(Lang.T(result > 0 ? "Обмен завершён." : "Обмен отменён."));
            }
            else ShowMarketWindow("Обмен", new Vector2(282, 520), FillTrade);
            _tradeWasOpen = open;
        }
        if (manage != 0 && manage != _manageShown)
        {
            _manageShown = manage;
            _storeRows.Clear();
            ShowMarketWindow("Личный магазин", new Vector2(540, 470), FillStoreSetup);
        }
        else if (manage != 0 && _windows.TryGetValue("Личный магазин", out var sw) && sw.Visible) Fill2("Личный магазин", sw, FillStoreSetup);
        if (view != 0)
        {
            if (view != _viewShown) _cart.Clear();
            _viewShown = view;
            ShowMarketWindow("Магазин", new Vector2(480, 440), FillStoreView);
        }
    }

    private void DebugTrade(bool pressed)
    {
        lock (_world.Sync)
        {
            var mk = _world.Market;
            mk.TradeOpen = true;
            mk.Tradable.Clear(); mk.TradeMine.Clear(); mk.TradeTheirs.Clear();
            int[] ids = { 4037, 57, 1060, 1061, 736, 1458, 1459, 17, 1835, 2509, 5575, 6577, 6578, 3031, 1864, 1865, 1866, 1867, 1868, 1869 };
            for (int i = 0; i < ids.Length; i++) mk.Tradable.Add(new MarketItem(100 + i, ids[i], i % 3 == 0 ? 3000 : 1, 0, 0, 0, 0));
            mk.TradeMine.Add(new MarketItem(1, 4037, 300, 0, 0, 0, 0));
            mk.TradeTheirs.Add(new MarketItem(2, 1458, 50, 0, 0, 0, 0));
            mk.MineOk = pressed;
        }
        ShowMarketWindow("Обмен", new Vector2(282, 520), FillTrade);
        if (!pressed) AskCountPad("Монета удачи: сколько шт. переместить?", 3000, 4037, _ => { });
    }

    private void ShowMarketWindow(string name, Vector2 size, Action<L2Window> fill)
    {
        if (!_windows.TryGetValue(name, out var w))
        {
            w = new L2Window(name, size) { Position = new Vector2(CanvasW / 2 - size.X / 2, size.Y > 480 ? 6 : 50) };
            _hudLayer.AddChild(w);
            _windows[name] = w;
        }
        Fill2(name, w, fill);
        w.Visible = true;
        _hudLayer.MoveChild(w, _hudLayer.GetChildCount() - 1);
    }

    private void Fill2(string name, L2Window w, Action<L2Window> fill)
    {
        w.Clear();
        lock (_world.Sync) fill(w);
    }

    private Control ItemCell(MarketItem it, string extra, Action press, bool highlight = false)
    {
        var box = new VBoxContainer { CustomMinimumSize = new Vector2(64, 0) };
        var b = new TextureButton { TextureNormal = ItemIcon(it.Item), IgnoreTextureSize = true, StretchMode = TextureButton.StretchModeEnum.KeepAspectCentered, CustomMinimumSize = new Vector2(36, 36), TooltipText = Names.Item(it.Item) };
        if (highlight) b.Modulate = new Color(1.4f, 1.3f, 0.7f);
        b.Pressed += press;
        box.AddChild(b);
        string name = Names.Item(it.Item);
        if (name.Length > 12) name = name[..12] + "…";
        box.AddChild(L2Ui.Label((it.Enchant > 0 ? $"+{it.Enchant} " : "") + name, 9, L2Ui.Text));
        if (extra.Length > 0) box.AddChild(L2Ui.Label(extra, 9, L2Ui.Gold));
        return box;
    }

    private static GridContainer Grid(int columns)
    {
        var g = new GridContainer { Columns = columns };
        g.AddThemeConstantOverride("h_separation", 4);
        g.AddThemeConstantOverride("v_separation", 4);
        return g;
    }

    /// <summary>A small question: count (up to `max`) and, when `askPrice`, a price; OK calls `done`.</summary>
    private void AskAmount(string title, long max, bool askPrice, long price, Action<long, long> done)
    {
        var w = new L2Window(title, new Vector2(280, askPrice ? 170 : 130)) { Position = new Vector2(CanvasW / 2 - 140, 160) };
        _hudLayer.AddChild(w);
        var count = new SpinBox { MinValue = 1, MaxValue = Math.Max(1, max), Value = max == 1 ? 1 : Math.Min(max, 1), CustomMinimumSize = new Vector2(160, 26), AllowGreater = false };
        var row = new HBoxContainer();
        row.AddChild(L2Ui.Label("Количество", L2Ui.Font, L2Ui.Text).With(l => l.CustomMinimumSize = new Vector2(90, 0)));
        row.AddChild(count);
        w.Body.AddChild(row);
        SpinBox? priceBox = null;
        if (askPrice)
        {
            priceBox = new SpinBox { MinValue = 0, MaxValue = 1e12, Value = Math.Max(0, price), Step = 1, CustomMinimumSize = new Vector2(160, 26) };
            var pr = new HBoxContainer();
            pr.AddChild(L2Ui.Label("Цена", L2Ui.Font, L2Ui.Text).With(l => l.CustomMinimumSize = new Vector2(90, 0)));
            pr.AddChild(priceBox);
            w.Body.AddChild(pr);
        }
        var buttons = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        w.Body.AddChild(buttons);
        buttons.AddChild(L2Ui.Button("ОК", () => { done((long)count.Value, (long)(priceBox?.Value ?? price)); w.QueueFree(); }, 90));
        buttons.AddChild(L2Ui.Button("Отмена", () => w.QueueFree(), 90));
    }

    // ------------------------------------------------------------------ trade
    /// <summary>
    /// The trade window as the GoD client has it (top to bottom): what I can offer (6 x 3 cells, scrolled), the row "На обмен"
    /// (a drop-down of my offer) with adena and the weight gauge, my offer (6 x 3), the partner's name and his offer (6 x 3),
    /// the buttons Принять / Отменить. A tap on my item moves it (a stack asks the count on the number pad). After my Принять
    /// the window is locked (dimmed, cells not tapped) until the partner presses his; both pressed - the server closes it.
    /// </summary>
    private void FillTrade(L2Window w)
    {
        var m = _world.Market;
        string partner = _world.Objects.TryGetValue(m.TradePartner, out var po) ? po.Name : "";
        w.GetNodeOrNull("TradeLock")?.QueueFree();
        bool locked = m.MineOk;
        const int cell = 36, columns = 6;
        Control CellsBox(out GridContainer grid)
        {
            var scroll = new ScrollContainer { CustomMinimumSize = new Vector2(columns * (cell + 1) + 14, 3 * (cell + 1) + 2), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, ScrollDeadzone = 12 };
            var bg = new PanelContainer();
            bg.AddThemeStyleboxOverride("panel", L2Ui.Box("groupbox_df", 3, 3));
            bg.AddChild(scroll);
            grid = new GridContainer { Columns = columns };
            grid.AddThemeConstantOverride("h_separation", 1);
            grid.AddThemeConstantOverride("v_separation", 1);
            scroll.AddChild(grid);
            return bg;
        }
        void FillCells(GridContainer grid, List<MarketItem> items, Func<MarketItem, Action?> press)
        {
            int total = Math.Max(18, (items.Count + columns - 1) / columns * columns);
            for (int i = 0; i < total; i++)
            {
                if (i < items.Count)
                {
                    var it = items[i];
                    string corner = it.Count > 1 ? Short(it.Count) : it.Enchant > 0 ? $"+{it.Enchant}" : "";
                    string tip = (it.Enchant > 0 ? $"+{it.Enchant} " : "") + Names.Item(it.Item) + (it.Count > 1 ? $"\n{Lang.T("Количество")}: {it.Count:N0}" : "");
                    grid.AddChild(L2Ui.Slot(ItemIcon(it.Item), corner, press(it), cell, tip));
                }
                else grid.AddChild(L2Ui.Slot(null, "", null, cell));
            }
        }
        // what I can offer
        w.Body.AddChild(CellsBox(out var mine));
        FillCells(mine, m.Tradable, it => () =>
        {
            if (it.Count <= 1) Safe(() => _client!.TradeAdd(it.ObjectId, 1));
            else AskCountPad($"{Names.Item(it.Item)}: {Lang.T("сколько шт. переместить?")}", it.Count, it.Item, c => Safe(() => _client!.TradeAdd(it.ObjectId, c)));
        });
        // the row "На обмен": the drop-down of my offer, adena, weight
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 4);
        w.Body.AddChild(row);
        string head = m.TradeMine.Count == 0 ? Lang.T("На обмен") : $"{Names.Item(m.TradeMine[^1].Item)} ({m.TradeMine[^1].Count:N0})";
        var drop = new MenuButton { Text = head, CustomMinimumSize = new Vector2(columns * (cell + 1) - 70, 22), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        var popup = drop.GetPopup();
        foreach (var it in m.TradeMine) popup.AddItem($"{(it.Enchant > 0 ? $"+{it.Enchant} " : "")}{Names.Item(it.Item)} ({it.Count:N0})");
        row.AddChild(drop);
        row.AddChild(new TextureRect { Texture = ItemIcon(57), CustomMinimumSize = new Vector2(14, 14), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter });
        var weight = L2Ui.Gauge("exp", 66, 12);
        long wv = Info("Weight"), wm = Math.Max(1, Info("Max weight"));
        L2Ui.SetGauge(weight, wv, wm, $"{wv * 100.0 / wm:0.##}%");
        row.AddChild(weight);
        // my offer
        w.Body.AddChild(CellsBox(out var offer));
        FillCells(offer, m.TradeMine, _ => null);
        // the partner
        w.Body.AddChild(L2Ui.Label(partner, L2Ui.Font, L2Ui.Text));
        w.Body.AddChild(CellsBox(out var theirs));
        FillCells(theirs, m.TradeTheirs, _ => null);
        var buttons = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        buttons.AddThemeConstantOverride("separation", 6);
        w.Body.AddChild(buttons);
        var accept = L2Ui.Button("Принять", () => Safe(() => _client!.TradeConfirm(true)), 100);
        accept.Disabled = locked;
        buttons.AddChild(accept);
        buttons.AddChild(L2Ui.Button("Отменить", () => Safe(() => _client!.TradeConfirm(false)), 100));
        if (locked)
        {
            // my Принять is pressed: everything above the buttons is dimmed and taps do not reach it
            w.AddChild(new ColorRect { Name = "TradeLock", Color = new Color(0, 0, 0, 0.45f), MouseFilter = Control.MouseFilterEnum.Stop, Position = new Vector2(10, 30), Size = new Vector2(w.Size.X - 20, w.Size.Y - 30 - 44) });
        }
    }

    /// <summary>The client's count question with a number pad: the item's line, the typed number, Подтвердить / Отмена and the pad
    /// (1-9, 0, All = the whole stack, B/S = backspace, C = clear).</summary>
    private void AskCountPad(string prompt, long max, int itemId, Action<long> done)
    {
        double now = Time.GetTicksMsec() / 1000.0;
        if (_storeAsk is not null && IsInstanceValid(_storeAsk) || now - _storeAskClosed < 0.6) return;
        var w = new L2Window(Lang.T("Количество"), new Vector2(430, 190)) { Position = new Vector2(CanvasW / 2 - 215, 200) };
        _storeAsk = w;
        _hudLayer.AddChild(w);
        void Close()
        {
            _storeAsk = null;
            _storeAskClosed = Time.GetTicksMsec() / 1000.0;
            w.QueueFree();
        }
        var root = new HBoxContainer();
        root.AddThemeConstantOverride("separation", 8);
        w.Body.AddChild(root);
        var left = new VBoxContainer { CustomMinimumSize = new Vector2(230, 0) };
        root.AddChild(left);
        var line = new HBoxContainer();
        line.AddThemeConstantOverride("separation", 6);
        left.AddChild(line);
        line.AddChild(L2Ui.Slot(ItemIcon(itemId), "", null, 32));
        var text = L2Ui.Label(prompt, L2Ui.Small, L2Ui.Text);
        text.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        text.CustomMinimumSize = new Vector2(180, 32);
        line.AddChild(text);
        var shown = L2Ui.Label("", L2Ui.Font, L2Ui.Gold);
        shown.HorizontalAlignment = HorizontalAlignment.Center;
        left.AddChild(shown);
        var edit = new LineEdit { CustomMinimumSize = new Vector2(220, 26), VirtualKeyboardEnabled = false, VirtualKeyboardType = LineEdit.VirtualKeyboardTypeEnum.Number };
        left.AddChild(edit);
        void Sync() => shown.Text = long.TryParse(edit.Text, out long v) ? v.ToString() : "";
        edit.TextChanged += _ => Sync();
        var buttons = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        buttons.AddThemeConstantOverride("separation", 6);
        left.AddChild(buttons);
        buttons.AddChild(L2Ui.Button("Подтвердить", () =>
        {
            if (!long.TryParse(edit.Text, out long c) || c < 1 || c > max) { ShowNotice(Lang.T("Укажите количество.")); return; }
            Close();
            Callable.From(() => done(c)).CallDeferred();
        }, 100));
        buttons.AddChild(L2Ui.Button("Отмена", Close, 80));
        // the pad
        var pad = new GridContainer { Columns = 4 };
        pad.AddThemeConstantOverride("h_separation", 2);
        pad.AddThemeConstantOverride("v_separation", 2);
        root.AddChild(pad);
        void Key(string label, Action press)
        {
            var b = L2Ui.Button(label, () => { press(); Sync(); }, 34);
            b.CustomMinimumSize = new Vector2(34, 30);
            b.FocusMode = Control.FocusModeEnum.None;
            pad.AddChild(b);
        }
        void Digit(int d) => Key(d.ToString(), () => { if (edit.Text.Length < 12) edit.Text += d; });
        void BackSpace() => edit.Text = edit.Text.Length > 0 ? edit.Text[..^1] : "";
        Digit(1); Digit(2); Digit(3); Key("B/S", BackSpace);
        Digit(4); Digit(5); Digit(6); Key("C", () => edit.Text = "");
        Digit(7); Digit(8); Digit(9); pad.AddChild(new Control());
        Digit(0); Key("All", () => edit.Text = max.ToString());
        edit.GrabFocus();
    }

    // ------------------------------------------------------------------ my store
    /// <summary>
    /// My store as the GoD client's "Personal store (Sell)" window: on the left my items ("Equipment", a grid of cells
    /// with counts), on the right the store's cells ("Sell (n/limit)", 6 x 8); a tap on my item asks the count and
    /// the price and puts it up, a tap on a store cell takes it back. Below: adena, weight, the total price; the
    /// buttons Edit message (the title over the store), Stop selling, Start selling.
    /// </summary>
    private void FillStoreSetup(L2Window w)
    {
        var m = _world.Market;
        bool buy = m.ManageMode == 3;
        string kind = m.ManageMode switch { 1 => "Продажа", 2 => "Пакетная продажа", _ => "Покупка" };
        w.Title = Lang.T("Личная торговая лавка") + " (" + Lang.T(kind) + ")";
        // what the server already has in the store, then what is being added
        if (_storeRows.Count == 0 && m.Listed.Count > 0) _storeRows.AddRange(m.Listed.Select(l => (l, l.Count, l.Price)));
        // the cells the server allows (ExStorageMaxCount, grows with the trade skill)
        int limit = buy ? _world.StoreBuySlots : _world.StoreSellSlots;
        if (limit <= 0) limit = _world.Me.Race == 4 ? 5 : 4;
        // the store's message as it will stand over my head
        w.Body.AddChild(L2Ui.Label(Lang.T("Сообщение") + ": " + (_storeTitle.Length > 0 ? _storeTitle : "—"), L2Ui.Small, new Color(1f, 0.55f, 1f)));
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 6);
        w.Body.AddChild(row);
        Control Column(string title, string right, out GridContainer grid)
        {
            var col = new VBoxContainer();
            var head = new HBoxContainer();
            head.AddChild(L2Ui.Label(title, L2Ui.Small, L2Ui.Text).With(l => l.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill));
            if (right.Length > 0) head.AddChild(L2Ui.Label(right, L2Ui.Small, L2Ui.Text));
            col.AddChild(head);
            var scroll = new ScrollContainer { CustomMinimumSize = new Vector2(6 * 37 + 14, 8 * 37), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, ScrollDeadzone = 12 };
            var bg = new PanelContainer();
            bg.AddThemeStyleboxOverride("panel", L2Ui.Box("groupbox_df", 3, 3));
            bg.AddChild(scroll);
            col.AddChild(bg);
            grid = new GridContainer { Columns = 6 };
            grid.AddThemeConstantOverride("h_separation", 1);
            grid.AddThemeConstantOverride("v_separation", 1);
            scroll.AddChild(grid);
            return col;
        }
        row.AddChild(Column(Lang.T(buy ? "Предметы" : "Снаряжение"), "", out var mine));
        row.AddChild(new TextureRect { Texture = Assets.LoadTrimmed("sys/L2UI_CT1/SkillWnd_DF_ResearchRoot_RightArrow.png"), CustomMinimumSize = new Vector2(16, 0), StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter });
        row.AddChild(Column(Lang.T(buy ? "Покупка" : "Продажа"), $"({_storeRows.Count}/{limit})", out var store));
        foreach (var it in m.Candidates)
        {
            var item = it;
            if (!buy && _storeRows.Any(r => r.Item.ObjectId == it.ObjectId)) continue;
            string corner = it.Count > 1 ? Short(it.Count) : it.Enchant > 0 ? $"+{it.Enchant}" : "";
            mine.AddChild(L2Ui.Slot(ItemIcon(it.Item), corner, () =>
            {
                if (_storeRows.Count >= limit) { ShowNotice(Lang.T("Лавка заполнена.")); return; }
                AskStoreItem(Names.Item(item.Item), buy ? 999999 : item.Count, (c, p) =>
                {
                    _storeRows.RemoveAll(r => r.Item.ObjectId == item.ObjectId);
                    _storeRows.Add((item, c, p));
                    Fill2("Личный магазин", w, FillStoreSetup);
                });
            }, 36, Names.Item(it.Item) + (it.Market > 0 ? $"\n{Lang.T("Цена в магазине")}: {it.Market:N0}" : "")));
        }
        for (int i = 0; i < 48; i++)
        {
            if (i < _storeRows.Count)
            {
                var (it, c, p) = _storeRows[i];
                var item = it;
                store.AddChild(L2Ui.Slot(ItemIcon(it.Item), c > 1 ? Short(c) : "", () =>
                {
                    _storeRows.RemoveAll(r => r.Item.ObjectId == item.ObjectId);
                    Fill2("Личный магазин", w, FillStoreSetup);
                }, 36, $"{Names.Item(it.Item)}\n{Lang.T("Количество")}: {c:N0}\n{Lang.T("Цена")}: {p:N0}"));
            }
            else store.AddChild(L2Ui.Slot(null, "", null, 36));
        }
        // adena and weight under my items, the total price under the store
        var info = new HBoxContainer();
        info.AddThemeConstantOverride("separation", 6);
        w.Body.AddChild(info);
        var left = new VBoxContainer { CustomMinimumSize = new Vector2(6 * 37 + 20, 0) };
        info.AddChild(left);
        Control Field(string label, string value, Control? gauge = null)
        {
            var r = new HBoxContainer();
            r.AddChild(L2Ui.Label(label, L2Ui.Small, L2Ui.Text).With(l => l.CustomMinimumSize = new Vector2(40, 0)));
            if (gauge is not null) { r.AddChild(new Control { CustomMinimumSize = new Vector2(14, 0) }); r.AddChild(gauge); return r; }
            r.AddChild(new TextureRect { Texture = ItemIcon(57), CustomMinimumSize = new Vector2(14, 14), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered });
            var v = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            v.AddThemeStyleboxOverride("panel", L2Ui.Box("groupbox_df", 3, 3));
            v.AddChild(L2Ui.Label(value, L2Ui.Small, L2Ui.Text).With(l => l.HorizontalAlignment = HorizontalAlignment.Right));
            r.AddChild(v);
            return r;
        }
        left.AddChild(Field(Lang.T("аден"), $"{m.Adena:N0}"));
        var weight = L2Ui.Gauge("exp", 140, 12);
        long wv = Info("Weight"), wm = Math.Max(1, Info("Max weight"));
        L2Ui.SetGauge(weight, wv, wm, $"{wv * 100.0 / wm:0.##}%");
        left.AddChild(Field(Lang.T("Вес"), "", weight));
        info.AddChild(new Control { CustomMinimumSize = new Vector2(16, 0) });
        var right = new VBoxContainer { CustomMinimumSize = new Vector2(6 * 37 + 20, 0) };
        info.AddChild(right);
        long total = _storeRows.Sum(r => r.Count * r.Price);
        right.AddChild(Field(Lang.T("Цена"), $"{total:N0}"));
        var buttons = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        buttons.AddThemeConstantOverride("separation", 6);
        w.Body.AddChild(buttons);
        int mode = m.ManageMode;
        buttons.AddChild(L2Ui.Button("Редактирование сообщения", () =>
        {
            var tw = new L2Window(Lang.T("Сообщение лавки"), new Vector2(320, 130)) { Position = new Vector2(CanvasW / 2 - 160, 160) };
            _hudLayer.AddChild(tw);
            var title = new LineEdit { Text = _storeTitle, PlaceholderText = Lang.T("Надпись над магазином"), CustomMinimumSize = new Vector2(280, 26), MaxLength = 29 };
            tw.Body.AddChild(title);
            tw.Body.AddChild(L2Ui.Button("ОК", () => { _storeTitle = title.Text; tw.QueueFree(); Fill2("Личный магазин", w, FillStoreSetup); }, 90));
        }, 170));
        buttons.AddChild(L2Ui.Button(buy ? "Прекращение покупок" : "Прекращение продаж", () =>
        {
            Safe(() => { if (mode == 3) _client!.StoreBuyQuit(); else _client!.StoreSellQuit(); });
            lock (_world.Sync) _world.Market.ManageMode = 0;
            _manageShown = 0;
            _storeRows.Clear();
            w.Visible = false;
        }, 150));
        buttons.AddChild(L2Ui.Button(buy ? "Начало покупок" : "Начало продаж", () =>
        {
            var rows = _storeRows.ToList();
            if (rows.Count == 0) { ShowNotice(Lang.T("Добавьте предметы.")); return; }
            string t = _storeTitle;
            Safe(() =>
            {
                if (mode == 3)
                {
                    if (t.Length > 0) _client!.StoreBuyTitle(t);
                    _client!.StoreBuy(rows.Select(r => (r.Item.Item, r.Item.Enchant, r.Count, r.Price)).ToList());
                }
                else
                {
                    if (t.Length > 0) _client!.StoreSellTitle(t);
                    _client!.StoreSell(mode == 2, rows.Select(r => (r.Item.ObjectId, r.Count, r.Price)).ToList());
                }
            });
            lock (_world.Sync) _world.Market.ManageMode = 0;
            _manageShown = 0;
            w.Visible = false;
        }, 130));
    }

    /// <summary>
    /// The client's question for a store item: the count (empty; the small "All" button puts the whole stack) and the
    /// price of one piece (empty), OK puts it up and closes the question. Nothing is filled in by itself.
    /// </summary>
    private L2Window? _storeAsk;
    private double _storeAskClosed;

    private void AskStoreItem(string title, long max, Action<long, long> done)
    {
        // one question at a time; the tap that closed it (OK over the store's cells) must not open it again
        double now = Time.GetTicksMsec() / 1000.0;
        if (_storeAsk is not null && IsInstanceValid(_storeAsk) || now - _storeAskClosed < 1.0) return;
        var w = new L2Window(title, new Vector2(300, 170)) { Position = new Vector2(CanvasW / 2 - 150, 160) };
        _storeAsk = w;
        _hudLayer.AddChild(w);
        void Close()
        {
            _storeAsk = null;
            _storeAskClosed = Time.GetTicksMsec() / 1000.0;
            w.QueueFree();
        }
        LineEdit Field(string label, Control? extra = null)
        {
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 4);
            row.AddChild(L2Ui.Label(label, L2Ui.Font, L2Ui.Text).With(l => l.CustomMinimumSize = new Vector2(100, 0)));
            var edit = new LineEdit { CustomMinimumSize = new Vector2(120, 26), VirtualKeyboardType = LineEdit.VirtualKeyboardTypeEnum.Number };
            row.AddChild(edit);
            if (extra is not null) row.AddChild(extra);
            w.Body.AddChild(row);
            return edit;
        }
        LineEdit? count = null;
        var all = L2Ui.Button("Все", () => { if (count is not null) count.Text = max.ToString(); }, 50);
        count = Field(Lang.T("Количество"), max > 1 ? all : null);
        if (max == 1) count.Text = "1";
        var price = Field(Lang.T("Цена за 1 шт."));
        var buttons = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        w.Body.AddChild(buttons);
        buttons.AddChild(L2Ui.Button("ОК", () =>
        {
            if (!long.TryParse(count.Text, out long c) || c < 1 || c > max) { ShowNotice(Lang.T("Укажите количество.")); return; }
            if (!long.TryParse(price.Text, out long p) || p < 0) { ShowNotice(Lang.T("Укажите цену.")); return; }
            Close();
            // the store window is rebuilt after the question is gone
            Callable.From(() => done(c, p)).CallDeferred();
        }, 90));
        buttons.AddChild(L2Ui.Button("Отмена", Close, 90));
        count.GrabFocus();
    }

    // ------------------------------------------------------------------ my workshop
    private readonly List<(int Recipe, long Price)> _workshopRows = new();
    private string _workshopTitle = "";
    private static Dictionary<int, (int Level, int Product, int Count, int Mp, int Rate, string Mats)>? _recipes;

    /// <summary>A recipe of the server (icons/recipes.tsv, tools/dat/export_recipes.py): product, materials, MP, %.</summary>
    private static (int Level, int Product, int Count, int Mp, int Rate, string Mats)? Recipe(int id)
    {
        if (_recipes is null)
        {
            _recipes = new();
            string path = Assets.PathOf("icons/recipes.tsv");
            if (System.IO.File.Exists(path))
                foreach (var line in System.IO.File.ReadLines(path))
                {
                    var p = line.Split('\t');
                    if (p.Length >= 7 && int.TryParse(p[0], out int rid))
                        _recipes[rid] = (int.Parse(p[1]), int.Parse(p[2]), int.Parse(p[3]), int.Parse(p[4]), int.Parse(p[5]), p[6]);
                }
        }
        return _recipes.TryGetValue(id, out var r) ? r : null;
    }

    private static string RecipeText(int id)
    {
        if (Recipe(id) is not { } r) return $"#{id}";
        var lines = new List<string> { $"{Names.Item(r.Product)}{(r.Count > 1 ? $" x{r.Count}" : "")}", $"{Lang.T("Уровень")} {r.Level}  MP {r.Mp}  {r.Rate}%" };
        foreach (var m in r.Mats.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var pc = m.Split(':');
            if (pc.Length == 2 && int.TryParse(pc[0], out int item)) lines.Add($"  {Names.Item(item)} x{pc[1]}");
        }
        return string.Join("\n", lines);
    }

    /// <summary>
    /// My workshop (actions 37 dwarven / 51 common), as the client's: my recipes on the left (a tap asks the fee for
    /// making it), what I make for a fee on the right (a tap takes it back), the message over my head, start / stop.
    /// </summary>
    private void FillWorkshop(L2Window w)
    {
        var m = _world.Market;
        w.Title = Lang.T("Личная мастерская") + (m.WorkshopKind == 0 ? " (" + Lang.T("Гномья") + ")" : " (" + Lang.T("Общая") + ")");
        w.Body.AddChild(L2Ui.Label(Lang.T("Сообщение") + ": " + (_workshopTitle.Length > 0 ? _workshopTitle : "—"), L2Ui.Small, new Color(1f, 0.55f, 1f)));
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 6);
        w.Body.AddChild(row);
        Control Column(string title, string right, out GridContainer grid)
        {
            var col = new VBoxContainer();
            var head = new HBoxContainer();
            head.AddChild(L2Ui.Label(title, L2Ui.Small, L2Ui.Text).With(l => l.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill));
            if (right.Length > 0) head.AddChild(L2Ui.Label(right, L2Ui.Small, L2Ui.Text));
            col.AddChild(head);
            var scroll = new ScrollContainer { CustomMinimumSize = new Vector2(6 * 37 + 14, 8 * 37), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, ScrollDeadzone = 12 };
            var bg = new PanelContainer();
            bg.AddThemeStyleboxOverride("panel", L2Ui.Box("groupbox_df", 3, 3));
            bg.AddChild(scroll);
            col.AddChild(bg);
            grid = new GridContainer { Columns = 6 };
            grid.AddThemeConstantOverride("h_separation", 1);
            grid.AddThemeConstantOverride("v_separation", 1);
            scroll.AddChild(grid);
            return col;
        }
        row.AddChild(Column(Lang.T("Рецепты"), $"({m.Recipes.Count})", out var mine));
        row.AddChild(new TextureRect { Texture = Assets.LoadTrimmed("sys/L2UI_CT1/SkillWnd_DF_ResearchRoot_RightArrow.png"), CustomMinimumSize = new Vector2(16, 0), StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter });
        row.AddChild(Column(Lang.T("Изготовление"), $"({_workshopRows.Count})", out var shop));
        foreach (int rid in m.Recipes)
        {
            int recipe = rid;
            if (_workshopRows.Any(r => r.Recipe == rid)) continue;
            var info = Recipe(rid);
            mine.AddChild(L2Ui.Slot(info is { } ri ? ItemIcon(ri.Product) : null, "", () =>
                AskWorkshopFee(Names.Item(Recipe(recipe)?.Product ?? 0), fee =>
                {
                    _workshopRows.RemoveAll(r => r.Recipe == recipe);
                    _workshopRows.Add((recipe, fee));
                    Fill2("Мастерская", w, FillWorkshop);
                }), 36, RecipeText(rid)));
        }
        for (int i = 0; i < 48; i++)
        {
            if (i < _workshopRows.Count)
            {
                var (rid, fee) = _workshopRows[i];
                int recipe = rid;
                shop.AddChild(L2Ui.Slot(Recipe(rid) is { } ri ? ItemIcon(ri.Product) : null, "", () =>
                {
                    _workshopRows.RemoveAll(r => r.Recipe == recipe);
                    Fill2("Мастерская", w, FillWorkshop);
                }, 36, RecipeText(rid) + "\n" + $"{Lang.T("Стоимость")}: {fee:N0}"));
            }
            else shop.AddChild(L2Ui.Slot(null, "", null, 36));
        }
        var buttons = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        buttons.AddThemeConstantOverride("separation", 6);
        w.Body.AddChild(buttons);
        buttons.AddChild(L2Ui.Button("Редактирование сообщения", () =>
        {
            var tw = new L2Window(Lang.T("Сообщение мастерской"), new Vector2(320, 130)) { Position = new Vector2(CanvasW / 2 - 160, 160) };
            _hudLayer.AddChild(tw);
            var title = new LineEdit { Text = _workshopTitle, CustomMinimumSize = new Vector2(280, 26), MaxLength = 29 };
            tw.Body.AddChild(title);
            tw.Body.AddChild(L2Ui.Button("ОК", () => { _workshopTitle = title.Text; tw.QueueFree(); Fill2("Мастерская", w, FillWorkshop); }, 90));
        }, 170));
        buttons.AddChild(L2Ui.Button("Прекращение", () =>
        {
            Safe(() => _client!.WorkshopQuit());
            _workshopRows.Clear();
            w.Visible = false;
        }, 120));
        buttons.AddChild(L2Ui.Button("Начало изготовления", () =>
        {
            if (_workshopRows.Count == 0) { ShowNotice(Lang.T("Добавьте рецепты.")); return; }
            var rows = _workshopRows.ToList();
            string t = _workshopTitle;
            Safe(() =>
            {
                if (t.Length > 0) _client!.WorkshopMessage(t);
                _client!.WorkshopList(rows);
            });
            w.Visible = false;
        }, 170));
    }

    /// <summary>The fee for making one item in my workshop (empty field, OK).</summary>
    private void AskWorkshopFee(string title, Action<long> done)
    {
        double now = Time.GetTicksMsec() / 1000.0;
        if (_storeAsk is not null && IsInstanceValid(_storeAsk) || now - _storeAskClosed < 1.0) return;
        var w = new L2Window(title, new Vector2(300, 130)) { Position = new Vector2(CanvasW / 2 - 150, 160) };
        _storeAsk = w;
        _hudLayer.AddChild(w);
        void Close() { _storeAsk = null; _storeAskClosed = Time.GetTicksMsec() / 1000.0; w.QueueFree(); }
        var row = new HBoxContainer();
        row.AddChild(L2Ui.Label(Lang.T("Стоимость"), L2Ui.Font, L2Ui.Text).With(l => l.CustomMinimumSize = new Vector2(100, 0)));
        var fee = new LineEdit { CustomMinimumSize = new Vector2(150, 26), VirtualKeyboardType = LineEdit.VirtualKeyboardTypeEnum.Number };
        row.AddChild(fee);
        w.Body.AddChild(row);
        var buttons = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        w.Body.AddChild(buttons);
        buttons.AddChild(L2Ui.Button("ОК", () =>
        {
            if (!long.TryParse(fee.Text, out long f) || f < 0) { ShowNotice(Lang.T("Укажите цену.")); return; }
            Close();
            Callable.From(() => done(f)).CallDeferred();
        }, 90));
        buttons.AddChild(L2Ui.Button("Отмена", Close, 90));
        fee.GrabFocus();
    }

    // ------------------------------------------------------------------ another player's store
    private void FillStoreView(L2Window w)
    {
        var m = _world.Market;
        bool sellTo = m.ViewMode == 3;
        string owner = _world.Objects.TryGetValue(m.ViewOwner, out var oo) ? oo.Name : "";
        w.Title = (sellTo ? Lang.T("Скупка") : Lang.T("Магазин")) + " — " + owner;
        w.Body.AddChild(L2Ui.Label($"{Lang.T("Адена")}: {m.Adena:N0}", L2Ui.Small, L2Ui.Gold));
        if (m.ViewMode == 2) w.Body.AddChild(L2Ui.Label("Оптовая продажа: покупается всё сразу.", L2Ui.Small, L2Ui.Dim));
        var grid = Grid(6);
        w.Body.AddChild(grid);
        foreach (var it in m.ViewItems)
        {
            var item = it;
            long max = sellTo ? Math.Min(it.Wanted, Math.Max(0, it.Count)) : it.Count;
            string extra = $"{it.Price:N0}" + (sellTo ? $"  {Lang.T("нужно")} {it.Wanted}" : it.Count > 1 ? $"  x{it.Count}" : "");
            bool inCart = _cart.Any(c => c.Item.ObjectId == it.ObjectId);
            grid.AddChild(ItemCell(it, extra, () =>
            {
                if (m.ViewMode == 2) return;
                if (max <= 0) { ShowNotice(Lang.T("Нет такого предмета.")); return; }
                void Put(long c)
                {
                    _cart.RemoveAll(x => x.Item.ObjectId == item.ObjectId);
                    _cart.Add((item, c));
                    Fill2("Магазин", w, FillStoreView);
                }
                if (max == 1) Put(1); else AskAmount(Names.Item(item.Item), max, false, 0, (c, _) => Put(c));
            }, inCart));
        }
        var cart = m.ViewMode == 2 ? m.ViewItems.Select(i => (i, i.Count)).ToList() : _cart.ToList();
        long total = cart.Sum(c => c.Item1.Price * c.Item2);
        w.Body.AddChild(L2Ui.Label($"{Lang.T("Итого")}: {total:N0}", L2Ui.Font, total > m.Adena && !sellTo ? new Color(1, 0.5f, 0.4f) : L2Ui.Text));
        var buttons = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        w.Body.AddChild(buttons);
        int owner2 = m.ViewOwner;
        buttons.AddChild(L2Ui.Button(sellTo ? "Продать" : "Купить", () =>
        {
            if (cart.Count == 0) { ShowNotice(Lang.T("Выберите предметы.")); return; }
            Safe(() =>
            {
                if (sellTo) _client!.SellToStore(owner2, cart.Select(c => (c.Item1.ObjectId, c.Item1.Item, c.Item1.Enchant, c.Item2, c.Item1.Price)).ToList());
                else _client!.BuyFromStore(owner2, cart.Select(c => (c.Item1.ObjectId, c.Item2, c.Item1.Price)).ToList());
            });
            _cart.Clear();
            lock (_world.Sync) _world.Market.ViewMode = 0;
            _viewShown = 0;
            w.Visible = false;
        }, 120));
        buttons.AddChild(L2Ui.Button("Закрыть", () => { lock (_world.Sync) _world.Market.ViewMode = 0; _viewShown = 0; _cart.Clear(); w.Visible = false; }, 110));
    }
}
