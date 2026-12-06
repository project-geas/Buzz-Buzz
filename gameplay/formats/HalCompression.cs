// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;

namespace Wol.Games.EarthBound.Formats;

/// <summary>
/// The cartridge's compressed data, as the retail decompressor ($C4:1A9E) expands it. Each command byte names an
/// operation in its top three bits and a length in the rest (length − 1 in bits 0–4); when the top three bits are all
/// set, the operation is in bits 2–4 and a 10-bit length − 1 is bits 0–1 and the next byte. $FF ends the data.
/// Operations: 0 copies literal bytes; 1 repeats one byte; 2 repeats one little-endian word; 3 writes a byte that
/// counts up; 4, 5 and 6 copy output already written, from the big-endian offset that follows, forwards, with each
/// byte's bits reversed, or backwards; 7 (only reachable through the long form) copies forwards as 4 does.
/// </summary>
public static class HalCompression
{
    /// <summary>Expands the data at the start of <paramref name="source"/>. The output may run to 64 KiB, as a WRAM bank holds.</summary>
    public static byte[] Expand(ReadOnlySpan<byte> source)
    {
        var output = new byte[0x10000];
        int length = 0, at = 0;
        static byte Read(ReadOnlySpan<byte> data, ref int position) =>
            position < data.Length ? data[position++] : throw new InvalidDataException("Compressed data runs past the end of the ROM.");
        void Put(byte value)
        {
            if (length >= output.Length) throw new InvalidDataException("Compressed data expands past 64 KiB.");
            output[length++] = value;
        }
        byte Earlier(int offset) => offset >= 0 && offset < length ? output[offset] : throw new InvalidDataException("Compressed data copies from output not yet written.");

        while (true)
        {
            byte command = Read(source, ref at);
            if (command == 0xFF) break;
            int operation, count;
            if ((command & 0xE0) == 0xE0)
            {
                operation = (command >> 2) & 7;
                count = (((command & 3) << 8) | Read(source, ref at)) + 1;
            }
            else
            {
                operation = command >> 5;
                count = (command & 0x1F) + 1;
            }
            switch (operation)
            {
                case 0:
                    for (int i = 0; i < count; i++) Put(Read(source, ref at));
                    break;
                case 1:
                {
                    byte value = Read(source, ref at);
                    for (int i = 0; i < count; i++) Put(value);
                    break;
                }
                case 2:
                {
                    byte low = Read(source, ref at), high = Read(source, ref at);
                    for (int i = 0; i < count; i++) { Put(low); Put(high); }
                    break;
                }
                case 3:
                {
                    byte value = Read(source, ref at);
                    for (int i = 0; i < count; i++) Put(value++);
                    break;
                }
                default:
                {
                    int offset = (Read(source, ref at) << 8) | Read(source, ref at);
                    for (int i = 0; i < count; i++)
                    {
                        byte value = operation == 6 ? Earlier(offset - i) : Earlier(offset + i);
                        if (operation == 5)
                        {
                            int reversed = 0;
                            for (int bit = 0; bit < 8; bit++) reversed |= ((value >> bit) & 1) << (7 - bit);
                            value = (byte)reversed;
                        }
                        Put(value);
                    }
                    break;
                }
            }
        }
        return output[..length];
    }
}
