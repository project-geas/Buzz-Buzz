// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Games.EarthBound.State;
using Wol.Games.EarthBound.Text;
using Wol.Games.EarthBound.Video;

namespace Wol.Games.EarthBound.World;

/// <summary>
/// The opening sequence after starting a New Game: reads the retail opening captions directly from the cartridge
/// ($E1:0B8A "The year is 199X", $E1:0BA5 "Onett, a small town in Eagleland", $E1:0BCE "'s house"), renders them in
/// EarthBound's retail serif intro font ($E1:22FA), pans over Onett Hilltop around Ness's house at night (using the
/// retail event-flag night palette), shows the meteorite streaking down and crashing with screen shake and flash,
/// and transitions into Ness's 2nd-floor bedroom.
/// </summary>
public sealed class OpeningScene
{
    // Retail opening caption strings in bank $E1 (ASCII + $30).
    public const int Year199XText = 0xE10B8A, Year199XLength = 16;                  // "The year is 199X"
    public const int OnettText = 0xE10BA0, OnettLength = 32;                        // "Onett, a small town in Eagleland"
    public const int HouseSuffixText = 0xE10BC8, HouseSuffixLength = 8;             // "'s house"

    // Onett hilltop exterior right over Ness's house (front door at 2648, 336).
    private const int OnettPanStartX = 2480;
    private const int OnettPanStartY = 272;

    public enum Stage { YearCard, OnettPan, MeteoriteFlash, HouseCard, Done }

    private readonly EarthBoundGame _game;
    private readonly GameState _state;
    private readonly OverworldMap _map;
    private readonly TextWindow _window;

    public Stage CurrentStage { get; private set; } = Stage.YearCard;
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

        // Configure Mode 1: BG1 = intro caption/dialogue ($5C00/$4000), BG2 = overworld map ($5800/$0000), OBJ = meteorite.
        foreach (int frame in display.Blank()) yield return frame;
        display.SetMode(1);
        display.SetBackground(0, 0, TextWindow.TilemapVram, TextWindow.TilesVram);
        display.SetBackground(1, 1, OverworldMap.MapTilemapVram, OverworldMap.MapTilesVram); // 64x32 for seam-free panning
        display.SetObjects(3);
        _window.ApplyFlavorPalette(_state.WindowFlavor);
        ClearOam(display);

        // Stage 1: "The year is 199X" on black in EarthBound's retail serif intro font.
        CurrentStage = Stage.YearCard;
        display.MainScreen = 0x01; // BG1 only
        display.Palette.Write(0, new byte[] { 0, 0 });
        display.PaletteUpload = Display.UploadAll;
        _window.DrawIntroCaption(yearLine);
        foreach (int frame in display.FadeIn(1, 2)) yield return frame;
        foreach (int frame in WaitSkippable(120)) yield return frame;
        foreach (int frame in display.FadeOut(1, 2)) yield return frame;

        if (!Skipped)
        {
            // Stage 2: "Onett, a small town in Eagleland" over Onett Hilltop at NIGHT (automatic via event-flag palette).
            CurrentStage = Stage.OnettPan;
            display.MainScreen = 0x13; // BG1 + BG2 + OBJ
            _map.InvalidateTileset();
            _map.RenderViewport(display, OnettPanStartX, OnettPanStartY, _state);
            _window.DrawIntroCaption(onettLine);
            foreach (int frame in display.FadeIn(1, 2)) yield return frame;

            int panX = OnettPanStartX;
            int panY = OnettPanStartY;
            for (int step = 0; step < 120; step++)
            {
                if (SkipPressed()) { Skipped = true; break; }
                panX = OnettPanStartX + step / 2;
                panY = OnettPanStartY - step / 2;
                _map.RenderViewport(display, panX, panY, _state);
                yield return 0;
            }

            if (!Skipped)
            {
                // Stage 3: Meteorite streaks diagonally across the night sky and crashes on Onett Hilltop with screen shake + flash.
                CurrentStage = Stage.MeteoriteFlash;
                _window.Clear();
                UploadMeteoriteSprite(display);

                for (int f = 0; f < 36; f++)
                {
                    if (SkipPressed()) { Skipped = true; break; }
                    int mx = 248 - f * 4;
                    int my = 4 + f * 3;
                    DrawMeteoriteOam(display, mx, my);
                    yield return 0;
                }
                ClearOam(display);

                if (!Skipped)
                {
                    var palette = display.Palette;
                    var saved = (ushort[])palette.Colours.Clone();
                    for (int i = 0; i < Palette.Size; i++) palette.Target[i] = Palette.AtLevel(saved[i], 100);
                    palette.BeginFade(10, 0xFFFF);
                    for (int i = 0; i < 18; i++)
                    {
                        if (i < 10) display.StepPalette();
                        int shakeX = (i & 1) == 0 ? 4 : -4;
                        int shakeY = (i & 2) == 0 ? 3 : -3;
                        display.Video.HorizontalScroll[1] = (panX + shakeX) & 0x1FF;
                        display.Video.VerticalScroll[1] = (panY + shakeY) & 0xFF;
                        yield return 0;
                    }
                    saved.AsSpan().CopyTo(palette.Target);
                    palette.BeginFade(24, 0xFFFF);
                    for (int i = 0; i < 24; i++)
                    {
                        display.StepPalette();
                        int shake = Math.Max(0, 3 - i / 6);
                        display.Video.HorizontalScroll[1] = (panX + ((i & 1) == 0 ? shake : -shake)) & 0x1FF;
                        display.Video.VerticalScroll[1] = panY & 0xFF;
                        yield return 0;
                    }
                    foreach (int frame in display.FadeOut(1, 2)) yield return frame;
                }
            }
            _map.InvalidateTileset();
        }

        // Stage 4: "{Ness}'s house" card in retail intro font before entering Ness's 2nd-floor bedroom.
        CurrentStage = Stage.HouseCard;
        ClearOam(display);
        foreach (int frame in display.Blank()) yield return frame;
        display.MainScreen = 0x01;
        display.Palette.Write(0, new byte[] { 0, 0 });
        display.PaletteUpload = Display.UploadAll;
        _window.DrawIntroCaption(houseLine);
        foreach (int frame in display.FadeIn(1, 2)) yield return frame;
        foreach (int frame in WaitSkippable(60)) yield return frame;
        foreach (int frame in display.FadeOut(1, 2)) yield return frame;

        _window.Clear();
        CurrentStage = Stage.Done;
    }

    private static void UploadMeteoriteSprite(Display display)
    {
        // Bright white-yellow fireball 8x8 tile in OBJ tile 0 ($6000) + fiery palette in OBJ palette 0 ($100).
        byte[] tile = new byte[32];
        byte[] mask = { 0x18, 0x3C, 0x7E, 0xFF, 0xFF, 0x7E, 0x3C, 0x18 };
        for (int y = 0; y < 8; y++)
        {
            tile[y * 2] = mask[y];
            tile[y * 2 + 1] = mask[y];
            tile[16 + y * 2] = mask[y];
            tile[16 + y * 2 + 1] = 0;
        }
        display.Video.WriteVram(OverworldSprites.ObjVramBase, 0x80, 0x01, false, tile, tile.Length);
        // Colour 7 = warm bright white-yellow (RGB555: R=31, G=31, B=24 -> 0x63FF).
        display.Palette.Write(0x100 + 7 * 2, new byte[] { 0xFF, 0x63 });
        display.PaletteUpload = Display.UploadAll;
    }

    private static void DrawMeteoriteOam(Display display, int x, int y)
    {
        ClearOam(display);
        var oam = display.Video.Oam;
        // Core fireball + 3 trailing sparks up-right.
        for (int i = 0; i < 4; i++)
        {
            int px = x + i * 7;
            int py = y - i * 5;
            if (px < 0 || px >= 256 || py < 0 || py >= 224) continue;
            oam[i * 4] = (byte)px;
            oam[i * 4 + 1] = (byte)py;
            oam[i * 4 + 2] = 0;
            oam[i * 4 + 3] = 0x30; // OBJ palette 0, priority 3
        }
    }

    private static void ClearOam(Display display)
    {
        var oam = display.Video.Oam;
        for (int i = 0; i < 128; i++) oam[i * 4 + 1] = 240;
        Array.Clear(oam, 512, 32);
    }

    private bool SkipPressed() => (_game.NewlyPressed & (EarthBoundGame.ButtonStart | EarthBoundGame.ButtonA)) != 0;

    private IEnumerable<int> WaitSkippable(int frames)
    {
        for (int i = 0; i < frames; i++)
        {
            if (SkipPressed()) { Skipped = true; yield break; }
            yield return 0;
        }
    }

    private string ReadCartridgeString(int address, int length)
    {
        var bytes = _game.Read(address);
        var chars = new char[length];
        for (int i = 0; i < length; i++) chars[i] = (char)(bytes[i] - 0x30);
        return new string(chars);
    }
}
