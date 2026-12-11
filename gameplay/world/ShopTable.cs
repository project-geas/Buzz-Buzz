// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Games.EarthBound.Installation;

namespace Wol.Games.EarthBound.World;

/// <summary>
/// Reads EarthBound's retail Shop Table ($D5:76B2, 7 item ID bytes per shop; e.g., Shop 1 = Onett Drugstore,
/// Shop 4 = Onett Burger Shop).
/// </summary>
public sealed class ShopTable
{
    public const int TableBase = 0xD576B2;
    public const int Stride = 7;
    public const int Count = 70;

    private readonly CartridgeRom _rom;

    public ShopTable(CartridgeRom rom) => _rom = rom;

    /// <summary>Returns the non-zero item IDs sold by shop <paramref name="shopId"/>.</summary>
    public byte[] ReadItems(int shopId)
    {
        if (shopId < 0 || shopId >= Count) return Array.Empty<byte>();
        var e = _rom.From(TableBase + shopId * Stride);
        var list = new List<byte>(Stride);
        for (int i = 0; i < Stride; i++)
            if (e[i] != 0) list.Add(e[i]);
        return list.ToArray();
    }
}
