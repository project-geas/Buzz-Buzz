// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Text;
using Wol.Engine.World;
using Wol.Games.EarthBound.Battle;
using Wol.Games.EarthBound.Installation;
using Wol.Games.EarthBound.State;

namespace Wol.Games.EarthBound.Text;

/// <summary>
/// Callbacks from the text/event control-code interpreter into the overworld or battle host.
/// </summary>
public interface ITextScriptHost
{
    void PlayMusic(int track) { }
    void PlaySoundEffect(int sfx) { }
    void StopMusic() { }
    void RestoreMusic() { }
    void Teleport(int destination, int style) { }
    void TriggerBattle(int enemyGroup) { }
    void OpenShop(int shopId) { }

    /// <summary>
    /// Opens the retail's own list window ($19 $19): the list the player picks from. The list is the
    /// party's members (0) or the items to sell (1). What the player picks is left in the working
    /// register, the way the retail's own scripts read it.
    /// </summary>
    void OpenItemList(byte which) { }

    /// <summary>
    /// The party member the running script named with $19 $10: the member whose items the list window
    /// offers.
    /// </summary>
    void SetListMemberId(byte memberId) { }

    /// <summary>
    /// Opens the retail's own window that picks the party member an item is used on ($1A $09). What the
    /// player picks is left in the working register, the way the retail's own scripts read it.
    /// </summary>
    void OpenPartyList() { }

    /// <summary>
    /// The shopkeeper's line, said when the player buys the Lucky sandwich (item 226): the retail's own
    /// chatter table at $C5:00E1, and the line whose flag the game has set.
    /// </summary>
    string ShopChatterLine() => "";

    /// <summary>
    /// Opens the engine's number-entry window ($18 $0A); the amount the player enters is left in the
    /// working and the argument registers, the way the retail's own number entry leaves it.
    /// </summary>
    void OpenAmountPrompt() { }

    /// <summary>
    /// True while the number-entry window is up. The retail's own number entry takes the amount over
    /// the script's registers only when the player has closed it, so the script waits for the window
    /// rather than carrying on with an amount the player has not typed yet.
    /// </summary>
    bool IsAmountPromptOpen() => false;

    /// <summary>True while a host-owned window (the shop list, the ATM, storage) is open; the script waits for it.</summary>
    bool IsBlockingUiOpen() => false;
    void SpawnEntity(int tptEntry, int movementScript, int style) { }
    void DeleteEntity(int tptEntry, int style) { }
    void SetEntityDirection(int tptEntry, int direction) { }
    void SetPartyDirection(int direction) { }
    void FocusCameraOnEntity(int tptEntry) { }
    void RestoreCamera() { }
    void SpecialEvent(int eventId) { }
    void SaveGame() { }
}

/// <summary>
/// One option in an active dialogue choice menu (populated by control code $19 $02 and shown by $11).
/// </summary>
public readonly record struct ScriptChoice(string Label, int ResultValue);

/// <summary>
/// The interpreter for EarthBound's text and event control-code scripts ($C1:0000+).
/// Runs scripts directly from the installed cartridge by 24-bit SNES address, decoding the three compressed text
/// dictionaries ($C8:CDED, $C8:D1ED, $C8:D5ED), managing event flags ($7E:9C00), working/arg/secondary registers,
/// subroutine calls, switches, pauses, choice menus, and world/audio/party control codes.
/// </summary>
public sealed class TextScriptInterpreter
{
    private readonly CartridgeRom _rom;
    private readonly GameState _state;
    private readonly ITextScriptHost _host;
    private readonly ItemTable _items;
    private readonly EnemyTable _enemies;
    private readonly PsiTable _psi;
    private readonly CompressedText _compressed;
    private readonly Stack<int> _callStack = new();
    private readonly List<string> _lines = new();
    private readonly StringBuilder _currentLine = new();
    private readonly List<ScriptChoice> _choices = new();

    private int _pc;
    private uint _working;
    private uint _argument;
    private uint _secondary;

    /// <summary>
    /// The script to run when the running one ends, the way the retail chains its own scripts: the
    /// Equip command's refusal runs the system script 7 and then the system script 6, and the
    /// cartridge's code runs them one after the other the same way ($C1:A7C1 and then $C1:AA0F).
    /// </summary>
    private int _followUp;

    /// <summary>The character the follow-up script names, when it names one.</summary>
    private string? _followUpActor;

    /// <summary>The subject the follow-up script names, when it names one.</summary>
    private string? _followUpSubject;

    /// <summary>The item the follow-up script names, which the retail's scripts read out of the working register.</summary>
    private uint _followUpWorking;

    private int _pauseFrames;
    private int _pricedItem;

    /// <summary>
    /// The registers the retail's own "$1B $05" puts aside and its "$1B $06" puts back: the working
    /// register, the argument register and the condition.
    /// </summary>
    private uint _savedWorking;
    private uint _savedArgument;
    private uint _savedSecondary;

    /// <summary>
    /// The Lucky sandwich (item 226), the one the shopkeeper has a line for: the retail's own shop script
    /// tests the item it has just handed over and, when it is that one, runs its chatter.
    /// </summary>
    private const int LuckySandwichItemId = 226;

    /// <summary>
    /// The smallest threshold the cartridge's own $1D $14 money check uses as a *cap* on what the player
    /// may carry rather than as a price: the ATM's own limits are $99,999 ($C6:2E79) and $100,000
    /// ($C6:2EAA), and every price the check is used with is under $7,500.
    /// </summary>
    private const uint CarryCap = 7500;

    /// <summary>The shopkeeper's line, said when the player buys the Lucky sandwich.</summary>
    private string _chatter = "";

    /// <summary>
    /// The shopkeeper's line, said when the player buys the Lucky sandwich, and cleared once it has been
    /// shown. The retail's own shop script says it after the purchase.
    /// </summary>
    public string TakeChatter()
    {
        string line = _chatter;
        _chatter = "";
        return line;
    }
    private int _pricedPrice;

    /// <summary>
    /// The amount the cartridge's money opcodes last moved: the retail keeps it at $97BB as a 32-bit
    /// "current amount", and its $1C $0A prints it — so the ATM's own credit line ("Your account will
    /// be credited $100.") prints the amount the deposit moved, not the register.
    /// </summary>
    private uint _currentAmount;
    private bool _waitingForButton;
    private bool _waitingForChoice;
    private bool _waitingForAmount;
    private int _choiceCursor;

    /// <summary>
    /// The retail's own menu cursor ($98A4): it is zero until a menu opens, it is one-based while a menu
    /// is open, and it keeps the place of the last menu that was open after the menu closes. The shop's
    /// own flow asks it after the Buy/Sell choice has been answered ($C5:E458, "$1D $19 $02"), and the
    /// answer is what tells the shop whether the player was on "Buy" or on "Sell", so the cursor has to
    /// survive the menu being answered.
    /// </summary>
    private int _menuCursor;

    private bool _clearAfterWait;
    private bool _slowFrameToggle;
    public bool ShowPromptArrow { get; private set; }
    public bool ShowCashWindow { get; private set; }
    private bool _windowOpen;
    private bool _running;
    private int _messageCount;

    /// <summary>
    /// The engine's own dialogue marks, taken from the cartridge's control codes as they are read: the
    /// controls the retail's scripts use, in the engine's vocabulary. The engine owns what each mark means
    /// — the pause, the text rate, the wait for a button, the page break — so the interpreter only has to
    /// say which mark the cartridge's script used and where in the text it falls.
    /// </summary>
    private readonly List<DialogueToken> _controls = new();

    /// <summary>The number of characters the window holds, which is where the next mark falls.</summary>
    private int _printedChars;

    public bool IsRunning => _running;
    public bool WindowOpen => _windowOpen;
    public bool WaitingForButton => _waitingForButton;
    public bool WaitingForChoice => _waitingForChoice;
    public int ChoiceCursor => _choiceCursor;

    /// <summary>
    /// The retail's own menu cursor ($98A4): one-based while a menu is open, and it keeps the place of
    /// the last menu that was open after the menu closes.
    /// </summary>
    public int MenuCursor => _menuCursor;
    public IReadOnlyList<ScriptChoice> Choices => _choices;
    public uint WorkingRegister { get => _working; set => _working = value; }

    /// <summary>
    /// The word the retail's own <c>$1C $0F</c> prints instead of the working register's number, when the
    /// line being shown wants a word and not a count: the cartridge's own "down" and " up".
    /// </summary>
    public string? WorkingWord { get; set; }
    public uint ArgumentRegister { get => _argument; set => _argument = value; }
    public uint SecondaryRegister { get => _secondary; set => _secondary = value; }

    /// <summary>
    /// The engine's dialogue marks for the text the script has shown, ready for the engine's own layout.
    /// The marks are the cartridge's control codes translated into the engine's vocabulary: a wait for a
    /// button is a <see cref="DialogueTokenKind.ConfirmPause"/>, the text rate is a
    /// <see cref="DialogueTokenKind.Rate"/>, a pause is a <see cref="DialogueTokenKind.Pause"/> and a
    /// paragraph break is a <see cref="DialogueTokenKind.Page"/>.
    /// </summary>
    public DialogueToken[] DialogueControls => _controls.ToArray();

    /// <summary>
    /// Leaves the value a host-owned window put in the script's registers: the working register holds the value and
    /// the condition says whether there was one, the way the retail's code compares what the window handed back.
    ///
    /// The retail's own number entry leaves the amount in <em>both</em> the working and the argument
    /// registers — its handler ends with <c>LDA #$A778 : STA $0E</c> and <c>LDA #$00C1 : STA $10</c>
    /// (<c>$C1:AA84</c>) — so the ATM's own scripts, which copy the argument register into the working
    /// one with <c>$0D $00</c>, read the amount the player typed.
    /// </summary>
    public void SetWindowResult(uint value)
    {
        _working = value;
        _argument = value;
        _secondary = value != 0 ? 1u : 0u;
    }

    /// <summary>
    /// Leaves the item the retail's shop list handed back in the script's registers: the argument register holds
    /// the item id and the condition says whether an item was picked. The shop script copies the argument register
    /// into the working register before it prices the item ($C5:E3BC), so the id has to arrive there.
    /// </summary>
    public void SetShopResult(uint itemId)
    {
        _argument = itemId;
        _secondary = itemId != 0 ? 1u : 0u;
    }
    /// <summary>
    /// The name of the character that is acting: the cartridge's $1C $0D prints it. It is the enemy in a battle
    /// and the character using an item in the field.
    /// </summary>
    public string? ActorName { get; set; }

    /// <summary>
    /// The retail's own three-way gender code for the enemy that is acting, read out of byte 26 of the
    /// enemy's row. The retail's $1C $14 02 asks for it — the operand one asks for the acting character
    /// instead — and the battle's own lines print the enemy's possessive with it.
    /// </summary>
    public uint ActorGender { get; set; } = 1;

    /// <summary>The name of the party member a script is about: the cartridge's $1C $0E prints it.</summary>
    public string? SubjectName { get; set; }

    /// <summary>
    /// True while the script is one of the cartridge's battle messages. Those scripts hold one message
    /// after another, and $02 ends a message instead of the script.
    /// </summary>
    public bool IsBattleMessage { get; set; }

    /// <summary>
    /// Which of a battle message script's messages to show. The battle action table says which of an
    /// action's messages the action shows; the ones before it are run and thrown away.
    /// </summary>
    public int MessageIndex { get; set; }

    /// <summary>All visible lines currently in the active dialogue window.</summary>
    public string[] VisibleLines()
    {
        int count = _lines.Count + (_currentLine.Length > 0 ? 1 : 0);
        var result = new string[count];
        for (int i = 0; i < _lines.Count; i++) result[i] = _lines[i];
        if (_currentLine.Length > 0) result[_lines.Count] = _currentLine.ToString();
        return result;
    }

    /// <summary>All text printed so far in the current window, joined by newlines.</summary>
    public string CurrentText => string.Join("\n", VisibleLines());



    /// <summary>
    /// The text the script has shown, in the engine's own dialogue form: the words and the engine's marks,
    /// so the engine can lay the text out and run the pause, the rate and the wait for a button itself.
    /// </summary>
    public DialogueText CurrentDialogue() => new(CurrentText, _controls.ToArray());

    /// <summary>True when the message that ran named an item.</summary>
    public bool NamedItem { get; private set; }

    /// <summary>
    /// What the cartridge's battle message showed: the lines of text, and whether it named an item. The
    /// retail's enemies that use an item — steal it, throw it, drink it — say the item's name in their
    /// message, and the port's enemies do not take an item, so such a message is not one the port can show.
    /// </summary>
    public readonly record struct BattleMessageText(string[] Lines, bool NamedItem);

    /// <summary>
    /// Runs one of the cartridge's field lines and returns what it showed. The field lines are the
    /// cartridge's own scripts — the one for a character who recovered hit points ($EF:69BA), the one for
    /// a character who is well again ($EF:6E81), the one for a power with too few points ($C8:FAAA) — and
    /// they print the name of the character the line is about from the subject register.
    ///
    /// A field line is one message, not a series of them, so the script runs until it ends.
    /// </summary>
    public static string FieldLine(CartridgeRom rom, GameState state, int address, string subjectName,
        uint workingRegister = 0, uint argumentRegister = 0)
    {
        if (address < 0xC00000) return "";
        var interp = new TextScriptInterpreter(rom, state)
        {
            ActorName = subjectName,
            SubjectName = subjectName,
        };
        interp.Start(address);
        // The registers are the script's own: starting a script clears them, so they are set afterwards.
        interp.WorkingRegister = workingRegister;
        interp.ArgumentRegister = argumentRegister;
        // A field line clears its window when it ends, so what it showed is kept as the script runs.
        // The window is taken a piece at a time: each step of the script adds to the line being
        // written, so the text is kept as it stands when the script ends.
        // The field lines are the cartridge's own scripts, and they show one message at a time: the
        // script waits for a button and clears its window before the next one. The last message the
        // script showed is the one the player reads, so it is kept as the script runs.
        var shown = new List<string>();
        for (int frame = 0; frame < 240 && interp.IsRunning; frame++)
        {
            if (interp.WaitingForButton) interp.StepFrame(EarthBoundGame.ButtonA);
            else interp.StepFrame(0);
            var lines = interp.VisibleLines();
            if (lines.Length == 0) continue;
            // The line being written is the last one; the ones before it are finished.
            var kept = new List<string>();
            for (int i = 0; i < lines.Length - 1; i++)
            {
                string text = lines[i].Trim();
                if (text.Length > 0) kept.Add(text);
            }
            string writing = lines[^1].Trim();
            if (writing.Length > 0) kept.Add(writing);
            shown = kept;
        }
        // The script cleared its window as it ended, so the message it showed last is the one it kept.
        if (shown.Count > 0) return string.Join("\n", shown);
        return interp.LastClearedText;
    }

    /// <summary>
    /// Runs one of the cartridge's battle messages and returns what it showed. Those scripts print the
    /// name of whoever is acting and the pronoun the cartridge keeps for it, and they can stop for a
    /// button in the middle, so the text is taken piece by piece.
    /// </summary>
    public static BattleMessageText RunBattleMessage(CartridgeRom rom, GameState state, int address, string actorName,
        uint workingRegister, int messageIndex, string? subjectName = null, uint argumentRegister = 0,
        uint actorGender = 1, uint condition = 0, string? workingWord = null)
    {
        if (address < 0xC00000) return new BattleMessageText(Array.Empty<string>(), false);
        var interp = new TextScriptInterpreter(rom, state)
        {
            ActorName = actorName,
            SubjectName = subjectName,
            IsBattleMessage = true,
            MessageIndex = messageIndex,
            ActorGender = actorGender,
        };
        interp.Start(address);
        // The registers are the script's own: starting a script clears them, so they are set afterwards.
        interp.WorkingRegister = workingRegister;
        interp.ArgumentRegister = argumentRegister;
        // The condition is the script's own too, and the retail's line for a condition that holds or does
        // not reads it ($1C $0F prints the condition's word).
        interp.SecondaryRegister = condition;
        interp.WorkingWord = workingWord;
        var lines = new List<string>();
        for (int frame = 0; frame < 240 && interp.IsRunning; frame++)
        {
            if (interp.WaitingForButton)
            {
                // The retail's messages can stop for a button in the middle: keep what was shown and go on.
                lines.AddRange(interp.VisibleLines());
                interp.StepFrame(EarthBoundGame.ButtonA);
                continue;
            }
            interp.StepFrame(0);
        }
        lines.AddRange(interp.VisibleLines());
        var kept = new List<string>();
        foreach (string line in lines)
        {
            string text = line.Trim();
            if (text.Length > 0) kept.Add(text);
        }
        return new BattleMessageText(kept.ToArray(), interp.NamedItem);
    }

    /// <summary>Drops the text in the dialogue window, as a host-owned window taking over the screen does.</summary>
    public void ClearText() => ClearWindow();

    /// <summary>
    /// The text the window held the last time it was cleared. A field line shows one message at a
    /// time and clears its window before the next one, so the player reads the last one; the port
    /// keeps it so that the caller can show it.
    /// </summary>
    public string LastClearedText { get; private set; } = "";

    public TextScriptInterpreter(CartridgeRom rom, GameState state, ITextScriptHost? host = null)
    {
        _rom = rom;
        _state = state;
        _host = host ?? new NullHost();
        _items = new ItemTable(rom);
        _enemies = new EnemyTable(rom);
        _psi = new PsiTable(rom);
        _compressed = new CompressedText(rom);
    }

    /// <summary>The cartridge's compressed text tables, the words the scripts splice into their text.</summary>
    public CompressedText Compressed => _compressed;

    private sealed class NullHost : ITextScriptHost { }

    /// <summary>Starts running the text/event script at 24-bit SNES <paramref name="address"/>.</summary>
    public void Start(int address) => Start(address, 0);

    /// <summary>
    /// Starts running the text/event script at 24-bit SNES <paramref name="address"/>, and runs
    /// <paramref name="thenAddress"/> after it ends.
    ///
    /// The retail chains its own scripts: the Equip command's refusal runs the system script 7
    /// ("$C7:7E86", "@&lt;name&gt; tried to equip the &lt;item&gt;. But &lt;item&gt; wasn't meant for
    /// &lt;name&gt;.") and then the system script 6 ("$C7:7E34", "@&lt;name&gt; could not equip the
    /// &lt;item&gt;..."), and the cartridge's own code runs them one after the other the same way
    /// ($C1:A7C1 and then $C1:AA0F).
    /// </summary>
    public void Start(int address, int thenAddress)
    {
        _callStack.Clear();
        _lines.Clear();
        _currentLine.Clear();
        _choices.Clear();
        _controls.Clear();
        _printedChars = 0;
        _pc = NormalizeAddress(address);
        _working = 0;
        _argument = 0;
        _secondary = 0;
        _pauseFrames = 0;
        _waitingForButton = false;
        _waitingForChoice = false;
        _choiceCursor = 0;
        _clearAfterWait = false;
        _windowOpen = true;
        _messageCount = 0;
        NamedItem = false;
        _running = _pc != 0;
        _followUp = thenAddress;
        _followUpActor = null;
        _followUpSubject = null;
        _followUpWorking = 0;
    }

    /// <summary>
    /// Sets the character the follow-up script names, when the follow-up script is one that names a
    /// character, and the item it names. The retail's own scripts name the character with "$1C $0D"
    /// and the item with "$1C $05 $00", which reads the item's id out of the working register.
    /// </summary>
    public void SetFollowUpNames(string actor, string subject, uint working)
    {
        _followUpActor = actor;
        _followUpSubject = subject;
        _followUpWorking = working;
    }

    /// <summary>
    /// Ends the running script, and runs the follow-up when there is one: the retail chains its own
    /// scripts, and the Equip command's refusal runs the system script 7 ("$C7:7E86") and then the
    /// system script 6 ("$C7:7E34") one after the other.
    /// </summary>
    private void EndScript()
    {
        if (_followUp != 0)
        {
            int next = _followUp;
            string? actor = _followUpActor;
            string? subject = _followUpSubject;
            uint working = _followUpWorking;
            _followUp = 0;
            _followUpActor = null;
            _followUpSubject = null;
            _followUpWorking = 0;
            Start(next);
            if (actor != null) ActorName = actor;
            if (subject != null) SubjectName = subject;
            // The retail's own scripts name the item out of the working register, and the item is the
            // same one the first script named.
            ArgumentRegister = working;
            WorkingRegister = working;
            return;
        }
        _running = false;
    }

    /// <summary>
    /// Advances the running script by one 60 Hz frame, given the buttons newly pressed this frame.
    /// Returns true while the script is still active, false once it has ended.
    /// </summary>
    public bool StepFrame(ushort newlyPressed)
    {
        if (!_running) return false;

        if (_pauseFrames > 0)
        {
            _pauseFrames--;
            return true;
        }

        if (_waitingForAmount)
        {
            // The number entry is a host-owned window: the script waits for it while it is up, and
            // the amount is left in the registers when the player closes it.
            if (_host.IsAmountPromptOpen()) return true;
            _waitingForAmount = false;
        }

        if (_waitingForChoice)
        {
            if (_choices.Count == 0)
            {
                _waitingForChoice = false;
            }
            else
            {
                if ((newlyPressed & (EarthBoundGame.ButtonUp | EarthBoundGame.ButtonLeft)) != 0)
                    _choiceCursor = (_choiceCursor + _choices.Count - 1) % _choices.Count;
                else if ((newlyPressed & (EarthBoundGame.ButtonDown | EarthBoundGame.ButtonRight)) != 0)
                    _choiceCursor = (_choiceCursor + 1) % _choices.Count;
                else if ((newlyPressed & (EarthBoundGame.ButtonA | EarthBoundGame.ButtonL)) != 0)
                {
                    _working = (uint)_choices[_choiceCursor].ResultValue;
                    // The retail's cursor keeps the place of the last menu that was open, so the shop's
                    // own flow can still ask where the player was when it asks after the choice.
                    _menuCursor = _choiceCursor + 1;
                    _choices.Clear();
                    _waitingForChoice = false;
                }
                else if ((newlyPressed & EarthBoundGame.ButtonB) != 0)
                {
                    _working = 0;
                    _menuCursor = _choiceCursor + 1;
                    _choices.Clear();
                    _waitingForChoice = false;
                }
                else return true;
                // The retail's cursor is one-based while the menu is open ($C0:3318 writes it when the
                // player moves it).
                _menuCursor = _choiceCursor + 1;
            }
        }

        if (_waitingForButton)
        {
            if ((newlyPressed & (EarthBoundGame.ButtonA | EarthBoundGame.ButtonB | EarthBoundGame.ButtonL)) == 0)
                return true;
            _waitingForButton = false;
            if (_clearAfterWait) ClearWindow();
            _clearAfterWait = false;
        }

        // Text speed: 0=Fast (4 chars/frame), 1=Medium (1 char/frame), 2=Slow (1 char every 2 frames).
        if (_state.TextSpeed >= 2)
        {
            _slowFrameToggle = !_slowFrameToggle;
            if (_slowFrameToggle) return true;
        }
        // The retail's A button fast-forwards the text: the cartridge's own printer reads the joypad
        // while it writes a line and, when A is pressed, writes the rest of the line at once
        // ($C1:349D reads the pad and $C1:33B0 writes the whole line). The port does the same, so a
        // press that lands while a line is still being written is not swallowed: the text that is
        // left is written out at once, and the script runs on to the next place where it waits.
        bool fastForward = (newlyPressed & (EarthBoundGame.ButtonA | EarthBoundGame.ButtonL)) != 0;
        int charsBudget = _state.TextSpeed switch { 0 => 4, 1 => 1, _ => 1 };
        int charsPrinted = 0;
        int opsBudget = fastForward ? 4096 : 256;

        while (_running && !_waitingForButton && !_waitingForChoice && _pauseFrames == 0 && !_host.IsBlockingUiOpen() && opsBudget-- > 0)
        {
            byte b = ReadByte();
            if (b >= 0x50)
            {
                PrintChar((char)(b - 0x30));
                if (!fastForward && ++charsPrinted >= charsBudget) break;
                continue;
            }
            if (b >= 0x20)
            {
                // Non-standard printable or symbol byte.
                continue;
            }
            Console.Error.WriteLine($"OP ${b:X2} at ${_pc-1:X6}");
            ExecuteControlCode(b, ref charsPrinted);
            if (!fastForward && charsPrinted >= charsBudget) break;
        }

        return _running;
    }

    /// <summary>Reads a null/02-terminated plain EarthBound string at 24-bit <paramref name="address"/> (expanding $15-$17).</summary>
    public string DecodeInlineString(int address, int maxLength = 64)
    {
        int at = NormalizeAddress(address);
        if (at == 0) return "";
        var sb = new StringBuilder();
        var span = _rom.From(at);
        for (int i = 0; i < span.Length && sb.Length < maxLength; i++)
        {
            byte b = span[i];
            if (b == 0x00 || b == 0x02) break;
            if (b >= 0x50) sb.Append((char)(b - 0x30));
            else if (b is 0x15 or 0x16 or 0x17 && i + 1 < span.Length)
                sb.Append(_compressed.Decode(b - 0x15, span[++i]));
        }
        return sb.ToString();
    }

    private void ExecuteControlCode(byte code, ref int charsPrinted)
    {
        switch (code)
        {
            case 0x00: // Line break
            case 0x01: // New paragraph line
                NewLine();
                break;

            case 0x02: // End of block / return from subroutine
                if (IsBattleMessage && _callStack.Count == 0)
                {
                    // A battle message script holds one message after another: $02 ends the message.
                    if (_messageCount >= MessageIndex) _running = false;
                    else { _messageCount++; ClearWindow(); }
                    break;
                }
                if (_callStack.Count > 0) _pc = _callStack.Pop();
                else EndScript();
                break;

            case 0x03: // Wait for button, then clear window
                if (IsBattleMessage && _messageCount < MessageIndex)
                {
                    // The message this action shows is not this one: throw it away and run on.
                    ClearWindow();
                    break;
                }
                _waitingForButton = true;
                _clearAfterWait = true;
                break;

            case 0x04: // Set event flag
                _state.SetFlag(ReadWord(), true);
                break;

            case 0x05: // Clear event flag
                _state.SetFlag(ReadWord(), false);
                break;

            case 0x06: // Call the script if the event flag is set
            {
                // The retail's $06 is a *call*, not a jump ($C1:7987 reads the operand, puts it in the
                // working and argument registers, and then runs the call machinery), and the operand's
                // first word is the event flag the call is made under. The shop's own script is a
                // sequence of calls this way: its greeting runs and the Buy/Sell choice comes after it.
                ushort flag = ReadWord();
                int target = ReadAddress();
                if (_state.GetFlag(flag))
                {
                    _callStack.Push(_pc);
                    _pc = target;
                }
                break;
            }

            case 0x07: // Load event flag into working register
                _working = _state.GetFlag(ReadWord()) ? 1u : 0u;
                _secondary = _working;
                break;

            case 0x08: // Call subroutine
            {
                int target = ReadAddress();
                if (target != 0)
                {
                    _callStack.Push(_pc);
                    _pc = target;
                }
                break;
            }

            case 0x09: // Switch on working register (1-based)
            {
                int count = ReadByte();
                int tableStart = _pc;
                int afterTable = tableStart + count * 4;
                if (_working >= 1 && _working <= count)
                {
                    int target = ReadAddressAt(tableStart + (int)(_working - 1) * 4);
                    _pc = target != 0 ? target : afterTable;
                }
                else
                {
                    _pc = afterTable;
                }
                break;
            }

            case 0x0A: // Unconditional jump
                Jump(ReadAddress());
                break;

            case 0x0B: // Test working == byte: the condition says whether they match; the working register keeps its value.
                _secondary = _working == ReadByte() ? 1u : 0u;
                break;

            case 0x0C: // Test working != byte
                _secondary = _working != ReadByte() ? 1u : 0u;
                break;

            case 0x0D: // Copy working/arg
            {
                byte sub = ReadByte();
                if (sub == 0x00) _argument = _working;
                else _working = _argument;
                break;
            }

            case 0x0E: // Store byte into secondary
                _secondary = ReadByte();
                break;

            case 0x0F: // Increment secondary
                _secondary++;
                break;

            case 0x10: // Pause N frames
            {
                // The engine's own pause mark: the engine owns what a pause means and how long it lasts.
                int frames = ReadByte();
                _pauseFrames = frames;
                AddControl(new DialogueToken(DialogueTokenKind.Pause, _printedChars, frames));
                break;
            }

            case 0x11: // Open choice menu
                if (_choices.Count > 0)
                {
                    _waitingForChoice = true;
                    _choiceCursor = 0;
                    // The retail's cursor is zero until a menu opens ($C0:2D78).
                    _menuCursor = 0;
                }
                break;
            case 0x12: // Clear line
                _currentLine.Clear();
                break;

            case 0x13: // Wait for button (keep window, no blinking arrow)
                _waitingForButton = true;
                _clearAfterWait = false;
                ShowPromptArrow = false;
                AddControl(new DialogueToken(DialogueTokenKind.ConfirmPause, _printedChars));
                break;

            case 0x14: // Wait for button (keep window, blinking arrow)
                _waitingForButton = true;
                _clearAfterWait = false;
                ShowPromptArrow = true;
                AddControl(new DialogueToken(DialogueTokenKind.ConfirmPause, _printedChars));
                break;

            case 0x15: // Compressed text table 0
            case 0x16: // Compressed text table 1
            case 0x17: // Compressed text table 2
            {
                string text = _compressed.Decode(code - 0x15, ReadByte());
                PrintString(text);
                charsPrinted += text.Length;
                break;
            }

            case 0x18:
                Execute18();
                break;

            case 0x19:
                Execute19();
                break;

            case 0x1A:
                Execute1A();
                break;

            case 0x1B:
                Execute1B();
                break;

            case 0x1C:
                Execute1C(ref charsPrinted);
                break;

            case 0x1D:
                Execute1D();
                break;

            case 0x1E:
                Execute1E();
                break;

            case 0x1F:
                Execute1F();
                break;
        }
    }

    private void Execute18()
    {
        byte sub = ReadByte();
        switch (sub)
        {
            case 0x00: // The retail's own close-the-window opcode ($C1:0084).
                _windowOpen = false; ShowCashWindow = false; break;
            case 0x01: // The retail's own open-a-window opcode ($C1:43C2, which runs the script's own
                        // sub-script at $C1:04EE).
                ReadByte(); _windowOpen = true; break;
            case 0x02: break;
            case 0x03: // The retail's own window routine ($C1:43CC, which runs $C1:007E).
                ReadByte(); _windowOpen = true; break;
            case 0x04: // The retail's own window routine ($C1:7976, which runs $C1:008E).
                _windowOpen = false; ShowCashWindow = false; ClearWindow(); break;
            case 0x05: // The retail's own count adjustment ($C1:4509): it reads a bit and adds or takes one
                        // from a counter, the way the shop's stock and the party list do. It is not the
                        // number-entry window: that one is $18 $0A.
                ReadByte();
                break;
            case 0x06: ClearWindow(); break;
            case 0x07:
            {
                uint value = ReadDword();
                byte reg = ReadByte();
                uint target = reg == 0 ? _working : reg == 1 ? _argument : _secondary;
                _secondary = target == value ? 1u : 0u;
                break;
            }
            case 0x08: ReadByte(); break;
            case 0x09: ReadByte(); break;
            case 0x0A: // The engine's number-entry window: the player enters the amount, which is left in the
                        // working register for the script to read back with $1C $0A. The retail's own
                        // handler is $C1:AA18 — it opens the number entry with five digits, the way the
                        // ATM's script ($C6:2DC3) and the shop's sell script ($C5:8BCA) ask for an amount.
                _host.OpenAmountPrompt();
                _waitingForAmount = true;
                break;
            case 0x0D: ReadByte(); ReadByte(); break;
        }
    }

    private void Execute19()
    {
        byte sub = ReadByte();
        switch (sub)
        {
            case 0x02: // Add choice option; the label is inline script text ended by $02.
            {
                string label = ReadInlineString();
                _choices.Add(new ScriptChoice(label, _choices.Count + 1));
                break;
            }
            case 0x04: _choices.Clear(); break;
            case 0x05: // Inflict status (ch, group, status)
            {
                byte ch = ReadByte();
                byte group = ReadByte();
                byte statusVal = ReadByte();
                var target = ResolveCharacter(ch);
                target.SetRetailStatusGroup(group, statusVal);
                break;
            }
            case 0x10: // Get party member ID at index (1-based)
            {
                // The cartridge's handler ($C1:4723) reads a byte and asks the engine about the menu
                // that is open: the byte is the number of the option it wants, and the engine's option
                // table is at $988B ($C1:90E6 reads $988B[n-1]). The options are the ones the script
                // added with `$19 $02`, and each one holds the value the script gives it — the shared
                // script for a gift ($C7:DD03) adds one option per member of the party, and the number
                // of the option is the member's own id.
                //
                // The port reads the member out of the party list itself, which is the same value for
                // the gift's menu and for the shop's sell loop: the shop's sell flow ($C5:E431) walks
                // the party's members and names the one whose items the list offers.
                byte slot = ReadByte();
                int idx = slot == 0 ? (int)_working - 1 : slot - 1;
                _working = idx >= 0 && idx < _state.Party.Count ? _state.Party[idx] : 0u;
                // The retail's own scripts name the member here, before they open the list window, and
                // the window offers that member's items.
                _host.SetListMemberId((byte)_working);
                break;
            }
            case 0x11: ReadByte(); break;
            case 0x14: _working = (uint)_state.Party.Count; break;
            case 0x16: // Check status (ch, group)
            {
                byte ch = ReadByte();
                byte group = ReadByte();
                var target = ResolveCharacter(ch);
                _working = target.GetRetailStatusGroup(group);
                _secondary = _working != 0 ? 1u : 0u;
                break;
            }
            case 0x18: // Check if character is in party
            {
                byte id = ReadByte();
                _working = _state.Party.Contains(id) ? 1u : 0u;
                _secondary = _working;
                break;
            }
            case 0x19: // The retail's own list window: the list the player picks from.
            {
                // The opcode takes two operand bytes, and the second one names the list: the shared script
                // for a gift ($C7:DD15) opens the list of the party's members with "$19 $19 $00 $00" and
                // the shop's sell list ($C5:E441, and $C5:585A7) opens the list of the items to sell
                // with "$19 $19 $00 $01". The first byte is zero in every place the cartridge uses it.
                //
                // The port read the list out of the working register instead, which happened to be right
                // at the shop's one place — the script left the register holding one — and wrong
                // everywhere else, because the cartridge never asks the register which list to show.
                //
                // What the player picks is left in the working register, the way the retail's own scripts
                // read it.
                ReadByte();
                byte which = ReadByte();
                _host.OpenItemList(which);
                break;
            }
            case 0x1A: ReadByte(); break;
            case 0x1B: ReadByte(); break;
            case 0x1C: ReadByte(); ReadByte(); break;
            case 0x1D: ReadByte(); ReadByte(); break;
            case 0x1E: break;
            // The retail's own "the item's kind" ($19 $21, the handler at $C1:80DC): it reads the item's
            // id (the handler $C1:03DC reads it out of the script's own record) and asks the engine for
            // that item's kind, which is the item's word in the table at $D7:B200 with its low three bits
            // kept ($C0:0AA1 ends LDA $D7B200,X : AND #$0007). The handler then compares the kind with 2
            // and leaves 1 in the *working* register when it matches and 0 when it does not — it writes
            // the working register ($C1:80DC ends JSR $045D, and $C1:045D writes the record's +$17), not
            // the condition. The battle item-use dispatcher ($C9:7B6B) then tests that register with
            // $0B $02, and a register that can only be 0 or 1 never matches 2, so the drink line at
            // $C9:7C30 is unreachable.
            case 0x21:
            {
                ReadByte();
                _working = _items.KindFor((int)_working) == ItemTable.KindEaten ? 1u : 0u;
                break;
            }
            // The retail's own "the item's price" ($19 $25, the handler at $C1:4EF8): it reads the item's
            // id and then the item row's price — byte 26 of the row at $D5:5000, the row being 39 bytes
            // long ($C1:4F0F sets Y to $27 and multiplies the id by it) — and leaves the price in the
            // *working* register ($C1:4F1F ends STA $06 / JSR $045D). The battle item-use dispatcher reads
            // it and then branches on the script's *condition*, which that read does not touch.
            case 0x25:
            {
                ReadByte();
                _working = (uint)_items.PriceForScript(_working);
                break;
            }
            case 0x22: ReadByte(); ReadByte(); ReadWord(); break;
            case 0x23: ReadWord(); ReadByte(); ReadByte(); ReadWord(); break;
            case 0x24: ReadWord(); ReadByte(); ReadByte(); ReadWord(); break;
            case 0x26: ReadByte(); break;
            case 0x27: ReadByte(); break;
            case 0x28: ReadByte(); break;
        }
    }


    private void Execute1A()
    {
        byte sub = ReadByte();
        switch (sub)
        {
            case 0x00: break;
            case 0x01: ReadAddress(); ReadAddress(); ReadAddress(); ReadAddress(); break;
            case 0x04: // The retail's own "open a window" opcode ($C1:7BA5): it reads a parameter byte and
                        // runs the window it names. The cartridge's own uses are the Sound Stone's
                        // melody recorder ($C6:8904) and a battle script ($EF:395E), and the ATM
                        // does not use it — the ATM is the cartridge's own script ($C6:2D30).
                ReadByte();
                break;
            case 0x05: ReadByte(); break;
            case 0x06: _pricedItem = 0; _host.OpenShop(ReadByte()); break;
            case 0x07: break;
            case 0x08: break;
                case 0x09: // The retail's own window that picks the party member an item is used on: the
                            // battle's medicine is used on the member the player picks ($C7:B319).
                            ReadByte();
                            _host.OpenPartyList();
                            break;
            case 0x0A: // The ATM's own check before it asks for an amount ($C6:3029): the machine is ready, and
                        // the script goes on to the amount prompt of its own.
                _working = 1;
                break;
            case 0x0B: break;
        }
    }

    private void Execute1B()
    {
        byte sub = ReadByte();
        switch (sub)
        {
            case 0x00: _working = _argument; break;
            case 0x01: _argument = _working; break;
            case 0x02: { int t = ReadAddress(); if (_secondary == 0) Jump(t); break; }
            case 0x03: { int t = ReadAddress(); if (_secondary != 0) Jump(t); break; }
            case 0x04: (_working, _argument) = (_argument, _working); break;
            // The retail's own save and restore of the script's registers ($C1:7D36 and $C1:7D5A):
            // $1B $05 puts the working register, the argument register and the condition aside, and
            // $1B $06 puts them back.
            //
            // The port read them as "the condition is the working register" and "the working register
            // is the condition", which is what made the shop's buy script answer its own question
            // with the item's id instead of with the answer the script had worked out: the shop's
            // script asks the player before it sells a wearable ($C5:E100 -> $C5:E18F) and the port
            // never reached it.
            case 0x05:
                _savedWorking = _working;
                _savedArgument = _argument;
                _savedSecondary = _secondary;
                break;
            case 0x06:
                _working = _savedWorking;
                _argument = _savedArgument;
                _secondary = _savedSecondary;
                break;
        }
    }

    private void Execute1C(ref int charsPrinted)
    {
        byte sub = ReadByte();
        switch (sub)
        {
            case 0x00: ReadByte(); break; // text colour
            case 0x01: // Print special name (1=Food, 2=Thing, 3=Player, 4=Pet) or the bank balance (7)
            {
                byte which = ReadByte();
                if (which == 7)
                {
                    // The account balance: the ATM prints it after a dollar sign ($C6:2FC1 "@Balance: $<balance>"
                    // and $C6:3320 "@$<balance> in the bank."). The balance is in cents, the way the
                    // cartridge holds it, and the ATM shows the dollars.
                    string balance = (_state.BankMoney / 100).ToString();
                    PrintString(balance);
                    charsPrinted += balance.Length;
                    break;
                }
                string name = which switch
                {
                    1 => _state.FavoriteFood,
                    2 => _state.FavoriteThing,
                    3 => _state.PlayerName,
                    4 => _state.PetName,
                    _ => _state.Leader.Name,
                };
                PrintString(name);
                charsPrinted += name.Length;
                break;
            }
            case 0x02: // Print party member name
            {
                // The operand names the member: the cartridge's own scripts write a zero and read the
                // character out of the register the engine left the number in.
                byte id = ReadByte();
                int charId = id == 0 ? (int)_working : id;
                string name = charId is >= 1 and <= 4 ? _state.Characters[charId - 1].Name : _state.Leader.Name;
                PrintString(name);
                charsPrinted += name.Length;
                break;
            }
            case 0x03:
            {
                byte ch = ReadByte();
                if (ch >= 0x50) { PrintChar((char)(ch - 0x30)); charsPrinted++; }
                break;
            }
            case 0x04: break; // open HP/PP window
            case 0x05: // Print retail item name
            {
                // The opcode takes one operand byte: the number of the item the name is taken from, or
                // zero for the one in the working register.
                byte id = ReadByte();
                int itemId = id == 0 ? (int)_working : id;
                string name = _items.Read(itemId).Name;
                PrintString(name);
                charsPrinted += name.Length;
                NamedItem = true;
                break;
            }
            case 0x06: break;
            case 0x07: ReadByte(); break; // horizontal tab
            case 0x08:
            {
                int spaces = ReadByte();
                PrintString(new string(' ', Math.Min(spaces, 32)));
                break;
            }
            case 0x0A: // Print decimal number
            {
                uint val = ReadDword();
                // The retail's own handler prints the "current amount" the money opcodes leave at $97BB,
                // and falls back to the number the script's own variable holds.
                if (val == 0) val = _currentAmount != 0 ? _currentAmount : _working;
                string s = val.ToString();
                PrintString(s);
                charsPrinted += s.Length;
                break;
            }
            case 0x0B: // Print money
            {
                uint val = ReadDword();
                if (val == 0) val = _working;
                string s = "$" + val;
                PrintString(s);
                charsPrinted += s.Length;
                break;
            }
            case 0x0C: ReadByte(); break;
            case 0x0D: // The name of the enemy that is acting
            {
                string actor = ActorName ?? "";
                if (actor.Length > 0) { PrintString(actor); charsPrinted += actor.Length; }
                break;
            }
            case 0x0E: // The name of the party member the script is about
            {
                // The opcode takes no operand: the byte that follows it in the cartridge's own scripts is
                // the next opcode, never a character number.
                string subject = SubjectName ?? "";
                if (subject.Length > 0) { PrintString(subject); charsPrinted += subject.Length; }
                break;
            }
            case 0x0F: // Print the number in the working register
            {
                // The retail's own handler for this opcode ($C1:56DB) reads the script's condition and
                // looks up the value that belongs to it: the retail's own lines use it for a count --
                // "@<name> recovered <n> HP!" ($EF:69BB) and "<n> HP of damage to <name>!" ($EF:75AF) --
                // and for a word, as in "@Defense is down!" ($EF:6A00) and "@<name>'s Offense is up!"
                // ($EF:69EB). The words are the cartridge's own: the third compressed table's word $9F is
                // "down" and its word $B8 is " up". So the working register holds the count or the word,
                // and this opcode prints it.
                string s = WorkingWord ?? _working.ToString();
                PrintString(s);
                charsPrinted += s.Length;
                break;
            }
            case 0x11: // Print retail enemy name
            {
                byte id = ReadByte();
                int enemyId = id == 0 ? (int)_working : id;
                // An id no enemy has names the empty entry, which has no name at all.
                string name = _enemies.Read(enemyId).Name ?? "";
                if (name.Length > 0) { PrintString(name); charsPrinted += name.Length; }
                break;
            }
            case 0x12: // Print a number: the one in the working register, or the one the operand names.
            {
                // The retail's own scripts print a number with this opcode, never a name: the shield's
                // own line says "<name>'s psychic shield deflected <n> times!" ($EF:70E0) and the
                // enemy's line says the same ($EF:7116). The cartridge's own scripts always write a
                // zero, so the number is the one in the working register.
                byte id = ReadByte();
                uint value = id == 0 ? _working : id;
                string number = value.ToString();
                PrintString(number);
                charsPrinted += number.Length;
                break;
            }
            case 0x13: ReadByte(); ReadByte(); break;
            case 0x14:
                // The retail reads a character here and prints nothing: the routines that use this code
                // print the name and the pronoun themselves. What it reads is the character's gender,
                // as the retail's own three-way code — one is "he", two is "she" and three is "it" — and
                // the retail reads it with the same handler as $1D $14 ($C1:7E95) and switches on it
                // with the table at $C7:E66E, whose entries are the words "his", "her" and "such".
                // The operand says whose gender: one is the character the line is about and two is the
                // enemy that is acting, whose own code is byte 26 of its row.
            {
                byte who = ReadByte();
                _working = who == 2 ? ActorGender : GenderFor(who == 0 ? (int)_working : who);
                break;
            }
            case 0x15:
            {
                ReadByte();
                string pronoun = _state.Party.Count > 1 ? "them" : "him";
                PrintString(pronoun);
                charsPrinted += pronoun.Length;
                break;
            }
        }
    }

    private void Execute1D()
    {
        byte sub = ReadByte();
        switch (sub)
        {
            case 0x00: // Give item to character (ch=0xFF: first party member with room; item=0: working/arg)
            {
                byte ch = ReadByte();
                byte item = ReadByte();
                if (item == 0) item = (byte)(_working != 0 ? _working : _argument);
                _working = 0;
                if (ch == 0xFF)
                {
                    foreach (byte id in _state.Party)
                    {
                        if (id is < 1 or > 4) continue;
                        var m = _state.Characters[id - 1];
                        int empty = Array.IndexOf(m.Inventory, (byte)0);
                        if (empty >= 0) { m.Inventory[empty] = item; _working = id; break; }
                    }
                }
                else
                {
                    var target = ResolveCharacter(ch);
                    int empty = Array.IndexOf(target.Inventory, (byte)0);
                    if (empty >= 0) { target.Inventory[empty] = item; _working = 1; }
                }
                _secondary = _working != 0 ? 1u : 0u;
                break;
            }
            case 0x01: // Take item from character (ch=0xFF: search whole party; item=0: working/arg)
            {
                byte ch = ReadByte();
                byte item = ReadByte();
                if (item == 0) item = (byte)(_working != 0 ? _working : _argument);
                _working = 0;
                if (ch == 0xFF)
                {
                    foreach (byte id in _state.Party)
                    {
                        if (id is < 1 or > 4) continue;
                        var m = _state.Characters[id - 1];
                        int slot = Array.IndexOf(m.Inventory, item);
                        if (slot >= 0) { m.Inventory[slot] = 0; _working = id; break; }
                    }
                }
                else
                {
                    var target = ResolveCharacter(ch);
                    int slot = Array.IndexOf(target.Inventory, item);
                    if (slot >= 0) { target.Inventory[slot] = 0; _working = 1; }
                }
                _secondary = _working != 0 ? 1u : 0u;
                break;
            }
            case 0x02: // The retail's own type-group test ($C1:48AC): the condition says whether the
                        // item the script is about is of the group the operand names.
            {
                // The retail's handler takes the item out of the script's own state, asks the retail's
                // classifier ($C1:9EE6) for the item's group — 1 for the food, 2 for the wearables,
                // 3 for the other things and 4 for the medicines and the battle items — and the
                // condition says whether that group is the one the operand names.
                //
                // The shop's buy script asks with $1D $02 $02 ($C5:E0ED): is the thing being bought a
                // wearable? The port answered "no" whatever the item was, so the shop's script went
                // straight to the sale and never asked the player whether they wanted it.
                byte group = ReadByte();
                byte item = (byte)(_working != 0 ? _working : _argument);
                byte itemGroup = ItemTable.EquipGroupFor(_items.Read(item));
                _secondary = itemGroup == group ? 1u : 0u;
                break;
            }
            case 0x03: // Check inventory room: the condition says whether there is room; the working register keeps its value.
            {
                byte ch = ReadByte();
                var target = ch >= 1 && ch <= 4 ? _state.Characters[ch - 1] : _state.Leader;
                _secondary = Array.IndexOf(target.Inventory, (byte)0) >= 0 ? 1u : 0u;
                break;
            }
            case 0x04: ReadByte(); ReadByte(); break;
            case 0x05: ReadByte(); ReadByte(); break;
            case 0x06: // Money into the bank account: the amount, or the amount in the argument register
            {
                uint amount = ReadDword();
                if (amount == 0) amount = _argument;
                _state.BankMoney += ToCents(amount);
                break;
            }
            case 0x07: // Money out of the bank account: the amount, or the amount in the argument register
            {
                uint amount = ReadDword();
                if (amount == 0) amount = _argument;
                _state.BankMoney = Math.Max(0, _state.BankMoney - ToCents(amount));
                break;
            }
            case 0x08: // Money in: the amount, or the price the script priced, or the amount in the argument register
            {
                ushort amount = ReadWord();
                uint value = amount != 0 ? amount : _pricedPrice != 0 ? (uint)_pricedPrice : _argument;
                _state.Money += ToCents(value);
                _currentAmount = value;
                break;
            }
            case 0x09: // Money out: the amount, or the price the script priced, or the amount in the argument register
            {
                ushort amount = ReadWord();
                uint value = amount != 0 ? amount : _pricedPrice != 0 ? (uint)_pricedPrice : _argument;
                _state.Money = Math.Max(0, _state.Money - ToCents(value));
                _currentAmount = value;
                break;
            }
            case 0x0A: // The price the item in the working register costs; the price is the current amount.
            {
                ReadByte();
                PriceItem(sell: false);
                break;
            }
            case 0x0B: // What the shop pays for the item in the working register
            {
                ReadByte();
                PriceItem(sell: true);
                break;
            }
            case 0x0E: // Give the item to the character
            {
                byte ch = ReadByte();
                byte item = ReadByte();
                GiveItem(ch, item);
                break;
            }
            case 0x0F: // Take the item from the character
            {
                byte ch = ReadByte();
                byte item = ReadByte();
                TakeItem(ch, item);
                break;
            }
            case 0x0C: ReadByte(); ReadByte(); break;
            case 0x0D: ReadByte(); ReadByte(); ReadByte(); break;
            case 0x10: ReadByte(); ReadByte(); break;
            case 0x11: ReadByte(); ReadByte(); break;
            case 0x12: ReadByte(); ReadByte(); break;
            case 0x14: // The retail's own money check. It compares the cash in hand against a threshold and
                        // leaves the condition saying whether there is a problem, and the two kinds of
                        // check the cartridge makes are told apart by the branch that follows:
                        //
                        //   - a *price* (the shop's own scripts pass the price, or zero for the price the
                        //     script has just computed): the condition is non-zero when the cash does not
                        //     cover it, and the script jumps on it with $1B $03 to say "Without any money,
                        //     I cannot sell to you.." ($C5:70DB).
                        //   - a *cap* (the ATM's $99,999 and $100,000 limits on what the player may carry):
                        //     the condition is non-zero when the cash is over the cap, and the script jumps
                        //     when it is zero with $1B $02 to carry on.
                        //
                        // The retail keeps a flag saying which check to make ($BD0E, indexed by the
                        // script's own slots); the port tells them apart by the threshold, because the
                        // cartridge's caps are the only ones over $7,500.
            {
                uint amount = ReadDword();
                if (amount >= CarryCap)
                {
                    // The cap on what the player may carry: the condition says whether the cash is UNDER
                    // it, and the ATM jumps on $1B $02 when it is not, to the line that says the player
                    // is not allowed to carry more than $99,999.
                    _secondary = _state.Money < ToCents(amount) ? 1u : 0u;
                    break;
                }
                int threshold = amount != 0 ? ToCents(amount) : _pricedPrice != 0 ? ToCents((uint)_pricedPrice) : ToCents(_argument);
                _secondary = _state.Money < threshold ? 1u : 0u;
                break;
            }
            case 0x15: // The same, against the bank
            {
                uint amount = ReadDword();
                int threshold = amount != 0 ? ToCents(amount) : _pricedPrice != 0 ? ToCents((uint)_pricedPrice) : 0;
                _secondary = _state.BankMoney < threshold ? 1u : 0u;
                break;
            }
            case 0x17: // The retail's own balance check, in the two forms the cartridge uses it. The
                        // operand says which form it is:
                        //
                        //   - an *amount*: the operand is zero and the amount is in the working register,
                        //     which the ATM's withdrawal puts there with $0D $00. The condition is
                        //     non-zero when the amount is more than the balance, and the working register
                        //     is left with by how much. The ATM's withdrawal asks with $1D $17 <0> and
                        //     jumps to the line that says the request is too big when it cannot be met.
                        //   - a *threshold*: the operand is a literal and the balance is compared with it.
                        //     The condition is non-zero when the balance is over the threshold. The ATM
                        //     uses it for the minimum withdrawal ($1, which leads to the line that says
                        //     the account shows a zero balance) and for the deposit cap ($9,999,999,
                        //     which refuses the deposit only once the account already holds that much —
                        //     the cartridge's own quirk).
            {
                uint amt = ReadDword();
                if (amt != 0)
                {
                    // The threshold: the condition says whether the balance is UNDER it. The ATM's
                    // minimum withdrawal ($1) leads to the line that says the account shows a zero
                    // balance, and its deposit cap ($9,999,999) refuses the deposit only once the
                    // account already holds that much.
                    _secondary = _state.BankMoney < ToCents(amt) ? 1u : 0u;
                    break;
                }
                int wanted = ToCents(_working);
                int excess = wanted - _state.BankMoney;
                _working = (uint)Math.Max(0, excess);
                _secondary = excess > 0 ? 1u : 0u;
                break;
            }
            case 0x18: { uint amt = ReadDword(); if (amt == 0) amt = _working; _state.BankMoney = Math.Max(0, _state.BankMoney - ToCents(amt)); break; }
            case 0x19: // The retail's own "is the menu's cursor before option n?" ($C1:6172).
            {
                // The cartridge's handler compares the menu's cursor with the operand, and the condition
                // is true when the cursor is *before* it: the handler subtracts the operand from the
                // cursor and branches on the borrow ($C1:61AB: CMP $0A / SBC $0C / BCC), so a cursor
                // smaller than the operand is what makes the condition true.
                //
                // The cursor is the retail's own ($98A4): it is zero until a menu opens and one-based
                // after that, and it keeps the place of the last menu that was open. When the operand
                // names no option the handler compares the cursor with the menu's own state ($C1:03DC)
                // instead, so the answer then depends on the script's own record rather than on the
                // cursor.
                //
                // The shop's own flow asks with "$1D $19 $02" ($C5:E458, and $C5:E4C3): "is the cursor
                // before the second option?", that is, is the player on "Buy" rather than "Sell"? The
                // port answered "yes" at that one place without asking, which was right there by luck
                // and wrong everywhere else.
                byte operand = ReadByte();
                uint cursor = (uint)_menuCursor;
                // When the operand names no option the cartridge compares the cursor with the
                // script's own record instead ($C1:03DC). For a battle message that record is the
                // message's own number, and the battle scripts that ask it read the message's first
                // option before they ask, so the question is whether the cursor is before that one.
                uint bound = operand != 0
                    ? operand
                    : (IsBattleMessage ? (uint)(MessageIndex + 1) : 1u);
                _secondary = cursor < bound ? 1u : 0u;
                break;
            }
            // The retail's own "does the item still have an effect" ($1D $20, the handler at $C1:80A2):
            // the condition says whether the item does anything at all. The battle item-use dispatcher
            // ($C9:7B6B) asks it before it says the "ate it" line, and the eat line's own tail asks it
            // again before it says the item was only taken out.
            case 0x20: _secondary = _items.HasEffectForScript(_argument) ? 1u : 0u; break;
            case 0x21: _working = (uint)Random.Shared.Next(ReadByte() + 1); break;
            case 0x22: break;
            case 0x23: ReadByte(); break;
            case 0x24: ReadByte(); break;
        }
    }

    private void Execute1E()
    {
        byte sub = ReadByte();
        switch (sub)
        {
            case 0x00: case 0x01: case 0x02: case 0x03: case 0x04: case 0x05: case 0x06: case 0x07:
            {
                byte ch = ReadByte();
                byte amount = ReadByte();
                // Retail $1E $00..$07: ch==0 applies to whole party; amount==0 means full restore (Mom's meal, Hotels, Springs).
                if (ch == 0)
                {
                    foreach (byte id in _state.Party)
                        if (id is >= 1 and <= 4) ApplyHealOrDamage(_state.Characters[id - 1], sub, amount);
                }
                else
                {
                    ApplyHealOrDamage(ResolveCharacter(ch), sub, amount);
                }
                break;
            }
            case 0x08: // Set character level
            {
                byte ch = ReadByte();
                byte lvl = ReadByte();
                var target = ResolveCharacter(ch);
                if (lvl > target.Level) target.Level = lvl;
                break;
            }
            case 0x09: // Award EXP to character (ch=0: whole party)
            {
                byte ch = ReadByte();
                uint exp = ReadDword();
                if (exp == 0) exp = _argument;
                if (ch == 0)
                {
                    foreach (byte id in _state.Party)
                        if (id is >= 1 and <= 4) _state.Characters[id - 1].Experience += (int)exp;
                }
                else
                {
                    ResolveCharacter(ch).Experience += (int)exp;
                }
                break;
            }
            case 0x0A: // Permanent IQ boost
            {
                byte ch = ReadByte();
                ushort delta = ReadWord();
                var t = ResolveCharacter(ch);
                t.Iq = (byte)Math.Min(255, t.Iq + delta);
                break;
            }
            case 0x0B: // Permanent Guts boost
            {
                byte ch = ReadByte();
                ushort delta = ReadWord();
                var t = ResolveCharacter(ch);
                t.Guts = (byte)Math.Min(255, t.Guts + delta);
                break;
            }
            case 0x0C: // Permanent Speed boost
            {
                byte ch = ReadByte();
                ushort delta = ReadWord();
                var t = ResolveCharacter(ch);
                t.Speed = (byte)Math.Min(255, t.Speed + delta);
                break;
            }
            case 0x0D: // Permanent Vitality boost
            {
                byte ch = ReadByte();
                ushort delta = ReadWord();
                var t = ResolveCharacter(ch);
                t.Vitality = (byte)Math.Min(255, t.Vitality + delta);
                break;
            }
            case 0x0E: // Permanent Luck boost
            {
                byte ch = ReadByte();
                ushort delta = ReadWord();
                var t = ResolveCharacter(ch);
                t.Luck = (byte)Math.Min(255, t.Luck + delta);
                break;
            }
        }
    }

    private void Execute1F()
    {
        byte sub = ReadByte();
        switch (sub)
        {
            case 0x00: { ReadByte(); byte track = ReadByte(); _host.PlayMusic(track); break; }
            case 0x01: { ReadByte(); _host.StopMusic(); break; }
            case 0x02: { _host.PlaySoundEffect(ReadByte()); break; }
            case 0x03: _host.RestoreMusic(); break;
            case 0x04: ReadByte(); break;
            case 0x05: break;
            case 0x06: _host.RestoreMusic(); break;
            case 0x07: ReadByte(); break;
            case 0x11:
            {
                byte id = ReadByte();
                if (!_state.Party.Contains(id))
                {
                    _state.Party.Add(id);
                    // A character who joins the party has the powers they have learned by their own level.
                    if (id is >= 1 and <= 4) _psi.TeachPowers(_state.Characters[id - 1]);
                }
                break;
            }
            case 0x12: { _state.Party.Remove(ReadByte()); break; }
            case 0x13: { byte ch = ReadByte(); byte dir = ReadByte(); if (ch == 1) _state.LeaderDirection = dir; break; }
            case 0x14: { byte dir = ReadByte(); _state.LeaderDirection = dir; _host.SetPartyDirection(dir); break; }
            case 0x15: { ushort tpt = ReadWord(); ushort script = ReadWord(); byte style = ReadByte(); _host.SpawnEntity(tpt, script, style); break; }
            case 0x16: { ushort tpt = ReadWord(); byte dir = ReadByte(); _host.SetEntityDirection(tpt, dir); break; }
            case 0x17: { ushort tpt = ReadWord(); ushort script = ReadWord(); byte style = ReadByte(); _host.SpawnEntity(tpt, script, style); break; }
            case 0x1A: { ReadWord(); ReadByte(); break; }
            case 0x1B: { ReadWord(); break; }
            case 0x1C: { ReadByte(); ReadByte(); break; }
            case 0x1D: { ReadByte(); break; }
            case 0x1E: { ushort tpt = ReadWord(); byte style = ReadByte(); _host.DeleteEntity(tpt, style); break; }
            case 0x1F: { ushort tpt = ReadWord(); byte style = ReadByte(); _host.DeleteEntity(tpt, style); break; }
            case 0x20: { byte dest = ReadByte(); byte style = ReadByte(); _host.Teleport(dest, style); break; }
            case 0x21: { byte dest = ReadByte(); _host.Teleport(dest, 0); break; }
            case 0x23: { _host.TriggerBattle(ReadWord()); break; }
            case 0x30: case 0x31: break;
            case 0x41: { _host.SpecialEvent(ReadByte()); break; }
            case 0x50: case 0x51: case 0x52: break;
            case 0x60: case 0x61: break;
            case 0x62: ReadByte(); break;
            case 0x63: ReadAddress(); break;
            case 0x64: case 0x65: break;
            case 0x66: ReadByte(); ReadByte(); ReadAddress(); break;
            case 0x67: break;
            case 0x68: _host.SaveGame(); break;
            case 0x69: break;
            case 0x71: // Teach special event PSI ($C6:2B0B Teleport alpha, $C7:E37F Teleport beta, $C9:E753 Starstorm)
            {
                byte charId = ReadByte();
                byte psiKind = ReadByte();
                if (charId is >= 1 and <= 4)
                {
                    var ch = _state.Characters[charId - 1];
                    int row = psiKind switch
                    {
                        1 => 51, // PSI Teleport alpha
                        2 => 9,  // PSI Starstorm alpha
                        3 => 10, // PSI Starstorm omega
                        4 => 52, // PSI Teleport beta
                        _ => 0,
                    };
                    if (row > 0 && !ch.LearnedPsi.Contains(row)) ch.LearnedPsi.Add(row);
                    if (charId == 4 && psiKind == 2 && !ch.LearnedPsi.Contains(51)) ch.LearnedPsi.Add(51);
                }
                break;
            }
            case 0x81: ReadByte(); ReadByte(); break;
            case 0x83: ReadByte(); ReadByte(); break;
            case 0xA0: case 0xA1: case 0xA2: break;
            case 0xB0: break;
            case 0xC0: // Multi-case subroutine call table (1-based index in _working)
            {
                int count = ReadByte();
                int tableStart = _pc;
                int afterTable = tableStart + count * 4;
                int idx = (int)_working;
                if (idx >= 1 && idx <= count)
                {
                    _pc = tableStart + (idx - 1) * 4;
                    int target = ReadAddress();
                    _callStack.Push(afterTable);
                    Jump(target);
                }
                else
                {
                    _pc = afterTable;
                }
                break;
            }
            case 0xD0: ReadByte(); break;
            case 0xD1: break;
            case 0xD2: // Record Your Sanctuary melody (1..8) on the Sound Stone ($C6:880E..$C6:8836)
            {
                byte melody = ReadByte();
                if (melody is >= 1 and <= 8)
                    _state.SanctuaryMelodies |= (byte)(1 << (melody - 1));
                break;
            }
            case 0xD3: // Check whether all 8 Your Sanctuary melodies have been recorded
                _working = _state.SanctuaryMelodies == 0xFF ? 1u : 0u;
                _secondary = _working;
                break;
            case 0xE1: ReadByte(); ReadByte(); ReadByte(); break;
            case 0xE4: ReadWord(); ReadByte(); break;
            case 0xE5: ReadByte(); break;
            case 0xE6: ReadWord(); break;
            case 0xE7: _host.FocusCameraOnEntity(ReadWord()); break;
            case 0xE8: ReadByte(); break;
            case 0xE9: _host.FocusCameraOnEntity(ReadWord()); break;
            case 0xEA: ReadWord(); break;
            case 0xEB: ReadByte(); ReadByte(); break;
            case 0xEC: ReadByte(); ReadByte(); break;
            case 0xED: _host.RestoreCamera(); break;
            case 0xEE: _host.FocusCameraOnEntity(ReadWord()); break;
            case 0xEF: ReadWord(); break;
            case 0xF0: break;
            case 0xF1: ReadWord(); ReadWord(); break;
            case 0xF2: ReadWord(); ReadWord(); break;
            case 0xF3: ReadWord(); ReadByte(); break;
            case 0xF4: ReadWord(); break;
        }
    }

    private static void ApplyHealOrDamage(CharacterState target, byte sub, byte amount)
    {
        switch (sub)
        {
            case 0x00: // Recover HP (0 = full restore + cure status ailments at Mom/Hotels/Springs)
                if (amount == 0) { target.Hp = target.MaxHp; target.Status = StatusAilment.None; }
                else target.Hp = (ushort)Math.Min(target.MaxHp, target.Hp + amount);
                break;
            case 0x01: // Deplete HP
                target.Hp = (ushort)Math.Max(0, target.Hp - amount);
                break;
            case 0x02: // Recover HP by percentage
                target.Hp = (ushort)Math.Min(target.MaxHp, target.Hp + (target.MaxHp * amount) / 100);
                break;
            case 0x03: // Deplete HP by percentage
                target.Hp = (ushort)Math.Max(0, target.Hp - (target.MaxHp * amount) / 100);
                break;
            case 0x04: // Recover PP (0 = full restore)
                target.Pp = amount == 0 ? target.MaxPp : (ushort)Math.Min(target.MaxPp, target.Pp + amount);
                break;
            case 0x05: // Deplete PP
                target.Pp = (ushort)Math.Max(0, target.Pp - amount);
                break;
            case 0x06: // Recover PP by percentage
                target.Pp = (ushort)Math.Min(target.MaxPp, target.Pp + (target.MaxPp * amount) / 100);
                break;
            case 0x07: // Deplete PP by percentage
                target.Pp = (ushort)Math.Max(0, target.Pp - (target.MaxPp * amount) / 100);
                break;
        }
    }

    /// <summary>
    /// The retail's own three-way gender code for a character: one is "he", two is "she" and three is
    /// "it". The retail keeps the code in the character's own data and switches on it with the table at
    /// $C7:E66E, whose entries are the words "his", "her" and "such". The four party members are Ness
    /// (he), Paula (she), Jeff (he) and Poo (it); the characters that follow them in the game's own
    /// numbering — King, Pokey and the rest — are all "he" but none of them is ever named by a line
    /// that needs a pronoun, so the code past the party is the retail's "he".
    /// </summary>
    private static uint GenderFor(int characterId) => characterId switch
    {
        2 => 2,   // Paula
        4 => 3,   // Poo
        _ => 1,   // Ness and Jeff
    };

    /// <summary>
    /// Prices the item the running script is trading; the price goes to the secondary register. The item's own
    /// row holds the price in dollars, and so does every other amount the cartridge hands the game: the shop
    /// scripts' own amounts (the ATM's $1, $10, $100, $1000 and $10000, the $18 the Cracked bat costs, the $98
    /// the Cheap bracelet costs) and the amount the number-entry window leaves in the register. The money the
    /// retail keeps is in cents, so the amount is scaled when the money moves.
    /// </summary>
    private void PriceItem(bool sell)
    {
        if (_pricedItem == 0) _pricedItem = (int)_working;
        _pricedPrice = sell ? SellPrice(_pricedItem) : _items.Read(_pricedItem).Price;
        _secondary = (uint)_pricedPrice;
    }

    /// <summary>What the shop pays for an item: half of what it costs, as Nintendo's guide says. The price is
    /// in dollars, like every other amount the cartridge hands the game.</summary>
    private int SellPrice(int itemId) => _items.Read(itemId).Price / 2;

    /// <summary>
    /// The money the retail keeps is in cents and every amount the cartridge hands the game is in dollars, so
    /// an amount is scaled when it becomes money.
    /// </summary>
    private static int ToCents(uint dollars) => (int)dollars * 100;

    /// <summary>
    /// Gives the item to the character, the way the retail's own "$1D $0E" ($C1:56DB) does: the item
    /// is the one the script is about (its working register, or the one it priced) and the character is
    /// the one the operand names, or the one the script's argument register names when the operand names
    /// none. A character that is not in the party gets nothing, so a script that hands an item to a
    /// character it has not named a party member leaves the item where it was.
    /// </summary>
    private void GiveItem(byte ch, byte item)
    {
        if (ch == 0) ch = (byte)_argument;
        // A character outside the party gets nothing, and the script's own argument register names
        // whoever it is about: the shop's script hands the item to the player it is selling to.
        if (ch == 0) ch = 1;
        if (ch < 1 || ch > 4) return;
        var target = _state.Characters[ch - 1];
        int itemId = item != 0 ? item : (int)_working;
        if (itemId == 0) itemId = _pricedItem;
        for (int i = 0; i < target.Inventory.Length; i++)
            if (target.Inventory[i] == 0) { target.Inventory[i] = (byte)itemId; return; }
        // The Lucky sandwich (item 226) makes the shopkeeper say one of his lines: the retail's own shop
        // script tests the item it has just handed over and, when it is that one, runs the chatter
        // ($C5:E3C9), which picks a line out of the table at $C5:00E1.
        if (itemId == LuckySandwichItemId)
        {
            string line = _host.ShopChatterLine();
            if (line.Length > 0) _chatter = line;
        }
    }

    /// <summary>
    /// Takes the item from the character, the way the retail's own "$1D $0F" ($C1:5C85) does: the
    /// character is the one the operand names, or the one the script's argument register names when
    /// the operand names none, and a character that is not in the party has nothing to lose.
    /// </summary>
    private void TakeItem(byte ch, byte item)
    {
        if (ch == 0) ch = (byte)_argument;
        if (ch == 0) ch = 1;
        if (ch < 1 || ch > 4) return;
        var target = _state.Characters[ch - 1];
        int itemId = item != 0 ? item : (int)_working;
        if (itemId == 0) itemId = _pricedItem;
        for (int i = 0; i < target.Inventory.Length; i++)
            if (target.Inventory[i] == itemId) { target.Inventory[i] = 0; return; }
    }

    private CharacterState ResolveCharacter(byte id)
    {
        int resolved = id == 0 ? (int)_working : id;
        return resolved is >= 1 and <= 4 ? _state.Characters[resolved - 1] : _state.Leader;
    }

    private void PrintChar(char c)
    {
        _currentLine.Append(c);
        _printedChars++;
    }

    private void PrintString(string text)
    {
        foreach (char c in text) { _currentLine.Append(c); _printedChars++; }
    }

    /// <summary>
    /// Records one of the engine's dialogue marks, at the place in the text where the cartridge's control
    /// code stood. The engine reads the marks back when it lays the text out.
    /// </summary>
    private void AddControl(DialogueToken control) => _controls.Add(control);

    private void NewLine()
    {
        // The paragraph break is the engine's own page mark, and it falls where the newline falls: the
        // engine counts its marks in the characters of the text they lie in, so the mark stands at the
        // line's end and the newline itself is the character after it.
        AddControl(new DialogueToken(DialogueTokenKind.Page, _printedChars));
        _lines.Add(_currentLine.ToString());
        _currentLine.Clear();
        while (_lines.Count > 4)
        {
            // The window lost its first line, so every mark moves back by that line's length and the
            // newline that followed it: the marks always lie in the text the window holds, because the
            // engine lays the text out from them.
            int dropped = _lines[0].Length + 1;
            _lines.RemoveAt(0);
            for (int i = 0; i < _controls.Count; i++)
                _controls[i] = _controls[i] with { Offset = Math.Max(0, _controls[i].Offset - dropped) };
            _printedChars = Math.Max(0, _printedChars - dropped);
        }
        _printedChars++;
    }

    private void ClearWindow()
    {
        var held = VisibleLines();
        var kept = new List<string>();
        foreach (string line in held)
        {
            string text = line.Trim();
            if (text.Length > 0) kept.Add(text);
        }
        if (kept.Count > 0) LastClearedText = string.Join("\n", kept);
        _lines.Clear();
        _currentLine.Clear();
        _controls.Clear();
        _printedChars = 0;
    }

    private void Jump(int target)
    {
        if (target != 0) _pc = target;
    }

    /// <summary>Reads an inline script string (as used by choice labels) ended by $02 or $00.</summary>
    private string ReadInlineString()
    {
        var sb = new StringBuilder();
        while (true)
        {
            byte b = ReadByte();
            if (b == 0x02 || b == 0x00) break;
            if (b >= 0x50) sb.Append((char)(b - 0x30));
            else if (b is 0x15 or 0x16 or 0x17) sb.Append(_compressed.Decode(b - 0x15, ReadByte()));
        }
        return sb.ToString();
    }

    private byte ReadByte() => _rom.From(_pc++)[0];

    private ushort ReadWord()
    {
        byte lo = ReadByte();
        byte hi = ReadByte();
        return (ushort)(lo | (hi << 8));
    }

    private uint ReadDword()
    {
        uint lo = ReadWord();
        uint hi = ReadWord();
        return lo | (hi << 16);
    }

    private int ReadAddress()
    {
        byte b0 = ReadByte(), b1 = ReadByte(), b2 = ReadByte();
        ReadByte(); // 4th byte (unused high byte in 32-bit SNES pointers)
        return NormalizeAddress(b0 | (b1 << 8) | (b2 << 16));
    }

    private int ReadAddressAt(int at)
    {
        var s = _rom.From(at);
        return NormalizeAddress(s[0] | (s[1] << 8) | (s[2] << 16));
    }

    /// <summary>Converts EarthBound's HiROM text pointers (bank $00–$2F or $C0–$EF) into canonical $C0–$EF CPU addresses.</summary>
    public static int NormalizeAddress(int address)
    {
        if (address == 0) return 0;
        int bank = (address >> 16) & 0xFF;
        if (bank < 0x40) bank |= 0xC0;
        return (bank << 16) | (address & 0xFFFF);
    }
}
