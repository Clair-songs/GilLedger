using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Interface;
using GilLedger.Core;
using GilLedger.Session;
using static GilLedger.UI.Theme;

namespace GilLedger.UI;

/// <summary>
/// Plugins: the plugins Gil Ledger drives, one row each, and installing the missing ones from here, as Questionable's
/// setup does. Each row says whether the plugin is needed, what it does and where it comes from, and its state (its
/// version and how its IPC answers once it runs). On your click, Install adds the plugin's repository to Dalamud's
/// Custom Plugin Repositories and has Dalamud install it; Install all needed does each missing one in turn. A plugin
/// that's turned off (or wants an update) opens Dalamud's installer at it. What each is asked (its IPC calls) shows
/// on a switch. Under them, what goes to the site and how the market board is used.
/// </summary>
public sealed partial class MainWindow
{
    private static readonly Dictionary<string, string> PluginDoes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Artisan"] = "Crafts",
        ["GatherBuddyReborn"] = "Gathers",
        ["MappingTheRealm"] = "Walks",
        ["vnavmesh"] = "Walks",
        ["Lifestream"] = "Teleports and changes worlds",
        ["AutoRetainer"] = "Paused while a run goes",
        ["InventoryTools"] = "Counts what your retainers hold",
    };

    private readonly Dictionary<(string Name, string? Version, HelperIpc Ipc, HelperState State), string> helperChips = new();

    /// <summary>What each plugin is asked, and its IPC calls, shown under it.</summary>
    private bool showAsks;

    private void DrawPluginsTab()
    {
        Frame.BeginBody("##plugins", 18, 24);
        var helpers = session.Helpers;

        var needed = 0;
        var ready = 0;
        var missing = 0;
        var busy = session.InstallingAny;
        for (var i = 0; i < helpers.Count; i++)
        {
            var h = helpers[i];
            if (!h.Needed) continue;
            needed++;
            if (h.State == HelperState.Running) ready++;
            else if (h.State == HelperState.Missing) missing++;
        }

        // The count, its bar, and the buttons for them all.
        Kit.BeginPanel("##plugins-intro", 16, 18, 16, Palette.BlueWash, Palette.BlueEdge);
        var at = Kit.At;
        var w = Kit.Width;
        var dl = Kit.Dl;
        const string all = "Install all needed";
        const string again = "Check again";
        var allW = Kit.ButtonWidth(all, BtnSize.Tiny, Icon.ArrowDownToLine);
        var againW = Kit.ButtonWidth(again, BtnSize.Tiny, Icon.Refresh);
        var bh = Kit.ButtonHeight(BtnSize.Tiny);
        var tw = w - allW - againW - S(24);
        var title = helpers.Count == 0 ? "Looking for them…"
            : ready == needed ? $"All {needed} needed plugins are ready"
            : $"{ready} of {needed} needed plugins ready";
        var titleH = Lines.Draw(dl, at, tw, title, Face.SansSemibold, 14, Palette.Ink, 20);
        var lineH = Lines.Draw(dl, new Vector2(at.X, at.Y + titleH + S(4)), tw,
            "Gil Ledger doesn't craft, gather or walk by itself: it asks these plugins, waits for them, and checks the count in your bags. Install adds a plugin's repository to Dalamud's Custom Plugin Repositories and has Dalamud install it, as Questionable does. Nothing is installed until you press it.",
            Face.Sans, 12, Palette.Muted, 18);
        var barY = at.Y + titleH + S(4) + lineH + S(10);
        var barW = tw;
        dl.AddRectFilled(new Vector2(at.X, barY), new Vector2(at.X + barW, barY + S(6)), Palette.U32(Palette.Track), S(3));
        if (needed > 0 && ready > 0)
            dl.AddRectFilled(new Vector2(at.X, barY), new Vector2(at.X + barW * ready / needed, barY + S(6)),
                Palette.U32(ready == needed ? Palette.Gain : Palette.Blue), S(3));
        var h0 = barY + S(6) - at.Y;
        var by = at.Y + MathF.Max(0, (h0 - bh) / 2);
        if (Kit.Button("##plugins-all", new Vector2(at.X + w - againW - S(8) - allW, by), busy ? "Installing…" : all, Btn.Primary, BtnSize.Tiny,
                Icon.ArrowDownToLine, 0, missing == 0 || busy,
                missing == 0 ? "Every needed plugin is installed" : "Installs each needed plugin that isn't installed, one after another"))
            Later(session.InstallNeeded);
        if (Kit.Button("##plugins-again", new Vector2(at.X + w - againW, by), again, Btn.Glass, BtnSize.Tiny, Icon.Refresh, 0, false,
                "Looks for each plugin again and asks its IPC (after installing or updating one)"))
            Later(session.CheckHelpers);
        Kit.Reserve(at, w, MathF.Max(h0, bh));
        Kit.EndPanel();
        Kit.Gap(18);

        Kit.Section("The plugins it drives", helpers.Count == 0 ? null : FoundWords(helpers));
        Kit.Gap(10);
        if (helpers.Count == 0) Lines.Para("Looking for them…");
        else
        {
            // What each is asked: off by default (the IPC calls are for when one doesn't answer).
            var sp = Kit.At;
            if (Kit.Switch("##plugins-asks", sp, showAsks)) showAsks = !showAsks;
            Txt.Line(Kit.Dl, new Vector2(sp.X + S(44 + 10), sp.Y + (S(24) - Txt.Natural(Face.Sans, 12)) / 2), "Show what each is asked (its IPC calls)",
                Face.Sans, 12, Palette.Muted);
            Kit.Reserve(sp, Kit.Width, S(24));
            Kit.Gap(10);
            DrawPluginRows(helpers, busy);
        }

        Kit.Gap(14);
        Lines.Para("If installing from here doesn't work (an update of Dalamud can change what it relies on), add the repository yourself in Dalamud's settings (Experimental, Custom Plugin Repositories) and install the plugin from Dalamud's installer.",
            Palette.Muted, 12, 18);
        Kit.Gap(8);
        var p = Kit.At;
        const string settings = "Dalamud settings";
        const string installer = "Plugin installer";
        var sw = Kit.ButtonWidth(settings, BtnSize.Tiny, Icon.ExternalLink);
        if (Kit.Button("##plugins-xlsettings", p, settings, Btn.Glass, BtnSize.Tiny, Icon.ExternalLink, 0, false, "Opens Dalamud's settings (/xlsettings)"))
            Later(() => Services.Commands.ProcessCommand("/xlsettings"));
        if (Kit.Button("##plugins-xlplugins", new Vector2(p.X + sw + S(8), p.Y), installer, Btn.Glass, BtnSize.Tiny, Icon.ExternalLink, 0, false,
                "Opens Dalamud's plugin installer (/xlplugins)"))
            Later(() => Services.PluginInterface.OpenPluginInstallerTo(PluginInstallerOpenKind.AllPlugins));
        Kit.Reserve(p, Kit.Width, Kit.ButtonHeight(BtnSize.Tiny));

        Kit.Gap(22);
        Kit.Section("The site and the market");
        Kit.Gap(10);
        Kit.BeginPanel("##plugins-site", 14, 16, 14, Palette.Card, Palette.Line, Palette.RadiusMd);
        var linked = session.Link is LinkState.Linked l ? l.Account : null;
        var lp = Kit.At;
        Kit.Dot(new Vector2(lp.X + S(4), lp.Y + S(10)), linked != null ? Palette.Gain : Palette.Faint, 8);
        Txt.Line(Kit.Dl, new Vector2(lp.X + S(16), lp.Y), Txt.Fit(linked != null ? LinkedAs(linked) : "Not linked to your site", Face.SansMedium, 13, Kit.Width - S(16)),
            Face.SansMedium, 13, Palette.Ink, 20);
        Kit.Reserve(lp, Kit.Width, S(20));
        Kit.Gap(4);
        Lines.Para("It sends your jobs and levels, gil and free slots, what you hold, each run's progress and your retainers' sales and listings. Never your chat or anyone else's names.",
            Palette.Muted, 12, 18);
        Kit.Gap(10);
        Lines.Para("On the market board it buys at or under each line's price from the plan, checks every purchase question against it, and stops before the run's agreed gil (a run sent to buy at any price goes past it, and past a line's price once no world has the item within it, and stops at your gil and your market ceiling). Food and medicine for the crafts, when the run was sent to buy them, have no price from the plan but a gil limit of their own, gone past only at any price and when no world has them within it. Purchases don't wait for you; it waits for Continue before entrusting to a retainer, until you trust the new clicks (Settings).",
            Palette.Muted, 12, 18);
        Kit.EndPanel();

        Frame.EndBody();
    }

    private readonly Memo<long> foundWords = new();

    /// <summary>"5 of 6 found".</summary>
    private string FoundWords(IReadOnlyList<HelperStatus> helpers)
    {
        var found = 0;
        for (var i = 0; i < helpers.Count; i++)
            if (helpers[i].Found) found++;
        return foundWords.Get(((long)found << 16) | (long)helpers.Count, static k => $"{k >> 16} of {k & 0xFFFF} found");
    }

    private string? linkedAsFor;
    private string linkedAs = string.Empty;

    private string LinkedAs(string account)
    {
        if (account == linkedAsFor) return linkedAs;
        linkedAsFor = account;
        return linkedAs = $"Linked as {account} · your site";
    }

    private void DrawPluginRows(IReadOnlyList<HelperStatus> helpers, bool busy)
    {
        Kit.BeginPanel("##plugins-rows", 0, 0, 0, Palette.Card, Palette.Line, Palette.RadiusMd);
        var w = Kit.Width;
        var pad = S(16);
        var dl = Kit.Dl;
        for (var i = 0; i < helpers.Count; i++)
        {
            var hs = helpers[i];
            var at = Kit.At;
            if (i > 0) dl.AddLine(new Vector2(at.X + 1, at.Y - 0.5f), new Vector2(at.X + w - 1, at.Y - 0.5f), Palette.U32(Palette.Line), 1f);
            var x = at.X + pad;
            var top = at.Y + S(12);
            var installing = session.Installing(hs.InternalName);
            var repo = HelperRepos.ByPlugin.TryGetValue(hs.InternalName, out var r) ? r : (Url: null, From: "Dalamud's own list");
            var repoAdded = hs.State != HelperState.Missing || session.RepoAdded(hs.InternalName);

            // The buttons on the right, measured first so the words wrap beside them.
            const string addLabel = "Add repository";
            const string installLabel = "Install";
            var (fixLabel, fixIcon, fixTip) = hs.State switch
            {
                HelperState.Off => ("Turn it on", Icon.Play, $"Opens Dalamud's plugin installer at {hs.Name}: turn it on there"),
                HelperState.Outdated => ("Update it", Icon.Refresh, $"Opens Dalamud's plugin installer at {hs.Name}: update it there"),
                _ => (string.Empty, Icon.Play, string.Empty),
            };
            var showAdd = hs.State == HelperState.Missing && repo.Url != null && !repoAdded;
            var addW = showAdd ? Kit.ButtonWidth(addLabel, BtnSize.Tiny, Icon.Plus) : 0;
            var mainLabel = hs.State == HelperState.Missing ? installing ? "Installing…" : installLabel : fixLabel;
            var mainIcon = hs.State == HelperState.Missing ? Icon.ArrowDownToLine : fixIcon;
            var mainW = hs.State == HelperState.Running ? 0 : Kit.ButtonWidth(mainLabel, BtnSize.Tiny, mainIcon);
            // Its state: running, its version and how its IPC answers; else turned off, needs an update or not installed.
            var (chip, chipKind) = HelperChip(hs);
            var buttonsW = addW + (addW > 0 ? S(8) : 0) + mainW;
            var rightW = MathF.Max(buttonsW, S(140));
            var textW = w - pad * 2 - rightW - S(14);

            // Its name, needed or optional, what it does and where it comes from.
            var nameH = Txt.Natural(Face.SansSemibold, 13);
            Txt.Line(dl, new Vector2(x, top), Txt.Fit(hs.Name, Face.SansSemibold, 13, textW), Face.SansSemibold, 13, Palette.Ink);
            var does = PluginDoes.TryGetValue(hs.InternalName, out var d) ? d : hs.What;
            var sub = $"{(hs.Needed ? "Needed" : "Optional")} · {does} · from {repo.From}";
            var y = top + nameH + S(2);
            y += Lines.Draw(dl, new Vector2(x, y), textW, sub, Face.Sans, 12, hs.Needed ? Palette.BlueText : Palette.Muted, 18);
            // What it's asked and its IPC calls, on the switch.
            if (showAsks && !string.IsNullOrEmpty(hs.What))
                y += S(4) + Lines.Draw(dl, new Vector2(x, y + S(4)), textW, hs.What, Face.Sans, 12, Palette.Soft, 18);
            if (showAsks && !string.IsNullOrEmpty(hs.Calls))
                y += S(2) + Lines.Draw(dl, new Vector2(x, y + S(2)), textW, hs.Calls, Face.Mono, 11, Palette.Dim, 16);
            // Its note (what's partly there, what's missing).
            if (!string.IsNullOrEmpty(hs.Note))
                y += S(2) + Lines.Draw(dl, new Vector2(x, y + S(2)), textW, hs.Note, Face.Sans, 12, hs.Ipc == HelperIpc.Partly ? Palette.BlueText : Palette.Muted, 18);
            // How its last install went, until it's running (then the chip says it).
            if (hs.State != HelperState.Running && !installing && session.InstallNote(hs.InternalName) is { } note)
                y += S(2) + Lines.Draw(dl, new Vector2(x, y + S(2)), textW, note.Text, Face.Sans, 12, note.Bad ? Palette.Loss : Palette.Muted, 18);
            var leftH = y - top;

            // The state, and under it what to press.
            var tick = chipKind == ChipKind.Ok;
            Kit.Chip(new Vector2(at.X + w - pad - MathF.Min(rightW, Kit.ChipW(chip, tick, 24, Face.Mono)), top), chip, chipKind, tick, 24, rightW, Face.Mono);
            var rightH = S(24);
            if (hs.State != HelperState.Running)
            {
                var bx = at.X + w - pad - buttonsW;
                var byy = top + S(24) + S(8);
                if (showAdd && Kit.Button(Ids.Of("##plugins-repo", i), new Vector2(bx, byy), addLabel, Btn.Glass, BtnSize.Tiny, Icon.Plus, 0, busy,
                        $"Adds {repo.Url} to Dalamud's Custom Plugin Repositories"))
                {
                    var name = hs.InternalName;
                    Later(() => session.AddRepo(name));
                }
                var mx = bx + addW + (addW > 0 ? S(8) : 0);
                var tip = hs.State == HelperState.Missing
                    ? repo.Url != null ? $"Adds its repository if needed, then installs {hs.Name} from it" : $"Installs {hs.Name} from Dalamud's own list"
                    : fixTip;
                if (Kit.Button(Ids.Of("##plugins-main", i), new Vector2(mx, byy), mainLabel, hs.Needed ? Btn.Primary : Btn.Glass, BtnSize.Tiny, mainIcon, 0,
                        busy && hs.State == HelperState.Missing, busy && !installing && hs.State == HelperState.Missing ? "Waits for the install that's going" : tip))
                {
                    var name = hs.InternalName;
                    var shown = hs.Name;
                    var state = hs.State;
                    Later(() =>
                    {
                        if (state == HelperState.Missing) session.Install(name, shown);
                        else Services.PluginInterface.OpenPluginInstallerTo(
                            state == HelperState.Outdated ? PluginInstallerOpenKind.UpdateablePlugins : PluginInstallerOpenKind.InstalledPlugins, shown);
                    });
                }
                rightH += S(8) + Kit.ButtonHeight(BtnSize.Tiny);
            }
            Kit.Reserve(at, w, S(12) * 2 + MathF.Max(leftH, rightH));
        }
        Kit.EndPanel();
    }

    /// <summary>
    /// "4.0.5.21 · IPC ok", "7.5.6.0 · partly", "not installed", "turned off": the words made once per state. A plugin
    /// not running is red when the run needs it, plain when it doesn't.
    /// </summary>
    private (string Text, ChipKind Kind) HelperChip(HelperStatus hs)
    {
        var kind = hs.State != HelperState.Running ? hs.Needed ? ChipKind.Bad : ChipKind.Plain
            : hs.Ipc switch
            {
                HelperIpc.Ok => ChipKind.Ok,
                HelperIpc.Partly => ChipKind.Blue,
                _ => ChipKind.Bad,
            };
        var key = (hs.Name, hs.Version, hs.Ipc, hs.State);
        if (helperChips.TryGetValue(key, out var text)) return (text, kind);
        if (helperChips.Count > 64) helperChips.Clear();
        var v = string.IsNullOrEmpty(hs.Version) ? null : hs.Version;
        text = hs.State == HelperState.Off ? "turned off"
            : hs.State == HelperState.Outdated ? "needs an update"
            : hs.State != HelperState.Running ? "not installed"
            : hs.Ipc switch
            {
                HelperIpc.Ok => v != null ? $"{v} · IPC ok" : "IPC ok",
                HelperIpc.Partly => v != null ? $"{v} · partly" : "partly",
                _ => v != null ? $"{v} · no IPC" : "no IPC",
            };
        return (helperChips[key] = text, kind);
    }
}
