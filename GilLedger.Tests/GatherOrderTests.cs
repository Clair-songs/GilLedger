using GilLedger.Core;
using Xunit;

namespace GilLedger.Tests;

public class GatherOrderTests
{
    /// <summary>The real time when Eorzea's clock shows this hour (Eorzea time starts with 1970, an Eorzea hour is 175 s).</summary>
    private static DateTime At(int etHour) => DateTime.UnixEpoch.AddSeconds(etHour * 175);

    private static RunStep Gather(string id, params int[] spawns) =>
        new(id, RunStepKind.Gather, new[] { new RunLine(1, 5, 5) { Timed = spawns.Length > 0 ? new TimedWindow(spawns, 120) : null } });

    private static RunStep Craft(string id) => new(id, RunStepKind.Craft, new[] { new RunLine(2, 1, 1) }) { Recipe = 1, Crafts = 1 };

    private static StepState[] Waiting(int n) => Enumerable.Repeat(StepState.Waiting, n).ToArray();

    [Fact]
    public void TheNodeThatOpensSoonestGoesFirst()
    {
        var steps = new[] { Gather("s1", 10), Gather("s2", 2), Craft("s3") };
        // At 1:00 ET the 2:00 node opens in an hour, the 10:00 one in nine.
        Assert.Equal(1, GatherOrder.Soonest(steps, Waiting(3), 0, At(1)));
        // At 9:00 ET it's the other way round.
        Assert.Equal(0, GatherOrder.Soonest(steps, Waiting(3), 0, At(9)));
    }

    [Fact]
    public void APassedOverStepComesBackBeforeTheCrafts()
    {
        var steps = new[] { Gather("s1", 10), Gather("s2", 2), Craft("s3") };
        Assert.Equal(0, GatherOrder.After(steps, new[] { StepState.Waiting, StepState.Done, StepState.Waiting }, 1));
        Assert.Equal(2, GatherOrder.After(steps, new[] { StepState.Done, StepState.Done, StepState.Waiting }, 0));
        Assert.Equal(-1, GatherOrder.After(steps, new[] { StepState.Done, StepState.Done, StepState.Done }, 2));
    }

    [Fact]
    public void AnOpenOrUntimedStepKeepsItsPlace()
    {
        // Untimed is open now: nothing opens sooner.
        Assert.Equal(0, GatherOrder.Soonest(new[] { Gather("s1"), Gather("s2", 2) }, Waiting(2), 0, At(2)));
        // Both open now: the order stays.
        Assert.Equal(0, GatherOrder.Soonest(new[] { Gather("s1", 2), Gather("s2", 2) }, Waiting(2), 0, At(2)));
        // A step already through isn't picked again.
        Assert.Equal(0, GatherOrder.Soonest(new[] { Gather("s1", 10), Gather("s2", 2) }, new[] { StepState.Waiting, StepState.Done }, 0, At(1)));
    }

    [Fact]
    public void OnlyGatherStepsInARowAreReordered()
    {
        // A craft between them: the gather step after it isn't taken before the craft.
        var steps = new[] { Gather("s1", 10), Craft("s2"), Gather("s3", 2) };
        Assert.Equal(0, GatherOrder.Soonest(steps, Waiting(3), 0, At(1)));
        // A step that isn't a gather step is begun as it is.
        Assert.Equal(1, GatherOrder.Soonest(steps, Waiting(3), 1, At(1)));
        Assert.Equal(2, GatherOrder.After(steps, new[] { StepState.Done, StepState.Done, StepState.Waiting }, 1));
    }

    [Fact]
    public void TheWaitIsTheSoonestOfAStepsNodes()
    {
        var step = new RunStep("s1", RunStepKind.Gather, new[]
        {
            new RunLine(1, 5, 5) { Timed = new TimedWindow(new[] { 10 }, 120) },
            new RunLine(2, 5, 5) { Timed = new TimedWindow(new[] { 3 }, 120) },
        });
        Assert.Equal(TimeSpan.FromSeconds(2 * 175), GatherOrder.Wait(step, At(1)));
        Assert.Equal(TimeSpan.Zero, GatherOrder.Wait(step, At(3)));
    }
}
