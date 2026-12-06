// SPDX-License-Identifier: AGPL-3.0-only

using System;

namespace Wol.Games.EarthBound.Title;

/// <summary>
/// The opening's "The War Against Giygas!" picture ($C0:F0D2 loads it): background 1 in mode 3, 8 bits per pixel,
/// characters at VRAM $0000 and a 32 × 32 tilemap at VRAM $7800, coloured by the whole of CGRAM. The game fades the
/// palette in from black and colour-adds a battle background (background 2) over it.
/// </summary>
public static class WarAgainstGiygasScreen
{
    public const int Characters = 0xE15B33, Tilemap = 0xE155D3, Palette = 0xE1A9B7, FlashPalette = 0xE1AA5D;

    /// <summary>The battle backgrounds' layer table and palette addresses (background 2 is one of them).</summary>
    public const int BattleBackgroundLayers = 0xCADCA1, BattleBackgroundPalettes = 0xCADAD9;

    /// <summary>The routines its script calls to flash the picture and restore it, and the script itself.</summary>
    public const int Flash = 0xC0F3B2, Unflash = 0xC0F3E8, FlashScript = 0x035C;

    /// <summary>
    /// ($C0:F0D2) Loads the picture: background 1's characters (48 KiB) and tilemap (2 KiB at VRAM $7800) through WRAM
    /// $7F:0000, its palette into the CGRAM buffer; mode 3 with background 1's tilemap at $7800 and characters at
    /// $0000, background 2's at $7C00 and $6000 ($C4:A377). The fade's target is the picture's palette with colours
    /// $20–$2F black; the buffer is black but for those; the fade runs 480 frames; background 1 is on the main screen
    /// (background 2, colour-added, on the sub screen).
    /// </summary>
    /// <remarks>Not yet ported from $C4:A377: background 2's characters and tilemap, its palette cycling, and the
    /// colour math that adds it (the sub screen is not drawn yet).</remarks>
    public static void Load(EarthBoundGame game)
    {
        var display = game.Display;
        var palette = display.Palette;
        for (int layer = 0; layer < 2; layer++) display.Sprites.Scroll[layer * 2] = display.Sprites.Scroll[layer * 2 + 1] = 0;
        game.Decompress(Characters, 0x7F0000);
        display.TransferToVram(0, 0x0000, game.Read(0x7F0000), 0xC000);
        game.Decompress(Tilemap, 0x7F0000);
        display.TransferToVram(0, 0x7800, game.Read(0x7F0000), 0x0800);
        game.Decompress(Palette, 0x7E0200);
        display.SetMode(3);
        display.SetBackground(0, 0, 0x7800, 0x0000);
        display.SetBackground(1, 0, 0x7C00, 0x6000);
        // ($C4:A377) Background 2's colours ($20–$2F): the palette of battle background layer 295 ($CA:DCA1 + 17 × 295
        // + 1 names it in $CA:DAD9's table of addresses).
        int paletteIndex = game.Rom.From(BattleBackgroundLayers + 0x1398)[0];
        var entry = game.Rom.From(BattleBackgroundPalettes + paletteIndex * 4);
        game.Copy(entry[0] | (entry[1] << 8) | (entry[2] << 16), 0x0240, 0x20);
        palette.Colours.AsSpan().CopyTo(palette.Target);
        palette.Target.Slice(0x20, 0x10).Clear();
        game.Fill(0x0200, 0, 0x40);
        game.Fill(0x0260, 0, 0x1A0);
        palette.BeginFade(0x1E0, 0xFFFF);
        display.MainScreen = 0x01;
        display.PaletteUpload = Video.Display.UploadAll;
    }
}
