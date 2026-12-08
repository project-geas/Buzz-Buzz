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
    private enum Phase { ChooseCommand, ChooseTarget, ChoosePsi, ChooseGoods, Message, Ended }

    private sealed class ActiveEnemyState
    {
        public EnemyConfig Config { get; init; }
        public int Hp { get; set; }
        public int TurnIndex { get; set; }
        public bool Alive => Hp > 0;
    }

    private static readonly string[] NessCommands = { "Bash", "PSI", "Goods", "Defend", "Auto Fight", "Run" };
    private static readonly string[] PaulaCommands = { "Bash", "PSI", "Goods", "Pray", "Defend", "Run" };
    private static readonly string[] JeffCommands = { "Bash", "Spy", "Goods", "Defend", "Auto Fight", "Run" };
    private static readonly string[] PooCommands = { "Bash", "PSI", "Goods", "Mirror", "Defend", "Run" };

    private static string[] CommandsFor(byte charId) => charId switch
    {
        2 => PaulaCommands,
        3 => JeffCommands,
        4 => PooCommands,
        _ => NessCommands,
    };

    private readonly GameState _state;
    private readonly EnemyTable _enemies;
    private readonly EnemyGroupTable _groups;
    private readonly ItemTable _items;
    private readonly PsiTable _psi;
    private readonly ExpTable _expTable;
    private readonly BattleSprites _battleSprites;
    private readonly BattleBackgrounds _backgrounds;
    private readonly TextWindow _window;
    private readonly Random _rng;

    private readonly List<ActiveEnemyState> _activeEnemies = new();
    private readonly int[] _rollingTargetHp = new int[4];
    private readonly bool[] _defending = new bool[4];
    private int _rollTickCounter;
    private int _activePartyIndex;
    private Phase _phase = Phase.Ended;
    private int _cursor;
    private int _subCursor;
    private bool _autoFight;
    private int _autoTick;
    private int _enemyFlashFrames;
    private int _screenShakeFrames;
    private int _targetBlinkTick;
    private string[] _message = Array.Empty<string>();
    private Phase _nextPhase;

    public bool IsActive => _phase != Phase.Ended;
    public Outcome Result { get; private set; } = Outcome.Ongoing;
    public BattleSprites Sprites => _battleSprites;
    public BattleBackgrounds Backgrounds => _backgrounds;
    public int BattleMusicTrack { get; private set; }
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
            _activeEnemies.Add(new ActiveEnemyState { Config = cfg, Hp = scaledHp });
        }
        if (_activeEnemies.Count == 0)
        {
            var fallback = _enemies.Read(121);
            int scaledHp = Math.Max(1, (int)Math.Round(fallback.Hp * enemyHpMul));
            _activeEnemies.Add(new ActiveEnemyState { Config = fallback, Hp = scaledHp });
        }

        for (int i = 0; i < 4; i++)
        {
            _rollingTargetHp[i] = _state.Characters[i].Hp;
            _defending[i] = false;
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
        var interp = new TextScriptInterpreter(_enemies.Rom, _state) { BattleAttackerName = enemyName };
        interp.Start(address);
        for (int f = 0; f < 40 && interp.IsRunning && !interp.WaitingForButton; f++)
            interp.StepFrame(0);
        string raw = interp.CurrentText.Replace("@", "").Replace("\n", " ").Trim();
        if (_activeEnemies.Count == 1)
            raw = raw.Replace(" and its cohorts", "", StringComparison.OrdinalIgnoreCase);
        return raw.Length >= 4 ? raw : null;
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
                if (actor.Hp <= actor.MaxHp / 2 && actor.Pp >= 5) ExecutePlayerCommand(1, 1); // Lifeup
                else ExecutePlayerCommand(0, 0); // Bash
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
                if ((pressed & EarthBoundGame.ButtonUp) != 0)
                {
                    _cursor = (_cursor + 5) % 6;
                    DrawCommands();
                }
                else if ((pressed & EarthBoundGame.ButtonDown) != 0)
                {
                    _cursor = (_cursor + 1) % 6;
                    DrawCommands();
                }
                else if ((pressed & (EarthBoundGame.ButtonLeft | EarthBoundGame.ButtonRight)) != 0)
                {
                    _cursor = (_cursor + 3) % 6;
                    DrawCommands();
                }
                else if ((pressed & EarthBoundGame.ButtonA) != 0)
                {
                    var actor = _state.Characters[CurrentCharIndex()];
                    if (_cursor == 0 && AliveEnemyCount > 1)
                    {
                        _phase = Phase.ChooseTarget;
                        _subCursor = 0;
                        DrawTargetSubmenu();
                    }
                    else if (_cursor == 1 && actor.Id != 3) // PSI (Jeff has Spy at slot 1!)
                    {
                        _phase = Phase.ChoosePsi;
                        _subCursor = 0;
                        DrawPsiSubmenu();
                    }
                    else if (_cursor == 2)
                    {
                        _phase = Phase.ChooseGoods;
                        _subCursor = 0;
                        DrawGoodsSubmenu();
                    }
                    else
                    {
                        ExecutePlayerCommand(_cursor, 0);
                    }
                }
                break;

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
                    ExecutePlayerCommand(0, _subCursor);
                }
                break;
            }

            case Phase.ChoosePsi:
            {
                const int psiChoices = 3;
                if ((pressed & EarthBoundGame.ButtonB) != 0)
                {
                    _phase = Phase.ChooseCommand;
                    DrawCommands();
                }
                else if ((pressed & EarthBoundGame.ButtonUp) != 0)
                {
                    _subCursor = (_subCursor + psiChoices - 1) % psiChoices;
                    DrawPsiSubmenu();
                }
                else if ((pressed & EarthBoundGame.ButtonDown) != 0)
                {
                    _subCursor = (_subCursor + 1) % psiChoices;
                    DrawPsiSubmenu();
                }
                else if ((pressed & EarthBoundGame.ButtonA) != 0)
                {
                    ExecutePlayerCommand(1, _subCursor);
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
                    ExecutePlayerCommand(2, slots[_subCursor]);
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

        string actionMsg;
        switch (command)
        {
            case 0: // Bash
            {
                var alive = AliveEnemies();
                if (alive.Count == 0) { HandleVictory("Victory!"); return; }
                var target = alive[Math.Clamp(subChoice, 0, alive.Count - 1)];
                int baseDmg = Math.Max(1, actor.EffectiveOffense(_items) * 2 - target.Config.Defense);
                int variance = _rng.Next(-baseDmg / 4, baseDmg / 4 + 1);
                bool smash = _rng.Next(20) == 0;
                int dmg = Math.Max(1, (baseDmg + variance) * (smash ? 2 : 1));
                target.Hp = Math.Max(0, target.Hp - dmg);
                _enemyFlashFrames = 14;
                actionMsg = smash
                    ? $"SMAAAASH!! {dmg} HP to {target.Config.Name}!"
                    : $"{actor.Name} hits {target.Config.Name} for {dmg}!";
                break;
            }
            case 1: // PSI (or Jeff's retail Spy command!)
            {
                if (actor.Id == 3) // Jeff: Spy
                {
                    var target = FirstAliveEnemy();
                    if (target == null) { actionMsg = $"{actor.Name} spied around!"; break; }
                    var cfg = target.Config;
                    actionMsg = $"Offense {cfg.Offense} / Defense {cfg.Defense}!";
                    break;
                }
                var (psiName, ppCost, isHeal, isCure, isAll, power) = HeroPsiOption(actor.Id, subChoice);
                if (actor.Pp < ppCost) { ShowMessage(new[] { "Not enough PP!" }, Phase.ChooseCommand); return; }
                actor.Pp -= (ushort)ppCost;
                if (isHeal)
                {
                    int heal = Math.Min(actor.MaxHp - actor.Hp, power);
                    actor.Hp = (ushort)Math.Min(actor.MaxHp, actor.Hp + heal);
                    _rollingTargetHp[charIdx] = actor.Hp;
                    actionMsg = $"{actor.Name} tried {psiName}! +{heal} HP!";
                }
                else if (isCure)
                {
                    actor.Status = StatusAilment.None;
                    actionMsg = $"{actor.Name} tried {psiName}! Cured!";
                }
                else if (isAll)
                {
                    int psiDmg = power + _rng.Next(-6, 10);
                    foreach (var enemy in _activeEnemies)
                        if (enemy.Alive) enemy.Hp = Math.Max(0, enemy.Hp - psiDmg);
                    _enemyFlashFrames = 14;
                    actionMsg = $"{actor.Name} tried {psiName}! {psiDmg} HP to all!";
                }
                else
                {
                    var target = FirstAliveEnemy();
                    int psiDmg = power + _rng.Next(-5, 9);
                    if (target != null) { target.Hp = Math.Max(0, target.Hp - psiDmg); _enemyFlashFrames = 14; }
                    actionMsg = $"{actor.Name} tried {psiName}! {psiDmg} HP!";
                }
                break;
            }
            case 2: // Goods (invSlot passed in subChoice)
            {
                if (subChoice < 0 || subChoice >= actor.Inventory.Length || actor.Inventory[subChoice] == 0)
                {
                    ShowMessage(new[] { "No item selected!" }, Phase.ChooseCommand);
                    return;
                }
                var item = _items.Read(actor.Inventory[subChoice]);
                if (item.Type == 0x20)
                {
                    actor.Inventory[subChoice] = 0;
                    int heal = Math.Max(10, Math.Abs((int)item.Strength) * 6);
                    actor.Hp = (ushort)Math.Min(actor.MaxHp, actor.Hp + heal);
                    _rollingTargetHp[charIdx] = actor.Hp;
                    actionMsg = $"{actor.Name} ate {item.Name}! +{heal} HP!";
                }
                else if (item.Type == 0x28) // PP-restoring item (e.g. PSI Caramel)
                {
                    actor.Inventory[subChoice] = 0;
                    int ppHeal = Math.Max(20, Math.Abs((int)item.Strength) * 5);
                    actor.Pp = (ushort)Math.Min(actor.MaxPp, actor.Pp + ppHeal);
                    actionMsg = $"{actor.Name} used {item.Name}! +{ppHeal} PP!";
                }
                else if (item.Type == 0x24) // Offensive battle item (e.g. Bottle rocket, Bomb)
                {
                    actor.Inventory[subChoice] = 0;
                    int dmg = Math.Max(30, Math.Abs((int)item.Strength) * 15);
                    var target = FirstAliveEnemy();
                    if (target != null) { target.Hp = Math.Max(0, target.Hp - dmg); _enemyFlashFrames = 14; }
                    actionMsg = $"{actor.Name} used {item.Name}! {dmg} HP!";
                }
                else
                {
                    actionMsg = $"{actor.Name} used {item.Name}, but nothing happened!";
                }
                break;
            }
            case 3: // Defend (Ness/Jeff), Pray (Paula), Mirror (Poo)
                if (actor.Id == 2) // Paula: Pray
                {
                    var target = FirstAliveEnemy();
                    bool isGiygas = target != null && target.Config.Name.Contains("Giygas", StringComparison.OrdinalIgnoreCase);
                    if (isGiygas && target != null)
                    {
                        int prayDmg = 250 + _rng.Next(0, 100);
                        target.Hp = Math.Max(0, target.Hp - prayDmg);
                        _enemyFlashFrames = 14;
                        actionMsg = $"{actor.Name} prayed! {prayDmg} HP to {target.Config.Name}!";
                    }
                    else
                    {
                        foreach (byte pid in _state.Party)
                        {
                            if (pid is >= 1 and <= 4 && _state.Characters[pid - 1].Hp > 0)
                            {
                                var m = _state.Characters[pid - 1];
                                m.Hp = (ushort)Math.Min(m.MaxHp, m.Hp + 20);
                                _rollingTargetHp[pid - 1] = m.Hp;
                            }
                        }
                        actionMsg = $"{actor.Name} prayed! Warm light healed all!";
                    }
                }
                else if (actor.Id == 4) // Poo: Mirror
                {
                    var target = FirstAliveEnemy();
                    actionMsg = target != null ? $"{actor.Name} mirrored {target.Config.Name}!" : $"{actor.Name} used Mirror!";
                }
                else
                {
                    _defending[charIdx] = true;
                    actionMsg = $"{actor.Name} is on guard!";
                }
                break;

            case 4: // Auto Fight (Ness/Jeff) or Defend (Paula/Poo)
                if (actor.Id is 2 or 4)
                {
                    _defending[charIdx] = true;
                    actionMsg = $"{actor.Name} is on guard!";
                    break;
                }
                _autoFight = true;
                _autoTick = 0;
                ExecutePlayerCommand(0, 0);
                return;

            default: // Run (Speed-based escape chance)
            {
                int enemySpeed = FirstAliveEnemy()?.Config.Speed ?? 1;
                if (actor.Speed + _rng.Next(20) >= enemySpeed)
                {
                    Result = Outcome.Escaped;
                    ShowMessage(new[] { $"{_state.Leader.Name} ran away safely!" }, Phase.Ended);
                    return;
                }
                actionMsg = "Couldn't get away!";
                break;
            }
        }

        if (AliveEnemyCount == 0)
        {
            HandleVictory(actionMsg);
            return;
        }

        // Advance to next alive party member, or run enemy turns once all party members have acted.
        int nextMember = NextAlivePartyIndex(_activePartyIndex);
        if (nextMember >= 0)
        {
            _activePartyIndex = nextMember;
            ShowMessage(new[] { actionMsg }, Phase.ChooseCommand);
        }
        else
        {
            _activePartyIndex = FirstAlivePartyIndex();
            string enemyReply = ExecuteEnemyTurns();
            ShowMessage(new[] { actionMsg, enemyReply }, Phase.ChooseCommand);
        }
    }

    private string ExecuteEnemyTurns()
    {
        var aliveParty = new List<int>();
        foreach (byte id in _state.Party)
            if (id is >= 1 and <= 4 && _state.Characters[id - 1].Hp > 0) aliveParty.Add(id - 1);
        if (aliveParty.Count == 0) return "";

        string lastMsg = "";
        foreach (var enemy in _activeEnemies)
        {
            if (!enemy.Alive) continue;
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

            // Retail idle/taunt actions (e.g. 62, 66, 242 = waste turn / guard / bark).
            if (action is 62 or 66 or 242)
            {
                lastMsg = $"{enemy.Config.Name} is sizing up the situation!";
                continue;
            }

            int targetIdx = aliveParty[_rng.Next(aliveParty.Count)];
            var target = _state.Characters[targetIdx];
            int raw = Math.Max(1, enemy.Config.Offense * 2 - target.EffectiveDefense(_items));
            if (_defending[targetIdx]) raw = Math.Max(1, raw / 2);
            int baseDmg = Math.Max(1, raw + _rng.Next(-1, 2));
            var (enemyDmgMul, _) = _state.DifficultyMultipliers();
            int dmg = Math.Max(1, (int)Math.Round(baseDmg * enemyDmgMul));
            _rollingTargetHp[targetIdx] = Math.Max(0, _rollingTargetHp[targetIdx] - dmg);
            _screenShakeFrames = 12;
            lastMsg = $"{enemy.Config.Name} hits {target.Name} for {dmg}!";
        }

        // Poison damage tick at end of round.
        foreach (int idx in aliveParty)
        {
            if (_state.Characters[idx].Status == StatusAilment.Poison)
                _rollingTargetHp[idx] = Math.Max(0, _rollingTargetHp[idx] - 5);
        }
        return lastMsg;
    }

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
        bool leveledUp = false;
        string levelName = "";
        byte newLevel = 1;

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
            if (nextLevelExp > 0 && ch.Experience >= nextLevelExp && ch.Level < 99)
            {
                ch.Level++;
                ch.MaxHp += 6;
                ch.Hp = ch.MaxHp;
                ch.MaxPp += 2;
                ch.Pp = ch.MaxPp;
                ch.Offense += 2;
                ch.Defense += 1;
                ch.Speed += 1;
                leveledUp = true;
                levelName = ch.Name;
                newLevel = ch.Level;
                LearnUnlockedPsi(ch);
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

        string? deathMsg = _activeEnemies.Count > 0
            ? DecodeBattleScriptLine(_activeEnemies[^1].Config.DeathTextAddress, _activeEnemies[^1].Config.Name)
            : null;
        var lines = new List<string> { deathMsg ?? finalBlow, $"YOU WON! +{totalExp} EXP, ${totalMoney}" };
        if (leveledUp) lines.Add($"{levelName} reached Level {newLevel}!");
        if (dropMsg != null) lines.Add(dropMsg);
        ShowMessage(lines.ToArray(), Phase.Ended);
    }

    private void LearnUnlockedPsi(CharacterState ch)
    {
        for (int psiId = 1; psiId <= PsiTable.AbilityCount; psiId++)
        {
            var p = _psi.Read(psiId);
            byte req = ch.Id switch
            {
                1 => p.NessLearnLevel,
                2 => p.PaulaLearnLevel,
                4 => p.PooLearnLevel,
                _ => 0,
            };
            if (req > 0 && req <= ch.Level && !ch.LearnedPsi.Contains(psiId))
                ch.LearnedPsi.Add(psiId);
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
        _window.DrawBattleCommandMenu(actor.Name, CommandsFor(actor.Id), _cursor, ActivePartyMembers(), _activePartyIndex);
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

    private (string Name, int PpCost, bool IsHeal, bool IsCure, bool IsAll, int Power) HeroPsiOption(byte charId, int index) => charId switch
    {
        2 => index switch // Paula
        {
            0 => ("PSI Fire alpha", 6, false, false, true, 36),
            1 => ("PSI Freeze alpha", 4, false, false, false, 45),
            _ => ("PSI Thunder alpha", 3, false, false, false, 40),
        },
        4 => index switch // Poo
        {
            0 => ("PSI Freeze alpha", 4, false, false, false, 45),
            1 => ("PSI Starstorm alpha", 24, false, false, true, 90),
            _ => ("Lifeup alpha", 5, true, false, false, 40),
        },
        _ => index switch // Ness
        {
            0 => ($"PSI {_state.FavoriteThing}", 8, false, false, true, 32),
            1 => ("Lifeup alpha", 5, true, false, false, 30),
            _ => ("Healing alpha", 5, false, true, false, 0),
        },
    };

    private void DrawPsiSubmenu()
    {
        byte charId = _state.Characters[CurrentCharIndex()].Id;
        var lines = new string[3];
        for (int i = 0; i < 3; i++)
        {
            var opt = HeroPsiOption(charId, i);
            lines[i] = $"{opt.Name} ({opt.PpCost}PP)";
        }
        _window.DrawBattleScreen(lines, _subCursor, false, ActivePartyMembers(), _activePartyIndex);
    }

    private void DrawGoodsSubmenu()
    {
        var slots = ActorGoodsSlots();
        if (slots.Count == 0)
        {
            _window.DrawBattleScreen(new[] { "(No goods)" }, -1, true, ActivePartyMembers(), _activePartyIndex);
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
