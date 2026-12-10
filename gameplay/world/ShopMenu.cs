// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Wol.Games.EarthBound.State;
using Wol.Games.EarthBound.Text;

namespace Wol.Games.EarthBound.World;

/// <summary>
/// EarthBound's retail shop item list, opened by the shop scripts' $1A $06 opcode: the shop's items with their
/// prices and the party's cash on hand, drawn onto BG1 via <see cref="TextWindow"/>. The list only picks an item;
/// the running shop script then does the buying, so every line the player reads comes from the cartridge.
/// </summary>
public sealed class ShopMenu
{
    private const int VisibleRows = 4;

    private readonly GameState _state;
    private readonly ShopTable _shops;
    private readonly ItemTable _items;
    private readonly TextWindow _window;

    private bool _open;
    private byte[] _stock = Array.Empty<byte>();
    private int _cursor;
    private int _result;

    public bool IsOpen => _open;

    /// <summary>The retail shop id the list was opened for.</summary>
    public int ShopId { get; private set; }

    /// <summary>The item the player picked, or 0 when the list was cancelled.</summary>
    public int Result => _result;

    public ShopMenu(GameState state, ShopTable shops, ItemTable items, TextWindow window)
    {
        _state = state;
        _shops = shops;
        _items = items;
        _window = window;
    }

    public void Open(int shopId)
    {
        ShopId = shopId;
        _stock = _shops.ReadItems(shopId);
        _cursor = 0;
        _result = 0;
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

        if (_stock.Length == 0)
        {
            _result = 0;
            Close();
            return;
        }

        if ((pressed & EarthBoundGame.ButtonUp) != 0)
        {
            _cursor = (_cursor + _stock.Length - 1) % _stock.Length;
            Redraw();
        }
        else if ((pressed & EarthBoundGame.ButtonDown) != 0)
        {
            _cursor = (_cursor + 1) % _stock.Length;
            Redraw();
        }
        else if ((pressed & EarthBoundGame.ButtonB) != 0)
        {
            _result = 0;
            Close();
        }
        else if ((pressed & EarthBoundGame.ButtonA) != 0)
        {
            _result = _stock[_cursor];
            Close();
        }
    }

    private void Redraw()
    {
        int start = Math.Clamp(_cursor - 1, 0, Math.Max(0, _stock.Length - VisibleRows));
        int count = Math.Min(VisibleRows, _stock.Length - start);
        var names = new string[count];
        var prices = new int[count];
        for (int i = 0; i < count; i++)
        {
            var item = _items.Read(_stock[start + i]);
            names[i] = item.Name;
            prices[i] = item.Price;
        }
        _window.DrawShopList(names, prices, cursorLine: _cursor - start, cash: _state.Money);
    }
}
