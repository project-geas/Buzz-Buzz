// SPDX-License-Identifier: AGPL-3.0-only
using Wol.Engine.Imaging;
using Wol.Engine.SNES;
using Wol.Games.EarthBound.Formats;
using Wol.Games.EarthBound.Installation;

namespace Wol.Games.EarthBound.Title;

/// <summary>
/// The opening's "The War Against Giygas!" picture ($C0:F0D2 loads it): background 1 in mode 3, 8 bits per pixel,
/// characters at VRAM $0000 and a 32 × 32 tilemap at VRAM $7800, coloured by the whole of CGRAM. The game fades the
/// palette in from black and colour-adds a battle background (background 2) over it.
/// </summary>
public sealed class WarAgainstGiygasScreen
{
    public const int Characters = 0xE15B33, Tilemap = 0xE155D3, Palette = 0xE1A9B7, FlashPalette = 0xE1AA5D;

    private readonly byte[] _characters, _tilemap;

    public WarAgainstGiygasScreen(CartridgeRom rom)
    {
        _characters = HalCompression.Expand(rom.From(Characters));
        _tilemap = HalCompression.Expand(rom.From(Tilemap));
    }

    /// <summary>The visible screen with <paramref name="cgram"/>: background 1 over the backdrop (colour 0).</summary>
    public RasterImage Screen(byte[] cgram) =>
        SnesBackground.Screen(SnesBackground.Render(_characters, 8, _tilemap, 32, 32, cgram), SnesColor.ToRgba32(SnesColor.Word(cgram, 0)));
}
