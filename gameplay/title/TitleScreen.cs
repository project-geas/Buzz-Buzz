// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Games.EarthBound.Entities;
using Wol.Games.EarthBound.Video;

namespace Wol.Games.EarthBound.Title;

/// <summary>
/// The title screen ($C3:F3C5): the EarthBound logo on background 1 (mode 3) and its letters as sprites. Script
/// $0314 runs it: it starts the palette script $0315 and the nine letter scripts $0316–$031E, waits, and marks the
/// screen done ($9641 = 1). Palette script $0315 fades the background in, cycles the letters' palettes and makes them
/// glow; each letter slides into place.
/// </summary>
public sealed class TitleScreen
{
    // The title's assets.
    public const int LogoCharacters = 0xE1B211, LogoTilemap = 0xE1AF7D, LetterCharacters = 0xE1C6E5;
    public const int InitialPalette = 0xE1AE7C, LetterPalettes = 0xE1AE83, GlowPalettes = 0xE1AEFD, BackgroundPalettes = 0xE1CDE1;
    public const int Script = 0x0314;

    /// <summary>
    /// The ramp table the retail's title fades along ($C7:0002), the one its own code passes to the fade
    /// engine at `$C4:958E` ($C0:F1AF calls `$C4:96E7`, the wrapper that uses it). It holds one colour
    /// per palette entry, and the entries alternate: the even ones are the picture's own colour and the
    /// odd ones are `$00C7`, a dark colour. The picture is drawn with a dither of those two, so the
    /// picture's pixels wear their neighbours' colours while the fade runs.
    /// </summary>
    public const int RampTable = 0xC70002;

    /// <summary>Buttons that leave the title for the file select ($C3:F53B).</summary>
    public const ushort Leave = EarthBoundGame.ButtonA | EarthBoundGame.ButtonB | EarthBoundGame.ButtonStart;

    private readonly EarthBoundGame _game;
    private Display Display => _game.Display;

    /// <summary>$9641: 0 while the title plays, 1 once script $0314 is done, 2 while the letters glow.</summary>
    public int State { get; private set; }

    /// <summary>
    /// The title's picture is complete: the letters have slid in and the background's palette fade ($C0:ECB7)
    /// begins, or, when the title is shown at once, the palettes are already final ($C0:ED5C).
    /// </summary>
    public bool Built { get; private set; }

    /// <summary>The title was left by a press: the file select follows ($C3:F3C5's result).</summary>
    public bool Chosen { get; private set; }

    /// <summary>$9F75: the title shown at once (1) rather than built up (0); script $0314 reads it.</summary>
    public ushort Quick { get; private set; }

    public TitleScreen(EarthBoundGame game)
    {
        _game = game;
        var routines = game.Routines;
        routines.Add(0xC46E46, () => State = 1);
        routines.Add(0xC0EDD1, () => State = 2);
        routines.Add(0xC0EC77, LoadLetterPalettes);
        routines.Add(0xC0ECB7, FadeInBackground);
        routines.Add(0xC0ED14, () => { game.Fill(0x0200, 0xFF, 0x100); Display.PaletteUpload = Display.UploadAll; });
        routines.Add(0xC0ED39, () => { game.Fill(0x0200, 0x00, 0x100); Display.PaletteUpload = Display.UploadAll; });
        routines.Add(0xC0ED5C, ShowAtOnce);
        routines.Add(0xC0EDDA, NextLetterPalette);
        routines.Add(0xC0EE53, () => game.Entities.SpriteBank[game.Scripts.Entity] &= 0x7FFF);
        game.Ram.Bind(0x9F75, () => Quick, value => Quick = value);
    }

    /// <summary>($C0:EBE0) The logo's characters, tilemap and the letters' characters into VRAM.</summary>
    public void Load()
    {
        int size = _game.Decompress(LogoCharacters, 0x7F0000);
        Display.TransferToVram(0, 0x0000, _game.Read(0x7F0000), 0xB000);
        _game.Decompress(LogoTilemap, 0x7F0000);
        Display.TransferToVram(0, 0x5800, _game.Read(0x7F0000), 0x1000);
        _game.Decompress(LetterCharacters, 0x7F0000);
        Display.TransferToVram(0, 0x6000, _game.Read(0x7F0000), 0x4000);
    }

    /// <summary>
    /// ($C3:F3C5) The title: <paramref name="quick"/> 0 builds it up from black as the attract sequence does; 1 (after
    /// the player cut the opening short) fades in with the letters already placed. A press of A, B or Start leaves it
    /// for the file select; in the attract sequence a press before the letters are done restarts it quickly
    /// ($EF:04DC), and a second press is needed to leave.
    /// </summary>
    public IEnumerable<int> Run(int quick)
    {
        Quick = (ushort)quick;
        Chosen = false;
        foreach (int frame in Display.Blank()) yield return frame;
        _game.Scripts.Reset();
        Display.SetMode(0x0B);
        Display.SetObjects(3);
        Display.SetBackground(0, 0, 0x5800, 0x0000);
        Array.Clear(Display.Sprites.Scroll);
        Display.Sprites.EndFrame();
        Display.Sprites.EndFrame();
        Load();
        Display.MainScreen = 0x11;
        Display.Sprites.BeginFrame();
        _game.Scripts.Create(Script, 0, 0);
        State = 0;
        if (quick == 0)
        {
            // The palette black but for the sprites' first palette, which fades from the initial colours over 60 frames.
            _game.Fill(0x0200, 0, 0x200);
            Display.PaletteUpload = Display.UploadAll;
            Display.Brightness = Display.Blanked;
            yield return 0;
            Display.Brightness = 15;
            yield return 0;
            Display.PaletteUpload = 0;
            _game.Decompress(InitialPalette, 0x7E0300);
            Display.Palette.Colours.AsSpan().CopyTo(Display.Palette.Target);
            _game.Fill(0x0200, 0, 0x200);
            // The retail's own fade for the title ($C0:F1AF calls $C4:96E7) is the fade engine at
            // $C4:958E with the ramp table at $C7:0002: the title's palette arrives entry by entry
            // along that table, and the table's entries alternate between the picture's own colour and
            // a dark one, which is the dither the picture is drawn with.
            var ramp = new ushort[Palette.Size];
            for (int i = 0; i < Palette.Size; i++)
            {
                ReadOnlySpan<byte> entry = _game.Read(RampTable + 2 * i);
                ramp[i] = (ushort)(entry[0] | (entry[1] << 8));
            }
            Display.Palette.BeginRampFade(0x3C, 0x0100, ramp);
            Display.PaletteUpload = Display.UploadAll;
            for (int i = 0; i <= 0x3B; i++)
            {
                Display.StepPalette();
                foreach (int frame in _game.WorldFrame()) yield return frame;
            }
        }
        else
        {
            Display.StartBrightnessFade(4, 1);
            for (int i = 0; i <= 0x3B; i++)
                foreach (int frame in _game.WorldFrame()) yield return frame;
        }
        bool pressed = false;
        while (State is 0 or 2)
        {
            if ((_game.NewlyPressed & Leave) != 0) { pressed = true; break; }
            foreach (int frame in _game.WorldFrame()) yield return frame;
        }
        Chosen = pressed;
        if (quick == 0 && State == 0)
            foreach (int frame in Restart()) yield return frame;
        foreach (int frame in Display.FadeOut(1, 4)) yield return frame;
        State = 0;
        // ($C4:74A8) Colour math and window registers, which the picture does not draw yet.
        _game.Scripts.Reset();
    }

    /// <summary>
    /// Puts the title back as it was before it played, so the attract sequence can show it again.
    ///
    /// The retail's attract is a state machine that loops, and state 2 is the title: the state past the
    /// last one goes back to it ($C4:DC7E jumps to $C4:DCA7, which sets the state to 1, and the
    /// increment at $C4:DCAC makes it 2). So the title is shown again and again, and the logos and the
    /// opening are seen only the first time.
    /// </summary>
    public void Reset()
    {
        Chosen = false;
        State = 0;
        Built = false;
    }

    /// <summary>
    /// ($EF:04DC) A press during the attract sequence's title before its letters were done: the title again at once
    /// (the letters placed, the screen at full brightness within two frames); a second press leaves it.
    /// </summary>
    private IEnumerable<int> Restart()
    {
        foreach (int frame in Display.Blank()) yield return frame;
        _game.Scripts.Reset();
        Load();
        Display.MainScreen = 0x11;
        Display.Sprites.BeginFrame();
        Quick = 1;
        _game.Scripts.Create(Script, 0, 0);
        State = 0;
        foreach (int frame in _game.WorldFrame()) yield return frame;
        Display.StartBrightnessFade(0x10, 1);
        for (int i = 0; i < 0x3C; i++)
            foreach (int frame in _game.WorldFrame()) yield return frame;
        bool pressed = false;
        while (State is 0 or 2)
        {
            if ((_game.NewlyPressed & Leave) != 0) { pressed = true; break; }
            foreach (int frame in _game.WorldFrame()) yield return frame;
        }
        Chosen = pressed;
        foreach (int frame in Display.FadeOut(1, 4)) yield return frame;
        State = 0;
        _game.Scripts.Reset();
    }

    /// <summary>($C0:EC77) The letters' palettes (accumulator 0) or their glow (otherwise) into WRAM $7F:0000.</summary>
    private ushort LoadLetterPalettes(ushort which)
    {
        _game.Decompress(which == 0 ? LetterPalettes : GlowPalettes, 0x7F0000);
        return which;
    }

    /// <summary>($C0:ECB7) The background's palettes become the target; the background fades in from black over 165 frames.</summary>
    private void FadeInBackground()
    {
        Built = true;
        Display.PaletteUpload = 0;
        _game.Decompress(BackgroundPalettes, 0x7E0200);
        Display.Palette.Colours.AsSpan().CopyTo(Display.Palette.Target);
        _game.Fill(0x0200, 0, 0x100);
        Display.Palette.BeginFade(0xA5, 0x00FF);
        Display.PaletteUpload = Display.UploadAll;
    }

    /// <summary>($C0:ED5C) Every palette at its final colours: the background's, then the letters' and their glow.</summary>
    private void ShowAtOnce()
    {
        Built = true;
        Display.PaletteUpload = 0;
        _game.Decompress(BackgroundPalettes, 0x7E0200);
        LoadLetterPalettes(0);
        _game.Copy(0x7F01A0, 0x0300, 0x20);
        LoadLetterPalettes(1);
        _game.Copy(0x7F0260, 0x02E0, 0x20);
        Display.PaletteUpload = Display.UploadAll;
    }

    /// <summary>
    /// ($C0:EDDA) The running entity's next palette: 32 bytes from WRAM $7F:0000 at its variable 0 (counting up and
    /// wrapping at variable 2) into palette number variable 1.
    /// </summary>
    private void NextLetterPalette()
    {
        var entities = _game.Entities;
        int s = _game.Scripts.Entity;
        ushort index = entities.Variable[0][s], destination = entities.Variable[1][s], count = entities.Variable[2][s];
        _game.Copy(0x7F0000 + index * 32, 0x0200 + destination * 32, 0x20);
        ushort next = (ushort)(index + 1);
        if (next == count) next = 0;
        entities.Variable[0][s] = next;
        Display.PaletteUpload = Display.UploadAll;
    }
}
