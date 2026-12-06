// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Godot;
using Wol.Games.EarthBound.Runtime;
using Wol.Games.EarthBound.Title;

namespace Wol.Games.EarthBound.Scenes.Title;

/// <summary>
/// The start-up logos: Nintendo, APE and HAL Laboratory, each decoded from the installed cartridge and shown on the
/// Super NES's 256 × 224 screen at 4:3, with the retail fades and holds (<see cref="LogoSequence"/>), one step per 60 Hz
/// physics frame. <c>--capture=DIR</c> saves the screen at each logo's full brightness.
/// </summary>
public partial class Logos : Control
{
    private readonly LogoSequence _sequence = new();
    private readonly ImageTexture?[] _textures = new ImageTexture?[LogoScreen.All.Length];
    private RetailContent _content = null!;
    private TextureRect _view = null!;
    private string? _capture;
    private int _captured = -1;

    /// <summary>For the checks: the sequence being played.</summary>
    public LogoSequence Sequence => _sequence;

    public override void _Ready()
    {
        _content = GetNode<RetailContent>("/root/RetailContent");
        foreach (string argument in OS.GetCmdlineUserArgs())
            if (argument.StartsWith("--capture=", StringComparison.Ordinal)) _capture = argument["--capture=".Length..];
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
        Present(_sequence);
    }

    private ImageTexture Texture(int logo) =>
        _textures[logo] ??= ImageTexture.CreateFromImage(RetailContent.ImageOf(new LogoScreen(_content.Rom, LogoScreen.All[logo]).Screen));

    private void Present(LogoSequence sequence)
    {
        _view.Texture = sequence.Brightness < 0 ? null : Texture(sequence.Logo);
        float level = Math.Max(0, sequence.Brightness) / 15f;
        _view.SelfModulate = new Color(level, level, level);
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_sequence.Finished) return;
        _sequence.Tick(Pressed());
        Present(_sequence);
        if (_capture != null && _sequence.Brightness == 15 && _captured != _sequence.Logo)
        {
            _captured = _sequence.Logo;
            CallDeferred(MethodName.Capture, _sequence.Logo);
        }
        if (_sequence.Finished) GD.Print(_sequence.Skipped ? "LOGOS_SKIPPED" : "LOGOS_DONE");
    }

    private async void Capture(int logo)
    {
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        DirAccess.MakeDirRecursiveAbsolute(_capture!);
        GetViewport().GetTexture().GetImage().SavePng(System.IO.Path.Combine(_capture!, $"logo-{logo}.png"));
    }

    private static bool Pressed()
    {
        foreach (string action in new[] { "ps_cross", "ps_circle", "ps_square", "ps_triangle", "ps_start", "ps_select", "ps_l1", "ps_r1" })
            if (Input.IsActionPressed(action)) return true;
        return false;
    }
}
