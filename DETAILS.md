# Gil Ledger (Dalamud plugin): the details

How the plugin works, where things are, and why. It began as koko's Market Ledger 0.1.2 (AGPL-3.0),
and most of what's here is its reference, brought up to date for Gil Ledger. The site's side (the
planner that writes a run, the database functions, the pages) is the Gil Ledger site: `public/planner.js`
writes a run, `supabase/schema.sql` has the database functions; the run's shape is this plugin's
`GilLedger/Core/RunFile.cs`. The protocol keeps the original's names on purpose ("market-ledger-run",
`ml_plugin_…`, `mlp_` tokens, the "market-ledger:" key).

## The idea

The site works out what's worth making for gil (prices, your levels, what you hold) and writes it
as a **run**: steps in order, each with the items it gets and how many must be in your bags once
it's done. The plugin carries a run out, but it does the work itself only where nobody else does:
it asks the plugins you already use. **Artisan** crafts, **GatherBuddy Reborn** gathers,
**Lifestream** travels and **MappingTheRealm** walks (or vnavmesh, which it replaced, while that's on); the plugin's own clicks take things from your
retainers at a summoning bell, buy from vendors and on the market board, and entrust what was made
(Decorium's plugin's errand code, which recorded each of those clicks in the game). Only one
of them drives at a time. Every step's progress is read from your bags, so a step stopped halfway
starts again from what your bags hold, and the site sees the same numbers.

The other way round, the plugin tells the site who you are (your crafting and gathering jobs'
levels, gil, free slots), what you hold, and what your retainers list and sell.

## Things to know before using it

- **It drives your character and spends gil.** It moves you, teleports, visits other worlds, talks
  to NPCs, buys and takes from retainers. Nothing is bought above a line's price (`maxPrice` on the
  market, the vendor's price) or past the gil agreed on the site when the run was sent (`maxGil`),
  your own market ceiling, or your gil; every purchase question is checked against the price
  chosen before it's answered. A run sent with **Buy at any price** ticked (`anyPrice`) skips the
  gil agreed and the vendor's price, and each line's `maxPrice` once no world has the item within it
  (`MarketRule.NoLimit`); your market ceiling and your gil stop it, the cheapest listings still first. Food and medicine
  for the crafts, bought only when **Buy consumables if needed** was ticked, have no price for each but a limit of their
  own (`consumablesGil`), apart from `maxGil`, gone past only at any price and once no world has them within it. A run in progress can be sent to buy at any price
  from the plugin too (**Any price** in its controls, `RunEngine.BuyAtAnyPrice`, kept across reloads in
  the run's own file, `RunRecord.AnyPrice`; the site is told, `anyPrice` in the progress). When a market board has listings the run could only buy by going past the
  gil agreed or a line's price, it pauses and asks (`RunEngine.AskOverLimit`, `GatherInstead.Build`): each item
  still to get with its market price, and for those you can gather (the site sends each market line's node as
  `gather`; your job level and GatherBuddy Reborn checked) the zone and about how long, timed windows waited for.
  **Gather instead** adds gather steps right after the market step and leaves its lines for those items with
  nothing to buy (`GatherInstead.Apply`, kept across reloads in `RunRecord.GatherInstead`; the site shows
  the added steps from the progress); **Buy anyway** is Any price; **Decide later** leaves it paused, and Resume
  asks again. It pauses on anything it didn't expect.
- **Automation is against Square Enix's terms of service**, like every third-party tool, and this
  one acts in the game. Use it where you're happy to; don't talk about it in the game.
- **Entrusting to a retainer hasn't been tried in the game yet.** Runs have bought from vendors and on the market,
  gathered, crafted and taken things from a retainer's bags there; none has entrusted to one. It compiles against
  Dalamud 15 and its Core is unit-tested; the clicks come from Decorium's plugin, where they were recorded working. The
  clicks not yet seen working anywhere (entrusting's) hold the run until
  you press Continue, until you turn on **Trust the new clicks**.

## A run (`Core/RunFile.cs`)

The run file is the site's (`public/app.js` writes it from `public/planner.js`'s plan), in camelCase JSON: `format` "market-ledger-run", `version`
1, `id` (the site's uuid), `name`, `createdAt`, `character`, `targets`, `maxGil`, `steps`,
`estimate`, `anyPrice` (true only when ticked: buy past `maxGil` and each line's price), `consumablesGil` (only when
**Buy consumables if needed** is ticked: the most the crafts' food and medicine may cost, apart from `maxGil`), `buyOn`
(where the site was set to buy: Universalis' data centers, or one world; not in a run sent by an older site), and
`restOf` (the run whose steps left it carries on), `continues` (true only on a Retry's new run: steps of another, with their needs as they were). Each step has an `id` and a `kind`:

| kind | lines | done by |
| --- | --- | --- |
| `withdraw` | item, amount, need, `retainer` (a retainer's name, or "Saddlebag") | the plugin, at a bell |
| `vendor` | item, amount, need, `price`, `npc`, `zone`; for scrips or tomestones, `currency` (its item) and `gives` (items in one exchange, 1 when left out), with `price` what one exchange costs | Lifestream, MappingTheRealm, the plugin |
| `market` | item, amount, need, `maxPrice`, `world` (null: any), `hq` | Lifestream, MappingTheRealm, the plugin |
| `gather` | item, amount, need, `job`, `zone`, `timed` (spawns, duration) | GatherBuddy Reborn |
| `craft` | one `line`, with `recipe`, `job`, `crafts` | Artisan |
| `entrust` | item, amount, need (what's **left** in your bags after) | the plugin, at a bell |

`RunFile.Parse` checks it all and says in words what's wrong (another format or version, a kind it
doesn't know, a recipe Artisan can't take (above 65,535), two steps with one id, a line with no item
or count). `RunProgress` is what goes back (`status`, `step`, `steps[{id, state, done, of, note}]` (and `step` for one added here, below),
`spent`, `startedAt`, `updatedAt`, the newest 40 `log` lines newest first, `message`, and, when there's
something to say, `doing` (what it's doing now, in words), `heldForYou` (true while it holds for you
in the game), `consumablesSpent` (what of `spent` went on food and medicine), `anyPrice` (true when it buys at any price, ticked
on the site or chosen in the plugin) and `shift` (below)); statuses and states are written in the site's lower-case words (`RunWords`).

**Counted again at the start** (`RunAgain.Shift`, tested). The site counts each `need` from the bags it was last told of, which
may be minutes old, or from before another run. So when a run starts, the needs of what it gets for you are moved by what came or
went since, and it gets as many as you asked for. What its crafts use up keeps its need: enough for them is what's wanted. Not for
a run that carries on another (`restOf`, `continues`). Kept with the run (`RunRecord.Shift`) and told to the site (`shift` in the
progress), whose Carry on in a new run moves them the same, and from which it's read back should the record here be lost.

**Materials gone since it was planned** (`Core/Materials.cs`, tested; `GetMaterialsBefore`). Before each craft, what the crafts
still to do take is counted against your bags and what later steps get. What's short and can be gathered at your level is
gathered first, and a part that can be made is made (with what it takes gathered too), in steps put right before that craft
(`s3-g1`, `s3-c1`; kept in `RunRecord.Materials`). Where each item is gathered and what makes it come from the game's data
(`Game/GatherNodes.cs`, `Game/PartRecipes.cs`, as the site's; no recipe from a master book, unless the run has it). Once for each
time a craft begins, when Artisan is idle: during a craft its materials have left your bags and its item isn't there yet. Left alone:
what's in a step you skipped, a part whose craft failed (Retry), and anything for a craft that can't be made anyway. A retainer
with less than planned doesn't pause the run when the rest can be got that way (`RestGotLater`). On 28 December 2026 a run's 24 Wind
Crystals, counted on when it was planned, had been used by the run before it, and five of its eight steps fell short. Seen working in
the game since: the next run for the same items gathered the 24 right before the craft that takes them, and every step went
through. Not yet seen there: a part made this way, and a retainer with less than planned.

**Run again gets what's gone** (`RunAgain.TopUp`, tested; the site's `topUp` does the same for its Run again and step editor). A run
is planned with what your bags held, so its steps may get only part of what its crafts use. Made again, the last step that gets such
an item gets the rest too (never a withdrawal), a craft that makes one makes more, and what no step gets is said. The gil agreed stays.

**Steps added here** (gather instead, buy instead, materials gone) are in the progress whole (`steps[].step`): the site's run page
says what they get, and its Carry on in a new run takes those not done in place of the lines they stand for.

**The counts** (`Core/Steps.cs`, `StepMath`, tested). A line's `need` is how many of the item must be
in your bags once its step is done (for an entrust line, how many are left after); `amount` is how
many the step itself gets. So done = what's in your bags past `need − amount` (for entrust, what's
gone below `need + amount`), and a step is done when every line's need is met. A craft's syntheses
left are what's missing over its yield (`amount ÷ crafts`), never more than the step planned. "In
your bags" counts HQ with NQ, and collectables too (slot by slot: the game's own count leaves them out,
`InGame.BagCount`), as the site counts a need; a market line that wants HQ (`hq: true`) buys
HQ listings only, and one without `hq` takes either.

## The run (`Session/RunEngine*.cs`)

Steps on the framework thread, one `Tick` a frame, as Decorium's errand runner does.

- **Start** (from the window, the HUD, or the inbox) checks first that you're logged in and free, with
  the character the run was planned for (a run naming another of your characters' keys is refused: its
  bags, retainers and gil aren't this one's), and that the helpers the run needs are installed. Then the
  plugin **takes the run from the site** (`ml_plugin_run_update` with "accepted": the site gives a run
  sent to one plugin, once, and not one stopped there meanwhile); only when the site says yes is a run
  in hand stopped (the window asks you before; its last word still reaches the site) and this one
  begun. Something that came up during the asking (combat, say) leaves it in hand, paused.
  AutoRetainer is held (its "suppressed" state) when Settings → Hold AutoRetainer is on, and let be
  when the run ends. With two game windows open it runs in the first only (its IPC isn't there in the other:
  `AutoRetainer.NotHere`), so the other's run says there's nothing to hold.
- **After this run**: a run you marked so starts (taken from the site the same way) when the run in hand
  is done; not when it was stopped or failed.
- **Unloading the plugin** (or the game closing) stops whatever the step started and leaves the run
  paused ("The plugin was unloaded."); the site hears so (the plugin waits 2 s at most). The run is
  kept in a file of its own (`runs/<its id>.json` in the plugin's config folder, `Core/RunStore.cs`), and on the first inbox after loading the plugin picks it up again,
  paused, from the progress the site kept (steps through, skipped or failed stay so; gil spent still
  counts against `maxGil`); Resume carries on from your bags. When the site doesn't send the run back
  (its inbox's `active` entries carry `run` and `progress` once the site has them), the site is told it's
  stopped. Runs another install has in hand are never touched. While it holds a run, the plugin tells the
  site at least every 45 s whatever the run's status (see `ml_plugin_run_update` below).
- **Each step**: if your bags already have it, it's done at once. Otherwise:
  - *gather* and *craft* are handed to their plugin (below), and watched.
  - *withdraw*, *vendor*, *market* and *entrust* are lists of parts (getting to a bell, opening a
    retainer, buying one line…), each part small actions in a `StepQueue` (`Core/StepQueue.cs`, from
    Decorium): every wait has a timeout, every click is logged, at least 0.3 s between clicks.
    When the parts are through and a line is still short, the run pauses and says what's short.
- **Pause** (you, the site, `/gilledger pause`, or anything unexpected) stops whatever the step started
  (walking, travel, auto-gather, Artisan's Endurance) and closes the windows it opened; **Resume**
  starts the step again from your bags. While the run **waits for you** (a click not yet seen working,
  a list to import into GatherBuddy Reborn, something to do by hand), Continue (the window's or
  the HUD's) or `/gilledger resume`, all in the game, is the go-ahead; the site's resume isn't (it's said
  in the progress): what's held is held for someone watching the game.
  **Retry** (beside a step's Failed, or for every failed step in the run's controls) sets the step waiting again, with the
  failed ones before it that make or get what it's made of (`Core/RunRetry.cs`): they come right after the step in hand,
  and a paused run carries on with them. For a run that has ended, it sends the site a new run of just those steps
  (`ml_plugin_run_again`) and starts it, with `restOf` only when it has every step not done (the site's Carry on in a new
  run goes away then). A failed craft makes only what it was short of when it failed (`RunRecord.ShortBy`, `Needs`); other
  lines keep their need, so nothing is bought or made twice.
  **Skip** marks the step skipped and goes on. **Stop** ends the run and lets go of everything.
- **A craft that falls short** (Artisan stops with fewer made than needed, or makes none: the site
  leaves out materials nobody can get) marks its step failed with a note and the run goes on; the
  end says how many steps fell short.
- **Safety, every frame**: combat, a duty or a duty pop, a cutscene, logging out, being knocked out,
  another character logged in, a zone change no travel asked for (gathering may change zones:
  GatherBuddy Reborn travels) pause the run with the reason. Something going wrong in the plugin's own
  code fails the run (everything let go of first), rather than trying again every frame. A tell pauses it (Settings → Pause on a tell, on by default; who sent it is never said to the site). Bags: no
  purchase or retrieve that would eat into the slots you keep free (Settings, 5 by default), and
  gathering pauses when your bags come down to them. Before each purchase: your gil, the run's gil
  left (`maxGil` less everything spent but consumables; no limit at any price; for consumables, `consumablesGil` less
  what they've cost, or no limit once `pastPrices`), your market ceiling (Settings, 0: none), the line's own
  gil (its amount at `maxPrice`, tax included, kept for the line across pauses and resumes; none at any price once `pastPrices`, nor for consumables); after it,
  what was really spent (a listing dearer than shown pauses the run). A purchase answered yes to and not
  seen yet (a run paused meanwhile, or a listing that didn't show in the 10 s after the Yes and was passed) is
  counted once its item or its gil shows, and nothing more is bought until that's known (20 s from the Yes at
  most). A purchase is counted at no less
  than its price even while the game hasn't taken the gil off yet. (The site's `maxGil` includes the board's 5%:
  a run made by hand agrees its lines' amounts at `maxPrice` with tax, unless you set your own; a
  planned run agrees its estimate plus 15%.)
- **The site's commands** (pause, resume, skip, stop), from `ml_plugin_run_update`'s answer (the
  site hands each over once), are obeyed when Settings → Let the site pause and stop is on; when it's
  off, the next progress's `message` says the command was left. A run the site refuses progress for as
  no longer its own (hint `run`: stopped or deleted there) is stopped here too.

### Gathering (`RunEngine.Helpers.cs`, `Ipc/GatherBuddy.cs`)

GatherBuddy Reborn's auto-gather gathers from its enabled **auto-gather lists**; a list's quantity is
how many to own in all (`AutoGather.Gather.cs`: it gathers while `GetTotalCount() < Quantity`), which
is what a run line's `need` is. What its IPC offers decides how the list gets there:

- **With list IPC** (the fork HenryBaylis/GatherBuddyReborn, branch `feature/autogather-list-ipc`, its
  IpcVersion 5; found by asking `GetAutoGatherLists`): the plugin makes a list for the run ("Gil
  Ledger · <run>", `SetAutoGatherList` with item → need), turns your own enabled lists off meanwhile,
  turns the run's on (`SetAutoGatherListEnabled`; GatherBuddy's own perception and bait checks may
  refuse, and the run pauses saying so), then auto-gather on (`SetAutoGatherEnabled(true)`). When the
  run ends, or the plugin unloads, the list is deleted and your lists are turned back on (not on a pause). A run that's
  stopped, skipped on or unloaded while it's paused leaves auto-gather, walking, travel and open windows alone: they may be
  yours or another plugin's by then. Which
  they are is kept with the run before they're turned off (`RunRecord.GatherList`, `ListsOff`), so after a crash
  they're put back when the run is picked up, or found gone from the site (`GatherLists.PutBack`, tested; tried
  every 5 s until GatherBuddy Reborn's lists can be reached). One renamed, deleted or on already is left alone.
- **Directly** (upstream GatherBuddy Reborn: its IPC has auto-gather on/off and its status, but none of the list
  calls above; its maintainers turned those down in pull request 638 and, on 8 Dec 2026, added their own gathering
  IPC instead: `AutoGather.StartList`, which gathers until the bags hold each count with a temporary list, its run
  status, a RunFinished event and Stop. Gil Ledger doesn't use that yet): the same is
  done in its loaded code (`Core/GatherBuddyDirect.cs`), through the methods its Auto-Gather tab's buttons
  use, so its saving and its perception and bait checks run as they do for you: `GatherBuddy.AutoGather`
  (static) → `_plugin` → `AutoGatherListsManager`, with `AddList`, `ToggleList` and `DeleteList`, and the
  items from `GatherBuddy.GameData.Gatherables` / `.Fishes`. Only the newest load of it is used (an update
  leaves the old one behind for a while). Checked against 7.5.8.9 (commit 24f24fd, 28 Nov 2026); what it uses
  is unchanged in 7.5.8.30 (commit cde1b8f, 22 Dec 2026). Runs have gathered in the game with 7.5.8.36 and, on
  31 Dec 2026, 7.5.8.40 (walking with MappingTheRealm). Since 7.5.8.33 it can walk with
  MappingTheRealm too (its own setting, "Navigation plugin"; "Auto" takes the one that's there). Left on vnavmesh with
  vnavmesh gone, it waits for you to walk to the nodes ("No Nav Mode"): after 30 s of that, standing still with nothing
  gathered, the run pauses and says what to set (`NoNavigation`, tested).
- **By hand**, when neither works (a version whose code moved; the reason is in /xllog as a warning):
  the step waits for you with the list as text to copy, in the TeamCraft format its Auto-Gather
  tab's **Import from TeamCraft** reads ("280x Ra'Kaznar Ore", one a line). You make a list, import it,
  leave only it on, and press Continue; the plugin turns auto-gather on. The Plugins tab says which way
  it's going. (Its `/gather` commands only mark a node and teleport; they don't gather a count, so
  they're not used.)

Then the plugin watches your bags: done when every line's need is met (auto-gather off). Auto-gather
waiting (`IsAutoGatherWaiting`: a timed node's window isn't open) shows as the run *waiting*, with
the window's Eorzea time when the line has one ("Waiting for Claro Walnut Log's window at 16:00 ET
(in 4 min)"). The site puts timed nodes in steps of their own, one for each zone and window. So the run
waits no longer than it must, gather steps one after another are taken in the order their
nodes open (`Core/Steps.cs`, `GatherOrder`): a step is begun only when no other gather step of that row,
not begun yet, opens sooner (an untimed node is open now; on a tie the earlier step goes), and one passed
over comes back before the run goes past the row (to its crafts). It's looked at again all the while
auto-gather waits (`GatherOrder.Meanwhile`): when another step of the row opens strictly sooner, the run
goes to it and comes back (not when the lists are imported by hand: each change would ask for that again).
A timed node gives only so much each time it opens: when something was gathered since it opened and
auto-gather has then been idle for 20 s, the node is taken as used up until its next window (`NodeWatch`),
also after a pause or a reload (`RunRecord.NodesUsedUntil`). Auto-gather
waiting with no timed window still to open (GatherBuddy's "No available items to gather": it can't
gather them at your level, or it counts your retainers' items too, its **Check Retainer Inventories**
setting with Allagan Tools, while the run counts your bags only) pauses the run after 90 s, saying so;
so does auto-gather turning itself off for 5 s with lines still short (with GatherBuddy's own status),
or GatherBuddy loaded but not answering for 30 s, or turned off for 5 minutes (`GatherAwayWait`; the run says it's
waiting for it, also when it's off as the step begins: `gatherToBegin`). When it answers again before that with
auto-gather off, it was updated or reloaded: the run's list is made anew and auto-gather turned on
(`GatherAfterRestart`). GatherBuddy's status lines go to the run's log as they change. (GatherBuddy counts normal quality only; the run counts
HQ too, so it may gather a little more.)

The crystal bag holds at most 9,999 of each shard, crystal and cluster. GatherBuddy doesn't take one when a swing's
worth wouldn't fit, but still counts it as to be gathered, and goes on from node to node. So the run pauses and says the
crystal bag has no room (`Core/Steps.cs`, `Crystals`, tested): at 9,999 once nothing else is still to come, and from
9,950 once nothing of the step has come to your bags for 3 minutes.

### Crafting (`RunEngine.Helpers.cs`, `Ipc/Artisan.cs`)

Auto-gather off first; Artisan idle first (`IsBusy`, waited for up to 3 minutes); and no longer
gathering (`InGame.Gathering`: auto-gather turned off with a node's window open leaves you "gathering",
when the game refuses gear changes and crafts, and Artisan turns itself off after five refusals), the
node's window closed for you, the run paused when you're still gathering after 30 s. (The other way round, a gather,
market, vendor or retainer step, or a gear change, waits until you're out of crafting, `OutOfCrafting`: Artisan leaves
its log open when it stops itself, and the game takes no teleport while "preparing to craft". The craft under way is
waited for, then the log closed; paused after 3 minutes. A market, vendor or retainer step waits until you're no
longer gathering too, `OutOfGathering`: the same window closed, the same 30 s.) Then the job's saved
gear set with the highest item level is put on (`GearChoice.Best`, from `RaptureGearsetModule`, a set
missing its main hand left out; among equals the lowest number), once the game isn't busy (a market board
just closed; 5 s at most), asked again every 1.5 s and waited for up to 5 s, so Artisan,
already on the job, keeps it; no set, or one that didn't go on, is left to Artisan and said in the log.
Consumables: the food, medicine and manuals Artisan is set to use for the recipe are read in its loaded code
(`Core/ArtisanDirect.cs`; its IPC can't say them), left out where Artisan leaves them out (a job far above the
recipe's level, quick synthesis). A run with `consumablesGil` counts how many its crafts left take beyond what you hold
(`Core/Consumables.cs`, 55 s a craft) and adds a market step that buys them: before its first market step, or right
before the craft that lacks them. They're bought on the world you're on, else on the other worlds the run may buy on ("Other worlds" below), only in the
quality Artisan uses, within `consumablesGil`, your market ceiling and your gil. At any price, what no world has within
`consumablesGil` is looked for once more without it (`RunEngine.AtAnyPrice`), the boards read already too, by what they
were seen to list (`Elsewhere.WithSeen`). Right before a market step, the run doesn't go home in between. Skipping that step means doing without for the rest of the run.
When Artisan would refuse to craft for want of them and they can't be bought (not ticked, or not sold on the market),
the run pauses and names them. If Artisan's settings can't be read (another version), it crafts as before.
Then `Artisan.CraftItem(recipe, syntheses left)`, which selects the recipe and starts its Endurance mode
for that many. Watched through your bags; Artisan going idle for 4 s with the line short ends the step
as fallen short (above); Artisan busy for 10 minutes without one more made (stuck on a window) pauses
the run. Pausing or stopping uses `SetEnduranceStatus(false)` (the craft under way
finishes). `GetStopRequest` is read: true (Artisan entering a duty, or another plugin asked) pauses
the run. **Why not `SetStopRequest` to stop it**: in Artisan's source (`IPC.cs`, `StopCraftingRequest`)
setting it true turns Endurance off, the same as `SetEnduranceStatus(false)`, but the flag stays set,
and setting it back to false *resumes* crafting (`ResumeCrafting`), and Artisan clears it by itself
after a duty when you have "resume after duty" on: a stop request left behind could start the
run's recipe again later. So the plugin stops Endurance directly.

### Retainers (`RunEngine.Retainers.cs`)

A summoning bell within 60 yalms, else Limsa Lominsa's (its aetheryte, Hawkers' Alley), walked to.
On another world, it goes home first (retainers come only there). AutoRetainer held when Settings says
so (and, if it's mid-cycle, waited for up to 15 s). The bell, the retainer by name in
its list (`RetainerList` [i:2, u:row]), their greeting clicked through, **Entrust or withdraw
items**, then for each line each stack's item menu and **Retrieve from Retainer** (the whole stack,
never "Retrieve Quantity"), until the line's need is met or the retainer has none left. Withdraw lines
naming the saddlebags ("Saddlebag", the place name the plugin reports) wait for you to take them
out by hand (their window isn't one the plugin drives). Entrust goes to the first retainer in the
bell's list: each whole stack whose size doesn't take the bags below the line's need, from your bag
window's item menu, **Entrust to Retainer**; a stack bigger than what should go is left for you.
Taking items out has been seen working in the game, so it goes ahead by itself. Entrusting is a guess (held for you until
trusted); done by hand meanwhile, the run notices (the count moved) and carries on. A retainer's crystals are looked for too
(its crystal container); should the game ask how many to take (crystals may), the run pauses for you to
take them by hand. Crystals go to the crystal bag, so they're counted there and need no free bag slot.

### Vendors and the market (`RunEngine.Buying.cs`, `Game/Vendors.cs`)

**Vendors**: the game's gil shops and who sells what are read once in the background when the plugin
loads (`Vendors`, from Decorium's VendorData: GilShopItem, each NPC's ENpcData through
TopicSelect, PreHandler and CustomTalk (with the menu headings on the way, `Core/ShopMenu.cs`, tested), their Level spots, and the layout files of every zone with an
aetheryte and of the residential wards, where some cities' merchants and the housing districts' vendors stand;
items behind a quest or achievement left out; a shop its NPC only offers after a quest, as the allied societies'
vendors do, once you've done it, and a housing district's vendors once you've done the quest that opens it). A vendor line goes to
the NPC and zone the site named when one matches, else to one of the cheapest whose aetheryte you've attuned to: together, a
step's lines go to few vendors (`Core/VendorStops.cs`, tested), whoever sells most of what's left first, and outside the
residential districts when it takes no more stops. When an NPC's menu doesn't have the shop after all, what was to be bought
there is bought from someone else (`WithoutShop`, `OtherVendors`); the run pauses only when nobody else sells it. Lifestream teleports there
(or, for a residential district, its city's Residential District Aethernet to ward 1), MappingTheRealm walks
to them (the path ending within reach, `PathfindAndMoveCloseTo`; one behind a counter, whose own spot the
floor doesn't reach, is talked to from within 4.5 yalms, after a walk to the nearest floor that reaches
it, `NearestPointReachable`), the plugin talks to them, without the game's line of sight check, so wherever the camera is
(when their shop doesn't open after three tries, what's to be bought there is bought from someone else: `WithoutVendor`),
picks the shop in their menu by name, and buys in lots of up to 99
(`Shop` [i:0, row, count, empty]), the yes/no answered only when it names the price and the item.

**Gear you can't equip** (`AsksCantEquip`, `BuyUnequippable`): on the job you're on, say, the game asks once more, without
the item or its price, and its Yes waits for a checkbox ("Purchase despite being unable to equip."). The question is known
by the game's own text (its Addon sheet, in your language) and answered only about a purchase the plugin has just chosen and
checked, on the market board and in vendors' shops; any other question is still said no to, or left to you.

**Gear in the Armoury Chest** (`Gear` in `Core/Steps.cs`, tested; `RunEngine.Have`): the game may put new gear there in place
of your bags. A run notes what the Armoury Chest and what you wear held of its gear when it began (`RunRecord.Stowed`), and
what came since counts as come. A run of what an ended one left (Retry, or the site's Carry on in a new run) has that
run's note (`RunStore.KeepGear`, in `runs/gear`, the last 20), so gear it got already isn't bought again. Entrusting goes
from your bags, so an entrust step first waits for you to move what's in the Armoury Chest there.

**Paid for, not seen** (`SettlePurchase`, `RunRecord.NotSeen`): when a purchase's gil (scrips, tomestones) is gone and its
item isn't in your bags or Armoury Chest, the run pauses saying so, and nothing more of that item is bought. Resume looks
again: if it still isn't there, the run asks once whether to buy another (Resume) or go on without (Skip).

**Before a walk**, what it goes to is looked for for up to 10 s (again after an aethernet ride), and the run pauses only when it's still not there: on
28 December 2026 a run came to Limsa Lominsa and looked for the market board before anything around it had loaded.

**A walk that's stuck** (`Core/Unstuck.cs`, tested; `RunEngine.WalkSteps`), under way but not moving for 6 s: the run's log
says where you are, what the game is doing and where the path goes next. Then you jump, step 4 yalms aside and walk on (and
when another plugin is holding vnavmesh still, it's released first). MappingTheRealm stops by itself after 1.5 s of standing
still and works the way out again, a few times, then ends the walk: those times are added up, and a walk that ends that way
counts as stuck (`StillWatch`, tested). After three steps aside (one side, the other,
back) the walk starts once more from the zone's aetheryte, and then the run pauses. One step aside freed a walk in Solution Nine on 26 December 2026.

**What walks** (`WalkWith`, tested; `Ipc/Navigator.cs`): MappingTheRealm replaced vnavmesh on 31 December 2026 (vnavmesh's own
page says to install it). It answers vnavmesh's calls under their old names while vnavmesh is off or not installed, so
those are what the plugin still uses, with either: vnavmesh while it's on, else MappingTheRealm. While MappingTheRealm is
taking you somewhere itself it turns other walks down: the run waits for that (2 minutes at most before a walk), then walks on.
Its own calls (`IPC/MappingTheRealmIpc.cs` there) aren't used yet, but for the one that says so; it keeps the old ones "for now".

**The aethernet** (`Core/Aethernet.cs`, tested; `Game/AethernetMap.cs`; `RunEngine.AethernetSteps`): before any walk in a city
(to a vendor, a market board or a summoning bell), the aethernet is taken when it leaves at least 60 yalms less to walk,
between stops you're attuned to in the same zone (Lifestream's `AethernetTeleportById`). A stop that can't be got to is
left, and you walk. The stops' spots come from the zone's `planmap.lgb`.
When it doesn't take you, you walk, and that zone's aethernet isn't tried again in the step. Seen working in Old Sharlayan, Solution Nine and
Limsa Lominsa on 26 December 2026. The board nearest Limsa's aetheryte is 45 yalms from it, so a run arriving there walks to it.

**Scrips and tomestones** (`RunEngine.Exchange.cs`; `Core/Coins.cs`, tested): `Vendors` also reads the shops that take
crafters' and gatherers' scrips and Allagan tomestones, never others' (SpecialShop, reached as the gil shops are, or as a
page and list of an InclusionShop, the Scrip Exchange): one item for one such currency, its quests done
(`InGame.QuestDone`). The price is what one exchange costs, checked against the line's; no gil limit counts them, only what
you hold, and no other currency is spent. The windows (`InclusionShop`, `ShopExchangeCurrency` and their questions) are
driven as GatherBuddy Reborn's VendorInteractionHelper does (Apache 2.0; its values, not its code): the row is found by the
item's id in the shop's own list, and the question answered only when it names the item, in its values or
the texts it shows; one that still doesn't after 1.5 s has its words put in the run's log and waits for your Continue,
new clicks trusted or not. Both kinds of shop were seen working on 2026-12-26, so their purchases go ahead by themselves.

**When the market runs out** (`RunEngine.GoToVendors`): once the last planned board is closed, a vendor is gone to for
each item still missing, once for each currency each time the step runs: for gil at no more than the item's highest price
on its lines (at any price too) and, unless it's at any price, within what's left of their gil, else for scrips or tomestones, as many as those you
hold buy. What's still missing then is looked for on other worlds; at any price, a dearer gil vendor comes after those, unless a listing known costs less.
Not for food and medicine, or an HQ line. Off with **Try vendors** in Settings.

**The market**: lines grouped by world (yours, and "any", first); for another world, Lifestream's
world visit from Limsa's aetheryte, and back to your home world after. Only a world Lifestream says is
on your data center (`CanVisitSameDC`) is visited: its `ChangeWorld` would cross data centers too. Limsa's boards, the board
searched by the item's name (`ItemSearch` [i:9, …, s:name, s:name, …]). The game's own lists don't hold a
search by words' results, so its row is worked out (`InGame.GuessedSearchRow`): the board lists them in the
order of their IDs, every item sold there whose name holds the words (Leather is row 52 of 241); that row and
the two either side, then the first dozen, are opened by number (in view or not) until it's that item's, told
by the listings window's title, else the board's history for it (`BoardListings.Shown`, which can come late).
"None listed" only once the board has answered for that item; when it sent nothing (asked too often), the row
is opened again, three times. When the results are still the last search's (`MarketRule.OnOldResults`), the row is
opened twice more, then the name is searched for again, three times. When it can't be opened, or hasn't been in two minutes (`SearchLimit`), you're asked to, and the log says why. Its listings are
read as the game receives them (Dalamud's market board service, `Game/BoardListings.cs`), and bought cheapest
for what's still wanted first (`MarketRule.CostPerWanted`: a listing is bought whole, so 3 at 182 goes before
9 at 181 when 2 are wanted) while `MarketRule.WhyNot` allows (`Core/Market.cs`,
tested), each purchase's question checked to name the listing's cost (`BoardQuestionMatches`). A
listing gone before the question came is passed for the next, three times at most.

**Other worlds** (`Core/Elsewhere.cs`, tested; `RunEngine.Elsewhere.cs`): once the vendors have been tried too, what's
still missing is looked for on the other worlds the run may buy on (its `buyOn`, else only the worlds its market
lines name). Universalis is asked for the items' listings there (`Game/Universalis.cs`: item ids and places, nothing
else), and the world that gets the most for the least, a further trip counted as 1,500 gil, is visited; then again for
what's left, four worlds at most each time the step runs, before going home. A board read since the step began isn't
gone back to. The purchases are the board's own, checked as any other: at most the highest price
of the item's lines, with what's left of all their gil. An item listed only above the run's price is looked for elsewhere
too, before the run asks (Gather instead or Any price); the gil agreed running out is asked about at once, unless
a vendor may have the item: then after going there. At any price nothing is asked: once no world has an item within its
lines' price, it's looked for once more without it (`RunEngine.AtAnyPrice`), and bought where it costs the least by
Universalis and by what the boards read were seen to list, a trip to another world counted as 1,500 gil. Food and medicine
listed only past what's left of their own gil are looked for the same way, in the exact quality. Off with **Try other worlds** in Settings.

**Bought instead of gathered** (`Core/BuyInstead.cs`, tested; `RunEngine.GetsNowhere`): GatherBuddy Reborn never gives
up on a node it can't get to (up where you can't fly yet, or under water). When it has tried for 5 minutes with nothing
gathered, not counting the time it waits for a node to open, and has freed itself at least three times ("Advanced
unstuck in progress!"), the last within a minute (`GatherStall`), the item it's after is bought instead. Its IPC doesn't
say which that is: it's read in its loaded code (`GatherBuddyDirect.Target`). Universalis is asked for its price on the
places the run may buy on, and a market step is added after the gather steps in that row, so the rest is gathered first
and one trip gets all that couldn't be: at most the price of the listings it takes and 15%, within the run's gil. Past
that, or with no price known (Universalis silent, or **Try other worlds** off), the board step asks, as any other does.
Kept across reloads (`RunRecord.BuyInstead`). When the market board doesn't sell the item, or with **Buy what
can't be reached** off in Settings, it's left for last (`RunEngine.unreached`, `GatherOrder.Past`): the rest of that row of gather
steps is gathered, then the run pauses for it, and Resume tries it again. The run pauses at once when it can't tell which item it
is, or when the list was imported by hand and has others too.

**Collectables handed in meanwhile** (`Core/HandIn.cs`): with GatherBuddy Reborn's "Auto turn in collectables" on, it hands in
the collectables in your bags once enough have piled up, and a run that gets some would gather them over again. When it says
that's what it's doing and the run has a collectable anywhere in it, the run pauses (which stops the hand-in) and says to turn it off.

## Helpers (`Ipc/*.cs`, `LedgerSession.CheckHelpers`)

One wrapper per plugin; every call goes through `IpcGuard` (`Core/IpcCheck.cs`, tested): not
installed, another version's signature or a throw mean "can't", and each call's first failure is
logged once (at debug). The Plugins tab (`UI/Views/Plugins.cs`) shows each: where it stands in Dalamud's list of installed
plugins, by internal name (`HelperState`: not installed, turned off (or it didn't load), needing an
update (outdated, banned or retired), or running; `Ipc/Plugins.cs`), its version, and how its IPC
answered (`HelperIpc`: No, Partly, Ok, from a probe of its read-only calls). One not running has a
button: Install when missing, else Turn it on or Update it (Dalamud's plugin installer, searched
to it); the run's messages say the same ("Artisan is turned off (or didn't load): turn it on in
/xlplugins…"). Checked when the plugin loads, every 30 s while no run goes, on "Check again", and
whenever Dalamud loads or unloads a plugin (`ActivePluginsChanged`).

The same tab installs them, as Questionable's setup does, and only on a click. Dalamud
has no API for one plugin to install another, so `Game/PluginInstaller.cs` reaches Dalamud's internals by name
(the same ones ECommons' `DalamudReflector` uses): Install adds the plugin's repository (`Core/HelperRepos.cs`,
tested) to Dalamud's Custom Plugin Repositories, saves Dalamud's settings, reloads its plugin lists, reads that
repository's list and has Dalamud's plugin manager install the plugin (`InstallPluginAsync`, its arguments
matched by name, since Dalamud adds optional ones). Install all needed does each missing needed plugin in turn,
and installs go one at a time (Artisan and AutoRetainer share a repository); the repository list is changed on
the game's thread, where Dalamud's settings window reads it. A run that can't go without a missing plugin says
to install it from the Plugins tab.
A plugin turned off or needing an update opens Dalamud's installer at it. Each install says how it went in its
row and in chat, then the helpers are checked again. Should a Dalamud update move these, each step says so,
and the tab's Dalamud settings and Plugin installer buttons are the way by hand. Unlike Questionable's, it
never deletes a leftover plugin folder.

The IPC names, verified in each plugin's source (clones of 3–4 Nov 2026; vnavmesh's and MappingTheRealm's in December):

| plugin (internal name) | calls used | where in its source |
| --- | --- | --- |
| Artisan (`Artisan`) | `Artisan.CraftItem` (ushort recipe, int amount), `Artisan.IsBusy` → bool, `Artisan.IsListRunning` → bool, `Artisan.GetEnduranceStatus` → bool, `Artisan.SetEnduranceStatus` (bool), `Artisan.GetStopRequest` → bool | `Artisan/IPC/IPC.cs`, `IPC.Init`, lines 41–52 (commit a6118e6). `SetStopRequest` (line 49) exists and isn't used (above). |
| GatherBuddy Reborn (`GatherBuddyReborn`) | `GatherBuddyReborn.IsAutoGatherEnabled` → bool, `.SetAutoGatherEnabled` (bool), `.IsAutoGatherWaiting` → bool, `.GetAutoGatherStatusText` → string | `GatherBuddy/Plugin/GatherBuddyIpc.cs` (published by its EzIPC, `Plugin/EzIpc.cs`, prefix its InternalName; upstream main, commit a204f2f) |
| … lists directly (no IPC) | its `GatherBuddy.AutoGather` → `_plugin` → `AutoGatherListsManager` (`Lists`, `AddList`, `ToggleList`, `DeleteList`), `AutoGatherList` (`Name`, `Description`, `Enabled`, `Add`), `GatherBuddy.GameData` (`Gatherables`, `Fishes`) | `GatherBuddy/GatherBuddy.cs`, `AutoGather/AutoGather.cs`, `AutoGather/Lists/AutoGatherListsManager*.cs`, `AutoGather/Lists/AutoGatherList.cs`, `GatherBuddy.GameData/GameData.cs` (upstream main, commit 24f24fd = 7.5.8.9), and the names checked in its built DLL |
| … with list IPC | `.GetAutoGatherLists` → Dictionary&lt;string, bool&gt;, `.SetAutoGatherList` (string, Dictionary&lt;uint, uint&gt;, string?) → int, `.SetAutoGatherListEnabled` (string, bool) → bool, `.DeleteAutoGatherList` (string) → bool | the same file on HenryBaylis/GatherBuddyReborn `feature/autogather-list-ipc` (commit 240b220), and `AutoGather/Lists/AutoGatherListsManager.External.cs`. (Upstream's EzIPC publishes functions of at most one argument; the fork's, up to four, which these need.) |
| vnavmesh (`vnavmesh`) | `vnavmesh.Nav.IsReady`, `.SimpleMove.PathfindAndMoveCloseTo` (Vector3, bool, float range) → bool, `.SimpleMove.PathfindInProgress`, `.Query.Mesh.NearestPointReachable` (Vector3, float, float) → Vector3?, `.Path.IsRunning`, `.Path.Stop`, `.Nav.PathfindCancelAll` (only while a path is being worked out: it reloads the mesh); for a stuck walk `.Path.GetMovementAllowed`, `.Path.SetMovementAllowed` (bool), `.Path.ListWaypoints` | `vnavmesh/IPCProvider.cs`, lines 17, 25, 37, 42–47, 54–55 (commit 6fc8072; master, December 2026) |
| MappingTheRealm (`MappingTheRealm`) | the same names, while vnavmesh is off or not there, but for `.Nav.PathfindCancelAll` (its `.Path.Stop` cancels a path being worked out too) and `.Path.GetMovementAllowed` / `.SetMovementAllowed`; and `MappingTheRealm.IsPathing` → bool | `MappingTheRealm/Compatibility/LegacyNavigationIpc.cs`, `Travel/TravelHost.Endpoints.cs` (commit 7c5dd95, 31 Dec 2026) |
| Lifestream (`Lifestream`) | `Lifestream.Teleport` (uint, byte) → bool, `.AethernetTeleportById` (uint) → bool, `.ChangeWorld` (string) → bool, `.CanVisitSameDC` (string) → bool, `.GoToHousingAddress` (AddressBookEntryTuple), `.IsBusy` → bool, `.Abort`, `.ExecuteCommand` (string; the "/li" fallback, only when the call itself isn't there: an answer of false is a no) | `Lifestream/IPC/IPCProvider.cs`, lines 35, 59, 65, 71, 78, 102, 167, 241 (commit b363201); the tuple in `Lifestream/Data/AddressBookEntry.cs` |
| AutoRetainer (`AutoRetainer`) | `AutoRetainer.GetSuppressed` → bool, `.SetSuppressed` (bool), `.GetOfflineCharacterData` (ulong) → its OfflineCharacterData (subscribed as object: Dalamud hands it over as JSON; `RetainerData`, `Name`, `RetainerID`, fields of AutoRetainerAPI's `Configuration/OfflineCharacterData.cs` and `OfflineRetainerData.cs`), `AutoRetainer.PluginState.IsBusy` → bool | `AutoRetainer/Modules/IPC.cs` lines 22–23, 27; `Modules/EzIPCManagers/IPC_PluginState.cs` line 15 (commit cc020df). It has no IPC to entrust or withdraw. Decorium's plugin asks "AutoRetainer.IsBusy", which isn't published. |
| Allagan Tools (`InventoryTools`) | `AllaganTools.IsInitialized` → bool, `.GetCharactersOwnedByActive` (bool) → HashSet&lt;ulong&gt;, `.GetCharacterItems` (ulong) → HashSet&lt;ulong[]&gt; (each CriticalCommonLib's `InventoryItem.ToNumeric()`: container, slot, item, quantity…) | `InventoryTools/IPC/IPCService.cs`, lines 571–593 (commit 70a9f41); `ToNumeric` in CriticalCommonLib `Models/InventoryItem.cs` line 832 |

## The site (`Core/SiteRpc.cs`, `Core/SiteLink.cs`, `Session/SiteSync.cs`)

Linked with a token from the site (its page The plugin): "mlp_" and 43 letters,
kept in the plugin's settings, never logged, sent only in the body of a POST to
`https://fezxrqpvwjujxpkmwynb.supabase.co/rest/v1/rpc/<function>` (`Core/SiteLink.cs`) with the site's
publishable key (as Raid Planner's plugin does). Only `ml_plugin_[a-z_]+` functions are ever called. A refusal is shown in
the site's own words when its hint is one written for players (`token`, `off`, `rate`, `size`, `run`,
`data`); `token` turns the link to Refused until you link again, `off` too but it's tried again every
10 minutes (and on linking again, even with the same token); `rate` holds that kind of call for 2
minutes (the Gil Ledger site sends neither `off` nor `rate` today; the plugin still understands them); `run` on the run in hand's update stops sending its progress and stops the run here (it was
stopped or deleted on the site); sales or listings refused as `data` or `size` aren't sent again. Calls run off the framework
thread, one of each kind at a time, waiting longer after each failure (5 s doubling to 5 minutes), and
paced as the original was under its site's hourly limits: at most 180 hellos, 30 holdings, 600 inboxes,
1,800 run updates, 180 sales and 450 listings an hour (and a few more run updates besides: taking a
run, and the last word on unloading). The Gil Ledger site has no hourly limits of its own.

| function | when | what |
| --- | --- | --- |
| `ml_plugin_hello` (p_character) | logging in, another character, every 10 minutes | `{ key, name, world, dc, jobs, gil, freeSlots }`; its `account` is shown as linked |
| `ml_plugin_holdings` (p_key, p_places) | when what you hold changes, at most every 2 minutes | each place `{ place, kind, items }`: Bags, Crystals, Currencies (kind `currency`: your currencies' balances, gil left out), Saddlebag (as last seen), each retainer (as last seen open, else Allagan Tools' count; 12 at most, the ones seen most lately). The site adds the places up itself, the currencies apart (up to 0.1.5 the plugin sent totals too, `p_items`; the site takes and ignores them). A currency changing (a scrip turn-in, say) is a change like any other (looked for every 10 s, sent at most every 2 minutes) |
| `ml_plugin_inbox` (p_known) | every 30 s; every 6 s while a run is in hand | `p_known`: the ids of the runs whose files the plugin has (in hand, and waiting), whose `run` and `progress` the site then leaves out (the files kept from before are used). The runs sent (read and checked: one that can't be read is logged and left out; one this plugin has had in hand isn't offered again; each one's `sent_at` kept as the site wrote it); a pending command it shows for the run in hand makes the next run update go at once; the first after loading, its `active` runs (`ActiveRun`: id, name, status, command, run, progress, `taken_key`), to pick up the one this install had in hand (carried on only by the character in `taken_key`) |
| `ml_plugin_run_update` (p_run, p_status, p_progress, p_sent_at, p_key) | taking a run (it sends "accepted", the claim, before it starts, with `p_sent_at`, the inbox's `sent_at` for the sending it has, so a run sent again since is refused); each change (at most every 2 s); every 15 s while running and at least every 45 s in every other status while a run is held (the site takes a plugin silent for 2 minutes to be gone: its Stop then finishes the run, and another plugin may take it over); each run's last word (done, stopped, failed; paused on unloading) | `p_key` on every call: the character carrying the run out (the site holds a run for one plugin and character; another's word on it is refused with `run`, and the run then stops here). `RunProgress`, the status never `sent` or `draft`; its answer's `command` (handed over once there) is obeyed. Last words are queued by run (`SiteSync.QueueFinal`) and sent before the run in hand's progress, again after a failure, until the site takes each (or refuses it as `run`, `data` or `size`): starting another run never loses the one put aside. On unloading what's queued goes at once, waited for 2 s at most |
| `ml_plugin_history` (p_limit) | while the History tab is open: on opening it, every minute, after a run's last word is taken, and on Refresh (10 s apart at least) | the runs that ended (done, stopped, failed), newest first, 30 asked for (50 at most): `{ id, name, status, steps, steps_done, spent, max_gil, any_price, started_at, ended_at, message, character }` each (`max_gil` with the consumables' limit in it), no file or log (`PastRun`) |
| `ml_plugin_run_file` (p_run), then `ml_plugin_run_again` (p_from, p_run) | Run again, in the History tab; `ml_plugin_run_again` alone for Retry on a run that has ended (`RunRetry.Make`, then started here) | the file of a run that ended (`{ run }`); then the new run, its needs counted from your bags (`RunAgain.Make`, as the site's `topUp` and `fill`), with a new id, sent at once (`{ id }`): it waits in Home like a run sent from the site |
| `ml_plugin_delete_run` (p_run, p_key) | Delete, answered yes: a run waiting in the inbox, or the one that ended here | the site deletes it (a draft, or a run another plugin or character has in hand and is heard from, is refused as `run`; one already gone answers `deleted: false`, fine too). Deleted, it leaves the inbox at once, is never offered again, and its queued last word is dropped |
| `ml_plugin_sales` (p_key, p_sales) | a retainer's sale history window read with new sales | `[{ retainer, item, hq, quantity, price, at }]`, at most 500 a call, each sale once (by its key) |
| `ml_plugin_listings` (p_key, p_retainer, p_items) | a retainer's sell list read and changed | `[{ item, hq, quantity, price }]` |

**The character's key** is the SHA-256 of "market-ledger:", the content id and this install's own
random salt (made once, kept in the settings), as 32 hex letters: the site never sees a content id.
**Jobs** are the eight crafters' and three gatherers' levels (`IPlayerState.GetClassJobLevel`), a job
not unlocked left out.

**What retainers hold** (`Game/HoldingsReader.cs`): whenever a retainer's inventory window is open its
seven pages and its crystals are counted (HQ and collectable copies as the item), and the saddlebags whenever the game
has them; kept in a file for each character (`holdings/<content id>.json` in the plugin's config folder,
`Core/JsonFolder.cs`; until 0.1.32 all in one `holdings.json`, still read for a character without a file), so they're still known
after a restart. Allagan Tools' counts fill in retainers not seen (`Holdings.FromAllagan`: each item
is CriticalCommonLib's `InventoryItem.ToNumeric()`, [0] container, [1] slot, [2] item, [3] quantity;
only the bag pages and crystals count, not what's on the market, worn or gil), named from the game's
retainer list or AutoRetainer's (a count it can't name, a company chest say, is left out). AutoRetainer's
character record reaches the plugin as JSON (Dalamud converts a type the plugin can't name through
Newtonsoft), read by `Holdings.RetainerNamesFromJson`, asked at most every 5 minutes. The retainer's
windows (sell list, sale history) are read once a second; what's waiting to be sent for one character
is dropped when another logs in.

**Your currencies** (`Game/HoldingsReader.cs`, `ReadCurrencies`; the place is built by `Currencies.Place`
in `Core/Ledger.cs`): read with your bags (every 10 s), sent as the place `{ place: "Currencies", kind:
"currency", items: { "<currency item id>": amount } }`, a place of its own that the site keeps apart from the
materials. Read from (FFXIVClientStructs, `FFXIVClientStructs/FFXIV/Client/Game/`):

- the **Currency container**, `InventoryManager.GetInventoryContainer(InventoryType.Currency)`
  (`InventoryType.cs:11`, 2000; `InventoryManager.cs:58`), every slot (`GetBaseItemId`, `GetQuantity`):
  gil, the Grand Company seals, Wolf Marks, Allied Seals, MGP and the Allagan tomestones are kept there
  (FFXIVClientStructs doesn't list its slots, so it's read whole). Until the game has sent it (just
  after logging in) no currency place is sent at all.
- `InventoryManager`'s own counters (`InventoryManager.cs`): `GetCompanySeals(1–3)` (:119; 1 the
  Maelstrom's Storm Seals, item 20; 2 the Twin Adder's Serpent Seals, 21; 3 the Immortal Flames' Flame
  Seals, 22: `Currencies.SealsOf`), `GetGoldSaucerCoin` (:110, MGP, 29), `GetWolfMarks` (:113, 25),
  `GetAlliedSeals` (:116, 27), and `GetTomestoneCount(item)` (:125) for every tomestone in the game's
  `TomestonesItem` sheet (Lumina, looked up once).
- **`CurrencyManager`** (`CurrencyManager.cs`, `Instance()` :8): every item in its `SpecialItemBucket`
  (:26: the White, Purple and Orange Crafters' and Gatherers' Scrips, Centurio Seals) and its
  `ItemBucket` (:72: Sacks of Nuts, Bicolor Gemstones, Skybuilders' Scrips, Trophy Crystals, the allied
  societies' currencies, ventures, MGF…), each by `GetItemCount(item)` (:205), so a currency the game
  adds later is sent without a change here. Its `ContentItemBucket` (:196: Island Sanctuary's
  materials, Bozjan Clusters), held only while you're there, isn't read.
- and `Currencies.Named` one by one (Centurio Seals 10307, Sacks of Nuts 26533, Bicolor Gemstones
  26807, Trophy Crystals 36656): `CurrencyManager.GetItemCount` when it `HasItem` (:220), else
  `InventoryManager.GetInventoryItemCount` (:64).

A currency read in two of these is counted once (the larger: it's the same balance); gil (item 1, said in
`ml_plugin_hello`), id 0 and nothing held are left out; each amount is at most 100,000,000, and 200
currencies at most (the lowest ids), as the site keeps them. Should reading them throw, only the
currencies are left out (said once in the log): the bags, saddlebags and retainers are still sent.
In the game, a character's
seals, scrips, tomestones, MGP, Bicolor Gemstones and others reach the site; the amounts haven't been compared one by
one. Which items the Currency container and the buckets hold is as FFXIVClientStructs' notes and other plugins
(GatherBuddy Reborn's vendor currencies) say.

**Listings** (`Game/RetainerMarket.cs`): while the retainer's sell list (`RetainerSellList`) is open,
the game's `RetainerMarket` container and each slot's price (`InventoryManager.GetRetainerMarketPrice`),
as Allagan Market reads them. **Sales**: while the retainer's sale history (`RetainerHistory`) is open.
Neither FFXIVClientStructs nor Dalamud describe that window, so its rows are found in its values by
their shape (`Core/Ledger.cs`, `SaleHistory`, tested on a made-up layout): an item's name (with the
game's HQ mark), then a price, a quantity and a time in seconds since 1970. **Not checked in the game
yet**: when the window's open and nothing reads, its values go to the log once (`/xllog`), to fix the
reader from.

## The windows (`UI/`)

Written by the UI side against `Session/LedgerSession.cs`: `Link` (Unlinked, Linking,
Linked(account), Refused(why)), `Inbox` (the runs sent, oldest first, "later" ones last), `Current`
(the run in hand as a `RunState`: file, status, step, each step's progress with its label, kind and
who does it, gil spent, the log, the message, what's being done now, about how long is left, whether
it's held for you, text to copy), `Helpers`, `Character`, `Notice`, and `Start`, `Pause`, `Resume`,
`Stop`, `SkipStep`, `Retry` (a failed step, or all of them), `RunAgain`, `Later`, `CheckHelpers`, `Refresh` (reads the token again). Both windows read it
each frame on the framework thread (where `Tick` runs too); what you press is queued and run after the
frame's drawing.

Both are drawn with the house kit of Koko's plugins (`UI/Kit`, from Raid Planner's plugin with
Glamourie's layout parts) in black and blue. The kit stays in the namespace `GilLedger.UI`: a
namespace `GilLedger.UI.Kit` would make every `Kit.Button(...)` resolve to it and fail to compile.

**The main window** (`MainWindow`; `/gilledger`, Dalamud's open button opens Home, its cog Settings):

- **Home**: the link (a blue box with Paste a token, and Site setup steps while unlinked or Get a token once
  the site refused the token; both open the site's The plugin page), who
  you're playing (name, world, gil, free slots), the run in hand (step, name, what it's doing, a bar
  for the whole run, steps / elapsed / left / spent of the agreed gil, its message, and Continue when
  it's held for you, Pause or Resume, Skip step, Retry for its failed steps, Stop, Open on your site), why the last Start
  didn't (`Notice`), and the runs sent from the site, each with Start now, a trash icon (Delete) and,
  while a run is in hand, After this run. A run that was stopped or failed (by you, by the site, or
  deleted there) shows its reason in a red box, here and in Run's Now. A run that ended has Delete,
  here and in Run's Now: it goes from Home and from the site (`ml_plugin_delete_run`); a run still in
  hand is stopped first.
- **Run**: the steps as a table (the one under way in blue, a bar with its count or its note such as
  "in 4 min"; beside Failed, an icon to retry that step), the log (newest first, each helper's name in its tint; only the rows in view are
  drawn), and Now, the numbers and the switches that matter while it runs. Under 700px wide, the
  right column goes under the left.
- **History**: the runs that ended, from the site (the last 30, newest first): each one's name, Done,
  Stopped or Failed, when it ended, its steps done, what it spent of the gil agreed (or at any price), how long it took
  and who ran it, and why for one that didn't finish; Run again, Open on your site, and Delete (asked
  first). Run again makes a new run with the same steps, each amount counted from what your bags hold
  now (so log in first), and what's gone from them got too, and sends it to Home, where you Start it.
  Refresh asks at once; the tab asks by itself every minute while it's open.
- **Plugins**: how many needed plugins are ready, Install all needed and Check again; each plugin, needed or
  optional, with what it does, where it comes from, its note, and its state (its version and whether its IPC
  answers once it runs; else turned off, needs an update or not installed), and Install (Add repository first if
  wanted), Turn it on or Update it. A switch shows what each is asked (and its IPC calls). Under them the way by
  hand, then what goes to the site and how the market board is used. The tab bar counts the needed plugins not
  ready, else those running whose IPC doesn't answer.
- **Settings**: the account (the token typed in a password field, checked to be `mlp_` and 43
  letters before it's kept; once linked only `mlp_••••` and its last four are shown; Unlink asks
  first), while running (the steppers keep free slots at 0–60 and the market ceiling to its steps)
  and the HUD.

Skip, Stop, Delete, Unlink and Start now over a run in hand ask first (a card over the window that takes
every click). The answer acts on what it asked about: a Skip answered after the step moved on skips
nothing, a Stop answered after another run started stops nothing.

**The HUD** (`HudWindow`): a small box with no title bar, sized to what it holds, top right the
first time and then where you leave it (ImGui keeps the place). It shows while a run is in hand, a
new one waits, or for 30 seconds after a run ends (Done, or Stopped / Failed with why; × puts it
away), when Settings → Show the HUD allows it; Dalamud hides it, as every plugin window, in
cutscenes, in gpose and with the game's UI hidden. It holds the step, a strip with a segment per
step, the step's count and what it's doing, step n / of and the time, Pause or Resume, and the way
to the main window (Run). On the market it shows the gil spent of what was agreed (or "any price"). Continue when
the run is held for you, Copy the list when there's text to paste. When a run arrives from the site
it asks "A new run from your site" with Start now and After this run (or Not now when nothing
is in hand); Start now over a run in hand asks there first ("… is stopped where it is (the site is
told), and this one starts") with Keep going and Stop it and start.

Drawing is kept cheap: strings for numbers that stand still are kept (`Memo`), ImGui ids with
numbers in them are made once (`Ids`), wrapped lines and text cut with "…" are kept per text, width,
face and size (`Lines`, `Txt.Fit`) but only once the fonts are built, and thrown away when Dalamud
rebuilds them (`Fonts.Ready`, `Fonts.Generation`). The fonts are made by the first window and let go
with the last (`Ui.AcquireFonts` / `ReleaseFonts`). The icons' Lucide paths are in
`UI/Model/IconPaths.cs`, game-free, and the tests read every one (a path the reader can't take
would otherwise throw the first time its icon is drawn).

## Settings (`Configuration.cs`)

Token; Pause on a tell (on); Keep free bag slots (5); Market ceiling (0: only the run's gil); Try vendors
(on); Try other worlds (on); Buy what can't be reached (on); Trust the new clicks (off); Hold AutoRetainer (on);
Show the HUD (on); Let the site pause and stop (on); Say pauses and stops in chat (on). The character key's
salt. Version 1, fields only added (a missing one is its default).

A run in hand isn't kept there but in a file of its own (`Core/RunStore.cs`: `runs/<its id>.json` in the plugin's
config folder): the character carrying it out, what each of its market lines has spent, whether you chose any
price or gathering instead, how far its needs were moved when it started, what's bought instead of gathered, the food and
medicine added, what failed crafts were short of, its gear in the Armoury Chest, what was paid for and not seen, its list in GatherBuddy Reborn and those of yours it turned off, and which timed nodes are
used up. So two game windows each keep their own run. It goes when the site has heard the run's
end, and when GatherBuddy Reborn's lists are back as they were (`RunStore.Forget`). Written onto the disk itself
(`JsonFolder.Write`); one damaged all the same is picked up from what the site has, saying what's forgotten. Until 0.1.32 one run
was kept in the settings (`RunInHand`, `LineSpent`, `AnyPriceRun`, `GatherInsteadRun`, `GatherInstead`):
`Configuration.MoveRun` moves it to its file, once.

## Commands

`/gilledger` (or `/gledger`) opens the window; `/gilledger stop`, `/gilledger pause`, `/gilledger resume`;
`/gilledger settings`.

## Layout

- `Core/`: game-free, unit-tested (`GilLedger.Tests` compiles these files directly, without
  Dalamud): the run file and progress, the counts, the market rule, pacing, the site's calls and
  token, holdings (currencies too) and sales, the IPC guard, Eorzea time, the step queue and window calls.
- `Game/`: reading and doing in the game (bags, retainers, vendors, the board's listings, the
  player, movement).
- `Automation/`: the windows and clicks, with where each came from (`ErrandTable`, `UiTable`,
  `GameUi`).
- `Ipc/`: one wrapper per helper plugin.
- `Session/`: the run (`RunEngine*`), the site (`SiteSync`), and the façade the windows read
  (`LedgerSession`, `LedgerTypes`).
- `UI/`: the windows (`MainWindow` with `Views/`, `HudWindow`) and the house UI kit (`Kit/`, Geist
  fonts embedded); `UI/Model/` is its game-free part (the icons' paths and their reader), compiled into the tests too.

## Developing

```sh
dotnet test GilLedger.Tests/GilLedger.Tests.csproj    # anywhere .NET 10 is
dotnet build GilLedger.sln -c Release                 # needs Dalamud (DALAMUD_HOME, or XIVLauncher's dev folder)
# → GilLedger/bin/x64/Release/GilLedger.dll (a dev plugin), GilLedger/bin/x64/Release/GilLedger/latest.zip
```

There's no CI. A release raises `<Version>` in `GilLedger/GilLedger.csproj`, builds with
`--no-incremental` (or the zip keeps the old version), copies the build's `latest.zip` to
`plugins/GilLedger/latest.zip`, and updates `pluginmaster.json` (`AssemblyVersion`, `LastUpdate`,
`Changelog`); Dalamud reads both from the repository's main branch.

## Not yet

- Repricing your listings stays a suggestion on the site.
- Words are matched in English only (menus, objects' names, the sale history's item names).
- The sale history reader and the entrust clicks are unconfirmed in the game.

## Release notes

### 0.1.47 (2026-12-31)

Walks with MappingTheRealm, which replaced vnavmesh; vnavmesh still works while it's on, and the Plugins tab says what to change.
Vendors, bells and market boards are used without the game's line of sight check, so the camera's angle doesn't matter. A vendor
whose shop doesn't open after three tries is left out of the run, and what was to be bought there is bought from someone else. A
shop under a heading in a vendor's menu is found by that heading, and a vendor's menu that comes back after the shop closes is
closed too. Stopping or skipping a paused run leaves alone what another plugin has begun since. The run pauses when GatherBuddy
Reborn has no navigation plugin to walk with, and any price chosen in the plugin is told to the site. A walk MappingTheRealm gives
up on counts as stuck, so it's freed as before. Seen in the game with MappingTheRealm: a vendor, the market board and gathering in
one run. Not yet seen in the game: another vendor after a shop that didn't open, shops under a heading, the pause for no
navigation plugin, and a stuck walk with MappingTheRealm.

### 0.1.46 (2026-12-30)

Materials a run counted on and that another run used up are gathered, or made if they're crafted parts, right before the craft
that needs them; the site's run page shows those steps. A retainer with less than planned doesn't pause the run when the rest can
be got that way. After a loading screen, what the run walks to is looked for for up to 10 seconds before it pauses. Taking items
out of a retainer has been seen working, so it no longer waits for Continue. The run pauses when GatherBuddy Reborn begins handing
in the collectables in your bags, and the time given for gathering instead counts every wait for a timed node. The texts about
buying at any price say when it goes past a line's price. Seen in the game: 24 crystals another run had used, gathered before the
craft. Not yet seen in the game: a part made that way, a retainer with less than planned, and the pause for collectables.

### 0.1.45 (2026-12-28)

A new run counts what your bags hold when it starts, not what the site last heard: a run for 5 ore, sent right after another
had brought more than the site knew of, ended at once with nothing gathered. In the game since, a run for 200 bone chips was
set right by the 10 the site still counted. Run again gets materials your bags no longer hold too, and the site's Carry on in
a new run takes along what was switched between buying and gathering.

What GatherBuddy Reborn can't get to in 5 minutes is bought instead, within the run's gil (**Buy what can't be reached** in
Settings), and what can't be bought either is left until the rest is gathered. A market board search that doesn't go through
is repeated, and you're asked after two minutes. At any price, an item is bought dearer only once no world has it within its
price, and then where it costs the least. Vendors who sell something only after a quest are left out until you've done it, and
a step's purchases go to fewer vendors. The question about gear you can't equip is answered, gear the game puts in the Armoury
Chest counts as bought, and a purchase paid for but not seen pauses the run instead of being made again. Not yet seen in the
game: Run again getting more, carrying on with a switched item, the pause for a purchase not seen, and entrusting.

### 0.1.44 (2026-12-27)

Food and medicine for the crafts that cost more than what's left of their own gil are looked for on the other worlds the
run may buy on, in the quality Artisan uses, before the run pauses. At any price, when no world has them within that gil,
the cheapest is bought past it. A pause says the cheapest listing found, where it is and what's left, and suggests
buying at any price only when that would help. A new run of what failed, or of what's left, still looks for them when
their gil is used up: it's sent with 1 gil for them. The site also says where a run may buy when it only gathers and crafts,
for these. It comes from a run that paused over one more steak: 15 for 47,234 gil at home, one for much less on another
world. In the game, that run then found one on Cerberus for 1,048 gil and went on to its materials from there, without
going home in between. Buying past the food's own gil, and a new run with 1 gil for it, haven't come up there yet.

### 0.1.43 (2026-12-26)

A gather step that wants more of a shard, crystal or cluster than fits in the crystal bag (9,999 of each) pauses and says
so (`Crystals`, tested). GatherBuddy Reborn leaves such a crystal be but still counts it as to be gathered, so the run
could have gone from node to node without end. The log's "Crafting" line counts items, as its "Made" line does: for a
recipe that makes several at a time it counted the crafts. A token is said to be removed on the site, as its button is
called. The site takes up to 9,999 of an item in a plan. The pause for a full crystal hasn't come up in the game yet.

### 0.1.42 (2026-12-26)

Collectables are counted. The game's own count of an item is asked for normal and high-quality copies, and leaves
collectables out, so a Rarefied craft would have looked like none were made. An item that can be a collectable is
now counted slot by slot in your bags, as what you hold is sent to the site. The site plans what can't be sold on the
market board too: Universalis refuses a request for nothing but such items, and the planner took that for an outage.
In the game, a run bought the materials for one Rarefied Mythrite Sallet, crafted it and finished.

### 0.1.41 (2026-12-26)

Fixes to 0.1.40's travel. Lifestream counts an aethernet trip as over once it has clicked the stop, a moment before the
loading screen: a trip that took over 6 seconds to get that far was taken for one that failed, and its loading screen
could pause the run as an unexpected zone change. Now only 6 seconds on end with nothing happening count
(`TripWatch`, tested), and a loading screen is waited for. A stop that can't be walked to no longer pauses the run: you
walk to where you were going. Stuck on the way to a stop, you no longer go back to the aetheryte only to
make for the same stop again. The log's line about a walk that's stuck is in plain words. In the game, a run took the
aethernet both ways across Limsa Lominsa, once walking to a shard first; none of what was fixed has come up there yet.

### 0.1.40 (2026-12-26)

In cities, the aethernet is taken when it saves at least 60 yalms of walking (Lifestream takes it, between stops you're
attuned to in the same zone); when it doesn't take you, you walk. A walk that stands still for 6 seconds is freed: a jump
and a few steps aside, up to three times, then once from the zone's aetheryte again, before the run pauses; the run's log
says where you were and what the game was doing. In the game, a step aside freed a walk in Solution Nine, a run
took the aethernet in Old Sharlayan and in Solution Nine, a vendor was gone to because the market ran out, and
tomestones were spent without waiting for Continue. Not tried in the game yet: going back to the aetheryte, walking after
the aethernet fails, and the aethernet on the way to a market board or a summoning bell.

### 0.1.39 (2026-12-26)

Buying from vendors with crafters' and gatherers' scrips and Allagan tomestones, as the site plans it with Buy from
vendors when possible. When the market board runs out of something, a vendor who sells it is tried first (Try vendors),
then the other worlds the run may buy on, which Universalis is asked about (Try other worlds); both are on, and can be
turned off in Settings. At any price, a gil vendor dearer than the run's price comes after the other worlds. A shop's
question is read from what it shows as well, and one that doesn't name the item is left to you. In the game, a run
bought Dryad Sap and Cassava with scrips and Hydrophobic Preservative with tomestones, each purchase let go with
Continue; they no longer wait for it, which hasn't been tried in the game yet, nor has a vendor gone to because the
market ran out. A run that needed another world finished its market step.

### 0.1.38 (2026-12-23)

GatherBuddy Reborn updated, reloaded or turned off during a gather step, or as one begins, no longer ends in a pause:
the run waits up to 5 minutes for it (`GatherAwayWait`), then makes its list anew and turns auto-gather on again
(`GatherNotAnswering`, `GatherAfterRestart`). Held back as outdated, it still pauses the run at once. The gear change
before a craft waits until the game isn't busy (a market board just closed) and is asked for again when refused. Its
lists' parts were compared with 7.5.8.30's code. Neither the waiting nor the gear change has been seen working in the
game yet.

### 0.1.37 (2026-12-23)

A market, vendor or retainer step waits until you're no longer gathering (`FreeToTravel`, `OutOfGathering`), closing a
node's window left open, as a craft step has since 0.1.16: consumables bought right after gathering had the run ask for
a teleport the game refuses at a node, and pause. A refused teleport's message says to close open windows first. The
texts about spending name the consumables' own limit. In the game, a run gathered 8 ore, left the node by itself, bought
the one HQ Rroneek Steak its crafts needed for 2,134 gil and made its 4 crafts. Known: the gear change asked for right
after the board closes can be refused, and Artisan then picks the set.

### 0.1.36 (2026-12-23)

Retry for failed steps: an icon beside Failed in the Run tab, and one button for all of them, also once the run has
ended (a new run of just those). Buy consumables if needed, a tick on the site when planning a run: the food and
medicine Artisan is set to use are bought when you're short of them, with gil of their own. Without it, a craft Artisan
would refuse for want of them pauses the run and names them, instead of failing step after step. Artisan's settings
are read directly, checked against 5.0.4.0. A failed craft tried again makes only what it was short of when it failed.
Artisan's crafting log, left open when it stops itself, is closed before a step that travels: the game refuses a
teleport until then. Clearer wording. In the game, a new run of 12 steps that had failed for want of food was made, and
its first craft went through; buying consumables and closing the log before travel were tried only outside it.

### 0.1.35 (2026-12-23)

A timed node that's used up is still known to be after a reload or a restart (`RunRecord.NodesUsedUntil`,
`NodesGotAt`): resuming in its window waits for the next one, instead of pausing for having nothing to gather. A run's
file is written onto the disk itself, so a power cut doesn't leave it empty; one damaged all the same no longer keeps
the run from being picked up. Which of your GatherBuddy Reborn lists a run turned off stays on file until they're back
on, also when the run has ended meanwhile and the game closes first. A few messages worded better ("Stopped by you" was
said as "Stopped: Stopped by you."). Unused code taken out. In the game,
a used-up node was still known after a reload; the rest was tried only outside it.

### 0.1.34 (2026-12-23)

After a crash while a run gathered, your own GatherBuddy Reborn lists are turned back on and the run's list deleted
when you log in with its character: what was turned off is kept with the run, not only in memory. The same when
GatherBuddy Reborn couldn't be reached as the run ended. Untried with a real crash when released.

### 0.1.33 (2026-12-23)

Two game windows open no longer mix up their runs or counts. Each run in hand has a file of its own (`RunStore`), and
so has what each character's retainers and saddlebags hold: both were in one file for all, so a window wrote its older
copy over the other's (after a reload a run could be left alone, or count another run's spending against its lines'
budgets). AutoRetainer not running in a second game window is said so, not "Didn't answer". The Run tab's summary line
follows Any price and Gather instead; a pause of yours is no longer logged as "Paused: Paused by you.". Leftovers and
repeated code taken out. In the game, a paused run moved to
its own file and was picked up again with its spending; two runs at once were tried only outside it.

### 0.1.32 (2026-12-23)

Gathering no longer gets stuck at a timed node. A node that gave all it had while its window was still open counts
as used up until it opens again (`NodeWatch`: something gathered since it opened, then auto-gather idle for 20 s);
it paused the run after 90 s, and Resume went back to the same node. And while auto-gather waits, a gather step of
the same row whose node opens sooner goes first (`GatherOrder.Meanwhile`): the order was only looked at when a step
began, so a run could wait half an hour with another node open. Only what's still to gather counts in that order.
The pause for having nothing to gather also says the node may be used up. Untried in the game when released.

### 0.1.31 (2026-12-14)

A shorter description in Dalamud's plugin list (and the installed plugin's): what Gil Ledger does in one sentence,
still based on koko's Market Ledger (AGPL-3.0), then the risk, the plugins it needs and /gilledger. No other changes.

### 0.1.30 (2026-12-13)

Setup and Helpers are one tab now, Plugins: each plugin's row has whether it's needed, what it does, where it
comes from, its note and its state (its version and whether its IPC answers, once it runs), with Install, Turn it
on or Update it; a switch shows what each is asked and its IPC calls. The tab bar says "not ready", else "not
answering". Messages that named Setup or Helpers name the Plugins tab.
A market purchase answered yes to is waited for 10 s from the Yes (it was timed from the click on the listing,
and the question can take seconds to come), and one that still hasn't shown is counted if it comes within 20 s;
no other listing is bought meanwhile, so a slow server can't take a run past its gil agreed.
A run that has been in hand already (or couldn't be picked up after a reload) points to Run again, in History or
on the site (it counts each amount from your bags), in place of the site's "copy it as a new run". An unused
property is gone.

### 0.1.29 (2026-12-13)

Fixes for the Setup tab. Installs go one at a time, and every Install button waits while one runs (Artisan and
AutoRetainer share a repository, which could be added twice). The repository is added to Dalamud's list on the
game's thread. A failed install's message goes once the plugin is ready. The tab bar says "not ready" instead of
"missing" (a plugin that's turned off isn't missing). Install errors read as sentences. A run that can't go without
a missing plugin says to install it from the Setup tab. Home's Setup steps button is now Site setup steps, so it
isn't confused with the Setup tab. The unused links to each helper's page are gone, and the notes on GatherBuddy
Reborn say it now has its own gathering IPC (not used yet).

### 0.1.28 (2026-12-13)

A Setup tab installs the plugins Gil Ledger needs, as Questionable's setup does. Each row says whether the
plugin is ready, turned off or not installed, and where it comes from. Install adds its repository to Dalamud
and installs it; Install all needed does every missing one. A plugin that's turned off opens Dalamud's
installer at it. The tab bar's "missing" count moved to Setup; Helpers now counts plugins that don't answer.
Links the plugin opens are also copied, with a note that the page may open behind the game.

### 0.1.27 (2026-12-12)

A run that would go past its gil asks what to do. When a market board has listings the run could only buy by going
past the gil agreed or a line's price, it pauses there and shows what's still to get, its market price, and which
items you can gather (zone, job level, timed window) and about how long that takes. Gather instead adds gathering
steps right after the market step (GatherBuddy Reborn) and buys only the rest; Buy anyway buys at any price; Decide
later leaves it paused. The HUD has the same two buttons. Needs runs saved on the site from now on (older ones
don't say where items can be gathered).

### 0.1.26 (2026-12-12)

Wording: grammar fixed in the History tab, Helpers, Home's delete question, the Run tab's and Settings' On/Off
lines, the walking log and two error messages. Settings' Trust the new clicks no longer says buying never goes past
the agreed gil (a run at any price does).

### 0.1.25 (2026-12-12)

Review fixes. A row of the board's results opening an item without the words searched for is the last search's
results, not replaced yet: the same row is opened again a moment later (five times at most) rather than the next
row tried. A run in hand is looked for again with each character you log in with (it was only once after loading,
so logging in with the run's character second left it alone until a reload). Walking up to something already near
enough to use, and not moving for 2 s (pressed against a board's edge), counts as there, not after 12 s.
`InGame.Nearest` is `NearestExcept` with nothing left out. Settings are saved without writing over another game
client's change: a setting this client didn't change since it last read or wrote the file is taken from the file
first (`Configuration.Save`, `Remember`).

### 0.1.24 (2026-12-12)

On the market, a listing it would have bought but for your bags (the slots kept free in Settings) pauses the run
there, "Your bags are nearly full … Make room and Resume", as a vendor purchase already did: it went on to the
other worlds' boards, found the same, and paused at the end blaming prices or gil.

### 0.1.23 (2026-12-12)

Any price has no limit for one any more: a line is bought past its `maxPrice` however far prices went up
(it stopped at 3 times, `AnyPriceTop`, gone), still cheapest first and still stopped by your gil and your market
ceiling. A market board the game won't let you use from where you stopped ("Unable to execute action from this
position") is walked right up to after two uses, then another board is tried, three at most
(`RunEngine.BoardUseSteps`, `UseUntil`'s `elsewhere`). With two game clients open (they share Dalamud's settings), a
run in hand after a reload is picked up only by the client logged in with the character carrying it out: the other
had picked it up too, and its progress, never moving, kept overwriting the site's (`LedgerSession.PickUp`, after
you're logged in).

### 0.1.22 (2026-12-12)

Review fixes: Any price takes effect in a market step under way from its next listing (the line's price and
budget are read as each listing is chosen); the row search keeps only the worked-out rows (the game's lists and
the name in the window, which matched the "Leather" category, are gone); the board's items are read once, in
the background, not each time an item is searched for; the log's dump of the board's windows comes once, when
an item isn't found.

### 0.1.21 (2026-12-12)

The market board finds items whose name is in many others' (Leather, Hard Leather): their row is worked out from
the game's items, and another item opening in their place is told apart, never taken for "none listed". A smaller
stack goes before a bigger one a little cheaper each when few are wanted. **Any price** in a run's controls sends a
run in progress to buy at any price, without making it again.

### 0.1.20 (2026-12-12)

Vendors are found in the layout files of every zone with an aetheryte, not only the housing wards' (Idyllshire's
Scrap Salvager, say): 4,534 items have a vendor the plugin can walk to, up from 3,498.

### 0.1.19 (2026-12-04)

Review fixes: the "Not bought" message at any price says "at or under 3 times the run's price"; `ListsWay` asks
GatherBuddy Reborn's IPC once (`DirectLists`); `InGame.Gathering`/`Moving` and the `GatherBuddy` class have their
own doc comments again.

### 0.1.18 (2026-12-04)

The site moved to https://clair-gilledger.vercel.app (`SiteLink.SiteUrl`): Open the site, the token page and run links
go there. The old address sends you on to it, and the link token stays the same.

### 0.1.17 (2026-12-04)

GatherBuddy Reborn's auto-gather lists are made directly in its loaded code when its IPC has none
(`Core/GatherBuddyDirect.cs`; see "Gathering"), so a gathering step no longer waits for you to import the list.
The list by hand stays for a version whose code moved; the Plugins tab says which way it goes.

### 0.1.16 (2026-12-04)

A craft step waits until you're no longer gathering (`InGame.Gathering`), closing a node's window left open
(`UiTable.GatheringWindows`): turning auto-gather off mid-node left the character "gathering", the game refused
the gear change and Artisan's crafts, and Artisan turned itself off after five errors. Paused after 30 s.

### 0.1.15 (2026-12-04)

At any price a market line still never buys over 3 times its `maxPrice` for one (`MarketRule.AnyPriceTop`,
`AnyPriceTimes`), so a joke listing is left alone; the HUD, Helpers, the "Not bought" message and the
description say so.

### 0.1.14 (2026-12-04)

Home's notice is red only for a problem (`NoticeIsProblem`), not for "Making … again" or a run sent to
Home. Run again lets go when making the run throws (logged), so it can be pressed again. `GatherOrder`
has its summary back.

### 0.1.13 (2026-12-04)

A listing your market ceiling stops is said to be stopped by the ceiling (`MarketRule.ByCeiling`), not by
the run's gil. The HUD, the "Not bought" message, the Helpers tab and the plugin's description say what
changes at any price. This file and the README brought up to date.

### 0.1.12 (2026-12-04)

Buy at any price: a run file with `anyPrice: true` (a tick on the site's Plan page) skips its `maxGil`,
each line's `maxPrice` and the vendor price check. Gil on hand and the Settings market ceiling still
apply. `ml_plugin_history` gives `any_price`, and History shows such runs as spent "at any price".

### 0.1.11 (2026-12-04)

Run again in the History tab: the site sends the run's file (`ml_plugin_run_file`), the plugin counts
each line's need again from your bags (`RunAgain.Make`, as the site's `fill`, recipe ingredients from
the Recipe sheet), and sends it as a new run (`ml_plugin_run_again`) that waits in Home.

### 0.1.10 (2026-12-04)

A History tab: the runs that ended, from the site (`ml_plugin_history`), the last 30, each with how it
ended and why, its steps done, what it spent and how long it took; Open on your site and Delete. Craft
steps put on the job's saved gear set with the highest item level before Artisan starts
(`GearChoice.Best`), and say so in the log.

### 0.1.9 (2026-12-04)

The market board finds the item's row among the search results by its ID (`AgentItemSearch`), so an
item whose name is in many others' (Black Star among the Black Star gear) is opened even when it's out
of view; else by its name, else the first dozen results one by one. When you're asked to open it, the
log says why. Stop and failure lines name the step they happened at, without the "✕" the font lacked.

### 0.1.8 (2026-12-04)

Runs can be deleted from the plugin: a trash icon on each run sent from the site, and Delete on a run
that ended (Home and Run's Now). Each asks first and deletes the run on your site too
(`ml_plugin_delete_run`); a run still in hand is stopped first. The confirm card no longer shakes: it
sits on whole pixels.

### 0.1.7 (2026-12-04)

A helper plugin that is turned off is no longer called "not installed": the Helpers tab says "turned off"
(or "needs an update") with Turn it on / Update it, which open Dalamud's plugin installer at it; run
messages say to turn it on in /xlplugins; and the helpers are checked again as soon as a plugin loads or
unloads.

### 0.1.6 (2026-12-04)

Code no longer needed removed: the older-site arguments (`SiteArgs`), the holdings totals (`p_items`, which
the site ignores since its c078ab6), and two copies of the same search and retry. Nothing changes in how
runs work. This file now describes Gil Ledger.

### 0.1.5 (2026-12-04)

Grammar fixes in the plugin's messages: "1 free slot" (not "1 free slots") when your bags are nearly
full, and clearer wording in Settings and on the Helpers tab.

### 0.1.4 (2026-12-03)

The run log says "1 step" (not "1 steps") and "no gil agreed" for a run that buys nothing.

### 0.1.3 (2026-12-03)

Gathering waits less: among gather steps one after another, the one whose timed node opens soonest goes
first, and any passed over are gathered before the crafting starts (`GatherOrder`).

### 0.1.2 (2026-12-02)

Texts no longer say purchases wait for Continue, start notices clear by themselves, dismissed retainers
are dropped from your holdings, and walking up to NPCs recovers after an error. Clearer wording, and
unused code removed.

### 0.1.1 (2026-12-02)

The home page's Setup steps button opens the steps on the site until the plugin is linked.

### 0.1.0 (2026-12-02)

The first Gil Ledger: Market Ledger 0.1.2 renamed, linked to the Gil Ledger site instead of
kokos-tools.com, spending counted across pauses, tell senders' names kept off the site, market listings
read faster, black and blue.

### Market Ledger 0.1.2 (koko's)

Vendors behind a counter: vnavmesh walks up to them from the front (its path ends within reach), and one
it can't get right up to is talked to from within 4.5 yalms, after a walk to the nearest floor that
reaches them; the run used to walk at them twice and stop. A summoning bell or a market board behind a
rail likewise. A walk that hasn't moved for 12 s is stopped and asked again. The same walk as
Decorium's plugin 1.0.4.

### Market Ledger 0.1.0 (koko's)

The first version: runs from the site carried out step by step with Artisan, GatherBuddy Reborn,
Lifestream and vnavmesh; retainers, vendors and the market board by the plugin's own clicks; your
character, holdings (with your currencies as a place of their own), listings and sales sent to the site.
