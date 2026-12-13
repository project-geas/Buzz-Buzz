// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Games.EarthBound.Formats;
using Wol.Games.EarthBound.State;
using Wol.Games.EarthBound.Text;
using Wol.Games.EarthBound.Video;

namespace Wol.Games.EarthBound.Fileselect;

/// <summary>
/// The file select screen ($C0:B525): the checkerboard behind the window that holds the three file slots (plus
/// Settings) and the cursor that moves between them. The retail draws the text on background 1, the window on
/// background 2 and the checkerboard on background 3; the checkerboard's colours are the file select's background
/// palette ($CB:CED4), the text's and the window's are the four window flavour palettes ($E0:1FC8, 64 bytes each:
/// Plain, Mint, Strawberry, Banana), and the text is written with the main font ($C3:F054).
/// </summary>
public sealed class FileSelect
{
    /// <summary>The checkerboard's colours ($CB:CED4): sixteen of them.</summary>
    public const int CheckerboardPalette = 0xCBCED4;

    /// <summary>The text's colours and then the window's ($E0:1FC8): 64 bytes per flavour (Plain, Mint, Strawberry, Banana).</summary>
    public const int WindowPalettes = 0xE01FC8;

    /// <summary>The checkerboard's tiles ($CB:D73D) and the screen of them ($CB:C0CA).</summary>
    public const int CheckerboardGraphics = 0xCBD73D, CheckerboardTilemap = 0xCBC0CA;

    /// <summary>The file slots the screen offers.</summary>
    public const int Slots = SaveStorage.SlotCount;

    /// <summary>Index of the Settings entry on the main file select list.</summary>
    public const int SettingsItem = Slots;

    // The screen's strings: each is at an address and is so long.
    private const int SlotText = 0xC4C05E, SlotTextLength = 16;                  // ": Start New Game"
    private const int ContinueText = 0xC4C094, ContinueTextLength = 8;
    private const int CopyText = 0xC4C09D, CopyTextLength = 4;
    private const int DeleteText = 0xC4C0A2, DeleteTextLength = 6;
    private const int SetUpText = 0xC4C0A9, SetUpTextLength = 6;
    private const int FastText = 0xC4C07F, FastTextLength = 4;
    private const int MediumText = 0xC4C086, MediumTextLength = 6;
    private const int SlowText = 0xC4C08D, SlowTextLength = 4;
    private const int TextSpeedText = 0xC4C0E5, TextSpeedTextLength = 25;        // "Please select text speed."
    private const int SoundText = 0xC4C0FE, SoundTextLength = 28;                 // "Please select sound setting."
    private const int StereoText = 0xC4C11A, StereoTextLength = 6;
    private const int MonoText = 0xC4C121, MonoTextLength = 4;
    private const int WindowStyleText = 0xC4C128, WindowStyleTextLength = 37;     // "Which style of windows do you prefer?"
    private const int PlainText = 0xC4C14D, PlainTextLength = 12;
    private const int MintText = 0xC4C15A, MintTextLength = 11;
    private const int StrawberryText = 0xC4C166, StrawberryTextLength = 15;
    private const int BananaText = 0xC4C178, BananaTextLength = 12;
    private const int CopyTargetText = 0xC4C0B0, CopyTargetTextLength = 14;         // "Copy to where?"
    private const int DeleteConfirmText = 0xC4C0BE, DeleteConfirmTextLength = 32;   // "Are you sure you want to delete?"
    private const int NoText = 0xC4C0DE, NoTextLength = 2;
    private const int YesText = 0xC4C0E1, YesTextLength = 3;

    // The picture's geometry: the window's frame, the text's place in it and the cursor's.
    private const int WindowLeft = 8, WindowRight = 247, WindowMargin = 8;
    private const int TextLeft = 24, CursorLeft = 18;
    private const int LinePitch = 16, TextTop = 23;

    // The colours within the palettes.
    private const int TextWhite = 1, CursorEdge = 2;                         // BG3 2bpp text sub-palette 0
    private const int WindowWhite = 1, WindowGrey = 14, WindowBlack = 15;     // BG1 4bpp window sub-palette 4

    // Where each layer's tiles and tilemap go in the console's memory, in word addresses.
    private const int TextTiles = 0x0000, TextMap = 0x5800;
    private const int WindowTiles = 0x1000, WindowMap = 0x5C00;
    private const int CheckerTiles = 0x3000, CheckerMap = 0x7C00;

    // Where each layer's palette goes in the console's colour memory, in bytes.
    private const int TextPalette = 0x00, CheckerboardPaletteOffset = 0x40, WindowPalette = 0x80;

    // The tiles a background's layer holds: the text's are few, the window's are a rectangle of them.
    private const int TextTileCount = 256, WindowTileCount = 512;

    /// <summary>What the player chose on the screen.</summary>
    public enum Choice { None, NewGame, Continue }

    /// <summary>The screens the file select shows.</summary>
    private enum Screen { Files, Menu, CopyTarget, DeleteConfirm, TextSpeed, Sound, WindowStyle, Difficulty }

    private readonly EarthBoundGame _game;
    private readonly SaveStorage _saves;
    private readonly GameFont _font;
    private readonly byte[] _windowTiles = new byte[WindowTileCount * 32];
    private readonly byte[] _windowMap = new byte[0x800];
    private readonly byte[] _textTiles = new byte[TextTileCount * 16];
    private readonly int[] _textCell = new int[0x400];
    private readonly byte[] _textMap = new byte[0x800];
    private int _scrollTick;

    private Screen _screen = Screen.Files;
    private int _cursor;
    private int _slot;
    private int _cursorLine = -1;
    private bool _redraw = true;
    private bool _startingNewGame;
    private int _textSpeed, _sound, _windowStyle;
    private DifficultyMode _difficulty = DifficultyMode.Normal;

    /// <summary>The file slot the cursor is on (0–2), or <see cref="SettingsItem"/> when on Settings.</summary>
    public int Slot => _slot;

    /// <summary>True while the host's Settings dialog is open.</summary>
    public bool SettingsOpen { get; private set; }

    /// <summary>Raised when the player chooses Settings on the file select screen.</summary>
    public event Action? SettingsRequested;

    /// <summary>What the player chose.</summary>
    public Choice Result { get; private set; } = Choice.None;

    /// <summary>The game state created or loaded when <see cref="Result"/> is not <see cref="Choice.None"/>.</summary>
    public GameState? SelectedState { get; private set; }

    /// <summary>The currently selected preferences (text speed, sound mode, window flavour).</summary>
    public int TextSpeed => _textSpeed;
    public int SoundMode => _sound;
    public int WindowStyle => _windowStyle;
    public DifficultyMode Difficulty => _difficulty;

    public FileSelect(EarthBoundGame game, SaveStorage? saves = null)
    {
        _game = game;
        _saves = saves ?? new SaveStorage();
        _font = new GameFont(game.Rom, GameFont.Main);
    }

    /// <summary>Called by the host when its Settings dialog closes, returning input to the file select.</summary>
    public void CloseSettings() => SettingsOpen = false;

    /// <summary>($C0:B525) The screen's layers and palettes, the checkerboard and the window.</summary>
    public void Load()
    {
        var display = _game.Display;
        // Mode 1 with BG3 priority (0x09): BG1 = 4bpp window (sub-pal 4), BG2 = 4bpp retail checkerboard (sub-pal 2),
        // BG3 = 2bpp high-priority text & cursor (sub-pal 0).
        display.SetMode(0x09);
        display.SetBackground(0, 0, WindowMap, WindowTiles);
        display.SetBackground(1, 0, CheckerMap, CheckerTiles);
        display.SetBackground(2, 0, TextMap, TextTiles);
        display.MainScreen = 0x07;

        ApplyWindowPalette(_windowStyle);
        // Full 16-colour retail checkerboard palette ($CB:CED4) in BG2 sub-palette 2 (CGRAM $20..$2F).
        display.Palette.Write(CheckerboardPaletteOffset, _game.Read(CheckerboardPalette)[..32]);
        display.PaletteUpload = Display.UploadAll;

        // Decompress the retail 4bpp checkerboard tiles ($CB:D73D) and 32×32 tilemap ($CB:C0CA) onto BG2.
        var cbTiles = HalCompression.Expand(_game.Rom.From(CheckerboardGraphics));
        display.TransferToVram(0, CheckerTiles, cbTiles, cbTiles.Length);

        var rawMap = HalCompression.Expand(_game.Rom.From(CheckerboardTilemap));
        var cbMap = new byte[0x800];
        int entries = Math.Min(rawMap.Length / 2, 0x400);
        for (int i = 0; i < entries; i++)
        {
            ushort entry = (ushort)(rawMap[i * 2] | (rawMap[i * 2 + 1] << 8));
            entry = (ushort)((entry & 0xC3FF) | (2 << 10)); // BG2 sub-palette 2, low priority behind BG1 window
            cbMap[i * 2] = (byte)entry;
            cbMap[i * 2 + 1] = (byte)(entry >> 8);
        }
        display.TransferToVram(0, CheckerMap, cbMap, cbMap.Length);
    }

    /// <summary>Writes the text and window palettes for <paramref name="flavor"/> (0–4) into CGRAM.</summary>
    private void ApplyWindowPalette(int flavor)
    {
        int clamped = Math.Clamp(flavor, 0, 4);
        var bytes = _game.Read(WindowPalettes + clamped * 64);
        var palette = _game.Display.Palette;
        // BG3 2bpp sub-palette 0: 0=transparent, 1=TextWhite (col 1), 2=CursorEdge (col 6), 3=shadow (col 2).
        palette.Write(TextPalette, new byte[] { 0, 0, bytes[2], bytes[3], bytes[12], bytes[13], bytes[4], bytes[5] });
        palette.Write(WindowPalette, bytes[32..64]);
        _game.Display.PaletteUpload = Display.UploadAll;
    }

    /// <summary>The screen, until the player chooses a file.</summary>
    public IEnumerable<int> Run()
    {
        var display = _game.Display;
        Load();
        bool firstDraw = true;
        while (Result == Choice.None)
        {
            _scrollTick++;
            ushort scroll = (ushort)((_scrollTick >> 2) & 0xFF);
            display.Sprites.Scroll[2] = scroll;
            display.Sprites.Scroll[3] = scroll;
            display.Video.HorizontalScroll[1] = scroll;
            display.Video.VerticalScroll[1] = scroll;

            if (_redraw)
            {
                if (firstDraw)
                {
                    foreach (int frame in display.Blank()) yield return frame;
                    Draw();
                    foreach (int frame in display.FadeIn(1, 1)) yield return frame;
                    firstDraw = false;
                }
                else
                {
                    Draw();
                }
                _redraw = false;
                continue;
            }
            if (!SettingsOpen)
            {
                ushort pressed = _game.NewlyPressed;
                if ((pressed & EarthBoundGame.ButtonUp) != 0) Move(-1);
                else if ((pressed & EarthBoundGame.ButtonDown) != 0) Move(1);
                else if ((pressed & EarthBoundGame.ButtonA) != 0) Choose();
                else if ((pressed & EarthBoundGame.ButtonB) != 0) Back();
            }
            yield return 0;
        }
    }

    /// <summary>The lines of text the screen shows and the line the cursor is on.</summary>
    public (string[] Lines, int Cursor) Content()
    {
        switch (_screen)
        {
            case Screen.Files:
                var files = new string[Slots + 1];
                for (int slot = 0; slot < Slots; slot++) files[slot] = SlotLabel(slot);
                files[SettingsItem] = "Settings";
                return (files, _slot);
            case Screen.Menu:
                return (new[] { Text(ContinueText, ContinueTextLength), Text(CopyText, CopyTextLength),
                    Text(DeleteText, DeleteTextLength), Text(SetUpText, SetUpTextLength) }, _cursor);
            case Screen.CopyTarget:
                var targets = new string[Slots + 1];
                targets[0] = Text(CopyTargetText, CopyTargetTextLength);
                for (int slot = 0; slot < Slots; slot++) targets[slot + 1] = SlotLabel(slot);
                return (targets, _cursor + 1);
            case Screen.DeleteConfirm:
                return (new[] { Text(DeleteConfirmText, DeleteConfirmTextLength), Text(NoText, NoTextLength),
                    Text(YesText, YesTextLength) }, _cursor + 1);
            case Screen.TextSpeed:
                return (new[] { Text(TextSpeedText, TextSpeedTextLength), Text(FastText, FastTextLength),
                    Text(MediumText, MediumTextLength), Text(SlowText, SlowTextLength) }, _cursor + 1);
            case Screen.Sound:
                return (new[] { Text(SoundText, SoundTextLength), Text(StereoText, StereoTextLength),
                    Text(MonoText, MonoTextLength) }, _cursor + 1);
            case Screen.WindowStyle:
                return (new[] { Text(WindowStyleText, WindowStyleTextLength), Text(PlainText, PlainTextLength),
                    Text(MintText, MintTextLength), Text(StrawberryText, StrawberryTextLength),
                    Text(BananaText, BananaTextLength) }, _cursor + 1);
            default:
                return (new[] { "Please select difficulty.", "Easy", "Normal", "Hard", "Insane" }, _cursor + 1);
        }
    }

    private string SlotLabel(int slot)
    {
        var summary = _saves.Summary(slot);
        if (summary == null) return (char)('1' + slot) + Text(SlotText, SlotTextLength);
        string speed = summary.Value.TextSpeed switch
        {
            0 => Text(FastText, FastTextLength),
            1 => Text(MediumText, MediumTextLength),
            _ => Text(SlowText, SlowTextLength),
        };
        return $"{slot + 1}: {summary.Value.LeaderName}  Lv:{summary.Value.LeaderLevel}  {speed}";
    }

    /// <summary>How many items the cursor moves between on the current screen.</summary>
    private int Items() => _screen switch
    {
        Screen.Files => Slots + 1,
        Screen.Menu => 4,
        Screen.CopyTarget => Slots,
        Screen.DeleteConfirm => 2,
        Screen.TextSpeed => 3,
        Screen.Sound => 2,
        _ => 4,
    };

    /// <summary>Moves the cursor, wrapping round the items of the screen.</summary>
    private void Move(int step)
    {
        int count = Items();
        int item = _cursor + step;
        if (item < 0) item += count;
        if (item >= count) item -= count;
        if (item == _cursor) return;
        _cursor = item;
        if (_screen == Screen.Files)
        {
            _slot = item;
            var summary = _slot < Slots ? _saves.Summary(_slot) : null;
            ApplyWindowPalette(summary?.WindowFlavor ?? 0);
        }
        if (_screen == Screen.WindowStyle) ApplyWindowPalette(_cursor);
        MoveCursor();
    }

    /// <summary>What the player chose on the current screen.</summary>
    private void Choose()
    {
        switch (_screen)
        {
            case Screen.Files:
                if (_slot == SettingsItem)
                {
                    SettingsOpen = true;
                    SettingsRequested?.Invoke();
                    return;
                }
                if (_saves.Exists(_slot))
                {
                    var summary = _saves.Summary(_slot)!.Value;
                    _textSpeed = summary.TextSpeed;
                    _sound = summary.SoundMode;
                    _windowStyle = summary.WindowFlavor;
                    _difficulty = summary.Difficulty;
                    ApplyWindowPalette(_windowStyle);
                    _startingNewGame = false;
                    Show(Screen.Menu);
                }
                else
                {
                    _textSpeed = 0;
                    _sound = 0;
                    _windowStyle = 0;
                    _difficulty = DifficultyMode.Normal;
                    _startingNewGame = true;
                    Show(Screen.TextSpeed);
                }
                break;
            case Screen.Menu:
                if (_cursor == 0)
                {
                    SelectedState = _saves.Load(_slot) ?? GameState.CreateNew(_slot, _textSpeed, _sound, _windowStyle);
                    Result = Choice.Continue;
                }
                else if (_cursor == 1) Show(Screen.CopyTarget);
                else if (_cursor == 2) Show(Screen.DeleteConfirm);
                else if (_cursor == 3) { _startingNewGame = false; Show(Screen.TextSpeed); }
                break;
            case Screen.CopyTarget:
                _saves.Copy(_slot, _cursor);
                Show(Screen.Files);
                break;
            case Screen.DeleteConfirm:
                if (_cursor == 1) _saves.Delete(_slot);
                Show(Screen.Files);
                break;
            case Screen.TextSpeed:
                _textSpeed = _cursor;
                Show(Screen.Sound);
                break;
            case Screen.Sound:
                _sound = _cursor;
                Show(Screen.WindowStyle);
                break;
            case Screen.WindowStyle:
                _windowStyle = _cursor;
                ApplyWindowPalette(_windowStyle);
                Show(Screen.Difficulty);
                break;
            default:
                _difficulty = (DifficultyMode)_cursor;
                if (_startingNewGame)
                {
                    SelectedState = GameState.CreateNew(_slot, _textSpeed, _sound, _windowStyle, _difficulty);
                    Result = Choice.NewGame;
                }
                else
                {
                    var state = _saves.Load(_slot);
                    if (state != null)
                    {
                        state.TextSpeed = _textSpeed;
                        state.SoundMode = _sound;
                        state.WindowFlavor = _windowStyle;
                        state.Difficulty = _difficulty;
                        _saves.Save(_slot, state);
                    }
                    Show(Screen.Menu);
                }
                break;
        }
    }

    /// <summary>What leaving the current screen does.</summary>
    private void Back()
    {
        switch (_screen)
        {
            case Screen.Menu:
                ApplyWindowPalette(0);
                Show(Screen.Files);
                break;
            case Screen.CopyTarget:
            case Screen.DeleteConfirm:
                Show(Screen.Menu);
                break;
            case Screen.TextSpeed:
                if (_startingNewGame) { ApplyWindowPalette(0); Show(Screen.Files); }
                else Show(Screen.Menu);
                break;
            case Screen.Sound:
                Show(Screen.TextSpeed);
                break;
            case Screen.WindowStyle:
                ApplyWindowPalette(_windowStyle);
                Show(Screen.Sound);
                break;
            case Screen.Difficulty:
                Show(Screen.WindowStyle);
                break;
        }
    }

    /// <summary>Shows another screen of the file select, the cursor on the setting it holds.</summary>
    private void Show(Screen screen)
    {
        _screen = screen;
        _cursor = screen switch
        {
            Screen.Files => _slot,
            Screen.TextSpeed => _textSpeed,
            Screen.Sound => _sound,
            Screen.WindowStyle => _windowStyle,
            Screen.Difficulty => (int)_difficulty,
            _ => 0,
        };
        if (screen == Screen.WindowStyle) ApplyWindowPalette(_cursor);
        _redraw = true;
    }

    /// <summary>Draws the window and the text and sends them to the console.</summary>
    private void Draw()
    {
        var (lines, cursor) = Content();
        BuildWindow(lines.Length);
        BuildText(lines, cursor);
        var display = _game.Display;
        display.Video.WriteVram(WindowTiles, 0x80, 0x01, false, _windowTiles, _windowTiles.Length);
        display.Video.WriteVram(WindowMap, 0x80, 0x01, false, _windowMap, _windowMap.Length);
        display.Video.WriteVram(TextTiles, 0x80, 0x01, false, _textTiles, _textTiles.Length);
        display.Video.WriteVram(TextMap, 0x80, 0x01, false, _textMap, _textMap.Length);
        _cursorLine = cursor;
    }

    /// <summary>
    /// Moves the cursor on the text layer. The cursor is drawn in tiles of its own, so only the two cells it is
    /// drawn in change.
    /// </summary>
    private void MoveCursor()
    {
        var (lines, cursor) = Content();
        int previous = _cursorLine;
        BuildText(lines, cursor);
        if (previous >= 0 && previous != cursor) ClearCursor(previous);
        SendCursor(cursor);
        _cursorLine = cursor;
    }

    /// <summary>Sends the two entries of the tilemap (and their 2bpp tiles) that hold the cursor.</summary>
    private void SendCursor(int line)
    {
        int row = (TextTop + 1 + line * LinePitch + 3) / 8, column = CursorLeft / 8;
        for (int r = row; r <= row + 1; r++)
        {
            int cell = r * 32 + column;
            int cellTile = _textCell[cell];
            if (cellTile > 0)
                _game.Display.TransferToVram(0, TextTiles + cellTile * 8, _textTiles.AsSpan(cellTile * 16, 16), 16);
            int at = cell * 2;
            _game.Display.TransferToVram(0, TextMap + at / 2, _textMap.AsSpan(at, 2), 2);
        }
    }

    /// <summary>Clears the two entries of the tilemap that held the cursor.</summary>
    private void ClearCursor(int line)
    {
        int row = (TextTop + 1 + line * LinePitch + 3) / 8, column = CursorLeft / 8;
        for (int r = row; r <= row + 1; r++)
        {
            int at = (r * 32 + column) * 2;
            _game.Display.TransferToVram(0, TextMap + at / 2, new byte[] { 0, 0 }, 2);
        }
    }

    /// <summary>
    /// The window: a black outline, a band of grey, white and grey and a black interior, its corners rounded off.
    /// The window is as tall as the lines of text it holds.
    /// </summary>
    private void BuildWindow(int lines)
    {
        int top = TextTop - WindowMargin;
        int bottom = TextTop + lines * LinePitch + WindowMargin - 1;
        int width = WindowRight - WindowLeft + 1;
        var pixels = new byte[width * (bottom - top + 1)];
        for (int y = top; y <= bottom; y++)
            for (int x = WindowLeft; x <= WindowRight; x++)
                pixels[(y - top) * width + (x - WindowLeft)] = WindowColour(x, y, top, bottom);
        Array.Clear(_windowMap);
        Array.Clear(_windowTiles);
        int tile = 1;
        for (int row = (top + 1) / 8; row <= (bottom + 1) / 8; row++)
            for (int column = 1; column <= 30; column++)
            {
                int at = tile * 32;
                for (int y = 0; y < 8; y++)
                    for (int x = 0; x < 8; x++)
                    {
                        // The console's first visible line is its line 1, so the layer's line is the
                        // visible line + 1: the window's pixels are packed one line up.
                        int line = row * 8 - 1 + y;
                        int colour = line < top || line > bottom ? 0 : pixels[(line - top) * width + (column * 8 + x - WindowLeft)];
                        SetTilePixel(_windowTiles, at, x, y, colour);
                    }
                SetMapEntry(_windowMap, row, column, tile, 4, false);
                tile++;
            }
    }

    /// <summary>The colour of a pixel of the window: transparent, black, grey or white.</summary>
    private static byte WindowColour(int x, int y, int top, int bottom)
    {
        if (!Inside(x, y, WindowLeft, top, WindowRight, bottom, 4)) return 0;
        if (!Inside(x, y, WindowLeft + 1, top + 1, WindowRight - 1, bottom - 1, 3)) return WindowBlack;
        if (!Inside(x, y, WindowLeft + 2, top + 2, WindowRight - 2, bottom - 2, 2)) return WindowGrey;
        if (!Inside(x, y, WindowLeft + 3, top + 3, WindowRight - 3, bottom - 3, 1)) return WindowWhite;
        if (!Inside(x, y, WindowLeft + 4, top + 4, WindowRight - 4, bottom - 4, 1)) return WindowGrey;
        return WindowBlack;
    }

    /// <summary>Whether a pixel is in a rectangle whose corners are rounded off.</summary>
    private static bool Inside(int x, int y, int left, int top, int right, int bottom, int radius)
    {
        if (x < left || x > right || y < top || y > bottom) return false;
        int nearLeft = left + radius, nearTop = top + radius, nearRight = right - radius, nearBottom = bottom - radius;
        int dx = x < nearLeft ? nearLeft - x : x > nearRight ? x - nearRight : 0;
        int dy = y < nearTop ? nearTop - y : y > nearBottom ? y - nearBottom : 0;
        return dx * dx + dy * dy <= radius * radius;
    }

    /// <summary>
    /// The lines of text and the cursor, drawn into the text layer. The text is written into the tiles that hold it,
    /// eight pixels by eight; the cursor is written into tiles of its own.
    /// </summary>
    private void BuildText(string[] lines, int cursor)
    {
        Array.Clear(_textTiles);
        Array.Clear(_textMap);
        for (int cell = 0; cell < _textCell.Length; cell++) _textCell[cell] = -1;
        int tile = 1;
        for (int line = 0; line < lines.Length; line++)
        {
            int x = TextLeft;
            int y = TextTop + line * LinePitch;
            foreach (char character in lines[line])
            {
                for (int row = 0; row < _font.Height; row++)
                    for (int column = 0; column < 8; column++)
                        if (_font.Ink(character, column, row)) SetTextPixel(x + column, y + row, TextWhite, ref tile);
                x += _font.Advance(character);
            }
        }
        if (cursor >= 0 && cursor < lines.Length)
        {
            int x = CursorLeft;
            int y = TextTop + cursor * LinePitch + 3;
            for (int row = 0; row < 8; row++)
            {
                int white = Math.Min(row, 7 - row);
                for (int column = 0; column < white; column++) SetTextPixel(x + column, y + row, TextWhite, ref tile);
                SetTextPixel(x + white, y + row, CursorEdge, ref tile);
            }
        }
        for (int row = 0; row < 32; row++)
            for (int column = 0; column < 32; column++)
            {
                int cell = row * 32 + column;
                SetMapEntry(_textMap, row, column, _textCell[cell] < 0 ? 0 : _textCell[cell], 0, true);
            }
    }

    /// <summary>
    /// A pixel of the text layer: the tile that holds the cell it falls in is given one if it has none, and the
    /// pixel is written into it (2bpp on BG3).
    /// </summary>
    private void SetTextPixel(int x, int y, int colour, ref int tile)
    {
        int row = (y + 1) / 8, column = x / 8;
        if (row < 0 || row > 31 || column < 0 || column > 31) return;
        int cell = row * 32 + column;
        if (_textCell[cell] < 0)
        {
            if (tile >= TextTileCount) return;
            _textCell[cell] = tile++;
        }
        SetTilePixel2bpp(_textTiles, _textCell[cell] * 16, x % 8, (y + 1) % 8, colour);
    }

    /// <summary>A pixel of a two bits a pixel tile.</summary>
    private static void SetTilePixel2bpp(byte[] tiles, int at, int x, int y, int colour)
    {
        byte bit = (byte)(0x80 >> x);
        if ((colour & 1) != 0) tiles[at + y * 2] |= bit; else tiles[at + y * 2] &= (byte)~bit;
        if ((colour & 2) != 0) tiles[at + y * 2 + 1] |= bit; else tiles[at + y * 2 + 1] &= (byte)~bit;
    }

    /// <summary>A pixel of a four bits a pixel tile.</summary>
    private static void SetTilePixel(byte[] tiles, int at, int x, int y, int colour)
    {
        for (int plane = 0; plane < 4; plane++)
        {
            int offset = plane < 2 ? at + y * 2 + plane : at + 16 + y * 2 + plane - 2;
            byte bit = (byte)(0x80 >> x);
            if ((colour >> plane & 1) != 0) tiles[offset] |= bit; else tiles[offset] &= (byte)~bit;
        }
    }

    /// <summary>A tilemap entry: the tile, the palette it is drawn with and whether it is in front.</summary>
    private static void SetMapEntry(byte[] map, int row, int column, int tile, int palette, bool priority)
    {
        int entry = tile | (palette << 10) | (priority ? 1 << 13 : 0);
        int at = (row * 32 + column) * 2;
        map[at] = (byte)entry;
        map[at + 1] = (byte)(entry >> 8);
    }

    /// <summary>A string from the cartridge: its characters are the ASCII ones thirty higher.</summary>
    private string Text(int address, int length)
    {
        var characters = new char[length];
        var bytes = _game.Read(address);
        for (int i = 0; i < length; i++) characters[i] = (char)(bytes[i] - 0x30);
        return new string(characters);
    }
}
