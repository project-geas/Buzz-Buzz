// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Games.EarthBound.Fileselect;
using Wol.Games.EarthBound.Video;

namespace Wol.Games.EarthBound.Text;

/// <summary>
/// Renders EarthBound's dialogue windows, captions, and choice cursors onto SNES BG1 (4bpp tiles at VRAM $4000,
/// tilemap at $5C00, using CGRAM sub-palette 0 for text and sub-palette 1 for the window frame). When closed,
/// BG1 is cleared to tile 0 (transparent) so the overworld map and sprites underneath show unobstructed.
/// </summary>
public sealed class TextWindow
{
    public const int TilesVram = 0x4000;
    public const int TilemapVram = 0x5C00;
    private const int MaxTiles = 448; // $4000..$5BFF — strictly below BG1 tilemap at $5C00 (BG2 64x32 map lives at $3800..$3FFF)
    private const int SolidBlackTile = 1;

    private const int TextWhite = 1, CursorEdge = 6;
    private const int WindowWhite = 1, WindowGrey = 14, WindowBlack = 15;

    private readonly EarthBoundGame _game;
    private readonly GameFont _font;
    private readonly GameFont _introFont;
    private readonly byte[] _tiles = new byte[MaxTiles * 32];
    private readonly byte[] _tilemap = new byte[32 * 32 * 2];
    private readonly int[] _cellTile = new int[32 * 32];
    private readonly byte[] _cellPalette = new byte[32 * 32];

    public TextWindow(EarthBoundGame game)
    {
        _game = game;
        _font = new GameFont(game.Rom, GameFont.Main);
        _introFont = new GameFont(game.Rom, GameFont.Intro);
    }

    /// <summary>Loads the window flavour's text (sub-palette 0) and border (sub-palette 1) palettes into CGRAM.</summary>
    public void ApplyFlavorPalette(int flavor)
    {
        int clamped = Math.Clamp(flavor, 0, 3);
        var bytes = _game.Read(FileSelect.WindowPalettes + clamped * 64);
        var palette = _game.Display.Palette;
        palette.Write(0x00, bytes[..32]);
        palette.Write(0x20, bytes[32..64]);
        _game.Display.PaletteUpload = Display.UploadAll;
    }

    /// <summary>Clears BG1 to completely transparent.</summary>
    public void Clear()
    {
        Array.Clear(_tilemap);
        _game.Display.Video.WriteVram(TilemapVram, 0x80, 0x01, false, _tilemap, _tilemap.Length);
    }

    /// <summary>Draws a centred caption on BG1 using EarthBound's retail serif intro font ($E1:22FA).</summary>
    public void DrawIntroCaption(params string[] lines)
    {
        BeginBuild();
        int tile = SolidBlackTile + 1;
        int totalHeight = lines.Length * 18;
        int startY = (224 - totalHeight) / 2;
        for (int i = 0; i < lines.Length; i++)
        {
            int width = MeasureWith(_introFont, lines[i]);
            int x = Math.Max(8, (256 - width) / 2);
            int y = startY + i * 18;
            DrawStringWith(_introFont, lines[i], x, y, 0, ref tile);
        }
        Upload();
    }

    /// <summary>Draws a centred caption on BG1 without a window frame.</summary>
    public void DrawCaption(params string[] lines)
    {
        BeginBuild();
        int tile = SolidBlackTile + 1;
        int totalHeight = lines.Length * 16;
        int startY = (224 - totalHeight) / 2;
        for (int i = 0; i < lines.Length; i++)
        {
            int width = Measure(lines[i]);
            int x = Math.Max(8, (256 - width) / 2);
            int y = startY + i * 16;
            DrawString(lines[i], x, y, 0, ref tile);
        }
        Upload();
    }

    /// <summary>Draws a dialogue window at the top of the screen with EarthBound's rounded frame and text.</summary>
    public void DrawDialogue(string[] lines, int cursorLine = -1, bool showPrompt = false)
    {
        BeginBuild();
        int tile = SolidBlackTile + 1;
        int displayLines = Math.Clamp(lines.Length, 1, 4);
        int left = 16, right = 239;
        int top = 16;
        int bottom = top + displayLines * 16 + 15;

        DrawFrame(left, top, right, bottom, ref tile);

        // Draw text lines (sub-palette 0) over the interior.
        for (int i = 0; i < lines.Length && i < 4; i++)
            DrawString(lines[i], left + 16, top + 8 + i * 16, palette: 0, ref tile);

        if (cursorLine >= 0 && cursorLine < 4)
        {
            int cx = left + 8;
            int cy = top + 8 + cursorLine * 16 + 3;
            for (int row = 0; row < 8; row++)
            {
                int white = Math.Min(row, 7 - row);
                for (int col = 0; col < white; col++) SetPixel(cx + col, cy + row, TextWhite, palette: 0, ref tile);
                SetPixel(cx + white, cy + row, CursorEdge, palette: 0, ref tile);
            }
        }
        else if (showPrompt)
        {
            // Small downward triangle prompt at bottom-right of the window.
            int px = right - 14;
            int py = bottom - 10;
            for (int row = 0; row < 4; row++)
                for (int col = row; col < 7 - row; col++)
                    SetPixel(px + col, py + row, TextWhite, palette: 0, ref tile);
        }

        Upload();
    }

    /// <summary>
    /// Draws EarthBound's battle layout on BG1: the top command/message window (y=8..84) plus bottom party HP/PP
    /// rolling odometer cards (y=156..218), leaving the centre clear for the battle background and enemy sprite.
    /// </summary>
    public void DrawBattleScreen(
        string[] topLines,
        int cursorLine,
        bool showPrompt,
        IReadOnlyList<State.CharacterState> party,
        int activeIndex)
    {
        BeginBuild();
        int tile = SolidBlackTile + 1;

        // Top battle box (up to 4 lines).
        int displayLines = Math.Clamp(topLines.Length, 1, 4);
        int topLeft = 16, topRight = 239, topY = 8;
        int topBottom = topY + displayLines * 16 + 11;
        DrawFrame(topLeft, topY, topRight, topBottom, ref tile);
        for (int i = 0; i < topLines.Length && i < 4; i++)
            DrawString(topLines[i], topLeft + 16, topY + 6 + i * 16, palette: 0, ref tile);

        if (cursorLine >= 0 && cursorLine < 4)
        {
            int cx = topLeft + 8;
            int cy = topY + 6 + cursorLine * 16 + 3;
            for (int row = 0; row < 8; row++)
            {
                int white = Math.Min(row, 7 - row);
                for (int col = 0; col < white; col++) SetPixel(cx + col, cy + row, TextWhite, palette: 0, ref tile);
                SetPixel(cx + white, cy + row, CursorEdge, palette: 0, ref tile);
            }
        }
        else if (showPrompt)
        {
            int px = topRight - 14, py = topBottom - 9;
            for (int row = 0; row < 4; row++)
                for (int col = row; col < 7 - row; col++)
                    SetPixel(px + col, py + row, TextWhite, palette: 0, ref tile);
        }

        DrawPartyCards(party, activeIndex, ref tile);
        Upload();
    }

    /// <summary>
    /// Draws EarthBound's retail 2-column × 3-row battle command window (with active character header) in the top-left
    /// plus bottom party HP/PP rolling cards, leaving the enemy and wavy battle background unobstructed.
    /// </summary>
    public void DrawBattleCommandMenu(
        string actorName,
        string[] commands,
        int cursorIndex,
        IReadOnlyList<State.CharacterState> party,
        int activeIndex)
    {
        BeginBuild();
        int tile = SolidBlackTile + 1;

        DrawFrame(8, 8, 174, 78, ref tile);
        DrawString(actorName, 20, 12, palette: 0, ref tile);
        for (int i = 0; i < commands.Length && i < 6; i++)
        {
            int col = i / 3;
            int row = i % 3;
            int x = col == 0 ? 24 : 96;
            int y = 28 + row * 16;
            if (i == cursorIndex) DrawCursor(x - 8, y + 3, ref tile);
            DrawString(commands[i], x, y, palette: 0, ref tile);
        }

        DrawPartyCards(party, activeIndex, ref tile);
        Upload();
    }

    /// <summary>
    /// Draws EarthBound's retail overworld command overlay on BG1: compact 2-column × 3-row command box in the
    /// top-left (Talk to / Goods / PSI / Equip / Check / Status), cash window in the top-right, and party HP/PP
    /// cards along the bottom.
    /// </summary>
    public void DrawOverworldCommandMenu(
        string[] commands,
        int cursorIndex,
        int money,
        IReadOnlyList<State.CharacterState> party)
    {
        BeginBuild();
        int tile = SolidBlackTile + 1;

        // Top-left 2-column × 3-row command box.
        DrawFrame(8, 8, 152, 66, ref tile);
        for (int i = 0; i < commands.Length && i < 6; i++)
        {
            int col = i / 3;
            int row = i % 3;
            int x = col == 0 ? 24 : 96;
            int y = 14 + row * 16;
            if (i == cursorIndex) DrawCursor(x - 8, y + 3, ref tile);
            DrawString(commands[i], x, y, palette: 0, ref tile);
        }

        // Top-right cash box ($).
        DrawFrame(160, 8, 247, 36, ref tile);
        string cash = $"${money}";
        DrawString(cash, Math.Max(168, 240 - Measure(cash)), 15, palette: 0, ref tile);

        DrawPartyCards(party, activeIndex: -1, ref tile);
        Upload();
    }

    private void DrawPartyCards(IReadOnlyList<State.CharacterState> party, int activeIndex, ref int tile)
    {
        int count = Math.Clamp(party.Count, 1, 4);
        int cardW = 56, gap = 4;
        int totalW = count * cardW + (count - 1) * gap;
        int startX = (256 - totalW) / 2;
        for (int i = 0; i < count; i++)
        {
            var ch = party[i];
            int cx0 = startX + i * (cardW + gap);
            int cy0 = i == activeIndex ? 156 : 162; // active character's card pops up like retail
            int cy1 = cy0 + 54;
            DrawFrame(cx0, cy0, cx0 + cardW - 1, cy1, ref tile);
            string header = ch.Hp == 0 ? $"{ch.Name}*" : ch.Status switch
            {
                State.StatusAilment.Poison => "PSN",
                State.StatusAilment.Cold => "CLD",
                State.StatusAilment.Numbness => "NMB",
                State.StatusAilment.Mushroomized => "MSH",
                _ => ch.Name,
            };
            int nameW = Measure(header);
            DrawString(header, cx0 + Math.Max(5, (cardW - nameW) / 2), cy0 + 5, palette: 0, ref tile);
            // Retail horizontal separator under character name.
            for (int x = cx0 + 5; x < cx0 + cardW - 5; x++)
                SetPixel(x, cy0 + 19, CursorEdge, palette: 0, ref tile);
            string hpNum = Math.Clamp((int)ch.Hp, 0, 999).ToString("000");
            string ppNum = Math.Clamp((int)ch.Pp, 0, 999).ToString("000");
            DrawString("HP", cx0 + 6, cy0 + 22, palette: 0, ref tile);
            DrawString(hpNum, cx0 + cardW - 6 - Measure(hpNum), cy0 + 22, palette: 0, ref tile);
            DrawString("PP", cx0 + 6, cy0 + 36, palette: 0, ref tile);
            DrawString(ppNum, cx0 + cardW - 6 - Measure(ppNum), cy0 + 36, palette: 0, ref tile);
        }
    }

    /// <summary>
    /// Draws EarthBound's retail shop item list with right-aligned prices and a separate Cash ($) window in the top-right.
    /// </summary>
    public void DrawShopList(string[] itemNames, int[] prices, int cursorLine, int cash)
    {
        BeginBuild();
        int tile = SolidBlackTile + 1;

        // Top-right cash box ($).
        DrawFrame(160, 8, 247, 36, ref tile);
        string cashStr = $"${cash}";
        DrawString(cashStr, Math.Max(168, 240 - Measure(cashStr)), 15, palette: 0, ref tile);

        // Main item + price list window below.
        int count = Math.Clamp(itemNames.Length, 1, 4);
        int top = 44;
        int bottom = top + count * 16 + 15;
        DrawFrame(16, top, 239, bottom, ref tile);
        for (int i = 0; i < count; i++)
        {
            int y = top + 8 + i * 16;
            if (i == cursorLine) DrawCursor(24, y + 3, ref tile);
            DrawString(itemNames[i], 32, y, palette: 0, ref tile);
            string priceStr = $"${prices[i]}";
            DrawString(priceStr, Math.Max(140, 230 - Measure(priceStr)), y, palette: 0, ref tile);
        }

        Upload();
    }

    /// <summary>
    /// Draws EarthBound's retail full character Status sheet showing Level, HP/PP, all 7 stats (Offense, Defense,
    /// Speed, Guts, Vitality, IQ, Luck), Experience, and EXP to next level.
    /// </summary>
    public void DrawStatusSheet(State.CharacterState ch, int effectiveOffense, int effectiveDefense, int nextLevelExp)
    {
        BeginBuild();
        int tile = SolidBlackTile + 1;

        DrawFrame(12, 12, 243, 198, ref tile);
        DrawString($"{ch.Name}", 24, 18, palette: 0, ref tile);
        DrawString($"Level: {ch.Level}", 124, 18, palette: 0, ref tile);

        DrawString($"Hit Points:", 24, 38, palette: 0, ref tile);
        DrawString($"{ch.Hp}/{ch.MaxHp}", 148, 38, palette: 0, ref tile);
        DrawString($"Psychic Points:", 24, 54, palette: 0, ref tile);
        DrawString($"{ch.Pp}/{ch.MaxPp}", 148, 54, palette: 0, ref tile);

        DrawString($"Offense:", 24, 76, palette: 0, ref tile);
        DrawString($"{effectiveOffense}", 92, 76, palette: 0, ref tile);
        DrawString($"Defense:", 132, 76, palette: 0, ref tile);
        DrawString($"{effectiveDefense}", 204, 76, palette: 0, ref tile);

        DrawString($"Speed:", 24, 94, palette: 0, ref tile);
        DrawString($"{ch.Speed}", 92, 94, palette: 0, ref tile);
        DrawString($"Guts:", 132, 94, palette: 0, ref tile);
        DrawString($"{ch.Guts}", 204, 94, palette: 0, ref tile);

        DrawString($"Vitality:", 24, 112, palette: 0, ref tile);
        DrawString($"{ch.Vitality}", 92, 112, palette: 0, ref tile);
        DrawString($"IQ:", 132, 112, palette: 0, ref tile);
        DrawString($"{ch.Iq}", 204, 112, palette: 0, ref tile);

        DrawString($"Luck:", 24, 130, palette: 0, ref tile);
        DrawString($"{ch.Luck}", 92, 130, palette: 0, ref tile);

        DrawString($"Exp. Points:", 24, 154, palette: 0, ref tile);
        DrawString($"{ch.Experience}", 148, 154, palette: 0, ref tile);
        DrawString($"For Next Level:", 24, 172, palette: 0, ref tile);
        DrawString($"{nextLevelExp}", 148, 172, palette: 0, ref tile);

        Upload();
    }

    /// <summary>
    /// Draws EarthBound's retail Naming Screen layout on BG1: a top prompt/name box (leaving the left clear for the
    /// animated character sprite) and a bottom full-alphabet selection grid with Back / Don't Care / OK actions.
    /// </summary>
    public void DrawNamingScreen(
        string prompt,
        string currentName,
        int maxLength,
        string[] gridRows,
        int cursorRow,
        int cursorCol,
        string[] actionLabels,
        int activeAction,
        bool hasSprite)
    {
        BeginBuild();
        int tile = SolidBlackTile + 3; // reserve tiles 2 & 3 for the retail checkerboard background

        // Top prompt + current name box.
        DrawFrame(16, 12, 239, 64, ref tile);
        int textX = hasSprite ? 64 : 28;
        DrawString(prompt, textX, 18, palette: 0, ref tile);

        DrawString(currentName, textX, 38, palette: 0, ref tile);
        // Draw crisp pixel underlines for remaining character slots (ASCII '_' is Omega in EarthBound's font).
        int slotX = textX + Measure(currentName) + 1;
        for (int s = currentName.Length; s < maxLength; s++)
        {
            for (int u = 0; u < 6; u++) SetPixel(slotX + u, 50, TextWhite, palette: 0, ref tile);
            slotX += 8;
        }

        // Bottom full alphabet grid box (4 character rows + 1 action row).
        DrawFrame(16, 74, 239, 212, ref tile);
        for (int r = 0; r < gridRows.Length; r++)
        {
            int y = 84 + r * 24;
            string row = gridRows[r];
            for (int c = 0; c < row.Length; c++)
            {
                int x = 32 + c * 14 + (c >= 7 ? 8 : 0);
                if (cursorRow == r && cursorCol == c)
                    DrawCursor(x - 7, y + 3, ref tile);
                DrawString(row[c].ToString(), x, y, palette: 0, ref tile);
            }
        }

        // Action row at bottom of grid: Back, Don't Care, OK.
        int[] actionX = { 36, 100, 192 };
        int actionY = 186;
        for (int i = 0; i < actionLabels.Length && i < actionX.Length; i++)
        {
            if (cursorRow == gridRows.Length && activeAction == i)
                DrawCursor(actionX[i] - 8, actionY + 3, ref tile);
            DrawString(actionLabels[i], actionX[i], actionY, palette: 0, ref tile);
        }

        // Fill all empty background cells with the retail green/blue checkerboard (tiles 2 & 3, sub-palette 2).
        FillCheckerboardBackground();
        Upload();
    }

    /// <summary>Draws EarthBound's retail Naming Screen confirmation summary ("Are you sure?" Yep / Nope).</summary>
    public void DrawNamingConfirm(string[] chosenNames, int cursorIndex)
    {
        BeginBuild();
        int tile = SolidBlackTile + 3;

        DrawFrame(16, 12, 239, 152, ref tile);
        // Leave top band (y=16..56) for the 4 party sprites + King walking above their names.
        DrawString($"{chosenNames[0]}", 32, 60, palette: 0, ref tile);
        DrawString($"{chosenNames[1]}", 84, 60, palette: 0, ref tile);
        DrawString($"{chosenNames[2]}", 136, 60, palette: 0, ref tile);
        DrawString($"{chosenNames[3]}", 188, 60, palette: 0, ref tile);
        DrawString($"Pet: {chosenNames[4]}", 32, 84, palette: 0, ref tile);
        DrawString($"Favorite food: {chosenNames[5]}", 32, 104, palette: 0, ref tile);
        DrawString($"Favorite thing: {chosenNames[6]}", 32, 124, palette: 0, ref tile);

        DrawFrame(16, 160, 239, 212, ref tile);
        DrawString("Are you sure?", 32, 168, palette: 0, ref tile);
        DrawString("Yep", 64, 188, palette: 0, ref tile);
        DrawString("Nope", 144, 188, palette: 0, ref tile);
        DrawCursor(cursorIndex == 0 ? 54 : 134, 191, ref tile);

        FillCheckerboardBackground();
        Upload();
    }

    private void FillCheckerboardBackground()
    {
        const int greenTile = SolidBlackTile + 1;
        const int blueTile = SolidBlackTile + 2;
        for (int row = 0; row < 8; row++)
        {
            _tiles[greenTile * 32 + row * 2] = 0xFF;            // colour 1 (green in $CB:CED4)
            _tiles[blueTile * 32 + 16 + row * 2 + 1] = 0xFF;    // colour 8 (blue in $CB:CED4)
        }
        for (int r = 0; r < 28; r++)
            for (int c = 0; c < 32; c++)
            {
                int cell = r * 32 + c;
                if (_cellTile[cell] < 0)
                {
                    _cellTile[cell] = ((r + c) & 1) == 0 ? greenTile : blueTile;
                    _cellPalette[cell] = 2;
                }
            }
    }

    private void DrawCursor(int cx, int cy, ref int tile)
    {
        for (int row = 0; row < 8; row++)
        {
            int white = Math.Min(row, 7 - row);
            for (int col = 0; col < white; col++) SetPixel(cx + col, cy + row, TextWhite, palette: 0, ref tile);
            SetPixel(cx + white, cy + row, CursorEdge, palette: 0, ref tile);
        }
    }

    private void DrawFrame(int left, int top, int right, int bottom, ref int tile)
    {
        // Pre-fill purely interior 8x8 cells with the shared solid-black tile (leaving outer border cells intact).
        int innerCol0 = (left + 8) >> 3;
        int innerCol1 = (right - 9) >> 3;
        int innerRow0 = (top + 8) >> 3;
        int innerRow1 = (bottom - 9) >> 3;
        for (int r = innerRow0; r <= innerRow1; r++)
            for (int c = innerCol0; c <= innerCol1; c++)
            {
                if (c < 0 || c >= 32 || r < 0 || r >= 28) continue;
                int cell = r * 32 + c;
                _cellTile[cell] = SolidBlackTile;
                _cellPalette[cell] = 1;
            }

        for (int y = top; y <= bottom; y++)
        {
            int r = y >> 3;
            bool innerRow = r >= innerRow0 && r <= innerRow1;
            for (int x = left; x <= right; x++)
            {
                if (innerRow && (x >> 3) >= innerCol0 && (x >> 3) <= innerCol1)
                {
                    x = ((innerCol1 + 1) << 3) - 1;
                    continue;
                }
                byte col = WindowColour(x, y, left, top, right, bottom);
                if (col != 0) SetPixel(x, y, col, palette: 1, ref tile);
            }
        }
    }

    private void BeginBuild()
    {
        Array.Clear(_tiles);
        Array.Clear(_tilemap);
        Array.Fill(_cellTile, -1);
        Array.Clear(_cellPalette);
        // Populate SolidBlackTile (tile 1) with colour 15 (WindowBlack = 0b1111 in all 4 bitplanes).
        Array.Fill(_tiles, (byte)0xFF, SolidBlackTile * 32, 32);
    }

    private void Upload()
    {
        for (int row = 0; row < 32; row++)
            for (int col = 0; col < 32; col++)
            {
                int cell = row * 32 + col;
                int t = _cellTile[cell] < 0 ? 0 : _cellTile[cell];
                int entry = t | (_cellPalette[cell] << 10) | (1 << 13); // high priority on top of BG2
                int at = cell * 2;
                _tilemap[at] = (byte)entry;
                _tilemap[at + 1] = (byte)(entry >> 8);
            }
        var video = _game.Display.Video;
        video.WriteVram(TilesVram, 0x80, 0x01, false, _tiles, _tiles.Length);
        video.WriteVram(TilemapVram, 0x80, 0x01, false, _tilemap, _tilemap.Length);
    }

    private int Measure(string text) => MeasureWith(_font, text);

    private static int MeasureWith(GameFont font, string text)
    {
        int w = 0;
        foreach (char c in text)
            if (c >= ' ' && c <= '~') w += font.Advance(c);
        return w;
    }

    private void DrawString(string text, int x, int y, byte palette, ref int tile) =>
        DrawStringWith(_font, text, x, y, palette, ref tile);

    private void DrawStringWith(GameFont font, string text, int x, int y, byte palette, ref int tile)
    {
        foreach (char c in text)
        {
            if (c < ' ' || c > '~') continue;
            int maxCol = Math.Min(16, font.Width(c) + 1);
            for (int row = 0; row < font.Height; row++)
                for (int col = 0; col < maxCol; col++)
                    if (font.Ink(c, col, row))
                        SetPixel(x + col, y + row, TextWhite, palette, ref tile);
            x += font.Advance(c);
        }
    }

    private void SetPixel(int x, int y, int colour, byte palette, ref int tile)
    {
        if (x < 0 || x >= 256 || y < 0 || y >= 224) return;
        int col = x >> 3, row = y >> 3;
        int cell = row * 32 + col;
        if (_cellTile[cell] < 0)
        {
            if (tile >= MaxTiles) return;
            _cellTile[cell] = tile++;
            _cellPalette[cell] = palette;
        }
        else if (_cellTile[cell] == SolidBlackTile)
        {
            if (tile >= MaxTiles) return;
            int fresh = tile++;
            Array.Copy(_tiles, SolidBlackTile * 32, _tiles, fresh * 32, 32);
            _cellTile[cell] = fresh;
        }
        int at = _cellTile[cell] * 32;
        int px = x & 7, py = y & 7;
        for (int plane = 0; plane < 4; plane++)
        {
            int offset = plane < 2 ? at + py * 2 + plane : at + 16 + py * 2 + plane - 2;
            byte bit = (byte)(0x80 >> px);
            if (((colour >> plane) & 1) != 0) _tiles[offset] |= bit;
            else _tiles[offset] &= (byte)~bit;
        }
    }

    private static byte WindowColour(int x, int y, int left, int top, int right, int bottom)
    {
        if (!Inside(x, y, left, top, right, bottom, 4)) return 0;
        if (!Inside(x, y, left + 1, top + 1, right - 1, bottom - 1, 3)) return WindowBlack;
        if (!Inside(x, y, left + 2, top + 2, right - 2, bottom - 2, 2)) return WindowGrey;
        if (!Inside(x, y, left + 3, top + 3, right - 3, bottom - 3, 1)) return WindowWhite;
        if (!Inside(x, y, left + 4, top + 4, right - 4, bottom - 4, 1)) return WindowGrey;
        return WindowBlack;
    }

    private static bool Inside(int x, int y, int left, int top, int right, int bottom, int radius)
    {
        if (x < left || x > right || y < top || y > bottom) return false;
        int nl = left + radius, nt = top + radius, nr = right - radius, nb = bottom - radius;
        int dx = x < nl ? nl - x : x > nr ? x - nr : 0;
        int dy = y < nt ? nt - y : y > nb ? y - nb : 0;
        return dx * dx + dy * dy <= radius * radius;
    }
}
