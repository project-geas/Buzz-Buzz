// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Games.EarthBound.Entities;
using Wol.Games.EarthBound.Formats;
using Wol.Games.EarthBound.Installation;
using Wol.Games.EarthBound.Video;

namespace Wol.Games.EarthBound.Title;

/// <summary>
/// The start-up and attract sequence ($C4:DB2A's states), ported as frame iterators: each step of an iterator is one
/// wait for the next frame. The host advances <see cref="Run"/> once per frame, then the display's vertical blank,
/// and draws <see cref="Picture"/> with the display's palette and brightness.
/// </summary>
public sealed class Attract
{
    /// <summary>What the screen shows.</summary>
    public enum Shown { Nothing, Logo, WarAgainstGiygas }

    private readonly CartridgeRom _rom;
    private readonly Func<bool> _pressed;

    public Display Display { get; } = new();
    public Shown Picture { get; private set; }

    /// <summary>The entities and the interpreter that runs their scripts.</summary>
    public EntityTable Entities { get; } = new();
    public EntityScripts Scripts { get; }

    /// <summary>The logo shown, while <see cref="Picture"/> is <see cref="Shown.Logo"/>.</summary>
    public int Logo { get; private set; }

    /// <summary>The player cut the sequence short: the title follows.</summary>
    public bool Skipped { get; private set; }

    /// <summary>
    /// <paramref name="pressed"/> answers whether a button was newly pressed this frame ($006D, sampled during each frame
    /// wait).
    /// </summary>
    public Attract(CartridgeRom rom, Func<bool> pressed)
    {
        _rom = rom;
        _pressed = pressed;
        var routines = new NativeRoutines();
        Scripts = new EntityScripts(rom, Entities, routines, new Ram(Entities));
        routines.Add(WarAgainstGiygasScreen.Flash, () => LoadPalette(WarAgainstGiygasScreen.FlashPalette));
        routines.Add(WarAgainstGiygasScreen.Unflash, () => LoadPalette(WarAgainstGiygasScreen.Palette));
    }

    /// <summary>($C0:F3B2, $C0:F3E8) A whole palette decompressed into the buffer and sent at the next blank.</summary>
    private void LoadPalette(int source)
    {
        Display.Palette.Load(HalCompression.Expand(_rom.From(source)));
        Display.PaletteChanged = true;
    }

    /// <summary>Waits <paramref name="frames"/> frames, ending early at a press ($C0:EFE1); <see cref="Skipped"/> tells which.</summary>
    private IEnumerable<int> WaitUnlessPressed(int frames)
    {
        for (; frames > 0; frames--)
        {
            if (_pressed()) { Skipped = true; yield break; }
            yield return 0;
        }
    }

    /// <summary>The logos, then the opening picture unless the logos were cut short ($C4:DB81, states 0 and 1).</summary>
    public IEnumerable<int> Run()
    {
        foreach (int frame in Logos()) yield return frame;
        if (Skipped) yield break;
        foreach (int frame in WarAgainstGiygas()) yield return frame;
    }

    private void ShowLogo(int logo)
    {
        var screen = LogoScreen.All[logo];
        Display.Palette.Load(HalCompression.Expand(_rom.From(screen.Palette)));
        Display.PaletteChanged = true;
        Logo = logo;
        Picture = Shown.Logo;
    }

    /// <summary>
    /// ($C0:F009) Each logo fades in (1 every 2 frames) and holds, then fades out. Nintendo's hold of 180 frames cannot
    /// be cut short on first power-on; a press during APE's or HAL's hold of 120 fades out at 2 a frame and ends it.
    /// </summary>
    public IEnumerable<int> Logos()
    {
        for (int logo = 0; logo < LogoScreen.All.Length; logo++)
        {
            ShowLogo(logo);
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
    /// ($C0:F33C, $C0:F0D2, $C0:F21E) The opening picture: its palette is kept as the fade's target and the screen starts
    /// black but for colours $20–$2F (background 2's); the screen brightens 1 every 12 frames; after 236 frames the
    /// palette fades to the picture over 480 frames; the picture holds 120 frames; entity script $035C flashes it; then
    /// the palette fades to white over 330 frames and the screen goes black for 30. A press at any wait ends it.
    /// </summary>
    public IEnumerable<int> WarAgainstGiygas()
    {
        var palette = Display.Palette;
        palette.Load(HalCompression.Expand(_rom.From(WarAgainstGiygasScreen.Palette)));
        Array.Copy(palette.Colours, palette.Target, Palette.Size);
        Array.Clear(palette.Target, 0x20, 0x10);
        Array.Clear(palette.Colours, 0x00, 0x20);
        Array.Clear(palette.Colours, 0x30, 0xD0);
        palette.BeginFade(0x1E0, 0xFFFF);
        Display.PaletteChanged = true;
        Picture = Shown.WarAgainstGiygas;
        Display.StartBrightnessFade(1, 11);

        foreach (int frame in WaitUnlessPressed(0xEC)) yield return frame;
        if (Skipped) yield break;
        for (int i = 0; i < 0x1E0; i++)
        {
            if (_pressed()) { Skipped = true; yield break; }
            // Background 2's colours ($20–$2F) keep their own animation through the fade.
            var kept = palette.Colours[0x20..0x30];
            palette.Step();
            kept.CopyTo(palette.Colours, 0x20);
            Display.PaletteChanged = true;
            yield return 0;
        }
        palette.FinishFade();
        Display.PaletteChanged = true;
        foreach (int frame in WaitUnlessPressed(0x78)) yield return frame;
        if (Skipped) yield break;

        // The screen's own entity flashes the picture: its script calls the flash and the unflash in turn, faster
        // and faster, and the fade to white waits for it to end. (Music $AE starts here.)
        Scripts.Reset();
        ushort flasher = Scripts.Create(WarAgainstGiygasScreen.FlashScript, 0, 0);
        while (Entities.Script[flasher] != EntityTable.None)
        {
            Scripts.Frame();
            yield return 0;
            if (_pressed()) { Scripts.Destroy(flasher); Skipped = true; yield break; }
        }

        // ($C0:F1D2) The fade to white: every colour's target is white (level 100) over 330 frames.
        for (int i = 0; i < Palette.Size; i++) palette.Target[i] = Palette.AtLevel(palette.Colours[i], 100);
        palette.BeginFade(0x14A, 0xFFFF);
        for (int i = 0; i < 0x14A; i++)
        {
            if (_pressed()) { Skipped = true; yield break; }
            palette.Step();
            Display.PaletteChanged = true;
            yield return 0;
        }
        Array.Clear(palette.Colours);
        Display.PaletteChanged = true;
        Picture = Shown.Nothing;
        foreach (int frame in WaitUnlessPressed(0x1E)) yield return frame;
    }
}
