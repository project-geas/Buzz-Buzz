// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Text;
using Wol.Games.EarthBound.Installation;

namespace Wol.Games.EarthBound.State;

/// <summary>One row of EarthBound's retail Condiment Pairing Table ($D5:EA77, 7 bytes per row, 43 rows).</summary>
public readonly record struct CondimentRule(
    byte FoodId,
    byte GoodCond1,
    byte GoodCond2,
    byte EffectType,
    byte GoodAmount,
    byte BadAmount);

/// <summary>
/// One entry from EarthBound's retail Item Configuration Table ($D5:5000, 39 bytes per entry).
///
/// The row says what the item is (byte 25, the type), what it costs (bytes 26 and 27) and what it does.
/// Byte 31 is the special effect of the things that can be used, and the stat bonus of the things that are
/// worn. Bytes 32 and 33 say how much the item restores: byte 32 counts hit points in six-point units and
/// byte 33 counts points of PP. The cartridge's own item descriptions confirm the reading: the Cookie's row
/// says one unit and its description says "you recover about 6 HP", the Royal iced tea's row says ten units
/// and its description says "you recover about 60 HP", and the PSI caramel's row says twenty points of PP
/// and its description says "Replenishes 20 PP".
/// </summary>
public readonly record struct ItemConfig(
    int Id,
    string Name,
    byte Type,
    ushort Price,
    sbyte Strength,
    byte RestoreHpUnits,
    byte RestorePp,
    int Script,
    byte UseMask,
    ushort ActionId = 0,
    sbyte ExtraParam = 0)
{
    /// <summary>
    /// The hit points the item restores when it is used: byte 32 of its row counts them in six-point units. An
    /// item that only restores psychic power restores no hit points.
    /// </summary>
    public int RestoredHp => Strength == ItemTable.EffectRestorePp ? 0 : RestoreHpUnits * 6;

    /// <summary>The points of psychic power the item restores when it is used; byte 33 of its row counts them.</summary>
    public int RestoredPp => (int)Strength switch
    {
        ItemTable.EffectRestorePp => RestorePp,
        ItemTable.EffectRestoreHpAndPp => RestoreHpUnits,
        _ => RestorePp > 1 ? RestorePp : 0,
    };
}

/// <summary>
/// Reads EarthBound's 254 retail item definitions directly from the installed cartridge ($D5:5000, stride 39 bytes).
/// </summary>
public sealed class ItemTable
{
    public const int TableBase = 0xD55000;
    public const int CondimentTableBase = 0xD5EA77;
    public const int CondimentStride = 7;
    public const int Stride = 39;
    public const int Count = 254;

    // The retail's item types (byte 25 of the item row). The four worn kinds name the slot the item goes in,
    // which the cartridge's own item scripts confirm: the charms say they must be equipped on the body, the
    // bracelets on the arm, and the hats and ribbons as other.
    public const byte TypeBody = 0x04;        // the teddy bears
    public const byte TypeWeapon = 0x10;      // the bats
    public const byte TypeBeamWeapon = 0x11; // the guns
    public const byte TypeCharm = 0x14;       // the charms
    public const byte TypeArms = 0x18;        // the bracelets
    public const byte TypeOther = 0x1C;       // the hats and ribbons
    public const byte TypeFood = 0x20;
    public const byte TypeDrink = 0x24;       // the drinks, and the medicines that come in a bottle
    public const byte TypeCondiment = 0x28;
    public const byte TypeLargeFood = 0x2C;
    public const byte TypeMedicine = 0x30;    // the wet towel, the herbs and the rest
    public const byte TypeBattleItem = 0x34;
    public const byte TypeBattleItemAlt = 0x35;

    // The cartridge's own lines for using an item. They are scripts: the one for food ($C9:7BAB, "@Ness ate the
    // <item>."), the one for a drink ($C9:7C5F, "@Ness drank the <item>."), the one for a medicine used on
    // someone ($C9:7C06, "@Ness took the <item> and used it on the <target>."), the one for something with
    // nothing to do ($C7:7DD2, "@Ness used the <item>. But nothing happened."), the one for wearing an item
    // ($C7:7E12, "@Ness equipped the <item> instead.") and the one for an item that cannot be used ($C7:7EB7,
    // "@Ness tried to use the <item>, but <name> could not use the <item> very well.").
    public const int EatMessageAddress = 0xC97BAB;

    /// <summary>
    /// The retail's own line for an item that is taken out and has nothing to do ($C9:7B8B, the fall-through
    /// of the retail's battle item-use dispatcher): "@&lt;name&gt; took the &lt;item&gt; out and …".
    /// </summary>
    public const int TookItOutMessageAddress = 0xC97B8B;

    public const int DrinkMessageAddress = 0xC97C5F;
    public const int UseOnMessageAddress = 0xC97C06;
    public const int NothingHappenedMessageAddress = 0xC77DD2;

    /// <summary>
    /// The retail's own line for a character who is cured ($EF:6E81): "&lt;name&gt; felt much better!".
    ///
    /// The cartridge holds a line for every condition it can cure, and each one names the condition it
    /// is about. The retail's own dispatcher for them is at `$C2:9AEA`, and it reads the condition that was
    /// cured out of the character's record and picks the line that names it: "$EF:6EBC" "@&lt;name&gt; got over
    /// the cold!" for the cold, "$EF:6F38" "@&lt;name&gt;'s sunstroke was cured!" for the sunstroke,
    /// "$EF:6E97" "@The poison was removed from &lt;name&gt;'s body!" for the poison, "$EF:6E81" "@&lt;name&gt;
    /// felt much better!" for the nausea, "$EF:6E67" "@&lt;name&gt;'s numbness is gone!" for the numbness,
    /// "$EF:6E4A" "@&lt;name&gt;'s body returned to normal!" for the diamondizing, "$EF:6F54" "@&lt;name&gt; woke
    /// up!" for the one who was asleep, "$EF:6ED1" "@&lt;name&gt; finally stopped crying..." for the crying,
    /// "$EF:6F1E" "@&lt;name&gt; went back to normal!" for the one who felt strange, and "$EF:6F8E" "It didn't
    /// work..." for the one who could not be brought back.
    /// </summary>
    public const int CuredMessageAddress = 0xEF6E81;

    /// <summary>The retail's own line for a character whose cold was cured ($EF:6EBC).</summary>
    public const int ColdCuredMessageAddress = 0xEF6EBC;

    /// <summary>The retail's own line for a character whose sunstroke was cured ($EF:6F38).</summary>
    public const int SunstrokeCuredMessageAddress = 0xEF6F38;

    /// <summary>The retail's own line for a character whose poison was cured ($EF:6E97).</summary>
    public const int PoisonCuredMessageAddress = 0xEF6E97;

    /// <summary>The retail's own line for a character whose numbness was cured ($EF:6E67).</summary>
    public const int NumbnessCuredMessageAddress = 0xEF6E67;

    /// <summary>
    /// The retail's own line for a character whose body returned to normal ($EF:6E4A): the diamondizing is
    /// the one the retail's dispatcher puts in the body group as its second condition.
    /// </summary>
    public const int BodyNormalMessageAddress = 0xEF6E4A;

    /// <summary>The retail's own line for a character who woke up ($EF:6F54).</summary>
    public const int WokeUpMessageAddress = 0xEF6F54;

    /// <summary>The retail's own line for a character who stopped crying ($EF:6ED1).</summary>
    public const int StoppedCryingMessageAddress = 0xEF6ED1;

    /// <summary>The retail's own line for a character who went back to normal ($EF:6F1E).</summary>
    public const int BackToNormalMessageAddress = 0xEF6F1E;

    /// <summary>
    /// The retail's own line for a medicine that could not bring anyone back ($EF:6F8E): "It didn't
    /// work...".
    /// </summary>
    public const int CureDidNotWorkMessageAddress = 0xEF6F8E;

    public const int EquippedMessageAddress = 0xC77E12;
    /// <summary>
    /// The retail's own line for an item that cannot be used here ($C7:7EB7): "@&lt;name&gt; tried to use
    /// the &lt;item&gt;. But &lt;name&gt; could not use the &lt;item&gt; very well."
    /// </summary>
    public const int CannotUseMessageAddress = 0xC77EB7;

    /// <summary>
    /// The retail's own line for an item that must not be thrown away ($C7:C60B): "@You shouldn't throw
    /// the &lt;item&gt; away."
    /// </summary>
    public const int CannotDropMessageAddress = 0xC7C60B;

    /// <summary>
    /// The retail's own line for an item that only the leader may carry ($C7:C6C9): "@&lt;name&gt; is the only
    /// one who should carry the &lt;item&gt;."
    /// </summary>
    public const int CannotGiveMessageAddress = 0xC7C6C9;

    /// <summary>
    /// The cartridge's own line for an item that was not meant for the character who tried to wear it
    /// ($C7:7E86): "@Ness tried to equip the &lt;item&gt;. But &lt;item&gt; wasn't meant for Ness."
    ///
    /// This is the **system script 7** of the retail's own script table ($EE:$3A89, the base $34DF), and
    /// the retail's Equip command runs it from its refusal dispatch ($C1:A795) when the character may not
    /// wear the item. The Goods window runs none of the two lines: it runs the system script 20 there,
    /// and that script is empty.
    /// </summary>
    public const int NotMeantForMessageAddress = 0xC77E86;

    /// <summary>
    /// The cartridge's own other line for a refused item ($C7:7E34): "@Ness could not equip the &lt;item&gt;.
    /// Since there was no alternative, &lt;pronoun&gt; fought with &lt;possessive&gt; previous weapon."
    ///
    /// The cartridge spells "previous" as "revious": the word is spliced out of the cartridge's own
    /// compressed tables as " re" (table 2 $48) plus "vious" (table 1 $81), and no entry of any of the
    /// three tables holds "prev" at all, so the typo is the original game's own.
    ///
    /// This is the **system script 6** of the retail's own script table ($EE:$3A89, the base $34DF), and
    /// the Equip command ends with it ($C1:AAE7), whether the equip went through or not: it is the line
    /// that says the character kept the weapon they had.
    /// </summary>
    public const int CouldNotEquipMessageAddress = 0xC77E34;

    /// <summary>
    /// The retail's own line for an item taken off a character ($C7:E5A1): "@Ness took the &lt;item&gt; from
    /// Ness's stuff." It is the retail's line for the Goods window's remove action.
    /// </summary>
    public const int TookOffMessageAddress = 0xC7E5A1;

    /// <summary>
    /// The retail's own line for an item that will not fit in the bag ($C7:E51C): "@Ness tried to take the
    /// &lt;item&gt; from Ness's stuff, but he was already carrying too much stuff."
    /// </summary>
    public const int BagFullMessageAddress = 0xC7E51C;

    /// <summary>
    /// The retail's own line for an item put into a bag that has no room ($C7:E56C): "@Ness tried to add
    /// Ness's &lt;item&gt; to Ness's stuff, but there was no room for it."
    /// </summary>
    public const int NoRoomMessageAddress = 0xC7E56C;

    /// <summary>
    /// The retail's own line for a character who rearranges what they carry ($C7:E4FC): "rearranged Ness's
    /// items and the &lt;item&gt; moved."
    /// </summary>
    public const int RearrangedMessageAddress = 0xC7E4FC;

    /// <summary>
    /// The retail's own table of the script each item runs when it is used ($D5:80FC): twelve-byte records of
    /// <c>01 &lt;flag&gt; &lt;key&gt; 00 &lt;script&gt; 00 &lt;return&gt; 00</c>, one record for each item from the
    /// "Broken machine" (item 4) onwards. A record that names a script of its own gives that item its own line —
    /// the "Broken" items have theirs ("@Ness flashed a menacing smile!", "@Ness started laughing hysterically!")
    /// and the items whose script is <see cref="UsedItemMessageAddress"/> say "@Ness used the &lt;item&gt;!".
    /// A record that names the battle item-use dispatcher (<see cref="BattleItemUseDispatcherAddress"/>) leaves
    /// the line to that script, which picks one by the item's own type.
    /// </summary>
    public const int UseScriptTableBase = 0xD580FC;
    public const int UseScriptStride = 12;

    /// <summary>The item the table's first record is for (the "Broken machine").</summary>
    public const int UseScriptFirstItem = 4;

    /// <summary>
    /// The retail's own table of what each item says when it is used holds, in every record, a second
    /// pointer after the line: the native routine that applies the item's effect to the enemy. For the
    /// charms and the pendants that pointer is the effect, and the table says which: the Travel charm
    /// and the Flame, Rain and Sea pendants point at <c>$C2:8CF1</c> and <c>$C2:A507</c>, which lay the
    /// status effect 4 on the enemy, and the Crystal charm and the Night pendant point at
    /// <c>$C2:A89D</c> and <c>$C2:8B2C</c>, which lay the effects 5 and 7.
    ///
    /// The second pointer is at offset 8 of the record, after the line's own pointer.
    /// </summary>
    public const int UseScriptEffectOffset = 8;

    /// <summary>The status effect the Travel charm, the Flame, Rain and Sea pendants lay on the enemy.</summary>
    public const byte CharmEffectSticky = 4;

    /// <summary>The status effect the Crystal charm lays on the enemy.</summary>
    public const byte CharmEffectCrystal = 5;

    /// <summary>The second status effect the Night pendant lays on the enemy.</summary>
    public const byte CharmEffectNight = 7;

    /// <summary>
    /// The retail's own kind of a charm, in the second byte of the item's record of the use-script
    /// table: the charms are kind 2 and the pendants kind 4.
    /// </summary>
    public const byte CharmKind = 2;

    /// <summary>The retail's own kind of a pendant: see <see cref="CharmKind"/>.</summary>
    public const byte PendantKind = 4;

    /// <summary>
    /// The effect the charm or pendant lays on the enemy, read out of the cartridge: the pointer to the
    /// effect routine in the item's own record of the use-script table, and from that routine the status
    /// effect it adds through the retail's shared effect routine (<c>$C2:724A</c>).
    ///
    /// The effect is 0 for an item that has none. The retail's own record says which items are charms
    /// and which are pendants — its second byte is 2 for the charms and 4 for the pendants — and only
    /// those lay a status effect on the enemy.
    /// </summary>
    public byte CharmEffectFor(int itemId)
    {
        int index = itemId - UseScriptFirstItem;
        if (index < 0) return 0;
        var entry = _rom.From(UseScriptTableBase + index * UseScriptStride);
        // The retail's own kind: 2 for the charms and 4 for the pendants. The other items have kinds
        // of their own, and their effect routines do something else.
        byte kind = entry[1];
        if (kind != CharmKind && kind != PendantKind) return 0;
        int effect = entry[UseScriptEffectOffset] | (entry[UseScriptEffectOffset + 1] << 8)
            | (entry[UseScriptEffectOffset + 2] << 16);
        if (effect == 0) return 0;
        // The effect routine loads the status effect it lays on the enemy before it calls the
        // retail's shared routine at $C2:724A; that is the number the effect has.
        var code = _rom.From(effect);
        int load = -1;
        for (int i = 0; i + 5 < code.Length;)
        {
            byte op = code[i];
            // LDY #$xxxx: the effect is loaded into Y before it is handed to the shared routine.
            if (op == 0xA0) load = i;
            // JSR $C2:724A
            if (op == 0x20 && code[i + 1] == 0x4A && code[i + 2] == 0x72)
            {
                if (load < 0) return 0;
                int value = code[load + 1] | (code[load + 2] << 8);
                return value != 0 && value < 0x100 ? (byte)value : (byte)0;
            }
            // The length of the instruction, so that an operand is never read as an opcode.
            i += InstructionLength(op);
        }
        return 0;
    }

    /// <summary>
    /// The length of the 65816 instruction at <paramref name="at"/>, so that a scan over a routine
    /// never mistakes an operand for an opcode.
    ///
    /// The retail runs its own code in the 16-bit mode, so the immediate loads and the absolute
    /// addresses are two bytes wide.
    /// </summary>
    private static int InstructionLength(byte op)
    {
        // The four-byte instruction: JSL $xxxxxx.
        if (op == 0x22) return 4;
        // The three-byte instructions: the ones with a two-byte operand. The absolute loads and
        // stores (LDA $xxxx, STA $xxxx and the rest of the family) are among them, and so are the
        // immediate loads in the 16-bit mode and the JSR with its two-byte address.
        switch (op)
        {
            case 0x0C: case 0x0D: case 0x0E: case 0x19: case 0x1C: case 0x2C: case 0x2E:
            case 0x39: case 0x3C: case 0x4C: case 0x4D: case 0x4E: case 0x59: case 0x5C:
            case 0x6C: case 0x6D: case 0x6E: case 0x79: case 0x7C: case 0x8D: case 0x8E:
            case 0x99: case 0x9C: case 0xAD: case 0xAE: case 0xB9: case 0xBC: case 0xCD:
            case 0xCE: case 0xD9: case 0xDC: case 0xEE: case 0xEF: case 0xF9: case 0xFC:
            case 0x20: case 0x82:
            case 0xA0: case 0xA2: case 0xA9:
                return 3;
        }
        // The two-byte instructions: the ones with a one-byte operand.
        if (op is 0xA1 or 0xA3) return 2;
        if (op is >= 0x01 and <= 0x1F && op != 0x04) return 2;
        if (op is >= 0x41 and <= 0x7F && op is not (0x4C or 0x5C or 0x6C or 0x7C)) return 2;
        if (op is >= 0x81 and <= 0xBF && op is not (0x99 or 0x9C or 0xB9 or 0xBC)) return 2;
        if (op is >= 0xC1 and <= 0xDF && op is not (0xC9 or 0xD9 or 0xDC)) return 2;
        if (op is >= 0xE1 and <= 0xFF && op is not (0xF9 or 0xFC)) return 2;
        return 1;
    }

    /// <summary>The retail's battle item-use dispatcher, which the table names for most items.</summary>
    public const int BattleItemUseDispatcherAddress = 0xC97B6B;

    /// <summary>
    /// The retail's own table of what each item <em>is</em> for the sake of the battle item-use dispatcher
    /// ($D7:B200, one word per item): the retail's native code reads the word and keeps three of its bits
    /// (<c>$C0:0AA1</c> ends <c>LDA $D7B200,X : AND #$0007</c>, and <c>$C1:80D7</c> compares the result with
    /// 2 to set the working register), and the dispatcher compares that register with 2 to decide whether the
    /// item is eaten (<c>$C9:7BAB</c>) rather than treated some other way. So the number is the item's
    /// <em>kind</em>, not its type: the wearables (the bats, the fry pans, the beams, the teddy bears) are
    /// kind 2, the charms and the pendants kind 1, the "Broken" items and the beams kind 0.
    /// </summary>
    public const int KindTableBase = 0xD7B200;

    /// <summary>The item the table's first word is for (the Franklin badge).</summary>
    public const int KindFirstItem = 1;

    /// <summary>The kind the retail's dispatcher gives an item of kind 2: the one it eats.</summary>
    public const byte KindEaten = 2;

    /// <summary>
    /// The kind the retail's dispatcher gives <paramref name="itemId"/>, read from the cartridge's own table.
    /// </summary>
    public byte KindFor(int itemId)
    {
        int index = itemId - KindFirstItem;
        if (index < 0) return 0;
        return (byte)(_rom.From(KindTableBase + index * 2)[0] & 0x07);
    }

    /// <summary>
    /// The line the retail's own battle item-use dispatcher (<see cref="BattleItemUseDispatcherAddress"/>)
    /// picks for an item. The dispatcher is a cartridge script (<c>$C9:7B6B</c>), not native code, and it
    /// makes three tests before it says a word:
    ///
    /// <list type="bullet">
    /// <item><c>$19 $21 $00</c> reads the item's <em>kind</em> out of the table at <c>$D7:B200</c> and leaves
    /// <c>1</c> in the working register when the kind is 2 and <c>0</c> otherwise (<c>$C1:80DC</c>: it reads
    /// the word, keeps its low three bits, and compares the result with 2). The dispatcher then tests that
    /// register with <c>$0B $02</c> — and a register that can only be 0 or 1 never matches 2, so the drink
    /// line at <c>$C9:7C30</c> is <em>unreachable</em>.</item>
    /// <item><c>$19 $25 $00</c> is the second test, and it is the price lookup rather than a branch on the
    /// item: its operand <c>$00</c> goes to <c>$C1:4EF8</c>, which reads the item row's price (byte 26) into
    /// the <em>working</em> register.</item>
    /// <item><c>$1D $20</c> asks whether the item still has an effect, and it leaves its answer in the
    /// working register too.</item>
    /// </list>
    ///
    /// **All three of them write the working register, and <c>$1B $03</c> — the branch the dispatcher uses —
    /// tests the <em>condition</em>, which is a different register of the script's own record.** The retail's
    /// record holds the working register at <c>+$17</c> (written by <c>$C1:045D</c>, which every one of the
    /// three ends with) and the condition at <c>+$1B</c> (written by <c>$C1:0489</c>), and
    /// <c>$C1:0489</c> is called from only two places in the whole cartridge. So the condition the
    /// dispatcher branches on is the one <c>$0B $02</c> left, and that is false: <c>$19 $25</c> and
    /// <c>$1D $20</c> both write the working register and neither of them touches the condition.
    ///
    /// So the dispatcher says the "ate it" line when the item still has an effect and the "took it out"
    /// line when it does not, it never takes the "used it on" branch, and it never says the drink line.
    /// </summary>
    public enum DispatcherLine
    {
        /// <summary>The fall-through at $C9:7B8B: "@&lt;name&gt; took the &lt;item&gt; out and …".</summary>
        TookItOut,

        /// <summary>$C9:7BAB: "@&lt;name&gt; ate the &lt;item&gt;."</summary>
        Ate,

        /// <summary>$C9:7BC4: "@&lt;name&gt; took the &lt;item&gt;, used it on &lt;target&gt; and &lt;name&gt; ate it."</summary>
        UsedItOn,

        /// <summary>$C9:7C30: "@&lt;name&gt; took the &lt;item&gt; and &lt;name&gt; drank it."</summary>
        Drank,
    }

    /// <summary>
    /// The line the retail's battle item-use dispatcher picks for <paramref name="itemId"/>, decided the way
    /// the retail decides it. The kind the dispatcher reads is the item's own kind and not its type: the
    /// Minor league bat (item 20) and the cracked bat (item 22) are both of type <c>$10</c>, but their kinds
    /// are 2 and 0, so the type cannot be what decides the line.
    ///
    /// The retail's dispatcher is a script, and this is what it says, opcode by opcode:
    ///
    /// <code>
    /// $C9:7B6B: $19 $1F $1B $04        read the item's id into register 4
    ///          $19 $21 $00             the item's kind -> the working register
    ///          $0B $02                 the condition says whether the working register is 2
    ///          $1B $03 $C97C30         ... which never happens, so the drink line is unreachable
    ///          $19 $25 $00             the item's price -> the working register
    ///          $1B $03 $C97BC4         ... the condition is still false, so the "used it on" line is
    ///                                  ... never reached either
    ///          $1D $20                 does the item still have an effect? -> the working register
    ///          $1B $03 $C97BAB         ... the condition is still false, so this is not taken either
    ///          $01                     ... and the fall-through at $C9:7B8B is what is said
    /// </code>
    ///
    /// So the only live branch is the one on the condition the <c>$0B $02</c> left, and the dispatcher's
    /// line is decided by the item's own kind and its effect.
    /// </summary>
    public DispatcherLine LineFor(int itemId) =>
        HasEffect(itemId) ? DispatcherLine.Ate : DispatcherLine.TookItOut;

    /// <summary>
    /// The item's price in dollars, the byte 26 of its row — the value the retail's own <c>$19 $25</c>
    /// leaves in the working register for the script to read.
    /// </summary>
    public int PriceForScript(uint itemId)
    {
        if (itemId == 0 || itemId >= Count) return 0;
        return _rom.From(TableBase + (int)itemId * Stride)[26];
    }

    /// <summary>
    /// Whether the item still has an effect of its own — the question the retail's dispatcher asks with
    /// <c>$1D $20</c> before it says the "ate it" line. The retail reads the item's effect data out of the
    /// cartridge's own tables; the port reads the item row's own restore values, which is what says
    /// whether the item does anything: the Cookie restores hit points (bytes 32 and 33 are not zero) and
    /// the Wet towel restores neither, so the retail says the Cookie was eaten and the towel was only
    /// taken out.
    /// </summary>
    private bool HasEffect(int itemId)
    {
        var item = Read(itemId);
        return item.RestoreHpUnits != 0 || item.RestorePp != 0 || item.Strength != EffectNone;
    }

    /// <summary>
    /// Whether the item the script names does anything, which is what the retail's own <c>$1D $20</c>
    /// asks: the condition says whether the item has an effect of its own.
    /// </summary>
    public bool HasEffectForScript(uint itemId) => HasEffect((int)itemId);

    /// <summary>
    /// The script the retail runs when <paramref name="itemId"/> is used, or 0 when the item has none of its own
    /// and the retail runs <see cref="BattleItemUseDispatcherAddress"/> instead.
    /// </summary>
    public int UseScriptFor(int itemId)
    {
        int index = itemId - UseScriptFirstItem;
        if (index < 0) return 0;
        var entry = _rom.From(UseScriptTableBase + index * UseScriptStride);
        if (entry[0] != 0x01) return 0;
        int script = entry[4] | (entry[5] << 8) | (entry[6] << 16);
        return script == BattleItemUseDispatcherAddress ? 0 : script;
    }

    /// <summary>
    /// The line the retail says when <paramref name="itemId"/> is used **in a battle**, or 0 when the item
    /// has no line of its own and the retail's own generic battle line is used instead.
    ///
    /// The retail's table of what each item says when it is used ($D5:80FC, twelve bytes an entry) holds
    /// two kinds of record, told apart by the first byte: a record that starts with $01 is the item's line
    /// wherever it is used, and a record that starts with $00 is the item's line **in a battle** — the Yo-yo
    /// says "@Ness fired the Yo-yo!", the Slingshot "@Ness lashed out with the Slingshot!", and the
    /// charms say what they did to the enemy. The port read only the first kind, so every one of those
    /// items said the generic "@Ness used the <item>!" instead.
    /// </summary>
    public int BattleUseScriptFor(int itemId)
    {
        int index = itemId - UseScriptFirstItem;
        if (index < 0) return 0;
        var entry = _rom.From(UseScriptTableBase + index * UseScriptStride);
        if (entry[0] != 0x00) return 0;
        int script = entry[4] | (entry[5] << 8) | (entry[6] << 16);
        return script == BattleItemUseDispatcherAddress ? 0 : script;
    }

    // The retail's own label for a list with nothing in it, at $C4:5C78: "(Nothing)". The string the cartridge
    // holds there runs on into the word "None" that follows it, so the label is the first nine bytes of it.
    public const int EmptyListText = 0xC45C78, EmptyListLength = 9;

    // The retail's own label for a slot with nothing in it, right after the "(Nothing)" above: "None".
    public const int EmptySlotText = 0xC45C82, EmptySlotLength = 4;

    // The retail says, in byte 28 of the item's row, which of the party members may use the item: one bit
    // for each of the four characters and bit $80 for the items that may also be used on another member.
    // The cartridge's own check is at $C3:EE14: it reads byte 28 of the row and ANDs it with the
    // character's own bit, which it takes from the four-byte table at $C4:58AB (01, 02, 04 and 08, one for
    // Ness, Paula, Jeff and Poo). The item's own text agrees: the bat's script calls $C5:6B8E ("@Ness can
    // equip this weapon."), the fry pan's $C5:6B97 ("@Paula ..."), the pop gun's $C5:6BA0 ("@Jeff ...") and
    // the Sword of Kings' $C5:6BA9 ("@Poo ..."), and Nintendo's chart of the items says the Bracer, Cloak
    // and Diadem of Kings "can be used only by Poo", the ribbons "only by Paula" and the battle items
    // "only by Jeff".
    public const byte UseNess = 0x01;
    public const byte UsePaula = 0x02;
    public const byte UseJeff = 0x04;
    public const byte UsePoo = 0x08;
    public const byte CannotDrop = 0x20;
    public const byte CannotGive = 0x40;
    public const byte UseOnOthers = 0x80;

    /// <summary>Whether the item is a key item or flagged undroppable in retail ($D5:5000).</summary>
    public static bool IsUndroppable(ItemConfig item) => (item.UseMask & CannotDrop) != 0 || (item.Type & 0xFC) == 0x38;

    /// <summary>Whether the item is flagged non-transferable in retail (e.g., ATM card, Sound Stone).</summary>
    public static bool IsUngivable(ItemConfig item) => (item.UseMask & CannotGive) != 0;

    /// <summary>
    /// The group the retail's own field equip path puts an item in, read from the item's type byte
    /// (byte 25) by the cartridge's classifier at <c>$C1:9EE6</c>: it keeps the type's top two bits and
    /// gives a code — 1 for the types whose top bits are clear (the key items), 2 for the wearables
    /// (the types <c>$10</c>, <c>$11</c>, <c>$14</c>, <c>$18</c> and <c>$1C</c>), 3 for the food and the
    /// drink (<c>$20</c>, <c>$24</c>, <c>$28</c> and <c>$2C</c>) and 4 for the medicines and the battle
    /// items (<c>$30</c> and up). The field equip path at <c>$C1:3FD8</c> goes on to equip an item only
    /// when the code is 2, that is, when the item is one of the wearables; every other item is refused.
    /// </summary>
    public static byte EquipGroupFor(ItemConfig item) => (byte)(item.Type & 0x30) switch
    {
        0x00 => 1,
        0x10 => 2,
        0x20 => 3,
        0x30 => 4,
        _ => 0,
    };

    /// <summary>The group the retail's field equip path gives the wearables.</summary>
    public const byte EquipGroupWearable = 2;

    /// <summary>
    /// Whether a battle item (type 0x34/0x35) is reusable in retail ($D5:5000): bit 0x80 of UseMask marks
    /// consumable battle items (Bottle rockets, Bombs, Sprays), while bit 0x80 clear marks reusable Jeff tools
    /// (Bazooka, Shield killer, HP-sucker, Neutralizer, Defense shower, Counter-PSI unit, Slime generator).
    /// </summary>
    public static bool IsReusableBattleItem(ItemConfig item) =>
        (item.Type is TypeBattleItem or TypeBattleItemAlt) && (item.UseMask & UseOnOthers) == 0;

    // The special effects byte 31 names for the items that can be used.
    public const byte EffectNone = 0;
    public const byte EffectRestorePp = 1;
    public const byte EffectRestoreHpAndPp = 2;
    public const byte EffectRandomStat = 3;
    public const byte EffectIq = 4;
    public const byte EffectGuts = 5;
    public const byte EffectSpeed = 6;
    public const byte EffectVitality = 7;
    public const byte EffectLuck = 8;
    public const byte EffectCold = 9;
    public const byte EffectPoison = 10;

    /// <summary>What one of the retail's medicines does, from the cartridge's own text for the item.</summary>
    public readonly record struct MedicineEffect(StatusAilment[] Cures, bool Revives, bool MaxesHp);

    // The conditions the cartridge's own medicine texts name, and the retail's ten status names
    // ($C4:5B70) that they pick out. A cold is the Sniffling, a sunstroke the Sunstroke, a poisoning the
    // Poisoned, the nausea the Nauseous, the numbness the Paralyzed and the diamondizing the Diamondized.
    // The three conditions of the texts that the retail does not name among its ten — falling asleep,
    // uncontrollable crying and feeling strange — are conditions of a battle only, so no medicine here
    // reaches them.
    private static readonly StatusAilment[] RefreshCures =
    {
        StatusAilment.Sniffling, StatusAilment.Sunstroke, StatusAilment.Poisoned, StatusAilment.Nauseous,
    };

    private static readonly StatusAilment[] SecretCures =
    {
        StatusAilment.Sniffling, StatusAilment.Sunstroke, StatusAilment.Poisoned, StatusAilment.Nauseous,
        StatusAilment.Paralyzed, StatusAilment.Diamondized,
    };

    // The retail's medicines are the items of type $30 that cure something of their own. The cartridge says
    // what each one cures in the item's own script (bytes 35 to 37 of its row):
    //   the Wet towel ($C5:4952) "It's great for those times that you get sunstroke."
    //   the Refreshing herb ($C5:4979) "It helps when you have been poisoned, or you are feeling nauseous. It
    //     also has other uses..." and then $C5:6D02 ("colds, sunstroke, falling asleep, uncontrollable crying,
    //     and feeling strange.")
    //   the Secret herb ($C5:49C3) "May revive a friend who is unconscious." with the same list and $C5:6D38
    //     ("This is effective when you have paralysis, or you have been diamondized.")
    //   the Horn of life ($C5:49FF) "Revives a friend who is unconscious." with the same list, and the Cup of
    //     Lifenoodles ($C5:6892), which jumps to the Horn of life's text.
    // Nintendo's chart of the items agrees: the Wet towel "Stops sunstroke", the Refreshing herb "Cures a cold,
    // sunstroke, crying, poison, feeling strange and nausea", the Secret herb "Cures all bad conditions and
    // wakes someone who is unconscious" and the Horn of life "Completely cures unconsciousness and all other
    // adverse conditions".
    public static MedicineEffect? Medicine(int itemId) => itemId switch
    {
        127 => new MedicineEffect(new[] { StatusAilment.Sunstroke }, false, false),
        128 => new MedicineEffect(RefreshCures, false, false),
        129 => new MedicineEffect(SecretCures, true, false),
        130 => new MedicineEffect(SecretCures, true, true),
        252 => new MedicineEffect(SecretCures, true, true),
        _ => null,
    };

    /// <summary>
    /// The retail's own line for the condition that was cured, read out of the character's record the way the
    /// cartridge's dispatcher at `$C2:9AEA` reads it.
    ///
    /// The retail keeps a character's conditions in three of its seven groups: the body group holds the
    /// condition the character is in as a number, and the retail's dispatcher reads it and picks the line that
    /// names it — the seventh is the cold ("$EF:6EBC"), the sixth the sunstroke ("$EF:6F38"), the fifth the
    /// poison ("$EF:6E97"), the fourth the nausea ("$EF:6E81"), the third the numbness ("$EF:6E67") and the
    /// second the diamondizing ("$EF:6E4A"). The first is the one who has fallen, and the retail brings that
    /// one back instead of saying anything. The two groups it reads after the body hold the conditions of a
    /// battle: the second holds the one who is asleep (the retail says "$EF:6F54", "@&lt;name&gt; woke up!")
    /// and the one who is crying ("$EF:6ED1", "@&lt;name&gt; finally stopped crying..."), and the third holds
    /// the one who felt strange ("$EF:6F1E", "@&lt;name&gt; went back to normal!").
    ///
    /// So the port asks the same question the retail asks and gives the same answer: which condition was
    /// cured, and what does the cartridge say about it.
    /// </summary>
    public static int CureMessageFor(CharacterState character, StatusAilment cured)
    {
        // The body group holds the condition as the retail's own number, and the retail's dispatcher reads
        // it there.
        byte body = character.StatusGroups[0];
        // The second group holds the conditions of a battle: one for the one who is asleep, one for the one
        // who is crying. The third holds the one who felt strange.
        byte mind = character.StatusGroups[2];
        byte strange = character.StatusGroups[3];
        return (body, mind, strange) switch
        {
            (7, _, _) => ColdCuredMessageAddress,
            (6, _, _) => SunstrokeCuredMessageAddress,
            (5, _, _) => PoisonCuredMessageAddress,
            (4, _, _) => CuredMessageAddress,
            (3, _, _) => NumbnessCuredMessageAddress,
            (2, _, _) => BodyNormalMessageAddress,
            (_, 1, _) => WokeUpMessageAddress,
            (_, 2, _) => StoppedCryingMessageAddress,
            (_, _, 1) => BackToNormalMessageAddress,
            _ => CuredMessageAddress,
        };
    }

    private readonly CartridgeRom _rom;

    public ItemTable(CartridgeRom rom) => _rom = rom;

    /// <summary>The cartridge the table was read out of.</summary>
    public CartridgeRom Rom => _rom;

    /// <summary>
    /// Whether the character may use the item. The cartridge checks the item's own mask (byte 28 of its row)
    /// against the character's bit, taken from the table at $C4:58AB, before it equips or uses anything.
    /// </summary>
    public static bool CanBeUsedBy(ItemConfig item, byte characterId) =>
        (item.UseMask & CharacterBit(characterId)) != 0;

    /// <summary>The character's own bit of the mask: Ness, Paula, Jeff and Poo have one bit each.</summary>
    private static byte CharacterBit(byte characterId) => characterId switch
    {
        1 => UseNess,
        2 => UsePaula,
        3 => UseJeff,
        _ => UsePoo,
    };

    /// <summary>
    /// The address of the item's own script: bytes 35 to 37 of its row hold it (lo, hi, bank). The script is the
    /// retail's own text for the item — the item's name, where it may be worn and what it does — and the item
    /// table is the only place that points at it.
    /// </summary>
    private static int ReadScriptAddress(ReadOnlySpan<byte> row)
    {
        int address = row[35] | (row[36] << 8) | (row[37] << 16);
        int bank = (address >> 16) & 0xFF;
        if (bank < 0x40) bank |= 0xC0;
        return (bank << 16) | (address & 0xFFFF);
    }

    /// <summary>The retail's own label for an item list with nothing in it: "(Nothing)", read from $C4:5C78.</summary>
    public string EmptyListName()
    {
        var bytes = _rom.From(EmptyListText);
        var characters = new char[EmptyListLength];
        for (int i = 0; i < EmptyListLength; i++) characters[i] = (char)(bytes[i] - 0x30);
        return new string(characters);
    }

    /// <summary>
    /// The retail's own label for a slot with nothing in it: "None", read from $C4:5C82, right after the
    /// "(Nothing)" of an empty list at $C4:5C78.
    /// </summary>
    public string EmptySlotName()
    {
        var bytes = _rom.From(EmptySlotText);
        var characters = new char[EmptySlotLength];
        for (int i = 0; i < EmptySlotLength; i++) characters[i] = (char)(bytes[i] - 0x30);
        return new string(characters);
    }

    public ItemConfig Read(int itemId)
    {
        if (itemId <= 0 || itemId >= Count) return new ItemConfig(0, EmptySlotName(), 0xFF, 0, 0, 0, 0, 0, 0);
        var e = _rom.From(TableBase + itemId * Stride);
        var sb = new StringBuilder(25);
        for (int i = 0; i < 25; i++)
        {
            byte b = e[i];
            if (b == 0) break;
            if (b >= 0x50) sb.Append((char)(b - 0x30));
        }
        byte type = e[25];
        ushort price = (ushort)(e[26] | (e[27] << 8));
        sbyte strength = (sbyte)e[31];
        byte restoreHpUnits = e[32];
        byte restorePp = e[33];
        int script = ReadScriptAddress(e);
        byte useMask = e[28];
        ushort actionId = (ushort)(e[29] | (e[30] << 8));
        sbyte extraParam = (sbyte)e[34];
        return new ItemConfig(itemId, sb.ToString().TrimEnd(), type, price, strength, restoreHpUnits, restorePp, script, useMask, actionId, extraParam);
    }

    /// <summary>Reads the retail condiment pairing rule for <paramref name="foodId"/> from $D5:EA77, if any.</summary>
    public CondimentRule? ReadCondimentRule(byte foodId)
    {
        for (int r = 0; r < 64; r++)
        {
            var row = _rom.From(CondimentTableBase + r * CondimentStride);
            if (row[0] == 0) break;
            if (row[0] == foodId)
                return new CondimentRule(row[0], row[1], row[2], row[3], row[4], row[5]);
        }
        return null;
    }

    /// <summary>
    /// Applies eating <paramref name="food"/> to <paramref name="recipient"/>, pairing with the first condiment in
    /// <paramref name="holder"/>'s inventory using the retail table at $D5:EA77 when present.
    /// </summary>
    public bool ApplyFoodWithCondiment(CharacterState holder, CharacterState recipient, ItemConfig food, Random rng)
    {
        var rule = ReadCondimentRule((byte)food.Id);
        if (rule is { } r)
        {
            for (int i = 0; i < holder.Inventory.Length; i++)
            {
                byte condId = holder.Inventory[i];
                if (condId == 0) continue;
                if (Read(condId).Type != TypeCondiment) continue;
                holder.Inventory[i] = 0;
                bool good = condId == r.GoodCond1 || condId == r.GoodCond2;
                int amt = good ? r.GoodAmount : r.BadAmount;
                if (r.EffectType == 1)
                {
                    recipient.Pp = (ushort)Math.Min(recipient.MaxPp, recipient.Pp + amt);
                }
                else
                {
                    int hp = amt * 6;
                    if (recipient.Id == 4 && food.Id is not (101 or 107 or 108 or 118)) hp = Math.Min(hp, 6);
                    recipient.Hp = (ushort)Math.Min(recipient.MaxHp, recipient.Hp + hp);
                }
                return true;
            }
        }
        recipient.ApplyItem(food, rng);
        return false;
    }
}
