// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;

namespace Wol.Games.EarthBound.State;

/// <summary>Player-selectable difficulty mode chosen at New Game.</summary>
public enum DifficultyMode : byte
{
    Easy = 0,
    Normal = 1,
    Hard = 2,
    Insane = 3,
}

/// <summary>
/// The conditions EarthBound's status names table holds ($C4:5B70): the retail shows the name that goes with the
/// number the character carries, and the retail code picks it as the table's first plus the number less one
/// times sixteen bytes ($C1:9822). The names are, in order, Unconscious, Diamondized, Paralyzed, Nauseous,
/// Poisoned, Sunstroke, Sniffling, Mashroomized, Possessed and Homesick.
/// </summary>
public enum StatusAilment : byte
{
    None = 0,
    Unconscious = 1,
    Diamondized = 2,
    Paralyzed = 3,
    Nauseous = 4,
    Poisoned = 5,
    Sunstroke = 6,

    /// <summary>The retail calls a cold this; its own message says the character "caught a cold".</summary>
    Sniffling = 7,
    Mashroomized = 8,
    Possessed = 9,
    Homesick = 10,
}

/// <summary>
/// One playable party member's live stats, equipment, status ailment, learned PSI, and inventory.
/// </summary>
public sealed class CharacterState
{
    public const int InventoryCapacity = 14;

    public byte Id { get; set; }
    public string Name { get; set; } = "";
    public byte Level { get; set; } = 1;
    public int Experience { get; set; }
    public ushort Hp { get; set; }
    public ushort MaxHp { get; set; }
    public ushort Pp { get; set; }
    public ushort MaxPp { get; set; }
    public byte Offense { get; set; }
    public byte Defense { get; set; }
    public byte Speed { get; set; }
    public byte Guts { get; set; }
    public byte Vitality { get; set; }
    public byte Iq { get; set; }
    public byte Luck { get; set; }
    public byte[] Inventory { get; } = new byte[InventoryCapacity];
    public byte EquippedWeapon { get; set; }
    public byte EquippedBody { get; set; }
    public byte EquippedArms { get; set; }
    public byte EquippedOther { get; set; }

    /// <summary>
    /// Retail EarthBound's 7 independent status groups per character:
    /// [0] body (1=Unconscious..7=Sniffling), [1] head (1=Mashroomized, 2=Possessed),
    /// [2] battle-mind (1=Asleep, 2=Crying, 3=Immobilized, 4=Solidified), [3] strange (1=FeelingStrange),
    /// [4] cant-concentrate, [5] homesick (1=Homesick), [6] shield.
    /// </summary>
    public byte[] StatusGroups { get; } = new byte[7];

    /// <summary>Primary overworld status ailment (highest-priority active ailment across retail status groups).</summary>
    public StatusAilment Status
    {
        get
        {
            if (StatusGroups[0] is >= 1 and <= 7) return (StatusAilment)StatusGroups[0];
            if (StatusGroups[1] == 1) return StatusAilment.Mashroomized;
            if (StatusGroups[1] == 2) return StatusAilment.Possessed;
            if (StatusGroups[5] != 0) return StatusAilment.Homesick;
            return StatusAilment.None;
        }
        set
        {
            if (value == StatusAilment.None)
            {
                StatusGroups[0] = 0;
                StatusGroups[1] = 0;
                StatusGroups[5] = 0;
            }
            else if ((byte)value is >= 1 and <= 7) StatusGroups[0] = (byte)value;
            else if (value == StatusAilment.Mashroomized) StatusGroups[1] = 1;
            else if (value == StatusAilment.Possessed) StatusGroups[1] = 2;
            else if (value == StatusAilment.Homesick) StatusGroups[5] = 1;
        }
    }

    public bool HasAilment(StatusAilment ailment) => ailment switch
    {
        StatusAilment.None => Status == StatusAilment.None,
        StatusAilment.Mashroomized => StatusGroups[1] == 1,
        StatusAilment.Possessed => StatusGroups[1] == 2,
        StatusAilment.Homesick => StatusGroups[5] != 0,
        _ => StatusGroups[0] == (byte)ailment,
    };

    public void CureAilment(StatusAilment ailment)
    {
        if (ailment == StatusAilment.Mashroomized && StatusGroups[1] == 1) StatusGroups[1] = 0;
        else if (ailment == StatusAilment.Possessed && StatusGroups[1] == 2) StatusGroups[1] = 0;
        else if (ailment == StatusAilment.Homesick) StatusGroups[5] = 0;
        else if (StatusGroups[0] == (byte)ailment) StatusGroups[0] = 0;
    }

    public void ClearBattleStatuses()
    {
        StatusGroups[2] = 0;
        StatusGroups[3] = 0;
        StatusGroups[4] = 0;
        StatusGroups[6] = 0;
    }

    public void SetRetailStatusGroup(byte group, byte value)
    {
        int idx = group > 0 ? group - 1 : 0;
        if ((uint)idx < (uint)StatusGroups.Length) StatusGroups[idx] = value;
    }

    public byte GetRetailStatusGroup(byte group)
    {
        int idx = group > 0 ? group - 1 : 0;
        return (uint)idx < (uint)StatusGroups.Length ? StatusGroups[idx] : (byte)0;
    }

    public List<int> LearnedPsi { get; } = new();

    /// <summary>
    /// Applies what an item does to this character. The item's own row says how much it restores (byte 32 counts
    /// hit points in six-point units, byte 33 counts points of PP) and what else it does (byte 31: 1 restores PP,
    /// 2 restores HP and PP, 3 raises a random stat, 4 to 8 raise IQ, Guts, Speed, Vitality or Luck, 9 cures a
    /// cold and 10 cures poison).
    /// </summary>
    /// <returns>
    /// The condition the item cured, and the retail's own line for it: the cartridge's dispatcher at `$C2:9AEA`
    /// reads the condition out of the character's record and picks the line that names it, so the caller asks
    /// the same question of the same record.
    /// </returns>
    public (StatusAilment Condition, int Message) ApplyItem(ItemConfig item, Random rng)
    {
        // The retail's medicines cure the conditions their own text says they cure, and the Secret herb and
        // the Horn of life bring back a character who has fallen.
        var medicine = ItemTable.Medicine(item.Id);
        if (medicine is { } cure)
        {
            // The condition that was cured is the one the character had, and the retail's line is chosen from
            // the record before the condition is cleared, because the record is what the retail reads.
            StatusAilment cured = Status;
            int message = ItemTable.CureMessageFor(this, cured);
            foreach (StatusAilment ailment in cure.Cures)
                CureAilment(ailment);
            if (cure.Revives && (Hp == 0 || HasAilment(StatusAilment.Unconscious)))
            {
                CureAilment(StatusAilment.Unconscious);
                Hp = cure.MaxesHp ? MaxHp : (ushort)Math.Max(1, MaxHp / 4);
            }
            return (cured, message);
        }

        // Kraken soup (Item 109, TypeDrink with b31=0, b32=0) restores all HP in retail.
        if (item.Id == 109)
        {
            Hp = MaxHp;
            return (StatusAilment.None, 0);
        }

        int healHp = 0;
        int healPp = 0;
        switch ((int)item.Strength)
        {
            case ItemTable.EffectRandomStat:
                RaiseStat(rng.Next(5), item.RestoreHpUnits);
                break;
            case ItemTable.EffectIq:
            case ItemTable.EffectGuts:
            case ItemTable.EffectSpeed:
            case ItemTable.EffectVitality:
            case ItemTable.EffectLuck:
                RaiseStat((int)item.Strength - ItemTable.EffectIq, item.RestoreHpUnits);
                break;
            case ItemTable.EffectCold:
                if (Status == StatusAilment.Sniffling) Status = StatusAilment.None;
                break;
            case ItemTable.EffectPoison:
                if (Status == StatusAilment.Poisoned) Status = StatusAilment.None;
                break;
            default:
                // Everything else restores what the item's own row says it restores.
                // Retail Poo Western-food penalty: Poo only recovers 6 HP from Western foods.
                healHp = item.RestoredHp;
                if (Id == 4 && item.Type is ItemTable.TypeFood or ItemTable.TypeLargeFood && item.Id is not (101 or 107 or 108 or 118))
                    healHp = Math.Min(healHp, 6);
                healPp = item.RestoredPp;
                break;
        }
        if (healHp > 0) Hp = (ushort)Math.Min(MaxHp, Hp + healHp);
        if (healPp > 0) Pp = (ushort)Math.Min(MaxPp, Pp + healPp);
        return (StatusAilment.None, 0);
    }

    /// <summary>
    /// Equips the item in the slot its type names and returns the item that was in that slot, so the caller
    /// can put it back into the inventory. The retail's four worn kinds name the slot in byte 25 of the item's
    /// row: the weapon (and the beam weapons), the body (and the charms), the arm and the other.
    /// </summary>
    public byte Equip(ItemConfig item)
    {
        switch (item.Type)
        {
            case ItemTable.TypeWeapon:
            case ItemTable.TypeBeamWeapon:
            {
                byte previous = EquippedWeapon;
                EquippedWeapon = (byte)item.Id;
                return previous;
            }
            case ItemTable.TypeBody:
            case ItemTable.TypeCharm:
            {
                byte previous = EquippedBody;
                EquippedBody = (byte)item.Id;
                return previous;
            }
            case ItemTable.TypeArms:
            {
                byte previous = EquippedArms;
                EquippedArms = (byte)item.Id;
                return previous;
            }
            case ItemTable.TypeOther:
            {
                byte previous = EquippedOther;
                EquippedOther = (byte)item.Id;
                return previous;
            }
            default:
                return 0;
        }
    }

    /// <summary>Raises one of the five stats: IQ, Guts, Speed, Vitality or Luck.</summary>
    private void RaiseStat(int stat, int amount)
    {
        switch (stat)
        {
            case 0: Iq = (byte)Math.Min(255, Iq + amount); break;
            case 1: Guts = (byte)Math.Min(255, Guts + amount); break;
            case 2: Speed = (byte)Math.Min(255, Speed + amount); break;
            case 3: Vitality = (byte)Math.Min(255, Vitality + amount); break;
            case 4: Luck = (byte)Math.Min(255, Luck + amount); break;
        }
    }

    /// <summary>
    /// Retail equipment primary stat bonus: byte 31 (<see cref="ItemConfig.Strength"/>) for Ness/Paula/Jeff,
    /// and byte 32 (<see cref="ItemConfig.RestoreHpUnits"/> as signed byte) for Poo (Id == 4).
    /// </summary>
    public int EquipPrimaryStat(ItemConfig item) =>
        Math.Max(0, Id == 4 ? (int)(sbyte)item.RestoreHpUnits : (int)item.Strength);

    public int EffectiveOffense(ItemTable items) =>
        Offense + (EquippedWeapon != 0 ? EquipPrimaryStat(items.Read(EquippedWeapon)) : 0);

    public int EffectiveDefense(ItemTable items) => Defense
        + (EquippedBody != 0 ? EquipPrimaryStat(items.Read(EquippedBody)) : 0)
        + (EquippedArms != 0 ? EquipPrimaryStat(items.Read(EquippedArms)) : 0)
        + (EquippedOther != 0 ? EquipPrimaryStat(items.Read(EquippedOther)) : 0);

    /// <summary>Retail Guts including weapon secondary bonus (byte 33, e.g. Gutsy bat +127).</summary>
    public int EffectiveGuts(ItemTable items) =>
        Math.Max(1, Guts + (EquippedWeapon != 0 ? (sbyte)items.Read(EquippedWeapon).RestorePp : 0));

    /// <summary>Retail Speed including body/charm secondary bonus (byte 33, e.g. Rabbit's foot +40).</summary>
    public int EffectiveSpeed(ItemTable items) =>
        Math.Max(1, Speed + (EquippedBody != 0 ? (sbyte)items.Read(EquippedBody).RestorePp : 0));

    /// <summary>Retail Luck including arms/other secondary bonus (byte 33, e.g. Bracer of kings +35).</summary>
    public int EffectiveLuck(ItemTable items) => Math.Max(1, Luck
        + (EquippedArms != 0 ? (sbyte)items.Read(EquippedArms).RestorePp : 0)
        + (EquippedOther != 0 ? (sbyte)items.Read(EquippedOther).RestorePp : 0));

    /// <summary>
    /// Retail elemental/status protection bitmask from equipped Body/Charm byte 34 (ExtraParam):
    /// bits 0-1 Fire (0x03), bits 2-3 Freeze (0x0C), bits 4-5 Flash (0x30), bits 6-7 Paralysis (0xC0).
    /// </summary>
    public byte ProtectionMask(ItemTable items) =>
        EquippedBody != 0 ? (byte)items.Read(EquippedBody).ExtraParam : (byte)0;
}

/// <summary>
/// The authoritative mutable state of an EarthBound playthrough on the game thread: event flags ($7E:9C00, 1024 bits),
/// player preferences (text speed, sound mode, window flavour), party roster and stats, names, money, and overworld
/// position.
/// </summary>
public sealed class GameState
{
    public const int EventFlagBytes = 128;
    public const int EventFlagCount = EventFlagBytes * 8;

    // Retail New Game start: Ness's 2nd-floor bedroom beside his bed (exit door to 2F hallway at 7968, 1104).
    public const ushort StartX = 8104;
    public const ushort StartY = 1104;

    /// <summary>Retail event flag 477 ($01DD): cleared while Ness is asleep in bed (shows TPT 26/27 Zzz), set on wake-up.</summary>
    public const ushort WakeUpEventFlag = 477;

    // EarthBound 8-direction numbering: 0=Up, 1=UpRight, 2=Right, 3=DownRight, 4=Down, 5=DownLeft, 6=Left, 7=UpLeft.
    public const byte DirectionUp = 0, DirectionRight = 2, DirectionDown = 4, DirectionLeft = 6;

    public int Slot { get; set; }
    public int TextSpeed { get; set; }
    public int SoundMode { get; set; }
    public int WindowFlavor { get; set; }
    public DifficultyMode Difficulty { get; set; } = DifficultyMode.Normal;

    /// <summary>
    /// The difficulty's progression stage: 0 = Onett, 1 = Twoson, 2 = Threed and beyond. The port's own state (the
    /// retail event flags stay the retail's), raised by the overworld when the party reaches a town.
    /// </summary>
    public int DifficultyStage { get; set; }

    public byte[] EventFlags { get; } = new byte[EventFlagBytes];

    public CharacterState[] Characters { get; } =
    {
        new() { Id = 1, Name = "Ness", Level = 1, Hp = 30, MaxHp = 30, Pp = 10, MaxPp = 10, Offense = 6, Defense = 4, Speed = 4, Guts = 5, Vitality = 3, Iq = 4, Luck = 4 },
        new() { Id = 2, Name = "Paula", Level = 1, Hp = 22, MaxHp = 22, Pp = 16, MaxPp = 16, Offense = 4, Defense = 3, Speed = 5, Guts = 4, Vitality = 2, Iq = 6, Luck = 5 },
        new() { Id = 3, Name = "Jeff", Level = 1, Hp = 28, MaxHp = 28, Pp = 0, MaxPp = 0, Offense = 5, Defense = 4, Speed = 4, Guts = 4, Vitality = 3, Iq = 8, Luck = 4 },
        new() { Id = 4, Name = "Poo", Level = 1, Hp = 34, MaxHp = 34, Pp = 18, MaxPp = 18, Offense = 7, Defense = 6, Speed = 6, Guts = 6, Vitality = 4, Iq = 6, Luck = 5 },
    };

    /// <summary>Active party member IDs (1–4 playable, higher IDs for NPC followers like King, Pokey, Buzz Buzz).</summary>
    public List<byte> Party { get; } = new() { 1 };

    public string PlayerName { get; set; } = "Player";
    public string PetName { get; set; } = "King";
    public string FavoriteFood { get; set; } = "Steak";
    public string FavoriteThing { get; set; } = "Rockin";

    /// <summary>
    /// The player's cash and the bank balance, in **cents**, the way the cartridge holds them: the retail's
    /// money is a 32-bit value at $99D4 (with its high word at $99D8) that the cash window divides by 100
    /// to draw the dollars and the cents ($C3:EC40). Every amount the cartridge hands the game is in dollars
    /// — the item prices (the Cracked bat is 18, the $18 the shop list shows), the enemies' prizes and the
    /// amounts the scripts trade — so the amounts are scaled when they become money.
    /// </summary>
    public const int MaxMoney = 9_999_999;
    public const int MaxBankMoney = 99_999_999;

    public int Money { get; set; }
    public int BankMoney { get; set; }

    /// <summary>
    /// A sum of money as the retail writes it: the dollars, then the cents as two digits. The money is in
    /// cents, the way the cartridge holds it.
    /// </summary>
    public static string MoneyText(int cents)
    {
        int dollars = cents / 100;
        int remainder = cents % 100;
        if (remainder < 0) remainder += 100;
        return $"${dollars}.{remainder:00}";
    }

    public ushort LeaderX { get; set; } = StartX;
    public ushort LeaderY { get; set; } = StartY;
    public ushort RespawnX { get; set; } = StartX;
    public ushort RespawnY { get; set; } = StartY;
    public byte LeaderDirection { get; set; } = DirectionDown;

    /// <summary>True while Ness is wearing his pajamas at the start of the game (sprite group 437) until Mom changes him.</summary>
    public bool WearingPajamas { get; set; }

    /// <summary>True while Ness is riding the Bicycle (2 px/frame movement; dismounts on B or door warp).</summary>
    public bool RidingBicycle { get; set; }

    /// <summary>Bitmask of the 8 Your Sanctuary melodies recorded on the Sound Stone.</summary>
    public byte SanctuaryMelodies { get; set; }


    public int RecordedMelodyCount() => System.Numerics.BitOperations.PopCount(SanctuaryMelodies);

    public CharacterState Leader => Characters[Party.Count > 0 && Party[0] is >= 1 and <= 4 ? Party[0] - 1 : 0];

    /// <summary>($C2:1628) Reads one of the 1024 event flags ($7E:9C00).</summary>
    public bool GetFlag(int flag)
    {
        if (flag <= 0 || flag >= EventFlagCount) return false;
        int index = flag - 1;
        return (EventFlags[index >> 3] & (1 << (index & 7))) != 0;
    }

    /// <summary>($C2:165E) Sets or clears one of the 1024 event flags ($7E:9C00).</summary>
    public void SetFlag(int flag, bool value)
    {
        if (flag <= 0 || flag >= EventFlagCount) return;
        int index = flag - 1;
        byte mask = (byte)(1 << (index & 7));
        if (value) EventFlags[index >> 3] |= mask;
        else EventFlags[index >> 3] &= (byte)~mask;
    }

    /// <summary>Restores every active party member's HP, PP, and status ailments (Mom's house / Hotel rest).</summary>
    public void RestParty()
    {
        foreach (byte id in Party)
        {
            if (id is < 1 or > 4) continue;
            var ch = Characters[id - 1];
            ch.Hp = ch.MaxHp;
            ch.Pp = ch.MaxPp;
            ch.Status = StatusAilment.None;
        }
    }

    /// <summary>
    /// Progression stage for difficulty scaling: 0 = Onett (first town), 1 = Twoson, 2 = Threed and beyond.
    /// </summary>
    public int DifficultyTownStage() => Math.Clamp(DifficultyStage, 0, 2);

    /// <summary>
    /// Returns the active (EnemyDamageMultiplier, EnemyHpMultiplier) for <see cref="Difficulty"/> at the player's
    /// current town progression stage:
    /// - Easy: -50% enemy damage, -50% enemy HP everywhere.
    /// - Normal: no changes (1.0x / 1.0x).
    /// - Hard: +0% in Onett, scaling to +25% enemy damage and +25% enemy HP in Twoson and beyond.
    /// - Insane: +0% in Onett, +25% in Twoson, scaling to +50% enemy damage and +50% enemy HP in Threed and beyond.
    /// </summary>
    public (double EnemyDamageMultiplier, double EnemyHpMultiplier) DifficultyMultipliers()
    {
        int stage = DifficultyTownStage();
        return Difficulty switch
        {
            DifficultyMode.Easy => (0.50, 0.50),
            DifficultyMode.Hard => stage >= 1 ? (1.25, 1.25) : (1.00, 1.00),
            DifficultyMode.Insane => stage switch
            {
                >= 2 => (1.50, 1.50),
                1 => (1.25, 1.25),
                _ => (1.00, 1.00),
            },
            _ => (1.00, 1.00),
        };
    }

    /// <summary>Creates a fresh New Game state for <paramref name="slot"/> with the chosen file select preferences.</summary>
    public static GameState CreateNew(int slot, int textSpeed, int soundMode, int windowFlavor, DifficultyMode difficulty = DifficultyMode.Normal) => new()
    {
        Slot = slot,
        TextSpeed = textSpeed,
        SoundMode = soundMode,
        WindowFlavor = windowFlavor,
        Difficulty = difficulty,
    };
}
