// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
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
    // The retail's shop list window holds seven rows, the seven items a shop has.
    private const int VisibleRows = 7;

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
        int count = Math.Min(VisibleRows, _stock.Length);
        var names = new string[count];
        var prices = new int[count];
        for (int i = 0; i < count; i++)
        {
            var item = _items.Read(_stock[i]);
            names[i] = item.Name;
            prices[i] = item.Price;
        }
        _window.DrawShopList(names, prices, cursorLine: _cursor, cash: _state.Money, PartyMembers());
    }

    /// <summary>The party's members, whose cards the retail keeps on the screen while the shop is open.</summary>
    private List<CharacterState> PartyMembers()
    {
        var party = new List<CharacterState>(4);
        foreach (byte id in _state.Party)
            if (id is >= 1 and <= 4) party.Add(_state.Characters[id - 1]);
        if (party.Count == 0) party.Add(_state.Leader);
        return party;
    }
}
