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
    private readonly ExpTable _expTable;
    private readonly SaveStorage _saves;
    private readonly TextWindow _window;
    private readonly Action<int> _runScript;

    private bool _open;
    private int _cursor;
    private string[]? _message;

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
        _expTable = expTable;
        _saves = saves;
        _window = window;
        _runScript = runScript;
    }

    public void Open()
    {
        _open = true;
        _cursor = 0;
        _message = null;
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

        const int options = 4;
        if ((pressed & EarthBoundGame.ButtonUp) != 0) { _cursor = (_cursor + options - 1) % options; Redraw(); }
        else if ((pressed & EarthBoundGame.ButtonDown) != 0) { _cursor = (_cursor + 1) % options; Redraw(); }
        else if ((pressed & EarthBoundGame.ButtonB) != 0) Close();
        else if ((pressed & EarthBoundGame.ButtonA) != 0)
        {
            if (_cursor == 0) // Dad: save + EXP to next level
            {
                _saves.Save(_state.Slot, _state);
                var leader = _state.Leader;
                int needed = Math.Max(0, _expTable.RequiredExp(leader.Id, leader.Level + 1) - leader.Experience);
                _message = new[]
                {
                    $"Dad: Saved to File {_state.Slot + 1}!",
                    $"{leader.Name} needs {needed} EXP",
                    $"for Level {leader.Level + 1}. Slammin'!",
                };
                Redraw();
            }
            else if (_cursor == 1) // Mom
            {
                _message = new[] { $"Mom: Take care of yourself, {_state.Leader.Name}!" };
                Redraw();
            }
            else // Escargo Express (2) or Mach Pizza (3): run retail script from PhoneTable
            {
                var contact = _phones.Read(_cursor);
                Close();
                if (contact.TextAddress != 0) _runScript(contact.TextAddress);
            }
        }
    }

    private void Redraw()
    {
        if (_message != null)
        {
            _window.DrawDialogue(_message, showPrompt: true);
            return;
        }
        var lines = new[]
        {
            "Dad (Save)",
            "Mom",
            _phones.Read(2).Name,
            _phones.Read(3).Name,
        };
        _window.DrawDialogue(lines, cursorLine: _cursor);
    }
}
