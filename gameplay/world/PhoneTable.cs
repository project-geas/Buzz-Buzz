// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Text;
using Wol.Games.EarthBound.Installation;
using Wol.Games.EarthBound.Text;

namespace Wol.Games.EarthBound.World;

/// <summary>
/// One contact in EarthBound's retail Phone Directory ($D5:7AAE, 31 bytes per entry: 25-byte name, 2-byte unlock flag,
/// 4-byte retail text script pointer).
/// </summary>
public readonly record struct PhoneContact(
    int Index,
    string Name,
    ushort EventFlag,
    int TextAddress);

/// <summary>
/// Reads EarthBound's retail Phone Directory (Dad, Mom, Escargo Express, Mach Pizza, Stoic Club, etc.) from $D5:7AAE.
/// </summary>
public sealed class PhoneTable
{
    public const int TableBase = 0xD57AAE;
    public const int Stride = 31;
    public const int Count = 6;

    private readonly CartridgeRom _rom;

    public PhoneTable(CartridgeRom rom) => _rom = rom;

    public PhoneContact Read(int index)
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
        int txt = TextScriptInterpreter.NormalizeAddress(e[27] | (e[28] << 8) | (e[29] << 16));
        return new PhoneContact(clamped, sb.ToString().TrimEnd(), flag, txt);
    }
}
