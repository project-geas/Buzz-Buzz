// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Games.EarthBound.Installation;

namespace Wol.Games.EarthBound.Battle;

/// <summary>
/// One decoded retail enemy encounter group ($D0:C60D) paired with its retail battle background layers ($CB:D89A).
/// </summary>
public readonly record struct EnemyGroupConfig(
    int GroupId,
    int[] EnemyIds,
    int BackgroundLayer,
    int BackgroundLayer2,
    byte LetterboxStyle);

/// <summary>
/// Reads EarthBound's 484 retail enemy encounter groups from $D0:C60D (8 bytes per entry: 4-byte pointer to
/// (count, enemyId) list terminated by $FF, event flag, flag condition, letterbox style; $C2:C29F) and their
/// corresponding battle background layer pairs from $CB:D89A (4 bytes per entry: u16 bg1, u16 bg2; $C2:C264).
/// </summary>
public sealed class EnemyGroupTable
{
    public const int TableBase = 0xD0C60D;
    public const int BackgroundTableBase = 0xCBD89A;
    public const int Stride = 8;
    public const int Count = 484;

    private readonly CartridgeRom _rom;

    public EnemyGroupTable(CartridgeRom rom) => _rom = rom;

    public EnemyGroupConfig Read(int groupId)
    {
        int clamped = Math.Clamp(groupId, 0, Count - 1);
        var e = _rom.From(TableBase + clamped * Stride);
        int listPtr = e[0] | (e[1] << 8) | (e[2] << 16);
        byte letterbox = e[7];

        var bg = _rom.From(BackgroundTableBase + clamped * 4);
        int bg1 = bg[0] | (bg[1] << 8);
        int bg2 = bg[2] | (bg[3] << 8);

        var ids = new List<int>();
        if (listPtr >= 0xC00000)
        {
            var span = _rom.From(listPtr);
            int at = 0;
            while (at + 2 < span.Length && ids.Count < 8)
            {
                byte count = span[at];
                if (count == 0xFF) break;
                int enemyId = span[at + 1] | (span[at + 2] << 8);
                for (int c = 0; c < count && ids.Count < 8; c++)
                    if (enemyId > 0 && enemyId < EnemyTable.Count) ids.Add(enemyId);
                at += 3;
            }
        }
        return new EnemyGroupConfig(clamped, ids.ToArray(), bg1, bg2, letterbox);
    }
}
