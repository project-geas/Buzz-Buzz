// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Godot;
using Wol.Games.EarthBound.Runtime;
using Wol.Games.EarthBound.State;
using Wol.Games.EarthBound.World;

namespace Wol.Games.EarthBound.Scenes.World;

/// <summary>
/// The overworld scene (opening cutscene after New Game, followed by live overworld play), driven at 60 Hz over
/// <see cref="EarthBoundGame"/> and rendered at 256 × 224 (4:3).
/// </summary>
public partial class OverworldScene : Control
{
    public const string Scene = "res://scenes/world/overworld.tscn";

    private EarthBoundGame _game = null!;
    private OverworldSession _session = null!;
    private IEnumerator<int> _run = null!;
    private RetailContent _content = null!;
    private RetailAudio? _audio;
    private int _lastTrack = -1;
    private TextureRect _view = null!;
    private ImageTexture? _texture;
    private int _frame;
    private string? _capture;
    private readonly HashSet<int> _captureFrames = new();

    public override void _Ready()
    {
        _content = GetNode<RetailContent>("/root/RetailContent");
        _audio = GetNodeOrNull<RetailAudio>("/root/RetailAudio");
        _audio?.PlaySong(0x02);
        foreach (string argument in OS.GetCmdlineUserArgs())
        {
            if (argument.StartsWith("--capture=", StringComparison.Ordinal)) _capture = argument["--capture=".Length..];
            if (argument.StartsWith("--capture-frames=", StringComparison.Ordinal))
                foreach (string number in argument["--capture-frames=".Length..].Split(',')) _captureFrames.Add(int.Parse(number));
        }

        var state = _content.ActiveGame ?? GameState.CreateNew(0, 0, 0, 0);
        if (_audio != null) _audio.MonoMode = state.SoundMode == 1;
        bool playOpening = _content.PlayOpening;
        _content.PlayOpening = false;

        _game = new EarthBoundGame(_content.Rom);
        _session = new OverworldSession(_game, state, _content.Saves);
        _run = _session.Run(playOpening, playNaming: playOpening).GetEnumerator();

        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(new ColorRect { Color = Colors.Black, AnchorRight = 1, AnchorBottom = 1 });
        var frame = new AspectRatioContainer { Ratio = 4f / 3f, StretchMode = AspectRatioContainer.StretchModeEnum.Fit, AnchorRight = 1, AnchorBottom = 1 };
        AddChild(frame);
        _view = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            TextureFilter = TextureFilterEnum.Nearest,
        };
        frame.AddChild(_view);
    }

    public override void _PhysicsProcess(double delta)
    {
        _game.NewlyPressed = Pressed(justPressed: true);
        _game.Held = Pressed(justPressed: false);
        if (!_run.MoveNext()) return;
        _game.Display.VerticalBlank();
        if (_session.LastMusicTrack > 0 && _session.LastMusicTrack != _lastTrack)
        {
            _lastTrack = _session.LastMusicTrack;
            _audio?.PlaySong(_lastTrack);
        }
        int sfx = _session.TakePendingSfx();
        if (sfx > 0) _audio?.PlaySfx(sfx);
        Present();
        _frame++;
        if (_capture != null && _captureFrames.Contains(_frame)) CallDeferred(MethodName.Capture, _frame);
    }

    private void Present()
    {
        var display = _game.Display;
        var rendered = _session.RenderFrame(display.Video);
        var image = RetailContent.ImageOf(rendered);
        if (_texture == null) { _texture = ImageTexture.CreateFromImage(image); _view.Texture = _texture; }
        else _texture.Update(image);
        float level = (display.Brightness & Video.Display.Blanked) != 0 ? 0 : display.Brightness / 15f;
        _view.SelfModulate = new Color(level, level, level);
    }

    private async void Capture(int frame)
    {
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        DirAccess.MakeDirRecursiveAbsolute(_capture!);
        GetViewport().GetTexture().GetImage().SavePng(System.IO.Path.Combine(_capture!, $"frame-{frame:D5}.png"));
    }

    private static readonly (string Action, ushort Button)[] Buttons =
    {
        ("ps_cross", EarthBoundGame.ButtonA), ("ps_circle", EarthBoundGame.ButtonB), ("ps_square", EarthBoundGame.ButtonY),
        ("ps_triangle", EarthBoundGame.ButtonX), ("ps_start", EarthBoundGame.ButtonStart), ("ps_select", EarthBoundGame.ButtonSelect),
        ("ps_l1", EarthBoundGame.ButtonL), ("ps_r1", EarthBoundGame.ButtonR), ("ps_up", EarthBoundGame.ButtonUp),
        ("ps_down", EarthBoundGame.ButtonDown), ("ps_left", EarthBoundGame.ButtonLeft), ("ps_right", EarthBoundGame.ButtonRight),
    };

    private static ushort Pressed(bool justPressed)
    {
        ushort buttons = 0;
        foreach (var (action, button) in Buttons)
            if (InputMap.HasAction(action) && (justPressed ? Input.IsActionJustPressed(action) : Input.IsActionPressed(action)))
                buttons |= button;
        return buttons;
    }
}
