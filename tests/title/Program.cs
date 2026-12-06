// SPDX-License-Identifier: AGPL-3.0-only
// Usage: dotnet run --project tests/title/TitleContracts.csproj -- INSTALL_ROOT [CAPTURE_DIR]
// CAPTURE_DIR receives each logo as raw 256×224 RGBA (logo-N.rgba) for comparison with retail captures.
using System;
using System.IO;
using Wol.Games.EarthBound.Formats;
using Wol.Games.EarthBound.Installation;
using Wol.Games.EarthBound.Title;

// The decompressor's operations, on hand-written data.
byte[] expanded = HalCompression.Expand(new byte[]
{
    0x02, 0x11, 0x22, 0x33,       // 3 literal bytes
    0x21, 0x44,                   // byte 44 twice
    0x41, 0x55, 0x66,             // word 6655 twice
    0x62, 0xFE,                   // FE FF 00
    0x81, 0x00, 0x00,             // copy 2 from 0: 11 22
    0xA0, 0x00, 0x00,             // bit-reversed 11 -> 88
    0xC1, 0x00, 0x02,             // backwards 2 from 2: 33 22
    0xE0, 0x02,                   // long form, literal, 3 bytes
    0x01, 0x02, 0x03,
    0xFF,
});
byte[] expected = { 0x11, 0x22, 0x33, 0x44, 0x44, 0x55, 0x66, 0x55, 0x66, 0xFE, 0xFF, 0x00, 0x11, 0x22, 0x88, 0x33, 0x22, 0x01, 0x02, 0x03 };
if (!expanded.AsSpan().SequenceEqual(expected)) throw new InvalidOperationException("HAL decompression: " + Convert.ToHexString(expanded));

// The sequence's timing without a press: per logo 28 fade-in frames, the hold, 30 fade-out frames and one blank frame.
var sequence = new LogoSequence();
int frames = 0;
while (!sequence.Finished) { sequence.Tick(false); frames++; if (frames > 10000) throw new InvalidOperationException("The logos never end."); }
int expectedFrames = 0;
foreach (var logo in LogoScreen.All) expectedFrames += 28 + logo.HoldFrames + 30 + 1;
if (frames != expectedFrames || sequence.Skipped) throw new InvalidOperationException($"The logos took {frames} frames, expected {expectedFrames}.");

// The Nintendo logo cannot be skipped; a press during APE's hold ends the sequence early with a fast fade.
sequence = new LogoSequence();
for (int i = 0; i < 100; i++) sequence.Tick(true);
if (sequence.Logo != 0 || sequence.Skipped) throw new InvalidOperationException("The Nintendo logo was skipped.");
while (sequence.Logo == 0) sequence.Tick(false);
while (sequence.Brightness != 15) sequence.Tick(false);
sequence.Tick(true);
int fast = 0;
while (!sequence.Finished) { sequence.Tick(false); fast++; }
if (!sequence.Skipped || sequence.Logo != 1 || fast > 9) throw new InvalidOperationException($"A press during APE's hold did not end the sequence quickly ({fast} frames).");

// Each logo decodes from the installed cartridge to a full screen.
if (args.Length > 0)
{
    var rom = new CartridgeRom(new RetailInstallation(args[0]));
    for (int i = 0; i < LogoScreen.All.Length; i++)
    {
        var screen = new LogoScreen(rom, LogoScreen.All[i]).Screen;
        int lit = 0;
        var first = screen.Pixel(0, 0);
        for (int y = 0; y < screen.Height; y++) for (int x = 0; x < screen.Width; x++) if (screen.Pixel(x, y) != first) lit++;
        if (lit < 200) throw new InvalidOperationException($"{LogoScreen.All[i].Name}: the logo drew only {lit} pixels apart from the backdrop.");
        if (args.Length > 1) { Directory.CreateDirectory(args[1]); File.WriteAllBytes(Path.Combine(args[1], $"logo-{i}.rgba"), screen.Pixels); }
        Console.WriteLine($"{LogoScreen.All[i].Name}: {lit} logo pixels, backdrop {first}");
    }
}
Console.WriteLine("TITLE_CONTRACTS_OK: HAL decompression, the logos' fades, holds and skip, and each logo decoded from the installation");
