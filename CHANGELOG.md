# Changelog

## 3.0.0

**The version for SPT 5.0.** It does not run on SPT 4.1.x; for that, 2.2.0 stays available.

**Note when updating:** move your character with the transfer: in 4.1.6 (PROFESSIONAL 2.2.0) mod settings, section
Transfer, EXPORT; copy the file into the folder `import` of the server mod in the 5.0 installation and press IMPORT
there. Stash, worn gear, hideout levels, key ring and rented stashes come along. Quests do not (the questlines are
arranged differently in 5.0), nor do level, skills and trader standing. The maps are not shipped: the first time you
enter a map it is drawn by itself, which takes a minute or more; mouse and keys are locked meanwhile and you cannot be hurt.

### New
- **Own maps:** world map and raid map are drawn from the game itself. Dynamic Maps is not needed any more.
- **Raid map** (key M): the map of the place with its floors following you, exits, traders, hideout, quest items and
  your markers; outside under fog, inside the live floor plans.
- **Start screen:** START, mod settings and autostart; no side, map, ready or profile and mode screen. A briefing with
  your quests stands in place of the loading screen.
- **Original questline of 5.0:** the main story steps stand under their chapter.
- **Transfer:** import of a character exported with 2.2.0.
- **Stash:** SORT and Tidy up sort inside the containers too; *don't touch* (key T) keeps an item and its contents
  where they are.
- **Bots:** Bot Difficulty, a weekly boss per map, single scavs instead of waves.
- **Immersion:** free look up to 100 degrees.
- **Less clutter:** every item counts as examined; Arena items are no loot any more (GP coins and Lega Medals stay).
- **Overlap check:** the start screen shows which places of the game another mod changes too, with DETAILS.

### Changed
- Incompatible mods are named in a warning, START is no longer locked.
- The map case is gone, the maps need no map item any more.

### Not in yet
- The connections to Terminal and Icebreaker come in the next updates.
- Fika is not supported on 5.0 yet.

## 2.2.0

**Note when updating:** this release brings the **export** for the move to the SPT 5.0 version of PROFESSIONAL: mod
settings, section **Z Transfer**.

### New
- **Transfer to SPT 5.0:** EXPORT writes the stash, the worn gear, the levels of the hideout (with the materials
  already handed in for the next level), the key ring, the map case and the rented stashes into one file in the
  folder `export` of the mod. The 5.0 version imports it.
- **Busy hands:** healing, eating, drinking, putting a weapon away and changing parts of the weapon in the hands are
  not done while the hands are busy (healing, reloading, drawing); a notice says so and the window stays open.
- **Using with the hands:** without Instant Healing / Instant Eating, meds, food and drink used in the PRO window
  (also a med dropped on a body part) are taken into the hands with the game's animation.
- **Fika:** the settings profile FIKA of the host is forced on the other players and locked; the host's current
  settings are sent live. With Fika the solo start flow, kept loot, kept bots and Keep Raid Full stay off.

### Fixed
- A weapon in the hands that was sold to a trader stayed in the hands, and nothing else could be taken out after it.
  It is now put away first.
- No more asking at intervals: save notices, station levels, the mail setting, debug access and key uses come when
  they change.

## 2.1.0

**Note when updating:** the game now starts and ends a raid in its own main menu. Only **START** (the former *Escape
from Tarkov*) and EXIT can be used there, plus the settings in the bottom bar; START opens the start menu of the mod.
Raids are planned for one hour and made 24 hours long once they run. `pro.json` and the default transit network are
overwritten by the update, back up your changes first.

### Fixed
- **Long loading and very high memory use:** with the endless raid the bot mods filled two weeks with waves (about
  50,000 per map, 200 MB of map data at every start). Loading from the profile to the menu dropped from about 95 s
  to a few seconds.
- The weapon in the hands plays the game's animation when a part is attached or taken off, and its picture follows.
- The folded state of backpacks, vests and headsets is saved.
- Quest items can be taken in the PRO window (they go to the game's own place for them) and are shown under
  QUESTS > QUEST ITEMS. Quests opened during a raid can be accepted.
- Airdrops, loot columns, safes, quest lists and message windows: many smaller fixes.

### New
- **Direct start:** no side, map or ready screen; factory by the time of day, Ground Zero always the high level map.
  The briefing stands in place of the loading screen; no result screens after a raid
  (setting `Skip Raid Result Screens`).
- **Airdrops:** frequency, drops per raid and how full the crate is; a notice for the plane and the landing with
  distance and direction; the crate on the map.
- **Notices:** where a transit zone leads, which key a locked door needs, which key was used and how often it still
  works, what bots spawn (debug menu).
- **Wishlist:** the popup over an item says why it is on the list (quest, hideout station, craft, weapon build,
  stock, key) with the amounts.
- **Keys and safes:** locked safes without a key of their own take the Store safe key.
- **Loot markers** belong to one container or body, vanish with a cleared body and can all be deleted for a map.
- **Quests:** progress and tracking per quest, quests by trader, gear and time notices, survive objectives counted
  at the trader, quests of the BTR driver always listed.
- **Immersion sliders:** instant leaning, weight slowdown, fall damage, movement inertia.
- **Bots:** persistence of living PMCs and scavs, `Keep Raid Full`, `Bot Preload Percent`; the automatic bot cap no
  longer needs ORBIT.
- **Transit Editor:** several ways between two maps, each with its own arrival; a list of the ways at a point with
  move and delete; points above the lines, more zoom, every trader shown; needs from the key ring and map case.
- A new default transit network.

## 2.0.0

**Note when updating:** The mod has its **own window** now and no longer uses the inventory, stash, loot, trader and
hideout screens of the game. It opens with the inventory key (Tab) and, outside a raid, with Ctrl+F9. Tabs:
INVENTORY, BUILDER, MAP, HIDEOUT (TRADER at a trader), QUESTS, TOOLS, MESSAGES, SEARCH, LOOK, SETTINGS. The stash
is kept by the server. Every window has a `?` that explains it, `Mod handbook` lists them all. `pro.json` is
overwritten by the update, back up your changes first.

### New
- **The PRO window:** gear on the left (slots, rig, backpack, pockets, secure container, special slots, body
  panel with health, energy, water, weight and money), stash or loot on the right. Drag, rotate (R), Ctrl+click,
  split, stack, put into containers, unload, fold, use and heal from anywhere, wishlist frames, green cover on every
  place that takes a lifted item.
- **TRADER tab:** offers, trading table, trader stash and your inventory: buy, sell, barter with substitutes,
  rented stash, quests.
- **HIDEOUT tab:** tiles of the stations with their state and countdowns, windows for the generator, water collector,
  air filter and bitcoin farm, crafts, scav case, circle of cultists, gym and rest.
- **BUILDER tab:** plan weapon builds with weapons you own or not, sorted by kind. Slots as tiles with a point on
  the picture, a grid of the parts that fit (stash, inventory, not owned), the values against the real weapon,
  plans for weapon quests (proven Gunsmith builds), where every part lies, wishlist, saved builds and a 3D view
  with the weapon preview of the game.
- **Raid time:** crafts, scav case, circle of cultists, gym, black board and rented stash run on raid time while a
  raid runs and while you sleep, shown as `(realtime ...)`; fuel and filters last in real play time.
- **Immersion settings:** sliders for weapon sway, weapon inertia and instant aiming (0 = as the game does it),
  `No Weapon Walk Bob`, `Bot Hunger And Thirst` (bots eat, drink and slow down when hungry), `No Bush Slowdown`.
- The weather of the coming raid in the briefing; the date of the world (day, month, year).
- Traders on the world map; the door a key opens in the popup of the key; dog tags show USEC or BEAR and level.
- Right click on a key in the controls of the game unbinds it.

### Changed
- The weapon quests of the Gunsmith have no separate helper any more, they are planned in the BUILDER tab.
- `DEBUG TRANSITS` is called `TRANSIT EDITOR`.
- Ctrl+click always stacks first; an item dragged onto a container is stacked with what is inside; one put on a free
  cell by hand is not stacked.

### Fixed
- Long weapons ran over the next slot in the window of the gear; they are scaled into their slot.
- Splitting a stack in a full backpack failed; the half goes into another container now.
- Magazines could not always be unloaded in the window.

## 1.4.0

**Note when updating:** **DynamicMaps is required** now. `Lose Pockets On Death` is new and on by default. The
refill of Rolling Loot is set in raid hours now (`Loose Loot Refill Hours` and `Container Refill Hours`, 36
each). The default trader doors and transit network changed: your own stay, RESET TO DEFAULT gives the new
ones. `pro.json` is overwritten by the update, back up your changes first.

### New
- Own refill times for loose loot and for containers (1 to 100 raid hours).
- `Lose Pockets On Death` (on) and `Gear Lost On Death Stays` (on).
- `Hunger And Thirst Drain` (1 to 100 %); in the debug god mode (F1) nothing runs down.
- Fold, Unfold and Disassemble in the stash screen.
- New default trader doors and transit network.

### Changed
- DynamicMaps is a requirement; the start screen warns without it. The map view for installs without it is gone.
- Loot markers of bodies sit on the body.
- Traders of mods that are not installed any more are not shown at their door (the binding stays).

### Fixed
- `Error handling request: /singleplayer/settings/getRaidTime` broke off the raid start after creating a
  character.
- A weapon stayed visible in the hands after dying although the inventory no longer had it.
- Tidy up folded weapons without a stock: no Unfold then, and no stock could be put on. Such weapons are
  unfolded again.
- A character that existed before the mod was installed had no start: every map was open and the raid did
  not start.
- Error flood while the mod settings were open in the main menu.

## 1.3.0

**Note when updating:** new settings are on by default and change how raids feel: `Rolling Loot` (the loot of a
map is now kept for good), `Loose Loot Percent` and `Container Loot Percent` (both **50 %**, set 100 for the amount
you had), `Day Night Bot Cycle`. Searched bodies and loot you have seen and left lying are removed after 12 raid
hours: set a Loot marker where you want to keep things. `pro.json` is overwritten by the update, back up your
changes first.

**Important fix:** closing the messages over the open stash could lose or double items (also in 1.2.0).

### New
- Rolling Loot (on by default): the loot of a map is not reset any more. In the running raid loose loot is laid
  down again far from you, searched containers are emptied and filled anew (not those you put something into),
  doors with a key are locked again after 24 raid hours, car fuel is rolled anew every 36 raid hours.
- Searched bodies without a Loot marker, what you threw out of them, and seen loose items left lying are removed
  after 12 raid hours.
- Every container stands on every map; kept maps get the missing ones.
- Settings for the amount of loose and container loot (section Loot Amount, 10 to 200 %).
- Day Night Bot Cycle (section Bots, on by default): the full bot cap at 12:00, only a few at midnight; bosses
  are not held back. Not on Factory, Labs and the Labyrinth.
- Protection if a raid never ends (crash, Alt+F4): what you took out of the stash is back in it at the next start,
  what you put into it does not stay in your gear as well.
- The eat key fills only up to the Auto Food Limit (default 80 %) and shows energy and water afterwards.
- Debug mode: switches for the debug markers of the raid map.

### Changed
- Loot you threw on the ground counts as seen.
- Grey skulls only for bodies you have really searched.

### Fixed
- Closing the messages over the stash screen could lose or double items.
- A thing taken out of the stash or a message during a raid (for example an MS2000 marker) could block your hands
  and all menus when used.
- The stash screen kept its old size after a stash upgrade; an item moved out could be laid into it a second time.
- Taking from messages is saved after every drop.
- `pro.json` was not read in some starts, the defaults counted instead.
- Switched-off loot far from you was missing in the kept loot.
- Bodies restored from an earlier raid showed a red marker for what is in their secure container.
- TURN IN was sometimes missing although you carried what the quest asks for.
- Stutter on every click in the stash screen.

## 1.2.0

**Note when updating:** `Everyone Fights Everyone` is on by default. Your transit network keeps your own
changes and gets the new transits; for the complete new default network use RESET TO DEFAULT (debug mode,
your own changes are lost). `pro.json` is overwritten by the update, back up your changes first.

### New
- Everyone Fights Everyone (section Bots, on by default): every bot is the enemy of every other bot, only
  the members of one group are not. The BTR gunner, Santa and event priests stay peaceful.
- Default network with ways to and from Labs and the Labyrinth, and between Factory and Customs.
- The Labyrinth boss carries the Labyrinth, observation room and torture room keys (the game data has no
  other source for them).
- Transit editor: free points that stay when a way is deleted, a new point where you stand, zone size per
  point (2, 3 or 5 m), right-click to remove a point, NEEDS for one-way ways, APPLY NOW for the running raid.
- Persistence on/off per map on the transit network.
- Needs overview: quests show what you handed in already; an item in the key ring or map case has a TAKE
  OUT button.
- The key ring is sorted by map.

### Changed
- Your own kills are gold on the map until you have looted them.
- Loot markers are red for bodies and dropped weapons that hold something wishlisted, not only containers.
- After the game was closed on a way, the next start is at your hideout.
- Transit points keep their size when the world map is zoomed.

### Fixed
- Leaving the Labyrinth by fast travel failed; own transits there were not created.
- Exit and save did not end the raid on a map whose only exit is hidden.
- After closing the game in the Labyrinth no map could be selected.
- The game menu was dead after switching the start screen off from the start screen.
- TURN IN stayed after a partial hand-in although nothing was left.
- Money taken from messages could still be in the message after closing.
- A server error in the stock list when the inventory changed at the same time.

### Compatibility
- Checked with DynamicMaps 1.3.1.

## 1.1.0

### New
- Auto Bot Cap (off by default, needs ABPS and ORBIT): the bot limit of a map follows your frame rate, half scavs and half PMCs.
- Stock to keep: choose how many of an item you want in the stash (KEEP in the handbook); the item or its ingredients are wishlisted while missing.
- Food and medicine stacks for things that are used up in one go.
- Automatic stash backups at every server start, restore from the mod settings.
- Hideout tiles show fuel, filters, timers and what can be handed in.
- Quest items appear when you accept the quest in the running raid.
- Incompatible mods are named at the start screen and block START.
- New settings: Map Hides Stranger Bodies (on), Hide Unknown Quests (off), Skill Level Required (on), Food and Medical Stack Multiplier (1).

### Changed
- Auto food never picks sugar, mayo or alcohol; using an item from the inventory takes exactly that item.
- The key wishlist counts the key ring; one copy is enough when keys have no use limit.
- The briefing shows the time left of the last fuel tank or filter.
- Water filter and fuel tank are no longer wishlisted by themselves, use Stock to keep.

### Fixed
- A filled box could be used up as material together with its content.
- Money and other stacks taken from messages could be taken again.
- Quest items were missing on maps with kept loot.
- The inventory could be used behind open menus.
- The debug vehicle scan ran on every F8 and caused a stutter.
- The hideout overview could break when it refreshed itself.
- Moving dots and the start screen ticker no longer shift or jump.

## 1.0.0 (PROFESSIONAL, first release under this name)

Formerly developed as Vagabond Openworld and P.R.O.F.I. The detailed development log is kept locally; this file lists what a player sees.

- Renamed to PROFESSIONAL (short name PRO): plugin id `com.fireworx.professional`, server mod folder `FireWorx-PRO`, config `pro.json`.
- Hideout, stations, crafting, stands, gym, rest, scav case, circle of cultists and delivery service work inside the raid through the menus of the mod (Anywhere menu, tiles in the inventory).
- Rented stash at the traders, key ring, map case, stash search, tidy up and sort.
- Black board (repeatable jobs of the traders), quests by map, needs overview, gunsmith helper with build proposals.
- World map, fast travel and a transit network that can be edited by an admin (debug view).
- Persistent loot per map, with doors, containers and bodies.
- Handbook window: all items with prices, places with traders, ways and bosses, wishlist.
- Mod handbook: a question mark next to the title of every menu explains it; the entry "Mod handbook" lists all of them.
- Mod settings in the game with profiles (save, load, update, delete), emergency exit and the wipe of the kept loot.