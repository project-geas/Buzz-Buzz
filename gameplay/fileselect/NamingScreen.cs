// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Text;
using Wol.Games.EarthBound.Formats;
using Wol.Games.EarthBound.Installation;
using Wol.Games.EarthBound.State;
using Wol.Games.EarthBound.Text;
using Wol.Games.EarthBound.Video;
using Wol.Games.EarthBound.World;

namespace Wol.Games.EarthBound.Fileselect;

/// <summary>
/// EarthBound's New Game character naming flow: names the four party members (Ness, Paula, Jeff, Poo), the pet
/// (King), favorite food (Steak), and favorite thing (Rockin), using the retail green/blue checkerboard (BG2),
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

    // The retail naming screen's prompts ($C4:C194 onwards): name him, name her too, name your friend, name another
    // friend, name your pet, favourite homemade food, and your favourite thing.
    private static readonly int[] PromptAddresses =
    {
        0xC4C194, 0xC4C1BC, 0xC4C1E4, 0xC4C20C, 0xC4C234, 0xC4C25C, 0xC4C284,
    };

    private static readonly int[] PromptLengths = { 16, 14, 17, 20, 14, 23, 27 };

    // Retail confirmation summary strings in bank $C4 (ASCII + $30).
    public const int ConfirmFoodAddress = 0xC4C2AC, ConfirmFoodLength = 14;       // "Favorite food:"
    public const int ConfirmThingAddress = 0xC4C2BA, ConfirmThingLength = 14;     // "Coolest thing:"
    public const int ConfirmQuestionAddress = 0xC4C2C8, ConfirmQuestionLength = 13; // "Are you sure?"
    public const int ConfirmYepAddress = 0xC4C2D5, ConfirmYepLength = 3;          // "Yep"
    public const int ConfirmNopeAddress = 0xC4C2D9, ConfirmNopeLength = 4;        // "Nope"

    /// <summary>Retail purple checkerboard palette for the naming screen ($CB:CEF4, 32 bytes).</summary>
    public const int NamingCheckerboardPalette = 0xCBCEF4;

    private readonly string[] _prompts = new string[Categories];
    private readonly string _confirmFood, _confirmThing, _confirmQuestion, _confirmYep, _confirmNope;

    private static readonly int[] MaxLengths = { 5, 5, 5, 5, 6, 6, 6 };

    // Retail overworld sprite group IDs: Ness=1, Paula=2, Jeff=3, Poo=4, King=40, Food/Thing=none.
    private static readonly int[] SpriteGroups = { 1, 2, 3, 4, 40, 0, 0 };

    /// <summary>The retail naming screen's grid pages ($EF:A6D2 holds their addresses).</summary>
    public const int GridPages = 0xEFA6D3;
    public const int GridPageCount = 6;
    public const int UpperGridPage = 0;
    public const int LowerGridPage = 1;
    public const int ActionGridPage = 4;

    /// <summary>
    /// One record of the retail naming grid: where it sits in the grid (a column 8 pixels wide and a row 16 pixels
    /// tall) and the characters it holds.
    /// </summary>
    public sealed class GridRecord
    {
        /// <summary>The record's column, in 8-pixel units.</summary>
        public int Column { get; }

        /// <summary>The record's row, in 16-pixel units.</summary>
        public int Row { get; }

        /// <summary>The record's characters.</summary>
        public string Text { get; }

        public GridRecord(int column, int row, string text)
        {
            Column = column;
            Row = row;
            Text = text;
        }
    }

    /// <summary>One page of the retail naming screen's grid: the records it holds.</summary>
    public sealed class GridPage
    {
        /// <summary>The page's records, in the order the cartridge lists them.</summary>
        public List<GridRecord> Records { get; } = new List<GridRecord>();
    }

    private readonly EarthBoundGame _game;
    private readonly GameState _state;
    private readonly TextWindow _window;
    private readonly OverworldSprites _sprites;
    private readonly string[] _chosen = new string[Categories];

    /// <summary>
    /// The "Don't Care" preset each step is showing. Retail starts a step with no preset chosen (-1) and the
    /// first press of the button takes the first one ("Ness", "Paula", "Jeff", "Poo", "King", "Steak", "Rockin"):
    /// the retail naming screen holds its preset index at $FFFF until the button is pressed ($C1:E597) and then
    /// counts it up, wrapping after the last preset ($C1:E518).
    /// </summary>
    private readonly int[] _presetIndex = new int[Categories];

    private int _step;        // 0..6 = naming category, 7 = confirmation
    private int _cursorIndex; // the selected cell of the grid
    private int _confirmCursor; // 0=Yep, 1=Nope
    private int _animTick;
    private bool _done;
    private bool _uppercase = true;

    private readonly GridPage _upperGrid;
    private readonly GridPage _lowerGrid;
    private readonly GridPage _actionGrid;
    private List<TextWindow.NamingCell> _cells = new List<TextWindow.NamingCell>();

    public bool Completed => _done;

    /// <summary>The retail prompt for each naming step, read from the cartridge.</summary>
    public IReadOnlyList<string> Prompts => _prompts;

    /// <summary>The grid's selectable cells, in the order the cursor walks them.</summary>
    public IReadOnlyList<TextWindow.NamingCell> Cells => _cells;

    /// <summary>The step on screen: 0 to 6 are the seven names, 7 is the confirmation.</summary>
    public int Step => _step;

    /// <summary>The cell the cursor is on.</summary>
    public int CursorIndex => _cursorIndex;

    /// <summary>The names entered so far, one per step.</summary>
    public IReadOnlyList<string> ChosenNames => _chosen;

    public NamingScreen(EarthBoundGame game, GameState state, TextWindow window)
    {
        _game = game;
        _state = state;
        _window = window;
        _sprites = new OverworldSprites(game.Rom);
        _upperGrid = ReadGridPage(game.Rom, ReadPageAddress(game.Rom, UpperGridPage));
        _lowerGrid = ReadGridPage(game.Rom, ReadPageAddress(game.Rom, LowerGridPage));
        _actionGrid = ReadGridPage(game.Rom, ReadPageAddress(game.Rom, ActionGridPage));
        for (int i = 0; i < Categories; i++)
        {
            // The retail screen opens with an empty name box (the cursor and the full stops of the empty slots)
            // and with no "Don't Care" preset chosen yet.
            _chosen[i] = "";
            _presetIndex[i] = -1;
            _prompts[i] = ReadPrompt(game.Rom, PromptAddresses[i], PromptLengths[i]);
        }
        _confirmFood = ReadPrompt(game.Rom, ConfirmFoodAddress, ConfirmFoodLength);
        _confirmThing = ReadPrompt(game.Rom, ConfirmThingAddress, ConfirmThingLength);
        _confirmQuestion = ReadPrompt(game.Rom, ConfirmQuestionAddress, ConfirmQuestionLength);
        _confirmYep = ReadPrompt(game.Rom, ConfirmYepAddress, ConfirmYepLength);
        _confirmNope = ReadPrompt(game.Rom, ConfirmNopeAddress, ConfirmNopeLength);
        RebuildCells();
    }

    /// <summary>The address of one of the retail naming screen's grid pages.</summary>
    public static int ReadPageAddress(CartridgeRom rom, int index)
    {
        var bytes = rom.From(GridPages + Math.Clamp(index, 0, GridPageCount - 1) * 4);
        return bytes[0] | (bytes[1] << 8) | (bytes[2] << 16);
    }

    /// <summary>
    /// Reads one page of the retail naming screen's grid ($EF:A460): its records, each "18 05 column row" followed by
    /// the characters, every one of them behind a 0x2F separator, and the page ending at the 0x02 byte.
    /// </summary>
    public static GridPage ReadGridPage(CartridgeRom rom, int address)
    {
        var page = new GridPage();
        var bytes = rom.From(address);
        int i = 0;
        while (i < bytes.Length)
        {
            if (bytes[i] == 0x02) break;
            if (bytes[i] == 0x18 && i + 3 < bytes.Length && bytes[i + 1] == 0x05)
            {
                int column = bytes[i + 2];
                int row = bytes[i + 3];
                i += 4;
                var characters = new StringBuilder();
                while (i < bytes.Length && bytes[i] != 0x18 && bytes[i] != 0x02)
                {
                    if (bytes[i] != 0x2F && bytes[i] >= 0x50) characters.Append((char)(bytes[i] - 0x30));
                    i++;
                }
                page.Records.Add(new GridRecord(column, row, characters.ToString()));
            }
            else
            {
                i++;
            }
        }
        return page;
    }

    /// <summary>Reads one of the retail naming screen's prompts from the cartridge.</summary>
    public static string ReadPrompt(CartridgeRom rom, int address, int length)
    {
        var bytes = rom.From(address);
        var characters = new char[length];
        for (int i = 0; i < length; i++) characters[i] = (char)(bytes[i] - 0x30);
        return new string(characters);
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
        display.SetBackground(1, 0, 0x3800, 0x0000);
        display.SetObjects(3);
        display.MainScreen = 0x13; // BG1 + BG2 + OBJ

        _window.ApplyFlavorPalette(_state.WindowFlavor);
        display.Palette.Write(0x40, _game.Read(FileSelect.CheckerboardPalette)[..32]);
        _sprites.LoadPalettes(display);
        _sprites.ClearTileCache();
        display.PaletteUpload = Display.UploadAll;

        // Decompress the retail 4bpp checkerboard tiles ($CB:D73D) and 32×32 tilemap ($CB:C0CA) onto BG2.
        var checkerTiles = HalCompression.Expand(_game.Rom.From(FileSelect.CheckerboardGraphics));
        display.Video.WriteVram(0x0000, 0x80, 0x01, false, checkerTiles, checkerTiles.Length);

        var rawMap = HalCompression.Expand(_game.Rom.From(FileSelect.CheckerboardTilemap));
        var checkerMap = new byte[32 * 32 * 2];
        int mapEntries = Math.Min(rawMap.Length / 2, 32 * 32);
        for (int i = 0; i < mapEntries; i++)
        {
            ushort entry = (ushort)(rawMap[i * 2] | (rawMap[i * 2 + 1] << 8));
            entry = (ushort)((entry & 0xC3FF) | (2 << 10)); // sub-palette 2, low priority behind BG1 & OBJ
            checkerMap[i * 2] = (byte)entry;
            checkerMap[i * 2 + 1] = (byte)(entry >> 8);
        }
        display.Video.WriteVram(0x3800, 0x80, 0x01, false, checkerMap, checkerMap.Length);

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
            if ((pressed & EarthBoundGame.ButtonUp) != 0) MoveCursor(-1, 0);
            else if ((pressed & EarthBoundGame.ButtonDown) != 0) MoveCursor(1, 0);
            else if ((pressed & EarthBoundGame.ButtonLeft) != 0) MoveCursor(0, -1);
            else if ((pressed & EarthBoundGame.ButtonRight) != 0) MoveCursor(0, 1);
            else if ((pressed & EarthBoundGame.ButtonB) != 0) Backspace();
            else if ((pressed & EarthBoundGame.ButtonA) != 0) ChooseCell();
        }
        else
        {
            if ((pressed & (EarthBoundGame.ButtonLeft | EarthBoundGame.ButtonRight | EarthBoundGame.ButtonUp | EarthBoundGame.ButtonDown)) != 0)
                _confirmCursor ^= 1;
            else if ((pressed & EarthBoundGame.ButtonB) != 0)
            {
                // Retail's B button on the confirmation screen starts the name entry screens over again, the
                // same as choosing "Nope".
                _step = 0;
                for (int i = 0; i < Categories; i++) _presetIndex[i] = -1;
                RebuildCells();
            }
            else if ((pressed & EarthBoundGame.ButtonA) != 0)
            {
                if (_confirmCursor == 0) _done = true;
                else
                {
                    _step = 0;
                    for (int i = 0; i < Categories; i++) _presetIndex[i] = -1;
                    RebuildCells();
                }
            }
        }

        if (!_done) Redraw();
    }

    /// <summary>
    /// Moves the cursor: <paramref name="rowStep"/> of -1 walks up the grid and 1 down it (0 stays on the row), and
    /// <paramref name="columnStep"/> of -1 or 1 walks left or right along the row.
    /// </summary>
    private void MoveCursor(int rowStep, int columnStep)
    {
        if (_cells.Count == 0) return;
        if (rowStep != 0)
        {
            int targetY = -1;
            int step = rowStep > 0 ? 1 : -1;
            for (int i = _cursorIndex + step; i >= 0 && i < _cells.Count; i += step)
            {
                if (step > 0 && _cells[i].Y <= _cells[_cursorIndex].Y) continue;
                if (step < 0 && _cells[i].Y >= _cells[_cursorIndex].Y) continue;
                targetY = _cells[i].Y;
                break;
            }
            if (targetY < 0) return;
            int best = -1, bestDistance = int.MaxValue;
            for (int i = 0; i < _cells.Count; i++)
            {
                if (_cells[i].Y != targetY) continue;
                int distance = Math.Abs(_cells[i].X - _cells[_cursorIndex].X);
                if (distance < bestDistance) { bestDistance = distance; best = i; }
            }
            if (best >= 0) _cursorIndex = best;
            return;
        }

        // Left and right walk along the row the cursor is on, wrapping round at its ends.
        int row = _cells[_cursorIndex].Y;
        int first = _cursorIndex;
        while (first > 0 && _cells[first - 1].Y == row) first--;
        int last = _cursorIndex;
        while (last + 1 < _cells.Count && _cells[last + 1].Y == row) last++;
        int count = last - first + 1;
        int offset = _cursorIndex - first + columnStep;
        offset = ((offset % count) + count) % count;
        _cursorIndex = first + offset;
    }

    /// <summary>Applies the cursor's cell: a character is typed, a button does what it says.</summary>
    private void ChooseCell()
    {
        if (_cursorIndex < 0 || _cursorIndex >= _cells.Count) return;
        TextWindow.NamingCell cell = _cells[_cursorIndex];
        if (cell.Character)
        {
            AppendCharacter(cell.Text[0], MaxLengths[_step]);
            return;
        }

        switch (cell.Text)
        {
            case "CAPITAL":
                _uppercase = true;
                RebuildCells();
                break;
            case "small":
                _uppercase = false;
                RebuildCells();
                break;
            case "Don't Care":
                // The first press takes the first preset; the button counts up and wraps round after the last.
                _presetIndex[_step] = (_presetIndex[_step] + 1) % PresetsPerCategory;
                _chosen[_step] = ReadPreset(_game.Rom, _step, _presetIndex[_step]);
                break;
            case "Backspace":
                Backspace();
                break;
            case "OK":
                // Retail refuses to accept an empty name: its OK handler measures the name that has been typed
                // and leaves the screen alone when there is nothing there ($C1:EA65).
                if (_chosen[_step].Length == 0) break;
                _step++;
                if (_step < Categories) _presetIndex[_step] = -1;
                _confirmCursor = 0;
                RebuildCells();
                break;
        }
    }

    private void Redraw()
    {
        if (_step < Categories)
        {
            _window.DrawNamingScreen(_prompts[_step], _chosen[_step], MaxLengths[_step], _cells, _cursorIndex);
        }
        else
        {
            _window.DrawNamingConfirm(_chosen, _confirmCursor, _confirmFood, _confirmThing, _confirmQuestion, _confirmYep, _confirmNope);
        }
    }

    /// <summary>
    /// Rebuilds the grid's cells: the character page's records hold characters 16 pixels apart and the action page's
    /// records hold the buttons, each at the column the cartridge gives it.
    /// </summary>
    private void RebuildCells()
    {
        GridPage page = _uppercase ? _upperGrid : _lowerGrid;
        var cells = new List<TextWindow.NamingCell>();
        foreach (GridRecord record in page.Records)
        {
            int x = TextWindow.NamingGridLeft + record.Column * TextWindow.NamingColumnWidth;
            int y = TextWindow.NamingGridTop + record.Row * TextWindow.NamingRowHeight;
            for (int i = 0; i < record.Text.Length; i++)
                cells.Add(new TextWindow.NamingCell(x + i * TextWindow.NamingCharacterPitch, y, record.Text[i].ToString(), true));
        }
        foreach (GridRecord record in _actionGrid.Records)
        {
            int x = TextWindow.NamingGridLeft + record.Column * TextWindow.NamingColumnWidth;
            int y = TextWindow.NamingGridTop + record.Row * TextWindow.NamingRowHeight;
            cells.Add(new TextWindow.NamingCell(x, y, record.Text, false));
        }
        cells.Sort((a, b) => a.Y != b.Y ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X));
        _cells = cells;
        if (_cursorIndex >= _cells.Count) _cursorIndex = 0;
    }

    /// <summary>Types a character into the current name.</summary>
    private void AppendCharacter(char character, int maxLen)
    {
        if (_chosen[_step].Length >= maxLen) return;
        _chosen[_step] += character;
    }

    /// <summary>
    /// Erases the last character. Retail's B button only erases: it does not step back to the previous name, and
    /// a name is only left with the OK button.
    /// </summary>
    private void Backspace()
    {
        if (_chosen[_step].Length > 0) _chosen[_step] = _chosen[_step][..^1];
    }

    private void DrawCharacterSprites(Display display)
    {
        _sprites.BeginFrame(display.Video);
        int walkFrame = (_animTick >> 4) & 1;
        if (_step < Categories)
        {
            int sg = SpriteGroups[_step];
            if (sg != 0)
                _sprites.Draw(display.Video, sg, direction: 4, walkFrame, screenX: 18, screenY: 46, priority: 3);
        }
        else
        {
            for (int i = 0; i < 4; i++)
                _sprites.Draw(display.Video, SpriteGroups[i], direction: 4, walkFrame, screenX: 24, screenY: 40 + i * 32, priority: 3);
            _sprites.Draw(display.Video, SpriteGroups[4], direction: 4, walkFrame, screenX: 136, screenY: 40, priority: 3);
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
