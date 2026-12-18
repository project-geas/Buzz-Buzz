// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Runtime.InteropServices;

namespace Wol.Games.EarthBound.Video;

/// <summary>
/// The game's CGRAM buffer (WRAM $7E:0200, 256 BGR555 colours, sent to CGRAM each frame it is marked) and its fade
/// engine. A fade ($C4:958E) records, for every colour of the groups of 16 it is asked for, a fixed-point step per
/// channel (8.8, the distance to the target divided by the frame count, truncated toward zero) and an accumulator;
/// each <see cref="Step"/> ($C4:26ED) adds the steps and writes the whole buffer from the accumulators.
/// </summary>
public sealed class Palette
{
    public const int Size = 256;

    /// <summary>The buffer the screen is drawn with.</summary>
    public ushort[] Colours { get; } = new ushort[Size];

    private readonly byte[] _wram;

    /// <param name="wram">The console's 128 KiB of WRAM ($7E:0000–$7F:FFFF): a fade's target is kept at $7F:0000,
    /// where the game also decompresses and copies other data.</param>
    public Palette(byte[] wram) => _wram = wram;

    /// <summary>Where a fade goes (WRAM $7F:0000, 256 little-endian words).</summary>
    public Span<ushort> Target => MemoryMarshal.Cast<byte, ushort>(_wram.AsSpan(0x10000, Size * 2));

    private readonly short[] _stepRed = new short[Size], _stepGreen = new short[Size], _stepBlue = new short[Size];
    private readonly short[] _red = new short[Size], _green = new short[Size], _blue = new short[Size];

    /// <summary>Loads little-endian CGRAM bytes into the buffer from colour 0.</summary>
    public void Load(ReadOnlySpan<byte> cgram)
    {
        for (int i = 0; i < Size && i * 2 + 1 < cgram.Length; i++) Colours[i] = (ushort)(cgram[i * 2] | (cgram[i * 2 + 1] << 8));
    }

    /// <summary>Writes little-endian bytes into the buffer from byte <paramref name="offset"/> (WRAM $7E:0200 + offset).</summary>
    public void Write(int offset, ReadOnlySpan<byte> bytes)
    {
        for (int i = 0; i < bytes.Length; i++)
        {
            int at = offset + i;
            if (at >= Size * 2) throw new ArgumentOutOfRangeException(nameof(bytes), "The write runs past the CGRAM buffer.");
            int colour = at >> 1;
            Colours[colour] = (at & 1) == 0 ? (ushort)((Colours[colour] & 0xFF00) | bytes[i]) : (ushort)((Colours[colour] & 0x00FF) | (bytes[i] << 8));
        }
    }

    /// <summary>The buffer as little-endian CGRAM bytes.</summary>
    public byte[] Bytes()
    {
        var bytes = new byte[Size * 2];
        for (int i = 0; i < Size; i++) { bytes[i * 2] = (byte)Colours[i]; bytes[i * 2 + 1] = (byte)(Colours[i] >> 8); }
        return bytes;
    }

    /// <summary>
    /// Begins a fade of <paramref name="frames"/> frames ($C4:958E). Bit n of <paramref name="groups"/> (lowest first)
    /// selects colours 16n–16n+15: a selected colour fades from the buffer to <see cref="Target"/>; an unselected one
    /// keeps its colour (its target becomes its present colour).
    /// </summary>
    public void BeginFade(int frames, int groups)
    {
        Array.Clear(_stepRed); Array.Clear(_stepGreen); Array.Clear(_stepBlue);
        for (int group = 0; group < Size / 16; group++, groups >>= 1)
            for (int i = group * 16; i < group * 16 + 16; i++)
            {
                ushort present = Colours[i];
                var targets = Target;
                if ((groups & 1) == 0) targets[i] = present;
                ushort target = targets[i];
                _stepRed[i] = Rate(target & 0x1F, present & 0x1F, frames);
                _stepGreen[i] = Rate((target >> 5) & 0x1F, (present >> 5) & 0x1F, frames);
                _stepBlue[i] = Rate((target >> 10) & 0x1F, (present >> 10) & 0x1F, frames);
            }
        for (int i = 0; i < Size; i++)
        {
            _red[i] = (short)((Colours[i] & 0x1F) << 8);
            _green[i] = (short)((Colours[i] & 0x3E0) << 3);
            _blue[i] = (short)((Colours[i] & 0x7C00) >> 2);
        }
    }

    /// <summary>
    /// Begins the retail's fade of a picture ($C4:958E), the one the opening card and the title screen run.
    ///
    /// The retail's fade engine does not fade each colour from what is on the screen: it fades it from the
    /// **ramp table** the caller names, one colour per entry. The ramp table is what makes the picture
    /// arrive as a dither: the opening card's table ($C7:0002, the one its own code passes at $C3:F4D7)
    /// alternates between the picture's own colour and a dark one, so the picture's pixels — which the
    /// cartridge draws with a dither of those two — wear their neighbours' colours while the fade runs.
    ///
    /// The title screen's own picture uses the table at $C7:7644 ($C0:F283 passes it), whose entries are
    /// the picture's colours.
    /// </summary>
    /// <param name="frames">How long the fade lasts, in game frames.</param>
    /// <param name="groups">Bit n selects colours 16n–16n+15.</param>
    /// <param name="ramp">The ramp table: one colour per palette entry, in order.</param>
    public void BeginRampFade(int frames, int groups, ReadOnlySpan<ushort> ramp)
    {
        if (ramp.Length < Size) throw new ArgumentException("The ramp table has an entry for every colour.", nameof(ramp));
        Array.Clear(_stepRed); Array.Clear(_stepGreen); Array.Clear(_stepBlue);
        for (int group = 0; group < Size / 16; group++, groups >>= 1)
            for (int i = group * 16; i < group * 16 + 16; i++)
            {
                ushort present = ramp[i];
                var targets = Target;
                if ((groups & 1) == 0) targets[i] = present;
                ushort target = targets[i];
                _stepRed[i] = Rate(target & 0x1F, present & 0x1F, frames);
                _stepGreen[i] = Rate((target >> 5) & 0x1F, (present >> 5) & 0x1F, frames);
                _stepBlue[i] = Rate((target >> 10) & 0x1F, (present >> 10) & 0x1F, frames);
            }
        for (int i = 0; i < Size; i++)
        {
            _red[i] = (short)((ramp[i] & 0x1F) << 8);
            _green[i] = (short)((ramp[i] & 0x3E0) << 3);
            _blue[i] = (short)((ramp[i] & 0x7C00) >> 2);
        }
    }

    /// <summary>
    /// ($C4:91EE) The distance as a signed 8-bit value shifted into the high byte, divided by the frame count with the
    /// sign of their product, truncated toward zero ($C0:90E6).
    /// </summary>
    private static short Rate(int target, int present, int frames)
    {
        int distance = (short)(((target - present) & 0xFF) << 8);
        if (frames <= 0) throw new ArgumentOutOfRangeException(nameof(frames), "A fade lasts at least one frame.");
        return (short)(distance / (short)frames);
    }

    /// <summary>
    /// One frame of the fade ($C4:26ED): each accumulator gains its step. One below zero shows 0 and ends its
    /// colour's red, green or blue (for blue, the retail routine clears the green channel's target instead; kept); one
    /// at 31 shows 31 and stops its step. The buffer is rewritten from the accumulators' whole parts.
    /// </summary>
    public void Step()
    {
        for (int i = 0; i < Size; i++)
        {
            int red = Channel(ref _red[i], ref _stepRed[i], ref _stepRed[i]);
            int green = Channel(ref _green[i], ref _stepGreen[i], ref _stepGreen[i]);
            int blue = Channel(ref _blue[i], ref _stepBlue[i], ref _stepGreen[i]);
            Colours[i] = (ushort)(red | (green << 5) | (blue << 10));
        }
    }

    private static int Channel(ref short accumulator, ref short step, ref short clearedWhenNegative)
    {
        accumulator = unchecked((short)(accumulator + step));
        if (accumulator < 0)
        {
            clearedWhenNegative = 0;
            return 0;
        }
        if ((accumulator & 0x1F00) != 0x1F00) return (accumulator & 0x1F00) >> 8;
        step = 0;
        return 31;
    }

    /// <summary>Ends a fade ($C4:9740): the buffer becomes the target.</summary>
    public void FinishFade() => Target.CopyTo(Colours);

    /// <summary>
    /// A colour at <paramref name="level"/> ($C4:9496): below 50 each channel is scaled by level × 5 / 256 (a product
    /// over 7749 shows 31); at 50 the colour is unchanged; above 50 it is white.
    /// </summary>
    public static ushort AtLevel(ushort colour, int level)
    {
        if (level == 50) return colour;
        if (level > 50) return 0x7FFF;
        int scale = level * 5;
        int Scaled(int channel)
        {
            int product = (channel * scale) & 0xFFFF;
            if (product > 0x1E45) product = 0x1F00;
            return product >> 8;
        }
        return (ushort)(Scaled(colour & 0x1F) | (Scaled((colour >> 5) & 0x1F) << 5) | (Scaled((colour >> 10) & 0x1F) << 10));
    }
}
