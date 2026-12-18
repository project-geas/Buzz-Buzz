// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Games.EarthBound.State;
using Wol.Games.EarthBound.Text;
using Wol.Games.EarthBound.Video;

namespace Wol.Games.EarthBound.World;

/// <summary>
/// The opening sequence after starting a New Game, as the retail plays it: the day's two flyovers
/// over Onett and the night flyover over Ness's house are the live overworld with the camera moving
/// along the road at the retail's own pace, each caption card is alone on black in the retail's
/// serif intro font, and then the bedroom the party wakes in.
///
/// Every beat's length, every camera position and every caption's place was measured against a
/// recording of the retail game: the recording runs at 29.97 fps and the game at 60 Hz, so one
/// recorded frame holds two game frames -- which the caption card's fade confirms, since every one
/// of its palette levels appears twice in a row.
///
/// The recording has no meteorite in it: the flashes before each flyover are the naming screen's
/// own transition, so there is none here either.
/// </summary>
public sealed class OpeningScene
{
    // Retail opening caption strings in bank $E1 (ASCII + $30).
    public const int Year199XText = 0xE10B8A, Year199XLength = 16;                  // "The year is 199X"
    public const int OnettText = 0xE10BA0, OnettLength = 32;                        // "Onett, a small town in Eagleland"
    public const int HouseSuffixText = 0xE10BC8, HouseSuffixLength = 8;             // "'s house"

    /// <summary>The retail's intro font ($E1:22FA) has its ink one pixel down from the cell's top row.</summary>
    private const int CaptionBaseline = 103;

    /// <summary>
    /// The ramp table the retail's caption card fades along ($C7:0002), the one the card's own code passes
    /// to the fade engine at `$C4:958E` ($C3:F4D7 calls `$C4:96E7`). It holds one colour per palette
    /// entry, and the entries alternate: the even ones are the card's own colours and the odd ones are
    /// `$00C7`, a dark colour.
    /// </summary>
    private const int CaptionRamp = 0xC70002;

    /// <summary>Where the retail puts each caption's first ink column.</summary>
    private const int YearCaptionX = 82, OnettCaptionX = 44, HouseCaptionX = 93;

    // The three flyovers. Each is the live overworld with the camera moving along the road; the
    // positions and the lengths are the retail's own, found by matching the port's own view of the
    // map against the recording frame by frame.
    //
    // The first flyover starts at (1952, 1654) and runs up the road to the left; the second starts at
    // (1863, 1321) and runs down it to the right; the night flyover starts at (2536, 782) and runs
    // straight up the road to Ness's house. The steps are in hundredths of a pixel per game frame:
    // the two day's flyovers each move half a pixel a frame on each axis, and the night's moves
    // three quarters of a pixel up, which is the pace the recording shows.
    private const int Pan1CameraX = 1952, Pan1CameraY = 1654, Pan1StepX = -50, Pan1StepY = -50;
    private const int Pan2CameraX = 1863, Pan2CameraY = 1321, Pan2StepX = 50, Pan2StepY = -50;
    private const int NightCameraX = 2536, NightCameraY = 782, NightStepX = 0, NightStepY = -73;

    // The retail's palette fades, in game frames.  The caption card's fade was fitted against the
    // retail's own fade engine ($C4:958E / $C4:26ED), and its fade in and its fade out together
    // put it at 63 frames; all three cards fit the same length.
    private const int PanFadeFrames = 63;
    private const int CaptionFadeFrames = 63;

    public enum Stage { OnettPan, YearCard, SecondOnettPan, OnettCard, NightPan, HouseCard, Done }

    private readonly EarthBoundGame _game;
    private readonly GameState _state;
    private readonly OverworldMap _map;
    private readonly TextWindow _window;

    public Stage CurrentStage { get; private set; } = Stage.OnettPan;
    public bool Skipped { get; private set; }

    public OpeningScene(EarthBoundGame game, GameState state, OverworldMap map, TextWindow window)
    {
        _game = game;
        _state = state;
        _map = map;
        _window = window;
    }

    public IEnumerable<int> Run()
    {
        var display = _game.Display;
        string yearLine = ReadCartridgeString(Year199XText, Year199XLength);
        string onettLine = ReadCartridgeString(OnettText, OnettLength);
        string houseLine = _state.Leader.Name + ReadCartridgeString(HouseSuffixText, HouseSuffixLength);

        // Mode 1: BG1 = the caption cards, BG2 = the overworld map, OBJ = the overworld's sprites.
        foreach (int frame in display.Blank()) yield return frame;
        display.SetMode(1);
        display.SetBackground(0, 0, TextWindow.TilemapVram, TextWindow.TilesVram);
        display.SetBackground(1, 1, OverworldMap.MapTilemapVram, OverworldMap.MapTilesVram); // 64x32 for seam-free panning
        display.SetObjects(3);
        display.Brightness = 15;
        _window.ApplyFlavorPalette(_state.WindowFlavor);
        ClearOam(display);

        // Beat 1: the day's first flyover over Onett.
        CurrentStage = Stage.OnettPan;
        display.MainScreen = 0x13; // BG1 + BG2 + OBJ
        foreach (int frame in Flyover(display, Pan1CameraX, Pan1CameraY, Pan1StepX, Pan1StepY, 393, PanFadeFrames)) yield return frame;

        // Beat 2: "The year is 199X" alone on black.
        CurrentStage = Stage.YearCard;
        foreach (int frame in Caption(display, yearLine, YearCaptionX, 255, 54)) yield return frame;

        // Beat 3: the day's second flyover over Onett, the other way along the road.
        CurrentStage = Stage.SecondOnettPan;
        foreach (int frame in Flyover(display, Pan2CameraX, Pan2CameraY, Pan2StepX, Pan2StepY, 538, PanFadeFrames)) yield return frame;

        // Beat 4: "Onett, a small town in Eagleland" alone on black.
        CurrentStage = Stage.OnettCard;
        foreach (int frame in Caption(display, onettLine, OnettCaptionX, 156, 99)) yield return frame;

        // Beat 5: the night flyover over Ness's house.
        CurrentStage = Stage.NightPan;
        foreach (int frame in Flyover(display, NightCameraX, NightCameraY, NightStepX, NightStepY, 1047, PanFadeFrames)) yield return frame;

        // Beat 6: "{Ness}'s house" alone on black.
        CurrentStage = Stage.HouseCard;
        foreach (int frame in Caption(display, houseLine, HouseCaptionX, 57, 63)) yield return frame;

        _window.Clear();
        CurrentStage = Stage.Done;
    }

    /// <summary>
    /// One of the retail's flyovers: the live overworld with the camera running along the road, faded
    /// in and out by the retail's own palette fade.
    ///
    /// The camera's path is the retail's own, measured against a recording of the retail game: the port's
    /// own view of the map was matched against the recording frame by frame, and the recording's frames
    /// were measured against each other. The first flyover runs up the road to the left at one pixel a
    /// frame on each axis, the second runs down it to the right, and the night flyover runs straight up
    /// at about one pixel a frame, which is the road to Ness's house.
    /// </summary>
    /// <param name="cameraX">The camera's x when the flyover starts.</param>
    /// <param name="cameraY">The camera's y when the flyover starts.</param>
    /// <param name="stepX">The camera's step in x per game frame.</param>
    /// <param name="stepY">The camera's step in y per game frame.</param>
    /// <param name="frames">How long the flyover holds at full brightness, in game frames.</param>
    /// <param name="fadeFrames">The length of the fade in and out, in game frames.</param>
    private IEnumerable<int> Flyover(Display display, int cameraX, int cameraY, int stepX, int stepY,
        int frames, int fadeFrames)
    {
        _map.InvalidateTileset();
        // The flyover is the overworld with its own palette, so BG1 (the caption layer) is turned off and
        // the map's palette is written again over the caption palette the card left behind.
        display.MainScreen = 0x02; // BG2 only
        _map.RenderViewport(display, cameraX, cameraY, _state);
        // The map has written its own palette into the CGRAM buffer by now, so those are the colours the
        // retail fades up from.
        RememberColours(display);
        foreach (int frame in FadeIn(display, fadeFrames)) yield return frame;
        // The camera moves at the retail's own pace, which is a fraction of a pixel a frame: the console's
        // scroll register has a fractional bit the port's engine does not, so the camera's position is
        // kept in hundredths of a pixel and the whole-pixel camera is the nearest the engine can show.
        int x100 = cameraX * 100, y100 = cameraY * 100;
        for (int i = 0; i < frames; i++)
        {
            if (SkipPressed()) { Skipped = true; yield break; }
            x100 += stepX;
            y100 += stepY;
            _map.RenderViewport(display, x100 / 100, y100 / 100, _state);
            _map.StepTileAnimations(display);
            yield return 0;
        }
        foreach (int frame in FadeOut(display, fadeFrames)) yield return frame;
    }

    /// <summary>
    /// The retail's palette fade ($C4:958E / $C4:26ED): every colour moves a fixed-point step toward its
    /// target each frame, the target being the colour the fade runs to. The retail's opening fades the whole
    /// screen between its own colours and black.
    ///
    /// The colours the screen is faded to are the ones it holds now, so they are kept here: a fade to
    /// black leaves the CGRAM buffer black, and the overworld only writes its palette again when the
    /// sector it is in changes, so the colours a later beat fades in from have to be the ones the retail
    /// had, not the black a fade left behind.
    /// </summary>
    private readonly ushort[] _screenColours = new ushort[Palette.Size];

    /// <summary>Records the colours the screen is showing, so a fade can bring them back.</summary>
    private void RememberColours(Display display)
    {
        Array.Copy(display.Palette.Colours, _screenColours, Palette.Size);
    }

    /// <summary>Brings the screen up from black to the colours it was showing.</summary>
    private IEnumerable<int> FadeIn(Display display, int frames)
    {
        var palette = display.Palette;
        for (int i = 0; i < Palette.Size; i++) palette.Target[i] = _screenColours[i];
        for (int i = 0; i < Palette.Size; i++) palette.Colours[i] = 0;
        palette.BeginFade(frames, 0xFFFF);
        for (int i = 0; i < frames; i++) { display.StepPalette(); yield return 0; }
        // The fade's last step may stop one short of the target, so the retail ends it by writing the target
        // into the buffer.
        palette.FinishFade();
        display.PaletteUpload = Display.UploadAll;
    }

    /// <summary>The same fade, running the other way: the screen fades to black.</summary>
    private static IEnumerable<int> FadeOut(Display display, int frames)
    {
        var palette = display.Palette;
        for (int i = 0; i < Palette.Size; i++) palette.Target[i] = 0;
        palette.BeginFade(frames, 0xFFFF);
        for (int i = 0; i < frames; i++) { display.StepPalette(); yield return 0; }
        palette.FinishFade();
        display.PaletteUpload = Display.UploadAll;
    }

    /// <summary>A caption card alone on black, in the retail's intro font.</summary>
    private IEnumerable<int> Caption(Display display, string text, int x, int holdFrames, int fadeOutFrames)
    {
        display.MainScreen = 0x01; // BG1 only
        _window.Clear();
        // The card is the retail's own ink on black: the caption palette's grey over the black that the
        // same palette holds, so the palette is written before the card is drawn.
        _window.ApplyCaptionPalette();
        _window.DrawIntroCaption(text, x, CaptionBaseline);
        RememberColours(display);
        foreach (int frame in FadeInRamp(display, CaptionFadeFrames)) yield return frame;
        foreach (int frame in Hold(display, holdFrames)) yield return frame;
        foreach (int frame in FadeOut(display, fadeOutFrames)) yield return frame;
        // The card is gone now, so BG1 is cleared again and the next beat draws its own picture over it.
        _window.Clear();
    }

    /// <summary>
    /// The retail's own fade for the caption card: the fade engine at `$C4:958E` with the ramp table the
    /// card's code names.
    ///
    /// The table is at **`$C7:0002`**, and the card's own code passes it (`$C3:F4D7` calls `$C4:96E7`,
    /// the wrapper that uses it). It holds **one colour per palette entry**, and the entries alternate:
    /// the even ones are the card's own colours and the odd ones are `$00C7`, a dark colour. The card's ink
    /// is a dither of colours 2 and 3 (the retail's intro font at `$E1:22FA` is two bits a pixel), so
    /// while the fade runs the even entries brighten and the odd ones stay dark — which is the speckle
    /// the recording shows, resolving into the card at the end.
    /// </summary>
    private IEnumerable<int> FadeInRamp(Display display, int frames)
    {
        var palette = display.Palette;
        for (int i = 0; i < Palette.Size; i++) palette.Target[i] = _screenColours[i];
        var ramp = new ushort[Palette.Size];
        for (int i = 0; i < Palette.Size; i++)
        {
            ReadOnlySpan<byte> entry = _game.Read(CaptionRamp + 2 * i);
            ramp[i] = (ushort)(entry[0] | (entry[1] << 8));
        }
        palette.BeginRampFade(frames, 0xFFFF, ramp);
        for (int i = 0; i < frames; i++) { display.StepPalette(); yield return 0; }
        palette.FinishFade();
        display.PaletteUpload = Display.UploadAll;
    }

    /// <summary>How long the retail holds a caption card on screen.</summary>
    private IEnumerable<int> Hold(Display display, int frames)
    {
        for (int i = 0; i < frames; i++)
        {
            if (SkipPressed()) { Skipped = true; yield break; }
            yield return 0;
        }
    }

    private static void ClearOam(Display display)
    {
        var oam = display.Video.Oam;
        for (int i = 0; i < 128; i++) oam[i * 4 + 1] = 240;
        Array.Clear(oam, 512, 32);
    }

    private bool SkipPressed() => (_game.NewlyPressed & (EarthBoundGame.ButtonStart | EarthBoundGame.ButtonA)) != 0;

    private string ReadCartridgeString(int address, int length)
    {
        var bytes = _game.Read(address);
        var chars = new char[length];
        for (int i = 0; i < length; i++) chars[i] = (char)(bytes[i] - 0x30);
        return new string(chars);
    }
}
