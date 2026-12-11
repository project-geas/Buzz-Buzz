// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Wol.Games.EarthBound.Installation;

namespace Wol.Games.EarthBound.Battle;

/// <summary>Per-character retail stat growth rates read from $D5:EA5B (7 bytes per character).</summary>
public readonly record struct StatGrowthRates(
    byte Offense,
    byte Defense,
    byte Speed,
    byte Guts,
    byte Vitality,
    byte Iq,
    byte Luck);

/// <summary>
/// Reads EarthBound's retail per-character Experience-to-Level table at $D5:8F4D (4 characters × 100 levels × 4-byte
/// little-endian integers; e.g. Ness Lv2 = 4, Lv3 = 17, Lv4 = 44, Lv5 = 109) and the 4 × 7 stat growth table at
/// $D5:EA5B (referenced by $C1:D1AD).
/// </summary>
public sealed class ExpTable
{
    public const int TableBase = 0xD58F4D;
    public const int StatGrowthTable = 0xD5EA5B;
    public const int LevelsPerCharacter = 100;

    private readonly CartridgeRom _rom;

    public ExpTable(CartridgeRom rom) => _rom = rom;

    /// <summary>Total EXP required for character <paramref name="characterId"/> (1–4) to reach <paramref name="level"/> (1–99).</summary>
    public int RequiredExp(int characterId, int level)
    {
        int ch = Math.Clamp(characterId - 1, 0, 3);
        int lv = Math.Clamp(level - 1, 0, LevelsPerCharacter - 1);
        var b = _rom.From(TableBase + (ch * LevelsPerCharacter + lv) * 4);
        return b[0] | (b[1] << 8) | (b[2] << 16) | (b[3] << 24);
    }

    /// <summary>Reads the 7 retail stat growth rates for character <paramref name="characterId"/> (1–4) from $D5:EA5B.</summary>
    public StatGrowthRates ReadGrowthRates(int characterId)
    {
        int ch = Math.Clamp(characterId - 1, 0, 3);
        var b = _rom.From(StatGrowthTable + ch * 7);
        return new StatGrowthRates(b[0], b[1], b[2], b[3], b[4], b[5], b[6]);
    }

    /// <summary>
    /// Advances <paramref name="ch"/> through any earned level-ups using the retail EXP table ($D5:8F4D),
    /// ROM stat growth rates ($D5:EA5B), 15×Vitality HP / 5×IQ PP targets (0 PP for Jeff), and PSI level gates.
    /// Returns true if at least one level was gained.
    /// </summary>
    public bool ApplyLevelUps(State.CharacterState ch, PsiTable psi, Random rng)
    {
        bool leveledUp = false;
        while (ch.Level < 99)
        {
            int nextLevelExp = RequiredExp(ch.Id, ch.Level + 1);
            if (nextLevelExp <= 0 || ch.Experience < nextLevelExp) break;
            ch.Level++;
            var growth = ReadGrowthRates(ch.Id);
            ch.Offense = GrowStat(ch.Offense, growth.Offense, ch.Level, rng);
            ch.Defense = GrowStat(ch.Defense, growth.Defense, ch.Level, rng);
            ch.Speed = GrowStat(ch.Speed, growth.Speed, ch.Level, rng);
            ch.Guts = GrowStat(ch.Guts, growth.Guts, ch.Level, rng);
            ch.Vitality = GrowStat(ch.Vitality, growth.Vitality, ch.Level, rng);
            ch.Iq = GrowStat(ch.Iq, growth.Iq, ch.Level, rng);
            ch.Luck = GrowStat(ch.Luck, growth.Luck, ch.Level, rng);

            int hpTarget = ch.Vitality * 15;
            int hpGain = hpTarget > ch.MaxHp ? Math.Max(1, hpTarget - ch.MaxHp) : rng.Next(1, 4);
            ch.MaxHp = (ushort)Math.Min(999, ch.MaxHp + hpGain);
            ch.Hp = ch.MaxHp;
            if (ch.Id != 3)
            {
                int ppTarget = ch.Iq * 5;
                int ppGain = ppTarget > ch.MaxPp ? Math.Max(1, ppTarget - ch.MaxPp) : rng.Next(0, 3);
                ch.MaxPp = (ushort)Math.Min(999, ch.MaxPp + ppGain);
                ch.Pp = ch.MaxPp;
            }
            psi.TeachPowers(ch);
            leveledUp = true;
        }
        return leveledUp;
    }

    private static byte GrowStat(byte current, byte rate, int level, Random rng)
    {
        int expected = rate * (level - 1) - (current - 2) * 10;
        if (expected <= 0) return current;
        int gain = (expected * rng.Next(7, 11)) / 50;
        if (gain == 0 && expected >= 10) gain = 1;
        return (byte)Math.Min(255, current + gain);
    }
}
