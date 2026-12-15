# Configuration

Vibe Snake separates developer-controlled runtime balance from player-controlled preferences.

## Runtime configuration

Native rules defaults live in [RunConfig.cs](../../native/src/VibeSnake.Rules/RunConfig.cs) and [RunModeCatalog.cs](../../native/src/VibeSnake.Rules/RunModeCatalog.cs). The checkout also retains [assets/config/config.json](../../assets/config/config.json) as a reference layout snapshot.

Native configuration values are schema-validated and hash-bound (`sha256-canonical-runconfig-v3`) into replay and score identity. Unknown or future schemas fail closed safely rather than mutating player files.

## Supported keys

| Key | Type and range | Checkout value | Effect |
| --- | --- | ---: | --- |
| `schema_version` | integer, at most 1 | 1 | Configuration compatibility |
| `resolution_preset` | preset name or `custom` | `hd` | Selects board dimensions |
| `resolutions` | object of positive grid dimensions | four presets | Defines named board sizes |
| `grid_width` | positive integer | 64 | Custom board width in cells |
| `grid_height` | positive integer | 33 | Custom board height in cells |
| `cell_size` | positive integer | 20 | Grid-to-pixel conversion |
| `fps` | positive integer | 60 | Render-loop target |
| `logic_tick` | number above 0 and at most 1 | 0.05 | Base movement interval in seconds |
| `colors.background` | three integers from 0 to 255 | `[34, 139, 34]` | Global background color |
| `colors.snake` | three integers from 0 to 255 | `[50, 255, 50]` | Default snake color |
| `colors.food` | three integers from 0 to 255 | `[213, 50, 80]` | Food color |
| `colors.text` | three integers from 0 to 255 | `[255, 255, 255]` | Main text color |
| `powerups.enabled` | boolean | `true` | Enables scheduled power-up spawning |
| `powerups.spawn_interval` | positive number | 8.0 | Target spawn cadence in seconds |
| `powerups.visible_duration` | positive number | 8.0 | Lifetime of an uncollected power-up |
| `sound.enabled` | boolean | `true` | Initial sound preference for a new player |
| `sound.volume` | number from 0 to 1 | 0.8 | Initial volume preference for a new player |

For a named resolution preset, the preset's `grid_width` and `grid_height` override the top-level dimensions. Set `resolution_preset` to `custom` to use the top-level dimensions directly. Total window height includes the fixed 60-pixel HUD, which is why the `hd` grid of 64 by 33 cells at 20 pixels produces a 1280 by 720 window.

The preset descriptions are human-readable metadata. Unknown keys have no runtime contract and should not be treated as extension points.

## Player preferences

The Settings screen and related shortcuts persist player preferences in schema-7 `preferences.json` through [PreferencesDocument.cs](../../native/src/VibeSnake.Persistence/PreferencesDocument.cs) (and remappable bindings through [InputBindingsDocument.cs](../../native/src/VibeSnake.Persistence/InputBindingsDocument.cs)):

| Preference | Range | Behavior |
| --- | --- | --- |
| `sound_enabled` | boolean | Restores muted or enabled audio on launch |
| `volume` | 0 to 1 | Applies to radio and connected sound effects |
| `fullscreen` | boolean | Restores the selected display mode on launch |

Runtime `sound` values provide defaults only when a player preference has not been saved. Preference writes are versioned, atomic, and protected against corruption and unsupported future schemas. See [PROGRESSION.md](../design/PROGRESSION.md) for persistence details.

## Environment variables

### `VIBESNAKE_DATA_DIR`

Overrides the directory used by isolated native test suites or explicit local runs when supplied to persistence boundaries.

```powershell
$env:VIBESNAKE_DATA_DIR = "C:\temp\vibesnake-data"
./play.ps1
```

Normal runs use the operating system's user-data directory. Native qualification and tests isolate all reads and writes inside per-test temporary directories (or `--smoke-user-data-root`) so they never read or overwrite player files.

### Headless qualification flags

Headless Godot qualification launches with `--headless` and an isolated `--smoke-user-data-root` via `./scripts/test_native.ps1` and `./scripts/test_native_export.ps1`. These flags are for automated qualification, not normal play.

## Validation workflow

After changing configuration or preference schemas, run the native qualification suite and launch visibly:

```powershell
./scripts/test_native.ps1
./play.ps1
```

Automated native tests cover schema migration, invalid types and ranges, future-schema preservation, atomic persistence, and configured power-up behavior.
