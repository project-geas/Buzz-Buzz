// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Wol.Engine.SNES;

namespace Wol.Games.EarthBound.Installation;

/// <summary>
/// The one installation: every bank of the player's retail cartridge, verified against the retail digest and kept
/// byte for byte as the CPU addresses it (<c>cartridge/C0.bin</c> … <c>cartridge/EF.bin</c>), because EarthBound's
/// scripts and tables address their data by 24-bit CPU address. After installing, the game reads only these files and
/// never the player's ROM image again. Nothing is converted here; the game decodes what it needs as it plays, keeping
/// what is slow to decode in <c>cache/</c>, which it can always make again. A new installation is staged beside the
/// old and replaces it only once the cartridge has verified, so a rejected image leaves the installation as it was.
/// </summary>
public sealed class RetailInstallation
{
    public const string RecordName = "install.json", CartridgeFolder = "cartridge";

    public string Root { get; }

    public RetailInstallation(string root) => Root = Path.GetFullPath(root);

    public string RecordPath => Path.Combine(Root, RecordName);
    public string CachePath => Path.Combine(Root, "cache");
    public string CartridgePath => Path.Combine(Root, CartridgeFolder);

    private static int BankCount => RetailCartridge.Catalog.Size / SuperNintendoCartridge.BankSize(RetailCartridge.Catalog.Map);
    private static int FirstBank => SuperNintendoCartridge.FirstBank(RetailCartridge.Catalog.Map);

    /// <summary>The installed file holding CPU bank <paramref name="bank"/>.</summary>
    public string BankPath(int bank)
    {
        if (bank < FirstBank || bank >= FirstBank + BankCount) throw new ArgumentOutOfRangeException(nameof(bank), $"EarthBound has no ROM bank ${bank:X2}.");
        return Path.Combine(CartridgePath, $"{bank:X2}.bin");
    }

    /// <summary>Installs from the player's cartridge image (SFC, SMC or a ZIP of one). Throws with a player-facing message on rejection.</summary>
    public void Install(string imagePath, Action<string> progress)
    {
        progress("Verifying your EarthBound cartridge…");
        var cartridge = SuperNintendoCartridge.Open(imagePath, RetailCartridge.Catalog);
        Directory.CreateDirectory(Root);
        string stage = Path.Combine(Root, "staging");
        if (Directory.Exists(stage)) Directory.Delete(stage, true);
        Directory.CreateDirectory(Path.Combine(stage, CartridgeFolder));
        try
        {
            progress("Copying the cartridge's scripts and data…");
            var banks = new JsonArray();
            foreach (var (bank, bytes) in cartridge.Banks)
            {
                File.WriteAllBytes(Path.Combine(stage, CartridgeFolder, $"{bank:X2}.bin"), bytes);
                banks.Add($"{bank:X2}");
            }
            var record = new JsonObject
            {
                ["title"] = cartridge.InternalTitle,
                ["mapping"] = cartridge.Map.ToString(),
                ["sha256"] = RetailCartridge.Catalog.Sha256,
                ["banks"] = banks,
            };
            File.WriteAllText(Path.Combine(stage, RecordName), record.ToJsonString());

            // The cartridge verified: it replaces the installation, and what was decoded from the old one goes with it.
            if (Directory.Exists(CartridgePath)) Directory.Delete(CartridgePath, true);
            if (Directory.Exists(CachePath)) Directory.Delete(CachePath, true);
            if (File.Exists(RecordPath)) File.Delete(RecordPath);
            Directory.Move(Path.Combine(stage, CartridgeFolder), CartridgePath);
            File.Move(Path.Combine(stage, RecordName), RecordPath);
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
        }
    }

    /// <summary>
    /// Empty when a complete installation is present; otherwise the player-facing reason it is not. The banks are
    /// read whole and checked against the retail digest, so a damaged or altered installation is never played.
    /// </summary>
    public string Check()
    {
        if (!File.Exists(RecordPath)) return "EarthBound has not been installed from your cartridge yet.";
        try
        {
            if (JsonNode.Parse(File.ReadAllText(RecordPath))?["sha256"]?.GetValue<string>() != RetailCartridge.Catalog.Sha256)
                return "The installation is from another cartridge. Install again from your EarthBound cartridge.";
        }
        catch (System.Text.Json.JsonException) { return "The installation record is damaged. Install again from your cartridge."; }
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int size = SuperNintendoCartridge.BankSize(RetailCartridge.Catalog.Map);
        for (int bank = FirstBank; bank < FirstBank + BankCount; bank++)
        {
            string path = BankPath(bank);
            if (!File.Exists(path) || new FileInfo(path).Length != size)
                return $"The installation is missing ROM bank ${bank:X2}. Install again from your cartridge.";
            digest.AppendData(File.ReadAllBytes(path));
        }
        if (Convert.ToHexStringLower(digest.GetHashAndReset()) != RetailCartridge.Catalog.Sha256)
            return "The installation differs from the retail cartridge. Install again from your cartridge.";
        return "";
    }
}
