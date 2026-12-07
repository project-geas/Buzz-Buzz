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
    private NspcPlayer? _nspc;
    private short[] _pcmBuffer = new short[2048];
    private Vector2[] _frameBuffer = new Vector2[1024];
    private int _currentSong = -1;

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

    public void PlaySong(int songId)
    {
        if (songId == _currentSong || songId <= 0) return;
        var content = GetNodeOrNull<RetailContent>("/root/RetailContent");
        if (content == null || !content.Installed) return;

        _nspc ??= new NspcPlayer(new SpcSynthesizer(new SpcPackTable(content.Rom)));
        if (!_nspc.Play(songId)) return;

        _currentSong = songId;
        if (!_player.Playing)
        {
            _player.Play();
            _playback = _player.GetStreamPlayback() as AudioStreamGeneratorPlayback;
        }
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

        int frames = Math.Min(available, _frameBuffer.Length);
        _nspc.Render(_pcmBuffer.AsSpan(0, frames * 2));
        for (int i = 0; i < frames; i++)
            _frameBuffer[i] = new Vector2(_pcmBuffer[i * 2] / 32768f, _pcmBuffer[i * 2 + 1] / 32768f);

        if (frames == _frameBuffer.Length) _playback.PushBuffer(_frameBuffer);
        else
        {
            var slice = new Vector2[frames];
            Array.Copy(_frameBuffer, slice, frames);
            _playback.PushBuffer(slice);
        }
    }
}
