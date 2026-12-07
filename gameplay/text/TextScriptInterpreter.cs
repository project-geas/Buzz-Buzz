// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Text;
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
    void OpenAtm() { }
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
    /// <summary>The three 256-entry 4-byte pointer tables for compressed text ($15, $16, $17).</summary>
    public const int CompressedTable0 = 0xC8CDED;
    public const int CompressedTable1 = 0xC8D1ED;
    public const int CompressedTable2 = 0xC8D5ED;

    private readonly CartridgeRom _rom;
    private readonly GameState _state;
    private readonly ITextScriptHost _host;
    private readonly ItemTable _items;
    private readonly EnemyTable _enemies;
    private readonly PsiTable _psi;
    private readonly Stack<int> _callStack = new();
    private readonly List<string> _lines = new();
    private readonly StringBuilder _currentLine = new();
    private readonly List<ScriptChoice> _choices = new();

    private int _pc;
    private uint _working;
    private uint _argument;
    private uint _secondary;
    private int _pauseFrames;
    private bool _waitingForButton;
    private bool _waitingForChoice;
    private int _choiceCursor;
    private bool _clearAfterWait;
    private bool _windowOpen;
    private bool _running;

    public bool IsRunning => _running;
    public bool WindowOpen => _windowOpen;
    public bool WaitingForButton => _waitingForButton;
    public bool WaitingForChoice => _waitingForChoice;
    public int ChoiceCursor => _choiceCursor;
    public IReadOnlyList<ScriptChoice> Choices => _choices;
    public uint WorkingRegister { get => _working; set => _working = value; }
    public uint ArgumentRegister { get => _argument; set => _argument = value; }
    public uint SecondaryRegister { get => _secondary; set => _secondary = value; }
    public string? BattleAttackerName { get; set; }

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

    public TextScriptInterpreter(CartridgeRom rom, GameState state, ITextScriptHost? host = null)
    {
        _rom = rom;
        _state = state;
        _host = host ?? new NullHost();
        _items = new ItemTable(rom);
        _enemies = new EnemyTable(rom);
        _psi = new PsiTable(rom);
    }

    private sealed class NullHost : ITextScriptHost { }

    /// <summary>Starts running the text/event script at 24-bit SNES <paramref name="address"/>.</summary>
    public void Start(int address)
    {
        _callStack.Clear();
        _lines.Clear();
        _currentLine.Clear();
        _choices.Clear();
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
        _running = _pc != 0;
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
                    _choices.Clear();
                    _waitingForChoice = false;
                }
                else if ((newlyPressed & EarthBoundGame.ButtonB) != 0)
                {
                    _working = 0;
                    _choices.Clear();
                    _waitingForChoice = false;
                }
                else return true;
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

        // Text speed: 0=Fast (3 chars/frame), 1=Medium (1 char/frame), 2=Slow (1 char every 2 frames).
        int charsBudget = _state.TextSpeed switch { 0 => 4, 1 => 2, _ => 1 };
        int charsPrinted = 0;
        int opsBudget = 256;

        while (_running && !_waitingForButton && !_waitingForChoice && _pauseFrames == 0 && opsBudget-- > 0)
        {
            byte b = ReadByte();
            if (b >= 0x50)
            {
                PrintChar((char)(b - 0x30));
                if (++charsPrinted >= charsBudget) break;
                continue;
            }
            if (b >= 0x20)
            {
                // Non-standard printable or symbol byte.
                continue;
            }
            ExecuteControlCode(b, ref charsPrinted);
            if (charsPrinted >= charsBudget) break;
        }

        return _running;
    }

    /// <summary>Decodes a single compressed text string from table 0–2 ($15–$17) at <paramref name="index"/>.</summary>
    public string DecodeCompressed(int tableIndex, byte index)
    {
        int tableBase = tableIndex switch
        {
            0 => CompressedTable0,
            1 => CompressedTable1,
            _ => CompressedTable2,
        };
        int pointer = ReadAddressAt(tableBase + index * 4);
        if (pointer == 0) return "";
        var sb = new StringBuilder();
        var span = _rom.From(pointer);
        for (int i = 0; i < span.Length && i < 64; i++)
        {
            byte b = span[i];
            if (b == 0) break;
            if (b >= 0x50) sb.Append((char)(b - 0x30));
        }
        return sb.ToString();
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
                sb.Append(DecodeCompressed(b - 0x15, span[++i]));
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
                if (_callStack.Count > 0) _pc = _callStack.Pop();
                else _running = false;
                break;

            case 0x03: // Wait for button, then clear window
                _waitingForButton = true;
                _clearAfterWait = true;
                break;

            case 0x04: // Set event flag
                _state.SetFlag(ReadWord(), true);
                break;

            case 0x05: // Clear event flag
                _state.SetFlag(ReadWord(), false);
                break;

            case 0x06: // Jump if event flag set
            {
                ushort flag = ReadWord();
                int target = ReadAddress();
                if (_state.GetFlag(flag)) Jump(target);
                break;
            }

            case 0x07: // Load event flag into working register
                _working = _state.GetFlag(ReadWord()) ? 1u : 0u;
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

            case 0x0B: // Test working == byte
                _working = _working == ReadByte() ? 1u : 0u;
                break;

            case 0x0C: // Test working != byte
                _working = _working != ReadByte() ? 1u : 0u;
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
                _pauseFrames = ReadByte();
                break;

            case 0x11: // Open choice menu
                if (_choices.Count > 0)
                {
                    _waitingForChoice = true;
                    _choiceCursor = 0;
                }
                break;

            case 0x12: // Clear line
                _currentLine.Clear();
                break;

            case 0x13: // Wait for button (keep window)
            case 0x14:
                _waitingForButton = true;
                _clearAfterWait = false;
                break;

            case 0x15: // Compressed text table 0
            case 0x16: // Compressed text table 1
            case 0x17: // Compressed text table 2
            {
                string text = DecodeCompressed(code - 0x15, ReadByte());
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
            case 0x00: _windowOpen = false; break;
            case 0x01: ReadByte(); _windowOpen = true; break;
            case 0x02: break;
            case 0x03: ReadByte(); _windowOpen = true; break;
            case 0x04: _windowOpen = false; ClearWindow(); break;
            case 0x05: ReadByte(); ReadByte(); break;
            case 0x06: ClearWindow(); break;
            case 0x07:
            {
                uint value = ReadDword();
                byte reg = ReadByte();
                uint target = reg == 0 ? _working : reg == 1 ? _argument : _secondary;
                _working = target == value ? 1u : 0u;
                break;
            }
            case 0x08: ReadByte(); break;
            case 0x09: ReadByte(); break;
            case 0x0A: break;
            case 0x0D: ReadByte(); ReadByte(); break;
        }
    }

    private void Execute19()
    {
        byte sub = ReadByte();
        switch (sub)
        {
            case 0x02: // Add choice option
            {
                int labelAddress = ReadAddress();
                string label = DecodeInlineString(labelAddress);
                _choices.Add(new ScriptChoice(label, _choices.Count + 1));
                break;
            }
            case 0x04: _choices.Clear(); break;
            case 0x05: ReadByte(); ReadByte(); ReadByte(); break;
            case 0x10: // Get party member ID at index (1-based)
            {
                byte slot = ReadByte();
                int idx = slot == 0 ? (int)_working - 1 : slot - 1;
                _working = idx >= 0 && idx < _state.Party.Count ? _state.Party[idx] : 0u;
                break;
            }
            case 0x11: ReadByte(); break;
            case 0x14: _working = (uint)_state.Party.Count; break;
            case 0x16: ReadByte(); ReadByte(); break;
            case 0x18: // Check if character is in party
            {
                byte id = ReadByte();
                _working = _state.Party.Contains(id) ? 1u : 0u;
                break;
            }
            case 0x19: ReadByte(); ReadByte(); break;
            case 0x1A: ReadByte(); break;
            case 0x1B: ReadByte(); break;
            case 0x1C: ReadByte(); ReadByte(); break;
            case 0x1D: ReadByte(); ReadByte(); break;
            case 0x1E: break;
            case 0x22: ReadByte(); ReadByte(); ReadWord(); break;
            case 0x23: ReadWord(); ReadByte(); ReadByte(); ReadWord(); break;
            case 0x24: ReadWord(); ReadByte(); ReadByte(); ReadWord(); break;
            case 0x25: ReadByte(); break;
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
            case 0x00: ReadAddress(); ReadAddress(); ReadAddress(); ReadAddress(); ReadByte(); break;
            case 0x01: ReadAddress(); ReadAddress(); ReadAddress(); ReadAddress(); ReadByte(); break;
            case 0x04: _host.OpenAtm(); break;
            case 0x05: ReadByte(); ReadByte(); break;
            case 0x06: _host.OpenShop(ReadByte()); break;
            case 0x07: break;
            case 0x08: break;
            case 0x09: break;
            case 0x0A: break;
            case 0x0B: break;
        }
    }

    private void Execute1B()
    {
        byte sub = ReadByte();
        switch (sub)
        {
            case 0x00: _argument = _working; break;
            case 0x01: _working = _argument; break;
            case 0x02: { int t = ReadAddress(); if (_working == 0) Jump(t); break; }
            case 0x03: { int t = ReadAddress(); if (_working != 0) Jump(t); break; }
            case 0x04: (_working, _argument) = (_argument, _working); break;
            case 0x05: _secondary = _working; break;
            case 0x06: _working = _secondary; break;
        }
    }

    private void Execute1C(ref int charsPrinted)
    {
        byte sub = ReadByte();
        switch (sub)
        {
            case 0x00: ReadByte(); break; // text colour
            case 0x01: // Print special name (1=Food, 2=Thing, 3=Player, 4=Pet)
            {
                byte which = ReadByte();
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
                byte id = ReadByte();
                int itemId = id == 0 ? (int)_working : id;
                string name = _items.Read(itemId).Name;
                PrintString(name);
                charsPrinted += name.Length;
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
                if (val == 0) val = _working;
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
            case 0x0D: break;
            case 0x0E: ReadByte(); break;
            case 0x0F: _working++; break;
            case 0x11: // Print retail enemy name
            {
                byte id = ReadByte();
                int enemyId = id == 0 ? (int)_working : id;
                string name = _enemies.Read(enemyId).Name;
                if (name.Length > 0) { PrintString(name); charsPrinted += name.Length; }
                break;
            }
            case 0x12: // Print retail PSI name
            {
                byte id = ReadByte();
                int psiId = id == 0 ? (int)_working : id;
                string name = _psi.Read(psiId).Name;
                if (name.Length > 0) { PrintString(name); charsPrinted += name.Length; }
                break;
            }
            case 0x13: ReadByte(); ReadByte(); break;
            case 0x14:
            {
                byte type = ReadByte();
                string text = BattleAttackerName ?? (type == 1 ? (_state.Party.Count > 1 ? "They" : "He") : (_state.Party.Count > 1 ? "they" : "he"));
                PrintString(text);
                charsPrinted += text.Length;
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
            case 0x00: // Give item to character
            {
                byte ch = ReadByte();
                byte item = ReadByte();
                var target = ResolveCharacter(ch);
                _working = 0;
                for (int i = 0; i < target.Inventory.Length; i++)
                    if (target.Inventory[i] == 0) { target.Inventory[i] = item; _working = 1; break; }
                break;
            }
            case 0x01: // Take item from character
            {
                byte ch = ReadByte();
                byte item = ReadByte();
                var target = ResolveCharacter(ch);
                _working = 0;
                for (int i = 0; i < target.Inventory.Length; i++)
                    if (target.Inventory[i] == item) { target.Inventory[i] = 0; _working = 1; break; }
                break;
            }
            case 0x02: // Check has item
            {
                byte ch = ReadByte();
                byte item = ReadByte();
                var target = ResolveCharacter(ch);
                _working = Array.IndexOf(target.Inventory, item) >= 0 ? 1u : 0u;
                break;
            }
            case 0x03: // Check inventory room
            {
                var target = ResolveCharacter(ReadByte());
                _working = Array.IndexOf(target.Inventory, (byte)0) >= 0 ? 1u : 0u;
                break;
            }
            case 0x04: ReadByte(); ReadByte(); break;
            case 0x05: ReadByte(); ReadByte(); break;
            case 0x08: _state.Money += ReadWord(); break;
            case 0x09: _state.Money = Math.Max(0, _state.Money - ReadWord()); break;
            case 0x0A: ReadByte(); break;
            case 0x0B: ReadByte(); break;
            case 0x0C: ReadByte(); ReadByte(); break;
            case 0x0D: ReadByte(); ReadByte(); ReadByte(); break;
            case 0x0E: ReadByte(); ReadByte(); break;
            case 0x0F: ReadByte(); ReadByte(); break;
            case 0x10: ReadByte(); ReadByte(); break;
            case 0x11: ReadByte(); ReadByte(); break;
            case 0x12: ReadByte(); ReadByte(); break;
            case 0x14: _working = _state.Money >= ReadDword() ? 1u : 0u; break;
            case 0x15: _working = _state.BankMoney >= ReadDword() ? 1u : 0u; break;
            case 0x17: { uint amt = ReadDword(); if (amt == 0) amt = _working; _state.BankMoney += (int)amt; break; }
            case 0x18: { uint amt = ReadDword(); if (amt == 0) amt = _working; _state.BankMoney = Math.Max(0, _state.BankMoney - (int)amt); break; }
            case 0x19: ReadByte(); break;
            case 0x20: ReadByte(); break;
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
            case 0x08: ReadByte(); ReadByte(); break;
            case 0x09: ReadByte(); ReadDword(); break;
            case 0x0A: ReadByte(); ReadWord(); break;
            case 0x0B: ReadByte(); ReadWord(); break;
            case 0x0C: ReadByte(); ReadWord(); break;
            case 0x0D: ReadByte(); ReadWord(); break;
            case 0x0E: ReadByte(); ReadWord(); break;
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
            case 0x11: { byte id = ReadByte(); if (!_state.Party.Contains(id)) _state.Party.Add(id); break; }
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
            case 0x71: { byte dest = ReadByte(); byte style = ReadByte(); _host.Teleport(dest, style); break; }
            case 0x81: ReadByte(); ReadByte(); break;
            case 0x83: ReadByte(); ReadByte(); break;
            case 0xA0: case 0xA1: case 0xA2: break;
            case 0xB0: break;
            case 0xC0: { int count = ReadByte(); _pc += count * 4; break; }
            case 0xD0: ReadByte(); break;
            case 0xD1: break;
            case 0xD2: ReadByte(); break;
            case 0xD3: break;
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

    private CharacterState ResolveCharacter(byte id)
    {
        int resolved = id == 0 ? (int)_working : id;
        return resolved is >= 1 and <= 4 ? _state.Characters[resolved - 1] : _state.Leader;
    }

    private void PrintChar(char c) => _currentLine.Append(c);

    private void PrintString(string text)
    {
        foreach (char c in text) _currentLine.Append(c);
    }

    private void NewLine()
    {
        _lines.Add(_currentLine.ToString());
        _currentLine.Clear();
        while (_lines.Count > 4) _lines.RemoveAt(0);
    }

    private void ClearWindow()
    {
        _lines.Clear();
        _currentLine.Clear();
    }

    private void Jump(int target)
    {
        if (target != 0) _pc = target;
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
