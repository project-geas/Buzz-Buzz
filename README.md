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

Once installed, the game opens on the start-up logos: Nintendo, APE and HAL Laboratory, each decompressed from the
installed cartridge (the retail compression, written from the decompressor's behaviour) and drawn through wol-engine's
Super NES background layer, with the retail fades (one step every two frames) and holds (180, 120 and 120 frames; a
button during APE's or HAL's hold cuts the sequence short). The decoded logos match retail captures pixel for pixel.
Next: the opening "The War Against Giygas!" screen, then the title and file select.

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
# The decompressor's operations, the logos' fades, holds and skip, and each logo decoded from an installation;
# CAPTURE_DIR receives each logo as raw 256×224 RGBA for comparison with retail captures.
dotnet run --project tests/title/TitleContracts.csproj -c Release -- /path/to/installation [CAPTURE_DIR]
```

```sh
# The logos played by the game, saving the screen at each logo's full brightness.
gamescope --backend headless -w 1024 -h 768 -- godot-dotnet --fixed-fps 60 --audio-driver Dummy --quit-after 1000 --path . -- --install-root=/path/to/installation --capture=/tmp/eb-logos
```
