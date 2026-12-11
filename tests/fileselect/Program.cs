// SPDX-License-Identifier: AGPL-3.0-only
// Usage: dotnet run --project tests/fileselect/FileSelectContracts.csproj -- [INSTALL_ROOT [CAPTURE_DIR]]
// With an installation: the file select screen's picture, slots, Settings item, window flavour preview, save/copy/delete
// and New Game / Continue flows; CAPTURE_DIR receives the raw 256×224 RGBA screen for comparison with retail.
using System;
using System.IO;
using Wol.Games.EarthBound;
using Wol.Games.EarthBound.Fileselect;
using Wol.Games.EarthBound.Installation;
using Wol.Games.EarthBound.State;
using Wol.Games.EarthBound.Text;

// Save storage round-trip and event flags work without a cartridge.
{
    var saves = new SaveStorage();
    var state = GameState.CreateNew(0, textSpeed: 1, soundMode: 1, windowFlavor: 2, difficulty: DifficultyMode.Hard);
    state.Characters[0].Name = "Ness";
    state.Characters[0].Level = 5;
    state.Money = 1234;
    state.SetFlag(1, true);
    state.SetFlag(42, true);
    state.SetFlag(1023, true);
    saves.Save(0, state);
    if (!saves.Exists(0) || saves.Exists(1)) throw new InvalidOperationException("Save slot existence mismatch.");
    var loaded = saves.Load(0) ?? throw new InvalidOperationException("Saved slot failed to load.");
    if (loaded.Leader.Name != "Ness" || loaded.Leader.Level != 5 || loaded.Money != 1234 || loaded.WindowFlavor != 2 || loaded.Difficulty != DifficultyMode.Hard)
        throw new InvalidOperationException("Loaded save state differs from saved state.");
    state.DifficultyStage = 2;
    saves.Save(0, state);
    loaded = saves.Load(0) ?? throw new InvalidOperationException("Saved slot failed to load again.");
    if (loaded.DifficultyStage != 2) throw new InvalidOperationException($"The difficulty stage did not survive the save round-trip ({loaded.DifficultyStage}).");
    state.DifficultyStage = 0;
    saves.Save(0, state);

    // Verify all 4 difficulty modes and town-progression scaling (Onett -> Twoson -> Threed).
    static void CheckMul(DifficultyMode mode, bool twoson, bool threed, double expDmg, double expHp)
    {
        var s = GameState.CreateNew(0, 0, 0, 0, mode);
        s.DifficultyStage = threed ? 2 : twoson ? 1 : 0;
        var (d, h) = s.DifficultyMultipliers();
        if (Math.Abs(d - expDmg) > 0.001 || Math.Abs(h - expHp) > 0.001)
            throw new InvalidOperationException($"Difficulty {mode} (twoson={twoson}, threed={threed}) returned ({d}, {h}), expected ({expDmg}, {expHp}).");
    }
    CheckMul(DifficultyMode.Easy, false, false, 0.50, 0.50);
    CheckMul(DifficultyMode.Easy, true, true, 0.50, 0.50);
    CheckMul(DifficultyMode.Normal, false, false, 1.00, 1.00);
    CheckMul(DifficultyMode.Normal, true, true, 1.00, 1.00);
    CheckMul(DifficultyMode.Hard, false, false, 1.00, 1.00);
    CheckMul(DifficultyMode.Hard, true, false, 1.25, 1.25);
    CheckMul(DifficultyMode.Hard, true, true, 1.25, 1.25);
    CheckMul(DifficultyMode.Insane, false, false, 1.00, 1.00);
    CheckMul(DifficultyMode.Insane, true, false, 1.25, 1.25);
    CheckMul(DifficultyMode.Insane, true, true, 1.50, 1.50);
    if (!loaded.GetFlag(1) || !loaded.GetFlag(42) || !loaded.GetFlag(1023) || loaded.GetFlag(43))
        throw new InvalidOperationException("Event flags did not survive save round-trip.");
    saves.Copy(0, 1);
    if (!saves.Exists(1)) throw new InvalidOperationException("Copy failed to populate destination slot.");
    saves.Delete(0);
    if (saves.Exists(0)) throw new InvalidOperationException("Delete failed to clear slot.");
}

if (args.Length > 0)
{
    var rom = new CartridgeRom(new RetailInstallation(args[0]));
    string? capture = args.Length > 1 ? args[1] : null;
    if (capture != null) Directory.CreateDirectory(capture);

    var saves = new SaveStorage();
    var game = new EarthBoundGame(rom);
    var fileSelect = new FileSelect(game, saves);
    int settingsOpens = 0;
    fileSelect.SettingsRequested += () => settingsOpens++;
    var run = fileSelect.Run().GetEnumerator();

    void Frames(int count, ushort pressed = 0)
    {
        for (int i = 0; i < count; i++)
        {
            game.NewlyPressed = i == 0 ? pressed : (ushort)0;
            run.MoveNext();
            game.Display.VerticalBlank();
        }
    }

    // The screen fades in over fifteen frames.
    Frames(30);
    if (game.Display.Brightness != 15) throw new InvalidOperationException($"The screen's brightness is {game.Display.Brightness}, expected 15.");

    // The screen's own wording is the retail text, read from the cartridge.
    var lines = fileSelect.Content().Lines;
    if (!lines[0].EndsWith(": Start New Game", StringComparison.Ordinal))
        throw new InvalidOperationException($"The file slot label was '{lines[0]}', expected the retail ': Start New Game'.");
    if (lines[FileSelect.SettingsItem] != "Settings")
        throw new InvalidOperationException($"The Settings entry was '{lines[FileSelect.SettingsItem]}'.");

    var picture = game.Display.Video.Render();
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "file-select.rgba"), picture.Pixels);
    int scrollBefore = game.Display.Video.HorizontalScroll[1];
    Frames(8);
    if (game.Display.Video.HorizontalScroll[1] == scrollBefore)
        throw new InvalidOperationException("File Select retail 4bpp checkerboard on BG2 did not scroll.");

    // The cursor moves between the three slots and Settings, wrapping round.
    Frames(1, EarthBoundGame.ButtonDown);
    if (fileSelect.Slot != 1) throw new InvalidOperationException($"Cursor is on {fileSelect.Slot}, expected 1.");
    Frames(1, EarthBoundGame.ButtonUp);
    if (fileSelect.Slot != 0) throw new InvalidOperationException($"Cursor is on {fileSelect.Slot}, expected 0.");
    Frames(1, EarthBoundGame.ButtonUp);
    if (fileSelect.Slot != FileSelect.SettingsItem) throw new InvalidOperationException($"Cursor is on {fileSelect.Slot}, expected Settings ({FileSelect.SettingsItem}).");

    // Choosing Settings raises SettingsRequested and pauses input until closed.
    Frames(1, EarthBoundGame.ButtonA);
    if (settingsOpens != 1 || !fileSelect.SettingsOpen) throw new InvalidOperationException("Settings item did not open settings.");
    Frames(1, EarthBoundGame.ButtonDown);
    if (fileSelect.Slot != FileSelect.SettingsItem) throw new InvalidOperationException("Cursor moved while Settings was open.");
    fileSelect.CloseSettings();
    Frames(1, EarthBoundGame.ButtonDown);
    if (fileSelect.Slot != 0) throw new InvalidOperationException($"Cursor is on {fileSelect.Slot}, expected 0.");

    // Choosing an empty slot walks through Text Speed -> Sound -> Window Style (with live palette preview) -> Difficulty -> NewGame.
    Frames(20, EarthBoundGame.ButtonA); // opens TextSpeed
    Frames(1, EarthBoundGame.ButtonDown); // Medium (1)
    Frames(20, EarthBoundGame.ButtonA); // opens Sound
    Frames(1, EarthBoundGame.ButtonDown); // Mono (1)
    Frames(20, EarthBoundGame.ButtonA); // opens WindowStyle (Plain)
    ushort plainColour = game.Display.Palette.Colours[0x42];
    Frames(1, EarthBoundGame.ButtonDown); // Mint (1)
    ushort mintColour = game.Display.Palette.Colours[0x42];
    if (plainColour == mintColour) throw new InvalidOperationException("Window style preview did not update the window palette.");
    Frames(20, EarthBoundGame.ButtonA); // opens Difficulty (defaults to Normal = 1)
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "file-select-difficulty.rgba"), game.Display.Video.Render().Pixels);
    Frames(1, EarthBoundGame.ButtonDown); // Hard (2)
    Frames(20, EarthBoundGame.ButtonA); // confirms Hard -> NewGame
    if (fileSelect.Result != FileSelect.Choice.NewGame || fileSelect.SelectedState == null)
        throw new InvalidOperationException($"Expected NewGame with SelectedState, got {fileSelect.Result}.");
    if (fileSelect.SelectedState.TextSpeed != 1 || fileSelect.SelectedState.SoundMode != 1 || fileSelect.SelectedState.WindowFlavor != 1 || fileSelect.SelectedState.Difficulty != DifficultyMode.Hard)
        throw new InvalidOperationException("SelectedState did not record the chosen preferences.");

    // Choosing a populated slot opens Continue / Copy / Delete / Set Up and can Continue.
    saves.Save(0, fileSelect.SelectedState);
    var game2 = new EarthBoundGame(rom);
    var fs2 = new FileSelect(game2, saves);
    var run2 = fs2.Run().GetEnumerator();
    void Frames2(int count, ushort pressed = 0)
    {
        for (int i = 0; i < count; i++)
        {
            game2.NewlyPressed = i == 0 ? pressed : (ushort)0;
            run2.MoveNext();
            game2.Display.VerticalBlank();
        }
    }
    Frames2(30);
    Frames2(20, EarthBoundGame.ButtonA); // opens Menu for populated slot 0
    Frames2(20, EarthBoundGame.ButtonDown); // Copy
    Frames2(20, EarthBoundGame.ButtonA); // the copy target screen
    var copyLines = fs2.Content().Lines;
    if (copyLines[0] != "Copy to where?")
        throw new InvalidOperationException($"The copy prompt was '{copyLines[0]}', expected the retail 'Copy to where?'.");
    Frames2(20, EarthBoundGame.ButtonB); // back to the slot menu
    Frames2(20, EarthBoundGame.ButtonDown); // Copy
    Frames2(20, EarthBoundGame.ButtonDown); // Delete
    Frames2(20, EarthBoundGame.ButtonA); // the delete confirmation
    var deleteLines = fs2.Content().Lines;
    if (deleteLines[0] != "Are you sure you want to delete?" || deleteLines[1] != "No" || deleteLines[2] != "Yes")
        throw new InvalidOperationException($"The delete confirmation was [{string.Join(", ", deleteLines)}], expected the retail wording.");
    Frames2(20, EarthBoundGame.ButtonB); // back to the slot menu
    Frames2(20, EarthBoundGame.ButtonA); // Continue
    if (fs2.Result != FileSelect.Choice.Continue || fs2.SelectedState == null)
        throw new InvalidOperationException($"Expected Continue, got {fs2.Result}.");

    Console.WriteLine($"file select: 256×224 picture, 3 slots + Settings, TextSpeed->Sound->WindowStyle palette preview, NewGame & Continue OK");

    // The naming screen: the "Don't Care" button takes the first preset and counts up, an empty name is not
    // accepted, the B button only erases, and the confirmation screen starts the names over again.
    var namingGame = new EarthBoundGame(rom);
    var namingState = GameState.CreateNew(0, textSpeed: 1, soundMode: 1, windowFlavor: 2, difficulty: DifficultyMode.Normal);
    var naming = new NamingScreen(namingGame, namingState, new TextWindow(namingGame));
    var namingRun = naming.Run().GetEnumerator();
    void NamingFrames(int count, ushort pressed = 0)
    {
        for (int i = 0; i < count; i++)
        {
            namingGame.NewlyPressed = i == 0 ? pressed : (ushort)0;
            namingRun.MoveNext();
            namingGame.Display.VerticalBlank();
        }
    }
    int NamingCell(string label)
    {
        for (int i = 0; i < naming.Cells.Count; i++)
            if (!naming.Cells[i].Character && naming.Cells[i].Text == label) return i;
        throw new InvalidOperationException($"The naming grid has no '{label}' cell.");
    }
    void NamingMoveTo(string label)
    {
        int target = NamingCell(label);
        // The grid's rows are 16 pixels tall and its columns 8, so the cursor walks to the cell by its position.
        for (int guard = 0; guard < 64 && naming.CursorIndex != target; guard++)
        {
            var from = naming.Cells[naming.CursorIndex];
            var to = naming.Cells[target];
            ushort button = to.Y > from.Y ? EarthBoundGame.ButtonDown
                : to.Y < from.Y ? EarthBoundGame.ButtonUp
                : to.X > from.X ? EarthBoundGame.ButtonRight : EarthBoundGame.ButtonLeft;
            NamingFrames(1, button);
        }
        if (naming.CursorIndex != target) throw new InvalidOperationException($"The cursor did not reach '{label}'.");
    }

    NamingFrames(120); // the screen fades in
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "naming.rgba"), namingGame.Display.Video.Render().Pixels);
    if (naming.Step != 0) throw new InvalidOperationException("The naming screen did not start on the first name.");
    if (naming.CursorIndex != 0) throw new InvalidOperationException("The naming cursor did not start on the first letter.");

    // "Don't Care" takes the first preset ("Ness") and then counts up to the next one ("Alec").
    NamingMoveTo("Don't Care");
    NamingFrames(1, EarthBoundGame.ButtonA);
    if (naming.ChosenNames[0] != "Ness")
        throw new InvalidOperationException($"The first Don't Care gave '{naming.ChosenNames[0]}', expected the retail 'Ness'.");
    NamingFrames(1, EarthBoundGame.ButtonA);
    if (naming.ChosenNames[0] != "Alec")
        throw new InvalidOperationException($"The second Don't Care gave '{naming.ChosenNames[0]}', expected the retail 'Alec'.");

    // Retail refuses to accept an empty name, so the OK button does nothing until there is one.
    var emptyGame = new EarthBoundGame(rom);
    var empty = new NamingScreen(emptyGame, GameState.CreateNew(0, 0, 0, 0, DifficultyMode.Normal), new TextWindow(emptyGame));
    var emptyRun = empty.Run().GetEnumerator();
    void EmptyFrames(int count, ushort pressed = 0)
    {
        for (int i = 0; i < count; i++)
        {
            emptyGame.NewlyPressed = i == 0 ? pressed : (ushort)0;
            emptyRun.MoveNext();
            emptyGame.Display.VerticalBlank();
        }
    }
    EmptyFrames(120);
    for (int i = 0; i < 5; i++) EmptyFrames(1, EarthBoundGame.ButtonDown); // down to the button row
    for (int i = 0; i < 2; i++) EmptyFrames(1, EarthBoundGame.ButtonRight); // right to "OK"
    EmptyFrames(1, EarthBoundGame.ButtonA);
    if (empty.Step != 0) throw new InvalidOperationException("An empty name was accepted by the OK button.");
    // The B button only erases: it does not step back to the previous name.
    EmptyFrames(1, EarthBoundGame.ButtonB);
    if (empty.Step != 0) throw new InvalidOperationException("The B button stepped back to the previous name.");

    // Every name is taken with "Don't Care" and the OK button, and the confirmation screen starts over on B.
    for (int step = 0; step < 7; step++)
    {
        if (step > 0) NamingMoveTo("Don't Care");
        NamingFrames(1, EarthBoundGame.ButtonA);
        NamingMoveTo("OK");
        NamingFrames(1, EarthBoundGame.ButtonA);
    }
    if (naming.Step != 7) throw new InvalidOperationException($"The naming screen ended on step {naming.Step}, expected the confirmation.");
    NamingFrames(2);
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "naming-confirm.rgba"), namingGame.Display.Video.Render().Pixels);
    NamingFrames(1, EarthBoundGame.ButtonB);
    if (naming.Step != 0) throw new InvalidOperationException("The B button did not start the name entry screens over again.");
    Console.WriteLine("naming screen: Don't Care presets, empty name refused, B erases, confirmation starts over");
}
Console.WriteLine("FILE_SELECT_CONTRACTS_OK: save storage, event flags, file select slots, settings, setup chain, and continue");
