// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Wol.Games.EarthBound.Audio;

/// <summary>
/// Real-time 8-channel N-SPC music sequencer for EarthBound's retail SPC700 audio engine. Parses the song pattern
/// table (at ARAM $2E4A or $4800), executes N-SPC track opcodes ($00–$FA: notes, ties, rests, percussion, instruments,
/// tempo, transpose, pan, volume, and subroutines), and drives <see cref="SpcSynthesizer"/> to render 32,000 Hz
/// stereo 16-bit PCM.
/// </summary>
public sealed class NspcPlayer
{
    public const int SongPointerTable = 0x2E4A;
    public const int DefaultSongHeader = 0x4800;
    private const int SamplesPerSpcTick = 64; // 32,000 Hz / 500 Hz (2 ms SPC700 timer 0)

    private sealed class Track
    {
        public ushort Pc;
        public ushort ReturnPc;
        public ushort SubStartPc;
        public int SubRepeats;
        public int Duration = 16;
        public int NoteTimer;
        public int Instrument;
        public int Volume = 180;
        public float Pan; // -1..+1
        public sbyte Transpose;
        public bool Active;
    }

    private readonly SpcSynthesizer _synth;
    private readonly Track[] _tracks = new Track[SpcSynthesizer.Voices];

    private int _patternCursor;
    private int _tempo = 0x20;
    private int _tempoAccum;
    private int _sampleAccum;
    private int _masterVolume = 240;
    private sbyte _globalTranspose;
    private int _percussionBase;
    private bool _playing;

    public bool IsPlaying => _playing;
    public int ActiveSong => _synth.LoadedSong;
    public int NotesPlayed { get; private set; }

    public NspcPlayer(SpcSynthesizer synth)
    {
        _synth = synth;
        for (int i = 0; i < _tracks.Length; i++) _tracks[i] = new Track();
    }

    /// <summary>Loads and begins playing EarthBound song <paramref name="songId"/> (1–191).</summary>
    public bool Play(int songId)
    {
        if (!_synth.LoadSong(songId)) { _playing = false; return false; }

        var ram = _synth.Aram;
        int tblAt = SongPointerTable + (songId - 1) * 2;
        ushort header = tblAt + 1 < ram.Length ? ReadU16(ram, tblAt) : (ushort)DefaultSongHeader;
        if (header < 0x1000 || header >= 0xF000) header = DefaultSongHeader;

        _patternCursor = header;
        _tempo = 0x20;
        _tempoAccum = 0;
        _sampleAccum = 0;
        _masterVolume = 240;
        _globalTranspose = 0;
        _percussionBase = 0;
        NotesPlayed = 0;
        _playing = AdvancePattern();
        return _playing;
    }

    public void Stop()
    {
        _playing = false;
        _synth.StopAll();
    }

    /// <summary>Renders <paramref name="stereoInterleaved"/> (2 × frames) of 32,000 Hz stereo 16-bit PCM.</summary>
    public void Render(Span<short> stereoInterleaved)
    {
        if (!_playing) { stereoInterleaved.Clear(); return; }

        int totalFrames = stereoInterleaved.Length / 2;
        int offset = 0;
        while (offset < totalFrames)
        {
            int chunk = Math.Min(totalFrames - offset, SamplesPerSpcTick - _sampleAccum);
            _synth.Mix(stereoInterleaved.Slice(offset * 2, chunk * 2));
            offset += chunk;
            _sampleAccum += chunk;
            if (_sampleAccum >= SamplesPerSpcTick)
            {
                _sampleAccum = 0;
                StepSpcTick();
            }
        }
    }

    private void StepSpcTick()
    {
        if (!_playing) return;
        _tempoAccum += Math.Max(1, _tempo);
        while (_tempoAccum >= 256 && _playing)
        {
            _tempoAccum -= 256;
            StepSequenceTick();
        }
    }

    private void StepSequenceTick()
    {
        bool anyActive = false;
        for (int i = 0; i < _tracks.Length; i++)
        {
            var tr = _tracks[i];
            if (!tr.Active) continue;
            if (tr.NoteTimer > 0) tr.NoteTimer--;
            if (tr.NoteTimer == 0) StepTrack(i, tr);
            if (tr.Active) anyActive = true;
        }
        if (!anyActive)
            _playing = AdvancePattern();
    }

    private bool AdvancePattern()
    {
        var ram = _synth.Aram;
        for (int guard = 0; guard < 16; guard++)
        {
            if (_patternCursor < 0x100 || _patternCursor + 2 > ram.Length) return false;
            ushort entry = ReadU16(ram, _patternCursor);
            _patternCursor += 2;

            if (entry == 0) return false;
            if (entry < 0x0100)
            {
                // Loop / jump marker ($0080..$00FF): next 16-bit word is the target pattern cursor.
                if (_patternCursor + 2 > ram.Length) return false;
                ushort target = ReadU16(ram, _patternCursor);
                _patternCursor = target;
                continue;
            }

            // Load 8 track pointers from pattern table at `entry`.
            if (entry + 16 > ram.Length) return false;
            bool any = false;
            for (int i = 0; i < _tracks.Length; i++)
            {
                ushort ptr = ReadU16(ram, entry + i * 2);
                var tr = _tracks[i];
                tr.Pc = ptr;
                tr.ReturnPc = 0;
                tr.SubRepeats = 0;
                tr.NoteTimer = 0;
                tr.Active = ptr >= 0x100;
                if (tr.Active) any = true;
            }
            return any;
        }
        return false;
    }

    private void StepTrack(int voice, Track tr)
    {
        var ram = _synth.Aram;
        int ops = 0;
        while (tr.Active && tr.NoteTimer == 0 && ++ops < 64)
        {
            if (tr.Pc >= ram.Length) { tr.Active = false; return; }
            byte b = ram[tr.Pc++];

            if (b == 0x00)
            {
                if (tr.SubRepeats > 1)
                {
                    tr.SubRepeats--;
                    tr.Pc = tr.SubStartPc;
                }
                else if (tr.ReturnPc != 0)
                {
                    tr.Pc = tr.ReturnPc;
                    tr.ReturnPc = 0;
                    tr.SubRepeats = 0;
                }
                else
                {
                    tr.Active = false;
                    _synth.NoteOff(voice);
                }
                return;
            }

            if (b < 0x80)
            {
                tr.Duration = b;
                // Optional quantization/velocity byte (< 0x80) immediately following duration.
                if (tr.Pc < ram.Length && ram[tr.Pc] < 0x80) tr.Pc++;
                continue;
            }

            if (b <= 0xC7)
            {
                int midiNote = (b - 0x80) + 24 + _globalTranspose + tr.Transpose;
                float vol = (_masterVolume / 255f) * (tr.Volume / 255f) * 0.35f;
                _synth.NoteOn(voice, tr.Instrument, midiNote, vol, tr.Pan);
                tr.NoteTimer = tr.Duration;
                NotesPlayed++;
                return;
            }

            if (b == 0xC8) // Tie
            {
                tr.NoteTimer = tr.Duration;
                return;
            }

            if (b == 0xC9) // Rest
            {
                _synth.NoteOff(voice);
                tr.NoteTimer = tr.Duration;
                return;
            }

            if (b <= 0xDF) // Percussion note
            {
                int percInst = (b - 0xCA) + _percussionBase;
                float vol = (_masterVolume / 255f) * (tr.Volume / 255f) * 0.35f;
                _synth.NoteOn(voice, percInst, 60, vol, tr.Pan);
                tr.NoteTimer = tr.Duration;
                NotesPlayed++;
                return;
            }

            // Voice commands $E0–$FF.
            ExecuteVcmd(b, tr, ram);
        }
    }

    private static byte ReadArg(Track tr, ReadOnlySpan<byte> ram) => tr.Pc < ram.Length ? ram[tr.Pc++] : (byte)0;

    private void ExecuteVcmd(byte cmd, Track tr, ReadOnlySpan<byte> ram)
    {
        switch (cmd)
        {
            case 0xE0: tr.Instrument = ReadArg(tr, ram); break;
            case 0xE1: tr.Pan = Math.Clamp((ReadArg(tr, ram) - 10) / 10f, -1f, 1f); break;
            case 0xE2: ReadArg(tr, ram); ReadArg(tr, ram); break;
            case 0xE3: ReadArg(tr, ram); ReadArg(tr, ram); ReadArg(tr, ram); break;
            case 0xE4: break;
            case 0xE5: _masterVolume = ReadArg(tr, ram); break;
            case 0xE6: ReadArg(tr, ram); ReadArg(tr, ram); break;
            case 0xE7: _tempo = ReadArg(tr, ram); break;
            case 0xE8: ReadArg(tr, ram); ReadArg(tr, ram); break;
            case 0xE9: _globalTranspose = (sbyte)ReadArg(tr, ram); break;
            case 0xEA: tr.Transpose = (sbyte)ReadArg(tr, ram); break;
            case 0xEB: ReadArg(tr, ram); ReadArg(tr, ram); ReadArg(tr, ram); break;
            case 0xEC: break;
            case 0xED: tr.Volume = ReadArg(tr, ram); break;
            case 0xEE: ReadArg(tr, ram); ReadArg(tr, ram); break;
            case 0xEF: // Subroutine call: lo, hi, count
            {
                byte lo = ReadArg(tr, ram), hi = ReadArg(tr, ram), count = ReadArg(tr, ram);
                ushort target = (ushort)(lo | (hi << 8));
                if (target >= 0x100 && tr.ReturnPc == 0)
                {
                    tr.ReturnPc = tr.Pc;
                    tr.SubStartPc = target;
                    tr.SubRepeats = Math.Max(1, (int)count);
                    tr.Pc = target;
                }
                break;
            }
            case 0xF0: ReadArg(tr, ram); break;
            case 0xF1: ReadArg(tr, ram); ReadArg(tr, ram); ReadArg(tr, ram); break;
            case 0xF2: ReadArg(tr, ram); ReadArg(tr, ram); ReadArg(tr, ram); break;
            case 0xF3: break;
            case 0xF4: ReadArg(tr, ram); break;
            case 0xF5: ReadArg(tr, ram); ReadArg(tr, ram); ReadArg(tr, ram); break;
            case 0xF6: break;
            case 0xF7: ReadArg(tr, ram); ReadArg(tr, ram); ReadArg(tr, ram); break;
            case 0xF8: ReadArg(tr, ram); ReadArg(tr, ram); ReadArg(tr, ram); break;
            case 0xF9: ReadArg(tr, ram); ReadArg(tr, ram); ReadArg(tr, ram); break;
            case 0xFA: _percussionBase = ReadArg(tr, ram); break;
            default: break;
        }
    }

    private static ushort ReadU16(ReadOnlySpan<byte> ram, int at) => (ushort)(ram[at] | (ram[at + 1] << 8));
}
