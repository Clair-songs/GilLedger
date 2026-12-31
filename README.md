# Gil Ledger

A Dalamud plugin for Final Fantasy XIV that carries out crafting, gathering and market runs planned on the
[Gil Ledger site](https://clair-gilledger.vercel.app). It is a modified copy of
[Market Ledger](https://github.com/koko-puffs/market-ledger-plugin) by koko (version 0.1.2, commit c3fdb5f).

**It drives your character and spends gil.** Automation is against Square Enix's terms of service: use it at your own
risk. This is an early version: runs have bought, gathered, crafted and taken things from retainers in the game, but
entrusting to retainers hasn't been tried yet. Start with a small run and a low gil limit, and stay at the keyboard.

## Install

1. In the game, open `/xlsettings` → **Experimental**.
2. Under **Custom Plugin Repositories**, paste this address, press **+**, then **Save and Close**:

   `https://raw.githubusercontent.com/Clair-songs/GilLedger/main/pluginmaster.json`

3. Open `/xlplugins`, search for **Gil Ledger** and press **Install**. Updates arrive there too.
4. Install what it drives: **Artisan**, **GatherBuddy Reborn**, **MappingTheRealm** (it replaced
   vnavmesh) and **Lifestream**. **AutoRetainer** and **Allagan Tools** are optional. `/gilledger` → **Plugins**
   shows what's missing and installs each with one click.
5. Sign in on the site with Discord, open **The plugin**, make a token and paste it under `/gilledger settings`.
   That page has these steps too.

Gil Ledger makes each run's auto-gather list in GatherBuddy Reborn directly, in its loaded code (it works with
7.5.8.40). GatherBuddy Reborn added its own gathering IPC on 8 December 2026, which Gil Ledger doesn't use yet. Should
a later version move what Gil Ledger reaches, a gathering step waits for you to paste the list in its Auto-Gather tab
(Import from TeamCraft) instead; the run window copies it for you.

## What it tells the site

Your character's name and world, job levels, gil, free bag slots, what you hold (bags, crystals, currencies, saddlebags,
and retainers as you open them), your retainers' listings and sales, and how a run is going. Anyone with your token can
act as your plugin, so don't share it.

When a planned world has run out of something, the plugin first goes to a vendor who sells it, if there is one, for gil or
for the crafters' and gatherers' scrips and Allagan tomestones you hold (it doesn't ask before spending those; **Try
vendors** in the settings turns it off). For what's still missing it asks [Universalis](https://universalis.app) which other world
has it. That request holds the items and the places to look in, nothing about you, and **Try other worlds** in the
settings turns it off. When GatherBuddy Reborn gets nowhere for 5 minutes on the way to an item, the run buys it
instead, within its gil, and asks Universalis for its price in the same way (**Buy what can't be reached** in the
settings turns that off).

## What was changed from Market Ledger

- Renamed to Gil Ledger (internal name `GilLedger`), with its own settings, so it can be told apart from Market
  Ledger. Commands: `/gilledger` and `/gledger`.
- It talks to Gil Ledger's own site and database instead of kokos-tools.com, and says so.
- Spending is counted across pauses, the names of people who send tells stay off the site, and other bugs were fixed;
  code that wasn't used was removed.
- Market listings are read faster.
- Black and blue colors.
- The original's icon, release workflows and publishing notes were left out.

Since then (0.1.1 to 0.1.47): the site's new address, GatherBuddy Reborn lists made for each
run (and your own turned back on after it, or after a crash), a Site setup steps button while the plugin isn't linked,
gathering that takes the timed node opening soonest first (and another one while a node is closed or used up), helpers
that are turned off told apart from missing ones, deleting runs from the plugin, a History tab with Run again, crafting
in the job's best gear set, buying at any price (also from a run in progress), a choice to gather instead when a run
would go past its gil, a Plugins tab that installs the plugins it needs, more vendors found, market board searches that
find crowded names, a run for each of two game windows, runs picked up again after a reload or a crash,
failed steps that can be tried again, the food and medicine the crafts need bought when missing, waiting while
GatherBuddy Reborn is updated, buying from vendors with scrips and tomestones, vendors and other worlds tried when the
market runs out, aethernet shortcuts in cities, stuck walks freed, amounts counted from your bags when a run starts,
what can't be gathered bought instead, Run again getting materials your bags no longer hold, vendors you haven't unlocked
left out, materials another run used up gathered or made before the craft that needs them, walking with
MappingTheRealm, clearer wording, and bug fixes.
Each version's notes are at the end of [DETAILS.md](DETAILS.md), which explains how the plugin works, brought up to
date from the original's.

## Building

```sh
dotnet test GilLedger.Tests/GilLedger.Tests.csproj
dotnet build GilLedger.sln -c Release
```

To try your own build, add the full path of `GilLedger\bin\x64\Release\GilLedger.dll` under **Dev Plugin Locations** in
`/xlsettings` → **Experimental**.

## License

GNU AGPL v3, as the original is (see [LICENSE](LICENSE)). The Geist fonts are under the SIL Open Font License, and the
icon paths are Lucide's (ISC).
