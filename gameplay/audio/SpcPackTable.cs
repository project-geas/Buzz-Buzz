// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Games.EarthBound.Installation;

namespace Wol.Games.EarthBound.Audio;

/// <summary>
/// One SPC700 RAM transfer block unpacked from an EarthBound music pack (2-byte size, 2-byte SPC destination address,
/// followed by <see cref="Size"/> payload bytes).
/// </summary>
public readonly record struct SpcBlock(ushort Destination, int Size, int RomAddress);

/// <summary>
/// Decodes EarthBound's retail SPC700 audio tables directly from the installed cartridge:
/// the 191-entry Song → Pack table ($C4:F70A, 3 pack IDs per track), the 169-entry SPC Pack pointer table
/// ($C4:F947, 3-byte big-endian bank/hi/lo pointers; Pack 1 = $E6:0000 SPC700 driver), SPC700 RAM block unpacking,
/// and SNES BRR 4-bit ADPCM sample decoding.
/// </summary>
public sealed class SpcPackTable
{
    public const int SongPackTable = 0xC4F70A;
    public const int SongCount = 191;

    public const int PackPointerTable = 0xC4F947;
    public const int PackCount = 169;
    public const int CommonPack = 0; // Common SFX & shared instruments
    public const int DriverPack = 1; // $E6:0000 SPCEngine

    private readonly CartridgeRom _rom;

    public SpcPackTable(CartridgeRom rom) => _rom = rom;

    /// <summary>Returns the three SPC pack indices for 1-based song ID <paramref name="songId"/> (255 = unused).</summary>
    public (byte Pack0, byte Pack1, byte Pack2) SongPacks(int songId)
    {
        if (songId <= 0 || songId > SongCount) return (255, 255, 255);
        var e = _rom.From(SongPackTable + (songId - 1) * 3);
        return (e[0], e[1], e[2]);
    }

    /// <summary>Returns the 24-bit ROM address of SPC pack <paramref name="packId"/> (0–168; stored as bank, lo, hi).</summary>
    public int PackAddress(int packId)
    {
        if (packId < 0 || packId >= PackCount) return 0;
        var e = _rom.From(PackPointerTable + packId * 3);
        return (e[0] << 16) | (e[2] << 8) | e[1];
    }

    /// <summary>Lists all SPC700 transfer blocks inside pack <paramref name="packId"/>.</summary>
    public List<SpcBlock> ReadPackBlocks(int packId)
    {
        var blocks = new List<SpcBlock>();
        int addr = PackAddress(packId);
        if (addr < 0xC00000) return blocks;

        for (int guard = 0; guard < 128; guard++)
        {
            if (addr < 0xC00000 || addr + 4 > 0xF00000) break;
            var hdr = _rom.From(addr);
            int size = hdr[0] | (hdr[1] << 8);
            ushort dest = (ushort)(hdr[2] | (hdr[3] << 8));
            if (size == 0 || addr + 4 + size > 0xF00000) break;
            blocks.Add(new SpcBlock(dest, size, addr + 4));
            addr += 4 + size;
        }
        return blocks;
    }

    /// <summary>
    /// Builds a 64 KiB SPC700 ARAM image for <paramref name="songId"/> by loading the retail SPC driver (Pack 1,
    /// $E6:0000) followed by the song's three packs from <see cref="SongPackTable"/>.
    /// </summary>
    public byte[] BuildSpcRam(int songId)
    {
        var ram = new byte[0x10000];
        ApplyPack(ram, DriverPack);
        ApplyPack(ram, CommonPack);
        var (p0, p1, p2) = SongPacks(songId);
        if (p0 != 255) ApplyPack(ram, p0);
        if (p1 != 255) ApplyPack(ram, p1);
        if (p2 != 255) ApplyPack(ram, p2);
        return ram;
    }

    private void ApplyPack(byte[] ram, int packId)
    {
        foreach (var blk in ReadPackBlocks(packId))
        {
            int len = Math.Min(blk.Size, ram.Length - blk.Destination);
            if (len > 0) _rom.From(blk.RomAddress)[..len].CopyTo(ram.AsSpan(blk.Destination, len));
        }
    }

    /// <summary>
    /// Decodes a SNES BRR (Bit Rate Reduction, 9 bytes -> 16 signed 16-bit PCM samples) stream until its End flag.
    /// </summary>
    public static short[] DecodeBrr(ReadOnlySpan<byte> brr)
    {
        var output = new List<short>();
        int prev1 = 0, prev2 = 0;
        for (int pos = 0; pos + 9 <= brr.Length; pos += 9)
        {
            byte header = brr[pos];
            int shift = header >> 4;
            int filter = (header >> 2) & 3;
            bool end = (header & 1) != 0;

            for (int i = 0; i < 8; i++)
            {
                byte packed = brr[pos + 1 + i];
                for (int nibbleIdx = 0; nibbleIdx < 2; nibbleIdx++)
                {
                    int n = nibbleIdx == 0 ? (packed >> 4) : (packed & 0x0F);
                    if (n >= 8) n -= 16;
                    int sample = shift <= 12 ? (n << shift) >> 1 : (n < 0 ? -0x800 : 0);

                    sample += filter switch
                    {
                        1 => prev1 + ((-prev1) >> 4),
                        2 => (prev1 << 1) + ((-((prev1 << 1) + prev1)) >> 5) - prev2 + (prev2 >> 4),
                        3 => (prev1 << 1) + ((-(prev1 * 13)) >> 6) - prev2 + ((prev2 * 3) >> 4),
                        _ => 0,
                    };

                    // S-DSP BRR clips to 16-bit signed, then wraps to 15-bit signed for predictor feedback.
                    sample = Math.Clamp(sample, -32768, 32767);
                    sample = (short)((sample << 1) & 0xFFFF) >> 1;
                    prev2 = prev1;
                    prev1 = sample;
                    output.Add((short)Math.Clamp(sample << 1, -32768, 32767));
                }
            }
            if (end) break;
        }
        return output.ToArray();
    }
}
