// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Wol.Games.EarthBound.Entities;

/// <summary>
/// The game's entities and their script threads, as the retail tables hold them ($0A50–$15A1): 30 entity slots and
/// 70 thread slots, each kept on a free list or an active list (<see cref="None"/> ends a list). An entity has a
/// position (whole part and fraction per axis), a velocity in 8.8 fixed point, its screen position, eight variables,
/// an animation frame, its sprite, its draw layer, a tick routine and three per-frame routines, and the threads that
/// run its script. A thread has its script position (offset and bank), a wait, a temporary value and a 16-byte stack
/// for loops and calls. Every field is a 16-bit word, as the scripts and routines that write it expect.
/// </summary>
public sealed class EntityTable
{
    public const int EntitySlots = 30, ThreadSlots = 70, StackBytes = 16, Variables = 8;
    public const ushort None = 0xFFFF;

    // Entity lists ($0A50 active head, $0A52 free head, $0A9E next).
    public ushort ActiveHead, FreeHead;
    public readonly ushort[] NextEntity = new ushort[EntitySlots];
    // Thread lists ($0A54 free head, $0ADA an entity's first thread, $125A next).
    public ushort FreeThreadHead;
    public readonly ushort[] FirstThread = new ushort[EntitySlots];
    public readonly ushort[] NextThread = new ushort[ThreadSlots];

    // Entity fields.
    public readonly ushort[] Script = new ushort[EntitySlots];                         // $0A62 (None: slot unused)
    public readonly ushort[] ScreenX = new ushort[EntitySlots], ScreenY = new ushort[EntitySlots];   // $0B16, $0B52
    public readonly ushort[] X = new ushort[EntitySlots], Y = new ushort[EntitySlots], Z = new ushort[EntitySlots];   // $0B8E, $0BCA, $0C06
    public readonly ushort[] XFraction = new ushort[EntitySlots], YFraction = new ushort[EntitySlots], ZFraction = new ushort[EntitySlots]; // $0C42, $0C7E, $0CBA
    public readonly ushort[] XVelocity = new ushort[EntitySlots], YVelocity = new ushort[EntitySlots], ZVelocity = new ushort[EntitySlots]; // $0CF6, $0D32, $0D6E
    public readonly ushort[] XVelocityFraction = new ushort[EntitySlots], YVelocityFraction = new ushort[EntitySlots], ZVelocityFraction = new ushort[EntitySlots]; // $0DAA, $0DE6, $0E22
    public readonly ushort[][] Variable = new ushort[Variables][];                     // $0E5E, $0E9A, … $1002
    public readonly ushort[] Layer = new ushort[EntitySlots];                          // $103E
    public readonly ushort[] TickRoutine = new ushort[EntitySlots], TickBank = new ushort[EntitySlots]; // $107A, $10B6 (bank in the low byte, flags in the high)
    public readonly ushort[] Frame = new ushort[EntitySlots];                          // $10F2 (negative: not drawn)
    public readonly ushort[] Sprite = new ushort[EntitySlots], SpriteBank = new ushort[EntitySlots]; // $112E, $116A
    public readonly ushort[] PositionRoutine = new ushort[EntitySlots];                // $11A6
    public readonly ushort[] DrawRoutine = new ushort[EntitySlots];                    // $11E2
    public readonly ushort[] MoveRoutine = new ushort[EntitySlots];                    // $121E
    public readonly ushort[] DrawLink = new ushort[EntitySlots + 1];                   // $280C (the draw pass's lists)

    // Thread fields.
    public readonly ushort[] StackPointer = new ushort[ThreadSlots];                   // $12E6
    public readonly ushort[] Wait = new ushort[ThreadSlots];                           // $1372
    public readonly ushort[] Position = new ushort[ThreadSlots];                       // $13FE
    public readonly ushort[] Bank = new ushort[ThreadSlots];                           // $148A
    public readonly ushort[] Temporary = new ushort[ThreadSlots];                      // $1516
    public readonly byte[][] Stack = new byte[ThreadSlots][];                          // $15A2 + 16 per thread

    // Background scrolling the scripts drive, four layers ($1A02 …).
    public readonly ushort[] BackgroundX = new ushort[4], BackgroundY = new ushort[4];                 // $1A02, $1A0A
    public readonly ushort[] BackgroundXFraction = new ushort[4], BackgroundYFraction = new ushort[4]; // $1A12, $1A1A
    public readonly ushort[] BackgroundXVelocity = new ushort[4], BackgroundYVelocity = new ushort[4]; // $1A22, $1A2A
    public readonly ushort[] BackgroundXVelocityFraction = new ushort[4], BackgroundYVelocityFraction = new ushort[4]; // $1A32, $1A3A

    public EntityTable()
    {
        for (int i = 0; i < Variables; i++) Variable[i] = new ushort[EntitySlots];
        for (int i = 0; i < ThreadSlots; i++) Stack[i] = new byte[StackBytes];
        Reset();
    }

    /// <summary>Empties the tables ($C0:927C): every slot free, no entity active.</summary>
    public void Reset()
    {
        ActiveHead = None;
        FreeHead = 0;
        FreeThreadHead = 0;
        for (int i = 0; i < EntitySlots; i++)
        {
            NextEntity[i] = (ushort)(i + 1);
            Script[i] = None;
            SpriteBank[i] = 0;
            TickBank[i] = 0;
        }
        // The retail chains run one past the last slot of each table; the last slot is never reached in play.
        for (int i = 0; i < ThreadSlots; i++) NextThread[i] = (ushort)(i + 1);
        Array.Clear(BackgroundX); Array.Clear(BackgroundY); Array.Clear(BackgroundXFraction); Array.Clear(BackgroundYFraction);
        Array.Clear(BackgroundXVelocity); Array.Clear(BackgroundYVelocity); Array.Clear(BackgroundXVelocityFraction); Array.Clear(BackgroundYVelocityFraction);
        for (int i = 0; i < 4; i++) Layer[i] = 0;
    }
}
