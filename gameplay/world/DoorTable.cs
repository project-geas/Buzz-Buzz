// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Games.EarthBound.Installation;
using Wol.Games.EarthBound.State;
using Wol.Games.EarthBound.Text;

namespace Wol.Games.EarthBound.World;

/// <summary>
/// One placed overworld door/warp trigger decoded from $D0:0000 and its 11-byte destination record in bank $CF.
/// </summary>
public readonly record struct DoorEntry(
    int X,
    int Y,
    byte Type,
    int DestX,
    int DestY,
    byte DestDirection,
    ushort EventFlag,
    int TextAddress,
    byte Style);

/// <summary>
/// Decodes EarthBound's Door Placement Table ($D0:0000, 32 × 40 areas of 256 × 256 pixels) and Door Destination
/// Table ($CF:0000 + 16-bit offset, 11 bytes per destination).
/// </summary>
public sealed class DoorTable
{
    public const int DoorPlacementTable = 0xD00000;
    public const int DoorDestinationBank = 0xCF0000;
    public const int AreasX = 32, AreasY = 40;

    // Door types in byte 2 of the 5-byte placement entry.
    public const byte TypeSwitch = 0x00, TypeRope = 0x01, TypeDoor = 0x02, TypeEscalator = 0x03, TypeStairs = 0x04, TypeObject = 0x05;

    private readonly CartridgeRom _rom;

    public DoorTable(CartridgeRom rom) => _rom = rom;

    /// <summary>Lists all warp doors, stairs, escalators, and inspectable object triggers in area (<paramref name="ax"/>, <paramref name="ay"/>).</summary>
    public List<DoorEntry> DoorsInArea(int ax, int ay)
    {
        var result = new List<DoorEntry>();
        if (ax < 0 || ax >= AreasX || ay < 0 || ay >= AreasY) return result;

        var ptrBytes = _rom.From(DoorPlacementTable + (ay * AreasX + ax) * 4);
        int ptr = ptrBytes[0] | (ptrBytes[1] << 8) | (ptrBytes[2] << 16);
        if (ptr < 0xC00000) return result;

        var header = _rom.From(ptr);
        int count = header[0] | (header[1] << 8);
        if (count <= 0 || count > 64) return result;

        for (int i = 0; i < count; i++)
        {
            var e = _rom.From(ptr + 2 + i * 5);
            int localY = e[0];
            int localX = e[1];
            byte type = e[2];
            int destOffset = e[3] | (e[4] << 8);
            int worldX = ax * 256 + localX * 8;
            int worldY = ay * 256 + localY * 8;

            if (type == TypeDoor)
            {
                var d = _rom.From(DoorDestinationBank | destOffset);
                int textAddr = TextScriptInterpreter.NormalizeAddress(d[0] | (d[1] << 8) | (d[2] << 16));
                ushort flag = (ushort)(d[4] | (d[5] << 8));
                ushort rawY = (ushort)(d[6] | (d[7] << 8));
                ushort rawX = (ushort)(d[8] | (d[9] << 8));
                byte dirBits = (byte)((rawY >> 14) & 3);
                byte dir = (byte)(dirBits * 2); // 0=Up, 2=Right, 4=Down, 6=Left
                int destY = (rawY & 0x3FFF) * 8;
                int destX = (rawX & 0x3FFF) * 8;
                byte style = d[10];
                result.Add(new DoorEntry(worldX, worldY, type, destX, destY, dir, flag, textAddr, style));
            }
            else if (type == TypeSwitch)
            {
                var d = _rom.From(DoorDestinationBank | destOffset);
                int textAddr = TextScriptInterpreter.NormalizeAddress(d[0] | (d[1] << 8) | (d[2] << 16));
                ushort flag = (ushort)(d[4] | (d[5] << 8));
                if (textAddr != 0)
                    result.Add(new DoorEntry(worldX, worldY, type, 0, 0, 0, flag, textAddr, 0));
            }
            else if (type == TypeObject)
            {
                var d = _rom.From(DoorDestinationBank | destOffset);
                int textAddr = TextScriptInterpreter.NormalizeAddress(d[0] | (d[1] << 8) | (d[2] << 16));
                if (textAddr != 0)
                    result.Add(new DoorEntry(worldX, worldY, type, 0, 0, 0, 0, textAddr, 0));
            }
        }
        return result;
    }

    private static bool IsFlagSatisfied(ushort rawFlag, GameState state)
    {
        int flagId = rawFlag & 0x7FFF;
        if (flagId == 0) return true;
        bool invert = (rawFlag & 0x8000) != 0;
        return state.GetFlag(flagId) != invert;
    }

    /// <summary>
    /// Returns the warp door or walk-over switch triggered at world pixel (<paramref name="pixelX"/>,
    /// <paramref name="pixelY"/>) if any entry's trigger box contains the player and its event flag (including bit 15
    /// inversion) is satisfied. Checks adjacent 256×256 areas near area boundaries.
    /// </summary>
    public DoorEntry? FindTriggeredDoor(int pixelX, int pixelY, GameState state)
    {
        int minAx = Math.Clamp((pixelX - 16) >> 8, 0, AreasX - 1);
        int maxAx = Math.Clamp((pixelX + 16) >> 8, 0, AreasX - 1);
        int minAy = Math.Clamp((pixelY - 16) >> 8, 0, AreasY - 1);
        int maxAy = Math.Clamp((pixelY + 16) >> 8, 0, AreasY - 1);
        for (int ay = minAy; ay <= maxAy; ay++)
            for (int ax = minAx; ax <= maxAx; ax++)
                foreach (var door in DoorsInArea(ax, ay))
                {
                    if (door.Type is not (TypeDoor or TypeSwitch)) continue;
                    if (Math.Abs(pixelX - door.X) <= 8 && Math.Abs(pixelY - door.Y) <= 8)
                    {
                        if (!IsFlagSatisfied(door.EventFlag, state)) continue;
                        return door;
                    }
                }
        return null;
    }

    /// <summary>Finds an inspectable object/sign/present box trigger within 20 px of (<paramref name="pixelX"/>, <paramref name="pixelY"/>).</summary>
    public DoorEntry? FindNearbyObject(int pixelX, int pixelY)
    {
        int minAx = Math.Clamp((pixelX - 24) >> 8, 0, AreasX - 1);
        int maxAx = Math.Clamp((pixelX + 24) >> 8, 0, AreasX - 1);
        int minAy = Math.Clamp((pixelY - 24) >> 8, 0, AreasY - 1);
        int maxAy = Math.Clamp((pixelY + 24) >> 8, 0, AreasY - 1);
        for (int ay = minAy; ay <= maxAy; ay++)
            for (int ax = minAx; ax <= maxAx; ax++)
                foreach (var door in DoorsInArea(ax, ay))
                {
                    if (door.Type == TypeObject && Math.Abs(pixelX - door.X) <= 20 && Math.Abs(pixelY - door.Y) <= 20)
                        return door;
                }
        return null;
    }
}
