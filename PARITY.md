<!-- SPDX-License-Identifier: AGPL-3.0-only -->
# Retail parity checklist

EarthBound is ported from the player's own cartridge: every rule, table and string is read from
the installed ROM banks. This is the running list of where the port still differs from retail.

Two differences are deliberate and are **not** defects:

1. **Difficulty modes** — Easy / Normal / Hard / Insane, chosen at New Game setup. The difficulty's
   progression stage (0 Onett, 1 Twoson, 2 Threed and beyond) is the port's own state
   (`GameState.DifficultyStage`); it is raised when the party reaches a town, found from the retail
   PSI Teleport destinations. The retail event flags are never written by the difficulty.
2. **A simplified confirm/action button** — the overworld uses A or L to talk/check and X or Y for
   the menu, Start to quick-save and Select for the town map. Retail's own text refers to the
   `-A-` button ($C4:5B4E, "Press the -A- Button for PSI info."); the rest of the port's scheme is
   its own.

## Checking

```sh
dotnet run --project tests/title/TitleContracts.csproj -c Release -- <installation> [capture]
dotnet run --project tests/fileselect/FileSelectContracts.csproj -c Release -- <installation> [capture]
dotnet run --project tests/world/WorldContracts.csproj -c Release -- <installation> [capture]
dotnet run --project tests/install/InstallContracts.csproj -c Release -- <cartridge image> <scratch dir>

# The whole attract sequence as the game plays it (isolated display, never the desktop).
gamescope --backend headless -w 1024 -h 768 -- godot-dotnet --fixed-fps 60 --audio-driver Dummy \
    --quit-after 3400 --path . -- --install-root=<installation> --capture=/tmp/eb --capture-frames=300,1320,2609,3000
```

The install contracts need the player's cartridge **image**; they cannot run from an installation
alone.

## Checked against a recording of the retail game

A recording of the retail game — a longplay or a tool-assisted run — is the only record of what the
cartridge actually does on the screen, and `tools/reference` compares the port with one: every
picture the port writes is looked up in the recording and compared with it pixel by pixel, and the
whole attract sequence is matched frame by frame, which says both whether the pictures are the same
and whether they happen at the same moment.

```sh
# Every frame of the attract sequence, one 256x224 RGBA picture after another.
dotnet run --project tests/title/TitleContracts.csproj -c Release -- <installation> <capture> <frames>

# The screens the port drew, against the recording.
python3 tools/reference/compare.py --reference <recording> --port <capture> --out <differences>

# The whole sequence, matched frame by frame.
python3 tools/reference/compare.py --reference <recording> --start 0 --duration 80 --fps 60.0593 \
    --sequence <frames>/attract.frames --out <differences>
```

The recording is compressed, so its colours are the retail's colours only to within a few steps; the
comparison counts the pixels that differ by more than a tolerance and writes the two side by side
with the differing pixels marked. What it has settled so far:

- **The three boot logos are the retail's own, pixel for pixel.** Compared with the recording of the
  US game, the Nintendo, APE and HALKEN logos differ in **no** pixel at all (0 of 57 344).
- **The title screen is the retail's own.** Matched at the right moment, the title differs from the
  recording in the same few units a compressed recording differs from the cartridge in (a mean of 6
  per channel over the picture, all of it in the picture's dithered detail).
- **The attract sequence now happens at the retail's moment.** The recording's fifteen flashes of
  the opening picture are the port's own fifteen flashes, one for one, and the title's letters now
  appear 14 frames (0.2 s) after the recording's, where they had appeared 88 frames early: the
  screen stays black for 120 frames between the picture's fade to white and the title, as the
  recording shows it (128 frames).
- **The opening picture's finished picture is the retail's own** (a mean of 6 per channel, the same
  as the recording's own noise), but the way it *appears* is not — see the gap below.

- **The recording is a whole English playthrough of the retail game, not a fragment.** The
  forty-six-hour Internet Archive longplay of the US game cannot be fetched at this machine's
  bandwidth (a twenty-megabyte range takes seventeen seconds and parallel ranges make the total
  slower, not faster), so the reference is NintendoComplete's "EarthBound (SNES) Playthrough
  [Pt. 1 of 2]" — the US game, eight hours forty, downloaded whole at 240p and scanned a frame a
  second. It covers Onett, Twoson, Threed, Fourside and the road to Summers, which is enough to
  compare the port's gameplay screens with the retail's.
- **The overworld command window and the cash window are the retail's windows, in the retail's
  places.** Measured in a recording of the retail game at the game's own resolution — a frame a
  second, squeezed back to 256 by 224 — the command window's frame runs x=9..110 and y=7..68, its
  two columns of three commands start at x=24 and x=72 with their rows sixteen pixels apart from
  y=15, and the cursor is the retail's own mark — the same mark the battle command window, the
  battle PSI menu and the shop's list show: a right-pointing triangle three pixels wide and six rows
  tall, six pixels to the left of the text and four pixels below the top of its line, which blinks
  away entirely. The cash window under it runs x=8..71 and
  y=79..110; its dollars are written in the main font with their cell top at y=87 and end at x=56,
  and the cents follow them in the tiny font with a line under them. The port's command window sat a
  line low and a pixel wide of the retail's, and its cash box was twelve pixels too narrow, so the
  money sat in a box with a wide empty margin beside it; both are now where the recording puts
  them, the text and the cents included.
- **The cash window shows the dollar sign.** The port never drew the "$" at all: the window's text
  was written as an interpolated string whose first character was C#'s interpolation marker rather
  than a character of the text, so the screen showed the number alone.
- **The member's item list is now the retail's window, in the retail's place.** In the recording the
  window a script opens to ask the player for an item — the one the Escargo Express opens when it
  says "You can take up to three things" — is a two-column list of at most fourteen items in a black
  window whose frame runs x=56..247 and y=7..134, with the member's name written into the top border
  in the tiny font, the columns at x=72 and x=160, the rows sixteen pixels apart from y=15, and the
  cursor the retail's own small mark six pixels to the left of the item it is on. The port drew that
  window at x=16..239, y=16..143 with its columns at x=32 and x=136, which is the wrong place
  entirely; it is now the retail's. The retail also keeps the command window and the cash window on
  the screen under the item list, and the port's does now.
- **The shop's list is the retail's list, in the retail's place.** Measured in the recording of the
  retail game at the game's own resolution, the window a shop opens over its stock runs x=96..247 and
  y=7..134, the names of the items stand at x=112 with their rows sixteen pixels apart from y=15,
  and the price of each item is written at the right of the window — the dollars in the main font
  with their last ink column at x=229, and the cents as smaller, raised digits at x=233 with a line
  under them. The cash window stays where the overworld keeps it, on the left at x=8..71 and
  y=79..110, and the party cards stay along the bottom. The cursor is the retail's own mark: a
  right-pointing triangle three pixels wide and six rows tall, six pixels to the left of the name.
- **The menu cursor is one mark everywhere, and it blinks away entirely.** The recording shows the
  same triangle in the battle's command window, in the battle's PSI list and in the shop's list: in
  the command window its ink stands at x=18..20 in the rows 19..24, six pixels to the left of the
  command and four pixels below the top of its line, and in the PSI list at x=178..180. Where the
  retail blinks it, nothing at all is drawn in its place — there is no small dot. The port had three
  different marks (a four-pixel arrow in the battle command window, an arrow and a dot in the PSI
  menu, a diamond in the field menus) and now draws the retail's one mark in every menu.
- **The amount the player types is a line in the dialogue window, and it is in dollars.** The number
  entry the ATM opens is not a window of its own: it is the last line of the dialogue window, written
  as "$ d d d d d" with the dollar sign's ink at x=136, the five digits eight pixels apart from x=146
  — the ATM's own limit is 99,999 — and the cents as smaller, raised digits at x=185 with a line
  under them. The cursor is a line under the digit being edited, seven pixels wide and two rows
  tall, two rows lower than the line under the cents, and it opens on the rightmost digit. The
  recording proves the unit as well: the player types 1000 and the cash window goes from "$25 00" to
  "$1025 00", so what the player types is in dollars.
- **A window's frame is four pixels wide, and the port's is the retail's.** The recording shows the
  frame's four rings from the outside in: a black outline, a grey band, the white band and a grey
  line against the black interior. The guide's redrawn windows show three — a dark line with a
  two-pixel white band — so the guide is a redraw and the recording is the game. The port draws the
  same four rings in the same order, and the corners it rounds off match the recording's.
- **The party card stands where the retail stands it, and the retail's rule is known.** Measured in the
  recording of the retail game at its own resolution, the card is a panel forty by forty-eight pixels
  inside a frame fifty-four wide and sixty-two tall, seven pixels of frame on every side, and the row
  of cards is laid out in the tiles the retail lays it out in: the panel is five tiles wide, the cards
  seven tiles apart, and the row is centred on the screen's middle — the line between tiles 15 and 16 —
  so a row of n cards is 7n - 2 tiles wide and its first panel starts at tile 16 - (7n - 2) / 2. That
  puts one member's card at x=107, two at x=75 and x=131 and three at x=51, x=107 and x=163, with the
  panel's top row at 159 and the active character's card eight pixels higher. The rounding is the
  retail's own: a row of an odd number of tiles is centred on a tile and a row of an even number on
  the line between two tiles, which is why the row of one and the row of three stand four pixels to
  the right of the row of two. The battle screen and the overworld hold the row in the same place. The
  port held the cards at x=16 in a card of its own size, so the row the recording shows was not the
  row the port drew.
- **The party card's colours are the port's own.** The recording shows the card's panel in a muted
  lavender and its frame in a white band between two greys, and none of those colours is in the window
  flavour's palette the port draws the card with, so the card has a palette of its own in the
  cartridge that has not been found yet. The port's card is therefore pink where the retail's is
  lavender.
- **The field dialogue window is the retail's window, in the retail's place.** Measured in the
  recording at its own resolution, the dialogue box's frame runs x=96..247 and y=7..70, its white
  bands at x=98 and x=245 and at y=9 and y=68, the text is written at x=105 with the lines sixteen
  pixels apart from y=15, and a line the player can choose carries the retail's own round mark at
  x=105 before its text at x=109. The box is the same size however many lines it holds and shows the
  last three of them, so a longer message scrolls. The port drew one fixed width, x=16..239, at the
  top of the screen; it is now the retail's.
- **The retail's PSI info screen is the port's, in the retail's place, and its list is one row for each
  power.** The screen the status sheet's own last line opens — "Press the -A- Button for PSI info." — was
  measured in the recording of the retail game at its own resolution. It stands in a window of its own that
  runs x=8..247 and y=7..150, and inside it stand the two windows the battle's PSI menu uses: the window
  of the kinds at x=32..95 and the window of the powers at x=96..247. The kinds are the cartridge's four
  — Offense, Recover, Assist and Other — written at x=48, sixteen pixels apart from row 15, and the window
  of the kinds reaches down to row 86 because the fourth kind needs it. The powers of the kind that is
  chosen are written at x=104, and the marks of the levels the character has learned of each power stand in
  a column of their own at x=184, sixteen pixels apart — which is what the round mark at x=199 was: the β
  tier's own mark, the cartridge's main font's '\' glyph. Under the two windows the screen opens a window
  of the cartridge's own description of the power the cursor is on, running x=8..247 and y=71..150, its
  text written at x=16 with its lines sixteen pixels apart from row 79 and at most four of them, broken
  between words, and the continuation of a bulleted line hanging six pixels under the text after the bullet.
  The screen has two states and the recording shows both: with the cursor on a kind the window of the kinds
  is full height and there is no description window at all, and with the cursor on a power the window of
  the kinds is cut down to row 25, a box opens over it — x=8..95, y=23..70 — saying what the power aims
  at and what it costs, and the description window is there. The recording shows the cursor moving out of
  the kinds into the list of the powers and back again, though it does not show which button does it.
- **The console's first visible line is its line 1.** A background layer's line N is shown on the
  visible line N - 1, so a pixel that belongs on the visible line y goes in the layer's line y + 1.
  The retail's own code writes its windows that way; the port's windows are the port's own drawing
  and now do the same. The file select screen already compensated for it (it packs its window's
  pixels a line up, so the retail's file select is the port's, pixel for pixel) and the dialogue and
  item windows did not, so every window was a line high and the text in it was a line high with it.
  The windows now compensate where they draw, and the dialogue window and the member's item list are
  the retail's own, measured in the recording: the dialogue frame's white bands at rows 9 and 68 and
  the item list's at row 9, the dialogue's at columns 98 and 245 and the item list's at 58 and 245,
  the dialogue's first line of text at row 15 and the item list's at 15 as well.
- **The overworld map and the battle background are where the retail puts them.** Both are the
  cartridge's own: the map is decoded from the cartridge and written into BG2's tilemap with the
  camera's own scroll, and the battle background is copied out of $CA into BG2 as the cartridge
  holds it, so the console's first line falls where it falls in the retail. Against the recording,
  the port's Fourside and the recording's Fourside stand on the same screen lines: the strongest
  alignment is at no shift at all, in the left, middle and right thirds of the screen alike. The
  retail's battle background stands still between frames too — only its palette cycle and its wave
  distortion move — where the port used to drift it with a sine of its own.

## What the guide's pictures are worth

Nintendo's Player's Guide reproduces its screens as **redrawn art**, not as photographs of the
cartridge: the map tiles are painted, the text is set in the guide's own typeface and the colours
are the guide's own (the hot pink the cartridge holds at colour 10 of a window flavour's text
palette prints as a pale lavender). The guide is therefore good for *wording* and for the *shape*
of a screen — which commands a character has, how many rows a window has, what is written in it —
and no good for pixels. Every measurement that matters below is therefore taken from the
cartridge, or taken from the guide as a *relative* measurement inside one picture (the distance
between two things on the same screen); no absolute colour and no glyph shape is taken from it.

## Verified against the cartridge

- The attract sequence's timing: the three logos, the opening picture (brightness fade, palette
  fade, 15 flashes, fade to white), the title built and played out, the frames of each, and the
  press that leaves it — `tests/title`.
- The fades: the blocking fade in/out, the NMI's brightness fade and the palette fade's fixed point.
- The file select screen: the three slots, the Settings item, the Text Speed → Sound → Window Style
  chain with its live palette preview, New Game, Continue, Copy and Delete, and the retail wording
  read from $C4:C060 onwards.
- The naming screen's prompts, read from $C4:C194…$C4:C284, and the "Don't Care" presets at
  $D5:F4CF.
- The naming screen's grid, read from the cartridge's own records at $EF:A460 (page table $EF:A6D3):
  the four rows of letters, the symbol column beside them, the CAPITAL and small buttons and the
  Don't Care, Backspace and OK buttons, each with the column and row the cartridge gives it. The
  screen is laid out the way retail lays it out — the character sprite at the top left, the name
  box and the prompt window beside it, and the alphabet grid below with its letters 16 pixels
  apart, its symbols in column 22 and its buttons in columns 0, 7, 17 and 25 — and the name is
  typed, erased and accepted with the A and B buttons and the OK button, as retail does. The
  positions were measured from a retail screen and cross-checked against the cartridge's columns.
- The naming screen's rules, read from the cartridge and from Nintendo's guide: the "Don't Care"
  button is on every one of the seven steps (the guide's own Don't Care chart lists all seven
  categories, and the guide's pictures of the character, pet and food screens all show the
  button), its first press takes the first preset — "Ness", "Paula", "Jeff", "Poo", "King",
  "Steak", "Rockin" — and each further press counts up and wraps round after the seventh
  ($C1:E597 holds the preset index at $FFFF until the button is pressed, $C1:E518 counts it up);
  an empty name is not accepted by the OK button ($C1:EA65 measures the name and leaves the
  screen alone when there is nothing there); the B button only erases, and never steps back to
  the previous name; and the B button on the confirmation screen starts the name entry screens
  over again, the same as choosing "Nope". `tests/fileselect` asserts all of it.
- The retail tables: items, enemies, enemy groups, spawns, shops, PSI, PSI Teleport, phones,
  sprites, the TPT NPC table, doors, EXP, and the SPC700 driver pack with its BRR.
- The overworld map decoder and renderer (32×80 sectors, 256×320 10-bit metatiles, HAL-compressed
  tilesets and arrangements, animated tiles, 8×8 collision) and the sector music.
- The text/event control-code interpreter, the three compressed text dictionaries ($C8:CDED,
  $C8:D1ED, $C8:D5ED) and the event flags. The dictionaries are not plain strings: a byte of $50 or
  more is a character (the byte less $50) and a byte below $50 is an **index into the first table**
  that stands for a word, and the words may themselves hold further indices — so table 0's entry $95 is
  `50 50 A4 98 95 50 00` and reads "  the ". The port used to drop those indices, so every field line
  was missing its words; the decoder now reads the table through itself.
  **The operand's width is set per script, and the port assumes one width for all of them.** This is
  the biggest gap in the interpreter. The cartridge reads an operand's width from the *running script's
  own record* — `$C1:0FA3` (the handler for `$06`) reads the script's record at `$8958` and calls
  `$C1:0F40` for the width before reading the operand, and `$C1:0026` (the routine the `$0F` opcode
  calls) reads the flag at the script's position plus `$B4A8` to decide between one byte and two.
  So a script whose operands are one byte and a script whose operands are two parse differently, and
  the port — which reads a fixed width per opcode — drifts out of step on the second kind. That is
  why the retail's own shop script ($C5:D389) reads its Buy/Sell choice and its item list correctly
  but then stops before it can sell: the script's operands after the list are two bytes wide and the
  port reads one. The per-script width table has not been found yet; the two places that hold it
  ($8958 and the flag at $B4A8) are the places to look.
  **The opcodes `$0E` and `$0F` are the port's own, and the cartridge's are something else.** The
  cartridge's opcode table is the chain at `$C1:7D8D`, reached through the two earlier chains
  (`$C1:7918` for `$01`–`$0A` and `$0D`, `$C1:79A5` for `$18`–`$28`) and their shared default at
  `$C1:7C31`. It sends `$0E` to `$C1:7EC6` and `$0F` to `$C1:7EED`, and both of those **load a value
  into the working register** — `$0E` reads its operand and copies the *register* it names, `$0F` calls
  a routine and copies what it returns. The port instead reads a byte into the secondary register for
  `$0E` and increments the secondary register for `$0F`, which is not what the cartridge does. The
  opcodes are rare in the scripts (a handful of uses each), so nothing the player reads is wrong because
  of it, but the register model they imply — the game's own variables, addressed by number — is not in
  the port.
- The battle engine: rolling HP cards, the retail backgrounds, the enemy sprites, the commands,
  rewards and defeat recovery.
- The retail's own battle messages. The cartridge keeps a battle action table at $D5:7FE0, twelve
  bytes an entry: the address of the script that shows the action's message, the address of the script that
  plays its animation, two bytes of flags and the number of the message in the script that the action shows.
  The enemy's four actions — the four words at offsets 70 to 77 of its row in the enemy configuration table —
  index it. Those message scripts are the cartridge's own text scripts: they print the name of the enemy
  that is acting ($1C $0D) and, where the sentence needs it, the pronoun the cartridge keeps for it, which
  the routine at $C7:E66E picks with the enemy's own gender code, the byte at offset 26 of its row (1 is
  "he", 2 is "she", 3 is "it"). So the Mook shows "@Lesser Mook wielded a shopping bag!", the Armored Frog
  shows "@Armored Frog fired a missile, making itself dizzy.", the Master Criminal Worm shows
  "@Master Criminal Worm clawed with his sharp nails!" and the Ghost of Starman shows "@Ghost of Starman has
  a big grin on his face." The standing guard message is the cartridge's too ($EF:84C6): "@Ness is on guard."
  The encounter and death texts are the cartridge's scripts as well: the name of the enemy comes from
  $1C $0D, the name of the character a line is about from $1C $0E, and the script says how many are with
  the enemy by switching on the number of them — "and its cohort" for two and "and its cohorts" for three
  or more.
  **The party's own pronoun is now the retail's too.** The retail reads a character's gender with `$1C $14`
  — the same handler as `$1D $14` ($C1:7E95) — as its own three-way code: one is "he", two is "she" and
  three is "it". The operand says whose gender: one is the character the line is about and two is the
  enemy that is acting, whose own code is byte 26 of its row. The retail switches on the code with the
  table at `$C7:E66E`, whose entries are the words "his", "her" and "such", so the escape message's
  routine now says "his" where it used to fall out of the script. The four party members are Ness (he),
  Paula (she), Jeff (he) and Poo (it).
  The cartridge keeps the battle's other, standard messages next to those, and the port uses them too: the
  party's own attack line ($EF:84B6) is "@Ness attacks!", the line for getting away ($EF:84F3) is "@Ness
  tried to get away, / @and did!" and the line for failing to ($EF:8511) is "@Ness tried to get away, /
  @but couldn't!"; the line for praying ($EF:89E0) is "@Paula prayed / with her whole heart!", the line
  for using an item ($EF:8E27) is "@Ness used the / <item>!" and the line for looking an enemy over
  ($EF:8530) is "@Ness spies on / Coil Snake!". The retail's damage is not in these lines: a hit is shown in the hit
  points window and not in the text. The line for using a power is the cartridge's too ($EF:8543):
  "@Ness tried /   Fire!", and the line for using a power with too few points of PP is the cartridge's as
  well ($C8:FAAA): "@Not enough PP!". The cartridge's $1C $0F prints a number, the way its own stat lines do
  ("@Ness's offense /   went up by 3!"), and the port prints the number in the working register there; which of
  the registers the retail keeps that number in has not been read yet.
- Using an item in a battle: the item's own row in the cartridge's item table ($D5:5000) says what the item
  is (byte 25, the type) and what it does (bytes 31 to 33), and the retail's own item-use dispatcher
  ($C9:7B6B) picks the line to show by that type. Food is eaten ($C9:7BAB, "@Ness ate / the <item>."), a
  drink is drunk ($C9:7C5F, "@Ness drank the / <item>.") and a medicine is used on the character
  ($C9:7C06, "@Ness took the / <item> and used it on / the <target>."). A condiment does nothing in a battle
  ($C7:7DCE, "@Ness used the / <item>. / @But nothing happened."), a battle item is thrown at an enemy
  ($EF:8E27) and anything else cannot be used at all ($C7:7EB6, "@Ness tried / to use the <item>. / @but
  Ness could not use / the <item> very well."). The item's id travels in the argument register: the scripts
  swap it into the working register before they name the item, so the port hands it over that way.
  The row's byte 31 names what an item does besides healing — 1 restores PP, 2 restores HP and PP, 3 raises
  a random stat, 4 to 8 raise IQ, Guts, Speed, Vitality or Luck, 9 cures a cold and 10 cures poison — and
  bytes 32 and 33 say how much it restores, byte 32 in six-point units of HP and byte 33 in points of PP.
  The cartridge's own item descriptions confirm that reading: the Cookie's row says one unit and its
  description says "you recover about 6 HP", the Royal iced tea's row says ten units and its description says
  "you recover about 60 HP", and the PSI caramel's row says twenty points of PP and its description says
  "Replenishes 20 PP". The types themselves are the cartridge's, which corrects two of the port's own
  guesses: 0x28 is a condiment (the port read it as the PP item) and 0x34 is the battle item (the port read
  0x24 as the offensive one).
- The overworld's use of an item, which the cartridge speaks for itself. The line for every case is a script
  in the cartridge: food is eaten ($C9:7BAB, "@Ness ate / the <item>."), a drink is drunk ($C9:7C5F, "@Ness
  drank / the <item>."), a medicine is used on the character ($C9:7C06, "@Ness took / the <item> and used it
  on / the <target>."), something with nothing to do is used and nothing happens ($C7:7DD2, "@Ness used the /
  <item>. / @But nothing happened."), a worn item is worn ($C7:7E12, "@Ness equipped / the <item> instead.")
  and an item that cannot be used says so ($C7:7EB7, "@Ness tried / to use the <item>. / @but <name> could
  not use / the <item> very well."). The port runs those scripts for the item the player uses, with the
  item's id in the argument register the way the cartridge's own scripts read it and the name of the
  character using it in the register $1C $0D prints. The item's row says what the item does: byte 25 is its
  type, byte 31 what else it does, byte 32 how many six-point units of hit points it restores and byte 33 how
  many points of psychic power. The cartridge's own lines confirm the reading: the Hamburger's row says eight
  units and its line says "you recover about 50 HP", and the Large pizza's row says forty units and its line
  says "you recover about 240 HP". The four worn kinds name the slot the item goes in, and the cartridge's own
  item scripts confirm the slots: the charms say they must be equipped on the body ($C5:6BDF), the bracelets
  on the arm ($C5:6BF4) and the hats and ribbons as other ($C5:6C40), so the teddy bears (type $04) are body
  items and the guns (type $11) are weapons.
- Each item's own script. The item table points at it (bytes 35 to 37 of the row), and it is the cartridge's
  only wording for the item: the item's name, where it may be worn and what it does. The Franklin badge's
  script ($C5:3711) says "By keeping it as one of your items, it deflects a lightning attack back at the
  attacker.", the Pizza's ($C5:4321) says "When eaten, you recover about 120 HP.", the teddy bear's ($C5:3750)
  calls the shared line "A cute teddy bear!" ($C5:6B5D) and the bicycle's ($C5:5627) says "Riding this makes
  you feel like whistling! You can even ring the bell by pressing the R button." The shared lines the scripts
  call are at $C5:6B5D onwards ("Must be equipped on your body.", "It increases your Defense.", "Must be
  equipped on your arm.", "When eaten, you recover about N HP."). These are the words the retail shows when
  the player asks about an item.
- The battle command menu: the command names come from the cartridge's own table at $C4:9FE1
  (Bash, Goods, Auto Fight, PSI, Defend, Pray, Shoot, Spy, Run Away, Mirror, Do Nothing), and the
  menu is laid out the way retail lays it out — a grid of four columns by two rows at the top left
  with the acting character's name written into the window's top border. The window's own place and
  size were measured in a recording of the retail game at the game's own resolution: the frame runs
  x=8..175 and y=7..54, the three columns a character who leads the party has stand at x=24, x=72
  and x=112, the two rows are sixteen pixels apart from y=15, and the name is written in the
  cartridge's tiny font at the first column's own x=24, its ink in rows 8..13, with the border's
  line interrupted for it. The cursor stands six pixels to the left of the command it is on, as an
  arrow four pixels wide and seven tall, and the retail blinks it between that arrow and the small
  dot the arrow shrinks to, changing every tenth frame of the game's sixty frames a second. The
  fourth column, which only a leader who has one of their own commands in the third column needs,
  is in no recording of the retail game; the port puts it at x=152, forty pixels after the third
  column, and makes the window forty pixels wider for it. The first column
  holds the character's own attack above their PSI or Spy, the second Goods above Defend, and the
  third the character's own command; the character who leads the party also has Auto Fight and Run
  Away, in the third column when it is free and in a fourth column when the character already has
  one of their own commands there. Each character's set is retail's: Ness has Bash, Goods and Auto
  Fight above PSI, Defend and Run Away; Paula trades Auto Fight for Pray; Jeff has Shoot and Spy
  where the others have Bash and PSI; Poo has Mirror; and a Paula who leads, because Ness is
  unconscious, gains Auto Fight and Run Away as well. The sets are Nintendo's (guide, page 11) and
  the cells are the cartridge's ($C2:35F5 writes Bash, $C2:3660 Goods, $C2:3708 Auto Fight,
  $C2:3784 Spy, $C2:37B8 PSI, $C2:37D9 Pray, $C2:3801 Mirror). `tests/world` asserts the sets,
  the cursor's movement over the grid, and the window's own place, the name's place and the six
  commands' places.
- The retail's battle PSI menu: two windows side by side, and both of them were measured in a recording
  of the retail game at the game's own resolution. Picking PSI opens the window of the kinds of power
  and the window of the powers of the kind that is chosen, and both stand on the screen at the same
  time. The window of the kinds runs x=32..95 and y=7..70, and lists the three kinds a battle can
  use — Offense, Recover and Assist — at x=48, in rows sixteen pixels apart from y=15, with the
  retail's arrow six pixels to the left of the kind it is on. The window of the powers runs x=96..247
  and y=7..70, and lists the powers of the kind that is chosen at x=104, in three rows sixteen pixels
  apart from y=15, with the mark of the level of each power at x=184 and the arrow in front of that
  mark; it has no name in its border. The list is one row for each power and not one row for each
  level, and in that row the retail writes the mark of every level the character has learned of that
  power, the marks sixteen pixels apart in the column at x=184, so a power learned at two levels carries
  both marks; the retail casts the highest level the character has learned of it. The menu has two states:
  with the cursor on a kind the window of the kinds is full height, and with the cursor on a power it is
  cut down to y=25 and the box of what the power aims at and what it costs opens over it, x=8..95 and
  y=23..70. The kinds are the cartridge's four ($C3:F090 — "Offense", "Recover", "Assist" and "Other"),
  and the ability table's action code says which kind a power is, so the list of a kind is the cartridge's
  own. The port opened the list of every power the character had in the overworld's own PSI window, with
  a box of the target wording and the PP cost where the retail puts the kinds; it now opens the retail's
  two windows and lists the powers of the kind the cursor is on, in both of its states.
- The retail PSI tables: the ability table at $D5:8A50 (52 entries of 15 bytes — the name
  index into $D5:8D7A, the tier byte, the action code, the ability's own id, the three
  per-character level gates at offsets 6, 7 and 8, the power level and the pointer to the
  ability's own battle script), the name table at $D5:8D7A (18 slots of 25 bytes: "PSI(????)"
  is the placeholder the "Special" power carries, then "PSI Fire" … "Teleport", and the slot
  after it is the blank name the character's own "Special" power takes), and the table of PP
  costs at $D5:7B68 (one twelve-byte row a power, its fourth byte the cost). The retail code
  reads a power's cost at $D57B68 + 12 × (the ability's own id) + 3 ($C1:C9E7), so the rows
  are addressed by that id and not by the ability table's own order; the fifty-two costs the
  cartridge holds are the fifty-two Nintendo's chart of the powers prints (guide page 128).
  The table's fifty-two entries run from $D5:8A5F to $D5:8D5C and the last of them is
  Teleport's second tier — the name "Teleport", the tier byte 2, its own id 61 and the eight
  points it costs — while the entry before the table and the one after it are zero.
- The level at which a character learns a power: the ability table's three bytes at offsets 6,
  7 and 8 are the levels at which Ness, Paula and Poo learn it, and zero means the character
  never does. The routine at $C4:5ECE reads offset 6 for character id 1, offset 7 for id 2 and
  offset 8 for id 4 and compares the byte with that character's level at $99D3 + 95 × (id − 1);
  the player's own filter ($C1:C1E6) reads the same three bytes for the character's index
  (0 Ness, 1 Paula, 3 Poo) and makes the same comparison. For 44 of the 52 tiers the powers
  those bytes give a character are the ones Nintendo's chart marks "USED BY". The two Starstorm
  tiers are the ones the cartridge leaves empty — Nintendo's chart gives them to Poo, so Poo
  has them from the start — and six tiers disagree (Thunder Ω, Heal Ω, Shield Σ, Shield β and
  the two Teleport tiers), where the cartridge's own bytes stand. The Teleport rows are the
  expected ones to differ: Nintendo's chart marks Ness for Teleport because the monkey in Deep
  Darkness teaches it to him, while the cartridge's level gates give Teleport to Poo alone
  (level 17 for the first tier and level 18 for the second).
- The levels of a power: the cartridge's tier byte is 1 alpha, 2 beta, 3 gamma, 4 sigma and
  5 omega, and Nintendo marks the levels with the Greek letters α, β, γ, Σ and Ω.
  Sigma is the third level of Shield and Psychic Shield; every other power's third level is
  gamma. The chart also marks which of Ness, Paula and Poo can use each power, and the port
  follows the cartridge's own gate bytes: Ness has his own "Special" power, Life-Up, Heal,
  Shield, Flash, Hypnosis and Paralysis, Paula has Fire, Freeze, Thunder, Psychic Shield,
  Offense Up, Defense Down and Magnet, and Poo has Starstorm, Life-Up, Heal, Shield, Magnet,
  Freeze, Brain Shock and Teleport — Teleport excepted, since it is not a battle power.
- The overworld's PSI page: the Command Window's PSI command is left out altogether when nobody in
  the party has a power — "if you have not yet realized any of your PSI powers, or no one is
  present that uses PSI, this option does not appear in the Command Window" (Nintendo's guide) —
  and the cartridge does the same: the drawing loop at $C1:33CB asks its own routine
  ($C1:C373, which walks the party and takes the first member that has a power through
  $C1:C32A) and leaves the PSI label out when nobody has one. The page itself lists the powers
  the member can use outside a battle, one entry for each power: the ability table's action code
  (bytes 2 and 3) is $0201 for the damaging powers, $0202 for PSI Magnet and $0204 for the status
  powers, so the three powers outside that family are the ones the field can use — Life-Up and
  Heal ($0302) and Teleport ($0108) — and the member's own gate bytes say which of them they have
  learned. The names, the tiers and the PP costs come from the cartridge, and Teleport opens the
  list of the towns the party has been to.
- The status sheet: its ailment line, its seven statistics, its experience and
  experience-to-the-next-level lines and its last line, "Press the -A- Button for PSI info.",
  read from $C4:5B4D; A opens the PSI info screen, which lists the character's powers out of the
  cartridge's ability table, and B goes back. The cartridge's font holds a bullet glyph at '@'
  (a small diamond at rows five to eight of the cell) and the port draws it when a string has one.
  The sheet's labels are retail's own, read from the cartridge's status template at $EF:A3BA
  ("Level:", "Hit Points:", "Psychic Points:", "Experience Points:", "Exp. for next level.",
  "Offense:", "Defense:", "Speed:", "Guts:", "Vitality:", "IQ:", "Luck:"), and Nintendo's picture
  of the screen puts the statistics on the name's row and down from there — Offense on the name's
  row, Defense on the level's, Speed on the ailment's, Guts on the blank row below them, and
  Vitality, IQ and Luck on the hit points, psychic points and experience points rows. The template
  is a script, and each label is the run of text that ends where the control codes that place its
  value begin, so the twelve labels are read at $EF:A3BA, $EF:A3C4, $EF:A3D3, $EF:A3E6, $EF:A3FC,
  $EF:A414, $EF:A420, $EF:A42C, $EF:A436, $EF:A43F, $EF:A44C and $EF:A453, each for as many bytes
  as the label is long. Nintendo's picture also shows a number beside the ailment on the third row;
  nothing in the cartridge says what it counts yet, so the port does not draw it. The party cards
  stay on the screen under the sheet — Nintendo's picture of the retail Status screen shows them
  there, over the map — so the port draws them on that page too.
- The retail shop and ATM are cartridge scripts, not port screens. TPT 714's script ($C5:D389) sets the
  shop's flag and calls the shared shop routine at $C5:DECB, which greets the player (the greeting comes from
  the flag dispatchers at $C5:0000, $C5:04C8 and $C5:1700) and then offers "Buy" and "Sell" — the labels are
  inline script text at $C5:DED3, and the Buy path opens the shop's item list with $1A $06 and the shop's id
  (one list script per shop from $C5:D742 on, the items being the seven bytes at $D5:76B2). The ATM is the
  same shape: TPT 1375's script ($C6:2D30) prints "Automatic Teller Machine." and "Please select a
  transaction:" and offers "Withdrawal" and "Deposit" (inline labels at $C6:2D64). A choice option's label is
  inline script text ended by $02 — 498 of them in the cartridge, not one of them a pointer — so the port
  reads them where they stand, and the shop list hands the player's pick back to the script in the argument
  register, which is where retail's shop script reads it from: $C5:E3BC copies it into the working register
  before it prices the item. The shop's flag picks the list script and the
  list script's $1A $06 gives the shop's id: TPT 714's flag $00F9 opens shop 50, whose seven items are the
  bytes at $D5:76B2 + 50 × 7, and the shop ids run to 65.
- The shop's buying half is the script's own work, and the port runs it now. The price check is $1D $14: it
  sets the condition when the cash is *short* of the amount, and the amount is the operand, or the
  price the script has priced when the operand is zero, or the amount in the argument register when there
  is no price yet (which is the ATM's own check on a deposit, $C6:2DAA). That reading is the cartridge's own: the branch it
  guards jumps to the shop's "Without any money, I cannot sell to you.." ($C5:70DB) when the register is
  set, and the same opcode guards the ATM's "You are not allowed to carry more than $99,999." ($C6:2F72).
  The price of an item is $1D $0A (what it costs) and $1D $0B (what the shop pays for it — half the price,
  as Nintendo's guide's item index says), the money moves with $1D $08 and $1D $09, and the item changes
  hands with $1D $0E and $1D $0F, and what an item is worth comes out of the cartridge as well:
  $19 $19 puts what the shop pays for an item in the argument register and $1D $0F takes an item out of a
  character's bag, in the loop the cartridge's own item scripts use ($C5:8597, $C5:8659). The lines the
  player reads are the cartridge's: "The [item]?" ($C5:3134),
  "Which you carry this burden?" ($C5:3144), "No enough cashoooooola. Zocka!" ($C5:3212), "What a happy
  happy surprise. ... You have much junk." ($C5:3259, the bag is full), and on the sell side "You want to
  sell me things?" ($C5:328F) and "[item]? The most us pay that is $[price]. That kay-o on you? Ding!
  Ding!" ($C5:32B3).
- The script's three registers, read off the cartridge's own shop and ATM scripts. The condition a script
  branches on is the *secondary* register: $1B $02 jumps when it is zero and $1B $03 when it is not, and the
  opcodes that answer a question leave their answer there and keep the working register as it was — the
  equality test ($0B), the comparison ($18 $07) and the room check ($1D $03) all do. The shop's own script
  relies on that: it copies the item id out of the argument register into the working register ($C5:E3BC),
  tests the id against 226 and then prices the item in the working register ($C5:E24B), so the id has to
  survive the test; the price of an item ($1D $0A) is the current amount, and the money check ($1D $14)
  compares the cash against that amount. The shop list therefore hands the picked item back in the argument
  register, the amount prompt ($18 $05) hands the amount back in the working register, and the ATM copies
  the amount across with $0D $00 before it checks it against the balance. The balance check ($1D $17) leaves
  the amount by which the request exceeds the balance in the working register, which is the number the ATM's
  "The requested amount is in excess of your account balance." ($C6:2EEF) and "Your account is $[x] in
  excess of your account balance." ($C6:2F49) lines print.
- The ATM's own caps, and one of them is the cartridge's own quirk. The $99,999 limit on what the player may
  carry is $1D $14 with the amount $99,999 ($C6:2E79) and the $100,000 limit on the cash in hand is the same
  opcode with $100,000 ($C6:2EAA); the deposit cap of $9,999,999 is $1D $17 with that amount ($C6:2D93), and
  the cartridge compares it with the *balance* rather than with the amount being deposited, so the machine
  only refuses a deposit once the account already holds $9,999,999. The port keeps that as it stands.
- The overworld command names: the cartridge keeps them in ten-byte slots at $EF:A37A —
  "Talk to", "Goods", "PSI", "Equip", "Check", "Status" — and the port reads them from there, showing
  them in the grid Nintendo's guide pictures (Talk to, PSI and Check down the left column; Goods,
  Equip and Status down the right).
- The status powers of the battle: the cartridge's own name table ($D5:8D7A) holds them at
  "PSI Flash" (5), "Shield" (9), "PSI Shield" (10), "Offense up" (11), "Defense down" (12),
  "Hypnosis" (13), "PSI Magnet" (14), "Paralysis" (15) and "Brainshock" (16), and the gate bytes
  of each ability row say which of Ness, Paula and Poo learns them. The port reads the power's
  condition off that name index and applies what Nintendo's chart of the powers says it does.
- The retail status names: ten of them, in sixteen-byte slots at $C4:5B70 — Unconscious,
  Diamondized, Paralyzed, Nauseous, Poisoned, Sunstroke, Sniffling, Mashroomized, Possessed and
  Homesick — and the equipment labels that follow them at $C4:5C10 ("Stored Goods", "Offense:",
  "Defense:", "Weapon", "Body", "Arms", "Other", "Weapons", "Body", "Arms", "Others", "(Nothing)",
  "None", "To:"). The port names the five ailments it can show from the cartridge; the other five
  are retail's too, but nothing in the port sets them yet.
- The cartridge's own description of every power. Each ability row holds the address of the
  script that describes the power (bytes 11 to 13), and the script is the text the game shows when the power
  is described: Life-Up alpha's reads "@Restores 100 HP to one person." and Shield beta's "Cuts damage in
  half and some of the blocked damage is dealt back to the enemy." A script may point at a string the
  cartridge keeps in bank $C5 (the opcode $08 and a three-byte address) and may call the compressed text
  tables ($15, $16 and $17). The port reads the script at run time and shows the description of the power
  the cursor is on in the overworld's PSI info screen.
- The power shields: the tiers that deal the blocked damage back to the enemy are Shield's beta and omega
  and Psychic Shield's beta and omega, and the cartridge's own text says so — "Cuts damage in half and some
  of the blocked damage is dealt back to the enemy" and "reflects an enemy's PSI attack back at the
  attacker" — while Shield's alpha and sigma only halve the damage. The port deals the blocked damage back.
- PSI Magnet grabs two to eight points of PP: the cartridge's own text, "Grabs 2-8 points of PP from one
  enemy and adds it to your own."
- Heal's four tiers, from the cartridge's own text for the power: alpha "Cures a cold, sunstroke or sleep
  conditions", beta "also cures poisonings, nausea, feeling strange and uncontrollable crying", gamma "also
  cures being diamondized and paralysis" and "It also revives a friend who has become unconscious, though HP
  is not maxed out", omega "it completely maxes out that person's HP when revived".
- Flash and Brain Shock, from the cartridge's own text for the power: Flash alpha "It generates a strong
  flash and can make the enemy start crying uncontrollably, and in some circumstances, feel strange", beta
  "can make the enemy feel strange, become numb, or even be destroyed", gamma "Often, it will destroy an
  enemy in a single strike" and omega "It generates glorious rays that have a high probability of destroying
  all the enemies on the scene in a single strike"; Brain Shock "Makes one enemy feel strange".
- The numbers the retail gives its conditions. The status names table at $C4:5B70 holds ten names in
  sixteen-byte slots — Unconscious, Diamondized, Paralyzed, Nauseous, Poisoned, Sunstroke, Sniffling,
  Mashroomized, Possessed and Homesick — and the retail code that shows one picks the slot the condition's
  number names ($C1:9822: the table's first plus the number less one times sixteen). The port's conditions
  carry those numbers, and the name it shows comes out of the cartridge.
- The retail's own field lines. Life-Up in the field says "@[name] recovered" and, on the line below, the
  hit points restored ($EF:69BA), and the full recovery says "@[name]'s HP are maxed out!" ($EF:69A1). The
  retail's condition lines are in the same bank: "@[name] caught a cold!", "@[name] was diamondized!",
  "@[name]'s body became numb!", "@[name] felt somewhat nauseous...", "@[name] got poisoned!", "@[name]
  began to feel strange!", "@[name] was possessed by a mini-ghost!", "@[name] could not stop crying!",
  "@[name] suddenly could not move!" and "@[name]'s body solidified!" ($EF:6AC7 onwards).
- PSI Teleport: retail only offers a destination the party has already reached (Nintendo's guide),
  and the cartridge records that as an event flag per destination ($D5:789F); the port offers the
  destinations whose flag is set, and the party's arrival in a town sets that town's flag.
- The party card's status names: "Unconscious", "Poisoned", "Sunstroke", "Sniffling" and
  "Mashroomized", read from $C4:5B70 onwards, and the empty goods list's "(Nothing)" ($C4:5C78).
- The party cards along the bottom of the screen: a panel forty by forty-eight pixels inside a frame
  fifty-four wide and sixty-two tall, seven pixels of frame on every side, the frame's rings from the panel
  out a dark line, a grey band, a light band, two white bands, a light band and a grey band, the panel's
  lower right corner dark with the numbers in it, the name in white at the top of the panel in the battle
  font ($C3:F054 entry 2), the HP and PP labels in white in the main font on the same lines as their
  numbers, and each number in three cream boxes seven pixels wide with a dark digit, the value right
  aligned and the boxes it does not reach left blank.
  The row is laid out in the tiles the retail lays it out in: the panel is five tiles wide, the cards
  seven tiles apart, and the row is centred on the screen's middle — the line between tiles 15 and 16 —
  so a row of n cards is 7n - 2 tiles wide and its first panel starts at tile 16 - (7n - 2) / 2. That
  puts one member's card at x=107, two at x=75 and x=131 and three at x=51, x=107 and x=163, with the
  panel's top row at 159 and the active character's card eight pixels higher, and the battle screen and
  the overworld hold the row in the same place. The cards stay on the screen under the Status sheet, as
  Nintendo's picture of the retail Status screen shows them. The colours come from the window flavour's
  own palette (the pink at 10, the cream at 13, the white at 5 and the digits at 15) — which is why the
  guide's screenshot, taken with the Mint flavour, shows a cream band that the Plain flavour has no
  colour for.
- The overworld command window and the cash window under it: the command box's interior runs x=13..108,
  y=14..68, its two columns of three start at x=24 and x=73 with the rows sixteen pixels apart and the cursor
  six pixels left of the chosen command, and the cash window's interior runs x=13..67, y=86..104, the dollars
  in the main font and the cents in the tiny font the cartridge holds at $E1:11F9A, raised and underlined.
  Both were measured from a retail screen.
- The Command Window's cursor: the cartridge keeps each command's column and row in a table at $C3:E964 —
  two bytes per command, Talk to at (0,0), Goods at (6,0), PSI at (0,1), Equip at (6,1), Check at (0,2) and
  Status at (6,2) — so the six commands are two columns of three. The retail menu code ($C1:3D42, the code
  the battle command window uses as well) adds a step for the row and a whole column for the column and
  leaves the cursor where it is when the step would take it off the grid, so the cursor runs down a column,
  crosses to the next one and never wraps round. The port's Command Window moves that way now, and the
  battle command window's cursor no longer wraps either: before, its Down key toggled between the two rows.
- The retail's four kinds of PSI and its own wording for what a power aims at. The cartridge keeps the four
  kinds at $C3:F090 — "Offense", "Recover", "Assist" and "Other" — and the ability table's action code says
  which kind a power is: its low byte is a bit, 1 for offense, 2 for recover, 4 for assist and 8 for other, so
  the damaging powers and the flash are the offense ones, Life-Up, Heal and PSI Magnet the recover ones, the
  shields and the conditions the assist ones and Teleport the other one. The retail's own screen lists the
  powers of the kind it is showing (the code at $C1:BB71 draws the four names as the items of a menu), and
  Nintendo's chart of the powers prints the same four groups (guide pages 127 and 128).
- The target wording, read from the cartridge at $C3:F124: ten words of twenty bytes each, the first five for
  the powers that aim at the enemies — "To enemy", "To one enemy", "to One Enemy", "To row of foes" and "To
  all enemies" — and the last five for the ones that aim at the party — "himself", "To one of us", "to One
  Friend" and "To all of us" twice. The retail code reads the PP table's row for the power and adds twenty
  times its second byte and a hundred times its first byte to the table's first address ($C1:C93F), so the
  Special power reads "To all enemies", PSI Fire "To row of foes", PSI Freeze "To one enemy", Life-Up "To one
  of us" and Teleport "To all of us". PSI Thunder is the one power the retail words by hand, with the table's
  first word, "To enemy" ($C1:C8FD). The label the retail writes the cost with, "PP Cost:", is at $C3:F11C.
- The retail's mark for the level of a power. The cartridge keeps five bytes at $C3:F112 — $8B, $8C,
  $8D, $8E and $8F, one for each of the five levels — and the retail's own list code ($C1:CA06) prints the
  byte after the name of the power. The retail's text printer takes a character code to a glyph the way the
  printer does ($C4:3E6B: the code less $50, masked), so the marks are the places $3B to $3F of the font, and
  the game's own font holds the Greek letters there: α, β, γ, Σ and Ω. The port draws them out of that font
  instead of writing the words, and puts them in a column of their own with the cursor right in front of them,
  the way the retail's PSI menus draw them: the guide's pictures show "Lifeup" and "Healing" with the marks
  in a column at the right of the box and the cursor before the first of them.
  The place of that column was read off Nintendo's two pictures of the retail's own PSI screens (the
  field's PSI page and the PSI info screen), which the guide drew alike: the list box runs from x=99 to
  x=249, the name of a power is written eight pixels inside its left frame at x=107, the cursor's ink
  stands at x=177 and the mark of the level at x=189, seven pixels behind the cursor. The guide's
  pictures are its own drawings, so their scale was pinned on the cartridge's own font instead of on the
  page: the advance of the letters of "Lifeup" is twenty-six pixels and the cash window is sixty-two wide,
  and both agree with the pictures to the pixel. The recording has since settled the PSI info screen, and
  it does not agree with the guide's drawing of it: the retail's PSI info screen stands its list box at
  x=96..247, writes the name of a power at x=104 and puts the mark of the level at x=184, with the
  retail's arrow in front of it at x=178. The guide's figures therefore hold for the field's PSI page,
  which is still unmeasured, and not for the PSI info screen.
- The retail's PSI info screen and its overworld PSI menu, in the shape Nintendo's guide shows them (page 9):
  the character's name and the kind of power in a tab beside it along the top, what the power the cursor is on
  aims at and what it costs in a box on the left, the character's own powers of that kind in a box on the
  right, and the cartridge's own description of the power along the bottom; the overworld's PSI menu shows
  the same two boxes, with the character's name written into the top border of the list box, and it keeps
  the Command Window and the cash window on the screen under them, the way the guide's picture of the field's
  PSI page does. The guide's pictures show the target and the cost of the Special power — "To all enemies"
  and "PP Cost:  10" — and the field menu's "To one of us" and "PP Cost:  5", which are the words the
  cartridge holds. The PSI info screen has since been measured in a recording of the retail game, and the
  recording's screen is the one the port draws now: the guide's shape, at the retail's own places — the
  window of the kinds on the left, the window of the powers on the right, the box of what the power aims at
  and what it costs over the kinds, and the description in a window of its own below them. What is left of
  the guide's shape is the overworld's PSI menu, which no frame of the recording shows.

- The retail's rule about who may wear what. Byte 28 of the item's row is the mask of the party members who
  may use the item: one bit for each character, and bit $80 for the items that may also be used on another
  member. The cartridge's own check is at $C3:EE14 — it reads byte 28 of the row and ANDs it with the
  character's own bit, which it takes from the four-byte table at $C4:58AB (01, 02, 04 and 08, one for
  Ness, Paula, Jeff and Poo). The item's own text agrees: the bat's script calls $C5:6B8E ("@Ness can equip
  this weapon."), the fry pan's $C5:6B97 ("@Paula ..."), the pop gun's $C5:6BA0 ("@Jeff ...") and the Sword
  of Kings' $C5:6BA9 ("@Poo ..."); the Cloak, Bracer and Diadem of Kings name the fourth character, and
  Nintendo's chart of the items says they "can be used only by Poo", the ribbons "only by Paula" and the
  battle items "only by Jeff". The Goods window says nothing at all when the mask refuses the character:
  its own path runs the system script 20, which is empty. The line the cartridge has for an item that was
  not meant for the character is $C7:7E86 ("@<name> tried to equip the <item>. But <item> wasn't meant for
  <name>."), and it belongs to the Equip command's refusal dispatch ($C1:A795), not to the Goods window.
- The retail's medicines. What each one cures is in the item's own script, which the item table points at
  (bytes 35 to 37 of the row): the Wet towel ($C5:4952) "It's great for those times that you get
  sunstroke.", the Refreshing herb ($C5:4979) "It helps when you have been poisoned, or you are feeling
  nauseous. It also has other uses..." and then $C5:6D02 ("colds, sunstroke, falling asleep, uncontrollable
  crying, and feeling strange."), the Secret herb ($C5:49C3) "May revive a friend who is unconscious." with
  the same list and $C5:6D38 ("This is effective when you have paralysis, or you have been diamondized."),
  and the Horn of life ($C5:49FF) "Revives a friend who is unconscious." with the same list; the Cup of
  Lifenoodles ($C5:6892) jumps to the Horn of life's text. Nintendo's chart of the items agrees with all
  of it. The port cures what those texts say, in the field and in a battle.
- The item id travels in both registers. The retail's own item-use dispatcher ($C9:7B6B) swaps the working
  and the argument registers and then copies the argument register back into the working one, so the item id
  is in both of them when the message scripts run; that is why the scripts can name the item before the swap
  and after it.

- The town the party arrives in is the town whose flag the cartridge names. Each of the retail's town entry
  scripts begins by raising that town's event flag ($D1 Onett, $D2 Twoson, $D3 Threed, $D5 Saturn Valley, $D6
  Fourside, $D4 Winters, $D7 Summers, $D9 Scaraba, $D8 Dalaam, $DA Deep Darkness, $DB Tenda Village, $DC
  Underworld, $254 Dusty Dunes), and the PSI Teleport table at $D5:789F names the same flags for the same
  towns. The port's own list of the town scripts was in another order, so arriving in Fourside raised
  Dalaam's flag and the teleport menu offered Dalaam instead of Fourside; the list follows the teleport
  table's order now, and Saturn Valley's script is the area script at $EF:3A2E, which raises $D5 like the
  others.
- The script's dialogue control codes are the engine's own dialogue marks. The cartridge's codes say what
  the retail's text does — a pause, a wait for a button, a paragraph break — and the engine already owns
  what each of those means (`Wol.Engine.World.DialogueTokenKind`: `Pause`, `ConfirmPause`, `Page`,
  `Rate`, `CharacterDelay`, `AutoClose`, `ConfirmWindow`). The interpreter translates each code into the
  matching engine mark as it reads the script, and hands the engine the words and the marks together
  (`TextScriptInterpreter.CurrentDialogue`), so the engine lays the text out and runs the reveal. The
  marks are rebased as the window scrolls, because the engine counts them in the characters of the text
  they lie in. The port's own reading of the cartridge's scripts is unchanged: the same words, in the same
  order, at the same pace.
- The entity movement scripts' commands about an actor are the engine's own actor commands. The cartridge's
  movement scripts say what an actor does — where it is put, how far it moves, how long it waits — and the
  engine already owns the commands for all of that (`Wol.Engine.World`: `ActorPlace`, `ActorGlide`,
  `ActorWait`, and the rest of the actor commands, with `ActorPhysicsState` and `MovementClassSet` for the
  actor's movement). So `EntityScripts` translates the script's command into the engine's command
  (`EntityScripts.ActorCommands`) instead of carrying it out itself, and the port's own handling of those
  commands is gone. The cartridge's own parts stay in the game: the 24-bit script address, the thread
  stack and the cartridge's memory.

## Still different from retail

Ordered by how visible the difference is.

1. **The battle PSI menu lists the real powers, and what each power does now comes from the
   cartridge; the numbers and shapes around it are still the port's.** Retail lists the powers the character
   has *learned*; the port builds that list from the cartridge's own gate bytes — the level at which each of
   Ness, Paula and Poo learns each power — and takes the names from the cartridge's name table and the PP
   costs from its PP table, so the list, its order, its scroll (three lines at a time, the way the retail's
   battle PSI window scrolls) and its costs are the cartridge's. What a power *does* is now read from the cartridge's own
   description of it (the ability's script): Shield's beta and omega tiers are the power shields that deal
   the blocked damage back to the enemy, PSI Magnet grabs two to eight points of PP, Heal's four tiers cure
   the conditions the cartridge's text names and revive the unconscious from gamma on, Flash lays one of the
   conditions its tier names on the enemies and Brain Shock makes them "feel strange". What is still the
   recovery figures are the cartridge's own: each power's own script says what it deals or restores
   ("about 50 points of damage each" for PSI Special alpha, "about 180 points of damage each" for PSI Fire
   beta, "Restores 100 HP to one person." for Lifeup alpha and "Restores 400 HP to everyone." for Lifeup
    omega), and the port uses those figures. What is still the port's own: the odds Flash picks one
    condition from. **The cartridge says what each of the four shields does, and the port does that and
    no more.** The Shield of light (alpha and sigma) is "Protect one/everyone person with the shield of
    light. It reduces the damage caused by an enemy's attack by 50%."; the power shield (beta and omega)
    is "Protects one/everyone person with a power shield. Cuts damage in half and some of the blocked
    damage is dealt back to the enemy."; the psychic shield (alpha and sigma) is "Protects one/everyone
    person with a psychic shield. It blocks an enemy's PSI attack."; and the psychic power shield (beta
    and omega) is "Protects one/everyone person with a psychic power shield. It reflects an enemy's PSI
    attack back at the attacker." So the shield of light and the power shield halve a *physical* hit and
    the power shield gives the blocked damage back, and the two psychic shields stop a *PSI* attack and
    the psychic power shield reflects it — and none of them touches an enemy's defense. ("Decreases the
    Defense of one/every enemy for the duration of the current battle." is the cartridge's own text for
    **Defense Down** ($EF:5603 and $EF:562E), not for the Psychic Shield.) Starstorm's "decreased by 1" of
    an enemy's Psychic Shield strength is still missing.
    **The retail says what the shields did, and the port says it too.** The cartridge holds the battle
    messages for the four shields: "$EF:6F9B" "@<name>'s body was protected by the shield of light!",
    "$EF:6FBE" "@<name>'s shield became stronger!", "$EF:6FD4" "@<name>'s body was protected by the power
    shield!", "$EF:6FF5" "@<name>'s power shield became stronger!", "$EF:700D" "@<name>'s body was protected
    by the psychic shield!", "$EF:7033" "@<name>'s psychic shield became stronger!", "$EF:7051" "@<name>'s
    body was protected by the psychic power shield!", "$EF:707B" "@<name>'s psychic power shield became
    stronger!", "$EF:709A" "@<name>'s shield disappeared!" and "$EF:70FB" "@<name>'s psychic shield made
    <name> disappear!". The port said none of them; it now says the line for a body going behind a shield
    and for a shield that is already there growing stronger, and the line for a shield that goes away when
    it has done its work.
    **The retail's own lines for a recovery are said too.** "$EF:69BA" "@<name> recovered <number> HP!"
    and "$EF:69A2" "@<name>'s HP are maxed out!" — the number is what the retail's own `$1C $0F` prints,
    the working register.
    **The retail's own lines for the conditions a power lays on an enemy are said too.** The cartridge
    holds them: "$EF:69EB" "@<name>'s Offense is up!", "$EF:6A00" "@Defense is down!", "$EF:6B82"
    "@<name> began to feel strange!", "$EF:6BD4" "@<name> suddenly could not move!" and "$EF:6C56"
    "@<name> fell asleep!". The port said none of them; it now says the line for a member whose offense
    is up, the line for an enemy whose defense is down, the line for an enemy that feels strange, the
    line for one that cannot move and the line for one that falls asleep. Hypnosis and Paralysis have
    lines of their own: Hypnosis puts an enemy to sleep and says so, and Paralysis stops it moving.
    The retail's own line for an enemy that wakes up is said too: "$EF:6F55" "@<name> woke up!".
    **The words at the end of two of those lines are the cartridge's own.** "$EF:69EB" and "$EF:6A00" end
    with `$1C $0F`, which the retail's own handler ($C1:56DB) fills from the script's condition, and the
    words are the third compressed table's: word `$9F` is "down" and word `$B8` is " up". The port read
    the working register there and printed a number, so the retail's own lines came out as "Defense is 0!"
    and "Offense is 0!"; the port now prints the cartridge's own words.
   "Single Row" (Fire) and "Single Ally" (Life-Up, Heal,
   Shield, Psychic Shield, Offense Up) have no counterpart in the port's battle, which has neither enemy rows
   nor a choice of ally: Fire reaches every enemy, and a single-ally power reaches the character who used
   it. What each power aims at is the cartridge's own: the PP table's row for the power names the target out
   of the retail's ten target words ($C3:F124), and PSI Fire is "To row of foes", PSI Freeze "To one
   enemy" and PSI Thunder "To enemy", so the port asks the player which enemy Freeze reaches and hits one
   row of foes with Fire. The overworld's PSI info screen now shows the cartridge's own description of the power the cursor is
   on, and it is built the way the retail's own screen is: the kind of power ("Offense", "Recover", "Assist"
   or "Other") in a tab beside the character's name, what the power aims at and what it costs in a box on the
   left — the cartridge's own words, "To all enemies" and "PP Cost:  10" — and the character's own powers of
   that kind in a box on the right, with the left and right buttons changing the kind. What is still the
   port's own there was the way the kind is chosen: the retail draws the four kinds as the items of a menu and
   the guide does not say which button moves them, so the port moved the kind with the up and down buttons
   and used the A button to open the list of the powers.
   **The cartridge says exactly how the retail's battle PSI menu is driven, and the port does it that way
   now.** The menu reads the pad at `$C2:4B64`: the **R button** (`$0010`) is the one that uses the power
   that is chosen — its handler at `$C2:4CD5` reads the number of kinds and then runs the power — the
   **L button** (`$0020`) opens the list window, the **B button** (`$8000`) leaves the menu, the **Y
   button** (`$4000`) puts the power's own cursor back where it was, and the **A button** (`$0080`) takes
   the cursor on to the next power: its handler (`$C2:4C4F`) moves the menu's cursor on through the
   retail's own menu engine and, when the cursor runs off the end of the list, puts it back at the top
   and takes the kind on to the next of the four, wrapping round them. The four directions come from the
   pad that is *held* at `$0069`: **right** (`$0001`) and **left** (`$0002`) change the kind, and **down**
   (`$0004`) and **up** (`$0008`) move the power the cursor is on, stopping at the ends of the list
   rather than running round it.
   **And the menu lists only the kinds the character has powers in.** The code that builds the list is
   at `$C2:4C78`: it reads a *mask* of the kinds at `$33` and, for each bit of that mask, puts the index
   of the kind into `$986F` and counts them into `$98A4`. So a character whose powers are only offensive
   and recoverable has the window of the kinds holding just those two — which is what the recording of
   the retail game shows, while a character with a power of the third kind holds three. The port had
   listed all three kinds whatever powers the character had; it now lists the kinds the character has
   powers in, in the cartridge's own order.
   The world's contracts now pin all of this against the cartridge, and the port does it: the R button
   uses the chosen power, the left and right change the kind, the up and down move the power, and the A
   button takes the cursor on to the next power and, at the end of the kind, steps the kind on.
   The overworld's own PSI page is the list restricted to the
   powers the field can use, and it leaves the Command Window while nobody in the party has a power; it now
   shows the retail's own target and cost as well ("To one of us" and "PP Cost:  5"), and the field's Heal
  expected ones to differ: Nintendo's chart marks Ness for Teleport because the monkey in Deep
   has not reached yet.
2. **The enemy's attacks and the battle's standard lines now say what the cartridge says.** The enemy
   attacks, the party's own attack line, the standing guard message, the escape messages, the prayer,
   the item lines, the encounter texts and the death texts are the cartridge's own scripts (listed above).
   The retail shows the damage of a hit in the hit points window and not in the text, so none of those lines
   carries a number. The enemy that is asleep and the enemy that cannot move are the cartridge's own too:
   the battle action table holds their lines at $EF:838A ("@<enemy> has fallen asleep!") and $EF:83A8
   ("@<enemy> cannot move around!"), and the port reads them out of that table now. **The table's own
   record is twelve bytes: the address of the script that shows the action's message, the address of the
   script that plays its animation, two bytes of flags and the number of the message in the script the
   action shows.** It is at `$D5:7FE0`, and the lines for the conditions a power lays on an enemy are its
   entries 157 to 160 — `$EF:7192` ("@<enemy>'s body is numb and he can't move!"), `$EF:71DF` ("@<enemy>
   has fallen asleep!"), `$EF:71F6` ("@<enemy> cannot move around!") and `$EF:6F0B` ("@<enemy> was able to
   move!") — so the numbness that a power lays and the numbness that wears off are the retail's own two
   lines, and the world's contracts now pin the table's shape, those four entries and the words the
   cartridge's own scripts hold for them. The enemy's idle
   actions are the table's entries 25 to 28 — "fell down!", "is being absentminded.", "is reeling.",
   "is wobbly." — and the port had been making its own line up for them. What the cartridge holds no
   line for at all is a *party* member who is asleep, paralyzed or confused, and a critical hit: the only
   "asleep" wording in the whole ROM is the enemy's, and a critical hit is shown by its damage alone. The
   retail says nothing in those cases and so does the port: a party member who is asleep or homesick simply
   misses the turn, a paralyzed one cannot make a physical attack, and a critical hit lands with the extra
   damage and no word. The two guards for an empty power or item list say nothing either — the retail's own
   menus never let the cursor land on an empty slot, so the player never sees them.
   (The retail's own tips call a critical hit a "SMAAAAASHing hit"; the word is the tips', not the game's.)
   (The retail's own tips call a critical hit a "SMAAAAASHing hit"; the word is the tips', not the game's.)
3. **The battle's command menu is the retail's two columns of three rows now.** The cartridge's own cursor
   grid for it is at `$C3:E964`: `(0,0)`, `(6,0)`, `(0,1)`, `(6,1)`, `(0,2)` and `(6,2)` — two columns of
   three rows, read left to right and then down, the columns six tiles apart. And the recording of the retail
   game shows it: the window's frame runs x=9..110 with its top at row 7 and its bottom at row 54, the two
   columns of commands stand at x=24 and x=72, the rows sixteen pixels apart from row 15, and what is in them
   for a character who leads the party is "Bash" and "PSI" in the first row, "Goods" and "Defend" in the
   second and "Auto Fight" and "Run Away" in the third.
   The port had a **four**-column, two-row grid in a window that ran x=8..175, with the commands in the order
   "Bash", "Goods", "Auto Fight" down the first column and "PSI", "Defend", "Run Away" down the second. So
   the menu was three times as wide as the retail's, its commands were in the wrong places in it, and the
   cursor moved over a grid the cartridge does not have. The port follows the cartridge now: the grid is two
   columns of three rows, the window runs x=9..110 and y=7..68 as the retail's does, and the commands are in
   the retail's places — "Bash" at x=24 with "PSI" at x=72 in the first row, "Goods" and "Defend" in the
   second, and the character's own command with "Run Away" in the third.
   **And the Auto Fight is not one of the six.** It is in the cartridge's own table of names at `$C4:9FE1`, but
   no frame of the recording shows a word as wide as it in the last row's right column, and the retail's own
   grid has six slots and no more, so the Auto Fight is not a command the menu offers.
   The retail's own command names are at `$C4:9FE1`, sixteen bytes a slot — "Bash", "Goods", "Auto Fight",
   "PSI", "Defend", "Pray", "Shoot", "Spy", "Run Away" and "Mirror" — and the port reads them from there.
   **The battle's PSI list is the retail's own window now** (`TextWindow.DrawBattlePsiMenu`). Measured in a
   recording of the retail game at the game's own resolution, the retail's battle PSI menu is **one window
   of the powers**: its frame runs x=11..95 with its top border's white band at row 9 and its bottom band's
   at row 68, the names of the powers of the kind that is chosen are written in it at x=24 and the marks of
   the levels of each of them at x=72 — the Greek letters `α β γ Σ Ω`, which the cartridge's own tier mark
   table gives at `$C3:F112` — the rows sixteen pixels apart from row 15. And while the cursor is on a power
   the retail opens a **second** window beside it, which runs x=99..244 and holds what the power aims at and
   what it costs (the cartridge's own wording at `$C3:F124` and `$C3:F11C`, written at x=105). The bottom
   rolling HP/PP party cards are preserved in both.
   The port had it the other way round: two windows side by side whatever the cursor was on, with the *kinds*
   of power in the left window at x=48 and the *powers* in the right one at x=104 and their marks at x=184.
   So the battle menu was two windows wide where the retail's left window holds the powers, and the retail's
   right window holds the target and the cost where the port's held a list. The world's contracts now pin the
   window and the two columns against the measurement.
   **And the retail's list is three rows deep and scrolls.** The list in the retail's window holds three
   powers and scrolls so that the power the cursor is on is one of them, and the port's did the same: it
   wrote every power of the kind into a window three rows deep, so the powers beyond the third were drawn
   over the window's own bottom border. The world's contracts now check that the list is three rows deep
   for a character with more powers of one kind than fit.
   **And the menu is the retail's one list.** The cartridge's own A button handler (`$C2:4C4F`) takes the
   menu's cursor on to the next item through the retail's own menu engine (`$C4:A67E`) and, when the cursor
   runs off the end of the list, puts it back at the top and steps the kind on — so there is no second state
   of the menu where the cursor stands on a kind and the powers of that kind are shown in a window of their
   own. The port follows it: the menu is one list of the powers, the kind is stepped by the left and right
   buttons and the cursor moved by the up and down ones. Also verified in Wave 6: ROM per-character stat growth rates (`$D5:EA5B`, keeping Jeff at
   0 PP), retail field status damage scripts (`$EF:7768`/`$EF:7787`/`$EF:77B1`/`$EF:77DB`), two-column
   overworld Goods window (`TextWindow.DrawGoodsMenu`), `SingleRow` PSI Fire targeting by enemy type,
   Starstorm Psychic Shield layer strip, and battle Homesickness turn-skip. Also verified in Wave 7:
   bank-only battle prize deposits (`_state.BankMoney`, leaving pocket cash untouched), Franklin badge
   (`Item 1`) lightning reflection, enemy special battle actions (Call for Help / Sow Seeds spawning up
   to 6 foes, Explode / Burst into Flames self-destruct, enemy Lifeup, enemy Psychic Shield, and enemy
   Sleep/Paralysis/Crying/Strange infliction), and Fire/Freeze elemental weakness/resistance scaling.
   Also verified in Wave 8: ROM mortal damage (`$EF:7607`) and Luck dodge (`$EF:763C`) battle scripts,
   Guts 1-HP mortal endurance, player battle status enforcement (`Asleep`, `Paralyzed`, `Crying`,
   `FeelingStrange`), and unified `ExpTable.ApplyLevelUps` + EXP split + present drops on Instant-Win.
   Also verified in Wave 9: ROM `$D5:5000` equipment byte 32 (Poo's Sword/Bracer/Cloak/Diadem of kings),
   byte 33 secondary bonuses (`EffectiveGuts` Gutsy bat +127, `EffectiveSpeed` Rabbit's foot +40,
   `EffectiveLuck` Bracer of kings +35), byte 34 pendant/charm elemental & Paralysis protection bitmasks,
   `TypeBody` in `OverworldMenu.EquippableSlotsFor`, and Red Swirl (`swirlStyle == 2`) enemy ambush opening turns.
   Also verified in Wave 10: ROM `ActionId` dispatch for `TypeBattleItem` (`0x34`) items (Bottle rockets,
   Bombs/Bazookas, Shield killer, Neutralizer, HP-suckers, immobilizers), `Kraken soup` (Item 109) full-HP
   restore, effective Speed/Guts/Luck on `DrawStatusSheet`, and retail post-battle Homesickness trigger on Ness.
   Also verified in Wave 11: ROM Condiment Pairing Table (`$D5:EA77`, 43 rows × 7 bytes) used for both
   field and battle food consumption (e.g. Hamburger + Ketchup = 96 HP, Hamburger + Sugar = 12 HP), and
   rolling PP odometer synchronization for battle PP-restoring items and PSI Magnet. Also verified in
   Wave 12: retail `A`/`B`/`C` letter suffixes for duplicate enemy species in battle, single-enemy target
   picker (`Phase.ChooseTarget`) for offensive battle items as well as PSI, and two-column Left/Right
   cursor navigation in the overworld Goods window. Also verified in Wave 13: ROM-driven reusable battle
   tool detection (`ItemTable.IsReusableBattleItem` via `UseMask & 0x80 == 0`) plus `Counter-PSI unit`
   (159), `Yogurt dispenser` (170), and `Defense shower` (184). Also verified in Wave 14: File Select
   `SoundMode` (`MonoMode` downmix in `SpcSynthesizer.Mix`), smart `AutoFight` ally healing & Jeff `Shoot`,
   50% physical sleep wake-up, and all 8 retail `CommandPray` light outcomes. Also verified in Wave 15:
   enemy death `FinalAction` ($D5:9589 bytes 78–79, e.g. Territorial Oak 65 & Nuclear Reactor Robot 64)
   and live Godot `RetailAudio.MonoMode`. Also verified in Wave 16: retail battle swirl color mapping
   (Green Swirl for player advantage, dark blue for normal, Red Swirl for ambush, Purple Swirl for bosses)
   and live `SoundMode` (`MonoMode`) propagation in `FileSelectScene` and `OverworldScene`. Also verified
   in Wave 17: ROM script opcodes `$1F $71` (teach special PSI Teleport/Starstorm at `$C6:2B0B`/`$C7:E37F`/`$C9:E753`)
   and `$1F $D2`/`$1F $D3` (Your Sanctuary Sound Stone melody recording at `$C6:880E`+).
4. **The confirmation summary's layout** now uses retail's multi-box structure (`TextWindow.DrawNamingConfirm`
   and `NamingScreen.DrawCharacterSprites`): four stacked name boxes on the left with each character's sprite
   walking beside its box, the pet name box at the top right beside King's sprite, the Favorite food and Coolest
   thing wide boxes on the right with their values under the ROM labels (`$C4:C2AC`–`$C4:C2DC`), and the
   "Are you sure?" Yep/Nope box at the bottom. Exact pixel coordinates are measured to align cleanly on 8px
   tiles; the original ROM layout routine itself has not been disassembled.
5. **The windows' frames are drawn with the retail's own shape and colours, but not with the
   cartridge's tiles.** Retail builds its window frames from tiles it holds in the ROM; the cartridge
   keeps no table of the frames' colours either — the retail makes them as it draws a window — so the
   port draws them too. What the port now draws is what the retail draws: measured in a recording of
   the retail game at the game's own resolution, the frame is five pixels wide and every side is the
   same — a dark grey where it meets the scene, a mid grey, the white band, a mid grey and a
   near-black line — with the window's interior black beyond it. The colours are the retail's own
   greys (the white 30, the mid grey 18, the near-black 3), and they are the window's own palette,
   not the file-select window flavour's: the retail's windows in the field are the same greys
   whatever flavour the player has chosen. The overworld command window, the cash window, the
   member's item list and the naming screen's three windows now sit where retail puts them, with the
   retail's frame.
   **The cartridge's own frame tiles are found.** The window frame is drawn from a table of tile
   definitions at `$C4:0E55` — the frame's graphics routine (`$C1:86B1`) loads that address as its tile
   source — and each entry is four bytes: two bytes of tile graphics and two bytes of attributes, the
   low byte of the attributes being the palette and the high byte carrying the flip. So the frames are
   the cartridge's own and the port could draw them from it; what the port draws now is the same shape
   in the same greys, measured pixel for pixel against a recording of the retail game at the game's own
   resolution: a window's top edge is a dark grey (14), a mid grey (149), the white band (236), a mid
   grey (146) and a near-black line (18), in that order from the outside in, and the interior beyond it
   is black. The port's own frame is the same five pixels in the same order.
6. **The money is in cents, and every amount the cartridge hands the game is in dollars.** Retail's cash
   window shows the dollars in the main font and the cents as smaller, raised digits beside them ("$1002"
   and a raised "00"), and the money behind it is a 32-bit count of cents at `$99D4` (its high word at
   `$99D8`) that the cash window divides by 100 to draw the two halves (`$C3:EC51`); the ATM's balance is
   divided by 100 the same way (`$C6:2FC1`). The *amounts*, on the other hand, are in dollars: the item
   table's price field (`$D5:5000`, bytes 26 and 27) holds the Cracked bat's 18, which is the $18 the
   shop's list shows and the $18 the shop's own script says (`$C6:4116`), and the Cheap bracelet's 98,
   which is the $98 of `$C5:707D`; the enemies' prizes (`$D5:9589`, bytes 41 and 42) are dollars too — the
   Diamond Dog's 6968 is $6,968 — and the number the player types into the ATM is in dollars as well
   (the recording shows 1000 taking $25 00 to $1025 00). So the port keeps its money in cents, scales an
   amount when it becomes money, and the cash window and the shop's list draw the dollars with the cents
   as smaller raised digits. Nintendo's guide's $0.18 for the Cracked bat is the guide's own error: the
   retail's own code and the recording both say $18.
7. **PSI Teleport is gated a moment later than retail.** Retail offers a destination only once the
   party has been there — "Teleport to a place where you've previously been" (Nintendo's guide) — and the
   cartridge records that as an event flag per destination ($D5:789F, the flags $00D1 to $00DC and $0254),
   which the town's own entry script raises when the party first arrives there. The port runs the retail's
   own entry script for each town — the script that begins by raising that town's flag — so the flag goes up
   the way the retail's does, and it offers only the destinations whose flag is set. What is still missing is
   the rest of that script, the town's own set-up: it calls into the cartridge's code bank ($A0 to $FF), which
   the installation deliberately does not keep, so the port takes only the part of the script it can reach.
8. **The picture's dither is the cartridge's own, and the port draws it.** The retail does not fade
   the picture's palette in evenly: the palette's colours come into place one after another, so the
   picture's own dither (the picture is drawn with sixteen shades of every colour) shows as a
   per-pixel speckle that resolves into the picture over some 730 frames. The recording shows the
   picture's pixels wearing their neighbours' colours, a pattern that is the same from frame to
   frame, and the picture clean again at the end.
    **The mechanism is found.** The retail's fade engine is `$C4:958E`, and it is reached through
    `$C4:26ED`; the callers are `$C0:F283`, `$C2:6228`, `$C2:65B4`, `$C3:F4E9`, `$C4:9801`,
    `$C4:C5DE`, `$C4:C62A`, `$C4:F5BF` and `$C4:F616`. The engine writes **each palette entry on
    its own counter**, and each entry's colour comes from a **ramp table** of one colour per entry
    (`$C4:95EC` reads `LDA ($20),Y` with `Y` the entry's counter times two). The blend is per
    channel: the ramp colour's red (`AND #$1F`), green (`AND #$00E0`) and blue (`AND #$03E0`) are
    each scaled and combined with the entry's target colour (`$C4:968C` onward, through the engine's
    own multiply at `$C0:A4BF`). The entry's counter jumps ahead by sixteen when it passes the end
    of the table (`$C4:966E`), which is how the sixteen shades of a colour advance in turn.
    **The dither is in the table, and in the picture.** The ramp table the title's own code passes is
    at **`$C7:0002`** (`$C0:F1AF` calls `$C4:96E7`, the wrapper that uses it), and its entries
    **alternate**: the even ones are the picture's own colour and the odd ones are `$00C7`, a dark
    colour. The picture's palette at `$E1:A9B7` has 32 entries — two colours of sixteen shades each
    — and the picture is drawn with a dither of those two. The title's own picture uses the ramp
    table at **`$C7:7644`** (`$C0:F283` passes it), whose entries are the picture's colours.
    **The intro font is a dither too.** The retail's intro font (`$E1:22FA`, the font the opening
    captions are written with) is **two bits a pixel**, and its strokes are colour 3 with the gaps
    inside them colour 2, in a diagonal dither. The port drew the caption's ink in a single colour.
    The port now draws the font's own colours, the caption fades along the retail's ramp table
    (`Palette.BeginRampFade`), and the title fades along the table the title's own code names. The
    caption's band now shows the two dither colours side by side (`$210029` and `$310039` in the
    recording's own resolution), and the title's picture shows the same interleaving.
9. **The attract sequence loops, the way the retail's does.** The retail's attract is a state machine
   (`$C4:DAD2`, its states at `$C4:DB2A`): state 0 is the logos, state 1 the opening picture, state 2 the
   title and states 3 to 10 the demos. Each state finishes by incrementing the state (`$C4:DCAC`) and going
   back to the switch (`$C4:DCB2`), and **the state past the last one goes back to the title**: the switch
   has no case for it, so `$C4:DC7E` jumps to `$C4:DCA7`, which sets the state to 1, and the increment makes
   it 2 — the title. So the title and the demos alternate forever and the logos and the opening are seen
   only the first time. The port restarted the whole sequence from the logos instead, so the player saw
   the logos and the opening over and over. The port now loops on the title, the way the retail does.
10. **Menu feedback that retail does not have.** The overworld's item use now speaks with the
   cartridge's own lines — "@Ness ate the Hamburger.", "@Ness equipped the Cracked bat instead." and the
   rest of the family above, and the bicycle's own lines ($C8:015A, "You know that two people can't ride on one bicycle, so of course three or four people on a bike would be impossible!" and $C8:0131, "Do you want to rent one?") — and the Goods window's own lines are the cartridge's now too: taking an item off a character is $C7:E5A1, "@Ness took the <item> from Ness's stuff.", a bag with no room is $C7:E51C, "@Ness tried to take the <item> from Ness's stuff, but he was already carrying too much stuff.", and a give that has nowhere to go is $C7:E56C, "@Ness tried to add Ness's <item> to Ness's stuff, but there was no room for it." — and the field's  Life-Up line is the cartridge's too ($EF:69BA, "@Ness's HP
   are maxed out!", and "@Ness recovered N HP!" for the rest), with the cartridge's own "@Not enough PP!"
   ($C8:FAAA) when a power has too few points. The items that have a line of their own now say it too: the
   retail's own table of the script each item runs when it is used (**$D5:80FC**, twelve-byte records of
   `01 <flag> <key> 00 <script> 00 <return> 00`, one record per item from the "Broken machine" onwards) gives
   the "Broken" items their lines — the Broken gadget's is $EF:812B, "@<name> started laughing hysterically!",
   the Broken machine's $EF:8109, "@<name> flashed a menacing smile!" — in the field and in a battle alike, and
   the condiments that go with a food have theirs (the Tin of Cocoa's is $EF:8CAC and the Carton of cream's
   $EF:8CC7); the rest go through the retail's battle item-use dispatcher, which picks a line by the item's
   type. What is left of the port's own wording is: "Sound
   Stone (0/8): ...", "Your account is empty!", "No cash on hand!", "Storage
   is full!", "Stored <item>.", "Retrieved <item>.", "(Sold out)", "(Nothing to sell)", "(Bag is empty)",
   "(Nothing stored)", "Store item", "Retrieve item", "Dad (Save)" and
   "THE END?"; retail's screens carry different text. The Equip page's own labels are the cartridge's now
   too: the table at $C4:5C2E holds "Weapon", "Body", "Arms" and "Other" for the four slots, and the
   "None" of an empty slot is at $C4:5C82, right after the "(Nothing)" of an empty list at $C4:5C78. A
   character who is cured is the cartridge's own line too ($EF:6E82): "<name> felt much better!". **The
   cartridge holds a line for every condition it can cure, and each one names the condition it is about** —
   "$EF:6F7D" "<name> was revived!", "$EF:6F39" "<name>'s sunstroke was cured!", "$EF:6EBD" "<name> got
   over the cold!", "$EF:6F0C" "<name> was able to move!", "$EF:6ED2" "<name> finally stopped crying...",
   "$EF:6F65" "<name> was able to concentrate!", "$EF:6F55" "<name> woke up!" and "$EF:6E68" "<name>'s
   numbness is gone!" — and "$EF:6E82" is the one for the nausea and the poison, which the retail says
   nothing more about than that the character feels better. The port says the generic one for all of them
   still, because the cartridge's own *when* for the others has not been found: none of them is named by
   address anywhere in the cartridge, so the retail reaches them from native code that has not been read
   yet. The world's contracts now check the eight lines and the words they hold, so that they are not
   lost. An item that
   must not be thrown away is the cartridge's line as well ($C7:C60B): "@You shouldn't throw the <item>
   away." An item that only the leader may carry is the cartridge's line too ($C7:C6C9): "@<name> is the
   only one who should carry the <item>." An item that
   cannot be used where the player stands is the cartridge's line as well ($C7:7EB7): "<name> tried to use
   the <item>. But <name> could not use the <item> very well." — which is what the Town Map says when
   there is no town to map. The empty goods list is the cartridge's own: the label at
   $C4:5C78 is "(Nothing)", and the port reads it from there for the goods window and the battle's item list. The shop's own
   wording is gone: the shop list only picks an item and hands it to the retail shop script, which does
   the buying and says every line the player reads ("I'm sorry, but you don't have enough money.",
   "Here you go!  Your [item]!", "Do you still want to buy it?"). The last of that kind is the
   ATM, and the player never sees it: the ATM in the world is the cartridge's own script (TPT 1375,
   $C6:2D30), which says everything the port's own ATM menu used to say.
   **The storage is the cartridge's own too, and it is Escargo Express.** The phone directory at
   $D5:7AAE gives Escargo Express its own script, $C6:36E5, and the script is the storage: it says
   "Hello! This is Escargo Express." and "What can I do for you?", and it opens a menu of **"Pick-up"**
   and **"Delivery"** — the two labels are the cartridge's own words, added with `$19 $02` at $C6:3732
   and $C6:373C — and it then asks "You want us to store something for you?" and says "We'll send
   someone over immediately to pick it up." The two other paths are the retail's own as well: the flag
   $02B4 sends it to "Pick up the <Pencil Era>?" and the flag $02B5 to "Deliver the <item>?", each with
   a "Yes"/"No" menu, and the flags $00B4, $00B5, $0285, $01BE, $0286, $0287 and $0288 are the
   player's stored things ($C7:DD8D checks them all). So "Escargo Express" is not only a place name in
   the cartridge ($D5:7AEC): it is the storage, and the port runs its script.
11. **The battle window's frame is the retail's own, but the guide's battle windows are drawn in
   other flavours.** The frame and the interior of every window are now the retail's own greys (see
   item 5), so the battle command window no longer takes the player's window flavour. The guide's
   battle window shows a dark maroon interior and its Poo window an orange frame, which are two
   *other* flavours — the third flavour's colour 15 is exactly the (65,32,74) maroon — so a battle
   screen may take its window palette from the battle rather than from the player's window style.
   The cartridge holds no table of that palette either, and the recording of the retail game shows
   the battle window in the same greys as the overworld windows, so the port keeps the retail's
   greys there too.
12. **The opening picture's colour-added background (background 2) and the HDMA wave distortion**
   are now ported (`WarAgainstGiygasScreen` loads battle background layer 295 from `$CA:DCA1` with
   palette cycling, distortion 114 interlaced HDMA wave, and SNES sub-screen colour addition over BG1,
   verified by `TitleContracts`). Also verified across Waves 1–4: retail 4bpp scrolling checkerboards on
   File Select and Naming Screen (`$CB:D73D`/`$CB:C0CA`/`$CB:CED4`), ROM confirmation strings and King
   sprite, all 5 retail fonts (`$C3:F054`), Peanut window flavor, 7 independent character status groups,
   `$D0:B880` Enemy Placement Group Table, `DoorTable` switches/bit-15 inversion/cross-area queries,
   16-frame 8-way diagonal overworld sprites, all 70 retail shops, ROM-driven `PhoneMenu` scripts &
   Homesickness cure, `ItemTable` `CannotDrop`/`CannotGive` key-item rules, `SaveStorage` v6, battle
   ally targeting (`ChooseAllyTarget`), miss/dodge (`$EF:76C8`/`$EF:76D8`), Poo `Mirror` transformation,
   3-hit Shield/Psychic Shield, rolling PP, `BattleBackgrounds` `cfg[13]` & vertical HDMA distortion,
   and 4-point Gaussian S-DSP / GAIN / 8-tap FIR echo / Pack 0 SFX audio.
13. **The Goods command opens the retail's menu of the item's own commands.** The cartridge builds a menu of
   four commands — Use, Give, Drop and Help, in six-byte slots at $C4:3550 — when the player picks an item out of
   the Goods window ($C1:3699), and Nintendo's guide says the same ("select items and Use, Give, Drop, or get
   Help! about them"). The port reads those four names from the cartridge and opens the same menu. Use is the
   item's own path, and Help runs the item's own script, the one the item's row points at, exactly as the
   cartridge does ($C1:3777). Give opens the retail's own list window ($19 $19), which shows the party's
   members and hands back the one the player picks, and the port opens that same window. Drop runs the
   cartridge's own script ($C7:C63B), which says "@<name> got rid of the <item>.", and the port says what
   the cartridge says. What is still the port's own: the item a drop removes does not stay on the ground for
   the player to pick up again, and the window that lists the member's items — Nintendo's picture of the
   retail Goods screen draws that list as a window of its own with the member's name at the top left and the
   items in two columns, while the port shows a line of names in a plain dialogue box. That picture is cut
   off at the bottom of the page, so whether the party cards stay on the screen while the list is open is
   not known.
14. **The medicines cure what the cartridge's texts say, but three of the retail's conditions have no name
   the port can hold.** The cartridge's words for the conditions are "colds, sunstroke, falling asleep,
   uncontrollable crying, and feeling strange", "being diamondized and paralysis" and the unconsciousness a
   herb wakes. The retail's status screen names ten conditions ($C4:5B70: Unconscious, Diamondized,
   Paralyzed, Nauseous, Poisoned, Sunstroke, Sniffling, Mashroomized, Possessed and Homesick), and the
   port's ten are those. The words of the cartridge's texts that are not among the ten names are "falling
   asleep", "uncontrollable crying" and "feeling strange", which are conditions of a battle only, so no
   medicine reaches them: the Refreshing herb cures the cold, the sunstroke, the poisoning and the nausea,
   and the Secret herb and the Horn of life cure those and the paralysis and the diamondizing as well, and
   wake the unconscious, as Nintendo's chart says. The Horn of life also maxes the hit points of the one it
   brings back; that is a reading of the chart's "completely cures unconsciousness and all other adverse
   conditions", and the cartridge's own text does not say it. **And the retail's own dispatcher for the
   cures is at `$C2:9AEA`**, which is the item-effect dispatcher at `$C2:B280` taking its ninth branch: it
   reads the condition out of the character's record and runs the line that names it, so the port says the
   same line it does (see item 22). The PSI powers' own text names the same
   conditions, and the port's Heal follows it: alpha cures the cold and the sunstroke, beta also the
   poisonings and the nausea, gamma also the diamondizing and the paralysis. Bytes 29 and 30 of the item
   row are the item's **action id**, the cartridge's own identifier for what the item does: the native code
   reads them through the row accessor at `$C2:337C` (which sets the row's offset in `$A97E` and its stride in
   `$A97F`, and reads the row at `$D5:5000 + id * 39`; the family has one accessor for each offset, `$C2:3271`
   for the type at 25, `$C2:3400` for the use mask at 28 and `$C2:333C` for 30). The ids group the items by
   behaviour — `$EF` for the wearable items, `$F0` for the charms, `$F9` for the food, `$01` for the key items,
   and one each for the medicines and the battle items, the Wet towel's being `$95` and the Bottle rocket's
   `$A3` — and the port already keys the battle item effects by them, so this part of the gap is closed.
15. **The Goods window said a line the retail does not say, and the Equip command said only one of its
    two lines.** The Goods window shows the items of the member the player is looking at, and the left and
    right buttons cycle the party, as Nintendo's guide says ("you are able to cycle through the characters
    in your party"), so any member may wear what the item's own mask (byte 28 of its row) allows that
    member to wear. The retail has two lines for a refusal: "$C7:7E34" ("@<name> could not equip the
    <item>. Since there was no alternative, <pronoun> fought with <possessive> previous weapon." — the two
    pronouns are the cartridge's own: the little scripts at $C7:E602 and $C7:E66E pick "he", "she" or "it"
    and "his", "her" or "its") and "$C7:7E86" ("@<name> tried to equip the <item>. But <item> wasn't meant
    for <name>.").
     **The Goods window says neither of them.** The Goods window's own path is `$C1:3FCA`, and it asks the
     mask check (`$C3:EE14`, which reads byte 28 and the character's own bit of it); when the mask refuses
     the character the path runs the **system script 20** (`$C1:14009` loads `#$0014` and calls
     `$C3:E521`, the routine that starts a script by index) — and that script is **empty**. The entry 20 of
     the retail's own script table (`$EE:$3A89`, two bytes an entry, the base `$34DF`, the script in bank
     `$C7`) is `$C7:7FCF`, and `$C7:7FCF` is thirty-two zero bytes. So the retail equips nothing and says
     **nothing at all**: there is no line to dismiss. The port showed "$C7:7E86" there, and now it says
     nothing, the way the retail does.
     **The Equip command says both of them, and it says them in the retail's order.** The retail's Equip
     command is `$C1:AA5D`, and its refusal dispatch is `$C1:A795`. The dispatch asks its own check,
     `$C1:196A`, and when the character may not wear the item it runs the **system script 7** (`$C7:7E86`,
     "@<name> tried to equip the <item>. But <item> wasn't meant for <name>.") and nothing is equipped;
     when the character may wear it, the dispatch goes on to `$C1:AA18`, which runs the **system script 10**
     (`$C7:7ED5`) and then the **system script 5** (`$C7:7E12`, "@<name> equipped the <item> instead.")
     and equips the item. Either way the command ends with the **system script 6** (`$C7:7E34`) at
     `$C1:AAE7`, which is the line that says the character kept the weapon they had. The port ran the system
     script 5 alone; it now runs the system script 6 after it, the way the cartridge does.
     **The check at `$C1:196A` is not the mask check.** It runs the **item's own description script**: the
     item's row holds the script pointer at bytes 35 to 37, the check puts that address at `$BC`
     (`$C1:1AD3`) and jumps to it (`$C0:9279` is `JML $A900$BC`). That is how the retail asks the item's
     own text whether the character may wear it — the `$19` sub-opcodes `$04`, `$08` and `$09` ask the same
     check, and the answer it leaves is read back through `$19 $1F`, which reads `$9D11`.
     **The mask is the list of the members who may wear the item, and the cartridge's own item descriptions
     say so in their own words.** The Cracked bat (id 17, mask `$01`) has the description script `$C5:39C4`,
     and its branch calls `$C5:6B8E`: "@<name> **can equip this** weapon.", with the name from the
     character table `$02 $01` — **Ness**. The Fry pan (id 28, mask `$02`) has the description script
     `$C5:3AE6`, and its branch calls `$C5:6B97`: the same words with `$02 $02` — **Paula**. The Yo-yo
     (id 49, mask `$0F`) has the description script `$C5:3C46`, and its branch says "@A-weapon." with no
     character at all, because anybody may wear it. The port's `CanBeUsedBy` reads byte 28 the same way.
     **The cartridge spells "previous" as "revious".** The word is spliced out of the cartridge's own
     compressed tables as `" re"` (`table 2 $48`) plus `"vious"` (`table 1 $81`), and no entry of any of the
     three tables holds "prev" at all, so "revious" is the original game's own typo and the port now
     says it.
   The path itself is now read in full. The field's code at `$C1:3FCA` calls the mask check, and when the
   mask refuses the character it runs the **text-script index 20** (`$C1:4009` loads `#$0014` and calls
   `$C3:E521`, the routine that starts a script by index), so the refusal is a script and not a line the
   port picks. The same code, when the mask allows the character, calls the cartridge's own **classifier**
   at `$C1:9EE6`, which reads the item's **type byte** (byte 25) and keeps its top two bits: the types
   `$10`, `$11`, `$14`, `$18` and `$1C` — that is, exactly the five wearable types the cartridge has — give
   the group 2, and the field's code only goes on to equip an item when the group is 2. The port reads that
   classifier now (`ItemTable.EquipGroupFor`), and the group's own members are exactly the wearable types
   the port already lists, so the rule the retail follows and the rule the port follows are the same rule.
   **The retail's own "$1D $20" — does the item still have an effect — is now the port's.** The
   dispatcher ($C9:7B6B) asks it before it says the "ate it" line, and the eat line's own tail asks it
   again before it says the item was only taken out. The port had it as a no-op, and it read the item's
   *effect kind* (byte 31) where the retail reads the item's own restore values (bytes 32 and 33): the
   Cookie restores hit points and the Wet towel restores neither, so the retail says the Cookie was
   eaten and the towel was only taken out.
   **The shop's sale now goes through.** The reason the port stopped after the item list was that the
   retail's **$06 is a call, not a jump**: $C1:7987 reads the operand, puts it in the working and
   argument registers, and then runs the call machinery, so the script it runs comes back to the one that
   called it. The shop's own script ($C5:E3BC) is a sequence of calls this way — its greeting runs and
   the Buy/Sell choice comes after it. The port read $06 as a jump, so the shop's script never came back.
   With the call, the shop asks the player before it sells, the way the retail does, and the sale goes
   through on "Yes": the money is taken and exactly one copy of the item lands in the bag. The retail's
   own shop flow is in bank $C5: the entry ($C5:D389) sets the shop's flag and calls the shared routine
   ($C5:DECB), which greets the player from the shop's own table ($C5:50000) and asks "Buy" or "Sell"
   ($C5:DED3); the Buy path ($C5:DF05) opens the shop's list ($C5:D5AB), prices the item ($C5:E3BC) and
   goes on to the buy flow ($C5:E0A9), which asks the player with the retail's own "$1D $02 $02"
   ($C5:E0ED) and then with its own Yes/No ($C5:E18F). The shop's own line for a shop is in the table
   at $C5:0990 and $C5:0A72 — for shop 50, flag $00F9, that is $C5:3172, "@Uhh, that one is $[price].
   What think you about that price... zoom?" — and the question the player answers is the retail's own
   $C7:DD4F ("Yes"/"No").
   **What the charms and the pendants do to the enemy is still the port's own.** The cartridge's own
   line for each says what it did — the Travel charm's is "@Then, something sticky stuck to the enemy!"
   ($C9:7D75), the Great charm's "@Suddenly, some Trout Yogurt was produced!" ($C9:7DA3), the Crystal
   charm's "@Ness took a snake out of the <charm> and threw it!" ($C9:7ED1), the Night pendant's "@Suddenly,
   something unknown burst from the box." ($C9:7D43), the Rain pendant's "@The brightness of Ness's teeth
   made the enemy scared!" ($C9:7EFA) and the Star pendant's "@Yoicks!! Ness turned into a gigantic,
   fire-breathing dragon!" ($C9:7CCA) — and the port now says every one of those lines. The *effect* is
   applied by the cartridge's battle code and not by the script, so the port has no table for it yet:
   the charms all carry the same action id ($00F0), so what each does is told by the item, and the
   table that says so has not been found.
   The cartridge's $02 is still not the port's: $C1:795E adds the opcode to a per-script counter at
   $0006 and calls $C2:0A20, and the script's own record says how long it is — the record's byte 6 is
   the operand's width (the port reads a fixed width per opcode instead) and the record's byte 10 is the
   *kind* of operand. So the retail knows where a script ends from the script's own record, and the port
   does not. **The port's top-level
   $01 is also the retail's own "open the window"** ($C1:7959 hands back the routine at $C1:43C2), while
   the port reads it as a new paragraph line.
   **The retail's scripts are packed, and the end of one is in its own record.** The eat script ($C9:7BAB)
   ends with a conditional jump, and the script that follows it in the ROM ($C9:7BC0) begins with a $03;
   the equip script ($C7:7E12) ends with a $02 and the script after it ($C7:7E34) begins with the same
   preamble. So the port cannot tell where a script ends by looking at the bytes: the cartridge reads
   the script's own record, whose byte 6 is the operand's width and whose byte 10 is the kind of
   operand, and the counter at $0006 is what the $02 opcode advances.
   **Three of the opcodes the shop's flow depends on are the port's own, and they have to be right
   together.** `$0E` loads a byte into the secondary register (the port does this), `$0D $01` copies the
   *secondary* register into the working one (the port copies the argument register), and `$1D $19 <n>`
   is the retail's own "is the menu's cursor before option n?" ($C1:6172) — the retail's cursor ($98A4)
   is zero until a menu opens and one-based after that, and it keeps the place of the last menu that
   was open, and the retail's handler compares it with the operand (or, when the operand names none,
   with the menu's own state). The shop's buy script asks with `$1D $19 $02` at $C5:E0BB — "is the
   cursor on the first of the two options?" — and the cursor is still on "Buy", so the answer is yes
   and the script goes on to the question it asks the player. The port answers "yes" unconditionally,
   which is right at that one place but only by luck: the same opcode is asked elsewhere with a zero
   operand, where the answer depends on the menu's state. With
   the two register changes in place the shop's sell list opens the party's members rather than the
   items, because the sell flow ($C5:E41C, $C5:E499) sets the working register through the `$18 $02`
   and `$18 $05` window routines, which the port implements as no-ops. So the register model — what
   `$18 $xx` does to the registers — has to be right before the shop's flow is.
   **The retail's `$18` is not a sub-opcode family but one opcode with a kind.** `$C1:5384` reads the
   operand byte (except for `$18 $00`, which takes none), puts it in the working and argument registers,
   and then calls the routine that the *kind* names — the kind table is the jump table at `$C4:045D`, whose
   third entry is `$C3:12C2`, the routine the shop's own `$18 $02` and `$18 $05` run. The port reads
   `$18` as a family of sub-opcodes and does the window handling itself, so the shop's sell flow, which
   sets the working register through `$18 $02` and `$18 $05`, never gets the number that names the list.
   **The table of what each item says when it is used holds two kinds of record, and the port read one.**
   The retail's own table ($D5:80FC, twelve bytes an entry) keeps the item's line *wherever it is used* in
   the records that start with $01 — the "Broken" items, the condiments — and the item's line *in a battle*
   in the records that start with $00: the Yo-yo says "@Ness fired the Yo-yo!" ($C9:7DF5), the Slingshot
   "@Ness lashed out with the Slingshot!" ($C9:7E24), the Spectrum beam "@Ness used the Spectrum beam!"
   ($EF:8E3C), and the charms say what they did to the enemy ("@Ness used the Travel charm! @Then,
   something sticky stuck to the enemy!", $C9:7D75). The port read only the first kind, so every one of
   those items said the generic "@Ness used the <item>!" instead; `ItemTable.BattleUseScriptFor` now reads
   the second. **The table of what the charms and the pendants do to the enemy is the cartridge's own.**
   Every record of that table ($D5:80FC, twelve bytes an entry) holds, after the line's own pointer, a
   second pointer: the native routine that applies the item's effect to the enemy. For the charms and the
   pendants that routine is the effect, and the record's second byte says which are which: 2 for the
   charms and 4 for the pendants. The Travel charm's routine ($C2:8CF1) lays the status effect 4 on the
   enemy, the Crystal charm's ($C2:A89D) the effect 5, the Night pendant's ($C2:8B2C) the effects 5 and
   7, and the Sea pendant's ($C2:A507) the effect 4; the shared routine that adds it is at $C2:724A.
   `ItemTable.CharmEffectFor` reads the effect out of the cartridge that way and the battle lays it on
   the enemy, so the port no longer has an effect of its own for the charms. The charm's line is the
   cartridge's ("@Ness used the Travel charm! @Then, something sticky stuck to the enemy!", $C9:7D75). **A weapon used out of the bag now strikes an enemy with it.** The port had no case for
   the weapons at all (the types $10 and $11 — the bats and the guns), so using a Yo-yo in a battle
   consumed the item and said a line but never hit anything; now the player picks the enemy and the
   strike follows the equipped weapon's own rule, the miss rate in the item's row and the offense
   against the enemy's defense.
    **The system script table is found, so the choice among the refusal lines is the cartridge's and not
    the port's.** It is the table at `$EE:$3A89` (two bytes an entry, the base `$34DF`, the script in bank
    `$C7`), and it is the only place in the cartridge whose entries 5, 6 and 7 are `$4933`, `$4955` and
    `$49A7` — the offsets of the three lines the cartridge says when a character wears a thing
    (`$C7:7E12`, `$C7:7E34` and `$C7:7E86`). Its entry 20 is `$C7:7FCF`, and that script is **empty**:
    it is the one the Goods window runs when the item's mask refuses the character, and the retail says
    nothing at all there. Its entry 44 is `$C7:95C1`, the retail's own list-window script.
16. **The battle's item-use dispatcher is not run directly via `$C9:7B6B`**, though the port now matches its
   type/effect branches, honors byte 28 (`CanBeUsedBy`), and routes medicines (`TypeMedicine`) through
   `Phase.ChooseAllyTarget` when multiple party members are active (and `OverworldMenu` similarly routes
   single-ally field PSI and `UseOnOthers` field items through ally target pickers).
   The dispatcher's own branches are read: it opens a choice menu (`$19 $1F`), swaps the registers
   (`$1B $04`), and then picks one of four scripts by testing the working register — `$C9:7C30` ("@<name>
   took the <item> and <name> drank it."), `$C9:7BC4` ("@<name> took the <item>, used it on <target> and
   <name> ate it."), `$C9:7BAB` ("@<name> ate the <item>.") and the fall-through at `$C9:7B8B` ("@<name>
   took the <item> out and …"). The tests it makes are `$0B $02` (the working register equals 2), `$19 $25 $00`
   and `$1D $20`, so **which** branch the retail takes, and therefore which of the four lines it says, is still
   open. The `$1D $20` opcode takes **no** operand — the cartridge's five uses of it (`$C9:7B83`, `$C9:7BC8`,
   `$C9:7C30`, `$C9:7C9D` and `$C9:7CB1`) are each followed straight away by another opcode — and the port was
   reading one byte too many, which shifted every script that used it; the branch at `$C9:7C30` now prints its
   three lines and no stray one. The two `$19` sub-opcodes are in the retail's own dispatch chain: the `$19`
   family is handled at `$C1:7AB6`, which compares the sub-opcode against a table of handlers at `$C1:800C`
   (entries `$00` to `$18`), then `$C1:7DF0` for `$19` to `$1F`, then `$C1:7E47`; `$19 $21` and `$19 $25`
   reach the last of those.
   The dispatcher's first test is now read in full: `$19 $21` reads the item's **kind** from the retail's own
   table at `$D7:B200` (one word per item; the native code keeps three of the word's bits — `$C0:0AA1` ends
   `LDA $D7B200,X : AND #$0007` — and `$C1:80D7` compares the result with 2), and the dispatcher compares the
   working register with 2 to decide whether the item is drunk. The kinds group the items the way the retail
   does: the wearables (the bats, the fry pans, the beams, the teddy bears) are kind 2, the charms and the
   pendants kind 1, the "Broken" items kind 0. The port reads this table now (`ItemTable.KindFor`), but the
   dispatcher's own choice of branch is still the port's own.
   **The dispatcher's branch is by kind and not by type.** The kind and the type are two different tables and
   they do not agree: the nineteen items the use-script table ($D5:80FC) sends to the dispatcher include the
   Minor league bat (item 20), the Great league bat (item 21), the cracked bat (item 22) and the pop gun
   (item 39), and all four are of type `$10` or `$11` — the same type — but their kinds are 2, 2, 0 and 0. So
   the type cannot be what decides the line, and the port, which branches on the type, cannot be choosing the
   retail's line. The dispatcher is a **script** and not native code: `$C9:7B6B` is the item's own script, and
   the cartridge's own words for it are the four the port already has.
   **The dispatcher's branch rule is now read in full.** The script is eleven opcodes long:
   `$19 $1F` opens the item's choice menu, `$1B $04` swaps the registers, `$19 $21 $00` reads the item's kind,
   `$0B $02` tests it, `$1B $03` jumps when the test holds, and so on. The two tests it makes are **both
   unable to pick the line the port thought they picked**:
   - `$19 $21` is the kind lookup, and it leaves **1** in the working register when the kind is 2 and **0**
     otherwise (`$C1:80D7` compares the kind with 2 and sets the register to 1 when they are equal). The
     dispatcher then tests that register with `$0B $02` — and a register that can only be 0 or 1 **never
     matches 2**, so the drink line at `$C9:7C30` is **dead code** and the kind never decides the line.
   - `$19 $25 $00` is not a branch on the item at all: it is the **price lookup**. Its operand `$00` goes to
     `$C1:4EF8`, which reads the item row's price (bytes 26 and 27) into the working register; the operand
     `$01` (`$C1:4F33`) reads the same byte halved, which is the shop's sell price, and the operand `$02`
     (`$C1:7058`) is a different handler altogether.
   What is left is the third test, `$1D $20`, which asks whether the item still has an effect of its own
   (`$C1:80A2`: it reads the item's effect data out of the cartridge's own tables, compares it, and leaves
   the condition saying whether there is one). So the dispatcher says the **"ate it"** line (`$C9:7BAB`)
   when the item still has an effect and the **"took it out"** line (the fall-through at `$C9:7B8B`) when it
   does not — and it never says the drink line. The port now decides the line this way
   (`ItemTable.LineFor`), and an item that has a script of its own in the use-script table ($D5:80FC) says
   it instead — that table is the retail's own answer to what an item says when it is used, so the battle's
   line now comes out of the cartridge and not out of the port's own choice.
   The retail's `$19` family is now read whole, which is what let the branch rule be settled: the family is
   dispatched by a table of twenty-five handlers at `$C1:800C` (the sub-opcodes `$00` to `$18`), then by a
   compare chain at `$C1:7FC0` (`$19` to `$25`), and a sub-opcode outside both falls to the default at
   `$C1:811A`, whose **operand** selects one of fifteen more handlers. So `$19 $25` is two opcodes: the
    sub-opcode `$25` and an operand byte, and the operand is what says *which* handler runs — which is why
    `$19 $25 $00` is the price lookup and `$19 $25 $01` the shop's sell price.
    **The script's own record holds the two registers, and that is why only one of the three tests can
    ever pick a line.** The record keeps the **working register** at `+$17` and the **condition** at `+$1B`:
    `$C1:045D` writes the working register and `$C1:0489` writes the condition, and the branch the
    dispatcher makes (`$1B $03`) reads the condition. All three of the dispatcher's tests end with
    `JSR $045D` and so write the **working** register: `$19 $21` (`$C1:80DC`), `$19 $25 $00` (`$C1:4EF8`)
    and `$1D $20` (`$C1:80A2`). Only `$0B $02` writes the condition, and it is the *first* test — so the
    condition the dispatcher branches on is the one that test left, and nothing afterwards changes it.
    That settles the branch rule exactly: the drink line and the "used it on" line are both **dead code**,
    and what the dispatcher says is the "ate it" line when the item still has an effect and the "took it
    out" line when it does not. The port now decides the line this way (`ItemTable.LineFor`), and the
    price lookup the retail's own `$19 $25` does is the port's too (`ItemTable.PriceForScript`, the item
    row's byte 26 — the row being 39 bytes long, `$C1:4F0F` setting `Y` to `$27` and multiplying the item's
    id by it).
17. **The Equip command's page** now opens a per-slot equipment picker (`Page.EquipSlot`) listing equippable
   bag items for the chosen slot (`Weapons`, `Body`, `Arms`, `Others` from `$C4:5C58`–`$C4:5C77`) plus retail's
   `"None"` (`$C4:5C82`) to unequip, with live Offense/Defense stat preview. Also verified in Wave 5:
   `CommandSpy` elemental weakness and held-present reporting.
18. **The shop's stock is the cartridge's own, and the list window the shop opens over it is the retail's
    own now.** The shop's chatter is the cartridge's own now: the lines the shopkeeper says are in a table at
    $C5:00E1, one entry a line, and each entry is an event flag and the address of the script that says
    it — "Hello. May I help you?", "Hello there!", "Hey dudes! It's summer!", "Hello, may I take your
    order?", "C'mon in!", "Hi! Welcome to my store.", "So, where's your mom and dad?", "We've got some
    really spectacular things!", "We serve water, rice gruel and those sorts of things.", "Welcome,
    welcome! Ach, the heat! Is your body okay?" and eight more. The game sets the flags as the player
    goes about, and the port says the line of the first entry whose flag is set, so the shopkeeper
    greets the player differently depending on where they are. **The table holds two sections, and the
    retail walks them in order.** The record is `06 <flag> <section> <script>`, so the byte the port read
    as a marker is the *section*: the first section has eighteen lines (flags $02–$0F, $44–$46 and $DE)
    and the second has eight ($55–$58, $8D and $DB–$DD). The retail's shop script tries the first
    section and, when no flag in it is set, moves on to the next; the port read only the first, so a
    player whose flags were all in the second section heard nothing. The shop's own script ($C5:E3BC) hands
    the Lucky sandwich over and the port says the line then. The stock itself is the cartridge's own
    too: the shop table at $D5:76B2 (seven items a shop) and the item names at $D5:5000, and the port
    reads both, so the port already shows the shop's real stock in the shop's real order. What this
    entry used to call the department store's stock list — the script at $C5:8000 — is a different
    thing: it opens a window and adds thirteen choices whose labels are not in the retail's usual text
    encoding ("P-TiNStTI", "GtZStTI", "TKSyZyUTI"), but it is not a shop's stock list, and the retail
    never shows it. **The list window the shop opens over the stock is the retail's own.** The cartridge
    says how big it is: the list handler ($C2:7F59) opens the **items to sell** at `$C2:80B9` with a
    height of `$3C` (60) and a width of `$0C` (12 tiles), and the **party's members** at `$C2:80E8` with
    a height of `$2A` (42). The retail's own recording says where the two of them stand: the items to
    sell have their frame's white bands at y=105 and y=212 and their sides at x=130 and x=221, with the
    rows of names from y=112, and the party's members have their bands at y=148 and y=169 with their
    names at y=155. The port drew its list with the plain dialogue window, which is neither the right
    size nor in the right place; it now draws the retail's own list window, with the retail's own frame,
    in the two places the cartridge and the recording give, and it is drawn **over** the dialogue window
    (the recording shows the shopkeeper's line in the dialogue window and the list below it).

19. **The ATM's amount is the script's own line, and the port now writes it that way.** The buying half is
    the retail script's own work and the port runs it: picking an item in the shop takes the money and puts
    the item in the bag, and a player who cannot afford it gets the shop's own "No enough cashoooooola."
    line and keeps their money. The script's registers are the retail's own as well — the item id comes back
    in the argument register, the price of an item is the current amount, and the condition a branch reads is
    the secondary register — so what the script trades is carried in the registers now, not in the
    interpreter. **The shop now asks the player before it sells, the way the retail does.** Two of the
    opcodes the retail's buy script depends on were the port's own, and both were wrong:
    - `$1D $02` is the retail's own "is the thing being bought of the group the operand names?" (its
      handler is `$C1:48AC`): it asks the retail's classifier (`$C1:9EE6`) for the item's group — 1 for
      the food, 2 for the wearables, 3 for the other things and 4 for the medicines and the battle
      items — and the condition says whether that group is the one the operand names. The shop's buy
      script asks with `$1D $02 $02` (`$C5:E0ED`): is the thing being bought a wearable? The port
      read the opcode as a no-op that always answered "no", so the script never reached the question
      and the shop took the money whether the player had agreed to the purchase or not.
    - `$1B $05` and `$1B $06` are the retail's own save and restore of the script's registers (its
      handlers are `$C1:7D36` and `$C1:7D5A`): they put the working register, the argument register
      and the condition aside and put them back. The port read them as "the condition is the working
      register" and "the working register is the condition", which put the item's id in the condition
      where the script had worked out its own answer, and the shop's question (`$C5:E100` →
      `$C5:E18F`, the retail's "@Ness is not be able to equip this.") was never reached.
    The sale also hands the item over once now: the retail's `$1D $0E` (its handler is `$C1:56DB`)
    names the character the operand names, or the one the script's argument register names when the
    operand names none, and a character outside the party gets nothing — so the copy the shop's script
    holds before it asks never reaches the bag, and the sale's own copy is the only one that does.
    The selling half is the retail's own too: the shop's sell flow ($C5:E431) opens
    the retail's list window with "$19 $19 $00 $01", and the **second operand byte is what names the
    list**: zero is the party's members and one is the items to sell. That is how the shared script for
    a gift ($C7:DD15) opens the party and how the shop's sell list ($C5:E441) opens the items. The port
    read the list out of the working register instead, which happened to be right at the shop's one
    place and wrong everywhere else.
    **The ATM's amount is the script's own text.** The ATM's own script ($C6:2D30) writes the amount
    itself: at `$C6:2DDB` the text "  $" and at `$C6:2DDE` the print of the amount (`$1C $0A $00`),
    and the line ends with the text block's own end and a wait for the button. So the amount is a **line
    of the dialogue window**, standing where the dialogue's text stands, with the dollar sign two
    characters before the digits and the digits the amount in dollars. The port drew it as its own
    "$ d d d d d" at a hard-coded place, with a separate underlined cents field that the retail does not
    have, and the line it drew was **wiped every frame** by the session's own redraw of the script's
    dialogue — so the port never actually showed the amount at all. The port now draws the amount the
    script's way: the "  $" and the five digits at the dialogue's text margin, with the retail's own
    cursor under the digit the player is changing, and the dialogue is no longer drawn over it while the
    entry is up.
20. **The opening sequence is the retail's own.** The opening after a New Game is not a meteorite and a
   hand-held pan: it is the retail's three flyovers over the live overworld with the camera running along
   the road, each caption card alone on black in the retail's serif intro font, and then the bedroom the
   party wakes in. Every beat's length, every camera position and every caption's place was measured
   against a recording of the retail game. The recording runs at 29.97 fps and samples the 60 Hz game, so
   it holds about 2.8 game frames per recorded frame; the caption card's fade, fitted against the retail's
   own fade engine ($C4:958E / $C4:26ED), puts the fade at 63 game frames, and the two day's flyovers
   move the camera half a pixel a frame on each axis while the night's moves it three quarters of a pixel
   up. The captions use the cartridge's own caption palette at $CB:CE14 — a black at colour 0 and a grey
   at level 20 at colour 1 — so the card's ink is the retail's grey rather than the window flavour's
   white, and the card's ink lands on the retail's own pixels (every pixel of the retail's ink lies within
   one pixel of the port's, the rest being the recording's own compression noise).
   What is still the port's own: the console's scroll register has a fractional bit the engine does not
   draw, so the camera's position is kept in hundredths of a pixel and the whole-pixel camera is the
   nearest the engine can show; the flyovers therefore drift a pixel or two from the retail's over a
   whole pan.
21. **The retail's PSI screens are the port's now, and the mark that was unexplained is the level's
   own mark.** The two windows, the kinds, the powers of the kind that is chosen, the marks of their levels
   and the arrow are all the retail's, measured in a recording of the retail game at the game's own
   resolution (see the bullet above). The small round mark that stood at x=199 in some rows of the retail's
   list is the β tier's own mark: the retail writes the mark of **every level** the character has learned of
   a power in that power's row, and the marks stand sixteen pixels apart in a column at x=184, so a power
   learned at two levels carries both of them — the α at x=184 and the β at x=200, which is the cartridge's
   main font's '\' glyph, four pixels wide and eight rows of ink. That is why the mark stood at x=199 for
   PSI Fire and PSI Freeze, which the character had learned at two levels, and not for PSI Thunder beside
   them, which it had learned at one. The list is therefore one row for each power and not one row for each
   level, and the power the retail casts is the highest level the character has learned of it.
   The retail's PSI screens have two states, and the recording shows both of them. With the cursor on a kind
   the window of the kinds is full height; with the cursor on a power it is cut down to y=25 and a box opens
   over it — x=8..95, y=23..70 — that says what the power aims at and what it costs ("PP Cost: 5"), and the
   cartridge's own description of the power opens in a window below. The recording shows the cursor moving
   out of the kinds into the list of the powers and back again, though it does not show which button does
   it; the port moves between the two with the A button and the left direction.
    **The PSI info screen — the one the status sheet's own line opens — is the retail's windows too.** It
    stands in a window of its own, and in the top left of it is the window of the powers of the kind that is
    chosen, with the window of what the chosen power aims at and what it costs beside it, and the
    cartridge's own description of the power below them in a window of its own.
    **The overworld's own PSI screen is the retail's now, and the cartridge says what it is.** The field's
    own PSI screen and the battle's are the same screen: the retail writes the marks of the levels of the
    powers in the same column in both of them — the field's own PSI page sets the column at tile `$17` and
    `$18` (`$C4:D9BB`) and the battle's own sets the same two tiles (`$C0:B6DB`), and the two blocks of code
    are byte for byte the same — and both write the names and the marks with the same routine. And the
    recording of the retail game shows them the same too: the field's own PSI page is a window of the powers
    whose frame runs x=9..95, with the names of the powers at x=24 and the marks of the levels of each of
    them at x=72, the rows sixteen pixels apart from y=15, and a window beside it which runs x=99..244 and
    holds what the power aims at and what it costs. The port's own field screen had been a redraw of the
    guide's picture, with the *kinds* of power in the left window at x=48, the powers in the right one at
    x=104 and the marks in a column at x=189 that the cartridge does not use; it now stands in the retail's
    own windows with the names at x=24 and the marks at x=72, and the world contracts check that the mark's
    ink runs from x=72 to x=76, that the name's starts at x=24 and that nothing is left in the old column.
    **And that list is three rows deep too.** The recording shows nothing in the rows below the third row's
    own line in any of the retail's field PSI pages, and the port's list was four rows deep, so the fourth
    power was drawn over the window's own bottom border. The world's contracts now check that as well.
    The window of the powers is the retail's too: its frame runs x=9..95 with its top at row 7 and its bottom
    at row 68, the same window the battle PSI menu uses.
    **And the window beside it holds the target and nothing else.** The retail's field PSI page writes what
    the power aims at in the window at x=99..244, in the rows 18 to 25, and writes no cost there at all: the
    recording shows nothing in the rows below the target's own line in any of its field PSI pages. The port
    had the cost there as well, and it does not now.
   **The retail's field menu is a state machine of ten pages, and the cartridge says how each one is
   entered.** The dispatcher is at `$C4:DB2A`: it reads the page number in `$02` and jumps to that page's
   own code, and the field's own PSI page is the third one (`$C4:DC40`), whose code is the field menu's
   own page code at `$C4:D989`. That page's own **buttons** are at `$C4:DA58`, and the three it tests are
   the B button, the A button and the R button: B and A leave the page and R goes on to the next command.
   None of the four directions is tested there, so the field page is not walked with the direction pad by
   the page's own code — the list is an entity (`$C0:B65F` makes it), and the entity's own script is what
   moves the cursor. **The command window's cursor is a table of the six places it may stand**, at
   `$C3:E964`, two bytes each, the column and the row: `(0,0)`, `(6,0)`, `(0,1)`, `(6,1)`, `(0,2)` and
   `(6,2)` — the retail's grid is two columns of three read left to right and then down, so the row that
   holds "Talk to" also holds "Goods". The cursor moves with the direction pad, which the retail reads from
   the pad that is *held* at `$0069` (up `$0008`, down `$0004`, right `$0001`, left `$0002`), and the pad
   that is *newly pressed* at `$006D` confirms with the A button and the X button (`$00A0`) — the same
   shape the port follows. The world's contracts now pin all of this against the cartridge, so the page
   dispatch, the two marks of the level's column, the three buttons of the field PSI page, the grid of the
   command window's cursor and the six command names (`$EF:A37A`) are all checked against the ROM.
22. **The retail's seven status groups and the message it runs when a status changes are read from the
    cartridge.** A character's conditions are kept in seven groups, one byte each, at `$99EA` to `$99F0` with
    the character's index in Y; the routine that clears them all is at `$C1:D8D0`, and it writes one to each
    of the seven in turn. That is the model the port's own seven status groups follow.
    **And the retail says what a change did.** The routine that restores hit points and reports it is at
    `$C2:7294`, and it ends by running one of three of the cartridge's own battle messages, all loaded in
    the same stretch of code: `$EF:69A1` "<name>'s HP are maxed out!", `$EF:69BA` "<name> recovered
    <number> HP!" and `$EF:7696` "It had no visible effect on <name>!". The choice between them is the
    retail's own: the routine compares the hit points that were restored with the hit points the character
    has left (`$0015` in the actor's record is the most the character has ever had), and says "maxed out"
    when the two are the same, "recovered <number> HP!" when they are not, and "no visible effect" when the
    target had nothing to give back. The world's contracts now pin the seven groups and the three messages
    against the cartridge.
    **And the retail says which condition a cure cured.** The cartridge's dispatcher for the cure lines is
    at `$C2:9AEA`, and it reads the condition out of the character's own record — the body group at `$1D`, the
    mind group at `$1F` and the strange group at `$20` — and runs the line that names it. All ten of those
    lines are loaded in the one stretch of code, so the whole table of them can be read out of the cartridge:
    the seventh condition of the body group is the cold (`$EF:6EBC`, "@<name> got over the cold!"), the
    sixth the sunstroke (`$EF:6F38`, "@<name>'s sunstroke was cured!"), the fifth the poison (`$EF:6E97`,
    "@The poison was removed from <name>'s body!"), the fourth the nausea (`$EF:6E81`, "@<name> felt much
    better!"), the third the numbness (`$EF:6E67`, "@<name>'s numbness is gone!") and the second the
    diamondizing (`$EF:6E4A`, "@<name>'s body returned to normal!"); the first is the one who has fallen,
    and the retail brings that one back instead of saying anything (`$C2:9C85`, and `$EF:6F8E` "It didn't
    work..." when it cannot). The mind group holds the one who is asleep (`$EF:6F54`, "@<name> woke up!") and
    the one who is crying (`$EF:6ED1`, "@<name> finally stopped crying..."), and the strange group holds the
    one who felt strange (`$EF:6F1E`, "@<name> went back to normal!").
    **The port says the same line for the same condition now.** It used to say the generic "$EF:6E81" for
    every cure, so a character whose sunstroke was cured was told they felt much better. The port reads the
    same record the retail reads, picks the same line, and says it after the item's own line — which is the
    order the retail uses: the line for the item first ("@<name> took the <item> and used it on
    <target>.") and the line for the condition after it. The world's contracts now pin the ten lines against
    the cartridge's dispatcher and check that the port picks the same one for the same condition.

