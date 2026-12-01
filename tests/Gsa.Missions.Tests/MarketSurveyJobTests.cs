using Gsa.Core.Geometry;
using Gsa.Missions.Activities;
using Xunit;

namespace Gsa.Missions.Tests;

public sealed class MarketSurveyJobTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GuidedCourseAcceptsTwoDistinctAnglesAndPaysExactlyOnce(bool calm)
    {
        var job = new MarketSurveyJob(calm);
        job.Start();
        foreach (var facade in MarketSurveyJob.Facades)
        {
            Assert.Equal(facade.FirstStation, job.Waypoint);
            Assert.Equal(MarketShotResult.FirstAngle, Shoot(job, facade.FirstStation));
            Assert.Equal(facade.SecondStation, job.Waypoint);
            Assert.Equal(MarketShotResult.MoreParallax, Shoot(job, facade.FirstStation + facade.Outward * 3));
            Assert.Equal(MarketShotResult.Blocked, Shoot(job, facade.SecondStation, blocked: true));
            Assert.Equal(MarketShotResult.Surveyed, Shoot(job, facade.SecondStation));
        }
        Assert.Equal(MarketJobState.ReturnToVendor, job.State);
        Assert.Equal(3, job.Completed);
        Assert.False(job.TryDeliver(MarketSurveyJob.Vendor + new Vector3d(4, 0, 0)));
        Assert.True(job.TryDeliver(MarketSurveyJob.Vendor));
        Assert.Equal(MarketJobState.Paid, job.State);
        Assert.False(job.TryDeliver(MarketSurveyJob.Vendor));
        Assert.Equal(MarketShotResult.Inactive, job.Capture(MarketSurveyJob.Vendor, 0, false));
    }

    [Fact]
    public void CountdownStartsOnAcceptanceAndCalmPreservesTheSurveyAndTruck()
    {
        var timed = new MarketSurveyJob(false);
        timed.Step(600);
        Assert.Equal(0, timed.ElapsedSeconds);
        timed.Start();
        timed.Step(299);
        Assert.Equal(MarketJobState.Collecting, timed.State);
        timed.Step(1);
        Assert.Equal(MarketJobState.Expired, timed.State);
        timed.Start();
        Assert.Equal(MarketJobState.Expired, timed.State);
        Assert.False(timed.TryDeliver(MarketSurveyJob.Vendor));

        var calm = new MarketSurveyJob(true);
        calm.Start();
        calm.Step(600);
        var facade = MarketSurveyJob.Facades[0];
        Assert.Equal(MarketShotResult.FirstAngle, Shoot(calm, facade.FirstStation));
        calm.Step(MarketSurveyJob.TruckWaitSeconds);
        Assert.Equal(MarketSurveyJob.TruckStart, calm.TruckPosition);
        calm.Step(MarketSurveyJob.TruckExitSeconds / 2);
        Assert.True(calm.TruckPresent);
        Assert.Equal(10, calm.TruckPosition.X - MarketSurveyJob.TruckStart.X);
        calm.Step(MarketSurveyJob.TruckExitSeconds / 2);
        Assert.False(calm.TruckPresent);
        Assert.Equal(MarketJobState.Collecting, calm.State);
    }

    [Fact]
    public void FeedbackChecksRangeSideAndAimWithoutRecordingAFailedShot()
    {
        var job = new MarketSurveyJob(false);
        job.Start();
        var facade = MarketSurveyJob.Facades[0];
        Assert.Equal(MarketShotResult.OutOfRange, Shoot(job, facade.Target + facade.Outward * 35));
        Assert.Equal(MarketShotResult.WrongSide, Shoot(job, facade.Target - facade.Outward * 10));
        Assert.Equal(MarketShotResult.Aim, job.Capture(facade.FirstStation, Math.PI / 2, false));
        Assert.False(job.HasFirstAngle);
        Assert.Equal(0, job.Completed);
    }

    [Fact]
    public void AwningGuidesToThirdStationWhenNeitherDefaultHasEnoughParallax()
    {
        var job = new MarketSurveyJob(false);
        job.Start();
        var facade = MarketSurveyJob.Facades[0];
        var offMarker = MarketSurveyJob.Vendor + new Vector3d(4.414, 4.696, 0);
        Assert.Equal(MarketShotResult.FirstAngle, Shoot(job, offMarker));
        Assert.Equal(MarketShotResult.MoreParallax, Shoot(job, facade.FirstStation));
        Assert.Equal(MarketShotResult.MoreParallax, Shoot(job, facade.SecondStation));
        Assert.NotEqual(facade.FirstStation, job.Waypoint);
        Assert.NotEqual(facade.SecondStation, job.Waypoint);
        Assert.Equal(MarketShotResult.Surveyed, Shoot(job, job.Waypoint));
    }

    [Fact]
    public void StartingAtTheSecondProduceStationGuidesBackToTheFirst()
    {
        var job = new MarketSurveyJob(false);
        job.Start();
        var awning = MarketSurveyJob.Facades[0];
        Shoot(job, awning.FirstStation);
        Shoot(job, awning.SecondStation);
        var produce = MarketSurveyJob.Facades[1];
        Assert.Equal(MarketShotResult.FirstAngle, Shoot(job, produce.SecondStation));
        Assert.Equal(produce.FirstStation, job.Waypoint);
        Assert.Equal(MarketShotResult.MoreParallax, Shoot(job, produce.SecondStation));
        Assert.Equal(produce.FirstStation, job.Waypoint);
        Assert.Equal(MarketShotResult.Surveyed, Shoot(job, job.Waypoint));
    }

    private static MarketShotResult Shoot(MarketSurveyJob job, Vector3d station, bool blocked = false)
    {
        var target = job.ActiveFacade!.Value.Target;
        return job.Capture(station, Math.Atan2(target.Y - station.Y, target.X - station.X), blocked);
    }
}
