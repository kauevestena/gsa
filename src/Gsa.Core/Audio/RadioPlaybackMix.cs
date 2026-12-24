namespace Gsa.Core.Audio;

/// <summary>
/// Playback-only gain envelope; station changes occur at silence, with the
/// latest requested station winning if the listener changes stations rapidly.
/// Does not generate or modify any station's musical material.
/// </summary>
public sealed class RadioPlaybackMix
{
    private readonly float _gainStep;

    public RadioPlaybackMix(float sampleRate)
    {
        // A full-scale gain change takes 80 ms, regardless of buffer/frame size.
        _gainStep = 1f / (sampleRate * 0.08f);
    }

    public int Station { get; private set; }
    public float Gain { get; private set; }

    /// <summary>Advance by one audio frame; return true when the playing station changes.</summary>
    public bool Advance(int requestedStation, float volume)
    {
        var changing = Station != requestedStation;
        var target = changing || Station == 0 ? 0f : Math.Clamp(volume, 0f, 1f);

        if (MathF.Abs(target - Gain) <= _gainStep)
            Gain = target;
        else
            Gain += MathF.Sign(target - Gain) * _gainStep;

        if (!changing || Gain != 0f)
            return false;

        Station = requestedStation;
        return true;
    }
}
