// SPDX-License-Identifier: AGPL-3.0-only
using System.Text;
using Wol.Games.EarthBound.Installation;

namespace Wol.Games.EarthBound.State;

/// <summary>
/// One entry from EarthBound's retail Item Configuration Table ($D5:5000, 39 bytes per entry).
/// </summary>
public readonly record struct ItemConfig(
    int Id,
    string Name,
    byte Type,
    ushort Price,
    sbyte Strength);

/// <summary>
/// Reads EarthBound's 254 retail item definitions directly from the installed cartridge ($D5:5000, stride 39 bytes).
/// </summary>
public sealed class ItemTable
{
    public const int TableBase = 0xD55000;
    public const int Stride = 39;
    public const int Count = 254;

    private readonly CartridgeRom _rom;

    public ItemTable(CartridgeRom rom) => _rom = rom;

    public ItemConfig Read(int itemId)
    {
        if (itemId <= 0 || itemId >= Count) return new ItemConfig(0, "(None)", 0xFF, 0, 0);
        var e = _rom.From(TableBase + itemId * Stride);
        var sb = new StringBuilder(25);
        for (int i = 0; i < 25; i++)
        {
            byte b = e[i];
            if (b == 0) break;
            if (b >= 0x50) sb.Append((char)(b - 0x30));
        }
        byte type = e[25];
        ushort price = (ushort)(e[26] | (e[27] << 8));
        sbyte strength = (sbyte)e[31];
        return new ItemConfig(itemId, sb.ToString().TrimEnd(), type, price, strength);
    }
}
