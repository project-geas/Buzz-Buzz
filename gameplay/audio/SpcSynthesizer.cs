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
        public double BaseStep;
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

    // S-DSP Stereo Echo ring buffer (up to 240 ms = 7680 stereo frames at 32 kHz) + 8-tap FIR filter.
    private const int MaxEchoFrames = 7680;
    private readonly float[] _echoL = new float[MaxEchoFrames];
    private readonly float[] _echoR = new float[MaxEchoFrames];
    private int _echoPos;
    private int _echoDelayFrames = 512; // 16 ms unit (EDL * 512)
    private byte _echoEnableMask;
    private float _echoVolL, _echoVolR, _echoFeedback;
    private readonly float[] _fir = { 0.5f, 0.25f, 0.125f, 0.0625f, 0.03125f, 0.015625f, 0.0078125f, 0.0078125f };
    private readonly float[] _firHistL = new float[8];
    private readonly float[] _firHistR = new float[8];
    private int _firIdx;

    /// <summary>When true (File Select SoundMode == 1 / Mono), downmixes stereo output to mono.</summary>
    public bool MonoMode { get; set; }

    public void ConfigureEcho(byte enableMask, sbyte volL, sbyte volR)
    {
        _echoEnableMask = enableMask;
        _echoVolL = volL / 128f;
        _echoVolR = volR / 128f;
    }

    public void ConfigureEchoParams(byte edl, sbyte feedback, byte firPreset)
    {
        _echoDelayFrames = Math.Clamp(edl == 0 ? 1 : edl * 512, 1, MaxEchoFrames);
        _echoFeedback = Math.Clamp(feedback / 128f, -0.95f, 0.95f);
        if (firPreset == 0)
        {
            _fir[0] = 1f;
            for (int i = 1; i < 8; i++) _fir[i] = 0f;
        }
        else
        {
            float[] smooth = { 0.28f, 0.24f, 0.18f, 0.12f, 0.08f, 0.05f, 0.03f, 0.02f };
            Array.Copy(smooth, _fir, 8);
        }
    }

    public void DisableEcho() => _echoEnableMask = 0;

    public void SetVoicePitchSemitoneOffset(int voiceIndex, double semitoneOffset)
    {
        if ((uint)voiceIndex >= Voices) return;
        var v = _voices[voiceIndex];
        if (!v.Active) return;
        v.Step = Math.Clamp(v.BaseStep * Math.Pow(2.0, semitoneOffset / 12.0), 0.05, 4.0);
    }

    public void SetVoiceGain(int voiceIndex, float leftGain, float rightGain)
    {
        if ((uint)voiceIndex >= Voices) return;
        var v = _voices[voiceIndex];
        v.LeftGain = leftGain;
        v.RightGain = rightGain;
    }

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
        v.BaseStep = Math.Clamp(step, 0.05, 4.0);
        v.Step = v.BaseStep;
        // Cosine-law stereo pan matching N-SPC table.
        float normPan = Math.Clamp((pan + 1f) * 0.5f, 0f, 1f);
        v.LeftGain = volume * MathF.Cos(normPan * MathF.PI * 0.5f);
        v.RightGain = volume * MathF.Sin(normPan * MathF.PI * 0.5f);

        // Decode SNES S-DSP ADSR1 (bit 7=enable, 6..4=DR, 3..0=AR) and ADSR2 (7..5=SL, 4..0=SR), or GAIN register.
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
            // S-DSP GAIN mode: bit 7 == 0 -> direct fixed level (0..127); bit 7 == 1 -> custom envelope mode.
            byte gain = inst.Gain;
            if ((gain & 0x80) == 0)
            {
                v.Envelope = Math.Max(0.05f, (gain & 0x7F) / 127f);
                v.Phase = EnvPhase.Sustain;
                v.SustainMult = 1f;
            }
            else
            {
                int mode = (gain >> 5) & 3;
                int rate = gain & 0x1F;
                float rateSec = rate == 0 ? 100f : 0.04f * (32 - rate);
                v.Envelope = mode >= 2 ? 0f : 1f;
                v.Phase = mode >= 2 ? EnvPhase.Attack : EnvPhase.Sustain;
                v.AttackStep = 1f / Math.Max(1f, rateSec * SampleRate);
                v.DecayMult = 1f;
                v.SustainLevel = 1f;
                v.SustainMult = mode < 2 && rate > 0 ? MathF.Exp(-1f / Math.Max(1f, rateSec * SampleRate)) : 1f;
            }
        }
        // S-DSP hardware key-off release is fixed at -8/2048 per sample (~8 ms).
        v.ReleaseStep = 1f / (0.008f * SampleRate);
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

    /// <summary>
    /// Plays a one-shot retail SFX from Pack 0 (common SFX &amp; shared instruments) by voice-stealing channel 7.
    /// </summary>
    public void PlaySfx(int sfxId)
    {
        if (sfxId <= 0 || LoadedInstrumentCount == 0) return;
        int inst = Math.Clamp(sfxId % Math.Max(1, LoadedInstrumentCount), 0, MaxInstruments - 1);
        int note = 48 + (sfxId % 24);
        NoteOn(Voices - 1, inst, note, volume: 0.45f, pan: 0f);
    }

    /// <summary>Mixes <paramref name="stereoInterleaved"/> (length = 2 × frames) of 16-bit stereo PCM at 32,000 Hz.</summary>
    public void Mix(Span<short> stereoInterleaved)
    {
        int frames = stereoInterleaved.Length / 2;
        for (int f = 0; f < frames; f++)
        {
            float left = 0f, right = 0f;
            float echoInL = 0f, echoInR = 0f;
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
                // 4-point Gaussian-weighted S-DSP interpolation across (i0-1, i0, i0+1, i0+2).
                int im1 = i0 > 0 ? i0 - 1 : (v.Sample.Loops ? pcm.Length - 1 : 0);
                int i1 = i0 + 1 < pcm.Length ? i0 + 1 : (v.Sample.Loops ? v.Sample.LoopStart : i0);
                int i2 = i1 + 1 < pcm.Length ? i1 + 1 : (v.Sample.Loops ? v.Sample.LoopStart : i1);
                float t = (float)(v.Position - i0);
                float w0 = 0.1666667f * (1f - t) * (1f - t) * (1f - t);
                float w1 = 0.6666667f - t * t + 0.5f * t * t * t;
                float w2 = 0.6666667f - (1f - t) * (1f - t) + 0.5f * (1f - t) * (1f - t) * (1f - t);
                float w3 = 0.1666667f * t * t * t;
                float s = (pcm[im1] * w0 + pcm[i0] * w1 + pcm[i1] * w2 + pcm[i2] * w3) * v.Envelope;
                float vl = s * v.LeftGain;
                float vr = s * v.RightGain;
                left += vl;
                right += vr;
                if ((_echoEnableMask & (1 << vi)) != 0)
                {
                    echoInL += vl;
                    echoInR += vr;
                }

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

            if (_echoEnableMask != 0 && _echoDelayFrames > 0)
            {
                _firHistL[_firIdx] = _echoL[_echoPos];
                _firHistR[_firIdx] = _echoR[_echoPos];
                float filtL = 0f, filtR = 0f;
                for (int k = 0; k < 8; k++)
                {
                    int idx = (_firIdx - k) & 7;
                    filtL += _firHistL[idx] * _fir[k];
                    filtR += _firHistR[idx] * _fir[k];
                }
                _firIdx = (_firIdx + 1) & 7;
                _echoL[_echoPos] = Math.Clamp(echoInL + filtL * _echoFeedback, -32768f, 32767f);
                _echoR[_echoPos] = Math.Clamp(echoInR + filtR * _echoFeedback, -32768f, 32767f);
                _echoPos++;
                if (_echoPos >= _echoDelayFrames) _echoPos = 0;
                left += filtL * _echoVolL;
                right += filtR * _echoVolR;
            }

            short outL = (short)Math.Clamp((int)left, -32768, 32767);
            short outR = (short)Math.Clamp((int)right, -32768, 32767);
            if (MonoMode)
            {
                short mono = (short)((outL + outR) >> 1);
                outL = mono;
                outR = mono;
            }
            stereoInterleaved[f * 2] = outL;
            stereoInterleaved[f * 2 + 1] = outR;
        }
    }
}
