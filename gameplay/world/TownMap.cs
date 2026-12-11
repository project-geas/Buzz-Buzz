// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Wol.Games.EarthBound.Formats;
using Wol.Games.EarthBound.Installation;
using Wol.Games.EarthBound.State;
using Wol.Games.EarthBound.Video;

namespace Wol.Games.EarthBound.World;

/// <summary>
/// Decodes and renders EarthBound's 6 retail illustrated Town Maps (Onett, Twoson, Threed, Fourside, Summers,
/// Scaraba) directly from the installed cartridge:
/// - $EF:A70F: 3-byte-per-sector table (low nibble = town map ID 1–6, 0 = none; $C4:D274).
/// - $E0:2190: 6-entry 4-byte pointer table to HAL-compressed 0x4840-byte maps
///   (0x0040 BG palettes + 0x0800 32x32 tilemap + 0x4000 512 4bpp tiles; $C4:D553).
/// - $E1:EA50: HAL-compressed Town Map icon sprites; $E1:F1C3: 256-byte OBJ palettes.
/// - $E1:F491: 6-town landmark icon lists; $E1:F44C: OAM sprite lists in bank $E1; $E1:F47A: blink flags ($C4:D43F).
/// </summary>
public sealed class TownMap
{
    public const int SectorTownMapTable = 0xEFA70F;
    public const int MapPointerTable = 0xE02190;
    public const int IconTilesAddress = 0xE1EA50;
    public const int IconPaletteAddress = 0xE1F1C3;
    public const int IconSpriteTable = 0xE1F44C;
    public const int IconBlinkTable = 0xE1F47A;
    public const int LandmarkPointerTable = 0xE1F491;
    public const int MapCount = 6;

    private const int BgTilesVram = 0x0000;
    private const int BgTilemapVram = 0x3800;
    private const int ObjTilesVram = 0x6000;
    private const int PlayerIconType = 17; // $E1:F42E (16x16 blinking player marker)

    private readonly CartridgeRom _rom;
    private int _currentMapIndex = -1;
    private int _blinkTick;

    public int CurrentMapIndex => _currentMapIndex;

    public TownMap(CartridgeRom rom) => _rom = rom;

    /// <summary>
    /// Returns the retail Town Map index (0–5) for world pixel coordinates (<paramref name="worldX"/>,
    /// <paramref name="worldY"/>), or -1 if the sector has no Town Map ($C4:D274).
    /// </summary>
    public int MapIndexAt(int worldX, int worldY)
    {
        int sx = Math.Clamp(worldX >> 8, 0, 31);
        int sy = Math.Clamp(worldY >> 7, 0, 79);
        int sectorIndex = sy * 32 + sx;
        int id = _rom.From(SectorTownMapTable + sectorIndex * 3)[0] & 0x0F;
        return id is >= 1 and <= MapCount ? id - 1 : -1;
    }

    /// <summary>
    /// Decompresses and uploads retail Town Map <paramref name="mapIndex"/> (0–5) into BG2 VRAM/CGRAM and loads
    /// the Town Map icon sprites/palettes into OBJ VRAM/CGRAM.
    /// </summary>
    public bool Load(Display display, int mapIndex, GameState? state = null)
    {
        if (mapIndex < 0 || mapIndex >= MapCount) return false;

        var ptrBytes = _rom.From(MapPointerTable + mapIndex * 4);
        int ptr = ptrBytes[0] | (ptrBytes[1] << 8) | (ptrBytes[2] << 16);
        if (ptr < 0xC00000) return false;

        byte[] data = HalCompression.Expand(_rom.From(ptr));
        if (data.Length < 0x4840) return false;

        // 0x0000..0x003F: 2 BG 16-color palettes (sub-palettes 0 & 1).
        data.AsSpan(0, 0x40).CopyTo(display.Video.Cgram.AsSpan(0x00, 0x40));

        // 0x0040..0x083F: 32x32 BG tilemap (2048 bytes).
        display.Video.WriteVram(BgTilemapVram, 0x80, 0x01, false, data.AsSpan(0x40, 0x800), 0x800);

        // 0x0840..0x483F: 512 4bpp tiles (16384 bytes).
        display.Video.WriteVram(BgTilesVram, 0x80, 0x01, false, data.AsSpan(0x840, 0x4000), 0x4000);

        // Reset BG2 scroll to (0, 0) for full-screen static map display.
        display.Video.HorizontalScroll[1] = 0;
        display.Video.VerticalScroll[1] = 0;
        display.Sprites.Scroll[2] = 0;
        display.Sprites.Scroll[3] = 0;

        // Upload Town Map OBJ icon palettes ($E1:F1C3) and tiles ($E1:EA50).
        var iconPal = _rom.From(IconPaletteAddress)[..0x100];
        iconPal.CopyTo(display.Video.Cgram.AsSpan(0x100, 0x100));
        byte[] iconTiles = HalCompression.Expand(_rom.From(IconTilesAddress));
        int iconBytes = Math.Min(iconTiles.Length, 0x4000);
        display.Video.WriteVram(ObjTilesVram, 0x80, 0x01, false, iconTiles, iconBytes);

        // Retail OBSEL = $03 (8x8 small, 16x16 large, OBJ tiles at $6000; $C4:D5E5).
        display.SetObjects(0x03);

        _currentMapIndex = mapIndex;
        _blinkTick = 0;
        DrawIcons(display, state);
        return true;
    }

    /// <summary>Advances one frame of the Town Map view (blinking landmark &amp; player icons).</summary>
    public void StepFrame(Display display, GameState? state = null)
    {
        _blinkTick++;
        DrawIcons(display, state);
    }

    private void DrawIcons(Display display, GameState? state)
    {
        var oam = display.Video.Oam;
        for (int i = 0; i < 128; i++)
        {
            oam[i * 4] = 0;
            oam[i * 4 + 1] = 240;
            oam[i * 4 + 2] = 0;
            oam[i * 4 + 3] = 0;
        }
        Array.Clear(oam, 512, 32);

        if (_currentMapIndex < 0 || _currentMapIndex >= MapCount) return;

        int oamIdx = 0;
        bool blinkVisible = (_blinkTick % 60) < 40;

        // 1. Draw retail blinking player marker if standing in this town.
        if (state != null && MapIndexAt(state.LeaderX, state.LeaderY) == _currentMapIndex && blinkVisible)
        {
            // Map player's town-relative world position into the 224x192 map interior (16..240, 16..208).
            int px = Math.Clamp(24 + ((state.LeaderX & 0x7FF) * 208) / 2048, 20, 228);
            int py = Math.Clamp(24 + ((state.LeaderY & 0x7FF) * 176) / 2048, 20, 196);
            EmitIconSprite(oam, ref oamIdx, PlayerIconType, px, py);
        }

        // 2. Draw retail event-flag-gated landmark icons from $E1:F491 ($C4:D43F).
        var listPtrBytes = _rom.From(LandmarkPointerTable + _currentMapIndex * 4);
        int listPtr = listPtrBytes[0] | (listPtrBytes[1] << 8) | (listPtrBytes[2] << 16);
        if (listPtr < 0xC00000) return;

        var list = _rom.From(listPtr);
        int at = 0;
        while (at + 4 < list.Length && list[at] != 0xFF && oamIdx < 120)
        {
            int x = list[at];
            int y = list[at + 1];
            int iconType = list[at + 2];
            int rawFlag = list[at + 3] | (list[at + 4] << 8);
            at += 5;

            bool blinks = iconType < 23 && _rom.From(IconBlinkTable + iconType)[0] != 0;
            if (blinks && !blinkVisible) continue;

            if (state != null && rawFlag != 0)
            {
                bool invert = (rawFlag & 0x8000) != 0;
                int flagId = rawFlag & 0x7FFF;
                bool flagVal = flagId != 0 && state.GetFlag(flagId);
                if (flagVal == invert) continue;
            }

            EmitIconSprite(oam, ref oamIdx, iconType, x, y);
        }
    }

    private void EmitIconSprite(byte[] oam, ref int oamIdx, int iconType, int baseX, int baseY)
    {
        if (iconType < 0 || iconType >= 23) return;
        var ptrBytes = _rom.From(IconSpriteTable + iconType * 2);
        int addr = 0xE10000 | ptrBytes[0] | (ptrBytes[1] << 8);
        var entries = _rom.From(addr);
        int at = 0;
        while (at + 4 < entries.Length && oamIdx < 128)
        {
            sbyte dy = (sbyte)entries[at];
            byte tile = entries[at + 1];
            byte attr = entries[at + 2];
            sbyte dx = (sbyte)entries[at + 3];
            byte flags = entries[at + 4];
            at += 5;

            int sx = baseX + dx;
            int sy = baseY + dy;
            if (sx is >= -16 and < 256 && sy is >= -16 and < 224)
            {
                oam[oamIdx * 4] = (byte)(sx & 0xFF);
                oam[oamIdx * 4 + 1] = (byte)(sy & 0xFF);
                oam[oamIdx * 4 + 2] = tile;
                oam[oamIdx * 4 + 3] = attr;
                int hiByte = 512 + (oamIdx >> 2);
                int hiShift = (oamIdx & 3) * 2;
                int xMsb = sx < 0 ? 1 : 0;
                int large = (flags & 0x01) != 0 ? 2 : 0;
                oam[hiByte] |= (byte)((xMsb | large) << hiShift);
                oamIdx++;
            }
            if ((flags & 0x80) != 0) break;
        }
    }
}
