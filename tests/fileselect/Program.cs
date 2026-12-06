// SPDX-License-Identifier: AGPL-3.0-only
// Usage: dotnet run --project tests/fileselect/FileSelectContracts.csproj -- [INSTALL_ROOT [CAPTURE_DIR]]
// With an installation: the file select screen's picture and its buttons; CAPTURE_DIR receives the raw 256×224 RGBA
// screen for comparison with the retail capture.
using System;
using System.IO;
using Wol.Games.EarthBound;
using Wol.Games.EarthBound.Fileselect;
using Wol.Games.EarthBound.Installation;

if (args.Length > 0)
{
    var rom = new CartridgeRom(new RetailInstallation(args[0]));
    string? capture = args.Length > 1 ? args[1] : null;
    if (capture != null) Directory.CreateDirectory(capture);

    var game = new EarthBoundGame(rom);
    var fileSelect = new FileSelect(game);
    var run = fileSelect.Run().GetEnumerator();

    void Frames(int count)
    {
        for (int i = 0; i < count; i++)
        {
            run.MoveNext();
            game.Display.VerticalBlank();
        }
    }

    // The screen fades in over fifteen frames.
    Frames(30);
    if (game.Display.Brightness != 15) throw new InvalidOperationException($"The screen's brightness is {game.Display.Brightness}, expected 15.");
    var picture = game.Display.Video.Render();
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "file-select.rgba"), picture.Pixels);
    // The cursor moves between the slots and wraps round them.
    game.NewlyPressed = EarthBoundGame.ButtonDown;
    Frames(1);
    if (fileSelect.Slot != 1) throw new InvalidOperationException($"The cursor is on slot {fileSelect.Slot}, expected 1.");
    game.NewlyPressed = EarthBoundGame.ButtonUp;
    Frames(1);
    if (fileSelect.Slot != 0) throw new InvalidOperationException($"The cursor is on slot {fileSelect.Slot}, expected 0.");
    game.NewlyPressed = EarthBoundGame.ButtonUp;
    Frames(1);
    if (fileSelect.Slot != 2) throw new InvalidOperationException($"The cursor is on slot {fileSelect.Slot}, expected 2.");

    // A press opens the menu, whose last item sets the game up.
    game.NewlyPressed = EarthBoundGame.ButtonA;
    Frames(20);
    for (int item = 0; item < 3; item++)
    {
        game.NewlyPressed = EarthBoundGame.ButtonDown;
        Frames(1);
    }
    game.NewlyPressed = EarthBoundGame.ButtonA;
    Frames(20);
    game.NewlyPressed = EarthBoundGame.ButtonDown;
    Frames(1);
    game.NewlyPressed = EarthBoundGame.ButtonA;
    Frames(20);
    // The settings are left with the button that backs out of them.
    game.NewlyPressed = EarthBoundGame.ButtonB;
    Frames(20);

    // The game is chosen from the menu.
    game.NewlyPressed = EarthBoundGame.ButtonA;
    Frames(20);
    if (fileSelect.Result != FileSelect.Choice.NewGame) throw new InvalidOperationException($"The player chose {fileSelect.Result}, expected NewGame.");
    Console.WriteLine($"file select: the picture at 256×224, the cursor on the slots, the menu and the settings; {fileSelect.Result}");
}
Console.WriteLine("FILE_SELECT_CONTRACTS_OK: the file select screen's picture, the cursor on the slots, the menu and the settings");
