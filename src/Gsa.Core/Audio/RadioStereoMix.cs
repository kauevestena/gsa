namespace Gsa.Core.Audio;

/// <summary>Distribute existing radio stems across stereo without adding material.</summary>
public static class RadioStereoMix
{
    private const float Width = 0.18f;
    private const float RadioLevel = 0.34f;

    public static (float Left, float Right) Apply(
        float bass, float lead, float kick, float hat, float musicGain, float rain)
    {
        // Mid stays equal to the previous mono mix. Bass, kick and rain stay centered.
        var mid = (bass + lead + kick + hat) * RadioLevel * musicGain + rain;
        var side = (lead - hat) * Width * RadioLevel * musicGain;
        return (Math.Clamp(mid + side, -0.95f, 0.95f),
                Math.Clamp(mid - side, -0.95f, 0.95f));
    }
}
