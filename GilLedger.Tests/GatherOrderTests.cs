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
        // Only what's still to gather counts: with the 3:00 node's all in your bags, it's the 10:00 one's.
        Assert.Equal(TimeSpan.FromSeconds(7 * 175), GatherOrder.Wait(step, At(3), needed: l => l.Item == 1));
    }

    private static RunLine Line(uint item, params int[] spawns) => new(item, 64, 64) { Timed = new TimedWindow(spawns, 120) };

    private static RunStep Step(string id, params RunLine[] lines) => new(id, RunStepKind.Gather, lines);

    [Fact]
    public void AUsedUpNodeWaitsForItsNextWindowWhileOthersGo()
    {
        // The run of 2026-12-23: Cochineal Pigment (6:00 and 18:00) stopped at 60 of 64 with its window still open.
        var steps = new[] { Step("s2", Line(2, 0, 12)), Step("s3", Line(3, 6, 18)), Step("s4", Line(4, 8, 20)), Step("s7", Line(7, 10, 22)), Craft("s8") };
        var states = new[] { StepState.Waiting, StepState.Running, StepState.Waiting, StepState.Waiting, StepState.Waiting };
        var nodes = new NodeWatch();
        var missing = steps[1].Lines;
        nodes.Begin();
        nodes.Count(3, 0, At(6));
        nodes.Count(3, 60, At(6).AddSeconds(100));
        var idle = At(6).AddSeconds(110);

        // Not at once: it may only be between two swings.
        Assert.Empty(nodes.UseUp(steps[1], missing, idle, idle.AddSeconds(10)));
        Assert.Null(GatherOrder.Meanwhile(steps, states, 1, idle.AddSeconds(10), nodes));
        Assert.Equal(missing, nodes.UseUp(steps[1], missing, idle, idle.AddSeconds(20)));

        // Used up: it opens next at 18:00, and the 8:00 node is the soonest meanwhile.
        var now = idle.AddSeconds(21);
        var next = nodes.Next(3, missing[0].Timed!, now);
        Assert.False(next.Open);
        Assert.Equal(At(18), next.OpensAt);
        Assert.Equal(2, GatherOrder.Meanwhile(steps, states, 1, now, nodes));
        // Begun again after a pause, with the window still open: likewise.
        nodes.Begin();
        Assert.Equal(2, GatherOrder.Soonest(steps, states, 1, now, nodes));
        // Marked once: nothing more to say about it.
        Assert.Empty(nodes.UseUp(steps[1], missing, idle, now));
        // And it's open again when its next window is.
        Assert.True(nodes.Next(3, missing[0].Timed!, At(18)).Open);
        Assert.Null(GatherOrder.Meanwhile(steps, states, 1, At(18), nodes));
    }

    [Fact]
    public void AUsedUpNodeIsStillKnownAfterAReload()
    {
        var step = Step("s3", Line(3, 6, 18));
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gl-" + System.Guid.NewGuid().ToString("N"));
        try
        {
            var (store, run) = (new RunStore(folder, (ex, _) => throw ex), System.Guid.NewGuid());
            NodeWatch Reloaded(NodeWatch before)
            {
                var record = new RunRecord();
                before.Save(record);
                store.Put(run, record);
                var after = new NodeWatch();
                after.Load(store.Get(run)!);
                after.Begin();
                return after;
            }

            // Gathered from, then reloaded before it was taken as used up: it still is, with nothing more gathered.
            var nodes = new NodeWatch();
            Assert.False(nodes.Count(3, 0, At(6)));
            Assert.True(nodes.Count(3, 4, At(6).AddSeconds(20)));
            Assert.False(nodes.Count(3, 8, At(6).AddSeconds(25)));
            nodes = Reloaded(nodes);
            nodes.Count(3, 8, At(6).AddSeconds(60));
            Assert.Single(nodes.UseUp(step, step.Lines, At(6).AddSeconds(60), At(6).AddSeconds(80)));

            // Reloaded once it was: it waits for the next window, not for something to gather.
            nodes = Reloaded(nodes);
            var next = nodes.Next(3, step.Lines[0].Timed!, At(6).AddSeconds(100));
            Assert.False(next.Open);
            Assert.Equal(At(18), next.OpensAt);

            // Another run knows nothing of it.
            nodes.Load(new RunRecord());
            Assert.True(nodes.Next(3, step.Lines[0].Timed!, At(6).AddSeconds(100)).Open);
        }
        finally
        {
            System.IO.Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void AClosedWindowSendsTheRunToAStepThatOpensSooner()
    {
        var steps = new[] { Step("s1", Line(1, 6, 18)), Step("s2", Line(2, 8, 20)), Step("s3", Line(3, 6, 18)) };
        var states = new[] { StepState.Running, StepState.Waiting, StepState.Waiting };
        Assert.Null(GatherOrder.Meanwhile(steps, states, 0, At(7)));
        Assert.Equal(1, GatherOrder.Meanwhile(steps, states, 0, At(8)));
        // The same wait isn't sooner: no going back and forth between two that open together.
        Assert.Null(GatherOrder.Meanwhile(new[] { steps[2], steps[0] }, new[] { StepState.Waiting, StepState.Running }, 1, At(9)));
        // Nor to a step already through, or past a craft.
        Assert.Null(GatherOrder.Meanwhile(steps, new[] { StepState.Running, StepState.Done, StepState.Waiting }, 0, At(8)));
        Assert.Null(GatherOrder.Meanwhile(new[] { steps[0], Craft("c"), steps[1] }, states, 0, At(8)));
    }

    [Fact]
    public void ANodeNothingCameFromIsNotUsedUp()
    {
        // Nothing gathered since it opened (your level, or your retainers counted): the run is to pause and say so.
        var step = Step("s1", Line(1, 6, 18));
        var nodes = new NodeWatch();
        nodes.Count(1, 10, At(6));
        Assert.Empty(nodes.UseUp(step, step.Lines, At(6), At(6).AddSeconds(90)));
        Assert.Equal(TimeSpan.FromSeconds(90), nodes.Idle(step.Lines, At(6), At(6).AddSeconds(90)));
        // Come in while the step was stopped (bought, or by hand): not gathered by it.
        nodes.Begin();
        nodes.Count(1, 40, At(6).AddSeconds(95));
        Assert.Empty(nodes.UseUp(step, step.Lines, At(6), At(6).AddSeconds(130)));
        // Gathered in the window before: says nothing about this one.
        nodes.Count(1, 50, At(7));
        Assert.Empty(nodes.UseUp(step, step.Lines, At(18), At(18).AddSeconds(90)));
        // A new run knows nothing of the last.
        nodes.Load(new RunRecord());
        Assert.Empty(nodes.UseUp(step, step.Lines, At(6), At(7).AddSeconds(30)));
    }

    [Fact]
    public void IdleTimeStartsWhenTheWindowOpens()
    {
        // Idle since 1:00 for the 6:00 window: at 6:00 it hasn't been idle at an open node yet.
        var step = Step("s1", Line(1, 6, 18));
        Assert.Equal(TimeSpan.FromSeconds(5), new NodeWatch().Idle(step.Lines, At(1), At(6).AddSeconds(5)));
    }

    [Fact]
    public void OneNodeCanHoldSeveralLines()
    {
        // The first line's all gathered and the node is used up: the second waits for the next window too.
        var step = Step("s1", Line(1, 6, 18), Line(2, 6, 18), Line(3, 8));
        var nodes = new NodeWatch();
        nodes.Count(1, 0, At(6));
        nodes.Count(1, 64, At(6).AddSeconds(60));
        var missing = step.Lines.Skip(1).ToList();
        Assert.Equal(new uint[] { 2 }, nodes.UseUp(step, missing, At(6).AddSeconds(70), At(6).AddSeconds(95)).Select(l => l.Item));
        // The third's window is still its own.
        Assert.Equal(At(8), nodes.Next(3, step.Lines[2].Timed!, At(7)).OpensAt);
        Assert.True(nodes.Next(3, step.Lines[2].Timed!, At(8)).Open);
    }
}
