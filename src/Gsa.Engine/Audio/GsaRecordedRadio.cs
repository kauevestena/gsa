using Gsa.Core.Audio;
using Godot;

namespace Gsa.Engine.Audio;

/// <summary>Original offline radio recordings. One player; station changes
/// occur only at zero gain. The procedural synthesizer remains an independent
/// fallback for builds without a recordings manifest and keeps rain/SFX.</summary>
public sealed class GsaRecordedRadio : IDisposable
{
    public const string ManifestPath = "res://radio/manifest.json";
    private const string LocalDirectory = "user://radio/";
    private const string PackagedDirectory = "res://radio/";
    private const int MaxTrackBytes = 32 * 1024 * 1024;
    private static readonly string[] Files = ["", "geodesia.ogg", "multicaminho.ogg", "onda.ogg"];
    private readonly AudioStreamPlayer _player;
    private readonly RadioPlaybackMix _mix = new(1000f);
    private double _fractionalTicks;
    private bool _disposed;
    private AudioStreamOggVorbis? _track;
    private readonly bool _allowOverride;

    public GsaRecordedRadio(Node parent, bool allowOverride = true)
    {
        _allowOverride = allowOverride;
        _player = new AudioStreamPlayer { Name = "RecordedRadioPlayer" };
        parent.AddChild(_player);
    }

    public void Step(double dt, int requestedStation, float volume)
    {
        if (_disposed || !double.IsFinite(dt) || dt <= 0) return;
        if (!float.IsFinite(volume)) volume = 0;
        _fractionalTicks += Math.Min(dt, .25) * 1000;
        var ticks = (int)_fractionalTicks;
        _fractionalTicks -= ticks;
        for (var i = 0; i < ticks; ++i)
        {
            if (!_mix.Advance(requestedStation, volume)) continue;
            _player.VolumeDb = -80;
            ClearTrack();
            if (_mix.Station != 0)
            {
                _track = SelectTrack(_mix.Station);
                _player.Stream = _track;
            }
        }

        if (_mix.Gain <= 0 || _mix.Station == 0 || _track is null)
        {
            _player.Stop();
            return;
        }

        _player.VolumeDb = Mathf.LinearToDb(_mix.Gain);
        if (!_player.Playing) _player.Play();
    }

    private AudioStreamOggVorbis? SelectTrack(int station)
    {
        if (station <= 0 || station >= Files.Length) return null;
        var local = LocalDirectory + Files[station];
        // A malformed existing override remains silent; do not silently
        // substitute another recording for something the listener selected.
        var track = _allowOverride && Godot.FileAccess.FileExists(local) ? LoadLocal(local) : LoadPackaged(station);
        if (track is null) return null;
        if (track.GetLength() <= 0)
        {
            track.Dispose();
            return null;
        }
        track.Loop = true;
        return track;
    }

    private static AudioStreamOggVorbis? LoadLocal(string path)
    {
        using var file = Godot.FileAccess.Open(path, Godot.FileAccess.ModeFlags.Read);
        if (file is null || file.GetLength() < 27 || file.GetLength() > MaxTrackBytes) return null;
        var data = file.GetBuffer((long)file.GetLength());
        if (data.Length < 27 || data[0] != (byte)'O' || data[1] != (byte)'g'
            || data[2] != (byte)'g' || data[3] != (byte)'S') return null;
        return AudioStreamOggVorbis.LoadFromBuffer(data);
    }

    private static AudioStreamOggVorbis? LoadPackaged(int station)
    {
        if (station <= 0 || station >= Files.Length) return null;
        var path = PackagedDirectory + Files[station];
        if (!ResourceLoader.Exists(path, "AudioStreamOggVorbis")) return null;
        // Each selection owns its imported stream. Do not retain cached
        // Godot resources or a second unmanaged duplicate at shutdown.
        return ResourceLoader.Load(path, "AudioStreamOggVorbis", ResourceLoader.CacheMode.Ignore) as AudioStreamOggVorbis;
    }

    private void ClearTrack()
    {
        _player.Stop();
        _player.Stream = null;
        _track?.Dispose();
        _track = null;
    }

    // Headless smoke probes exact imported resources, not native listening.
    public static void VerifyPackagedResources(Node parent)
    {
        if (!Godot.FileAccess.FileExists(ManifestPath)) throw new InvalidOperationException("Radio manifest missing.");
        double[] expected = [71.111111, 62.950816, 89.302313];
        for (var i = 1; i < Files.Length; ++i)
        {
            using var track = LoadPackaged(i);
            if (track is null || Math.Abs(track.GetLength() - expected[i - 1]) > .05)
                throw new InvalidOperationException($"Packaged radio recording {i} missing or wrong duration.");
        }

        GD.Print("GSA_ORIGINAL_PACKAGED_RADIO_ASSETS_PASS 3");

        // Exercise the same single-player switch/mute controller in the
        // disposable headless smoke, independently of personal overrides.
        using var radio = new GsaRecordedRadio(parent, allowOverride: false);
        for (var i = 1; i < Files.Length; ++i)
        {
            radio.Step(.2, i, .45f);
            if (radio._mix.Station != i || Math.Abs(radio._mix.Gain - .45f) > .0001
                || radio._track is not AudioStreamOggVorbis active || !active.Loop
                || Math.Abs(active.GetLength() - expected[i - 1]) > .05)
                throw new InvalidOperationException($"Recorded radio station {i} did not select its stream.");
        }
        radio.Step(.2, 3, 0f);
        if (radio._mix.Gain != 0f || radio._mix.Station != 3 || radio._player.Playing)
            throw new InvalidOperationException("Recorded radio mute altered the selected station or remained active.");
        radio.Step(.2, 0, .45f);
        if (radio._mix.Station != 0 || radio._player.Stream is not null || radio._player.Playing)
            throw new InvalidOperationException("Recorded radio Off did not release the current recording.");
        GD.Print("GSA_ORIGINAL_PACKAGED_RADIO_PLAYBACK_PASS 3");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (!GodotObject.IsInstanceValid(_player)) return;
        ClearTrack();
        _player.QueueFree();
    }
}
