// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Wol.Games.EarthBound.Text;

namespace Wol.Games.EarthBound.World;

/// <summary>
/// The engine's number-entry window, which the retail's control code $18 $05 opens: the ATM's own script
/// ($C6:2D30, TPT 1375) asks for the amount of a withdrawal or a deposit with it, and the shop's sell script
/// ($C5:8BE6) uses it as well. The amount the player enters is left in the working register, which the scripts
/// read back with $1C $0A.
///
/// The retail's prompt window is drawn by the engine's code, not by a script, and its code has not been read, so
/// the shape of the window here is the port's own: the amount in a small window, the up and down buttons changing
/// it by one and the left and right buttons by ten, the A button confirming it and the B button cancelling it.
/// </summary>
public sealed class AmountPrompt
{
    private readonly TextWindow _window;

    private bool _open;
    private int _amount;

    public bool IsOpen => _open;

    /// <summary>The amount the player entered, or zero when they cancelled.</summary>
    public int Result { get; private set; }

    public AmountPrompt(TextWindow window) => _window = window;

    public void Open()
    {
        _amount = 0;
        Result = 0;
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

        if ((pressed & (EarthBoundGame.ButtonUp | EarthBoundGame.ButtonDown)) != 0)
        {
            _amount = Math.Max(0, _amount + ((pressed & EarthBoundGame.ButtonUp) != 0 ? -1 : 1));
            Redraw();
        }
        else if ((pressed & (EarthBoundGame.ButtonLeft | EarthBoundGame.ButtonRight)) != 0)
        {
            _amount = Math.Max(0, _amount + ((pressed & EarthBoundGame.ButtonLeft) != 0 ? -10 : 10));
            Redraw();
        }
        else if ((pressed & EarthBoundGame.ButtonA) != 0)
        {
            Result = _amount;
            Close();
        }
        else if ((pressed & EarthBoundGame.ButtonB) != 0)
        {
            Result = 0;
            Close();
        }
    }

    private void Redraw() => _window.DrawAmountPrompt(_amount);
}
