// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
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

    private enum Page { Commands, Goods, GoodsAction, GoodsGive, Status, PsiInfo, Equip, Psi, TeleportDest }

    // The retail command names, in ten-byte slots at $EF:A37A: Talk to, Goods, PSI, Equip, Check and Status.
    // The command window's two columns show them as Talk to / PSI / Check down the left and Goods / Equip /
    // Status down the right.
    private const int TalkToName = 0xEFA37A, TalkToNameLength = 7;
    private const int GoodsName = 0xEFA384, GoodsNameLength = 5;
    private const int PsiName = 0xEFA38E, PsiNameLength = 3;
    private const int EquipName = 0xEFA398, EquipNameLength = 5;
    private const int CheckName = 0xEFA3A2, CheckNameLength = 5;
    private const int StatusName = 0xEFA3AC, StatusNameLength = 6;

    // The cartridge's own line for the party member who cannot ride on the bicycle ($C8:015A):
    // "You know that two people can't ride on one bicycle, so of course three or four people on a
    // bike would be impossible!"
    private const int BicycleFriendsAddress = 0xC8015A;

    // The cartridge's own line for the bicycle itself ($C8:0131): "Do you want to rent one?"
    private const int BicycleRentAddress = 0xC80131;

    // The cartridge's own lines for an item that is dropped and for one that is given away: the drop
    // script ($C7:C639) and the shared script ($C7:DD03). Both name the member and the item and splice
    // the words between them out of the cartridge's own compressed tables.
    private const int DropLineAddress = 0xC7C63B;
    private const int GiveLineAddress = 0xC7DD03;

    // The retail's own words for the four slots of a character's equipment: "Weapons", "Body", "Arms"
    // and "Others", in that order, at $C4:5C58. The "None" the retail shows for an empty slot is at
    // $C4:5C82, right after the empty list's "(Nothing)" at $C4:5C78.
    private const int EquipSlotNames = 0xC45C58;
    private const int EquipSlotNameLength = 8;
    private const int EquipNoneText = 0xC45C82, EquipNoneLength = 4;

    // The retail's four commands for an item, in six-byte slots at $C4:3550: Use, Give, Drop and Help. The
    // cartridge builds that menu when the player picks an item out of the Goods window ($C1:3699), and
    // Nintendo's guide says the same: the player can "select items and Use, Give, Drop, or get Help!"
    private const int GoodsActionNames = 0xC43550;
    private const int GoodsActionNameLength = 6;
    private const int GoodsActionCount = 4;

    private readonly string[] _commands;
    private readonly string[] _goodsActions;
    private readonly string[] _slotNames;

    private readonly GameState _state;
    private readonly ItemTable _items;
    private readonly ExpTable _expTable;
    private readonly PsiTeleportTable _psiTeleports;
    private readonly PsiTable _psi;
    private readonly TextWindow _window;
    private readonly TextScriptInterpreter _scripts;
    private readonly Action<int> _onPsiTeleport;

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
    private int _chosenFieldPower;
    private int _goodsSlot;
    private int _goodsActionCursor;
    private int _giveCursor;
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
        Action<int> onPsiTeleport)
    {
        _state = state;
        _items = items;
        _expTable = expTable;
        _psiTeleports = psiTeleports;
        _psi = psi;
        _window = window;
        _scripts = scripts;
        _onPsiTeleport = onPsiTeleport;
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
        _slotNames = new string[4];
        for (int i = 0; i < _slotNames.Length; i++)
            _slotNames[i] = RetailName(rom, EquipSlotNames + i * EquipSlotNameLength, EquipSlotNameLength);
    }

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
                else if ((pressed & EarthBoundGame.ButtonLeft) != 0) { CycleMember(-1); _subCursor = 0; _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonRight) != 0) { CycleMember(1); _subCursor = 0; _dirty = true; }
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

            case Page.GoodsGive:
            {
                var members = PartyMembers();
                if ((pressed & EarthBoundGame.ButtonB) != 0) { _page = Page.GoodsAction; _dirty = true; }
                else if (members.Count > 0 && (pressed & EarthBoundGame.ButtonUp) != 0) { _giveCursor = (_giveCursor + members.Count - 1) % members.Count; _dirty = true; }
                else if (members.Count > 0 && (pressed & EarthBoundGame.ButtonDown) != 0) { _giveCursor = (_giveCursor + 1) % members.Count; _dirty = true; }
                else if (members.Count > 0 && (pressed & EarthBoundGame.ButtonA) != 0)
                {
                    var holder = ViewedMember();
                    GiveGoods(holder, _goodsSlot, members[_giveCursor]);
                    if (!_open) return ActionResult.None;
                    _page = Page.Goods;
                    _subCursor = Math.Clamp(_subCursor, 0, Math.Max(0, HeldSlots(holder).Count - 1));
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
                            UseOrEquipGoods(member, _goodsSlot);
                            // The item's own script has taken the window over: the menu is closed and the
                            // cartridge speaks.
                            if (!_open) return ActionResult.None;
                            _page = Page.Goods;
                            _subCursor = Math.Clamp(_subCursor, 0, Math.Max(0, HeldSlots(member).Count - 1));
                            break;
                        case 1: // Give
                            _giveCursor = 0;
                            _page = Page.GoodsGive;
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
                    CastOverworldPsi(powers[_psiCursor]);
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
                    UnequipSlot(_subCursor);
                    _dirty = true;
                }
                break;

            case Page.Status:
                if ((pressed & EarthBoundGame.ButtonLeft) != 0) { CycleMember(-1); _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonRight) != 0) { CycleMember(1); _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonA) != 0) { _page = Page.PsiInfo; _psiInfoCursor = 0; _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonB) != 0) { _page = Page.Commands; _dirty = true; }
                break;

            case Page.PsiInfo:
            {
                // The retail's PSI screen shows one kind of power at a time — offense, recover, assist or
                // other — and the left and right buttons change the kind.
                var powers = PowersOfKind(ViewedMember(), _psiInfoCategory);
                if ((pressed & EarthBoundGame.ButtonB) != 0) { _page = Page.Status; _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonLeft) != 0) { _psiInfoCategory = (_psiInfoCategory + PsiTable.CategoryCount - 1) % PsiTable.CategoryCount; _psiInfoCursor = 0; _dirty = true; }
                else if ((pressed & EarthBoundGame.ButtonRight) != 0) { _psiInfoCategory = (_psiInfoCategory + 1) % PsiTable.CategoryCount; _psiInfoCursor = 0; _dirty = true; }
                else if (powers.Count > 0 && (pressed & EarthBoundGame.ButtonUp) != 0) { _psiInfoCursor = Math.Max(0, _psiInfoCursor - 1); _dirty = true; }
                else if (powers.Count > 0 && (pressed & EarthBoundGame.ButtonDown) != 0) { _psiInfoCursor = Math.Min(powers.Count - 1, _psiInfoCursor + 1); _dirty = true; }
                break;
            }
        }

        if (_dirty) Redraw();
        return ActionResult.None;
    }

    /// <summary>
    /// One of the cartridge's own field lines, run out of the cartridge at 24-bit <paramref name="address"/>.
    /// The field lines are the cartridge's scripts — the one for a character who recovered hit points
    /// ($EF:69BA), the one for a character who is well again ($EF:6E81), the one for a power with too few
    /// points ($C8:FAAA) — and each of them names the character the line is about.
    /// </summary>
    private string RetailFieldLine(int address, string subjectName, uint workingRegister = 0) =>
        TextScriptInterpreter.FieldLine(_items.Rom, _state, address, subjectName, workingRegister);


    /// <summary>
    /// Uses a power outside a battle: Life-Up restores the hit points of the member, Heal clears the
    /// member's ailment, and Teleport opens the list of the towns the party has been to.
    /// </summary>
    private void CastOverworldPsi(int row)
    {
        var member = PsiMember();
        var psi = _psi.Read(row);
        // The cartridge's own line for a power with too few points ($C8:FAAA).
        // The cartridge's own line for a power with too few points ($C8:FAAA).
        if (member.Pp < psi.PpCost) { _feedback = RetailFieldLine(0xC8FAAA, member.Name); return; }
        switch (psi.Effect.Kind)
        {
            case PsiEffectKind.Recovery:
            {
                member.Pp -= (ushort)psi.PpCost;
                int amount = psi.Effect.FullRecovery
                    ? member.MaxHp
                    : _rng.Next(psi.Effect.MinAmount, psi.Effect.MaxAmount + 1);
                int healed = 0;
                foreach (var target in Targets(psi, member))
                {
                    int before = target.Hp;
                    target.Hp = (ushort)Math.Min(target.MaxHp, target.Hp + amount);
                    healed += target.Hp - before;
                }
                // The retail's own field message: the cartridge's script at $EF:69BA says the
                // character's name and the hit points restored on the line below, and the one at
                // $EF:69A1 says the hit points are maxed out.
                _feedback = psi.Effect.FullRecovery
                    ? RetailFieldLine(0xEF69A1, member.Name)
                    : RetailFieldLine(0xEF69BA, member.Name, (uint)healed);
                break;
            }
            case PsiEffectKind.Cure:
            {
                member.Pp -= (ushort)psi.PpCost;
                var cures = _psi.HealCures(psi.Tier);
                foreach (var target in Targets(psi, member))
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
                // The retail's own field line for a character who is well again ($EF:6E81).
                _feedback = RetailFieldLine(0xEF6E81, member.Name);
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

    /// <summary>
    /// The character's own powers of one kind — offense, recover, assist or other. The ability table's action
    /// code says which kind a power is, and the retail's PSI screen lists the powers of the kind it shows.
    /// </summary>
    private List<int> PowersOfKind(CharacterState ch, int kind)
    {
        var rows = new List<int>();
        foreach (int row in ch.LearnedPsi)
            if (_psi.CategoryOf(row) == kind) rows.Add(row);
        return rows;
    }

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

    /// <summary>
    /// The name of the item in one of the four equipment slots. The retail shows its own "None" for a slot
    /// with nothing in it ($C4:5C82) and the item's own name otherwise.
    /// </summary>
    private string EquippedName(byte itemId)
    {
        if (itemId == 0) return RetailName(_items.Rom, EquipNoneText, EquipNoneLength);
        return _items.Read(itemId).Name;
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
                int start = Math.Clamp(_subCursor - 1, 0, Math.Max(0, slots.Count - 4));
                int count = Math.Min(4, slots.Count - start);
                var lines = new string[count];
                for (int i = 0; i < count; i++) lines[i] = _items.Read(member.Inventory[slots[start + i]]).Name;
                _window.DrawDialogue(lines, cursorLine: _subCursor - start);
                break;
            }
            case Page.GoodsAction:
            {
                _window.DrawDialogue(_goodsActions, cursorLine: _goodsActionCursor);
                break;
            }
            case Page.GoodsGive:
            {
                var members = PartyMembers();
                var names = new string[members.Count];
                for (int i = 0; i < members.Count; i++) names[i] = members[i].Name;
                _window.DrawDialogue(names, cursorLine: members.Count > 0 ? _giveCursor : -1);
                break;
            }
            case Page.Psi:
            {
                var powers = FieldPowers();
                // The cartridge's own label for a list with nothing in it ($C4:5C78): "(Nothing)".
                if (powers.Count == 0) { _window.DrawDialogue(new[] { _items.EmptyListName() }, showPrompt: true); break; }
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
                // The retail's own words for the four slots: the cartridge keeps them at $C4:5C58
                // ("Weapons", "Body", "Arms" and "Others") and the "None" of the list at $C4:5C82.
                var viewed = ViewedMember();
                _window.DrawDialogue(new[]
                {
                    $"{viewed.Name} {_slotNames[0]}: " + EquippedName(viewed.EquippedWeapon),
                    $"{_slotNames[1]}: " + EquippedName(viewed.EquippedBody),
                    $"{_slotNames[2]}: " + EquippedName(viewed.EquippedArms),
                    $"{_slotNames[3]}: " + EquippedName(viewed.EquippedOther),
                }, cursorLine: _subCursor);
                break;
            }
            case Page.Status:
            {
                var viewed = ViewedMember();
                int nextExp = Math.Max(0, _expTable.RequiredExp(viewed.Id, viewed.Level + 1) - viewed.Experience);
                _window.DrawStatusSheet(viewed, viewed.EffectiveOffense(_items), viewed.EffectiveDefense(_items), nextExp, PartyMembers());
                break;
            }
            case Page.PsiInfo:
            {
                var viewed = ViewedMember();
                var rows = PowersOfKind(viewed, _psiInfoCategory);
                var names = new List<string>();
                foreach (int id in rows) names.Add(_psi.ListName(id));
                int index = Math.Clamp(_psiInfoCursor, 0, Math.Max(0, names.Count - 1));
                var description = names.Count > 0
                    ? _psi.Description(rows[index], viewed.Name)
                    : new List<string>();
                string target = names.Count > 0 ? _psi.TargetText(rows[index]) : "";
                int cost = names.Count > 0 ? _psi.Read(rows[index]).PpCost : 0;
                _window.DrawPsiInfoSheet(viewed, names, index, description, _psi.CategoryName(_psiInfoCategory),
                    target, _psi.PpCostLabel(), cost);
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
    private void UseOrEquipGoods(CharacterState holder, int invSlot)
    {
        var leader = holder;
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

        int message;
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
                // and the cartridge checks that mask before it equips anything ($C3:EE14). When the item was
                // not meant for this character it says so ($C7:7E86) and nothing is equipped.
                if (!ItemTable.CanBeUsedBy(item, leader.Id))
                {
                    message = ItemTable.NotMeantForMessageAddress;
                    break;
                }
                byte prev = leader.Equip(item);
                leader.Inventory[invSlot] = prev;
                message = ItemTable.EquippedMessageAddress;
                break;
            }
            case ItemTable.TypeFood:
            case ItemTable.TypeLargeFood:
            {
                leader.ApplyItem(item, _rng);
                leader.Inventory[invSlot] = 0;
                message = ItemTable.EatMessageAddress;
                break;
            }
            case ItemTable.TypeDrink:
            {
                // A drink is drunk; a medicine is used on the character.
                leader.ApplyItem(item, _rng);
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
                leader.ApplyItem(item, _rng);
                leader.Inventory[invSlot] = 0;
                message = ItemTable.UseOnMessageAddress;
                break;
            }
            case ItemTable.TypeCondiment:
                message = ItemTable.NothingHappenedMessageAddress;
                break;
            default:
                message = ItemTable.CannotUseMessageAddress;
                break;
        }

        ShowItemMessage(leader, id, message);
    }

    /// <summary>
    /// Shows the cartridge's own line for using an item. The line is a script in the cartridge: the one for food
    /// ($C9:7BAB), the one for a drink ($C9:7C5F), the one for a medicine used on someone ($C9:7C06), the one
    /// for something with nothing to do ($C7:7DD2), the one for wearing an item ($C7:7E12) and the one for an
    /// item that cannot be used ($C7:7EB7). The item's id travels in the argument register, the way the
    /// cartridge's own scripts read it, and $1C $0D prints the name of the character using the item.
    /// </summary>
    private void ShowItemMessage(CharacterState holder, int itemId, int messageAddress)
    {
        var leader = holder;
        Close();
        _scripts.Start(messageAddress);
        // Starting a script clears the registers, so the item's id is handed over afterwards. The retail's own
        // dispatcher leaves the id in both the argument and the working register (it swaps them and then copies
        // the argument register back into the working one), so the scripts can name the item either way.
        _scripts.ActorName = leader.Name;
        _scripts.SubjectName = leader.Name;
        _scripts.ArgumentRegister = (uint)itemId;
        _scripts.WorkingRegister = (uint)itemId;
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
    /// ($C7:C639): "@<name> got rid of the <item>." The script names the member and the item and splices
    /// the words between them out of the cartridge's own compressed tables, so the port runs it.
    /// </summary>
    private void DropGoods(CharacterState holder, int invSlot)
    {
        byte id = holder.Inventory[invSlot];
        holder.Inventory[invSlot] = 0;
        _feedback = GoodsLine(DropLineAddress, holder, id);
    }

    /// <summary>
    /// Gives the item to another member of the party. The cartridge's own script for it is the shared
    /// script's ($C7:DD03): "@(<giver> added the <item> to <receiver>'s stuff.)". The script opens the
    /// list of the party's members itself and the member the player picks is the one the item goes to.
    /// </summary>
    private void GiveGoods(CharacterState giver, int invSlot, CharacterState receiver)
    {
        byte id = giver.Inventory[invSlot];
        int empty = Array.IndexOf(receiver.Inventory, (byte)0);
        if (empty < 0) { _feedback = "Your bag is full!"; return; }
        receiver.Inventory[empty] = id;
        giver.Inventory[invSlot] = 0;
        _feedback = GivenItemLine(giver, receiver, _items.Read(id).Name);
    }

    /// <summary>
    /// The cartridge's own words for the line it shows when an item is given to another member: the
    /// shared script ($C7:DD03) splices the words "ed the ", " to " and " stuff" out of the cartridge's
    /// own compressed tables.
    /// </summary>
    private string GivenItemLine(CharacterState giver, CharacterState receiver, string itemName)
    {
        var words = _scripts.Compressed;
        return "@(" + giver.Name + " add" + words.Decode(0, 0x4A) + itemName + "\n "
            + words.Decode(0, 0x0C) + receiver.Name + "'s" + words.Decode(0, 0xC8) + ".)";
    }

    /// <summary>
    /// The cartridge's own line for an item that is dropped or given away, run out of the cartridge: the
    /// drop script ($C7:C639) and the shared script ($C7:DD03) both name the member and the item and
    /// splice the words between them out of the cartridge's own compressed tables.
    ///
    /// The scripts read the member out of the working register and the item out of the argument register,
    /// the way the retail's own scripts read them.
    /// </summary>
    private string GoodsLine(int address, CharacterState holder, byte itemId, CharacterState? receiver = null)
    {
        var interp = new TextScriptInterpreter(_items.Rom, _state)
        {
            ActorName = holder.Name,
            SubjectName = receiver?.Name ?? holder.Name,
        };
        interp.Start(address);
        // The registers are the script's own: starting a script clears them, so they are set afterwards.
        // The drop script copies the working register into the argument one and then swaps them, so the
        // item it names is the one in the working register and the member it names is the one in the
        // argument register.
        interp.WorkingRegister = itemId;
        interp.ArgumentRegister = receiver?.Id ?? holder.Id;
        var shown = new List<string>();
        for (int frame = 0; frame < 240 && interp.IsRunning; frame++)
        {
            if (interp.WaitingForButton) interp.StepFrame(EarthBoundGame.ButtonA);
            else interp.StepFrame(0);
            var lines = interp.VisibleLines();
            if (lines.Length == 0) continue;
            shown = new List<string>();
            for (int i = 0; i < lines.Length - 1; i++)
            {
                // The lines are kept as they stand: the cartridge's own words carry the spaces that
                // place them on the line.
                string finished = lines[i];
                if (finished.Trim().Length > 0) shown.Add(finished);
            }
            string writing = lines[^1];
            if (writing.Trim().Length > 0) shown.Add(writing);
        }
        return string.Join("\n", shown);
    }
}
