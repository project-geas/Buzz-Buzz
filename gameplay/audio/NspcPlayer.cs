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
        public int GateTimer;
        public int Quantize = 7; // 0..7 -> (q+1)/8 of Duration
        public float Velocity = 1f;
        public int NoteTimer;
        public int Instrument;
        public float Volume = 180f;
        public float VolStep;
        public int VolFadeTicks;
        public float Pan; // -1..+1
        public float PanStep;
        public int PanFadeTicks;
        public sbyte Transpose;
        public sbyte FineTune;
        public int VibDelay, VibDelayCount, VibRate, VibDepth, VibPhase;
        public int TremDelay, TremDelayCount, TremRate, TremDepth, TremPhase;
        public int SlideDelay, SlideDuration, SlideTimer;
        public double SlideDeltaSemitones;
        public int LastMidiNote = 60;
        public bool Active;
    }

    private readonly SpcSynthesizer _synth;
    private readonly Track[] _tracks = new Track[SpcSynthesizer.Voices];

    private int _patternCursor;
    private int _patternRepeatRemaining;
    private float _tempo = 0x20;
    private float _tempoStep;
    private int _tempoFadeTicks;
    private int _tempoAccum;
    private int _sampleAccum;
    private float _masterVolume = 240f;
    private float _masterVolStep;
    private int _masterVolFadeTicks;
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
        _patternRepeatRemaining = 0;
        _tempo = 0x20;
        _tempoFadeTicks = 0;
        _tempoAccum = 0;
        _sampleAccum = 0;
        _masterVolume = 240f;
        _masterVolFadeTicks = 0;
        _globalTranspose = 0;
        _percussionBase = 0;
        _synth.DisableEcho();
        NotesPlayed = 0;
        _playing = AdvancePattern();
        return _playing;
    }

    public void Stop()
    {
        _playing = false;
        _synth.StopAll();
    }

    /// <summary>Triggers a retail Pack 0 SFX on voice 7 without interrupting background music.</summary>
    public void PlaySfx(int sfxId) => _synth.PlaySfx(sfxId);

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
        _tempoAccum += Math.Max(1, (int)_tempo);
        while (_tempoAccum >= 256 && _playing)
        {
            _tempoAccum -= 256;
            StepSequenceTick();
        }
    }

    private void StepSequenceTick()
    {
        if (_tempoFadeTicks > 0) { _tempo = Math.Clamp(_tempo + _tempoStep, 1f, 255f); _tempoFadeTicks--; }
        if (_masterVolFadeTicks > 0) { _masterVolume = Math.Clamp(_masterVolume + _masterVolStep, 0f, 255f); _masterVolFadeTicks--; }

        bool anyActive = false;
        for (int i = 0; i < _tracks.Length; i++)
        {
            var tr = _tracks[i];
            if (!tr.Active) continue;
            if (tr.VolFadeTicks > 0) { tr.Volume = Math.Clamp(tr.Volume + tr.VolStep, 0f, 255f); tr.VolFadeTicks--; }
            if (tr.PanFadeTicks > 0) { tr.Pan = Math.Clamp(tr.Pan + tr.PanStep, -1f, 1f); tr.PanFadeTicks--; }
            if (tr.GateTimer > 0 && --tr.GateTimer == 0 && tr.NoteTimer > 1) _synth.NoteOff(i);

            // Real-time vibrato & portamento pitch modulation + tremolo volume modulation.
            double pitchMod = tr.FineTune / 256.0;
            if (tr.VibDepth > 0)
            {
                if (tr.VibDelayCount > 0) tr.VibDelayCount--;
                else
                {
                    tr.VibPhase = (tr.VibPhase + tr.VibRate) & 0xFF;
                    pitchMod += Math.Sin(tr.VibPhase * Math.PI * 2.0 / 256.0) * (tr.VibDepth / 256.0);
                }
            }
            if (tr.SlideDuration > 0 && tr.SlideTimer < tr.SlideDelay + tr.SlideDuration)
            {
                tr.SlideTimer++;
                if (tr.SlideTimer > tr.SlideDelay)
                {
                    double frac = (double)(tr.SlideTimer - tr.SlideDelay) / tr.SlideDuration;
                    pitchMod += tr.SlideDeltaSemitones * frac;
                }
            }
            if (pitchMod != 0.0) _synth.SetVoicePitchSemitoneOffset(i, pitchMod);

            if (tr.TremDepth > 0 || tr.VolFadeTicks > 0 || tr.PanFadeTicks > 0)
            {
                float trem = 1f;
                if (tr.TremDepth > 0)
                {
                    if (tr.TremDelayCount > 0) tr.TremDelayCount--;
                    else
                    {
                        tr.TremPhase = (tr.TremPhase + tr.TremRate) & 0xFF;
                        trem = 1f - (float)((Math.Sin(tr.TremPhase * Math.PI * 2.0 / 256.0) * 0.5 + 0.5) * (tr.TremDepth / 255.0));
                    }
                }
                float v = (_masterVolume / 255f) * (tr.Volume / 255f) * tr.Velocity * trem * 0.40f;
                float np = Math.Clamp((tr.Pan + 1f) * 0.5f, 0f, 1f);
                _synth.SetVoiceGain(i, v * MathF.Cos(np * MathF.PI * 0.5f), v * MathF.Sin(np * MathF.PI * 0.5f));
            }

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
            if (entry < 0x0080)
            {
                // Finite pattern repeat count ($0001..$007F): repeat target `entry` times, then continue past target.
                if (_patternCursor + 2 > ram.Length) return false;
                ushort target = ReadU16(ram, _patternCursor);
                _patternCursor += 2;
                if (_patternRepeatRemaining == 0) _patternRepeatRemaining = entry;
                if (--_patternRepeatRemaining > 0) _patternCursor = target;
                continue;
            }
            if (entry < 0x0100)
            {
                // Unconditional loop / jump marker ($0080..$00FF): next 16-bit word is the target pattern cursor.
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
                // Optional quantization/velocity byte (< 0x80): high 3 bits = gate (0..7), low 4 bits = velocity (0..15).
                if (tr.Pc < ram.Length && ram[tr.Pc] < 0x80)
                {
                    byte qv = ram[tr.Pc++];
                    tr.Quantize = (qv >> 4) & 7;
                    tr.Velocity = Math.Clamp(((qv & 0x0F) + 1) / 16f, 0.1f, 1f);
                }
                continue;
            }

            if (b <= 0xC7)
            {
                int midiNote = (b - 0x80) + 24 + _globalTranspose + tr.Transpose;
                tr.LastMidiNote = midiNote;
                tr.VibDelayCount = tr.VibDelay;
                tr.TremDelayCount = tr.TremDelay;
                tr.SlideDuration = 0;
                float vol = (_masterVolume / 255f) * (tr.Volume / 255f) * tr.Velocity * 0.40f;
                _synth.NoteOn(voice, tr.Instrument, midiNote, vol, tr.Pan);
                tr.NoteTimer = tr.Duration;
                tr.GateTimer = tr.Quantize >= 7 ? 0 : Math.Max(1, (tr.Duration * (tr.Quantize + 1)) >> 3);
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
            case 0xE1: tr.Pan = Math.Clamp(((ReadArg(tr, ram) & 0x1F) - 10) / 10f, -1f, 1f); tr.PanFadeTicks = 0; break;
            case 0xE2: // Pan fade (ticks, targetPan)
            {
                int ticks = ReadArg(tr, ram);
                float target = Math.Clamp(((ReadArg(tr, ram) & 0x1F) - 10) / 10f, -1f, 1f);
                if (ticks <= 0) tr.Pan = target;
                else { tr.PanFadeTicks = ticks; tr.PanStep = (target - tr.Pan) / ticks; }
                break;
            }
            case 0xE3: tr.VibDelay = ReadArg(tr, ram); tr.VibRate = ReadArg(tr, ram); tr.VibDepth = ReadArg(tr, ram); tr.VibDelayCount = tr.VibDelay; break;
            case 0xE4: tr.VibDepth = 0; break;
            case 0xE5: _masterVolume = ReadArg(tr, ram); _masterVolFadeTicks = 0; break;
            case 0xE6: // Master volume fade
            {
                int ticks = ReadArg(tr, ram);
                float target = ReadArg(tr, ram);
                if (ticks <= 0) _masterVolume = target;
                else { _masterVolFadeTicks = ticks; _masterVolStep = (target - _masterVolume) / ticks; }
                break;
            }
            case 0xE7: _tempo = ReadArg(tr, ram); _tempoFadeTicks = 0; break;
            case 0xE8: // Tempo fade
            {
                int ticks = ReadArg(tr, ram);
                float target = ReadArg(tr, ram);
                if (ticks <= 0) _tempo = target;
                else { _tempoFadeTicks = ticks; _tempoStep = (target - _tempo) / ticks; }
                break;
            }
            case 0xE9: _globalTranspose = (sbyte)ReadArg(tr, ram); break;
            case 0xEA: tr.Transpose = (sbyte)ReadArg(tr, ram); break;
            case 0xEB: tr.TremDelay = ReadArg(tr, ram); tr.TremRate = ReadArg(tr, ram); tr.TremDepth = ReadArg(tr, ram); tr.TremDelayCount = tr.TremDelay; break;
            case 0xEC: tr.TremDepth = 0; break;
            case 0xED: tr.Volume = ReadArg(tr, ram); tr.VolFadeTicks = 0; break;
            case 0xEE: // Channel volume fade
            {
                int ticks = ReadArg(tr, ram);
                float target = ReadArg(tr, ram);
                if (ticks <= 0) tr.Volume = target;
                else { tr.VolFadeTicks = ticks; tr.VolStep = (target - tr.Volume) / ticks; }
                break;
            }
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
            case 0xF0: ReadArg(tr, ram); break; // vibrato fade
            case 0xF1: ReadArg(tr, ram); ReadArg(tr, ram); ReadArg(tr, ram); break;
            case 0xF2: ReadArg(tr, ram); ReadArg(tr, ram); ReadArg(tr, ram); break;
            case 0xF3: break;
            case 0xF4: tr.FineTune = (sbyte)ReadArg(tr, ram); break;
            case 0xF5: // Echo enable + stereo echo volume
            {
                byte eon = ReadArg(tr, ram);
                sbyte evl = (sbyte)ReadArg(tr, ram);
                sbyte evr = (sbyte)ReadArg(tr, ram);
                _synth.ConfigureEcho(eon, evl, evr);
                break;
            }
            case 0xF6: _synth.DisableEcho(); break;
            case 0xF7: // Echo delay, feedback, FIR filter preset
            {
                byte edl = ReadArg(tr, ram);
                sbyte efb = (sbyte)ReadArg(tr, ram);
                byte fir = ReadArg(tr, ram);
                _synth.ConfigureEchoParams(edl, efb, fir);
                break;
            }
            case 0xF8: ReadArg(tr, ram); ReadArg(tr, ram); ReadArg(tr, ram); break;
            case 0xF9: // Pitch slide / portamento (delay, duration, targetNote)
            {
                tr.SlideDelay = ReadArg(tr, ram);
                tr.SlideDuration = Math.Max(1, (int)ReadArg(tr, ram));
                byte targetNote = ReadArg(tr, ram);
                int targetMidi = (targetNote >= 0x80 ? targetNote - 0x80 : targetNote) + 24 + _globalTranspose + tr.Transpose;
                tr.SlideDeltaSemitones = targetMidi - tr.LastMidiNote;
                tr.SlideTimer = 0;
                break;
            }
            case 0xFA: _percussionBase = ReadArg(tr, ram); break;
            case 0xFB: ReadArg(tr, ram); ReadArg(tr, ram); break;
            case 0xFC: break;
            case 0xFD: break;
            case 0xFE: break;
            case 0xFF: break;
            default: break;
        }
    }

    private static ushort ReadU16(ReadOnlySpan<byte> ram, int at) => (ushort)(ram[at] | (ram[at + 1] << 8));
}
