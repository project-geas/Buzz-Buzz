// SPDX-License-Identifier: AGPL-3.0-only
using Wol.Engine.Imaging;
using Wol.Engine.SNES;
using Wol.Games.EarthBound.Formats;
using Wol.Games.EarthBound.Installation;

namespace Wol.Games.EarthBound.Title;

/// <summary>
/// One of the three logos the game shows on start-up ($C0:EE68 loads them, $C0:F009 plays them): Nintendo, APE and
/// HAL Laboratory. Each is one background (BG3 in mode 1: 2 bits per pixel, characters at VRAM $0000, a 32 × 32
/// tilemap at VRAM $4000, nothing scrolled), its compressed characters, tilemap and CGRAM all on the cartridge.
/// </summary>
public sealed class LogoScreen
{
    /// <summary>Where each logo's characters, tilemap and palette are, as the loader's operands give them.</summary>
    public sealed record Source(string Name, int Characters, int Tilemap, int Palette, int HoldFrames, bool Skippable);

    /// <summary>
    /// In order. The Nintendo logo holds 180 frames and cannot be skipped on first power-on; APE's and HAL's hold 120
    /// frames and a button press ends the whole sequence ($C0:EFE1 watches the pad while it waits).
    /// </summary>
    public static readonly Source[] All =
    {
        new("Nintendo", 0xE1549E, 0xE15455, 0xE1558F, 180, false),
        new("APE", 0xE14F2A, 0xE14EC1, 0xE15130, 120, true),
        new("HAL Laboratory", 0xE151E8, 0xE15174, 0xE153B8, 120, true),
    };

    /// <summary>Brightness steps of 1 every 2 frames, in and out ($C0:87CE and $C0:8814 called with 1 and 2).</summary>
    public const int FadeStep = 1, FadeFrames = 2;

    /// <summary>A press during APE's or HAL's hold fades out faster: steps of 2 every frame.</summary>
    public const int SkipFadeStep = 2, SkipFadeFrames = 1;

    /// <summary>The visible screen: the backdrop (CGRAM colour 0) under the background, 256 × 224.</summary>
    public RasterImage Screen { get; }

    public LogoScreen(CartridgeRom rom, Source source)
    {
        byte[] characters = HalCompression.Expand(rom.From(source.Characters));
        byte[] tilemap = HalCompression.Expand(rom.From(source.Tilemap));
        byte[] palette = HalCompression.Expand(rom.From(source.Palette));
        var layer = SnesBackground.Render(characters, 2, tilemap, 32, 32, palette);
        Screen = SnesBackground.Screen(layer, SnesColor.ToRgba32(SnesColor.Word(palette, 0)));
    }
}
