// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Wol.Games.EarthBound.State;
using Wol.Games.EarthBound.Text;

namespace Wol.Games.EarthBound.World;

/// <summary>
/// Interactive EarthBound ATM menu (Withdraw / Deposit / Check Balance) operating on <see cref="GameState.Money"/>
/// and <see cref="GameState.BankMoney"/>, rendered onto BG1 via <see cref="TextWindow"/>.
/// </summary>
public sealed class AtmMenu
{
    private enum Page { Root, Withdraw, Deposit }

    /// <summary>The amounts the player may choose, in dollars; the money is in cents, so each is scaled
    /// by 100 when it is taken out or put in.</summary>
    private static readonly int[] Amounts = { 10, 50, 100, 500 };

    private readonly GameState _state;
    private readonly TextWindow _window;

    private bool _open;
    private Page _page;
    private int _cursor;
    private string? _feedback;

    public bool IsOpen => _open;

    public AtmMenu(GameState state, TextWindow window)
    {
        _state = state;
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

        if (_page == Page.Root)
        {
            if ((pressed & EarthBoundGame.ButtonUp) != 0) { _cursor = (_cursor + 2) % 3; Redraw(); }
            else if ((pressed & EarthBoundGame.ButtonDown) != 0) { _cursor = (_cursor + 1) % 3; Redraw(); }
            else if ((pressed & EarthBoundGame.ButtonB) != 0) Close();
            else if ((pressed & EarthBoundGame.ButtonA) != 0)
            {
                if (_cursor == 0) { _page = Page.Withdraw; _cursor = 0; }
                else if (_cursor == 1) { _page = Page.Deposit; _cursor = 0; }
                else _feedback = $"Bank: {GameState.MoneyText(_state.BankMoney)}  Cash: {GameState.MoneyText(_state.Money)}";
                Redraw();
            }
        }
        else
        {
            if ((pressed & EarthBoundGame.ButtonUp) != 0) { _cursor = (_cursor + Amounts.Length - 1) % Amounts.Length; Redraw(); }
            else if ((pressed & EarthBoundGame.ButtonDown) != 0) { _cursor = (_cursor + 1) % Amounts.Length; Redraw(); }
            else if ((pressed & EarthBoundGame.ButtonB) != 0) { _page = Page.Root; _cursor = 0; Redraw(); }
            else if ((pressed & EarthBoundGame.ButtonA) != 0)
            {
                int amt = Amounts[_cursor] * 100;
                if (_page == Page.Withdraw)
                {
                    int actual = Math.Min(amt, _state.BankMoney);
                    if (actual <= 0) _feedback = "Your account is empty!";
                    else { _state.BankMoney -= actual; _state.Money += actual; _feedback = $"Withdrew {GameState.MoneyText(actual)}!"; }
                }
                else
                {
                    int actual = Math.Min(amt, _state.Money);
                    if (actual <= 0) _feedback = "No cash on hand!";
                    else { _state.Money -= actual; _state.BankMoney += actual; _feedback = $"Deposited {GameState.MoneyText(actual)}!"; }
                }
                Redraw();
            }
        }
    }

    private void Redraw()
    {
        if (_feedback != null)
        {
            _window.DrawDialogue(new[] { _feedback, $"Bank: {GameState.MoneyText(_state.BankMoney)}  Cash: {GameState.MoneyText(_state.Money)}" }, showPrompt: true);
            return;
        }
        if (_page == Page.Root)
        {
            _window.DrawDialogue(new[] { $"ATM  Bank: ${_state.BankMoney}", "Withdraw", "Deposit", "Check Balance" }, cursorLine: _cursor + 1);
            return;
        }
        var lines = new string[Amounts.Length];
        string verb = _page == Page.Withdraw ? "Withdraw" : "Deposit";
        for (int i = 0; i < Amounts.Length; i++) lines[i] = $"{verb} ${Amounts[i]}";
        _window.DrawDialogue(lines, cursorLine: _cursor);
    }
}
