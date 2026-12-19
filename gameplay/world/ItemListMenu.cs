// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Games.EarthBound.State;
using Wol.Games.EarthBound.Text;

namespace Wol.Games.EarthBound.World;

/// <summary>
/// The retail's own list window ($19 $19): the list the player picks from. The cartridge's scripts
/// open it in two ways: the shared script for a gift ($C7:DD03) opens the list of the party's members
/// (the second operand is zero) and the shop's sell list ($C5:E456) opens the list of the items to
/// sell (the second operand is one). What the player picks is left in the working register, the way
/// the retail's own scripts read it.
///
/// The window is drawn onto BG1 via <see cref="TextWindow"/>; the retail draws its own, and the shape
/// of this one is the port's: the items' names in a list with the cursor on the one that is chosen.
/// </summary>
public sealed class ItemListMenu
{
    private const int VisibleRows = 4;

    private readonly GameState _state;
    private readonly ItemTable _items;
    private readonly TextWindow _window;

    private bool _open;
    private byte _memberId = 1;
    private int _cursor;
    private List<int> _slots = new();
    private bool _partyList;

    public bool IsOpen => _open;

    /// <summary>What the player picked: the item, or the member, the way the retail's scripts read it.</summary>
    public int Result { get; private set; }

    /// <summary>True when the window is showing the party's members rather than the items to sell.</summary>
    public bool IsPartyList => _partyList;

    /// <summary>The items the window offers, in the order it shows them.</summary>
    public IReadOnlyList<int> ItemIds
    {
        get
        {
            var ids = new List<int>(_slots.Count);
            foreach (int slot in _slots)
                ids.Add(_partyList
                    ? _state.Characters[slot].Id
                    : _state.Characters[_memberId - 1].Inventory[slot]);
            return ids;
        }
    }

    public ItemListMenu(GameState state, ItemTable items, TextWindow window)
    {
        _state = state;
        _items = items;
        _window = window;
    }

    /// <summary>
    /// Opens the list the retail's own script asked for: the party's members (0) or the items the
    /// given member is carrying (1). The member is the one the running script is about, which the
    /// retail's own scripts read out of the working register.
    /// </summary>
    public void Open(byte which, byte memberId)
    {
        _memberId = memberId is >= 1 and <= 4 ? memberId : _state.Leader.Id;
        _partyList = which == 0;
        _cursor = 0;
        Result = 0;
        _slots = _partyList ? PartyMembers() : HeldSlots();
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

        if (_slots.Count == 0)
        {
            Result = 0;
            Close();
            return;
        }

        if ((pressed & EarthBoundGame.ButtonUp) != 0)
        {
            _cursor = (_cursor + _slots.Count - 1) % _slots.Count;
            Redraw();
        }
        else if ((pressed & EarthBoundGame.ButtonDown) != 0)
        {
            _cursor = (_cursor + 1) % _slots.Count;
            Redraw();
        }
        else if ((pressed & EarthBoundGame.ButtonB) != 0)
        {
            Result = 0;
            Close();
        }
        else if ((pressed & EarthBoundGame.ButtonA) != 0)
        {
            Result = _partyList
                ? _state.Characters[_slots[_cursor]].Id
                : _state.Characters[_memberId - 1].Inventory[_slots[_cursor]];
            Close();
        }
    }

    /// <summary>The party members the list shows, the way the retail's own window shows them.</summary>
    private List<int> PartyMembers()
    {
        var members = new List<int>();
        foreach (byte id in _state.Party)
            if (id is >= 1 and <= 4) members.Add(id - 1);
        return members;
    }

    /// <summary>The slots of the member's bag that hold an item.</summary>
    private List<int> HeldSlots()
    {
        var slots = new List<int>();
        var inventory = _state.Characters[_memberId - 1].Inventory;
        for (int i = 0; i < inventory.Length; i++)
            if (inventory[i] != 0) slots.Add(i);
        return slots;
    }

    /// <summary>
    /// Draws the retail's own list window: the list the "$19 $19" opcode opens, the one the gift and
    /// the shop's sell list use. The window stands over the dialogue window, the way the retail draws it.
    /// </summary>
    public void Redraw()
    {
        int start = Math.Clamp(_cursor - 1, 0, Math.Max(0, _slots.Count - VisibleRows));
        int count = Math.Min(VisibleRows, _slots.Count - start);
        var names = new string[count];
        for (int i = 0; i < count; i++)
        {
            names[i] = _partyList
                ? _state.Characters[_slots[start + i]].Name
                : _items.Read(_state.Characters[_memberId - 1].Inventory[_slots[start + i]]).Name;
        }
        // The retail's own list window, the one the "$19 $19" opcode opens: the party's members and
        // the items to sell are the two windows the cartridge names, and each stands where the
        // cartridge says it does.
        _window.DrawListWindow(names, cursorLine: count > 0 ? _cursor - start : -1, _partyList);
    }
}
