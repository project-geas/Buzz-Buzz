// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;

namespace Wol.Games.EarthBound.Entities;

/// <summary>
/// The retail routines that scripts and entity tables name by address, each ported once and registered here by its
/// owner. A routine takes the accumulator it is called with and gives back the accumulator it returns. Calling an
/// address no owner has ported fails with that address.
/// </summary>
public sealed class NativeRoutines
{
    /// <summary>One ported routine, at the address the scripts name it by.</summary>
    private readonly record struct Routine(int Address, Func<ushort, ushort> Body);

    private readonly List<Routine> _routines = new();

    public void Add(int address, Func<ushort, ushort> routine)
    {
        int canonical = address & 0x3FFFFF | 0xC00000;
        for (int i = 0; i < _routines.Count; i++)
            if (_routines[i].Address == canonical) throw new InvalidOperationException($"Routine ${address:X6} is ported twice.");
        _routines.Add(new Routine(canonical, routine));
    }

    public void Add(int address, Action routine) => Add(address, a => { routine(); return a; });

    /// <summary>Calls the routine at 24-bit <paramref name="address"/> (banks $00/$80 name bank $C0's code).</summary>
    public ushort Call(int address, ushort accumulator)
    {
        int bank = (address >> 16) & 0xFF;
        int canonical = bank is 0x00 or 0x80 ? 0xC00000 | (address & 0xFFFF) : (address & 0x3FFFFF) | 0xC00000;
        for (int i = 0; i < _routines.Count; i++)
            if (_routines[i].Address == canonical) return _routines[i].Body(accumulator);
        throw new NotSupportedException($"Retail routine ${canonical:X6} is not ported yet.");
    }
}
