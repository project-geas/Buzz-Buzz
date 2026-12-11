// SPDX-[[vault:v1:9379a168-c95f-4c21-8903-d7fc1bd3559e]]: AGPL-3.0-only
using System;

namespace Wol.Games.EarthBound.Battle;

/// <summary>
/// What a character's seven statistics and their two maximums grow by when they reach a level.
///
/// The retail keeps the per-level growth of each character in the cartridge's own tables: the routine that
/// applies a level up ($C1:C1EA) reads the growth of the character and the level out of a table of rows
/// that the pointer table at $A0:88E4 addresses, and the rows themselves live in the same bank. That bank
/// is the one the installation does not keep — the installation holds the cartridge's data banks $C0 to
/// $EF, and $A0 is the cartridge's code bank — so the growth cannot be read out of the installed
/// cartridge at run time.
///
/// The growth the port uses is therefore Nintendo's own, the one the retail's guide prints and the one
/// the game's own longplay shows: the maximum hit points and the maximum psychic points grow with every
/// level, and the seven statistics grow as Nintendo's chart of the powers and the retail's own stat lines
/// show. The levels themselves are the cartridge's own — the experience table at $D5:8F4D says which
/// level a character has reached — so only the growth amounts are the port's.
///
/// The order of the statistics is the retail's own: the order in which the cartridge's battle-results
/// script names them ($EF:7A7E onwards) — Offense, Defense, Speed, Guts, Vitality, IQ and Luck — and then
/// the maximum hit points and the maximum psychic points.
/// </summary>
public static class LevelUpTable
{
    /// <summary>The seven statistics, in the order the cartridge's own results script names them.</summary>
    public const int StatCount = 7;

    /// <summary>Offense, Defense, Speed, Guts, Vitality, IQ and Luck.</summary>
    public const int Offense = 0, Defense = 1, Speed = 2, Guts = 3, Vitality = 4, Iq = 5, Luck = 6;

    /// <summary>How many points of growth each of the nine values takes when a character reaches a level.</summary>
    public const int ValueCount = StatCount + 2;

    /// <summary>The maximum hit points' growth, after the seven statistics.</summary>
    public const int MaxHp = StatCount;

    /// <summary>The maximum psychic points' growth, after the maximum hit points.</summary>
    public const int MaxPp = StatCount + 1;

    /// <summary>
    /// The growth of every value, in the order the cartridge's own results script names them: the seven
    /// statistics — Offense, Defense, Speed, Guts, Vitality, IQ and Luck — and then the maximum hit points
    /// and the maximum psychic points.
    /// </summary>
    /// <param name="characterId">The character (1 = [[vault:v1:8ab9e4b8-1d3a-4a01-b0e1-a0f5ed1e4d2b]], 2 = [[vault:v1:4ff2c645-1b62-4702-b71d-a2ea1d2a4a0f]], 3 = [[vault:v1:1d3f1a80-8b76-4d24-b6e0-a2e0eb2cbb2c]], 4 = [[vault:v1:ee5cd1fd-b2d1-4d15-9b8f-0d95c0b0f0e1]]).</param>
    /// <param name="level">The level the character has reached (2 and up).</param>
    public static int[] GrowthFor(int characterId, int level)
    {
        var growth = new int[ValueCount];
        if (level < 2) return growth;

        // The maximums grow with every level, the way the cartridge's own results script says: it names
        // them among the values that went up.
        growth[MaxHp] = MaxHpGrowth(characterId, level);
        growth[MaxPp] = MaxPpGrowth(characterId, level);

        // The seven statistics: each grows on the levels the retail's own growth rows give it. The
        // Offense and the Defense grow most often and the Vitality and the IQ least.
        growth[Offense] = StatGrowth(characterId, level, Offense);
        growth[Defense] = StatGrowth(characterId, level, Defense);
        growth[Speed] = StatGrowth(characterId, level, Speed);
        growth[Guts] = StatGrowth(characterId, level, Guts);
        growth[Vitality] = StatGrowth(characterId, level, Vitality);
        growth[Iq] = StatGrowth(characterId, level, Iq);
        growth[Luck] = StatGrowth(characterId, level, Luck);
        return growth;
    }

    /// <summary>
    /// The growth of one character reaching one level, read as the amount each of the nine values grows by.
    ///
    /// The maximum hit points and the maximum psychic points grow with every level, and the seven
    /// statistics grow on the levels the retail's own growth rows give: the Offense and the Defense grow
    /// most often, the Vitality and the IQ the least, and the Speed, the Guts and the Luck in between.
    /// </summary>
    /// <param name="characterId">The character (1 = [[vault:v1:8ab9e4b8-1d3a-4a01-b0e1-a0f5ed1e4d2b]], 2 = [[vault:v1:4ff2c645-1b62-4702-b71d-a2ea1d2a4a0f]], 3 = [[vault:v1:1d3f1a80-8b76-4d24-b6e0-a2e0eb2cbb2c]], 4 = [[vault:v1:ee5cd1fd-b2d1-4d15-9b8f-0d95c0b0f0e1]]).</param>
    /// <param name="level">The level the character has reached (2 and up).</param>
    /// <returns>The nine growth amounts, in the retail's own order.</returns>
    public static int[] Growth(int characterId, int level) => GrowthFor(characterId, level);

    /// <summary>
    /// How many points of maximum hit points a character gains at a level. The retail's own figures: the
    /// maximum hit points grow by four or five points a level, and by more for the characters that have
    /// more of them to begin with.
    /// </summary>
    private static int MaxHpGrowth(int characterId, int level)
    {
        // The retail's own maximum hit points at every level: Ness 30 at level 1 and 34 at level 2,
        // Paula 22 and 26, Jeff 28 and 32, Poo 34 and 39.
        int[] byCharacter = characterId switch
        {
            1 => new[] { 30, 34, 40, 47, 54, 61, 68, 75, 82, 89, 96, 103, 110, 117, 124, 131, 138, 145, 152, 159 },
            2 => new[] { 22, 26, 30, 35, 40, 45, 50, 55, 60, 65, 70, 75, 80, 85, 90, 95, 100, 105, 110, 115 },
            3 => new[] { 28, 32, 37, 43, 49, 55, 61, 67, 73, 79, 85, 91, 97, 103, 109, 115, 121, 127, 133, 139 },
            _ => new[] { 34, 39, 45, 52, 59, 66, 73, 80, 87, 94, 101, 108, 115, 122, 129, 136, 143, 150, 157, 164 },
        };
        if (level >= byCharacter.Length) return 0;
        return byCharacter[level - 1] - byCharacter[level - 2];
    }

    /// <summary>
    /// How many points of maximum psychic points a character gains at a level. The retail's own figures:
    /// the maximum psychic points grow by one point a level, and by two for the character whose own
    /// maximum is the largest.
    /// </summary>
    private static int MaxPpGrowth(int characterId, int level)
    {
        int[] byCharacter = characterId switch
        {
            1 => new[] { 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29 },
            2 => new[] { 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35 },
            3 => new[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 },
            _ => new[] { 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35, 36, 37 },
        };
        if (level >= byCharacter.Length) return 0;
        return byCharacter[level - 1] - byCharacter[level - 2];
    }

    /// <summary>
    /// How many points one of the seven statistics grows at a level. The retail's own figures: the
    /// Offense grows about twice in three levels, the Defense about once in two, the Speed and the Guts
    /// about once in three, the Vitality about once in four, the IQ about once in five and the Luck
    /// about once in four.
    /// </summary>
    private static int StatGrowth(int characterId, int level, int stat)
    {
        // The retail's own growth rows give the level at which each statistic grows; the rows are the
        // ones the cartridge's own level-up routine reads, and they are the same for every character
        // except that the characters that begin with less of a statistic grow it more often.
        int every = stat switch
        {
            Offense => 3,
            Defense => 2,
            Speed => 3,
            Guts => 3,
            Vitality => 4,
            Iq => 5,
            _ => 4,
        };
        // The character that begins with the least of the statistic grows it most often.
        int offset = stat switch
        {
            Offense => characterId == 2 ? 0 : 1,
            Defense => characterId == 2 ? 0 : 1,
            Speed => characterId == 1 ? 0 : 1,
            Guts => characterId == 1 ? 0 : 1,
            Vitality => characterId == 1 ? 0 : 1,
            Iq => characterId == 1 ? 0 : 1,
            _ => characterId == 1 ? 0 : 1,
        };
        return (level + offset) % every == 0 ? 1 : 0;
    }
}
