// SPDX-License-Identifier: AGPL-3.0-only
using System.Collections.Generic;
using System.Text;
using Wol.Games.EarthBound.Installation;
using Wol.Games.EarthBound.State;
using Wol.Games.EarthBound.Text;

namespace Wol.Games.EarthBound.Battle;

/// <summary>What a PSI power does, from Nintendo's chart of the powers (guide pages 127 and 128).</summary>
public enum PsiEffectKind
{
    /// <summary>It hurts: the amount is the damage range the chart prints.</summary>
    Damage,

    /// <summary>It restores health: the amount is the recovery range the chart prints.</summary>
    Recovery,

    /// <summary>It cures the party's ailments.</summary>
    Cure,

    /// <summary>It changes an enemy or an ally in some other way.</summary>
    Status,

    /// <summary>It is not a battle power at all: Teleport is used in the overworld.</summary>
    Overworld,
}

/// <summary>
/// The condition a power lays on its target, from the cartridge's own name table and Nintendo's chart of the
/// powers (guide pages 127 and 128).
/// </summary>
public enum PsiStatus
{
    None,
    Flash,
    Shield,
    PsychicShield,
    OffenseUp,
    DefenseDown,
    Hypnosis,
    Magnet,
    Paralysis,
    BrainShock,
}

/// <summary>What a PSI power aims at, from Nintendo's chart of the powers (guide pages 127 and 128).</summary>
public enum PsiTarget
{
    AllEnemies,
    SingleRow,
    SingleEnemy,
    TwoEnemies,
    ThreeEnemies,
    FourEnemies,
    SingleAlly,
    AllAllies,
}

/// <summary>
/// One power's effect: what it does, what it aims at and how much damage or recovery it deals.
/// </summary>
public readonly record struct PsiEffect(
    PsiEffectKind Kind,
    PsiTarget Target,
    int MinAmount,
    int MaxAmount,
    bool FullRecovery);

/// <summary>
/// One PSI ability definition decoded from EarthBound's retail PSI table ($D5:8A50, 15 bytes per entry)
/// and its name table ($D5:8D7A, 25 bytes per entry).
///
/// The cartridge's own code reads the ability entry like this:
/// 0     the name's index in the name table (1 = the "PSI (????)" placeholder the "Special" power carries,
///       2 = "PSI Fire" ... 17 = "Teleport", 18 = the blank slot the character's own "Special" power takes)
/// 1     the level of the power: 1 alpha, 2 beta, 3 gamma, 4 sigma, 5 omega. Nintendo marks those levels
///       with the Greek letters (page 128 of the guide), and the cartridge's own font holds them: the mark
///       <see cref="TierMark"/> gives is the character that draws the right one.
/// 2-3   the action code ($0201, $0302, $0204, $0202, $0108)
/// 4     the ability's own id in the retail tables, 10 to 61 (PSI Shield's and Offense's are out of order)
/// 5     unused, zero in every entry
/// 6-8   the three bytes the retail code picks per character: $C4:5ECE reads offset 6 for character 1,
///       offset 7 for character 2 and offset 8 for character 4, and compares the byte with the character's
///       level at $99D3,X. They are the levels at which the character learns the power; zero means the
///       character never learns it.
/// 9     the power level (9, 11, 13 and 15 for the four levels)
/// 10    the ability's category
/// 11-13 a pointer to the ability's own battle script ($EF:4E20 onwards)
/// 14    unused, zero in every entry
///
/// The fifty-two entries run from $D5:8A5F to $D5:8D5C; the entry before them and the one after them are zero.
/// The last of them is Teleport's second tier, which the cartridge holds as a row of its own.
/// </summary>
public readonly record struct PsiConfig(
    int Id,
    string Name,
    byte NameIndex,
    byte Tier,
    ushort BattleAction,
    byte PowerLevel,
    byte RetailId,
    byte CharacterOneLevel,
    byte CharacterTwoLevel,
    byte CharacterFourLevel,
    int PpCost,
    PsiEffect Effect);

/// <summary>
/// One power of the retail's PSI lists: the name the cartridge gives it, the marks of the levels of it the
/// character has learned, and the ability row of the highest level of it they have learned — the level the
/// retail uses when the power is used.
/// </summary>
public sealed class PsiPower
{
    /// <summary>The name of the power, as the retail's lists write it.</summary>
    public string Name { get; }

    /// <summary>The marks of the levels of the power the character has learned, in the order of the levels.</summary>
    public string Marks { get; }

    /// <summary>The ability row of the highest level of the power the character has learned.</summary>
    public int Row { get; }

    public PsiPower(string name, string marks, int row)
    {
        Name = name;
        Marks = marks;
        Row = row;
    }
}
/// <summary>
/// Reads EarthBound's 52 retail PSI ability definitions, their names, their PP costs and the levels at
/// which each of the party members learns them directly from the installed cartridge.
/// </summary>
public sealed class PsiTable
{
    public const int AbilityTable = 0xD58A50;
    public const int AbilityStride = 15;
    public const int AbilityCount = 52;

    public const int NameTable = 0xD58D7A;
    public const int NameStride = 25;
    public const int NameCount = 18;

    /// <summary>The name slot the "Special" power carries: the "PSI (????)" placeholder the cartridge holds.</summary>
    public const int SpecialPowerNameIndex = 1;

    /// <summary>The name slot the character's own "Special" power takes; the name itself is the character's.</summary>
    public const int SpecialNameIndex = 18;

    /// <summary>The name slot of Teleport, the one power the chart says is not a battle power.</summary>
    public const int TeleportNameIndex = 17;

    // The name slots the cartridge's name table holds the powers that lay a condition in.
    public const int FlashNameIndex = 5;
    public const int ShieldNameIndex = 9;
    public const int PsychicShieldNameIndex = 10;
    public const int OffenseUpNameIndex = 11;
    public const int DefenseDownNameIndex = 12;
    public const int HypnosisNameIndex = 13;
    public const int MagnetNameIndex = 14;
    public const int ParalysisNameIndex = 15;
    public const int BrainShockNameIndex = 16;

    /// <summary>
    /// The PP table: one twelve-byte row a power, its fourth byte the cost. The retail code reads the cost
    /// at $D57B68 + 12 x (the ability's own id) + 3, so the rows are addressed by that id and not by the
    /// ability table's own order.
    /// </summary>
    public const int PpTable = 0xD57B68;
    public const int PpStride = 12;
    public const int PpCostOffset = 3;

    /// <summary>
    /// The first byte of a PP table row says which group the power's target is in: zero for the powers that
    /// aim at the enemies, one for the powers that aim at the party.
    /// </summary>
    public const int PpTargetGroupOffset = 0;

    /// <summary>The second byte of a PP table row says which target of that group the power aims at.</summary>
    public const int PpTargetSlotOffset = 1;

    /// <summary>
    /// The retail's own wording for what a power aims at: ten strings of twenty bytes each at $C3:F124. The
    /// first five are the enemies' — "To enemy", "To one enemy", "to One Enemy", "To row of foes" and "To all
    /// enemies" — and the last five are the party's — "himself", "To one of us", "to One Friend" and "To all
    /// of us" twice. The retail code reads the PP table's row and adds twenty times its second byte and a
    /// hundred times its first byte to the table's first address ($C1:C93F).
    /// </summary>
    public const int TargetTextTable = 0xC3F124;
    public const int TargetTextStride = 20;
    public const int TargetTextCount = 10;

    /// <summary>The number of target words in each group of the retail's target table.</summary>
    public const int TargetTextPerGroup = 5;

    /// <summary>
    /// The retail's four kinds of PSI, at $C3:F090: "Offense", "Recover", "Assist" and "Other". The ability
    /// table's action code says which kind a power is: its low byte is a bit — 1 offense, 2 recover, 4 assist
    /// and 8 other — and the four kinds are the groups the retail's own screen lists them in.
    /// </summary>
    public const int CategoryNameTable = 0xC3F090;
    public const int CategoryNameStride = 8;
    public const int CategoryCount = 4;

    /// <summary>The retail's "PP Cost:" label, at $C3:F11C.</summary>
    public const int PpCostLabelText = 0xC3F11C;
    public const int PpCostLabelLength = 8;

    /// <summary>
    /// The retail's mark for the level of a power: the five bytes the cartridge keeps at $C3:F112, one for
    /// each of the five levels. The retail's own list code ($C1:CA06) reads the byte and prints it after the
    /// name of the power, and the retail's text printer takes the byte as a character ($C4:3E6B: the code
    /// less $50, masked), so the marks are the characters the cartridge's own font draws at those codes.
    /// </summary>
    public const int TierMarkTable = 0xC3F112;
    public const int TierMarkStride = 2;
    public const int TierMarkCount = 5;

    /// <summary>
    /// The name slot of PSI Thunder, the one power the retail words its target by hand: the name table at
    /// $D5:8D7A holds "PSI (????)" in slot one, "PSI Fire" in two, "PSI Freeze" in three and "PSI Thunder" in
    /// four.
    /// </summary>
    public const int ThunderNameIndex = 4;


    /// <summary>
    /// Nintendo's chart of the powers (guide pages 127 and 128): what each power does, what it aims at, how much
    /// damage or recovery it deals, and which of Ness, Paula and Poo can use it. The chart's "USED BY" marks
    /// are a bit per character: bit 0 Ness (character 1), bit 1 Paula (character 2), bit 3 Poo (character 4).
    ///
    /// The cartridge's own gate bytes say the same for 46 of the 52 tiers. The two Starstorm tiers are the
    /// ones the cartridge leaves empty: the chart gives them to Poo, so Poo has them from the start.
    /// </summary>
    private static readonly (PsiEffect Effect, byte Users)[] Chart =
    {
        (new PsiEffect(PsiEffectKind.Damage, PsiTarget.AllEnemies, 50, 50, false), 1),                        //  1 PSI "Special" alpha (about 50 points of damage each)
        (new PsiEffect(PsiEffectKind.Damage, PsiTarget.AllEnemies, 180, 180, false), 1),                        //  2 PSI "Special" beta (about 180 points of damage each)
        (new PsiEffect(PsiEffectKind.Damage, PsiTarget.AllEnemies, 320, 320, false), 1),                        //  3 PSI "Special" gamma (about 320 points of damage each)
        (new PsiEffect(PsiEffectKind.Damage, PsiTarget.AllEnemies, 640, 640, false), 1),                        //  4 PSI "Special" omega (about 640 points of damage each)
        (new PsiEffect(PsiEffectKind.Damage, PsiTarget.SingleRow, 80, 80, false), 2),                                                                                //  5 PSI Fire alpha (about 80 points of damage to a row of foes)
        (new PsiEffect(PsiEffectKind.Damage, PsiTarget.SingleRow, 160, 160, false), 2),                                                                                //  6 PSI Fire beta (about 160 points of damage to a row of foes)
        (new PsiEffect(PsiEffectKind.Damage, PsiTarget.SingleRow, 240, 240, false), 2),                                                                                //  7 PSI Fire gamma (about 240 points of damage to a row of foes)
        (new PsiEffect(PsiEffectKind.Damage, PsiTarget.SingleRow, 320, 320, false), 2),                                                                                //  8 PSI Fire omega (about 320 points of damage to a row of foes)
        (new PsiEffect(PsiEffectKind.Damage, PsiTarget.SingleEnemy, 180, 180, false), 10),                        //  9 PSI Freeze alpha (about 180 points of damage to one enemy)
        (new PsiEffect(PsiEffectKind.Damage, PsiTarget.SingleEnemy, 360, 360, false), 10),                        // 10 PSI Freeze beta (about 360 points of damage to one enemy)
        (new PsiEffect(PsiEffectKind.Damage, PsiTarget.SingleEnemy, 540, 540, false), 10),                        // 11 PSI Freeze gamma (about 540 points of damage to one enemy)
        (new PsiEffect(PsiEffectKind.Damage, PsiTarget.SingleEnemy, 720, 720, false), 2),                        // 12 PSI Freeze omega (about 720 points of damage to one enemy)
        (new PsiEffect(PsiEffectKind.Damage, PsiTarget.SingleEnemy, 120, 120, false), 10),                                                                                // 13 PSI Thunder alpha (about 120 points of damage to one enemy)
        (new PsiEffect(PsiEffectKind.Damage, PsiTarget.SingleEnemy, 120, 120, false), 10),                                                                                // 14 PSI Thunder beta (about 120 points of damage to one enemy, twice)
        (new PsiEffect(PsiEffectKind.Damage, PsiTarget.SingleEnemy, 200, 200, false), 10),                                                                                // 15 PSI Thunder gamma (about 200 points of damage to one enemy, three times)
        (new PsiEffect(PsiEffectKind.Damage, PsiTarget.SingleEnemy, 200, 200, false), 10),                                                                                // 16 PSI Thunder omega (about 200 points of damage to one enemy, four times)
        (new PsiEffect(PsiEffectKind.Status, PsiTarget.AllEnemies, 0, 0, false), 1),                          // 17 PSI Flash alpha
        (new PsiEffect(PsiEffectKind.Status, PsiTarget.AllEnemies, 0, 0, false), 1),                          // 18 PSI Flash beta
        (new PsiEffect(PsiEffectKind.Status, PsiTarget.AllEnemies, 0, 0, false), 1),                          // 19 PSI Flash gamma
        (new PsiEffect(PsiEffectKind.Status, PsiTarget.AllEnemies, 0, 0, false), 1),                          // 20 PSI Flash omega
        (new PsiEffect(PsiEffectKind.Damage, PsiTarget.AllEnemies, 360, 360, false), 8),                        // 21 PSI Starstorm alpha (about 360 points of damage to each enemy)
        (new PsiEffect(PsiEffectKind.Damage, PsiTarget.AllEnemies, 720, 720, false), 8),                        // 22 PSI Starstorm omega (about 720 points of damage to each enemy)
        (new PsiEffect(PsiEffectKind.Recovery, PsiTarget.SingleAlly, 100, 100, false), 9),                     // 23 Lifeup alpha (restores 100 HP to one person)
        (new PsiEffect(PsiEffectKind.Recovery, PsiTarget.SingleAlly, 300, 300, false), 9),                     // 24 Lifeup beta (restores 300 HP to one person)
        (new PsiEffect(PsiEffectKind.Recovery, PsiTarget.SingleAlly, 0, 0, true), 9),                         // 25 Lifeup gamma (completely restores the HP of one person)
        (new PsiEffect(PsiEffectKind.Recovery, PsiTarget.AllAllies, 400, 400, false), 1),                      // 26 Lifeup omega (restores 400 HP to everyone)
        (new PsiEffect(PsiEffectKind.Cure, PsiTarget.SingleAlly, 0, 0, false), 9),                            // 27 Heal alpha
        (new PsiEffect(PsiEffectKind.Cure, PsiTarget.SingleAlly, 0, 0, false), 9),                            // 28 Heal beta
        (new PsiEffect(PsiEffectKind.Cure, PsiTarget.SingleAlly, 0, 0, false), 9),                            // 29 Heal gamma
        (new PsiEffect(PsiEffectKind.Cure, PsiTarget.SingleAlly, 0, 0, false), 9),                            // 30 Heal omega
        (new PsiEffect(PsiEffectKind.Status, PsiTarget.SingleAlly, 0, 0, false), 9),                          // 31 Shield alpha
        (new PsiEffect(PsiEffectKind.Status, PsiTarget.AllAllies, 0, 0, false), 9),                            // 32 Shield sigma
        (new PsiEffect(PsiEffectKind.Status, PsiTarget.SingleAlly, 0, 0, false), 8),                          // 33 Shield beta
        (new PsiEffect(PsiEffectKind.Status, PsiTarget.AllAllies, 0, 0, false), 8),                            // 34 Shield omega
        (new PsiEffect(PsiEffectKind.Status, PsiTarget.SingleAlly, 0, 0, false), 2),                          // 35 Psychic Shield alpha
        (new PsiEffect(PsiEffectKind.Status, PsiTarget.AllAllies, 0, 0, false), 2),                            // 36 Psychic Shield sigma
        (new PsiEffect(PsiEffectKind.Status, PsiTarget.SingleAlly, 0, 0, false), 2),                          // 37 Psychic Shield beta
        (new PsiEffect(PsiEffectKind.Status, PsiTarget.AllAllies, 0, 0, false), 2),                            // 38 Psychic Shield omega
        (new PsiEffect(PsiEffectKind.Status, PsiTarget.SingleAlly, 0, 0, false), 2),                          // 39 Offense Up alpha
        (new PsiEffect(PsiEffectKind.Status, PsiTarget.AllAllies, 0, 0, false), 2),                            // 40 Offense Up omega
        (new PsiEffect(PsiEffectKind.Status, PsiTarget.SingleEnemy, 0, 0, false), 2),                         // 41 Defense Down alpha
        (new PsiEffect(PsiEffectKind.Status, PsiTarget.AllEnemies, 0, 0, false), 2),                           // 42 Defense Down omega
        (new PsiEffect(PsiEffectKind.Status, PsiTarget.SingleEnemy, 0, 0, false), 1),                         // 43 Hypnosis alpha
        (new PsiEffect(PsiEffectKind.Status, PsiTarget.AllEnemies, 0, 0, false), 1),                           // 44 Hypnosis omega
        (new PsiEffect(PsiEffectKind.Status, PsiTarget.SingleEnemy, 0, 0, false), 10),                         // 45 PSI Magnet alpha
        (new PsiEffect(PsiEffectKind.Status, PsiTarget.AllEnemies, 0, 0, false), 10),                          // 46 PSI Magnet omega
        (new PsiEffect(PsiEffectKind.Status, PsiTarget.SingleEnemy, 0, 0, false), 1),                         // 47 Paralysis alpha
        (new PsiEffect(PsiEffectKind.Status, PsiTarget.AllEnemies, 0, 0, false), 1),                           // 48 Paralysis omega
        (new PsiEffect(PsiEffectKind.Status, PsiTarget.SingleEnemy, 0, 0, false), 8),                         // 49 Brain Shock alpha
        (new PsiEffect(PsiEffectKind.Status, PsiTarget.AllEnemies, 0, 0, false), 8),                           // 50 Brain Shock omega
        (new PsiEffect(PsiEffectKind.Overworld, PsiTarget.AllAllies, 0, 0, false), 9),                         // 51 Teleport alpha
        (new PsiEffect(PsiEffectKind.Overworld, PsiTarget.AllAllies, 0, 0, false), 9),                         // 52 Teleport beta
    };

    private readonly CartridgeRom _rom;
    private readonly CompressedText _compressed;

    public PsiTable(CartridgeRom rom)
    {
        _rom = rom;
        _compressed = new CompressedText(rom);
    }

    public string ReadName(int nameIndex)
    {
        if (nameIndex <= 0 || nameIndex > NameCount) return "PSI";
        var bytes = _rom.From(NameTable + (nameIndex - 1) * NameStride);
        var sb = new StringBuilder(NameStride);
        for (int i = 0; i < NameStride; i++)
        {
            byte b = bytes[i];
            if (b == 0) break;
            // The cartridge's own font holds the space to the tilde at $50 to $AF; $B0 and up are the
            // game's own symbols, which have no letter to print.
            if (b >= 0x50 && b < 0xB0) sb.Append((char)(b - 0x30));
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>The Greek letter Nintendo marks the level of a power with.</summary>
    /// <summary>
    /// Which condition a power lays on its target. The cartridge's own name table says which power is which:
    /// "PSI Flash" (5), "Shield" (9), "PSI Shield" (10), "Offense up" (11), "Defense down" (12), "Hypnosis"
    /// (13), "PSI Magnet" (14), "Paralysis" (15) and "Brainshock" (16).
    /// </summary>
    public PsiStatus StatusOf(PsiConfig psi) => psi.NameIndex switch
    {
        FlashNameIndex => PsiStatus.Flash,
        ShieldNameIndex => PsiStatus.Shield,
        PsychicShieldNameIndex => PsiStatus.PsychicShield,
        OffenseUpNameIndex => PsiStatus.OffenseUp,
        DefenseDownNameIndex => PsiStatus.DefenseDown,
        HypnosisNameIndex => PsiStatus.Hypnosis,
        MagnetNameIndex => PsiStatus.Magnet,
        ParalysisNameIndex => PsiStatus.Paralysis,
        BrainShockNameIndex => PsiStatus.BrainShock,
        _ => PsiStatus.None,
    };

    /// <summary>
    /// The PP a power costs. The retail code reads the cost at $D57B68 + 12 x (the ability's own id) + 3,
    /// so the row is the one the ability's own id names and not the one its place in the table names.
    /// </summary>
    public int ReadPpCost(int row) => _rom.From(PpTable + Read(row).RetailId * PpStride + PpCostOffset)[0];

    /// <summary>
    /// The kind of power a row is: 0 offense, 1 recover, 2 assist, 3 other. The ability table's action code
    /// carries the kind in its low byte — 1, 2, 4 and 8 for the four kinds — and those are the groups the
    /// retail's own screen lists the powers in.
    /// </summary>
    public int CategoryOf(int row)
    {
        if (row <= 0 || row > AbilityCount) return 0;
        int kind = Read(row).BattleAction & 0xFF;
        return kind switch
        {
            2 => 1,
            4 => 2,
            8 => 3,
            _ => 0,
        };
    }

    /// <summary>The retail's name of the kind of power: "Offense", "Recover", "Assist" or "Other".</summary>
    public string CategoryName(int category) =>
        category < 0 || category >= CategoryCount
            ? ""
            : RetailString(CategoryNameTable + category * CategoryNameStride, CategoryNameStride);

    /// <summary>
    /// The retail's own wording for what a power aims at, read out of the cartridge. The PP table's row gives
    /// the group — the powers that aim at the enemies or the ones that aim at the party — and the slot inside
    /// it; the words themselves are at $C3:F124. PSI Thunder is the one power the retail words by hand: its
    /// own text is the table's first word, "To enemy" ($C1:C8FD).
    /// </summary>
    public string TargetText(int row)
    {
        if (row <= 0 || row > AbilityCount) return "";
        var cfg = Read(row);
        if (cfg.NameIndex == ThunderNameIndex) return TargetTextAt(0);
        var pp = _rom.From(PpTable + cfg.RetailId * PpStride);
        return TargetTextAt(pp[PpTargetGroupOffset] * TargetTextPerGroup + pp[PpTargetSlotOffset]);
    }

    /// <summary>
    /// What the power the given retail id names aims at, read out of the cartridge: the PP table's row
    /// for the power gives the target word, and the retail's own list code reads it the same way
    /// ($C1:C93F: twenty times the second byte and a hundred times the first, added to the table's
    /// first address).
    /// </summary>
    private PsiTarget TargetOf(byte retailId, byte nameIndex)
    {
        // PSI Thunder is the one power the retail words by hand: its target is the table's first word,
        // "To enemy" ($C1:C8FD).
        if (nameIndex == ThunderNameIndex) return PsiTarget.SingleEnemy;
        var pp = _rom.From(PpTable + retailId * PpStride);
        string word = TargetTextAt(pp[PpTargetGroupOffset] * TargetTextPerGroup + pp[PpTargetSlotOffset]);
        return word switch
        {
            "To enemy" => PsiTarget.SingleEnemy,
            "To one enemy" => PsiTarget.SingleEnemy,
            "To row of foes" => PsiTarget.SingleRow,
            "To all enemies" => PsiTarget.AllEnemies,
            "himself" => PsiTarget.SingleAlly,
            "To one of us" => PsiTarget.SingleAlly,
            "To all of us" => PsiTarget.AllAllies,
            _ => PsiTarget.SingleEnemy,
        };
    }

    /// <summary>One of the retail's ten target words.</summary>
    public string TargetTextAt(int index) =>
        index < 0 || index >= TargetTextCount
            ? ""
            : RetailString(TargetTextTable + index * TargetTextStride, TargetTextStride);

    /// <summary>The retail's "PP Cost:" label.</summary>
    public string PpCostLabel() => RetailString(PpCostLabelText, PpCostLabelLength);

    /// <summary>
    /// The retail's mark for the level of a power, read out of the cartridge: the byte the retail's own list
    /// code prints after the name. The retail's text printer takes a character code to a glyph the way the
    /// printer does ($C4:3E6B: the code less $50, masked), so the mark is the character at that place in the
    /// font, and the game's own font holds the Greek letters alpha, beta, gamma, sigma and omega there. The
    /// character returned here is the one that picks that glyph out of the font.
    /// </summary>
    public string TierMark(byte tier)
    {
        if (tier < 1 || tier > TierMarkCount) return "";
        byte code = _rom.From(TierMarkTable + (tier - 1) * TierMarkStride)[0];
        return ((char)(((code - 0x50) & 0x7F) + 0x20)).ToString();
    }

    /// <summary>
    /// The name of a power as the retail's PSI lists show it: the name from the name table and the mark of
    /// the level after it.
    /// </summary>
    public string ListName(int row)
    {
        if (row <= 0 || row > AbilityCount) return "";
        var cfg = Read(row);
        return ReadName(cfg.NameIndex) + TierMark(cfg.Tier);
    }

    /// <summary>
    /// The powers of one kind the character has learned, one entry for each power: the retail's list writes the
    /// name of a power once and a mark for each level of it the character has learned after it, so a power the
    /// character has learned at two levels is one row with two marks and not two rows. The "Special" power is the
    /// one the cartridge names for the player's favourite thing, so its name is given here.
    /// </summary>
    public List<PsiPower> LearnedPowers(CharacterState ch, int kind, string specialName)
    {
        var names = new List<string>();
        var levels = new List<List<(byte Tier, int Row)>>();
        foreach (int row in ch.LearnedPsi)
        {
            if (CategoryOf(row) != kind) continue;
            var cfg = Read(row);
            int existing = -1;
            for (int i = 0; i < names.Count; i++)
                if (Read(levels[i][0].Row).NameIndex == cfg.NameIndex) { existing = i; break; }
            if (existing < 0)
            {
                names.Add(cfg.NameIndex == SpecialPowerNameIndex ? $"PSI {specialName}" : ReadName(cfg.NameIndex));
                levels.Add(new List<(byte, int)> { (cfg.Tier, row) });
                continue;
            }
            levels[existing].Add((cfg.Tier, row));
        }

        var powers = new List<PsiPower>(names.Count);
        for (int i = 0; i < names.Count; i++)
        {
            levels[i].Sort((a, b) => a.Tier.CompareTo(b.Tier));
            string marks = "";
            foreach (var level in levels[i]) marks += TierMark(level.Tier);
            var best = levels[i][^1];
            powers.Add(new PsiPower(names[i], marks, best.Row));
        }
        return powers;
    }

    /// <summary>Reads one of the cartridge's own null-terminated words.</summary>
    private string RetailString(int address, int maxLength)
    {
        var bytes = _rom.From(address);
        var sb = new StringBuilder(maxLength);
        for (int i = 0; i < maxLength; i++)
        {
            byte b = bytes[i];
            if (b == 0) break;
            // The cartridge's own font holds the space to the tilde at $50 to $AF; $B0 and up are the
            // game's own symbols, which have no letter to print.
            if (b >= 0x50 && b < 0xB0) sb.Append((char)(b - 0x30));
        }
        return sb.ToString();
    }

    /// <summary>
    /// The action code the ability table gives the recovery and cure powers, Life-Up and Heal.
    /// </summary>
    public const ushort RecoveryAction = 0x0302;

    /// <summary>
    /// The action code the ability table gives Teleport, the one power the overworld uses.
    /// </summary>
    public const ushort OverworldAction = 0x0108;

    /// <summary>
    /// Whether the power can be used outside a battle. The ability table's action code (bytes 2 and 3) is
    /// $0201 for the damaging powers, $0202 for PSI Magnet and $0204 for the status powers, so the three
    /// powers outside that family are the ones the overworld can use: Life-Up and Heal ($0302) and
    /// Teleport ($0108).
    /// </summary>
    public bool IsFieldPower(int row)
    {
        if (row <= 0 || row > AbilityCount) return false;
        ushort action = Read(row).BattleAction;
        return action == RecoveryAction || action == OverworldAction;
    }

    /// <summary>
    /// The powers the character can use outside a battle: one entry for each power, the highest tier of
    /// the power they have learned that the overworld can use, in the order the ability table holds them.
    /// </summary>
    public List<int> FieldPowers(CharacterState ch)
    {
        var rows = new List<int>();
        foreach (int row in ch.LearnedPsi)
        {
            if (!IsFieldPower(row)) continue;
            var cfg = Read(row);
            int existing = -1;
            for (int i = 0; i < rows.Count; i++)
                if (Read(rows[i]).NameIndex == cfg.NameIndex) { existing = i; break; }
            if (existing < 0) rows.Add(row);
            else if (Read(rows[existing]).Tier < cfg.Tier) rows[existing] = row;
        }
        rows.Sort();
        return rows;
    }

    /// <summary>
    /// The level at which the given character learns the given power: the cartridge's own gate byte for that
    /// character, or zero when the character never learns it. The two Starstorm tiers are the ones the
    /// cartridge leaves empty; Nintendo's chart gives them to Poo, so Poo has them from the start.
    /// </summary>
    public byte LearnLevel(int row, byte characterId)
    {
        var cfg = Read(row);
        byte gate = characterId switch
        {
            1 => cfg.CharacterOneLevel,
            2 => cfg.CharacterTwoLevel,
            4 => cfg.CharacterFourLevel,
            _ => 0,
        };
        if (gate > 0) return gate;
        if (cfg.Effect.Kind == PsiEffectKind.Overworld) return 0;
        bool anyGate = cfg.CharacterOneLevel > 0 || cfg.CharacterTwoLevel > 0 || cfg.CharacterFourLevel > 0;
        if (!anyGate && (ChartUsers(row) & CharacterBit(characterId)) != 0) return 1;
        return 0;
    }

    /// <summary>The bit Nintendo's chart's "USED BY" column keeps for the given character.</summary>
    public static byte CharacterBit(byte characterId) => characterId is >= 1 and <= 4 ? (byte)(1 << (characterId - 1)) : (byte)0;

    /// <summary>The characters Nintendo's chart gives the given power to.</summary>
    public byte ChartUsers(int row) => row >= 1 && row <= AbilityCount ? Chart[row - 1].Users : (byte)0;

    /// <summary>
    /// Teaches the character every power they have learned by their own level: the powers the cartridge's
    /// gate bytes give them, and the powers the chart gives them where the cartridge holds no gate at all.
    /// </summary>
    public void TeachPowers(CharacterState ch)
    {
        for (int row = 1; row <= AbilityCount; row++)
        {
            byte level = LearnLevel(row, ch.Id);
            if (level > 0 && level <= ch.Level && !ch.LearnedPsi.Contains(row))
                ch.LearnedPsi.Add(row);
        }
    }

    /// <summary>
    /// The retail's own description of the power, read from the ability's own script: the ability table holds
    /// the script's address in bytes 11 to 13, and the script is the text the cartridge shows when the power
    /// is described. The script may point at a string the cartridge keeps in bank $C5 (the opcode $08 and a
    /// three-byte address), and it may call the compressed text tables ($15, $16 and $17).
    ///
    /// The scripts are written for the battle screen, so the description reads the character who used the power
    /// as the name of the party member the script names.
    /// </summary>
    public List<string> Description(int psiId, string actorName)
    {
        var lines = new List<string>();
        if (psiId <= 0 || psiId > AbilityCount) return lines;
        var entry = _rom.From(AbilityTable + psiId * AbilityStride);
        int pointer = entry[11] | (entry[12] << 8) | (entry[13] << 16);
        if (pointer == 0) return lines;

        var line = new StringBuilder();
        int at = pointer;
        while (true)
        {
            byte b = _rom.From(at)[0];
            at++;
            if (b == 0x02) break;                                   // the end of the script
            if (b == 0x00 || b == 0x01)                            // a line break
            {
                if (line.Length > 0) lines.Add(line.ToString());
                line.Clear();
                continue;
            }
            if (b == 0x08)                                          // the text the cartridge keeps at an address
            {
                var address = _rom.From(at);
                int target = Normalize(address[0] | (address[1] << 8) | (address[2] << 16));
                at += 4;                                            // the pointer's fourth byte is unused
                ReadPiece(target, actorName, line, lines);
                continue;
            }
            if (b is 0x15 or 0x16 or 0x17)                          // a compressed word
            {
                byte index = _rom.From(at)[0];
                at++;
                line.Append(_compressed.Decode(b - 0x15, index));
                continue;
            }
            if (b == 0x1C)                                          // the name of the party member the script names
            {
                at++;
                line.Append(actorName);
                continue;
            }
            if (b >= 0x50 && b < 0xB0) line.Append((char)(b - 0x30));
        }
        if (line.Length > 0) lines.Add(line.ToString());
        return lines;
    }

    /// <summary>
    /// Reads the text the cartridge keeps at an address into the line being read. The piece runs to the byte
    /// that ends it, and it holds line breaks of its own: the null byte is one of them, so the words that
    /// follow it stand on the next line. What follows the piece in the script carries on the piece's last
    /// line, the way the retail's own screen shows it.
    /// </summary>
    private void ReadPiece(int address, string actorName, StringBuilder line, List<string> lines)
    {
        if (address == 0) return;
        int at = address;
        while (true)
        {
            byte b = _rom.From(at)[0];
            at++;
            if (b == 0x02) break;                                   // the end of the piece
            if (b == 0x00)                                          // a line break of the piece's own
            {
                if (line.Length > 0) lines.Add(line.ToString());
                line.Clear();
                continue;
            }
            if (b is 0x15 or 0x16 or 0x17)
            {
                byte index = _rom.From(at)[0];
                at++;
                line.Append(_compressed.Decode(b - 0x15, index));
                continue;
            }
            if (b == 0x1C)
            {
                at++;                                               // the operand of the code
                line.Append(actorName);
                continue;
            }
            if (b >= 0x50 && b < 0xB0) line.Append((char)(b - 0x30));
        }
    }

    /// <summary>Turns one of the cartridge's three-byte pointers into a CPU address.</summary>
    private static int Normalize(int address)
    {
        if (address == 0) return 0;
        int bank = (address >> 16) & 0xFF;
        if (bank < 0x40) bank |= 0xC0;
        return (bank << 16) | (address & 0xFFFF);
    }

    /// <summary>
    /// Whether the power is one of the retail "power shields", the tiers that deal the blocked damage back to
    /// the enemy. The cartridge's own text says so: Shield beta and omega "Cuts damage in half and some of the
    /// blocked damage is dealt back to the enemy", and Psychic Shield beta and omega "reflects an enemy's PSI
    /// attack back at the attacker".
    /// </summary>
    public bool IsPowerShield(PsiConfig psi) =>
        StatusOf(psi) is PsiStatus.Shield or PsiStatus.PsychicShield && psi.Tier is 2 or 5;

    /// <summary>
    /// The conditions a Heal tier cures, from the cartridge's own text for the power: alpha "Cures a cold,
    /// sunstroke or sleep conditions", beta "also cures poisonings, nausea, feeling strange and uncontrollable
    /// crying", gamma "also cures being diamondized and paralysis", and omega the same again.
    ///
    /// The retail names ten conditions for its status screen ($C4:5B70: Unconscious, Diamondized, Paralyzed,
    /// Nauseous, Poisoned, Sunstroke, Sniffling, Mashroomized, Possessed and Homesick), and the words of the
    /// cartridge's own text pick out the ones they name: a cold is the Sniffling (the retail calls it that,
    /// and Nintendo's chart of the powers shows the sniffles after a battle with the Li'l UFOs), a sunstroke
    /// is the Sunstroke, a poisoning the Poisoned, the nausea the Nauseous, the numbness the Paralyzed and
    /// the diamondizing the Diamondized. The other three words of the text — sleep, feeling strange and
    /// uncontrollable crying — are conditions of a battle, which the retail names in its own battle lines
    /// ("@<name> could not stop crying!", "@<name> began to feel strange!"), and they have no name among the
    /// ten, so the port cannot cure them.
    /// </summary>
    public List<StatusAilment> HealCures(byte tier)
    {
        var cures = new List<StatusAilment>
        {
            StatusAilment.Sniffling,   // a cold
            StatusAilment.Sunstroke,
        };
        if (tier >= 2)
        {
            cures.Add(StatusAilment.Poisoned);
            cures.Add(StatusAilment.Nauseous);
        }
        if (tier >= 3)
        {
            cures.Add(StatusAilment.Diamondized);
            cures.Add(StatusAilment.Paralyzed);
        }
        return cures;
    }

    /// <summary>
    /// Whether a Heal tier revives the unconscious: the cartridge's text for gamma says "It also revives a
    /// friend who has become unconscious, though HP is not maxed out".
    /// </summary>
    public bool HealRevives(byte tier) => tier >= 3;

    /// <summary>
    /// Whether a Heal tier maxes the hit points of the one it revives: the cartridge's text for omega says
    /// "it completely maxes out that person's HP when revived".
    /// </summary>
    public bool HealMaxesHp(byte tier) => tier >= 5;

    public PsiConfig Read(int psiId)
    {
        if (psiId <= 0 || psiId > AbilityCount) return default;
        var e = _rom.From(AbilityTable + psiId * AbilityStride);
        byte nameIdx = e[0];
        byte tier = e[1];
        ushort action = (ushort)(e[2] | (e[3] << 8));
        byte powerLevel = e[9];
        byte retailId = e[4];
        byte characterOne = e[6];
        byte characterTwo = e[7];
        byte characterFour = e[8];
        string baseName = ReadName(nameIdx);
        var (effect, _) = Chart[psiId - 1];
        int ppCost = _rom.From(PpTable + retailId * PpStride + PpCostOffset)[0];
        // What the power aims at is the cartridge's own: the PP table's row for the power names the
        // target out of the retail's own ten target words ($C3:F124), and the retail's list code reads
        // it the same way. The chart of the powers says the same thing for most of the powers, but the
        // cartridge's own words are what the port uses.
        effect = effect with { Target = TargetOf(retailId, nameIdx) };
        return new PsiConfig(psiId, baseName, nameIdx, tier, action, powerLevel, retailId,
            characterOne, characterTwo, characterFour, ppCost, effect);
    }
}
