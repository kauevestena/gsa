using Gsa.Core.Audio;
using Xunit;

namespace Gsa.Core.Tests;

public sealed class RadioPlaybackMixTests
{
    [Fact]
    public void StationChangesOnlyAtSilenceAndFadesIn()
    {
        var mix = new RadioPlaybackMix(22050);
        Assert.True(mix.Advance(1, .45f));
        Assert.Equal(0f, mix.Gain);
        for (var i = 0; i < 2000; i++)
            mix.Advance(1, .45f);
        Assert.Equal(.45f, mix.Gain);

        var previousGain = mix.Gain;
        for (var i = 0; i < 2000 && mix.Station == 1; i++)
        {
            mix.Advance(2, .45f);
            Assert.InRange(mix.Gain, 0f, previousGain);
            previousGain = mix.Gain;
        }
        Assert.Equal(2, mix.Station);
        Assert.Equal(0f, mix.Gain);
        Assert.False(mix.Advance(2, .45f));
        Assert.InRange(mix.Gain, 0.0001f, 0.001f);

        for (var i = 0; i < 2000; i++)
            mix.Advance(2, .45f);
        Assert.Equal(.45f, mix.Gain);
    }

    [Fact]
    public void MutingAndRestoringDoesNotRetuneTheStation()
    {
        var mix = new RadioPlaybackMix(22050);
        mix.Advance(3, .45f);
        for (var i = 0; i < 2000; i++)
            mix.Advance(3, .45f);
        Assert.False(mix.Advance(3, 0f));
        Assert.InRange(mix.Gain, .44f, .45f);
        for (var i = 0; i < 2000; i++)
            Assert.False(mix.Advance(3, 0f));
        Assert.Equal(0f, mix.Gain);
        Assert.Equal(3, mix.Station);
        Assert.False(mix.Advance(3, .45f));
        Assert.InRange(mix.Gain, 0.0001f, 0.001f);
    }

    [Fact]
    public void RapidRetuningUsesLatestRequestAndOffReachesExactSilence()
    {
        var mix = new RadioPlaybackMix(22050);
        mix.Advance(1, 1f);
        for (var i = 0; i < 2000; i++)
            mix.Advance(1, 1f);

        mix.Advance(2, 1f);
        for (var i = 0; i < 2000; i++)
            mix.Advance(3, 1f);
        Assert.Equal(3, mix.Station);
        for (var i = 0; i < 4000; i++)
            mix.Advance(0, 1f);
        Assert.Equal(0, mix.Station);
        Assert.Equal(0f, mix.Gain);
    }
}
