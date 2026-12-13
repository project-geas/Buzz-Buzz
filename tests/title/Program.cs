// SPDX-License-Identifier: AGPL-3.0-only
// Usage: dotnet run --project tests/title/TitleContracts.csproj -- [INSTALL_ROOT [CAPTURE_DIR]]
// With an installation: the attract sequence's timing and pictures; CAPTURE_DIR receives raw 256×224 RGBA screens
// (logo-N.rgba at each logo's full brightness, giygas.rgba once its palette has faded in, giygas-flash.rgba at the
// first flash, title.rgba once the title's picture is complete) for comparison with retail.
using System;
using System.IO;
using Wol.Games.EarthBound;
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
var display = new Display(new byte[0x20000], _ => ReadOnlySpan<byte>.Empty);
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
var palette = new Palette(new byte[0x20000]);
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
    // The whole attract sequence, one 256x224 RGBA picture after another, so that it can be compared
    // with a recording of the retail game frame by frame (tools/reference).
    string? dump = args.Length > 2 ? args[2] : null;
    if (dump != null) Directory.CreateDirectory(dump);
    FileStream? dumpStream = dump != null ? File.Create(Path.Combine(dump, "attract.frames")) : null;
    void Save(string name, EarthBoundGame g)
    {
        var screen = g.Display.Video.Render();
        if (capture != null) File.WriteAllBytes(Path.Combine(capture, name), screen.Pixels);
    }

    // Without a press: every logo, the opening picture, the title built up, then on to the demos.
    var game = new EarthBoundGame(rom);
    var attract = new Attract(game);
    int frame = 0, giygasStart = -1, fullColour = -1, flashes = 0, titleStart = -1, titleBuilt = -1, titleDone = -1;
    bool flashed = false;
    var flashPalette = HalCompression.Expand(rom.From(WarAgainstGiygasScreen.FlashPalette));
    var shownLogos = new bool[LogoScreen.All.Length];
    var watch = System.Diagnostics.Stopwatch.StartNew();
    foreach (int _ in attract.Run())
    {
        game.Display.VerticalBlank();
        frame++;
        if (dumpStream != null) dumpStream.Write(game.Display.Video.Render().Pixels);
        if (Environment.GetEnvironmentVariable("EB_TRACE") != null && frame % 100 == 0) Console.Error.WriteLine($"frame {frame} {attract.Picture} title {attract.Title.State}");
        if (frame > 6000)
        {
            var e = game.Entities;
            var active = new System.Text.StringBuilder();
            for (ushort s = e.ActiveHead; s != Wol.Games.EarthBound.Entities.EntityTable.None; s = e.NextEntity[s])
            {
                active.Append($" [{s}: script {e.Script[s]:X4} at {e.X[s]},{e.Y[s]} frame {e.Frame[s]:X4}");
                for (ushort t = e.FirstThread[s]; (short)t >= 0; t = e.NextThread[t]) active.Append($" thread {t} {e.Bank[t]:X2}:{e.Position[t]:X4} wait {e.Wait[t]}");
                active.Append(']');
            }
            throw new InvalidOperationException($"Still running at frame {frame}: picture {attract.Picture}, title state {attract.Title.State};{active}");
        }
        if (attract.Picture == Attract.Shown.Logo && game.Display.Brightness == 15 && !shownLogos[attract.Logo])
        {
            shownLogos[attract.Logo] = true;
            Save($"logo-{attract.Logo}.rgba", game);
        }
        if (attract.Picture == Attract.Shown.WarAgainstGiygas && giygasStart < 0)
        {
            giygasStart = frame;
            if (attract.MusicTrack != 0x01) throw new InvalidOperationException($"War Against Giygas track was ${attract.MusicTrack:X2}, expected $01.");
            if (game.Display.SubScreen != 0x02 || game.Display.ColourMathAddSub != 0x01)
                throw new InvalidOperationException("War Against Giygas did not enable BG2 sub-screen colour addition.");
        }
        if (giygasStart >= 0 && frame == giygasStart + 120)
        {
            var composite = game.Display.Render();
            var mainOnly = game.Display.Video.Render();
            if (composite.Pixels.AsSpan().SequenceEqual(mainOnly.Pixels))
                throw new InvalidOperationException("War Against Giygas BG2 colour addition produced no visible difference over BG1.");
        }
        if (giygasStart >= 0 && fullColour < 0 && frame == giygasStart + 0xEC + 0x1E0 + 1)
        {
            fullColour = frame;
            Save("giygas.rgba", game);
        }
        bool flashing = attract.Picture == Attract.Shown.WarAgainstGiygas && game.Display.Video.Cgram.AsSpan(0, flashPalette.Length).SequenceEqual(flashPalette);
        if (flashing && !flashed && flashes++ == 0) Save("giygas-flash.rgba", game);
        flashed = flashing;
        if (attract.Picture == Attract.Shown.Title && titleStart < 0) titleStart = frame;
        if (titleStart >= 0 && titleBuilt < 0 && attract.Title.Built)
        {
            titleBuilt = frame;
            Save("title.rgba", game);
        }
        if (titleStart >= 0 && titleDone < 0 && attract.Title.State == 1) titleDone = frame;
    }
    int logos = 0;
    foreach (var logo in LogoScreen.All) logos += 28 + logo.HoldFrames + 31;
    if (Array.IndexOf(shownLogos, false) >= 0) throw new InvalidOperationException("A logo was never shown at full brightness.");
    if (giygasStart != logos + 1) throw new InvalidOperationException($"The opening picture began at frame {giygasStart}, expected {logos + 1}.");
    // Script $035C: fifteen flashes over 480 frames of waits, ended on the 481st frame.
    if (flashes != 15) throw new InvalidOperationException($"The picture flashed {flashes} times, expected 15.");
    int opening = 0xEC + 0x1E0 + 0x78 + 481 + 0x14A + 0x78;
    if (titleStart != logos + opening + 1) throw new InvalidOperationException($"The title began at frame {titleStart}, expected {logos + opening + 1}.");
    if (titleBuilt < 0 || titleDone < 0 || attract.Skipped || attract.Result != Attract.Outcome.Demos)
        throw new InvalidOperationException($"The title was not built and played out (built at {titleBuilt}, done at {titleDone}, result {attract.Result}).");
    Console.WriteLine($"logos {logos} frames; opening from {giygasStart}, full colour at {fullColour}, {flashes} flashes; title from {titleStart}, built at {titleBuilt}, done at {titleDone}; {frame} frames in all ({watch.ElapsedMilliseconds} ms with no picture drawn)");
    if (dumpStream != null)
    {
        dumpStream.Dispose();
        Console.WriteLine($"attract sequence written to {Path.Combine(dump!, "attract.frames")}");
    }

    // A press during APE's hold: the title at once; a press there leads to the file select.
    var cutGame = new EarthBoundGame(rom);
    var cut = new Attract(cutGame);
    int at = 0, quickTitle = -1;
    foreach (int _ in cut.Run())
    {
        cutGame.Display.VerticalBlank();
        at++;
        if (cut.Picture == Attract.Shown.Title && quickTitle < 0) quickTitle = at;
        cutGame.NewlyPressed = at == 28 + 180 + 31 + 40 || (quickTitle > 0 && at == quickTitle + 200) ? EarthBoundGame.ButtonA : (ushort)0;
    }
    if (!cut.Skipped || quickTitle < 0 || cut.Result != Attract.Outcome.FileSelect)
        throw new InvalidOperationException($"A press during APE's hold and on the title did not lead to the file select ({cut.Result}).");
    Console.WriteLine($"cut short: the title from frame {quickTitle}, the file select after {at}");

    // The picture's cost.
    watch.Restart();
    for (int i = 0; i < 60; i++) game.Display.Video.Render();
    Console.WriteLine($"one picture drawn in {watch.ElapsedMilliseconds / 60.0:F1} ms");
}
Console.WriteLine("TITLE_CONTRACTS_OK: HAL decompression, blocking and NMI brightness fades, the palette fade's fixed point, and the attract sequence's timing, pictures, title and presses");
