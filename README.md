# Project EarthBound

Project EarthBound is a clean-room runtime for EarthBound on the shared C#
[wol-engine](https://github.com/RakuenSoftware/wol-engine), with independently written code and content read from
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

Not yet ported: the opening picture's colour-added battle background (background 2) and its palette cycling, the
file select and its Settings entry, the opening scene after New Game, and music. Next: the file select, then the
opening scene.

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
