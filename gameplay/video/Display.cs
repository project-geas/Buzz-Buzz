// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Engine.Imaging;
using Wol.Engine.SNES;

namespace Wol.Games.EarthBound.Video;

/// <summary>
/// The console's picture as the game drives it: the PPU (<see cref="Video"/>), the register shadows the game writes
/// and the vertical blank copies, the CGRAM buffer, the sprite buffers, and transfers into VRAM. The game's code runs
/// as frame iterators (each step is one wait for the next frame, $C0:8756); <see cref="VerticalBlank"/> between
/// frames is the NMI ($C0:8170): sprites and scrolling from the finished buffer, the CGRAM buffer if marked, queued
/// VRAM transfers, the brightness fade and the screen registers.
/// </summary>
public sealed class Display
{
    public const int Blanked = 0x80;

    /// <summary>What <see cref="PaletteUpload"/> sends ($C0:8F98): colours 0–127, 128–255, or all.</summary>
    public const int UploadBackgrounds = 0x08, UploadSprites = 0x10, UploadAll = 0x18;

    public SnesVideo Video { get; } = new();

    /// <summary>INIDISP's shadow ($0D): brightness 0–15, or <see cref="Blanked"/>.</summary>
    public int Brightness { get; set; } = Blanked;

    /// <summary>The CGRAM buffer ($7E:0200) and its fade engine.</summary>
    public Palette Palette { get; }

    /// <summary>$0030: which part of the CGRAM buffer the next vertical blank sends (0: none).</summary>
    public int PaletteUpload { get; set; }

    /// <summary>The main-screen layers' shadow ($1A), sent each vertical blank.</summary>
    public byte MainScreen { get; set; }

    /// <summary>The sub-screen layers' shadow ($212D / TS), used with <see cref="ColourMathAddSub"/>.</summary>
    public byte SubScreen { get; set; }

    /// <summary>
    /// Colour math select ($2131 / CGADSUB): bits 0–5 enable colour math on BG1–BG4/OBJ/backdrop; bit 6 halves the
    /// result; bit 7 subtracts instead of adds.
    /// </summary>
    public byte ColourMathAddSub { get; set; }

    /// <summary>Optional per-scanline HDMA horizontal scroll offset callback (y -> deltaX) for the sub-screen layer.</summary>
    public Func<int, int>? SubScreenHdmaX { get; set; }

    /// <summary>BGMODE's shadow ($0F).</summary>
    public byte BackgroundMode { get; private set; }

    /// <summary>The sprite buffers and the frame's scroll positions.</summary>
    public Sprites Sprites { get; }

    private int _fadeStep, _fadePeriod, _fadeCounter;
    private readonly List<(int Mode, int Address, byte[] Data)> _transfers = new();

    public Display(byte[] scratch, Func<int, ReadOnlySpan<byte>> rom)
    {
        Palette = new Palette(scratch);
        Sprites = new Sprites(rom);
    }

    // ---- Registers.

    /// <summary>($C0:8D79) The background mode, keeping BGMODE's tile-size bits.</summary>
    public void SetMode(int mode)
    {
        BackgroundMode = (byte)((BackgroundMode & 0xF0) | (mode & 0x0F));
        Video.BackgroundMode = BackgroundMode;
    }

    /// <summary>($C0:8D92) OBSEL: sprite sizes and characters.</summary>
    public void SetObjects(int obsel) => Video.ObjectSelect = (byte)obsel;

    /// <summary>
    /// ($C0:8D9E, $C0:8DDE, $C0:8E1C, $C0:8E5C) Background <paramref name="layer"/>'s tilemap (VRAM word address and
    /// size) and characters (VRAM word address); its scroll shadows return to 0.
    /// </summary>
    public void SetBackground(int layer, int size, int tilemap, int characters)
    {
        Video.ScreenBase[layer] = (byte)(((tilemap >> 8) & 0xFC) | (size & 3));
        Video.CharacterBase[layer] = (byte)((characters >> 12) & 0x0F);
        Sprites.Scroll[layer * 2] = 0;
        Sprites.Scroll[layer * 2 + 1] = 0;
    }

    // ---- VRAM.

    /// <summary>
    /// ($C0:8616) Copies <paramref name="data"/> to VRAM at word <paramref name="address"/> by DMA, in one of the
    /// game's transfer modes ($C0:8FB0, a multiple of 3): at once while the screen is blanked, otherwise at the next
    /// vertical blank. A frame takes at most $1200 bytes of queued transfers.
    /// </summary>
    public void TransferToVram(int mode, int address, ReadOnlySpan<byte> data, int size)
    {
        if ((Brightness & Blanked) != 0) { Transfer(mode, address, data, size); return; }
        int copyLen = Math.Min(data.Length, size);
        if (copyLen <= 0) return;
        _transfers.Add((mode, address, data[..copyLen].ToArray()));
    }

    private void Transfer(int mode, int address, ReadOnlySpan<byte> data, int size)
    {
        // ($C0:8FB0) DMA parameters (bit 3 fixed source, bit 0 two registers), the port, and VMAIN.
        (byte Parameters, bool High, byte Increment) entry = (mode / 3) switch
        {
            0 => (0x01, false, 0x80), 1 => (0x09, false, 0x80), 2 => (0x00, false, 0x00), 3 => (0x08, false, 0x00),
            4 => (0x00, true, 0x80), 5 => (0x08, true, 0x80), 9 => (0x01, false, 0x81), 10 => (0x09, false, 0x81),
            11 => (0x00, false, 0x01), 12 => (0x08, false, 0x01), 13 => (0x00, true, 0x81), 14 => (0x08, true, 0x81),
            _ => throw new NotSupportedException($"VRAM transfer mode {mode} reads VRAM; not ported yet."),
        };
        Video.WriteVram(address, entry.Increment, entry.Parameters, entry.High, data, size);
    }

    // ---- The palette fade.

    /// <summary>($C4:26ED) One frame of the palette fade; the buffer is sent at the next vertical blank.</summary>
    public void StepPalette()
    {
        Palette.Step();
        PaletteUpload = UploadAll;
    }

    /// <summary>($C4:9740) The palette fade ends at its target; the buffer is sent at the next vertical blank.</summary>
    public void FinishPaletteFade()
    {
        Palette.FinishFade();
        PaletteUpload = UploadAll;
    }

    // ---- The brightness fade.

    /// <summary>
    /// Starts the NMI's brightness fade ($C0:886C): every <paramref name="period"/> + 1 vertical blanks, brightness moves
    /// by <paramref name="step"/> (signed), until it passes 15 (held at 15) or 0 (blanked).
    /// </summary>
    public void StartBrightnessFade(int step, int period)
    {
        _fadeStep = (sbyte)step;
        _fadePeriod = period;
        _fadeCounter = period;
    }

    /// <summary>The NMI's brightness fade has ended ($0028 is zero).</summary>
    public bool BrightnessFading => _fadeStep != 0;

    /// <summary>Stops the NMI's brightness fade ($0028 = 0).</summary>
    public void StopBrightnessFade() => _fadeStep = 0;

    /// <summary>One vertical blank ($C0:8170).</summary>
    public void VerticalBlank()
    {
        Sprites.Upload(Video);
        if (PaletteUpload != 0)
        {
            var (from, count) = PaletteUpload switch
            {
                UploadBackgrounds => (0, 0x100), UploadSprites => (0x100, 0x100), UploadAll => (0, 0x200),
                _ => throw new NotSupportedException($"Palette upload ${PaletteUpload:X2} is not one the game uses."),
            };
            Palette.Bytes().AsSpan(from, count).CopyTo(Video.Cgram.AsSpan(from));
            PaletteUpload = 0;
        }
        if (_fadeStep != 0 && --_fadeCounter < 0)
        {
            _fadeCounter = _fadePeriod;
            int next = (Brightness & 0x0F) + _fadeStep;
            if (next < 0) { _fadeStep = 0; Brightness = Blanked; }
            else if (next >= 16) { _fadeStep = 0; Brightness = 15; }
            else Brightness = next;
        }
        Video.MainScreen = MainScreen;
        int sent = 0;
        int executed = 0;
        while (executed < _transfers.Count)
        {
            var (mode, address, data) = _transfers[executed];
            if (executed > 0 && sent + data.Length > 0x1200) break;
            Transfer(mode, address, data, data.Length);
            sent += data.Length;
            executed++;
        }
        if (executed > 0) _transfers.RemoveRange(0, executed);
    }

    /// <summary>
    /// Renders the current SNES picture, applying sub-screen colour math (<see cref="SubScreen"/> +
    /// <see cref="ColourMathAddSub"/>) and optional per-scanline HDMA distortion (<see cref="SubScreenHdmaX"/>) when enabled.
    /// </summary>
    public RasterImage Render()
    {
        var main = Video.Render();
        if (SubScreen == 0 || (ColourMathAddSub & 0x3F) == 0) return main;

        // Render the sub-screen layer alone through SnesVideo, then composite per-scanline with SNES colour math.
        byte savedMain = Video.MainScreen;
        Video.MainScreen = SubScreen;
        var sub = Video.Render();
        Video.MainScreen = savedMain;

        int w = main.Width, h = main.Height;
        var outPixels = new byte[main.Pixels.Length];
        Buffer.BlockCopy(main.Pixels, 0, outPixels, 0, outPixels.Length);
        var subPixels = sub.Pixels;
        bool subtract = (ColourMathAddSub & 0x80) != 0;
        bool half = (ColourMathAddSub & 0x40) != 0;
        var hdmaX = SubScreenHdmaX;

        for (int y = 0; y < h; y++)
        {
            int dx = hdmaX != null ? hdmaX(y) : 0;
            int rowOff = y * w;
            for (int x = 0; x < w; x++)
            {
                int sx = (x + dx) & (w - 1);
                int dst = (rowOff + x) * 4;
                int src = (rowOff + sx) * 4;
                int sr = subPixels[src], sg = subPixels[src + 1], sb = subPixels[src + 2];
                if (sr == 0 && sg == 0 && sb == 0) continue;

                int mr = outPixels[dst], mg = outPixels[dst + 1], mb = outPixels[dst + 2];
                int r, g, b;
                if (subtract)
                {
                    r = Math.Max(0, mr - sr);
                    g = Math.Max(0, mg - sg);
                    b = Math.Max(0, mb - sb);
                }
                else
                {
                    r = Math.Min(255, mr + sr);
                    g = Math.Min(255, mg + sg);
                    b = Math.Min(255, mb + sb);
                }
                if (half) { r >>= 1; g >>= 1; b >>= 1; }
                outPixels[dst] = (byte)r;
                outPixels[dst + 1] = (byte)g;
                outPixels[dst + 2] = (byte)b;
            }
        }
        return new RasterImage(w, h, main.Format, outPixels);
    }

    // ---- Blocking fades and waits.

    /// <summary>($C0:8726) Blanks the screen, stops the brightness fade and waits for the vertical blank.</summary>
    public IEnumerable<int> Blank()
    {
        Brightness = Blanked;
        _fadeStep = 0;
        yield return 0;
    }

    /// <summary>
    /// Fades in ($C0:87CE): brightness from 0 up by <paramref name="step"/>, each level held <paramref name="frames"/>
    /// frames, until the next would reach 15, which is set at once.
    /// </summary>
    public IEnumerable<int> FadeIn(int step, int frames)
    {
        _fadeStep = 0;
        Brightness = 0;
        while (Brightness + step < 15)
        {
            Brightness = (Brightness + step) & 0x8F;
            for (int i = 0; i < frames; i++) yield return 0;
        }
        Brightness = 15;
    }

    /// <summary>
    /// Fades out ($C0:8814): brightness down by <paramref name="step"/>, each level held <paramref name="frames"/>
    /// frames, until it would pass below 0; the screen is then blanked and one frame passes.
    /// </summary>
    public IEnumerable<int> FadeOut(int step, int frames)
    {
        _fadeStep = 0;
        while ((Brightness & 0x80) == 0 && Brightness - step >= 0)
        {
            Brightness = (Brightness - step) & 0x8F;
            for (int i = 0; i < frames; i++) yield return 0;
        }
        Brightness = Blanked;
        yield return 0;
    }
}
