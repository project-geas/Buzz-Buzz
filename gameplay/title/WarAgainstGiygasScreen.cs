// SPDX-License-Identifier: AGPL-3.0-only

using System;
using Wol.Games.EarthBound.Formats;

namespace Wol.Games.EarthBound.Title;

/// <summary>
/// The opening's "The War Against Giygas!" picture ($C0:F0D2 loads it): background 1 in mode 3, 8 bits per pixel,
/// characters at VRAM $0000 and a 32 × 32 tilemap at VRAM $7800, coloured by the whole of CGRAM. The game fades the
/// palette in from black and colour-adds battle background layer 295 (background 2, VRAM $6000 / $7C00, CGRAM
/// $20–$2F) over it with retail palette cycling and interlaced HDMA wave distortion ($C4:A377).
/// </summary>
public static class WarAgainstGiygasScreen
{
    public const int Characters = 0xE15B33, Tilemap = 0xE155D3, Palette = 0xE1A9B7, FlashPalette = 0xE1AA5D;

    /// <summary>The battle backgrounds' layer, graphics, arrangement, palette and distortion tables in bank $CA.</summary>
    public const int BattleBackgroundGraphics = 0xCAD7A1, BattleBackgroundArrangements = 0xCAD93D;
    public const int BattleBackgroundPalettes = 0xCADAD9, BattleBackgroundLayers = 0xCADCA1;
    public const int BattleBackgroundDistortions = 0xCAF708;
    public const int Background2LayerId = 295;

    /// <summary>The routines its script calls to flash the picture and restore it, and the script itself.</summary>
    public const int Flash = 0xC0F3B2, Unflash = 0xC0F3E8, FlashScript = 0x035C;

    /// <summary>
    /// ($C0:F0D2 + $C4:A377) Loads the picture: background 1's characters (48 KiB) and tilemap (2 KiB at VRAM $7800),
    /// background 2's battle background layer 295 characters (VRAM $6000) and tilemap (VRAM $7C00), and both palettes.
    /// Sets Mode 3 with BG1 on main screen and BG2 colour-added from sub-screen.
    /// </summary>
    public static Background2State Load(EarthBoundGame game)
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

        // ($C4:A377) Load battle background layer 295 ($CA:DCA1 + 17 × 295): tiles, tilemap, palette ($20–$2F),
        // palette cycle parameters, and HDMA distortion entry ($CA:F708).
        var cfg = game.Rom.From(BattleBackgroundLayers + Background2LayerId * 17);
        int gfxIndex = cfg[0];
        int paletteIndex = cfg[1];
        byte cycleType = cfg[3];
        byte cycleStart = cfg[4];
        byte cycleEnd = cfg[5];
        byte cycleSpeed = cfg[8];
        byte distId = cfg[13];

        int gfxPtr = ReadPointer24(game, BattleBackgroundGraphics + gfxIndex * 4);
        int arrPtr = ReadPointer24(game, BattleBackgroundArrangements + gfxIndex * 4);
        int palPtr = ReadPointer24(game, BattleBackgroundPalettes + paletteIndex * 4);

        var bg2Tiles = HalCompression.Expand(game.Rom.From(gfxPtr));
        int bg2TileBytes = Math.Min(bg2Tiles.Length, 0x3000); // VRAM $6000..$77FF
        display.TransferToVram(0, 0x6000, bg2Tiles, bg2TileBytes);

        var rawArr = HalCompression.Expand(game.Rom.From(arrPtr));
        var bg2Map = new byte[0x800];
        int entries = Math.Min(rawArr.Length / 2, 0x400);
        for (int i = 0; i < entries; i++)
        {
            ushort tile = (ushort)(rawArr[i * 2] | (rawArr[i * 2 + 1] << 8));
            tile = (ushort)((tile & 0xE3FF) | (2 << 10)); // sub-palette 2 -> CGRAM $20–$2F
            bg2Map[i * 2] = (byte)tile;
            bg2Map[i * 2 + 1] = (byte)(tile >> 8);
        }
        display.TransferToVram(0, 0x7C00, bg2Map, bg2Map.Length);

        game.Copy(palPtr, 0x0240, 0x20);
        palette.Colours.AsSpan().CopyTo(palette.Target);
        palette.Target.Slice(0x20, 0x10).Clear();
        game.Fill(0x0200, 0, 0x40);
        game.Fill(0x0260, 0, 0x1A0);
        palette.BeginFade(0x1E0, 0xFFFF);
        display.MainScreen = 0x01;
        display.SubScreen = 0x02;
        display.ColourMathAddSub = 0x01; // Add sub-screen BG2 onto main-screen BG1
        display.PaletteUpload = Video.Display.UploadAll;

        var dist = game.Rom.From(BattleBackgroundDistortions + distId * 17);
        byte distType = dist[2];
        ushort rawFreq = (ushort)(dist[3] | (dist[4] << 8));
        ushort rawAmp = (ushort)(dist[5] | (dist[6] << 8));
        sbyte rawSpeed = (sbyte)dist[7];
        var state = new Background2State(cycleType, cycleStart, cycleEnd, cycleSpeed, distType, rawFreq, rawAmp, rawSpeed);
        state.BindHdma(display);
        return state;
    }

    private static int ReadPointer24(EarthBoundGame game, int address)
    {
        var p = game.Rom.From(address);
        return p[0] | (p[1] << 8) | (p[2] << 16);
    }

    /// <summary>Per-frame palette cycling and HDMA wave distortion state for BG2 layer 295.</summary>
    public sealed class Background2State
    {
        private readonly byte _cycleType, _cycleStart, _cycleEnd, _cycleSpeed;
        private readonly byte _distType;
        private readonly double _freq, _amp, _speed;
        private int _cycleTimer, _tick;

        public Background2State(byte cycleType, byte cycleStart, byte cycleEnd, byte cycleSpeed,
            byte distType, ushort rawFreq, ushort rawAmp, sbyte rawSpeed)
        {
            _cycleType = cycleType;
            _cycleStart = cycleStart;
            _cycleEnd = cycleEnd;
            _cycleSpeed = cycleSpeed;
            _distType = distType;
            _freq = rawFreq == 0 ? 0.04 : rawFreq / 65536.0 * Math.PI * 2.0;
            _amp = rawAmp == 0 ? 0.0 : Math.Clamp(rawAmp / 256.0, 1.0, 24.0);
            _speed = rawSpeed == 0 ? 0.06 : rawSpeed / 64.0;
        }

        public void BindHdma(Video.Display display)
        {
            if (_distType == 0 || _amp <= 0.0) { display.SubScreenHdmaX = null; return; }
            display.SubScreenHdmaX = y =>
            {
                double phase = _tick * _speed + y * _freq;
                double wave = Math.Sin(phase) * _amp;
                if (_distType == 2 && (y & 1) != 0) wave = -wave; // Interlaced horizontal wave
                return (int)Math.Round(wave);
            };
        }

        public void Step(Video.Display display)
        {
            _tick++;
            if (_cycleType == 0 || _cycleSpeed == 0 || _cycleEnd <= _cycleStart || _cycleEnd >= 16) return;
            if (++_cycleTimer < _cycleSpeed) return;
            _cycleTimer = 0;
            var colours = display.Palette.Colours;
            int baseIdx = 0x20;
            ushort last = colours[baseIdx + _cycleEnd];
            for (int i = _cycleEnd; i > _cycleStart; i--)
                colours[baseIdx + i] = colours[baseIdx + i - 1];
            colours[baseIdx + _cycleStart] = last;
            display.PaletteUpload = Video.Display.UploadAll;
        }

        public static void Clear(Video.Display display)
        {
            display.SubScreen = 0;
            display.ColourMathAddSub = 0;
            display.SubScreenHdmaX = null;
        }
    }
}
