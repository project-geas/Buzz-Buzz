// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Games.EarthBound.State;
using Wol.Games.EarthBound.Text;
using Wol.Games.EarthBound.Video;

namespace Wol.Games.EarthBound.Battle;

/// <summary>
/// Turn-based EarthBound battle engine supporting multi-enemy groups (<see cref="EnemyGroupTable"/>), multi-member
/// party turns (Ness, Paula, Jeff, Poo), rolling HP odometers per party member, retail battle backgrounds
/// (<see cref="BattleBackgrounds"/>), retail enemy battle sprites (<see cref="BattleSprites"/>), equipment stat
/// bonuses, Bash, PSI (Lifeup &amp; multi-target PSI Favorite Thing), Goods, Defend, Run, and EXP/money/level-up.
/// </summary>
public sealed class BattleEngine
{
    public enum Outcome { Ongoing, Victory, Defeat, Escaped }
    private enum Phase { ChooseCommand, ChooseTarget, ChoosePsi, ChooseGoods, ChooseItemTarget, Message, Ended }

    private sealed class ActiveEnemyState
    {
        public EnemyConfig Config { get; init; }
        public int Hp { get; set; }
        public int Pp { get; set; }
        public int TurnIndex { get; set; }

        /// <summary>Hypnosis "Puts enemies to sleep" and Paralysis "Stops an enemy from moving": either
        /// way the enemy does not act (Nintendo's chart of the powers, guide pages 127 and 128).</summary>
        public bool Asleep { get; set; }
        public bool Paralyzed { get; set; }

        /// <summary>Defense Down "Decreases an enemy's Defense" for the battle.</summary>
        public bool DefenseDown { get; set; }

        /// <summary>
        /// The condition a power laid on the enemy: Flash "can make the enemy start crying uncontrollably",
        /// "become numb" or "feel strange", and Brain Shock "Makes one enemy feel strange".
        /// </summary>
        public StatusAilment Condition { get; set; }

        public bool Alive => Hp > 0;
    }

    // The retail battle command names ($C4:9FE1 onwards), one per command id.
    private static readonly int[] CommandText = { 0xC49FE1, 0xC49FF1, 0xC4A001, 0xC4A011, 0xC4A021, 0xC4A031, 0xC4A041, 0xC4A051, 0xC4A061, 0xC4A071 };
    private static readonly int[] CommandTextLength = { 4, 5, 10, 3, 6, 4, 5, 3, 8, 6 };

    public const int CommandBash = 0, CommandGoods = 1, CommandAutoFight = 2, CommandPsi = 3, CommandDefend = 4,
        CommandPray = 5, CommandShoot = 6, CommandSpy = 7, CommandRunAway = 8, CommandMirror = 9;

    // The retail's own battle message for standing guard, out of the cartridge ($EF:84C6).
    private const int GuardMessageAddress = 0xEF84C6;

    // The retail's own battle messages for getting away: it tries first and then says whether it worked
    // ($EF:84F3 and $EF:8511).
    private const int EscapeSuccessMessageAddress = 0xEF84F3;
    private const int EscapeFailMessageAddress = 0xEF8511;

    // The retail's own line for an attack: the party's ($EF:84B6) and an enemy's ($EF:84A7). It says who
    // attacks; the damage is shown in the hit points window, not in the text.
    private const int AttackMessageAddress = 0xEF84B6;
    private const int EnemyAttackMessageAddress = 0xEF84A7;

    // The retail's own line for praying ($EF:89E0) and for looking an enemy over ($EF:8530).
    private const int PrayMessageAddress = 0xEF89E0;
    private const int SpyMessageAddress = 0xEF8530;

    // The retail's own lines for the Mirror ($EF:6AA6): "•Yikes!" and "<actor> turned into  <enemy>!".
    private const int MirrorMessageAddress = 0xEF6A99;

    // The retail's own line for a battle item that is thrown at an enemy ($C9:7EB7): "@<name> threw
    // the <item>!"
    private const int ThrewItemMessageAddress = 0xC97EB7;


    // The retail's own line for using a power ($EF:8543): it says who tried it and names the power. The
    // damage and the healing are shown in the hit points windows and not in the text.
    private const int PsiMessageAddress = 0xEF8543;

    // The retail's own line for using a power with too few points of PP ($C8:FAC8): "@Not enough PP!"
    private const int NotEnoughPpMessageAddress = 0xC8FAAA;

    // The retail's own battle results. The cartridge's battle-results script ($EF:79EF onwards) says what
    // each member gained and what each of their statistics went up by, and the lines are the cartridge's:
    // "@<name> gained <n> exp." ($EF:79EF) and "@<name>'s level is now <n>!" ($EF:7A67). The number each of
    // them prints is the one in the working register, which the script's own code fills in.
    private const int ExpGainedMessageAddress = 0xEF79EF;
    private const int LevelUpMessageAddress = 0xEF7A67;

    // The retail's own line for each of the nine values that go up when a character reaches a level. The
    // cartridge's results script has one script for each, in the order it names them: Offense ($EF:7A7D),
    // Defense ($EF:7A97), Speed ($EF:7AB1), Guts ($EF:7AC9), Vitality ($EF:7AE0), IQ ($EF:7AFB), Luck
    // ($EF:7B11), maximum HP ($EF:7B28) and maximum PP ($EF:7B46).
    private static readonly int[] StatUpMessageAddresses =
    {
        0xEF7A7D, 0xEF7A97, 0xEF7AB1, 0xEF7AC9, 0xEF7AE0, 0xEF7AFB, 0xEF7B11, 0xEF7B28, 0xEF7B46,
    };

    // The retail's own line for losing the battle ($EF:7A50): "@<name> lost the battle...".
    private const int LostBattleMessageAddress = 0xEF7A50;

    // The retail's own lines for an attack that misses: "Just missed!" ($EF:76C8), "...narrowly missed
    // hitting the target!" ($EF:76D8) and the third, which says the target "missed hitting the target!"
    // ($EF:76E5). The retail's attacks can miss, and Nintendo's guide says that a character's Luck
    // "affects whether or not an attack on you misses".
    private static readonly int[] MissMessageAddresses = { 0xEF76C8, 0xEF76D8, 0xEF76E5 };

    // The retail's own battle action table entries for an enemy that cannot act because it is asleep or
    // because it is paralyzed: 111 ($EF:838A, "@<name> has fallen asleep!") and 112 ($EF:83A8, "@<name>
    // cannot move around!"). The enemy's four actions are the four words at offsets 70 to 77 of its own
    // row in the enemy configuration table, and they index that table.
    private const ushort AsleepAction = 111;
    private const ushort ParalyzedAction = 112;

    // The retail battle command menu ($C2:35A0 onwards) is a grid of four columns by two rows, read left to
    // right and then down. The first column holds the character's own attack above their PSI or Spy, the second
    // Goods above Defend, and the third the character's own command. The character who leads the party also has
    // Auto Fight and Run Away: in the third column when it is free, and in a fourth column when the character
    // already has one of their own commands there. These are the retail sets, taken from Nintendo's guide (page
    // 11, the battle command window) and checked against the retail code, which writes each name into its cell
    // ($C2:35F5 Bash, $C2:3660 Goods, $C2:3708 Auto Fight, $C2:3784 Spy, $C2:37B8 PSI, $C2:37D9 Pray and $C2:3801
    // Mirror). The guide also records that a Paula who leads, because Ness is unconscious, gains Auto Fight and
    // Run Away as well.
    public const byte CommandNone = 0xFF;

    /// <summary>The commands the given character has, in the order the retail menu shows them.</summary>
    private static byte[] CommandsFor(byte charId, bool leadsParty)
    {
        var commands = new byte[TextWindow.BattleCommandSlots];
        for (int i = 0; i < commands.Length; i++) commands[i] = CommandNone;
        commands[0] = (byte)(charId == 3 ? CommandShoot : CommandBash); // the character's own attack
        commands[TextWindow.BattleCommandColumns] = (byte)(charId == 3 ? CommandSpy : CommandPsi); // and their PSI or Spy
        commands[1] = CommandGoods;
        commands[TextWindow.BattleCommandColumns + 1] = CommandDefend;
        int column = 2;
        if (charId == 2) commands[column] = CommandPray;         // the character's own command
        else if (charId == 4) commands[column] = CommandMirror;
        if (leadsParty)
        {
            if (commands[column] != CommandNone) column++;      // the leader's commands follow their own
            commands[column] = CommandAutoFight;
            commands[column + TextWindow.BattleCommandColumns] = CommandRunAway;
        }
        return commands;
    }

    /// <summary>The commands the acting character has, in the order the retail menu shows them.</summary>
    private byte[] CurrentCommands() =>
        CommandsFor(_state.Characters[CurrentCharIndex()].Id, ActingCharacterLeadsParty());

    /// <summary>Whether the character whose turn it is leads the party: the first member still standing, as the
    /// retail hands the leadership on when the leader falls.</summary>
    private bool ActingCharacterLeadsParty() => _activePartyIndex == FirstAlivePartyIndex();

    /// <summary>Moves the command cursor over the retail four-column, two-row grid, stepping over the slots the
    /// character does not have. The retail code adds a step for the row and a whole column for the column and
    /// leaves the cursor where it is when the step would take it off the grid ($C1:3F42), so the cursor never
    /// wraps round.</summary>
    private static int MoveCursor(byte[] commands, int cursor, int rowDelta, int columnDelta)
    {
        int columns = TextWindow.BattleCommandColumns;
        int rows = TextWindow.BattleCommandSlots / columns;
        int row = cursor / columns;
        int column = cursor % columns;
        for (int step = 1; step <= TextWindow.BattleCommandSlots; step++)
        {
            int nextRow = row + rowDelta * step;
            int nextColumn = column + columnDelta * step;
            if (nextRow < 0 || nextRow >= rows) return cursor;
            if (nextColumn < 0 || nextColumn >= columns) return cursor;
            int index = nextRow * columns + nextColumn;
            if (commands[index] != CommandNone) return index;
        }
        return cursor;
    }

    /// <summary>
    /// The index of the character's healing power in the list of powers they have learned, or -1 when they
    /// have none.
    /// </summary>
    private int HealPsiOption(CharacterState actor)
    {
        if (Array.IndexOf(CommandsFor(actor.Id, leadsParty: false), (byte)CommandPsi) < 0) return -1;
        var powers = actor.LearnedPsi;
        for (int i = 0; i < powers.Count; i++)
            if (_psi.Read(powers[i]).Effect.Kind == PsiEffectKind.Cure) return i;
        return -1;
    }

    private readonly GameState _state;
    private readonly EnemyTable _enemies;
    private readonly EnemyGroupTable _groups;
    private readonly ItemTable _items;
    private readonly PsiTable _psi;
    private readonly ExpTable _expTable;
    private readonly BattleSprites _battleSprites;
    private readonly BattleBackgrounds _backgrounds;
    private readonly BattleActionTable _actions;
    private readonly TextWindow _window;
    private readonly Random _rng;

    private readonly List<ActiveEnemyState> _activeEnemies = new();
    private readonly int[] _rollingTargetHp = new int[4];
    private readonly bool[] _defending = new bool[4];

    // Shield "Reduces damage by half" and Offense Up "increases ... to a max. of twice the original amount"
    // for the duration of the battle (Nintendo's chart of the powers, guide pages 127 and 128). The shield is a
    // number, because the power shield also deals the blocked damage back to the enemy: the cartridge's own
    // text for Shield beta says "Cuts damage in half and some of the blocked damage is dealt back to the enemy".
    private const byte ShieldNone = 0, ShieldOfLight = 1, PowerShield = 2;
    private readonly byte[] _shield = new byte[4];
    private readonly bool[] _offenseBoost = new bool[4];
    private int _rollTickCounter;
    private int _activePartyIndex;
    private Phase _phase = Phase.Ended;
    private int _cursor;
    private int _subCursor;
    private int _targetCommand = CommandBash;
    private int _targetPsiIndex;
    private int _chosenTarget = -1;
    private int _pendingItemSlot = -1;
    private int _pendingItemTarget = -1;
    private bool _autoFight;
    private int _autoTick;
    private int _enemyFlashFrames;
    private int _screenShakeFrames;
    private int _targetBlinkTick;
    private string[] _message = Array.Empty<string>();
    private Phase _nextPhase;

    public bool IsActive => _phase != Phase.Ended;

    /// <summary>The retail command names the given character has, in the grid's order, with an empty name for a
    /// slot the character does not have. A character who leads the party also has Auto Fight and Run Away.</summary>
    public string[] CommandNamesFor(byte charId, bool leadsParty)
    {
        var ids = CommandsFor(charId, leadsParty);
        var names = new string[ids.Length];
        for (int i = 0; i < ids.Length; i++) names[i] = ids[i] == CommandNone ? "" : CommandName(ids[i]);
        return names;
    }

    /// <summary>The command cursor over the acting character's menu.</summary>
    public int CommandCursor => _cursor;
    public Outcome Result { get; private set; } = Outcome.Ongoing;
    public BattleSprites Sprites => _battleSprites;
    public BattleBackgrounds Backgrounds => _backgrounds;
    public int BattleMusicTrack { get; private set; }
    /// <summary>How many of the enemies are asleep, paralyzed or have their defense lowered.</summary>
    public (int Asleep, int Paralyzed, int DefenseDown) EnemyConditions
    {
        get
        {
            int asleep = 0, paralyzed = 0, down = 0;
            foreach (var enemy in _activeEnemies)
            {
                if (enemy.Asleep) asleep++;
                if (enemy.Paralyzed) paralyzed++;
                if (enemy.DefenseDown) down++;
            }
            return (asleep, paralyzed, down);
        }
    }

    /// <summary>Whether the given party member has Shield or Offense Up on them for this battle.</summary>
    public (bool Shield, bool OffenseUp) PartyCondition(int charIndex) =>
        (_shield[charIndex] != ShieldNone, _offenseBoost[charIndex]);

    /// <summary>
    /// Whether the given party member has the power shield, the one that deals the blocked damage back to the
    /// enemy (the cartridge's own text for Shield beta: "Cuts damage in half and some of the blocked damage is
    /// dealt back to the enemy").
    /// </summary>
    public bool HasPowerShield(int charIndex) => _shield[charIndex] == PowerShield;

    /// <summary>The hit points of the enemies on the battle screen, in the order the menu shows them.</summary>
    public int[] EnemyHp
    {
        get
        {
            var hp = new int[_activeEnemies.Count];
            for (int i = 0; i < _activeEnemies.Count; i++) hp[i] = _activeEnemies[i].Hp;
            return hp;
        }
    }

    public int AliveEnemyCount
    {
        get { int n = 0; foreach (var e in _activeEnemies) if (e.Alive) n++; return n; }
    }

    public BattleEngine(
        GameState state,
        EnemyTable enemies,
        EnemyGroupTable groups,
        ItemTable items,
        PsiTable psi,
        ExpTable expTable,
        BattleSprites battleSprites,
        BattleBackgrounds backgrounds,
        TextWindow window,
        int? seed = null)
    {
        _state = state;
        _enemies = enemies;
        _groups = groups;
        _items = items;
        _psi = psi;
        _expTable = expTable;
        _battleSprites = battleSprites;
        _backgrounds = backgrounds;
        _actions = new BattleActionTable(_enemies.Rom);
        _window = window;
        _rng = seed.HasValue ? new Random(seed.Value) : new Random();
    }

    /// <summary>Starts an encounter against a single retail enemy ID.</summary>
    public void Start(Display display, int enemyId, int backgroundLayer = 1, int backgroundLayer2 = 0, byte letterboxStyle = 0) =>
        StartEnemies(display, new[] { enemyId }, backgroundLayer, backgroundLayer2, letterboxStyle);

    /// <summary>Starts an encounter against a retail enemy group from <see cref="EnemyGroupTable"/>.</summary>
    public void StartGroup(Display display, int groupId)
    {
        var group = _groups.Read(groupId);
        int[] ids = group.EnemyIds.Length > 0 ? group.EnemyIds : new[] { 121 };
        StartEnemies(display, ids, group.BackgroundLayer, group.BackgroundLayer2, group.LetterboxStyle);
    }

    private void StartEnemies(Display display, int[] enemyIds, int backgroundLayer, int backgroundLayer2, byte letterboxStyle)
    {
        _activeEnemies.Clear();
        var (_, enemyHpMul) = _state.DifficultyMultipliers();
        foreach (int id in enemyIds)
        {
            var cfg = _enemies.Read(id);
            if (cfg.Id == 0) continue;
            int scaledHp = Math.Max(1, (int)Math.Round(cfg.Hp * enemyHpMul));
            _activeEnemies.Add(new ActiveEnemyState { Config = cfg, Hp = scaledHp, Pp = cfg.Pp });
        }
        if (_activeEnemies.Count == 0)
        {
            var fallback = _enemies.Read(121);
            int scaledHp = Math.Max(1, (int)Math.Round(fallback.Hp * enemyHpMul));
            _activeEnemies.Add(new ActiveEnemyState { Config = fallback, Hp = scaledHp, Pp = fallback.Pp });
        }

        for (int i = 0; i < 4; i++)
        {
            _rollingTargetHp[i] = _state.Characters[i].Hp;
            _defending[i] = false;
            _shield[i] = ShieldNone;
            _offenseBoost[i] = false;
        }
        _rollTickCounter = 0;
        _activePartyIndex = FirstAlivePartyIndex();
        _cursor = 0;
        _autoFight = false;
        _autoTick = 0;
        _enemyFlashFrames = 0;
        _screenShakeFrames = 0;
        Result = Outcome.Ongoing;

        var leadEnemy = _activeEnemies[0].Config;
        int effectiveBg = backgroundLayer > 0 ? backgroundLayer : (leadEnemy.Id % 40) + 1;
        _backgrounds.Load(display, effectiveBg, backgroundLayer2, letterboxStyle);
        BattleMusicTrack = leadEnemy.BattleMusic > 0 ? leadEnemy.BattleMusic : 0x65;
        var allConfigs = new List<EnemyConfig>(_activeEnemies.Count);
        foreach (var ae in _activeEnemies) allConfigs.Add(ae.Config);
        _battleSprites.LoadGroup(display, allConfigs);
        _battleSprites.DrawEnemies(display.Video, allConfigs, centerY: 120);

        string intro = DecodeBattleScriptLine(leadEnemy.EncounterTextAddress, leadEnemy.Name) ?? (_activeEnemies.Count == 1
            ? $"You engage the {leadEnemy.Name}!"
            : $"You engage {leadEnemy.Name} and cohorts ({_activeEnemies.Count})!");
        ShowMessage(new[] { intro }, Phase.ChooseCommand);
    }

    private string? DecodeBattleScriptLine(int address, string enemyName)
    {
        if (address < 0xC00000) return null;
        var interp = new TextScriptInterpreter(_enemies.Rom, _state)
        {
            ActorName = enemyName,
            SubjectName = enemyName,
            // The retail's encounter text names the enemy and then says how many are with it: the
            // working register counts them, and the script picks "and its cohort" or "and its cohorts".
            WorkingRegister = (uint)(_activeEnemies.Count + 1),
        };
        interp.Start(address);
        for (int f = 0; f < 40 && interp.IsRunning && !interp.WaitingForButton; f++)
            interp.StepFrame(0);
        // The retail's battle messages begin with the cartridge's bullet glyph, the way its field
        // messages do, and a line of them is one line of the window.
        string raw = interp.CurrentText.Replace("\n", " ").Trim();
        return raw.Length >= 4 ? raw : null;
    }

    /// <summary>The retail's own battle message, run out of the cartridge at 24-bit <paramref name="address"/>.</summary>
    private string[] RetailMessage(int address, string actorName, uint workingRegister = 0, string? subjectName = null,
        uint argumentRegister = 0) =>
        TextScriptInterpreter.RunBattleMessage(_enemies.Rom, _state, address, actorName, workingRegister, 0, subjectName,
            argumentRegister).Lines;

    /// <summary>
    /// The retail's own line for an enemy's action, out of the cartridge's battle action table ($D5:7FE0):
    /// the table says which of an action script's messages the action shows, and the script names the
    /// enemy and picks the pronoun for it out of the enemy's own gender code.
    /// </summary>
    private string[] RetailActionMessage(ActiveEnemyState enemy, int actionId)
    {
        var action = _actions.Read(actionId);
        if (action.MessageAddress == 0) return Array.Empty<string>();
        var message = TextScriptInterpreter.RunBattleMessage(_enemies.Rom, _state, action.MessageAddress,
            enemy.Config.Name, enemy.Config.Gender, action.MessageIndex);
        // A message that names an item belongs to an enemy that takes one — the Mook steals and drinks
        // what it takes — and the port's enemies do not take an item, so that message is not shown.
        if (message.NamedItem) return Array.Empty<string>();
        return message.Lines;
    }

    /// <summary>Advances the active battle by one 60 Hz frame, ticking rolling HP, battle background, and input.</summary>
    public bool StepFrame(Display display, ushort pressed)
    {
        if (!IsActive) return false;

        _backgrounds.StepFrame(display);
        _targetBlinkTick++;
        if (_enemyFlashFrames > 0) _enemyFlashFrames--;
        if (_screenShakeFrames > 0) _screenShakeFrames--;
        bool hideEnemyForFlash = _enemyFlashFrames > 0 && ((_enemyFlashFrames >> 1) & 1) == 1;
        int hiddenIdx = (_phase == Phase.ChooseTarget && ((_targetBlinkTick >> 3) & 1) == 1) ? _subCursor : -1;
        var aliveConfigs = new List<EnemyConfig>(_activeEnemies.Count);
        if (!hideEnemyForFlash)
            foreach (var ae in _activeEnemies) if (ae.Alive) aliveConfigs.Add(ae.Config);
        int shakeY = _screenShakeFrames > 0 ? ((_screenShakeFrames & 2) == 0 ? 3 : -3) : 0;
        _battleSprites.DrawEnemies(display.Video, aliveConfigs, centerY: 120 + shakeY, hiddenIndex: hiddenIdx);
        bool hpChanged = TickRollingHp();

        if (!AnyPartyMemberAlive() && Result == Outcome.Ongoing)
        {
            Result = Outcome.Defeat;
            // The retail's own line for losing the battle ($EF:7A50): "@<name> lost the battle...".
            ShowMessage(RetailMessage(LostBattleMessageAddress, _state.Leader.Name), Phase.Ended);
            return true;
        }

        if (hpChanged) RedrawCurrentPhase();

        if (_autoFight && (pressed & EarthBoundGame.ButtonB) != 0)
        {
            _autoFight = false;
            RedrawCurrentPhase();
            return true;
        }
        if (_autoFight && ++_autoTick >= 10)
        {
            _autoTick = 0;
            if (_phase == Phase.Message)
            {
                _phase = _nextPhase;
                if (_phase == Phase.ChooseCommand) DrawCommands();
                else if (_phase == Phase.Ended) { _autoFight = false; _window.Clear(); }
                return IsActive;
            }
            if (_phase == Phase.ChooseCommand)
            {
                var actor = _state.Characters[CurrentCharIndex()];
                int heal = HealPsiOption(actor);
                if (heal >= 0 && actor.Hp <= actor.MaxHp / 2 && actor.Pp >= 5) ExecutePlayerCommand(CommandPsi, heal);
                else ExecutePlayerCommand(CommandBash, 0);
                return IsActive;
            }
        }

        switch (_phase)
        {
            case Phase.Message:
                if ((pressed & (EarthBoundGame.ButtonA | EarthBoundGame.ButtonB)) != 0)
                {
                    _phase = _nextPhase;
                    if (_phase == Phase.ChooseCommand) DrawCommands();
                    else if (_phase == Phase.Ended) _window.Clear();
                }
                break;

            case Phase.ChooseCommand:
            {
                var commands = CurrentCommands();
                if ((pressed & EarthBoundGame.ButtonUp) != 0)
                {
                    _cursor = MoveCursor(commands, _cursor, -1, 0);
                    DrawCommands();
                }
                else if ((pressed & EarthBoundGame.ButtonDown) != 0)
                {
                    _cursor = MoveCursor(commands, _cursor, 1, 0);
                    DrawCommands();
                }
                else if ((pressed & EarthBoundGame.ButtonLeft) != 0)
                {
                    _cursor = MoveCursor(commands, _cursor, 0, -1);
                    DrawCommands();
                }
                else if ((pressed & EarthBoundGame.ButtonRight) != 0)
                {
                    _cursor = MoveCursor(commands, _cursor, 0, 1);
                    DrawCommands();
                }
                else if ((pressed & EarthBoundGame.ButtonA) != 0)
                {
                    byte command = commands[Math.Clamp(_cursor, 0, commands.Length - 1)];
                    if (command == CommandBash && AliveEnemyCount > 1)
                    {
                        _phase = Phase.ChooseTarget;
                        _subCursor = 0;
                        _targetCommand = CommandBash;
                        DrawTargetSubmenu();
                    }
                    else if (command == CommandPsi)
                    {
                        _phase = Phase.ChoosePsi;
                        _subCursor = 0;
                        DrawPsiSubmenu();
                    }
                    else if (command == CommandGoods)
                    {
                        _phase = Phase.ChooseGoods;
                        _subCursor = 0;
                        DrawGoodsSubmenu();
                    }
                    else
                    {
                        ExecutePlayerCommand(command, 0);
                    }
                }
                break;
            }

            case Phase.ChooseTarget:
            {
                var alive = AliveEnemies();
                if (alive.Count == 0 || (pressed & EarthBoundGame.ButtonB) != 0)
                {
                    _phase = Phase.ChooseCommand;
                    DrawCommands();
                }
                else if ((pressed & (EarthBoundGame.ButtonUp | EarthBoundGame.ButtonLeft)) != 0)
                {
                    _subCursor = (_subCursor + alive.Count - 1) % alive.Count;
                    DrawTargetSubmenu();
                }
                else if ((pressed & (EarthBoundGame.ButtonDown | EarthBoundGame.ButtonRight)) != 0)
                {
                    _subCursor = (_subCursor + 1) % alive.Count;
                    DrawTargetSubmenu();
                }
                else if ((pressed & EarthBoundGame.ButtonA) != 0)
                {
                    _chosenTarget = _subCursor;
                    if (_targetCommand == CommandPsi) ExecutePlayerCommand(CommandPsi, _targetPsiIndex);
                    else ExecutePlayerCommand(CommandBash, _subCursor);
                }
                break;
            }

            case Phase.ChoosePsi:
            {
                var powers = BattlePowers(_state.Characters[CurrentCharIndex()]);
                int choices = powers.Count;
                if ((pressed & EarthBoundGame.ButtonB) != 0 || choices == 0)
                {
                    _phase = Phase.ChooseCommand;
                    DrawCommands();
                }
                else if ((pressed & EarthBoundGame.ButtonUp) != 0)
                {
                    _subCursor = (_subCursor + choices - 1) % choices;
                    DrawPsiSubmenu();
                }
                else if ((pressed & EarthBoundGame.ButtonDown) != 0)
                {
                    _subCursor = (_subCursor + 1) % choices;
                    DrawPsiSubmenu();
                }
                else if ((pressed & EarthBoundGame.ButtonA) != 0)
                {
                    ChoosePsiTarget(_subCursor);
                }
                break;
            }

            case Phase.ChooseItemTarget:
            {
                // The retail lets the player choose the member an item is used on: the medicine's own
                // line says "<name> took the <item> and used it on the <target>." ($C9:7C06), and the
                // target is the one the player picked.
                var members = AlivePartyMembers();
                if (members.Count == 0 || (pressed & EarthBoundGame.ButtonB) != 0)
                {
                    _phase = Phase.ChooseCommand;
                    _pendingItemSlot = -1;
                    DrawCommands();
                }
                else if ((pressed & EarthBoundGame.ButtonUp) != 0)
                {
                    _pendingItemTarget = (_pendingItemTarget + members.Count - 1) % members.Count;
                    DrawItemTargetSubmenu();
                }
                else if ((pressed & EarthBoundGame.ButtonDown) != 0)
                {
                    _pendingItemTarget = (_pendingItemTarget + 1) % members.Count;
                    DrawItemTargetSubmenu();
                }
                else if ((pressed & EarthBoundGame.ButtonA) != 0)
                {
                    int slot = _pendingItemSlot;
                    _pendingItemSlot = -1;
                    _phase = Phase.ChooseCommand;
                    if (slot >= 0) UseGoodsOn(_state.Characters[CurrentCharIndex()], slot, members[_pendingItemTarget]);
                    else DrawCommands();
                }
                break;
            }
            case Phase.ChooseGoods:
            {
                var slots = ActorGoodsSlots();
                if ((pressed & EarthBoundGame.ButtonB) != 0)
                {
                    _phase = Phase.ChooseCommand;
                    DrawCommands();
                }
                else if (slots.Count == 0 && (pressed & EarthBoundGame.ButtonA) != 0)
                {
                    _phase = Phase.ChooseCommand;
                    DrawCommands();
                }
                else if (slots.Count > 0 && (pressed & EarthBoundGame.ButtonUp) != 0)
                {
                    _subCursor = (_subCursor + slots.Count - 1) % slots.Count;
                    DrawGoodsSubmenu();
                }
                else if (slots.Count > 0 && (pressed & EarthBoundGame.ButtonDown) != 0)
                {
                    _subCursor = (_subCursor + 1) % slots.Count;
                    DrawGoodsSubmenu();
                }
                else if (slots.Count > 0 && (pressed & EarthBoundGame.ButtonA) != 0)
                {
                    ExecutePlayerCommand(CommandGoods, slots[_subCursor]);
                }
                break;
            }
        }

        return IsActive;
    }

    private bool TickRollingHp()
    {
        if (++_rollTickCounter < 6) return false;
        _rollTickCounter = 0;
        bool changed = false;
        foreach (byte id in _state.Party)
        {
            if (id is < 1 or > 4) continue;
            int idx = id - 1;
            var ch = _state.Characters[idx];
            if (ch.Hp > _rollingTargetHp[idx]) { ch.Hp--; changed = true; }
            else if (ch.Hp < _rollingTargetHp[idx]) { ch.Hp++; changed = true; }
        }
        return changed;
    }

    private void ExecutePlayerCommand(int command, int subChoice)
    {
        int charIdx = CurrentCharIndex();
        var actor = _state.Characters[charIdx];
        _defending[charIdx] = false;

        string actionMsg = "";
        string[] actionLines = Array.Empty<string>();
        switch (command)
        {
            case CommandBash:
            {
                var alive = AliveEnemies();
                if (alive.Count == 0) { HandleVictory("Victory!"); return; }
                var target = alive[Math.Clamp(subChoice, 0, alive.Count - 1)];
                int offense = actor.EffectiveOffense(_items) * (_offenseBoost[charIdx] ? 2 : 1);
                int defense = target.Config.Defense;
                if (target.DefenseDown) defense /= 2;
                int baseDmg = Math.Max(1, offense * 2 - defense);
                int variance = _rng.Next(-baseDmg / 4, baseDmg / 4 + 1);
                bool smash = _rng.Next(20) == 0;
                int dmg = Math.Max(1, (baseDmg + variance) * (smash ? 2 : 1));
                target.Hp = Math.Max(0, target.Hp - dmg);
                _enemyFlashFrames = 14;
                // The retail's own line for the attack: it says who attacks. The damage is shown in
                // the hit points window, not in the text.
                // The retail's own line for the attack: it says who attacks. The damage is shown in
                // the hit points window and not in the text, and the cartridge holds no line for a
                // critical hit in a battle, so there is nothing more to say.
                actionLines = RetailMessage(AttackMessageAddress, actor.Name);
                break;
            }
            case CommandPsi:
            {
                var powers = BattlePowers(actor);
                if (subChoice < 0 || subChoice >= powers.Count)
                {
                    ShowMessage(new[] { "No PSI selected!" }, Phase.ChooseCommand);
                    return;
                }
                var psi = _psi.Read(powers[subChoice]);
                if (actor.Pp < psi.PpCost)
                {
                    ShowMessage(RetailMessage(NotEnoughPpMessageAddress, actor.Name), Phase.ChooseCommand);
                    return;
                }
                actor.Pp -= (ushort)psi.PpCost;
                actionLines = ApplyPsi(actor, charIdx, psi);
                break;
            }
            case CommandGoods:
            {
                if (subChoice < 0 || subChoice >= actor.Inventory.Length || actor.Inventory[subChoice] == 0)
                {
                    ShowMessage(new[] { "No item selected!" }, Phase.ChooseCommand);
                    return;
                }
                int itemId = actor.Inventory[subChoice];
                var item = _items.Read(itemId);
                // The retail's item rows say which of the party members may use the item (byte 28 of the row),
                // and a character who may not use it gets the cartridge's own line ($C7:7EB7).
                if (!ItemTable.CanBeUsedBy(item, actor.Id))
                {
                    actionLines = RetailMessage(ItemTable.CannotUseMessageAddress, actor.Name,
                        workingRegister: (uint)itemId, argumentRegister: (uint)itemId);
                    break;
                }
                // The retail's own item-use messages: its item-use dispatcher ($C9:7B6B) picks one of these
                // scripts by the item's own type, and each script takes the item's id in the argument
                // register, which is where the retail puts it.
                switch (item.Type)
                {
                    case ItemTable.TypeFood:
                    case ItemTable.TypeLargeFood:
                        // Food is eaten.
                        actor.Inventory[subChoice] = 0;
                        ApplyItemEffect(actor, charIdx, item);
                        actionLines = RetailMessage(ItemTable.EatMessageAddress, actor.Name,
                            workingRegister: (uint)itemId, argumentRegister: (uint)itemId);
                        break;
                    case ItemTable.TypeDrink:
                        // A drink is drunk; a medicine is used on the character.
                        actor.Inventory[subChoice] = 0;
                        ApplyItemEffect(actor, charIdx, item);
                        actionLines = item.Strength == ItemTable.EffectNone
                            ? RetailMessage(ItemTable.DrinkMessageAddress, actor.Name,
                                workingRegister: (uint)itemId, argumentRegister: (uint)itemId)
                            : RetailMessage(ItemTable.UseOnMessageAddress, actor.Name, subjectName: actor.Name,
                                workingRegister: (uint)itemId, argumentRegister: (uint)itemId);
                        break;
                    case ItemTable.TypeMedicine:
                    {
                        // The retail's medicines cure the conditions their own text says they cure, in a battle
                        // as well as in the field.
                        if (ItemTable.Medicine(itemId) is null)
                        {
                            actionLines = RetailMessage(ItemTable.CannotUseMessageAddress, actor.Name,
                                argumentRegister: (uint)itemId);
                            break;
                        }
                        // The retail lets the player choose the member the medicine is used on, and its own
                        // line says which one it was used on.
                        actor.Inventory[subChoice] = (byte)itemId;
                        _pendingItemSlot = subChoice;
                        _pendingItemTarget = Math.Max(0, charIdx);
                        _phase = Phase.ChooseItemTarget;
                        DrawItemTargetSubmenu();
                        return;
                    }
                    case ItemTable.TypeCondiment:
                        // A condiment has nothing to do in a battle.
                        actor.Inventory[subChoice] = 0;
                        actionLines = RetailMessage(ItemTable.NothingHappenedMessageAddress, actor.Name,
                            workingRegister: (uint)itemId, argumentRegister: (uint)itemId);
                        break;
                    case ItemTable.TypeBattleItem:
                        // A battle item is thrown at an enemy, and the cartridge's own line for it says
                        // so ($C9:7EB7): "@<name> threw the <item>!"
                        actor.Inventory[subChoice] = 0;
                        ApplyBattleItemEffect(item);
                        actionLines = RetailMessage(ThrewItemMessageAddress, actor.Name,
                            workingRegister: (uint)itemId, argumentRegister: (uint)itemId);
                        break;
                    default:
                        actor.Inventory[subChoice] = 0;
                        actionLines = RetailMessage(ItemTable.CannotUseMessageAddress, actor.Name,
                            workingRegister: (uint)itemId, argumentRegister: (uint)itemId);
                        break;
                }
                break;
            }
            case CommandDefend:
                _defending[charIdx] = true;
                // The retail's own line for standing guard, out of the cartridge ($EF:84C6).
                actionMsg = "";
                actionLines = TextScriptInterpreter.RunBattleMessage(_enemies.Rom, _state, GuardMessageAddress, actor.Name, 0, 0).Lines;
                break;

            case CommandPray:
            {
                // The retail's prayer is a mystery: the cartridge's own outcome table ($D5:7E48, thirty
                // entries) and its own outcome scripts ($EF:9A47 onwards) say what each of the outcomes
                // does and what the player reads, and Nintendo's guide sets down what each of Paula's
                // lights does. The port lets the cartridge speak for the outcome it picks.
                var outcome = PickPrayerOutcome();
                ApplyPrayerOutcome(outcome.Outcome);
                var prayerLines = new List<string>(RetailMessage(PrayMessageAddress, actor.Name));
                prayerLines.AddRange(RetailMessage(outcome.Address, actor.Name));
                actionLines = prayerLines.ToArray();
                break;
            }

            case CommandMirror:
            {
                // The retail's own line for the Mirror ($EF:6AA6): "•Yikes!" and "<actor> turned into
                //  <enemy>!". Nintendo's guide says the Mirror makes Poo take the form of an enemy for the
                // rest of that battle and that the player does not control his attacks; the port shows the
                // line but does not do that yet.
                var target = FirstAliveEnemy();
                if (target == null) break;
                actionLines = RetailMessage(MirrorMessageAddress, actor.Name, subjectName: target.Config.Name);
                break;
            }

            case CommandSpy:
            {
                var target = FirstAliveEnemy();
                if (target == null) break;
                var cfg = target.Config;
                // The retail's own line for looking an enemy over ($EF:8530): it says who is looking and
                // names the enemy. The retail shows the enemy's numbers in a window of their own, so they
                // are kept in the text here.
                var spy = new List<string>(RetailMessage(SpyMessageAddress, actor.Name, 0, cfg.Name));
                spy.Add($"Offense {cfg.Offense} / Defense {cfg.Defense}!");
                actionLines = spy.ToArray();
                break;
            }

            case CommandAutoFight:
                _autoFight = true;
                _autoTick = 0;
                ExecutePlayerCommand(CommandBash, 0);
                return;

            case CommandRunAway:
            {
                int enemySpeed = FirstAliveEnemy()?.Config.Speed ?? 1;
                if (actor.Speed + _rng.Next(20) >= enemySpeed)
                {
                    Result = Outcome.Escaped;
                    // The retail's own lines for getting away: it tries to get away and then says that it
                    // worked.
                    ShowMessage(TextScriptInterpreter.RunBattleMessage(_enemies.Rom, _state,
                        EscapeSuccessMessageAddress, _state.Leader.Name, 0, 0).Lines, Phase.Ended);
                    return;
                }
                // And the retail's own line for failing to get away.
                actionLines = TextScriptInterpreter.RunBattleMessage(_enemies.Rom, _state,
                    EscapeFailMessageAddress, _state.Leader.Name, 0, 0).Lines;
                break;
            }

            default:
                actionMsg = $"{actor.Name} is on guard!";
                break;
        }

        if (AliveEnemyCount == 0)
        {
            HandleVictory(actionMsg);
            return;
        }

        // Advance to next alive party member, or run enemy turns once all party members have acted.
        int nextMember = NextAlivePartyIndex(_activePartyIndex);
        var lines = new List<string>();
        if (actionMsg.Length > 0) lines.Add(actionMsg);
        lines.AddRange(actionLines);
        if (nextMember >= 0)
        {
            _activePartyIndex = nextMember;
            _cursor = 0;
            ShowMessage(lines.ToArray(), Phase.ChooseCommand);
        }
        else
        {
            _activePartyIndex = FirstAlivePartyIndex();
            lines.AddRange(ExecuteEnemyTurns());
            ShowMessage(lines.ToArray(), Phase.ChooseCommand);
        }
    }

    private string[] ExecuteEnemyTurns()
    {
        var aliveParty = new List<int>();
        foreach (byte id in _state.Party)
            if (id is >= 1 and <= 4 && _state.Characters[id - 1].Hp > 0) aliveParty.Add(id - 1);
        if (aliveParty.Count == 0) return Array.Empty<string>();

        var lines = new List<string>();
        foreach (var enemy in _activeEnemies)
        {
            if (!enemy.Alive) continue;
            if (enemy.Asleep || enemy.Paralyzed)
            {
                // Retail's own words for an enemy that cannot act: the battle action table keeps one for
                // each ($EF:838A, "@<name> has fallen asleep!", and $EF:83A8, "@<name> cannot move
                // around!"), and the enemy acts out of that table.
                lines.AddRange(RetailActionMessage(enemy, enemy.Asleep ? AsleepAction : ParalyzedAction));
                continue;
            }
            int slot = enemy.Config.ActionOrder == 1
                ? enemy.TurnIndex++ & 3
                : _rng.Next(4);
            ushort action = slot switch
            {
                0 => enemy.Config.Action0,
                1 => enemy.Config.Action1,
                2 => enemy.Config.Action2,
                _ => enemy.Config.Action3,
            };

            // The retail's own idle actions are the ones the battle action table holds for an enemy
            // that does nothing on its turn: 25 (it falls down), 26 (it is absentminded), 27 (it is
            // reeling), 28 (it is wobbly) and 3 (it is on guard). Each says so in the cartridge's own
            // words, so the port lets the cartridge speak.
            if (action is 25 or 26 or 27 or 28 or 3)
            {
                lines.AddRange(RetailActionMessage(enemy, action));
                continue;
            }

            int targetIdx = aliveParty[_rng.Next(aliveParty.Count)];
            var target = _state.Characters[targetIdx];
            // The retail's attacks can miss, and the character's Luck is what decides it: Nintendo's
            // guide says that a character's Luck "affects whether or not an attack on you misses".
            if (_rng.Next(MissChance(target.Luck)) == 0)
            {
                lines.AddRange(RetailMessage(MissMessageAddresses[_rng.Next(MissMessageAddresses.Length)],
                    target.Name));
                continue;
            }
            int raw = Math.Max(1, enemy.Config.Offense * 2 - target.EffectiveDefense(_items));
            if (_defending[targetIdx]) raw = Math.Max(1, raw / 2);
            int blocked = 0;
            if (_shield[targetIdx] != ShieldNone)
            {
                int halved = Math.Max(1, raw / 2);
                blocked = raw - halved;          // the damage the shield turned away
                raw = halved;
            }
            int baseDmg = Math.Max(1, raw + _rng.Next(-1, 2));
            var (enemyDmgMul, _) = _state.DifficultyMultipliers();
            int dmg = Math.Max(1, (int)Math.Round(baseDmg * enemyDmgMul));
            _rollingTargetHp[targetIdx] = Math.Max(0, _rollingTargetHp[targetIdx] - dmg);
            _screenShakeFrames = 12;
            // The retail's own line for the enemy's action, out of the cartridge's battle action table.
            string[] retail = RetailActionMessage(enemy, action);
            if (retail.Length > 0) lines.AddRange(retail);
            else lines.AddRange(RetailMessage(EnemyAttackMessageAddress, enemy.Config.Name));
            // The power shield: "The damage that was blocked is then dealt back to the enemy." The
            // retail's battle says nothing about it: the damage of a hit is shown in the hit points window,
            // and the cartridge's own line for damage in words ("•<number> HP of damage / to <target>!") is
            // the field's, not the battle's.
            if (blocked > 0 && _shield[targetIdx] == PowerShield)
            {
                enemy.Hp = Math.Max(0, enemy.Hp - blocked);
                _enemyFlashFrames = 14;
            }
        }

        // Poison damage tick at end of round.
        foreach (int idx in aliveParty)
        {
            if (_state.Characters[idx].Status == StatusAilment.Poisoned)
                _rollingTargetHp[idx] = Math.Max(0, _rollingTargetHp[idx] - 5);
        }
        return lines.ToArray();
    }

    /// <summary>
    /// How many values the random number takes when an attack on a character with the given amount of
    /// Luck misses. The retail's own rule is that a character's Luck decides whether an attack on them
    /// misses, and the more Luck a character has the less often they are missed.
    /// </summary>
    private static int MissChance(byte luck) => Math.Max(1, 32 - luck * 2);

    private void HandleVictory(string finalBlow)
    {
        uint totalExp = 0;
        int totalMoney = 0;
        foreach (var e in _activeEnemies)
        {
            totalExp += e.Config.Experience;
            totalMoney += e.Config.Money;
        }

        // In EarthBound, Dad deposits battle rewards into the player's ATM bank account (and we also track cash).
        _state.Money += totalMoney;
        _state.BankMoney += totalMoney;
        Result = Outcome.Victory;
        bool isBoss = totalExp >= 200;
        BattleMusicTrack = isBoss ? 0x06 : 0x05; // Retail "You Win!" / "You Win! (Boss)" SPC fanfare (Pack 5)
        // The retail's own battle results: the cartridge's script says what each member gained and what each
        // of their statistics went up by, and the port lets the cartridge speak.
        var lines = new List<string>();
        string? deathMsg = _activeEnemies.Count > 0
            ? DecodeBattleScriptLine(_activeEnemies[^1].Config.DeathTextAddress, _activeEnemies[^1].Config.Name)
            : null;
        if (deathMsg != null) lines.Add(deathMsg);
        else if (finalBlow.Length > 0) lines.Add(finalBlow);

        foreach (byte id in _state.Party)
        {
            if (id is < 1 or > 4) continue;
            int idx = id - 1;
            var ch = _state.Characters[idx];
            if (ch.Hp == 0) continue;
            // Victory immediately stops mortal rolling HP!
            _rollingTargetHp[idx] = Math.Max(1, (int)ch.Hp);
            ch.Experience += (int)totalExp;
            int nextLevelExp = _expTable.RequiredExp(ch.Id, ch.Level + 1);
            bool leveled = nextLevelExp > 0 && ch.Experience >= nextLevelExp && ch.Level < 99;
            if (leveled)
            {
                ch.Level++;
                ApplyLevelUpGrowth(ch, ch.Level);
                LearnUnlockedPsi(ch);
            }
            lines.AddRange(BattleResultLines(ch, totalExp, leveled));
        }

        // Retail present-box item drop roll (chance = (1 << DropRate) / 128). The cartridge says nothing
        // about it in the battle: the present simply appears in the bag.
        if (_activeEnemies.Count > 0)
        {
            var last = _activeEnemies[^1].Config;
            if (last.DropItemId != 0 && _rng.Next(128) < (1 << Math.Clamp((int)last.DropRate, 0, 7)))
            {
                var leaderInv = _state.Leader.Inventory;
                int empty = Array.IndexOf(leaderInv, (byte)0);
                if (empty >= 0) leaderInv[empty] = last.DropItemId;
            }
        }

        ShowMessage(lines.ToArray(), Phase.Ended);
    }

    /// <summary>
    /// The retail's own battle results for one member: the cartridge's script says what the member gained and
    /// what each of their statistics went up by. The gain is the experience the battle gave and the level is
    /// the member's own; the cartridge's script prints the number from the working register, so the port hands
    /// it over the same way.
    /// </summary>
    private string[] BattleResultLines(CharacterState ch, uint expGained, bool leveledUp)
    {
        var lines = new List<string>();
        lines.AddRange(RetailMessage(ExpGainedMessageAddress, ch.Name, expGained, subjectName: ch.Name));
        if (!leveledUp) return lines.ToArray();
        lines.AddRange(RetailMessage(LevelUpMessageAddress, ch.Name, ch.Level, subjectName: ch.Name));
        var growth = LevelUpTable.GrowthFor(ch.Id, ch.Level);
        for (int i = 0; i < growth.Length && i < StatUpMessageAddresses.Length; i++)
        {
            if (growth[i] == 0) continue;
            lines.AddRange(RetailMessage(StatUpMessageAddresses[i], ch.Name, (uint)growth[i], subjectName: ch.Name));
        }
        return lines.ToArray();
    }

    /// <summary>
    /// Applies what the member's statistics grew by when they reached their new level: the seven statistics,
    /// in the order the cartridge's own results script names them — Offense, Defense, Speed, Guts, Vitality,
    /// IQ and Luck — and then the maximum hit points and the maximum psychic points.
    ///
    /// A character that reaches a level is at their new maximum, the way the retail's own level-up screen
    /// shows it: the hit points and the psychic points are filled up again.
    /// </summary>
    private static void ApplyLevelUpGrowth(CharacterState ch, byte level)
    {
        var growth = LevelUpTable.GrowthFor(ch.Id, level);
        ch.Offense = (byte)Math.Min(255, ch.Offense + growth[LevelUpTable.Offense]);
        ch.Defense = (byte)Math.Min(255, ch.Defense + growth[LevelUpTable.Defense]);
        ch.Speed = (byte)Math.Min(255, ch.Speed + growth[LevelUpTable.Speed]);
        ch.Guts = (byte)Math.Min(255, ch.Guts + growth[LevelUpTable.Guts]);
        ch.Vitality = (byte)Math.Min(255, ch.Vitality + growth[LevelUpTable.Vitality]);
        ch.Iq = (byte)Math.Min(255, ch.Iq + growth[LevelUpTable.Iq]);
        ch.Luck = (byte)Math.Min(255, ch.Luck + growth[LevelUpTable.Luck]);
        ch.MaxHp = (ushort)Math.Min(ushort.MaxValue, ch.MaxHp + growth[LevelUpTable.MaxHp]);
        ch.MaxPp = (ushort)Math.Min(ushort.MaxValue, ch.MaxPp + growth[LevelUpTable.MaxPp]);
        ch.Hp = ch.MaxHp;
        ch.Pp = ch.MaxPp;
    }

    // The retail's own prayer outcome table ($D5:7E48, thirty entries of twelve bytes: the address of
    // the script that shows the outcome's message, the address of the script that plays its animation
    // and the outcome's flags). The prayer picks one of them at random and the cartridge says what it did.
    //
    // The outcomes are the ones the cartridge's own scripts describe: the one that calls for help, the
    // one that bursts into bits, the one that freezes the party in time, the one that generates an
    // electric field, the one that gives the kiss of death, the one that scatters spores, the one that
    // binds the party, the one that shouts something scary, the one that disrupts the senses, the one
    // that summons a storm, the one that plays a haunting melody and the rest.
    /// <summary>
    /// The retail's own prayer outcomes, each with what it does to the party. The cartridge's own scripts
    /// name the outcome and Nintendo's guide sets down what each of Paula's lights does: the warm light
    /// heals the party, the dazzling light zaps everyone, the mysterious light restores the points of
    /// psychic power, the golden light restores one character completely, the rainbow light brings the
    /// dead back, the mysterious aroma puts everyone to sleep, the thunder strikes with Brain Shock and
    /// the heavy air lowers everyone's defense.
    /// </summary>
    private enum PrayerOutcome
    {
        None,
        CalledForHelp,
        SowedSeeds,
        ExplodedIntoBits,
        BurstIntoFlames,
        FrozeInTime,
        ElectricField,
        NauseatingBreath,
        KissOfDeath,
        ScatteredSpores,
        WonderfulPowder,
        BindingAttack,
        ScaryWords,
        DisruptedSenses,
        StinkyBreath,
        ScaldingEspresso,
        ExtinguishingBlast,
        HauntingMelody,
        FireSpray,
        MoldSpores,
        StickyMucus,
        SpiderSilk,
        SummonedStorm,
        SomethingMysterious,
        ArcticBreath,
        SporeScatter,
        Posessed,
        SizingUp,
        Light,
        BrainShock,
        DefenseDown,
        Sleep,
        Revive,
        RestorePp,
    }

    /// <summary>The retail's own prayer outcome table, read out of the cartridge's table of scripts.</summary>
    private static readonly (int Address, PrayerOutcome Outcome)[] PrayerOutcomes =
    {
        (0xEF9A47, PrayerOutcome.CalledForHelp),
        (0xEF9A5E, PrayerOutcome.SowedSeeds),
        (0xEF9A7E, PrayerOutcome.ExplodedIntoBits),
        (0xEF9A9E, PrayerOutcome.BurstIntoFlames),
        (0xEF9ABB, PrayerOutcome.CalledForHelp),
        (0xEF9B02, PrayerOutcome.FrozeInTime),
        (0xEF9B20, PrayerOutcome.ElectricField),
        (0xEF9B43, PrayerOutcome.ElectricField),
        (0xEF9B73, PrayerOutcome.ElectricField),
        (0xEF9B96, PrayerOutcome.NauseatingBreath),
        (0xEF9BC3, PrayerOutcome.NauseatingBreath),
        (0xEF9BE6, PrayerOutcome.KissOfDeath),
        (0xEF9C02, PrayerOutcome.ArcticBreath),
        (0xEF9C30, PrayerOutcome.ScatteredSpores),
        (0xEF9C51, PrayerOutcome.SomethingMysterious),
        (0xEF9C7E, PrayerOutcome.WonderfulPowder),
        (0xEF9CAD, PrayerOutcome.MoldSpores),
        (0xEF9CD1, PrayerOutcome.BindingAttack),
        (0xEF9CF1, PrayerOutcome.StickyMucus),
        (0xEF9D14, PrayerOutcome.SpiderSilk),
        (0xEF9D3E, PrayerOutcome.SpiderSilk),
        (0xEF9D62, PrayerOutcome.ScaryWords),
        (0xEF9D81, PrayerOutcome.SomethingMysterious),
        (0xEF9DA1, PrayerOutcome.DisruptedSenses),
        (0xEF9DBD, PrayerOutcome.SizingUp),
        (0xEF9DDA, PrayerOutcome.StinkyBreath),
        (0xEF9E05, PrayerOutcome.SummonedStorm),
        (0xEF9E22, PrayerOutcome.ScaldingEspresso),
        (0xEF9E47, PrayerOutcome.HauntingMelody),
        (0xEF9E69, PrayerOutcome.ExtinguishingBlast),
        (0xEF9E92, PrayerOutcome.Light),
        (0xEF9EB4, PrayerOutcome.FireSpray),
        (0xEF9ED7, PrayerOutcome.FireSpray),
    };

    /// <summary>
    /// Picks the prayer's outcome the way the retail does: one of the outcomes its own table holds, at
    /// random. The retail's code reads a random number and picks one of the outcomes with it.
    /// </summary>
    private (int Address, PrayerOutcome Outcome) PickPrayerOutcome()
    {
        int index = _rng.Next(PrayerOutcomes.Length);
        return PrayerOutcomes[index];
    }

    /// <summary>
    /// Does what the prayer's outcome does to the party. Nintendo's guide sets down what each of Paula's
    /// lights does: the warm light heals friends and foes alike, the dazzling light zaps everyone, the
    /// mysterious light restores the points of psychic power, the golden light restores one character
    /// completely, the rainbow light brings the dead back, the mysterious aroma puts everyone to sleep,
    /// the thunder strikes with Brain Shock and the heavy air lowers everyone's defense.
    ///
    /// The cartridge's own outcome scripts name what happened; the effects themselves are the ones the
    /// guide gives.
    /// </summary>
    private void ApplyPrayerOutcome(PrayerOutcome outcome)
    {
        var party = new List<int>();
        foreach (byte id in _state.Party)
            if (id is >= 1 and <= 4 && _state.Characters[id - 1].Hp > 0) party.Add(id - 1);

        switch (outcome)
        {
            case PrayerOutcome.Light:
            {
                // The warm light heals the party, the way the retail's own prayer does.
                foreach (int idx in party)
                {
                    var m = _state.Characters[idx];
                    m.Hp = (ushort)Math.Min(m.MaxHp, m.Hp + 20);
                    _rollingTargetHp[idx] = m.Hp;
                }
                break;
            }
            case PrayerOutcome.BrainShock:
            {
                // The thunder strikes with Brain Shock: the party is unable to concentrate.
                foreach (int idx in party) _state.Characters[idx].Status = StatusAilment.Possessed;
                break;
            }
            case PrayerOutcome.DefenseDown:
            {
                // The heavy air lowers everyone's defense.
                foreach (int idx in party) _state.Characters[idx].Defense = (byte)Math.Max(0, _state.Characters[idx].Defense - 1);
                break;
            }
            case PrayerOutcome.Sleep:
            {
                // The mysterious aroma puts everyone to sleep.
                foreach (int idx in party) _state.Characters[idx].Status = StatusAilment.Unconscious;
                break;
            }
            case PrayerOutcome.Revive:
            {
                // The rainbow light brings the dead back.
                foreach (byte id in _state.Party)
                {
                    if (id is < 1 or > 4) continue;
                    var m = _state.Characters[id - 1];
                    if (m.Hp == 0) { m.Hp = m.MaxHp; m.Status = StatusAilment.None; _rollingTargetHp[id - 1] = m.Hp; }
                }
                break;
            }
            case PrayerOutcome.RestorePp:
            {
                // The mysterious light restores the points of psychic power.
                foreach (int idx in party)
                {
                    var m = _state.Characters[idx];
                    m.Pp = (ushort)Math.Min(m.MaxPp, m.Pp + 10);
                }
                break;
            }
        }
    }

    private void LearnUnlockedPsi(CharacterState ch) => _psi.TeachPowers(ch);

    /// <summary>
    /// Applies what an item does when it is used. The item's own row says how much it restores (byte 32
    /// counts hit points in six-point units, byte 33 counts points of PP) and what else it does (byte 31:
    /// 1 restores PP, 2 restores HP and PP, 3 raises a random stat, 4 to 8 raise IQ, Guts, Speed, Vitality
    /// or Luck, 9 cures a cold and 10 cures poison).
    /// </summary>
    private void ApplyItemEffect(CharacterState actor, int charIdx, ItemConfig item)
    {
        actor.ApplyItem(item, _rng);
        _rollingTargetHp[charIdx] = actor.Hp;
    }

    /// <summary>
    /// Damages an enemy with a battle item. The cartridge's own script for each item carries its damage and
    /// its wording, so the damage the port uses is an approximation.
    /// </summary>
    private void ApplyBattleItemEffect(ItemConfig item)
    {
        var target = FirstAliveEnemy();
        if (target == null) return;
        int damage = Math.Max(30, Math.Abs((int)item.Strength) * 15);
        target.Hp = Math.Max(0, target.Hp - damage);
        _enemyFlashFrames = 14;
    }

    private ActiveEnemyState? FirstAliveEnemy()
    {
        foreach (var e in _activeEnemies)
            if (e.Alive) return e;
        return null;
    }

    private int CurrentCharIndex()
    {
        if (_activePartyIndex >= 0 && _activePartyIndex < _state.Party.Count)
        {
            byte id = _state.Party[_activePartyIndex];
            if (id is >= 1 and <= 4) return id - 1;
        }
        return 0;
    }

    private int FirstAlivePartyIndex()
    {
        for (int i = 0; i < _state.Party.Count; i++)
            if (_state.Party[i] is >= 1 and <= 4 && _state.Characters[_state.Party[i] - 1].Hp > 0) return i;
        return 0;
    }

    private int NextAlivePartyIndex(int after)
    {
        for (int i = after + 1; i < _state.Party.Count; i++)
            if (_state.Party[i] is >= 1 and <= 4 && _state.Characters[_state.Party[i] - 1].Hp > 0) return i;
        return -1;
    }

    private bool AnyPartyMemberAlive()
    {
        foreach (byte id in _state.Party)
            if (id is >= 1 and <= 4 && _state.Characters[id - 1].Hp > 0) return true;
        return false;
    }

    private string PartyStatusLine()
    {
        var ch = _state.Characters[CurrentCharIndex()];
        return $"{ch.Name} HP:{ch.Hp}/{ch.MaxHp} PP:{ch.Pp}/{ch.MaxPp}";
    }

    private List<ActiveEnemyState> AliveEnemies()
    {
        var list = new List<ActiveEnemyState>();
        foreach (var e in _activeEnemies) if (e.Alive) list.Add(e);
        return list;
    }

    private List<int> ActorGoodsSlots()
    {
        var inv = _state.Characters[CurrentCharIndex()].Inventory;
        var list = new List<int>();
        for (int i = 0; i < inv.Length; i++) if (inv[i] != 0) list.Add(i);
        return list;
    }

    private List<CharacterState> ActivePartyMembers()
    {
        var list = new List<CharacterState>(4);
        foreach (byte id in _state.Party)
            if (id is >= 1 and <= 4) list.Add(_state.Characters[id - 1]);
        if (list.Count == 0) list.Add(_state.Characters[0]);
        return list;
    }

    private void RedrawCurrentPhase()
    {
        switch (_phase)
        {
            case Phase.Message: _window.DrawBattleScreen(_message, -1, true, ActivePartyMembers(), _activePartyIndex); break;
            case Phase.ChooseCommand: DrawCommands(); break;
            case Phase.ChooseTarget: DrawTargetSubmenu(); break;
            case Phase.ChoosePsi: DrawPsiSubmenu(); break;
            case Phase.ChooseGoods: DrawGoodsSubmenu(); break;
            case Phase.ChooseItemTarget: DrawItemTargetSubmenu(); break;
        }
    }

    private void ShowMessage(string[] lines, Phase nextPhase)
    {
        _message = lines;
        _phase = Phase.Message;
        _nextPhase = nextPhase;
        _window.DrawBattleScreen(_message, -1, true, ActivePartyMembers(), _activePartyIndex);
    }

    private void DrawCommands()
    {
        var actor = _state.Characters[CurrentCharIndex()];
        _window.DrawBattleCommandMenu(actor.Name, CommandNamesFor(actor.Id, ActingCharacterLeadsParty()), _cursor,
            ActivePartyMembers(), _activePartyIndex);
    }

    /// <summary>The retail name of a battle command, read from the cartridge's command table ($C4:9FE1).</summary>
    private string CommandName(byte command)
    {
        int index = Math.Clamp(command, 0, CommandText.Length - 1);
        var characters = new char[CommandTextLength[index]];
        var bytes = _enemies.Rom.From(CommandText[index]);
        for (int i = 0; i < characters.Length; i++) characters[i] = (char)(bytes[i] - 0x30);
        return new string(characters);
    }

    private void DrawTargetSubmenu()
    {
        var alive = AliveEnemies();
        if (alive.Count == 0) return;
        int idx = Math.Clamp(_subCursor, 0, alive.Count - 1);
        string label = alive.Count > 1
            ? $"To: {alive[idx].Config.Name} ({idx + 1}/{alive.Count})"
            : $"To: {alive[idx].Config.Name}";
        _window.DrawBattleScreen(new[] { label }, -1, false, ActivePartyMembers(), _activePartyIndex);
    }

    /// <summary>
    /// The powers the character can use in a battle: the ones they have learned, without the ones the field
    /// uses. Teleport is not a battle power, so it is not offered in the battle's PSI menu.
    /// </summary>
    /// <summary>The powers the given character can use in battle, in the order the menu shows them.</summary>
    public List<int> BattlePowers(CharacterState ch)
    {
        var powers = new List<int>();
        foreach (int row in ch.LearnedPsi)
            if (_psi.Read(row).Effect.Kind != PsiEffectKind.Overworld) powers.Add(row);
        return powers;
    }

    /// <summary>
    /// The powers the acting character has learned, each with the name the cartridge gives it and the PP it
    /// costs. The "Special" power is the one named for the player's favourite thing.
    /// </summary>
    private string PsiName(PsiConfig psi) =>
        psi.NameIndex == PsiTable.SpecialPowerNameIndex
            ? $"PSI {_state.FavoriteThing}{_psi.TierMark(psi.Tier)}"
            : psi.Name + _psi.TierMark(psi.Tier);

    /// <summary>
    /// A power that aims at one enemy asks the player which one, the way retail does; the rest go straight
    /// out.
    /// </summary>
    private void ChoosePsiTarget(int psiIndex)
    {
        var powers = BattlePowers(_state.Characters[CurrentCharIndex()]);
        if (psiIndex < 0 || psiIndex >= powers.Count) return;
        var psi = _psi.Read(powers[psiIndex]);
        if (psi.Effect.Target == PsiTarget.SingleEnemy && AliveEnemyCount > 1)
        {
            _phase = Phase.ChooseTarget;
            _subCursor = 0;
            _targetCommand = CommandPsi;
            _targetPsiIndex = psiIndex;
            DrawTargetSubmenu();
            return;
        }
        ExecutePlayerCommand(CommandPsi, psiIndex);
    }

    /// <summary>Applies a PSI power to the battle and returns the lines the battle shows.</summary>
    private string[] ApplyPsi(CharacterState actor, int charIdx, PsiConfig psi)
    {
        var effect = psi.Effect;
        switch (effect.Kind)
        {
            case PsiEffectKind.Damage:
            {
                int amount = PsiAmount(effect);
                foreach (var enemy in PsiEnemyTargets(effect.Target))
                {
                    enemy.Hp = Math.Max(0, enemy.Hp - amount);
                    _enemyFlashFrames = 14;
                }
                break;
            }
            case PsiEffectKind.Recovery:
            {
                foreach (int idx in PsiAllyIndices(effect.Target, charIdx))
                {
                    var ally = _state.Characters[idx];
                    int amount = effect.FullRecovery ? ally.MaxHp : PsiAmount(effect);
                    int gain = Math.Max(0, Math.Min(ally.MaxHp - ally.Hp, amount));
                    ally.Hp = (ushort)(ally.Hp + gain);
                    _rollingTargetHp[idx] = ally.Hp;
                }
                break;
            }
            case PsiEffectKind.Cure:
            {
                var cures = _psi.HealCures(psi.Tier);
                foreach (int idx in PsiAllyIndices(effect.Target, charIdx))
                {
                    var ally = _state.Characters[idx];
                    if (cures.Contains(ally.Status)) ally.Status = StatusAilment.None;
                    // The gamma tier revives the unconscious but does not max the hit points out; the omega
                    // tier does both.
                    if (ally.Status == StatusAilment.Unconscious && _psi.HealRevives(psi.Tier))
                    {
                        ally.Status = StatusAilment.None;
                        ally.Hp = _psi.HealMaxesHp(psi.Tier) ? ally.MaxHp : (ushort)Math.Max(1, (int)ally.Hp);
                    }
                    _rollingTargetHp[idx] = ally.Hp;
                }
                break;
            }
            case PsiEffectKind.Status:
                ApplyStatusPsi(actor, charIdx, psi);
                break;
        }
        // The retail's own line for using a power: it says who tried it and names the power.
        return RetailMessage(PsiMessageAddress, actor.Name, (uint)psi.Id);
    }

    /// <summary>
    /// Applies a power that lays a condition on its target. What each one does is Nintendo's chart of the
    /// powers (guide pages 127 and 128): Shield "Reduces damage by half", Offense Up "Offense increases for
    /// the duration of the battle" and "Everyone's Offense increases to a max. of twice the original amount",
    /// Hypnosis "Puts enemies to sleep", Paralysis "Stops an enemy from moving", Defense Down "Decreases an
    /// enemy's Defense" and PSI Magnet "Absorb some of an enemy's PP".
    /// </summary>
    private void ApplyStatusPsi(CharacterState actor, int charIdx, PsiConfig psi)
    {
        var effect = psi.Effect;
        switch (_psi.StatusOf(psi))
        {
            case PsiStatus.OffenseUp:
                foreach (int idx in PsiAllyIndices(effect.Target, charIdx)) _offenseBoost[idx] = true;
                return;
            case PsiStatus.Shield:
                foreach (int idx in PsiAllyIndices(effect.Target, charIdx))
                    _shield[idx] = _psi.IsPowerShield(psi) ? PowerShield : ShieldOfLight;
                return;
            case PsiStatus.DefenseDown:
                foreach (var enemy in PsiEnemyTargets(effect.Target)) enemy.DefenseDown = true;
                return;
            case PsiStatus.Hypnosis:
                foreach (var enemy in PsiEnemyTargets(effect.Target)) enemy.Asleep = true;
                return;
            case PsiStatus.Paralysis:
                foreach (var enemy in PsiEnemyTargets(effect.Target)) enemy.Paralyzed = true;
                return;
            case PsiStatus.Magnet:
            {
                // The cartridge's own text: "Grabs 2-8 points of PP from one enemy and adds it to your own."
                foreach (var enemy in PsiEnemyTargets(effect.Target))
                {
                    int grab = _rng.Next(2, 9);
                    int take = Math.Min(Math.Min(enemy.Pp, grab), actor.MaxPp - actor.Pp);
                    if (take <= 0) continue;
                    enemy.Pp -= take;
                    actor.Pp = (ushort)(actor.Pp + take);
                }
                return;
            }
            case PsiStatus.Flash:
                ApplyFlash(actor, psi);
                return;
            case PsiStatus.BrainShock:
            {
                foreach (var enemy in PsiEnemyTargets(effect.Target)) enemy.Condition = StatusAilment.Possessed;
                return;
            }
            default:
                return;
        }
    }

    /// <summary>
    /// Applies PSI Flash. The cartridge's own text says what each tier does: alpha "can make the enemy start
    /// crying uncontrollably, and in some circumstances, feel strange", beta "can make the enemy feel strange,
    /// become numb, or even be destroyed", gamma "Often, it will destroy an enemy in a single strike" and omega
    /// "It generates glorious rays that have a high probability of destroying all the enemies on the scene in a
    /// single strike". Each enemy gets one of the conditions its tier names.
    /// </summary>
    private void ApplyFlash(CharacterState actor, PsiConfig psi)
    {
        // The cartridge's own words for each tier of Flash:
        //   alpha  ($EF:5049) "can make the enemy start crying uncontrollably, and in some
        //           circumstances, feel strange"
        //   beta   ($EF:506B) "can make the enemy start crying uncontrollably, and in some
        //           circumstances, can make the enemy feel strange, become numb, or even be destroyed"
        //   gamma  ($EF:50AF) "Often, it will destroy an enemy in a single strike"
        // The crying and the feeling strange are conditions of a battle only, and the retail's ten
        // status names do not name them, so the port lays on the ones it can hold: the numbness is
        // the Paralyzed and the destruction the Unconscious.
        StatusAilment[] conditions = psi.Tier switch
        {
            1 => new[] { StatusAilment.Possessed },
            2 => new[] { StatusAilment.Possessed, StatusAilment.Paralyzed, StatusAilment.Unconscious },
            3 => new[] { StatusAilment.Unconscious },
            _ => new[] { StatusAilment.Unconscious },
        };
        foreach (var enemy in PsiEnemyTargets(psi.Effect.Target))
        {
            var condition = conditions[_rng.Next(conditions.Length)];
            enemy.Condition = condition;
            if (condition == StatusAilment.Paralyzed) enemy.Paralyzed = true;
            if (condition == StatusAilment.Unconscious) enemy.Hp = 0;
        }
    }

    /// <summary>The damage or recovery a power deals: a point inside the range Nintendo's chart prints.</summary>
    private int PsiAmount(PsiEffect effect) =>
        effect.MaxAmount <= effect.MinAmount ? effect.MinAmount : _rng.Next(effect.MinAmount, effect.MaxAmount + 1);

    /// <summary>The enemies a power of this target reaches.</summary>
    private List<ActiveEnemyState> PsiEnemyTargets(PsiTarget target)
    {
        var alive = AliveEnemies();
        var targets = new List<ActiveEnemyState>();
        switch (target)
        {
            case PsiTarget.AllEnemies:
            case PsiTarget.SingleRow:
                targets.AddRange(alive);
                break;
            case PsiTarget.TwoEnemies:
            case PsiTarget.ThreeEnemies:
            case PsiTarget.FourEnemies:
            {
                int count = target == PsiTarget.TwoEnemies ? 2 : target == PsiTarget.ThreeEnemies ? 3 : 4;
                for (int i = 0; i < alive.Count && i < count; i++) targets.Add(alive[i]);
                break;
            }
            default:
                if (alive.Count == 0) break;
                int index = _chosenTarget >= 0 && _chosenTarget < alive.Count ? _chosenTarget : 0;
                targets.Add(alive[index]);
                break;
        }
        _chosenTarget = -1;
        return targets;
    }

    /// <summary>The party members a power of this target reaches.</summary>
    private List<int> PsiAllyIndices(PsiTarget target, int actorIndex)
    {
        if (target == PsiTarget.SingleAlly) return new List<int> { actorIndex };
        var indices = new List<int>();
        foreach (byte id in _state.Party)
            if (id is >= 1 and <= 4 && _state.Characters[id - 1].Hp > 0) indices.Add(id - 1);
        return indices;
    }

    private void DrawPsiSubmenu()
    {
        var powers = BattlePowers(_state.Characters[CurrentCharIndex()]);
        if (powers.Count == 0)
        {
            _window.DrawBattleScreen(new[] { _items.EmptyListName() }, -1, true, ActivePartyMembers(), _activePartyIndex);
            return;
        }
        int start = Math.Clamp(_subCursor - 1, 0, Math.Max(0, powers.Count - 4));
        int count = Math.Min(4, powers.Count - start);
        var lines = new string[count];
        for (int i = 0; i < count; i++)
        {
            // The retail's own battle PSI list shows the power's name and the mark of its level and
            // nothing else: the cost and the target are on the retail's own PSI info screen, which
            // the battle does not open.
            lines[i] = _psi.ListName(powers[start + i]);
        }
        _window.DrawBattleScreen(lines, _subCursor - start, false, ActivePartyMembers(), _activePartyIndex);
    }

    /// <summary>
    /// Uses the item in the given slot of the actor's bag on the given member, and says what the
    /// cartridge's own script says. The retail's line for a medicine is "$C9:7C06": "<name> took the
    /// <item> and used it on the <target>."
    /// </summary>
    private void UseGoodsOn(CharacterState actor, int slot, int targetIndex)
    {
        byte itemId = actor.Inventory[slot];
        actor.Inventory[slot] = 0;
        var item = _items.Read(itemId);
        var target = _state.Characters[targetIndex];
        target.ApplyItem(item, _rng);
        _rollingTargetHp[targetIndex] = target.Hp;
        ShowMessage(RetailMessage(ItemTable.UseOnMessageAddress, actor.Name, subjectName: target.Name,
            workingRegister: (uint)itemId, argumentRegister: (uint)itemId), Phase.ChooseCommand);
    }

    /// <summary>
    /// The party members an item may be used on: the ones who are standing. The retail's own line for a
    /// medicine says "<name> took the <item> and used it on the <target>." ($C9:7C06), so the target
    /// is the one the player picks.
    /// </summary>
    private List<int> AlivePartyMembers()
    {
        var members = new List<int>();
        foreach (byte id in _state.Party)
            if (id is >= 1 and <= 4 && _state.Characters[id - 1].Hp > 0) members.Add(id - 1);
        return members;
    }

    /// <summary>
    /// The window the retail shows when the player picks the member an item is used on: the member's own
    /// name, with the cursor on the one that is chosen.
    /// </summary>
    private void DrawItemTargetSubmenu()
    {
        var members = AlivePartyMembers();
        if (members.Count == 0) return;
        int index = Math.Clamp(_pendingItemTarget, 0, members.Count - 1);
        var names = new string[members.Count];
        for (int i = 0; i < members.Count; i++) names[i] = _state.Characters[members[i]].Name;
        _window.DrawBattleScreen(names, index, false, ActivePartyMembers(), _activePartyIndex);
    }

    private void DrawGoodsSubmenu()
    {
        var slots = ActorGoodsSlots();
        if (slots.Count == 0)
        {
            _window.DrawBattleScreen(new[] { _items.EmptyListName() }, -1, true, ActivePartyMembers(), _activePartyIndex);
            return;
        }
        int start = Math.Clamp(_subCursor - 1, 0, Math.Max(0, slots.Count - 4));
        int count = Math.Min(4, slots.Count - start);
        var inv = _state.Characters[CurrentCharIndex()].Inventory;
        var lines = new string[count];
        for (int i = 0; i < count; i++) lines[i] = _items.Read(inv[slots[start + i]]).Name;
        _window.DrawBattleScreen(lines, _subCursor - start, false, ActivePartyMembers(), _activePartyIndex);
    }
}
