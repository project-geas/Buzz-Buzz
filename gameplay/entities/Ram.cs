// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;

namespace Wol.Games.EarthBound.Entities;

/// <summary>
/// WRAM addresses as the scripts name them (they read and write the game's memory directly), bound to the typed
/// state that holds each one. An address no owner has bound fails with that address rather than reading or writing
/// anything else.
/// </summary>
public sealed class Ram
{
    /// <summary>One WRAM word bound to the state that holds it.</summary>
    private readonly record struct Word(int Address, Func<ushort> Read, Action<ushort> Write);

    private readonly EntityTable _entities;

    private readonly List<Word> _words = new();

    public Ram(EntityTable entities) => _entities = entities;

    /// <summary>Binds the word at <paramref name="address"/> to the state that holds it.</summary>
    public void Bind(int address, Func<ushort> read, Action<ushort> write)
    {
        int bound = address & 0xFFFF;
        for (int i = 0; i < _words.Count; i++)
            if (_words[i].Address == bound) throw new InvalidOperationException($"WRAM ${bound:X4} is bound twice.");
        _words.Add(new Word(bound, read, write));
    }

    /// <summary>The word bound to an address, when one is.</summary>
    private bool TryGet(int address, out Word word)
    {
        for (int i = 0; i < _words.Count; i++)
            if (_words[i].Address == address) { word = _words[i]; return true; }
        word = default;
        return false;
    }

    /// <summary>The word array and index an address falls in, for the entity and thread tables.</summary>
    private (ushort[] Words, int Index, bool High) Locate(int address)
    {
        address &= 0xFFFF;
        var e = _entities;
        (int Base, ushort[] Words)[] tables =
        {
            (0x0A62, e.Script), (0x0A9E, e.NextEntity), (0x0ADA, e.FirstThread), (0x0B16, e.ScreenX), (0x0B52, e.ScreenY),
            (0x0B8E, e.X), (0x0BCA, e.Y), (0x0C06, e.Z), (0x0C42, e.XFraction), (0x0C7E, e.YFraction), (0x0CBA, e.ZFraction),
            (0x0CF6, e.XVelocity), (0x0D32, e.YVelocity), (0x0D6E, e.ZVelocity), (0x0DAA, e.XVelocityFraction),
            (0x0DE6, e.YVelocityFraction), (0x0E22, e.ZVelocityFraction),
            (0x0E5E, e.Variable[0]), (0x0E9A, e.Variable[1]), (0x0ED6, e.Variable[2]), (0x0F12, e.Variable[3]),
            (0x0F4E, e.Variable[4]), (0x0F8A, e.Variable[5]), (0x0FC6, e.Variable[6]), (0x1002, e.Variable[7]),
            (0x103E, e.Layer), (0x107A, e.TickRoutine), (0x10B6, e.TickBank), (0x10F2, e.Frame), (0x112E, e.Sprite),
            (0x116A, e.SpriteBank), (0x11A6, e.PositionRoutine), (0x11E2, e.DrawRoutine), (0x121E, e.MoveRoutine),
            (0x125A, e.NextThread), (0x12E6, e.StackPointer), (0x1372, e.Wait), (0x13FE, e.Position), (0x148A, e.Bank),
            (0x1516, e.Temporary), (0x280C, e.DrawLink),
        };
        foreach (var (start, words) in tables)
            if (address >= start && address < start + words.Length * 2)
                return (words, (address - start) / 2, ((address - start) & 1) != 0);
        throw new NotSupportedException($"WRAM ${address:X4} is not bound to the game's state yet.");
    }

    public ushort Read16(int address)
    {
        if (TryGet(address & 0xFFFF, out var word)) return word.Read();
        var (words, index, high) = Locate(address);
        if (!high) return words[index];
        return (ushort)((words[index] >> 8) | (Read8(address + 1) << 8));
    }

    public byte Read8(int address)
    {
        if (TryGet(address & 0xFFFF, out var lowWord)) return (byte)lowWord.Read();
        if (TryGet((address - 1) & 0xFFFF, out var highWord)) return (byte)(highWord.Read() >> 8);
        var (words, index, high) = Locate(address);
        return (byte)(high ? words[index] >> 8 : words[index]);
    }

    public void Write8(int address, byte value)
    {
        if (TryGet(address & 0xFFFF, out var lowWord)) { lowWord.Write((ushort)((lowWord.Read() & 0xFF00) | value)); return; }
        if (TryGet((address - 1) & 0xFFFF, out var highWord)) { highWord.Write((ushort)((highWord.Read() & 0x00FF) | (value << 8))); return; }
        var (words, index, high) = Locate(address);
        words[index] = high ? (ushort)((words[index] & 0x00FF) | (value << 8)) : (ushort)((words[index] & 0xFF00) | value);
    }

    public void Write16(int address, ushort value)
    {
        Write8(address, (byte)value);
        Write8(address + 1, (byte)(value >> 8));
    }
}
