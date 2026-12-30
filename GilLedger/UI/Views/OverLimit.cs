using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using GilLedger.Core;
using GilLedger.Session;
using static GilLedger.UI.Theme;

namespace GilLedger.UI;

/// <summary>
/// The question when a market step would go past the gil agreed: a card over the window listing what's
/// still to get (its market price, and where and how long gathering it takes, or why it can't be), and the
/// answers: gather what can be instead, buy at any price, or decide later (the run stays paused).
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>"Decide later": the question put aside (its id), until Resume asks again.</summary>
    private int overPutAside;

    private (RunState Run, OverLimit Over)? OverLimitShown()
    {
        var run = session.Current;
        return run is { Status: RunStatus.Paused, OverLimit: { } o } && o.Id != overPutAside ? (run, o) : null;
    }

    private void DrawOverLimit((RunState Run, OverLimit Over) shown)
    {
        var (run, o) = shown;
        Card("##ml-over-limit", o, 480, inner =>
        {
            var dl = Kit.Dl;
            var at = Kit.At;
            Txt.Line(dl, at, $"Step {run.StepIndex + 1} of {run.Steps.Count} · paused", Face.Mono, 11, Palette.Dim, 16);
            Kit.Reserve(at, inner, S(16));
            Kit.Gap(4);
            at = Kit.At;
            var over = o.Cost - o.Left;
            var th = Title(at, over > 0 ? "This step would go over the gil agreed" : "This step would go past the run's prices", inner, 18, 2);
            Kit.Reserve(at, inner, th);
            Kit.Gap(6);
            Lines.Para(over > 0
                ? $"What's left costs about {Ui.Gil(o.Cost)} gil on the market, and only {Ui.Gil(o.Left)} of the {Ui.Gil(o.Agreed)} gil agreed is left: {Ui.Gil(over)} gil over."
                : $"{LedgerSession.ItemName(o.Item)} costs more on the market than the run's price for it, so buying what's left (about {Ui.Gil(o.Cost)} gil) goes past what was agreed.",
                Palette.Soft, 13, 20);
            Kit.Gap(12);

            at = Kit.At;
            Txt.Line(dl, at, "Still to get", Face.Sans, 11, Palette.Dim, 16);
            const string market = "On the market";
            Txt.Line(dl, new Vector2(at.X + inner - Txt.Measure(market, Face.Sans, 11).X, at.Y), market, Face.Sans, 11, Palette.Dim, 16);
            Kit.Reserve(at, inner, S(16));
            foreach (var i in o.Items) OverRow(i, inner);

            var gatherable = o.Gatherable.ToList();
            if (gatherable.Count > 0)
            {
                Kit.Gap(12);
                var b = Kit.At;
                var pad = S(14);
                var bi = inner - pad * 2;
                var head = $"Gathering takes {Ui.About(o.Minutes)}";
                var wait = string.Empty;
                if (o.WaitMinutes >= 1 && o.Items.FirstOrDefault(x => x.Item == o.WaitFor) is { OpensAt: { } opens })
                {
                    var (h, m) = Eorzea.Now(opens);
                    wait = $"That includes {Ui.About(o.WaitMinutes)} waiting for {LedgerSession.ItemName(o.WaitFor)}'s window ({Eorzea.Format(h, m)}). ";
                }
                else if (o.WaitMinutes >= 1) wait = $"That includes {Ui.About(o.WaitMinutes)} waiting for timed nodes to open. ";
                var rest = o.Items.Count > gatherable.Count ? " What can't be gathered is still bought on the market." : string.Empty;
                var detail = $"{wait}Saves about {Ui.Gil(o.Saves)} gil.{rest}";
                var boxH = S(12) + S(20) + Lines.Height(detail, bi, Face.Sans, 12, 18) + S(12);
                var r = S(Palette.RadiusLg);
                dl.AddRectFilled(b, b + new Vector2(inner, boxH), Palette.U32(Palette.BlueWash), r);
                dl.AddRect(b, b + new Vector2(inner, boxH), Palette.U32(Palette.BlueEdge), r);
                var y = b.Y + S(12);
                Icons.Draw(dl, Icon.Pickaxe, new Vector2(b.X + pad, y + S(3)), S(14), Palette.Blue);
                Txt.Line(dl, new Vector2(b.X + pad + S(20), y), Txt.Fit(head, Face.SansSemibold, 13, bi - S(20)), Face.SansSemibold, 13, Palette.Ink, 20);
                Lines.Draw(dl, new Vector2(b.X + pad, y + S(20)), bi, detail, Face.Sans, 12, Palette.Light, 18);
                Kit.Reserve(b, inner, boxH);
            }

            Kit.Gap(18);
            var bt = Kit.At;
            const string gather = "Gather instead", buy = "Buy anyway", later = "Decide later";
            var fileId = run.File.Id;
            var id = o.Id;
            var x = bt.X + inner;
            if (gatherable.Count > 0)
            {
                x -= Kit.ButtonWidth(gather);
                if (Kit.Button("##over-gather", new Vector2(x, bt.Y), gather, Btn.Primary, BtnSize.Md, null, 0, false,
                        "Gathers what it can with GatherBuddy Reborn, in steps right after this one, then carries on"))
                    Later(() =>
                    {
                        if (session.Current is { } now && now.File.Id == fileId && now.OverLimit?.Id == id)
                        {
                            if (session.GatherInstead() is { } why) Notify($"Not gathered: {why}");
                        }
                        else Notify("That question has moved on: nothing changed");
                    });
                x -= S(8);
            }
            x -= Kit.ButtonWidth(buy);
            if (Kit.Button("##over-buy", new Vector2(x, bt.Y), buy, gatherable.Count > 0 ? Btn.Glass : Btn.Primary, BtnSize.Md, null, 0, false,
                    "Buys past the gil agreed for the rest of this run, and past a line's price once no world has the item within it (your gil and market ceiling still hold)"))
                Later(() =>
                {
                    if (session.Current is { } now && now.File.Id == fileId && Ui.Going(now.Status)) session.BuyAtAnyPrice();
                    else Notify("That run has ended: nothing changed");
                });
            x -= S(8) + Kit.ButtonWidth(later);
            if (Kit.Button("##over-later", new Vector2(x, bt.Y), later, Btn.Quiet, BtnSize.Md, null, 0, false,
                    "Leaves the run paused: Resume asks again")
                // Escape only when this window has the keys (the question comes up while you play).
                || (ImGui.IsKeyPressed(ImGuiKey.Escape) && ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows)))
                overPutAside = id;
            Kit.Reserve(bt, inner, Kit.ButtonHeight(BtnSize.Md));
        });
    }

    /// <summary>"6 × Darksteel Ore", its market price, and under it "MIN 50 · Coerthas Central Highlands · timed, opens in 23 min · about 2 min".</summary>
    private static void OverRow(OverItem i, float inner)
    {
        var dl = Kit.Dl;
        Kit.Gap(6);
        var r = Kit.At;
        dl.AddLine(r, r + new Vector2(inner, 0), Palette.U32(Palette.Line), S(1));
        var y = r.Y + S(8);
        var cost = Ui.Gil(i.Cost);
        var cw = Txt.Measure(cost, Face.Sans, 13).X;
        Txt.Line(dl, new Vector2(r.X + inner - cw, y), cost, Face.Sans, 13, Palette.Soft, 20);
        Txt.Line(dl, new Vector2(r.X, y), Txt.Fit($"{Ui.Count(i.Missing)} × {LedgerSession.ItemName(i.Item)}", Face.Sans, 13, inner - cw - S(12)), Face.Sans, 13, Palette.Ink, 20);
        y += S(22);
        var x = r.X;
        var tint = i.CanGather ? Palette.Muted : Palette.Faint;
        if (i.Node is { } n)
        {
            var tag = $"{n.Job} {n.Level}";
            var tw = Txt.Measure(tag, Face.Sans, 11).X + S(12);
            dl.AddRectFilled(new Vector2(x, y + S(1)), new Vector2(x + tw, y + S(17)), Palette.U32(Palette.Tile), S(6));
            Txt.Line(dl, new Vector2(x + S(6), y), tag, Face.Sans, 11, tint, 18);
            x += tw + S(8);
        }
        string detail;
        if (i.CanGather)
        {
            var timed = i.Node!.Timed == null ? null
                : i.OpensAt is { } opens && opens > DateTime.UtcNow ? $"timed, opens in {Ui.About((opens - DateTime.UtcNow).TotalMinutes)}" : "timed, open now";
            detail = string.Join(" · ", new[] { i.Node.Zone, timed, Ui.About(i.Minutes) }.Where(s => !string.IsNullOrEmpty(s)));
        }
        else
        {
            var why = i.NotGathered ?? "can't be gathered";
            detail = $"{char.ToUpperInvariant(why[0])}{why[1..]}: it's bought on the market";
        }
        Txt.Line(dl, new Vector2(x, y), Txt.Fit(detail, Face.Sans, 12, MathF.Max(S(20), r.X + inner - x)), Face.Sans, 12, tint, 18);
        Kit.Reserve(r, inner, S(8 + 22 + 18));
    }
}
