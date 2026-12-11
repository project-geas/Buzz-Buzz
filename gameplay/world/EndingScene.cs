// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Wol.Games.EarthBound.State;
using Wol.Games.EarthBound.Text;
using Wol.Games.EarthBound.Video;

namespace Wol.Games.EarthBound.World;

/// <summary>
/// Renders EarthBound's ending Cast Roll (walking sprites of Ness, Paula, Jeff, Poo, and King with their live
/// playthrough names in EarthBound's retail serif intro font) followed by the iconic "THE END?" screen.
/// </summary>
public sealed class EndingScene
{
    private readonly GameState _state;
    private readonly OverworldSprites _sprites;
    private readonly TextWindow _window;
    private int _tick;
    private int _phase; // 0 = Cast Roll, 1 = "THE END?"

    public const int SmilesAndTearsSong = 0x5F;

    public bool IsActive { get; private set; }
    public int MusicTrack { get; private set; }

    public EndingScene(GameState state, OverworldSprites sprites, TextWindow window)
    {
        _state = state;
        _sprites = sprites;
        _window = window;
    }

    public void Start(Display display)
    {
        IsActive = true;
        MusicTrack = SmilesAndTearsSong;
        _tick = 0;
        _phase = 0;
        display.Brightness = 0;
        display.StartBrightnessFade(step: 1, period: 1);
        display.MainScreen = 0x11; // BG1 (text) + OBJ (cast sprites) over black backdrop
        display.Video.MainScreen = 0x11;
        display.Video.Cgram[0] = 0;
        display.Video.Cgram[1] = 0;
        _sprites.LoadPalettes(display);
        _sprites.ClearTileCache();
        DrawCast(display);
    }

    public bool StepFrame(Display display, ushort pressed)
    {
        if (!IsActive) return false;
        _tick++;

        if ((pressed & (EarthBoundGame.ButtonA | EarthBoundGame.ButtonStart)) != 0)
        {
            if (_phase == 0)
            {
                _phase = 1;
                _sprites.BeginFrame(display.Video);
                _window.DrawIntroCaption("THE END?");
                return true;
            }
            IsActive = false;
            _window.Clear();
            return false;
        }

        if (_phase == 0)
            DrawCastSprites(display);
        return true;
    }

    private void DrawCast(Display display)
    {
        _window.DrawIntroCaption(
            "CAST",
            "",
            $"{_state.Characters[0].Name}  {_state.Characters[1].Name}  {_state.Characters[2].Name}  {_state.Characters[3].Name}",
            $"and {_state.PetName}");
        DrawCastSprites(display);
    }

    private void DrawCastSprites(Display display)
    {
        _sprites.BeginFrame(display.Video);
        int walk = (_tick >> 4) & 1;
        int[] groups = { 1, 2, 3, 4, 40 }; // Ness, Paula, Jeff, Poo, King
        int startX = 48;
        for (int i = 0; i < groups.Length; i++)
            _sprites.Draw(display.Video, groups[i], GameState.DirectionDown, walk, startX + i * 40, 176);
    }
}
