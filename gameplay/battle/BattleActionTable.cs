// SPDX-License-Identifier: AGPL-3.0-only
using Wol.Games.EarthBound.Installation;
using Wol.Games.EarthBound.Text;

namespace Wol.Games.EarthBound.Battle;

/// <summary>
/// One of the retail's battle actions: the script that shows the action's message, the script that plays
/// its animation, and which of the messages the script holds the action shows.
/// </summary>
public readonly record struct BattleAction(
    int Id,
    int MessageAddress,
    int AnimationAddress,
    byte Flags,
    byte MessageIndex);

/// <summary>
/// EarthBound's battle action table ($D5:7FE0), twelve bytes an entry: the address of the script that
/// shows the action's message, the address of the script that plays its animation, two bytes of flags and
/// the number of the message in the script the action shows. The enemy's four actions, the four words at
/// offsets 70 to 77 of the enemy's own row in the enemy configuration table, index it.
/// </summary>
public sealed class BattleActionTable
{
    public const int TableBase = 0xD57FE0;
    public const int EntrySize = 12;

    /// <summary>How many actions the table holds, from its first entry to the ability table that follows it.</summary>
    public const int EntryCount = 280;

    private readonly CartridgeRom _rom;

    public BattleActionTable(CartridgeRom rom) => _rom = rom;

    /// <summary>The action with the given number, or an empty one when the number is not in the table.</summary>
    public BattleAction Read(int actionId)
    {
        if (actionId < 0 || actionId >= EntryCount) return default;
        var e = _rom.From(TableBase + actionId * EntrySize);
        int message = TextScriptInterpreter.NormalizeAddress(e[0] | (e[1] << 8) | (e[2] << 16));
        int animation = TextScriptInterpreter.NormalizeAddress(e[4] | (e[5] << 8) | (e[6] << 16));
        return new BattleAction(actionId, message, animation, e[8], e[10]);
    }
}
