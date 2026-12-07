// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Games.EarthBound.State;
using Wol.Games.EarthBound.Text;

namespace Wol.Games.EarthBound.World;

/// <summary>
/// Interactive EarthBound shop menu (Buy / Sell at 50% resale value) backed by <see cref="ShopTable"/> and
/// <see cref="ItemTable"/>, rendered onto BG1 via <see cref="TextWindow"/>.
/// </summary>
public sealed class ShopMenu
{
    private enum Page { Root, Buy, Sell }

    private readonly GameState _state;
    private readonly ShopTable _shops;
    private readonly ItemTable _items;
    private readonly TextWindow _window;

    private bool _open;
    private Page _page;
    private byte[] _stock = Array.Empty<byte>();
    private int _cursor;
    private string? _feedback;

    public bool IsOpen => _open;

    public ShopMenu(GameState state, ShopTable shops, ItemTable items, TextWindow window)
    {
        _state = state;
        _shops = shops;
        _items = items;
        _window = window;
    }

    public void Open(int shopId)
    {
        _stock = _shops.ReadItems(shopId);
        _page = Page.Root;
        _cursor = 0;
        _feedback = null;
        _open = true;
        Redraw();
    }

    public void Close()
    {
        _open = false;
        _window.Clear();
    }

    public void Step(ushort pressed)
    {
        if (!_open || pressed == 0) return;

        if (_feedback != null)
        {
            if ((pressed & (EarthBoundGame.ButtonA | EarthBoundGame.ButtonB)) != 0)
            {
                _feedback = null;
                Redraw();
            }
            return;
        }

        switch (_page)
        {
            case Page.Root:
                if ((pressed & (EarthBoundGame.ButtonUp | EarthBoundGame.ButtonDown)) != 0)
                {
                    _cursor ^= 1;
                    Redraw();
                }
                else if ((pressed & EarthBoundGame.ButtonB) != 0)
                {
                    Close();
                }
                else if ((pressed & EarthBoundGame.ButtonA) != 0)
                {
                    _page = _cursor == 0 ? Page.Buy : Page.Sell;
                    _cursor = 0;
                    Redraw();
                }
                break;

            case Page.Buy:
                if ((pressed & EarthBoundGame.ButtonB) != 0)
                {
                    _page = Page.Root;
                    _cursor = 0;
                    Redraw();
                }
                else if (_stock.Length > 0 && (pressed & EarthBoundGame.ButtonUp) != 0)
                {
                    _cursor = (_cursor + _stock.Length - 1) % _stock.Length;
                    Redraw();
                }
                else if (_stock.Length > 0 && (pressed & EarthBoundGame.ButtonDown) != 0)
                {
                    _cursor = (_cursor + 1) % _stock.Length;
                    Redraw();
                }
                else if (_stock.Length > 0 && (pressed & EarthBoundGame.ButtonA) != 0)
                {
                    BuyItem(_stock[_cursor]);
                    Redraw();
                }
                break;

            case Page.Sell:
            {
                var slots = HeldSlots();
                if ((pressed & EarthBoundGame.ButtonB) != 0)
                {
                    _page = Page.Root;
                    _cursor = 1;
                    Redraw();
                }
                else if (slots.Count > 0 && (pressed & EarthBoundGame.ButtonUp) != 0)
                {
                    _cursor = (_cursor + slots.Count - 1) % slots.Count;
                    Redraw();
                }
                else if (slots.Count > 0 && (pressed & EarthBoundGame.ButtonDown) != 0)
                {
                    _cursor = (_cursor + 1) % slots.Count;
                    Redraw();
                }
                else if (slots.Count > 0 && (pressed & EarthBoundGame.ButtonA) != 0)
                {
                    SellItem(slots[_cursor]);
                    _cursor = Math.Clamp(_cursor, 0, Math.Max(0, HeldSlots().Count - 1));
                    Redraw();
                }
                break;
            }
        }
    }

    private void BuyItem(byte itemId)
    {
        var item = _items.Read(itemId);
        if (_state.Money < item.Price)
        {
            _feedback = $"Not enough cash! (Need ${item.Price})";
            return;
        }
        var inv = _state.Leader.Inventory;
        int empty = Array.IndexOf(inv, (byte)0);
        if (empty < 0)
        {
            _feedback = "Your bag is full!";
            return;
        }
        _state.Money -= item.Price;
        inv[empty] = itemId;
        _feedback = $"Bought {item.Name} for ${item.Price}!";
    }

    private void SellItem(int invSlot)
    {
        var inv = _state.Leader.Inventory;
        var item = _items.Read(inv[invSlot]);
        int resale = item.Price / 2;
        inv[invSlot] = 0;
        _state.Money += resale;
        _feedback = $"Sold {item.Name} for ${resale}!";
    }

    private List<int> HeldSlots()
    {
        var slots = new List<int>();
        var inv = _state.Leader.Inventory;
        for (int i = 0; i < inv.Length; i++)
            if (inv[i] != 0) slots.Add(i);
        return slots;
    }

    private void Redraw()
    {
        if (_feedback != null)
        {
            _window.DrawDialogue(new[] { _feedback, $"Cash: ${_state.Money}" }, showPrompt: true);
            return;
        }
        switch (_page)
        {
            case Page.Root:
                _window.DrawDialogue(new[] { $"Welcome!  Cash: ${_state.Money}", "Buy", "Sell" }, cursorLine: _cursor + 1);
                break;
            case Page.Buy:
            {
                if (_stock.Length == 0) { _window.DrawDialogue(new[] { "(Sold out)" }, showPrompt: true); break; }
                int start = Math.Clamp(_cursor - 1, 0, Math.Max(0, _stock.Length - 4));
                int count = Math.Min(4, _stock.Length - start);
                var names = new string[count];
                var prices = new int[count];
                for (int i = 0; i < count; i++)
                {
                    var it = _items.Read(_stock[start + i]);
                    names[i] = it.Name;
                    prices[i] = it.Price;
                }
                _window.DrawShopList(names, prices, cursorLine: _cursor - start, cash: _state.Money);
                break;
            }
            case Page.Sell:
            {
                var slots = HeldSlots();
                if (slots.Count == 0) { _window.DrawDialogue(new[] { "(Nothing to sell)" }, showPrompt: true); break; }
                int start = Math.Clamp(_cursor - 1, 0, Math.Max(0, slots.Count - 4));
                int count = Math.Min(4, slots.Count - start);
                var names = new string[count];
                var prices = new int[count];
                for (int i = 0; i < count; i++)
                {
                    var it = _items.Read(_state.Leader.Inventory[slots[start + i]]);
                    names[i] = it.Name;
                    prices[i] = it.Price / 2;
                }
                _window.DrawShopList(names, prices, cursorLine: _cursor - start, cash: _state.Money);
                break;
            }
        }
    }
}
