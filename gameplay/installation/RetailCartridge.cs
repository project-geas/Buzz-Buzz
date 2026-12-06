// SPDX-License-Identifier: AGPL-3.0-only
using Wol.Engine.SNES;

namespace Wol.Games.EarthBound.Installation;

/// <summary>
/// EarthBound's retail US cartridge: the identity the shared engine's <see cref="SuperNintendoCartridge"/> verifies,
/// so only a genuine, unmodified cartridge can be installed. 24 Mbit HiROM, banks $C0–$EF.
/// </summary>
public static class RetailCartridge
{
    public static readonly SuperNintendoCartridge.Catalog Catalog = new(
        "EarthBound (US)",
        "EARTH BOUND",
        SuperNintendoCartridge.Mapping.HiRom,
        3 * 1024 * 1024,
        "a8fe2226728002786d68c27ddddf0b90a894db52e4dfe268fdf72a68cae5f02e");
}
