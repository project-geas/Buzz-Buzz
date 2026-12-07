// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;

namespace Wol.Games.EarthBound.Audio;

/// <summary>
/// One decoded BRR waveform from EarthBound's SPC700 ARAM sample directory ($6C00), with loop offset in samples.
/// </summary>
public sealed class DecodedSample
{
    public short[] Pcm { get; }
    public int LoopStart { get; }
    public bool Loops { get; }

    public DecodedSample(short[] pcm, int loopStart, bool loops)
    {
        Pcm = pcm;
        LoopStart = Math.Clamp(loopStart, 0, Math.Max(0, pcm.Length - 1));
        Loops = loops && pcm.Length > 0;
    }
}

/// <summary>
/// One instrument entry from EarthBound's SPC700 ARAM instrument table ($6E00, 6 bytes per entry).
/// </summary>
public readonly record struct SpcInstrument(byte SampleIndex, byte Adsr1, byte Adsr2, byte Gain, ushort PitchMultiplier);

/// <summary>
/// 8-voice SNES S-DSP / BRR synthesizer in pure .NET (32,000 Hz stereo 16-bit PCM). Loads any EarthBound song's
/// 64 KiB SPC700 ARAM via <see cref="SpcPackTable"/>, decodes its BRR sample directory ($6C00) and instrument table
/// ($6E00), and mixes 8 interpolated voices with looping and envelope decay.
/// </summary>
public sealed class SpcSynthesizer
{
    public const int SampleRate = 32000;
    public const int Voices = 8;
    public const int SampleDirAddress = 0x6C00;
    public const int InstrumentTableAddress = 0x6E00;
    public const int MaxSamples = 64;
    public const int MaxInstruments = 64;

    private enum EnvPhase { Attack, Decay, Sustain, Release }

    private sealed class Voice
    {
        public bool Active;
        public DecodedSample? Sample;
        public double Position;
        public double Step;
        public float LeftGain;
        public float RightGain;
        public float Envelope;
        public EnvPhase Phase;
        public float AttackStep;
        public float DecayMult;
        public float SustainLevel;
        public float SustainMult;
        public float ReleaseStep;
    }

    private readonly SpcPackTable _packs;
    private readonly DecodedSample?[] _samples = new DecodedSample?[MaxSamples];
    private readonly SpcInstrument[] _instruments = new SpcInstrument[MaxInstruments];
    private readonly Voice[] _voices = new Voice[Voices];
    private byte[] _aram = new byte[0x10000];
    private int _loadedSong = -1;

    public int LoadedSong => _loadedSong;
    public int LoadedSampleCount { get; private set; }
    public int LoadedInstrumentCount { get; private set; }
    public ReadOnlySpan<byte> Aram => _aram;

    public SpcSynthesizer(SpcPackTable packs)
    {
        _packs = packs;
        for (int i = 0; i < Voices; i++) _voices[i] = new Voice();
    }

    /// <summary>Loads song <paramref name="songId"/> (1–191): unpacks ARAM, decodes BRR samples and instruments.</summary>
    public bool LoadSong(int songId)
    {
        if (songId <= 0 || songId > SpcPackTable.SongCount) return false;
        _aram = _packs.BuildSpcRam(songId);
        _loadedSong = songId;
        StopAll();

        Array.Clear(_samples);
        LoadedSampleCount = 0;
        for (int i = 0; i < MaxSamples; i++)
        {
            int dirAt = SampleDirAddress + i * 4;
            ushort start = (ushort)(_aram[dirAt] | (_aram[dirAt + 1] << 8));
            ushort loop = (ushort)(_aram[dirAt + 2] | (_aram[dirAt + 3] << 8));
            if (start < 0x1000 || start >= 0xFFF0) continue;

            // Find end of BRR stream (9-byte blocks until bit 0 of header is set).
            int pos = start;
            bool loops = false;
            int blockCount = 0;
            while (pos + 9 <= _aram.Length && blockCount < 2048)
            {
                byte hdr = _aram[pos];
                pos += 9;
                blockCount++;
                if ((hdr & 1) != 0)
                {
                    loops = (hdr & 2) != 0;
                    break;
                }
            }
            if (blockCount == 0) continue;
            var pcm = SpcPackTable.DecodeBrr(_aram.AsSpan(start, pos - start));
            int loopSample = loop >= start ? ((loop - start) / 9) * 16 : 0;
            _samples[i] = new DecodedSample(pcm, loopSample, loops);
            LoadedSampleCount++;
        }

        LoadedInstrumentCount = 0;
        for (int i = 0; i < MaxInstruments; i++)
        {
            int at = InstrumentTableAddress + i * 6;
            byte sampleIdx = _aram[at];
            byte adsr1 = _aram[at + 1];
            byte adsr2 = _aram[at + 2];
            byte gain = _aram[at + 3];
            ushort mult = (ushort)((_aram[at + 4] << 8) | _aram[at + 5]);
            _instruments[i] = new SpcInstrument(sampleIdx, adsr1, adsr2, gain, mult);
            if (sampleIdx < MaxSamples && _samples[sampleIdx] != null) LoadedInstrumentCount++;
        }

        return LoadedSampleCount > 0;
    }

    /// <summary>Triggers instrument <paramref name="instrumentIndex"/> on voice <paramref name="voiceIndex"/> (0–7) at MIDI note <paramref name="midiNote"/>.</summary>
    public void NoteOn(int voiceIndex, int instrumentIndex, int midiNote, float volume = 0.5f, float pan = 0f)
    {
        if (voiceIndex < 0 || voiceIndex >= Voices) return;
        if (instrumentIndex < 0 || instrumentIndex >= MaxInstruments) return;
        var inst = _instruments[instrumentIndex];
        var sample = inst.SampleIndex < MaxSamples ? _samples[inst.SampleIndex] : null;
        if (sample == null || sample.Pcm.Length == 0) return;

        double mult = inst.PitchMultiplier == 0 ? 1.0 : inst.PitchMultiplier / 256.0;
        double semitones = midiNote - 60;
        double step = Math.Pow(2.0, semitones / 12.0) * mult;

        var v = _voices[voiceIndex];
        v.Sample = sample;
        v.Position = 0;
        v.Step = Math.Clamp(step, 0.05, 8.0);
        v.LeftGain = volume * Math.Clamp(1f - Math.Max(0f, pan), 0f, 1f);
        v.RightGain = volume * Math.Clamp(1f + Math.Min(0f, pan), 0f, 1f);

        // Decode SNES S-DSP ADSR1 (bit 7=enable, 6..4=DR, 3..0=AR) and ADSR2 (7..5=SL, 4..0=SR).
        bool adsrEnabled = (inst.Adsr1 & 0x80) != 0;
        if (adsrEnabled)
        {
            int ar = inst.Adsr1 & 0x0F;
            int dr = (inst.Adsr1 >> 4) & 0x07;
            int sl = (inst.Adsr2 >> 5) & 0x07;
            int sr = inst.Adsr2 & 0x1F;
            float attackSec = ar == 15 ? 0.001f : 0.002f * (1 << Math.Min(12, 14 - ar));
            float decaySec = 0.015f * (1 << Math.Min(8, 7 - dr));
            v.AttackStep = ar == 15 ? 1f : 1f / Math.Max(1f, attackSec * SampleRate);
            v.DecayMult = MathF.Exp(-1f / Math.Max(1f, decaySec * SampleRate));
            v.SustainLevel = (sl + 1) / 8f;
            v.SustainMult = sr == 0 ? 1f : MathF.Exp(-1f / Math.Max(1f, (0.04f * (32 - sr)) * SampleRate));
            v.Envelope = ar == 15 ? 1f : 0f;
            v.Phase = ar == 15 ? EnvPhase.Decay : EnvPhase.Attack;
        }
        else
        {
            v.Envelope = 1f;
            v.Phase = EnvPhase.Sustain;
            v.SustainMult = sample.Loops ? 0.99997f : 0.99999f;
        }
        v.ReleaseStep = 1f / (0.015f * SampleRate);
        v.Active = true;
    }

    public void NoteOff(int voiceIndex)
    {
        if (voiceIndex < 0 || voiceIndex >= Voices) return;
        _voices[voiceIndex].Phase = EnvPhase.Release;
    }

    public void StopAll()
    {
        foreach (var v in _voices) v.Active = false;
    }

    /// <summary>Mixes <paramref name="stereoInterleaved"/> (length = 2 × frames) of 16-bit stereo PCM at 32,000 Hz.</summary>
    public void Mix(Span<short> stereoInterleaved)
    {
        int frames = stereoInterleaved.Length / 2;
        for (int f = 0; f < frames; f++)
        {
            float left = 0f, right = 0f;
            for (int vi = 0; vi < Voices; vi++)
            {
                var v = _voices[vi];
                if (!v.Active || v.Sample == null) continue;
                var pcm = v.Sample.Pcm;
                int i0 = (int)v.Position;
                if (i0 >= pcm.Length)
                {
                    if (v.Sample.Loops)
                    {
                        v.Position = v.Sample.LoopStart;
                        i0 = v.Sample.LoopStart;
                    }
                    else
                    {
                        v.Active = false;
                        continue;
                    }
                }
                int i1 = i0 + 1 < pcm.Length ? i0 + 1 : (v.Sample.Loops ? v.Sample.LoopStart : i0);
                float frac = (float)(v.Position - i0);
                float s = (pcm[i0] + (pcm[i1] - pcm[i0]) * frac) * v.Envelope;
                left += s * v.LeftGain;
                right += s * v.RightGain;

                v.Position += v.Step;
                switch (v.Phase)
                {
                    case EnvPhase.Attack:
                        v.Envelope += v.AttackStep;
                        if (v.Envelope >= 1f) { v.Envelope = 1f; v.Phase = EnvPhase.Decay; }
                        break;
                    case EnvPhase.Decay:
                        v.Envelope *= v.DecayMult;
                        if (v.Envelope <= v.SustainLevel) { v.Envelope = v.SustainLevel; v.Phase = EnvPhase.Sustain; }
                        break;
                    case EnvPhase.Sustain:
                        v.Envelope *= v.SustainMult;
                        if (v.Envelope <= 0.001f) v.Active = false;
                        break;
                    case EnvPhase.Release:
                        v.Envelope -= v.ReleaseStep;
                        if (v.Envelope <= 0.001f) v.Active = false;
                        break;
                }
            }

            stereoInterleaved[f * 2] = (short)Math.Clamp((int)left, -32768, 32767);
            stereoInterleaved[f * 2 + 1] = (short)Math.Clamp((int)right, -32768, 32767);
        }
    }
}
