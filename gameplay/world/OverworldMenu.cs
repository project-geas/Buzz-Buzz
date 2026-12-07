// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Games.EarthBound.Battle;
using Wol.Games.EarthBound.State;
using Wol.Games.EarthBound.Text;

namespace Wol.Games.EarthBound.World;

/// <summary>
/// EarthBound's interactive overworld command menu (Talk to, Goods, PSI, Equip, Check, Status) rendered onto BG1 via
/// <see cref="TextWindow"/>. Supports using/equipping items in Goods, unequipping in Equip, out-of-battle Lifeup /
/// Healing / PSI Teleport (from <see cref="PsiTeleportTable"/>) in PSI, and EXP-to-next-level in Status.
/// </summary>
public sealed class OverworldMenu
{
    public enum ActionResult { None, Closed, TalkOrCheck }

    private enum Page { Commands, Goods, Status, Equip, Psi, TeleportDest }

    private static readonly string[] Commands = { "Talk to", "Goods", "PSI", "Equip", "Check", "Status" };
    private static readonly string[] OverworldPsi = { "Lifeup alpha (5PP)", "Healing alpha (5PP)", "Teleport alpha (2PP)" };

    private readonly GameState _state;
    private readonly ItemTable _items;
    private readonly ExpTable _expTable;
    private readonly PsiTeleportTable _psiTeleports;
    private readonly TextWindow _window;
    private readonly Action<int> _onPsiTeleport;

    private bool _open;
    private Page _page = Page.Commands;
    private int _cursor;
    private int _subCursor;
    private int _memberIndex;
    private string? _feedback;
    private bool _dirty;

    public bool IsOpen => _open;

    public OverworldMenu(
        GameState state,
        ItemTable items,
        ExpTable expTable,
        PsiTeleportTable psiTeleports,
        TextWindow window,
        Action<int> onPsiTeleport)
    {
        _state = state;
        _items = items;
        _expTable = expTable;
        _psiTeleports = psiTeleports;
        _window = window;
        _onPsiTeleport = onPsiTeleport;
    }

    public void Open()
    {
        _open = true;
        _page = Page.Commands;
        _cursor = 0;
        _subCursor = 0;
        _feedback = null;
        _dirty = true;
        Redraw();
    }

    public void Close()
    {
        _open = false;
        _feedback = null;
        _window.Clear();
    }

    public ActionResult Step(ushort pressed)
    {
        if (!_open) return ActionResult.None;

        if (_feedback != null)
        {
            if ((pressed & (EarthBoundGame.ButtonA | EarthBoundGame.ButtonB)) != 0)
            {
                _feedback = null;
                _dirty = true;
            }
            if (_dirty) Redraw();
            return ActionResult.None;
        }

        switch (_page)
        {
            case Page.Commands:
                if ((pressed & EarthBoundGame.ButtonUp) != 0) { _cursor = (_cursor + Commands.Length - 1) % Commands.Length; _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonDown) != 0) { _cursor = (_cursor + 1) % Commands.Length; _dirty = true; }
                else if ((pressed & (EarthBoundGame.ButtonLeft | EarthBoundGame.ButtonRight)) != 0) { _cursor = (_cursor + 3) % Commands.Length; _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonB) != 0) { Close(); return ActionResult.Closed; }
                else if ((pressed & EarthBoundGame.ButtonA) != 0)
                {
                    switch (_cursor)
                    {
                        case 0:
                        case 4:
                            Close();
                            return ActionResult.TalkOrCheck;
                        case 1: _page = Page.Goods; _subCursor = 0; _dirty = true; break;
                        case 2: _page = Page.Psi; _subCursor = 0; _dirty = true; break;
                        case 3: _page = Page.Equip; _subCursor = 0; _dirty = true; break;
                        case 5: _page = Page.Status; _dirty = true; break;
                    }
                }
                break;

            case Page.Goods:
            {
                var slots = HeldSlots();
                if ((pressed & EarthBoundGame.ButtonB) != 0) { _page = Page.Commands; _dirty = true; }
                else if (slots.Count > 0 && (pressed & EarthBoundGame.ButtonUp) != 0) { _subCursor = (_subCursor + slots.Count - 1) % slots.Count; _dirty = true; }
                else if (slots.Count > 0 && (pressed & EarthBoundGame.ButtonDown) != 0) { _subCursor = (_subCursor + 1) % slots.Count; _dirty = true; }
                else if (slots.Count > 0 && (pressed & EarthBoundGame.ButtonA) != 0)
                {
                    UseOrEquipGoods(slots[_subCursor]);
                    _subCursor = Math.Clamp(_subCursor, 0, Math.Max(0, HeldSlots().Count - 1));
                    _dirty = true;
                }
                break;
            }

            case Page.Psi:
                if ((pressed & EarthBoundGame.ButtonB) != 0) { _page = Page.Commands; _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonUp) != 0) { _subCursor = (_subCursor + OverworldPsi.Length - 1) % OverworldPsi.Length; _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonDown) != 0) { _subCursor = (_subCursor + 1) % OverworldPsi.Length; _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonA) != 0)
                {
                    CastOverworldPsi(_subCursor);
                    _dirty = true;
                }
                break;

            case Page.TeleportDest:
                if ((pressed & EarthBoundGame.ButtonB) != 0) { _page = Page.Psi; _subCursor = 2; _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonUp) != 0) { _subCursor = (_subCursor + PsiTeleportTable.Count - 1) % PsiTeleportTable.Count; _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonDown) != 0) { _subCursor = (_subCursor + 1) % PsiTeleportTable.Count; _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonA) != 0)
                {
                    int destIdx = _subCursor;
                    if (_state.Leader.Pp >= 2) _state.Leader.Pp -= 2;
                    Close();
                    _onPsiTeleport(destIdx);
                    return ActionResult.Closed;
                }
                break;

            case Page.Equip:
                if ((pressed & EarthBoundGame.ButtonB) != 0) { _page = Page.Commands; _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonLeft) != 0) { CycleMember(-1); _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonRight) != 0) { CycleMember(1); _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonUp) != 0) { _subCursor = (_subCursor + 3) % 4; _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonDown) != 0) { _subCursor = (_subCursor + 1) % 4; _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonA) != 0)
                {
                    UnequipSlot(_subCursor);
                    _dirty = true;
                }
                break;

            case Page.Status:
                if ((pressed & EarthBoundGame.ButtonLeft) != 0) { CycleMember(-1); _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonRight) != 0) { CycleMember(1); _dirty = true; }
                else if ((pressed & (EarthBoundGame.ButtonA | EarthBoundGame.ButtonB)) != 0) { _page = Page.Commands; _dirty = true; }
                break;
        }

        if (_dirty) Redraw();
        return ActionResult.None;
    }

    private void CastOverworldPsi(int index)
    {
        var leader = _state.Leader;
        switch (index)
        {
            case 0: // Lifeup alpha (5 PP)
                if (leader.Pp < 5) { _feedback = "Not enough PP!"; return; }
                leader.Pp -= 5;
                int before = leader.Hp;
                leader.Hp = (ushort)Math.Min(leader.MaxHp, leader.Hp + 30);
                _feedback = $"Lifeup! +{leader.Hp - before} HP!";
                break;

            case 1: // Healing alpha (5 PP)
                if (leader.Pp < 5) { _feedback = "Not enough PP!"; return; }
                leader.Pp -= 5;
                leader.Status = StatusAilment.None;
                _feedback = $"{leader.Name} feels much better!";
                break;

            case 2: // Teleport alpha (2 PP)
                if (leader.Pp < 2) { _feedback = "Not enough PP!"; return; }
                _page = Page.TeleportDest;
                _subCursor = 0;
                break;
        }
    }

    private void CycleMember(int step)
    {
        int count = Math.Max(1, _state.Party.Count);
        _memberIndex = (_memberIndex + count + step) % count;
    }

    private CharacterState ViewedMember()
    {
        if (_state.Party.Count == 0) return _state.Leader;
        int idx = Math.Clamp(_memberIndex, 0, _state.Party.Count - 1);
        byte id = _state.Party[idx];
        return id is >= 1 and <= 4 ? _state.Characters[id - 1] : _state.Leader;
    }

    private void UnequipSlot(int slotIndex)
    {
        var leader = ViewedMember();
        byte equipped = slotIndex switch
        {
            0 => leader.EquippedWeapon,
            1 => leader.EquippedBody,
            2 => leader.EquippedArms,
            _ => leader.EquippedOther,
        };
        if (equipped == 0) { _feedback = "Nothing equipped there."; return; }
        int empty = Array.IndexOf(leader.Inventory, (byte)0);
        if (empty < 0) { _feedback = "Your bag is full!"; return; }

        leader.Inventory[empty] = equipped;
        if (slotIndex == 0) leader.EquippedWeapon = 0;
        else if (slotIndex == 1) leader.EquippedBody = 0;
        else if (slotIndex == 2) leader.EquippedArms = 0;
        else leader.EquippedOther = 0;
        _feedback = $"Unequipped {_items.Read(equipped).Name}.";
    }

    private void Redraw()
    {
        _dirty = false;
        if (_feedback != null)
        {
            _window.DrawDialogue(new[] { _feedback }, showPrompt: true);
            return;
        }

        var leader = _state.Leader;
        switch (_page)
        {
            case Page.Commands:
            {
                var party = new List<CharacterState>(4);
                foreach (byte id in _state.Party)
                    if (id is >= 1 and <= 4) party.Add(_state.Characters[id - 1]);
                if (party.Count == 0) party.Add(_state.Leader);
                _window.DrawOverworldCommandMenu(Commands, _cursor, _state.Money, party);
                break;
            }
            case Page.Goods:
            {
                var slots = HeldSlots();
                if (slots.Count == 0) { _window.DrawDialogue(new[] { "(No items)" }, showPrompt: true); break; }
                int start = Math.Clamp(_subCursor - 1, 0, Math.Max(0, slots.Count - 4));
                int count = Math.Min(4, slots.Count - start);
                var lines = new string[count];
                for (int i = 0; i < count; i++) lines[i] = _items.Read(leader.Inventory[slots[start + i]]).Name;
                _window.DrawDialogue(lines, cursorLine: _subCursor - start);
                break;
            }
            case Page.Psi:
                _window.DrawDialogue(OverworldPsi, cursorLine: _subCursor);
                break;

            case Page.TeleportDest:
            {
                int start = Math.Clamp(_subCursor - 1, 0, PsiTeleportTable.Count - 4);
                var lines = new string[4];
                for (int i = 0; i < 4; i++) lines[i] = _psiTeleports.Read(start + i).Name;
                _window.DrawDialogue(lines, cursorLine: _subCursor - start);
                break;
            }
            case Page.Equip:
            {
                var viewed = ViewedMember();
                _window.DrawDialogue(new[]
                {
                    $"{viewed.Name} Wpn: " + _items.Read(viewed.EquippedWeapon).Name,
                    "Bdy: " + _items.Read(viewed.EquippedBody).Name,
                    "Arm: " + _items.Read(viewed.EquippedArms).Name,
                    "Oth: " + _items.Read(viewed.EquippedOther).Name,
                }, cursorLine: _subCursor);
                break;
            }
            case Page.Status:
            {
                var viewed = ViewedMember();
                int nextExp = Math.Max(0, _expTable.RequiredExp(viewed.Id, viewed.Level + 1) - viewed.Experience);
                _window.DrawStatusSheet(viewed, viewed.EffectiveOffense(_items), viewed.EffectiveDefense(_items), nextExp);
                break;
            }
        }
    }

    private List<int> HeldSlots()
    {
        var slots = new List<int>();
        var inv = _state.Leader.Inventory;
        for (int i = 0; i < inv.Length; i++)
            if (inv[i] != 0) slots.Add(i);
        return slots;
    }

    private void UseOrEquipGoods(int invSlot)
    {
        var leader = _state.Leader;
        byte id = leader.Inventory[invSlot];
        var item = _items.Read(id);

        // Key items with special overworld behaviour.
        if (id == 176) // Bicycle
        {
            if (_state.Party.Count > 1) { _feedback = "Can't ride the bike with friends!"; return; }
            _state.RidingBicycle = !_state.RidingBicycle;
            _feedback = _state.RidingBicycle ? $"{leader.Name} hopped on the Bicycle!" : $"{leader.Name} got off the Bicycle.";
            return;
        }
        if (id == 196) // Sound Stone
        {
            int count = _state.RecordedMelodyCount();
            _feedback = count == 0
                ? "Sound Stone (0/8): No melodies yet."
                : $"Sound Stone ({count}/8): {count} Sanctuary melodies echo softly.";
            return;
        }

        switch (item.Type)
        {
            case 0x10:
            {
                byte prev = leader.EquippedWeapon;
                leader.EquippedWeapon = id;
                leader.Inventory[invSlot] = prev;
                _feedback = $"{leader.Name} equipped {item.Name}!";
                break;
            }
            case 0x14:
            {
                byte prev = leader.EquippedBody;
                leader.EquippedBody = id;
                leader.Inventory[invSlot] = prev;
                _feedback = $"{leader.Name} equipped {item.Name}!";
                break;
            }
            case 0x18:
            {
                byte prev = leader.EquippedArms;
                leader.EquippedArms = id;
                leader.Inventory[invSlot] = prev;
                _feedback = $"{leader.Name} equipped {item.Name}!";
                break;
            }
            case 0x1C:
            {
                byte prev = leader.EquippedOther;
                leader.EquippedOther = id;
                leader.Inventory[invSlot] = prev;
                _feedback = $"{leader.Name} equipped {item.Name}!";
                break;
            }
            case 0x20:
            {
                int heal = Math.Max(10, Math.Abs((int)item.Strength) * 6);
                int before = leader.Hp;
                leader.Hp = (ushort)Math.Min(leader.MaxHp, leader.Hp + heal);
                leader.Inventory[invSlot] = 0;
                _feedback = $"Ate {item.Name}! +{leader.Hp - before} HP!";
                break;
            }
            default:
                _feedback = $"Inspected {item.Name}.";
                break;
        }
    }
}
