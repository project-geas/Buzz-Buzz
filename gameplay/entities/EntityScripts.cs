// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Engine.World;
using Wol.Games.EarthBound.Installation;
using Wol.Games.EarthBound.Video;

namespace Wol.Games.EarthBound.Entities;

/// <summary>
/// The interpreter for the scripts entities run ($C0:9466 each frame, $C0:9506 per thread). Each thread runs its
/// commands until one sets a wait; a wait of N resumes it N frames later. Commands $00–$44 each have one handler;
/// bytes $70–$FF set a wait of their low four bits and run one of eight commands ($C0:95E2). Script numbers name
/// scripts through the table at $C4:00D4.
/// </summary>
public sealed class EntityScripts
{
    public const int ScriptTable = 0xC400D4;
    private const ushort Halted = 0xFFFF;

    private readonly CartridgeRom _rom;
    private readonly EntityTable _e;
    private readonly NativeRoutines _routines;
    private readonly Ram _ram;
    private readonly Sprites _sprites;

    /// <summary>The global per-frame routine run after every entity ($0A5E, bank $C0).</summary>
    public ushort FrameRoutine { get; set; }

    /// <summary>Buttons held on the second controller ($0067): Select there draws entities in depth order ($C0:DA31).</summary>
    public ushort SecondControllerHeld { get; set; }

    /// <summary>The camera the default position routine subtracts ($0031, $0033).</summary>
    public ushort CameraX { get; set; }
    public ushort CameraY { get; set; }

    // The running entity and thread ($88, $8A) and the next of each to run ($0A56, $0A58).
    private int _entity, _thread;
    private ushort _nextEntity, _nextThread;
    private bool _running;
    // The command stream of the running thread: offset and bank ($80–$82 with Y).
    private int _at, _bank;

    public EntityScripts(CartridgeRom rom, EntityTable entities, NativeRoutines routines, Ram ram, Sprites sprites)
    {
        _rom = rom;
        _e = entities;
        _routines = routines;
        _ram = ram;
        _sprites = sprites;
        routines.Add(0xC0A0FA, DrawFrame);
        routines.Add(0xC0A0BB, () => { _e.ScreenX[_entity] = _e.X[_entity]; _e.ScreenY[_entity] = _e.Y[_entity]; });
        routines.Add(0xC0943B, () => { });            // the default tick routine: nothing
        routines.Add(0xC09FC8, MoveByVelocity);
        routines.Add(0xC0A023, PlaceOnScreen);
        routines.Add(0xC0DB0F, DrawAll);
        // ($C0:9E71) An entity for the script that follows the call, placed where the registers happen to point (X at
        // the thread's table offset, Y at the script position past the argument); its script sets its own position.
        routines.Add(0xC09E71, _ =>
        {
            ushort script = ParameterWord();
            ushort slot = Create(script, (ushort)(_thread * 2), (ushort)_at);
            return slot == EntityTable.None ? (ushort)0 : slot;
        });
    }

    /// <summary>Empties the tables and makes the draw pass the frame routine ($C0:927C).</summary>
    public void Reset()
    {
        _e.Reset();
        FrameRoutine = 0xDB0F;
    }

    /// <summary>The entity whose routine is running.</summary>
    public int Entity => _entity;

    /// <summary>The thread whose command is running.</summary>
    public int Thread => _thread;

    /// <summary>($C0:9D86) A byte argument that follows a routine's call in the running script.</summary>
    public byte ParameterByte() => Byte();

    /// <summary>($C0:9D94) A word argument that follows a routine's call in the running script.</summary>
    public ushort ParameterWord() => Word();

    /// <summary>
    /// The engine's own actor commands for the entity's own state, gathered as the script runs.
    ///
    /// The cartridge's movement scripts say what an actor does — where it walks, which way it turns, how
    /// long it waits, which clip it plays — and the engine already owns the commands for all of that
    /// (<see cref="ActorWalkTo"/>, <see cref="ActorRouteTo"/>, <see cref="ActorTurn"/>,
    /// <see cref="ActorWait"/>, <see cref="ActorClip"/>). So the script's command is *translated* into the
    /// engine's command rather than carried out here: the translation is what this game's scene scripts
    /// become in the engine.
    /// </summary>
    private readonly List<ActorCommand> _actorCommands = new();

    /// <summary>The engine's actor commands the running script has produced, in the order it produced them.</summary>
    public IReadOnlyList<ActorCommand> ActorCommands => _actorCommands;

    /// <summary>Empties the gathered commands, for the next frame's script.</summary>
    public void ClearActorCommands() => _actorCommands.Clear();

    /// <summary>
    /// Translates one of the cartridge's commands about an actor into the engine's own command for it.
    /// Returns false when the command says nothing the engine's actor commands cover.
    /// </summary>
    private bool TranslateActorCommand(byte command)
    {
        switch (command)
        {
            // ($06) Wait N frames: the engine's own wait.
            case 0x06:
            {
                int frames = Byte();
                _e.Wait[_thread] = (ushort)frames;
                _actorCommands.Add(new ActorWait(EntityId, ActorActivity.None));
                return true;
            }
            // ($28, $29, $2A) Put the actor at a place on each axis.
            case 0x28:
            {
                int x = Word();
                _e.X[_entity] = (ushort)x;
                _e.XFraction[_entity] = 0x8000;
                _actorCommands.Add(new ActorPlace(EntityId, new(x / 256f, 0, 0)));
                return true;
            }
            case 0x29:
            {
                int y = Word();
                _e.Y[_entity] = (ushort)y;
                _e.YFraction[_entity] = 0x8000;
                _actorCommands.Add(new ActorPlace(EntityId, new(0, y / 256f, 0)));
                return true;
            }
            case 0x2A:
            {
                int z = Word();
                _e.Z[_entity] = (ushort)z;
                _e.ZFraction[_entity] = 0x8000;
                _actorCommands.Add(new ActorPlace(EntityId, new(0, 0, z / 256f)));
                return true;
            }
            // ($2B, $2C, $2D) Move the actor by a step along an axis: the engine's own glide. The
            // cartridge's step is an unsigned word, and the actor's position wraps with it.
            case 0x2B:
            {
                int step = Word();
                _e.X[_entity] += (ushort)step;
                _actorCommands.Add(new ActorGlide(EntityId, new(step / 256f, 0, 0), false, 1));
                return true;
            }
            case 0x2C:
            {
                int step = Word();
                _e.Y[_entity] += (ushort)step;
                _actorCommands.Add(new ActorGlide(EntityId, new(0, step / 256f, 0), false, 1));
                return true;
            }
            case 0x2D:
            {
                int step = Word();
                _e.Z[_entity] += (ushort)step;
                _actorCommands.Add(new ActorGlide(EntityId, new(0, 0, step / 256f), false, 1));
                return true;
            }
            default:
                return false;
        }
    }

    /// <summary>The engine's name for the actor whose script is running.</summary>
    private string EntityId => "entity" + _entity;

    // ---- Reading the command stream.
    private byte Byte() => _rom.From((_bank << 16) | (_at++ & 0xFFFF))[0];
    private ushort Word() { ushort low = Byte(); return (ushort)(low | (Byte() << 8)); }
    private ushort PeekWord() { var span = _rom.From((_bank << 16) | (_at & 0xFFFF)); return (ushort)(span[0] | (span[1] << 8)); }

    // ---- Entities and threads.

    /// <summary>
    /// Creates an entity running script <paramref name="script"/> at (<paramref name="x"/>, <paramref name="y"/>)
    /// ($C0:92F5, with every variable, the layer and Z zero). Returns the entity's slot, or <see cref="EntityTable.None"/>
    /// when every entity or thread slot is in use.
    /// </summary>
    public ushort Create(int script, ushort x, ushort y)
    {
        // ($C0:9C02) The first free entity slot in range (all 30).
        ushort slot = _e.FreeHead;
        if (_e.FreeThreadHead == EntityTable.None || slot == EntityTable.None) return EntityTable.None;
        _e.FreeHead = _e.NextEntity[slot];
        int thread = AllocateThread();
        if (thread < 0) return EntityTable.None;
        _e.FirstThread[slot] = (ushort)thread;
        _e.NextThread[thread] = EntityTable.None;
        _e.MoveRoutine[slot] = 0x9FC8;
        _e.PositionRoutine[slot] = 0xA023;
        _e.DrawRoutine[slot] = 0xA3A4;
        for (int i = 0; i < EntityTable.Variables; i++) _e.Variable[i][slot] = 0;
        _e.Layer[slot] = 0;
        _e.XFraction[slot] = _e.YFraction[slot] = _e.ZFraction[slot] = 0x8000;
        _e.X[slot] = _e.ScreenX[slot] = x;
        _e.Y[slot] = _e.ScreenY[slot] = y;
        _e.Z[slot] = 0;
        // ($C0:9C57) Appended to the active list.
        _e.NextEntity[slot] = EntityTable.None;
        if (_e.ActiveHead == EntityTable.None) _e.ActiveHead = slot;
        else
        {
            ushort last = _e.ActiveHead;
            while (_e.NextEntity[last] != EntityTable.None) last = _e.NextEntity[last];
            _e.NextEntity[last] = slot;
        }
        // ($C0:93CB) The script.
        _e.Script[slot] = (ushort)script;
        var entry = _rom.From(ScriptTable + script * 3);
        _e.Frame[slot] = 0xFFFF;
        _e.XVelocityFraction[slot] = _e.XVelocity[slot] = _e.YVelocityFraction[slot] = _e.YVelocity[slot] = 0;
        _e.ZVelocityFraction[slot] = _e.ZVelocity[slot] = 0;
        ResetTick(slot);
        _e.Position[thread] = (ushort)(entry[0] | (entry[1] << 8));
        _e.Bank[thread] = entry[2];
        _e.Wait[thread] = 0;
        _e.StackPointer[thread] = 0;
        return slot;
    }

    /// <summary>($C0:9D03) A thread from the free list, or −1.</summary>
    private int AllocateThread()
    {
        ushort thread = _e.FreeThreadHead;
        if (thread == EntityTable.None || thread >= EntityTable.ThreadSlots) return -1;
        _e.FreeThreadHead = _e.NextThread[thread];
        return thread;
    }

    /// <summary>($C0:9DA1) The tick routine back to the default, enabled.</summary>
    private void ResetTick(int slot)
    {
        _e.TickRoutine[slot] = 0x943B;
        _e.TickBank[slot] = 0x00C0;
    }

    /// <summary>($C0:9C3B) Ends an entity: its slot and threads go back to the free lists.</summary>
    public void Destroy(int slot)
    {
        if ((short)_e.Script[slot] < 0) return;
        _e.Script[slot] = EntityTable.None;
        ResetTick(slot);
        // ($C0:9C99) Its threads join the free thread list.
        if ((short)_e.FirstThread[slot] >= 0)
        {
            ushort last = _e.FirstThread[slot];
            while ((short)_e.NextThread[last] >= 0) last = _e.NextThread[last];
            _e.NextThread[last] = _e.FreeThreadHead;
            _e.FreeThreadHead = _e.FirstThread[slot];
        }
        // ($C0:9C73) Out of the active list.
        ushort before = EntityTable.None;
        for (ushort at = _e.ActiveHead; at != EntityTable.None && at != slot; at = _e.NextEntity[at]) before = at;
        if (before == EntityTable.None) _e.ActiveHead = _e.NextEntity[slot];
        else _e.NextEntity[before] = _e.NextEntity[slot];
        if (_nextEntity == slot) _nextEntity = _e.NextEntity[slot];
        // ($C0:9C8F) Onto the free list.
        _e.NextEntity[slot] = _e.FreeHead;
        _e.FreeHead = (ushort)slot;
    }

    /// <summary>($C0:9D12) Ends one thread of the running entity; with none left the entity ends too.</summary>
    private void EndThread(int thread)
    {
        ushort before = EntityTable.None;
        for (ushort at = _e.FirstThread[_entity]; at != EntityTable.None && at != thread; at = _e.NextThread[at]) before = at;
        ushort next = _e.NextThread[thread];
        if (before == EntityTable.None) _e.FirstThread[_entity] = next;
        else _e.NextThread[before] = next;
        if (_nextThread == thread) _nextThread = next;
        _e.NextThread[thread] = _e.FreeThreadHead;
        _e.FreeThreadHead = (ushort)thread;
        _e.Wait[thread] = Halted;
        if ((short)_e.FirstThread[_entity] < 0) EndEntity();
    }

    /// <summary>($C0:95F2) Ends the running entity and stops its threads for this frame.</summary>
    private void EndEntity()
    {
        Destroy(_entity);
        _e.Wait[_thread] = Halted;
        _nextThread = EntityTable.None;
    }

    // ---- One frame.

    /// <summary>One frame of every entity ($C0:9466): their threads and tick routines, then their move and position routines, then the frame routine.</summary>
    public void Frame()
    {
        if (_running) return;
        _running = true;
        try
        {
            for (ushort slot = _e.ActiveHead; slot != EntityTable.None; slot = _nextEntity)
            {
                _entity = slot;
                _nextEntity = _e.NextEntity[slot];
                RunEntity();
            }
            for (ushort slot = _e.ActiveHead; slot != EntityTable.None; slot = _e.NextEntity[slot])
            {
                _entity = slot;
                if ((_e.TickBank[slot] & 0x4000) == 0) _routines.Call(0xC00000 | _e.MoveRoutine[slot], 0);
                _routines.Call(0xC00000 | _e.PositionRoutine[slot], 0);
            }
            if (FrameRoutine != 0) _routines.Call(0xC00000 | FrameRoutine, 0);
        }
        finally { _running = false; }
    }

    /// <summary>($C0:94D0) Every thread of the running entity, then its tick routine unless disabled.</summary>
    private void RunEntity()
    {
        int slot = _entity;
        if ((_e.TickBank[slot] & 0x4000) == 0)
            for (ushort thread = _e.FirstThread[slot]; (short)thread >= 0; thread = _nextThread)
            {
                _thread = thread;
                _nextThread = _e.NextThread[thread];
                RunThread();
            }
        if ((_e.TickBank[slot] & 0x8000) == 0)
            _routines.Call(((_e.TickBank[slot] & 0xFF) << 16) | _e.TickRoutine[slot], 0);
    }

    /// <summary>($C0:9506) Runs the thread's commands until one sets a wait, then counts that frame of the wait.</summary>
    private void RunThread()
    {
        int t = _thread;
        if (_e.Wait[t] == 0)
        {
            _at = _e.Position[t];
            _bank = _e.Bank[t] & 0xFF;
            int commands = 0;
            while (_e.Wait[t] == 0)
            {
                // Retail would hang here; a script that never waits is reported with where it is.
                if (++commands > 100000) throw new InvalidOperationException($"Entity {_entity}'s thread {t} ran 100000 commands without waiting, at ${_bank:X2}:{_at:X4}.");
                byte command = Byte();
                if (command < 0x70) Run(command);
                else
                {
                    _e.Wait[t] = (ushort)(command & 0x0F);
                    Run(((command & 0x70) >> 4) switch { 0 => 0x3B, 1 => 0x3C, 2 => 0x3D, 3 => 0x3E, 4 => 0x3F, 5 => 0x40, 6 => 0x41, _ => 0x42 });
                }
            }
            _e.Position[t] = (ushort)_at;
            _e.Bank[t] = (ushort)_bank;
        }
        _e.Wait[t]--;
    }

    // ---- The thread's stack: bytes, as the retail commands push and pop them.
    private void PushWord(ushort value)
    {
        var stack = _e.Stack[_thread];
        int at = _e.StackPointer[_thread];
        stack[at & 15] = (byte)value;
        stack[(at + 1) & 15] = (byte)(value >> 8);
        _e.StackPointer[_thread] = (ushort)(at + 2);
    }

    private ushort StackWord(int at) => (ushort)(_e.Stack[_thread][at & 15] | (_e.Stack[_thread][(at + 1) & 15] << 8));

    /// <summary>Pushes a 16-bit store and advances three bytes (a loop's count, a far call's bank).</summary>
    private void PushThird(ushort value)
    {
        int at = _e.StackPointer[_thread];
        _e.Stack[_thread][at & 15] = (byte)value;
        _e.Stack[_thread][(at + 1) & 15] = (byte)(value >> 8);
        _e.StackPointer[_thread] = (ushort)(at + 1);
    }

    private ref ushort Var(int index) => ref _e.Variable[index & 7][_entity];

    /// <summary>A word as 8.8 fixed point: low byte the fraction's high byte, high byte the signed whole part.</summary>
    private static (ushort Fraction, ushort Whole) FixedPoint(ushort word) => ((ushort)((word & 0xFF) << 8), (ushort)(sbyte)(word >> 8));

    private static void Add(ref ushort fraction, ref ushort whole, ushort word)
    {
        var (f, w) = FixedPoint(word);
        int sum = fraction + f;
        fraction = (ushort)sum;
        whole = (ushort)(whole + w + (sum >> 16));
    }

    /// <summary>($C0:9AC5…$C0:9ADB) Read-modify-write: and, or, add, exclusive or.</summary>
    private static ushort Modify(ushort value, int operation, ushort operand) => (operation & 3) switch
    {
        0 => (ushort)(value & operand), 1 => (ushort)(value | operand), 2 => (ushort)(value + operand), _ => (ushort)(value ^ operand),
    };

    private void Run(int command)
    {
        int t = _thread, s = _entity;
        // The commands that say what an actor does are the engine's own: the script's command is translated
        // into the engine's actor command, and the cartridge's own tables are brought into step with it.
        if (TranslateActorCommand((byte)command)) return;
        switch (command)
        {
            case 0x00: EndEntity(); break;                                                   // end the entity
            case 0x01: { byte count = Byte(); PushWord((ushort)_at); PushThird(count); break; } // loop count
            case 0x02:                                                                       // loop end
            {
                int top = _e.StackPointer[t] - 1;
                byte left = (byte)(_e.Stack[t][top & 15] - 1);
                _e.Stack[t][top & 15] = left;
                if (left != 0) _at = StackWord(top - 2);
                else _e.StackPointer[t] = (ushort)(top - 2);
                break;
            }
            case 0x03: { ushort to = Word(); _bank = Byte(); _at = to; break; }              // far jump
            case 0x04: { ushort to = Word(); byte bank = Byte(); PushWord((ushort)_at); PushThird((ushort)_bank); _bank = bank; _at = to; break; } // far call
            case 0x05:                                                                       // far return
            {
                int at = _e.StackPointer[t];
                if (at == 0) { EndThread(t); break; }
                _bank = StackWord(at - 1) & 0xFF;
                _e.StackPointer[t] = (ushort)(at - 3);
                _at = StackWord(at - 3);
                break;
            }
            case 0x07:                                                                       // start a thread here
            {
                int thread = AllocateThread();
                if (thread < 0) { _at += 2; break; }
                _e.NextThread[thread] = _e.NextThread[t];
                _e.NextThread[t] = (ushort)thread;
                _nextThread = (ushort)thread;
                _e.StackPointer[thread] = 0;
                _e.Wait[thread] = 0;
                _e.Position[thread] = Word();
                _e.Bank[thread] = (ushort)_bank;
                break;
            }
            case 0x08: _e.TickRoutine[s] = Word(); _e.TickBank[s] = (ushort)((_e.TickBank[s] & 0xFF00) | Byte()); break; // tick routine
            case 0x09: _at--; _e.Wait[t] = Halted; break;                                    // halt here
            case 0x0A: if (_e.Temporary[t] == 0) _at = PeekWord(); else _at += 2; break;     // jump if zero
            case 0x0B: if (_e.Temporary[t] != 0) _at = PeekWord(); else _at += 2; break;     // jump if not zero
            case 0x0C: EndThread(t); break;                                                  // end this thread
            case 0x0D: { ushort address = Word(); int operation = Byte(); ushort operand = Word(); _ram.Write16(address, Modify(_ram.Read16(address), operation, operand)); break; }
            case 0x0E: { int index = Byte(); Var(index) = Word(); break; }                   // set a variable
            case 0x0F: ResetTick(s); break;                                                  // default tick routine
            case 0x10: Switch(call: false); break;
            case 0x11: Switch(call: true); break;
            case 0x12: { ushort address = Word(); _ram.Write8(address, Byte()); break; }     // write a WRAM byte
            case 0x13: { ushort next = _e.NextThread[t]; if ((short)next >= 0) EndThread(next); break; } // end the following thread
            case 0x14: { int index = Byte(); int operation = Byte(); ushort operand = Word(); Var(index) = Modify(Var(index), operation, operand); break; }
            case 0x15: { ushort address = Word(); _ram.Write16(address, Word()); break; }    // write a WRAM word
            case 0x16: if (_e.Temporary[t] == 0) BreakLoop(); else _at += 2; break;          // leave the loop if zero
            case 0x17: if (_e.Temporary[t] != 0) BreakLoop(); else _at += 2; break;          // leave the loop if not zero
            case 0x18: { ushort address = Word(); int operation = Byte(); byte operand = Byte(); _ram.Write8(address, (byte)Modify(_ram.Read8(address), operation, operand)); break; }
            case 0x19: _at = PeekWord(); break;                                              // jump
            case 0x1A: { ushort to = Word(); PushWord((ushort)_at); _at = to; break; }       // call
            case 0x1B:                                                                       // return
            {
                int at = _e.StackPointer[t];
                if (at == 0) { EndThread(t); break; }
                _e.StackPointer[t] = (ushort)(at - 2);
                _at = StackWord(at - 2);
                break;
            }
            case 0x1C: _e.Sprite[s] = Word(); _e.SpriteBank[s] = (ushort)((_e.SpriteBank[s] & 0xFF00) | Byte()); break; // sprite
            case 0x1D: _e.Temporary[t] = Word(); break;
            case 0x1E: _e.Temporary[t] = _ram.Read16(Word()); break;
            case 0x1F: Var(Byte()) = _e.Temporary[t]; break;
            case 0x20: _e.Temporary[t] = Var(Byte()); break;
            case 0x21: _e.Wait[t] = Var(Byte()); break;
            case 0x22: _e.DrawRoutine[s] = Word(); break;
            case 0x23: _e.PositionRoutine[s] = Word(); break;
            case 0x24: PushWord((ushort)_at); PushThird(_e.Temporary[t]); break;           // loop, counted by the temporary
            case 0x25: _e.MoveRoutine[s] = Word(); break;
            case 0x26: _e.Frame[s] = Var(Byte()); break;
            case 0x27: { int operation = Byte(); _e.Temporary[t] = Modify(_e.Temporary[t], operation, Word()); break; }
            case 0x2E: Add(ref _e.XVelocityFraction[s], ref _e.XVelocity[s], Word()); break;
            case 0x2F: Add(ref _e.YVelocityFraction[s], ref _e.YVelocity[s], Word()); break;
            case 0x30: Add(ref _e.ZVelocityFraction[s], ref _e.ZVelocity[s], Word()); break;
            case 0x31: { int n = Byte() & 3; _e.BackgroundX[n] = Word(); _e.BackgroundXFraction[n] = 0; break; }
            case 0x32: { int n = Byte() & 3; _e.BackgroundY[n] = Word(); _e.BackgroundYFraction[n] = 0; break; }
            case 0x33: { int n = Byte() & 3; (_e.BackgroundXVelocityFraction[n], _e.BackgroundXVelocity[n]) = FixedPoint(Word()); break; }
            case 0x34: { int n = Byte() & 3; (_e.BackgroundYVelocityFraction[n], _e.BackgroundYVelocity[n]) = FixedPoint(Word()); break; }
            case 0x35: { int n = Byte() & 3; Add(ref _e.BackgroundXVelocityFraction[n], ref _e.BackgroundXVelocity[n], Word()); break; }
            case 0x36: { int n = Byte() & 3; Add(ref _e.BackgroundYVelocityFraction[n], ref _e.BackgroundYVelocity[n], Word()); break; }
            case 0x37: { int n = Byte() & 3; _e.BackgroundX[n] += Word(); break; }
            case 0x38: { int n = Byte() & 3; _e.BackgroundY[n] += Word(); break; }
            case 0x39: _e.XVelocityFraction[s] = _e.XVelocity[s] = _e.YVelocityFraction[s] = _e.YVelocity[s] = _e.ZVelocityFraction[s] = _e.ZVelocity[s] = 0; break;
            case 0x3A: { int n = Byte() & 3; _e.BackgroundXVelocityFraction[n] = _e.BackgroundXVelocity[n] = _e.BackgroundYVelocityFraction[n] = _e.BackgroundYVelocity[n] = 0; break; }
            case 0x3B: { byte frame = Byte(); _e.Frame[s] = frame == 0xFF ? (ushort)0xFFFF : frame; break; }
            case 0x3C: _e.Frame[s]++; break;
            case 0x3D: _e.Frame[s]--; break;
            case 0x3E: _e.Frame[s] = (ushort)(_e.Frame[s] + (sbyte)Byte()); break;
            case 0x3F: (_e.XVelocityFraction[s], _e.XVelocity[s]) = FixedPoint(Word()); break;
            case 0x40: (_e.YVelocityFraction[s], _e.YVelocity[s]) = FixedPoint(Word()); break;
            case 0x41: (_e.ZVelocityFraction[s], _e.ZVelocity[s]) = FixedPoint(Word()); break;
            case 0x42:                                                                       // call a retail routine
            {
                ushort low = Word();
                int address = (Byte() << 16) | low;
                // The routine may read arguments that follow the call (and so move the thread on past them).
                _e.Temporary[t] = _routines.Call(address, _e.Temporary[t]);
                break;
            }
            case 0x43: _e.Layer[s] = Byte(); break;
            case 0x44: if (_e.Temporary[t] != 0) _e.Wait[t] = _e.Temporary[t]; break;
            default: throw new InvalidOperationException($"Script command ${command:X2} at ${_bank:X2}:{_at - 1:X4} does not exist.");
        }
    }

    /// <summary>($C0:9B33) Leaves the innermost loop: jumps and drops the loop's three stack bytes.</summary>
    private void BreakLoop()
    {
        _at = PeekWord();
        _e.StackPointer[_thread] = (ushort)(_e.StackPointer[_thread] - 3);
    }

    /// <summary>
    /// ($C0:9979, $C0:999E) A table of N addresses indexed by the temporary: below N it jumps (or calls, returning
    /// past the table) to that entry; otherwise it goes on past the table.
    /// </summary>
    private void Switch(bool call)
    {
        int count = Byte();
        int table = _at;
        int value = _e.Temporary[_thread];
        int after = table + count * 2;
        if (count <= value) { _at = after; return; }
        if (call) PushWord((ushort)after);
        _at = table + value * 2;
        _at = PeekWord();
    }

    // ---- Drawing.

    /// <summary>
    /// ($C0:DB0F) The frame routine: every entity on screen (−64 to 255 down, −64 to 319 across) is drawn, those on
    /// layer 1 last, deepest (greatest Y) first; with Select held on the second controller every entity on layer 1
    /// within the screen's rows is drawn in depth order instead ($C0:DA31).
    /// </summary>
    private void DrawAll()
    {
        if ((SecondControllerHeld & 0x2000) != 0) { DrawInDepthOrder(); return; }
        ushort layered = EntityTable.None;
        for (ushort slot = _e.ActiveHead; slot != EntityTable.None; slot = _e.NextEntity[slot])
        {
            if (_e.ScreenY[slot] >= 0x100 && _e.ScreenY[slot] < 0xFFC0) continue;
            if (_e.ScreenX[slot] >= 0x140 && _e.ScreenX[slot] < 0xFFC0) continue;
            if (_e.Layer[slot] == 1) { _e.DrawLink[slot] = layered; layered = slot; }
            else Draw(slot);
        }
        while (layered != EntityTable.None)
        {
            // ($C0:DB82) The deepest of the list (the later of equals), drawn and unlinked.
            ushort deepest = layered, before = EntityTable.None, previous = layered;
            ushort depth = _e.Y[layered];
            for (ushort at = _e.DrawLink[layered]; at != EntityTable.None; at = _e.DrawLink[at])
            {
                if (_e.Y[at] >= depth) { depth = _e.Y[at]; deepest = at; before = previous; }
                previous = at;
            }
            Draw(deepest);
            if (before != EntityTable.None) _e.DrawLink[before] = _e.DrawLink[deepest];
            else layered = _e.DrawLink[deepest];
        }
    }

    /// <summary>($C0:DA31) Layer-1 entities whose rows are on screen, drawn deepest first (the earlier of equals); the rest drawn as they come.</summary>
    private void DrawInDepthOrder()
    {
        if (_e.ActiveHead == EntityTable.None) return;
        int count = 0;
        for (int slot = 0; slot < EntityTable.EntitySlots; slot++)
        {
            if (_e.Script[slot] == EntityTable.None) continue;
            if (_e.Layer[slot] == 1 && ((_e.ScreenY[slot] + 8) & 0xFE00) == 0) _e.DrawLink[count++] = (ushort)(slot + 1);
            else Draw(slot);
        }
        _e.DrawLink[count] = EntityTable.None;
        for (int left = count; left != 0; left--)
        {
            int first = 0;
            while (_e.DrawLink[first] == 0) first++;
            int chosen = first;
            ushort depth = _e.Y[_e.DrawLink[first] - 1];
            for (int at = first + 1; _e.DrawLink[at] != EntityTable.None; at++)
            {
                ushort entry = _e.DrawLink[at];
                if (entry == 0) continue;
                ushort y = _e.Y[entry - 1];
                if (y > depth) { depth = y; chosen = at; }
            }
            Draw(_e.DrawLink[chosen] - 1);
            _e.DrawLink[chosen] = 0;
        }
    }

    /// <summary>($C0:A0E3) An entity with a sprite and a frame runs its draw routine.</summary>
    private void Draw(int slot)
    {
        if ((_e.SpriteBank[slot] & 0xC000) != 0 || (short)_e.Frame[slot] < 0) return;
        int running = _entity;
        _entity = slot;
        _routines.Call(0xC00000 | _e.DrawRoutine[slot], _e.Frame[slot]);
        _entity = running;
    }

    /// <summary>
    /// ($C0:A0FA) A draw routine: the frame's spritemap, from the entity's table of spritemap addresses, queued at the
    /// entity's position on its layer.
    /// </summary>
    private ushort DrawFrame(ushort frame)
    {
        int s = _entity;
        byte bank = (byte)_e.SpriteBank[s];
        int table = ((bank << 16) | _e.Sprite[s]) + frame * 2;
        var entry = _rom.From(table);
        _sprites.Layer = _e.Layer[s];
        _sprites.Queue((ushort)(entry[0] | (entry[1] << 8)), bank, _e.X[s], _e.Y[s]);
        return frame;
    }

    /// <summary>($C0:9FC8) The default move routine: X, Y and Z gain their velocities.</summary>
    private void MoveByVelocity()
    {
        int s = _entity;
        int x = _e.XFraction[s] + _e.XVelocityFraction[s];
        _e.XFraction[s] = (ushort)x;
        _e.X[s] = (ushort)(_e.X[s] + _e.XVelocity[s] + (x >> 16));
        int y = _e.YFraction[s] + _e.YVelocityFraction[s];
        _e.YFraction[s] = (ushort)y;
        _e.Y[s] = (ushort)(_e.Y[s] + _e.YVelocity[s] + (y >> 16));
        int z = _e.ZFraction[s] + _e.ZVelocityFraction[s];
        _e.ZFraction[s] = (ushort)z;
        _e.Z[s] = (ushort)(_e.Z[s] + _e.ZVelocity[s] + (z >> 16));
    }

    /// <summary>($C0:A023) The default position routine: the screen position is the position less the camera.</summary>
    private void PlaceOnScreen()
    {
        int s = _entity;
        _e.ScreenX[s] = (ushort)(_e.X[s] - CameraX);
        _e.ScreenY[s] = (ushort)(_e.Y[s] - CameraY);
    }
}
