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

/// <summary>Primary battle/overworld status ailments in EarthBound.</summary>
public enum StatusAilment : byte
{
    None = 0,
    Poison = 1,
    Cold = 2,
    Numbness = 3,
    Mushroomized = 4,
    Unconscious = 5,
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
    public StatusAilment Status { get; set; }
    public List<int> LearnedPsi { get; } = new();

    public int EffectiveOffense(ItemTable items) => Offense + Math.Max(0, (int)items.Read(EquippedWeapon).Strength);

    public int EffectiveDefense(ItemTable items) => Defense
        + Math.Max(0, (int)items.Read(EquippedBody).Strength)
        + Math.Max(0, (int)items.Read(EquippedArms).Strength)
        + Math.Max(0, (int)items.Read(EquippedOther).Strength);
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

    /// <summary>Retail PSI Teleport unlock flags ($D5:789F) tracking progression from Onett to Twoson and Threed.</summary>
    public const ushort TwosonVisitedFlag = 210;
    public const ushort ThreedVisitedFlag = 211;

    // EarthBound 8-direction numbering: 0=Up, 1=UpRight, 2=Right, 3=DownRight, 4=Down, 5=DownLeft, 6=Left, 7=UpLeft.
    public const byte DirectionUp = 0, DirectionRight = 2, DirectionDown = 4, DirectionLeft = 6;

    public int Slot { get; set; }
    public int TextSpeed { get; set; }
    public int SoundMode { get; set; }
    public int WindowFlavor { get; set; }
    public DifficultyMode Difficulty { get; set; } = DifficultyMode.Normal;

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

    public int Money { get; set; }
    public int BankMoney { get; set; }

    public ushort LeaderX { get; set; } = StartX;
    public ushort LeaderY { get; set; } = StartY;
    public byte LeaderDirection { get; set; } = DirectionDown;

    /// <summary>True while Ness is wearing his pajamas at the start of the game (sprite group 437) until Mom changes him.</summary>
    public bool WearingPajamas { get; set; }

    /// <summary>True while Ness is riding the Bicycle (2 px/frame movement; dismounts on B or door warp).</summary>
    public bool RidingBicycle { get; set; }

    /// <summary>Bitmask of the 8 Your Sanctuary melodies recorded on the Sound Stone.</summary>
    public byte SanctuaryMelodies { get; set; }

    /// <summary>Escargo Express item storage (up to 36 items).</summary>
    public List<byte> StoredItems { get; } = new();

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
    public int DifficultyTownStage()
    {
        if (GetFlag(ThreedVisitedFlag)) return 2;
        if (GetFlag(TwosonVisitedFlag)) return 1;
        return 0;
    }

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
