// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Games.EarthBound.State;
using Wol.Games.EarthBound.Text;

namespace Wol.Games.EarthBound.World;

/// <summary>
/// Interactive Escargo Express item storage menu (Store from leader's bag / Retrieve from
/// <see cref="GameState.StoredItems"/>, up to 36 items), rendered onto BG1 via <see cref="TextWindow"/>.
/// </summary>
public sealed class StorageMenu
{
    public const int Capacity = 36;
    private enum Page { Root, Store, Retrieve }

    private readonly GameState _state;
    private readonly ItemTable _items;
    private readonly TextWindow _window;

    private bool _open;
    private Page _page;
    private int _cursor;
    private string? _feedback;

    public bool IsOpen => _open;

    public StorageMenu(GameState state, ItemTable items, TextWindow window)
    {
        _state = state;
        _items = items;
        _window = window;
    }

    public void Open()
    {
        _page = Page.Root;
        _cursor = 0;
        _feedback = null;
        _open = true;
        Redraw();
    }

    public void Close()
    {
        _open = false;
        _feedback = null;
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
                if ((pressed & (EarthBoundGame.ButtonUp | EarthBoundGame.ButtonDown)) != 0) { _cursor ^= 1; Redraw(); }
                else if ((pressed & EarthBoundGame.ButtonB) != 0) Close();
                else if ((pressed & EarthBoundGame.ButtonA) != 0)
                {
                    _page = _cursor == 0 ? Page.Store : Page.Retrieve;
                    _cursor = 0;
                    Redraw();
                }
                break;

            case Page.Store:
            {
                var slots = HeldSlots();
                if ((pressed & EarthBoundGame.ButtonB) != 0) { _page = Page.Root; _cursor = 0; Redraw(); }
                else if (slots.Count > 0 && (pressed & EarthBoundGame.ButtonUp) != 0) { _cursor = (_cursor + slots.Count - 1) % slots.Count; Redraw(); }
                else if (slots.Count > 0 && (pressed & EarthBoundGame.ButtonDown) != 0) { _cursor = (_cursor + 1) % slots.Count; Redraw(); }
                else if (slots.Count > 0 && (pressed & EarthBoundGame.ButtonA) != 0)
                {
                    if (_state.StoredItems.Count >= Capacity) _feedback = "Storage is full!";
                    else
                    {
                        int slot = slots[_cursor];
                        byte id = _state.Leader.Inventory[slot];
                        _state.Leader.Inventory[slot] = 0;
                        _state.StoredItems.Add(id);
                        _feedback = $"Stored {_items.Read(id).Name}.";
                        _cursor = Math.Clamp(_cursor, 0, Math.Max(0, HeldSlots().Count - 1));
                    }
                    Redraw();
                }
                break;
            }

            case Page.Retrieve:
            {
                int count = _state.StoredItems.Count;
                if ((pressed & EarthBoundGame.ButtonB) != 0) { _page = Page.Root; _cursor = 1; Redraw(); }
                else if (count > 0 && (pressed & EarthBoundGame.ButtonUp) != 0) { _cursor = (_cursor + count - 1) % count; Redraw(); }
                else if (count > 0 && (pressed & EarthBoundGame.ButtonDown) != 0) { _cursor = (_cursor + 1) % count; Redraw(); }
                else if (count > 0 && (pressed & EarthBoundGame.ButtonA) != 0)
                {
                    int empty = Array.IndexOf(_state.Leader.Inventory, (byte)0);
                    if (empty < 0) _feedback = "Your bag is full!";
                    else
                    {
                        byte id = _state.StoredItems[_cursor];
                        _state.StoredItems.RemoveAt(_cursor);
                        _state.Leader.Inventory[empty] = id;
                        _feedback = $"Retrieved {_items.Read(id).Name}.";
                        _cursor = Math.Clamp(_cursor, 0, Math.Max(0, _state.StoredItems.Count - 1));
                    }
                    Redraw();
                }
                break;
            }
        }
    }

    private List<int> HeldSlots()
    {
        var slots = new List<int>();
        var inv = _state.Leader.Inventory;
        for (int i = 0; i < inv.Length; i++) if (inv[i] != 0) slots.Add(i);
        return slots;
    }

    private void Redraw()
    {
        if (_feedback != null) { _window.DrawDialogue(new[] { _feedback }, showPrompt: true); return; }
        switch (_page)
        {
            case Page.Root:
                _window.DrawDialogue(new[] { $"Escargo Express ({_state.StoredItems.Count}/{Capacity})", "Store item", "Retrieve item" }, cursorLine: _cursor + 1);
                break;
            case Page.Store:
            {
                var slots = HeldSlots();
                if (slots.Count == 0) { _window.DrawDialogue(new[] { "(Bag is empty)" }, showPrompt: true); break; }
                int start = Math.Clamp(_cursor - 1, 0, Math.Max(0, slots.Count - 4));
                int n = Math.Min(4, slots.Count - start);
                var lines = new string[n];
                for (int i = 0; i < n; i++) lines[i] = _items.Read(_state.Leader.Inventory[slots[start + i]]).Name;
                _window.DrawDialogue(lines, cursorLine: _cursor - start);
                break;
            }
            case Page.Retrieve:
            {
                int count = _state.StoredItems.Count;
                if (count == 0) { _window.DrawDialogue(new[] { "(Nothing stored)" }, showPrompt: true); break; }
                int start = Math.Clamp(_cursor - 1, 0, Math.Max(0, count - 4));
                int n = Math.Min(4, count - start);
                var lines = new string[n];
                for (int i = 0; i < n; i++) lines[i] = _items.Read(_state.StoredItems[start + i]).Name;
                _window.DrawDialogue(lines, cursorLine: _cursor - start);
                break;
            }
        }
    }
}
