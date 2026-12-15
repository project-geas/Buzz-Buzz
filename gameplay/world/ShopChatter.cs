// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using Wol.Games.EarthBound.Installation;
using Wol.Games.EarthBound.Text;

namespace Wol.Games.EarthBound.World;

/// <summary>
/// EarthBound's shop chatter: the lines the shopkeeper says.
///
/// The cartridge keeps the lines in a table at <c>$C5:00E1</c>, one entry a line, and each entry is an event
/// flag and the address of the script that says the line: <c>06 <flag byte> 01 <three-byte address></c>. The
/// game sets the flags as the player goes about — they are the flags the area-entry scripts raise — and the
/// shopkeeper says the line of the first entry whose flag is set.
///
/// The lines themselves are the cartridge's own text: "Hello. May I help you?", "Hello there!", "Hey dudes!
/// It's summer!", "Hello, may I take your order?", "C'mon in!", "Hi! Welcome to my store.", "So, where's your
/// mom and dad?", "We've got some really spectacular things!", "We serve water, rice gruel and those sorts of
/// things.", "Welcome, welcome! Ach, the heat! Is your body okay?" and the rest.
///
/// The player's own shop script (<c>$C5:D389</c>) chooses one of the lines: it picks a section at random and
/// the engine walks that section's table. The section the script names is the one the port reads, and the
/// table it walks is the one below.
/// </summary>
public sealed class ShopChatter
{
    /// <summary>The table of the shopkeeper's lines.</summary>
    public const int TableAddress = 0xC500E1;

    /// <summary>The size of one entry: the flag byte, the marker and the address of the script.</summary>
    public const int EntrySize = 7;

    /// <summary>One line: the event flag it answers to and the script that says it.</summary>
    public readonly record struct Line(int Flag, int ScriptAddress, int Section);

    private readonly CartridgeRom _rom;

    public ShopChatter(CartridgeRom rom) => _rom = rom;

    /// <summary>The lines the table holds, in the order the cartridge keeps them.</summary>
    public List<Line> Lines()
    {
        var lines = new List<Line>();
        var data = _rom.From(TableAddress);
        for (int i = 0; i + EntrySize <= data.Length; i += EntrySize)
        {
            if (data[i] != 0x06) break;
            int flag = data[i + 1];
            // The byte after the flag is the *section* the line belongs to, not a marker: the table
            // holds two sections, the first with eighteen lines and the second with eight.
            int section = data[i + 2];
            int address = TextScriptInterpreter.NormalizeAddress(data[i + 3] | (data[i + 4] << 8) | (data[i + 5] << 16));
            lines.Add(new Line(flag, address, section));
        }
        return lines;
    }

    /// <summary>
    /// The line the shopkeeper says: the first one of the first section whose flag the game has set, and
    /// if that section has none, the first one of the next section.
    ///
    /// The retail's own shop script ($C5:D389) walks the sections in order: it tries the first section and,
    /// when no flag in it is set, moves on to the next. The port read only the first section, so a player
    /// whose flags were all in the second section heard nothing.
    /// </summary>
    public Line? LineFor(Func<int, bool> isSet)
    {
        var lines = Lines();
        foreach (int section in lines.Select(line => line.Section).Distinct())
            foreach (Line line in lines.Where(line => line.Section == section))
                if (isSet(line.Flag)) return line;
        return null;
    }
}
