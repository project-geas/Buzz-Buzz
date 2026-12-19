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
    public enum Phase { ChooseCommand, ChooseTarget, ChooseAllyTarget, ChoosePsiKind, ChoosePsi, ChooseGoods, Message, Ended }

    private sealed class ActiveEnemyState
    {
        public EnemyConfig Config { get; init; }
        public string DisplayName { get; set; } = "";
        public int Hp { get; set; }
        public int Pp { get; set; }
        public int TurnIndex { get; set; }

        /// <summary>Hypnosis "Puts enemies to sleep" and Paralysis "Stops an enemy from moving": either
        /// way the enemy does not act (Nintendo's chart of the powers, guide pages 127 and 128).</summary>
        public bool Asleep { get; set; }
        public bool Paralyzed { get; set; }

        /// <summary>Defense Down "Decreases an enemy's Defense" for the battle.</summary>
        public bool DefenseDown { get; set; }

        /// <summary>Remaining Psychic Shield layers on this enemy (Starstorm pierces and strips 1 layer).</summary>
        public int PsychicShieldHits { get; set; }

        /// <summary>Counter-PSI unit blocks this enemy from using PSI attacks.</summary>
        public bool CantConcentrate { get; set; }

        /// <summary>Whether this enemy's ROM FinalAction ($D5:9589 bytes 78-79) has already triggered on death.</summary>
        public bool FinalActionTriggered { get; set; }

        /// <summary>
        /// The condition a power laid on the enemy: Flash "can make the enemy start crying uncontrollably",
        /// "become numb" or "feel strange", and Brain Shock "Makes one enemy feel strange".
        /// </summary>
        public StatusAilment Condition { get; set; }

        /// <summary>
        /// The status effect a charm or a pendant laid on this enemy, read out of the cartridge: the
        /// retail's shared effect routine (<c>$C2:724A</c>) adds the effect to the enemy's own status
        /// slot, and the charm's own routine says which effect it adds.
        /// </summary>
        public byte CharmEffect { get; set; }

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

    // The retail's own lines for using an item. Its item-use dispatcher ($C9:7B6B) picks one of these
    // scripts by the item's own type, and each script takes the item's id in the argument register: it
    // swaps it into the working register before it names the item.
    private const int UsedItemMessageAddress = 0xEF8E27;


    // The retail's own line for using a power ($EF:8543): it says who tried it and names the power. The
    // damage and the healing are shown in the hit points windows and not in the text.
    private const int PsiMessageAddress = 0xEF8543;

    // The retail's own line for using a power with too few points of PP ($C8:FAC8): "@Not enough PP!"
    private const int NotEnoughPpMessageAddress = 0xC8FAAA;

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

    /// <summary>
    /// The commands the given character has, in the order the retail menu shows them.
    ///
    /// The retail's grid is two columns of three rows, read left to right and then down, and the recording
    /// shows what is in them: "Bash" and "PSI" in the first row, "Goods" and "Defend" in the second and "Pray"
    /// and "Run Away" in the third, for a character who leads the party. The Auto Fight is not one of the six:
    /// no frame of the recording shows a word as wide as it in the last row's right column.
    /// </summary>
    private static byte[] CommandsFor(byte charId, bool leadsParty)
    {
        var commands = new byte[TextWindow.BattleCommandSlots];
        for (int i = 0; i < commands.Length; i++) commands[i] = CommandNone;
        // The retail's grid is two columns of three rows, read left to right and then down, and the
        // recording shows what is in them: "Bash", "Goods" and the command of their own down the left
        // column, and "PSI", "Defend" and "Run Away" down the right.
        //
        // The left column is the character's own commands: their attack, the Goods and the command of their
        // own. The right column is the shared ones: their PSI or Spy, the Defend and the Run Away.
        commands[0] = (byte)(charId == 3 ? CommandShoot : CommandBash);          // the character's own attack
        commands[TextWindow.BattleCommandColumns] = CommandGoods;             // the Goods
        commands[TextWindow.BattleCommandColumns * 2] = charId == 2 ? (byte)CommandPray
            : charId == 4 ? (byte)CommandMirror : CommandNone;                 // the command of their own
        commands[1] = (byte)(charId == 3 ? CommandSpy : CommandPsi);           // their PSI or Spy
        commands[TextWindow.BattleCommandColumns + 1] = CommandDefend;         // the Defend
        commands[TextWindow.BattleCommandColumns * 2 + 1] = CommandRunAway;   // the Run Away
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
        var powers = BattlePowers(actor);
        for (int i = 0; i < powers.Count; i++)
        {
            var cfg = _psi.Read(powers[i]);
            if (cfg.Effect.Kind == PsiEffectKind.Recovery && actor.Pp >= cfg.PpCost) return i;
        }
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
    private readonly int[] _rollingTargetPp = new int[4];
    private readonly bool[] _defending = new bool[4];
    private readonly int[] _shieldHits = new int[4];
    private readonly byte[] _psychicShield = new byte[4];
    private readonly int[] _psychicShieldHits = new int[4];

    // Shield "Reduces damage by half" and Offense Up "increases ... to a max. of twice the original amount"
    // for the duration of the battle (Nintendo's chart of the powers, guide pages 127 and 128). The shield is a
    // number, because the power shield also deals the blocked damage back to the enemy: the cartridge's own
    // text for Shield beta says "Cuts damage in half and some of the blocked damage is dealt back to the enemy".
    private const byte ShieldNone = 0, ShieldOfLight = 1, PowerShield = 2;
    private readonly byte[] _shield = new byte[4];
    private readonly bool[] _offenseBoost = new bool[4];
    private readonly bool[] _defenseBoost = new bool[4];
    private EnemyConfig? _mirroredEnemy;
    private bool _skipFirstEnemyTurn;
    private bool _enemyAmbush;
    private const int MissMessageAddress = 0xEF76C8;
    private const int NarrowMissMessageAddress = 0xEF76D8;
    private const int MortalDamageMessageAddress = 0xEF7607;
    private const int DodgedQuicklyMessageAddress = 0xEF763C;
    private const int MirrorFailMessageAddress = 0xEF6AB0;
    private int _rollTickCounter;
    private int _activePartyIndex;
    private Phase _phase = Phase.Ended;
    private int _cursor;
    private int _subCursor;
    private int _psiKindCursor;
    private int _psiKind;
    private int _psiCursor;
    private int _targetCommand = CommandBash;
    private int _targetPsiIndex;
    private int _chosenTarget = -1;
    private int _chosenAllyIndex = -1;
    private bool _autoFight;
    private int _autoTick;
    private int _enemyFlashFrames;
    private int _screenShakeFrames;
    private int _targetBlinkTick;

    // The retail's battle command cursor blinks: it stands as the retail's own triangle and then is
    // not drawn at all, changing every tenth frame of the game's sixty frames a second.
    private const int CommandCursorBlinkFrames = 10;
    private int _commandCursorTick;
    private int _commandCursorPhase;
    private string[] _message = Array.Empty<string>();
    private Phase _nextPhase;

    public bool IsActive => _phase != Phase.Ended;
    public Phase CurrentPhase => _phase;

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

    /// <summary>
    /// The status effect a charm or a pendant laid on the enemies, one entry each: the effect the
    /// cartridge's own effect routine adds to the enemy, which is 0 for an enemy with none.
    /// </summary>
    public int[] EnemyCharmEffects
    {
        get
        {
            var effects = new int[_activeEnemies.Count];
            for (int i = 0; i < _activeEnemies.Count; i++) effects[i] = _activeEnemies[i].CharmEffect;
            return effects;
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
    public void StartGroup(Display display, int groupId, byte swirlStyle = 0)
    {
        var group = _groups.Read(groupId);
        int[] ids = group.EnemyIds.Length > 0 ? group.EnemyIds : new[] { 121 };
        StartEnemies(display, ids, group.BackgroundLayer, group.BackgroundLayer2, group.LetterboxStyle, swirlStyle);
    }

    private void StartEnemies(Display display, int[] enemyIds, int backgroundLayer, int backgroundLayer2, byte letterboxStyle, byte swirlStyle = 0)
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
        AssignEnemyDisplayNames();

        for (int i = 0; i < 4; i++)
        {
            _rollingTargetHp[i] = _state.Characters[i].Hp;
            _rollingTargetPp[i] = _state.Characters[i].Pp;
            _defending[i] = false;
            _shield[i] = ShieldNone;
            _shieldHits[i] = 0;
            _psychicShield[i] = ShieldNone;
            _psychicShieldHits[i] = 0;
            _offenseBoost[i] = false;
            _defenseBoost[i] = false;
        }
        _rollTickCounter = 0;
        _activePartyIndex = FirstAlivePartyIndex();
        _cursor = 0;
        _autoFight = false;
        _autoTick = 0;
        _enemyFlashFrames = 0;
        _screenShakeFrames = 0;
        // The command cursor's blink starts afresh with each battle, so the retail's command window opens
        // with the cursor showing rather than wherever the last battle left it.
        _commandCursorTick = 0;
        _commandCursorPhase = 0;
        _mirroredEnemy = null;
        _skipFirstEnemyTurn = swirlStyle == 1; // Green Swirl: party gets a free opening turn
        _enemyAmbush = swirlStyle == 2;        // Red Swirl: enemies get a free opening ambush turn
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
        uint argumentRegister = 0, uint condition = 0, string? workingWord = null) =>
        TextScriptInterpreter.RunBattleMessage(_enemies.Rom, _state, address, actorName, workingRegister, 0, subjectName,
            argumentRegister, condition: condition, workingWord: workingWord).Lines;

    /// <summary>
    /// The retail's own words for the two conditions whose line ends in a word and not a count: the third
    /// compressed table's word $9F is "down" and its word $B8 is " up", and the retail's own lines are
    /// "@Defense is down!" ($EF:6A00) and "@&lt;name&gt;'s Offense is up!" ($EF:69EB).
    /// </summary>
    private string StatusWord(int index)
    {
        var compressed = new CompressedText(_enemies.Rom);
        return compressed.Decode(2, (byte)index);
    }

    /// <summary>
    /// The retail's own line for an enemy's action, out of the cartridge's battle action table ($D5:7FE0):
    /// the table says which of an action script's messages the action shows, and the script names the
    /// enemy and picks the pronoun for it out of the enemy's own gender code.
    /// </summary>
    /// <summary>
    /// The retail's own lines for the four shields, out of the cartridge's own battle messages: what it
    /// says when a body is protected, when a shield grows stronger and when it goes away.
    /// </summary>
    private const int ShieldOfLightProtectedMessage = 0xEF6F9B;
    private const int ShieldOfLightStrongerMessage = 0xEF6FBE;
    private const int PowerShieldProtectedMessage = 0xEF6FD4;
    private const int PowerShieldStrongerMessage = 0xEF6FF5;
    private const int PsychicShieldProtectedMessage = 0xEF700D;
    private const int PsychicShieldStrongerMessage = 0xEF7033;
    private const int PsychicPowerShieldProtectedMessage = 0xEF7051;
    private const int PsychicPowerShieldStrongerMessage = 0xEF707B;
    private const int ShieldDisappearedMessage = 0xEF709A;
    private const int PsychicShieldDisappearedMessage = 0xEF70FB;

    /// <summary>
    /// The retail's own lines for the conditions a power lays on an enemy, out of the cartridge's own
    /// battle messages: what it says when a condition takes hold and when it wears off.
    /// </summary>
    private const int OffenseUpMessage = 0xEF69EB;
    private const int HpMaxedOutMessage = 0xEF69A2;
    private const int RecoveredHpMessage = 0xEF69BA;
    private const int DefenseDownMessage = 0xEF6A00;
    private const int FeelingStrangeMessage = 0xEF6B82;
    private const int FellAsleepMessage = 0xEF6C56;
    private const int CannotMoveMessage = 0xEF6BD4;
    private const int WokeUpMessage = 0xEF6F55;

    /// <summary>
    /// The retail's battle action for an enemy that is asleep: the battle action table holds its line at
    /// $EF:838A, and the enemy acts out of that table.
    /// </summary>
    private const int AsleepAction = 111;

    /// <summary>
    /// The retail's battle action for an enemy that cannot move around: its line is at $EF:83A8.
    /// </summary>
    private const int ParalyzedAction = 112;

    private string[] RetailActionMessage(ActiveEnemyState enemy, int actionId)
    {
        var action = _actions.Read(actionId);
        if (action.MessageAddress == 0) return Array.Empty<string>();
        var message = TextScriptInterpreter.RunBattleMessage(_enemies.Rom, _state, action.MessageAddress,
            enemy.Config.Name, enemy.Config.Gender, action.MessageIndex,
            actorGender: enemy.Config.Gender);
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
        // The retail's command cursor blinks only while the menu it stands in is on the screen, so the
        // cursor is showing when a window opens.
        if (_phase is Phase.ChooseCommand or Phase.ChoosePsiKind or Phase.ChoosePsi or Phase.ChooseGoods)
            _commandCursorTick++;
        int commandCursorPhase = (_commandCursorTick / CommandCursorBlinkFrames) & 1;
        if (commandCursorPhase != _commandCursorPhase)
        {
            _commandCursorPhase = commandCursorPhase;
            if (_phase == Phase.ChooseCommand) DrawCommands();
            else if (_phase == Phase.ChoosePsiKind || _phase == Phase.ChoosePsi) DrawPsiSubmenu();
        }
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
            ShowMessage(new[] { $"{_state.Leader.Name}'s party collapsed..." }, Phase.Ended);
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
                int injuredIdx = -1;
                double lowestRatio = 0.51;
                foreach (byte pid in _state.Party)
                {
                    if (pid is < 1 or > 4) continue;
                    var member = _state.Characters[pid - 1];
                    if (member.Hp == 0 || member.MaxHp == 0) continue;
                    double ratio = (double)member.Hp / member.MaxHp;
                    if (ratio < lowestRatio) { lowestRatio = ratio; injuredIdx = pid - 1; }
                }
                if (heal >= 0 && injuredIdx >= 0 && actor.Pp >= 5)
                {
                    _chosenAllyIndex = injuredIdx;
                    ExecutePlayerCommand(CommandPsi, heal);
                }
                else
                {
                    ExecutePlayerCommand(actor.Id == 3 ? CommandShoot : CommandBash, 0);
                }
                return IsActive;
            }
        }

        switch (_phase)
        {
            case Phase.Message:
                if ((pressed & (EarthBoundGame.ButtonA | EarthBoundGame.ButtonB)) != 0)
                {
                    _phase = _nextPhase;
                    if (_phase == Phase.ChooseCommand && _enemyAmbush)
                    {
                        _enemyAmbush = false;
                        var ambushLines = ExecuteEnemyTurns();
                        ShowMessage(ambushLines.Length > 0 ? ambushLines : new[] { "@The enemy struck first!" }, Phase.ChooseCommand);
                    }
                    else if (_phase == Phase.ChooseCommand) DrawCommands();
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
                    if ((command == CommandBash || command == CommandShoot) && AliveEnemyCount > 1)
                    {
                        _phase = Phase.ChooseTarget;
                        _subCursor = 0;
                        _targetCommand = command;
                        DrawTargetSubmenu();
                    }
                    else if (command == CommandPsi)
                    {
                        // The retail opens the PSI menu on the window of the kinds of power, with the
                        // window of the powers of the kind that is chosen beside it.
                        _phase = Phase.ChoosePsiKind;
                        _psiCursor = 0;
                        var kinds = PsiKinds(_state.Characters[CurrentCharIndex()]);
                        _psiKindCursor = 0;
                        _psiKind = kinds.Count > 0 ? kinds[0] : 0;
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
                    else if (_targetCommand == CommandGoods) ExecutePlayerCommand(CommandGoods, _targetPsiIndex);
                    else ExecutePlayerCommand(_targetCommand, _subCursor);
                }
                break;
            }

            case Phase.ChooseAllyTarget:
            {
                var members = ActivePartyMembers();
                if (members.Count == 0 || (pressed & EarthBoundGame.ButtonB) != 0)
                {
                    if (_targetCommand == CommandGoods) { _phase = Phase.ChooseGoods; DrawGoodsSubmenu(); }
                    else { _phase = Phase.ChoosePsi; DrawPsiSubmenu(); }
                }
                else if ((pressed & (EarthBoundGame.ButtonUp | EarthBoundGame.ButtonLeft)) != 0)
                {
                    _subCursor = (_subCursor + members.Count - 1) % members.Count;
                    DrawAllyTargetSubmenu();
                }
                else if ((pressed & (EarthBoundGame.ButtonDown | EarthBoundGame.ButtonRight)) != 0)
                {
                    _subCursor = (_subCursor + 1) % members.Count;
                    DrawAllyTargetSubmenu();
                }
                else if ((pressed & EarthBoundGame.ButtonA) != 0)
                {
                    int idx = Math.Clamp(_subCursor, 0, members.Count - 1);
                    _chosenAllyIndex = Math.Clamp(members[idx].Id - 1, 0, 3);
                    ExecutePlayerCommand(_targetCommand, _targetPsiIndex);
                }
                break;
            }

            case Phase.ChoosePsiKind:
            {
                // The retail's battle PSI menu is one list: the kinds of power the character has powers
                // in, each with its own powers under it, and the cursor stands on one of the powers.
                // The kind is chosen with the left and right buttons ($C2:4BC5 and $C2:4BD9), the powers
                // are moved with the up and down buttons ($C2:4BEF and $C2:4C04), the A button takes
                // the cursor on to the next power and, at the end of the kind, wraps it round to the
                // first and steps the kind on ($C2:4C4F), and the R button uses the power that is
                // chosen ($C2:4B64).
                var kinds = PsiKinds(_state.Characters[CurrentCharIndex()]);
                var kindPowers = BattlePowerList(_state.Characters[CurrentCharIndex()], _psiKind);
                if ((pressed & EarthBoundGame.ButtonB) != 0)
                {
                    _phase = Phase.ChooseCommand;
                    DrawCommands();
                }
                else if ((pressed & (EarthBoundGame.ButtonLeft | EarthBoundGame.ButtonRight)) != 0)
                {
                    int step = (pressed & EarthBoundGame.ButtonRight) != 0 ? 1 : -1;
                    _psiKindCursor = (_psiKindCursor + step + kinds.Count) % kinds.Count;
                    _psiKind = kinds[_psiKindCursor];
                    _psiCursor = 0;
                    DrawPsiSubmenu();
                }
                else if ((pressed & (EarthBoundGame.ButtonUp | EarthBoundGame.ButtonDown)) != 0)
                {
                    // The retail's up and down move the power the cursor is on, and they stop at the ends
                    // of the list rather than running round it.
                    int step = (pressed & EarthBoundGame.ButtonDown) != 0 ? -1 : 1;
                    _psiCursor = Math.Clamp(_psiCursor + step, 0, Math.Max(0, kindPowers.Count - 1));
                    DrawPsiSubmenu();
                }
                else if ((pressed & EarthBoundGame.ButtonA) != 0)
                {
                    // The A button takes the cursor on to the next power, and at the end of the kind it
                    // wraps round to the first and steps the kind on.
                    if (_psiCursor + 1 >= kindPowers.Count && kinds.Count > 1)
                    {
                        _psiKindCursor = (_psiKindCursor + 1) % kinds.Count;
                        _psiKind = kinds[_psiKindCursor];
                        _psiCursor = 0;
                    }
                    else
                    {
                        _psiCursor = Math.Min(_psiCursor + 1, Math.Max(0, kindPowers.Count - 1));
                    }
                    DrawPsiSubmenu();
                }
                else if ((pressed & EarthBoundGame.ButtonR) != 0)
                {
                    // The R button is the one that uses the power that is chosen.
                    if (kindPowers.Count > 0)
                        ChoosePsiTarget(kindPowers[Math.Clamp(_psiCursor, 0, kindPowers.Count - 1)].Row);
                    else
                    {
                        _phase = Phase.ChooseCommand;
                        DrawCommands();
                    }
                }
                break;
            }

            case Phase.ChoosePsi:
            {
                var actor = _state.Characters[CurrentCharIndex()];
                var powers = BattlePowerList(actor, _psiKind);
                int choices = powers.Count;
                if ((pressed & EarthBoundGame.ButtonB) != 0)
                {
                    _phase = Phase.ChoosePsiKind;
                    DrawPsiSubmenu();
                }
                else if (choices == 0)
                {
                    _phase = Phase.ChooseCommand;
                    DrawCommands();
                }
                else if ((pressed & (EarthBoundGame.ButtonUp | EarthBoundGame.ButtonDown)) != 0)
                {
                    // The retail's up and down move the power the cursor is on, and they stop at the ends
                    // of the list rather than running round it.
                    int step = (pressed & EarthBoundGame.ButtonDown) != 0 ? -1 : 1;
                    _psiCursor = Math.Clamp(_psiCursor + step, 0, choices - 1);
                    DrawPsiSubmenu();
                }
                else if ((pressed & EarthBoundGame.ButtonR) != 0)
                {
                    // The R button is the one that uses the power that is chosen.
                    ChoosePsiTarget(powers[Math.Clamp(_psiCursor, 0, choices - 1)].Row);
                }
                else if ((pressed & EarthBoundGame.ButtonA) != 0)
                {
                    // The A button takes the cursor on to the next power, and at the end of the kind it
                    // wraps round to the first and steps the kind on.
                    var kinds = PsiKinds(actor);
                    if (_psiCursor + 1 >= choices && kinds.Count > 1)
                    {
                        _psiKindCursor = (_psiKindCursor + 1) % kinds.Count;
                        _psiKind = kinds[_psiKindCursor];
                        _psiCursor = 0;
                    }
                    else
                    {
                        _psiCursor = Math.Min(_psiCursor + 1, choices - 1);
                    }
                    DrawPsiSubmenu();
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
                    int slotIdx = slots[_subCursor];
                    var actor = _state.Characters[CurrentCharIndex()];
                    var item = _items.Read(actor.Inventory[slotIdx]);
                    var members = ActivePartyMembers();
                    if (item.Type == ItemTable.TypeMedicine && ItemTable.Medicine(item.Id) is not null && members.Count > 1)
                    {
                        _phase = Phase.ChooseAllyTarget;
                        _subCursor = Math.Clamp(_activePartyIndex, 0, members.Count - 1);
                        _targetCommand = CommandGoods;
                        _targetPsiIndex = slotIdx;
                        DrawAllyTargetSubmenu();
                    }
                    else if (item.Type is ItemTable.TypeWeapon or ItemTable.TypeBeamWeapon
                        && AliveEnemyCount > 1)
                    {
                        // A weapon used out of the bag strikes an enemy, so the player picks one.
                        _phase = Phase.ChooseTarget;
                        _subCursor = 0;
                        _targetCommand = CommandGoods;
                        _targetPsiIndex = slotIdx;
                        DrawTargetSubmenu();
                    }
                    else if (item.Type is ItemTable.TypeBattleItem or ItemTable.TypeBattleItemAlt
                        && AliveEnemyCount > 1
                        && item.ActionId is not (247 or 176 or 179 or 181 or 184))
                    {
                        _phase = Phase.ChooseTarget;
                        _subCursor = 0;
                        _targetCommand = CommandGoods;
                        _targetPsiIndex = slotIdx;
                        DrawTargetSubmenu();
                    }
                    else
                    {
                        ExecutePlayerCommand(CommandGoods, slotIdx);
                    }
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
            if (ch.Hp > _rollingTargetHp[idx])
            {
                ch.Hp--;
                if (ch.Hp == 0) ch.Status = StatusAilment.Unconscious;
                changed = true;
            }
            else if (ch.Hp < _rollingTargetHp[idx])
            {
                ch.Hp++;
                changed = true;
            }
            if (ch.Pp > _rollingTargetPp[idx]) { ch.Pp--; changed = true; }
            else if (ch.Pp < _rollingTargetPp[idx]) { ch.Pp++; changed = true; }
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
        // Retail battle-mind status checks: Asleep (StatusGroups[2]==1), Homesick (1/8 turn skip).
        // The cartridge holds no line for either of them — the only "asleep" wording in the whole ROM is the
        // enemy's own ("@<enemy> has fallen asleep!", $EF:838A, the battle action table's entry 111) — so a
        // party member who is asleep or homesick simply misses the turn and nothing is said.
        if (actor.StatusGroups[2] == 1 && command != CommandRunAway)
        {
            if (_rng.Next(4) == 0) actor.StatusGroups[2] = 0;
            else { SkipTurn(actor); return; }
        }
        else if (actor.HasAilment(StatusAilment.Homesick) && command != CommandRunAway && _rng.Next(8) == 0)
        {
            SkipTurn(actor);
            return;
        }
        if (actionLines.Length == 0) switch (command)
        {
            case CommandBash:
            case CommandShoot:
            {
                // Retail Paralysis blocks physical attacks while still permitting PSI. The cartridge holds
                // no line for a party member who is paralyzed, so the port says nothing either.
                if (actor.HasAilment(StatusAilment.Paralyzed)) break;
                var alive = AliveEnemies();
                if (alive.Count == 0) { HandleVictory("Victory!"); return; }
                // Retail FeelingStrange (StatusGroups[3]==1): 50% chance to strike a random ally instead.
                if (actor.StatusGroups[3] == 1 && _rng.Next(2) == 0)
                {
                    var partyIdx = PsiAllyIndices(PsiTarget.AllAllies, charIdx);
                    int victimIdx = partyIdx[_rng.Next(partyIdx.Count)];
                    var victim = _state.Characters[victimIdx];
                    int selfDmg = Math.Max(1, actor.EffectiveOffense(_items) - victim.EffectiveDefense(_items) / 2);
                    _rollingTargetHp[victimIdx] = Math.Max(0, _rollingTargetHp[victimIdx] - selfDmg);
                    // The cartridge holds no line for a confused party member, so the port says nothing.
                    break;
                }
                // Retail Crying (StatusGroups[2]==2): 50% miss chance on physical attacks.
                if (actor.StatusGroups[2] == 2 && _rng.Next(2) == 0)
                {
                    var cryMiss = new List<string>(RetailMessage(AttackMessageAddress, actor.Name));
                    cryMiss.AddRange(RetailMessage(MissMessageAddress, actor.Name));
                    actionLines = cryMiss.ToArray();
                    break;
                }
                var target = alive[Math.Clamp(subChoice, 0, alive.Count - 1)];
                int baseOffense = (charIdx == 3 && _mirroredEnemy.HasValue)
                    ? _mirroredEnemy.Value.Offense
                    : actor.EffectiveOffense(_items);
                int offense = baseOffense * (_offenseBoost[charIdx] ? 2 : 1);
                int defense = target.Config.Defense;
                if (target.DefenseDown) defense /= 2;

                // Retail weapon miss rate (ExtraParam on Yo-Yo/Slingshot/Casey Bat, e.g. 3/16 or 12/16).
                var weapon = _items.Read(actor.EquippedWeapon);
                int missSixteenths = weapon.ExtraParam > 0 ? Math.Clamp((int)weapon.ExtraParam, 0, 14) : 0;
                if (missSixteenths > 0 && _rng.Next(16) < missSixteenths)
                {
                    var missLines = new List<string>(RetailMessage(AttackMessageAddress, actor.Name));
                    missLines.AddRange(RetailMessage(MissMessageAddress, actor.Name));
                    actionLines = missLines.ToArray();
                    break;
                }

                // Retail SMAAAASH chance scales with EffectiveGuts (min 1/20, or Guts/500) and deals 4*Offense - Defense.
                bool smash = _rng.Next(500) < Math.Max(25, actor.EffectiveGuts(_items));
                int dmg;
                if (smash)
                {
                    dmg = Math.Max(1, offense * 4 - defense);
                }
                else
                {
                    int baseDmg = Math.Max(1, offense * 2 - defense);
                    int variance = _rng.Next(-baseDmg / 4, baseDmg / 4 + 1);
                    dmg = Math.Max(1, baseDmg + variance);
                }
                target.Hp = Math.Max(0, target.Hp - dmg);
                var attackLines = new List<string>(RetailMessage(AttackMessageAddress, actor.Name));
                // Retail 50% wake-up on physical hit, and the retail's own line for it: "@<name> woke up!"
                // ($EF:6F55).
                if (target.Asleep && _rng.Next(2) == 0)
                {
                    target.Asleep = false;
                    attackLines.AddRange(RetailMessage(WokeUpMessage, target.Config.Name));
                }
                _enemyFlashFrames = 14;
                // The retail's own line for the attack: it says who attacks. The damage is shown in
                // the hit points window, not in the text.
                actionLines = attackLines.ToArray();
                break;
            }
            case CommandPsi:
            {
                if (subChoice <= 0 || subChoice > PsiTable.AbilityCount)
                {
                    // The cartridge holds no line for this case: the retail's menu never lets the
                    // cursor land on an empty slot, so the guard is never seen.
                    return;
                }
                var psi = _psi.Read(subChoice);
                if (actor.Pp < psi.PpCost)
                {
                    ShowMessage(RetailMessage(NotEnoughPpMessageAddress, actor.Name), Phase.ChooseCommand);
                    return;
                }
                actor.Pp -= (ushort)psi.PpCost;
                _rollingTargetPp[charIdx] = actor.Pp;
                actionLines = ApplyPsi(actor, charIdx, psi);
                break;
            }
            case CommandGoods:
            {
                if (subChoice < 0 || subChoice >= actor.Inventory.Length || actor.Inventory[subChoice] == 0)
                {
                    // The cartridge holds no line for this case either: the retail's menu never lets the
                    // cursor land on an empty slot, so the guard is never seen.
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
                // The retail's own table of the script each item runs when it is used ($D5:80FC) gives a few
                // items a line of their own - the "Broken" items say what they do ("@Ness started laughing
                // hysterically!") and the rest are left to the retail's battle item-use dispatcher, which
                // picks its line by the item's own *kind* (the retail's table at $D7:B200), not by its type.
                // The kind cuts across the types: the Minor league bat (item 20) and the Fried egg (item 89)
                // are both of their own kind but not the same one, so the type does not decide the line.
                // Only consume the item if it is actually usable and not a reusable Jeff tool.
                //
                // An item that has a script of its own in that table says it: the table is the retail's own
                // answer to what an item says when it is used. The line therefore comes from the cartridge
                // and not from the port's own choice of one — but the item's effect is still the port's own
                // work, because the cartridge's script says the line and does not carry the effect out.
                int ownScript = _items.UseScriptFor(itemId);
                switch (item.Type)
                {
                    case ItemTable.TypeFood:
                    case ItemTable.TypeLargeFood:
                        actor.Inventory[subChoice] = 0;
                        ApplyItemEffect(actor, charIdx, item);
                        actionLines = RetailMessage(ItemTable.EatMessageAddress, actor.Name,
                            workingRegister: (uint)itemId, argumentRegister: (uint)itemId);
                        break;
                    case ItemTable.TypeDrink:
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
                        if (ItemTable.Medicine(itemId) is null)
                        {
                            actionLines = RetailMessage(ItemTable.CannotUseMessageAddress, actor.Name,
                                argumentRegister: (uint)itemId);
                            break;
                        }
                        actor.Inventory[subChoice] = 0;
                        int allyIdx = _chosenAllyIndex >= 0 ? _chosenAllyIndex : charIdx;
                        _chosenAllyIndex = -1;
                        var ally = _state.Characters[allyIdx];
                        // The retail's own line for a medicine is the one that names the condition it cured:
                        // the cartridge's dispatcher at `$C2:9AEA` reads the condition out of the
                        // character's record and picks the line, so the port asks the same question of the
                        // same record and says the line the retail would say.
                        var cured = ally.ApplyItem(item, _rng);
                        _rollingTargetHp[allyIdx] = ally.Hp;
                        _rollingTargetPp[allyIdx] = ally.Pp;
                        actionLines = cured.Message != 0
                            ? RetailMessage(cured.Message, actor.Name, subjectName: ally.Name,
                                workingRegister: (uint)itemId, argumentRegister: (uint)itemId)
                            : RetailMessage(ItemTable.UseOnMessageAddress, actor.Name, subjectName: ally.Name,
                                workingRegister: (uint)itemId, argumentRegister: (uint)itemId);
                        break;
                    }
                    case ItemTable.TypeCondiment:
                    {
                        // The retail's own table of the script each item runs when it is used ($D5:80FC) gives
                        // the condiments that go with a food a line of their own: the Tin of Cocoa's is
                        // $EF:8CAC, "@<name> knitted its brow!", and the Carton of cream's $EF:8CC7.
                        int condimentScript = ownScript;
                        actor.Inventory[subChoice] = 0;
                        actionLines = RetailMessage(condimentScript != 0 ? condimentScript
                            : ItemTable.NothingHappenedMessageAddress, actor.Name,
                            workingRegister: (uint)itemId, argumentRegister: (uint)itemId);
                        break;
                    }
                    case ItemTable.TypeWeapon:
                    case ItemTable.TypeBeamWeapon:
                    {
                        // A weapon used out of the bag strikes an enemy with it, the way the equipped
                        // weapon does: the retail's own line for it is in the table of what each item
                        // says when it is used ("@Ness fired the Yo-yo!"), and the strike is the
                        // equipped weapon's own rule — the miss rate in the item's row and the
                        // offense against the enemy's defense.
                        actor.Inventory[subChoice] = 0;
                        var alive = AliveEnemies();
                        if (alive.Count > 0)
                        {
                            var target = alive[Math.Clamp(_chosenTarget >= 0 ? _chosenTarget : 0, 0, alive.Count - 1)];
                            _chosenTarget = -1;
                            int missSixteenths = item.ExtraParam > 0 ? Math.Clamp((int)item.ExtraParam, 0, 14) : 0;
                            if (missSixteenths > 0 && _rng.Next(16) < missSixteenths)
                            {
                                actionLines = RetailMessage(MissMessageAddress, actor.Name);
                                break;
                            }
                            int offense = actor.EffectiveOffense(_items) * (_offenseBoost[charIdx] ? 2 : 1);
                            int defense = target.Config.Defense;
                            if (target.DefenseDown) defense /= 2;
                            int damage = Math.Max(1, offense * 2 - defense);
                            damage += _rng.Next(-damage / 4, damage / 4 + 1);
                            target.Hp = Math.Max(0, target.Hp - Math.Max(1, damage));
                            _enemyFlashFrames = 14;
                        }
                        int weaponScript = _items.BattleUseScriptFor(itemId);
                        actionLines = weaponScript != 0
                            ? RetailMessage(weaponScript, actor.Name,
                                workingRegister: (uint)itemId, argumentRegister: (uint)itemId)
                            : RetailMessage(UsedItemMessageAddress, actor.Name,
                                workingRegister: (uint)itemId, argumentRegister: (uint)itemId);
                        break;
                    }
                    case ItemTable.TypeBattleItem:
                    case ItemTable.TypeBattleItemAlt:
                        if (!ItemTable.IsReusableBattleItem(item)) actor.Inventory[subChoice] = 0;
                        ApplyBattleItemEffect(actor, charIdx, item);
                        // A battle item that has a script of its own in the retail's table says it, and the
                        // rest are left to the retail's battle item-use dispatcher, which says the item was
                        // used ($EF:8E27, "@<name> used the <item>!").
                        actionLines = ownScript != 0
                            ? RetailMessage(ownScript, actor.Name,
                                workingRegister: (uint)itemId, argumentRegister: (uint)itemId)
                            : RetailMessage(UsedItemMessageAddress, actor.Name,
                                workingRegister: (uint)itemId, argumentRegister: (uint)itemId);
                        break;
                    default:
                    {
                        // The items the port has no other use for keep their own line from the retail's table
                        // - the "Broken" items say what they do ("@Ness started laughing hysterically!") -
                        // and the rest are left to the retail's battle item-use dispatcher, which picks its
                        // line by the item's own kind and never by its type.
                        //
                        // The guns and the charms have their own battle line in the same table, in the
                        // records that start with $00: the Yo-yo says "@Ness fired the Yo-yo!", the
                        // Slingshot "@Ness lashed out with the Slingshot!", and a charm says what it did
                        // to the enemy. Without it they all said the generic "@Ness used the <item>!".
                        actor.Inventory[subChoice] = 0;

                        // A charm or a pendant does something to the enemy as well as saying so: the
                        // retail's table of what each item says when it is used holds, after the line, the
                        // pointer to the native routine that applies the effect, and that routine lays a
                        // status effect on the enemy. The Travel charm and the Flame, Rain and Sea
                        // pendants lay the effect 4 and the Crystal charm and the Night pendant the
                        // effects 5 and 7.
                        byte charmEffect = _items.CharmEffectFor(itemId);
                        if (charmEffect != 0)
                        {
                            var alive = AliveEnemies();
                            if (alive.Count > 0)
                            {
                                var target = alive[Math.Clamp(_chosenTarget >= 0 ? _chosenTarget : 0, 0, alive.Count - 1)];
                                _chosenTarget = -1;
                                target.CharmEffect = charmEffect;
                                _enemyFlashFrames = 10;
                            }
                        }

                        int battleScript = _items.BattleUseScriptFor(itemId);
                        if (ownScript != 0 || battleScript != 0)
                        {
                            int script = ownScript != 0 ? ownScript : battleScript;
                            actionLines = RetailMessage(script, actor.Name,
                                workingRegister: (uint)itemId, argumentRegister: (uint)itemId);
                            break;
                        }
                        // The retail's own battle item-use dispatcher ($C9:7B6B) is a cartridge script. It
                        // makes three tests, and every one of them writes the script's *working* register
                        // while the branch it makes tests the script's *condition*, which only the first
                        // test — $0B $02 — ever sets. That test asks whether the item's kind is 2, and
                        // $19 $21 leaves a 0 or a 1 there, so it is never true: the "drank it" line and
                        // the "used it on" line are both unreachable, and what the dispatcher says is the
                        // "ate it" line when the item still has an effect and the "took it out" line when
                        // it does not.
                        actionLines = _items.LineFor(itemId) == ItemTable.DispatcherLine.Ate
                            ? RetailMessage(ItemTable.EatMessageAddress, actor.Name,
                                workingRegister: (uint)itemId, argumentRegister: (uint)itemId)
                            : RetailMessage(ItemTable.TookItOutMessageAddress, actor.Name,
                                workingRegister: (uint)itemId, argumentRegister: (uint)itemId);
                        break;
                    }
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
                // Retail Pray random light outcomes (Warm Light, Mysterious Light, Golden Light, Rainbow Light,
                // Mysterious Aroma, Thunder/Brain Shock, Heavy Air, Dazzling Light).
                int prayRoll = _rng.Next(8);
                switch (prayRoll)
                {
                    case 0: // Warm light: heals party HP
                        foreach (byte pid in _state.Party)
                            if (pid is >= 1 and <= 4 && _state.Characters[pid - 1].Hp > 0)
                            {
                                var m = _state.Characters[pid - 1];
                                _rollingTargetHp[pid - 1] = Math.Min(m.MaxHp, _rollingTargetHp[pid - 1] + 25);
                            }
                        break;
                    case 1: // Mysterious light: restores party PP
                        foreach (byte pid in _state.Party)
                            if (pid is >= 1 and <= 4 && _state.Characters[pid - 1].Hp > 0)
                            {
                                var m = _state.Characters[pid - 1];
                                m.Pp = (ushort)Math.Min(m.MaxPp, m.Pp + 8);
                                _rollingTargetPp[pid - 1] = m.Pp;
                            }
                        break;
                    case 2: // Golden light: fully restores one living ally's HP
                    {
                        var living = ActivePartyMembers();
                        if (living.Count > 0)
                        {
                            var chosen = living[_rng.Next(living.Count)];
                            _rollingTargetHp[chosen.Id - 1] = chosen.MaxHp;
                        }
                        break;
                    }
                    case 3: // Rainbow light: revives unconscious party members
                        foreach (byte pid in _state.Party)
                            if (pid is >= 1 and <= 4 && _state.Characters[pid - 1].Hp == 0)
                            {
                                var m = _state.Characters[pid - 1];
                                m.CureAilment(StatusAilment.Unconscious);
                                m.Hp = (ushort)Math.Max(1, m.MaxHp / 2);
                                _rollingTargetHp[pid - 1] = m.Hp;
                            }
                        break;
                    case 4: // Mysterious aroma: puts enemies to sleep
                        foreach (var enemy in AliveEnemies()) enemy.Asleep = true;
                        break;
                    case 5: // Subtle thunder: confuses enemies (Brain Shock)
                        foreach (var enemy in AliveEnemies()) enemy.Condition = StatusAilment.Possessed;
                        break;
                    case 6: // Heavy air: lowers enemy Defense
                        foreach (var enemy in AliveEnemies()) enemy.DefenseDown = true;
                        break;
                    default: // Dazzling light: damages all enemies
                        foreach (var enemy in AliveEnemies())
                        {
                            enemy.Hp = Math.Max(0, enemy.Hp - 20);
                            _enemyFlashFrames = 14;
                        }
                        break;
                }
                actionLines = RetailMessage(PrayMessageAddress, actor.Name);
                break;
            }

            case CommandMirror:
            {
                var target = FirstAliveEnemy();
                if (target == null) break;
                int rate = target.Config.MaxCallCount; // Byte 93 = retail Mirror success rate (%)
                if (target.Config.BossFlag == 0 && (rate == 0 || _rng.Next(100) < rate))
                {
                    _mirroredEnemy = target.Config;
                    actionLines = RetailMessage(MirrorMessageAddress, actor.Name, subjectName: target.Config.Name);
                }
                else
                {
                    actionLines = RetailMessage(MirrorFailMessageAddress, actor.Name, subjectName: target.Config.Name);
                }
                break;
            }

            case CommandSpy:
            {
                var target = FirstAliveEnemy();
                if (target == null) { actionMsg = $"{actor.Name} spied around!"; break; }
                var cfg = target.Config;
                var spy = new List<string>(RetailMessage(SpyMessageAddress, actor.Name, 0, cfg.Name));
                spy.Add($"Offense {cfg.Offense} / Defense {cfg.Defense}!");
                if (cfg.FireWeakness == 0) spy.Add("Weak to PSI Fire!");
                else if (cfg.FreezeWeakness == 0) spy.Add("Weak to PSI Freeze!");
                if (cfg.DropItemId != 0) spy.Add($"Has {_items.Read(cfg.DropItemId).Name}!");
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
                bool unrunnable = _activeEnemies.Exists(e => e.Alive && (e.Config.Unrunnable != 0 || e.Config.BossFlag != 0));
                int enemySpeed = FirstAliveEnemy()?.Config.Speed ?? 1;
                if (!unrunnable && actor.EffectiveSpeed(_items) + _rng.Next(20) >= enemySpeed)
                {
                    Result = Outcome.Escaped;
                    ShowMessage(TextScriptInterpreter.RunBattleMessage(_enemies.Rom, _state,
                        EscapeSuccessMessageAddress, _state.Leader.Name, 0, 0).Lines, Phase.Ended);
                    return;
                }
                actionLines = TextScriptInterpreter.RunBattleMessage(_enemies.Rom, _state,
                    EscapeFailMessageAddress, _state.Leader.Name, 0, 0).Lines;
                break;
            }

            default:
                actionMsg = $"{actor.Name} is on guard!";
                break;
        }

        var finalActionLines = TriggerFinalActions();
        if (AliveEnemyCount == 0)
        {
            HandleVictory(actionMsg, finalActionLines);
            return;
        }

        // Advance to next alive party member, or run enemy turns once all party members have acted.
        int nextMember = NextAlivePartyIndex(_activePartyIndex);
        var lines = new List<string>();
        if (actionMsg.Length > 0) lines.Add(actionMsg);
        lines.AddRange(actionLines);
        lines.AddRange(finalActionLines);
        if (nextMember >= 0)
        {
            _activePartyIndex = nextMember;
            _cursor = 0;
            ShowMessage(lines.ToArray(), Phase.ChooseCommand);
        }
        else
        {
            _activePartyIndex = FirstAlivePartyIndex();
            if (_skipFirstEnemyTurn) _skipFirstEnemyTurn = false;
            else lines.AddRange(ExecuteEnemyTurns());
            ShowMessage(lines.ToArray(), Phase.ChooseCommand);
        }
    }

    /// <summary>
    /// A party member who is asleep or homesick misses the turn. The cartridge holds no line for either of
    /// them, so nothing is said and the turn passes on.
    /// </summary>
    private void SkipTurn(CharacterState actor)
    {
        int nextMember = NextAlivePartyIndex(_activePartyIndex);
        if (nextMember >= 0)
        {
            _activePartyIndex = nextMember;
            _cursor = 0;
            ShowMessage(Array.Empty<string>(), Phase.ChooseCommand);
            return;
        }
        _activePartyIndex = FirstAlivePartyIndex();
        if (_skipFirstEnemyTurn) _skipFirstEnemyTurn = false;
        ShowMessage(ExecuteEnemyTurns(), Phase.ChooseCommand);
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
            if (enemy.Asleep)
            {
                // The retail's own line for an enemy that wakes up: "@<name> woke up!" ($EF:6F55).
                if (_rng.Next(4) == 0)
                {
                    enemy.Asleep = false;
                    lines.AddRange(RetailMessage(WokeUpMessage, enemy.Config.Name));
                }
                else
                {
                    // The retail's own line for it, from the battle action table ($EF:838A).
                    lines.AddRange(RetailActionMessage(enemy, AsleepAction));
                    continue;
                }
            }
            if (enemy.Paralyzed)
            {
                // The retail's own line for it, from the battle action table ($EF:83A8).
                lines.AddRange(RetailActionMessage(enemy, ParalyzedAction));
                continue;
            }
            int slot = enemy.Config.ActionOrder switch
            {
                1 => enemy.TurnIndex++ & 3,
                2 => _rng.Next(8) switch { < 4 => 0, < 6 => 1, 6 => 2, _ => 3 },
                3 => (enemy.TurnIndex++ / 2) & 3,
                _ => _rng.Next(4),
            };
            ushort action = slot switch
            {
                0 => enemy.Config.Action0,
                1 => enemy.Config.Action1,
                2 => enemy.Config.Action2,
                _ => enemy.Config.Action3,
            };

            // The retail's idle actions: the battle action table holds them at 25 to 28, and each one says
            // what the enemy does instead of attacking — "fell down!", "is being absentminded.", "is
            // reeling.", "is wobbly." The enemy acts out of the table like any other action.
            if (action is >= 25 and <= 28)
            {
                lines.AddRange(RetailActionMessage(enemy, action));
                continue;
            }

            int targetIdx = aliveParty[_rng.Next(aliveParty.Count)];
            var target = _state.Characters[targetIdx];
            string[] retail = RetailActionMessage(enemy, action);
            string joinedRetail = retail.Length > 0 ? string.Join(" ", retail) : "";

            // Retail enemy special actions ($EF:9A4A+): call for help, self-destruct, healing, psychic shield.
            if (joinedRetail.Contains("called for help", StringComparison.OrdinalIgnoreCase)
                || joinedRetail.Contains("sowed some seeds", StringComparison.OrdinalIgnoreCase))
            {
                if (retail.Length > 0) lines.AddRange(retail);
                if (_activeEnemies.Count < 6)
                {
                    _activeEnemies.Add(new ActiveEnemyState
                    {
                        Config = enemy.Config,
                        Hp = enemy.Config.Hp,
                        Pp = enemy.Config.Pp,
                    });
                    AssignEnemyDisplayNames();
                }
                continue;
            }
            if (joinedRetail.Contains("Psychic Shield", StringComparison.OrdinalIgnoreCase))
            {
                enemy.PsychicShieldHits = 3;
                if (retail.Length > 0) lines.AddRange(retail);
                continue;
            }
            if (joinedRetail.Contains("Lifeup", StringComparison.OrdinalIgnoreCase)
                || joinedRetail.Contains("recovered", StringComparison.OrdinalIgnoreCase))
            {
                ActiveEnemyState injured = enemy;
                foreach (var allyEnemy in _activeEnemies)
                    if (allyEnemy.Alive && (allyEnemy.Config.Hp - allyEnemy.Hp) > (injured.Config.Hp - injured.Hp))
                        injured = allyEnemy;
                int healAmt = Math.Max(15, injured.Config.Hp / 3);
                injured.Hp = Math.Min(injured.Config.Hp, injured.Hp + healAmt);
                if (retail.Length > 0) lines.AddRange(retail);
                continue;
            }
            if (joinedRetail.Contains("exploded", StringComparison.OrdinalIgnoreCase)
                || joinedRetail.Contains("burst into flames", StringComparison.OrdinalIgnoreCase))
            {
                int explodeDef = target.EffectiveDefense(_items);
                int explodeDmg = Math.Max(1, enemy.Config.Offense * 3 - explodeDef);
                if (_defending[targetIdx]) explodeDmg = Math.Max(1, explodeDmg / 2);
                var (mul, _) = _state.DifficultyMultipliers();
                explodeDmg = Math.Max(1, (int)Math.Round(explodeDmg * mul));
                _rollingTargetHp[targetIdx] = Math.Max(0, _rollingTargetHp[targetIdx] - explodeDmg);
                _screenShakeFrames = 18;
                enemy.Hp = 0;
                if (retail.Length > 0) lines.AddRange(retail);
                continue;
            }

            bool isLightning = joinedRetail.Contains("Thunder", StringComparison.OrdinalIgnoreCase)
                || joinedRetail.Contains("lightning", StringComparison.OrdinalIgnoreCase);
            if (isLightning && Array.IndexOf(target.Inventory, (byte)1) >= 0) // Item 1 = Franklin badge ($D5:5000)
            {
                int reflectedDmg = Math.Max(20, enemy.Config.Offense * 2);
                enemy.Hp = Math.Max(0, enemy.Hp - reflectedDmg);
                _enemyFlashFrames = 14;
                if (retail.Length > 0) lines.AddRange(retail);
                lines.Add("@The Franklin badge reflected the lightning!");
                continue;
            }

            bool isPsiAttack = isLightning
                || joinedRetail.Contains("PSI", StringComparison.OrdinalIgnoreCase)
                || joinedRetail.Contains("PK ", StringComparison.OrdinalIgnoreCase)
                || joinedRetail.Contains("Fire", StringComparison.OrdinalIgnoreCase)
                || joinedRetail.Contains("Freeze", StringComparison.OrdinalIgnoreCase)
                || joinedRetail.Contains("Starstorm", StringComparison.OrdinalIgnoreCase);

            if (isPsiAttack && enemy.CantConcentrate)
            {
                lines.Add($"@{enemy.DisplayName} couldn't concentrate!");
                continue;
            }

            // Retail enemy miss / Luck-based target dodge check on physical attacks.
            if (!isPsiAttack && enemy.Config.MissRate > 0 && _rng.Next(16) < Math.Min((int)enemy.Config.MissRate, 8))
            {
                if (retail.Length > 0) lines.AddRange(retail);
                else lines.AddRange(RetailMessage(EnemyAttackMessageAddress, enemy.Config.Name));
                lines.AddRange(RetailMessage(NarrowMissMessageAddress, enemy.Config.Name, subjectName: target.Name));
                continue;
            }
            if (!isPsiAttack && target.EffectiveLuck(_items) > 0 && _rng.Next(500) < target.EffectiveLuck(_items))
            {
                if (retail.Length > 0) lines.AddRange(retail);
                else lines.AddRange(RetailMessage(EnemyAttackMessageAddress, enemy.Config.Name));
                lines.AddRange(RetailMessage(DodgedQuicklyMessageAddress, enemy.Config.Name, subjectName: target.Name));
                continue;
            }

            int targetDef = (targetIdx == 3 && _mirroredEnemy.HasValue)
                ? _mirroredEnemy.Value.Defense
                : target.EffectiveDefense(_items);
            if (_defenseBoost[targetIdx]) targetDef = (targetDef * 5) / 4;
            int raw = Math.Max(1, enemy.Config.Offense * 2 - targetDef);
            if (_defending[targetIdx]) raw = Math.Max(1, raw / 2);
            int blocked = 0;
            bool reflected = false;
            if (isPsiAttack && _psychicShield[targetIdx] != ShieldNone)
            {
                reflected = _psychicShield[targetIdx] == PowerShield;
                blocked = raw;
                raw = 0;
                // The retail's own line for a psychic shield that goes away when it has done its work:
                // "@<name>'s psychic shield made <name> disappear!" ($EF:70FB).
                if (--_psychicShieldHits[targetIdx] <= 0)
                {
                    _psychicShield[targetIdx] = ShieldNone;
                    lines.AddRange(RetailMessage(PsychicShieldDisappearedMessage, target.Name, subjectName: enemy.Config.Name));
                }            }
            else if (!isPsiAttack && _shield[targetIdx] != ShieldNone)
            {
                int halved = Math.Max(1, raw / 2);
                blocked = raw - halved;
                raw = halved;
                reflected = _shield[targetIdx] == PowerShield;
                // The retail's own line for a shield that goes away when it has done its work: "@<name>'s
                // shield disappeared!" ($EF:709A).
                if (--_shieldHits[targetIdx] <= 0)
                {
                    _shield[targetIdx] = ShieldNone;
                    lines.AddRange(RetailMessage(ShieldDisappearedMessage, target.Name));
                }
            }
            byte prot = target.ProtectionMask(_items);
            if (isPsiAttack && joinedRetail.Contains("Fire", StringComparison.OrdinalIgnoreCase) && (prot & 0x03) != 0)
                raw = (prot & 0x03) >= 3 ? Math.Max(1, raw / 20) : Math.Max(1, raw / 2);
            else if (isPsiAttack && joinedRetail.Contains("Freeze", StringComparison.OrdinalIgnoreCase) && (prot & 0x0C) != 0)
                raw = (prot & 0x0C) >= 0x0C ? Math.Max(1, raw / 20) : Math.Max(1, raw / 2);

            int mortalDamage = 0;
            bool endured = false;
            if (raw > 0)
            {
                int baseDmg = Math.Max(1, raw + _rng.Next(-1, 2));
                var (enemyDmgMul, _) = _state.DifficultyMultipliers();
                int dmg = Math.Max(1, (int)Math.Round(baseDmg * enemyDmgMul));
                int prevTargetHp = _rollingTargetHp[targetIdx];
                int nextTargetHp = Math.Max(0, prevTargetHp - dmg);
                // Retail Guts 1-HP endurance on mortal damage (min 1/20, scaling with EffectiveGuts/500).
                if (prevTargetHp > 1 && nextTargetHp == 0 && _rng.Next(500) < Math.Max(25, target.EffectiveGuts(_items)))
                {
                    nextTargetHp = 1;
                    endured = true;
                }
                else if (prevTargetHp > 0 && nextTargetHp == 0)
                {
                    mortalDamage = dmg;
                }
                _rollingTargetHp[targetIdx] = nextTargetHp;
                _screenShakeFrames = 12;
            }
            if (retail.Length > 0) lines.AddRange(retail);
            else lines.AddRange(RetailMessage(EnemyAttackMessageAddress, enemy.Config.Name));
            if (mortalDamage > 0)
                lines.AddRange(RetailMessage(MortalDamageMessageAddress, enemy.Config.Name, (uint)mortalDamage, target.Name));
            else if (endured)
                lines.Add($"@{target.Name} endured the mortal attack!");

            // Inflict retail status ailments when enemy action text names them.
            if (joinedRetail.Contains("poison", StringComparison.OrdinalIgnoreCase)) target.Status = StatusAilment.Poisoned;
            else if (joinedRetail.Contains("nausea", StringComparison.OrdinalIgnoreCase)) target.Status = StatusAilment.Nauseous;
            else if (joinedRetail.Contains("cold", StringComparison.OrdinalIgnoreCase)) target.Status = StatusAilment.Sniffling;
            else if (joinedRetail.Contains("mushroom", StringComparison.OrdinalIgnoreCase)) target.Status = StatusAilment.Mashroomized;
            else if (joinedRetail.Contains("paralyz", StringComparison.OrdinalIgnoreCase) && (prot & 0xC0) == 0) target.Status = StatusAilment.Paralyzed;
            else if (joinedRetail.Contains("hypno", StringComparison.OrdinalIgnoreCase) || joinedRetail.Contains("asleep", StringComparison.OrdinalIgnoreCase)) target.StatusGroups[2] = 1;
            else if (joinedRetail.Contains("crying", StringComparison.OrdinalIgnoreCase)) target.StatusGroups[2] = 2;
            else if (joinedRetail.Contains("strange", StringComparison.OrdinalIgnoreCase)) target.StatusGroups[3] = 1;

            if (blocked > 0 && reflected)
            {
                enemy.Hp = Math.Max(0, enemy.Hp - blocked);
                _enemyFlashFrames = 14;
            }
        }
        lines.AddRange(TriggerFinalActions());

        // Poison damage tick at end of round (~20 HP in retail).
        foreach (int idx in aliveParty)
        {
            if (_state.Characters[idx].HasAilment(StatusAilment.Poisoned))
                _rollingTargetHp[idx] = Math.Max(0, _rollingTargetHp[idx] - 20);
        }
        return lines.ToArray();
    }

    private List<string> TriggerFinalActions()
    {
        var lines = new List<string>();
        var aliveParty = new List<int>();
        foreach (byte id in _state.Party)
            if (id is >= 1 and <= 4 && _state.Characters[id - 1].Hp > 0) aliveParty.Add(id - 1);

        foreach (var enemy in _activeEnemies)
        {
            if (enemy.Alive || enemy.FinalActionTriggered || enemy.Config.FinalAction == 0) continue;
            enemy.FinalActionTriggered = true;
            string[] retail = RetailActionMessage(enemy, enemy.Config.FinalAction);
            if (retail.Length > 0) lines.AddRange(retail);
            if (aliveParty.Count == 0) continue;

            int targetIdx = aliveParty[_rng.Next(aliveParty.Count)];
            var target = _state.Characters[targetIdx];
            int targetDef = target.EffectiveDefense(_items);
            int raw = Math.Max(20, enemy.Config.Offense * 3 - targetDef);
            if (_defending[targetIdx]) raw = Math.Max(1, raw / 2);
            byte prot = target.ProtectionMask(_items);
            if ((prot & 0x03) != 0) raw = (prot & 0x03) >= 3 ? Math.Max(1, raw / 20) : Math.Max(1, raw / 2);
            var (mul, _) = _state.DifficultyMultipliers();
            int dmg = Math.Max(1, (int)Math.Round(raw * mul));
            _rollingTargetHp[targetIdx] = Math.Max(0, _rollingTargetHp[targetIdx] - dmg);
            // Apply immediate blast roll ticks so the player feels the Territorial Oak / Nuclear Reactor burn.
            int immediateRoll = Math.Min(Math.Max(0, target.Hp - 1), Math.Max(1, dmg / 4));
            target.Hp = (ushort)(target.Hp - immediateRoll);
            _screenShakeFrames = 18;
        }
        return lines;
    }

    private void HandleVictory(string finalBlow, List<string>? finalActionLines = null)
    {
        uint totalExp = 0;
        int totalMoney = 0;
        foreach (var e in _activeEnemies)
        {
            totalExp += e.Config.Experience;
            totalMoney += e.Config.Money;
        }

        // In retail EarthBound, Dad deposits battle prize money exclusively into the player's ATM bank account.
        _state.BankMoney = Math.Min(GameState.MaxBankMoney, _state.BankMoney + totalMoney);
        Result = Outcome.Victory;
        bool isBoss = totalExp >= 200 || _activeEnemies.Exists(e => e.Config.BossFlag != 0);
        BattleMusicTrack = isBoss ? 0x06 : 0x05; // Retail "You Win!" / "You Win! (Boss)" SPC fanfare (Pack 5)
        bool leveledUp = false;
        string levelName = "";
        byte newLevel = 1;

        int livingCount = 0;
        foreach (byte id in _state.Party)
            if (id is >= 1 and <= 4 && _state.Characters[id - 1].Hp > 0) livingCount++;
        uint expPerMember = livingCount > 0 ? Math.Max(1u, totalExp / (uint)livingCount) : totalExp;

        foreach (byte id in _state.Party)
        {
            if (id is < 1 or > 4) continue;
            int idx = id - 1;
            var ch = _state.Characters[idx];
            if (ch.Hp == 0) continue;
            // Victory immediately stops mortal rolling HP and clears battle-only statuses.
            _rollingTargetHp[idx] = Math.Max(1, (int)ch.Hp);
            ch.ClearBattleStatuses();
            ch.Experience += (int)expPerMember;
            if (_expTable.ApplyLevelUps(ch, _psi, _rng))
            {
                leveledUp = true;
                levelName = ch.Name;
                newLevel = ch.Level;
            }
        }

        // Retail present-box item drop roll (chance = (1 << DropRate) / 128).
        string? dropMsg = null;
        if (_activeEnemies.Count > 0)
        {
            var last = _activeEnemies[^1].Config;
            if (last.DropItemId != 0 && _rng.Next(128) < (1 << Math.Clamp((int)last.DropRate, 0, 7)))
            {
                var leaderInv = _state.Leader.Inventory;
                int empty = Array.IndexOf(leaderInv, (byte)0);
                if (empty >= 0)
                {
                    leaderInv[empty] = last.DropItemId;
                    dropMsg = $"Got a present: {_items.Read(last.DropItemId).Name}!";
                }
            }
        }

        // Retail Homesickness trigger on Ness after leaving Onett (Twoson flag 210, Lv 15-75).
        var ness = _state.Characters[0];
        if (ness.Hp > 0 && ness.Level is >= 15 and <= 75 && !ness.HasAilment(StatusAilment.Homesick) && _state.GetFlag(210))
        {
            int denom = ness.Level <= 30 ? 32 : ness.Level <= 45 ? 64 : 128;
            if (_rng.Next(denom) == 0) ness.StatusGroups[5] = 1;
        }

        string? deathMsg = _activeEnemies.Count > 0
            ? DecodeBattleScriptLine(_activeEnemies[^1].Config.DeathTextAddress, _activeEnemies[^1].Config.Name)
            : null;
        var lines = new List<string>();
        if (finalActionLines is { Count: > 0 }) lines.AddRange(finalActionLines);
        lines.Add(deathMsg ?? finalBlow);
        lines.Add($"YOU WON! +{totalExp} EXP, {GameState.MoneyText(totalMoney)}");
        if (leveledUp) lines.Add($"{levelName} reached Level {newLevel}!");
        if (dropMsg != null) lines.Add(dropMsg);
        ShowMessage(lines.ToArray(), Phase.Ended);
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
        if (item.Type is ItemTable.TypeFood or ItemTable.TypeLargeFood)
            _items.ApplyFoodWithCondiment(actor, actor, item, _rng);
        else
            actor.ApplyItem(item, _rng);
        _rollingTargetHp[charIdx] = actor.Hp;
        _rollingTargetPp[charIdx] = actor.Pp;
    }

    /// <summary>
    /// Applies a retail battle item ($D5:5000 type 0x34) dispatched by its ROM <see cref="ItemConfig.ActionId"/>
    /// (bytes 29–30): bottle rockets, bombs/bazookas, Shield killer, Neutralizer, HP-suckers, and immobilizers.
    /// </summary>
    private void ApplyBattleItemEffect(CharacterState actor, int charIdx, ItemConfig item)
    {
        var alive = AliveEnemies();
        if (alive.Count == 0) return;
        int idx = _chosenTarget >= 0 && _chosenTarget < alive.Count ? _chosenTarget : 0;
        var target = alive[idx];
        _chosenTarget = -1;
        switch (item.ActionId)
        {
            case 163: // Bottle rocket
                target.Hp = Math.Max(0, target.Hp - _rng.Next(100, 141));
                _enemyFlashFrames = 14;
                break;
            case 164: // Big bottle rocket
                target.Hp = Math.Max(0, target.Hp - _rng.Next(500, 651));
                _enemyFlashFrames = 18;
                break;
            case 165: // Multi bottle rocket (20 hits)
            {
                int total = 0;
                for (int h = 0; h < 20; h++) total += _rng.Next(100, 131);
                target.Hp = Math.Max(0, target.Hp - total);
                _enemyFlashFrames = 24;
                break;
            }
            case 310: // Bazooka (enemy row)
                foreach (var e in PsiEnemyTargets(PsiTarget.SingleRow)) e.Hp = Math.Max(0, e.Hp - _rng.Next(150, 251));
                _enemyFlashFrames = 18;
                break;
            case 311: // Heavy bazooka (enemy row)
                foreach (var e in PsiEnemyTargets(PsiTarget.SingleRow)) e.Hp = Math.Max(0, e.Hp - _rng.Next(300, 451));
                _enemyFlashFrames = 20;
                break;
            case 167: // Bomb (enemy row)
                foreach (var e in PsiEnemyTargets(PsiTarget.SingleRow)) e.Hp = Math.Max(0, e.Hp - _rng.Next(70, 111));
                _enemyFlashFrames = 16;
                break;
            case 168: // Super bomb (enemy row)
                foreach (var e in PsiEnemyTargets(PsiTarget.SingleRow)) e.Hp = Math.Max(0, e.Hp - _rng.Next(250, 351));
                _enemyFlashFrames = 20;
                break;
            case 159: // Counter-PSI unit
                target.CantConcentrate = true;
                _enemyFlashFrames = 10;
                break;
            case 160: // Shield killer
                target.PsychicShieldHits = 0;
                _enemyFlashFrames = 10;
                break;
            case 170: // Yogurt dispenser
                target.Hp = Math.Max(0, target.Hp - _rng.Next(5, 16));
                _enemyFlashFrames = 10;
                break;
            case 184: // Defense shower (party Defense up)
                for (int i = 0; i < 4; i++) _defenseBoost[i] = true;
                break;
            case 247: // Neutralizer (clears all shields and stat boosts on both sides)
                foreach (var e in _activeEnemies) { e.PsychicShieldHits = 0; e.DefenseDown = false; e.CantConcentrate = false; }
                for (int i = 0; i < 4; i++)
                {
                    _shield[i] = ShieldNone; _shieldHits[i] = 0;
                    _psychicShield[i] = ShieldNone; _psychicShieldHits[i] = 0;
                    _offenseBoost[i] = false;
                    _defenseBoost[i] = false;
                }
                break;
            case 161: // HP-sucker (single enemy)
            {
                int drain = Math.Max(10, target.Hp / 6);
                target.Hp = Math.Max(0, target.Hp - drain);
                actor.Hp = (ushort)Math.Min(actor.MaxHp, actor.Hp + drain);
                _rollingTargetHp[charIdx] = actor.Hp;
                _enemyFlashFrames = 14;
                break;
            }
            case 176: // Hungry HP-sucker (all enemies)
            {
                int drained = 0;
                foreach (var e in AliveEnemies())
                {
                    int drain = Math.Max(10, e.Hp / 6);
                    e.Hp = Math.Max(0, e.Hp - drain);
                    drained += drain;
                }
                actor.Hp = (ushort)Math.Min(actor.MaxHp, actor.Hp + drained);
                _rollingTargetHp[charIdx] = actor.Hp;
                _enemyFlashFrames = 16;
                break;
            }
            case 162: // Mummy wrap
            case 166: // Handbag strap
            case 169: // Slime generator
            case 283: // Monkey's love
                target.Paralyzed = true;
                _enemyFlashFrames = 10;
                break;
            case 178: // Insecticide spray
            case 179: // Xterminator spray
            case 180: // Rust promoter
            case 181: // Rust promoter DX
            {
                int dmg = item.ActionId is 179 or 181 ? _rng.Next(220, 321) : _rng.Next(120, 181);
                foreach (var e in item.ActionId is 179 or 181 ? AliveEnemies() : new List<ActiveEnemyState> { target })
                    e.Hp = Math.Max(0, e.Hp - dmg);
                _enemyFlashFrames = 16;
                break;
            }
            default:
                target.Hp = Math.Max(0, target.Hp - Math.Max(30, Math.Abs((int)item.Strength) * 15));
                _enemyFlashFrames = 14;
                break;
        }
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
            case Phase.ChoosePsiKind: DrawPsiSubmenu(); break;
            case Phase.ChoosePsi: DrawPsiSubmenu(); break;
            case Phase.ChooseGoods: DrawGoodsSubmenu(); break;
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
            (_commandCursorPhase & 1) == 0, ActivePartyMembers(), _activePartyIndex);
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

    private void DrawAllyTargetSubmenu()
    {
        var members = ActivePartyMembers();
        if (members.Count == 0) return;
        int idx = Math.Clamp(_subCursor, 0, members.Count - 1);
        string label = $"To: {members[idx].Name}";
        _window.DrawBattleScreen(new[] { label }, -1, false, members, idx);
    }

    private void DrawTargetSubmenu()
    {
        var alive = AliveEnemies();
        if (alive.Count == 0) return;
        int idx = Math.Clamp(_subCursor, 0, alive.Count - 1);
        string label = $"To: {alive[idx].DisplayName}";
        _window.DrawBattleScreen(new[] { label }, -1, false, ActivePartyMembers(), _activePartyIndex);
    }

    /// <summary>The lines the battle is showing, for the checks.</summary>
    public IReadOnlyList<string> Message => _message;

    /// <summary>Display names of currently active enemies (with retail A/B/C suffixes for duplicate species).</summary>
    public IReadOnlyList<string> ActiveEnemyDisplayNames()    {
        var names = new List<string>(_activeEnemies.Count);
        foreach (var e in _activeEnemies) names.Add(e.DisplayName);
        return names;
    }

    private void AssignEnemyDisplayNames()
    {
        var counts = new Dictionary<int, int>();
        foreach (var e in _activeEnemies)
            counts[e.Config.Id] = counts.TryGetValue(e.Config.Id, out int c) ? c + 1 : 1;
        var seen = new Dictionary<int, int>();
        foreach (var e in _activeEnemies)
        {
            if (counts[e.Config.Id] > 1)
            {
                int ord = seen.TryGetValue(e.Config.Id, out int s) ? s : 0;
                seen[e.Config.Id] = ord + 1;
                e.DisplayName = $"{e.Config.Name} {(char)('A' + ord)}";
            }
            else
            {
                e.DisplayName = e.Config.Name;
            }
        }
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
    /// The kinds of power a battle can use, in the retail's own order: the cartridge's four kinds are
    /// Offense, Recover, Assist and Other, and a battle uses the first three of them — the fourth is the
    /// field's. The retail's battle menu lists the kinds the character has powers in and no others: a
    /// recording of the retail game shows a character whose powers are only offensive and recoverable
    /// with the window of the kinds holding just those two, and the character who has a power of the
    /// third kind holds three.
    /// </summary>
    public List<int> PsiKinds(CharacterState? ch = null)
    {
        var kinds = new List<int> { 0, 1, 2 };
        if (ch == null) return kinds;
        var withPowers = new List<int>();
        foreach (int kind in kinds)
            if (BattlePowerList(ch, kind).Count > 0) withPowers.Add(kind);
        return withPowers.Count > 0 ? withPowers : kinds;
    }

    /// <summary>
    /// The powers of one kind the character has learned, one entry for each power: the retail's list writes
    /// the name of a power once and a mark for every level of it the character has learned after it, so a
    /// power the character has learned at two levels is one row with two marks and not two rows.
    /// </summary>
    public List<PsiPower> BattlePowerList(CharacterState ch, int kind) =>
        _psi.LearnedPowers(ch, kind, _state.FavoriteThing);

    /// <summary>The kind of power the given ability is.</summary>
    public int PsiKindOf(int abilityRow) => _psi.CategoryOf(abilityRow);

    /// <summary>The kind of power the battle's PSI menu is showing.</summary>
    public int PsiKind => _psiKind;

    /// <summary>
    /// A power that aims at one enemy asks the player which one, the way retail does; the rest go straight
    /// out.
    /// </summary>
    private void ChoosePsiTarget(int psiRow)
    {
        if (psiRow <= 0 || psiRow > PsiTable.AbilityCount) return;
        var psi = _psi.Read(psiRow);
        if (psi.Effect.Target == PsiTarget.SingleEnemy && AliveEnemyCount > 1)
        {
            _phase = Phase.ChooseTarget;
            _subCursor = 0;
            _targetCommand = CommandPsi;
            _targetPsiIndex = psiRow;
            DrawTargetSubmenu();
            return;
        }
        var members = ActivePartyMembers();
        if (psi.Effect.Target == PsiTarget.SingleAlly && members.Count > 1)
        {
            _phase = Phase.ChooseAllyTarget;
            _subCursor = Math.Clamp(_activePartyIndex, 0, members.Count - 1);
            _targetCommand = CommandPsi;
            _targetPsiIndex = psiRow;
            DrawAllyTargetSubmenu();
            return;
        }
        ExecutePlayerCommand(CommandPsi, psiRow);
    }

    /// <summary>Applies a PSI power to the battle and returns the lines the battle shows.</summary>
    private string[] ApplyPsi(CharacterState actor, int charIdx, PsiConfig psi)
    {
        var effect = psi.Effect;
        // The lines the retail says while the power takes hold: the shield's own lines come first, and
        // the line for using the power comes last.
        var lines = new List<string>();
        switch (effect.Kind)
        {
            case PsiEffectKind.Damage:
            {
                int baseAmount = PsiAmount(effect);
                bool isStarstorm = psi.Name.Contains("Starstorm", StringComparison.OrdinalIgnoreCase);
                bool isFire = psi.Name.Contains("Fire", StringComparison.OrdinalIgnoreCase);
                bool isFreeze = psi.Name.Contains("Freeze", StringComparison.OrdinalIgnoreCase);
                foreach (var enemy in PsiEnemyTargets(effect.Target))
                {
                    int amount = baseAmount;
                    if (isFire) amount = ScaleElementalDamage(amount, enemy.Config.FireWeakness);
                    else if (isFreeze) amount = ScaleElementalDamage(amount, enemy.Config.FreezeWeakness);
                    if (enemy.PsychicShieldHits > 0)
                    {
                        enemy.PsychicShieldHits--;
                        if (!isStarstorm) amount = Math.Max(1, amount / 2);
                    }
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
                    // The retail's own line for what a recovery did: "$EF:69BA" "@<name> recovered
                    // <number> HP!" -- and "$EF:69A2" "@<name>'s HP are maxed out!" when there was
                    // nothing to recover.
                    string who = ally.Name;
                    lines.AddRange(gain > 0
                        ? RetailMessage(RecoveredHpMessage, who, workingRegister: (uint)gain, subjectName: who)
                        : RetailMessage(HpMaxedOutMessage, who, subjectName: who));
                }
                break;
            }
            case PsiEffectKind.Cure:
            {
                var cures = _psi.HealCures(psi.Tier);
                foreach (int idx in PsiAllyIndices(effect.Target, charIdx))
                {
                    var ally = _state.Characters[idx];
                    // The retail's own line for a character who is cured is the one that names the condition
                    // it cured, and its dispatcher ($C2:9AEA) reads the condition out of the character's
                    // record. So the port reads the condition before it is cleared and says that line.
                    int cureLine = ItemTable.CureMessageFor(ally, ally.Status);
                    if (cures.Contains(ally.Status)) ally.Status = StatusAilment.None;
                    // The gamma tier revives the unconscious but does not max the hit points out; the omega
                    // tier does both.
                    if (ally.Status == StatusAilment.Unconscious && _psi.HealRevives(psi.Tier))
                    {
                        ally.Status = StatusAilment.None;
                        ally.Hp = _psi.HealMaxesHp(psi.Tier) ? ally.MaxHp : (ushort)Math.Max(1, (int)ally.Hp);
                    }
                    _rollingTargetHp[idx] = ally.Hp;
                    lines.AddRange(RetailMessage(cureLine, ally.Name, subjectName: ally.Name));
                }
                break;
            }
            case PsiEffectKind.Status:
                ApplyStatusPsi(actor, charIdx, psi, lines);
                break;
        }
        // The retail's own line for using a power: it says who tried it and names the power.
        lines.AddRange(RetailMessage(PsiMessageAddress, actor.Name, (uint)psi.Id));
        return lines.ToArray();
    }

    /// <summary>
    /// Applies a power that lays a condition on its target. What each one does is Nintendo's chart of the
    /// powers (guide pages 127 and 128): Shield "Reduces damage by half", Offense Up "Offense increases for
    /// the duration of the battle" and "Everyone's Offense increases to a max. of twice the original amount",
    /// Hypnosis "Puts enemies to sleep", Paralysis "Stops an enemy from moving", Defense Down "Decreases an
    /// enemy's Defense" and PSI Magnet "Absorb some of an enemy's PP".
    /// </summary>
    private void ApplyStatusPsi(CharacterState actor, int charIdx, PsiConfig psi, List<string> lines)
    {
        var effect = psi.Effect;
        switch (_psi.StatusOf(psi))
        {
            case PsiStatus.OffenseUp:
                foreach (int idx in PsiAllyIndices(effect.Target, charIdx))
                {
                    // The retail's own line for a member whose offense is up: "@<name>'s Offense is up!"
                    // ($EF:69EB). The name the retail prints is the member's own, and the word at the end is
                    // the cartridge's own " up" (the third compressed table's word $B8).
                    string who = _state.Characters[idx].Name;
                    lines.AddRange(RetailMessage(OffenseUpMessage, who, subjectName: who,
                        workingWord: StatusWord(0xB8)));
                    _offenseBoost[idx] = true;
                }
                return;
            case PsiStatus.Shield:
                foreach (int idx in PsiAllyIndices(effect.Target, charIdx))
                {
                    bool power = _psi.IsPowerShield(psi);
                    string who = _state.Characters[idx].Name;
                    // The retail's own line for a body going behind a shield, and for a shield that is
                    // already there growing stronger: the cartridge holds both ($EF:6F9B and $EF:6FBE for
                    // the shield of light, $EF:6FD4 and $EF:6FF5 for the power shield).
                    if (_shield[idx] != ShieldNone)
                        lines.AddRange(RetailMessage(power ? PowerShieldStrongerMessage : ShieldOfLightStrongerMessage,
                            who, subjectName: who));
                    else
                        lines.AddRange(RetailMessage(power ? PowerShieldProtectedMessage : ShieldOfLightProtectedMessage,
                            who, subjectName: who));
                    _shield[idx] = power ? PowerShield : ShieldOfLight;
                    _shieldHits[idx] = 3;
                }
                return;
            case PsiStatus.PsychicShield:
                foreach (int idx in PsiAllyIndices(effect.Target, charIdx))
                {
                    bool power = _psi.IsPowerShield(psi);
                    string who = _state.Characters[idx].Name;
                    // The retail's own lines for the psychic shields: $EF:700D and $EF:7033 for the psychic
                    // shield, $EF:7051 and $EF:707B for the psychic power shield.
                    if (_psychicShield[idx] != ShieldNone)
                        lines.AddRange(RetailMessage(power ? PsychicPowerShieldStrongerMessage : PsychicShieldStrongerMessage,
                            who, subjectName: who));
                    else
                        lines.AddRange(RetailMessage(power ? PsychicPowerShieldProtectedMessage : PsychicShieldProtectedMessage,
                            who, subjectName: who));
                    _psychicShield[idx] = power ? PowerShield : ShieldOfLight;
                    _psychicShieldHits[idx] = 3;
                }
                return;
            case PsiStatus.DefenseDown:
                foreach (var enemy in PsiEnemyTargets(effect.Target))
                {
                    if (enemy.DefenseDown) continue;
                    enemy.DefenseDown = true;
                    // The retail's own line for an enemy whose defense is down: "@Defense is down!"
                    // ($EF:6A00). The word at the end is the cartridge's own "down" (the third compressed
                    // table's word $9F).
                    lines.AddRange(RetailMessage(DefenseDownMessage, enemy.Config.Name,
                        subjectName: enemy.Config.Name, workingWord: StatusWord(0x9F)));
                }
                return;
            case PsiStatus.Hypnosis:
                foreach (var enemy in PsiEnemyTargets(effect.Target))
                {
                    if (enemy.Asleep) continue;
                    enemy.Asleep = true;
                    // The retail's own line for an enemy that falls asleep: "@<name> fell asleep!"
                    // ($EF:6C56). The enemy's own turn says "$EF:838A", "@<name> has fallen asleep!".
                    lines.AddRange(RetailMessage(FellAsleepMessage, enemy.Config.Name, subjectName: enemy.Config.Name));
                }
                return;
            case PsiStatus.Paralysis:
                foreach (var enemy in PsiEnemyTargets(effect.Target))
                {
                    if (enemy.Paralyzed) continue;
                    enemy.Paralyzed = true;
                    lines.AddRange(RetailMessage(CannotMoveMessage, enemy.Config.Name, subjectName: enemy.Config.Name));
                }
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
                    _rollingTargetPp[charIdx] = actor.Pp;
                }
                return;
            }
            case PsiStatus.Flash:
                ApplyFlash(actor, psi, lines);
                return;
            case PsiStatus.BrainShock:
            {
                foreach (var enemy in PsiEnemyTargets(effect.Target))
                {
                    enemy.Condition = StatusAilment.Possessed;
                    // The retail's own line for an enemy that feels strange: "@<name> began to feel strange!"
                    // ($EF:6B82).
                    lines.AddRange(RetailMessage(FeelingStrangeMessage, enemy.Config.Name));
                }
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
    private void ApplyFlash(CharacterState actor, PsiConfig psi, List<string> lines)
    {
        StatusAilment[] conditions = psi.Tier switch
        {
            1 => new[] { StatusAilment.Sniffling, StatusAilment.Possessed },
            2 => new[] { StatusAilment.Possessed, StatusAilment.Paralyzed, StatusAilment.Unconscious },
            3 => new[] { StatusAilment.Sniffling, StatusAilment.Paralyzed, StatusAilment.Possessed, StatusAilment.Unconscious },
            _ => new[] { StatusAilment.Unconscious },
        };
        foreach (var enemy in PsiEnemyTargets(psi.Effect.Target))
        {
            if (enemy.Config.FlashWeakness >= 3) continue; // Immune to Flash
            var condition = conditions[_rng.Next(conditions.Length)];
            if (condition == StatusAilment.Unconscious && enemy.Config.BossFlag != 0)
                continue; // Bosses cannot be instant-killed by Flash
            enemy.Condition = condition;
            if (condition == StatusAilment.Paralyzed) enemy.Paralyzed = true;
            if (condition == StatusAilment.Unconscious) enemy.Hp = 0;
            // The retail's own line for the condition the enemy is left in: "@<name> began to feel strange!"
            // ($EF:6B82) and "@<name> suddenly could not move!" ($EF:6BD4).
            int message = condition switch
            {
                StatusAilment.Possessed => FeelingStrangeMessage,
                StatusAilment.Paralyzed => CannotMoveMessage,
                _ => 0,
            };
            if (message != 0) lines.AddRange(RetailMessage(message, enemy.Config.Name));
        }
    }

    /// <summary>The damage or recovery a power deals: a point inside the range Nintendo's chart prints.</summary>
    private int PsiAmount(PsiEffect effect) =>
        effect.MaxAmount <= effect.MinAmount ? effect.MinAmount : _rng.Next(effect.MinAmount, effect.MaxAmount + 1);

    /// <summary>Scales elemental PSI damage by the enemy's ROM weakness byte (0=100%, 1=80%, 2=50%, 3+=10%).</summary>
    private static int ScaleElementalDamage(int amount, byte weakness) => weakness switch
    {
        0 => amount,
        1 => Math.Max(1, (amount * 8) / 10),
        2 => Math.Max(1, amount / 2),
        _ => Math.Max(1, amount / 10),
    };

    /// <summary>The enemies a power of this target reaches.</summary>
    private List<ActiveEnemyState> PsiEnemyTargets(PsiTarget target)
    {
        var alive = AliveEnemies();
        var targets = new List<ActiveEnemyState>();
        switch (target)
        {
            case PsiTarget.AllEnemies:
                targets.AddRange(alive);
                break;
            case PsiTarget.SingleRow:
                if (alive.Count > 0)
                {
                    int rowEnemyId = alive[0].Config.Id;
                    foreach (var enemy in alive)
                        if (enemy.Config.Id == rowEnemyId) targets.Add(enemy);
                }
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
        if (target == PsiTarget.SingleAlly)
        {
            int idx = _chosenAllyIndex >= 0 ? _chosenAllyIndex : actorIndex;
            _chosenAllyIndex = -1;
            return new List<int> { idx };
        }
        var indices = new List<int>();
        foreach (byte id in _state.Party)
            if (id is >= 1 and <= 4 && _state.Characters[id - 1].Hp > 0) indices.Add(id - 1);
        return indices;
    }

    private void DrawPsiSubmenu()
    {
        var actor = _state.Characters[CurrentCharIndex()];
        var kinds = PsiKinds(actor);
        var powers = BattlePowerList(actor, _psiKind);
        int index = Math.Clamp(_psiCursor, 0, Math.Max(0, powers.Count - 1));
        var kindNames = new List<string>(kinds.Count);
        foreach (int kind in kinds) kindNames.Add(_psi.CategoryName(kind));
        // The retail's menu has the cursor on the kinds or on the powers, and the screen is drawn differently
        // for the two: on the powers the box of what the power aims at and what it costs stands over the
        // lower part of the window of the kinds.
        bool onPower = _phase == Phase.ChoosePsi;
        var chosen = powers.Count > 0 ? powers[index] : null;
        _window.DrawBattlePsiMenu(
            kindNames,
            onPower ? -1 : _psiKindCursor,
            powers,
            index,
            (_commandCursorPhase & 1) == 0,
            chosen is null ? "" : _psi.TargetText(chosen.Row),
            _psi.PpCostLabel(),
            chosen is null ? 0 : _psi.Read(chosen.Row).PpCost,
            ActivePartyMembers(),
            _activePartyIndex);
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
