# Third-party notices

Parts of this project are adapted from ZeroMenuTime (https://github.com/r2rka1/ZeroMenuTime), used under the MIT License:

MIT License

Copyright (c) 2026 r2rka1

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.


Parts of the raid settings screen skip (client/SkipRaidSettings.cs) are adapted from RaidSettingsSkipper (https://github.com/awnova/FikaRaidSettingsSkipper), used under the MIT License:

MIT License

Copyright (c) 2026 awnova

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.


## Direct Reload and Painless Meds (hook points for instant meds, client/SoftcoreMeds.cs; the instant load/unload in client/SoftcoreReload.cs was removed 2026-11-25)

https://github.com/Diauo/direct-reload-painless-meds, MIT License.
Copyright (c) 2026 RZ-99

The MIT permission notice shown above applies to this part as well.


## Ammo Weight Modifier (idea for the ammo weight setting) and Multiply Weight Limits (idea for the carry limit setting)

https://github.com/lumurkfox/ammo-weight-modifier and https://github.com/Daedalus0451/Daedalus-MultiplyWeightLimits, both MIT License. Only the idea was taken, the code is written anew.


## KeepMeAlive (way of restoring a blacked-out body part, client/SoftcoreMeds.cs)

https://github.com/awnova/KeepMeAlive, MIT License. Only the idea and the names of the game calls were taken.

## Knowledge only / idea only / called (no code taken)

* **spt-loot-instant-search** (https://github.com/asler/spt-loot-instant-search): idea of overriding the search state of the game's search controllers. Idea only; the code (client/StashScreen.cs, `SearchGuard`) is written anew.
* **Foldables** (com.ozen.foldables) and **LetMeSwitchPlates** (https://github.com/nessu1n/LetMeSwitchPlates): read to learn which game methods they patch (fold checks, equipped checks). Knowledge only; nothing taken.
* **ExtraSpecialSlots** by BLACK HAWK (https://github.com/black-hawk95/Extra-Special-Slots, MIT): read to learn where the game draws the special slots (slots `SpecialSlot1..3` of the pockets template; UI `SearchableSlotView.CreateSlots` with `_specSlotsPanel` and `_specSlotTemplate`). Idea only: the case tiles (client/CaseTiles.cs) also hang on a postfix of `CreateSlots`; the code is written anew and puts its tiles into an own panel so that mod's layout stays untouched.
* **PackNStrap** by WelcomeToTarkov (https://github.com/WelcomeToTarkov/PackNStrap, CC BY-NC-ND 4.0): read as an alternative for the case tiles (it uses the armband equipment slot as a belt slot for real container items). Knowledge only; nothing taken (the licence does not allow derivatives).
* **HudBreakout** (https://github.com/Niharkanta1/SPT.HudBreakout): read (and decompiled from the installed DLL) to learn how it draws and hides its HUD (note in client/HudGuard.cs). Knowledge only.
* **SimpleCrosshair** by mpstark and DrakiaXYZ (https://github.com/DrakiaXYZ/SPT-SimpleCrosshair, MIT): read to learn when its crosshair hides (hands controller, aiming, movement state, interaction, free look). Idea only: the crosshair of the add-on (client/Crosshair.cs) is written anew (four bars drawn with IMGUI, own conditions, also hidden while healing and reloading).
* **spt_season_rotator** by turbodestroyer (https://github.com/turbodestroyer1337/spt_season_rotator, MIT): read to learn that the season is set through `WeatherConfig.OverrideSeason` (and its enum values). Idea only: the add-on rotates by raid time (server/ProSeasons.cs, written anew), the mod by real days.
* **ZeroMenuTime** by r2rka1 (https://github.com/r2rka1/ZeroMenuTime, MIT): read to learn how it loads the game's hideout scenes into a raid (`ModernLoadScenesFromPreset`, held-back level settings, cameras and listeners off). Its loading code was used for a while in our 3D hideout view (removed 2026-11-23 in favour of the 2D menu); knowledge only now, nothing of it is in the add-on.
* **KeepLockedCases** by ScrewTSW (https://github.com/ScrewTSW/KeepLockedCases, MIT): the table of containers and the cases they leave behind (opened case, crates, airdrop containers) and the list of event containers that stay with SPT are taken from its source (server/ProKeepCase.cs); the way it is done here is different: the unpack of SPT runs as it is and the case is added afterwards, with a chance (setting Keep Rate).

## PityLoot (idea of the wishlist loot boost)

The wishlist loot boost of this add-on (`server/ProLootBoost.cs`) follows the way the PityLoot mod changes the spawn weights while the loot of a map is generated (hooks on the loose loot and container loot generation). No code was copied; PityLoot by EliteOneTube (SPT 4.1 rewrite) and Bakahashi (original) is MIT licensed, https://github.com/nhaskaris/PityLoot.

## Core code under the MIT license

The core of this mod (exfils, transits, the state of the map, the trader screens) is code by Mark / oogabooga.dev under the MIT license; the license text is in `LICENSE-MIT-oogabooga.dev`. It is compiled into FireWorx-PRO.Client.dll and FireWorx-PRO.Server.dll.

## Ko-fi logo

The small Ko-fi logo on the start screen (client/Assets/kofi.png) is the logo of Ko-fi (https://ko-fi.com), shown only as the link to the author's page (https://ko-fi.com/fireworx). It is a trademark of its owner and is not covered by the license of this mod.

## Newtonsoft.Json (client/lib/ProNewtonsoft.Json.dll)

Json.NET 13.0.3 by James Newton-King (https://github.com/JamesNK/Newtonsoft.Json), MIT License, Copyright (c) 2007 James Newton-King.
Shipped as ProNewtonsoft.Json.dll: only the assembly name was changed (tools/NewtonsoftRename), so that it does not clash with the copy of the game.
The MIT permission notice shown above applies to this part as well.

## Gunsmith builds (server/Core/Config/gunsmith_presets.json)

The proven part lists of the Gunsmith quests come from "SPTushonka-Gunsmith-Trader-Mod-4.1.x" by vortexlg12-debug (https://github.com/vortexlg12-debug/SPTushonka-Gunsmith-Trader-Mod-4.1.x), MIT License, Copyright (c) 2026 vortexlg12-debug.

