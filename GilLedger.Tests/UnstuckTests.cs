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
}
