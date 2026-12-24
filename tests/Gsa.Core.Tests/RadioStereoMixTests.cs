using Gsa.Core.Audio;
using Xunit;

namespace Gsa.Core.Tests;

public sealed class RadioStereoMixTests
{
    [Theory]
    [InlineData(0.42f, 0.24f, 0.35f, 0.14f, 1f, 0.035f)]
    [InlineData(-0.42f, 0.24f, -0.35f, 0.14f, 0.45f, -0.035f)]
    [InlineData(0.42f, -0.24f, 0.35f, -0.14f, 1f, 0f)]
    public void MonoAverageRetainsOriginalLevels(float bass, float lead, float kick, float hat, float gain, float rain)
    {
        var stereo = RadioStereoMix.Apply(bass, lead, kick, hat, gain, rain);
        var original = (bass + lead + kick + hat) * 0.34f * gain + rain;
        Assert.InRange(MathF.Abs((stereo.Left + stereo.Right) * 0.5f - original), 0f, 0.000001f);
    }

    [Fact]
    public void OnlyLeadAndHatWidenAndInOppositeDirections()
    {
        var centered = RadioStereoMix.Apply(.42f, 0f, .35f, 0f, 1f, .035f);
        Assert.Equal(centered.Left, centered.Right);

        var lead = RadioStereoMix.Apply(0f, .24f, 0f, 0f, 1f, 0f);
        var hat = RadioStereoMix.Apply(0f, 0f, 0f, .14f, 1f, 0f);
        Assert.True(lead.Left > lead.Right);
        Assert.True(hat.Right > hat.Left);
    }

    [Fact]
    public void MusicMuteLeavesCenteredRainAlone()
    {
        var stereo = RadioStereoMix.Apply(.42f, .24f, .35f, .14f, 0f, .035f);
        Assert.Equal(.035f, stereo.Left);
        Assert.Equal(.035f, stereo.Right);
        Assert.Equal((0f, 0f), RadioStereoMix.Apply(.42f, .24f, .35f, .14f, 0f, 0f));
    }

    [Fact]
    public void AllExistingStemExtremesRetainHeadroom()
    {
        foreach (var bass in new[] { -.42f, .42f })
        foreach (var lead in new[] { -.24f, .24f })
        foreach (var kick in new[] { -.35f, .35f })
        foreach (var hat in new[] { -.14f, .14f })
        foreach (var rain in new[] { -.035f, .035f })
        {
            var stereo = RadioStereoMix.Apply(bass, lead, kick, hat, 1f, rain);
            Assert.InRange(stereo.Left, -.45f, .45f);
            Assert.InRange(stereo.Right, -.45f, .45f);
            var original = (bass + lead + kick + hat) * .34f + rain;
            Assert.InRange(MathF.Abs((stereo.Left + stereo.Right) * .5f - original), 0f, .000001f);
        }
    }
}
