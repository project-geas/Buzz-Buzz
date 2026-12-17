# Project Buzz-Buzz

Project Buzz-Buzz is a clean-room runtime for EarthBound on the open-source C#
[wol-engine-release](https://github.com/RakuenSoftware/wol-engine-release) v1 SDK, with independently written code and content read from
the player's own verified cartridge.

**You need your own US EarthBound cartridge.** On first run the game asks for its ROM image (SFC, SMC with or
without a copier header, or a ZIP holding one), checks it against the retail cartridge, and copies its contents
once. After that the image is not needed again. Without a verified installation the game does not start. Modified,
patched or other-region images are rejected.

## Current state

Cartridge verification and installation are done. The installation keeps every ROM bank byte for byte
(`cartridge/C0.bin` to `EF.bin`, 64 KiB each, named by the CPU bank that addresses it) with `install.json`; each
launch checks the banks against the retail digest.

Once installed, the game plays its start-up and attract sequence, ported from the retail code as frame-by-frame
iterators over one display state (screen brightness with the NMI's brightness fade, and the CGRAM buffer with the
retail fixed-point palette fade):

- The logos: Nintendo, APE and HAL Laboratory, decompressed from the installed cartridge and drawn through
  wol-engine's Super NES background layer, with the retail fades and holds; a press during APE's or HAL's hold cuts
  the sequence short.
- "The War Against Giygas!": the 8-bit picture, brightening over 180 frames, its palette fading in from black over
  480 frames, a hold, the flashes, then a fade to white over 330 frames. The flashes are the game's own entity
  script ($035C), run by the entity-script interpreter: one handler per command, the retail entity and thread
  tables, and the retail routines scripts call registered by address.

The logos, the opening picture and the title screen match retail captures pixel for pixel. The title is the
retail's own script ($0314) with its palette script ($0315) and the nine letter scripts ($0316–$031E), run by the
entity-script interpreter; a press of A, B or Start leaves it for the file select.

The file select screen offers the three save slots (with New Game setup chaining Text Speed, Sound, and Window Style
with live Plain/Mint/Strawberry/Banana palette preview, plus Continue, Copy, Delete, and Set Up on populated slots)
and a Settings entry opening wol-engine's settings dialog. Starting a New Game runs the character naming screen
(reading all 49 retail "Don't Care" presets from $D5:F4CF), plays the opening sequence (the day's two flyovers
over Onett and the night flyover over Ness's house, with the camera running along the road at the retail's own
pace, and the caption cards "The year is 199X", "Onett, a small town in Eagleland" and "<name>'s house" alone on
black in the retail's serif intro font), and enters live overworld play:

- Global overworld map decoder/renderer (32×80 sectors, 256×320 10-bit metatiles, HAL-compressed tilesets and
  arrangements, 60 Hz animated map tiles $EF:11CB/$EF:121B, 8×8 collision, sector music $D7:BC00).
- Retail overworld sprite groups ($EF:133F) and palettes ($C3:0000), party caterpillar trail, TPT NPC placement and
  dialogue interaction ($CF:8985 / $CF:58EF), doors/stairs/escalators/object triggers ($D0:0000 / $CF:0000), and
  overworld enemy spawning & touch encounters ($D0:A400).
- Interactive overworld command menu (Talk, Goods use/equip, PSI Lifeup/Healing/Teleport from $D5:789F, Equip unequip,
  Check, Status with retail EXP curve $D5:8F4D), retail shops ($D5:76B2), ATM banking, and Phone Directory ($D5:7AAE).
- The money is counted in cents, as the retail counts it ($99D4), while every amount the cartridge hands the game — the
  item prices, the enemies' prizes, the scripts' own amounts and the number the player types into the ATM — is in
  dollars; the cash window and the shop's list draw the dollars with the cents as smaller raised digits.
- Text/event control-code script interpreter ($00–$1F, compressed text tables $15–$17, 1024 event flags, retail item/
  enemy/PSI name printing).
- Multi-party / multi-enemy turn-based battle engine (retail enemies $D5:9589, 484 enemy groups $D0:D0B5, HAL-compressed
  enemy battle sprites $CE:62EE, battle backgrounds $CA:DCA1 with palette cycling, bottom rolling HP/PP cards, Bash/PSI/
  Goods/Defend/Auto-Fight/Run, battle music, and retail defeat recovery).
- Live 8-channel N-SPC music sequencer and 32 kHz stereo BRR/S-DSP synthesizer reading EarthBound's 191 songs and 169
  SPC700 packs ($C4:F70A / $C4:F947 / $E6:0000) directly from the cartridge.

Not yet ported: the title picture's colour-added battle background (background 2) and HDMA wave distortion.

## Build

The wol-engine binaries are vendored at `addons/wol_engine` and must include `WolEngine.SNES`. Install the pinned
.NET SDK (see `global.json`) and Godot 4.7.2 .NET (`godot-dotnet`).

```sh
dotnet build
godot-dotnet --headless --editor --import --path . --quit
godot-dotnet --path .
```

To install headlessly: `godot-dotnet --headless --path . -- --install-cartridge=/path/EarthBound.sfc`.
`--install-root=DIR` selects another installation directory (default `user://earthbound`).

## Checks

```sh
# Every image of the genuine cartridge installs as banks $C0–$EF byte for byte; the installation stands without the
# image; patched and truncated images are rejected and keep the installation; damaged installations are refused.
dotnet run --project tests/install/InstallContracts.csproj -c Release -- /path/EarthBound.sfc /tmp/eb-scratch [/path/other-image.smc|.zip …]
```

```sh
# Decompression, the brightness and palette fades, and with an installation the attract sequence's timing, pictures
# and skip; CAPTURE_DIR receives the logos and the opening picture as raw 256×224 RGBA for comparison with retail.
dotnet run --project tests/title/TitleContracts.csproj -c Release -- /path/to/installation [CAPTURE_DIR]
```

```sh
# The attract sequence played by the game, saving the screen at the frames named.
gamescope --backend headless -w 1024 -h 768 -- godot-dotnet --fixed-fps 60 --audio-driver Dummy --quit-after 1900 --path . -- --install-root=/path/to/installation --capture=/tmp/eb-attract --capture-frames=300,1320
```

```sh
# The port against a recording of the retail game: every picture the port wrote is looked up in the
# recording and compared with it pixel by pixel, and the whole attract sequence is matched frame by
# frame. See tools/reference/README.md.
python3 tools/reference/compare.py --reference <recording> --port <capture dir> --out <differences>
python3 tools/reference/compare.py --reference <recording> --start 0 --duration 80 --fps 60.0593 \
    --sequence <frames dir>/attract.frames --out <differences>
```

The recording is a recording of the **retail** game — a longplay or a playthrough of the US cartridge —
and nothing from it is copied into the port: it is only ever looked at. The one used so far is
NintendoComplete's "EarthBound (SNES) Playthrough [Pt. 1 of 2]", which is the US game, eight hours
forty, and covers Onett, Twoson, Threed, Fourside and the road to Summers. The forty-six-hour
Internet Archive longplay of the US game exists but cannot be fetched whole at this machine's
bandwidth, so a shorter English playthrough is used instead and scanned a frame a second.

```sh
# One frame a second of the recording, and the frames of the screens worth looking at.
ffmpeg -nostdin -v error -i <recording> -vf fps=1,scale=256:224 -q:v 5 -f image2 -y frames/f%05d.jpg
# One frame of the recording at its own size, for measuring a window's place on the screen.
ffmpeg -nostdin -v error -ss <seconds> -i <recording> -t 8 -vf fps=5 -q:v 2 -f image2 -y frames/g%04d.jpg

```

Measure a window in the recording at the recording's own size and convert: the recording is 320x240
for the game's 256x224, so a video column is a game column times 1.25 and a video row a game row
times 240/224. The console's first visible line is its line 1, so a background layer's line N is
shown on the visible line N - 1: a window the port draws is compared with the line the code names
for it, plus one.

A window's frame is four pixels wide, and the rings are the same all the way round: a black
outline, a grey band, the white band and a grey line against the black interior. The white band is
the one to measure — the window runs from the pixel before the white band to the pixel after it.

The party cards along the bottom of the screen are laid out in tiles: the panel is five tiles wide,
the cards seven tiles apart, and the row is centred on the screen's middle, so a row of n cards is
7n - 2 tiles wide and its first panel starts at tile 16 - (7n - 2) / 2, the division rounding down.
One member's card is at x=107, two at x=75 and x=131, three at x=51, x=107 and x=163.

The retail's battle command window stands in the top left of the battle screen: its frame runs
x=8..175 and y=7..54, its three columns of commands are at x=24, x=72 and x=112, the two rows are
sixteen pixels apart from y=15, and the acting character's name is written into the top border in
the cartridge's tiny font, its ink in rows 8..13, with the border's line interrupted for it. The
cursor stands six pixels to the left of its command and four pixels below the top of its line, as a
right-pointing triangle three pixels wide and six rows tall that the retail blinks away entirely,
changing every tenth frame.

The retail's PSI screens are two windows side by side, both with their top at row 7 and their
bottom at row 70: the window of the kinds of power runs x=32..95 and lists Offense, Recover and
Assist at x=48 in rows sixteen pixels apart from y=15, and the window of the powers runs x=96..247
and lists the powers of the kind that is chosen at x=104, in three rows sixteen pixels apart from
y=15. The list is one row for each power, and that row carries the mark of every level the character
has learned of it, the marks sixteen pixels apart in a column at x=184, so a power learned at two
levels shows both of them. The arrow of the menu stands six pixels to the left of the line it points
at — x=42 before a kind, x=178 before the marks — and the retail blinks it away entirely.

The menu has two states. With the cursor on a kind the window of the kinds is full height; with the
cursor on a power it is cut down to y=25 and a box opens over it, x=8..95 and y=23..70, that says what
the power aims at and what it costs ("PP Cost: 5"). The PSI info screen the status sheet opens is the
same pair of windows standing in a window of their own, x=8..247 and y=7..150, with the window of the
kinds a row deeper for the fourth kind ("Other"), and with the cartridge's own description of the power
in a window below them, x=8..247 and y=71..150, its text at x=16 in lines sixteen pixels apart from row
79, broken between words, with the continuation of a bulleted line hanging six pixels under the text
after the bullet.

The menu cursor is one mark everywhere the recording shows it: a right-pointing triangle three pixels
wide and six rows tall, standing six pixels to the left of the text and four pixels below the top of
its line. In the battle command window its ink stands at x=18..20 in the rows 19..24, in the PSI
list at x=178..180, and in the shop's list at x=106..108. Where the retail blinks it, nothing at all
is drawn in its place — there is no small dot.

The shop's stock list is a window of its own: it runs x=96..247 and y=7..134, the names of the items
stand at x=112 with their rows sixteen pixels apart from y=15, and the price of each item is written
at the right of the window — the dollars in the main font with their last ink column at x=229, and
the cents as smaller, raised digits at x=233 with a line under them. The cash window stays where the
overworld keeps it, on the left at x=8..71 and y=79..110, and the party cards stay along the bottom.

The number entry the ATM opens is not a window of its own: it is the last line of the dialogue
window, written as "$ d d d d d" with the dollar sign's ink at x=136, the five digits eight pixels apart
from x=146 — the ATM's own limit is 99,999 — and the cents as smaller, raised digits at x=185 with a
line under them. The cursor is a line under the digit being edited, seven pixels wide and two rows
tall, two rows lower than the line under the cents, and it opens on the rightmost digit. What the
player types is in dollars: the recording shows 1000 taking the cash window from "$25 00" to "$1025 00".
