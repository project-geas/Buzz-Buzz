// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Wol.Games.EarthBound.Battle;
using Wol.Games.EarthBound.State;
using Wol.Games.EarthBound.Text;

namespace Wol.Games.EarthBound.World;

/// <summary>
/// EarthBound's Phone Menu: call Dad (saves progress and reports EXP needed for next level from <see cref="ExpTable"/>),
/// Mom, Escargo Express, or Mach Pizza (running their retail text script from <see cref="PhoneTable"/>).
/// </summary>
public sealed class PhoneMenu
{
    private readonly GameState _state;
    private readonly PhoneTable _phones;
    private readonly SaveStorage _saves;
    private readonly TextWindow _window;
    private readonly Action<int> _runScript;

    private bool _open;
    private int _cursor;
    private string[]? _message;
    private readonly System.Collections.Generic.List<PhoneContact> _visibleContacts = new();

    public bool IsOpen => _open;

    public PhoneMenu(
        GameState state,
        PhoneTable phones,
        ExpTable expTable,
        SaveStorage saves,
        TextWindow window,
        Action<int> runScript)
    {
        _state = state;
        _phones = phones;
        _ = expTable;
        _saves = saves;
        _window = window;
        _runScript = runScript;
    }

    public void Open()
    {
        _open = true;
        _cursor = 0;
        _message = null;
        _visibleContacts.Clear();
        for (int i = 0; i < PhoneTable.Count; i++)
        {
            var c = _phones.Read(i);
            if (string.IsNullOrEmpty(c.Name) || c.TextAddress == 0) continue;
            // Dad (0) and Mom (1) are always reachable; other numbers appear once unlocked (or if flag == 0).
            if (i >= 2 && c.EventFlag != 0 && !_state.GetFlag(c.EventFlag)) continue;
            _visibleContacts.Add(c);
        }
        Redraw();
    }

    public void Close()
    {
        _open = false;
        _message = null;
        _window.Clear();
    }

    public void Step(ushort pressed)
    {
        if (!_open || pressed == 0) return;

        if (_message != null)
        {
            if ((pressed & (EarthBoundGame.ButtonA | EarthBoundGame.ButtonB)) != 0) Close();
            return;
        }

        int options = Math.Max(1, _visibleContacts.Count);
        if ((pressed & EarthBoundGame.ButtonUp) != 0) { _cursor = (_cursor + options - 1) % options; Redraw(); }
        else if ((pressed & EarthBoundGame.ButtonDown) != 0) { _cursor = (_cursor + 1) % options; Redraw(); }
        else if ((pressed & EarthBoundGame.ButtonB) != 0) Close();
        else if ((pressed & EarthBoundGame.ButtonA) != 0 && _cursor < _visibleContacts.Count)
        {
            var contact = _visibleContacts[_cursor];
            if (contact.Index == 0) // Dad: save progress, update respawn checkpoint, and run retail script
            {
                _state.RespawnX = _state.LeaderX;
                _state.RespawnY = _state.LeaderY;
                _saves.Save(_state.Slot, _state);
            }
            else if (contact.Index == 1) // Mom: cures Homesickness on Ness
            {
                foreach (var ch in _state.Characters) ch.CureAilment(StatusAilment.Homesick);
            }
            Close();
            if (contact.TextAddress != 0) _runScript(contact.TextAddress);
        }
    }

    private void Redraw()
    {
        if (_message != null)
        {
            _window.DrawDialogue(_message, showPrompt: true);
            return;
        }
        int page = (_cursor / 4) * 4;
        int count = Math.Min(4, _visibleContacts.Count - page);
        var lines = new string[Math.Max(1, count)];
        for (int i = 0; i < count; i++) lines[i] = _visibleContacts[page + i].Name;
        _window.DrawDialogue(lines, cursorLine: _cursor - page);
    }
}
