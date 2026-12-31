using System.Linq;
using System.Numerics;
using GilLedger.Core;
using Xunit;

namespace GilLedger.Tests;

public class UnstuckTests
{
    [Fact]
    public void AsideThreeTimesThenTheAetheryteThenGivesUp()
    {
        Assert.Equal(new[] { UnstuckMove.Aside, UnstuckMove.Aside, UnstuckMove.Aside, UnstuckMove.Teleport }, Enumerable.Range(1, 4).Select(n => Unstuck.Next(n, true)));
        Assert.Equal(UnstuckMove.GiveUp, Unstuck.Next(4, false));
    }

    [Fact]
    public void StepsAsideAreNeverTowardTheGoalAndDiffer()
    {
        var me = new Vector3(10, 5, -20);
        var to = new Vector3(110, 9, 40);
        var spots = Enumerable.Range(1, 3).Select(n => Unstuck.Spot(me, to, n)).ToArray();
        foreach (var s in spots)
        {
            Assert.Equal(Unstuck.AsideYalms, Vector3.Distance(me, s), 2);
            Assert.Equal(me.Y, s.Y);
            Assert.True(Vector3.Dot(s - me, to - me) < 0);
        }
        Assert.True(Vector3.Distance(spots[0], spots[1]) > 3 && Vector3.Distance(spots[1], spots[2]) > 3 && Vector3.Distance(spots[0], spots[2]) > 3);
    }

    [Fact]
    public void RightAboveTheGoalStillGivesASpot() =>
        Assert.Equal(Unstuck.AsideYalms, Vector3.Distance(Vector3.Zero, Unstuck.Spot(Vector3.Zero, new Vector3(0, 3, 0), 1)), 2);

    private static readonly DateTime Start = new(2026, 12, 31, 18, 0, 0, DateTimeKind.Utc);

    /// <summary>Looks 60 times a second: when it first counts as stuck, in seconds (null: never).</summary>
    private static double? StuckAt(double seconds, Func<double, Vector3?> me, Func<double, bool> walking, Func<double, bool>? ended = null)
    {
        var watch = new StillWatch();
        watch.Begin(Start, me(0) ?? Vector3.Zero);
        for (var t = 0.0; t <= seconds; t += 1 / 60.0)
        {
            watch.Look(Start.AddSeconds(t), me(t), walking(t));
            if (watch.Stuck(TimeSpan.FromSeconds(6), ended?.Invoke(t) == true)) return t;
        }
        return null;
    }

    [Fact]
    public void WalkingWithoutMovingIsStuckAfterSixSeconds() =>
        Assert.Equal(6, StuckAt(60, _ => Vector3.Zero, _ => true)!.Value, 0.1);

    [Fact]
    public void StoppingToWorkTheWayOutAgainDoesntBeginTheTimeAgain() =>
        // MappingTheRealm: 1.5 s against a wall, 0.3 s working out the way, over and over.
        Assert.Equal(6 + 4 * 0.3, StuckAt(60, _ => Vector3.Zero, t => t % 1.8 < 1.5)!.Value, 0.4);

    [Fact]
    public void AWalkEndedWhileStandingStillIsStuck()
    {
        // Ended at the fourth time, before six seconds were up.
        Assert.Equal(5.4, StuckAt(60, _ => Vector3.Zero, t => t < 5.4 && t % 1.8 < 1.2, t => t >= 5.4)!.Value, 0.1);
        // Ended where the floor does, having walked there: no way through, but not stuck.
        Assert.Null(StuckAt(60, t => new Vector3((float)Math.Min(t, 5) * 6, 0, 0), t => t < 5, t => t >= 5));
        // No way found at all: not stuck either.
        Assert.Null(StuckAt(60, _ => Vector3.Zero, _ => false, _ => true));
    }

    [Fact]
    public void MovingOrWorkingOutALongWayIsntStuck()
    {
        Assert.Null(StuckAt(120, t => new Vector3((float)t * 0.3f, 0, 0), _ => true));
        Assert.Null(StuckAt(120, _ => Vector3.Zero, _ => false));
        // Nothing known of where you are (a loading screen).
        Assert.Null(StuckAt(120, _ => null, _ => true));
    }
}
