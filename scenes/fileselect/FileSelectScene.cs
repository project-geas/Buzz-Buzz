// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Godot;
using Wol.Games.EarthBound;
using Wol.Games.EarthBound.Fileselect;
using Wol.Games.EarthBound.Runtime;

namespace Wol.Games.EarthBound.Scenes.Fileselect;

/// <summary>
/// The file select screen, one frame per 60 Hz physics step: the game's frame iterator runs, then the vertical blank,
/// then the picture is drawn with the display's palette and brightness on the Super NES's 256 × 224 screen at 4:3.
/// <c>--capture=DIR</c> saves the screen at the frames named by <c>--capture-frames=N,…</c>.
/// </summary>
public partial class FileSelectScene : Control
{
    private EarthBoundGame _game = null!;
    private FileSelect _fileSelect = null!;
    private IEnumerator<int> _run = null!;
    private RetailContent _content = null!;
    private RetailAudio? _audio;
    private Wol.Engine.Display.GameSettingsDialog _settingsDialog = null!;
    private TextureRect _view = null!;
    private ImageTexture? _texture;
    private int _frame;
    private string? _capture;
    private readonly HashSet<int> _captureFrames = new();
    private bool _done;

    /// <summary>The scene the file select is shown in.</summary>
    public const string Scene = "res://scenes/fileselect/fileselect.tscn";

    /// <summary>For the checks: the screen being played and the frames it has run.</summary>
    public FileSelect FileSelect => _fileSelect;
    public int Frame => _frame;

    public override void _Ready()
    {
        _content = GetNode<RetailContent>("/root/RetailContent");
        _audio = GetNodeOrNull<RetailAudio>("/root/RetailAudio");
        _audio?.PlaySong(0x03);
        foreach (string argument in OS.GetCmdlineUserArgs())
        {
            if (argument.StartsWith("--capture=", StringComparison.Ordinal)) _capture = argument["--capture=".Length..];
            if (argument.StartsWith("--capture-frames=", StringComparison.Ordinal))
                foreach (string number in argument["--capture-frames=".Length..].Split(',')) _captureFrames.Add(int.Parse(number));
        }
        _game = new EarthBoundGame(_content.Rom);
        _fileSelect = new FileSelect(_game, _content.Saves);
        _settingsDialog = new Wol.Engine.Display.GameSettingsDialog();
        _settingsDialog.Confirmed += () => _fileSelect.CloseSettings();
        _settingsDialog.Canceled += () => _fileSelect.CloseSettings();
        AddChild(_settingsDialog);
        _fileSelect.SettingsRequested += () => _settingsDialog.PopupCentered();
        _run = _fileSelect.Run().GetEnumerator();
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
            _done = true;
            _content.ActiveGame = _fileSelect.SelectedState;
            _content.PlayOpening = _fileSelect.Result == FileSelect.Choice.NewGame;
            GD.Print("FILE_SELECT_DONE ", _fileSelect.Result, " ", _frame);
            if (_fileSelect.Result is FileSelect.Choice.NewGame or FileSelect.Choice.Continue)
                _ = GetNode<Wol.Engine.SceneManager>("/root/SceneManager").ChangeScene(Scenes.World.OverworldScene.Scene);
            return;
        }
        _game.Display.VerticalBlank();
        if (_audio != null) _audio.MonoMode = _fileSelect.SoundMode == 1;
        Present();
        _frame++;
        if (_capture != null && _captureFrames.Contains(_frame)) CallDeferred(MethodName.Capture, _frame);
    }

    private void Present()
    {
        var display = _game.Display;
        var image = RetailContent.ImageOf(display.Video.Render());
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
