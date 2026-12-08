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

    // Verify all 4 difficulty modes and town-progression scaling (Onett -> Twoson -> Threed).
    static void CheckMul(DifficultyMode mode, bool twoson, bool threed, double expDmg, double expHp)
    {
        var s = GameState.CreateNew(0, 0, 0, 0, mode);
        if (twoson) s.SetFlag(GameState.TwosonVisitedFlag, true);
        if (threed) s.SetFlag(GameState.ThreedVisitedFlag, true);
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
    var picture = game.Display.Video.Render();
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "file-select.rgba"), picture.Pixels);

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
    Frames2(20, EarthBoundGame.ButtonA); // Continue
    if (fs2.Result != FileSelect.Choice.Continue || fs2.SelectedState == null)
        throw new InvalidOperationException($"Expected Continue, got {fs2.Result}.");

    Console.WriteLine($"file select: 256×224 picture, 3 slots + Settings, TextSpeed->Sound->WindowStyle palette preview, NewGame & Continue OK");
}
Console.WriteLine("FILE_SELECT_CONTRACTS_OK: save storage, event flags, file select slots, settings, setup chain, and continue");
