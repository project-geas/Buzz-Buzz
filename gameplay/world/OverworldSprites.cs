// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Engine.SNES;
using Wol.Games.EarthBound.Installation;
using Wol.Games.EarthBound.Video;

namespace Wol.Games.EarthBound.World;

/// <summary>
/// Metadata for one EarthBound overworld sprite group decoded from the retail table at $EF:133F.
/// </summary>
public readonly record struct SpriteGroupInfo(
    int Id,
    int WidthTiles,
    int HeightTiles,
    int Palette,
    byte Bank,
    int HeaderAddress,
    byte AnchorY,
    bool HasDiagonals = false);

/// <summary>
/// Decodes EarthBound's retail overworld sprite groups ($EF:133F) and sprite palettes ($C3:0000), uploads their
/// uncompressed 4bpp 8 × 8 tiles into OBJ VRAM ($6000–$7FFF), and writes OAM entries for Ness and visible NPCs.
/// </summary>
public sealed class OverworldSprites
{
    /// <summary>The eight 16-colour overworld OBJ palettes ($C3:0000, 256 bytes -> CGRAM $100).</summary>
    public const int SpritePalettes = 0xC30000;

    /// <summary>The 1-based sprite group pointer table ($EF:133F, 4 bytes per entry; 1 = Ness).</summary>
    public const int SpriteGroupTable = 0xEF133F;

    public const int NessSpriteGroup = 1;
    public const int PajamaNessSpriteGroup = 437;
    public const int ObjVramBase = 0x6000; // word address ($C000 byte address; OBSEL = 3)
    private const int MaxObjTiles = 512;   // 512 OBJ tiles ($6000–$7FFF, 8 × 8 sprites, bit 0 of attr selects high 256)

    private readonly CartridgeRom _rom;
    /// <summary>The sprite groups the cartridge holds and the frames each of them has.</summary>
    private const int SpriteGroupCount = 465;
    private const int FramesPerGroup = 16;

    // The OBJ tile each sprite group's frame was given; -1 when it is not loaded yet.
    private readonly int[] _tileCache = new int[SpriteGroupCount * FramesPerGroup];
    private int _nextTile;
    private int _oamIndex;

    public OverworldSprites(CartridgeRom rom)
    {
        _rom = rom;
        Array.Fill(_tileCache, -1);
    }

    /// <summary>Loads the 8 retail overworld sprite palettes ($C3:0000) into CGRAM $100–$1FF.</summary>
    public void LoadPalettes(Display display)
    {
        display.Palette.Write(0x100, _rom.From(SpritePalettes)[..0x100]);
        display.PaletteUpload = Display.UploadAll;
    }

    /// <summary>Resets the OBJ VRAM tile allocator (e.g. on area transition).</summary>
    public void ClearTileCache()
    {
        Array.Fill(_tileCache, -1);
        _nextTile = 0;
    }

    /// <summary>Reads the header for sprite group <paramref name="groupId"/> (1-based).</summary>
    public SpriteGroupInfo ReadGroup(int groupId)
    {
        if (groupId <= 0 || groupId > 464) return default;
        var ptr = _rom.From(SpriteGroupTable + groupId * 4);
        int addr = ptr[0] | (ptr[1] << 8) | (ptr[2] << 16);
        if (addr < 0xC00000) return default;
        var hdr = _rom.From(addr);
        int heightTiles = Math.Clamp((int)hdr[0], 1, 10);
        int widthTiles = Math.Clamp(hdr[1] >> 4, 1, 8);
        int palette = (hdr[3] >> 1) & 7;
        byte bank = hdr[8];
        byte anchorY = hdr[4];
        // Retail 16-frame (8-way diagonal) sprite groups occupy 41 bytes (9-byte header + 16 × 2-byte frame words),
        // whereas 8-frame (4-cardinal) groups occupy 25 bytes.
        bool hasDiagonals = false;
        for (int nextId = groupId + 1; nextId <= 464; nextId++)
        {
            var nextPtr = _rom.From(SpriteGroupTable + nextId * 4);
            int nextAddr = nextPtr[0] | (nextPtr[1] << 8) | (nextPtr[2] << 16);
            if (nextAddr > addr) { hasDiagonals = (nextAddr - addr) >= 41; break; }
        }
        return new SpriteGroupInfo(groupId, widthTiles, heightTiles, palette, bank, addr, anchorY, hasDiagonals);
    }

    /// <summary>Begins a new frame's OAM sprite list (clears all 128 OAM entries off-screen).</summary>
    public void BeginFrame(SnesVideo video)
    {
        _oamIndex = 0;
        var oam = video.Oam;
        for (int i = 0; i < 128; i++)
        {
            oam[i * 4] = 0;
            oam[i * 4 + 1] = 240; // off-screen Y
            oam[i * 4 + 2] = 0;
            oam[i * 4 + 3] = 0;
        }
        Array.Clear(oam, 512, 32); // high table: all 8 × 8, X high bit = 0
    }

    /// <summary>
    /// Queues one overworld character or NPC sprite from <paramref name="groupId"/> facing <paramref name="direction"/>
    /// (0=Up, 2=Right, 4=Down, 6=Left) with walk animation phase <paramref name="walkFrame"/> (0 or 1) at screen pixel
    /// (<paramref name="screenX"/>, <paramref name="screenY"/>) (bottom-centre anchor).
    /// </summary>
    public void Draw(SnesVideo video, int groupId, int direction, int walkFrame, int screenX, int screenY, int priority = 2, bool submerged = false)
    {
        var info = ReadGroup(groupId);
        if (info.Id == 0 || info.Bank < 0xC0) return;

        // Map 8-direction (0..7) to retail frame pairs: 0=Up(0..1), 2=Right(2..3), 4=Down(4..5), 6=Left(6..7),
        // and for 16-frame groups: 1=UpRight(8..9), 3=DownRight(10..11), 5=DownLeft(12..13), 7=UpLeft(14..15).
        int dirPair = info.HasDiagonals
            ? direction switch
            {
                0 => 0,
                2 => 1,
                4 => 2,
                6 => 3,
                1 => 4,
                3 => 5,
                5 => 6,
                _ => 7,
            }
            : direction switch
            {
                0 => 0,
                1 or 2 or 3 => 1,
                4 => 2,
                _ => 3,
            };
        int frameIndex = dirPair * 2 + (walkFrame & 1);
        var frameBytes = _rom.From(info.HeaderAddress + 9 + frameIndex * 2);
        ushort frameWord = (ushort)(frameBytes[0] | (frameBytes[1] << 8));
        bool flipX = (frameWord & 1) != 0;
        int romOffset = frameWord & 0xFFFC;
        int tileCount = info.WidthTiles * info.HeightTiles;

        int cacheKey = groupId * FramesPerGroup + frameIndex;
        int baseTile = _tileCache[cacheKey];
        if (baseTile < 0)
        {
            if (_nextTile + tileCount > MaxObjTiles)
            {
                // Avoid overwriting VRAM tiles already referenced by earlier OAM sprites this frame.
                if (_oamIndex > 0) return;
                ClearTileCache();
            }
            baseTile = _nextTile;
            _nextTile += tileCount;
            _tileCache[cacheKey] = baseTile;

            int srcAddr = (info.Bank << 16) | romOffset;
            var tiles = _rom.From(srcAddr)[..(tileCount * 32)];
            video.WriteVram(ObjVramBase + baseTile * 16, 0x80, 0x01, false, tiles, tiles.Length);
        }

        int widthPx = info.WidthTiles * 8;
        int heightPx = info.HeightTiles * 8;
        int left = screenX - widthPx / 2;
        int top = (info.AnchorY == 0 ? screenY - 4 : screenY - heightPx) + (submerged && info.HeightTiles >= 2 ? 6 : 0);
        int visibleRows = submerged && info.HeightTiles >= 2 ? info.HeightTiles - 1 : info.HeightTiles;

        if (left + widthPx <= 0 || left >= 256 || top + heightPx <= 0 || top >= 224) return;

        var oam = video.Oam;
        byte attr = (byte)((info.Palette << 1) | ((priority & 3) << 4) | (flipX ? 0x40 : 0));

        for (int ty = 0; ty < visibleRows; ty++)
        {
            for (int tx = 0; tx < info.WidthTiles; tx++)
            {
                if (_oamIndex >= 128) return;
                int drawCol = flipX ? (info.WidthTiles - 1 - tx) : tx;
                int px = left + drawCol * 8;
                int py = top + ty * 8;
                if (px <= -8 || px >= 256 || py <= -8 || py >= 224) continue;

                int i = _oamIndex++;
                int tile = baseTile + ty * info.WidthTiles + tx;
                oam[i * 4] = (byte)(px & 0xFF);
                oam[i * 4 + 1] = (byte)(py & 0xFF);
                oam[i * 4 + 2] = (byte)(tile & 0xFF);
                oam[i * 4 + 3] = (byte)(attr | ((tile >> 8) & 1));
                if (px < 0)
                {
                    oam[512 + (i >> 2)] |= (byte)(1 << ((i & 3) * 2)); // X MSB = 1 for negative X
                }
            }
        }
    }
}
