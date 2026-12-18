// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Wol.Games.EarthBound.Text;

namespace Wol.Games.EarthBound.World;

/// <summary>
/// The engine's number-entry window, which the retail's control code $18 $0A opens: the ATM's own script
/// ($C6:2D30, TPT 1375) asks for the amount of a withdrawal or a deposit with it, and the shop's sell script
/// ($C5:8BE6) uses it as well. The amount the player enters is left in the working register, which the scripts
/// read back with $1C $0A.
///
/// The retail's prompt is not a window of its own but **the script's own line of dialogue**: the ATM's
/// script writes the text "  $" at $C6:2DDB and then the print of the amount at $C6:2DDE, so the amount
/// stands where the dialogue's text stands, on the last line of the dialogue window, with the dollar sign
/// two characters before the digits and the digits the amount in dollars. The up and down buttons change
/// the digit under the cursor, the left and right buttons move the cursor, the A button confirms and the
/// B button cancels. The amount the player types is in dollars, like every other amount the cartridge hands
/// the game.
/// </summary>
public sealed class AmountPrompt
{
    // The retail's number entry holds five digits: the ATM's own limit is 99,999, and the recording
    // shows five digits on the line, with the cursor starting on the rightmost of them.
    private const int Digits = 5;

    private readonly TextWindow _window;

    private bool _open;
    private readonly int[] _digits = new int[Digits];
    private int _cursor;
    private string[] _lines = Array.Empty<string>();

    public bool IsOpen => _open;

    /// <summary>The amount the player entered, or zero when they cancelled.</summary>
    public int Result { get; private set; }

    public AmountPrompt(TextWindow window) => _window = window;

    public void Open(string[] lines)
    {
        _lines = lines;
        Array.Clear(_digits);
        // The retail opens the entry with the cursor on the last digit, the one the player changes first.
        _cursor = Digits - 1;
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

        if ((pressed & EarthBoundGame.ButtonUp) != 0)
        {
            _digits[_cursor] = (_digits[_cursor] + 1) % 10;
            Redraw();
        }
        else if ((pressed & EarthBoundGame.ButtonDown) != 0)
        {
            _digits[_cursor] = (_digits[_cursor] + 9) % 10;
            Redraw();
        }
        else if ((pressed & EarthBoundGame.ButtonLeft) != 0)
        {
            _cursor = Math.Max(0, _cursor - 1);
            Redraw();
        }
        else if ((pressed & EarthBoundGame.ButtonRight) != 0)
        {
            _cursor = Math.Min(Digits - 1, _cursor + 1);
            Redraw();
        }
        else if ((pressed & EarthBoundGame.ButtonA) != 0)
        {
            Result = Amount();
            Close();
        }
        else if ((pressed & EarthBoundGame.ButtonB) != 0)
        {
            Result = 0;
            Close();
        }
    }

    /// <summary>The amount the player entered, the five digits read as one number of dollars.</summary>
    private int Amount()
    {
        int amount = 0;
        foreach (int digit in _digits) amount = amount * 10 + digit;
        return amount;
    }

    private void Redraw() => _window.DrawNumberEntry(_lines, _digits, _cursor);
}
