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
launch checks the banks against the retail digest. Next: the title.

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
