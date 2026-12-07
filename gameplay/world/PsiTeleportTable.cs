// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Text;
using Wol.Games.EarthBound.Installation;

namespace Wol.Games.EarthBound.World;

/// <summary>
/// One PSI Teleport destination decoded from EarthBound's retail table at $D5:789F (31 bytes per entry).
/// </summary>
public readonly record struct PsiTeleportDestination(
    int Index,
    string Name,
    ushort EventFlag,
    int X,
    int Y);

/// <summary>
/// Reads EarthBound's 16 retail PSI Teleport destinations (Onett, Twoson, Threed, Fourside, Winters, Summers, etc.)
/// directly from $D5:789F (31 bytes per entry: 25-byte name, 2-byte event flag, 2-byte X×8, 2-byte Y×8).
/// </summary>
public sealed class PsiTeleportTable
{
    public const int TableBase = 0xD5789F;
    public const int Stride = 31;
    public const int Count = 16;

    private readonly CartridgeRom _rom;

    public PsiTeleportTable(CartridgeRom rom) => _rom = rom;

    public PsiTeleportDestination Read(int index)
    {
        int clamped = Math.Clamp(index, 0, Count - 1);
        var e = _rom.From(TableBase + clamped * Stride);
        var sb = new StringBuilder(25);
        for (int i = 0; i < 25; i++)
        {
            byte b = e[i];
            if (b == 0) break;
            if (b >= 0x50) sb.Append((char)(b - 0x30));
        }
        ushort flag = (ushort)(e[25] | (e[26] << 8));
        int x = (e[27] | (e[28] << 8)) * 8;
        int y = (e[29] | (e[30] << 8)) * 8;
        return new PsiTeleportDestination(clamped, sb.ToString().TrimEnd(), flag,
            Math.Clamp(x, 0, OverworldMap.WorldWidth - 1),
            Math.Clamp(y, 0, OverworldMap.WorldHeight - 1));
    }
}
