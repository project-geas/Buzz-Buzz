// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Engine.SNES;
using Wol.Games.EarthBound.Formats;
using Wol.Games.EarthBound.Installation;
using Wol.Games.EarthBound.Video;

namespace Wol.Games.EarthBound.Battle;

/// <summary>
/// Decodes EarthBound's HAL-compressed retail enemy battle sprites ($CE:62EE, 5 bytes per entry: 4-byte pointer +
/// size code 1–6) and battle palettes ($CE:6514, 32 bytes each), supporting mixed-species enemy groups by packing
/// each distinct enemy sprite into OBJ VRAM ($6000–$7FFF) with its own OBJ CGRAM palette slot ($100–$1FF).
/// </summary>
public sealed class BattleSprites
{
    public const int SpriteTable = 0xCE62EE;
    public const int PaletteTable = 0xCE6514;
    public const int ObjVramBase = 0x6000;
    private const int MaxObjTiles = 512;

    private readonly record struct LoadedSlot(
        int SpriteId,
        int PaletteIndex,
        int BaseTile,
        int WidthTiles,
        int HeightTiles,
        int ObjPaletteSlot,
        bool[] NonEmptyTiles,
        bool UseLarge16x16);

    private readonly CartridgeRom _rom;
    private readonly List<LoadedSlot> _slots = new();

    public int LoadedWidthPixels => _slots.Count > 0 ? _slots[0].WidthTiles * 8 : 0;
    public int LoadedHeightPixels => _slots.Count > 0 ? _slots[0].HeightTiles * 8 : 0;

    public BattleSprites(CartridgeRom rom) => _rom = rom;

    /// <summary>Loads one battle sprite (1-based) and palette into OBJ slot 0.</summary>
    public bool Load(Display display, int battleSpriteId, int paletteIndex)
    {
        _slots.Clear();
        int nextTile = 0;
        return LoadSlot(display, battleSpriteId, paletteIndex, ref nextTile) >= 0;
    }

    /// <summary>Loads all distinct enemy sprites and palettes for a retail (possibly mixed-species) enemy group.</summary>
    public bool LoadGroup(Display display, IReadOnlyList<EnemyConfig> enemies)
    {
        _slots.Clear();
        int nextTile = 0;
        foreach (var enemy in enemies)
            LoadSlot(display, enemy.BattleSprite, enemy.BattlePalette, ref nextTile);
        return _slots.Count > 0;
    }

    private int LoadSlot(Display display, int battleSpriteId, int paletteIndex, ref int nextTile)
    {
        if (battleSpriteId <= 0 || battleSpriteId > 110) return -1;
        int palIdx = paletteIndex & 31;
        for (int i = 0; i < _slots.Count; i++)
            if (_slots[i].SpriteId == battleSpriteId && _slots[i].PaletteIndex == palIdx)
                return i;

        if (_slots.Count >= 8) return 0;

        var e = _rom.From(SpriteTable + (battleSpriteId - 1) * 5);
        int ptr = e[0] | (e[1] << 8) | (e[2] << 16);
        byte sizeCode = e[4];
        var (wTiles, hTiles) = sizeCode switch
        {
            1 => (4, 4),   // 32 × 32
            2 => (8, 4),   // 64 × 32
            3 => (4, 8),   // 32 × 64
            4 => (8, 8),   // 64 × 64
            5 => (16, 8),  // 128 × 64
            6 => (16, 16), // 128 × 128
            _ => (4, 4),
        };

        int tileCount = wTiles * hTiles;
        if (nextTile + tileCount > MaxObjTiles) return 0;

        var tiles = HalCompression.Expand(_rom.From(ptr));
        int uploadLen = Math.Min(tiles.Length, tileCount * 32);
        bool useLarge16x16 = wTiles == 16 && hTiles == 16;

        byte[] uploadData;
        if (useLarge16x16)
        {
            // Repack 128×128 (4×4 grid of 32×32 blocks) into SNES 16-tile-stride row-major VRAM so 16×16 OAM sprites
            // can draw all 256 tiles in at most 64 OAM entries (well within SNES's 128-entry OAM cap).
            uploadData = new byte[tileCount * 32];
            for (int ty = 0; ty < 16; ty++)
                for (int tx = 0; tx < 16; tx++)
                {
                    int srcTile = ((ty >> 2) * 4 + (tx >> 2)) * 16 + ((ty & 3) << 2) + (tx & 3);
                    int dstTile = ty * 16 + tx;
                    int srcByte = srcTile * 32;
                    if (srcByte + 32 <= uploadLen)
                        Buffer.BlockCopy(tiles, srcByte, uploadData, dstTile * 32, 32);
                }
            uploadLen = uploadData.Length;
        }
        else
        {
            uploadData = tiles;
        }

        display.Video.WriteVram(ObjVramBase + nextTile * 16, 0x80, 0x01, false, uploadData, uploadLen);

        // Precompute non-empty tile mask so transparent 8×8 cells don't consume SNES OAM slots.
        var nonEmpty = new bool[tileCount];
        for (int t = 0; t < tileCount; t++)
        {
            int start = t * 32;
            int end = Math.Min(start + 32, uploadLen);
            for (int b = start; b < end; b++)
                if (uploadData[b] != 0) { nonEmpty[t] = true; break; }
        }

        int objPalSlot = _slots.Count;
        int palOffset = PaletteTable + palIdx * 32;
        display.Palette.Write(0x100 + objPalSlot * 32, _rom.From(palOffset)[..32]);
        display.PaletteUpload = Display.UploadAll;

        _slots.Add(new LoadedSlot(battleSpriteId, palIdx, nextTile, wTiles, hTiles, objPalSlot, nonEmpty, useLarge16x16));
        nextTile += tileCount;
        return objPalSlot;
    }

    /// <summary>Draws all alive enemies in a battle row, each using its own sprite dimensions, tiles, and OBJ palette.</summary>
    public void DrawEnemies(SnesVideo video, IReadOnlyList<EnemyConfig> aliveEnemies, int centerY = 120, int hiddenIndex = -1)
    {
        var oam = video.Oam;
        for (int i = 0; i < 128; i++) oam[i * 4 + 1] = 240;
        Array.Clear(oam, 512, 32);

        if (_slots.Count == 0 || aliveEnemies.Count == 0) return;

        int n = Math.Min(aliveEnemies.Count, 4);
        var resolved = new LoadedSlot[n];
        int totalWidth = 0;
        int maxHeight = 0;
        const int gap = 10;

        for (int i = 0; i < n; i++)
        {
            var slot = FindSlot(aliveEnemies[i].BattleSprite, aliveEnemies[i].BattlePalette);
            resolved[i] = slot;
            totalWidth += slot.WidthTiles * 8;
            if (slot.HeightTiles * 8 > maxHeight) maxHeight = slot.HeightTiles * 8;
        }
        totalWidth += (n - 1) * gap;

        int cursorX = 128 - totalWidth / 2;
        int baselineY = centerY + maxHeight / 2;
        int idx = 0;

        for (int e = 0; e < n && idx < 128; e++)
        {
            var slot = resolved[e];
            if (e == hiddenIndex) { cursorX += slot.WidthTiles * 8 + gap; continue; }
            int left = cursorX;
            int top = baselineY - slot.HeightTiles * 8;
            int blocksX = Math.Max(1, slot.WidthTiles >> 2);
            byte palPriorityAttr = (byte)((slot.ObjPaletteSlot << 1) | (2 << 4)); // above BG2 battle bg, behind high-prio BG1 HUD cards

            if (slot.UseLarge16x16)
            {
                for (int ty = 0; ty < 16 && idx < 128; ty += 2)
                {
                    for (int tx = 0; tx < 16 && idx < 128; tx += 2)
                    {
                        int t00 = ty * 16 + tx;
                        if (!slot.NonEmptyTiles[t00] && !slot.NonEmptyTiles[t00 + 1] &&
                            !slot.NonEmptyTiles[t00 + 16] && !slot.NonEmptyTiles[t00 + 17]) continue;
                        int tile = slot.BaseTile + t00;
                        int px = left + tx * 8;
                        int py = top + ty * 8;
                        if (px > -16 && px < 256 && py > -16 && py < 224)
                        {
                            oam[idx * 4] = (byte)(px & 0xFF);
                            oam[idx * 4 + 1] = (byte)(py & 0xFF);
                            oam[idx * 4 + 2] = (byte)(tile & 0xFF);
                            oam[idx * 4 + 3] = (byte)(palPriorityAttr | ((tile >> 8) & 1));
                            int hiShift = (idx & 3) * 2;
                            oam[512 + (idx >> 2)] |= (byte)(2 << hiShift); // large 16×16 sprite
                            if (px < 0) oam[512 + (idx >> 2)] |= (byte)(1 << hiShift);
                            idx++;
                        }
                    }
                }
                cursorX += slot.WidthTiles * 8 + gap;
                continue;
            }

            for (int ty = 0; ty < slot.HeightTiles && idx < 128; ty++)
            {
                for (int tx = 0; tx < slot.WidthTiles && idx < 128; tx++)
                {
                    // EarthBound stores battle sprites in 32×32-pixel (4×4-tile) blocks, row-major by block then tile.
                    int blockIndex = (ty >> 2) * blocksX + (tx >> 2);
                    int localTile = blockIndex * 16 + ((ty & 3) << 2) + (tx & 3);
                    if (localTile >= slot.NonEmptyTiles.Length || !slot.NonEmptyTiles[localTile]) continue;
                    int tile = slot.BaseTile + localTile;
                    int px = left + tx * 8;
                    int py = top + ty * 8;
                    if (px > -8 && px < 256 && py > -8 && py < 224)
                    {
                        oam[idx * 4] = (byte)(px & 0xFF);
                        oam[idx * 4 + 1] = (byte)(py & 0xFF);
                        oam[idx * 4 + 2] = (byte)(tile & 0xFF);
                        oam[idx * 4 + 3] = (byte)(palPriorityAttr | ((tile >> 8) & 1));
                        if (px < 0) oam[512 + (idx >> 2)] |= (byte)(1 << ((idx & 3) * 2));
                        idx++;
                    }
                }
            }
            cursorX += slot.WidthTiles * 8 + gap;
        }
    }

    /// <summary>Draws <paramref name="count"/> copies of slot 0 centred on screen.</summary>
    public void DrawGroup(SnesVideo video, int count, int centerY = 120)
    {
        if (_slots.Count == 0 || count <= 0) return;
        var list = new List<EnemyConfig>(count);
        for (int i = 0; i < count; i++)
            list.Add(new EnemyConfig { BattleSprite = (ushort)_slots[0].SpriteId, BattlePalette = (byte)_slots[0].PaletteIndex });
        DrawEnemies(video, list, centerY);
    }

    /// <summary>Draws the lead loaded battle sprite centred on screen.</summary>
    public void DrawCentered(SnesVideo video, int centerX = 128, int centerY = 124) => DrawGroup(video, 1, centerY);

    private LoadedSlot FindSlot(int spriteId, int paletteIndex)
    {
        int palIdx = paletteIndex & 31;
        for (int i = 0; i < _slots.Count; i++)
            if (_slots[i].SpriteId == spriteId && _slots[i].PaletteIndex == palIdx)
                return _slots[i];
        return _slots[0];
    }
}
