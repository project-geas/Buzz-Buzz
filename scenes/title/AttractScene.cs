// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Godot;
using Wol.Games.EarthBound;
using Wol.Games.EarthBound.Fileselect;
using Wol.Games.EarthBound.Scenes.Fileselect;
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
    private EarthBoundGame _game = null!;
    private Attract _attract = null!;
    private IEnumerator<int> _run = null!;
    private RetailContent _content = null!;
    private RetailAudio? _audio;
    private int _lastTrack;
    private TextureRect _view = null!;
    private ImageTexture? _texture;
    private int _frame;
    private string? _capture;
    private readonly HashSet<int> _captureFrames = new();
    private bool _done;

    /// <summary>For the checks: the sequence being played and the frames it has run.</summary>
    public Attract Attract => _attract;
    public int Frame => _frame;

    public override void _Ready()
    {
        _content = GetNode<RetailContent>("/root/RetailContent");
        _audio = GetNodeOrNull<RetailAudio>("/root/RetailAudio");
        foreach (string argument in OS.GetCmdlineUserArgs())
        {
            if (argument.StartsWith("--capture=", StringComparison.Ordinal)) _capture = argument["--capture=".Length..];
            if (argument.StartsWith("--capture-frames=", StringComparison.Ordinal))
                foreach (string number in argument["--capture-frames=".Length..].Split(',')) _captureFrames.Add(int.Parse(number));
        }
        _game = new EarthBoundGame(_content.Rom);
        _attract = new Attract(_game);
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
        _game.NewlyPressed = Pressed();
        if (!_run.MoveNext())
        {
            GD.Print("ATTRACT_DONE ", _attract.Result, " ", _frame);
            if (_attract.Result == Attract.Outcome.FileSelect)
            {
                _done = true;
                _ = GetNode<Wol.Engine.SceneManager>("/root/SceneManager").ChangeScene(FileSelectScene.Scene);
                return;
            }
            // The attract is over: the retail's attract is a state machine that loops, so this is only
            // reached if the sequence ends some other way. Start it again from the beginning.
            _game = new EarthBoundGame(_content.Rom);
            _attract = new Attract(_game);
            _run = _attract.Run().GetEnumerator();
            _lastTrack = 0;
            return;
        }
        _attract.Display.VerticalBlank();
        if (_attract.MusicTrack != 0 && _attract.MusicTrack != _lastTrack)
        {
            _lastTrack = _attract.MusicTrack;
            _audio?.PlaySong(_lastTrack);
        }
        int sfx = _attract.TakePendingSfx();
        if (sfx > 0) _audio?.PlaySfx(sfx);
        Present();
        _frame++;
        if (_capture != null && _captureFrames.Contains(_frame)) CallDeferred(MethodName.Capture, _frame);
    }

    private void Present()
    {
        var display = _game.Display;
        var image = RetailContent.ImageOf(display.Render());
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

    /// <summary>The console's buttons newly pressed this frame ($006D).</summary>
    private static ushort Pressed()
    {
        ushort buttons = 0;
        foreach (var (action, button) in Buttons)
            if (InputMap.HasAction(action) && Input.IsActionJustPressed(action)) buttons |= button;
        return buttons;
    }
}
