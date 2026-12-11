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
}
