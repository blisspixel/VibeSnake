# Player Guide

## Start the game

Vibe Snake currently runs from a source checkout of
[blisspixel/VibeSnake](https://github.com/blisspixel/VibeSnake). Follow the
installation commands in the [root README](../../README.md), then launch with:

```powershell
./play.ps1
```

On macOS or Linux:

```bash
./play.sh
```

The launcher verifies the pinned Godot 4.7.1 .NET editor, builds the native C# game, and opens the main menu. Press Enter to begin a human run or L to browse AI channels. Help is optional and never blocks the title menu.

Tutorial practice previews the board for each current lesson before its first action. Opening Settings from the tutorial returns to the same offer, and leaving input bindings opened from Controls restores that section and selection. If tutorial progress cannot be saved, the game keeps it for the current session and displays a warning; retry after restoring writable storage. Menu control hints follow the active bindings.

## Keep it updated

From the same checkout:

```powershell
git pull --ff-only origin main
./play.ps1
```

This fast-forwards `main`, rebuilds the native game, and keeps local saves in Godot's operating-system user-data directory. On macOS or Linux, run `./play.sh` after the pull.

Every successful `main` push refreshes the floating
[player-*](https://github.com/blisspixel/VibeSnake/releases)
source download and checksums. It is not yet a signed packaged player. The frozen Python CLI and updater remain available only for oracle and migration work described in the [development guide](DEVELOPMENT.md).

## Core loop

1. Guide the snake to food.
2. Eat frequently enough to beat the 30-second starvation clock.
3. Chain food within three seconds to build a score multiplier.
4. Use edge wrapping to escape bad routes.
5. Collect power-ups when the detour is worth the risk.
6. Avoid the snake's own body. The outer edge wraps instead of killing the snake.

## Controls

### Movement

| Device | Input |
| --- | --- |
| Keyboard | Arrow keys or WASD |
| Mouse | Click in the desired direction relative to the snake's head |
| Gamepad | D-pad, left analog stick, or face buttons |

The snake cannot reverse directly into itself. Rapid valid turns are buffered.

### Global and menu controls

| Key | Action |
| --- | --- |
| Enter or Space | Start or confirm |
| P | Pause or resume a run |
| Escape | Close a screen, pause, or leave a mode depending on context |
| F11 | Toggle fullscreen |
| C | Open customization or content packs, depending on context |
| V | Open high scores |
| U | Open achievements or contextual archive views |
| F1 | Open settings |
| R | Open replays or restart a supported activity |
| H | Open or close help |
| L | Browse or leave AI spectator channels |
| J | Cycle radio station, or retry playback when radio is unavailable |
| Ctrl+Q or Cmd+Q | Quit from supported screens |

### Display and pointer behavior

Open Settings, then Display, to choose windowed, borderless fullscreen, or exclusive fullscreen. The 4:3 classic, 16:9, and 16:10 size presets apply to windowed mode. Windows fit and center in the active monitor's usable desktop area so taskbars and docks remain clear. Fullscreen always fills the active display and does not add a second aspect-ratio frame. The 1280 by 720 game canvas is fitted without stretching or cropping. In fullscreen, the mouse pointer hides after 1.5 seconds without movement, reappears immediately when moved, and is restored whenever the game loses focus.

### Customize

Select Customize or press C to browse the eight authored native cosmetic sets. Up and Down move between sets, Left and Right change pages, Enter or controller A equips an unlocked set, and R or controller Y saves it as a loadout. The large live preview shows the same 4 by 4 sub-pixel pattern, eye, accessory, and trail treatment used during gameplay. Locked sets show their exact progression requirement. These visual choices never change hitboxes, movement, scoring, powers, AI, or input.

### Radio controls

Press J or controller R3 to cycle the current radio station. If playback has failed or the station is unavailable, the same action retries isolated tracks instead of skipping them. Independent Master, Music, SFX, and UI volumes and mutes are under Settings, Audio. The HUD names the current station and track. It reads `NO AUDIO DEVICE` when the game has no audio output, and `MUTED` when the music volume is zero.

### Run HUD

During a Vibe run the top row shows score, combo, hunger, and a difficulty badge: `EASIER`, `STANDARD`, `HARDER`, or `FIXED`. The learn-first screen and Settings, Gameplay, Vibe adaptation, explain what each word does to hunger. The second row shows one message at a time. A starvation warning or a blocked collision replaces whatever was there and stays for at least a second and a half. Otherwise the row shows the active power and its timer, then a pickup offer, then a short note such as a combo call or a ghost comparison. Armed bait says to eat the next food. It does not print a board coordinate. Classic keeps its rules reminder on that row. Pause freezes the message as well as the rules, and the message does not slide.

### A new personal best

When a run beats the stored personal best for its fair score category, the Run Ended card shows the logo snake and the words `NEW BEST`. The snake lowers its shades once, in under a second. Reduced motion and flash-free play show the lowered shades as a still picture. Confirm, scores, replays, and settings stay available immediately. An ordinary run does not show the snake. Local Scores uses the same still beside a stored personal best when the line has room.

## Scoring

Food starts at 10 base points. The combo count increases with each food item and resets after more than three seconds without food.

| Combo count | Multiplier at milestone |
| --- | --- |
| 0 | 1x |
| 3 | 2x |
| 5 | 3x |
| 10 | 5x |
| 20 | 10x cap |

Values between milestones are linearly interpolated, so every step improves the multiplier. The table is indexed by the combo count after the food is eaten (so the first food of a chain reaches combo 1 and scores 13 points). Eating within 1.5 seconds adds 5 points (half the base food value). Long snakes receive an additional length-based bonus. Near-miss and clutch events can add bonus points.

## Survival and wrapping

The playfield wraps horizontally and vertically. Crossing an edge is safe and counts toward progression. Self-collision remains fatal unless an active effect prevents it.

The starvation indicator begins escalating after 20 seconds without food. A legal move into food on the exact deadline succeeds and resets the clock. If that final move misses food, the move completes visibly and starvation then resolves. Last Stand is evaluated only after the missed final move, so a successful clutch eat does not consume it.

## Power-ups

Nine collectible power-ups alter movement, routing, growth, food placement, or survival. In Vibe, a pickup appears off the shortest path to food, so collecting it is a detour rather than an accident on the default route. Shield blocks one crash, Phase Shift crosses occupied cells, and Gluttony scores without growth. Last Stand triggers when a collision or starvation would end the run, then gives you a three-second recovery window to steer. Bait affects the next food spawn, while Segment Detach creates temporary walls from your own tail. Durations, tradeoffs, and collision precedence are in [POWERUPS.md](../design/POWERUPS.md).

The letter drawn on a power is the main way to tell them apart. Colour is a second channel, grouped by what the power does. The same colours are used for the pickup, the active outline, and, for Phase Shift and Gluttony, the body tint. Ghost snakes use the Phase Shift colour.

| Power | Letter | Colour | Group |
| --- | --- | --- | --- |
| Shield | S | Ice cyan `#3CD0CC` | Protection |
| Last Stand | L | Steel blue `#448EA8` | Protection |
| Phase Shift | P | Soft blue-violet `#A09ADF` | Protection |
| Slow-Mo | W | Blue `#3F86DD` | Tempo |
| Boost | B | Red `#F77671` | Tempo |
| Magnet | M | Teal `#40B4A0` | Food |
| Bait | T | Gold `#FFE04D` | Food |
| Gluttony | G | Lime `#B1CC46` | Food |
| Segment Detach | D | Warning red `#D85C68` | Hazard |

## Progression

- Achievements unlock at the end of human runs and persist in the player profile.
- Human apples, wraps, scores, combos, and game counts unlock cosmetic options.
- AI spectator runs do not change human progression.
- Five cosmetic layers can be combined and saved as loadouts.
- Qualifying scores enter a local top-ten table.

Save ownership, schemas, migrations, backups, and recovery limitations are in [PROGRESSION.md](../design/PROGRESSION.md).
The player-facing reset, verified-backup, restore, diagnostics, and local-removal procedure is in the [save and recovery guide](RECOVERY.md). Review the [privacy statement](../../PRIVACY.md) before sharing a log or diagnostic file.

## AI spectator mode

In the native Godot product build, select LET'S PLAY / AI CHANNELS or press L at the main menu to open the local AI broadcast circuit. Up and Down select personality, rivalry, rules, seed class and slot, playback speed, explanation level, or prediction; Left and Right change the selected value; Enter or controller A starts the equal-rules matchup.

During active playback, a thin two-line broadcast ticker shows the matchup, target, risk, resources, record delta, and concise decision reason without covering the action with permanent controls. The ticker briefly expands to show control hints when a broadcast starts or the viewer uses the pointer, keyboard, or controller, then returns to its thin state after three seconds of inactivity. Enter or A pauses and keeps the hints visible; resuming starts the hide timer again. Down or D-pad Down advances one step while paused, Up or D-pad Up switches the viewed rival, and Left or Right changes playback speed. H or controller L3 hides or restores the ticker without changing the run. R or controller Y restarts the same selection. After both lanes finish, the contextual controls remain visible and C or controller X starts an exact-seed human challenge under identical rules. Escape or controller B returns first to selection and then to the menu.

Predictions are informational only. AI matches and seed challenges award no currency and cannot advance ordinary human progression. Invalid unofficial channels safely fall back to the balanced built-in channel. The frozen Python reference player retains its older L-based AI browser and local custom-JSON workflow; that is not the 1.0 product path.

## Optional lore archive

From native spectator selection, press U or controller LB to open the Coil Archive. Left and Right change the depth filter between All, Surface, Discoverable, and Archive. Up and Down move through the filtered entries. Escape or controller B returns to spectator selection, then to the main menu.

All 19 surface entries are available immediately and summarize the eight stations, ten rivals, and nine mutations. Discoverable and archive entries open from existing local progression rewards, spectator milestones, and replay counts. A locked row names its exact local requirement. Lore browsing is offline and optional, never appears over an active run, awards no progression, and is not required to understand controls, danger, scoring, powers, accessibility, or death.

## Offline comparisons and household ghosts

In the native Godot replay browser, press U or controller LB to open Offline Comparisons. The browser has four fixed household rival slots. Up and Down select a slot. To import, place a native verified replay at `user://imports/household-rival.vibesnake-replay.json`, then press U or controller LB. Import copies the replay into the selected empty slot and never changes or removes the source. An occupied slot is never overwritten. Modified, incompatible, oversized, or unreadable files are rejected and remain where they were.

Press Enter or controller A on a verified slot to race its ghost. The player and ghost start with the same rules, mode, configuration, and gameplay seed. The outlined ghost is visual only: its body, commands, collision, score, powers, and random state cannot affect the player. When no danger, power, or offer needs the message row, the HUD shows the household slot, ghost score, score delta, and length. Normal movement, pause, restart, keyboard, D-pad, and stick controls remain active. Restart recreates the same comparison. The race uses an isolated seeded-challenge score identity and cannot award ordinary progression.

Press C or controller X on a verified slot to export a local privacy-safe run card. Each card contains closed versioned run facts such as score, peak combo, length, mode, seed, station, powers, selected look, and verification state. It contains no player name or private machine path and does not upload anything.

Press F8 or controller Select/Back to prepare deletion of the selected copied slot. Enter or controller A confirms; Escape or controller B cancels without writing. Deleting a slot never deletes the original import source or an exported run card. Escape or controller B outside a deletion prompt returns to the replay browser.

## Troubleshooting

### The native toolchain does not install

Use PowerShell 7 and the .NET 10.0.404 SDK. `./play.sh --help`, `-h`, and `--version` print usage and exit before that check. A selected SDK other than 10.0.404 names the required pin and does not paste the raw `dotnet` error. `./play.ps1` and `./play.sh` call the checksum-verified Godot installer. If setup fails, run `./scripts/install_godot.ps1` directly to see the exact archive, checksum, and executable validation result. A new checkout also needs a one-time asset import, which the launcher performs through `./scripts/assert_godot_import.ps1`. If a launch ever reports a failed resource load, run that script directly to rebuild the import cache and see which declared destination was missing.

### The game launches without music

The clean native game always has procedural gameplay and UI cues. Release exports currently contain no approved radio pack, so the HUD reports that the pack is unavailable and play continues safely. Source checkout review can discover the local library, but pack `exportEligible` remains zero until rights and quality review accepts it.

When a release provides an approved `.vibesnake-pack.zip`, leave the active run and drop that file onto the game window. The game validates and installs it below player data, keeps the downloaded archive, activates the station immediately, and shows the live installed count on Content Packs. It refuses malformed, tampered, oversized, duplicate, or already-installed archives without changing core play.

### Display or audio fails in a remote environment

The normal game requires desktop display and audio support. Automated qualification uses Godot's headless display and isolated user data, which is intended for validation rather than play.

### Progress is in the wrong location

Normal native saves use Godot `user://` for application name `Vibe Snake`. Press F12 or use Settings, Data to open the resolved diagnostics location. See [user-data directories](../engineering/USER_DATA.md) and [save and recovery](RECOVERY.md) before moving or restoring files.
