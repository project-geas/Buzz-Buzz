// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Wol.Engine.SNES;
using Wol.Games.EarthBound.Formats;
using Wol.Games.EarthBound.Installation;
using Wol.Games.EarthBound.Video;

namespace Wol.Games.EarthBound.Battle;

/// <summary>
/// Decodes and animates EarthBound's retail battle backgrounds from bank $CA ($CA:D7A1 graphics, $CA:D93D
/// arrangements, $CA:DAD9 palettes, $CA:DCA1 17-byte layer configs), uploading them into BG2 VRAM ($0000/$5800)
/// and stepping retail palette cycling and gentle scrolling each 60 Hz frame.
/// </summary>
public sealed class BattleBackgrounds
{
    public const int GraphicsTable = 0xCAD7A1;
    public const int ArrangementTable = 0xCAD93D;
    public const int PaletteTable = 0xCADAD9;
    public const int LayerConfigTable = 0xCADCA1;
    public const int LayerConfigStride = 17;
    public const int LayerCount = 327;
    public const int DistortionTable = 0xCAF708;
    public const int DistortionStride = 17;

    public const int BgTilesVram = 0x0000;
    public const int BgTilemapVram = 0x3800;
    public const int BgPaletteCgramOffset = 0x40; // BG sub-palette 2

    private readonly CartridgeRom _rom;
    private int _loadedLayer = -1;
    private int _loadedLayer2 = -1;
    private byte _letterboxStyle;
    private byte _cycleType;
    private byte _cycleStart;
    private byte _cycleEnd;
    private byte _cycleStartB;
    private byte _cycleEndB;
    private byte _cycleSpeed;
    private int _cycleTimer;
    private bool _cycleReverse;
    private int _scrollTick;
    private byte _distType;
    private double _distFreq;
    private double _distAmp;
    private double _distSpeed;
    private readonly ushort[] _palette = new ushort[16];

    // Optional second retail battle background layer (blended at 50% SNES half-color-math translucency).
    private byte[]? _layer2Indices; // 256x256 palette indices (0..15)
    private readonly ushort[] _palette2 = new ushort[16];
    private byte _cycleType2, _cycleStart2, _cycleEnd2, _cycleSpeed2;
    private int _cycleTimer2;
    private byte _distType2;
    private double _distFreq2, _distAmp2, _distSpeed2;

    public int LoadedLayer => _loadedLayer;
    public int LoadedLayer2 => _loadedLayer2;
    public byte DistortionType => _distType;

    public BattleBackgrounds(CartridgeRom rom) => _rom = rom;

    /// <summary>
    /// Loads battle background layer <paramref name="layerId"/> (0–326) into BG2 VRAM/CGRAM and optionally decodes
    /// a second layer <paramref name="layer2Id"/> for SNES 50% half-color-math dual-layer blending.
    /// </summary>
    public bool Load(Display display, int layerId, int layer2Id = 0, byte letterboxStyle = 0)
    {
        _letterboxStyle = letterboxStyle;
        int clamped = Math.Clamp(layerId, 0, LayerCount - 1);
        var cfg = _rom.From(LayerConfigTable + clamped * LayerConfigStride);
        int gfxIndex = cfg[0];
        int palIndex = cfg[1];
        int bpp = cfg[2]; // 2 or 4
        _cycleType = cfg[3];
        _cycleStart = cfg[4];
        _cycleEnd = cfg[5];
        _cycleStartB = cfg[6];
        _cycleEndB = cfg[7];
        _cycleSpeed = cfg[8];
        _cycleTimer = 0;
        _cycleReverse = false;
        _scrollTick = 0;

        byte distId = cfg[13];
        var dist = _rom.From(DistortionTable + distId * DistortionStride);
        _distType = dist[2];
        ushort rawFreq = (ushort)(dist[3] | (dist[4] << 8));
        ushort rawAmp = (ushort)(dist[5] | (dist[6] << 8));
        sbyte rawSpeed = (sbyte)dist[7];
        _distFreq = rawFreq == 0 ? 0.06 : Math.Clamp(rawFreq / 65536.0 * Math.PI * 2.0, 0.02, 0.5);
        _distAmp = rawAmp == 0 ? 0.0 : Math.Clamp(rawAmp / 256.0, 1.0, 24.0);
        _distSpeed = rawSpeed == 0 ? 0.08 : Math.Clamp(Math.Abs(rawSpeed) / 64.0, 0.02, 0.4);

        int gfxPtr = ReadPointer24(GraphicsTable + gfxIndex * 4);
        int arrPtr = ReadPointer24(ArrangementTable + gfxIndex * 4);
        int palPtr = ReadPointer24(PaletteTable + palIndex * 4);
        if (gfxPtr < 0xC00000 || arrPtr < 0xC00000 || palPtr < 0xC00000) return false;

        var rawTiles = HalCompression.Expand(_rom.From(gfxPtr));
        var tiles4bpp = bpp == 2 ? Expand2bppTo4bpp(rawTiles) : rawTiles;
        int tileBytes = Math.Min(tiles4bpp.Length, 0x7000); // $0000..$37FF, strictly below BG2 tilemap at $3800
        display.Video.WriteVram(BgTilesVram, 0x80, 0x01, false, tiles4bpp, tileBytes);

        var rawMap = HalCompression.Expand(_rom.From(arrPtr));
        var map = new byte[0x800];
        int mapEntries = Math.Min(rawMap.Length / 2, 0x400);
        for (int i = 0; i < mapEntries; i++)
        {
            ushort word = (ushort)(rawMap[i * 2] | (rawMap[i * 2 + 1] << 8));
            // Remap to sub-palette 2 (bits 10–12 = 2) and clear priority bit 13 so enemy OBJ sprites draw on top.
            word = (ushort)((word & ~0x3C00) | (2 << 10));
            map[i * 2] = (byte)word;
            map[i * 2 + 1] = (byte)(word >> 8);
        }
        // Upload to both halves of the 64×32 BG2 tilemap ($5400 and $5800) so horizontal scrolling wraps cleanly.
        display.Video.WriteVram(BgTilemapVram, 0x80, 0x01, false, map, map.Length);
        display.Video.WriteVram(BgTilemapVram + 0x400, 0x80, 0x01, false, map, map.Length);

        var palBytes = _rom.From(palPtr)[..32];
        for (int i = 0; i < 16; i++)
            _palette[i] = (ushort)(palBytes[i * 2] | (palBytes[i * 2 + 1] << 8));
        UploadPalette(display);

        _loadedLayer = clamped;
        LoadLayer2(layer2Id);
        return true;
    }

    private void LoadLayer2(int layer2Id)
    {
        _loadedLayer2 = -1;
        _layer2Indices = null;
        if (layer2Id <= 0 || layer2Id >= LayerCount) return;

        var cfg = _rom.From(LayerConfigTable + layer2Id * LayerConfigStride);
        int gfxIndex = cfg[0];
        int palIndex = cfg[1];
        int bpp = cfg[2];
        _cycleType2 = cfg[3];
        _cycleStart2 = cfg[4];
        _cycleEnd2 = cfg[5];
        _cycleSpeed2 = cfg[8];
        _cycleTimer2 = 0;

        var dist = _rom.From(DistortionTable + cfg[13] * DistortionStride);
        _distType2 = dist[2];
        ushort rawFreq = (ushort)(dist[3] | (dist[4] << 8));
        ushort rawAmp = (ushort)(dist[5] | (dist[6] << 8));
        sbyte rawSpeed = (sbyte)dist[7];
        _distFreq2 = rawFreq == 0 ? 0.06 : Math.Clamp(rawFreq / 65536.0 * Math.PI * 2.0, 0.02, 0.5);
        _distAmp2 = rawAmp == 0 ? 0.0 : Math.Clamp(rawAmp / 256.0, 1.0, 24.0);
        _distSpeed2 = rawSpeed == 0 ? 0.08 : Math.Clamp(Math.Abs(rawSpeed) / 64.0, 0.02, 0.4);

        int gfxPtr = ReadPointer24(GraphicsTable + gfxIndex * 4);
        int arrPtr = ReadPointer24(ArrangementTable + gfxIndex * 4);
        int palPtr = ReadPointer24(PaletteTable + palIndex * 4);
        if (gfxPtr < 0xC00000 || arrPtr < 0xC00000 || palPtr < 0xC00000) return;

        var rawTiles = HalCompression.Expand(_rom.From(gfxPtr));
        var tiles4bpp = bpp == 2 ? Expand2bppTo4bpp(rawTiles) : rawTiles;
        var rawMap = HalCompression.Expand(_rom.From(arrPtr));
        var palBytes = _rom.From(palPtr)[..32];
        for (int i = 0; i < 16; i++)
            _palette2[i] = (ushort)(palBytes[i * 2] | (palBytes[i * 2 + 1] << 8));

        // Rasterize the 32×32 tilemap into a 256×256 palette-index surface for fast per-frame 50% blending.
        var indices = new byte[256 * 256];
        int tileCount = tiles4bpp.Length / 32;
        int mapEntries = Math.Min(rawMap.Length / 2, 0x400);
        for (int i = 0; i < mapEntries; i++)
        {
            ushort word = (ushort)(rawMap[i * 2] | (rawMap[i * 2 + 1] << 8));
            int tileIdx = word & 0x3FF;
            if (tileIdx >= tileCount) continue;
            bool flipX = (word & 0x4000) != 0;
            bool flipY = (word & 0x8000) != 0;
            int tx = (i & 31) * 8;
            int ty = (i >> 5) * 8;
            int tileBase = tileIdx * 32;
            for (int row = 0; row < 8; row++)
            {
                int srcRow = flipY ? 7 - row : row;
                byte p0 = tiles4bpp[tileBase + srcRow * 2];
                byte p1 = tiles4bpp[tileBase + srcRow * 2 + 1];
                byte p2 = tiles4bpp[tileBase + 16 + srcRow * 2];
                byte p3 = tiles4bpp[tileBase + 16 + srcRow * 2 + 1];
                int dstRow = (ty + row) * 256 + tx;
                for (int col = 0; col < 8; col++)
                {
                    int bit = flipX ? col : 7 - col;
                    int px = ((p0 >> bit) & 1)
                           | (((p1 >> bit) & 1) << 1)
                           | (((p2 >> bit) & 1) << 2)
                           | (((p3 >> bit) & 1) << 3);
                    indices[dstRow + col] = (byte)px;
                }
            }
        }
        _layer2Indices = indices;
        _loadedLayer2 = layer2Id;
    }

    /// <summary>Advances the battle background's palette cycle and scroll animation by one 60 Hz frame.</summary>
    public void StepFrame(Display display)
    {
        if (_loadedLayer < 0) return;

        _scrollTick++;
        // The retail's battle background stands still: in the recording the background of a battle is the
        // same picture in the next frame, and only the palette cycle and the wave distortion move. BG2's
        // scroll registers therefore stay at zero.
        display.Video.HorizontalScroll[1] = 0;
        display.Video.VerticalScroll[1] = 0;
        display.Sprites.Scroll[2] = 0;
        display.Sprites.Scroll[3] = 0;

        if (_cycleType != 0 && _cycleSpeed > 0 && _cycleEnd > _cycleStart && _cycleEnd < 16)
        {
            if (++_cycleTimer >= _cycleSpeed)
            {
                _cycleTimer = 0;
                if (_cycleType == 3 && _cycleReverse)
                    RotateBackward(_palette, _cycleStart, _cycleEnd);
                else
                    RotateForward(_palette, _cycleStart, _cycleEnd);

                if (_cycleType == 2 && _cycleEndB > _cycleStartB && _cycleEndB < 16)
                    RotateForward(_palette, _cycleStartB, _cycleEndB);

                if (_cycleType == 3 && (_scrollTick / Math.Max(1, (int)_cycleSpeed)) % Math.Max(1, _cycleEnd - _cycleStart) == 0)
                    _cycleReverse = !_cycleReverse;

                UploadPalette(display);
            }
        }
        if (_loadedLayer2 > 0 && _cycleType2 != 0 && _cycleSpeed2 > 0 && _cycleEnd2 > _cycleStart2 && _cycleEnd2 < 16)
        {
            if (++_cycleTimer2 >= _cycleSpeed2)
            {
                _cycleTimer2 = 0;
                ushort last = _palette2[_cycleEnd2];
                for (int i = _cycleEnd2; i > _cycleStart2; i--)
                    _palette2[i] = _palette2[i - 1];
                _palette2[_cycleStart2] = last;
            }
        }
    }

    private static void RotateForward(ushort[] pal, int start, int end)
    {
        ushort last = pal[end];
        for (int i = end; i > start; i--) pal[i] = pal[i - 1];
        pal[start] = last;
    }

    private static void RotateBackward(ushort[] pal, int start, int end)
    {
        ushort first = pal[start];
        for (int i = start; i < end; i++) pal[i] = pal[i + 1];
        pal[end] = first;
    }

    /// <summary>Computes the retail HDMA horizontal pixel offset for scanline <paramref name="y"/> at the current tick.</summary>
    public int ScanlineOffsetX(int y)
    {
        if (_distType is 0 or 3 || _distAmp <= 0.0) return 0;
        double wave = Math.Sin(y * _distFreq + _scrollTick * _distSpeed) * _distAmp;
        if (_distType == 2 && (y & 1) != 0) wave = -wave; // interlaced horizontal oscillation
        return (int)Math.Round(wave);
    }

    /// <summary>Computes the retail HDMA vertical pixel offset for scanline <paramref name="y"/> (type 3 vertical distortion).</summary>
    public int ScanlineOffsetY(int y)
    {
        if (_distType != 3 || _distAmp <= 0.0) return 0;
        return (int)Math.Round(Math.Sin(y * _distFreq + _scrollTick * _distSpeed) * _distAmp);
    }

    /// <summary>
    /// Renders a battle frame with true SNES HDMA layer separation: BG2 (battle background) is rendered and
    /// scanline-distorted across all 224 lines first, then BG1 (HUD/windows) and OBJ (enemy sprites) are composited
    /// cleanly on top without any distortion.
    /// </summary>
    public Wol.Engine.Imaging.RasterImage RenderComposite(SnesVideo video)
    {
        bool hasDist = _distType != 0 && _distAmp > 0.0;
        bool hasLayer2 = _loadedLayer2 > 0 && _layer2Indices != null;
        int letterboxRows = _letterboxStyle switch { 1 => 8, 2 => 24, 3 => 32, _ => 0 };
        if (!hasDist && !hasLayer2 && letterboxRows == 0) return video.Render();

        byte savedMain = video.MainScreen;
        byte savedCg0 = video.Cgram[0];
        byte savedCg1 = video.Cgram[1];

        // Pass 1: BG2 battle background only -> full-screen scanline distortion + optional 50% layer-2 blend + letterbox.
        video.MainScreen = 0x02;
        var bg = video.Render();
        if (hasDist) ApplyScanlineDistortion(bg.Pixels, 0, 224);
        if (hasLayer2) BlendLayer2(bg.Pixels);
        if (letterboxRows > 0) ApplyLetterbox(bg.Pixels, letterboxRows);

        // Pass 2: BG1 + OBJ only over a chroma-key backdrop (RGB555 0x7C1F = magenta), then restore registers.
        video.Cgram[0] = 0x1F;
        video.Cgram[1] = 0x7C;
        video.MainScreen = (byte)(savedMain & ~0x02);
        var fg = video.Render();

        video.Cgram[0] = savedCg0;
        video.Cgram[1] = savedCg1;
        video.MainScreen = savedMain;

        // Read the exact converted RGBA of the chroma-key pixel from (0,0) or known RGB555->8bit (247/248, 0, 247/248).
        var bgPx = bg.Pixels;
        var fgPx = fg.Pixels;
        for (int i = 0; i < bgPx.Length; i += 4)
        {
            if (fgPx[i] >= 247 && fgPx[i + 1] == 0 && fgPx[i + 2] >= 247) continue;
            bgPx[i] = fgPx[i];
            bgPx[i + 1] = fgPx[i + 1];
            bgPx[i + 2] = fgPx[i + 2];
            bgPx[i + 3] = fgPx[i + 3];
        }
        return bg;
    }

    private static void ApplyLetterbox(byte[] rgba256x224, int rows)
    {
        int rowBytes = 256 * 4;
        for (int y = 0; y < rows; y++)
        {
            int top = y * rowBytes;
            int bot = (223 - y) * rowBytes;
            for (int x = 0; x < rowBytes; x += 4)
            {
                rgba256x224[top + x] = 0; rgba256x224[top + x + 1] = 0; rgba256x224[top + x + 2] = 0; rgba256x224[top + x + 3] = 255;
                rgba256x224[bot + x] = 0; rgba256x224[bot + x + 1] = 0; rgba256x224[bot + x + 2] = 0; rgba256x224[bot + x + 3] = 255;
            }
        }
    }

    private void BlendLayer2(byte[] rgba256x224)
    {
        if (_layer2Indices == null) return;
        // The second layer stands still with the first one: the retail does not drift it either.
        const int sx2 = 0;
        const int sy2 = 0;
        Span<byte> palR = stackalloc byte[16];
        Span<byte> palG = stackalloc byte[16];
        Span<byte> palB = stackalloc byte[16];
        for (int i = 0; i < 16; i++)
        {
            ushort c = _palette2[i];
            int r = c & 0x1F;
            int g = (c >> 5) & 0x1F;
            int b = (c >> 10) & 0x1F;
            palR[i] = (byte)((r << 3) | (r >> 2));
            palG[i] = (byte)((g << 3) | (g >> 2));
            palB[i] = (byte)((b << 3) | (b >> 2));
        }

        for (int y = 0; y < 224; y++)
        {
            int wave = 0;
            if (_distType2 != 0 && _distAmp2 > 0.0)
            {
                double w = Math.Sin(y * _distFreq2 + _scrollTick * _distSpeed2) * _distAmp2;
                if (_distType2 == 2 && (y & 1) != 0) w = -w;
                wave = (int)Math.Round(w);
            }
            int srcY = (y + sy2) & 0xFF;
            int srcRow = srcY * 256;
            int dstRow = y * 256 * 4;
            for (int x = 0; x < 256; x++)
            {
                int idx = _layer2Indices[srcRow + ((x + sx2 + wave) & 0xFF)];
                int dst = dstRow + x * 4;
                rgba256x224[dst] = (byte)((rgba256x224[dst] + palR[idx]) >> 1);
                rgba256x224[dst + 1] = (byte)((rgba256x224[dst + 1] + palG[idx]) >> 1);
                rgba256x224[dst + 2] = (byte)((rgba256x224[dst + 2] + palB[idx]) >> 1);
            }
        }
    }

    /// <summary>Applies per-scanline HDMA wave distortion (horizontal, interlaced, or vertical) across scanlines [<paramref name="minY"/>, <paramref name="maxY"/>).</summary>
    public void ApplyScanlineDistortion(byte[] rgba256x224, int minY = 0, int maxY = 224)
    {
        if (_distType == 0 || _distAmp <= 0.0 || rgba256x224.Length < 256 * 224 * 4) return;
        int y0 = Math.Clamp(minY, 0, 224);
        int y1 = Math.Clamp(maxY, y0, 224);
        if (_distType == 3)
        {
            var snapshot = new byte[rgba256x224.Length];
            Buffer.BlockCopy(rgba256x224, 0, snapshot, 0, snapshot.Length);
            int span = Math.Max(1, y1 - y0);
            for (int y = y0; y < y1; y++)
            {
                int srcY = y0 + (((y - y0) + ScanlineOffsetY(y)) % span + span) % span;
                Buffer.BlockCopy(snapshot, srcY * 256 * 4, rgba256x224, y * 256 * 4, 256 * 4);
            }
            return;
        }
        var rowCopy = new byte[256 * 4];
        for (int y = y0; y < y1; y++)
        {
            int shift = ScanlineOffsetX(y) & 0xFF;
            if (shift == 0) continue;
            int rowBase = y * 256 * 4;
            Buffer.BlockCopy(rgba256x224, rowBase, rowCopy, 0, 256 * 4);
            for (int x = 0; x < 256; x++)
            {
                int srcX = (x + shift) & 0xFF;
                int dst = rowBase + x * 4;
                int src = srcX * 4;
                rgba256x224[dst] = rowCopy[src];
                rgba256x224[dst + 1] = rowCopy[src + 1];
                rgba256x224[dst + 2] = rowCopy[src + 2];
                rgba256x224[dst + 3] = rowCopy[src + 3];
            }
        }
    }

    private void UploadPalette(Display display)
    {
        var bytes = new byte[32];
        for (int i = 0; i < 16; i++)
        {
            bytes[i * 2] = (byte)_palette[i];
            bytes[i * 2 + 1] = (byte)(_palette[i] >> 8);
        }
        display.Palette.Write(BgPaletteCgramOffset, bytes);
        display.Palette.Write(0, bytes[..2]); // backdrop colour 0
        display.PaletteUpload = Display.UploadAll;
    }

    /// <summary>Converts 2bpp SNES tiles (16 bytes/tile) to 4bpp (32 bytes/tile, high bitplanes zero) for Mode 1 BG2.</summary>
    private static byte[] Expand2bppTo4bpp(byte[] src)
    {
        int tileCount = src.Length / 16;
        var dst = new byte[tileCount * 32];
        for (int t = 0; t < tileCount; t++)
            Buffer.BlockCopy(src, t * 16, dst, t * 32, 16);
        return dst;
    }

    private int ReadPointer24(int address)
    {
        var s = _rom.From(address);
        return s[0] | (s[1] << 8) | (s[2] << 16);
    }
}
