// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Games.EarthBound.Audio;
using Wol.Games.EarthBound.Battle;
using Wol.Games.EarthBound.Fileselect;
using Wol.Games.EarthBound.State;
using Wol.Games.EarthBound.Text;
using Wol.Games.EarthBound.Video;

namespace Wol.Games.EarthBound.World;

/// <summary>
/// Live overworld gameplay session: runs EarthBound's Mode 1 overworld map on BG2, dialogue/menu/battle windows on
/// BG1 driven by <see cref="TextScriptInterpreter"/>, <see cref="OverworldMenu"/>, and <see cref="BattleEngine"/>,
/// retail overworld sprites on OBJ (<see cref="OverworldSprites"/> for Ness and visible <see cref="NpcTable"/> NPCs),
/// door warps (<see cref="DoorTable"/>), player 8-directional movement with retail 8 × 8 tile collision, and save-slot
/// persistence.
/// </summary>
public sealed class OverworldSession : ITextScriptHost
{
    public const int WalkSpeed = 1; // 1 pixel per 60 Hz frame (retail overworld walk speed)

    /// <summary>How close to a town's PSI Teleport point the party must be for the difficulty's stage to advance.</summary>
    public const int TownStageRadius = 1024;

    private readonly EarthBoundGame _game;
    private readonly GameState _state;
    private readonly SaveStorage _saves;
    private readonly OverworldMap _map;
    private readonly OverworldSprites _sprites;
    private readonly NpcTable _npcs;
    private readonly DoorTable _doors;
    private readonly TeleportTable _teleports;
    private readonly PsiTeleportTable _psiTeleports;
    private readonly PhoneTable _phones;
    private readonly ShopTable _shops;
    private readonly ItemTable _items;
    private readonly EnemyTable _enemies;
    private readonly EnemyGroupTable _enemyGroups;
    private readonly EnemySpawnTable _enemySpawns;
    private readonly PsiTable _psi;
    private readonly ExpTable _expTable;
    private readonly SpcPackTable _audioPacks;
    private readonly SpcSynthesizer _synth;
    private readonly BattleSprites _battleSprites;
    private readonly BattleBackgrounds _battleBackgrounds;
    private readonly TextWindow _window;
    private readonly TextScriptInterpreter _textScripts;
    private readonly OverworldMenu _menu;
    private readonly ShopMenu _shopMenu;
    private readonly ItemListMenu _itemList;
    private readonly ShopChatter _shopChatter;
    private readonly AmountPrompt _amountPrompt;
    private readonly PhoneMenu _phoneMenu;
    private readonly TownMap _townMap;
    private OpeningScene? _opening;
    private readonly EndingScene _ending;
    private readonly BattleEngine _battle;
    private readonly List<PlacedNpc> _visibleNpcs = new();
    private readonly List<OverworldEnemy> _overworldEnemies = new();
    private readonly (int X, int Y, byte Dir)[] _trail = new (int, int, byte)[64];
    private readonly (int X, int Y)[] _townPoints = new (int, int)[PsiTeleportTable.Count];

    /// <summary>
    /// The retail's table of the scripts that run when the party first arrives in a town, at $C8:D318: one
    /// script a town, each raising the event flag that makes PSI Teleport offer that town. The port runs the
    /// script the retail runs, so the flag goes up when the party arrives rather than when it stands near a
    /// point on the map.
    /// </summary>
    private readonly int[] _townScripts = new int[PsiTeleportTable.Count];

    /// <summary>Whether the party has already arrived in each town, so its entry script runs once.</summary>
    private readonly bool[] _townVisited = new bool[PsiTeleportTable.Count];
    private int _trailHead;
    private bool _battleWasActive;
    private int _battleInvulnFrames;
    private int _swirlFrames;
    private int _swirlTotalFrames = 24;
    private int _pendingBattleGroup = -1;
    private byte _swirlStyle; // 0 = green (normal), 1 = blue (advantage), 2 = red (ambush), 3 = purple (boss)

    private bool _dialogueWasOpen;
    private bool _townMapOpen;
    private byte _listMemberId;
    private bool _townMapIllustrated;
    private bool _interludeOpen;
    private string[] _interludeLines = Array.Empty<string>();
    private int _interludePage;
    private string _lastRenderedDialogue = "";
    private int _lastRenderedCursor = -1;
    private int _statusBannerFrames;
    private int _walkTicks;
    private int _doorCooldown;
    private int _lastAreaKey = -1;
    private int _areaMusicTrack = 2;
    private bool _sleepingInBed;

    public GameState State => _state;
    public OverworldMap Map => _map;
    public OverworldSprites Sprites => _sprites;
    public NpcTable Npcs => _npcs;
    public DoorTable Doors => _doors;
    public TeleportTable Teleports => _teleports;
    public PsiTeleportTable PsiTeleports => _psiTeleports;
    public PhoneTable Phones => _phones;
    public ShopTable Shops => _shops;
    public ItemTable Items => _items;
    public EnemyTable Enemies => _enemies;
    public EnemyGroupTable EnemyGroups => _enemyGroups;
    public EnemySpawnTable EnemySpawns => _enemySpawns;
    public PsiTable Psi => _psi;
    public SpcPackTable AudioPacks => _audioPacks;
    public SpcSynthesizer AudioSynth => _synth;
    public TextWindow Window => _window;
    public TextScriptInterpreter TextScripts => _textScripts;
    public OverworldMenu Menu => _menu;
    public ShopMenu ShopMenu => _shopMenu;
    public PhoneMenu PhoneMenu => _phoneMenu;
    public ItemListMenu ItemListMenu => _itemList;
    public AmountPrompt AmountPrompt => _amountPrompt;
    public TownMap TownMap => _townMap;
    public BattleEngine Battle => _battle;
    /// <summary>The opening cutscene, while it is playing; null once it has finished.</summary>
    public OpeningScene? Opening => _opening;
    public IReadOnlyList<PlacedNpc> VisibleNpcs => _visibleNpcs;
    public IReadOnlyList<OverworldEnemy> OverworldEnemies => _overworldEnemies;
    public int CameraX { get; private set; }
    public int CameraY { get; private set; }
    public int LastMusicTrack { get; private set; } = -1;

    public OverworldSession(EarthBoundGame game, GameState state, SaveStorage? saves = null)
    {
        _game = game;
        _state = state;
        _saves = saves ?? new SaveStorage();
        _map = new OverworldMap(game.Rom);
        _sprites = new OverworldSprites(game.Rom);
        _npcs = new NpcTable(game.Rom);
        _doors = new DoorTable(game.Rom);
        _teleports = new TeleportTable(game.Rom);
        _psiTeleports = new PsiTeleportTable(game.Rom);
        _phones = new PhoneTable(game.Rom);
        _shops = new ShopTable(game.Rom);
        _items = new ItemTable(game.Rom);
        _enemies = new EnemyTable(game.Rom);
        _enemyGroups = new EnemyGroupTable(game.Rom);
        _enemySpawns = new EnemySpawnTable(game.Rom, _enemyGroups, _enemies);
        _psi = new PsiTable(game.Rom);
        _expTable = new ExpTable(game.Rom);
        _audioPacks = new SpcPackTable(game.Rom);
        _synth = new SpcSynthesizer(_audioPacks) { MonoMode = state.SoundMode == 1 };
        _battleSprites = new BattleSprites(game.Rom);
        _battleBackgrounds = new BattleBackgrounds(game.Rom);
        _window = new TextWindow(game);
        _textScripts = new TextScriptInterpreter(game.Rom, state, this);
        _menu = new OverworldMenu(state, game.Rom, _items, _expTable, _psiTeleports, _psi, _window, _textScripts, PsiTeleportTo, OpenListWindow);
        _shopMenu = new ShopMenu(state, _shops, _items, _window);
        _itemList = new ItemListMenu(state, _items, _window);
        _shopChatter = new ShopChatter(game.Rom);
        _amountPrompt = new AmountPrompt(_window);
        _phoneMenu = new PhoneMenu(state, _phones, _expTable, _saves, _window, RunTextScript);
        _townMap = new TownMap(game.Rom);
        _ending = new EndingScene(state, _sprites, _window);
        _battle = new BattleEngine(state, _enemies, _enemyGroups, _items, _psi, _expTable, _battleSprites, _battleBackgrounds, _window);
        for (int i = 0; i < _townPoints.Length; i++)
        {
            var destination = _psiTeleports.Read(i);
            _townPoints[i] = (destination.X, destination.Y);
            _townScripts[i] = TownScriptFor(i);
        }
        ResetTrail();
    }

    private void ResetTrail()
    {
        for (int i = 0; i < _trail.Length; i++)
            _trail[i] = (_state.LeaderX, _state.LeaderY, _state.LeaderDirection);
        _trailHead = 0;
    }

    /// <summary>Runs the optional naming + opening cutscene (for New Game) followed by live overworld play.</summary>
    public IEnumerable<int> Run(bool playOpening, bool playNaming = false)
    {
        if (playNaming)
        {
            var naming = new NamingScreen(_game, _state, _window);
            foreach (int frame in naming.Run()) yield return frame;
        }
        if (playOpening)
        {
            _opening = new OpeningScene(_game, _state, _map, _window);
            foreach (int frame in _opening.Run()) yield return frame;

            // The party has arrived in Onett, the town the game opens in and the first destination in the retail
            // table, so Onett's retail event flag is set: that flag is how the cartridge records that the party has
            // been to a town, and PSI Teleport offers only the towns the party has reached.
            var onett = _psiTeleports.Read(0);
            if (onett.EventFlag != 0) _state.SetFlag(onett.EventFlag, true);
        }

        var display = _game.Display;
        foreach (int frame in display.Blank()) yield return frame;
        _game.Scripts.Reset();
        display.SetMode(1);
        display.SetBackground(0, 0, TextWindow.TilemapVram, TextWindow.TilesVram);
        display.SetBackground(1, 1, OverworldMap.MapTilemapVram, OverworldMap.MapTilesVram); // 64x32 for seam-free scrolling
        display.SetObjects(3);
        display.MainScreen = 0x13; // BG1 + BG2 + OBJ

        _window.ApplyFlavorPalette(_state.WindowFlavor);
        _sprites.LoadPalettes(display);
        _sprites.ClearTileCache();
        _window.Clear();
        bool wakeUpIntro = playOpening && !_state.GetFlag(GameState.WakeUpEventFlag);
        _sleepingInBed = wakeUpIntro;
        if (wakeUpIntro)
        {
            _state.LeaderDirection = GameState.DirectionLeft;
            _state.WearingPajamas = true;
        }
        else if (!_state.GetFlag(GameState.WakeUpEventFlag))
        {
            // Entering playable overworld directly (no sleep intro): hide the sleeping-in-bed Zzz NPCs (TPT 26/27).
            _state.SetFlag(GameState.WakeUpEventFlag, true);
        }
        UpdateCamera();
        RefreshNpcs(force: true);
        _map.RenderViewport(display, CameraX, CameraY, _state);
        _map.StepTileAnimations(display);
        RenderSprites(display);

        foreach (int frame in display.FadeIn(1, 2)) yield return frame;

        if (wakeUpIntro)
        {
            // Retail opening beat: Ness asleep in bed (TPT 26/27 Zzz visible), loud crash shakes room, then Ness wakes in pajamas.
            for (int f = 0; f < 45; f++)
            {
                _map.StepTileAnimations(display);
                RenderSprites(display);
                yield return 0;
            }
            for (int f = 0; f < 16; f++)
            {
                int shake = (f & 1) == 0 ? 3 : -3;
                display.Video.HorizontalScroll[1] = (CameraX + shake) & 0x1FF;
                display.Video.VerticalScroll[1] = CameraY & 0xFF;
                RenderSprites(display);
                yield return 0;
            }
            display.Video.HorizontalScroll[1] = CameraX & 0x1FF;
            _state.SetFlag(GameState.WakeUpEventFlag, true); // hides sleeping Ness & Zzz (TPT 26/27)
            _sleepingInBed = false;
            RefreshNpcs(force: true);
            RenderSprites(display);
        }

        while (true)
        {
            StepFrame();
            yield return 0;
        }
    }

    /// <summary>Starts a retail text/event script by 24-bit SNES address on the active overworld session.</summary>
    public void RunTextScript(int address)
    {
        // A field script has no actor: the cartridge's $1C $0D prints nothing here.
        _textScripts.ActorName = null;
        _textScripts.SubjectName = null;
        _textScripts.Start(address);
        _dialogueWasOpen = true;
        _lastRenderedDialogue = "";
        _lastRenderedCursor = -1;
    }

    /// <summary>Starts a turn-based encounter against retail enemy ID <paramref name="enemyId"/>.</summary>
    public void StartBattle(int enemyId)
    {
        _battleWasActive = true;
        _battle.Start(_game.Display, enemyId);
        PlayMusic(_battle.BattleMusicTrack);
    }

    public bool IsBattleSwirlActive => _swirlFrames > 0;

    /// <summary>Starts a retail 24-frame battle swirl screen wipe that transitions into <paramref name="groupId"/>.</summary>
    public void StartBattleSwirl(int groupId, byte swirlStyle = 0)
    {
        _pendingBattleGroup = groupId;
        _swirlStyle = swirlStyle;
        _swirlTotalFrames = 24;
        _swirlFrames = 24;
    }

    /// <summary>
    /// Renders the current frame through the SNES PPU, applying battle HDMA/dual-layer/letterbox compositing during
    /// combat or the retail battle swirl wipe while transitioning into combat.
    /// </summary>
    public Wol.Engine.Imaging.RasterImage RenderFrame(Wol.Engine.SNES.SnesVideo video)
    {
        if (_battle.IsActive || _interludeOpen) return _battleBackgrounds.RenderComposite(video);
        var frame = video.Render();
        if (_swirlFrames > 0) ApplyBattleSwirl(frame.Pixels);
        return frame;
    }

    private void ApplyBattleSwirl(byte[] rgba)
    {
        float progress = 1f - (_swirlFrames / (float)_swirlTotalFrames);
        float maxRadius = 175f;
        float radius = progress * maxRadius;
        (byte sr, byte sg, byte sb) = _swirlStyle switch
        {
            1 => ((byte)32, (byte)208, (byte)80),   // retail Green Swirl (player advantage / back attack)
            2 => ((byte)232, (byte)32, (byte)48),   // retail Red Swirl (enemy ambush)
            3 => ((byte)160, (byte)32, (byte)224),  // retail Purple Swirl (boss encounter)
            _ => ((byte)24, (byte)48, (byte)128),   // retail normal encounter swirl
        };
        for (int y = 0; y < 224; y++)
        {
            float dy = y - 112f;
            int row = y * 256 * 4;
            for (int x = 0; x < 256; x++)
            {
                float dx = x - 128f;
                float dist = MathF.Sqrt(dx * dx + dy * dy);
                float angle = MathF.Atan2(dy, dx);
                // Periodic 2-arm spiral with integer angular frequency (no branch-cut seam at +-pi).
                float wobble = 14f * MathF.Sin(2f * angle - progress * 10f);
                if (dist + wobble > maxRadius - radius * 1.15f || dist - wobble < radius * 0.72f)
                {
                    int at = row + x * 4;
                    bool band = MathF.Sin(2f * angle + dist * 0.16f - progress * 14f) >= 0f;
                    if (progress > 0.78f)
                    {
                        rgba[at] = 0; rgba[at + 1] = 0; rgba[at + 2] = 0; rgba[at + 3] = 255;
                    }
                    else
                    {
                        rgba[at] = band ? sr : (byte)(sr >> 1);
                        rgba[at + 1] = band ? sg : (byte)(sg >> 1);
                        rgba[at + 2] = band ? sb : (byte)(sb >> 1);
                        rgba[at + 3] = 255;
                    }
                }
            }
        }
    }

    /// <summary>Starts a multi-enemy encounter from <see cref="EnemyGroupTable"/>.</summary>
    public void StartBattleGroup(int groupId, byte swirlStyle = 0)
    {
        _battleWasActive = true;
        _battle.StartGroup(_game.Display, groupId, swirlStyle);
        PlayMusic(_battle.BattleMusicTrack);
    }

    private void StepFrame()
    {
        var display = _game.Display;
        ushort pressed = _game.NewlyPressed;
        ushort held = _game.Held;

        if (_doorCooldown > 0) _doorCooldown--;
        if (_battleInvulnFrames > 0) _battleInvulnFrames--;

        if (_swirlFrames > 0)
        {
            if (--_swirlFrames == 0 && _pendingBattleGroup >= 0)
            {
                int gid = _pendingBattleGroup;
                byte style = _swirlStyle;
                _pendingBattleGroup = -1;
                StartBattleGroup(gid, style);
            }
            return;
        }

        if (_battle.IsActive)
        {
            _battle.StepFrame(display, pressed);
            if (_battle.BattleMusicTrack > 0 && _battle.BattleMusicTrack != LastMusicTrack)
                PlayMusic(_battle.BattleMusicTrack);
            return;
        }
        if (_battleWasActive)
        {
            _battleWasActive = false;
            _battleInvulnFrames = 120;
            if (_battle.Result == BattleEngine.Outcome.Defeat)
            {
                // Retail defeat recovery: halve cash on hand, restore leader HP (0 PP), clear battle statuses, return to last checkpoint.
                _state.Money /= 2;
                _state.Leader.Hp = _state.Leader.MaxHp;
                _state.Leader.Pp = 0;
                foreach (var ch in _state.Characters) ch.ClearBattleStatuses();
                _state.LeaderX = _state.RespawnX;
                _state.LeaderY = _state.RespawnY;
                _state.LeaderDirection = GameState.DirectionDown;
                ResetTrail();
            }
            _sprites.LoadPalettes(display);
            _sprites.ClearTileCache();
            _map.InvalidateTileset();
            UpdateCamera();
            RefreshNpcs(force: true);
            _map.RenderViewport(display, CameraX, CameraY, _state);
            PlayMusic(_areaMusicTrack);
        }
        if (_ending.IsActive)
        {
            if (!_ending.StepFrame(display, pressed))
            {
                display.MainScreen = 0x13;
                _window.ApplyFlavorPalette(_state.WindowFlavor);
                _sprites.LoadPalettes(display);
                _sprites.ClearTileCache();
                _map.InvalidateTileset();
                UpdateCamera();
                _map.RenderViewport(display, CameraX, CameraY, _state);
                RenderSprites(display);
            }
            return;
        }
        if (_interludeOpen)
        {
            if ((pressed & EarthBoundGame.ButtonA) != 0)
            {
                _interludePage++;
                int start = _interludePage * 4;
                if (start < _interludeLines.Length)
                {
                    int take = Math.Min(4, _interludeLines.Length - start);
                    _window.DrawDialogue(_interludeLines[start..(start + take)], showPrompt: true);
                    _battleBackgrounds.StepFrame(display);
                    return;
                }
                CloseInterlude(display);
                return;
            }
            if ((pressed & (EarthBoundGame.ButtonB | EarthBoundGame.ButtonStart)) != 0)
            {
                CloseInterlude(display);
                return;
            }
            _battleBackgrounds.StepFrame(display);
            return;
        }
        if (_townMapOpen)
        {
            if (_townMapIllustrated)
            {
                if ((pressed & EarthBoundGame.ButtonLeft) != 0)
                {
                    int next = (_townMap.CurrentMapIndex + TownMap.MapCount - 1) % TownMap.MapCount;
                    _townMap.Load(display, next, _state);
                }
                else if ((pressed & EarthBoundGame.ButtonRight) != 0)
                {
                    int next = (_townMap.CurrentMapIndex + 1) % TownMap.MapCount;
                    _townMap.Load(display, next, _state);
                }
                else if ((pressed & (EarthBoundGame.ButtonSelect | EarthBoundGame.ButtonX | EarthBoundGame.ButtonB | EarthBoundGame.ButtonA)) != 0)
                {
                    _townMapOpen = false;
                    _townMapIllustrated = false;
                    _window.ApplyFlavorPalette(_state.WindowFlavor);
                    _sprites.LoadPalettes(display);
                    _sprites.ClearTileCache();
                    _map.InvalidateTileset();
                    UpdateCamera();
                    _map.RenderViewport(display, CameraX, CameraY, _state);
                    RenderSprites(display);
                    return;
                }
                _townMap.StepFrame(display, _state);
                return;
            }
            if ((pressed & (EarthBoundGame.ButtonSelect | EarthBoundGame.ButtonX | EarthBoundGame.ButtonB | EarthBoundGame.ButtonA)) != 0)
            {
                _townMapOpen = false;
                _window.Clear();
            }
        }
        else if (_phoneMenu.IsOpen)
        {
            _phoneMenu.Step(pressed);
        }
        else if (_amountPrompt.IsOpen)
        {
            _amountPrompt.Step(pressed);
            if (!_amountPrompt.IsOpen)
            {
                _textScripts.SetWindowResult((uint)_amountPrompt.Result);
                // The number entry has taken the dialogue window over: the script's own lines are drawn again.
                _lastRenderedDialogue = "";
            }
        }
        else if (_shopMenu.IsOpen)
        {
            _shopMenu.Step(pressed);
            if (!_shopMenu.IsOpen) _textScripts.SetShopResult((uint)_shopMenu.Result);
        }
        else if (_itemList.IsOpen)
        {
            _itemList.Step(pressed);
            // The retail's list window leaves what the player picked in the working register. When the
            // overworld's own Give command opened the window, the pick goes back to the menu instead.
            if (!_itemList.IsOpen)
            {
                if (_menu.IsOpen) _menu.PickedMember = _itemList.Result;
                else _textScripts.SetWindowResult((uint)_itemList.Result);
            }
        }
        else if (_textScripts.IsRunning)
        {
            _textScripts.StepFrame(pressed);
            RenderDialogueIfChanged();
            // The shopkeeper's line, said when the player buys the Lucky sandwich. The retail's own shop
            // script says it after the purchase.
            string chatter = _textScripts.TakeChatter();
            if (chatter.Length > 0) _window.DrawDialogue(new[] { chatter }, showPrompt: true);
        }
        else if (_menu.IsOpen)
        {
            var action = _menu.Step(pressed);
            if (action == OverworldMenu.ActionResult.TalkOrCheck)
                TryInteractWithFacingNpc();
        }
        else
        {
            if (_dialogueWasOpen)
            {
                _window.Clear();
                _dialogueWasOpen = false;
                _lastRenderedDialogue = "";
                RefreshNpcs(force: true); // event flags may have changed NPC visibility
            }
            if (_statusBannerFrames > 0)
            {
                if (--_statusBannerFrames == 0) _window.Clear();
            }

            if ((pressed & EarthBoundGame.ButtonStart) != 0)
            {
                SaveGame();
            }
            else if ((pressed & EarthBoundGame.ButtonSelect) != 0)
            {
                OpenTownMap();
                if (_townMapIllustrated) return;
            }
            else if ((pressed & (EarthBoundGame.ButtonX | EarthBoundGame.ButtonY)) != 0)
            {
                _menu.Open();
            }
            else if ((pressed & (EarthBoundGame.ButtonA | EarthBoundGame.ButtonL)) != 0)
            {
                // Nothing to talk to: the retail shows nothing at all.
                TryInteractWithFacingNpc();
            }
            else if ((pressed & EarthBoundGame.ButtonB) != 0 && _state.RidingBicycle)
            {
                _state.RidingBicycle = false;
            }
            else
            {
                StepMovement(held);
                CheckDoorWarp();
                StepOverworldEnemies();
                StepWanderingNpcs();
            }
        }

        UpdateCamera();
        UpdateReachedTown();
        RefreshNpcs(force: false);
        _game.Scripts.CameraX = (ushort)CameraX;
        _game.Scripts.CameraY = (ushort)CameraY;
        _map.RenderViewport(display, CameraX, CameraY, _state);
        _map.StepTileAnimations(display);
        RenderSprites(display);
        // The retail's own list window stands over the dialogue window: the recording of the shop's sell
        // list shows the shopkeeper's line in the dialogue window and the list of the items to sell in a
        // window of its own below it, so the list is drawn last.
        if (_itemList.IsOpen) _itemList.Redraw();
    }

    private void StepMovement(ushort held)
    {
        int speed = _state.RidingBicycle ? WalkSpeed * 2 : WalkSpeed;
        int dx = 0, dy = 0;
        if ((held & EarthBoundGame.ButtonLeft) != 0) dx -= speed;
        if ((held & EarthBoundGame.ButtonRight) != 0) dx += speed;
        if ((held & EarthBoundGame.ButtonUp) != 0) dy -= speed;
        if ((held & EarthBoundGame.ButtonDown) != 0) dy += speed;

        // Retail Mushroomized ailment scrambles D-pad directions periodically while walking.
        if ((dx != 0 || dy != 0) && _state.Leader.HasAilment(StatusAilment.Mashroomized))
        {
            int rot = (_walkTicks >> 6) & 3;
            (dx, dy) = rot switch
            {
                1 => (-dy, dx),
                2 => (-dx, -dy),
                3 => (dy, -dx),
                _ => (dx, dy),
            };
        }

        if (dx == 0 && dy == 0)
        {
            _walkTicks = 0;
            return;
        }

        _walkTicks++;
        _state.LeaderDirection = (dx, dy) switch
        {
            (0, < 0) => 0,
            (> 0, < 0) => 1,
            (> 0, 0) => 2,
            (> 0, > 0) => 3,
            (0, > 0) => 4,
            (< 0, > 0) => 5,
            (< 0, 0) => 6,
            _ => 7,
        };

        int prevX = _state.LeaderX, prevY = _state.LeaderY;
        int nextX = Math.Clamp(_state.LeaderX + dx, 0, OverworldMap.WorldWidth - 1);
        if (dx != 0 && !_map.IsSolid(nextX, _state.LeaderY) && !IsBlockedByNpc(nextX, _state.LeaderY, prevX, prevY))
            _state.LeaderX = (ushort)nextX;

        int nextY = Math.Clamp(_state.LeaderY + dy, 0, OverworldMap.WorldHeight - 1);
        if (dy != 0 && !_map.IsSolid(_state.LeaderX, nextY) && !IsBlockedByNpc(_state.LeaderX, nextY, prevX, prevY))
            _state.LeaderY = (ushort)nextY;

        if (_state.LeaderX != prevX || _state.LeaderY != prevY)
        {
            _trailHead = (_trailHead + 1) & 63;
            _trail[_trailHead] = (_state.LeaderX, _state.LeaderY, _state.LeaderDirection);
            if ((_walkTicks % 180) == 0 && !_textScripts.IsRunning && !_menu.IsOpen)
            {
                foreach (byte pid in _state.Party)
                {
                    if (pid is >= 1 and <= 4)
                    {
                        var ch = _state.Characters[pid - 1];
                        int scriptAddr = ch.HasAilment(StatusAilment.Poisoned) ? 0xEF7787
                            : ch.HasAilment(StatusAilment.Sunstroke) ? 0xEF7768
                            : ch.HasAilment(StatusAilment.Nauseous) ? 0xEF77B1
                            : ch.HasAilment(StatusAilment.Sniffling) ? 0xEF77DB
                            : 0;
                        if (scriptAddr != 0 && ch.Hp > 1)
                        {
                            int dmg = Math.Min(ch.Hp - 1, Random.Shared.Next(2, 6));
                            ch.Hp -= (ushort)dmg;
                            _textScripts.Start(scriptAddr);
                            _textScripts.ActorName = ch.Name;
                            _textScripts.SubjectName = ch.Name;
                            _textScripts.WorkingRegister = (uint)dmg;
                            break;
                        }
                    }
                }
            }
        }
    }

    private bool IsBlockedByNpc(int nx, int ny, int prevX, int prevY)
    {
        foreach (var npc in _visibleNpcs)
        {
            if (npc.Config.Type is not (1 or 2)) continue;
            int dxNew = nx - npc.X, dyNew = ny - npc.Y;
            int distNewSq = dxNew * dxNew + dyNew * dyNew;
            if (distNewSq >= 10 * 10) continue;
            int dxOld = prevX - npc.X, dyOld = prevY - npc.Y;
            if (distNewSq < dxOld * dxOld + dyOld * dyOld) return true;
        }
        return false;
    }

    private void CheckDoorWarp()
    {
        if (_doorCooldown > 0) return;
        var door = _doors.FindTriggeredDoor(_state.LeaderX, _state.LeaderY, _state);
        if (door == null) return;
        if (door.Value.TextAddress != 0)
        {
            RunTextScript(door.Value.TextAddress);
        }
        if (door.Value.Type == DoorTable.TypeSwitch)
        {
            _doorCooldown = 30;
            return;
        }
        _state.LeaderX = (ushort)Math.Clamp(door.Value.DestX, 0, OverworldMap.WorldWidth - 1);
        _state.LeaderY = (ushort)Math.Clamp(door.Value.DestY, 0, OverworldMap.WorldHeight - 1);
        _state.LeaderDirection = door.Value.DestDirection;
        _state.RidingBicycle = false;
        _doorCooldown = 30;
        ResetTrail();
        _sprites.ClearTileCache();
        RefreshNpcs(force: true);
        _game.Display.Brightness = 0;
        _game.Display.StartBrightnessFade(step: 2, period: 0);
    }

    /// <summary>Finds an NPC in front of Ness within 24 px, turns them toward Ness, and runs their retail text script.</summary>
    public bool TryInteractWithFacingNpc()
    {
        var (fx, fy) = _state.LeaderDirection switch
        {
            0 => (0, -14),
            1 => (10, -10),
            2 => (14, 0),
            3 => (10, 10),
            4 => (0, 14),
            5 => (-10, 10),
            6 => (-14, 0),
            _ => (-10, -10),
        };
        int probeX = _state.LeaderX + fx;
        int probeY = _state.LeaderY + fy;

        PlacedNpc? closest = null;
        int bestDistSq = 24 * 24;
        foreach (var npc in _visibleNpcs)
        {
            int dx = npc.X - probeX;
            int dy = npc.Y - probeY;
            int distSq = dx * dx + dy * dy;
            if (distSq < bestDistSq && npc.Config.PrimaryTextAddress != 0)
            {
                bestDistSq = distSq;
                closest = npc;
            }
        }
        if (closest == null)
        {
            var obj = _doors.FindNearbyObject(probeX, probeY);
            if (obj != null && obj.Value.TextAddress != 0)
            {
                RunTextScript(obj.Value.TextAddress);
                return true;
            }
            return false;
        }

        // Turn person NPCs (Type == 1) to face Ness; signs/objects/presents do not rotate.
        if (closest.Config.Type == 1)
            closest.Direction = (byte)((_state.LeaderDirection + 4) & 7);
        if (_state.WearingPajamas && closest.TptId is 14 or 15)
            _state.WearingPajamas = false;
        RunTextScript(closest.Config.PrimaryTextAddress);
        return true;
    }

    private void RefreshNpcs(bool force)
    {
        int areaKey = ((CameraY >> 8) << 8) | (CameraX >> 8);
        if (!force && areaKey == _lastAreaKey) return;
        _lastAreaKey = areaKey;
        _npcs.CollectVisible(CameraX, CameraY, _state, _visibleNpcs);
        _enemySpawns.SpawnForViewport(CameraX, CameraY, _overworldEnemies, _state, _map);
        int sectorSong = _map.ResolveSectorMusic(_state.LeaderX, _state.LeaderY, _state);
        int resolvedTrack = sectorSong > 0 && sectorSong <= SpcPackTable.SongCount ? sectorSong : _areaMusicTrack;
        if (resolvedTrack != _areaMusicTrack)
        {
            _areaMusicTrack = resolvedTrack;
            if (!_battle.IsActive) PlayMusic(_areaMusicTrack);
        }
    }

    /// <summary>
    /// Notes the town the party has reached and raises the difficulty's stage for it. The retail PSI Teleport
    /// destinations are the points you arrive at in each town, and the retail table lists them in the game's order
    /// (Onett, Twoson, Threed, then the rest), so the stage is the destination's place in that order, capped at
    /// Threed and beyond.
    ///
    /// Two things happen when the party is standing in a town. The retail one: the town's event flag is set, which
    /// is how the cartridge records that the party has been there, so that PSI Teleport offers only the towns the
    /// party has reached. The port's own one: the difficulty's stage, which writes nothing but the difficulty's own
    /// state. The difficulty is not what sets the retail flag, and the retail flag is not what moves the difficulty.
    /// </summary>
    /// <summary>
    /// The retail's own entry script for the town the given PSI Teleport destination names. Each of those
    /// scripts begins by raising the town's event flag — the flag the PSI Teleport table names the town by —
    /// and then does the town's own set-up.
    /// </summary>
    private int TownScriptFor(int destinationIndex)
    {
        // The table's entries are the scripts of the towns the retail's own list names, in the order of the
        // teleport table: Onett, Twoson, Threed, Winters, Dalaam, Fourside, Summers, Scaraba, the rest.
        int[] table = TownScriptTable;
        return destinationIndex >= 0 && destinationIndex < table.Length ? table[destinationIndex] : 0;
    }

    /// <summary>
    /// The retail's town entry scripts, in the order of the PSI Teleport table they belong to: Onett,
    /// Twoson, Threed, Saturn Valley, Fourside, Winters, Summers, Scaraba, Dalaam, Deep Darkness, Tenda
    /// Village, Underworld, the blank slot, Dusty Dunes and the two blank slots. Each begins by raising that
    /// town's event flag — the flag the PSI Teleport table names the town by — and then does the town's own
    /// set-up, so the port runs the retail's own script on arrival. Saturn Valley's is the area script at
    /// $EF:3A2E, which raises $D5 like the others.
    /// </summary>
    private static readonly int[] TownScriptTable =
    {
        0xD91C82,   // Onett
        0xCA0565,   // Twoson
        0xC79CB4,   // Threed
        0xEF3A2E,   // Saturn Valley
        0xC78A97,   // Fourside
        0xC7A046,   // Winters
        0xC92091,   // Summers
        0xC92DDA,   // Scaraba
        0xC921F2,   // Dalaam
        0xC935A4,   // Deep Darkness
        0xC40E31,   // Tenda Village
        0xC7BD82,   // Underworld
        0,          // the blank slot
        0xDF7CE8,   // Dusty Dunes
        0,          // the blank slot
        0,          // the blank slot
    };

    /// <summary>
    /// Runs the part of the retail's town entry script that the installation can reach: the raising of the
    /// town's event flag, which is what makes PSI Teleport offer that town. The rest of the script — the
    /// town's music, its doors and its NPCs — calls into the cartridge's code bank, which the installation
    /// does not keep.
    /// </summary>
    private void RunTownEntryScript(int address)
    {
        var interp = new TextScriptInterpreter(_game.Rom, _state);
        interp.Start(address);
        // The script raises its flag first and then does the town's set-up, which calls into the code
        // bank. One step runs the flag and stops before the set-up.
        interp.StepFrame(0);
    }

    private void UpdateReachedTown()
    {
        for (int i = 0; i < _townPoints.Length; i++)
        {
            var (x, y) = _townPoints[i];
            if (x == 0 && y == 0) continue;
            int dx = x - _state.LeaderX, dy = y - _state.LeaderY;
            if (dx * dx + dy * dy > TownStageRadius * TownStageRadius) continue;
            int stage = Math.Min(i, 2);
            if (stage > _state.DifficultyStage) _state.DifficultyStage = stage;
            // The retail raises the town's event flag in that town's own entry script, which runs when the
            // party first arrives there. The script also does the town's set-up, but it calls into the
            // cartridge's code bank, which the installation does not keep, so the port runs the part of it
            // that is reachable: the raising of the flag.
            if (!_townVisited[i])
            {
                _townVisited[i] = true;
                if (_townScripts[i] != 0) RunTownEntryScript(_townScripts[i]);
            }
        }
    }

    private void StepWanderingNpcs()
    {
        foreach (var npc in _visibleNpcs)
        {
            if (npc.Config.MovementScript == 0 || npc.Config.MovementScript == 12) continue;
            if (++npc.WanderTimer < 90) continue;
            npc.WanderTimer = 0;

            int dir = (npc.TptId + _walkTicks) & 3;
            var (dx, dy, facing) = dir switch
            {
                0 => (0, -4, (byte)0),
                1 => (4, 0, (byte)2),
                2 => (0, 4, (byte)4),
                _ => (-4, 0, (byte)6),
            };
            npc.Direction = facing;
            int nx = npc.X + dx, ny = npc.Y + dy;
            if (Math.Abs(nx - npc.HomeX) <= 24 && Math.Abs(ny - npc.HomeY) <= 24 && !_map.IsSolid(nx, ny))
            {
                npc.X = nx;
                npc.Y = ny;
            }
        }
    }

    private void StepOverworldEnemies()
    {
        if (_overworldEnemies.Count == 0) return;
        for (int i = _overworldEnemies.Count - 1; i >= 0; i--)
        {
            var e = _overworldEnemies[i];
            e.PatrolTicks++;
            int dx = _state.LeaderX - e.X;
            int dy = _state.LeaderY - e.Y;
            int distSq = dx * dx + dy * dy;

            if (_battleInvulnFrames == 0 && distSq < 12 * 12)
            {
                _overworldEnemies.RemoveAt(i);
                // Retail Instant Win: if party leader vastly outlevels a non-boss group and approaches from behind (or >= +15 levels),
                // award EXP and bank money immediately without entering battle.
                var grp = _enemyGroups.Read(e.EnemyGroupId);
                bool playerBehindEnemy = IsFacingSameGeneralDirection(_state.LeaderDirection, e.Direction);
                bool enemyBehindPlayer = !playerBehindEnemy && IsEnemyBehindLeader(_state.LeaderDirection, dx, dy);
                if (grp.EnemyIds.Length > 0 && CanInstantWin(grp, playerBehindEnemy))
                {
                    ApplyInstantWin(grp);
                    return;
                }
                bool isBossGroup = false;
                foreach (int eid in grp.EnemyIds)
                    if (_enemies.Read(eid).BossFlag != 0) { isBossGroup = true; break; }
                byte swirlStyle = isBossGroup ? (byte)3
                    : playerBehindEnemy ? (byte)1
                    : enemyBehindPlayer ? (byte)2
                    : (byte)0;
                StartBattleSwirl(e.EnemyGroupId, swirlStyle);
                return;
            }

            // Chase (or flee if party leader vastly outlevels the enemy) when within 80 px (every 2nd frame).
            if (distSq < 80 * 80 && (e.PatrolTicks & 1) == 0)
            {
                var grp = _enemyGroups.Read(e.EnemyGroupId);
                bool flee = grp.EnemyIds.Length > 0 && _state.Leader.Level >= _enemies.Read(grp.EnemyIds[0]).Level + 12;
                int sx = flee ? -Math.Sign(dx) : Math.Sign(dx);
                int sy = flee ? -Math.Sign(dy) : Math.Sign(dy);
                if (sx != 0 && !_map.IsSolid(e.X + sx, e.Y)) e.X += sx;
                if (sy != 0 && !_map.IsSolid(e.X, e.Y + sy)) e.Y += sy;
                e.Direction = Math.Abs(dx) >= Math.Abs(dy) ? (byte)(sx > 0 ? 2 : 6) : (byte)(sy > 0 ? 4 : 0);
            }
        }
    }

    private bool CanInstantWin(EnemyGroupConfig group, bool greenSwirl)
    {
        int leaderOffense = _state.Leader.EffectiveOffense(_items);
        foreach (int eid in group.EnemyIds)
        {
            var cfg = _enemies.Read(eid);
            if (cfg.BossFlag != 0 || cfg.Unrunnable != 0) return false;
            int requiredOffense = greenSwirl ? cfg.Hp / 2 : cfg.Hp;
            if (leaderOffense < Math.Max(20, requiredOffense) || _state.Leader.Level < cfg.Level + 10)
                return false;
        }
        return true;
    }

    private void ApplyInstantWin(EnemyGroupConfig group)
    {
        uint totalExp = 0;
        int totalMoney = 0;
        EnemyConfig? lastEnemy = null;
        foreach (int eid in group.EnemyIds)
        {
            var cfg = _enemies.Read(eid);
            totalExp += cfg.Experience;
            totalMoney += cfg.Money;
            lastEnemy = cfg;
        }
        _state.BankMoney = Math.Min(GameState.MaxBankMoney, _state.BankMoney + totalMoney);

        int livingCount = 0;
        foreach (byte pid in _state.Party)
            if (pid is >= 1 and <= 4 && _state.Characters[pid - 1].Hp > 0) livingCount++;
        uint expPerMember = livingCount > 0 ? Math.Max(1u, totalExp / (uint)livingCount) : totalExp;

        var banner = new List<string> { "YOU WON!", $"+{totalExp} EXP  +{GameState.MoneyText(totalMoney)}" };
        foreach (byte pid in _state.Party)
        {
            if (pid is not (>= 1 and <= 4)) continue;
            var ch = _state.Characters[pid - 1];
            if (ch.Hp == 0) continue;
            ch.Experience += (int)expPerMember;
            if (_expTable.ApplyLevelUps(ch, _psi, Random.Shared))
                banner.Add($"{ch.Name} reached Level {ch.Level}!");
        }
        if (lastEnemy is { DropItemId: > 0 } drop && Random.Shared.Next(128) < (1 << Math.Clamp((int)drop.DropRate, 0, 7)))
        {
            int empty = Array.IndexOf(_state.Leader.Inventory, (byte)0);
            if (empty >= 0)
            {
                _state.Leader.Inventory[empty] = drop.DropItemId;
                banner.Add($"Got a present: {_items.Read(drop.DropItemId).Name}!");
            }
        }
        _window.DrawDialogue(banner.ToArray());
        _statusBannerFrames = 90;
        _battleInvulnFrames = 60;
    }

    private static bool IsFacingSameGeneralDirection(byte a, byte b)
    {
        int diff = Math.Abs(a - b);
        return diff <= 1 || diff >= 7;
    }

    private static bool IsEnemyBehindLeader(byte leaderDir, int dxLeaderMinusEnemy, int dyLeaderMinusEnemy) => leaderDir switch
    {
        0 => dyLeaderMinusEnemy < 0, // facing Up -> enemy is below (dy < 0)
        2 => dxLeaderMinusEnemy > 0, // facing Right -> enemy is left (dx > 0)
        4 => dyLeaderMinusEnemy > 0, // facing Down -> enemy is above (dy > 0)
        6 => dxLeaderMinusEnemy < 0, // facing Left -> enemy is right (dx < 0)
        _ => false,
    };

    private void RenderSprites(Display display)
    {
        _sprites.BeginFrame(display.Video);

        // Collect party members (from caterpillar trail) + visible NPCs, then sort back-to-front by world Y.
        int walkFrame = (_walkTicks >> 3) & 1;
        var centerSector = _map.SectorAt(_state.LeaderX, _state.LeaderY);
        bool miniParty = centerSector.MapTileset == 0 && centerSector.PaletteIndex == 1; // Lost Underworld mini-sprites
        var drawList = new List<(int Y, int X, int Group, int Dir, int Frame)>(_visibleNpcs.Count + _state.Party.Count);
        if (!_sleepingInBed)
        {
            for (int p = 0; p < _state.Party.Count; p++)
            {
                byte memberId = _state.Party[p];
                bool ghost = memberId is >= 1 and <= 4 && _state.Characters[memberId - 1].Hp == 0;
                bool ridingBike = p == 0 && _state.RidingBicycle;
                int group = PartyMemberSpriteGroup(memberId, _state.WearingPajamas, miniParty, ridingBike, ghost);
                int trailIdx = (_trailHead - p * 12) & 63;
                var pos = p == 0 ? (_state.LeaderX, _state.LeaderY, _state.LeaderDirection) : _trail[trailIdx];
                drawList.Add((pos.Item2, pos.Item1, group, pos.Item3, walkFrame));
            }
        }
        bool indoorStrip = (_state.LeaderX >> 8) >= 24;
        bool indoorTileset = centerSector.DrawingTileset is 10 or 11 or 12 or 14 or 15;
        int roomMinY = (_state.LeaderY >> 7) << 7;
        int roomMaxY = roomMinY + 128;
        foreach (var npc in _visibleNpcs)
        {
            if (indoorStrip && (npc.Y < roomMinY || npc.Y >= roomMaxY)) continue;
            if ((indoorStrip || indoorTileset) && _map.SectorAt(npc.X, npc.Y) != centerSector) continue;
            int npcFrame = (npc.Config.MovementScript != 0 && npc.Config.MovementScript != 12) ? ((npc.WanderTimer >> 4) & 1) : 0;
            drawList.Add((npc.Y, npc.X, npc.Config.SpriteGroup, npc.Direction, npcFrame));
        }
        foreach (var enemy in _overworldEnemies)
            drawList.Add((enemy.Y, enemy.X, enemy.SpriteGroup, enemy.Direction, (enemy.PatrolTicks >> 4) & 1));

        drawList.Sort((a, b) => a.Y.CompareTo(b.Y));
        foreach (var s in drawList)
            _sprites.Draw(display.Video, s.Group, s.Dir, s.Frame, s.X - CameraX, s.Y - CameraY, priority: 2, submerged: _map.IsWater(s.X, s.Y));
    }

    private static int PartyMemberSpriteGroup(byte memberId, bool pajamas, bool mini, bool ridingBike, bool ghost)
    {
        if (ghost) return 12;      // Retail unconscious ghost ($C0:788F)
        if (ridingBike) return 7;  // Retail Bicycle Ness ($C0:78F5)
        return (memberId, mini) switch
        {
            (1, true) => 27,  // Mini Ness (Lost Underworld)
            (2, true) => 28,  // Mini Paula
            (3, true) => 29,  // Mini Jeff
            (4, true) => 30,  // Mini Poo
            (1, false) => pajamas ? OverworldSprites.PajamaNessSpriteGroup : OverworldSprites.NessSpriteGroup,
            (2, false) => 2,   // Paula
            (3, false) => 3,   // Jeff
            (4, false) => 4,   // Poo
            (5, _) => 5,   // Pokey
            (6, _) => 6,   // Picky
            (7, _) => 40,  // King
            (8, _) => 17,  // Tony
            (9, _) => 106, // Bubble Monkey
            (10, _) => 290, // Dungeon Man
            (11, _) => 289, // Flying Man
            (16, _) => 384, // Buzz Buzz
            _ => OverworldSprites.NessSpriteGroup,
        };
    }

    private void UpdateCamera()
    {
        CameraX = Math.Clamp(_state.LeaderX - 128, 0, OverworldMap.WorldWidth - 256);
        CameraY = Math.Clamp(_state.LeaderY - 112, 0, OverworldMap.WorldHeight - 224);
    }

    private void RenderDialogueIfChanged()
    {
        if (!_textScripts.WindowOpen)
        {
            if (_lastRenderedDialogue.Length > 0) { _window.Clear(); _lastRenderedDialogue = ""; }
            return;
        }
        // The number entry is the dialogue window's own last line: the retail's ATM script writes the
        // amount there ("  $" and the amount, $C6:2DDB), so the script's own text must not be drawn over
        // the entry while it is up.
        if (_amountPrompt.IsOpen) return;
        if (_textScripts.WaitingForChoice && _textScripts.Choices.Count > 0)
        {
            var labels = new string[_textScripts.Choices.Count];
            for (int i = 0; i < labels.Length; i++) labels[i] = _textScripts.Choices[i].Label;
            string key = "CHOICE:" + string.Join("|", labels);
            if (key != _lastRenderedDialogue || _lastRenderedCursor != _textScripts.ChoiceCursor)
            {
                _window.DrawDialogue(labels, cursorLine: _textScripts.ChoiceCursor);
                _lastRenderedDialogue = key;
                _lastRenderedCursor = _textScripts.ChoiceCursor;
            }
            return;
        }
        var lines = _textScripts.VisibleLines();
        string joined = string.Join("\n", lines) + (_textScripts.WaitingForButton ? "\u25BC" : "");
        if (joined != _lastRenderedDialogue)
        {
            _window.DrawDialogue(lines, showPrompt: _textScripts.WaitingForButton);
            _lastRenderedDialogue = joined;
            _lastRenderedCursor = -1;
        }
    }

    // ---- ITextScriptHost implementation.

    public void PlayMusic(int track)
    {
        LastMusicTrack = track;
        _synth.LoadSong(track);
    }

    private int _pendingSfx;

    /// <summary>Takes and clears any one-shot retail SFX triggered by scripts or menus (0 = none).</summary>
    public int TakePendingSfx()
    {
        int sfx = _pendingSfx;
        _pendingSfx = 0;
        return sfx;
    }

    public void PlaySoundEffect(int sfx)
    {
        if (sfx <= 0) return;
        _pendingSfx = sfx;
        _synth.PlaySfx(sfx);
    }

    public void Teleport(int destination, int style)
    {
        var (x, y) = _teleports.ReadDestination(destination);
        if (x == 0 && y == 0) return;
        _state.LeaderX = (ushort)x;
        _state.LeaderY = (ushort)y;
        ResetTrail();
        _sprites.ClearTileCache();
        RefreshNpcs(force: true);
    }

    public void TriggerBattle(int enemyGroup) => StartBattleGroup(enemyGroup);

    public void OpenShop(int shopId)
    {
        // The shop list takes over the screen; the shop script's own lines start again after it closes.
        _textScripts.ClearText();
        _shopMenu.Open(shopId);
    }

    /// <summary>True while a host-owned window is open, so the running script waits for the player.</summary>
    public bool IsBlockingUiOpen() => _shopMenu.IsOpen || _amountPrompt.IsOpen || _phoneMenu.IsOpen || _itemList.IsOpen || _townMapOpen;


    /// <summary>
    /// Opens the retail's own list window ($19 $19): the list of the party's members (0) or the items
    /// the member the running script is about is carrying (1).
    /// </summary>
    /// <summary>
    /// The party member the running script named with $19 $10: the member whose items the list window
    /// offers.
    /// </summary>
    public void SetListMemberId(byte memberId) => _listMemberId = memberId;

    public void OpenItemList(byte which)
    {
        // The retail's list window: the party (0) or the items to sell (1). The member whose items they
        // are is the one the script last named with $19 $10, the opcode that reads the party member's id.
        byte member = _listMemberId is >= 1 and <= 4 ? _listMemberId : _state.Leader.Id;
        _itemList.Open(which, member);
    }

    /// <summary>
    /// The party member the running script last named with $19 $10: the member whose items the list window
    /// offers. The retail's own scripts set it before they open the window.
    /// </summary>
    public byte ListMemberId
    {
        get => _listMemberId;
        set => _listMemberId = value;
    }

    /// <summary>
    /// Opens the retail's own list window: the party's members (0) or the items to sell (1), the way the
    /// retail's own scripts ask for it with $19 $19.
    /// </summary>
    public void OpenListWindow(byte which, byte memberId) => _itemList.Open(which, memberId);

    /// <summary>
    /// Opens the retail's own window that picks the party member an item is used on ($1A $09): the list
    /// of the party's members.
    /// </summary>
    public void OpenPartyList() => _itemList.Open(0, _state.Leader.Id);

    /// <summary>
    /// The shopkeeper's line, said when the player buys the Lucky sandwich: the retail's own chatter table
    /// at $C5:00E1, and the line whose flag the game has set.
    /// </summary>
    public string ShopChatterLine()
    {
        var line = _shopChatter.LineFor(flag => _state.GetFlag(flag));
        if (line is null) return "";
        // The line is the cartridge's own script, run the way the retail runs it.
        return TextScriptInterpreter.FieldLine(_game.Rom, _state, line.Value.ScriptAddress, _state.Leader.Name);
    }

    /// <summary>Opens the engine's number-entry window ($18 $05); the amount the player enters is left in the working register.</summary>
    public void OpenAmountPrompt() => _amountPrompt.Open(_textScripts.VisibleLines());

    /// <summary>True while the retail's number-entry window is up: the script waits for the amount.</summary>
    public bool IsAmountPromptOpen() => _amountPrompt.IsOpen;

    public void OpenPhone() => _phoneMenu.Open();

    /// <summary>
    /// Handles retail special events ($1F $41): 1 = Saturn Valley Coffee Break (BG 228+229, text $E1:0000),
    /// 2 = Dalaam Tea Break (BG 230+231, text $E1:064A), decoded directly from the installed cartridge.
    /// </summary>
    public void SpecialEvent(byte id)
    {
        if (id == 3)
        {
            _interludeOpen = false;
            _ending.Start(_game.Display);
            return;
        }
        if (id is 1 or 2)
        {
            _interludeOpen = true;
            _interludePage = 0;
            _sprites.BeginFrame(_game.Display.Video);
            int bg1 = id == 1 ? 228 : 230;
            int bg2 = id == 1 ? 229 : 231;
            _battleBackgrounds.Load(_game.Display, bg1, bg2);
            _interludeLines = DecodeInterludeLines(id == 1 ? 0xE10000 : 0xE1064A, maxLines: 64);
            int take = Math.Min(4, _interludeLines.Length);
            _window.DrawDialogue(_interludeLines[..take], showPrompt: true);
        }
    }

    private void CloseInterlude(Display display)
    {
        _interludeOpen = false;
        _interludeLines = Array.Empty<string>();
        _window.Clear();
        _window.ApplyFlavorPalette(_state.WindowFlavor);
        _sprites.LoadPalettes(display);
        _sprites.ClearTileCache();
        _map.InvalidateTileset();
        UpdateCamera();
        _map.RenderViewport(display, CameraX, CameraY, _state);
        RenderSprites(display);
    }

    private string[] DecodeInterludeLines(int romAddress, int maxLines)
    {
        var span = _game.Rom.From(romAddress);
        var lines = new List<string>(maxLines);
        var cur = new System.Text.StringBuilder();
        for (int i = 0; i < span.Length && lines.Count < maxLines; i++)
        {
            byte b = span[i];
            if (b == 0x00) break;
            if (b == 0x09 || b == 0x01)
            {
                string s = cur.ToString().Trim();
                if (s.Length > 0) lines.Add(s);
                cur.Clear();
            }
            else if (b == 0x08 && i + 1 < span.Length)
            {
                byte who = span[++i];
                if (who is >= 1 and <= 4) cur.Append(_state.Characters[who - 1].Name);
            }
            else if (b >= 0x50 && b <= 0xAF)
            {
                cur.Append((char)(b - 0x30));
            }
        }
        if (cur.Length > 0 && lines.Count < maxLines) lines.Add(cur.ToString().Trim());
        return lines.Count > 0 ? lines.ToArray() : new[] { "..." };
    }

    /// <summary>Opens the retail illustrated Town Map ($E0:2190) for the current town sector ($EF:A70F).</summary>
    public void OpenTownMap(int? forceMapIndex = null)
    {
        int mapIndex = forceMapIndex ?? _townMap.MapIndexAt(_state.LeaderX, _state.LeaderY);
        _townMapOpen = true;
        if (mapIndex >= 0 && _townMap.Load(_game.Display, mapIndex, _state))
        {
            _window.Clear();
            _townMapIllustrated = true;
            return;
        }
        _townMapIllustrated = false;
        // The retail's own line for an item that cannot be used here ($C7:7EB7): "@<name> tried to use the
        // <item>. But <name> could not use the <item> very well."
        _textScripts.ActorName = _state.Leader.Name;
        _textScripts.SubjectName = _state.Leader.Name;
        _textScripts.Start(ItemTable.CannotUseMessageAddress);
        _textScripts.WorkingRegister = TownMapItemId;
        _textScripts.ArgumentRegister = TownMapItemId;
        _dialogueWasOpen = true;
        _lastRenderedDialogue = "";
        _lastRenderedCursor = -1;
    }

    /// <summary>The cartridge's own number for the Town Map, the item that opens the retail's map.</summary>
    private const uint TownMapItemId = 202;

    /// <summary>Teleports the party to a retail PSI Teleport destination (0 = Onett, 1 = Twoson, etc.).</summary>
    public void PsiTeleportTo(int destinationIndex)
    {
        var dest = _psiTeleports.Read(destinationIndex);
        _state.LeaderX = (ushort)dest.X;
        _state.LeaderY = (ushort)dest.Y;
        ResetTrail();
        _sprites.ClearTileCache();
        RefreshNpcs(force: true);
    }

    public void SaveGame()
    {
        _saves.Save(_state.Slot, _state);
        _window.DrawDialogue(new[] { $"Saved to File {_state.Slot + 1}." });
        _statusBannerFrames = 90;
    }
}
