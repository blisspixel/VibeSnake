# Architecture

## Current product overview

The default source player uses Godot 4.7.1 .NET for presentation, input, audio, UI, and platform lifecycle. Pure `VibeSnake.Rules` owns deterministic gameplay, and `VibeSnake.Persistence` owns platform-neutral storage and content boundaries. The Python/Pygame package remains a frozen oracle for shared fixtures and migration checks.

```mermaid
flowchart TD
    Launch["play.ps1 / play.sh"] --> Godot["game/scripts/Main.cs"]
    Godot --> Rules["VibeSnake.Rules"]
    Godot --> Persistence["VibeSnake.Persistence"]
    Godot --> Input["Godot InputMap and remaps"]
    Godot --> Presentation["menus, board, cosmetics, AI channels"]
    Godot --> Audio["buses, fallback cues, radio adapter"]
    Rules --> Snapshots["snapshots and typed events"]
    Snapshots --> Presentation
    Persistence --> UserData["Godot user data"]
    Packs["validated optional packs"] --> Persistence
    Oracle["Python/Pygame frozen oracle"] --> Fixtures["shared parity fixtures"]
    Fixtures --> Rules
```

## Product architecture

Godot 4 .NET with pure C# rules is both the implemented source product and the gated 1.0 architecture. Windows, macOS, and Linux are first-class targets. Automated parity and artifact foundations have passed far enough to make Godot the default source launcher; signing, approved packs, physical devices, named hardware, and human acceptance still block release promotion.

See [TECHNOLOGY_STRATEGY.md](../decisions/TECHNOLOGY_STRATEGY.md) for the decision, boundaries, platform contract, qualification gate, and migration sequence. See [AUTOMATED_QA.md](AUTOMATED_QA.md) for the shared trace and differential-test strategy.

### Native product boundary

The first target-architecture seam now exists:

```text
Godot input and drawing
        |
        v
game/scripts/Main.cs
       / \
      v   v
VibeSnake.Rules    VibeSnake.Persistence
      ^                    |
      |____________________|
                           v
                    OS user-data replays
```

The optional post-1.0 Agent Arena preview adds a sibling path without changing rules ownership:

```text
external agent -> local stdio MCP host -> VibeSnake.AgentPlay -> VibeSnake.Rules
                         |                         |
                         |                         `-> verified replay
                         `-> same-user read-only pipe -> VibeSnake.AgentViewer -> Godot
```

`VibeSnake.AgentPlay` depends only on Rules and is the sole external-match state owner. It projects a versioned closed public logical-state observation, serializes requests per session, rejects stale or illegal actions without stepping, mirrors each accepted action into a verified replay, and optionally advances an independent same-seed built-in rival. `VibeSnake.AgentHost` adapts that contract to local MCP stdio and uses Persistence only for explicit application-owned replay save. `VibeSnake.AgentViewer` reads full public frames from a one-time same-user local-pipe capability and has no action surface. Godot can render those frames, but viewer state, timing, loss, and input cannot affect match rules or replay identity. Agent paths construct no human progression, achievement, score-history, preference, or household-comparison store. See [AGENT_PLAY.md](AGENT_PLAY.md) for the protocol and operational contract.

The preview is also a compile-time release boundary. Normal development and Debug builds define `AGENT_ARENA_PREVIEW`; Godot `ExportRelease` removes the AgentPlay and AgentViewer project references and compiles out the watch route. Schema-3 artifact inspection rejects preview assemblies, host and plugin material, integration bundles, and compiled command-line markers. A local Windows Release export passes this gate; the exact three-platform candidate evidence remains required.

### Cores and threads

Modern machines have many cores. Vibe Snake still keeps **one rules run on one thread**. That is the product, not a leftover: scored steps, event order, replay hashes, and fair scores are sequential contracts. Splitting one SnakeRun across cores would race the body, RNG streams, and hashes.

Extra cores are already used where work is independent:

- Godot owns rendering, audio, and platform callbacks off the rules step.
- The shell runs one persistence or verification operation at a time on a worker so the main thread stays responsive.
- Agent Host sessions serialize per match and may run beside each other.
- xUnit runs separate test classes in parallel; Agent Host process tests and the host-dependent rules-throughput measurement use dedicated non-parallel collections.
- Independent AI league, observed-baseline, and balance-laboratory simulations use a bounded worker set (`Environment.ProcessorCount`) and reduce results in input order so evidence hashes do not depend on scheduling.

Do not move the live player step, ghost lane, or accumulating reliability hash onto workers. Those campaigns are one ordered comparison. Hosted CI already fans out across operating-system jobs; that is the other intended use of extra machines.

`VibeSnake.Rules` has no Godot dependency. It owns seeded PCG32 randomness, bounded commands, wraparound movement, food, growth, combo interpolation, speed and length scoring, exact starvation and collision precedence, completion, the complete Shield spawn, collection, duration, expiry, collision-recovery, starvation-bypass, restart, restore, live replay recording, snapshots, immutable ordered event detail, strict canonical JSON state schema 4 restoration (including session achievement counters and near-miss cooldown/window state), explicit `vibesnake-core@5` identity, `fnv1a64-canonical-json-v5` state hashes, schema 1 replay envelopes with canonical SHA-256 integrity and deterministic verification-work limits, closed tamper-evident seed challenges, and isolated equal-rules ghost sessions. `VibeSnake.Persistence` depends on the public replay contract and owns strict UTF-8 inspection, compatibility and verification results, bounded replay directories, four fixed household rival slots, closed privacy-safe run cards, timestamps, cross-process transaction locking, same-directory atomic writes, playback-free bounded audio voice allocation, manifest-derived radio policy, and the station/boundary broadcast policy. It has no Godot dependency. `Main.cs` translates logical keyboard and controller actions into commands, mirrors every attempt into `RunReplayRecorder`, supplies the absolute `user://` path to the persistence stores, runs one persistence or verification operation at a time away from the main thread, bounds player-facing status, translates snapshots, ghost state, and replay results into drawing, and adapts pure audio, radio, and broadcast decisions to Godot nodes. `StepFeedback.cs` maps ordered typed events to prioritized cues and persistent captions. `MultimodalFeedback.cs` owns the presentation-only hunger, combo, power, protection, and death descriptors consumed by `Main.cs`; it cannot alter rules state. `VisualHierarchy.cs` owns presentation capacity, event tiers, foreground/background contrast, popup bounds, protection-first head-outline selection, and deterministic PNG review fixtures. `VibeLevelDirector.cs` is the only owner of escalation thresholds and emits typed levels/transitions with complete subsystem and accessibility budgets. `Main.cs` consumes these policies for live caption priority, board palette, HUD treatment, bounded trails, terminal opacity, and outline limits. The shell also owns focus-loss pause and read-only dropped-file policy. A headless mode starts the real scene and proves equal seeded runs, restored continuation, live terminal replay recording, isolated atomic storage, exact reload, read-only import, bounded compatibility feedback, background latest-replay input, stable seed-code round trips, source-preserving household import, live equal-rules ghost play, private run-card export, exact ghost deletion, logical movement input, focus lifecycle, audio-bus registration, every finite PCM fallback cue, bounded allocation, music duck/restore, output repair, complete power feedback resolution, five-profile multimodal attribution, visual-hierarchy frames, three performance profiles, 13 Vibe Level scenes, eight-station broadcast policy, and clean shutdown without engine warnings or leaked objects. Native parity assertions retain schema 1 first-divergence bundles with the shortest executed failing prefix and exact filtered reproduction. The same smoke contract runs from an exported player outside the checkout, followed by isolated user-data inspection, process-exit, required Rules, Persistence, and Game payload checks, portability, prohibited-content, packed-lock, and per-file hash checks. See [REPLAYS.md](REPLAYS.md) for the complete replay boundary.

`RunModeCatalog` is the closed product-mode boundary over `vibesnake-core@5`. It defines `classic@1` and `vibe@1`, exact product configurations, player descriptions, board, pause, seed, restart, difficulty/DDA policy, and effective score categories. Pure `AdaptiveDifficultyPolicy` owns deterministic `vibe-bounded-hunger-v1`; its closed inputs are effective config, rules tick, combo, and hunger, and its sole output is a bounded zero-to-two-tick hunger drain. `sha256-canonical-runconfig-v3` binds mode, score switches, DDA enabled state, and policy into fair-score and replay identity. `RunScoreIdentity` discloses those fields, and Vibe DDA-on/off categories are distinct. Godot selects modes and the opt-out through logical remappable actions and renders the contract, but it cannot redefine mechanics.

The product remains incomplete for approved authored audio content, signed delivery, and final human-reviewed presentation. Pure C# owns all nine powers, near misses, profile achievements, Classic/Vibe mode contracts, the bounded Vibe adaptive policy, replay browsing/playback, stable seed challenges, isolated local ghosts, private run cards, interactive equal-rules AI spectators, a closed optional-lore catalog, and radio behavior; Godot owns their player-facing adapters. The lore adapter is an offline, presentation-only archive whose unlock checks read existing progression, spectator, and replay state without awarding progression or mutating rules. The comparison adapter uses fixed household slots and never permits ghost state to enter player collision, scoring, randomness, or progression. These systems still require their explicit content, physical-device, performance, and human review gates before promotion.

Native `RepositoryChecks` scans source assets without loading them into either game runtime, requires every file to match exactly one human-reviewed policy rule, bounds traversal and bytes, validates the complete supported media containers, and generates deterministic hashes, integrity results, duplicate links, rights state, release blockers, and export eligibility. It writes canonical LF JSON through an atomic sibling replacement and requires exact checked-in freshness on all three CI platforms. Pure C# pack parsing and resolution validate dependency-free core and station-specific optional manifests against approved inventory, compatibility, credits, and exact file metadata. Godot uses that native service and isolates optional failure from core play. The native player continues to ship no legacy source assets while export eligibility remains zero.

## Retired Python oracle

The legacy Python/Pygame implementation, test tree, packaging metadata, and Python dependency locks have been retired now that the native Godot 4.7.1 + .NET 10 runtime, `RepositoryChecks`, and `VibeSnake.Rules.Tests` own every rules, persistence, QA, fixture, and repository contract.

Seven closed native fixture renderers in `RepositoryChecks` continue to reproduce 167 frozen Python-origin vectors across achievement candidates, Last Stand, Phase Shift, Shield, Remaining Powers, Core Rules, and Movement (`tests/fixtures/shared/*.json`) without executing `SnakeRun`, while separate C# parity tests in `VibeSnake.Rules.Tests` remain the live rules consumers. See [MIGRATION_MAP.md](MIGRATION_MAP.md#repository-wide-python-retirement) for the completed retirement record.
