using System;
using System.Collections.Generic;
using System.Numerics;
using GilLedger.Core;
using GilLedger.Session;
using static GilLedger.UI.Theme;

namespace GilLedger.UI;

/// <summary>
/// History: the runs that ended (done, stopped or failed), newest first, as the site keeps them: each one's
/// name, how it ended and when, its steps done, what it spent of the gil agreed and how long it took, and,
/// for one that didn't finish, why. Each is run again (its amounts counted from your bags, sent to Home),
/// opens on the site, or is deleted (asked first). Asked for from the
/// site while the tab is open, every minute and after a run ends; Refresh asks at once.
/// </summary>
public sealed partial class MainWindow
{
    private readonly Dictionary<Guid, string> historyLines = new();
    private IReadOnlyList<PastRun>? historyLinesFor;
    private readonly Memo<int> historyCount = new();
    private readonly Memo<long> historyAsOf = new();

    private void DrawHistoryTab()
    {
        session.WatchHistory();
        Frame.BeginBody("##history", 18, 24);
        var runs = session.History;
        var at = session.HistoryAt;
        Kit.Section("Runs that ended", runs.Count == 0 ? null : historyCount.Get(runs.Count, static n => Ui.Plural(n, "run", "runs")));
        Kit.Gap(6);

        var row = Kit.At;
        var w = Kit.Width;
        const string refresh = "Refresh";
        var bw = Kit.ButtonWidth(refresh, BtnSize.Tiny, Icon.Refresh);
        var said = at is { } when
            ? historyAsOf.Get(when.Ticks / TimeSpan.TicksPerMinute, static m => $"From your site, newest first (the last 30). As of {Ui.When(new DateTime(m * TimeSpan.TicksPerMinute, DateTimeKind.Utc))}.")
            : "From your site, newest first (the last 30).";
        var h = Lines.Draw(Kit.Dl, row, w - bw - S(12), said, Face.Sans, 12, Palette.Muted, 18);
        var linked = session.Link is LinkState.Linked;
        if (linked && Kit.Button("##history-refresh", new Vector2(row.X + w - bw, row.Y), refresh, Btn.Glass, BtnSize.Tiny, Icon.Refresh))
            Later(session.RefreshHistory);
        Kit.Reserve(row, w, MathF.Max(h, Kit.ButtonHeight(BtnSize.Tiny)));
        Kit.Gap(10);

        if (!linked)
            Lines.Para("Link the plugin to your site (Settings) to see the runs you've done.");
        else if (at == null)
            Lines.Para(session.HistoryProblem is { } why ? $"The site didn't send the history: {why}" : "Asking your site…",
                session.HistoryProblem != null ? Palette.Loss : Palette.Muted, 13, 19.5f);
        else if (runs.Count == 0)
            Lines.Para("No run has ended yet. Runs you finish or stop, and runs that fail, show here.");
        else
        {
            if (session.HistoryProblem is { } stale)
            {
                Lines.Para($"Not updated: {stale}", Palette.Loss, 12, 18);
                Kit.Gap(6);
            }
            DrawHistoryRows(runs);
        }
        Frame.EndBody();
    }

    private void DrawHistoryRows(IReadOnlyList<PastRun> runs)
    {
        if (!ReferenceEquals(runs, historyLinesFor) || historyLines.Count > 128)
        {
            historyLinesFor = runs;
            historyLines.Clear();
        }
        Kit.BeginPanel("##history-list", 6, 6, 6);
        var dl = Kit.Dl;
        for (var i = 0; i < runs.Count; i++)
        {
            var run = runs[i];
            var at = Kit.At;
            var w = Kit.Width;
            var nameH = Txt.Natural(Face.SansMedium, 14);
            var hasWhy = run.Status != RunStatus.Done && !string.IsNullOrWhiteSpace(run.Message);
            var textH = nameH + S(2) + S(19.5f) + (hasWhy ? S(18) : 0);
            var h = S(12) * 2 + MathF.Max(S(36), textH);
            if (i > 0) dl.AddLine(new Vector2(at.X + S(10), at.Y - 0.5f), new Vector2(at.X + w - S(10), at.Y - 0.5f), Palette.U32(Palette.Line), 1f);

            // The buttons and the chip on the right, laid first so the words know their room.
            var bh = Kit.ButtonHeight(BtnSize.Tiny);
            var by = at.Y + (h - bh) / 2;
            var x = at.X + w - S(10) - bh;
            if (Kit.IconButton(Ids.Of("##history-delete", i), new Vector2(x, by), Icon.Trash, "Delete it, here and on your site", 30, Btn.Quiet))
            {
                var (id, name) = (run.Id, run.Name);
                Ask("Delete this run?", $"\"{name}\" is deleted on your site too, with its log and what it spent (your books there stop counting it). This can't be undone.",
                    "Delete it", "Keep it", () => session.Delete(id), danger: true);
            }
            x -= S(4) + bh;
            if (Kit.IconButton(Ids.Of("##history-open", i), new Vector2(x, by), Icon.ExternalLink, "Open it on your site", 30, Btn.Quiet))
                Ui.Open(SiteLink.RunUrl(run.Id.ToString()));
            var making = session.Remaking == run.Id;
            var again = making ? "Making…" : "Run again";
            var aw = Kit.ButtonWidth(again, BtnSize.Tiny, Icon.Refresh);
            x -= S(6) + aw;
            if (Kit.Button(Ids.Of("##history-again", i), new Vector2(x, by), again, Btn.Glass, BtnSize.Tiny, Icon.Refresh,
                    disabled: session.Remaking != null, tip: "The same steps again, the amounts counted from your bags now, with any materials they no longer hold. It waits in Home to start."))
            {
                var id = run.Id;
                Later(() => session.RunAgain(id, () => ShowTab(MainTab.Home)));
            }
            var (chip, kind) = run.Status switch
            {
                RunStatus.Done => ("Done", ChipKind.Ok),
                RunStatus.Failed => ("Failed", ChipKind.Bad),
                _ => ("Stopped", ChipKind.Bad),
            };
            var cw = Kit.ChipW(chip);
            x -= S(10) + cw;
            Kit.Chip(new Vector2(x, at.Y + (h - S(24)) / 2), chip, kind);

            var tx = at.X + S(12);
            Kit.IconWell(new Vector2(tx, at.Y + (h - S(36)) / 2), S(36), run.Status == RunStatus.Done ? Icon.Check : Icon.AlertTriangle, quiet: run.Status != RunStatus.Done);
            tx += S(36 + 12);
            var textW = x - S(12) - tx;
            var top = at.Y + (h - textH) / 2;
            Txt.Line(dl, new Vector2(tx, top), Txt.Fit(run.Name, Face.SansMedium, 14, textW), Face.SansMedium, 14, Palette.Ink);
            Txt.Line(dl, new Vector2(tx, top + nameH + S(2)), Txt.Fit(HistoryLine(run), Face.Sans, 12, textW), Face.Sans, 12, Palette.Muted, 19.5f);
            if (hasWhy)
                Txt.Line(dl, new Vector2(tx, top + nameH + S(2) + S(19.5f)), Txt.Fit(run.Message!, Face.Sans, 12, textW), Face.Sans, 12, Palette.Loss, 18);
            Kit.Reserve(at, w, h);
        }
        Kit.EndPanel();
    }

    /// <summary>"Ended 11:04 · 2 of 3 steps · 2,000 of 3,307 gil · 12 min · Y'shtola", once per run.</summary>
    private string HistoryLine(PastRun run)
    {
        if (historyLines.TryGetValue(run.Id, out var line)) return line;
        var parts = new List<string>();
        if (run.EndedAt is { } ended) parts.Add($"Ended {Ui.When(ended)}");
        if (run.Steps > 0) parts.Add($"{Math.Min(run.StepsDone, run.Steps)} of {Ui.Plural(run.Steps, "step", "steps")}");
        parts.Add(run.AnyPrice ? $"{Ui.Gil(run.Spent)} gil at any price" : run.MaxGil > 0 ? $"{Ui.Gil(run.Spent)} of {Ui.Gil(run.MaxGil)} gil" : run.Spent > 0 ? $"{Ui.Gil(run.Spent)} gil" : "no gil spent");
        if (run.Took is { } took) parts.Add(Ui.Minutes((long)took.TotalMinutes));
        if (!string.IsNullOrEmpty(run.Character)) parts.Add(run.Character);
        return historyLines[run.Id] = string.Join(" · ", parts);
    }
}
