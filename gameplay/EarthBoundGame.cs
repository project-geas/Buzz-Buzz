// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Games.EarthBound.Entities;
using Wol.Games.EarthBound.Formats;
using Wol.Games.EarthBound.Installation;
using Wol.Games.EarthBound.Video;

namespace Wol.Games.EarthBound;

/// <summary>
/// The game as the console runs it: the installed cartridge, WRAM, the picture, the entities and the interpreter
/// that runs their scripts, and the pad. The host sets <see cref="NewlyPressed"/> before each frame, runs one step of
/// the game's frame iterator, then the vertical blank (<see cref="Display"/>).
/// </summary>
public sealed class EarthBoundGame
{
    /// <summary>The pad's buttons as the console reports them ($006D, $0065).</summary>
    public const ushort ButtonB = 0x8000, ButtonY = 0x4000, ButtonSelect = 0x2000, ButtonStart = 0x1000,
        ButtonUp = 0x0800, ButtonDown = 0x0400, ButtonLeft = 0x0200, ButtonRight = 0x0100,
        ButtonA = 0x0080, ButtonX = 0x0040, ButtonL = 0x0020, ButtonR = 0x0010;

    public CartridgeRom Rom { get; }

    /// <summary>WRAM, $7E:0000–$7F:FFFF. The CGRAM buffer ($7E:0200–$7E:03FF) is the display's palette.</summary>
    public byte[] Wram { get; } = new byte[0x20000];

    public Display Display { get; }
    public EntityTable Entities { get; } = new();
    public NativeRoutines Routines { get; } = new();
    public EntityScripts Scripts { get; }

    /// <summary>WRAM addresses the scripts read and write, bound to the state that holds them.</summary>
    public Ram Ram { get; }

    /// <summary>Buttons newly pressed this frame ($006D), sampled in each frame's wait.</summary>
    public ushort NewlyPressed { get; set; }

    /// <summary>Buttons currently held this frame ($0065), used for continuous overworld movement.</summary>
    public ushort Held { get; set; }

    public EarthBoundGame(CartridgeRom rom)
    {
        Rom = rom;
        Display = new Display(Wram, Read);
        Ram = new Ram(Entities);
        Scripts = new EntityScripts(rom, Entities, Routines, Ram, Display.Sprites);
        Routines.Add(0xC426ED, Display.StepPalette);
        Routines.Add(0xC49740, Display.FinishPaletteFade);
    }

    /// <summary>The bytes from a 24-bit address on the cartridge or in WRAM.</summary>
    public ReadOnlySpan<byte> Read(int address)
    {
        int bank = (address >> 16) & 0xFF;
        if (bank is 0x7E or 0x7F)
        {
            int at = ((bank - 0x7E) << 16) | (address & 0xFFFF);
            if (at is >= 0x0200 and < 0x0400) return Display.Palette.Bytes().AsSpan(at - 0x0200);
            return Wram.AsSpan(at);
        }
        return Rom.From(address);
    }

    /// <summary>Writes bytes to WRAM at a 24-bit address ($7E or $7F).</summary>
    public void Write(int address, ReadOnlySpan<byte> bytes)
    {
        int bank = (address >> 16) & 0xFF;
        if (bank is not (0x7E or 0x7F)) throw new ArgumentOutOfRangeException(nameof(address), $"${address:X6} is not WRAM.");
        int at = ((bank - 0x7E) << 16) | (address & 0xFFFF);
        if (at < 0x0400 && at + bytes.Length > 0x0200)
        {
            if (at < 0x0200 || at + bytes.Length > 0x0400) throw new NotSupportedException("A write across the CGRAM buffer's bounds is not bound yet.");
            Display.Palette.Write(at - 0x0200, bytes);
            return;
        }
        bytes.CopyTo(Wram.AsSpan(at));
    }

    /// <summary>(GraphicsDecompressionRoutines, $C4:1A9E) Decompresses the data at <paramref name="source"/> into WRAM at <paramref name="destination"/>.</summary>
    public int Decompress(int source, int destination)
    {
        var bytes = HalCompression.Expand(Rom.From(source));
        Write(destination, bytes);
        return bytes.Length;
    }

    /// <summary>($C0:8EFC) Fills <paramref name="size"/> bytes of bank $7E from <paramref name="address"/> with <paramref name="value"/>.</summary>
    public void Fill(int address, byte value, int size)
    {
        var bytes = new byte[size];
        Array.Fill(bytes, value);
        Write(0x7E0000 | (address & 0xFFFF), bytes);
    }

    /// <summary>($C0:8ED2) Copies <paramref name="size"/> bytes from 24-bit <paramref name="source"/> to bank $7E at <paramref name="address"/>.</summary>
    public void Copy(int source, int address, int size) => Write(0x7E0000 | (address & 0xFFFF), Read(source)[..size].ToArray());

    /// <summary>
    /// ($C1:004E) One frame of the world: the sprite buffer is started, every entity runs and draws, the buffer is
    /// finished, and the frame waits.
    /// </summary>
    public IEnumerable<int> WorldFrame()
    {
        Display.Sprites.BeginFrame();
        Scripts.Frame();
        Display.Sprites.EndFrame();
        yield return 0;
    }
}
