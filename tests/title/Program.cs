// SPDX-License-Identifier: AGPL-3.0-only
// Usage: dotnet run --project tests/title/TitleContracts.csproj -- [INSTALL_ROOT [CAPTURE_DIR]]
// With an installation: the attract sequence's timing and pictures; CAPTURE_DIR receives raw 256×224 RGBA screens
// (logo-N.rgba at each logo's full brightness, giygas.rgba once its palette has faded in) for comparison with retail.
using System;
using System.IO;
using Wol.Games.EarthBound.Formats;
using Wol.Games.EarthBound.Installation;
using Wol.Games.EarthBound.Title;
using Wol.Games.EarthBound.Video;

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

// Blocking fades: in, 1 every 2 frames: levels 1..14 held 2 frames each, then 15 at once; out: 14..0, then blanked.
var display = new Display();
int frames = 0;
foreach (int _ in display.FadeIn(1, 2)) frames++;
if (frames != 28 || display.Brightness != 15) throw new InvalidOperationException($"Fade in took {frames} frames to {display.Brightness}.");
frames = 0;
foreach (int _ in display.FadeOut(1, 2)) frames++;
if (frames != 31 || display.Brightness != Display.Blanked) throw new InvalidOperationException($"Fade out took {frames} frames.");

// The NMI's brightness fade: from blanked, +1 every 12 vertical blanks, held at 15.
display.StartBrightnessFade(1, 11);
for (int i = 0; i < 11; i++) display.VerticalBlank();
if (display.Brightness != Display.Blanked) throw new InvalidOperationException("The NMI fade stepped early.");
display.VerticalBlank();
if (display.Brightness != 1) throw new InvalidOperationException("The NMI fade did not step on the 12th blank.");
for (int i = 0; i < 12 * 20; i++) display.VerticalBlank();
if (display.Brightness != 15 || display.BrightnessFading) throw new InvalidOperationException("The NMI fade did not end at 15.");

// The palette fade's fixed point: red 0 -> 31 over 480 frames steps 7936 / 480 = 16 a frame and ends at 30
// (the finish sets the target); red 31 -> 0 over 480 steps -16 and ends at 1.
var palette = new Palette();
palette.Target[1] = 0x001F;
palette.Colours[2] = 0x001F;
palette.Target[2] = 0x0000;
palette.BeginFade(480, 0xFFFF);
for (int i = 0; i < 480; i++) palette.Step();
if (palette.Colours[1] != 30) throw new InvalidOperationException($"Red faded in to {palette.Colours[1]}, expected 30.");
if (palette.Colours[2] != 1) throw new InvalidOperationException($"Red faded out to {palette.Colours[2]}.");
palette.FinishFade();
if (palette.Colours[1] != 0x1F) throw new InvalidOperationException("The finished fade is not its target.");
// An unselected group keeps its colours.
palette.Colours[0x05] = 0x1234;
palette.Target[0x05] = 0;
palette.BeginFade(10, 0xFFFE);
for (int i = 0; i < 10; i++) palette.Step();
if (palette.Colours[0x05] != 0x1234) throw new InvalidOperationException("An unselected group's colour changed.");
if (Palette.AtLevel(0x1234, 100) != 0x7FFF || Palette.AtLevel(0x1234, 50) != 0x1234 || Palette.AtLevel(0x001F, 25) != 15)
    throw new InvalidOperationException("Palette levels are wrong.");

if (args.Length > 0)
{
    var rom = new CartridgeRom(new RetailInstallation(args[0]));
    string? capture = args.Length > 1 ? args[1] : null;
    if (capture != null) Directory.CreateDirectory(capture);

    // Without a press: every logo, then the opening picture to its end.
    var attract = new Attract(rom, () => false);
    int frame = 0, giygasStart = -1, fullColour = -1, flashes = 0;
    bool flashed = false;
    var flashPalette = HalCompression.Expand(rom.From(WarAgainstGiygasScreen.FlashPalette));
    var shownLogos = new bool[LogoScreen.All.Length];
    foreach (int _ in attract.Run())
    {
        attract.Display.VerticalBlank();
        frame++;
        if (attract.Picture == Attract.Shown.Logo && attract.Display.Brightness == 15 && !shownLogos[attract.Logo])
        {
            shownLogos[attract.Logo] = true;
            var screen = new LogoScreen(rom, LogoScreen.All[attract.Logo]).Screen(attract.Display.Palette.Bytes());
            if (capture != null) File.WriteAllBytes(Path.Combine(capture, $"logo-{attract.Logo}.rgba"), screen.Pixels);
        }
        if (attract.Picture == Attract.Shown.WarAgainstGiygas && giygasStart < 0) giygasStart = frame;
        bool flashing = attract.Display.Palette.Bytes().AsSpan(0, flashPalette.Length).SequenceEqual(flashPalette);
        if (flashing && !flashed)
        {
            if (flashes++ == 0 && capture != null)
                File.WriteAllBytes(Path.Combine(capture, "giygas-flash.rgba"), new WarAgainstGiygasScreen(rom).Screen(attract.Display.Palette.Bytes()).Pixels);
        }
        flashed = flashing;
        if (giygasStart >= 0 && fullColour < 0 && frame == giygasStart + 0xEC + 0x1E0 + 1)
        {
            fullColour = frame;
            var screen = new WarAgainstGiygasScreen(rom).Screen(attract.Display.Palette.Bytes());
            if (capture != null) File.WriteAllBytes(Path.Combine(capture, "giygas.rgba"), screen.Pixels);
        }
    }
    int logos = 0;
    foreach (var logo in LogoScreen.All) logos += 28 + logo.HoldFrames + 31;
    if (Array.IndexOf(shownLogos, false) >= 0) throw new InvalidOperationException("A logo was never shown at full brightness.");
    if (giygasStart != logos + 1) throw new InvalidOperationException($"The opening picture began at frame {giygasStart}, expected {logos + 1}.");
    // Script $035C: fifteen flashes over 480 frames of waits, ended on the 481st frame.
    if (flashes != 15) throw new InvalidOperationException($"The picture flashed {flashes} times, expected 15.");
    int opening = 0xEC + 0x1E0 + 0x78 + 481 + 0x14A + 0x1E;
    if (frame != logos + opening || attract.Skipped) throw new InvalidOperationException($"The sequence took {frame} frames, expected {logos + opening}.");
    Console.WriteLine($"logos {logos} frames; opening picture from frame {giygasStart}, in full colour at {fullColour}; {flashes} flashes; {frame} frames in all");

    // A press during APE's hold ends the sequence.
    int at = 0;
    var cut = new Attract(rom, () => at == 28 + 180 + 31 + 40);
    foreach (int _ in cut.Run()) at++;
    if (!cut.Skipped || cut.Picture != Attract.Shown.Logo || cut.Logo != 1) throw new InvalidOperationException("A press during APE's hold did not end the sequence.");
}
Console.WriteLine("TITLE_CONTRACTS_OK: HAL decompression, blocking and NMI brightness fades, the palette fade's fixed point, and the attract sequence's timing, pictures and skip");
