# Changelog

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