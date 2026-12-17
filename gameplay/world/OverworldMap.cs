// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Wol.Games.EarthBound.Formats;
using Wol.Games.EarthBound.Installation;
using Wol.Games.EarthBound.Video;

namespace Wol.Games.EarthBound.World;

/// <summary>
/// EarthBound's global overworld map (256 × 320 metatiles of 32 × 32 pixels = 8192 × 10240 pixels, divided into
/// 32 × 80 sectors of 256 × 128 pixels). Decodes sector properties ($D7:A800), the 10-bit global tilemap
/// ($C4:2F64 low strips + $D7:5000/$D7:8000 high bits), HAL-compressed drawing tilesets ($EF:105B), metatile
/// arrangements ($EF:10AB), palettes ($EF:10FB), and 8 × 8 collision tables ($EF:117B -> $D8:0000), and renders
/// the visible camera viewport into SNES VRAM BG2 through <see cref="Display"/>.
/// </summary>
public sealed class OverworldMap
{
    public const int WorldTilesX = 256, WorldTilesY = 320;
    public const int WorldWidth = WorldTilesX * 32, WorldHeight = WorldTilesY * 32;
    public const int SectorsX = 32, SectorsY = 80;

    // Retail ROM tables in banks $C4, $D7, $D8, $EF.
    public const int LowStripPointers = 0xC42F64;
    public const int HighBitsLow = 0xD75000;
    public const int HighBitsHigh = 0xD78000;
    public const int SectorProperties = 0xD7A800;
    public const int SectorMusicTable = 0xD7BC00;
    public const int CollisionBase = 0xD80000;
    public const int MapToDrawingTileset = 0xEF101B;
    public const int TilesetGraphicsPointers = 0xEF105B;
    public const int TilesetArrangementPointers = 0xEF10AB;
    public const int MapPalettePointers = 0xEF10FB;
    public const int TilesetCollisionPointers = 0xEF117B;
    public const int AnimatedTilesPointers = 0xEF11CB;
    public const int AnimatedScriptsPointers = 0xEF121B;

    // VRAM layout for Mode 1 overworld: BG2 tiles at $0000..$37FF (896 tiles), 64×32 tilemap at $3800..$3FFF.
    public const int MapTilesVram = 0x0000;
    public const int MapTilemapVram = 0x3800;
    public const int MapPaletteCgramOffset = 0x40; // sub-palettes 2–7 (6 × 32 = 192 bytes)

    // Collision flags in the 8 × 8 subtile collision byte ($D8:0000).
    public const byte CollisionSolid = 0x80;
    public const byte CollisionWater = 0x40;
    public const byte CollisionTrigger = 0x10;

    private sealed class TileAnimGroup
    {
        public int FrameCount;
        public int Delay;
        public int SizeBytes;
        public int SourceOffset;
        public int VramDestWord;
        public int Frame;
        public int Timer;
    }

    private readonly CartridgeRom _rom;
    private readonly int[] _stripAddresses = new int[8];
    private readonly byte[] _tilemapBuffer = new byte[64 * 32 * 2];
    private readonly System.Collections.Generic.List<TileAnimGroup> _animGroups = new();

    private int _loadedDrawingTileset = -1;
    private int _loadedMapTileset = -1;
    private int _loadedPaletteIndex = -1;
    private int _loadedPaletteAddress = -1;
    private byte[] _tilesetGraphics = Array.Empty<byte>();
    private byte[] _metatileArrangements = Array.Empty<byte>();
    private byte[] _animatedTiles = Array.Empty<byte>();
    private int _collisionTableAddress;

    public int LoadedDrawingTileset => _loadedDrawingTileset;
    public int LoadedMapTileset => _loadedMapTileset;
    public int LoadedPaletteIndex => _loadedPaletteIndex;
    public int LoadedPaletteAddress => _loadedPaletteAddress;
    public int AnimatedGroupCount => _animGroups.Count;

    /// <summary>Forces the next <see cref="RenderViewport"/> to re-upload tileset VRAM and palettes (e.g. after a battle).</summary>
    public void InvalidateTileset()
    {
        _loadedDrawingTileset = -1;
        _loadedMapTileset = -1;
        _loadedPaletteIndex = -1;
        _loadedPaletteAddress = -1;
    }

    public OverworldMap(CartridgeRom rom)
    {
        _rom = rom;
        for (int i = 0; i < 8; i++)
            _stripAddresses[i] = ReadPointer24(LowStripPointers + i * 4);
    }

    /// <summary>The sector's map tileset (0–31), drawing tileset (0–19), and palette index (0–7) at pixel position (x, y).</summary>
    public (int MapTileset, int DrawingTileset, int PaletteIndex) SectorAt(int pixelX, int pixelY)
    {
        int sx = Math.Clamp(pixelX >> 8, 0, SectorsX - 1);
        int sy = Math.Clamp(pixelY >> 7, 0, SectorsY - 1);
        byte prop = _rom.From(SectorProperties + sy * SectorsX + sx)[0];
        int mapTileset = prop >> 3;
        int palette = prop & 7;
        var mapEntry = _rom.From(MapToDrawingTileset + mapTileset * 2);
        int drawingTileset = mapEntry[0] | (mapEntry[1] << 8);
        return (mapTileset, drawingTileset, palette);
    }

    /// <summary>Reads the sector's music group byte from $D7:BC00 at world pixel (<paramref name="pixelX"/>, <paramref name="pixelY"/>).</summary>
    public byte SectorMusicAt(int pixelX, int pixelY)
    {
        int sx = Math.Clamp(pixelX >> 8, 0, SectorsX - 1);
        int sy = Math.Clamp(pixelY >> 7, 0, SectorsY - 1);
        return _rom.From(SectorMusicTable + sy * SectorsX + sx)[0];
    }

    /// <summary>
    /// Resolves the retail event-flag-conditional SPC song ID from EarthBound's Area Music Table ($CF:58EF) for
    /// world position (<paramref name="pixelX"/>, <paramref name="pixelY"/>) given <paramref name="state"/>.
    /// </summary>
    public int ResolveSectorMusic(int pixelX, int pixelY, State.GameState? state)
    {
        byte areaIdx = SectorMusicAt(pixelX, pixelY);
        if (areaIdx == 0) return 0;
        var ptrBytes = _rom.From(0xCF58EF + areaIdx * 2);
        int offset = ptrBytes[0] | (ptrBytes[1] << 8);
        if (offset == 0) return 0;

        int addr = 0xCF0000 | offset;
        for (int i = 0; i < 16; i++)
        {
            var entry = _rom.From(addr + i * 4);
            ushort flagWord = (ushort)(entry[0] | (entry[1] << 8));
            int song = entry[2] | (entry[3] << 8);
            if (flagWord == 0) return song;
            if (state != null)
            {
                int flag = flagWord & 0x7FFF;
                bool wantSet = (flagWord & 0x8000) != 0;
                if (state.GetFlag(flag) == wantSet) return song;
            }
        }
        return 0;
    }

    /// <summary>The 10-bit metatile ID (0–1023) at 32 × 32 metatile coordinates (tx, ty).</summary>
    public int MetatileAt(int tx, int ty)
    {
        tx = Math.Clamp(tx, 0, WorldTilesX - 1);
        ty = Math.Clamp(ty, 0, WorldTilesY - 1);
        int y = ((ty >> 3) << 8) | tx;
        int strip = ty & 7;
        int hiBase = (strip & 4) != 0 ? HighBitsHigh : HighBitsLow;
        byte hiByte = _rom.From(hiBase + y)[0];
        int hi = (hiByte >> ((strip & 3) * 2)) & 3;
        byte lo = _rom.From(_stripAddresses[strip] + y)[0];
        return (hi << 8) | lo;
    }

    /// <summary>
    /// Ensures the drawing tileset graphics, metatile arrangements, collision table, and palette for pixel position
    /// (<paramref name="pixelX"/>, <paramref name="pixelY"/>) are loaded into memory and <paramref name="display"/>.
    /// Returns true if the tileset or palette changed.
    /// </summary>
    public bool EnsureSectorLoaded(Display display, int pixelX, int pixelY, State.GameState? state = null)
    {
        var (mapTileset, drawingTileset, paletteIndex) = SectorAt(pixelX, pixelY);
        bool changed = false;

        if (drawingTileset != _loadedDrawingTileset)
        {
            int gfxPtr = ReadPointer24(TilesetGraphicsPointers + drawingTileset * 4);
            int arrPtr = ReadPointer24(TilesetArrangementPointers + drawingTileset * 4);
            _tilesetGraphics = HalCompression.Expand(_rom.From(gfxPtr));
            _metatileArrangements = HalCompression.Expand(_rom.From(arrPtr));
            _collisionTableAddress = ReadPointer24(TilesetCollisionPointers + drawingTileset * 4);
            _loadedDrawingTileset = drawingTileset;

            int uploadLen = Math.Min(_tilesetGraphics.Length, 0x7000); // $0000..$37FF (896 tiles), below BG2 map at $3800
            display.Video.WriteVram(MapTilesVram, 0x80, 0x01, false, _tilesetGraphics, uploadLen);
            LoadTileAnimations(drawingTileset);
            changed = true;
        }

        int palTablePtr = ReadPointer24(MapPalettePointers + mapTileset * 4);
        int palAddr = ResolveEventPalette(palTablePtr + paletteIndex * 192, state);
        if (palAddr != _loadedPaletteAddress)
        {
            var palBytes = _rom.From(palAddr)[..192];
            display.Palette.Write(MapPaletteCgramOffset, palBytes);
            // Backdrop colour 0 is always black in EarthBound (word 0 of sub-palette 2 is an event flag, not a colour).
            display.Palette.Write(0, new byte[] { 0, 0 });
            display.PaletteUpload = Display.UploadAll;
            _loadedMapTileset = mapTileset;
            _loadedPaletteIndex = paletteIndex;
            _loadedPaletteAddress = palAddr;
            changed = true;
        }

        return changed;
    }

    /// <summary>The ROM address of the palette the overworld uses at world pixel (<paramref name="pixelX"/>, <paramref name="pixelY"/>).</summary>
    public int ResolvePaletteAddress(int pixelX, int pixelY, State.GameState? state)
    {
        var (_, _, paletteIndex) = SectorAt(pixelX, pixelY);
        int palTablePtr = ReadPointer24(MapPalettePointers + 0);
        return ResolveEventPalette(palTablePtr + paletteIndex * 192, state);
    }

    /// <summary>
    /// ($C0:0822) Follows EarthBound's event-flag-conditional alternate palette chain (e.g. Onett &amp; Ness's house
    /// at night when flag 422 is clear, switching to daytime automatically when flag 422 is set).
    /// </summary>
    private int ResolveEventPalette(int palAddr, State.GameState? state)
    {
        if (state == null) return palAddr;
        int bank = ReadPointer24(MapPalettePointers) & 0xFF0000;
        for (int hop = 0; hop < 8; hop++)
        {
            var pal = _rom.From(palAddr);
            ushort word0 = (ushort)(pal[0] | (pal[1] << 8));
            if (word0 == 0) break;
            int flag = word0 & 0x7FFF;
            bool wantSet = (word0 & 0x8000) != 0;
            if (state.GetFlag(flag) != wantSet) break;
            ushort altOffset = (ushort)(pal[0x20] | (pal[0x21] << 8));
            if (altOffset == 0) break;
            palAddr = bank | altOffset;
        }
        return palAddr;
    }

    /// <summary>
    /// Renders the 32 × 32 SNES tilemap around camera top-left (<paramref name="cameraX"/>, <paramref name="cameraY"/>)
    /// into BG2 VRAM and updates BG2 hardware scroll offsets.
    /// </summary>
    public void RenderViewport(Display display, int cameraX, int cameraY, State.GameState? state = null)
    {
        cameraX = Math.Clamp(cameraX, 0, WorldWidth - 256);
        cameraY = Math.Clamp(cameraY, 0, WorldHeight - 224);

        int centerX = cameraX + 128;
        int centerY = cameraY + 112;
        EnsureSectorLoaded(display, centerX, centerY, state);

        // EarthBound packs indoor rooms into 128px-tall strips (sectorX >= 24) and distinct indoor sectors (dt >= 10).
        // Mask tiles outside the current room's 128px strip or from neighbouring sectors with a different tileset/palette.
        bool indoorStrip = (centerX >> 8) >= 24;
        var centerSector = SectorAt(centerX, centerY);
        bool indoorTileset = centerSector.DrawingTileset is 10 or 11 or 12 or 14 or 15;
        int stripMinSubY = (centerY >> 7) << 4;
        int stripMaxSubY = stripMinSubY + 16;

        int startSubX = cameraX >> 3;
        int startSubY = cameraY >> 3;

        // Fill 34 columns × 30 rows into the 64×32 SNES tilemap so sub-tile scrolling (cameraX & 7 != 0)
        // never wraps column 32 back onto column 0 and flickers the right edge of the screen.
        for (int dy = 0; dy < 30; dy++)
        {
            int subY = startSubY + dy;
            int ty = subY >> 2;
            int localY = subY & 3;
            int vramRow = subY & 31;
            bool maskedRow = indoorStrip && (subY < stripMinSubY || subY >= stripMaxSubY);

            for (int dx = 0; dx < 34; dx++)
            {
                int subX = startSubX + dx;
                int vramCol = subX & 63;
                int screen = vramCol >> 5;
                bool diffSector = ((subX >> 5) != (centerX >> 8)) || ((subY >> 4) != (centerY >> 7));
                bool maskedCol = (indoorStrip || indoorTileset) && diffSector && SectorAt(subX << 3, subY << 3) != centerSector;
                ushort entry;
                if (maskedRow || maskedCol)
                {
                    entry = 0;
                }
                else
                {
                    int tx = subX >> 2;
                    int localX = subX & 3;
                    int metatile = MetatileAt(tx, ty);
                    entry = GetArrangementWord(metatile, localX, localY);
                }
                int at = (screen * 1024 + vramRow * 32 + (vramCol & 31)) * 2;
                _tilemapBuffer[at] = (byte)entry;
                _tilemapBuffer[at + 1] = (byte)(entry >> 8);
            }
        }

        display.Video.WriteVram(MapTilemapVram, 0x80, 0x01, false, _tilemapBuffer, _tilemapBuffer.Length);
        display.Video.HorizontalScroll[1] = cameraX & 0x1FF;
        display.Video.VerticalScroll[1] = cameraY & 0xFF;
        display.Sprites.Scroll[2] = (ushort)(cameraX & 0x1FF);
        display.Sprites.Scroll[3] = (ushort)(cameraY & 0xFF);
    }

    /// <summary>Advances 60 Hz retail overworld tile animations ($EF:11CB / $EF:121B) and uploads changed frames to BG2 VRAM.</summary>
    public void StepTileAnimations(Display display)
    {
        if (_animGroups.Count == 0 || _animatedTiles.Length == 0) return;
        foreach (var g in _animGroups)
        {
            if (g.FrameCount <= 1 || g.Delay <= 0) continue;
            if (++g.Timer < g.Delay) continue;
            g.Timer = 0;
            g.Frame = (g.Frame + 1) % g.FrameCount;
            int src = g.SourceOffset + g.Frame * g.SizeBytes;
            if (src >= 0 && src + g.SizeBytes <= _animatedTiles.Length && MapTilesVram + g.VramDestWord < 0x3800)
                display.Video.WriteVram(MapTilesVram + g.VramDestWord, 0x80, 0x01, false, _animatedTiles.AsSpan(src, g.SizeBytes), g.SizeBytes);
        }
    }

    private void LoadTileAnimations(int drawingTileset)
    {
        _animGroups.Clear();
        _animatedTiles = Array.Empty<byte>();
        int scriptPtr = ReadPointer24(AnimatedScriptsPointers + drawingTileset * 4);
        int gfxPtr = ReadPointer24(AnimatedTilesPointers + drawingTileset * 4);
        if (scriptPtr < 0xC00000 || gfxPtr < 0xC00000) return;

        var script = _rom.From(scriptPtr);
        int count = script[0];
        if (count == 0 || count > 16) return;

        _animatedTiles = HalCompression.Expand(_rom.From(gfxPtr));
        for (int i = 0; i < count; i++)
        {
            int at = 1 + i * 8;
            int frames = script[at];
            int delay = script[at + 1];
            int size = script[at + 2] | (script[at + 3] << 8);
            int src = script[at + 4] | (script[at + 5] << 8);
            int dst = script[at + 6] | (script[at + 7] << 8);
            if (frames > 0 && size > 0)
                _animGroups.Add(new TileAnimGroup { FrameCount = frames, Delay = delay, SizeBytes = size, SourceOffset = src, VramDestWord = dst });
        }
    }

    /// <summary>Returns the 8 × 8 subtile collision byte at world pixel (<paramref name="pixelX"/>, <paramref name="pixelY"/>).</summary>
    public byte CollisionAt(int pixelX, int pixelY)
    {
        if (pixelX < 0 || pixelX >= WorldWidth || pixelY < 0 || pixelY >= WorldHeight) return CollisionSolid;
        var sector = SectorAt(pixelX, pixelY);
        int tableAddr = sector.DrawingTileset == _loadedDrawingTileset && _collisionTableAddress != 0
            ? _collisionTableAddress
            : ReadPointer24(TilesetCollisionPointers + sector.DrawingTileset * 4);
        if (tableAddr < 0xC00000) return 0;

        int tx = pixelX >> 5;
        int ty = pixelY >> 5;
        int localX = (pixelX >> 3) & 3;
        int localY = (pixelY >> 3) & 3;
        int metatile = MetatileAt(tx, ty);
        var offBytes = _rom.From(tableAddr + metatile * 2);
        int offset = offBytes[0] | (offBytes[1] << 8);
        return _rom.From(CollisionBase + offset + localY * 4 + localX)[0];
    }

    /// <summary>Whether world pixel (<paramref name="pixelX"/>, <paramref name="pixelY"/>) is blocked by solid terrain.</summary>
    public bool IsSolid(int pixelX, int pixelY) => (CollisionAt(pixelX, pixelY) & CollisionSolid) != 0;

    /// <summary>Whether world pixel (<paramref name="pixelX"/>, <paramref name="pixelY"/>) is wadeable water/swamp.</summary>
    public bool IsWater(int pixelX, int pixelY) => (CollisionAt(pixelX, pixelY) & CollisionWater) != 0;

    /// <summary>
    /// Looks up one 16-bit SNES tilemap entry inside a 32 × 32 metatile (4 × 4 of 8 × 8 tiles).
    /// </summary>
    private ushort GetArrangementWord(int metatile, int localX, int localY)
    {
        int offset = (metatile * 16 + localY * 4 + localX) * 2;
        if (offset < 0 || offset + 1 >= _metatileArrangements.Length) return 0;
        return (ushort)(_metatileArrangements[offset] | (_metatileArrangements[offset + 1] << 8));
    }

    private int ReadPointer24(int address)
    {
        var s = _rom.From(address);
        return s[0] | (s[1] << 8) | (s[2] << 16);
    }
}
