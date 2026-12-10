// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Games.EarthBound.Battle;
using Wol.Games.EarthBound.Installation;
using Wol.Games.EarthBound.State;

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
    public const int PlacementGroupPointers = 0xD0B880;
    public const int PlacementGroupCount = 203;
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

    /// <summary>
    /// Decodes EarthBound's retail Enemy Placement Group Table ($D0:B880, 203 4-byte pointers) for
    /// <paramref name="spawnId"/>, selecting sub-table 1 or 2 by its event flag and returning all weighted
    /// (weight, enemyGroupId) entries.
    /// </summary>
    public List<(byte Weight, int GroupId)> ReadPlacementGroup(byte spawnId, GameState? state = null)
    {
        var result = new List<(byte Weight, int GroupId)>();
        if (spawnId >= PlacementGroupCount) return result;

        var ptrBytes = _rom.From(PlacementGroupPointers + spawnId * 4);
        int ptr = ptrBytes[0] | (ptrBytes[1] << 8) | (ptrBytes[2] << 16);
        if (ptr < 0xC00000) return result;

        var rec = _rom.From(ptr);
        ushort rawFlag = (ushort)(rec[0] | (rec[1] << 8));
        byte rate1 = rec[2];
        byte rate2 = rec[3];
        int flagId = rawFlag & 0x7FFF;
        bool invert = (rawFlag & 0x8000) != 0;
        bool useSub2 = flagId != 0 && state != null && (state.GetFlag(flagId) != invert);

        int pos = 4;
        var sub1 = new List<(byte, int)>();
        int sum1 = 0;
        while (sum1 < 8 && pos + 2 < rec.Length)
        {
            byte w = rec[pos];
            int gid = rec[pos + 1] | (rec[pos + 2] << 8);
            pos += 3;
            if (w == 0) break;
            sum1 += w;
            sub1.Add((w, gid));
        }

        if (!useSub2 || rate2 == 0)
            return rate1 > 0 ? sub1 : result;

        var sub2 = new List<(byte, int)>();
        int sum2 = 0;
        while (sum2 < 8 && pos + 2 < rec.Length)
        {
            byte w = rec[pos];
            int gid = rec[pos + 1] | (rec[pos + 2] << 8);
            pos += 3;
            if (w == 0) break;
            sum2 += w;
            sub2.Add((w, gid));
        }
        return sub2.Count > 0 ? sub2 : sub1;
    }

    /// <summary>Spawns up to 4 patrolling enemies for cells intersecting the active camera viewport.</summary>
    public void SpawnForViewport(int cameraX, int cameraY, List<OverworldEnemy> destination, GameState? state = null, OverworldMap? map = null)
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
                var candidates = ReadPlacementGroup(spawnId, state);
                if (candidates.Count == 0) continue;

                // Weighted selection using retail weights (sum = 8), deterministic per cell + RNG fallback.
                int roll = Random.Shared.Next(8);
                int groupId = candidates[0].GroupId;
                int acc = 0;
                foreach (var (w, gid) in candidates)
                {
                    acc += w;
                    if (roll < acc) { groupId = gid; break; }
                }
                if (groupId <= 0 || groupId >= EnemyGroupTable.Count) continue;

                int sx = cx * 128 + 64;
                int sy = cy * 128 + 64;
                if (map != null && map.IsSolid(sx, sy))
                {
                    bool found = false;
                    for (int dy = -32; dy <= 32 && !found; dy += 16)
                        for (int dx = -32; dx <= 32 && !found; dx += 16)
                            if (!map.IsSolid(sx + dx, sy + dy)) { sx += dx; sy += dy; found = true; }
                    if (!found) continue;
                }

                var group = _groups.Read(groupId);
                if (group.EnemyIds.Length == 0) continue;
                var enemyCfg = _enemies.Read(group.EnemyIds[0]);
                if (enemyCfg.OverworldSprite == 0) continue;
                destination.Add(new OverworldEnemy
                {
                    X = sx,
                    Y = sy,
                    Direction = 4,
                    EnemyGroupId = groupId,
                    SpriteGroup = enemyCfg.OverworldSprite,
                });
            }
        }
    }
}
