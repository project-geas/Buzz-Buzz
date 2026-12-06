// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using Wol.Engine.SNES;

namespace Wol.Games.EarthBound.Installation;

/// <summary>
/// The installed cartridge as the CPU addresses it: banks $C0–$EF read once from the installation's bank files. The
/// game's code and tables point at their data with 24-bit addresses; this resolves them. Banks $40–$6F are the same
/// ROM seen through the slow mirror, so addresses there resolve to the same bytes.
/// </summary>
public sealed class CartridgeRom
{
    private readonly byte[] _rom;

    public CartridgeRom(RetailInstallation installation)
    {
        int size = SuperNintendoCartridge.BankSize(RetailCartridge.Catalog.Map), first = SuperNintendoCartridge.FirstBank(RetailCartridge.Catalog.Map);
        _rom = new byte[RetailCartridge.Catalog.Size];
        for (int bank = first, offset = 0; offset < _rom.Length; bank++, offset += size)
        {
            byte[] bytes = File.ReadAllBytes(installation.BankPath(bank));
            if (bytes.Length != size) throw new InvalidDataException($"The installation's ROM bank ${bank:X2} is damaged. Install again from your cartridge.");
            bytes.CopyTo(_rom, offset);
        }
    }

    /// <summary>The ROM from 24-bit CPU address <paramref name="address"/> to its end; reads run on across banks as the CPU's long addressing does.</summary>
    public ReadOnlySpan<byte> From(int address) => _rom.AsSpan(Offset(address));

    /// <summary>The ROM offset a 24-bit CPU address names.</summary>
    public static int Offset(int address)
    {
        int bank = (address >> 16) & 0xFF;
        if (bank is not ((>= 0xC0 and <= 0xEF) or (>= 0x40 and <= 0x6F)))
            throw new ArgumentOutOfRangeException(nameof(address), $"${address:X6} is not in EarthBound's ROM.");
        return address & 0x3FFFFF;
    }
}
