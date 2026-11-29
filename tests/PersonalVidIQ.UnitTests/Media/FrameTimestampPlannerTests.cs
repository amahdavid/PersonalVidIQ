using PersonalVidIQ.Application.Media;

namespace PersonalVidIQ.UnitTests.Media;

public sealed class FrameTimestampPlannerTests
{
    [Fact]
    public void Whole_video_skips_first_and_last_percent()
    {
        var plan = FrameTimestampPlanner.Plan(1000, 10, null, null);

        Assert.Equal(10, plan.Count);
        Assert.True(plan[0] >= 10);
        Assert.True(plan[^1] <= 990);
        var gaps = plan.Zip(plan.Skip(1), (a, b) => b - a).ToList();
        Assert.All(gaps, g => Assert.Equal(gaps[0], g, 1));
    }

    [Fact]
    public void Range_is_respected()
    {
        var plan = FrameTimestampPlanner.Plan(1000, 6, 0, 30);

        Assert.Equal(6, plan.Count);
        Assert.All(plan, t => Assert.InRange(t, 0, 30));
    }

    [Theory]
    [InlineData(1, 4)]
    [InlineData(10, 10)]
    [InlineData(99, 20)]
    public void Clamps_frames_to_4_to_20(int requested, int expected) =>
        Assert.Equal(expected, FrameTimestampPlanner.Plan(1000, requested, null, null).Count);

    [Fact]
    public void End_past_duration_is_clamped()
    {
        var plan = FrameTimestampPlanner.Plan(100, 5, 50, 500);

        Assert.All(plan, t => Assert.InRange(t, 50, 100));
    }
}
