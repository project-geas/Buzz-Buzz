// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Threading.Tasks;
using Godot;
using Wol.Games.EarthBound.Runtime;

namespace Wol.Games.EarthBound.Scenes.Startup;

/// <summary>
/// First run: the player installs from their own US EarthBound cartridge image. Without a verified installation the
/// game does not start. <c>--install-cartridge=PATH</c> installs headlessly and exits.
/// </summary>
public partial class Startup : Control
{
    private RetailContent _content = null!;
    private Label _message = null!;
    private LineEdit _path = null!;
    private Button _choose = null!, _install = null!;
    private Task<string>? _worker;

    public override void _Ready()
    {
        _content = GetNode<RetailContent>("/root/RetailContent");
        string? image = null;
        foreach (string argument in OS.GetCmdlineUserArgs())
            if (argument.StartsWith("--install-cartridge=", StringComparison.Ordinal)) image = argument["--install-cartridge=".Length..];
        if (image != null)
        {
            string error;
            try { error = Install(image, message => GD.Print(message)); }
            catch (Exception failure)
            {
                // A command-line install always ends, so an unexpected failure cannot leave it running.
                GD.PrintErr("INSTALL_FAILED: " + failure);
                GetTree().Quit(1);
                return;
            }
            if (error.Length != 0) GD.PrintErr("INSTALL_REJECTED: " + error);
            else GD.Print("INSTALL_OK: " + _content.GlobalRoot);
            GetTree().Quit(error.Length == 0 ? 0 : 1);
            return;
        }
        Build();
    }

    private void Build()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(new ColorRect { Color = Colors.Black, AnchorRight = 1, AnchorBottom = 1 });
        var centre = new CenterContainer { AnchorRight = 1, AnchorBottom = 1 };
        AddChild(centre);
        var column = new VBoxContainer { CustomMinimumSize = new Vector2(760, 0) };
        column.AddThemeConstantOverride("separation", 16);
        centre.AddChild(column);
        column.AddChild(new Label { Text = "Project EarthBound — unofficial EarthBound runtime", HorizontalAlignment = HorizontalAlignment.Center });
        _message = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        if (_content.Installed)
        {
            // The title is the next step of the roadmap; until it exists the installation is all there is to show.
            _message.Text = "EarthBound is installed from your cartridge.";
            column.AddChild(_message);
            return;
        }
        column.AddChild(new Label
        {
            Text = "This game runs only from your own copy of EarthBound (US cartridge).\n"
                + "Choose its ROM image (SFC, SMC, or a ZIP holding one). It is checked against the retail cartridge and its "
                + "contents are copied to this computer once; after that the image is not needed again. Nothing from the "
                + "cartridge is included with this game.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        });
        var row = new HBoxContainer();
        column.AddChild(row);
        _path = new LineEdit { PlaceholderText = "Cartridge image (SFC, SMC or ZIP)", SizeFlagsHorizontal = SizeFlags.ExpandFill, Editable = false };
        row.AddChild(_path);
        _choose = new Button { Text = "Choose cartridge…" };
        row.AddChild(_choose);
        var picker = new FileDialog
        {
            FileMode = FileDialog.FileModeEnum.OpenFile,
            Access = FileDialog.AccessEnum.Filesystem,
            Filters = new[] { "*.sfc, *.smc, *.zip ; Cartridge image" },
            Title = "Choose your EarthBound cartridge image",
            UseNativeDialog = true,
        };
        AddChild(picker);
        _choose.Pressed += () => picker.PopupCenteredRatio(0.75f);
        picker.FileSelected += path => { _path.Text = path; _install.Disabled = false; };
        _install = new Button { Text = "Install from cartridge", Disabled = true };
        column.AddChild(_install);
        _message.Text = _content.Failure;
        column.AddChild(_message);
        _install.Pressed += BeginInstall;
        _choose.GrabFocus();
    }

    private void BeginInstall()
    {
        _install.Disabled = _choose.Disabled = true;
        _message.Text = "Installing from your cartridge…";
        string image = _path.Text;
        _worker = Task.Run(() => Install(image, message => Callable.From(() => { if (IsInstanceValid(_message)) _message.Text = message; }).CallDeferred()));
    }

    /// <summary>Closing the window during an install keeps this scene alive until the install is done.</summary>
    public override void _Notification(int what)
    {
        if (what != NotificationPredelete || _worker is not { IsCompleted: false } worker) return;
        CancelFree();
        worker.ContinueWith(_ => Callable.From(QueueFree).CallDeferred());
    }

    public override void _Process(double delta)
    {
        if (_worker == null || !_worker.IsCompleted) return;
        string error = _worker.Result;
        _worker = null;
        _content.Reload();
        if (error.Length != 0 || !_content.Installed)
        {
            _message.Text = "Installation was not completed.\n\n" + (error.Length != 0 ? error : _content.Failure);
            _install.Disabled = _choose.Disabled = false;
            return;
        }
        foreach (var child in GetChildren()) child.QueueFree();
        Build();
    }

    /// <summary>Returns an empty string on success, otherwise a player-facing reason.</summary>
    private string Install(string image, Action<string> progress)
    {
        try
        {
            _content.Install(image, progress);
            return "";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return error.Message;
        }
    }
}
