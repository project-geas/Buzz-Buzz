// SPDX-License-Identifier: AGPL-3.0-only
using System.Text;
using Wol.Games.EarthBound.Installation;
using Wol.Games.EarthBound.Text;

namespace Wol.Games.EarthBound.Battle;

/// <summary>
/// One enemy definition decoded from EarthBound's retail Enemy Configuration Table ($D5:9589, 94 bytes per entry).
/// </summary>
public readonly record struct EnemyConfig(
    int Id,
    string Name,
    byte Type,
    byte Gender,
    ushort BattleSprite,
    byte BattlePalette,
    ushort OverworldSprite,
    ushort Hp,
    ushort Pp,
    uint Experience,
    int Money,
    byte Level,
    byte BattleMusic,
    ushort Offense,
    ushort Defense,
    ushort Speed,
    ushort Guts,
    ushort Luck,
    byte ActionOrder,
    ushort Action0,
    ushort Action1,
    ushort Action2,
    ushort Action3,
    byte DropRate,
    byte DropItemId,
    int EncounterTextAddress,
    int DeathTextAddress,
    byte TheFlag = 0,
    byte Unrunnable = 0,
    byte BossFlag = 0,
    byte MissRate = 0,
    ushort FinalAction = 0,
    byte FireWeakness = 0,
    byte FreezeWeakness = 0,
    byte FlashWeakness = 0,
    byte ParalysisWeakness = 0,
    byte HypnosisWeakness = 0,
    byte BrainshockWeakness = 0,
    byte MaxCallCount = 0);

/// <summary>
/// Reads EarthBound's 231 retail enemy definitions directly from the installed cartridge ($D5:9589, stride 94 bytes).
/// </summary>
public sealed class EnemyTable
{
    public const int TableBase = 0xD59589;
    public const int Stride = 94;
    public const int Count = 231;

    private readonly CartridgeRom _rom;

    public CartridgeRom Rom => _rom;

    public EnemyTable(CartridgeRom rom) => _rom = rom;

    public EnemyConfig Read(int enemyId)
    {
        if (enemyId < 0 || enemyId >= Count) return default;
        var e = _rom.From(TableBase + enemyId * Stride);
        var sb = new StringBuilder(25);
        for (int i = 1; i <= 25; i++)
        {
            byte b = e[i];
            if (b == 0) break;
            if (b >= 0x50) sb.Append((char)(b - 0x30));
        }
        byte type = e[27];
        byte gender = e[26];
        ushort battleSprite = (ushort)(e[28] | (e[29] << 8));
        ushort overworldSprite = (ushort)(e[30] | (e[31] << 8));
        ushort hp = (ushort)(e[33] | (e[34] << 8));
        ushort pp = (ushort)(e[35] | (e[36] << 8));
        uint exp = (uint)(e[37] | (e[38] << 8) | (e[39] << 16) | (e[40] << 24));
        // The enemy's prize is in dollars, like the item prices and every other amount the cartridge hands
        // the game; the money the game keeps is in cents.
        int money = (e[41] | (e[42] << 8)) * 100;
        int encounterTxt = TextScriptInterpreter.NormalizeAddress(e[45] | (e[46] << 8) | (e[47] << 16));
        int deathTxt = TextScriptInterpreter.NormalizeAddress(e[49] | (e[50] << 8) | (e[51] << 16));
        byte battlePalette = e[53];
        byte level = e[54];
        byte battleMusic = e[55];
        ushort offense = (ushort)(e[56] | (e[57] << 8));
        ushort defense = (ushort)(e[58] | (e[59] << 8));
        ushort speed = (ushort)(e[60] | (e[61] << 8));
        ushort guts = (ushort)(e[62] | (e[63] << 8));
        ushort luck = (ushort)(e[64] | (e[65] << 8));
        byte actionOrder = e[68];
        ushort act0 = (ushort)(e[70] | (e[71] << 8));
        ushort act1 = (ushort)(e[72] | (e[73] << 8));
        ushort act2 = (ushort)(e[74] | (e[75] << 8));
        ushort act3 = (ushort)(e[76] | (e[77] << 8));
        byte dropRate = e[87];
        byte dropItemId = e[88];
        byte theFlag = e[0];
        byte unrunnable = e[86];
        byte bossFlag = e[90];
        byte missRate = e[66];
        ushort finalAction = (ushort)(e[78] | (e[79] << 8));
        byte fireWeak = e[81];
        byte freezeWeak = e[82];
        byte flashWeak = e[85];
        byte paraWeak = e[84];
        byte hypnoWeak = e[83];
        byte brainWeak = e[85];
        byte maxCall = e[93];
        return new EnemyConfig(enemyId, sb.ToString().TrimEnd(), type, gender, battleSprite, battlePalette, overworldSprite,
            hp, pp, exp, money, level, battleMusic, offense, defense, speed, guts, luck,
            actionOrder, act0, act1, act2, act3, dropRate, dropItemId, encounterTxt, deathTxt,
            theFlag, unrunnable, bossFlag, missRate, finalAction, fireWeak, freezeWeak, flashWeak, paraWeak, hypnoWeak, brainWeak, maxCall);
    }
}
