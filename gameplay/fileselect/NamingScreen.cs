// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Text;
using Wol.Games.EarthBound.Installation;
using Wol.Games.EarthBound.State;
using Wol.Games.EarthBound.Text;
using Wol.Games.EarthBound.Video;
using Wol.Games.EarthBound.World;

namespace Wol.Games.EarthBound.Fileselect;

/// <summary>
/// EarthBound's New Game character naming flow: names the four party members (Ness, Paula, Jeff, Poo), the pet
/// (King), favorite food (Steak), and favorite thing (Rockin), using the retail purple scrolling checkerboard (BG2),
/// walking character sprites (OBJ), full on-screen alphabet grid (BG1), and "Don't Care" presets read directly from
/// the installed cartridge at $D5:F4CF (7 categories × 7 presets × 6 bytes).
/// </summary>
public sealed class NamingScreen
{
    /// <summary>Retail "Don't Care" preset name table ($D5:F4CF: 7 categories × 7 presets × 6 bytes, ASCII + $30).</summary>
    public const int DontCareTable = 0xD5F4CF;
    public const int Categories = 7;
    public const int PresetsPerCategory = 7;
    public const int PresetLength = 6;

    private static readonly string[] Prompts =
    {
        "Please name him.",
        "Please name her.",
        "Please name your friend.",
        "Please name your other friend.",
        "Please name your pet.",
        "What's your favorite food?",
        "What's your most favorite thing?",
    };

    private static readonly int[] MaxLengths = { 5, 5, 5, 5, 6, 6, 6 };

    // Retail overworld sprite group IDs: Ness=1, Paula=2, Jeff=3, Poo=4, King=40, Food/Thing=none.
    private static readonly int[] SpriteGroups = { 1, 2, 3, 4, 40, 0, 0 };

    private static readonly string[] GridRows =
    {
        "ABCDEFGHIJKLMN",
        "OPQRSTUVWXYZ.-",
        "abcdefghijklmn",
        "opqrstuvwxyz!?",
    };

    private static readonly string[] ActionLabels = { "Back", "Don't Care", "OK" };

    private readonly EarthBoundGame _game;
    private readonly GameState _state;
    private readonly TextWindow _window;
    private readonly OverworldSprites _sprites;
    private readonly string[] _chosen = new string[Categories];
    private readonly int[] _presetIndex = new int[Categories];

    private int _step; // 0..6 = naming category, 7 = confirmation
    private int _cursorRow = 4; // start on the action row ("OK") so players can immediately accept or navigate up to edit
    private int _cursorCol;
    private int _actionIndex = 2; // 0=Back, 1=Don't Care, 2=OK
    private int _confirmCursor;   // 0=Yep, 1=Nope
    private int _animTick;
    private bool _done;

    public bool Completed => _done;

    public NamingScreen(EarthBoundGame game, GameState state, TextWindow window)
    {
        _game = game;
        _state = state;
        _window = window;
        _sprites = new OverworldSprites(game.Rom);
        for (int i = 0; i < Categories; i++)
            _chosen[i] = ReadPreset(game.Rom, i, 0);
    }

    /// <summary>Reads one retail "Don't Care" preset name from $D5:F4CF.</summary>
    public static string ReadPreset(CartridgeRom rom, int category, int index)
    {
        int cat = Math.Clamp(category, 0, Categories - 1);
        int idx = Math.Clamp(index, 0, PresetsPerCategory - 1);
        var bytes = rom.From(DontCareTable + (cat * PresetsPerCategory + idx) * PresetLength);
        var sb = new StringBuilder(PresetLength);
        for (int i = 0; i < PresetLength; i++)
        {
            byte b = bytes[i];
            if (b == 0) break;
            if (b >= 0x50) sb.Append((char)(b - 0x30));
        }
        return sb.ToString().TrimEnd();
    }

    public IEnumerable<int> Run()
    {
        var display = _game.Display;
        foreach (int frame in display.Blank()) yield return frame;

        // Mode 1: BG1 = TextWindow (CGRAM $00..$3F), BG2 = 4bpp retail checkerboard (CGRAM $40..$5F), OBJ = sprites ($100..$1FF).
        display.SetMode(1);
        display.SetBackground(0, 0, TextWindow.TilemapVram, TextWindow.TilesVram);
        display.SetBackground(1, 0, 0x5800, 0x0000);
        display.SetObjects(3);
        display.MainScreen = 0x13; // BG1 + BG2 + OBJ

        _window.ApplyFlavorPalette(_state.WindowFlavor);
        display.Palette.Write(0x40, _game.Read(FileSelect.CheckerboardPalette)[..32]);
        _sprites.LoadPalettes(display);
        _sprites.ClearTileCache();
        display.PaletteUpload = Display.UploadAll;

        // Build the retail 8x8 green/blue checkerboard on BG2 using FileSelect.CheckerboardPalette ($CB:CED4) in sub-palette 2.
        // Tile 0 = solid colour 1 (green), Tile 1 = solid colour 8 (blue); tilemap alternates (row + col) & 1.
        var checkerTiles = new byte[2 * 32];
        for (int row = 0; row < 8; row++)
        {
            checkerTiles[row * 2] = 0xFF;            // tile 0: bitplane 0 = 1 -> colour 1 (green)
            checkerTiles[32 + 16 + row * 2 + 1] = 0xFF; // tile 1: bitplane 3 = 1 -> colour 8 (blue)
        }
        display.Video.WriteVram(0x0000, 0x80, 0x01, false, checkerTiles, checkerTiles.Length);

        var checkerMap = new byte[32 * 32 * 2];
        for (int r = 0; r < 32; r++)
            for (int c = 0; c < 32; c++)
            {
                ushort entry = (ushort)(((r + c) & 1) | (2 << 10)); // sub-palette 2, low priority behind BG1 & OBJ
                int at = (r * 32 + c) * 2;
                checkerMap[at] = (byte)entry;
                checkerMap[at + 1] = (byte)(entry >> 8);
            }
        display.Video.WriteVram(0x5800, 0x80, 0x01, false, checkerMap, checkerMap.Length);

        Redraw();
        DrawCharacterSprites(display);
        foreach (int frame in display.FadeIn(1, 2)) yield return frame;

        while (!_done)
        {
            _animTick++;
            // Gently scroll the purple checkerboard diagonally, just like retail EarthBound.
            ushort scroll = (ushort)((_animTick >> 2) & 0xFF);
            display.Video.HorizontalScroll[1] = scroll;
            display.Video.VerticalScroll[1] = scroll;

            ushort pressed = _game.NewlyPressed;
            if (pressed != 0) HandleInput(pressed);
            DrawCharacterSprites(display);
            yield return 0;
        }

        ApplyToState();
        foreach (int frame in display.FadeOut(1, 2)) yield return frame;
        _window.Clear();
    }

    private void HandleInput(ushort pressed)
    {
        if (_step < Categories)
        {
            int maxLen = MaxLengths[_step];
            if ((pressed & EarthBoundGame.ButtonUp) != 0)
            {
                if (_cursorRow == 0) _cursorRow = GridRows.Length;
                else _cursorRow--;
            }
            else if ((pressed & EarthBoundGame.ButtonDown) != 0)
            {
                if (_cursorRow == GridRows.Length) _cursorRow = 0;
                else _cursorRow++;
            }
            else if ((pressed & EarthBoundGame.ButtonLeft) != 0)
            {
                if (_cursorRow == GridRows.Length)
                    _actionIndex = (_actionIndex + ActionLabels.Length - 1) % ActionLabels.Length;
                else
                    _cursorCol = (_cursorCol + GridRows[_cursorRow].Length - 1) % GridRows[_cursorRow].Length;
            }
            else if ((pressed & EarthBoundGame.ButtonRight) != 0)
            {
                if (_cursorRow == GridRows.Length)
                    _actionIndex = (_actionIndex + 1) % ActionLabels.Length;
                else
                    _cursorCol = (_cursorCol + 1) % GridRows[_cursorRow].Length;
            }
            else if ((pressed & EarthBoundGame.ButtonB) != 0)
            {
                if (_chosen[_step].Length > 0)
                    _chosen[_step] = _chosen[_step][..^1];
                else if (_step > 0)
                {
                    _step--;
                    _cursorRow = GridRows.Length;
                    _actionIndex = 2;
                }
            }
            else if ((pressed & EarthBoundGame.ButtonStart) != 0)
            {
                // Retail shortcut: Start jumps straight to confirmation (accepting all remaining defaults).
                for (int i = 0; i < Categories; i++)
                    if (string.IsNullOrWhiteSpace(_chosen[i]))
                        _chosen[i] = ReadPreset(_game.Rom, i, 0);
                _step = Categories;
                _confirmCursor = 0;
            }
            else if ((pressed & EarthBoundGame.ButtonA) != 0)
            {
                if (_cursorRow < GridRows.Length)
                {
                    if (_chosen[_step].Length < maxLen)
                        _chosen[_step] += GridRows[_cursorRow][_cursorCol];
                }
                else
                {
                    switch (_actionIndex)
                    {
                        case 0: // Back
                            if (_chosen[_step].Length > 0)
                                _chosen[_step] = _chosen[_step][..^1];
                            else if (_step > 0)
                                _step--;
                            break;
                        case 1: // Don't Care (cycle retail presets from $D5:F4CF)
                            _presetIndex[_step] = (_presetIndex[_step] + 1) % PresetsPerCategory;
                            _chosen[_step] = ReadPreset(_game.Rom, _step, _presetIndex[_step]);
                            break;
                        case 2: // OK
                            if (string.IsNullOrWhiteSpace(_chosen[_step]))
                                _chosen[_step] = ReadPreset(_game.Rom, _step, 0);
                            _step++;
                            _confirmCursor = 0;
                            break;
                    }
                }
            }
        }
        else
        {
            if ((pressed & (EarthBoundGame.ButtonLeft | EarthBoundGame.ButtonRight | EarthBoundGame.ButtonUp | EarthBoundGame.ButtonDown)) != 0)
                _confirmCursor ^= 1;
            else if ((pressed & EarthBoundGame.ButtonB) != 0)
            {
                _step = Categories - 1;
                _cursorRow = GridRows.Length;
                _actionIndex = 2;
            }
            else if ((pressed & (EarthBoundGame.ButtonA | EarthBoundGame.ButtonStart)) != 0)
            {
                if (_confirmCursor == 0) _done = true;
                else
                {
                    _step = 0;
                    _cursorRow = GridRows.Length;
                    _actionIndex = 2;
                }
            }
        }

        if (!_done) Redraw();
    }

    private void Redraw()
    {
        if (_step < Categories)
        {
            _window.DrawNamingScreen(
                Prompts[_step],
                _chosen[_step],
                MaxLengths[_step],
                GridRows,
                _cursorRow,
                _cursorCol,
                ActionLabels,
                _actionIndex,
                hasSprite: SpriteGroups[_step] != 0);
        }
        else
        {
            _window.DrawNamingConfirm(_chosen, _confirmCursor);
        }
    }

    private void DrawCharacterSprites(Display display)
    {
        _sprites.BeginFrame(display.Video);
        int walkFrame = (_animTick >> 4) & 1;
        if (_step < Categories)
        {
            int sg = SpriteGroups[_step];
            if (sg != 0)
                _sprites.Draw(display.Video, sg, direction: 4, walkFrame, screenX: 40, screenY: 54, priority: 3);
        }
        else
        {
            for (int i = 0; i < 4; i++)
                _sprites.Draw(display.Video, SpriteGroups[i], direction: 4, walkFrame, screenX: 48 + i * 52, screenY: 50, priority: 3);
        }
    }

    private void ApplyToState()
    {
        for (int i = 0; i < 4; i++)
            _state.Characters[i].Name = _chosen[i];
        _state.PetName = _chosen[4];
        _state.FavoriteFood = _chosen[5];
        _state.FavoriteThing = _chosen[6];
    }
}
