// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Godot;
using Wol.Games.EarthBound.Audio;

namespace Wol.Games.EarthBound.Runtime;

/// <summary>
/// Live Godot audio host for EarthBound's retail SPC700 music: runs <see cref="NspcPlayer"/> over
/// <see cref="SpcSynthesizer"/> at 32,000 Hz stereo and feeds Godot's <see cref="AudioStreamGenerator"/>.
/// </summary>
public partial class RetailAudio : Node
{
    private AudioStreamPlayer _player = null!;
    private AudioStreamGeneratorPlayback? _playback;
    private SpcSynthesizer? _synth;
    private NspcPlayer? _nspc;
    private short[] _pcmBuffer = new short[2048];
    private const int MaxFramesPerTick = 1024;
    private int _currentSong = -1;
    private bool _monoMode;

    public override void _Ready()
    {
        var generator = new AudioStreamGenerator
        {
            MixRate = SpcSynthesizer.SampleRate,
            BufferLength = 0.1f,
        };
        _player = new AudioStreamPlayer { Stream = generator };
        AddChild(_player);
    }

    public float Volume { get; set; } = 1f;

    public bool MonoMode
    {
        get => _monoMode;
        set { _monoMode = value; if (_synth != null) _synth.MonoMode = value; }
    }

    public void PlaySong(int songId, bool forceRestart = false)
    {
        if ((!forceRestart && songId == _currentSong) || songId <= 0) return;
        var content = GetNodeOrNull<RetailContent>("/root/RetailContent");
        if (content == null || !content.Installed) return;

        if (_nspc == null)
        {
            _synth = new SpcSynthesizer(new SpcPackTable(content.Rom)) { MonoMode = _monoMode };
            _nspc = new NspcPlayer(_synth);
        }
        if (!_nspc.Play(songId)) return;

        _currentSong = songId;
        if (!_player.Playing)
        {
            _player.Play();
            _playback = _player.GetStreamPlayback() as AudioStreamGeneratorPlayback;
        }
    }

    public void PlaySfx(int sfxId)
    {
        if (sfxId <= 0) return;
        _nspc?.PlaySfx(sfxId);
    }

    public void Stop()
    {
        _currentSong = -1;
        _nspc?.Stop();
        if (_player.Playing) _player.Stop();
        _playback = null;
    }

    public override void _Process(double delta)
    {
        if (_nspc == null || !_nspc.IsPlaying || _playback == null) return;
        int available = _playback.GetFramesAvailable();
        if (available <= 0) return;

        int frames = Math.Min(available, MaxFramesPerTick);
        _nspc.Render(_pcmBuffer.AsSpan(0, frames * 2));
        float gain = Volume / 32768f;
        for (int i = 0; i < frames; i++)
            _playback.PushFrame(new Vector2(_pcmBuffer[i * 2] * gain, _pcmBuffer[i * 2 + 1] * gain));
    }
}
