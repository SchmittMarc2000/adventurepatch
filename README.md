# Introduction
This mod for the game **From the Depths** adds several improvements and new features and a new gamemode to the Adventure, including:

- Allowing enemies to spawn much closer or further away
- Enabling fortress spawns (designed for use with the Adventure Randomizer)  
- Scaling resource zones based on difficulty  
- Customizing the adventure bell’s cooldown and allowing it to ignore altitude
- Allowing the adventureraft to die (still not recommended to deconstruct it since it can still break runs, unsure why.)
- Allowing to freeze the vehicle using caps lock unless enemies are nearby
- Allowing Rambot to live and shoot without a Heartstone
- Allowing Godmode for Rambot  
- Sandboxing options, made for debugging and testing purposes, which include:  
Sending you through a Blue/Red/Green Portal  
Spawning an enemy and changing the difficulty of spawns or despawning all enemies
Blocking naturally occuring enemy spawns(Bell and Forced spawns are not blocked intentionally.)

# Quick saves
You can create a quicksave of the current adventure within the quicksaves tab in options. The quicksave can then be restored into a free adventure save slot and will be entirely seperate from the original run, allowing it to take a different course.

# A Variety of challenges:
## Spawn enemies on a timer
After a grace period of up to 30 minutes, enemies will be spawned every X (configurable: 5-600) seconds.
## Dynamic difficulty Scaling
The difficulty of spawned enemies is determined by the player teams' combined cost instead of the Warp Difficulty.
## Auto Increase Difficulty (thanks for the suggestion Ninjin)
After a grace period of up to 30 minutes, the difficulty will increase every X (configurable: 180-1800) seconds by a configurable amount (1-20, vanilla default is 5).

# Wave Defense mode
An entirely new gamemode within adventure, featuring rapid spawns in waves. The wave duration and "Danger Level"(difficulty was already used, sorry) can be changed. The enemies spawned will scale according to the cost of the players vehicles and the time between spawns is increased for every enemy present. Both the spawndelay and enemy cost are scaled according to the Danger Level. If the wave is won (without stopping it manually), the player is rewarded in commodities and all player craft are repaired if you can afford it. There are two keybindings, one for starting(enter) and one for stopping waves(f8), which are rebindable in the options. On wave start, a quick save is created to allow rolling back to before the wave started. The gamemode should work on all planets/adventures.

Wave types follow the wave number: even waves use the normal preset, other odd waves use the swarm preset (more, smaller/cheaper enemies, faster spawns), and prime-numbered waves use the large-enemy preset (fewer, bigger/stronger enemies, slower spawns). Prime waves take precedence, so wave 2 is a large-enemy wave (wave 1 is swarm, waves 2/3 large, wave 4 normal, etc.).

Two wave behaviours can be selected in the Wave Mode Settings:
- **Survive X Seconds**: the wave ends when the wave duration runs out. This is the classic behaviour.
- **Kill Quota**: the wave has a quota of enemies to kill. Always 5 enemies are scheduled, plus one extra per "seconds per enemy" of wave duration: the baseline is 18 seconds (also the lower bound), rising smoothly to ~30s at 200k team cost, 45s at 400k and 60s at 800k+ (costlier enemies take longer to kill, so fewer spawn). Quota mode uses the same Danger Level enemy cost range scaling as survive mode (`1 / difficultyFactor`, so low levels have weaker enemies and slower spawns, high levels costlier enemies), while the enemy count depends only on wave duration and absolute team cost so level 10 is not harder than survive mode level 10; the kill threshold and reward scaling also use the Danger Level. The enemies for the wave are predetermined at wave start by RNG from the pool of craft that might possibly spawn; the plan is always filled to the quota (a narrow pool repeats picks instead of shrinking the wave). Spawning takes the next entry of that array and multi-spawns (2-3 at once) grab the lowest cost remaining entries instead, never picking the same enemy twice in one batch. The unspawned remainder is cut when the round ends early. At wave start the total material budget of all scheduled enemies is computed; the round is won once the material cost of destroyed enemy craft reaches the required share of that budget (50% at Danger Level 1 up to 90% at level 10), so big expensive ships count for more and small craft for less. Repeated progress updates are shown as a HUD progress bar for players who run the mod (`Wave 3: 26% Complete`, synced from the host); the host and modded clients never receive a text progress notification. Players without the mod receive the same completion percentage as a text notification at most once per minute, and immediately whenever an enemy is destroyed. As a safety net, once the last enemy of the wave has been spawned the round also ends after 5 minutes without any combat (no damage dealt to or taken by any construct), or when all remaining enemies are further than 2x the largest spawn range used in the wave (after a short settle delay, and only once the whole wave has spawned in).

In multiplayer, the wave-end repair (and the manual "Repair All Allied Craft" button) is performed on both the host and all modded clients when every player in the session has the mod installed, and any player can request it. If any player does not have the mod, the repair is skipped in multiplayer.

Danger Levels below 5 are intended to be easy, 5 average, and above should get **really** hard. The wavecount is only for decoration at the moment until i figure out a proper way to scale it.

The values and balance are subject to change and i hope to receive feedback/suggestions.

# General Changes
-  Settings are saved into the run and restored when loading the save. Exiting back to the menu restores the previous settings.
-  "Adjust Losecondition" toggle: when enabled, if the current main vehicle (initially the adventure raft) is gone, the most expensive surviving allied vehicle becomes the new main vehicle, the game's destruction fail condition and respawn points are retargeted to it, and you only lose when all allied vehicles are gone. Because the condition itself is retargeted, a save made afterwards keeps the new main vehicle even if the mod is unloaded later. When the toggle is off, the vanilla lose condition applies unchanged (losing the starting raft ends the run).
-  "DEBUG: Show spawn range panel" toggle (QOL Settings): shows a permanent HUD panel on the left (where notifications appear) with the current wave type and wave number, the player craft cost and its effective value, a countdown to the next spawn (or why it is not currently counting down), the spawn range calculation (`min: a/b, max: c/d, difficulty: e`), the range minimum/maximum material costs and the last spawned enemy cost.
-  "Disable teleport restrictions" toggle (QOL Settings): removes the 30m reach limit for sitting in chairs and using teleport pads, and re-enables warping/teleporting to your craft via the control menu button in adventure mode.
-  Effective player team cost is reduced when using multiple craft, since several craft are weaker than one craft of the same total cost (each needs its own engines, armour, etc.). The reduction is weighted by how similar the craft costs are: at equal cost each additional craft gives a 10% deduction (2 craft count as 90%, 3 as 81%, 4 as 72.9%, down to a floor of 50%), while a fleet dominated by one large craft gets much less (e.g. an 80/10/6/4 cost split gets ~14% total). Wave spawn ranges, enemy counts, difficulty scaling and the debug panel use this effective value (the debug panel shows both raw and effective).
-  At wave end (and when a wave is cancelled) all allied craft are also reloaded if affordable: the ammo/munitions material cost (simple cannon shells, APS shells, CRAM packing, missiles) is estimated and charged, then the designer instant-reload refills the weapons. Repair and reload prefer faction commodities (whose RPC-based resource sync is most reliable) and fall back to craft storage; constructs that cannot afford it are skipped. In multiplayer the host pays and tells modded clients which constructs were repaired/reloaded so their copies stay in sync.
-  In multiplayer, wave-end repairs work on both the host and modded clients if all players have the mod installed.
-  In multiplayer, the difficulty increases in the challenge mode have to respawn all enemies and resource zones are converted into commodities.

# Multiplayer settings sync
When hosting, the mod's settings are automatically sent to every player who also has the mod installed whenever they join or load into the adventure, and whenever the host changes them. Players without the mod are unaffected (their game simply ignores the messages), so mixed lobbies work fine. On leaving the multiplayer session, modded players get their own settings back. Hosts can also push their current game constants (detection ranges, material conversions, etc.) to modded players from the "Multiplayer Sync" section of the mod options, and modded clients receive the exact warp difficulty so the configurable auto-increase amount applies consistently.

Players with the mod can also change the host's settings directly from their own options menu. The host controls this with the child lock switch in the "Multiplayer Sync" section: while the child lock is on (default), changes made by players are reverted and they are informed; with the child lock off, a player's changes are applied to the host's game and shared with everyone else.

Notifications shown by the mod are relayed to the other players: players with the mod receive them over the mod's own RPC with their real display duration, while players without the mod get the vanilla HUD message (fixed 4.5 second duration).

A status ribbon at the top of the mod options shows your mod version and, in multiplayer, every other player in the session: whether they have the mod and whether their version matches yours.
-  In wavemode, enemies are spawned according to their cost relative to the player team cost instead of using the wave difficulty system.
-  Bonus starting material can be assigned in wavemode to allow a steeper takeoff (and doesn't affect balance since enemies are scaled relative to player cost)
-  Early game in wavemode(below ~150k) most rammers, nukes, fast fliers and spacecraft are filtered or penalized during normal enemy selection. The "Spawn dangerous enemies twice as far away" Wave Mode setting (on by default) disables those selection nerfs and instead includes them normally, spawning them at twice the normal spawn distance. Turning the setting off restores the old selection nerfs.
-  Early game in wavemode(until ~250k) two or even three enemies may spawn at a time. Also looking for feedback on expanding, removing or tuning that.

You can customize the behavior of each feature or disable them entirely through the options menu.

Changes should apply immediately.

Multiplayer is supported as long as the host has the mod installed. For clients many settings are missing since most of them only work as a host.

Feedback, bug reports and feature suggestions are always appreciated!

Thanks to Melezhor and Cookie for extensive helping with tests and Rinathunderpanzer for helping me figure out how to move the settings into their own ftd options tab.

