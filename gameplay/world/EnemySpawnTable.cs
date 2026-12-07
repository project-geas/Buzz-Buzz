// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Games.EarthBound.Battle;
using Wol.Games.EarthBound.Installation;

namespace Wol.Games.EarthBound.World;

/// <summary>
/// A live patrolling overworld enemy spawned from EarthBound's 64 × 80 spawn grid ($D0:A400).
/// </summary>
public sealed class OverworldEnemy
{
    public int X { get; set; }
    public int Y { get; set; }
    public byte Direction { get; set; }
    public int EnemyGroupId { get; init; }
    public ushort SpriteGroup { get; init; }
    public int PatrolTicks { get; set; }
}

/// <summary>
/// Decodes EarthBound's 64 × 80 overworld enemy spawn grid ($D0:A400, 1 byte per 128 × 128 pixel cell) and manages
/// live patrolling overworld enemies that chase Ness and trigger battles on contact.
/// </summary>
public sealed class EnemySpawnTable
{
    public const int SpawnGridBase = 0xD0A400;
    public const int GridWidth = 64;
    public const int GridHeight = 80;

    private readonly CartridgeRom _rom;
    private readonly EnemyGroupTable _groups;
    private readonly EnemyTable _enemies;

    public EnemySpawnTable(CartridgeRom rom, EnemyGroupTable groups, EnemyTable enemies)
    {
        _rom = rom;
        _groups = groups;
        _enemies = enemies;
    }

    /// <summary>Reads the spawn group ID (0 = none) at 128 × 128 cell (<paramref name="cx"/>, <paramref name="cy"/>).</summary>
    public byte SpawnIdAtCell(int cx, int cy)
    {
        if (cx < 0 || cx >= GridWidth || cy < 0 || cy >= GridHeight) return 0;
        return _rom.From(SpawnGridBase + cy * GridWidth + cx)[0];
    }

    /// <summary>Spawns up to 4 patrolling enemies for cells intersecting the active camera viewport.</summary>
    public void SpawnForViewport(int cameraX, int cameraY, List<OverworldEnemy> destination)
    {
        destination.Clear();
        int minCx = Math.Clamp(cameraX >> 7, 0, GridWidth - 1);
        int maxCx = Math.Clamp((cameraX + 256) >> 7, 0, GridWidth - 1);
        int minCy = Math.Clamp(cameraY >> 7, 0, GridHeight - 1);
        int maxCy = Math.Clamp((cameraY + 224) >> 7, 0, GridHeight - 1);

        for (int cy = minCy; cy <= maxCy && destination.Count < 4; cy++)
        {
            for (int cx = minCx; cx <= maxCx && destination.Count < 4; cx++)
            {
                byte spawnId = SpawnIdAtCell(cx, cy);
                if (spawnId == 0) continue;
                int groupId = spawnId % EnemyGroupTable.Count;
                var group = _groups.Read(groupId);
                int leadEnemyId = group.EnemyIds.Length > 0 ? group.EnemyIds[0] : 55;
                var enemyCfg = _enemies.Read(leadEnemyId);
                ushort sprite = enemyCfg.OverworldSprite != 0 ? enemyCfg.OverworldSprite : (ushort)284;
                destination.Add(new OverworldEnemy
                {
                    X = cx * 128 + 64,
                    Y = cy * 128 + 64,
                    Direction = 4,
                    EnemyGroupId = groupId,
                    SpriteGroup = sprite,
                });
            }
        }
    }
}
