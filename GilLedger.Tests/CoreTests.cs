using System.Net;
using System.Text.Json.Nodes;
using GilLedger.Core;
using GilLedger.Session;
using Xunit;

namespace GilLedger.Tests;

public class StepMathTests
{
    private static readonly RunLine Gather = new(43976, 280, 300);

    [Fact]
    public void TheSameItemFromTwoPlacesAddsUpInTheOrderTaken()
    {
        // 5 in the bags, then 10 from Ann and 4 from Bea as the site counts them; Bea is gone to first.
        var ann = new RunLine(1, 10, 15) { Retainer = "Ann" };
        var bea = new RunLine(1, 4, 19) { Retainer = "Bea" };
        var other = new RunLine(2, 3, 3) { Retainer = "Bea" };
        var lines = StepMath.InOrder(new[] { bea, other, ann });
        Assert.Equal(new[] { 9, 3, 19 }, lines.Select(l => l.Need));
        Assert.Equal("Bea", lines[0].Retainer);
        // In the site's own order nothing changes.
        Assert.Equal(new[] { 15, 19 }, StepMath.InOrder(new[] { ann, bea }).Select(l => l.Need));
    }

    [Fact]
    public void CountsUpToTheNeed()
    {
        // The step started with 20 in the bags (need 300 less amount 280).
        Assert.Equal(0, StepMath.Done(RunStepKind.Gather, Gather, 20));
        Assert.Equal(112, StepMath.Done(RunStepKind.Gather, Gather, 132));
        Assert.Equal(280, StepMath.Done(RunStepKind.Gather, Gather, 400));
        Assert.Equal(0, StepMath.Done(RunStepKind.Gather, Gather, 0));
        Assert.Equal(168, StepMath.Missing(RunStepKind.Gather, Gather, 132));
        Assert.False(StepMath.LineDone(RunStepKind.Gather, Gather, 299));
        Assert.True(StepMath.LineDone(RunStepKind.Gather, Gather, 300));
    }

    [Fact]
    public void EntrustCountsDownToWhatsLeft()
    {
        // 60 to entrust, none left in the bags after.
        var line = new RunLine(44162, 60, 0, true);
        Assert.Equal(0, StepMath.Done(RunStepKind.Entrust, line, 60));
        Assert.Equal(25, StepMath.Done(RunStepKind.Entrust, line, 35));
        Assert.Equal(35, StepMath.Missing(RunStepKind.Entrust, line, 35));
        Assert.True(StepMath.LineDone(RunStepKind.Entrust, line, 0));
        // 5 kept back: done at 5.
        var keep = new RunLine(1, 10, 5);
        Assert.True(StepMath.LineDone(RunStepKind.Entrust, keep, 5));
        Assert.Equal(10, StepMath.Done(RunStepKind.Entrust, keep, 5));
    }

    [Fact]
    public void ProgressAddsTheLines()
    {
        var step = new RunStep("s1", RunStepKind.Market, new[] { new RunLine(1, 10, 10), new RunLine(2, 5, 8) });
        var have = new Dictionary<uint, int> { [1] = 4, [2] = 8 };
        Assert.Equal((9, 15), StepMath.Progress(step, l => have[l.Item]));
        Assert.False(StepMath.StepDone(step, l => have[l.Item]));
        have[1] = 10;
        Assert.True(StepMath.StepDone(step, l => have[l.Item]));
    }

    [Fact]
    public void CraftsLeftFollowTheYield()
    {
        // 14 crafts making 42: 3 each.
        var craft = new RunStep("s6", RunStepKind.Craft, new[] { new RunLine(43900, 42, 50) }) { Recipe = 35500, Crafts = 14 };
        Assert.Equal(3, StepMath.Yield(craft));
        Assert.Equal(14, StepMath.CraftsLeft(craft, 8));
        Assert.Equal(4, StepMath.CraftsLeft(craft, 40));
        Assert.Equal(0, StepMath.CraftsLeft(craft, 50));
        // Never more than planned, even when something went missing.
        Assert.Equal(14, StepMath.CraftsLeft(craft, 0));
        var none = new RunStep("x", RunStepKind.Craft, new[] { new RunLine(1, 0, 0) }) { Crafts = 0 };
        Assert.Equal(1, StepMath.Yield(none));
    }

    [Fact]
    public void NextStepPassesWhatsThrough()
    {
        var states = new[] { StepState.Done, StepState.Skipped, StepState.Failed, StepState.Waiting };
        Assert.Equal(3, StepMath.NextStep(states));
        Assert.Equal(3, StepMath.NextStep(states, 3));
        Assert.Equal(-1, StepMath.NextStep(states, 4));
        Assert.Equal(-1, StepMath.NextStep(new[] { StepState.Done }));
    }

    [Fact]
    public void LabelsAndWho()
    {
        var step = new RunStep("s4", RunStepKind.Gather, new[] { new RunLine(1, 1, 1), new RunLine(2, 1, 1) });
        Assert.Equal("Gather Ore and 1 more", StepMath.Label(step, id => id == 1 ? "Ore" : "Log"));
        Assert.Equal(HelperNames.GatherBuddy, StepMath.By(RunStepKind.Gather));
        Assert.Equal(HelperNames.Artisan, StepMath.By(RunStepKind.Craft));
        Assert.Equal(HelperNames.Ledger, StepMath.By(RunStepKind.Withdraw));
    }

    [Fact]
    public void InboxPutsLaterLast()
    {
        var a = (Id: Guid.NewGuid(), At: new DateTime(2026, 11, 1));
        var b = (Id: Guid.NewGuid(), At: new DateTime(2026, 11, 2));
        var c = (Id: Guid.NewGuid(), At: new DateTime(2026, 11, 3));
        var order = RunOrder.Inbox(new[] { c, a, b }, r => r.Id, r => r.At, new[] { a.Id });
        Assert.Equal(new[] { b.Id, c.Id, a.Id }, order.Select(r => r.Id));
        var twice = RunOrder.Inbox(new[] { c, a, b }, r => r.Id, r => r.At, new[] { c.Id, a.Id });
        Assert.Equal(new[] { b.Id, c.Id, a.Id }, twice.Select(r => r.Id));
    }

    [Fact]
    public void TheLogKeepsTheNewestFirst()
    {
        var log = new RunLog();
        var t = new DateTime(2026, 11, 4, 8, 0, 0, DateTimeKind.Utc);
        log.Add(t, "A", "one");
        log.Add(t.AddSeconds(1), "A", "two");
        log.Add(t.AddSeconds(2), "A", "two");
        Assert.Equal(new[] { "two", "one" }, log.Lines.Select(l => l.Text));
        for (var i = 0; i < RunLog.Keep + 10; i++) log.Add(t.AddMinutes(i + 1), "B", $"n{i}");
        Assert.Equal(RunLog.Keep, log.Lines.Count);
        Assert.Equal($"n{RunLog.Keep + 9}", log.Lines[0].Text);
    }
}

public class MarketRuleTests
{
    [Fact]
    public void ASmallerStackGoesFirstWhenFewAreWanted()
    {
        // 2 wanted: 3 at 182 (546 with tax for 2) before 9 at 181 (1,710 for the same 2), as seen at any price.
        var three = MarketRule.CostPerWanted(182, 3, 0, 2);
        var nine = MarketRule.CostPerWanted(181, 9, 0, 2);
        Assert.True(three < nine);
        Assert.Equal(MarketRule.Cost(182, 3, 0) / 2.0, three);
        // Enough wanted for both: the price each decides.
        Assert.True(MarketRule.CostPerWanted(181, 9, 0, 20) < MarketRule.CostPerWanted(182, 3, 0, 20));
        // One of 1 brings as much as it costs.
        Assert.Equal(MarketRule.Cost(190, 1, 0), MarketRule.CostPerWanted(190, 1, 0, 2));
    }

    [Fact]
    public void CostAddsTheTax()
    {
        Assert.Equal(1050, MarketRule.Cost(100, 10, 0));
        Assert.Equal(1020, MarketRule.Cost(100, 10, 20));
        Assert.Equal(12075, MarketRule.LineBudget(10, 1150));
        Assert.Equal(0, MarketRule.LineBudget(0, 1150));
    }

    [Fact]
    public void BuysOnlyAtOrUnderTheLinesPrice()
    {
        Assert.Null(MarketRule.WhyNot(1150, 5, 0, 1150, 10, 100_000, 100_000, 100_000));
        Assert.Contains("the run allows", MarketRule.WhyNot(1151, 5, 0, 1150, 10, 100_000, 100_000, 100_000));
        // At any price: no price of the run's own; your gil still stops it.
        Assert.Null(MarketRule.WhyNot(3_000_000, 1, 0, MarketRule.NoLimit, 1, MarketRule.NoLimit, MarketRule.NoLimit, 10_000_000));
        Assert.Contains("more than you have", MarketRule.WhyNot(3_000_000, 1, 0, MarketRule.NoLimit, 1, MarketRule.NoLimit, MarketRule.NoLimit, 1_000_000));
        Assert.Contains("left for this line", MarketRule.WhyNot(1000, 99, 0, 1150, 10, 20_000, 1_000_000, 1_000_000));
        Assert.Contains("gil agreed", MarketRule.WhyNot(1000, 5, 0, 1150, 10, 100_000, 5000, 100_000));
        Assert.Contains("market ceiling", MarketRule.WhyNot(1000, 5, 0, 1150, 10, 100_000, 5000, 100_000, byCeiling: true));
        Assert.Contains("gil agreed for food and medicine", MarketRule.WhyNot(1000, 5, 0, 1150, 10, 100_000, 5000, 100_000, food: true));
        Assert.Contains("more than you have", MarketRule.WhyNot(1000, 5, 0, 1150, 10, 100_000, 100_000, 4000));
        Assert.Equal("enough already", MarketRule.WhyNot(1000, 5, 0, 1150, 0, 100_000, 100_000, 100_000));
        // HQ only when the line asks for it.
        Assert.NotNull(MarketRule.WhyNot(1000, 5, 0, 1150, 10, 100_000, 100_000, 100_000, hqWanted: true, hq: false));
        Assert.Null(MarketRule.WhyNot(1000, 5, 0, 1150, 10, 100_000, 100_000, 100_000, hqWanted: false, hq: true));
    }

    [Fact]
    public void WhatsLeftToSpend()
    {
        Assert.Equal(30_000, MarketRule.MarketLeft(52_000, 22_000, 0, 10_000));
        Assert.Equal(5_000, MarketRule.MarketLeft(52_000, 22_000, 15_000, 10_000));
        Assert.Equal(0, MarketRule.MarketLeft(10_000, 22_000, 0, 0));
        Assert.False(MarketRule.ByCeiling(52_000, 22_000, 0, 10_000));
        Assert.True(MarketRule.ByCeiling(52_000, 22_000, 15_000, 10_000));
        Assert.False(MarketRule.ByCeiling(52_000, 22_000, 100_000, 10_000));
        Assert.True(MarketRule.ByCeiling(long.MaxValue / 4, 22_000, 100_000, 10_000));
        Assert.Null(MarketRule.VendorWhyNot(120, 20, 52_000, 0, 10_000));
        Assert.NotNull(MarketRule.VendorWhyNot(120, 20, 2_000, 0, 10_000));
        Assert.NotNull(MarketRule.VendorWhyNot(120, 20, 52_000, 0, 1_000));
    }

    [Fact]
    public void TheBoardsQuestionMustNameTheListing()
    {
        Assert.True(MarketRule.BoardQuestionMatches("Purchase 1 Cieldalaes planter for 7,229 gil (344 fee included)?", 1, 7229, 6885));
        Assert.True(MarketRule.BoardQuestionMatches("Purchase 20 ore for 4,200 gil (200 fee included)?", 20, 4200, 4000));
        Assert.False(MarketRule.BoardQuestionMatches("Purchase 20 ore for 10,500 gil (500 fee included)?", 1, 525, 500));
        Assert.False(MarketRule.BoardQuestionMatches("Purchase 3 ore for 4,200 gil?", 20, 4200, 4000));
        Assert.False(MarketRule.BoardQuestionMatches(null, 1, 100, 95));
    }

    [Fact]
    public void TheShopsQuestionMustNameTheItemAndPrice()
    {
        Assert.True(MarketRule.QuestionMatches("Purchase 3 lumps of beeswax for 360 gil?", 120, 3, 360));
        Assert.False(MarketRule.QuestionMatches("Purchase 3 lumps of beeswax for 999 gil?", 120, 3, 360));
        Assert.True(MarketRule.MentionsItem("Purchase 3 lumps of beeswax for 360 gil?", "Beeswax"));
        Assert.False(MarketRule.MentionsItem("Purchase 3 maple logs for 360 gil?", "Beeswax"));
        Assert.Equal(new long[] { 3, 1234567, 12 }, MarketRule.Numbers("3 for 1,234,567 gil (12)"));
        Assert.Equal(new long[] { 1234 }, MarketRule.Numbers("1.234"));
    }

    [Fact]
    public void OnlyTheGamesOwnQuestionAboutGearYouCantEquip()
    {
        // The game's Addon sheet, 11502 and 11503.
        var questions = new[] { "You cannot currently equip this item.\nProceed with the transaction?", "You will never be able to equip this item.\nProceed with the transaction?" };
        Assert.True(MarketRule.Asks("You cannot currently equip this item. Proceed with the transaction?", questions));
        Assert.True(MarketRule.Asks("You will never be able to equip this item.\r\nProceed with the transaction? ", questions));
        Assert.False(MarketRule.Asks("Purchase 1 novice's sledgehammer for 5,250 gil (250 fee included)?", questions));
        Assert.False(MarketRule.Asks("Proceed with the transaction?", questions));
        Assert.False(MarketRule.Asks(null, questions));
        Assert.False(MarketRule.Asks("", new[] { "" }));
    }

    [Fact]
    public void WindowWordsAreOneShortLine()
    {
        Assert.Equal("Exchange · Hydrophobic Preservative · 20", MarketRule.WindowWords(new[] { "Exchange", "", "Hydrophobic\nPreservative ", "20", "Exchange", "  " }));
        Assert.Equal("", MarketRule.WindowWords(Array.Empty<string>()));
        var cut = MarketRule.WindowWords(new[] { new string('a', 300) });
        Assert.Equal(240, cut.Length);
        Assert.EndsWith("…", cut);
    }

    [Fact]
    public void ASearchTheBoardDidntTakeIsRepeated()
    {
        // Twice more in case the results are late, then a new search; three of those, then you're asked.
        Assert.Equal(OldResults.OpenAgain, MarketRule.OnOldResults(1, 0));
        Assert.Equal(OldResults.OpenAgain, MarketRule.OnOldResults(2, 0));
        Assert.Equal(OldResults.SearchAgain, MarketRule.OnOldResults(3, 0));
        Assert.Equal(OldResults.OpenAgain, MarketRule.OnOldResults(1, 1));
        Assert.Equal(OldResults.SearchAgain, MarketRule.OnOldResults(3, 2));
        Assert.Equal(OldResults.OpenAgain, MarketRule.OnOldResults(2, 3));
        Assert.Equal(OldResults.GiveUp, MarketRule.OnOldResults(3, 3));
    }

    [Fact]
    public void NewSlotsCountStacks()
    {
        Assert.Equal(1, MarketRule.NewSlots(0, 99, 999));
        Assert.Equal(0, MarketRule.NewSlots(10, 99, 999));
        Assert.Equal(1, MarketRule.NewSlots(990, 20, 999));
        Assert.Equal(2, MarketRule.NewSlots(0, 2, 1));
        Assert.Equal(0, MarketRule.NewSlots(5, 0, 99));
    }
}

public class PacingTests
{
    private static readonly DateTime T0 = new(2026, 11, 4, 8, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void AChangeGoesAtMostEveryGap()
    {
        var p = new Pace(TimeSpan.FromSeconds(2));
        Assert.False(p.Due(T0));
        p.Changed();
        Assert.True(p.Due(T0));
        // One call at a time.
        p.Changed();
        Assert.False(p.Due(T0.AddSeconds(5)));
        p.Done(true, T0.AddSeconds(1));
        Assert.False(p.Due(T0.AddSeconds(1.5)));
        // The change made meanwhile still goes, once the gap's past.
        Assert.True(p.Due(T0.AddSeconds(2)));
    }

    [Fact]
    public void ItGoesOnABeatTooWhenAsked()
    {
        var p = new Pace(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(15));
        Assert.True(p.Due(T0));
        p.Done(true, T0);
        Assert.False(p.Due(T0.AddSeconds(10)));
        Assert.True(p.Due(T0.AddSeconds(15)));
    }

    [Fact]
    public void FailuresWaitLongerEachTime()
    {
        var p = new Pace(TimeSpan.FromSeconds(1), backoffFirst: TimeSpan.FromSeconds(5), backoffMost: TimeSpan.FromSeconds(20));
        p.Changed();
        Assert.True(p.Due(T0));
        p.Done(false, T0);
        Assert.False(p.Due(T0.AddSeconds(4)));
        Assert.True(p.Due(T0.AddSeconds(5)));
        p.Done(false, T0.AddSeconds(5));
        Assert.False(p.Due(T0.AddSeconds(14)));
        Assert.True(p.Due(T0.AddSeconds(15)));
        p.Done(true, T0.AddSeconds(15));
        p.Changed();
        Assert.True(p.Due(T0.AddSeconds(16)));
    }

    [Fact]
    public void BackoffDoublesUpToItsMost()
    {
        var b = new Backoff(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(12));
        b.Failed(T0);
        Assert.False(b.Ready(T0.AddSeconds(4)));
        Assert.True(b.Ready(T0.AddSeconds(5)));
        b.Failed(T0);
        Assert.False(b.Ready(T0.AddSeconds(9)));
        Assert.True(b.Ready(T0.AddSeconds(10)));
        b.Failed(T0);
        Assert.False(b.Ready(T0.AddSeconds(11)));
        Assert.True(b.Ready(T0.AddSeconds(12)));
        b.Succeeded();
        Assert.True(b.Ready(T0));
    }

    [Fact]
    public void TooOftenWaitsAndThenGoes()
    {
        var p = new Pace(TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(30));
        Assert.True(p.Due(T0));
        p.RateLimited(T0.AddSeconds(1), TimeSpan.FromMinutes(2));
        Assert.False(p.Due(T0.AddSeconds(100)));
        Assert.True(p.Due(T0.AddSeconds(121)));
    }

    [Fact]
    public void ResetForgetsEverything()
    {
        var p = new Pace(TimeSpan.FromMinutes(2));
        p.Changed();
        Assert.True(p.Due(T0));
        p.Reset();
        p.Changed();
        Assert.True(p.Due(T0.AddSeconds(1)));
    }
}

public class SiteTests
{
    private const string Token = "mlp_abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQ";

    [Fact]
    public void TokensHaveTheirShape()
    {
        Assert.Equal(47, Token.Length);
        Assert.True(SiteLink.LooksRight(Token));
        Assert.False(SiteLink.LooksRight("rpp_abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQ"));
        Assert.False(SiteLink.LooksRight(Token[..^1]));
        Assert.False(SiteLink.LooksRight(null));
        Assert.Equal(Token, SiteLink.Clean($"  \"{Token}\"\n"));
        Assert.Equal("mlp_••••••••NOPQ", SiteLink.Masked(Token));
    }

    [Fact]
    public void CharacterKeysAreSaltedAndShort()
    {
        var a = SiteLink.CharacterKey(18014398509481984, "salt-one");
        Assert.Equal(32, a.Length);
        Assert.Matches("^[0-9a-f]{32}$", a);
        Assert.Equal(a, SiteLink.CharacterKey(18014398509481984, "salt-one"));
        Assert.NotEqual(a, SiteLink.CharacterKey(18014398509481984, "salt-two"));
        Assert.NotEqual(a, SiteLink.CharacterKey(18014398509481985, "salt-one"));
        Assert.Matches("^[0-9a-f]{32}$", SiteLink.NewSalt());
    }

    [Fact]
    public void CountsAreWrittenAsTheSiteTakesThem()
    {
        var o = SiteLink.Counts(new Dictionary<uint, int> { [5] = 240, [44030] = 0, [2] = 3 });
        Assert.Equal("{\"2\":3,\"5\":240}", o.ToJsonString());
    }

    [Theory]
    [InlineData("token", true, false)]
    [InlineData("off", false, false)]
    [InlineData("rate", false, false)]
    [InlineData("run", false, false)]
    [InlineData("size", false, false)]
    [InlineData("data", false, false)]
    public void RefusalsAreSaidInTheSitesWords(string hint, bool tokenRefused, bool unreachable)
    {
        var r = SiteRpc.Read(HttpStatusCode.BadRequest, $"{{\"message\":\"Nope, for a reason.\",\"hint\":\"{hint}\"}}");
        Assert.False(r.Ok);
        Assert.Equal(hint, r.Hint);
        Assert.Equal(tokenRefused, r.TokenRefused);
        Assert.Equal(unreachable, r.Unreachable);
        Assert.StartsWith("Nope, for a reason.", r.Why);
    }

    [Fact]
    public void OtherAnswersAreWordedHere()
    {
        Assert.True(SiteRpc.Read(HttpStatusCode.OK, "{\"ok\":true}").Ok);
        var db = SiteRpc.Read(HttpStatusCode.BadRequest, "{\"message\":\"relation ml_runs does not exist\",\"hint\":null}");
        Assert.Equal("The site said no (400).", db.Why);
        Assert.True(SiteRpc.Read(HttpStatusCode.ServiceUnavailable, "<html>").Unreachable);
        Assert.Contains("updating", SiteRpc.Read(HttpStatusCode.NotFound, string.Empty).Why);
    }

    [Fact]
    public async Task NothingLeavesWithoutAToken()
    {
        using var http = new HttpClient();
        var r = await SiteRpc.CallAsync(http, "ml_plugin_hello", SiteRpc.Args("not a token"), TimeSpan.FromSeconds(1), CancellationToken.None);
        Assert.True(r.TokenRefused);
    }

    [Fact]
    public async Task OnlyThePluginsFunctionsAreCalled()
    {
        // Another tool's function is refused before anything is sent.
        using var http = new HttpClient();
        var r = await SiteRpc.CallAsync(http, "rp_plugin_send", SiteRpc.Args(Token), TimeSpan.FromSeconds(1), CancellationToken.None);
        Assert.False(r.Ok);
        Assert.Equal("That couldn't be sent.", r.Why);
    }
}

public class HelperTests
{
    [Fact]
    public void AFailingCallIsLoggedOnce()
    {
        var logged = new List<string>();
        var guard = new IpcGuard("Artisan", (_, what) => logged.Add(what));
        Assert.Equal(-1, guard.Call<int>("IsBusy", () => throw new InvalidOperationException("not ready"), -1));
        Assert.Equal(-1, guard.Call<int>("IsBusy", () => throw new InvalidOperationException("not ready"), -1));
        Assert.Single(logged);
        Assert.Equal("Artisan didn't answer IsBusy", logged[0]);
        Assert.False(guard.Do("CraftItem", () => throw new InvalidOperationException()));
        Assert.True(guard.Do("SetEnduranceStatus", () => { }));
        Assert.Equal(7, guard.Call("Version", () => 7, 0));
        Assert.Equal(2, logged.Count);
        guard.Reset();
        guard.Call<int>("IsBusy", () => throw new InvalidOperationException(), 0);
        Assert.Equal(3, logged.Count);
    }

    [Fact]
    public void HelpersAreJudgedByWhatAnswered()
    {
        Assert.Equal(HelperIpc.No, HelperCheck.Judge(false, 3, 3));
        Assert.Equal(HelperIpc.No, HelperCheck.Judge(true, 0, 3));
        Assert.Equal(HelperIpc.Partly, HelperCheck.Judge(true, 2, 3));
        Assert.Equal(HelperIpc.Ok, HelperCheck.Judge(true, 3, 3));
    }

    [Fact]
    public void TheHistoryIsReadFromTheSite()
    {
        var body = System.Text.Json.Nodes.JsonNode.Parse("""
            { "runs": [
              { "id": "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa", "name": "Spinning wheel", "status": "stopped", "steps": 3, "steps_done": 1,
                "spent": 2000, "max_gil": 3307, "started_at": "2026-12-04T11:01:46.000Z", "ended_at": "2026-12-04T11:13:46.123456+00:00",
                "message": "Stopped by you.", "character": "Y'shtola" },
              { "id": "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb", "name": "", "status": "done", "steps": 1, "spent": null, "max_gil": null, "any_price": true },
              { "id": "cccccccc-cccc-4ccc-8ccc-cccccccccccc", "name": "Still going", "status": "running" },
              { "id": "not an id", "status": "done" }
            ] }
            """);
        var runs = PastRun.List(body);
        Assert.Equal(2, runs.Count);
        Assert.Equal(RunStatus.Stopped, runs[0].Status);
        Assert.Equal((1, 3, 2000L, 3307L), (runs[0].StepsDone, runs[0].Steps, runs[0].Spent, runs[0].MaxGil));
        Assert.Equal(TimeSpan.FromMinutes(12), TimeSpan.FromSeconds(Math.Round(runs[0].Took!.Value.TotalSeconds)));
        Assert.Equal("Y'shtola", runs[0].Character);
        Assert.Equal(("A run", 0L, (TimeSpan?)null), (runs[1].Name, runs[1].Spent, runs[1].Took));
        Assert.Equal((false, true), (runs[0].AnyPrice, runs[1].AnyPrice));
        Assert.Empty(PastRun.List(null));
    }

    [Fact]
    public void TheGearSetWithTheHighestItemLevelIsWorn()
    {
        Assert.Null(GearChoice.Best(Array.Empty<GearSet>()));
        var sets = new[] { new GearSet(2, "CRP old", 640), new GearSet(9, "CRP", 710), new GearSet(14, "CRP spare", 690) };
        Assert.Equal(9, GearChoice.Best(sets)!.Value.Id);
        // Equal item levels: the lowest number, whatever the order.
        Assert.Equal(3, GearChoice.Best(new[] { new GearSet(7, "b", 700), new GearSet(3, "a", 700) })!.Value.Id);
    }

    [Fact]
    public void AHelperTurnedOffIsNotCalledMissing()
    {
        Assert.Equal(HelperState.Missing, HelperCheck.StateOf(false, false, false));
        Assert.Equal(HelperState.Off, HelperCheck.StateOf(true, false, false));
        Assert.Equal(HelperState.Outdated, HelperCheck.StateOf(true, false, true));
        // Loaded is loaded, whatever else Dalamud says of it.
        Assert.Equal(HelperState.Running, HelperCheck.StateOf(true, true, true));

        Assert.Equal("Artisan isn't installed: install it from the Plugins tab, then Resume; or Skip this step.", HelperCheck.StepProblem("Artisan", HelperState.Missing));
        Assert.Equal("Artisan is turned off (or didn't load): turn it on in /xlplugins, then Resume; or Skip this step.", HelperCheck.StepProblem("Artisan", HelperState.Off));
        Assert.Equal("Artisan needs an update: update it in /xlplugins, then Resume; or Skip this step.", HelperCheck.StepProblem("Artisan", HelperState.Outdated));
        Assert.Equal("turn MappingTheRealm on in /xlplugins", HelperCheck.Fix("MappingTheRealm", HelperState.Off));
        Assert.Equal("install Lifestream from the Plugins tab", HelperCheck.Fix("Lifestream", HelperState.Missing));
    }
}

public class LedgerTests
{
    [Fact]
    public void HoldingsAreSentPlaceByPlace()
    {
        var places = new[]
        {
            new Place("Bags", "bags", new Dictionary<uint, int> { [5] = 60, [44051] = 3 }),
            new Place("Mimi", "retainer", new Dictionary<uint, int> { [5] = 240 }),
        };
        var json = Holdings.PlacesJson(places);
        Assert.Equal("retainer", json[1]!["kind"]!.GetValue<string>());
        Assert.Equal(240, json[1]!["items"]!["5"]!.GetValue<int>());
        Assert.Equal(Holdings.Fingerprint(places), Holdings.Fingerprint(Enumerable.Reverse(places)));
        Assert.NotEqual(Holdings.Fingerprint(places), Holdings.Fingerprint(places.Take(1)));
    }

    [Fact]
    public void CurrenciesAreAPlaceOfTheirOwnWithoutGil()
    {
        var place = Currencies.Place(new (uint, long)[]
        {
            (Currencies.Gil, 1_234_567), // gil: said in hello, never a currency
            (0, 50),
            (28, 1400), // Poetics, from the Currency container
            (28, 1400), // and from GetTomestoneCount: the same balance, counted once
            (Currencies.StormSeals, 0), // a company you aren't in
            (Currencies.SerpentSeals, 90_000),
            (Currencies.Mgp, 250_000_000), // past what the site keeps
            (41784, 3999), // Orange Crafters' Scrip, from CurrencyManager
            (Currencies.BicolorGemstones, 12),
            (Currencies.BicolorGemstones, 7), // an older reading elsewhere: the larger stands
            (Currencies.WolfMarks, -3),
        });
        Assert.Equal("Currencies", place.Name);
        Assert.Equal("currency", place.Kind);
        Assert.False(place.Items.ContainsKey(Currencies.Gil));
        Assert.False(place.Items.ContainsKey(0));
        Assert.False(place.Items.ContainsKey(Currencies.StormSeals));
        Assert.False(place.Items.ContainsKey(Currencies.WolfMarks));
        Assert.Equal(1400, place.Items[28]);
        Assert.Equal(90_000, place.Items[Currencies.SerpentSeals]);
        Assert.Equal(Currencies.MaxAmount, place.Items[Currencies.Mgp]);
        Assert.Equal(3999, place.Items[41784]);
        Assert.Equal(12, place.Items[Currencies.BicolorGemstones]);
        Assert.Equal(5, place.Items.Count);
        var json = Holdings.PlacesJson(new[] { place });
        Assert.Equal("Currencies", json[0]!["place"]!.GetValue<string>());
        Assert.Equal("currency", json[0]!["kind"]!.GetValue<string>());
        Assert.Equal(1400, json[0]!["items"]!["28"]!.GetValue<int>());
        Assert.Null(json[0]!["items"]!["1"]);
    }

    [Fact]
    public void CurrenciesAreAPlaceApartFromTheBags()
    {
        // Bicolor Gemstones held as a currency and (made up) as an item in the bags: each stays in its own place.
        var places = new[]
        {
            new Place("Bags", "bags", new Dictionary<uint, int> { [5] = 60, [Currencies.BicolorGemstones] = 2 }),
            Currencies.Place(new (uint, long)[] { (Currencies.BicolorGemstones, 500), (28, 1400), (Currencies.Gil, 9) }),
            new Place("Mimi", "retainer", new Dictionary<uint, int> { [5] = 240 }),
        };
        var json = Holdings.PlacesJson(places);
        Assert.Equal(3, json.Count);
        Assert.Equal(2, json[0]!["items"]![Currencies.BicolorGemstones.ToString()]!.GetValue<int>());
        Assert.Equal(500, json[1]!["items"]![Currencies.BicolorGemstones.ToString()]!.GetValue<int>());
        Assert.Null(json[1]!["items"]![Currencies.Gil.ToString()]);
    }

    [Fact]
    public void ACurrencyChangeChangesTheFingerprint()
    {
        Place[] Held(long scrips) => new[]
        {
            new Place("Bags", "bags", new Dictionary<uint, int> { [5] = 60 }),
            Currencies.Place(new (uint, long)[] { (41784, scrips), (28, 1400) }),
        };
        Assert.Equal(Holdings.Fingerprint(Held(3999)), Holdings.Fingerprint(Held(3999)));
        // A scrip turn-in: the site hears of it.
        Assert.NotEqual(Holdings.Fingerprint(Held(3999)), Holdings.Fingerprint(Held(3000)));
        Assert.NotEqual(Holdings.Fingerprint(Held(3999)), Holdings.Fingerprint(Held(0)));
    }

    [Fact]
    public void CurrenciesKeepTheLowestIdsWhenThereAreTooMany()
    {
        var place = Currencies.Place(Enumerable.Range(2, Currencies.MaxCurrencies + 50).Select(i => ((uint)i * 3, 1L)));
        Assert.Equal(Currencies.MaxCurrencies, place.Items.Count);
        Assert.True(place.Items.ContainsKey(6));
        Assert.False(place.Items.ContainsKey((uint)(Currencies.MaxCurrencies + 51) * 3));
        // An empty reading is still a place (you spent them all): the site hears of that too.
        Assert.Empty(Currencies.Place(Array.Empty<(uint, long)>()).Items);
    }

    [Fact]
    public void GrandCompanySealsByCompany()
    {
        Assert.Equal(20u, Currencies.SealsOf(1));
        Assert.Equal(21u, Currencies.SealsOf(2));
        Assert.Equal(22u, Currencies.SealsOf(3));
        Assert.Equal(0u, Currencies.SealsOf(0));
        Assert.Equal(0u, Currencies.SealsOf(4));
    }

    [Fact]
    public void HqAndCollectableIdsCountAsTheItem()
    {
        var c = Holdings.Count(new (uint, long)[] { (5, 10), (1_000_005, 2), (500_005, 1), (0, 9), (7, 0) });
        Assert.Equal(13, c[5]);
        Assert.Single(c);
    }

    [Fact]
    public void SalesAreFoundByTheirShape()
    {
        uint ByName(string n) => n switch { "Gemdraught of Strength" => 44162, "Ra'Kaznar Ingot" => 43900, _ => 0 };
        var values = new List<UiValue>
        {
            UiValue.Of(2),
            UiValue.Of("Gemdraught of Strength"), UiValue.Of(2400), UiValue.Of(3), UiValue.Of(1793700000), UiValue.Of("Some Buyer"),
            UiValue.Of("Ra'Kaznar Ingot"), UiValue.Of(950), UiValue.Of(10), UiValue.Of(1793690000), UiValue.Of("Another"),
            UiValue.Of("Nothing we know"), UiValue.Of(1), UiValue.Of(1), UiValue.Of(1793690000),
        };
        var rows = SaleHistory.Parse("Mimi", values, ByName, new DateTime(2026, 11, 4, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal(2, rows.Count);
        Assert.Equal(44162u, rows[0].Item);
        Assert.True(rows[0].Hq);
        Assert.Equal(2400, rows[0].Price);
        Assert.Equal(3, rows[0].Quantity);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1793700000).UtcDateTime, rows[0].At);
        Assert.False(rows[1].Hq);
        Assert.NotEqual(rows[0].Key, rows[1].Key);
        Assert.Equal(rows[0].Key, (rows[0] with { }).Key);
        Assert.Equal("Mimi", rows[0].ToJson()["retainer"]!.GetValue<string>());
        // A row without its time isn't kept.
        Assert.Empty(SaleHistory.Parse("Mimi", new[] { UiValue.Of("Ra'Kaznar Ingot"), UiValue.Of(950), UiValue.Of(10) }, ByName, DateTime.UtcNow));
    }

    [Fact]
    public void JobsAreTheMakersAndGatherers()
    {
        var o = Jobs.ToJson(new Dictionary<string, int> { ["CRP"] = 100, ["WHM"] = 90, ["MIN"] = 0, ["FSH"] = 52 });
        Assert.Equal("{\"CRP\":100,\"FSH\":52}", o.ToJsonString());
    }

    [Fact]
    public void GatherListIsInTeamcraftsWords()
    {
        Assert.Equal("280x Ra'Kaznar Ore\n10x Claro Walnut Log", GatherList.Teamcraft(new[] { ("Ra'Kaznar Ore", 280), ("Claro Walnut Log", 10), ("Nothing", 0) }));
        Assert.StartsWith("Gil Ledger · ", GatherList.Name("Gemdraughts"));
    }

    [Fact]
    public void ListingsFingerprintIgnoresOrder()
    {
        var a = new[] { new ListingRow(1, false, 5, 100), new ListingRow(2, true, 1, 900) };
        Assert.Equal(ListingRow.Fingerprint("Mimi", a), ListingRow.Fingerprint("Mimi", Enumerable.Reverse(a)));
        Assert.NotEqual(ListingRow.Fingerprint("Mimi", a), ListingRow.Fingerprint("Pom", a));
    }
}

public class EorzeaTests
{
    [Fact]
    public void ItRunsTwentyTimesAsFast()
    {
        // 175 real seconds is one Eorzea hour.
        var t0 = DateTimeOffset.FromUnixTimeSeconds(0).UtcDateTime;
        Assert.Equal((0, 0), Eorzea.Now(t0));
        Assert.Equal((1, 0), Eorzea.Now(t0.AddSeconds(175)));
        Assert.Equal("16:00 ET", Eorzea.Format(16, 0));
    }

    [Fact]
    public void WindowsOpenAtTheirHours()
    {
        var t0 = DateTimeOffset.FromUnixTimeSeconds(0).UtcDateTime;
        var w = new TimedWindow(new[] { 4, 16 }, 120);
        var (opens, closes, open) = Eorzea.NextWindow(w, t0.AddSeconds(175));
        Assert.False(open);
        Assert.Equal(t0.AddSeconds(4 * 175), opens);
        Assert.Equal(t0.AddSeconds(6 * 175), closes);
        // Inside the window: open, from its start.
        var inside = Eorzea.NextWindow(w, t0.AddSeconds(5 * 175));
        Assert.True(inside.Open);
        Assert.Equal(t0.AddSeconds(4 * 175), inside.OpensAt);
        // After the day's last: the next day's first.
        var late = Eorzea.NextWindow(w, t0.AddSeconds(20 * 175));
        Assert.Equal(t0.AddSeconds(28 * 175), late.OpensAt);
    }
}
