# PROFESSIONAL

**PROFESSIONAL** (**Persistence Realism Openworld Fidelity Immersion**) is a mod for SPT 5.0 (client plugin and server mod in one). The raid never ends: the hideout, the traders and the stash are reached
inside the raid, at doors of the map that you bind to them.
The core (exfils, transits, the state of the map) is based on code under the MIT license, see `LICENSE-MIT-oogabooga.dev`.

**Requirements:** SPT 5.0, nothing else. For SPT 4.1.6 use version 2.2.0 (tag `v2.2.0`).

**First visit of a map:** the maps are not shipped. The first time you enter a map the mod draws it by itself, a few seconds after the raid has loaded; mouse and keys are locked meanwhile and you cannot be hurt (Shift + F5 stops it). By hand: mod settings, `Raid And Map`, `MAP BAKE`, `RAYS`.

**Coming from SPT 4.1.6:** mod settings, `Transfer`: EXPORT in 4.1.6 (version 2.2.0), copy the file from the folder `export` of the server mod into the folder `import` of the 5.0 one, IMPORT there. Stash, worn gear, hideout levels, key ring and rented stashes come along; quests, level, skills and trader standing do not.

**Not in yet:** the connections to Terminal and Icebreaker (next updates), Fika.

## The PRO window (2.0)

Since 2.0.0 the mod has its own window and does not use the inventory, stash, loot, trader and hideout screens of the game any more. It opens with the inventory key (Tab) and, outside a raid, with Ctrl+F9. The tabs:

* `INVENTORY`: your gear on the left, the stash or the loot of a body or container on the right.
* `BUILDER`: the weapon builder (plans, parts, quest plans, 3D view).
* `MAP`: the world map and the fast travel.
* `HIDEOUT` (`TRADER` at a trader): the stations, crafts, scav case, circle of cultists, gym, rest; at a trader buying, selling, barter, rented stash and quests.
* `QUESTS`, `TOOLS`, `MESSAGES`, `SEARCH`, `LOOK`, `SETTINGS`.

Every window has a `?` with a short explanation, `Mod handbook` lists all of them. Some sections below were written for the screens of the game and the old pocket menu: what they describe is a tab of the PRO window now.

## What it does

**In a trader's zone** (a door that is bound to a trader):

* `Open <trader>` opens the real in-raid trader screen with trading, tasks and services. The raid is not
  ended.
* Trading uses your character inventory only, not the stash. The player side of the trader screen shows what you carry
  as its real grids, each with a header (`VEST`, `BACKPACK`, `POCKETS`, `SECURE CONTAINER`) in the layout of the inventory.
  Money and bought items land in the secure container first, then the backpack, the vest and the pockets (an item a
  container does not accept goes to the next one).
* Tasks can be accepted in the raid. If a quest gives starting items, they arrive in your messages.
* Purchases and sales count towards the trader's sales total and loyalty.
* Trading gives no Looting XP and no Searching XP. The pop-ups in the bottom right are suppressed only while
  you are at the trader; quest notices stay visible.
* The trader screen is drawn above the HUD (HudBreakout is hidden while it is open).
* Substitute barters (paying a barter with other items) are part of the trader tab of the PRO window, no extra mod needed.
* Quest hand-ins work in the raid (see [Quests](#quests)).
* `Fast travel` and `Delivery service` (see [Fast travel](#fast-travel) and [Delivery service](#delivery-service)).
* **Doors:** a trader or the hideout is bound to a door of the map that does not open (debug menu F2); looking at the door from close by offers `Visit` (the trader's screen) and `inventory and stash` (the rented stash), at the hideout door the hideout menu.
  There are no boxes on the ground any more. Walking into an old trader zone opens nothing and does not start an extraction.


**In the hideout zone** (identifier `PRO_HO_...`) and at traders:

* `Read messages` opens a window with your mail: senders on the left (everything you sent to the hideout is
  listed under "Hideout delivery"), the items with their pictures on the right. You take single items or all
  of them. The first group, `Take items to`, has a switch between your **inventory** and your **stash**; what does
  not fit into the inventory stays in the mail.

**Only at the hideout door** (the hideout menu):

* `Stash items` opens a window with what you carry (Backpack, Vest, Pockets, Secure Container).
  Sent items go straight into your stash (take them back with `Open stash`); if the stash has no room they
  arrive as mail from the BTR driver instead (`Read messages`, or the hideout mailbox).
* `Craft` lists the recipes your station levels allow. Ingredients come from what you carry first, then the
  stash. The craft runs in the hideout.
* `Stations` shows the built stations that take items: the generator (fuel tanks, a switch to turn it on and off, how long the
  fuel lasts in real time), the water collector (water filters) and the bitcoin farm (graphics cards, collecting bitcoins).
  Items from the stash or from your pockets go into free slots, and every slot can be unloaded into the stash.
* `Stash screen` opens the game's real inventory screen with the whole stash next to your gear; items are moved as
  usual, only the changes are saved when it closes.
* `Open stash` lists your stash by category. `TAKE` moves an item (with its contents) out of the stash and
  straight into your inventory; if it does not fit it stays in the stash.
* `Collect crafts` lists running and finished crafts. A finished one is collected into your stash (take it
  with `Open stash`); if the stash has no room it arrives in your messages instead.
* `Build hideout` lists every station with what its next level needs. Materials come from what you carry
  first, the rest is taken from your stash. Other requirements (stations, skills, trader levels) are
  checked by the server.
  With the mod Hideout In Progress (tyfon7) installed, what it already took for a station counts as paid, and its contributions are cleared when the level is built here.
  `TRANSFER ITEMS` hands in material for a station ahead of time, first what you carry, then from the stash (up to what the level still needs); the server remembers it in `hideout-progress/<profile id>.json` in the mod folder and counts it as paid.
* PROFESSIONAL menu (the last tab `POCKET MENU` of the inventory screen in a raid; left column: works anywhere in a raid; right column: the hideout menu, only in a hideout zone): Quests by map, Hideout needs by station, Missing tools, Stock to keep (how many of an item you want in the stash, set with KEEP in the handbook; the item or its ingredients are wishlisted while missing), Keys by map (keys with fewer than 2 usable copies carried, in the stash and in the key ring; 1 when keys have no use limit; the auto wishlist follows the same rule), Needs overview, Map, Cases and the tile `Set hideout position here`.
* Auto wishlist (setting `Auto Wishlist`): the hideout group of the wishlist follows what is still missing (material of the next levels, tools, your stock to keep); your own entries stay.
* `Key ring` (zone menu, PROFESSIONAL menu and as a tile below the special slots of the inventory): keys (up to three copies of each) that stay with the profile; keys open doors and containers like carried keys.
* `Exit and save` leaves the raid like the normal extraction.
* Hideout tiles show fuel and filters, running times and an arrow where material can be handed in.

**Modify and Edit Build** (right-click menu of a weapon you carry, not an equipped one; needs the workbench at level 1):
in a hideout zone and at a trader. With the **Leatherman Multitool** and the **#FireKlean gun lube** in your inventory you
can change weapon parts that are otherwise locked anywhere in the raid. The parts of your stash are
offered. Edit Build opens the weapon builds screen on that weapon.

Taking and sending items gives no Looting/Searching XP either.

## Safety and comfort

* **Stash backups:** at every server start the stash, rented stashes and key ring are copied to `backups/` in the mod folder (the last ten). Restore one in the mod settings, section Debug (admin).
* **Stock to keep:** press `KEEP` at an item in the handbook; while fewer full ones lie in the stash, the item or the ingredients of its craft are wishlisted.
* **Auto Bot Cap** (section Bots, off by default, needs ABPS): the bot limit of a map follows the frame rate, half of it scavs, half PMCs.
* **Stacks:** food and medicine that are used up in one go can stack (settings Food / Medical Stack Multiplier).

## Transit network, bots, Labyrinth

* **Transit network** (debug mode, admin): link points and exits, free points, zone size per point, items a way needs, persistence on/off per map. Every window has a `?` with the details.
* **Everyone Fights Everyone** (section Bots, on by default): bots only spare the members of their own group.
* **Labyrinth:** the boss carries the keys that have no other source.

## Living maps

* **Rolling Loot** (on by default): the loot of a map is kept for good. Every 36 raid hours loose loot comes back far from you and searched containers are emptied and filled anew (not those you put something into); settings Loose Loot and Container Refill Hours, car fuel is rolled anew every 36 raid hours.
* **What goes:** searched bodies, and loot you have seen and left lying, after 12 raid hours. Within 10 m of a Loot marker things stay.
* **Loot amount:** `Loose Loot Percent` and `Container Loot Percent` (default 50 %). Every container stands on every map.
* **Day Night Bot Cycle** (section Bots, on by default): the full bot cap at noon, only a few at midnight.
* **Raid that never ends:** after a crash what you took out of the stash is back in it.
* **Death:** what falls from you stays until you take it (`Gear Lost On Death Stays`); pockets are lost too (`Lose Pockets On Death`).
* **Stash:** Fold, Unfold and Disassemble work in the stash screen.

## Quests by map

`Quests by map` (in the hideout menu and at every trader) lists the quests you can accept now and the ones in progress, sorted by the
map they are played on. The left column shows the maps with `available / all` and is green when something can be accepted;
the right column shows the quests with trader, level and state. A quest that asks for several maps shows under each of them,
quests without a map under `Any map`. It is only a list: you accept quests at the trader as usual. Needs the server part.

## Fast travel

At a trader, `Fast travel` opens the world map with the maps you can reach with transits from the current map: the number of
transits, the price and the time. The raid goes on on the new map with your gear, no menu in between. Only maps
you know (visited) and ways over used transits are shown and used.

* The price is `Rubles Per Slot` x the grid cells of the tactical vest and the backpack you wear x the number of
  transits. It is paid from the roubles you carry.
* Every transit moves the raid clock on by `Hours Per Transit`.
* `Transit Network` decides which maps are linked (every link works both ways).
* With `Keep Raid Time` the next raid starts at the time of day the last one ended with, instead of a random time.
* The game starts and ends a raid in its own main menu: only `START` (the former Escape from Tarkov) and EXIT work there, plus the settings of the bottom bar. START opens the start menu of the mod (START, MOD SETTINGS, BACK, EXIT).
* `Direct Start` / `Direct Start Without Screens`: the raid starts without the side, map and ready screens (PMC, the one map that stays open; factory by the time of day, Ground Zero the high level map). `Skip Raid Result Screens`: straight back to the menu after a raid.
* `Autostart` (General; the checkbox next to START in the start menu of the mod) starts the raid by itself 10 seconds after that menu is opened. Default off. (The old setting `Auto Start Raid` is gone.)
* `Skip Raid Settings Screen` goes from the map selection straight into the raid with the server's defaults
  (PMC and Scav). Do not run RaidSettingsSkipper at the same time.

## Delivery service

At a trader, `Delivery service` sends items to the hideout without leaving the raid. Your inventory is on the left,
the outbox on the right. The price (`Rubles Per Slot` x the grid cells in the outbox) is shown at the bottom, the send
button works when you carry enough roubles. The trader answers with a message that holds the items; you take it in
the hideout zone with `Read messages`.

## Quests

* **Hand-in in the raid.** The TURN IN button of the quest screen works with the items you carry: duplicate
  stacks are merged, from a big stack only what the quest asks for is used (the rest is given back), and the
  selection window is drawn above the trader menu. The same goes for the dialogs of the quest screen (for example
  replacing a quest).
* **Found in raid.** With the server option `HandoverIgnoresFoundInRaid` (default on) every hand-over objective takes
  items that are not found in raid too.
* **Rewards.** When you finish a quest in the raid, the reward items arrive as a message from the trader instead of
  in the inventory (`Read messages`). Starting items of a quest are mailed the same way.

## Fuel from standing cars

Hold `F` (the game's interact key, changeable) while you look at a car, a truck or a wreck within about 3.5 m.
You need a **silicone tube** and a fuel tank (**Expeditionary fuel tank** or **Metal fuel tank**) with room left in what you carry.

* Every car has a random amount of 1 to 15 units for the raid; some cars (`Empty Car Chance`) have none, which the
  prompt shows at once.
* 1 unit takes 1 second (`Seconds Per Unit`), so the time depends on the amount that is taken. The bar fills while you hold the key; releasing it or
  walking away cancels it and nothing is taken.
* The fullest tank that is not full is filled first, then the next, until the car is empty or all tanks are full. What is left stays in the car.
* With the [Plant Time Modifier](https://sp-mod.com/mod/1965/plant-time-modifier-updated-by-crocodilejonesy) mod
  installed, the time is multiplied by its `Repair objective Time Multiplier` (switch `Use Plant Time Modifier`).
* Cars are found by what the game calls them: everything under `VEHICLE/OFF`, door handles (`CarLock_Hand`) and car
  bodies (`car_housing_lod0`). A car that is not found can be reported with the scan key (see Settings).

## Boxes in the stash

Every container of the stash (a case with a grid; not weapons, armor, rigs or backpacks) is a **box**, except those you mark with a **tag** (the name
you can write on it in the game) that contains `KEEP`: those are left alone.

* Items you send to the stash (taking mail with the switch on `stash`, collected crafts) are laid into a fitting box first: the box must allow the item
  in its first grid (a medicine case takes medicine, an ammo case ammo, ...) and have a free place. Boxes with narrower filters are tried first (a
  medicine case before a box that takes anything). What fits nowhere goes into the stash itself.
* `TIDY UP` (button in the bar over the stash in the inventory of a hideout zone; `SORT` next to it pushes everything up) lays every loose item of the stash that fits into the boxes, with the same rules; it also folds
  what can be folded. Containers with `KEEP` in their name are neither filled nor moved. Items that fit nowhere stay where they are.
* Crafts and station levels already count everything in the stash, boxes included.

The tag text is the server option `KeepTag` (default `KEEP`, empty spares no container). It used to be the other way round (only cases tagged `vbow` were boxes).
## Rented stash at the traders

From the trader's loyalty level 2 he offers a bed and a rented stash, both in the inventory (see below); the price of the bed is
per hour of sleep (setting `Bed Price Per Hour`). The stash is a 10x10 stash for 7 days (the price
depends on the level, see the settings `Rented Stash Price`). Standing in the trader's zone, the key that opens the inventory (Tab)
shows his stash next to your gear, with a bar above it that tells the state and has the button to rent, extend or rent again:

* **Rented:** put things in and take them out. `EXTEND 7 DAYS` in the bar adds 7 days.
* **Ran out:** you have 7 more days to take things out or to rent it again (full access again). Nothing can be put in: every item is refused.
* **After those 7 days** (14 days after the rental started, counting every extension) the contents are deleted.
* **Never rented:** the stash is shown empty and takes nothing. A trader who does not offer a stash yet (below loyalty level 2) shows it blocked, with a note.

The same view has the trader's other buttons, so the trader's menu only lists the trader himself: `MESSAGES` (your mail), `FAST TRAVEL`
and the delivery service (`DELIVER FROM INVENTORY` / `DELIVER FROM STASH`, both open the delivery window with that source),
`REPAIR ALL` (everything you carry that is damaged, paid in roubles, with the total on the button) and `REPAIR SHOP` (single items), and below
it the bed (`UNTIL 07:00`, `UNTIL 22:00` or a number of hours).

The days run on the real clock and on the hours you sleep. In the hideout zone Tab shows your stash in the right column.
On the way, a marker button sits to the right of the quick access slots (**MARK POI** on the way, **MARK LOOT** in a loot screen, **REMOVE ...** when one of that kind is within 10 m); the markers show on the raid map and are kept with the loot (and go with it when the map is generated anew), as are the bodies of the kept loot (yours red, the others white).

**For modders who add trader points:** the zone of a point is the collider of its exfil. Two zones must not overlap, otherwise the
stash of the first trader in the list opens. The size of each zone is in the log (`Trader crates: zone <name> size X x Z m`); keep
the points farther apart than the larger of the two zones.
## Repair station

A virtual repair station for what you carry (weapons, armor, armored rigs, helmets and every plate and soft armor insert):

* In a **hideout zone** the `Repair` tile uses the repair kits from your inventory first, then those in the stash (also in boxes) (weapon kit for weapons, armor kit for the rest), the most used kit first,
  and a kit that runs empty is used up. Several kits are used one after the other until the item is done.
* In a **trader zone** the `Repair shop` tile pays in roubles from your inventory: item price x missing share of the durability x `Repair Shop Price Factor`.
* A repair always goes to the full original durability, the maximum durability does not shrink (the game normally never lets you repair to 100 %).
  Each group has a `REPAIR ALL` button. Settings (section `Repair`): `Repair Shop Price Factor`, `Kit Durability Per Unit`.
* Only the carried items are listed (not the stash items). Compatible with Cobra's Durability Tweaks and Plate Durability UI: it only sets the durability values.

## Zones

In a hideout or trader zone a note appears at the bottom right ("Hideout zone entered"; "zone left" for a few seconds when you walk out). There is no menu key:

* **Hideout zone:** the inventory key shows the stash next to your gear (bar `SORT` / `TIDY UP` above it), and the last tab `POCKET MENU` has the hideout menu in its right column.
* **Trader door:** looking at the door of the trader offers `Visit` (his trade screen); the inventory shows his rented stash with his buttons.
## Compatibility

Incompatible mods (SimpleCrosshair, RaidSettingsSkipper, KeepLockedCases, UnlockExtractions) are named in a warning on the start screen; you can still start. Places of the game that another mod changes too are listed under DETAILS.

* **Wishlist Extended** ([danx91](https://github.com/danx91/WishlistExtended)): its item counts are cached and are not
  updated by changes that go through the server (mail, stash window, stations, crafts, delivery). After such a change this
  add-on tells it to re-read the stash. Nothing is referenced at build time, without the mod nothing happens.
* **Plant Time Modifier**: see above.
* **HudBreakout**: see above. HudBreakout is switched off in our full-screen menus (trader tab, weapon builds, hideout menu).
* **Raid map**: markers for trader zones and transits only appear once you have met the trader or used the way (settings `Only Met Traders On Map`, `Only Used Transits On Map`). Locked doors show only after you looked at that door (setting `Hide Unknown Doors On Map`, default on).
* **Crosshair**: the add-on draws its own crosshair (four short bars, replaces the SimpleCrosshair mod). It is hidden in menus and the inventory, while healing, reloading, aiming, sprinting, crawling, at doors and anything you can use, in free look and without a weapon, knife or grenade in the hands (setting `Show Crosshair`, Immersion Settings, default on).

## Components

* `server/` -> `SPT_Runtime/user/mods/FireWorx-PRO/FireWorx-PRO.Server.dll`
  Routes under `/pro/...` (map, unlock, mail, trade, stash, hideout, stations, generator, quests, log).
* `client/` -> `BepInEx/plugins/FireWorx-PRO/FireWorx-PRO.Client.dll`

Next to the client DLL lie `ProNewtonsoft.Json.dll` and `maps/maps.json`, next to the server DLL the folder `config`; all of them are needed. The `.pdb` and `.deps.json` files are not needed.

## Log files for bug reports

Both are off by default.

* Client: set `Write Log File` to true under `[Z Debug]` in the BepInEx config of this plugin and restart the
  game. The file `FireWorx-PRO.client.<date>_<time>.log` appears (a new file for every game start, old ones stay) next to the plugin.
* Server: with the client log on, the server log is switched on automatically when the first raid starts, and the
  client log names the folder it writes to (`Server log: ...`). Without the client log: create an empty file named `FireWorx-PRO.debug` in the server mod folder (no restart needed).
  The file `FireWorx-PRO.server.<date>_<time>.log` appears (a new file for every server start, old ones stay) next to it. Delete the `.debug` file to switch it off.

## Building

The sources of the client, the server and the shared part are in one repository; the game's DLLs are referenced:

    dotnet build server -c Release -p:TarkovDir="C:\SPT\"
    dotnet build client -c Release -p:TarkovDir="C:\SPT\"

Output: `server/bin/Release/`, `client/bin/Release/`. When routes change, rebuild both parts; a change to one part only needs that part.

## Settings

`BepInEx/config/com.fireworx.professional.cfg` (the menu lists the sections by name, the debug ones last)

**General**

* (the settings `Trader Crates` and `Hideout Crate` are gone: the boxes are replaced by the doors.)
* `Extraction Time`: seconds of the countdown when leaving through the hideout exfil (default 20).
* `Prompt Offset`: how far the zone menu is moved down on the screen (0 = where the game puts it).
* `Skip Raid Settings Screen`, `Keep Raid Time`: see [Fast travel](#fast-travel).

**Hideout**

* `Pure Water Hours`, `Bitcoin Hours`: see the end of this file.

**Fast Travel**

* `Fast Travel At Traders`, `Delivery Service At Traders`: switch the two services.
* `Rubles Per Slot`: price per grid cell (transit and delivery).
* `Hours Per Transit`: raid clock hours per transit.
* `Transit Network`: which maps are linked, `map:neighbour,neighbour;map:...`.

**Fuel**

* `Siphon Fuel From Cars`, `Siphon Key` (default F), `Seconds Per Unit` (1), `Fuel Per Car Min/Max` (1/15),
  `Empty Car Chance` (25 %), `Use Plant Time Modifier`.

**Z Debug**

* `Write Log File`: see above.
* `Forward Unity Errors`: write Unity errors to the BepInEx log.
* `Debug Travel` (off) and `Debug Travel Key` (Ctrl+F3): a list of every trader point and your hideout on all maps. On the
  map you stand on you are put there at once; on another map a free transit starts and you are placed at the point.
  For testing, it ignores prices, the raid clock and what you have discovered.
* `Vehicle Scan Key` (F8): writes the car-like objects within 40 m and the carried fuel tanks and silicone tube into
  the log (a finding aid when a car is not recognised).
* `Scene Dump Key` (F9): writes the loaded scenes, cameras and hideout components to `FireWorx-PRO.scenes.txt` next to the plugin.

## Notes

* Close the trader window before leaving the raid, otherwise the XP guard is not ended.
* Whether sent mail stays untouched at the end of the raid shows in the hideout mailbox.
* A trader level-up counts on the server at once; the trader view inside the raid may only know about it
  after the raid.

## Credits and license

Parts of the trading, mail and window style are adapted from
[ZeroMenuTime](https://github.com/r2rka1/ZeroMenuTime) (MIT, Copyright (c) 2026 r2rka1). The attribution is
in the affected files. HudBreakout is only addressed at runtime and is not bundled.
The full list of outside sources: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Hideout rules (server config)

On its first start the server writes `FireWorx-PRO.config.json` next to `FireWorx-PRO.Server.dll`.
Everything is off by default, except `HandoverIgnoresFoundInRaid`. The rules apply to the whole hideout, also outside the raid:

| Option | Effect |
| --- | --- |
| `InstantBuild`, `BuildSeconds` | Station levels are built at once (or after `BuildSeconds`). |
| `IgnoreTraderRequirements` | A station level no longer asks for a trader loyalty level. |
| `IgnoreStationRequirements` | A station level no longer asks for the level of another station. |
| `KeepRequirementsFor` | Station numbers that stay a requirement anyway. Default `[22, 24]`: the defective wall (gear rack, gym and trophies still need it) and the first weapon stand (the second one needs it). |
| `InstantCrafts` | Crafts take only `CraftSeconds` instead of their real time (endless ones such as the bitcoin farm or water collector are untouched). Applies to the hideout screen too. |
| `CraftSeconds` | The time of a craft when `InstantCrafts` is on (default 10; 0 is truly instant). |
| `HandoverIgnoresFoundInRaid` | Default on. Quest hand-over objectives take any item, found in raid or not (the server removes the found-in-raid condition when it starts). |
| `KeepTag` | Default `KEEP`. Stash containers whose tag contains this text are left alone by Tidy up and the boxes (see Boxes in the stash). |
| `WishlistLootMultiplier` | Default `5`. When the loot of a map is generated, the spawn weight of every item on the wishlist is multiplied by this, for loose loot and for the containers (it replaces the PityLoot mod). `1` or less: off. Only fresh loot is affected. |
| `PersistentLoot` | Default on. The loot of a map is kept per profile (loose items and containers, with what you took, moved or dropped) and loaded again at the next raid on that map, instead of generating the map anew. Checked at the start of a raid. Bot bodies are not kept. |
| `PersistentLootHours` | Default `48`. How long the kept loot lives, in raid time: the game hours of the raids plus the hours slept (Rest). After that the map is generated anew (with the wishlist boost). |
| `CraftsCostFuel` | A craft started from the raid menu costs generator fuel (original craft time times the generator's fuel use) and is refused when the generator is off or the fuel is not enough. Crafts started in the normal hideout screen are not charged. |
| `ImmersionDeath` | No longer used. The character never dies: a lethal hit is cancelled, health, energy and water are full again and he wakes up at his hideout (on another map by a transit, under a black screen). What he loses is set by the client settings `Lose Backpack / Vest / Weapons / Headgear On Death` (default on: thrown to the ground where he fell). |

Remove other mods that change construction or craft times, they would fight over the same data.

## Production times of the endless stations

In the BepInEx menu (section `Hideout`) `Pure Water Hours` (default 8) and `Bitcoin Hours` (default 40) set how long the water collector needs for one
pure water and the bitcoin farm for one bitcoin with one graphics card, as sliders from 1 to 336 hours (14 days). The hours are **raid time**: the hours of the raids and of sleeping, the hideout does not run
while the game is off. The client sends the values to the server at the start of a raid and whenever the stations window opens.


## Plan
Everything is done inside the raid (the real hideout is never entered again).
