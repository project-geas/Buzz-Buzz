// SPDX-License-Identifier: AGPL-3.0-only
namespace Wol.Games.EarthBound.Title;

/// <summary>
/// The start-up logos' timing, one 60 Hz frame at a time, as $C0:F009 runs them. For each logo: the screen fades in
/// (brightness 1, 2, … 14, each held <see cref="LogoScreen.FadeFrames"/> frames, then 15), holds, and fades out (14 … 0,
/// each held as long, then blank for one frame). A press during APE's or HAL's hold fades out at
/// <see cref="LogoScreen.SkipFadeStep"/> a frame and ends the sequence: the game then goes straight to the title
/// instead of the opening scene.
/// </summary>
public sealed class LogoSequence
{
    private enum Phase { FadeIn, Hold, FadeOut, Blank, Done }

    private Phase _phase = Phase.FadeIn;
    private int _wait, _step = LogoScreen.FadeStep, _frames = LogoScreen.FadeFrames;

    /// <summary>The logo shown (an index into <see cref="LogoScreen.All"/>).</summary>
    public int Logo { get; private set; }

    /// <summary>Screen brightness 0–15, or −1 while the screen is blanked between logos.</summary>
    public int Brightness { get; private set; } = 0;

    /// <summary>The sequence is over.</summary>
    public bool Finished => _phase == Phase.Done;

    /// <summary>The player cut the sequence short; the title follows rather than the opening scene.</summary>
    public bool Skipped { get; private set; }

    private int _held;

    public LogoSequence() => BeginFadeIn();

    private void BeginFadeIn()
    {
        _phase = Phase.FadeIn;
        _step = LogoScreen.FadeStep;
        _frames = LogoScreen.FadeFrames;
        Brightness = _step;
        _wait = _frames;
    }

    /// <summary>Advances one frame. <paramref name="pressed"/>: a button is down this frame.</summary>
    public void Tick(bool pressed)
    {
        switch (_phase)
        {
            case Phase.FadeIn:
                if (--_wait > 0) return;
                if (Brightness + _step >= 15)
                {
                    Brightness = 15;
                    _phase = Phase.Hold;
                    _held = 0;
                    return;
                }
                Brightness += _step;
                _wait = _frames;
                return;
            case Phase.Hold:
                var logo = LogoScreen.All[Logo];
                if (logo.Skippable && pressed)
                {
                    Skipped = true;
                    _step = LogoScreen.SkipFadeStep;
                    _frames = LogoScreen.SkipFadeFrames;
                    BeginFadeOut();
                    return;
                }
                if (++_held < logo.HoldFrames) return;
                _step = LogoScreen.FadeStep;
                _frames = LogoScreen.FadeFrames;
                BeginFadeOut();
                return;
            case Phase.FadeOut:
                if (--_wait > 0) return;
                if (Brightness - _step < 0)
                {
                    Brightness = -1;
                    _phase = Phase.Blank;
                    return;
                }
                Brightness -= _step;
                _wait = _frames;
                return;
            case Phase.Blank:
                if (Skipped || Logo + 1 == LogoScreen.All.Length) { _phase = Phase.Done; return; }
                Logo++;
                BeginFadeIn();
                return;
        }
    }

    private void BeginFadeOut()
    {
        _phase = Phase.FadeOut;
        Brightness -= _step;
        _wait = _frames;
    }
}
