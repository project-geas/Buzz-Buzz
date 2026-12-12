// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Text;

namespace Wol.Games.EarthBound.State;

/// <summary>Summary of a populated save slot shown on the file select screen.</summary>
public readonly record struct SaveSlotSummary(int Slot, string LeaderName, int LeaderLevel, int TextSpeed, int SoundMode, int WindowFlavor, DifficultyMode Difficulty = DifficultyMode.Normal);

/// <summary>
/// Persists the three EarthBound save slots. Backed by files in <c>saves/</c> under the installation root, or kept in
/// memory when constructed without a directory (for headless checks).
/// </summary>
public sealed class SaveStorage
{
    public const int SlotCount = 3;
    private const uint Magic = 0x53424557; // "WEBS"
    /// <summary>
    /// The save format's version. Version 7 is the one in which the money is in cents, the way the
    /// cartridge holds it; before it the money was in whole dollars, so an older save's money is scaled
    /// up when it is read.
    /// </summary>
    private const ushort FormatVersion = 7;

    private readonly string? _directory;
    private readonly byte[]?[] _memory = new byte[SlotCount][];

    public SaveStorage(string? directory = null) => _directory = directory;

    private string SlotPath(int slot) => Path.Combine(_directory!, $"slot-{slot}.ebsave");

    private static void CheckSlot(int slot)
    {
        if (slot < 0 || slot >= SlotCount) throw new ArgumentOutOfRangeException(nameof(slot), $"Save slot {slot} is out of range (0–{SlotCount - 1}).");
    }

    private byte[]? ReadBytes(int slot)
    {
        CheckSlot(slot);
        if (_directory == null) return _memory[slot];
        string path = SlotPath(slot);
        return File.Exists(path) ? File.ReadAllBytes(path) : null;
    }

    private void WriteBytes(int slot, byte[]? bytes)
    {
        CheckSlot(slot);
        if (_directory == null) { _memory[slot] = bytes; return; }
        string path = SlotPath(slot);
        if (bytes == null) { if (File.Exists(path)) File.Delete(path); return; }
        Directory.CreateDirectory(_directory);
        File.WriteAllBytes(path, bytes);
    }

    public bool Exists(int slot) => ReadBytes(slot) != null;

    public SaveSlotSummary? Summary(int slot)
    {
        var state = Load(slot);
        if (state == null) return null;
        return new SaveSlotSummary(slot, state.Leader.Name, state.Leader.Level, state.TextSpeed, state.SoundMode, state.WindowFlavor, state.Difficulty);
    }

    public void Save(int slot, GameState state)
    {
        CheckSlot(slot);
        state.Slot = slot;
        using var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(Magic);
            w.Write(FormatVersion);
            w.Write((byte)state.TextSpeed);
            w.Write((byte)state.SoundMode);
            w.Write((byte)state.WindowFlavor);
            w.Write((byte)state.Difficulty);
            w.Write((byte)state.DifficultyStage);
            w.Write(state.EventFlags);
            w.Write(state.PlayerName);
            w.Write(state.PetName);
            w.Write(state.FavoriteFood);
            w.Write(state.FavoriteThing);
            w.Write(state.Money);
            w.Write(state.BankMoney);
            w.Write(state.LeaderX);
            w.Write(state.LeaderY);
            w.Write(state.RespawnX);
            w.Write(state.RespawnY);
            w.Write(state.LeaderDirection);
            w.Write(state.WearingPajamas);
            w.Write(state.RidingBicycle);
            w.Write(state.SanctuaryMelodies);
            w.Write((byte)0); // the retail's save has no stored items: the game has no item box
            w.Write((byte)state.Party.Count);
            foreach (byte member in state.Party) w.Write(member);
            w.Write((byte)state.Characters.Length);
            foreach (var c in state.Characters)
            {
                w.Write(c.Id);
                w.Write(c.Name);
                w.Write(c.Level);
                w.Write(c.Experience);
                w.Write(c.Hp);
                w.Write(c.MaxHp);
                w.Write(c.Pp);
                w.Write(c.MaxPp);
                w.Write(c.Offense);
                w.Write(c.Defense);
                w.Write(c.Speed);
                w.Write(c.Guts);
                w.Write(c.Vitality);
                w.Write(c.Iq);
                w.Write(c.Luck);
                w.Write(c.Inventory);
                w.Write(c.EquippedWeapon);
                w.Write(c.EquippedBody);
                w.Write(c.EquippedArms);
                w.Write(c.EquippedOther);
                w.Write((byte)c.Status);
                w.Write(c.StatusGroups);
                w.Write((byte)c.LearnedPsi.Count);
                foreach (int psiId in c.LearnedPsi) w.Write((byte)psiId);
            }
        }
        WriteBytes(slot, stream.ToArray());
    }

    public GameState? Load(int slot)
    {
        var bytes = ReadBytes(slot);
        if (bytes == null) return null;
        try
        {
            using var stream = new MemoryStream(bytes);
            using var r = new BinaryReader(stream, Encoding.UTF8);
            if (r.ReadUInt32() != Magic) return null;
            ushort version = r.ReadUInt16();
            if (version != FormatVersion && version != 6 && version != 5 && version != 4 && version != 3) return null;
            var state = new GameState
            {
                Slot = slot,
                TextSpeed = r.ReadByte(),
                SoundMode = r.ReadByte(),
                WindowFlavor = r.ReadByte(),
                Difficulty = version >= 4 ? (DifficultyMode)Math.Clamp((int)r.ReadByte(), 0, 3) : DifficultyMode.Normal,
                DifficultyStage = version >= 5 ? Math.Clamp((int)r.ReadByte(), 0, 2) : 0,
            };
            var flags = r.ReadBytes(GameState.EventFlagBytes);
            if (flags.Length != GameState.EventFlagBytes) return null;
            flags.CopyTo(state.EventFlags, 0);
            state.PlayerName = r.ReadString();
            state.PetName = r.ReadString();
            state.FavoriteFood = r.ReadString();
            state.FavoriteThing = r.ReadString();
            state.Money = r.ReadInt32();
            state.BankMoney = r.ReadInt32();
            // Before version 7 the money was held in whole dollars; the cartridge holds it in cents.
            if (version < 7)
            {
                state.Money *= 100;
                state.BankMoney *= 100;
            }
            state.LeaderX = r.ReadUInt16();
            state.LeaderY = r.ReadUInt16();
            if (version >= 6)
            {
                state.RespawnX = r.ReadUInt16();
                state.RespawnY = r.ReadUInt16();
            }
            state.LeaderDirection = r.ReadByte();
            if (version >= 6)
            {
                state.WearingPajamas = r.ReadBoolean();
                state.RidingBicycle = r.ReadBoolean();
            }
            state.SanctuaryMelodies = r.ReadByte();
            r.ReadByte(); // the retail's save has no stored items: the field is always zero
            state.Party.Clear();
            int partyCount = r.ReadByte();
            for (int i = 0; i < partyCount; i++) state.Party.Add(r.ReadByte());
            int charCount = r.ReadByte();
            for (int i = 0; i < charCount && i < state.Characters.Length; i++)
            {
                var c = state.Characters[i];
                c.Id = r.ReadByte();
                c.Name = r.ReadString();
                c.Level = r.ReadByte();
                c.Experience = r.ReadInt32();
                c.Hp = r.ReadUInt16();
                c.MaxHp = r.ReadUInt16();
                c.Pp = r.ReadUInt16();
                c.MaxPp = r.ReadUInt16();
                c.Offense = r.ReadByte();
                c.Defense = r.ReadByte();
                c.Speed = r.ReadByte();
                c.Guts = r.ReadByte();
                c.Vitality = r.ReadByte();
                c.Iq = r.ReadByte();
                c.Luck = r.ReadByte();
                var inv = r.ReadBytes(CharacterState.InventoryCapacity);
                inv.CopyTo(c.Inventory, 0);
                c.EquippedWeapon = r.ReadByte();
                c.EquippedBody = r.ReadByte();
                c.EquippedArms = r.ReadByte();
                c.EquippedOther = r.ReadByte();
                c.Status = (StatusAilment)r.ReadByte();
                if (version >= 6)
                {
                    var groups = r.ReadBytes(c.StatusGroups.Length);
                    if (groups.Length == c.StatusGroups.Length) groups.CopyTo(c.StatusGroups, 0);
                }
                c.LearnedPsi.Clear();
                int psiCount = r.ReadByte();
                for (int p = 0; p < psiCount; p++) c.LearnedPsi.Add(r.ReadByte());
            }
            return state;
        }
        catch (EndOfStreamException)
        {
            return null;
        }
    }

    public void Copy(int fromSlot, int toSlot)
    {
        CheckSlot(fromSlot);
        CheckSlot(toSlot);
        if (fromSlot == toSlot) return;
        var bytes = ReadBytes(fromSlot);
        if (bytes != null) WriteBytes(toSlot, (byte[])bytes.Clone());
    }

    public void Delete(int slot) => WriteBytes(slot, null);
}
