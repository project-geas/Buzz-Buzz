// SPDX-License-Identifier: AGPL-3.0-only
using System.Text;
using Wol.Games.EarthBound.Installation;

namespace Wol.Games.EarthBound.Battle;

/// <summary>
/// One PSI ability definition decoded from EarthBound's retail PSI table ($D5:8A50, 15 bytes per entry) and
/// PSI name table ($D5:8D93, 25 bytes per entry).
/// </summary>
public readonly record struct PsiConfig(
    int Id,
    string Name,
    byte NameIndex,
    byte Tier,
    ushort BattleAction,
    byte NessLearnLevel,
    byte PaulaLearnLevel,
    byte PooLearnLevel);

/// <summary>
/// Reads EarthBound's 52 retail PSI ability definitions directly from the installed cartridge.
/// </summary>
public sealed class PsiTable
{
    public const int AbilityTable = 0xD58A50;
    public const int AbilityStride = 15;
    public const int AbilityCount = 52;

    public const int NameTable = 0xD58D93;
    public const int NameStride = 25;
    public const int NameCount = 18;

    private static readonly string[] TierSuffix = { "", " alpha", " beta", " gamma", " sigma", " omega" };

    private readonly CartridgeRom _rom;

    public PsiTable(CartridgeRom rom) => _rom = rom;

    public string ReadName(int nameIndex)
    {
        if (nameIndex <= 0 || nameIndex > NameCount) return "PSI";
        var bytes = _rom.From(NameTable + (nameIndex - 1) * NameStride);
        var sb = new StringBuilder(NameStride);
        for (int i = 0; i < NameStride; i++)
        {
            byte b = bytes[i];
            if (b == 0) break;
            if (b >= 0x50) sb.Append((char)(b - 0x30));
        }
        return sb.ToString().TrimEnd();
    }

    public PsiConfig Read(int psiId)
    {
        if (psiId <= 0 || psiId > AbilityCount) return default;
        var e = _rom.From(AbilityTable + psiId * AbilityStride);
        byte nameIdx = e[0];
        byte tier = e[1];
        ushort action = (ushort)(e[2] | (e[3] << 8));
        byte nessLv = e[4];
        byte paulaLv = e[5];
        byte pooLv = e[6];
        string baseName = ReadName(nameIdx);
        string suffix = tier < TierSuffix.Length ? TierSuffix[tier] : "";
        return new PsiConfig(psiId, baseName + suffix, nameIdx, tier, action, nessLv, paulaLv, pooLv);
    }
}
