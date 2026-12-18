// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Wol.Games.EarthBound.Installation;

namespace Wol.Games.EarthBound.Text;

/// <summary>
/// The game's fonts: the table at $C3:F054, five entries of a width table, a graphics table and three flags. The
/// main font (the first) writes the game's text: one bit a pixel, eight pixels wide, thirty-two bytes a character,
/// the ink in the rows three to ten of a cell sixteen rows high, and a width the character takes in the text.
/// </summary>
public sealed class GameFont
{
    /// <summary>The font table.</summary>
    public const int Table = 0xC3F054;

    /// <summary>The main font, the one the text is written with.</summary>
    public const int Main = 0;

    /// <summary>The Mr. Saturn font ($C3:F054 entry 1).</summary>
    public const int MrSaturn = 1;

    /// <summary>The battle/small font ($C3:F054 entry 2).</summary>
    public const int Battle = 2;

    /// <summary>The tiny font of four-pixel wide digits the retail cash window writes its cents with ($E1:11F9A).</summary>
    public const int Tiny = 3;

    /// <summary>The large serif intro font used for "The year is 199X" and opening cards ($E1:22FA).</summary>
    public const int Intro = 4;

    /// <summary>The characters a font holds, from the space to the tilde.</summary>
    public const int Characters = 96;

    private readonly byte[] _widths;
    private readonly byte[] _graphics;
    private readonly int _stride;

    /// <summary>The height of a character cell, in pixels.</summary>
    public int Height { get; }

    /// <param name="rom">The cartridge the font is read from.</param>
    /// <param name="index">The entry of the font table.</param>
    public GameFont(CartridgeRom rom, int index)
    {
        ReadOnlySpan<byte> entry = rom.From(Table + index * 12);
        int widths = entry[0] | (entry[1] << 8) | (entry[2] << 16);
        int graphics = entry[4] | (entry[5] << 8) | (entry[6] << 16);
        _stride = entry[8] | (entry[9] << 8);
        Height = entry[10] | (entry[11] << 8);
        _widths = rom.From(widths)[..Characters].ToArray();
        _graphics = rom.From(graphics)[..(Characters * _stride)].ToArray();
    }

    /// <summary>The width a character takes in the text.</summary>
    public int Width(char character)
    {
        int idx = character - ' ';
        return (uint)idx < (uint)_widths.Length ? _widths[idx] : 0;
    }

    /// <summary>How far the text moves on after a character.</summary>
    public int Advance(char character) => Width(character) + 1;

    /// <summary>Whether the pixel at (column, row) of a character's cell is ink (supports 8px and 16px wide fonts).</summary>
    public bool Ink(char character, int column, int row)
    {
        int idx = character - ' ';
        if ((uint)idx >= Characters || column < 0 || column >= 16 || row < 0 || row >= Height) return false;
        int offset = idx * _stride + row + (column >= 8 ? Height : 0);
        return offset < _graphics.Length && (_graphics[offset] & (0x80 >> (column & 7))) == 0;
    }

    /// <summary>
    /// The colour index of the pixel at (column, row) of a character's cell, for the **two bits a pixel**
    /// fonts: the low plane is the low bit of the colour and the high plane the high bit.
    ///
    /// The retail's intro font ($E1:22FA) is two bits a pixel, and the cartridge's caption cards are drawn
    /// with it: the ink is colour 3 and the gaps inside the strokes are colour 2, in a diagonal dither.
    /// </summary>
    /// <returns>The colour index, or -1 where there is no pixel (outside the cell).</returns>
    public int Colour2Bit(char character, int column, int row)
    {
        int idx = character - ' ';
        if ((uint)idx >= Characters || column < 0 || column >= 16 || row < 0 || row >= Height) return -1;
        // The cell is eight rows of sixteen pixels: two bytes a row for the low plane and two for the high.
        int byteOffset = idx * _stride + row * 2 + column / 8;
        if (byteOffset + 16 >= _graphics.Length) return -1;
        int bit = 0x80 >> (column & 7);
        int low = (_graphics[byteOffset] & bit) != 0 ? 1 : 0;
        int high = (_graphics[byteOffset + 16] & bit) != 0 ? 1 : 0;
        return low | (high << 1);
    }
}
