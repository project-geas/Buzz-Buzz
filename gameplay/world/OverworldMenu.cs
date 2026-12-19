// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using Wol.Games.EarthBound.Battle;
using Wol.Games.EarthBound.Installation;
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

    private enum Page { Commands, Goods, GoodsAction, GoodsGive, GoodsTarget, Status, PsiInfo, Equip, EquipSlot, Psi, PsiTarget, TeleportDest }

    // Retail "None" label for unequipping ($C4:5C82, right after "(Nothing)" at $C4:5C78).
    private const int EquipNoneText = 0xC45C82, EquipNoneLength = 4;

    // The retail's own labels for the four equipment slots, in the cartridge's own table at $C4:5C2E:
    // "Weapon", "Body", "Arms" and "Other", each six bytes of padding and then the name.
    private const int EquipSlotLabelBase = 0xC45C2E, EquipSlotLabelStride = 0x0F;
    private static readonly int[] EquipSlotLabelLengths = { 6, 4, 4, 5 };

    // The cartridge's own names for the two statistics, from the status template at $EF:A414 and $EF:A420.
    private const int OffenseLabelText = 0xEFA414, OffenseLabelLength = 8;
    private const int DefenseLabelText = 0xEFA420, DefenseLabelLength = 8;

    // The retail command names, in ten-byte slots at $EF:A37A: Talk to, Goods, PSI, Equip, Check and Status.
    // The command window's two columns show them as Talk to / PSI / Check down the left and Goods / Equip /
    // Status down the right.
    private const int TalkToName = 0xEFA37A, TalkToNameLength = 7;
    private const int GoodsName = 0xEFA384, GoodsNameLength = 5;
    private const int PsiName = 0xEFA38E, PsiNameLength = 3;
    private const int EquipName = 0xEFA398, EquipNameLength = 5;
    private const int CheckName = 0xEFA3A2, CheckNameLength = 5;
    private const int StatusName = 0xEFA3AC, StatusNameLength = 6;

    // The retail's four commands for an item, in six-byte slots at $C4:3550: Use, Give, Drop and Help. The
    // cartridge builds that menu when the player picks an item out of the Goods window ($C1:3699), and
    // Nintendo's guide says the same: the player can "select items and Use, Give, Drop, or get Help!"
    // The cartridge's own line for the party member who cannot ride on the bicycle ($C8:015A):
    // "You know that two people can't ride on one bicycle, so of course three or four people on a
    // bike would be impossible!"
    private const int BicycleFriendsAddress = 0xC8015A;

    // The cartridge's own line for the bicycle itself ($C8:0131): "Do you want to rent one?"
    private const int BicycleRentAddress = 0xC80131;

    private const int GoodsActionNames = 0xC43550;
    private const int GoodsActionNameLength = 6;
    private const int GoodsActionCount = 4;

    private readonly string[] _commands;
    private readonly string[] _goodsActions;
    private readonly string _equipNoneLabel;

    private readonly GameState _state;
    private readonly ItemTable _items;
    private readonly ExpTable _expTable;
    private readonly PsiTeleportTable _psiTeleports;
    private readonly PsiTable _psi;
    private readonly TextWindow _window;
    private readonly TextScriptInterpreter _scripts;
    private readonly Action<int> _onPsiTeleport;

    /// <summary>
    /// Opens the retail's own list window: the party's members (0) or the items to sell (1), the way the
    /// retail's own scripts ask for it.
    /// </summary>
    private readonly Action<byte, byte> _openListWindow;

    /// <summary>
    /// The member the player picked in the retail's own list window, when the window has closed. The
    /// overworld's Give command opens that window, and the window hands the member back.
    /// </summary>
    public int? PickedMember { get; set; }

    private bool _open;
    private Page _page = Page.Commands;
    private int _cursor;
    private int _subCursor;
    private int _memberIndex;
    private string? _feedback;
    private bool _dirty;
    private int _psiMemberIndex;
    private int _psiCursor;
    private int _psiInfoCursor;
    private int _psiInfoCategory;
    private bool _psiInfoOnKind;
    private int _chosenFieldPower;
    private int _goodsSlot;
    private int _goodsActionCursor;
    private int _targetCursor;
    private int _equipSlot;
    private int _equipPickCursor;
    private readonly Random _rng = new();

    /// <summary>The Command Window's PSI command, the one retail leaves out when nobody has a power.</summary>
    private const int PsiCommandIndex = 1;

    /// <summary>
    /// The Command Window's grid: the cartridge puts each command at a column and a row ($C3:E964, two
    /// bytes per command: Talk to at 0,0, Goods at 6,0, PSI at 0,1, Equip at 6,1, Check at 0,2 and Status
    /// at 6,2), so the six commands are two columns of three, and the cursor runs down a column and across
    /// to the next one.
    /// </summary>
    private const int CommandRows = 3;
    private const int CommandColumns = 2;

    public bool IsOpen => _open;

    /// <summary>The Command Window's cursor: the command it is on, in the window's own order.</summary>
    public int Cursor => _cursor;


    /// <summary>The retail's four commands for an item: Use, Give, Drop and Help, read from the cartridge.</summary>
    public IReadOnlyList<string> GoodsActions => _goodsActions;

    /// <summary>The line the menu is showing, when it has one of its own to say.</summary>
    public string? Feedback => _feedback;

    public OverworldMenu(
        GameState state,
        CartridgeRom rom,
        ItemTable items,
        ExpTable expTable,
        PsiTeleportTable psiTeleports,
        PsiTable psi,
        TextWindow window,
        TextScriptInterpreter scripts,
        Action<int> onPsiTeleport,
        Action<byte, byte> openListWindow)
    {
        _state = state;
        _items = items;
        _expTable = expTable;
        _psiTeleports = psiTeleports;
        _psi = psi;
        _window = window;
        _scripts = scripts;
        _onPsiTeleport = onPsiTeleport;
        _openListWindow = openListWindow;
        _commands = new[]
        {
            RetailName(rom, TalkToName, TalkToNameLength),
            RetailName(rom, PsiName, PsiNameLength),
            RetailName(rom, CheckName, CheckNameLength),
            RetailName(rom, GoodsName, GoodsNameLength),
            RetailName(rom, EquipName, EquipNameLength),
            RetailName(rom, StatusName, StatusNameLength),
        };
        _goodsActions = new string[GoodsActionCount];
        for (int i = 0; i < GoodsActionCount; i++)
            _goodsActions[i] = RetailName(rom, GoodsActionNames + i * GoodsActionNameLength, GoodsActionNameLength);
        _equipNoneLabel = RetailName(rom, EquipNoneText, EquipNoneLength);
        // The retail's own labels for the four equipment slots, in the cartridge's own table at $C4:5C2E:
        // "Weapon", "Body", "Arms" and "Other". Each is six bytes of padding and then the name.
        for (int i = 0; i < EquipSlotLabels.Length; i++)
            EquipSlotLabels[i] = RetailName(rom, EquipSlotLabelBase + i * EquipSlotLabelStride,
                EquipSlotLabelLengths[i]);
        _offenseLabel = RetailName(rom, OffenseLabelText, OffenseLabelLength);
        _defenseLabel = RetailName(rom, DefenseLabelText, DefenseLabelLength);
    }

    /// <summary>The cartridge's own name for the offense statistic, read from the status template.</summary>
    private readonly string _offenseLabel;

    /// <summary>The cartridge's own name for the defense statistic, read from the status template.</summary>
    private readonly string _defenseLabel;

    /// <summary>The retail's own names for the four equipment slots: Weapon, Body, Arms and Other.</summary>
    public string[] EquipSlotLabels { get; } = new string[4];

    /// <summary>One of the retail strings the cartridge holds at <paramref name="address"/>, read as ASCII + $30.</summary>
    private static string RetailName(CartridgeRom rom, int address, int length)
    {
        var characters = new List<char>();
        var bytes = rom.From(address);
        for (int i = 0; i < length && bytes[i] != 0; i++) characters.Add((char)(bytes[i] - 0x30));
        return new string(characters.ToArray());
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

    /// <summary>
    /// The retail PSI Teleport destinations the party may use. Retail only offers a place the party has already
    /// been — "Teleport to a place where you've previously been" (Nintendo's guide) — and the cartridge records
    /// that as an event flag per destination ($D5:789F).
    /// </summary>
    private List<int> TeleportDestinations()
    {
        var available = new List<int>();
        for (int i = 0; i < PsiTeleportTable.Count; i++)
        {
            var destination = _psiTeleports.Read(i);
            if (destination.EventFlag == 0 || destination.Name.Length == 0) continue;
            if (!_state.GetFlag(destination.EventFlag)) continue;
            available.Add(i);
        }
        return available;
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
                if ((pressed & EarthBoundGame.ButtonUp) != 0) { _cursor = MoveCursor(_cursor, -1, 0); _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonDown) != 0) { _cursor = MoveCursor(_cursor, 1, 0); _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonLeft) != 0) { _cursor = MoveCursor(_cursor, 0, -1); _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonRight) != 0) { _cursor = MoveCursor(_cursor, 0, 1); _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonB) != 0) { Close(); return ActionResult.Closed; }
                else if ((pressed & EarthBoundGame.ButtonA) != 0)
                {
                    switch (_cursor)
                    {
                        case 0: // Talk to
                        case 2: // Check
                            Close();
                            return ActionResult.TalkOrCheck;
                        case 1: _page = Page.Psi; _psiMemberIndex = FirstMemberWithPowers(); _psiCursor = 0; _dirty = true; break;
                        case 3: _page = Page.Goods; _subCursor = 0; _dirty = true; break;
                        case 4: _page = Page.Equip; _subCursor = 0; _dirty = true; break;
                        case 5: _page = Page.Status; _dirty = true; break;
                    }
                }
                break;

            case Page.Goods:
            {
                var member = ViewedMember();
                var slots = HeldSlots(member);
                if ((pressed & EarthBoundGame.ButtonB) != 0) { _page = Page.Commands; _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonLeft) != 0)
                {
                    if (slots.Count > 7 && _subCursor >= 7) _subCursor -= 7;
                    else { CycleMember(-1); _subCursor = 0; }
                    _dirty = true;
                }
                else if ((pressed & EarthBoundGame.ButtonRight) != 0)
                {
                    if (slots.Count > 7 && _subCursor < 7) _subCursor = Math.Min(_subCursor + 7, slots.Count - 1);
                    else { CycleMember(1); _subCursor = 0; }
                    _dirty = true;
                }
                else if (slots.Count > 0 && (pressed & EarthBoundGame.ButtonUp) != 0) { _subCursor = (_subCursor + slots.Count - 1) % slots.Count; _dirty = true; }
                else if (slots.Count > 0 && (pressed & EarthBoundGame.ButtonDown) != 0) { _subCursor = (_subCursor + 1) % slots.Count; _dirty = true; }
                else if (slots.Count > 0 && (pressed & EarthBoundGame.ButtonA) != 0)
                {
                    // The retail opens a menu of the item's own commands when the player picks an item out of
                    // the Goods window ($C1:3699): Use, Give, Drop and Help.
                    _goodsSlot = slots[_subCursor];
                    _goodsActionCursor = 0;
                    _page = Page.GoodsAction;
                    _dirty = true;
                }
                break;
            }

            case Page.GoodsAction:
            {
                if ((pressed & EarthBoundGame.ButtonB) != 0) { _page = Page.Goods; _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonUp) != 0) { _goodsActionCursor = (_goodsActionCursor + GoodsActionCount - 1) % GoodsActionCount; _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonDown) != 0) { _goodsActionCursor = (_goodsActionCursor + 1) % GoodsActionCount; _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonA) != 0)
                {
                    var member = ViewedMember();
                    byte id = member.Inventory[_goodsSlot];
                    switch (_goodsActionCursor)
                    {
                        case 0: // Use
                        {
                            var item = _items.Read(id);
                            bool canTargetAlly = PartyMembers().Count > 1
                                && (item.UseMask & ItemTable.UseOnOthers) != 0
                                && (item.Type is ItemTable.TypeFood or ItemTable.TypeLargeFood or ItemTable.TypeDrink
                                    || (item.Type == ItemTable.TypeMedicine && ItemTable.Medicine(id) != null));
                            if (canTargetAlly)
                            {
                                _targetCursor = Math.Clamp(_memberIndex, 0, PartyMembers().Count - 1);
                                _page = Page.GoodsTarget;
                                break;
                            }
                            UseOrEquipGoods(member, _goodsSlot, member);
                            // The item's own script has taken the window over: the menu is closed and the
                            // cartridge speaks.
                            if (!_open) return ActionResult.None;
                            _page = Page.Goods;
                            _subCursor = Math.Clamp(_subCursor, 0, Math.Max(0, HeldSlots(member).Count - 1));
                            break;
                        }
                        case 1: // Give
                            // The retail's own script for a gift ($C7:DD03) opens the party's members in
                            // the retail's list window ($19 $19), and the window hands back the member
                            // the player picked.
                            _page = Page.GoodsGive;
                            _feedback = null;
                            _openListWindow(0, ViewedMember().Id);
                            break;
                        case 2: // Drop
                            DropGoods(member, _goodsSlot);
                            if (!_open) return ActionResult.None;
                            _page = Page.Goods;
                            _subCursor = Math.Clamp(_subCursor, 0, Math.Max(0, HeldSlots(member).Count - 1));
                            break;
                        case 3: // Help
                            // The retail's Help command runs the item's own script, the one the item's row
                            // points at ($C1:3777).
                            ShowItemScript(id);
                            if (!_open) return ActionResult.None;
                            break;
                    }
                    _dirty = true;
                }
                break;
            }

            case Page.GoodsGive:
            {
                // The retail opens the party's members in its own list window, and the window hands
                // back the member the player picked. The port shows the same window and reads the
                // pick out of it.
                if (PickedMember is int picked)
                {
                    PickedMember = null;
                    var holder = ViewedMember();
                    var receiver = PartyMembers().FirstOrDefault(m => m.Id == picked) ?? holder;
                    GiveGoods(holder, _goodsSlot, receiver);
                    if (!_open) return ActionResult.None;
                    _page = Page.Goods;
                    _subCursor = Math.Clamp(_subCursor, 0, Math.Max(0, HeldSlots(holder).Count - 1));
                    _dirty = true;
                }
                break;
            }

            case Page.GoodsTarget:
            {
                var members = PartyMembers();
                if ((pressed & EarthBoundGame.ButtonB) != 0) { _page = Page.GoodsAction; _dirty = true; }
                else if (members.Count > 0 && (pressed & EarthBoundGame.ButtonUp) != 0) { _targetCursor = (_targetCursor + members.Count - 1) % members.Count; _dirty = true; }
                else if (members.Count > 0 && (pressed & EarthBoundGame.ButtonDown) != 0) { _targetCursor = (_targetCursor + 1) % members.Count; _dirty = true; }
                else if (members.Count > 0 && (pressed & EarthBoundGame.ButtonA) != 0)
                {
                    var holder = ViewedMember();
                    UseOrEquipGoods(holder, _goodsSlot, members[_targetCursor]);
                    if (!_open) return ActionResult.None;
                    _page = Page.Goods;
                    _subCursor = Math.Clamp(_subCursor, 0, Math.Max(0, HeldSlots(holder).Count - 1));
                    _dirty = true;
                }
                break;
            }

            case Page.Psi:
            {
                var powers = FieldPowers();
                if (powers.Count == 0) { _page = Page.Commands; _dirty = true; break; }
                if ((pressed & EarthBoundGame.ButtonB) != 0) { _page = Page.Commands; _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonLeft) != 0) { CyclePsiMember(-1); _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonRight) != 0) { CyclePsiMember(1); _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonUp) != 0) { _psiCursor = (_psiCursor + powers.Count - 1) % powers.Count; _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonDown) != 0) { _psiCursor = (_psiCursor + 1) % powers.Count; _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonA) != 0)
                {
                    int row = powers[_psiCursor];
                    var psi = _psi.Read(row);
                    var caster = PsiMember();
                    if (caster.Pp < psi.PpCost)
                    {
                        _feedback = "@Not enough PP!";
                    }
                    else if (psi.Effect.Kind is PsiEffectKind.Recovery or PsiEffectKind.Cure
                        && psi.Effect.Target != PsiTarget.AllAllies
                        && PartyMembers().Count > 1)
                    {
                        _chosenFieldPower = row;
                        _targetCursor = Math.Clamp(_psiMemberIndex, 0, PartyMembers().Count - 1);
                        _page = Page.PsiTarget;
                    }
                    else
                    {
                        CastOverworldPsi(row, caster);
                    }
                    _dirty = true;
                }
                break;
            }

            case Page.PsiTarget:
            {
                var members = PartyMembers();
                if ((pressed & EarthBoundGame.ButtonB) != 0) { _page = Page.Psi; _dirty = true; }
                else if (members.Count > 0 && (pressed & EarthBoundGame.ButtonUp) != 0) { _targetCursor = (_targetCursor + members.Count - 1) % members.Count; _dirty = true; }
                else if (members.Count > 0 && (pressed & EarthBoundGame.ButtonDown) != 0) { _targetCursor = (_targetCursor + 1) % members.Count; _dirty = true; }
                else if (members.Count > 0 && (pressed & EarthBoundGame.ButtonA) != 0)
                {
                    CastOverworldPsi(_chosenFieldPower, members[_targetCursor]);
                    _page = Page.Psi;
                    _dirty = true;
                }
                break;
            }

            case Page.TeleportDest:
            {
                var destinations = TeleportDestinations();
                if ((pressed & EarthBoundGame.ButtonB) != 0) { _page = Page.Psi; _dirty = true; }
                else if (destinations.Count > 0 && (pressed & EarthBoundGame.ButtonUp) != 0) { _subCursor = (_subCursor + destinations.Count - 1) % destinations.Count; _dirty = true; }
                else if (destinations.Count > 0 && (pressed & EarthBoundGame.ButtonDown) != 0) { _subCursor = (_subCursor + 1) % destinations.Count; _dirty = true; }
                else if (destinations.Count > 0 && (pressed & EarthBoundGame.ButtonA) != 0)
                {
                    int destIdx = destinations[_subCursor];
                    var member = PsiMember();
                    int cost = _psi.Read(_chosenFieldPower).PpCost;
                    if (member.Pp >= cost) member.Pp -= (ushort)cost;
                    Close();
                    _onPsiTeleport(destIdx);
                    return ActionResult.Closed;
                }
                break;
            }

            case Page.Equip:
                if ((pressed & EarthBoundGame.ButtonB) != 0) { _page = Page.Commands; _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonLeft) != 0) { CycleMember(-1); _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonRight) != 0) { CycleMember(1); _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonUp) != 0) { _subCursor = (_subCursor + 3) % 4; _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonDown) != 0) { _subCursor = (_subCursor + 1) % 4; _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonA) != 0)
                {
                    _equipSlot = _subCursor;
                    _equipPickCursor = 0;
                    _page = Page.EquipSlot;
                    _dirty = true;
                }
                break;

            case Page.EquipSlot:
            {
                var candidates = EquippableSlotsFor(ViewedMember(), _equipSlot);
                int total = candidates.Count + 1; // +1 for retail "None" (unequip)
                if ((pressed & EarthBoundGame.ButtonB) != 0) { _page = Page.Equip; _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonUp) != 0) { _equipPickCursor = (_equipPickCursor + total - 1) % total; _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonDown) != 0) { _equipPickCursor = (_equipPickCursor + 1) % total; _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonA) != 0)
                {
                    if (_equipPickCursor >= candidates.Count) UnequipSlot(_equipSlot);
                    else EquipFromBag(ViewedMember(), candidates[_equipPickCursor]);
                    _page = Page.Equip;
                    _dirty = true;
                }
                break;
            }

            case Page.Status:
                if ((pressed & EarthBoundGame.ButtonLeft) != 0) { CycleMember(-1); _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonRight) != 0) { CycleMember(1); _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonA) != 0) { _page = Page.PsiInfo; _psiInfoCursor = 0; _psiInfoOnKind = true; _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonB) != 0) { _page = Page.Commands; _dirty = true; }
                break;

            case Page.PsiInfo:
            {
                // The retail's PSI info screen has the cursor on the kinds of power or on the powers of the
                // kind that is chosen, and it is drawn differently for the two: on the powers the box of what
                // the power aims at and what it costs stands over the lower part of the window of the kinds,
                // and the cartridge's own description of the power stands in a window below them.
                var powers = _psi.LearnedPowers(ViewedMember(), _psiInfoCategory, _state.FavoriteThing);
                if ((pressed & EarthBoundGame.ButtonB) != 0)
                {
                    if (_psiInfoOnKind) _page = Page.Status;
                    else _psiInfoOnKind = true;
                    _dirty = true;
                }
                else if (_psiInfoOnKind)
                {
                    if ((pressed & EarthBoundGame.ButtonUp) != 0) { _psiInfoCategory = (_psiInfoCategory + PsiTable.CategoryCount - 1) % PsiTable.CategoryCount; _dirty = true; }
                    else if ((pressed & EarthBoundGame.ButtonDown) != 0) { _psiInfoCategory = (_psiInfoCategory + 1) % PsiTable.CategoryCount; _dirty = true; }
                    else if ((pressed & EarthBoundGame.ButtonA) != 0) { _psiInfoOnKind = false; _psiInfoCursor = 0; _dirty = true; }
                }
                else
                {
                    if (powers.Count > 0 && (pressed & EarthBoundGame.ButtonUp) != 0) { _psiInfoCursor = Math.Max(0, _psiInfoCursor - 1); _dirty = true; }
                    else if (powers.Count > 0 && (pressed & EarthBoundGame.ButtonDown) != 0) { _psiInfoCursor = Math.Min(powers.Count - 1, _psiInfoCursor + 1); _dirty = true; }
                    else if ((pressed & EarthBoundGame.ButtonLeft) != 0) { _psiInfoOnKind = true; _dirty = true; }
                }
                break;
            }
        }

        if (_dirty) Redraw();
        return ActionResult.None;
    }

    /// <summary>
    /// Uses a power outside a battle: Life-Up restores the hit points of the member, Heal clears the
    /// member's ailment, and Teleport opens the list of the towns the party has been to.
    /// </summary>
    private void CastOverworldPsi(int row, CharacterState selectedTarget)
    {
        var member = PsiMember();
        var psi = _psi.Read(row);
        // The cartridge's own line for a power with too few points ($C8:FAAA).
        if (member.Pp < psi.PpCost) { _feedback = "@Not enough PP!"; return; }
        switch (psi.Effect.Kind)
        {
            case PsiEffectKind.Recovery:
            {
                member.Pp -= (ushort)psi.PpCost;
                int healed = 0;
                foreach (var target in Targets(psi, selectedTarget))
                {
                    int amount = psi.Effect.FullRecovery
                        ? target.MaxHp
                        : _rng.Next(psi.Effect.MinAmount, psi.Effect.MaxAmount + 1);
                    int before = target.Hp;
                    target.Hp = (ushort)Math.Min(target.MaxHp, target.Hp + amount);
                    healed += target.Hp - before;
                }
                var labelTarget = psi.Effect.Target == PsiTarget.AllAllies ? member : selectedTarget;
                // The retail's own field message ($EF:69BA): the character's name, then the hit points
                // restored on the line below.
                _feedback = psi.Effect.FullRecovery
                    ? $"@{labelTarget.Name}'s HP are maxed out!"
                    : $"@{labelTarget.Name} recovered {healed} HP!";
                break;
            }
            case PsiEffectKind.Cure:
            {
                member.Pp -= (ushort)psi.PpCost;
                var cures = _psi.HealCures(psi.Tier);
                var labelTarget = psi.Effect.Target == PsiTarget.AllAllies ? member : selectedTarget;
                // The retail's own line for a character who is cured is the one that names the condition it
                // cured, and its dispatcher ($C2:9AEA) reads the condition out of the character's record.
                // So the port reads the condition before it is cleared and says the line for it.
                int cureLine = ItemTable.CureMessageFor(labelTarget, labelTarget.Status);
                foreach (var target in Targets(psi, selectedTarget))
                {
                    if (cures.Contains(target.Status)) target.Status = StatusAilment.None;
                    // The gamma tier revives the unconscious without maxing the hit points out; the omega tier
                    // maxes them out as it revives.
                    if (target.Status == StatusAilment.Unconscious && _psi.HealRevives(psi.Tier))
                    {
                        target.Status = StatusAilment.None;
                        target.Hp = _psi.HealMaxesHp(psi.Tier) ? target.MaxHp : (ushort)Math.Max(1, (int)target.Hp);
                    }
                }
                // The retail's own line for a character who is cured.
                ShowCharacterMessage(labelTarget, cureLine);
                break;
            }
            case PsiEffectKind.Overworld:
                _chosenFieldPower = row;
                _page = Page.TeleportDest;
                _subCursor = 0;
                break;
        }
    }

    /// <summary>The members a power reaches: the one that used it, or the whole party when it reaches all.</summary>
    private List<CharacterState> Targets(PsiConfig psi, CharacterState member)
    {
        if (psi.Effect.Target != PsiTarget.AllAllies) return new List<CharacterState> { member };
        var party = new List<CharacterState>();
        foreach (byte id in _state.Party)
            if (id is >= 1 and <= 4) party.Add(_state.Characters[id - 1]);
        return party;
    }

    /// <summary>The powers the listed party member can use outside a battle.</summary>
    private List<int> FieldPowers() => _psi.FieldPowers(PsiMember());

    /// <summary>The party member whose powers the PSI page lists.</summary>
    private CharacterState PsiMember()
    {
        if (_state.Party.Count == 0) return _state.Leader;
        int idx = Math.Clamp(_psiMemberIndex, 0, _state.Party.Count - 1);
        byte id = _state.Party[idx];
        return id is >= 1 and <= 4 ? _state.Characters[id - 1] : _state.Leader;
    }

    /// <summary>
    /// The first party member with a PSI power, the one the retail code picks for the field PSI list: its
    /// own routine ($C1:C373) walks the party and takes the first member that has one.
    /// </summary>
    private int FirstMemberWithPowers()
    {
        for (int i = 0; i < _state.Party.Count; i++)
        {
            byte id = _state.Party[i];
            if (id is >= 1 and <= 4 && _state.Characters[id - 1].LearnedPsi.Count > 0) return i;
        }
        return 0;
    }

    /// <summary>Steps to the next party member whose powers the PSI page lists.</summary>
    private void CyclePsiMember(int step)
    {
        int count = Math.Max(1, _state.Party.Count);
        _psiMemberIndex = (_psiMemberIndex + count + step) % count;
        _psiCursor = 0;
    }

    /// <summary>
    /// Whether anyone in the party has a PSI power. Retail leaves the PSI command out of the Command
    /// Window when nobody has one: "if you have not yet realized any of your PSI powers, or no one is
    /// present that uses PSI, this option does not appear in the Command Window" (Nintendo's guide).
    /// </summary>
    private bool PartyHasPsi()
    {
        foreach (byte id in _state.Party)
            if (id is >= 1 and <= 4 && _state.Characters[id - 1].LearnedPsi.Count > 0) return true;
        return false;
    }

    /// <summary>Whether the Command Window shows the command at the given slot.</summary>
    private bool CommandShown(int index) => index != PsiCommandIndex || PartyHasPsi();

    /// <summary>The party members the retail's windows show, in the order they stand.</summary>
    private List<CharacterState> PartyMembers()
    {
        var party = new List<CharacterState>(4);
        foreach (byte id in _state.Party)
            if (id is >= 1 and <= 4) party.Add(_state.Characters[id - 1]);
        if (party.Count == 0) party.Add(_state.Leader);
        return party;
    }

    /// <summary>The labels of the overworld commands, with the ones the party cannot use left blank.</summary>
    private string[] CommandLabels()
    {
        var labels = new string[_commands.Length];
        for (int i = 0; i < _commands.Length; i++) labels[i] = CommandShown(i) ? _commands[i] : "";
        return labels;
    }

    /// <summary>
    /// Moves the Command Window's cursor over the retail two-column, three-row grid. The retail code adds a
    /// step for the row and a whole column for the column, and leaves the cursor where it is when the step
    /// would take it off the grid ($C1:3D42, the menu code the battle command window uses as well), so the
    /// cursor never wraps round; a step over a command the window does not show goes on to the next one.
    /// </summary>
    private int MoveCursor(int from, int rowDelta, int columnDelta)
    {
        int row = from % CommandRows;
        int column = from / CommandRows;
        for (int step = 1; step <= CommandRows * CommandColumns; step++)
        {
            int nextRow = row + rowDelta * step;
            int nextColumn = column + columnDelta * step;
            if (nextRow < 0 || nextRow >= CommandRows) return from;
            if (nextColumn < 0 || nextColumn >= CommandColumns) return from;
            int index = nextColumn * CommandRows + nextRow;
            if (CommandShown(index)) return index;
        }
        return from;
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

    private List<int> EquippableSlotsFor(CharacterState member, int slotIndex)
    {
        var list = new List<int>();
        for (int i = 0; i < member.Inventory.Length; i++)
        {
            byte id = member.Inventory[i];
            if (id == 0) continue;
            var item = _items.Read(id);
            if (!ItemTable.CanBeUsedBy(item, member.Id)) continue;
            bool matches = slotIndex switch
            {
                0 => item.Type is ItemTable.TypeWeapon or ItemTable.TypeBeamWeapon,
                1 => item.Type is ItemTable.TypeBody or ItemTable.TypeCharm,
                2 => item.Type == ItemTable.TypeArms,
                _ => item.Type == ItemTable.TypeOther,
            };
            if (matches) list.Add(i);
        }
        return list;
    }

    /// <summary>
    /// Equips the item in the member's bag, the way the retail's own Equip command does.
    ///
    /// The retail's Equip command is $C1:AA5D, and its refusal dispatch is $C1:A795. The dispatch asks
    /// the cartridge's own check ($C1:196A) whether the character may wear the item at all, and it has
    /// two exits:
    ///
    ///   * the character may not wear the item: the retail runs the system script 7 ($C7:7E86, "@&lt;name&gt;
    ///     tried to equip the &lt;item&gt;. But &lt;item&gt; wasn't meant for &lt;name&gt;.") and nothing is
    ///     equipped;
    ///   * the character may wear it: the retail runs the equip ($C1:AA18), which runs the system script
    ///     10 ($C7:7ED5) and then the system script 5 ($C7:7E12, "@&lt;name&gt; equipped the &lt;item&gt;
    ///     instead."), and equips the item.
    ///
    /// Either way the command ends with the system script 6 ($C7:7E34, "@&lt;name&gt; could not equip the
    /// &lt;item&gt;. Since there was no alternative, &lt;pronoun&gt; fought with &lt;possessive&gt; revious
    /// weapon."), which is the line that says the character kept the weapon they had.
    ///
    /// What says whether the character may wear the item is the item's own use mask (byte 28 of its row),
    /// the list of the party members who may wear it: the cartridge's own item descriptions say so, for
    /// the Cracked bat's is "@Ness can equip this weapon." and the Fry pan's is "@Paula can equip this
    /// weapon.".
    /// </summary>
    private void EquipFromBag(CharacterState member, int invSlot)
    {
        byte id = member.Inventory[invSlot];
        var item = _items.Read(id);

        // The retail's check at $C1:196A asks the item's own text whether the character may wear it,
        // and $C1:A7BC branches on the answer: not zero -> the refusal, zero -> the equip.
        if (!ItemTable.CanBeUsedBy(item, member.Id))
        {
            ShowItemMessage(member, id, ItemTable.NotMeantForMessageAddress,
                then: ItemTable.CouldNotEquipMessageAddress);
            return;
        }

        byte prev = member.Equip(item);
        member.Inventory[invSlot] = prev;
        ShowItemMessage(member, id, ItemTable.EquippedMessageAddress,
            then: ItemTable.CouldNotEquipMessageAddress);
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
        // A slot with nothing in it has nothing to take off, and the retail's page says so with the slot's own
        // label ("None"), so there is nothing to say here either.
        if (equipped == 0) return;
        int empty = Array.IndexOf(leader.Inventory, (byte)0);
        // The retail's own lines: the bag is full, the item is taken off the character.
        if (empty < 0)
        {
            ShowItemMessage(leader, equipped, ItemTable.BagFullMessageAddress);
            return;
        }

        leader.Inventory[empty] = equipped;
        if (slotIndex == 0) leader.EquippedWeapon = 0;
        else if (slotIndex == 1) leader.EquippedBody = 0;
        else if (slotIndex == 2) leader.EquippedArms = 0;
        else leader.EquippedOther = 0;
        ShowItemMessage(leader, equipped, ItemTable.TookOffMessageAddress);
    }

    private void Redraw()
    {
        _dirty = false;
        if (_feedback != null)
        {
            _window.DrawDialogue(_feedback.Split('\n'), showPrompt: true);
            return;
        }

        var leader = _state.Leader;
        switch (_page)
        {
            case Page.Commands:
            {
                _window.DrawOverworldCommandMenu(CommandLabels(), _cursor, _state.Money, PartyMembers());
                break;
            }
            case Page.Goods:
            {
                var member = ViewedMember();
                var slots = HeldSlots(member);
                if (slots.Count == 0) { _window.DrawDialogue(new[] { _items.EmptyListName() }, showPrompt: true); break; }
                var names = new string[slots.Count];
                for (int i = 0; i < slots.Count; i++) names[i] = _items.Read(member.Inventory[slots[i]]).Name;
                _window.DrawGoodsMenu(member.Name, names, Math.Clamp(_subCursor, 0, slots.Count - 1), PartyMembers(), _state.Money, CommandLabels());
                break;
            }
            case Page.GoodsAction:
            {
                _window.DrawDialogue(_goodsActions, cursorLine: _goodsActionCursor);
                break;
            }
            case Page.GoodsGive:
                // The retail's own list window draws this, so the menu draws nothing over it.
                break;
            case Page.GoodsTarget:
            case Page.PsiTarget:
            {
                var members = PartyMembers();
                var names = new string[members.Count];
                for (int i = 0; i < members.Count; i++)
                    names[i] = $"{members[i].Name}  HP {members[i].Hp}/{members[i].MaxHp}";
                _window.DrawDialogue(names, cursorLine: members.Count > 0 ? Math.Clamp(_targetCursor, 0, members.Count - 1) : -1);
                break;
            }
            case Page.Psi:
            {
                var powers = FieldPowers();
                if (powers.Count == 0) { _window.DrawDialogue(new[] { "(No PSI)" }, showPrompt: true); break; }
                var member = PsiMember();
                var names = new List<string>();
                foreach (int row in powers) names.Add(_psi.ListName(row));
                int index = Math.Clamp(_psiCursor, 0, Math.Max(0, names.Count - 1));
                // The retail keeps the command window on the screen under the PSI menu it opens from it.
                // The retail's own wording for what the power aims at, and the label it writes the cost with.
                _window.DrawFieldPsiMenu(member.Name, names, index, _psi.TargetText(powers[index]),
                    _psi.PpCostLabel(), _psi.Read(powers[index]).PpCost, CommandLabels(), _state.Money,
                    PartyMembers());
                break;
            }

            case Page.TeleportDest:
            {
                var destinations = TeleportDestinations();
                int start = Math.Clamp(_subCursor - 1, 0, Math.Max(0, destinations.Count - 4));
                int count = Math.Min(4, destinations.Count - start);
                var lines = new string[count];
                for (int i = 0; i < count; i++) lines[i] = _psiTeleports.Read(destinations[start + i]).Name;
                _window.DrawDialogue(lines, cursorLine: count > 0 ? _subCursor - start : -1);
                break;
            }
            case Page.Equip:
            {
                var viewed = ViewedMember();
                // The retail's own names for the four slots, read from the cartridge's own table.
                _window.DrawDialogue(new[]
                {
                    $"{viewed.Name} " + EquipSlotLabels[0] + ": " + _items.Read(viewed.EquippedWeapon).Name,
                    EquipSlotLabels[1] + ": " + _items.Read(viewed.EquippedBody).Name,
                    EquipSlotLabels[2] + ": " + _items.Read(viewed.EquippedArms).Name,
                    EquipSlotLabels[3] + ": " + _items.Read(viewed.EquippedOther).Name,
                }, cursorLine: _subCursor);
                break;
            }
            case Page.EquipSlot:
            {
                var viewed = ViewedMember();
                var candidates = EquippableSlotsFor(viewed, _equipSlot);
                int total = candidates.Count + 1;
                int cur = Math.Clamp(_equipPickCursor, 0, total - 1);
                int oldOff = viewed.EffectiveOffense(_items);
                int oldDef = viewed.EffectiveDefense(_items);
                int curEquipId = _equipSlot switch { 0 => viewed.EquippedWeapon, 1 => viewed.EquippedBody, 2 => viewed.EquippedArms, _ => viewed.EquippedOther };
                int curStr = curEquipId != 0 ? viewed.EquipPrimaryStat(_items.Read(curEquipId)) : 0;
                int newStr = cur < candidates.Count ? viewed.EquipPrimaryStat(_items.Read(viewed.Inventory[candidates[cur]])) : 0;
                int newOff = _equipSlot == 0 ? oldOff - curStr + newStr : oldOff;
                int newDef = _equipSlot != 0 ? oldDef - curStr + newStr : oldDef;
                // The cartridge's own names for the two statistics, from the status template ($EF:A414 and
                // $EF:A420), so the preview says what the retail's own status screen says.
                string preview = _equipSlot == 0
                    ? $"{_offenseLabel} {oldOff}->{newOff}"
                    : $"{_defenseLabel} {oldDef}->{newDef}";

                int start = Math.Clamp(cur - 1, 0, Math.Max(0, total - 3));
                int count = Math.Min(3, total - start);
                var lines = new string[count + 1];
                lines[0] = $"{viewed.Name} ({preview})";
                for (int i = 0; i < count; i++)
                {
                    int idx = start + i;
                    lines[i + 1] = idx < candidates.Count ? _items.Read(viewed.Inventory[candidates[idx]]).Name : _equipNoneLabel;
                }
                _window.DrawDialogue(lines, cursorLine: (cur - start) + 1);
                break;
            }
            case Page.Status:
            {
                var viewed = ViewedMember();
                int nextExp = Math.Max(0, _expTable.RequiredExp(viewed.Id, viewed.Level + 1) - viewed.Experience);
                _window.DrawStatusSheet(viewed, viewed.EffectiveOffense(_items), viewed.EffectiveDefense(_items), nextExp, PartyMembers(),
                    viewed.EffectiveSpeed(_items), viewed.EffectiveGuts(_items), viewed.EffectiveLuck(_items));
                break;
            }
            case Page.PsiInfo:
            {
                var viewed = ViewedMember();
                var powers = _psi.LearnedPowers(viewed, _psiInfoCategory, _state.FavoriteThing);
                int index = Math.Clamp(_psiInfoCursor, 0, Math.Max(0, powers.Count - 1));
                var description = powers.Count > 0
                    ? _psi.Description(powers[index].Row, viewed.Name)
                    : new List<string>();
                string target = powers.Count > 0 ? _psi.TargetText(powers[index].Row) : "";
                int cost = powers.Count > 0 ? _psi.Read(powers[index].Row).PpCost : 0;
                var kindNames = new List<string>();
                for (int kind = 0; kind < PsiTable.CategoryCount; kind++) kindNames.Add(_psi.CategoryName(kind));
                _window.DrawPsiInfoSheet(kindNames, _psiInfoOnKind ? _psiInfoCategory : -1, powers, index,
                    cursorArrow: true, target, _psi.PpCostLabel(), cost, description, PartyMembers());
                break;
            }
        }
    }

    /// <summary>The slots of the member's bag that hold an item.</summary>
    private List<int> HeldSlots(CharacterState member)
    {
        var slots = new List<int>();
        var inv = member.Inventory;
        for (int i = 0; i < inv.Length; i++)
            if (inv[i] != 0) slots.Add(i);
        return slots;
    }

    /// <summary>
    /// Uses the item in the given slot of the leader's bag. The item's own row says what the item is and what
    /// it does, and the item's own script is the retail's wording for it: the cartridge names the item, says
    /// where it may be worn and what it does, and the port lets the cartridge speak.
    /// </summary>
    private void UseOrEquipGoods(CharacterState holder, int invSlot, CharacterState? target = null)
    {
        var leader = holder;
        var recipient = target ?? holder;
        byte id = leader.Inventory[invSlot];
        var item = _items.Read(id);

        // Key items with special overworld behaviour.
        if (id == 176) // Bicycle
        {
            if (_state.Party.Count > 1)
            {
                // The cartridge's own line for it ($C8:015A): two people cannot ride on one bicycle.
                // The cartridge's script says it in three pages, one for each press of the button,
                // and the port shows the first of them.
                _scripts.Start(BicycleFriendsAddress);
                _scripts.ActorName = holder.Name;
                _scripts.SubjectName = holder.Name;
                return;
            }
            // The cartridge's own line for the bicycle ($C8:0131): "Do you want to rent one?" and the
            // choice that follows it.
            _scripts.Start(BicycleRentAddress);
            _scripts.ActorName = holder.Name;
            _scripts.SubjectName = holder.Name;
            _state.RidingBicycle = !_state.RidingBicycle;
            return;
        }
        if (id == 196) // Sound Stone
        {
            ShowItemScript(id);
            return;
        }

        // The retail's own table of the script each item runs when it is USED ($D5:80FC): the "Broken" items and
        // a few others have a line of their own ("@Ness flashed a menacing smile!", "@Ness started laughing
        // hysterically!", "@Ness is saying <tick-tock.>"), and the rest go through the retail's battle
        // item-use dispatcher, which picks a line by the item's type. The table is the table of what an item
        // does when the player uses it, so it does not apply to wearing one: the retail equips a weapon and
        // says "$C7:7E12" ("@Ness equipped the Cracked bat instead.") instead.
        int message;
        // The line that follows the item's own line, when the retail has one: the line for the condition a
        // medicine cured.
        int after = 0;
        switch (item.Type)
        {
            case ItemTable.TypeWeapon:
            case ItemTable.TypeBeamWeapon:
            case ItemTable.TypeBody:
            case ItemTable.TypeCharm:
            case ItemTable.TypeArms:
            case ItemTable.TypeOther:
            {
                // The retail says, in byte 28 of the item's row, which of the party members may wear the item,
                // and the cartridge checks that mask before it equips anything ($C3:EE14). The mask is the
                // list of the members who may wear the item: the cartridge's own item descriptions say so in
                // their own words, for the Cracked bat's is "@Ness can equip this weapon." and the Fry pan's
                // is "@Paula can equip this weapon.".
                //
                // When the mask excludes the character the retail says **nothing**. The Goods window's own
                // code ($C1:3FCA) asks the mask check and, when it refuses, runs the **system script 20** —
                // and that script ($C7:7FCF, the entry 20 of the retail's own script table at $EE:$3A89) is
                // empty. Nothing is equipped and no line is said.
                if (!ItemTable.CanBeUsedBy(item, leader.Id)) return;
                byte prev = leader.Equip(item);
                leader.Inventory[invSlot] = prev;
                message = ItemTable.EquippedMessageAddress;
                break;
            }
            case ItemTable.TypeFood:
            case ItemTable.TypeLargeFood:
            {
                leader.Inventory[invSlot] = 0;
                _items.ApplyFoodWithCondiment(leader, recipient, item, _rng);
                message = ItemTable.EatMessageAddress;
                break;
            }
            case ItemTable.TypeDrink:
            {
                // A drink is drunk; a medicine is used on the character.
                recipient.ApplyItem(item, _rng);
                leader.Inventory[invSlot] = 0;
                message = item.Strength == ItemTable.EffectNone
                    ? ItemTable.DrinkMessageAddress
                    : ItemTable.UseOnMessageAddress;
                break;
            }
            case ItemTable.TypeMedicine:
            {
                // The retail's medicines are used on the character. The Ruler, the Protractor and the Hand-Aid
                // share the type but are not medicines — their own scripts say they are used on the Pyramid or
                // in a battle — so they cannot be used in the field.
                if (ItemTable.Medicine(id) is null)
                {
                    message = ItemTable.CannotUseMessageAddress;
                    break;
                }
                // The retail's own line for a medicine is the one that names the condition it cured: the
                // cartridge's dispatcher at `$C2:9AEA` reads the condition out of the character's record and
                // picks the line, so the port does the same and says that line and not a general one.
                var cured = recipient.ApplyItem(item, _rng);
                leader.Inventory[invSlot] = 0;
                message = ItemTable.UseOnMessageAddress;
                // The retail says the item's own line first and the line for the condition it cured after it,
                // so the cure line follows the item's line.
                after = cured.Message;
                break;
            }
            case ItemTable.TypeCondiment:
            {
                // The retail's own table of the script each item runs when it is used ($D5:80FC) gives the
                // condiments that go with a food a line of their own: the Tin of Cocoa's is $EF:8CAC,
                // "@<name> knitted its brow!", and the Carton of cream's $EF:8CC7, "@<name> re-applied a
                // bandage!". The other condiments have no script of their own and say nothing happened.
                int condimentScript = _items.UseScriptFor(id);
                message = condimentScript != 0 ? condimentScript : ItemTable.NothingHappenedMessageAddress;
                break;
            }
            default:
            {
                // The retail's own table of the script each item runs when it is used ($D5:80FC) gives the
                // items the port has no other use for a line of their own - the "Broken" items say what they
                // do ("@Ness flashed a menacing smile!", "@Ness started laughing hysterically!") - and the
                // rest are left to the retail's battle item-use dispatcher, which picks a line by the type.
                int ownScript = _items.UseScriptFor(id);
                message = ownScript != 0 ? ownScript : ItemTable.CannotUseMessageAddress;
                break;
            }
        }

        ShowItemMessage(leader, id, message, recipient, after);
    }

    /// <summary>
    /// Shows the cartridge's own line for using an item. The line is a script in the cartridge: the one for food
    /// ($C9:7BAB), the one for a drink ($C9:7C5F), the one for a medicine used on someone ($C9:7C06), the one
    /// for something with nothing to do ($C7:7DD2), the one for wearing an item ($C7:7E12) and the one for an
    /// item that cannot be used ($C7:7EB7). The item's id travels in the argument register, the way the
    /// cartridge's own scripts read it, and $1C $0D prints the name of the character using the item.
    /// </summary>
    /// <summary>
    /// Runs one of the retail's own scripts that names only a character — the cure line ($EF:6E80) says
    /// "&lt;name&gt; much better!" with the character's own name and nothing else.
    /// </summary>
    private void ShowCharacterMessage(CharacterState holder, int messageAddress)
    {
        Close();
        _scripts.Start(messageAddress);
        _scripts.ActorName = holder.Name;
        _scripts.SubjectName = holder.Name;
    }

    private void ShowItemMessage(CharacterState holder, int itemId, int messageAddress, CharacterState? target = null, int then = 0)
    {
        var leader = holder;
        var recipient = target ?? holder;
        Close();
        _scripts.Start(messageAddress, then);
        // Starting a script clears the registers, so the item's id is handed over afterwards. The retail's own
        // dispatcher leaves the id in both the argument and the working register (it swaps them and then copies
        // the argument register back into the working one), so the scripts can name the item either way.
        _scripts.ActorName = leader.Name;
        _scripts.SubjectName = recipient.Name;
        _scripts.ArgumentRegister = (uint)itemId;
        _scripts.WorkingRegister = (uint)itemId;
        // The retail chains its own scripts, and the follow-up names the same item and the same character.
        if (then != 0) _scripts.SetFollowUpNames(leader.Name, recipient.Name, (uint)itemId);
    }

    /// <summary>
    /// Shows the retail's own text for an item. The item's row points at the item's script (bytes 35 to 37), and
    /// that script is the cartridge's only wording for the item: it names the item, says where it may be worn
    /// and what it does. The menu closes and the cartridge's script takes the window over.
    /// </summary>
    private void ShowItemScript(int itemId)
    {
        int script = _items.Read(itemId).Script;
        if (script == 0) return;
        Close();
        _scripts.Start(script);
    }

    /// <summary>
    /// Drops the item out of the member's bag. The cartridge's own line for it is the drop script's
    /// ($C7:C639): "@<name> got rid of the <item>." The words of that line are the cartridge's own compressed
    /// table words, and the port splices them together the way the script does.
    /// </summary>
    private void DropGoods(CharacterState holder, int invSlot)
    {
        byte id = holder.Inventory[invSlot];
        var item = _items.Read(id);
        if (ItemTable.IsUndroppable(item))
        {
            // The retail's own line for an item that must not be thrown away ($C7:C60B).
            ShowItemMessage(holder, id, ItemTable.CannotDropMessageAddress);
            return;
        }
        holder.Inventory[invSlot] = 0;
        _feedback = DroppedItemLine(holder, item.Name);
    }

    /// <summary>
    /// Gives the item to another member of the party. The cartridge's own line for it is the shared script's
    /// ($C7:DD03): "@(<giver> added the <item> to <receiver>'s stuff.)".
    /// </summary>
    private void GiveGoods(CharacterState giver, int invSlot, CharacterState receiver)
    {
        byte id = giver.Inventory[invSlot];
        var item = _items.Read(id);
        if (giver == receiver || ItemTable.IsUngivable(item))
        {
            // The retail's own line for an item that only the leader may carry ($C7:C6C9).
            ShowItemMessage(giver, id, ItemTable.CannotGiveMessageAddress, receiver);
            return;
        }
        int empty = Array.IndexOf(receiver.Inventory, (byte)0);
        // The retail's own line for a bag with no room ($C7:E56C).
        if (empty < 0)
        {
            ShowItemMessage(giver, id, ItemTable.NoRoomMessageAddress, receiver);
            return;
        }
        receiver.Inventory[empty] = id;
        giver.Inventory[invSlot] = 0;
        _feedback = GivenItemLine(giver, receiver, item.Name);
    }

    /// <summary>
    /// The cartridge's own words for the line it shows when an item is dropped: the drop script ($C7:C639)
    /// splices the words " got ", "rid", " of" and "  the " out of the cartridge's own compressed tables.
    /// </summary>
    private string DroppedItemLine(CharacterState holder, string itemName)
    {
        var words = _scripts.Compressed;
        return "@" + holder.Name + words.Decode(1, 0x4D) + "rid" + words.Decode(0, 0x86) + "\n"
            + words.Decode(0, 0x95) + itemName + ".";
    }

    /// <summary>
    /// The cartridge's own words for the line it shows when an item is given to another member: the shared
    /// script ($C7:DD03) splices the words "ed the ", " to " and " stuff" out of the cartridge's own compressed
    /// tables.
    /// </summary>
    private string GivenItemLine(CharacterState giver, CharacterState receiver, string itemName)
    {
        var words = _scripts.Compressed;
        return "@(" + giver.Name + " add" + words.Decode(0, 0x4A) + itemName + "\n "
            + words.Decode(0, 0x0C) + receiver.Name + "'s" + words.Decode(0, 0xC8) + ".)";
    }
}
