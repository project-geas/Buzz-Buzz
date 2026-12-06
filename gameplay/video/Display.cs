// SPDX-License-Identifier: AGPL-3.0-only
using System.Collections.Generic;

namespace Wol.Games.EarthBound.Video;

/// <summary>
/// What the game shows the console each frame: screen brightness (INIDISP's shadow, $0D: 0–15, or $80 for a blanked
/// screen) and the CGRAM buffer. The game's code runs as frame iterators (each step is one wait for the next frame,
/// $C0:8756); the vertical blank between frames (<see cref="VerticalBlank"/>) runs the NMI's brightness fade.
/// </summary>
public sealed class Display
{
    public const int Blanked = 0x80;

    /// <summary>INIDISP's shadow: brightness 0–15, or <see cref="Blanked"/>.</summary>
    public int Brightness { get; set; } = Blanked;

    public Palette Palette { get; } = new();

    /// <summary>The palette changed and is to be drawn again ($0030 marks it for the NMI's CGRAM upload).</summary>
    public bool PaletteChanged { get; set; } = true;

    private int _fadeStep, _fadePeriod, _fadeCounter;

    /// <summary>
    /// Starts the NMI's brightness fade ($C0:886C): every <paramref name="period"/> + 1 vertical blanks, brightness moves
    /// by <paramref name="step"/> (signed), until it passes 15 (held at 15) or 0 (blanked).
    /// </summary>
    public void StartBrightnessFade(int step, int period)
    {
        _fadeStep = (sbyte)step;
        _fadePeriod = period;
        _fadeCounter = period;
    }

    /// <summary>The NMI's brightness fade has ended ($0028 is zero).</summary>
    public bool BrightnessFading => _fadeStep != 0;

    /// <summary>One vertical blank: the NMI's brightness fade ($C0:81F7).</summary>
    public void VerticalBlank()
    {
        if (_fadeStep == 0) return;
        if (--_fadeCounter >= 0) return;
        _fadeCounter = _fadePeriod;
        int next = (Brightness & 0x0F) + _fadeStep;
        if (next < 0) { _fadeStep = 0; Brightness = Blanked; return; }
        if (next >= 16) { _fadeStep = 0; Brightness = 15; return; }
        Brightness = next;
    }

    /// <summary>
    /// Fades in ($C0:87CE): brightness from 0 up by <paramref name="step"/>, each level held <paramref name="frames"/>
    /// frames, until the next would reach 15, which is set at once.
    /// </summary>
    public IEnumerable<int> FadeIn(int step, int frames)
    {
        _fadeStep = 0;
        Brightness = 0;
        while (Brightness + step < 15)
        {
            Brightness = (Brightness + step) & 0x8F;
            for (int i = 0; i < frames; i++) yield return 0;
        }
        Brightness = 15;
    }

    /// <summary>
    /// Fades out ($C0:8814): brightness down by <paramref name="step"/>, each level held <paramref name="frames"/>
    /// frames, until it would pass below 0; the screen is then blanked and one frame passes.
    /// </summary>
    public IEnumerable<int> FadeOut(int step, int frames)
    {
        _fadeStep = 0;
        while ((Brightness & 0x80) == 0 && Brightness - step >= 0)
        {
            Brightness = (Brightness - step) & 0x8F;
            for (int i = 0; i < frames; i++) yield return 0;
        }
        Brightness = Blanked;
        yield return 0;
    }
}
