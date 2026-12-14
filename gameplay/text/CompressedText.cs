// SPDX-License-Identifier: AGPL-3.0-only
using System.Text;
using Wol.Games.EarthBound.Installation;

namespace Wol.Games.EarthBound.Text;

/// <summary>
/// EarthBound's three compressed text tables, the ones the scripts call $15, $16 and $17. Each is a 256-entry
/// table of pointers into the cartridge's own strings, the words the game splices into its text. This is the
/// one decoder for that format.
/// </summary>
public sealed class CompressedText
{
    /// <summary>The first table, the one the scripts call $15.</summary>
    public const int Table0 = 0xC8CDED;

    /// <summary>The second table, the one the scripts call $16.</summary>
    public const int Table1 = 0xC8D1ED;

    /// <summary>The third table, the one the scripts call $17.</summary>
    public const int Table2 = 0xC8D5ED;

    private readonly CartridgeRom _rom;

    public CompressedText(CartridgeRom rom) => _rom = rom;

    /// <summary>
    /// The string the table holds at the given index.
    ///
    /// The cartridge's strings are not plain text: each one is a run of bytes, and a byte of $50 or more
    /// is a character (the byte less $50), while a byte below $50 is an **index into the first table**
    /// that stands for a word. So table 0's entry $95 is <c>50 50 A4 98 95 50 00</c> — two spaces, then
    /// the words at $A4, $98 and $95, then a space — and it reads "  the ". The words may themselves
    /// hold further indices, so the table is read through itself.
    /// </summary>
    public string Decode(int tableIndex, byte index) => Decode(tableIndex, index, 0);

    /// <summary>The string at the given index, read through the first table's own words.</summary>
    private string Decode(int tableIndex, byte index, int depth)
    {
        int tableBase = tableIndex switch
        {
            0 => Table0,
            1 => Table1,
            _ => Table2,
        };
        var entry = _rom.From(tableBase + index * 4);
        int pointer = Normalize(entry[0] | (entry[1] << 8) | (entry[2] << 16));
        if (pointer == 0) return "";
        var span = _rom.From(pointer);
        var sb = new StringBuilder();
        for (int i = 0; i < span.Length && i < 256; i++)
        {
            byte b = span[i];
            if (b == 0) break;
            if (b >= 0x50) sb.Append((char)(b - 0x30));
            else if (depth < 8) sb.Append(Decode(0, b, depth + 1));
        }
        return sb.ToString();
    }

    /// <summary>Turns one of the cartridge's three-byte pointers into a CPU address.</summary>
    private static int Normalize(int address)
    {
        if (address == 0) return 0;
        int bank = (address >> 16) & 0xFF;
        if (bank < 0x40) bank |= 0xC0;
        return (bank << 16) | (address & 0xFFFF);
    }
}
