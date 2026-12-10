// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Wol.Games.EarthBound.Installation;

namespace Wol.Games.EarthBound.World;

/// <summary>
/// Decodes EarthBound's retail teleport/warp coordinate table ($D5:F2FB, 4 bytes per entry: X and Y in 8-pixel tile
/// units) used by text/event control codes $1F $20, $1F $21, and $1F $71.
/// </summary>
public sealed class TeleportTable
{
    public const int TableBase = 0xD5F2FB;
    public const int EntryCount = 112;

    private readonly CartridgeRom _rom;

    public TeleportTable(CartridgeRom rom) => _rom = rom;

    public (int X, int Y) ReadDestination(int id)
    {
        if (id < 0 || id >= EntryCount) return (0, 0);
        var e = _rom.From(TableBase + id * 4);
        int tx = (e[0] | (e[1] << 8)) & 0x3FFF;
        int ty = (e[2] | (e[3] << 8)) & 0x3FFF;
        return (Math.Clamp(tx * 8, 0, OverworldMap.WorldWidth - 1), Math.Clamp(ty * 8, 0, OverworldMap.WorldHeight - 1));
    }
}
