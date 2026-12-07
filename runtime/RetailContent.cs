// SPDX-License-Identifier: AGPL-3.0-only
using Godot;
using Wol.Games.EarthBound.Installation;

namespace Wol.Games.EarthBound.Runtime;

/// <summary>
/// The game's view of its one installation: where it is and whether it is complete. <c>--install-root=DIR</c>
/// selects another installation directory.
/// </summary>
public partial class RetailContent : Node
{
    // The first autoload registers the engine's compiled scripts before the engine's own autoloads instantiate.
    static RetailContent() => Godot.Bridge.ScriptManagerBridge.LookupScriptsInAssembly(typeof(Wol.Engine.SceneManager).Assembly);

    public const string DefaultRoot = "user://earthbound";

    public string Root { get; private set; } = DefaultRoot;
    public string GlobalRoot => ProjectSettings.GlobalizePath(Root);

    /// <summary>Empty when installed; otherwise the player-facing reason the game cannot start.</summary>
    public string Failure { get; private set; } = "";
    public bool Installed => Failure.Length == 0;

    public override void _Ready()
    {
        foreach (string argument in OS.GetCmdlineUserArgs())
            if (argument.StartsWith("--install-root=", System.StringComparison.Ordinal)) Root = argument["--install-root=".Length..];
        Reload();
    }

    public void Reload()
    {
        Failure = new RetailInstallation(GlobalRoot).Check();
        _rom = null;
    }

    private CartridgeRom? _rom;

    /// <summary>The installed cartridge, read by CPU address.</summary>
    public CartridgeRom Rom => _rom ??= new CartridgeRom(new RetailInstallation(GlobalRoot));

    /// <summary>The active playthrough state, set when leaving the file select.</summary>
    public Wol.Games.EarthBound.State.GameState? ActiveGame { get; set; }

    /// <summary>True when starting a New Game so the overworld scene plays the opening sequence first.</summary>
    public bool PlayOpening { get; set; }

    /// <summary>Save slot storage under the installation root.</summary>
    public Wol.Games.EarthBound.State.SaveStorage Saves => new(System.IO.Path.Combine(GlobalRoot, "saves"));

    /// <summary>A decoded picture as a Godot image.</summary>
    public static Image ImageOf(Wol.Engine.Imaging.RasterImage picture) =>
        Image.CreateFromData(picture.Width, picture.Height, false, Image.Format.Rgba8, picture.Pixels);

    public void Install(string imagePath, System.Action<string> progress) => new RetailInstallation(GlobalRoot).Install(imagePath, progress);
}
