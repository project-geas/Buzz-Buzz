// SPDX-License-Identifier: AGPL-3.0-only
// Usage: dotnet run --project tests/install/InstallContracts.csproj -- CARTRIDGE.sfc SCRATCH_DIR [MORE_IMAGES_OF_THE_SAME_CARTRIDGE…]
// The player's own image is read in place and never copied into the repository; the scratch directory is emptied first.
using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using Wol.Games.EarthBound.Installation;

if (args.Length < 2) throw new ArgumentException("Give the cartridge image and a scratch directory.");
string scratch = Path.GetFullPath(args[1]);
if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
Directory.CreateDirectory(scratch);
var installation = new RetailInstallation(Path.Combine(scratch, "root"));

if (installation.Check().Length == 0) throw new InvalidOperationException("An empty directory reported a complete installation.");

// Every image of the genuine cartridge installs, and the banks it leaves are the cartridge byte for byte.
for (int i = 0; i < args.Length; i++)
{
    if (i == 1) continue;
    installation.Install(args[i], _ => { });
    if (installation.Check() is { Length: > 0 } failure) throw new InvalidOperationException($"{args[i]}: {failure}");
    using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    for (int bank = 0xC0; bank <= 0xEF; bank++) digest.AppendData(File.ReadAllBytes(installation.BankPath(bank)));
    if (Convert.ToHexStringLower(digest.GetHashAndReset()) != RetailCartridge.Catalog.Sha256) throw new InvalidOperationException("The installed banks differ from the cartridge.");
}
byte[] rom = new byte[RetailCartridge.Catalog.Size];
for (int bank = 0xC0; bank <= 0xEF; bank++) File.ReadAllBytes(installation.BankPath(bank)).CopyTo(rom, (bank - 0xC0) * 0x10000);
if (System.Text.Encoding.ASCII.GetString(rom, 0xFFC0, 11) != "EARTH BOUND") throw new InvalidOperationException("Bank $C0 does not hold the cartridge header at $FFC0.");

// The installation stands without the image: the image is moved away and the installation still checks.
string moved = Path.Combine(scratch, "away.sfc");
File.Copy(args[0], moved);
installation.Install(moved, _ => { });
File.Delete(moved);
if (installation.Check() is { Length: > 0 } standing) throw new InvalidOperationException("The installation needs the image: " + standing);

// A patched cartridge, a ZIP of it and a truncated one are rejected and the installation is kept as it was.
var patched = (byte[])rom.Clone();
patched[0x10000] ^= 0xFF;
string bad = Path.Combine(scratch, "patched.sfc");
File.WriteAllBytes(bad, patched);
Reject(bad, "differs from the retail cartridge");
string zipped = Path.Combine(scratch, "patched.zip");
using (var archive = ZipFile.Open(zipped, ZipArchiveMode.Create))
using (var entry = archive.CreateEntry("EarthBound.sfc").Open()) entry.Write(patched);
Reject(zipped, "differs from the retail cartridge");
File.WriteAllBytes(bad, rom[..0x100000]);
Reject(bad, "the cartridge holds");

// A damaged installation is not played.
File.WriteAllBytes(installation.BankPath(0xD5), new byte[0x10000]);
if (!installation.Check().Contains("differs from the retail cartridge")) throw new InvalidOperationException("An altered bank was accepted.");
File.Delete(installation.BankPath(0xEF));
if (!installation.Check().Contains("$EF")) throw new InvalidOperationException("A missing bank was accepted.");

Directory.Delete(scratch, true);
Console.WriteLine("INSTALL_CONTRACTS_OK: retail cartridge images install as banks $C0–$EF byte for byte, the installation stands without the image, patched/truncated images are rejected keeping the installation, damaged installations are refused");

void Reject(string path, string reason)
{
    try { installation.Install(path, _ => { }); }
    catch (InvalidDataException rejected) when (rejected.Message.Contains(reason, StringComparison.Ordinal))
    {
        if (installation.Check() is { Length: > 0 } kept) throw new InvalidOperationException("A rejected image damaged the installation: " + kept);
        return;
    }
    throw new InvalidOperationException($"{path} should be rejected for \"{reason}\".");
}
