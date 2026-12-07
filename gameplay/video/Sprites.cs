// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Wol.Engine.SNES;

namespace Wol.Games.EarthBound.Video;

/// <summary>
/// The game's sprite buffers: two OAM images ($0500 and $0800, each 128 sprites and the 32-byte high table) built in
/// turn. Each frame the game starts a buffer (<see cref="BeginFrame"/>, $C0:88B1), queues spritemaps on four layers
/// (<see cref="Queue"/>, $C0:8C58), and finishes it (<see cref="EndFrame"/>, $C0:8B26): the layers are written into
/// the buffer in order, its high table completed, the frame's scroll positions kept with it, and it is marked for the
/// next vertical blank, which sends it to OAM (<see cref="Upload"/>).
/// </summary>
/// <remarks>
/// A spritemap ($C0:8CD5) is a run of 5-byte entries: Y offset (signed; $80 jumps to the address in the next two
/// bytes), the OAM tile and attribute word, X offset (signed), and flags (bit 0 the large size, bit 7 the last entry).
/// An entry off screen (Y outside −32…223 after the console's line adjustment, X outside −256…255) is left out.
/// </remarks>
public sealed class Sprites
{
    private const int Layers = 4, PerLayer = 32;

    private readonly Func<int, ReadOnlySpan<byte>> _memory;
    private readonly byte[][] _buffers = { new byte[0x220], new byte[0x220] };
    private readonly ushort[][] _scrolls = { new ushort[8], new ushort[8] };
    private readonly int[] _count = new int[Layers];
    private readonly (ushort Spritemap, ushort X, ushort Y, byte Bank)[,] _queue = new (ushort, ushort, ushort, byte)[Layers, PerLayer];

    // ($2E) The buffer being built (1 or 2); ($2C) the buffer ready for the vertical blank (0: none).
    private int _building = 1, _ready;
    // ($03, $05, $07, $0A) The next sprite, the buffer's end, the next high-table byte, and its bits being gathered.
    private int _next, _end, _high;
    private int _bits;

    /// <summary>Background scroll positions ($0031–$003F: horizontal and vertical for each of four layers).</summary>
    public ushort[] Scroll { get; } = new ushort[8];

    /// <summary>The layer the next <see cref="Queue"/> goes on ($2400).</summary>
    public int Layer { get; set; }

    /// <param name="memory">The bytes at a 24-bit address (spritemaps are read from the cartridge).</param>
    public Sprites(Func<int, ReadOnlySpan<byte>> memory)
    {
        _memory = memory;
        // The console's own reset state ($C0:927C): the buffer being built starts, every sprite at Y $E0.
        BeginFrame();
    }

    /// <summary>($C0:88B1) Empties the layers and starts the buffer being built: every sprite at Y $E0.</summary>
    public void BeginFrame()
    {
        Array.Clear(_count);
        var buffer = _buffers[_building - 1];
        _next = 0;
        _end = 0x200;
        _high = 0x200;
        _bits = 0x80;
        for (int sprite = 0; sprite < 128; sprite++) buffer[sprite * 4 + 1] = 0xE0;
    }

    /// <summary>($C0:8C58) Queues the spritemap at <paramref name="bank"/>:<paramref name="spritemap"/> at (x, y) on <see cref="Layer"/>.</summary>
    public void Queue(ushort spritemap, byte bank, ushort x, ushort y)
    {
        int layer = Layer & 3;
        if (_count[layer] == PerLayer) throw new InvalidOperationException("A sprite layer's queue overflowed (retail would overwrite the next table).");
        _queue[layer, _count[layer]++] = (spritemap, x, y, bank);
    }

    /// <summary>($C0:8B26) Writes the layers into the buffer, completes its high table, and marks it for the vertical blank.</summary>
    public void EndFrame()
    {
        var buffer = _buffers[_building - 1];
        for (int layer = 0; layer < Layers; layer++)
            for (int i = 0; i < _count[layer]; i++)
            {
                var (spritemap, x, y, bank) = _queue[layer, i];
                Write(buffer, bank, spritemap, (short)x, (short)y);
            }
        // The last high-table byte: its pairs moved down to bit 0 (a full set of four leaves $80 as it is).
        if (_high < buffer.Length)
        {
            int bits = _bits;
            if (bits != 0x80)
                while (true) { bool carry = (bits & 2) != 0; bits >>= 2; if (carry) break; }
            buffer[_high] = (byte)bits;
        }
        Scroll.CopyTo(_scrolls[_building - 1], 0);
        _ready = _building;
        _building ^= 3;
    }

    /// <summary>($C0:8CD5) One spritemap into the buffer at (x, y).</summary>
    private void Write(byte[] buffer, byte bank, ushort spritemap, short x, short y)
    {
        if (_next >= _end) return;
        int at = (bank << 16) | spritemap, entries = 0;
        while (true)
        {
            if (++entries > 4096) throw new InvalidOperationException($"The spritemap at ${(bank << 16) | spritemap:X6} has no last entry (at ${at:X6}).");
            var entry = _memory(at);
            int offsetY = entry[0];
            if (offsetY == 0x80) { at = (bank << 16) | entry[1] | (entry[2] << 8); continue; }
            int screenY = (ushort)((sbyte)entry[0] + y - 1);
            bool last = (entry[4] & 0x80) != 0;
            if (screenY < 0xE0 || screenY >= 0xFFE0)
            {
                int screenX = (ushort)((sbyte)entry[3] + x);
                int xHigh = screenX >> 8;
                if (xHigh is 0 or 0xFF)
                {
                    buffer[_next + 2] = entry[1];
                    buffer[_next + 3] = entry[2];
                    buffer[_next] = (byte)screenX;
                    // Two bits into the high table: X's ninth bit, then the size.
                    Gather(xHigh & 1);
                    Gather(entry[4] & 1);
                    buffer[_next + 1] = (byte)screenY;
                    _next += 4;
                    if (last || _next >= _end) return;
                    at += 5;
                    continue;
                }
            }
            if (last) return;
            at += 5;
        }

        void Gather(int bit)
        {
            bool full = (_bits & 1) != 0;
            _bits = (_bits >> 1) | (bit << 7);
            if (!full) return;
            buffer[_high++] = (byte)_bits;
            _bits = 0x80;
        }
    }

    /// <summary>The vertical blank's part ($C0:8170): the finished buffer to OAM and its scroll positions to the backgrounds.</summary>
    public void Upload(SnesVideo video)
    {
        if (_ready == 0) return;
        _buffers[_ready - 1].CopyTo(video.Oam, 0);
        var scroll = _scrolls[_ready - 1];
        for (int layer = 0; layer < 4; layer++)
        {
            video.HorizontalScroll[layer] = scroll[layer * 2] & 0x3FF;
            video.VerticalScroll[layer] = scroll[layer * 2 + 1] & 0x3FF;
        }
        _ready = 0;
    }
}
