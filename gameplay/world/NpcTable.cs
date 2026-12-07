// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Games.EarthBound.Installation;
using Wol.Games.EarthBound.State;
using Wol.Games.EarthBound.Text;

namespace Wol.Games.EarthBound.World;

/// <summary>
/// One entry in EarthBound's NPC Configuration Table (TPT, $CF:8985, 17 bytes per entry).
/// </summary>
public readonly record struct NpcConfig(
    int TptId,
    byte Type,
    ushort SpriteGroup,
    byte Direction,
    ushort MovementScript,
    ushort EventFlag,
    byte ShowWhenSet,
    int PrimaryTextAddress,
    int SecondaryTextAddress);

/// <summary>
/// A live placed NPC in the active overworld area.
/// </summary>
public sealed class PlacedNpc
{
    public int TptId { get; init; }
    public int HomeX { get; init; }
    public int HomeY { get; init; }
    public int X { get; set; }
    public int Y { get; set; }
    public byte Direction { get; set; }
    public int WanderTimer { get; set; }
    public NpcConfig Config { get; init; }
}

/// <summary>
/// Decodes EarthBound's retail NPC Configuration Table (TPT at $CF:8985) and Map Sprite Placement Table
/// ($CF:58EF, 32 × 40 areas of 256 × 256 pixels with event-flag-conditional groups).
/// </summary>
public sealed class NpcTable
{
    public const int TptBase = 0xCF8985;
    public const int TptStride = 17;
    public const int TptCount = 1584;

    /// <summary>Retail Map Sprite Placement Table ($CF:61E7, 32 × 40 areas of 256 × 256 px, 2-byte offsets into bank $CF).</summary>
    public const int MapSpriteTable = 0xCF61E7;
    public const int AreasX = 32, AreasY = 40;

    private readonly CartridgeRom _rom;

    public NpcTable(CartridgeRom rom) => _rom = rom;

    /// <summary>Reads one 17-byte TPT entry by ID (0..1583).</summary>
    public NpcConfig ReadConfig(int tptId)
    {
        if (tptId < 0 || tptId >= TptCount) return default;
        var e = _rom.From(TptBase + tptId * TptStride);
        byte type = e[0];
        ushort sprite = (ushort)(e[1] | (e[2] << 8));
        byte dir = e[3];
        ushort move = (ushort)(e[4] | (e[5] << 8));
        ushort flag = (ushort)(e[6] | (e[7] << 8));
        byte show = e[8];
        int txt1 = TextScriptInterpreter.NormalizeAddress(e[9] | (e[10] << 8) | (e[11] << 16));
        int txt2 = TextScriptInterpreter.NormalizeAddress(e[13] | (e[14] << 8) | (e[15] << 16));
        return new NpcConfig(tptId, type, sprite, dir, move, flag, show, txt1, txt2);
    }

    /// <summary>Whether an NPC with <paramref name="config"/> is visible given <paramref name="state"/>'s event flags.</summary>
    public static bool IsVisible(NpcConfig config, GameState state)
    {
        if (config.SpriteGroup == 0) return false;
        if (config.EventFlag == 0) return true;
        bool flagSet = state.GetFlag(config.EventFlag);
        // Retail convention: ShowWhenSet == 1 means appear when flag is SET; ShowWhenSet == 2 means appear when CLEARED.
        return config.ShowWhenSet switch
        {
            1 => flagSet,
            2 => !flagSet,
            _ => true,
        };
    }

    /// <summary>
    /// Collects all visible placed NPCs in the 256 × 256 map areas intersecting the camera viewport
    /// (<paramref name="cameraX"/>, <paramref name="cameraY"/>).
    /// </summary>
    public void CollectVisible(int cameraX, int cameraY, GameState state, List<PlacedNpc> destination)
    {
        destination.Clear();
        int minAx = Math.Clamp((cameraX - 32) >> 8, 0, AreasX - 1);
        int maxAx = Math.Clamp((cameraX + 288) >> 8, 0, AreasX - 1);
        int minAy = Math.Clamp((cameraY - 32) >> 8, 0, AreasY - 1);
        int maxAy = Math.Clamp((cameraY + 256) >> 8, 0, AreasY - 1);

        for (int ay = minAy; ay <= maxAy; ay++)
            for (int ax = minAx; ax <= maxAx; ax++)
                CollectArea(ax, ay, state, destination);
    }

    private void CollectArea(int ax, int ay, GameState state, List<PlacedNpc> destination)
    {
        var ptrBytes = _rom.From(MapSpriteTable + (ay * AreasX + ax) * 2);
        int offset = ptrBytes[0] | (ptrBytes[1] << 8);
        if (offset == 0) return;

        int addr = 0xCF0000 | offset;
        var header = _rom.From(addr);
        int count = header[0] | (header[1] << 8);
        if (count <= 0 || count > 64) return;

        for (int i = 0; i < count; i++)
        {
            var entry = _rom.From(addr + 2 + i * 4);
            int tptId = entry[0] | (entry[1] << 8);
            int localY = entry[2];
            int localX = entry[3];
            if (tptId < 0 || tptId >= TptCount) continue;
            var config = ReadConfig(tptId);
            if (!IsVisible(config, state)) continue;
            int worldX = ax * 256 + localX;
            int worldY = ay * 256 + localY;
            destination.Add(new PlacedNpc
            {
                TptId = tptId,
                HomeX = worldX,
                HomeY = worldY,
                X = worldX,
                Y = worldY,
                Direction = config.Direction,
                WanderTimer = (tptId * 17) & 63,
                Config = config,
            });
        }
    }
}
