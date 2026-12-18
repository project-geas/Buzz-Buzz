// SPDX-License-Identifier: AGPL-3.0-only
using System.Collections.Generic;
using Wol.Games.EarthBound.Entities;
using Wol.Games.EarthBound.Video;

namespace Wol.Games.EarthBound.Title;

/// <summary>
/// The start-up and attract sequence ($C4:DAD2, its states at $C4:DB2A), ported as frame iterators: each step of an
/// iterator is one wait for the next frame. State 0 shows the logos; state 1 the opening picture; state 2 the title.
/// A press during the logos or the opening goes straight to the title, shown at once. A press on the title leads to
/// the file select; a title that plays out leads to the attract demos (states 3 onwards).
///
/// The retail's attract is a state machine that **loops**: the state past the last one goes back to the title
/// ($C4:DC7E jumps to $C4:DCA7, which sets the state to 1, and the increment at $C4:DCAC makes it 2), so the
/// title and the demos alternate forever and the logos and the opening are seen only the first time.
/// </summary>
public sealed class Attract
{
    /// <summary>What the screen shows.</summary>
    public enum Shown { Nothing, Logo, WarAgainstGiygas, Title }

    /// <summary>Where the sequence leads.</summary>
    public enum Outcome { None, FileSelect, Demos }

    private readonly EarthBoundGame _game;

    public Display Display => _game.Display;
    public TitleScreen Title { get; }
    public Shown Picture { get; private set; }

    /// <summary>The logo shown, while <see cref="Picture"/> is <see cref="Shown.Logo"/>.</summary>
    public int Logo { get; private set; }

    /// <summary>The player cut the logos or the opening short.</summary>
    public bool Skipped { get; private set; }

    public Outcome Result { get; private set; }

    /// <summary>Current retail music track requested by the attract sequence (0 = silent).</summary>
    public int MusicTrack { get; private set; }

    private int _pendingSfx;

    /// <summary>Takes and clears any one-shot retail SFX triggered by the attract sequence (0 = none).</summary>
    public int TakePendingSfx()
    {
        int sfx = _pendingSfx;
        _pendingSfx = 0;
        return sfx;
    }

    public Attract(EarthBoundGame game)
    {
        _game = game;
        Title = new TitleScreen(game);
        game.Routines.Add(WarAgainstGiygasScreen.Flash, () => LoadPalette(WarAgainstGiygasScreen.FlashPalette));
        game.Routines.Add(WarAgainstGiygasScreen.Unflash, () => LoadPalette(WarAgainstGiygasScreen.Palette));
    }

    private bool Pressed => _game.NewlyPressed != 0;

    /// <summary>($C0:F3B2, $C0:F3E8) A whole palette decompressed into the buffer and sent at the next blank.</summary>
    private void LoadPalette(int source)
    {
        _game.Decompress(source, 0x7E0200);
        Display.PaletteUpload = Display.UploadAll;
    }

    /// <summary>Waits <paramref name="frames"/> frames, ending early at a press ($C0:EFE1); <see cref="Skipped"/> tells which.</summary>
    private IEnumerable<int> WaitUnlessPressed(int frames)
    {
        for (; frames > 0; frames--)
        {
            if (Pressed) { Skipped = true; yield break; }
            yield return 0;
        }
    }

    /// <summary>The states in turn, to the file select or the demos.</summary>
    public IEnumerable<int> Run()
    {
        // State 0: the logos.
        foreach (int frame in Logos()) yield return frame;
        if (!Skipped)
        {
            // State 1 (music 1): the opening.
            foreach (int frame in WarAgainstGiygas()) yield return frame;
            if (Skipped)
            {
                // (Sound 2.) A fade out at 4 a frame unless blanked, colour math off, background 1 alone.
                _pendingSfx = 0x02;
                WarAgainstGiygasScreen.Background2State.Clear(Display);
                if (Display.Brightness != Display.Blanked)
                    foreach (int frame in Display.FadeOut(4, 1)) yield return frame;
                Display.MainScreen = 0x01;
            }
        }
        else if (Display.Brightness != Display.Blanked)
            foreach (int frame in Display.FadeOut(4, 1)) yield return frame;
        // State 2 (music $AF): the title, at once after a press.
        WarAgainstGiygasScreen.Background2State.Clear(Display);
        MusicTrack = 0xAF;
        Picture = Shown.Title;
        foreach (int frame in Title.Run(Skipped ? 1 : 0)) yield return frame;
        Picture = Shown.Nothing;
        if (Title.Chosen)
        {
            Result = Outcome.FileSelect;
            yield break;
        }
        // The retail's attract is a state machine that loops: state 2 is the title, states 3 to 10 are the
        // demos, and the state past the last one goes back to the title ($C4:DC7E jumps to $C4:DCA7, which
        // sets the state to 1 and the increment at $C4:DCAC makes it 2). So the title and the demos
        // alternate, and the logos and the opening are seen only the first time.
        Result = Outcome.Demos;
        Title.Reset();
        while (true)
        {
            MusicTrack = 0xAF;
            Picture = Shown.Title;
            foreach (int frame in Title.Run(1)) yield return frame;
            Picture = Shown.Nothing;
            if (Title.Chosen)
            {
                Result = Outcome.FileSelect;
                yield break;
            }
        }
    }

    /// <summary>
    /// ($C0:F009) Each logo fades in (1 every 2 frames) and holds, then fades out. Nintendo's hold of 180 frames cannot
    /// be cut short on first power-on; a press during APE's or HAL's hold of 120 fades out at 2 a frame and ends it.
    /// </summary>
    public IEnumerable<int> Logos()
    {
        for (int logo = 0; logo < LogoScreen.All.Length; logo++)
        {
            LogoScreen.Load(_game, logo);
            Logo = logo;
            Picture = Shown.Logo;
            foreach (int frame in Display.FadeIn(LogoScreen.FadeStep, LogoScreen.FadeFrames)) yield return frame;
            var source = LogoScreen.All[logo];
            if (source.Skippable)
                foreach (int frame in WaitUnlessPressed(source.HoldFrames)) yield return frame;
            else
                for (int i = 0; i < source.HoldFrames; i++) yield return 0;
            bool cut = Skipped;
            foreach (int frame in Display.FadeOut(cut ? LogoScreen.SkipFadeStep : LogoScreen.FadeStep, cut ? LogoScreen.SkipFadeFrames : LogoScreen.FadeFrames))
                yield return frame;
            if (cut) yield break;
        }
        Picture = Shown.Nothing;
    }

    /// <summary>
    /// ($C0:F33C, $C0:F0D2, $C0:F21E) The opening picture: the screen brightens 1 every 12 frames; after 236 frames the
    /// palette fades to the picture over 480 frames (colours $20–$2F, background 2's, kept); the picture holds 120
    /// frames; entity script $035C flashes it; then the palette fades to white over 330 frames and the screen goes
    /// black for 120. A press at any wait ends it.
    /// </summary>
    public IEnumerable<int> WarAgainstGiygas()
    {
        var palette = Display.Palette;
        _game.Scripts.Reset();
        var bg2 = WarAgainstGiygasScreen.Load(_game);
        MusicTrack = 0x01;
        Picture = Shown.WarAgainstGiygas;
        Display.StartBrightnessFade(1, 11);

        for (int i = 0; i < 0xEC; i++)
        {
            if (Pressed) { Skipped = true; WarAgainstGiygasScreen.Background2State.Clear(Display); yield break; }
            bg2.Step(Display);
            yield return 0;
        }
        for (int i = 0; i < 0x1E0; i++)
        {
            if (Pressed) { Skipped = true; WarAgainstGiygasScreen.Background2State.Clear(Display); yield break; }
            var kept = palette.Colours[0x20..0x30];
            Display.StepPalette();
            Display.PaletteUpload = 0;
            kept.CopyTo(palette.Colours, 0x20);
            bg2.Step(Display);
            Display.PaletteUpload = Display.UploadAll;
            yield return 0;
        }
        Display.FinishPaletteFade();
        Display.MainScreen = 0x01;
        WarAgainstGiygasScreen.Background2State.Clear(Display);
        foreach (int frame in WaitUnlessPressed(0x78)) yield return frame;
        if (Skipped) yield break;

        // (Music $AE.) The screen's own entity flashes the picture: its script calls the flash and the unflash in
        // turn, faster and faster, and the fade to white waits for it to end.
        MusicTrack = 0xAE;
        ushort flasher = _game.Scripts.Create(WarAgainstGiygasScreen.FlashScript, 0, 0);
        while (_game.Entities.Script[flasher] != EntityTable.None)
        {
            _game.Scripts.Frame();
            yield return 0;
            if (Pressed) { _game.Scripts.Destroy(flasher); Skipped = true; yield break; }
        }

        // ($C0:F1D2) The fade to white: every colour's target is white (level 100) over 330 frames.
        var targets = palette.Target;
        for (int i = 0; i < Palette.Size; i++) targets[i] = Palette.AtLevel(palette.Colours[i], 100);
        palette.BeginFade(0x14A, 0xFFFF);
        for (int i = 0; i < 0x14A; i++)
        {
            if (Pressed) { Skipped = true; yield break; }
            Display.StepPalette();
            yield return 0;
        }
        Display.MainScreen = 0;
        _game.Fill(0x0200, 0, 0x200);
        Display.PaletteUpload = Display.UploadAll;
        Picture = Shown.Nothing;
        // The screen stays black for 120 frames before the title: the recording of the retail game shows
        // the title's letters 128 frames after the picture's fade to white, and the title needs 8 of them
        // to set itself up.
        foreach (int frame in WaitUnlessPressed(0x78)) yield return frame;
    }
}
