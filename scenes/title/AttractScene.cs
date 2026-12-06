// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Godot;
using Wol.Games.EarthBound.Runtime;
using Wol.Games.EarthBound.Title;

namespace Wol.Games.EarthBound.Scenes.Title;

/// <summary>
/// The start-up and attract sequence (<see cref="Attract"/>), one frame per 60 Hz physics step: the game's frame
/// iterator runs, then the vertical blank, then the picture is drawn with the display's palette and brightness on the
/// Super NES's 256 × 224 screen at 4:3. <c>--capture=DIR</c> saves the screen at the frames named by
/// <c>--capture-frames=N,N,…</c>.
/// </summary>
public partial class AttractScene : Control
{
    private Attract _attract = null!;
    private IEnumerator<int> _run = null!;
    private RetailContent _content = null!;
    private TextureRect _view = null!;
    private LogoScreen?[] _logos = new LogoScreen?[LogoScreen.All.Length];
    private WarAgainstGiygasScreen? _giygas;
    private Attract.Shown _drawn = Attract.Shown.Nothing;
    private int _drawnLogo = -1, _frame;
    private string? _capture;
    private readonly HashSet<int> _captureFrames = new();
    private bool _done;

    /// <summary>For the checks: the sequence being played and the frames it has run.</summary>
    public Attract Attract => _attract;
    public int Frame => _frame;

    public override void _Ready()
    {
        _content = GetNode<RetailContent>("/root/RetailContent");
        foreach (string argument in OS.GetCmdlineUserArgs())
        {
            if (argument.StartsWith("--capture=", StringComparison.Ordinal)) _capture = argument["--capture=".Length..];
            if (argument.StartsWith("--capture-frames=", StringComparison.Ordinal))
                foreach (string number in argument["--capture-frames=".Length..].Split(',')) _captureFrames.Add(int.Parse(number));
        }
        _attract = new Attract(_content.Rom, Pressed);
        _run = _attract.Run().GetEnumerator();
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(new ColorRect { Color = Colors.Black, AnchorRight = 1, AnchorBottom = 1 });
        var frame = new AspectRatioContainer { Ratio = 4f / 3f, StretchMode = AspectRatioContainer.StretchModeEnum.Fit, AnchorRight = 1, AnchorBottom = 1 };
        AddChild(frame);
        _view = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale,
            TextureFilter = TextureFilterEnum.Nearest,
        };
        frame.AddChild(_view);
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_done) return;
        if (!_run.MoveNext())
        {
            _done = true;
            GD.Print(_attract.Skipped ? "ATTRACT_SKIPPED " : "ATTRACT_DONE ", _frame);
            return;
        }
        _attract.Display.VerticalBlank();
        Present();
        _frame++;
        if (_capture != null && _captureFrames.Contains(_frame)) CallDeferred(MethodName.Capture, _frame);
    }

    private void Present()
    {
        var display = _attract.Display;
        if (display.PaletteChanged || _attract.Picture != _drawn || _attract.Logo != _drawnLogo)
        {
            display.PaletteChanged = false;
            _drawn = _attract.Picture;
            _drawnLogo = _attract.Logo;
            byte[] cgram = display.Palette.Bytes();
            var screen = _attract.Picture switch
            {
                Attract.Shown.Logo => (_logos[_attract.Logo] ??= new LogoScreen(_content.Rom, LogoScreen.All[_attract.Logo])).Screen(cgram),
                Attract.Shown.WarAgainstGiygas => (_giygas ??= new WarAgainstGiygasScreen(_content.Rom)).Screen(cgram),
                _ => null,
            };
            _view.Texture = screen == null ? null : ImageTexture.CreateFromImage(RetailContent.ImageOf(screen));
        }
        float level = (display.Brightness & Video.Display.Blanked) != 0 ? 0 : display.Brightness / 15f;
        _view.SelfModulate = new Color(level, level, level);
    }

    private async void Capture(int frame)
    {
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        DirAccess.MakeDirRecursiveAbsolute(_capture!);
        GetViewport().GetTexture().GetImage().SavePng(System.IO.Path.Combine(_capture!, $"frame-{frame:D5}.png"));
    }

    /// <summary>A button newly pressed this frame ($006D).</summary>
    private static bool Pressed()
    {
        foreach (string action in new[] { "ps_cross", "ps_circle", "ps_square", "ps_triangle", "ps_start", "ps_select", "ps_l1", "ps_r1" })
            if (Input.IsActionJustPressed(action)) return true;
        return false;
    }
}
