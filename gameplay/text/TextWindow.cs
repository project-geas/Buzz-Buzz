// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Text;
using Wol.Games.EarthBound.Fileselect;
using Wol.Games.EarthBound.State;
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

    /// <summary>The palette the retail writes for the opening's caption cards ($CB:CE14).</summary>
    public const int CaptionPalette = 0xCBCE14;
    private const int MaxTiles = 448; // $4000..$5BFF — strictly below BG1 tilemap at $5C00 (BG2 64x32 map lives at $3800..$3FFF)
    private const int SolidBlackTile = 1;
    private const int SolidPinkTile = 2;
    private const int SolidCreamTile = 3;
    private const int CheckerGreenTile = 4;
    private const int CheckerBlueTile = 5;

    /// <summary>
    /// The first tile that is not one of the shared solid ones. The tiles of a screen are handed out from
    /// here, so the shared tiles keep the colours they were given and a tile of a screen's own is known by
    /// its number.
    /// </summary>
    private const int FirstOwnTile = 6;

    private const int TextWhite = 1, CursorEdge = 6;

    // The retail's window frame, measured in a recording of the retail game at the game's own resolution.
    // The frame is five pixels wide and stands one pixel inside the window's bounds: a dark grey where
    // it meets the scene, a mid grey, the white band, a mid grey and a near-black line, with the black of
    // the window's interior beyond it. The white band is the retail's own white (30), the greys its own
    // (18), the dark (5) and the line (3).
    //
    // The frame's colours are the entries of the window's own sub-palette 1, so the indices here are
    // that palette's, not the flavour's.
    private const int WindowBlack = 15;
    private const int WindowWhite = 1, WindowMid = 2, WindowDark = 3, WindowLine = 4;

    // The retail party card's colours, all taken from the window flavour's text sub-palette: the panel is the
    // pink (10), the frame's band the cream (13), its highlight and the lettering the white (5), and the
    // digits and the frame's outlines the near-black (15).
    private const int PartyPanel = 10, PartyCream = 13, PartyWhite = 5, PartyInk = 15;

    // The retail party card, measured in a recording of the retail game at the game's own resolution: the
    // card's frame is fifty-four pixels wide and sixty-two tall, and the pink panel inside it is forty by
    // forty-eight, seven pixels in from the frame on every side. The cards stand fifty-six pixels apart,
    // the row's top is y=152, and the active character's card pops up eight pixels.
    //
    // The retail lays the row out in tiles: the panel is five tiles wide and the cards are seven tiles
    // apart, so a row of n cards is 7n - 2 tiles wide, and the row is centred on the screen's middle — the
    // line between tiles 15 and 16 — which puts the first panel at tile 16 - (7n - 2) / 2. The rounding is
    // the retail's own: a row of an odd number of tiles is centred on a tile and a row of an even number on
    // the line between two tiles, which is why the row of one and the row of three stand four pixels to the
    // right of the row of two.
    private const int PartyCardWidth = 54, PartyCardHeight = 62;
    private const int PartyPanelInset = 7, PartyPanelHeight = 48;
    private const int PartyCardPitch = 56, PartyCardTop = 152, PartyCardPopUp = 8;
    private const int PartyRowTile = 16, PartyPanelTiles = 5, PartyCardPitchTiles = 7;
    private const int PartyNameAdvance = 6;

    // The retail overworld command window and the cash window below it, measured in a recording of the retail
    // game at the game's own resolution: the command window's frame runs x=8..111 and y=7..70, the columns of
    // three start at x=24 and x=72 and their rows are sixteen pixels apart from y=15, and the cash window's
    // frame runs x=8..71 and y=79..110. The cash window's dollars are written in the main font with their cell
    // top at y=87 and end at x=56; the cents follow them in the tiny font with a line under them.
    private const int CommandWindowLeft = 8, CommandWindowTop = 7, CommandWindowRight = 111, CommandWindowBottom = 70;
    private const int CommandColumnLeft = 24, CommandColumnRight = 72, CommandRowTop = 15, CommandRowPitch = 16;
    private const int CashWindowLeft = 8, CashWindowTop = 79, CashWindowRight = 71, CashWindowBottom = 110;
    private const int CashTextRight = 56, CashTextTop = 87;

    // The retail's shop list, measured in a recording of the retail game at the game's own resolution: the
    // list window runs x=96..247 and y=7..134, the names of the items stand at x=112 with the rows sixteen
    // pixels apart from y=15, the cursor is the retail's own small mark six pixels to the left of the name,
    // and the price of each item is written at the right of the window — the dollars in the main font with
    // their last pixel column at x=229, and the cents as smaller, raised digits at x=233 with a line under
    // them. The cash window stays where the overworld keeps it, on the left, and the party cards stay on the
    // screen along the bottom.
    private const int ShopListLeft = 96, ShopListTop = 7, ShopListRight = 247, ShopListBottom = 134;
    private const int ShopNameX = 112, ShopRowTop = 15, ShopRowPitch = 16;
    private const int ShopPriceRight = 230, ShopCentsX = 233;

    // The retail's number entry, the amount the player types into the ATM. It is **the script's own line
    // of dialogue**: the ATM's own script ($C6:2D30) writes the text "  $" at $C6:2DDB and then the
    // print of the amount at $C6:2DDE, so the amount stands where the dialogue's text stands, on the last
    // line of the dialogue window. The prefix is those two spaces and the dollar sign, and the digits
    // follow it, eight pixels apart, with the retail's own cursor — a short line — under the digit the
    // player is changing.
    private const string AmountPrefix = "  $";
    private const int AmountDigitPitch = 8, AmountDigits = 5;

    // The retail's cursor in the menus: the small arrow the retail puts to the left of the command or the item
    // the cursor is on. Measured in a recording of the retail game at the game's own resolution, it is a
    // triangle three pixels wide and six pixels tall that points to the right, and it stands six pixels to the
    // left of the text and four pixels below the top of the text's own line. The retail blinks it away
    // entirely now and then: in the frames where it is not there, nothing is drawn in its place.
    private const int FieldCursorLeft = 6, FieldCursorTop = 4;

    // The retail's dialogue window, measured from a recording of the retail game: the white band of its
    // frame runs x=98..245 and y=9..68, so the window itself is x=96..247 and y=7..70, and it is the
    // same size however many lines it holds. The text is written at x=105 with the lines sixteen pixels
    // apart from y=15, and a line the player can choose has the retail's own round mark before it at
    // x=105, with the line's text four pixels further right at x=109.
    private const int DialogueLeft = 96, DialogueTop = 7, DialogueRight = 247, DialogueBottom = 70;
    private const int DialogueTextLeft = 105, DialogueTextTop = 15, DialogueLinePitch = 16;
    private const int DialogueChoiceMark = 105, DialogueChoiceText = 109, DialogueLines = 3;

    // The retail's own list window ($19 $19), the one the gift and the shop's sell list open.
    //
    // The cartridge says what the two list windows are: the list handler ($C2:7F59) opens them in two
    // places, and the items to sell are the taller one — the window's height is `$3C` and its width `$0C`
    // (12 tiles) at `$C2:80B9` — while the party's members are the shorter one, of a height of `$2A`, at
    // `$C2:80E8`.
    //
    // The retail's own recording says where the two list windows stand. The **items to sell**: its
    // frame's white bands are at y=105 and y=212 and its sides at x=130 and x=221, and its rows of names
    // are from y=112. The **party's members**: the white bands are at y=148 and y=169 and its sides at
    // the same place, and its names are at y=155. The frame's white band is the third row of the frame,
    // so a window's own bounds are three pixels above its first band and three below its last.
    private const int ListLeft = 127, ListRight = 224;
    private const int ListItemsTop = 103, ListItemsBottom = 214;
    private const int ListPartyTop = 146, ListPartyBottom = 171;
    private const int ListTextLeft = 137, ListItemsTextTop = 112, ListPartyTextTop = 156, ListRowPitch = 16;

    // The retail battle command window ($C2:35A0 onwards), measured in a recording of the retail game at the
    // game's own resolution: the window's frame runs x=8..175 and y=7..54, its commands stand in columns at
    // x=24, x=72 and x=112 with the two rows sixteen pixels apart from y=15, and the acting character's name is
    // written into the window's top border in the cartridge's tiny font.
    //
    // The retail's grid holds four columns of two commands, read left to right and then down, and the window is
    // as wide as the columns the character has commands in: a character who leads the party has three columns,
    // and a leader who has one of their own commands in the third column pushes Auto Fight and Run Away into a
    // fourth, which no recording of the retail game shows.
    public const int BattleCommandColumns = 4;
    public const int BattleCommandSlots = BattleCommandColumns * 2;
    private const int BattleCommandLeft = 8, BattleCommandTop = 7, BattleCommandRight = 175, BattleCommandBottom = 54;
    private static readonly int[] BattleCommandColumnX = { 24, 72, 112, 152 };
    private const int BattleCommandWindowColumns = 3, BattleCommandColumnGap = 40;
    private const int BattleCommandRowY = 15, BattleCommandRowPitch = 16;
    private const int BattleCommandNameX = 24, BattleCommandNameY = 7, BattleCommandNameAdvance = 6;



    // The retail's PSI screens — the battle's own PSI menu and the PSI info screen the status sheet opens —
    // measured in a recording of the retail game at the game's own resolution: the window of the kinds of
    // power runs x=32..95 and the window of the powers of the kind that is chosen runs x=96..247, both with
    // their top border's white band at row 9 and their bottom band's at row 68. The kinds are written at x=48
    // with the retail's own arrow six pixels to the left of them at x=42, sixteen pixels apart from row 15;
    // the powers are written at x=104 with the marks of their levels in a column of their own at x=184, sixteen
    // pixels apart, and the retail's arrow in front of the mark at x=178.
    //
    // When the cursor is on a power, the retail draws the window of the kinds no deeper than the box of what
    // the power aims at and what it costs: that box runs x=8..95 and y=23..70 and stands over the kinds
    // under it, so only the kind that is chosen is left showing, its name half covered by the box.
    private const int PsiKindLeft = 32, PsiKindRight = 95;
    private const int PsiKindX = 48;
    private const int PsiKindTop = 7, PsiKindBottom = 70, PsiKindShortBottom = 25;
    private const int PsiListLeft = 96, PsiListRight = 247;
    private const int PsiListTop = 7, PsiListBottom = 70;
    private const int PsiNameX = 104, PsiMarkX = 184, PsiMarkPitch = 16;
    private const int PsiRowTop = 15, PsiRowPitch = 16, PsiRows = 3;
    private const int PsiTargetLeft = 8, PsiTargetRight = 95;
    private const int PsiTargetTop = 23, PsiTargetBottom = 70;
    private const int PsiTargetTextX = 16, PsiTargetTextTop = 31, PsiCostTextTop = 47;

    // **The retail's battle PSI menu is one window of the powers while the cursor is on a kind, and a second
    // window beside it while the cursor is on a power.** Measured in a recording of the retail game at the
    // game's own resolution: the window of the powers runs x=11..95 with its top border's white band at row 9
    // and its bottom band's at row 68 — the names of the powers of the kind that is chosen are written in it
    // at x=24 and the marks of the levels of each of them at x=72, the rows sixteen pixels apart from row 15.
    // While the cursor is on a power the retail opens a **second** window beside it, which runs x=99..244, and
    // it holds what the power aims at and what it costs ("To all enemies", "PP Cost: 5"), written at x=105.
    //
    // The port drew the two windows side by side whatever the cursor was on, and it put the *kinds* of power
    // in the left window and the *powers* in the right one — so the battle menu was two windows wide where
    // the retail's left window holds the powers, and the retail's right window holds the target and the cost
    // where the port's held a list.
    private const int PsiBattleListLeft = 11, PsiBattleListRight = 95;
    private const int PsiBattleListTop = 7, PsiBattleListBottom = 70;
    private const int PsiBattleNameX = 24, PsiBattleMarkX = 72;
    private const int PsiBattleTargetLeft = 99, PsiBattleTargetRight = 244;
    private const int PsiBattleTargetTop = 7, PsiBattleTargetBottom = 70;
    private const int PsiBattleTargetTextX = 105, PsiBattleTargetTextTop = 19, PsiBattleCostTextTop = 35;

    // The PSI info screen, the one the status sheet's own line opens: the whole screen stands in a window of
    // its own, x=8..247 and y=7..150, the window of the kinds is a row deeper for the kind "Other", and the
    // cartridge's own description of the power the cursor is on stands in a window below them, its text
    // written at x=16 with its lines sixteen pixels apart from row 79.
    private const int PsiInfoMainLeft = 8, PsiInfoMainRight = 247;
    private const int PsiInfoMainTop = 7, PsiInfoMainBottom = 150;
    private const int PsiInfoKindBottom = 86;
    private const int PsiInfoDescriptionTop = 71;
    private const int PsiInfoTextLeft = 16, PsiInfoTextRight = 243, PsiInfoTextTop = 79, PsiInfoTextRows = 4;

    // The retail status names ($C4:5B70 onwards), one sixteen-byte slot each: Unconscious, Diamondized,
    // Paralyzed, Nauseous, Poisoned, Sunstroke, Sniffling, Mashroomized, Possessed, Homesick. The retail code
    // picks the slot the condition's number names ($C1:9822).
    private const int StatusNameTable = 0xC45B70, StatusNameStride = 16, StatusNameCount = 10;

    // The retail status sheet's last line, read from $C4:5B4D: "@Press the -A- Button for PSI info." The
    // first byte is 0x70, the cartridge's encoding of the '@' glyph, and the cartridge's font draws that glyph as
    // the small bullet the line starts with.
    private const int PsiInfoPromptText = 0xC45B4D, PsiInfoPromptLength = 35;


    // The overworld PSI menu: the character's own powers that can be used outside a battle, four to a page.
    // The cartridge says the field's own PSI screen and the battle's are the same screen: the retail writes
    // the marks of the levels of the powers in the same column in both of them — the field's own PSI page
    // sets the column at tile $17 and $18 ($C4:D9BB) and the battle's own sets the same two tiles
    // ($C0:B6DB) — and both write the names and the marks with the same routine ($C0:9321). So the field
    // screen stands in the same windows as the battle one (see the constants above) and the powers are
    // four to a page.
    private const int FieldPsiListRows = 4;

    // The cursor stands right in front of the mark of the level: the guide's pictures show the cursor's ink
    // seven pixels to the left of the mark's.
    private const int MarkCursorGap = 7;

    // The retail status sheet is a script the cartridge holds at $EF:A3BA: each label, followed by the control
    // codes that place the value that belongs to it. The label is the run of characters that ends where those
    // control codes begin, so each label is read from the byte it starts at, for as long as it is text.
    private const int LevelLabelText = 0xEFA3BA, LevelLabelLength = 6;
    private const int HitPointsLabelText = 0xEFA3C4, HitPointsLabelLength = 11;
    private const int PsychicPointsLabelText = 0xEFA3D3, PsychicPointsLabelLength = 15;
    private const int ExperiencePointsLabelText = 0xEFA3E6, ExperiencePointsLabelLength = 18;
    private const int NextLevelLabelText = 0xEFA3FC, NextLevelLabelLength = 20;
    private const int OffenseLabelText = 0xEFA414, OffenseLabelLength = 8;
    private const int DefenseLabelText = 0xEFA420, DefenseLabelLength = 8;
    private const int SpeedLabelText = 0xEFA42C, SpeedLabelLength = 6;
    private const int GutsLabelText = 0xEFA436, GutsLabelLength = 5;
    private const int VitalityLabelText = 0xEFA43F, VitalityLabelLength = 9;
    private const int IqLabelText = 0xEFA44C, IqLabelLength = 3;
    private const int LuckLabelText = 0xEFA453, LuckLabelLength = 5;

    private readonly EarthBoundGame _game;
    private readonly GameFont _font;
    private readonly GameFont _battleFont;
    private readonly GameFont _tinyFont;
    private readonly GameFont _introFont;
    private readonly byte[] _tiles = new byte[MaxTiles * 32];
    private readonly byte[] _tilemap = new byte[32 * 32 * 2];
    private readonly int[] _cellTile = new int[32 * 32];
    private readonly byte[] _cellPalette = new byte[32 * 32];

    public TextWindow(EarthBoundGame game)
    {
        _game = game;
        _font = new GameFont(game.Rom, GameFont.Main);
        _battleFont = new GameFont(game.Rom, GameFont.Battle);
        _tinyFont = new GameFont(game.Rom, GameFont.Tiny);
        _introFont = new GameFont(game.Rom, GameFont.Intro);
    }

    /// <summary>One of the retail strings the cartridge holds at <paramref name="address"/>, read as ASCII + $30.</summary>
    private string RetailText(int address, int length)
    {
        var characters = new char[length];
        var bytes = _game.Read(address);
        for (int i = 0; i < length; i++) characters[i] = (char)(bytes[i] - 0x30);
        return new string(characters);
    }

    /// <summary>
    /// Loads the window flavour's text palette (sub-palette 0) into CGRAM (flavors 0–4). The window's
    /// frame has a palette of its own; see <see cref="ApplyWindowFramePalette"/>.
    /// </summary>
    public void ApplyFlavorPalette(int flavor)
    {
        int clamped = Math.Clamp(flavor, 0, 4);
        var bytes = _game.Read(FileSelect.WindowPalettes + clamped * 64);
        var palette = _game.Display.Palette;
        palette.Write(0x00, bytes[..32]);
        ApplyWindowFramePalette();
    }

    /// <summary>
    /// Loads the opening's caption palette ($CB:CE14) into sub-palette 0.
    ///
    /// The retail's opening captions are not drawn with the window flavour's colours: their ink is a
    /// neutral grey at level 20 (which the console shows as 165), and the palette the cartridge holds
    /// beside the naming screen's checkerboard is the one it writes for them -- a black at colour 0, the
    /// grey at colour 1, and six darker shades of it.
    /// </summary>
    public void ApplyCaptionPalette()
    {
        var palette = _game.Display.Palette;
        palette.Write(0x00, _game.Read(CaptionPalette)[..32]);
        _game.Display.PaletteUpload = Display.UploadAll;
    }

    /// <summary>
    /// Loads the window's own frame colours into sub-palette 1.
    ///
    /// The retail's windows are not drawn with the file-select window flavour's colours: the frame of a
    /// window is a fixed set of greys, and it is the same whatever window flavour the player has
    /// chosen. Measured in a recording of the retail game at the game's own resolution, the frame's
    /// bands are a dark grey (5), a mid grey (18), the white band (30), a mid grey (18) and a
    /// near-black line (3), with the black of the window's interior beyond it.
    ///
    /// The cartridge holds no table of these colours; the retail builds them as it draws a window, so
    /// the port writes them itself.
    /// </summary>
    public void ApplyWindowFramePalette()
    {
        var palette = _game.Display.Palette;
        var bytes = new byte[32];
        for (int i = 0; i < 16; i++)
        {
            int level = i switch
            {
                1 => 30,          // the white band
                2 => 18,          // the mid grey
                3 => 5,           // the dark grey
                4 => 3,           // the near-black line
                _ => 0,
            };
            // A colour is a BGR555 word: the blue in the low five bits, the green in the next five and
            // the red in the top five, so a grey is the same level in all three.
            ushort colour = (ushort)(level | (level << 5) | (level << 10));
            bytes[i * 2] = (byte)(colour & 0xFF);
            bytes[i * 2 + 1] = (byte)(colour >> 8);
        }
        palette.Write(0x20, bytes);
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
        int tile = FirstOwnTile;
        int totalHeight = lines.Length * 18;
        int startY = (224 - totalHeight) / 2;
        for (int i = 0; i < lines.Length; i++)
        {
            int width = MeasureWith(_introFont, lines[i]);
            int x = Math.Max(8, (256 - width) / 2);
            int y = startY + i * 18;
            foreach (char c in lines[i])
            {
                if (c < ' ' || c > '\u007F') continue;
                int maxCol = Math.Min(16, _introFont.Width(c) + 1);
                for (int row = 0; row < 8; row++)
                    for (int col = 0; col < maxCol; col++)
                    {
                        int colour = _introFont.Colour2Bit(c, col, col >= 8 ? 8 + col - 8 : col);
                        if (colour != 0) SetPixel(x + col, y + row, colour, 0, ref tile);
                    }
                x += _introFont.Advance(c);
            }
        }
        Upload();
    }

    /// <summary>
    /// Draws a caption in the retail's intro font at the place the retail puts it: the ink's first column
    /// at <paramref name="x"/> and its first row at <paramref name="y"/>.
    ///
    /// The ink is drawn with the font's own colours, and the font is a **dither**: the retail's intro
    /// font ($E1:22FA) is two bits a pixel, and its strokes are colour 3 with the gaps inside them
    /// colour 2. The caption's palette ($CB:CE14) holds a black at colour 0, the grey at colour 1 and six
    /// darker shades of it, and the two the font uses are among them.
    /// </summary>
    public void DrawIntroCaption(string text, int x, int y)
    {
        BeginBuild();
        int tile = FirstOwnTile;
        foreach (char c in text)
        {
            if (c < ' ' || c > '\u007F') continue;
            int maxCol = Math.Min(16, _introFont.Width(c) + 1);
            for (int row = 0; row < 8; row++)
                for (int col = 0; col < maxCol; col++)
                {
                    int colour = _introFont.Colour2Bit(c, col, row);
                    if (colour != 0) SetPixel(x + col, y + row, colour, 0, ref tile);
                }
            x += _introFont.Advance(c);
        }
        Upload();
    }

    /// <summary>Draws a centred caption on BG1 without a window frame.</summary>
    public void DrawCaption(params string[] lines)
    {
        BeginBuild();
        int tile = FirstOwnTile;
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

    /// <summary>
    /// Draws the retail's own list window: the list the "$19 $19" opcode opens, the one the gift and
    /// the shop's sell list use.
    ///
    /// The retail has **two** list windows and the cartridge says how big they are. The list handler
    /// ($C2:7F59) opens them in two places:
    ///
    ///   * the **items to sell** (the list's kind is not zero) at `$C2:80B9`: the window's height is
    ///     `$3C` (60) and its width `$0C` (12 tiles);
    ///   * the **party's members** (the list's kind is zero) at `$C2:80E8`: the window's height is
    ///     `$2A` (42).
    ///
    /// The retail's own recording says where the items-to-sell window stands: its frame's sides are at
    /// x=130 and x=221 and its white bands at y=105 and y=212, and its rows of names are sixteen pixels
    /// apart from y=112.
    ///
    /// The frame is the retail's own window frame, the same one the dialogue window has, and the list's
    /// rows are written inside it.
    /// </summary>
    /// <param name="lines">The rows the list shows.</param>
    /// <param name="cursorLine">The row the cursor is on, or -1 for no cursor.</param>
    /// <param name="partyList">True for the party's members, false for the items to sell.</param>
    public void DrawListWindow(string[] lines, int cursorLine, bool partyList)
    {
        // The retail's list window stands **over** the dialogue window: the recording of the shop's sell
        // list shows the shopkeeper's line in the dialogue window and the list of the items to sell in a
        // window of its own below it, so the list is drawn over what is already there and the dialogue
        // is left alone.
        int tile = FirstOwnTile;

        // The two list windows: the items to sell are the taller one, lower on the screen, and the
        // party's members the shorter one above it.
        int top = partyList ? ListPartyTop : ListItemsTop;
        int bottom = partyList ? ListPartyBottom : ListItemsBottom;
        int textTop = partyList ? ListPartyTextTop : ListItemsTextTop;

        DrawFrame(ListLeft, top, ListRight, bottom, ref tile);

        // The rows: the first one is a line below the frame's inner edge, and the rows are sixteen
        // pixels apart.
        for (int i = 0; i < lines.Length; i++)
            DrawString(lines[i], ListTextLeft, textTop + i * ListRowPitch, palette: 0, ref tile);

        // The cursor is the retail's own mark: a small right-pointing triangle to the left of the row.
        if (cursorLine >= 0 && cursorLine < lines.Length)
        {
            int cy = textTop + cursorLine * ListRowPitch + 3;
            for (int row = 0; row < 8; row++)
            {
                int white = Math.Min(row, 7 - row);
                for (int col = 0; col < white; col++) SetPixel(ListTextLeft - 7 + col, cy + row, TextWhite, palette: 0, ref tile);
                SetPixel(ListTextLeft - 7 + white, cy + row, CursorEdge, palette: 0, ref tile);
            }
        }

        Upload();
    }

    /// <summary>Draws a dialogue window at the top of the screen with EarthBound's rounded frame and text.</summary>
    public void DrawDialogue(string[] lines, int cursorLine = -1, bool showPrompt = false)
    {
        BeginBuild();
        int tile = FirstOwnTile;

        DrawFrame(DialogueLeft, DialogueTop, DialogueRight, DialogueBottom, ref tile);

        // The retail's window holds three lines and shows the last of them, so a longer message scrolls.
        int first = Math.Max(0, lines.Length - DialogueLines);
        bool choices = cursorLine >= 0;
        for (int i = first; i < lines.Length; i++)
        {
            int row = i - first;
            int y = DialogueTextTop + row * DialogueLinePitch;
            if (choices)
            {
                // The round mark the retail puts before a line the player can choose.
                for (int dy = 1; dy <= 4; dy++)
                    for (int dx = dy <= 2 ? 2 - dy : dy - 3; dx <= (dy <= 2 ? 1 + dy : 4 - dy); dx++)
                        SetPixel(DialogueChoiceMark + dx, y + dy + 3, TextWhite, palette: 0, ref tile);
                DrawString(lines[i], DialogueChoiceText, y, palette: 0, ref tile);
            }
            else
            {
                DrawString(lines[i], DialogueTextLeft, y, palette: 0, ref tile);
            }
        }

        if (cursorLine >= 0 && cursorLine < 4)
        {
            int cx = DialogueTextLeft - 8;
            int cy = DialogueTextTop + (cursorLine - first) * DialogueLinePitch + 3;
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
            int px = DialogueRight - 14;
            int py = DialogueBottom - 10;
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
        int tile = FirstOwnTile;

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
    /// Draws EarthBound's retail battle command window: the grid of commands in the top left with the acting
    /// character's name written into its top border, plus the bottom party HP/PP rolling cards, leaving the enemy and
    /// the wavy battle background unobstructed.
    /// </summary>
    public void DrawBattleCommandMenu(
        string actorName,
        IReadOnlyList<string> commands,
        int cursorIndex,
        bool cursorArrow,
        IReadOnlyList<State.CharacterState> party,
        int activeIndex)
    {
        BeginBuild();
        int tile = FirstOwnTile;

        // The window is as wide as the columns the character has commands in.
        int columns = 0;
        for (int i = 0; i < commands.Count && i < BattleCommandSlots; i++)
            if (commands[i].Length > 0) columns = Math.Max(columns, i % BattleCommandColumns + 1);
        if (columns < BattleCommandWindowColumns) columns = BattleCommandWindowColumns;
        int right = BattleCommandRight + (columns - BattleCommandWindowColumns) * BattleCommandColumnGap;

        DrawFrame(BattleCommandLeft, BattleCommandTop, right, BattleCommandBottom, ref tile);

        // The character's name is written into the window's top border, which is left open for it: the border's
        // three bands are cleared around the name, which is written in the cartridge's tiny font.
        int nameWidth = actorName.Length * BattleCommandNameAdvance;
        FillFrameRect(BattleCommandNameX - 2, BattleCommandTop + 1, nameWidth + 4, 3, ref tile);
        DrawTinyString(actorName, BattleCommandNameX, BattleCommandNameY, ref tile, BattleCommandNameAdvance);

        for (int i = 0; i < commands.Count && i < BattleCommandSlots; i++)
        {
            if (commands[i].Length == 0) continue;
            int column = i % BattleCommandColumns;
            int row = i / BattleCommandColumns;
            int x = BattleCommandColumnX[column];
            int y = BattleCommandRowY + row * BattleCommandRowPitch;
            if (i == cursorIndex) DrawBattleCommandCursor(x, y, cursorArrow, ref tile);
            DrawString(commands[i], x, y, palette: 0, ref tile);
        }

        DrawPartyCards(party, activeIndex, ref tile);
        Upload();
    }

    /// <summary>
    /// The cursor of the retail's battle PSI menu: the mark that points at the kind or at the power. It stands six
    /// pixels to the left of the line it points at and four pixels below the top of that line, and the retail blinks
    /// it away entirely, so nothing at all is drawn in the frames where it is off.
    /// </summary>
    private void DrawBattlePsiCursor(int x, int y, bool arrow, ref int tile)
    {
        if (!arrow) return;
        DrawMenuCursor(x - 6, y + 4, ref tile);
    }

    /// <summary>
    /// Draws the retail's battle command cursor: the same mark the other menus use, standing to the left of the
    /// command the cursor is on.
    /// </summary>
    private void DrawBattleCommandCursor(int x, int y, bool arrow, ref int tile)
    {
        if (!arrow) return;
        DrawMenuCursor(x - 6, y + 4, ref tile);
    }

    /// <summary>
    /// Draws EarthBound's retail overworld command overlay on BG1: the 2-column × 3-row command box in the
    /// top-left (Talk to / PSI / Check | Goods / Equip / Status), the cash window under it, and the party
    /// HP/PP cards along the bottom.
    /// </summary>
    public void DrawOverworldCommandMenu(
        string[] commands,
        int cursorIndex,
        int money,
        IReadOnlyList<State.CharacterState> party)
    {
        BeginBuild();
        int tile = FirstOwnTile;

        DrawCommandWindows(commands, cursorIndex, money, ref tile);

        DrawPartyCards(party, activeIndex: -1, ref tile);
        Upload();
    }

    /// <summary>
    /// Draws the overworld command window and the cash window under it. The retail keeps both on the screen
    /// when it opens the PSI menu over them, so the PSI menu draws them as well.
    /// </summary>
    private void DrawCommandWindows(string[] commands, int cursorIndex, int money, ref int tile)
    {
        // Top-left 2-column × 3-row command box.
        DrawFrame(CommandWindowLeft, CommandWindowTop, CommandWindowRight, CommandWindowBottom, ref tile);
        for (int i = 0; i < commands.Length && i < 6; i++)
        {
            if (commands[i].Length == 0) continue;
            int col = i / 3;
            int row = i % 3;
            int x = col == 0 ? CommandColumnLeft : CommandColumnRight;
            int y = CommandRowTop + row * CommandRowPitch;
            if (i == cursorIndex) DrawMenuCursor(x - FieldCursorLeft, y + FieldCursorTop, ref tile);
            DrawString(commands[i], x, y, palette: 0, ref tile);
        }

        // The cash window sits under the command box, on the left.
        DrawCashWindow(money, ref tile);
    }

    /// <summary>
    /// Draws the retail's cash window: the box on the left that holds the money. The retail keeps the
    /// window on the screen while other windows are open over it — the recording of the retail game shows
    /// the cash box beside the member's item list — so every window the overworld opens draws it.
    /// </summary>
    private void DrawCashWindow(int money, ref int tile)
    {
        DrawFrame(CashWindowLeft, CashWindowTop, CashWindowRight, CashWindowBottom, ref tile);
        // The retail's cash window shows the dollars in the main font and the cents as smaller, raised
        // digits beside them, the way it divides the money at $C3:EC40.
        string dollars = "$" + (money / 100).ToString();
        DrawString(dollars, CashTextRight - Measure(dollars), CashTextTop, palette: 0, ref tile);
        DrawTinyString(Cents(money), CashTextRight + 1, CashTextTop + 1, ref tile);
        for (int x = CashTextRight + 2; x <= CashTextRight + 8; x++) SetPixel(x, CashTextTop + 10, TextWhite, palette: 0, ref tile);
    }

    /// <summary>
    /// The cents of a sum of money, as the two digits the retail's cash window writes with its tiny font.
    /// The money is in cents, the way the cartridge holds it.
    /// </summary>
    private static string Cents(int money) => State.GameState.MoneyText(money).Split('.')[1];

    /// <summary>
    /// Draws the retail party cards: a pink panel inside a black, cream and white frame, the character's name
    /// in white at the top in the battle font, the HP and PP labels beside their numbers in the main font, and
    /// each number in three cream boxes with a dark digit, the value right aligned and the boxes it does not
    /// reach left blank.
    /// </summary>
    private void DrawPartyCards(
        IReadOnlyList<State.CharacterState> party,
        int activeIndex,
        ref int tile)
    {
        int count = Math.Clamp(party.Count, 1, 4);
        // The row is centred on the screen, in the tiles the retail lays it out in: the panels are five tiles
        // wide and the cards seven tiles apart, so a row of n cards is 5n + (n - 1) * 2 tiles wide.
        int rowTiles = count * PartyPanelTiles + (count - 1) * (PartyCardPitchTiles - PartyPanelTiles);
        int firstPanel = 8 * (PartyRowTile - rowTiles / 2);
        for (int i = 0; i < count; i++)
        {
            var ch = party[i];
            int left = firstPanel - PartyPanelInset + i * PartyCardPitch;
            int top = i == activeIndex ? PartyCardTop - PartyCardPopUp : PartyCardTop; // the active character's card pops up
            DrawPartyCard(left, top, ref tile);

            string header = ch.Hp == 0 ? $"{ch.Name}*"
                : ch.Status == State.StatusAilment.None ? ch.Name : AilmentName(ch.Status);
            int panelTop = top + PartyPanelInset;
            int panelLeft = left + PartyPanelInset;
            // The retail writes the name in the battle font — the six-pixel letters the battle screens use —
            // six pixels apart, with the name's cell at the top left of the pink panel, and it writes the
            // HP and PP labels in the main font, each on the line of the numbers beside it.
            DrawStringWith(_battleFont, header, panelLeft + 2, panelTop, palette: 0, ref tile, PartyWhite, advance: PartyNameAdvance);
            DrawStringWith(_font, "HP", panelLeft + 2, panelTop + 16, palette: 0, ref tile, PartyWhite);
            DrawStringWith(_font, "PP", panelLeft + 2, panelTop + 32, palette: 0, ref tile, PartyWhite);
            DrawPartyNumber((int)ch.Hp, panelLeft + 17, panelTop + 17, ref tile);
            DrawPartyNumber((int)ch.Pp, panelLeft + 17, panelTop + 33, ref tile);
        }
    }

    /// <summary>The retail name of a condition, read from the cartridge's status names at $C4:5B70 onwards.</summary>
    private string AilmentName(State.StatusAilment status)
    {
        int id = (int)status;
        if (id <= 0 || id > StatusNameCount) return "";
        var bytes = _game.Read(StatusNameTable + (id - 1) * StatusNameStride);
        var characters = new char[StatusNameStride];
        int length = 0;
        for (int i = 0; i < StatusNameStride; i++)
        {
            byte b = bytes[i];
            if (b == 0) break;
            characters[length++] = (char)(b - 0x30);
        }
        return new string(characters, 0, length);
    }

    /// <summary>Draws one party card's frame, its pink panel and the dark corner the numbers sit in.</summary>
    private void DrawPartyCard(int left, int top, ref int tile)
    {
        int right = left + PartyCardWidth - 1;
        int bottom = top + PartyCardHeight - 1;
        int innerLeft = left + PartyPanelInset, innerRight = right - PartyPanelInset;
        int innerTop = top + PartyPanelInset, innerBottom = innerTop + PartyPanelHeight - 1;

        // The panel: every pixel the pink interior touches is filled with the shared pink tile.
        for (int y = innerTop; y <= innerBottom; y++)
            for (int x = innerLeft; x <= innerRight; x++)
                SetPixel(x, y, PartyPanel, palette: 0, ref tile);

        // The panel's lower right corner is dark: the HP and PP numbers sit in it.
        for (int y = innerTop + 16; y <= innerBottom; y++)
            for (int x = innerLeft + 16; x <= innerRight; x++)
                SetPixel(x, y, PartyInk, palette: 0, ref tile);

        // The frame: a black outline, two cream bands, two white bands, two more cream bands and a black
        // line against the pink panel.
        for (int y = top; y <= bottom; y++)
            for (int x = left; x <= right; x++)
            {
                int colour = PartyFrameColour(x, y, left, top, right, bottom);
                if (colour != 0) SetPixel(x, y, colour, palette: 0, ref tile);
            }
    }

    /// <summary>
    /// Draws one of the card's numbers: three cream boxes, the value right aligned in them and the boxes the
    /// value does not reach left blank.
    /// </summary>
    private void DrawPartyNumber(int value, int left, int boxTop, ref int tile)
    {
        string digits = Math.Clamp(value, 0, 999).ToString();
        for (int i = 0; i < 3; i++)
        {
            int boxLeft = left + i * 8;
            FillRect(boxLeft, boxTop, 7, 12, PartyCream, ref tile);
            int index = digits.Length - 3 + i;
            if (index >= 0 && index < digits.Length)
                DrawDigit(digits[index], boxLeft, boxTop, ref tile);
        }
    }

    /// <summary>
    /// Draws a digit into one of the card's boxes. The font's glyphs sit in rows three to ten of their cell, so
    /// the digit is copied into the box's own eight rows.
    /// </summary>
    private void DrawDigit(char digit, int x, int y, ref int tile)
    {
        for (int row = 0; row < 8; row++)
            for (int col = 0; col < 6; col++)
                if (_font.Ink(digit, col, row + 3))
                    SetPixel(x + col, y + 2 + row, PartyInk, palette: 0, ref tile);
    }

    /// <summary>
    /// Draws EarthBound's retail shop list: the window of the shop's own stock with the price of each item,
    /// the cash window on the left and the party cards along the bottom.
    /// </summary>
    public void DrawShopList(
        string[] itemNames,
        int[] prices,
        int cursorLine,
        int cash,
        IReadOnlyList<State.CharacterState> party)
    {
        BeginBuild();
        int tile = FirstOwnTile;

        DrawFrame(ShopListLeft, ShopListTop, ShopListRight, ShopListBottom, ref tile);
        for (int i = 0; i < itemNames.Length; i++)
        {
            int y = ShopRowTop + i * ShopRowPitch;
            if (i == cursorLine) DrawMenuCursor(ShopNameX - FieldCursorLeft, y + FieldCursorTop, ref tile);
            DrawString(itemNames[i], ShopNameX, y, palette: 0, ref tile);
            // The item's own price, the way the cartridge holds it: the price is in dollars, and the retail's
            // shop list writes it as the dollars with the cents as smaller, raised digits.
            string dollars = "$" + prices[i].ToString();
            DrawRightString(dollars, ShopPriceRight, y, palette: 0, ref tile);
            DrawTinyString("00", ShopCentsX, y + 1, ref tile);
            for (int x = ShopCentsX; x <= ShopCentsX + 6; x++) SetPixel(x, y + 10, TextWhite, palette: 0, ref tile);
        }

        DrawCashWindow(cash, ref tile);
        DrawPartyCards(party, activeIndex: -1, ref tile);
        Upload();
    }


    /// <summary>
    /// Draws the retail's number entry, the amount the player types into the ATM.
    ///
    /// The amount is **the script's own line of dialogue**. The ATM's own script ($C6:2D30) writes it:
    /// at `$C6:2DDB` the text "  $" and then `$C6:2DDE` the print of the amount
    /// (`$1C $0A $00`), and the line ends with the text block's own end and a wait for the button. So the
    /// amount stands where the dialogue's text stands, on the last line of the dialogue window, with the
    /// dollar sign two characters before the digits and the digits the amount in dollars.
    ///
    /// The digits are drawn one at a time, so the one the player is changing can have the retail's own
    /// cursor under it: a short line under that digit.
    /// </summary>
    public void DrawNumberEntry(string[] lines, int[] digits, int cursor)
    {
        BeginBuild();
        int tile = FirstOwnTile;

        DrawFrame(DialogueLeft, DialogueTop, DialogueRight, DialogueBottom, ref tile);

        // The window holds three lines: the script's own last two, and the amount the player is entering.
        int keep = Math.Min(lines.Length, DialogueLines - 1);
        for (int i = 0; i < keep; i++)
            DrawString(lines[lines.Length - keep + i], DialogueTextLeft, DialogueTextTop + i * DialogueLinePitch, palette: 0, ref tile);

        // The amount's line: the script's own text, "  $" and then the amount.
        int y = DialogueTextTop + keep * DialogueLinePitch;
        int x = DialogueTextLeft;
        foreach (char c in AmountPrefix)
        {
            DrawString(c.ToString(), x, y, palette: 0, ref tile);
            x += MeasureWith(_font, c.ToString());
        }
        for (int i = 0; i < AmountDigits && i < digits.Length; i++)
        {
            int digitX = x + i * AmountDigitPitch;
            DrawString(digits[i].ToString(), digitX, y, palette: 0, ref tile);
            // The cursor is the retail's own line under the digit being edited.
            if (i == cursor)
                for (int dx = 0; dx < 7; dx++)
                    for (int dy = 0; dy < 2; dy++)
                        SetPixel(digitX - 1 + dx, y + 12 + dy, TextWhite, palette: 0, ref tile);
        }

        Upload();
    }


    public void DrawStatusSheet(
        State.CharacterState ch,
        int effectiveOffense,
        int effectiveDefense,
        int nextLevelExp,
        IReadOnlyList<State.CharacterState> party,
        int? effectiveSpeed = null,
        int? effectiveGuts = null,
        int? effectiveLuck = null)
    {
        BeginBuild();
        int tile = FirstOwnTile;

        DrawFrame(0, 0, 255, 115, ref tile);

        // The name, the level and the ailment, down the top left.
        DrawString($"{ch.Name}", 22, 4, palette: 0, ref tile);
        DrawString($"{RetailText(LevelLabelText, LevelLabelLength)} {ch.Level}", 22, 16, palette: 0, ref tile);
        if (ch.Status != State.StatusAilment.None)
            DrawString(AilmentName(ch.Status), 22, 28, palette: 0, ref tile);

        // The left column: the labels right aligned, the numbers right aligned after them.
        DrawRightString(RetailText(HitPointsLabelText, HitPointsLabelLength), 104, 52, palette: 0, ref tile);
        DrawRightString($"{ch.Hp} / {ch.MaxHp}", 157, 52, palette: 0, ref tile);
        DrawRightString(RetailText(PsychicPointsLabelText, PsychicPointsLabelLength), 104, 64, palette: 0, ref tile);
        DrawRightString($"{ch.Pp} / {ch.MaxPp}", 157, 64, palette: 0, ref tile);
        DrawRightString(RetailText(ExperiencePointsLabelText, ExperiencePointsLabelLength), 104, 76, palette: 0, ref tile);
        DrawRightString($"{ch.Experience}", 157, 76, palette: 0, ref tile);
        DrawString($"{nextLevelExp} {RetailText(NextLevelLabelText, NextLevelLabelLength)}", 42, 88, palette: 0, ref tile);

        // The statistics, in one column down the right, the labels right aligned and the numbers after them.
        // Nintendo's picture of the screen puts the statistics on the name's row and down from there: Offense on
        // the name's row, Defense on the level's, Speed on the ailment's, Guts on the blank row below them, and
        // Vitality, IQ and Luck on the hit points, psychic points and experience points rows.
        DrawRightString(RetailText(OffenseLabelText, OffenseLabelLength), 212, 4, palette: 0, ref tile);
        DrawRightString($"{effectiveOffense}", 237, 4, palette: 0, ref tile);
        DrawRightString(RetailText(DefenseLabelText, DefenseLabelLength), 212, 16, palette: 0, ref tile);
        DrawRightString($"{effectiveDefense}", 237, 16, palette: 0, ref tile);
        DrawRightString(RetailText(SpeedLabelText, SpeedLabelLength), 212, 28, palette: 0, ref tile);
        DrawRightString($"{effectiveSpeed ?? ch.Speed}", 237, 28, palette: 0, ref tile);
        DrawRightString(RetailText(GutsLabelText, GutsLabelLength), 212, 40, palette: 0, ref tile);
        DrawRightString($"{effectiveGuts ?? ch.Guts}", 237, 40, palette: 0, ref tile);
        DrawRightString(RetailText(VitalityLabelText, VitalityLabelLength), 212, 52, palette: 0, ref tile);
        DrawRightString($"{ch.Vitality}", 237, 52, palette: 0, ref tile);
        DrawRightString(RetailText(IqLabelText, IqLabelLength), 212, 64, palette: 0, ref tile);
        DrawRightString($"{ch.Iq}", 237, 64, palette: 0, ref tile);
        DrawRightString(RetailText(LuckLabelText, LuckLabelLength), 212, 76, palette: 0, ref tile);
        DrawRightString($"{effectiveLuck ?? ch.Luck}", 237, 76, palette: 0, ref tile);

        DrawString(RetailText(PsiInfoPromptText, PsiInfoPromptLength), 50, 100, palette: 0, ref tile);

        // The party cards stay on the screen under the sheet: the guide's picture of the retail Status screen shows
        // them there, over the map, while the sheet is open.
        DrawPartyCards(party, activeIndex: -1, ref tile);

        Upload();
    }

    /// <summary>
    /// The retail's own labels for the status sheet, read from the cartridge's status template: each label is
    /// the run of text that ends where the control codes that place its value begin.
    /// </summary>
    public string[] StatusSheetLabels()
    {
        return new[]
        {
            RetailText(LevelLabelText, LevelLabelLength),
            RetailText(HitPointsLabelText, HitPointsLabelLength),
            RetailText(PsychicPointsLabelText, PsychicPointsLabelLength),
            RetailText(ExperiencePointsLabelText, ExperiencePointsLabelLength),
            RetailText(NextLevelLabelText, NextLevelLabelLength),
            RetailText(OffenseLabelText, OffenseLabelLength),
            RetailText(DefenseLabelText, DefenseLabelLength),
            RetailText(SpeedLabelText, SpeedLabelLength),
            RetailText(GutsLabelText, GutsLabelLength),
            RetailText(VitalityLabelText, VitalityLabelLength),
            RetailText(IqLabelText, IqLabelLength),
            RetailText(LuckLabelText, LuckLabelLength),
        };
    }

    /// <summary>
    /// Draws the retail's PSI info screen, the one the status sheet's own line opens: the whole screen stands
    /// in a window of its own, the window of the kinds of power stands in the top left of it with the window of
    /// the powers of the kind that is chosen beside it, the box of what the chosen power aims at and what it
    /// costs stands over the lower part of the window of the kinds when the cursor is on a power, and the
    /// cartridge's own description of the power stands in a window below them.
    /// </summary>
    public void DrawPsiInfoSheet(
        IReadOnlyList<string> kindNames,
        int kindCursor,
        IReadOnlyList<Battle.PsiPower> powers,
        int cursorIndex,
        bool cursorArrow,
        string targetText,
        string ppCostLabel,
        int ppCost,
        IReadOnlyList<string> description,
        IReadOnlyList<State.CharacterState> party)
    {
        BeginBuild();
        int tile = FirstOwnTile;

        // The window the whole screen stands in.
        DrawFrame(PsiInfoMainLeft, PsiInfoMainTop, PsiInfoMainRight, PsiInfoMainBottom, ref tile);

        DrawPsiWindows(kindNames, kindCursor, powers, cursorIndex, cursorArrow, targetText, ppCostLabel, ppCost,
            PsiInfoKindBottom, ref tile);

        // The cartridge's own description of the power stands in a window below the two, but only once the
        // cursor is on a power: the retail leaves the lower part of the screen empty while the cursor is on
        // the kinds.
        if (kindCursor < 0)
        {
            DrawFrame(PsiInfoMainLeft, PsiInfoDescriptionTop, PsiInfoMainRight, PsiInfoMainBottom, ref tile);
            int line = 0;
            foreach (string paragraph in description)
            {
                // The retail's own text hangs the lines that follow a line beginning with the bullet under the
                // text that follows the bullet, so the words of the line stand where the bullet stands.
                int indent = paragraph.StartsWith("@") ? Measure("@") : 0;
                bool first = true;
                foreach (string wrapped in Wrap(paragraph, PsiInfoTextRight - PsiInfoTextLeft, indent))
                {
                    if (line >= PsiInfoTextRows) break;
                    DrawString(wrapped, PsiInfoTextLeft + (first ? 0 : indent),
                        PsiInfoTextTop + line * PsiRowPitch, palette: 0, ref tile);
                    first = false;
                    line++;
                }
                if (line >= PsiInfoTextRows) break;
            }
        }

        DrawPartyCards(party, activeIndex: -1, ref tile);
        Upload();
    }

    /// <summary>
    /// Draws the retail's overworld PSI menu: the command window and the cash window stay on the screen, and
    /// the character's own powers that can be used outside a battle stand in the retail's own windows — the
    /// window of the kinds of power on the left and the window of the powers on the right — with the box of
    /// what the power the cursor is on aims at and what it costs over the lower part of the window of the kinds.
    ///
    /// The cartridge says that the field's own PSI screen and the battle's are the same screen: the retail
    /// writes the marks of the levels of the powers in the same column in both of them — the field's own PSI
    /// page sets the column at tile $17 and $18 ($C4:D9BB) and the battle's own sets the same two tiles
    /// ($C0:B6DB) — and both write the names and the marks with the same routine ($C0:9321). So the field
    /// screen stands in the same windows as the battle one: the window of the kinds runs x=32..95 and the
    /// window of the powers runs x=96..247, the names are at x=104 and the marks in the column at x=184,
    /// the rows are sixteen pixels apart from y=15, and the box of what the power aims at and what it costs
    /// runs x=8..95 and y=23..70.
    /// </summary>
    public void DrawFieldPsiMenu(
        string memberName,
        IReadOnlyList<string> psiNames,
        int cursorIndex,
        string targetText,
        string ppCostLabel,
        int ppCost,
        string[] commands,
        int money,
        IReadOnlyList<State.CharacterState> party)
    {
        BeginBuild();
        int tile = FirstOwnTile;

        // The retail keeps the command window and the cash window on the screen under the PSI menu it opens
        // from the command window, so both are drawn here as well.
        DrawCommandWindows(commands, cursorIndex: -1, money, ref tile);

        // The window of the powers that can be used outside a battle, on the right.
        DrawFrame(PsiListLeft, PsiListTop, PsiListRight, PsiListBottom, ref tile);

        // The character's name is written into the window's top border, the way the retail writes it.
        FillFrameRect(PsiNameX - 3, PsiListTop, Measure(memberName) + 6, 4, ref tile);
        DrawString(memberName, PsiNameX, PsiListTop - 8, palette: 0, ref tile);

        // The powers, four to a page, with the mark of the level of each in the column the retail keeps them in.
        int start = Math.Clamp(cursorIndex - 1, 0, Math.Max(0, psiNames.Count - FieldPsiListRows));
        int count = Math.Min(FieldPsiListRows, psiNames.Count - start);
        for (int i = 0; i < count; i++)
        {
            int y = PsiRowTop + i * PsiRowPitch;
            string entry = psiNames[start + i];
            DrawPowerName(entry, PsiNameX, y, ref tile);
            DrawPowerMark(entry, PsiMarkX, y, ref tile);
            if (start + i == cursorIndex) DrawBattlePsiCursor(PsiMarkX, y, arrow: true, ref tile);
        }

        // What the power aims at, and what it costs, in a box over the lower part of the window of the kinds.
        DrawFrame(PsiTargetLeft, PsiTargetTop, PsiTargetRight, PsiTargetBottom, ref tile);
        DrawString(targetText, PsiTargetTextX, PsiTargetTextTop, palette: 0, ref tile);
        DrawString($"{ppCostLabel} {ppCost}", PsiTargetTextX, PsiCostTextTop, palette: 0, ref tile);

        DrawPartyCards(party, activeIndex: -1, ref tile);
        Upload();
    }

    /// <summary>
    /// Draws EarthBound's retail battle PSI menu. While the cursor is on a kind the whole menu stands in
    /// **one** window — the kinds of power in it at x=24 and the powers of the kind that is chosen beside them
    /// at x=72 — and while the cursor is on a power the retail opens a second window beside it, which runs
    /// x=99..247, and puts the box of what the chosen power aims at and what it costs over the lower part of
    /// the first window. The bottom rolling HP/PP party cards are there in both.
    /// </summary>
    public void DrawBattlePsiMenu(
        IReadOnlyList<string> kindNames,
        int kindCursor,
        IReadOnlyList<Battle.PsiPower> powers,
        int cursorIndex,
        bool cursorArrow,
        string targetText,
        string ppCostLabel,
        int ppCost,
        IReadOnlyList<State.CharacterState> party,
        int activeIndex)
    {
        BeginBuild();
        int tile = FirstOwnTile;

        DrawBattlePsiWindows(kindNames, kindCursor, powers, cursorIndex, cursorArrow, targetText, ppCostLabel,
            ppCost, ref tile);

        DrawPartyCards(party, activeIndex, ref tile);
        Upload();
    }

    /// <summary>
    /// Draws the retail's battle PSI menu.
    ///
    /// While the cursor is on a kind the whole menu stands in **one** window, which runs x=9..174, and it
    /// holds the powers of the kind that is chosen: their names at x=24 and the marks of the levels of each
    /// of them at x=72, the rows sixteen pixels apart from row 15.
    ///
    /// While the cursor is on a power the retail opens a **second** window beside the first, which runs
    /// x=99..244, and it holds what the power aims at and what it costs. The first window keeps its own
    /// shape and the cursor's mark stays on the power it is on.
    /// </summary>
    private void DrawBattlePsiWindows(
        IReadOnlyList<string> kindNames,
        int kindCursor,
        IReadOnlyList<Battle.PsiPower> powers,
        int cursorIndex,
        bool cursorArrow,
        string targetText,
        string ppCostLabel,
        int ppCost,
        ref int tile)
    {
        bool onPower = kindCursor < 0;

        // The window of the powers of the kind that is chosen, in both states of the menu.
        DrawFrame(PsiBattleListLeft, PsiBattleListTop, PsiBattleListRight, PsiBattleListBottom, ref tile);
        for (int i = 0; i < powers.Count; i++)
        {
            int y = PsiRowTop + i * PsiRowPitch;
            DrawString(powers[i].Name, PsiBattleNameX, y, palette: 0, ref tile);
            for (int m = 0; m < powers[i].Marks.Length; m++)
                DrawString(powers[i].Marks[m].ToString(), PsiBattleMarkX + m * PsiMarkPitch, y, palette: 0, ref tile);
            if (onPower && i == cursorIndex)
                DrawBattlePsiCursor(PsiBattleMarkX, y, cursorArrow, ref tile);
        }

        if (!onPower) return;

        // The second window, which holds what the power aims at and what it costs.
        DrawFrame(PsiBattleTargetLeft, PsiBattleTargetTop, PsiBattleTargetRight, PsiBattleTargetBottom, ref tile);
        DrawString(targetText, PsiBattleTargetTextX, PsiBattleTargetTextTop, palette: 0, ref tile);
        DrawString($"{ppCostLabel} {ppCost}", PsiBattleTargetTextX, PsiBattleCostTextTop, palette: 0, ref tile);
    }

    /// <summary>
    /// Draws the two windows the retail's PSI screens stand in: the window of the kinds of power on the left
    /// and the window of the powers of the kind that is chosen on the right. The cursor is on the kinds when
    /// <paramref name="kindCursor"/> is the kind it is on, and on the powers when it is -1: then the retail
    /// draws the window of the kinds no deeper than the box of what the power aims at and what it costs, and
    /// the box stands over the kinds under it, so only the kind that is chosen is left showing.
    /// </summary>
    private void DrawPsiWindows(
        IReadOnlyList<string> kindNames,
        int kindCursor,
        IReadOnlyList<Battle.PsiPower> powers,
        int cursorIndex,
        bool cursorArrow,
        string targetText,
        string ppCostLabel,
        int ppCost,
        int kindBottom,
        ref int tile)
    {
        bool onPower = kindCursor < 0;

        // The kinds of power, in the window on the left.
        DrawFrame(PsiKindLeft, PsiKindTop, PsiKindRight, onPower ? PsiKindShortBottom : kindBottom, ref tile);
        for (int i = 0; i < kindNames.Count; i++)
        {
            int y = PsiRowTop + i * PsiRowPitch;
            DrawString(kindNames[i], PsiKindX, y, palette: 0, ref tile);
            if (!onPower && i == kindCursor) DrawBattlePsiCursor(PsiKindX, y, cursorArrow, ref tile);
        }

        // The powers of the kind that is chosen, in the window on the right.
        DrawFrame(PsiListLeft, PsiListTop, PsiListRight, PsiListBottom, ref tile);
        int start = Math.Clamp(cursorIndex - (PsiRows - 1), 0, Math.Max(0, powers.Count - PsiRows));
        int count = Math.Min(PsiRows, powers.Count - start);
        for (int i = 0; i < count; i++)
        {
            int y = PsiRowTop + i * PsiRowPitch;
            DrawPowerRow(powers[start + i], PsiNameX, PsiMarkX, y, ref tile);
            if (onPower && start + i == cursorIndex) DrawBattlePsiCursor(PsiMarkX, y, cursorArrow, ref tile);
        }

        if (!onPower) return;

        // What the power aims at, and what it costs, in a box over the lower part of the window of the kinds.
        DrawFrame(PsiTargetLeft, PsiTargetTop, PsiTargetRight, PsiTargetBottom, ref tile);
        DrawString(targetText, PsiTargetTextX, PsiTargetTextTop, palette: 0, ref tile);
        DrawString($"{ppCostLabel} {ppCost}", PsiTargetTextX, PsiCostTextTop, palette: 0, ref tile);
    }

    /// <summary>
    /// Draws one row of the retail's PSI lists: the name of the power, and a mark for every level of it the
    /// character has learned, the first of them in the column the retail keeps the marks in.
    /// </summary>
    private void DrawPowerRow(Battle.PsiPower power, int nameX, int markX, int y, ref int tile)
    {
        DrawString(power.Name, nameX, y, palette: 0, ref tile);
        for (int i = 0; i < power.Marks.Length; i++)
            DrawString(power.Marks[i].ToString(), markX + i * PsiMarkPitch, y, palette: 0, ref tile);
    }

    /// <summary>
    /// Draws EarthBound's retail two-column Goods window (up to 14 bag items in 7 rows × 2 columns) with the
    /// character's name written into the top border and the party HP/PP cards along the bottom.
    /// </summary>
    public void DrawGoodsMenu(
        string memberName,
        IReadOnlyList<string> itemNames,
        int cursorIndex,
        IReadOnlyList<State.CharacterState> party,
        int money,
        string[] commands)
    {
        BeginBuild();
        int tile = FirstOwnTile;

        // The retail keeps the command window and the cash window on the screen under the item list it opens
        // from the command window, so both are drawn here as well.
        DrawCommandWindows(commands, cursorIndex: -1, money, ref tile);

        // The retail's member's item list, measured in a recording of the retail game at the game's own
        // resolution: the window's frame runs x=56..247 and y=7..134, the member's name is written into the
        // top border in the tiny font with its cell top at y=7, the two columns of seven start at x=72 and
        // x=160, and the rows are sixteen pixels apart from y=15.
        DrawFrame(56, 7, 247, 134, ref tile);
        FillFrameRect(60, 7, 38, 8, ref tile);
        DrawTinyString(memberName, 72, 7, ref tile, advance: 6);

        int count = Math.Min(14, itemNames.Count);
        for (int i = 0; i < count; i++)
        {
            int col = i / 7;
            int row = i % 7;
            int x = col == 0 ? 72 : 160;
            int y = 15 + row * 16;
            if (i == cursorIndex) DrawMenuCursor(x - FieldCursorLeft, y + FieldCursorTop, ref tile);
            DrawString(itemNames[i], x, y, palette: 0, ref tile);
        }

        DrawPartyCards(party, activeIndex: -1, ref tile);
        Upload();
    }

    /// <summary>
    /// Draws the name of a power: the name in the game's own font, the way the retail writes it.
    /// </summary>
    private void DrawPowerName(string entry, int x, int y, ref int tile)
    {
        SplitPowerName(entry, out string name, out _);
        DrawStringWith(_font, name, x, y, 0, ref tile);
    }

    /// <summary>
    /// Draws the mark of the level of a power: the Greek letter the game's own font holds at that place, the
    /// way the retail writes it after the name.
    /// </summary>
    private void DrawPowerMark(string entry, int x, int y, ref int tile)
    {
        SplitPowerName(entry, out _, out string mark);
        DrawStringWith(_font, mark, x, y, 0, ref tile);
    }

    /// <summary>
    /// Splits the name of a power from the mark of its level: the retail prints the mark after the name, so it
    /// is the last character of the string.
    /// </summary>
    private static void SplitPowerName(string entry, out string name, out string mark)
    {
        if (entry.Length == 0) { name = ""; mark = ""; return; }
        name = entry[..^1];
        mark = entry[^1].ToString();
    }

    /// <summary>
    /// Splits a line of text so that it fits the given width in the game's font. The retail's own text hangs
    /// the lines that follow a line beginning with the bullet under the text that follows the bullet, so
    /// <paramref name="indent"/> is the width of the bullet and the lines after the first are that much
    /// narrower.
    /// </summary>
    private List<string> Wrap(string text, int width, int indent = 0)
    {
        var lines = new List<string>();
        if (text.Length == 0) { lines.Add(""); return lines; }
        var current = new StringBuilder();
        int limit = width;
        foreach (string word in text.Split(' '))
        {
            // The retail's own text breaks a line between the words, never inside one.
            if (current.Length > 0 && Measure(current.ToString()) + Measure(" ") + Measure(word) > limit)
            {
                lines.Add(current.ToString());
                current.Clear();
                limit = width - indent;
            }
            if (current.Length > 0) current.Append(' ');
            current.Append(word);
        }
        if (current.Length > 0) lines.Add(current.ToString());
        return lines;
    }

    // The retail naming screen's grid: the alphabet's first column sits at x=16 and its first row at y=80, a grid
    // column is 8 pixels wide, a grid row 16 pixels tall, and the alphabet's characters stand 16 pixels apart.
    public const int NamingGridLeft = 16;
    public const int NamingGridTop = 80;
    public const int NamingColumnWidth = 8;
    public const int NamingRowHeight = 16;
    public const int NamingCharacterPitch = 16;

    // The retail naming screen's windows: the name box at the top-left, the prompt beside it, and the grid below.
    private const int NamingNameBoxLeft = 32, NamingNameBoxTop = 30, NamingNameBoxRight = 95, NamingNameBoxBottom = 63;
    private const int NamingPromptLeft = 96, NamingPromptTop = 30, NamingPromptRight = 231, NamingPromptBottom = 63;
    private const int NamingGridLeftFrame = 4, NamingGridTopFrame = 68, NamingGridRightFrame = 239, NamingGridBottomFrame = 205;
    private const int NamingNameTextX = 44, NamingPromptTextX = 108, NamingNameTextY = 43;

    /// <summary>One selectable item of the retail naming grid: a single alphabet character or a button label.</summary>
    public readonly struct NamingCell
    {
        /// <summary>The item's left edge on screen.</summary>
        public readonly int X;

        /// <summary>The item's top edge on screen.</summary>
        public readonly int Y;

        /// <summary>The character or the button label.</summary>
        public readonly string Text;

        /// <summary>True for an alphabet character, false for a button label.</summary>
        public readonly bool Character;

        public NamingCell(int x, int y, string text, bool character)
        {
            X = x;
            Y = y;
            Text = text;
            Character = character;
        }
    }

    /// <summary>
    /// Draws EarthBound's retail Naming Screen: the name box at the top-left (the character sprite walks beside it),
    /// the prompt window next to it, and the alphabet grid below, its letters 16 pixels apart and its buttons at the
    /// columns the cartridge holds.
    /// </summary>
    public void DrawNamingScreen(
        string prompt,
        string currentName,
        int maxLength,
        IReadOnlyList<NamingCell> cells,
        int cursorIndex)
    {
        BeginBuild();
        int tile = SolidBlackTile + 5; // reserve tiles 4 & 5 for the retail checkerboard background

        // The name box holds the name so far, the cursor, and a full stop for every slot still empty.
        DrawFrame(NamingNameBoxLeft, NamingNameBoxTop, NamingNameBoxRight, NamingNameBoxBottom, ref tile);
        DrawString(currentName, NamingNameTextX, NamingNameTextY, palette: 0, ref tile);
        int cursorX = NamingNameTextX + Measure(currentName);
        DrawCursor(cursorX, NamingNameTextY + 1, ref tile);
        int slotX = cursorX + 8;
        for (int slot = currentName.Length; slot < maxLength; slot++)
        {
            DrawString(".", slotX, NamingNameTextY, palette: 0, ref tile);
            slotX += 4;
        }

        // The prompt window sits beside the name box.
        DrawFrame(NamingPromptLeft, NamingPromptTop, NamingPromptRight, NamingPromptBottom, ref tile);
        DrawString(prompt, NamingPromptTextX, NamingNameTextY, palette: 0, ref tile);

        // The grid window holds the alphabet, the symbol column, and the buttons.
        DrawFrame(NamingGridLeftFrame, NamingGridTopFrame, NamingGridRightFrame, NamingGridBottomFrame, ref tile);
        for (int i = 0; i < cells.Count; i++)
        {
            NamingCell cell = cells[i];
            if (i == cursorIndex) DrawCursor(cell.X - 8, cell.Y + 1, ref tile);
            DrawString(cell.Text, cell.X, cell.Y, palette: 0, ref tile);
        }

        // Leave empty BG1 cells transparent (tile 0) so the scrolling retail 4bpp BG2 checkerboard shows through.
        Upload();
    }

    /// <summary>Draws EarthBound's retail Naming Screen confirmation summary using ROM-decoded labels.</summary>
    public void DrawNamingConfirm(string[] chosenNames, int cursorIndex,
        string foodLabel = "Favorite food:", string thingLabel = "Coolest thing:",
        string questionLabel = "Are you sure?", string yepLabel = "Yep", string nopeLabel = "Nope")
    {
        BeginBuild();
        int tile = SolidBlackTile + 3;

        // Retail multi-box confirmation layout:
        // Left column: 4 stacked name boxes with each character's sprite walking beside its box.
        for (int i = 0; i < 4; i++)
        {
            int top = 16 + i * 32;
            DrawFrame(40, top, 111, top + 23, ref tile);
            DrawString(chosenNames[i], 48, top + 5, palette: 0, ref tile);
        }

        // Top-right: pet name box beside King's sprite.
        DrawFrame(152, 16, 239, 39, ref tile);
        DrawString(chosenNames[4], 160, 21, palette: 0, ref tile);

        // Middle-right: Favorite food box with label above value.
        DrawFrame(120, 48, 239, 87, ref tile);
        DrawString(foodLabel, 128, 53, palette: 0, ref tile);
        DrawString(chosenNames[5], 136, 69, palette: 0, ref tile);

        // Lower-right: Coolest thing box with label above value.
        DrawFrame(120, 96, 239, 135, ref tile);
        DrawString(thingLabel, 128, 101, palette: 0, ref tile);
        DrawString(chosenNames[6], 136, 117, palette: 0, ref tile);

        // Bottom: "Are you sure?" Yep / Nope confirmation box.
        DrawFrame(40, 152, 215, 199, ref tile);
        DrawString(questionLabel, 56, 158, palette: 0, ref tile);
        DrawString(yepLabel, 72, 178, palette: 0, ref tile);
        DrawString(nopeLabel, 144, 178, palette: 0, ref tile);
        DrawCursor(cursorIndex == 0 ? 62 : 134, 181, ref tile);

        Upload();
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
        // The interior is black: every cell it touches is filled with the shared solid black tile.
        // The retail's frame is five pixels wide, so the interior starts five pixels in.
        int innerLeft = left + 5, innerTop = top + 5, innerRight = right - 5, innerBottom = bottom - 5;
        int col0 = innerLeft >> 3, col1 = innerRight >> 3;
        // The engine draws a background layer's tile row a line above the row the tilemap gives it, so
        // the interior's black tiles are the ones that land on the lines inside the frame.
        int row0 = (innerTop + 1) >> 3, row1 = (innerBottom + 1) >> 3;
        for (int r = row0; r <= row1; r++)
            for (int c = col0; c <= col1; c++)
            {
                if (c < 0 || c >= 32 || r < 0 || r >= 28) continue;
                int cell = r * 32 + c;
                if (_cellTile[cell] < 0)
                {
                    _cellTile[cell] = SolidBlackTile;
                    _cellPalette[cell] = 1;
                }
                else if (_cellTile[cell] >= FirstOwnTile)
                {
                    // The cell has a tile of its own — the frame of an earlier window, or its text. The
                    // interior is black, so the tile is blacked out where it stands: giving the cell the
                    // shared black tile instead would throw the tile away, and a screen with several
                    // windows over one another runs out of tiles.
                    FillSolidTile(_cellTile[cell], WindowBlack);
                    _cellPalette[cell] = 1;
                }
                else if (_cellTile[cell] != SolidBlackTile)
                {
                    // One of the other shared tiles: the cell needs a tile of its own to be black.
                    int fresh = tile++;
                    if (fresh >= MaxTiles) return;
                    FillSolidTile(fresh, WindowBlack);
                    _cellTile[cell] = fresh;
                    _cellPalette[cell] = 1;
                }
            }

        // The frame: a mid grey, the white band, a mid grey and a near-black line against the black
        // interior. Every side gets the whole band, so the frame is the same width all the way round.
        for (int y = top; y <= bottom; y++)
            for (int x = left; x <= right; x++)
            {
                if (Inside(x, y, innerLeft, innerTop, innerRight, innerBottom, 1)) continue; // the interior is black already
                byte col = WindowColour(x, y, left, top, right, bottom);
                if (col != 0) SetPixel(x, y, col, palette: 1, ref tile);
            }
    }

    private void BeginBuild()
    {
        Array.Clear(_tiles);
        Array.Clear(_tilemap);
        Array.Fill(_cellTile, -1);
        Array.Clear(_cellPalette);
        // Populate the solid tiles: the black of the dialogue windows (colour 15), the pink of the party
        // card's panel (colour 10) and the cream of its number boxes (colour 13).
        FillSolidTile(SolidBlackTile, WindowBlack);
        FillSolidTile(SolidPinkTile, PartyPanel);
        FillSolidTile(SolidCreamTile, PartyCream);
    }

    /// <summary>
    /// Fills a tile with one colour. Each of the tile's four bit planes holds that bit of the colour for
    /// every pixel of the tile, so the whole tile is one colour.
    /// </summary>
    private void FillSolidTile(int index, int colour)
    {
        for (int row = 0; row < 8; row++)
            for (int plane = 0; plane < 4; plane++)
            {
                int offset = plane < 2 ? index * 32 + row * 2 + plane : index * 32 + 16 + row * 2 + plane - 2;
                _tiles[offset] = ((colour >> plane) & 1) != 0 ? (byte)0xFF : (byte)0x00;
            }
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
            if (c >= ' ' && c <= '\u007F') w += font.Advance(c);
        return w;
    }

    private void DrawString(string text, int x, int y, byte palette, ref int tile) =>
        DrawStringWith(_font, text, x, y, palette, ref tile);

    /// <summary>Draws a string so that its last pixel column is <paramref name="right"/>.</summary>
    private void DrawRightString(string text, int right, int y, byte palette, ref int tile) =>
        DrawStringWith(_font, text, right - Measure(text) + 1, y, palette, ref tile);

    private void DrawStringWith(GameFont font, string text, int x, int y, byte palette, ref int tile, int colour = TextWhite, int advance = 0)
    {
        foreach (char c in text)
        {
            if (c < ' ' || c > '\u007F') continue;
            int maxCol = Math.Min(16, font.Width(c) + 1);
            for (int row = 0; row < font.Height; row++)
                for (int col = 0; col < maxCol; col++)
                    if (font.Ink(c, col, row))
                        SetPixel(x + col, y + row, colour, palette, ref tile);
            x += advance > 0 ? advance : font.Advance(c);
        }
    }

    /// <summary>
    /// Draws a string in the tiny font the cartridge holds at $E1:11F9A: the four-pixel wide digits the retail
    /// cash window writes its cents with, and the six-pixel wide letters the retail writes a character's name in
    /// the border of the battle command window with.
    /// </summary>
    private void DrawTinyString(string text, int x, int y, ref int tile, int advance = 4)
    {
        foreach (char c in text)
        {
            if (c < ' ' || c > '\u007F') continue;
            for (int row = 0; row < 8; row++)
                for (int col = 0; col < 8; col++)
                    if (_tinyFont.Ink(c, col, row))
                        SetPixel(x + col, y + row, TextWhite, palette: 0, ref tile);
            x += advance;
        }
    }

    /// <summary>
    /// Draws the retail's field cursor: the small mark the retail puts to the left of the command or the item
    /// the cursor is on, a mark three pixels wide and four pixels tall.
    /// </summary>
    /// <summary>
    /// Draws the retail's menu cursor: the small arrow that points at the command or the item the cursor is on.
    /// </summary>
    private void DrawMenuCursor(int x, int y, ref int tile)
    {
        for (int row = 0; row < 6; row++)
        {
            int wide = row < 3 ? row + 1 : 6 - row;
            for (int col = 0; col < wide; col++)
                SetPixel(x + col, y + row, TextWhite, palette: 0, ref tile);
        }
    }

    /// <summary>Fills a rectangle with one colour, pixel by pixel.</summary>
    private void FillRect(int x, int y, int width, int height, int colour, ref int tile)
    {
        for (int row = 0; row < height; row++)
            for (int col = 0; col < width; col++)
                SetPixel(x + col, y + row, colour, palette: 0, ref tile);
    }

    /// <summary>
    /// Fills a rectangle with the window's frame palette's black. The strips the retail clears around a
    /// name it writes into a window's border are black like the rest of the window's interior.
    /// </summary>
    private void FillFrameRect(int x, int y, int width, int height, ref int tile)
    {
        for (int row = 0; row < height; row++)
            for (int col = 0; col < width; col++)
                SetPixel(x + col, y + row, WindowBlack, palette: 1, ref tile);
    }

    private void SetPixel(int x, int y, int colour, byte palette, ref int tile)
    {
        if (x < 0 || x >= 256 || y < 0 || y >= 224) return;
        // The console's first visible line is its line 1, so a background layer's line N is shown on the
        // visible line N - 1: a pixel that belongs on the visible line y goes in the layer's line y + 1.
        // The retail's own window code puts its pixels there, and so does this.
        int line = y + 1;
        int col = x >> 3, row = line >> 3;
        int cell = row * 32 + col;
        if (_cellTile[cell] < 0)
        {
            if (tile >= MaxTiles) return;
            _cellTile[cell] = tile++;
            _cellPalette[cell] = palette;
        }
        else if (_cellTile[cell] == SolidBlackTile || _cellTile[cell] == SolidPinkTile || _cellTile[cell] == SolidCreamTile)
        {
            // The solid tiles are shared, so a cell that is written over needs its own copy first.
            if (tile >= MaxTiles) return;
            int fresh = tile++;
            Array.Copy(_tiles, _cellTile[cell] * 32, _tiles, fresh * 32, 32);
            _cellTile[cell] = fresh;
        }
        int at = _cellTile[cell] * 32;
        int px = x & 7, py = line & 7;
        for (int plane = 0; plane < 4; plane++)
        {
            int offset = plane < 2 ? at + py * 2 + plane : at + 16 + py * 2 + plane - 2;
            byte bit = (byte)(0x80 >> px);
            if (((colour >> plane) & 1) != 0) _tiles[offset] |= bit;
            else _tiles[offset] &= (byte)~bit;
        }
    }

    /// <summary>
    /// The colour of one pixel of a party card's frame: a black outline, a cream band, a white highlight, and
    /// a black line against the pink panel.
    /// </summary>
    private static int PartyFrameColour(int x, int y, int left, int top, int right, int bottom)
    {
        if (!Inside(x, y, left, top, right, bottom, 7)) return 0;
        if (!Inside(x, y, left + 1, top + 1, right - 1, bottom - 1, 6)) return PartyInk;
        if (!Inside(x, y, left + 2, top + 2, right - 2, bottom - 2, 5)) return PartyCream;
        if (!Inside(x, y, left + 3, top + 3, right - 3, bottom - 3, 4)) return PartyCream;
        if (!Inside(x, y, left + 4, top + 4, right - 4, bottom - 4, 3)) return PartyWhite;
        if (!Inside(x, y, left + 5, top + 5, right - 5, bottom - 5, 2)) return PartyWhite;
        if (!Inside(x, y, left + 6, top + 6, right - 6, bottom - 6, 1)) return PartyCream;
        if (!Inside(x, y, left + 7, top + 7, right - 7, bottom - 7, 0)) return PartyInk;
        return 0;
    }

    /// <summary>
    /// The colour of one pixel of a window's frame. The retail's frame is five pixels wide and it starts
    /// at the window's bounds: a dark grey where it meets the scene, a mid grey, the white band, a mid
    /// grey and a near-black line, and the window's interior is black beyond it.
    ///
    /// The colours are the sub-palette 1 entries of the window's own palette.
    /// </summary>
    private static byte WindowColour(int x, int y, int left, int top, int right, int bottom)
    {
        if (!Inside(x, y, left, top, right, bottom, 5)) return 0;
        if (!Inside(x, y, left + 1, top + 1, right - 1, bottom - 1, 4)) return WindowDark;
        if (!Inside(x, y, left + 2, top + 2, right - 2, bottom - 2, 3)) return WindowMid;
        if (!Inside(x, y, left + 3, top + 3, right - 3, bottom - 3, 2)) return WindowWhite;
        if (!Inside(x, y, left + 4, top + 4, right - 4, bottom - 4, 1)) return WindowMid;
        if (!Inside(x, y, left + 5, top + 5, right - 5, bottom - 5, 0)) return WindowLine;
        return 0; // the interior, which is black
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
