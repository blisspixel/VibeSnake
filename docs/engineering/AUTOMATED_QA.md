# Automated Gameplay QA Laboratory

This document defines the automatic testing system that should bring each build to human playtesting with correctness, determinism, compatibility, and obvious balance failures already removed. It does not claim that bots can certify fun. Human availability never pauses safe technical progress: automation must exhaust every objective check, package the unresolved experience questions, and continue dependency-ordered reversible work.

## Current implemented foundation

The repository runs its deterministic gameplay, balance, property, security, and repository-contract QA suite in native C# under [native/tests/VibeSnake.Rules.Tests/](../../native/tests/VibeSnake.Rules.Tests/) and [native/tools/RepositoryChecks/](../../native/tools/RepositoryChecks/), exercising `SnakeRun`, `VibeSnake.Persistence`, `VibeSnake.AgentPlay`, `VibeSnake.AgentViewer`, `VibeSnake.AgentHost`, and `VibeSnake.JevPlay` without rendering or audio, alongside the frozen Python-origin shared fixtures under [tests/fixtures/shared/](../../tests/fixtures/shared/).

It currently provides:

- Food-seeking, survival, and abusive-input policies.
- Separate seeded streams for gameplay placement and policy decisions inside the harness.
- Per-step checks for body-index synchronization, valid coordinates, legal food overlap, growth accounting, score monotonicity, timer validity, combo bounds, direction reversal, and report consistency.
- Immediate replay of every scenario and SHA-256 trace comparison.
- Reproducible scenario identity through policy, seed, step count, and fixed delta.
- JSON report schema version 2 with ordered events, win state, action traces, outcome aggregates, failure codes, and trace hash.
- Deterministic property-based and stateful generated input sequences in C# (`rules-property-campaign-v1`, 8 seeds x 256/512 operations) plus metamorphic danger characterization (`NearMissMetamorphicTests.cs`, Issue #61).
- A compact versioned Python-origin movement fixture with 100 cases and 25,600 step-level comparisons, including each command's queue-acceptance result. Native tooling reproduces its exact 999,087-byte identity while the separate C# parity test remains the live rules consumer.
- Thirty-five targeted cross-language cases spanning every current combo, speed, length, and score-ceiling boundary, queue rejection and overflow, monotonic combo expiry, normalized random respawns, collision precedence, tail movement, wrapping, exact starvation outcomes, full-grid victory, and ordered events.
- Eight targeted Shield cases built from the production Python `Snake`, `PowerUpManager`, and `ShieldPowerUp`, covering collection on entry, pickup and active expiry, collision consumption and prevention, expiry precedence, starvation bypass, the simultaneous collision and starvation boundary, normalized state, and ordered power events.
- 2,063 native xUnit contracts pass with zero build warnings and 90 percent line and 85 percent branch floors per measured module under Coverlet 10. The current local Windows report measures `VibeSnake.Rules` at 97.03/93.62 percent line/branch, `VibeSnake.Persistence` at 94.26/91.41 percent line/branch (both meeting the 0.4 acceptance target of 90 percent branch coverage), `RepositoryChecks` at 95.00/86.76 percent, and aggregate native coverage at 94.75/88.34 percent. Metamorphic danger tests (`NearMissMetamorphicTests.cs`, Issue #61) verify D4 dihedral board-symmetry invariance, interior translation invariance, single-escape-cell perturbation behavior, a three-way danger/ordinary-turn/open-board comparison baseline, and replay/Classic isolation under `vibesnake-core@5` without changing gameplay feel ahead of V070-06 human playtesting. Independent AI-league, observed-baseline, and balance-laboratory simulations use a bounded worker set and reduce results in input order. One SnakeRun stays single-threaded. The wrapper requires RepositoryChecks, Rules, Persistence, AgentPlay, AgentViewer, AgentHost, and JevPlay to appear exactly once, while Coverlet's minimum-module threshold gates every instrumented module. The real Godot scene smoke uses isolated replay storage (1-4 envelopes), mirror-completes terminal death steps, browses and controls verified deterministic playback, and asserts structured log event codes including `run_dead`, `replay_finalized`, `run_start`, and `achievements_load`.
- Required Agent Arena identity, style, and Signal School evidence locks eight unique avatar, accent, and station identities, strict catalog lookup and unknown-ID rejection, Passport v4 anonymous defaults, observation profile v4, observation and result v5, viewer frame v9, rejection of legacy and mixed JSON, immutable live identity, station-name ownership shared with broadcast policy, exactly two ordered factual criteria for every Style Contract, and exactly two ordered factual requirements for every one of eight lessons. Live style and lesson progress is recomputed from rules-advanced steps; style v3 publishes threshold crossings; lesson v3 recommends `finish_match` at successful live completion; first-turn rejection evidence is separately bounded to 32 witnesses; exact retries do not add evidence; successful terminal outcomes are independently reconstructed, hash-bound, and omit retry guidance; completed lessons use lifecycle `completed`; partial lessons and ordinary nonterminal early finishes use `aborted`; incomplete and failed-closed practice exposes only fresh-session retry guidance; malformed or mismatched replay, attempt, or lifecycle evidence fails closed; and missing, unexpected, wrong-typed, or out-of-contract arguments on any of the seventeen tools report the exact mismatch before binding without changing match state. The AA-06 exhibition receipt reproduces one canonical hash for an identical exhibition, keeps `route_identity_hash` stable across a same-seed rematch under a new handle and new idempotency keys while `receipt_hash` changes, excludes presentation display time from both, breaks on any tampered fact, and fails closed for live, failed-closed, and half-verified rivalry matches. Repository tests assert the documented launchers stay executable and forward their arguments, the composed pseudo-localized overlay gate covers a dedicated verification row at 150 percent text, and a separate readable-overlay gate fails when the actual worst-case English verification or outcome row elides at maximum text scale. The frame-v9 survival block is required, ordered, and recomputed from the public observation, so a wrong exit count, wrong pressure tier, wrong held count, reordered or truncated recovery list, tampered tick value, or missing block rejects the frame. Host 0.18.6 and plugin 0.18.4, seventeen tools, eight resources, rules resource v22 with published lifecycle, argument-binding, hunger-clock, power-catalog, receipt, survival-state, archive, passport, story, and qualification vocabulary, modes resource v2 with `starvation_enabled`, identity resource v3, style catalog v4, Signal School resource v4, locked canonical route hashes, the deterministic capped `death-read` self-collision instruction, two non-practice evaluator seeds per lesson, 16 exact MCP-argument and structured-response measurements, observation-derived bounded burst routes that reduce calls for at least six lessons without exceeding any paired step route, and generated OKF drift are part of the same contract. The real Agent Watch smoke resolves passport presentation independently of the human selected cosmetic, verifies that human progression remains unchanged, and distinguishes live observations, verified combined lesson evidence, replay-verified style outcomes, and unavailable evidence without claiming intent or mastery.
- Required `progression-qualification-v1` evidence covers twenty exact goals across three lanes and pacing tiers, one persisted highlight, canonical human-only metrics, zero repetition-only goals, bounded reduced-motion notifications, eight curated sets across quiet and maximum Vibe profiles, rules isolation, keyboard/controller cosmetic selection and loadout round-trip, twelve events across four Tour tiers, canonical rival/station references, locked-event rejection, fixed-seed practice, keyboard/controller start/return, same-seed identity, replay/rematch availability, and score/progression isolation. Human distribution count remains exactly zero and AI evidence cannot be presented as a human target.
- Required `content-curation-qualification-v1` evidence binds all 95 runtime-radio asset IDs exactly once to the eight canonical station review queues, enforces 11-to-13-track candidate balance, distinct station identities, cleared rights, structural MPEG integrity, zero radio duplicates, zero suspicious temporary/test filename tokens, and zero current approvals. It also locks the deterministic `content-credits-v1` manifest-only generator while explicitly retaining zero core-music candidates, full-decode/loudness/listening evidence, production manifests, and export-eligible files.
- Required `creator-content-qualification-v1` evidence locks two native validation commands, two closed schemas, two examples, sixteen personality codes, fifteen pack/compatibility codes, canonical manifests, core-then-ordinal optional resolution, hard duplicate-ID collision rejection, and `executesContent: false` plus `arbitraryCodeSupported: false`. Source and assembly-reference checks reject process, reflection/native/dynamic load, scripting, network, Pygame, and Godot dependencies.
- Required `localization-qualification-v1` evidence locks 743 stable English IDs, 113 exact parameterized templates, thirteen migrated shell flows, 18 resolved onboarding IDs, 24 feedback IDs, and 24 exact broadcast caption IDs. It also requires deterministic `qps-ploc` output with at least 1.3 expansion, preserved input-glyph parameters, zero missing fallback-font glyphs, logical-canvas fit at 150 percent text, seven-row Agent Arena overlay fit under composed worst-case pseudo-localized copy with grapheme-safe middle elision, no elision of the worst-case English Agent Arena survival, verification, and outcome rows at 150 percent text, a six-cell run HUD row that neither elides nor crosses a seam under composed worst-case English for both mode presentations and holds a 14-point floor at 150 percent text, one second-row message at an unscaled 15 point that keeps every sampled sentence and whose capitals clear the top row at 150 percent text, and zero direct draw, prompt, static status, composed status, or audited domain-presentation expressions. It also requires every logical action named by a shell prompt to resolve through the remappable bindings document or the shell's own fixed defaults, so a prompt can never advertise a control as unbound while its key works.
- Required `spectator-experience-qualification-v1` evidence locks all ten measured world-bible rivals, fifty authored event lines, ten distinct sheds and station bindings, twelve seeds across three classes, four playback speeds, three explanation levels, four informational prediction choices, raw keyboard/controller routes, deterministic equal-rules lanes, typed overlays, presentation-only switching and fallbacks, bounded stall recovery, exact AI-state-free human seed challenges, ten local standings and challenge records, seven milestone types, atomic persistence, privacy, and zero wagering, currency, or human-progression awards.
- Required `optional-lore-qualification-v1` evidence locks 41 schema-bound entries across exact 19/14/8 Surface, Discoverable, and Archive counts; all eight stations, ten rivals, and nine mutations; six discoverable and four archive content kinds; initial and complete unlock sets; zero missing copy IDs, broken continuity, or unsafe critical entries; raw keyboard/controller routes; offline availability; critical-copy namespace separation; rules isolation; and zero progression awards.
- Required `offline-comparison-qualification-v1` evidence locks schema-1 stable tamper-evident seed codes, complete rules/content/configuration identity, exact seed reconstruction, three allowed options, four household slots, a 16 MiB import bound, source-preserving atomic no-overwrite import, modified and incompatible rejection, raw keyboard/controller routes, equal-rules live ghost play, ghost-state isolation, exact 26-field private run cards, atomic idempotent export, fresh deletion consent, lossless cancel, exact delete, progression isolation, and core-offline operation. Household handoff, maximum-text-scale platform review, and live ghost readability remain pending.
- Required `replay-browser-qualification-v2` evidence locks the exact 14-field metadata/status entry, 0.5x/1x/2x/4x playback speeds, explicit verified/incompatible/modified/unreadable badges, HUD toggle, pause/step/restart/return, atomic export, two-step stale-safe deletion, lossless cancel, export preservation, progression isolation, and raw keyboard/controller completion routes.
- Required `capture-sharing-qualification-v1` evidence locks default-off clean capture, six hidden overlay families, raw keyboard/controller completion routes, four replay speeds, deterministic replay seek/reset, rules-state isolation, explicit verified run-summary export, atomicity and idempotence, the exact closed 24-field schema, complete version/rules/integrity metadata, and player-identity/private-path exclusions. Retained Windows, macOS, and Linux captures plus trailer composition remain human gates.
- Required `input-cadence-qualification-v1` evidence runs nine real InputMap cases: keyboard, D-pad, and stick crossed with low, normal, and stressed render schedules. Every case accepts and consumes the same rapid five-turn stream exactly once, leaves no queued input, reaches the same final rules hash, and rejects passive stick drift.
- Required `settings-screen-qualification-v1` evidence locks 6 nonempty sections and 34 described rows, preference schema 7 with schema-1/2/3/4/5/6 migration, raw keyboard and controller completion routes, Vibe adaptation opt-out/category isolation, default-off local playtest consent, uniform bounded stick-deadzone application, D-pad digital fallback at the maximum deadzone, single-instance Master mono downmix, section restore, separate tutorial reset, lossless reset cancellation, confirmed reset, atomic save/reload, and a visible recoverable save-failure path.
- Required `local-playtest-summary-qualification-v1` evidence locks default-off consent, schema-7 preference round-trip, terminal seeded human capture, the exact 26-field schema-2 allowlist, exact nine-row nested power summaries, identity-verified schema-1 migration, ten forbidden privacy field families, a 200-summary and 512 KiB source cap, a newest-20 export cap, local-only export, lossless deletion cancellation, confirmed permanent source/export deletion, and absence of an upload surface through raw keyboard and controller routes.
- Required `human-playtest-handoff-v1` evidence hash-locks the reviewed V070-06 protocol, four cohorts, formative/targeted/fresh stages, fifteen scenarios including the six power-synergy cases, six recovery profiles, reviewed fixed seeds, thirteen build-identity and nineteen observation fields, severity and repeat rules, privacy exclusions, and eleven prerequisite artifact paths. It must report zero retained human sessions, `experienceVerified: false`, and no human target ranges until reviewed participant evidence exists.
- Required `power-decision-qualification-v1` evidence hash-locks all nine power definitions, four tactical families, anti-redundancy eligibility, product reachability and compatibility, pre-collection offer visibility, active and held-state readability, all eight aggregate lifecycle stages, schema-2 local-only summaries, six seeded synergy scenarios, config identity separation, and the default-off, unwired Mutation Fork prototype. Human route quality and the prototype decision remain explicitly unverified.
- Required `onboarding-qualification-v2` evidence locks title-first startup for a new profile, an explicit optional Help offer, direct-play choice, eight deterministic action lessons, active keyboard/controller prompts, skip, completion, replay, isolated reset, and the prohibition on tutorial score, achievement, or replay writes.
- Required `run-end-qualification-v1` evidence locks summary order, exact collision/starvation attribution, relevant recovery guidance, fair-category personal-best persistence, terminal-input restart rejection, confirm-only keyboard/controller restart, unlock summary, and menu/settings/replay access.
- Required `player-data-recovery-qualification-v1` evidence locks five separate allowlisted reset categories, exact confirmation, cancel-without-write, verified backup before removal, corruption detection and restore rejection, conflict refusal without overwrite, successful restore, keyboard/controller routes, and visible recovery locations.
- Required `bare-arcade-loop-qualification-v1` evidence locks one-rules-step input response, exact bounded buffer order, production-token graphical contrast, fatal-cell visibility, wrap continuity, host-smoke p95/max pacing after 30 unmeasured stabilization frames per attempt, same-step death attribution, deliberate restart, zero transient reset residue, six cross-aspect/accessibility semantic frames, linked handoff evidence, and an explicit `pending` human-feel checklist. Exported smoke retains this focused minimum-effects burst only after the exercised runtime and rendering paths complete the three-profile stabilization sequence, while preserving every sample and ceiling.
- Required `feedback-matrix-qualification-v1` evidence locks unique coverage for all 19 ordered rules events and 15 shell actions, one dominant channel per row, complete accessibility alternatives, all 31 fallbacks, safe priority/cooldown/polyphony/ducking/shake ranges, explicit stacking/interruption, authored absence, zero unapproved asset implication, and flash/hitstop safety.
- Required `sfx-catalog-qualification-v1` evidence locks the 31-cue procedural fallback inventory, unique PCM fingerprints and runtime IDs, exact provenance/license declarations, measured peak bounds, no clipping, distinct navigation/combo/restart/achievement/death identities, nine one-to-one power activations, candidate exclusion, and rules isolation. Authored loudness and listening remain explicit pending gates.
- Required `shell-presentation-v1` evidence measures the owned fallback font and both palettes, requires the full prompt-family/shape matrix with text fallback, and proves distinct non-color state markers, paged long catalogs, and horizontal/vertical layout budgets at 150 percent text scale.
- Required `power-signal-v1` evidence lists the nine power colours, the ghost outline, and the phase body. It rejects OKLCH hue 300 to 360 above chroma 0.08, keeps phase and ghost colours at chroma 0.12 or less in the blue-violet band, requires 4.5:1 contrast on the board backgrounds, keeps the Last Stand ring at least 3:1 against the head, and requires every power pair to stay at least 0.08 OKLab apart under normal vision and simulated deuteranopia and protanopia unless that pair is explicitly icon-only. Letter icons remain the primary channel.
- Required `accessibility-presentation-v1` evidence crosses default, reduced-motion, flash-free, and combined profiles. It prohibits full-screen flashes, proves protective-profile shake is zero, retains the standard or longer caption window and all 31 cues/critical text, and requires an unchanged deterministic rules hash.
- Required `candidate-accessibility-audit-v1` evidence cross-binds accessibility presentation, shell presentation, settings, input cadence, audio, multimodal feedback, viewport, and power-signal records by exact SHA-256. Twelve ordered audit areas must pass. The gate requires keyboard-only and controller-only routes, independent remapping, single-action navigation, separated audio, mono output, visual alternatives, reduced motion, flash safety, P1 required-flow severity, and 150 percent text across all eight supported display classes. The release matrix requires 24 display rows across Windows, macOS, and Linux while retaining five explicit human checks.
- Required `mouse-input-qualification-v1` evidence drives the live shell with nine scaled main-menu targets, left confirm, right Back, middle pause, vertical and horizontal wheel navigation, and a head-relative gameplay click. It rejects letterbox input and proves keyboard/controller binding documents remain unchanged. Physical mouse and pointer-focus review remain outside automation.
- Required `manual-product-matrix-handoff-v2` evidence hash-binds the V090-07 contract and locks 144 platform-flow cells, 432 complete-device flow cells, 16 mouse-capability cells, 32 platform-profile cells, four platform rows, 12 session fields, six atomic result fields, and five pending physical gates. Only passing observations earn coverage. Device or profile presence alone cannot close the matrix. The superseded `e87db6e` handoff has zero sessions, and no current physical candidate exists until content approval and a fresh Release run.
- Required `external-validation-handoff-v1` evidence hash-binds the V090-08 contract and its human-playtest, manual-matrix, accessibility-guide, and execution-guide prerequisites. It locks four cohorts, three artifact platforms, four input classes, seven accessibility profiles, six comprehension checks, four de-identified report families, exact clean candidate and finding records, retained safe evidence files, fix-trigger and gate-rerun links, and P0 through P2 release rules. Protocol qualification records zero candidates, sessions, findings, and crashes with `externalValidationComplete: false` and `releaseAcceptance: false` until controlled execution is supplied.
- Required `release-materials-handoff-v2` evidence hash-binds the strict ten-document V090-09 foundation. A structurally complete candidate record must match the expected source revision and canonical application version; declare all three artifact-manifest hashes and OS/size disclosures; cover all four physical-input evidence sets, offline and save-location claims, separate content byte counts, six structurally recognized screenshot roles, two structurally recognized video roles, and eight evidence-linked marketing claims; and hash every retained file exactly. That state is `passed: true` and `candidateMaterialComplete: true`, but `releaseAcceptance` remains `false` pending artifact-manifest reconciliation, marketing-claim approval, visible image review, and video playback review. Current pending markers prevent the alpha documents from being presented as final candidate material.
- Required schema-3 native artifact evidence records whether the Agent Arena preview is excluded. `ExportRelease` must set that state true, omit AgentPlay, AgentViewer, and AgentHost payloads plus plugin and knowledge bundles, compile out the watch route, and pass path, adversarial-name, and compiled-marker checks. Debug must record the state false. A real Windows x64 Release export passes locally; retained macOS and Linux Release evidence still belongs to the first exact three-platform candidate run.
- Native `release-rehearsal-handoff-v2` evidence hash-binds the V090-10 and material-acceptance contracts plus release-material, signing, packaging, and recovery prerequisites. A final retained record must provide candidate, previous, and manifest files for all three platforms; a separately accepted material decision; 33 passing acquisition, signature, lifecycle, optional-content, rollback, and removal cells; unchanged protected user-data hashes; the migration fixture set; complete withdrawal; and verified publish, halt, replace, and communicate roles. Strict JSON, containment, stable hashes, manifest identity, exact retained-file closure, and atomic output are automated. The staged operations and approvals are external attestations that the validator checks but does not perform.
- Native `stable-promotion-handoff-v2` evidence fixes tag and version `1.0.0`, accepts ten exact decision kinds under a separate 43-gate authority, keeps nine decisions on one unsigned reviewed cohort, requires protected signing to bridge those inputs to the byte-changing public artifacts and manifests, and hash-verifies final provenance, checksums, the approved optional pack, public install results, and the preserved release record. The exact stable compatibility acknowledgements prevent a packaging-only change from weakening scored rules, migration, category identity, missing-content visibility, accessibility regression, or offline-core promises.
- Required `multimodal-feedback-v1` evidence locks four timer/text/shape/color hunger phases, four readable combo milestone states with shared score motion and a static reduced-motion fallback, nine unique power icon/name/state/cue contracts, pre-consumption protection telegraphs, two distinct death symbols and cues, and default/muted/reduced-motion/flash-free/combined profiles with at least two surviving death-attribution channels and an unchanged rules hash.
- Required `radio-behavior-qualification-v1` evidence locks catalog projection from validated manifests, complete station/track/pack metadata, shuffle without immediate repeat, explicit single-track repeat, pause/resume, station switching and last-track identity, end-of-track advance, mute/help state, missing-track recovery, missing-pack core continuity, packaged inventory, MP3 adapter presence, keyboard/controller station cycling, and radio/gameplay RNG plus rules-state isolation.
- Required `broadcast-qualification-v1` evidence locks eight complete planned station identities, explicit zero-approved state, four permitted host boundaries, ordinary-combo track continuity, track and host shuffle bags, cooldown and resume, event-aware ducking, critical-cue priority, caption fallback, an eight-segment run cap, adaptive-layer refusal, and radio/gameplay RNG plus rules-state isolation. Authored broadcast content remains a separate approval and listening gate.
- Required `mode-contract-qualification-v2` evidence locks `classic@1` and `vibe@1`, effective score categories, exact feature boundaries, 64 by 33 board, pause, seed, restart, keyboard/controller selection, deterministic hashes, default-on bounded Vibe adaptation, opt-out isolation, and cross-mode score isolation. Classic must survive beyond the Vibe starvation limit, spawn no power, retain combo zero, and award exactly 10 points per food; Vibe must retain pressure and full scoring. Required `adaptive-fairness-qualification-v1` evidence separately proves policy bounds and states, closed inputs, deterministic hashes, preference round-trip, score metadata, achievement eligibility, and all three score categories.
- Required `balance-laboratory-v1` evidence runs nine deterministic policies against three mode variants and twelve reviewed seeds. It locks ten hostile scenarios, 324 paired runs, at least 124,242 step comparisons, 27 distributions, 16-hex state hashes, verified outlier replay files and SHA-256 values, and a null first divergence. Required `observed-balance-baseline-evidence-v1` uses a separate reviewed 100-seed corpus for 2,700 runs and 27 hash-locked distributions. It records score, survival, length, food, combo, power, death, and outcome metrics while requiring the `ai-simulation-observation` classification and no human target ranges.
- Required `balance-experiment-guard-v1` evidence hash-locks the target-first, one-family experiment registry. Until structured human review establishes ranges, it requires zero targets, zero experiments, and `tuningEligible: false`; average score alone can never authorize a candidate.
- Required `score-identity-qualification-v1` evidence locks eight run-purpose/seed pairs, two separately competitive contexts, 14 schema-2 personal-best fields, 18 schema-1 history fields, a ten-score category cap, visible schema-1 personal-best migration to `Legacy 0.2`, and the hash-locked 25-achievement Classic/Vibe audit. Tutorial, practice, AI, replay, modified, and legacy contexts cannot update current personal bests.
- Required `score-browser-qualification-v1` evidence locks raw keyboard/controller entry, category navigation, two-step import confirmation, lossless cancel, exact-once Python schema-1 import, source SHA-256 and byte preservation, visible noncompetitive `Legacy 0.2`, current native category separation, existing-best history seeding, and shared reset/recovery ownership.
- Required `visual-hierarchy-qualification-v1` evidence locks a 160-particle global cap, 64 particles per event, one 0.35-strength shake source, zero full-screen flashes, three popups, one overlay, three protection-first head outlines, and 3:1 foreground contrast against both board palettes. It writes hash-verified 640 by 360 PNG review frames for quiet, maximum-safe busy, starvation warning, reduced-motion recovery, and flash-free game-over states while proving rules isolation. Platform pixel and subjective peripheral-vision review stay explicitly pending.
- Required `performance-qualification-v1` evidence stabilizes each minimum, default, and maximum-safe effect profile for 30 unmeasured process frames before capturing 40 live frame samples; publishes both counts; records average, p50, p95, p99, maximum, and driver availability; and rejects shared-host gross regressions above 25 ms average or 70 ms p95. The stabilization window keeps known exported-player startup, JIT, renderer initialization, and profile transitions outside the retained distribution without hiding any measured frame. If every average passes and only a profile's p95 fails, smoke permits one profile-scoped resample while retaining already-passing rows; the affected profile must pass the unchanged envelope on its final attempt. Structural, average, or repeated tail failures do not receive another attempt. Percentile interpolation is clamped to the measured source interval, so floating-point rounding cannot report a percentile beyond the observed extrema. The p99 and maximum remain diagnostics so one scheduler outlier cannot fail an otherwise healthy shared-runner distribution, and failed packaged runs retain their measurements. The 70 ms envelope covers the observed shared macOS timer-batching mode without relaxing the 25 ms sustained-work ceiling. Shared CI cannot prove target frame-rate acceptance, but these conservative bounds can reject gross regressions. The later focused bare-loop burst separately retains its 25 ms average, 60 ms p95, and 100 ms maximum ceilings. An initial miss captures three identical 40-frame bursts and reduces one-sided scheduling delay by taking the per-frame minimum; every raw summary, the policy, and the reduced result remain in evidence. A regression present in every replicate still fails the unchanged focused envelope. The maximum scene accounts for all 2,112 board cells, 160 particles, three popups, 12 audio channels, and 2,303 of the 2,400 permitted logical draw submissions. Exact 256-step hashes must match across profiles. The 16.67 ms target is published but not accepted from an unnamed shared runner.
- Required `vibe-level-qualification-v1` evidence locks five exact combo thresholds and complete background, HUD, trail, particle, camera, music, stinger, and static-signal budgets. Four upward transitions plus combo break fire once. Thirteen fixed scenes cover every level, transition, break, recovery, and both deaths. Seven default/accessibility profiles preserve static identity, zero flashes, requested motion/particle limits, exact rules state, and score category. Gameplay contrast stays above 4.56:1 across level and high-contrast backgrounds.
- Strict canonical-state restoration with schema 4, rules, RNG, geometry, command-queue, session achievement counters, near-miss cooldown/window state, and terminal-state validation under `fnv1a64-canonical-json-v5`.
- Generated native state-machine campaigns spanning eight seeds and 512 operations per seed, with command abuse, repeated restoration, session-counter parity, terminal restoration, and restart equivalence checks.
- Versioned pure-rules property campaign report (`rules-property-campaign-v1` / `property_campaign.json`) and inventory eligibility evidence (`content-eligibility-evidence-v1` / `content_eligibility.json`).
- Schema 1 `AchievementsDocument` / `AchievementsStore` profile unlocks with shell load/save and `ApplyProfileUnlocks` candidate suppression; Python `CoreSimulation` accepts `already_unlocked_achievements` for dual-runtime experiments.
- Logical Godot keyboard and any-controller actions, focus-loss pause safety, audio-bus registration, fallback-cue execution, typed Shield feedback priority, and clean headless shutdown checks.
- A native deterministic public content inventory with link-free path containment, strict classification, streaming SHA-256 hashes, bounded JSON, CSV, Markdown, WAV, MPEG, and full PNG container plus decoded-scanline integrity, independent zlib and Adler-32 validation, duplicate reporting, canonical atomic output, rights state, export eligibility, and release-blocker output. Export eligibility remains zero until pack quality and credit gates pass.
- Eleven committed NuGet lock files (`packages.lock.json`) verified via `dotnet restore --locked-mode` and transitive vulnerability audit (`dotnet package list --vulnerable --include-transitive`), pinned `dotnet format --verify-no-changes` and .NET 10 analyzer gates, and an executable anti-slop policy over active source and canonical docs.
- A strict schema 1 content-pack laboratory with exact approved allowlists, rights-derived credits, file hashes and sizes, game and ruleset ranges, station metadata, dependency checks, canonical encoding, and isolated optional-pack rejection.
- Schema 1 native first-divergence bundles that retain the shortest executed prefix reaching a mismatch, expected and actual normalized state and events, native canonical state and hash, fixture identity, seed, engine contract, platform metadata, and an exact test-filter reproduction command.
- A canonical replay schema with explicit `vibesnake-core@5` rules identity, RNG and state-hash algorithms, optional canonical capture time and explicit seeds, embedded schema 4 initial state, step-indexed logical actions, deterministic checkpoints, final observed outcome, fixed compatibility diagnostics, deterministic verification-work accounting, strict encoding, and SHA-256 payload integrity.
- A live recorder that retains rejected logical attempts, compares each Godot step with a private deterministic mirror, compares final canonical state, enforces command, step, lifecycle, and serialized-size bounds, and never saves a divergent recording.
- A platform-neutral replay store that performs bounded strict UTF-8 inspection, separates compatibility from deterministic verification, lists generated summaries newest first without payload reads, projects verified player-facing metadata and explicit failure states on a background boundary, preserves external sources, serializes save/export/delete decisions across processes, writes atomically without overwrite, deduplicates by verified payload, prepares stale-safe content-hashed deletion consent, and fails closed at explicit stored/export count and byte limits.
- Pure clock-free replay playback with verified construction, deterministic advance, exact reset and seek, plus Godot keyboard/controller browse, closed speed selection, pause, step, back-ten, HUD toggle, restart, return, export, delete-cancel/delete-confirm, focus-loss, and disconnect smoke coverage.
- Shared Python fixtures that declare `vibesnake-core@4` and either `positions-injected-or-random-output-normalized-v2` or `positions-and-power-state-injected-v1`, with native assertions that reject mismatched identity or randomness scope, prove random-stream use, preserve non-respawn food, compare random food placement through legal-free-cell outcomes instead of false coordinate equivalence, and compare the injected Shield lifecycle exactly.
- Hosted Windows x64, macOS Universal, and Linux x64 packaged-player gates that export and launch outside the checkout, require deterministic state hash `a268f8a93c22eef7`, own the player process through clean exit, reject engine warnings and leaked objects, reject Python and development payloads, detect the current checkout path and fixed development-path signatures in project payloads, reject packed export locks, and write per-file SHA-256 evidence. File counts, byte counts, and checksums remain per-build generated evidence.
- A CI-friendly exit status.

Run the native deterministic QA and frozen-fixture verification directly:

```powershell
dotnet test native/VibeSnake.slnx --configuration Release --no-build
dotnet run --project native/tools/RepositoryChecks/RepositoryChecks.csproj -- movement .
dotnet run --project native/tools/RepositoryChecks/RepositoryChecks.csproj -- core-rules .
dotnet run --project native/tools/RepositoryChecks/RepositoryChecks.csproj -- shield .
dotnet run --project native/tools/RepositoryChecks/RepositoryChecks.csproj -- phase-shift .
dotnet run --project native/tools/RepositoryChecks/RepositoryChecks.csproj -- last-stand .
dotnet run --project native/tools/RepositoryChecks/RepositoryChecks.csproj -- remaining-powers .
dotnet run --project native/tools/RepositoryChecks/RepositoryChecks.csproj -- achievement-candidates .
```

Generated evidence (`qa_reports/` or temporary coverage/smoke folders) belongs in CI artifacts or an explicitly retained test record, not normal source commits.

### Honest boundary

The narrow core differential adapter mirrors the frozen Python coordinator's ordering and legacy gameplay randomness, while its focused power adapters inject positions and state and deliberately exclude presentation. Those adapters' scope is not the product kernel's capability boundary. Separate current fixtures cover normalized random-stream use and respawns, Shield, Phase Shift, Last Stand, and every remaining power; pure product tests cover the complete C# Rules kernel. Native tooling owns exact frozen-vector rendering and freshness for all 167 achievement-candidate, Last Stand, Phase Shift, Shield, Remaining Powers, Core Rules, and Movement vectors while their separate C# parity tests remain the live consumers. Movement uses its own tested 1,000,000-byte lifecycle rather than expanding the shared 65,536-byte small-fixture boundary. The legacy Python runtime, test suite, and Python validators have been retired under V030-13; the seven frozen fixtures under `tests/fixtures/shared/` remain verified natively. Reviewed differences and excluded fields are tracked in [PARITY_DECISIONS.md](PARITY_DECISIONS.md).

## Quality model

```mermaid
flowchart TD
    A[Static and schema checks] --> B[Unit and property tests]
    B --> C[Pure deterministic run simulation]
    C --> D[Differential and replay tests]
    D --> E[Policy and balance campaigns]
    E --> F[Rendering and audio contract tests]
    F --> G[Built artifact and platform tests]
    G --> H[Human playtesting]
```

Each layer answers a different question. More simulation seeds do not compensate for a missing artifact test, and pixel snapshots do not compensate for a weak rules oracle.

## Required deterministic architecture

The final rules engine must have no dependency on Godot, Pygame, audio, rendering, wall-clock time, files, environment variables, or platform APIs. One fixed step receives state and commands, then returns new state and typed events.

### Inputs

- Ruleset and rules version.
- Initial state or new-run parameters.
- Fixed gameplay tick.
- Logical commands, not raw key codes.
- Explicit gameplay and AI random-stream states.
- Versioned content definitions needed by the rules.

### Outputs

- Complete canonical `RunState`.
- Ordered typed `RunEvent` list.
- Stable state hash.
- Optional diagnostic counters excluded from game behavior.

### Random-stream contract

Use separate, named, serializable streams for gameplay, AI decisions, cosmetic effects, radio selection, and non-gameplay copy. The gameplay algorithm and its version are part of the replay contract. Never rely on the unspecified future behavior of a platform's default random class.

### Time contract

- Rules advance only by integer fixed steps.
- Presentation interpolates between states and cannot change rules.
- Pause advances no gameplay step.
- Focus loss has an explicit policy and cannot leak buffered commands.
- Performance tests measure wall time, but correctness tests never pass or fail from shared-runner timing.

## Scenario schema

The versioned scenario format should support:

| Field | Purpose |
| --- | --- |
| `scenario_schema_version` | Safe evolution of fixtures |
| `scenario_id` and tags | Stable selection and reporting |
| `ruleset_id` and `rules_version` | Prevent invalid comparisons |
| Seeds by named stream | Exact reproduction |
| Initial state | Natural start or a targeted edge case |
| Policy or explicit command trace | Generated exploration or exact regression |
| Step limit and terminal expectation | Bound execution and state expected outcomes |
| Content overrides | Exercise one power, timer, or balance value |
| Required events | Assert milestones or resolution order |
| Forbidden events | Assert safety and non-occurrence |
| Invariants and metric probes | Add scenario-specific oracles |
| Artifact attachments | Reference screenshots, audio captures, logs, or replay files |

A failure prints a one-command reproduction, seed, first divergent step, expected and actual hashes, recent commands, relevant state slice, and artifact paths. Generated failures are minimized into permanent regression fixtures where possible.

## Invariant catalog

### State and geometry

- Every occupied cell is a valid grid cell.
- Ordered body and collision index represent the same coordinates under the active overlap rules.
- The head exists exactly once unless a documented phase state allows otherwise.
- Food, visible powers, and detached obstacles satisfy their exclusion contracts.
- A full grid resolves through the documented victory or food-absent state, never an infinite spawn loop.

### Input and stepping

- Illegal reversal is rejected.
- A valid buffered sequence is consumed in order with a bounded queue.
- One fixed step moves at most once.
- Pause, hitstop, focus loss, and menus cannot consume a gameplay command silently.
- Controller hot-plug never changes the rules command stream for the same logical input.

### Score and progression

- Score never decreases inside a run.
- Each score change has exactly one typed source event.
- Combo, multiplier, length, food count, and bonuses remain within their versioned formulas.
- AI and replay runs never advance human progression.
- Restart finalizes at most one run and resets every transient field.

### Powers and death

- Offer, spawn, collection, activation, duration, consumption, expiry, and cleanup occur at most once per instance.
- Collision resolution follows Phase Shift, recovery immunity, Shield, Last Stand, then death.
- Starvation bypasses Shield and may consume Last Stand.
- Duplicate and cross-family rules are enforced by the spawn director.
- Every active modifier is removed on restart and mode change.

### Persistence and content

- Save writes are atomic and future schemas are never overwritten.
- Replay, score, content pack, and custom personality identifiers are versioned.
- Invalid imported data fails closed with a precise report and leaves the original intact.
- Missing optional content never prevents a core run.

## Automated player portfolio

One strong bot leaves blind spots. The laboratory needs deliberately different policies:

| Policy | What it explores |
| --- | --- |
| Idle | Starvation, focus, and no-input behavior |
| Input chaos | Duplicate inputs, reversal attempts, buffer pressure, pause and restart races |
| Safe survivor | Long state sequences, wrapping, timer pressure, and cleanup |
| Food seeker | Growth, respawn, combo, score, and full-grid pressure |
| Power hunter | Every power lifecycle and interaction |
| Risk seeker | Near misses, recovery resources, boost, and high-intensity states |
| Boundary walker | Edges, corners, wraps, viewport mapping, and obstacle expiry |
| Scripted oracle | Exact known command and event traces |
| AI personality | Advertised behavior and seeded league differences |
| Replay ghost | Record, load, seek, resume, and divergence behavior |

Policies are test instruments, not claims about human behavior. Procedural personas can approximate styles and find divergent outcomes, but human observation remains necessary.

## Campaign tiers

Campaigns are triggered by change risk, merge state, and release state rather than calendar estimates.

| Gate | Required campaign |
| --- | --- |
| Local change | Targeted unit, property, and smallest reproducing scenarios |
| Pull request | Fixed smoke corpus across every policy and changed ruleset |
| Protected branch | Expanded seed corpus, replay comparison, persistence faults, and headless shell smoke |
| Balance candidate | Large policy matrix with distribution comparison and outlier replay retention |
| Release candidate | Full rules, content, artifact, OS, input, audio, display, save, reliability, and accessibility matrix |

Seed corpora are versioned. Always include low integers, previous failure seeds, boundary-state fixtures, and sampled seeds recorded with the report. A failed seed becomes a permanent regression unless the old expectation was invalid and the decision is documented.

## Balance laboratory

Balance reports should group by ruleset, rules version, policy, seed corpus, and content version. Useful measures include:

- Survival steps and death cause.
- Food, score, length, combo tiers, and time between food.
- Power offers, detours, collections, activations, expiries, saves, and death adjacency.
- Near-miss frequency and conversion into score or death.
- Time spent at each Vibe Level.
- Route entropy, wrap use, repeated loops, and unreachable targets.
- AI target selection, risk acceptance, and personality separation.
- Restart and transient-state leak counts.

Distribution changes require a declared reason, automated comparison, and eventual human review before final balance promotion. Human unavailability does not halt experiments or implementation. It leaves the experience conclusion pending. Use medians, percentiles, histograms, and effect sizes rather than trusting one mean. Do not make CI flaky by failing on a tiny sample's random fluctuation. Fixed corpora can enforce exact expectations; exploratory corpora produce reviewable evidence.

Automatic balance can detect dominant powers, useless offers, impossible seeds, extreme starvation, score inflation, and AI personality collapse. It cannot establish boredom, fairness perception, emotional payoff, music fatigue, or whether a difficult choice feels meaningful.

`native-ai-league-v1` runs all ten built-in personalities over the twelve reviewed QA seeds. Its 120 runs retain score, survival, food efficiency, power preference, risk exposure, dead-end rate, route efficiency, decision-trace hashes, final rules hashes, and rules-version grouping. A mirrored controller/run pair compares every one of 98,984 steps. Six counterfactual controllers per run change one trait to the opposite extreme while consuming the same random samples on the same observed states; all sixty now exceed the 100-basis-point materiality floor. `ai-personality-qualification-v1` independently reruns the matrix, checks one declared measured behavior range per built-in, hardens the shared custom schema, and locks truthful overlay/status data. AI identities are canonical, noncompetitive, and never written to score persistence.

## Property, model, and differential testing

- Property tests generate values and command sequences, then minimize a failure.
- Stateful tests generate operations such as start, turn, pause, collect, die, reset, save, load, and replay while checking invariants after each operation.
- Model-based tests compare the product with a smaller explicit state machine for menus, persistence, and content lifecycle.
- Differential tests run one scenario through the Python reference and the new C# engine, comparing normalized events and state hashes at every step.
- Metamorphic tests apply transformations that should preserve a relation, such as rotating a symmetric board and command trace, changing cosmetic selection, muting audio, or changing render frame rate while preserving rules outcomes.

Native C# deterministic state-machine and property campaigns (`rules-property-campaign-v1`) plus metamorphic suites (`NearMissMetamorphicTests.cs`) now carry the generated-sequence and symmetry checks previously initiated in the retired Python Hypothesis suite, preserving failing seeds as permanent regression cases.

The implemented differential foundation compares normalized state and ordered events rather than cross-language hashes because the frozen Python oracle does not implement the product PCG state or canonical JSON hash. Fixture metadata lists the exact comparison and exclusion scope. Current fixtures cover starvation ordering, collision precedence, full-grid victory, normalized random-stream use and respawns, Shield, Phase Shift, Last Stand, and the remaining powers. Any excluded field is an adapter limitation, not evidence that the authoritative C# product feature is unimplemented.

## Presentation automation

### Rendering

- Render every screen at each supported aspect ratio, text scale, contrast mode, motion profile, and input-prompt family.
- Capture stable reference frames at fixed presentation clocks and cosmetic seeds.
- Use semantic masks for critical regions so harmless particle variation does not hide layout regressions.
- Check bounds, clipping, focus visibility, safe areas, text overflow, minimum target size, head-food contrast, and fatal-cell visibility.
- Retain diff images when a threshold fails.

Intentional golden-image changes require an independent checker and remain subject to later art review. Golden images cannot judge whether art direction is excellent.

### Audio

- Assert typed event to bus, cue, priority, ducking, cooldown, and accessibility-caption mappings.
- Decode every shipped file and reject missing, corrupt, silent, clipped, duplicate, or manifest-mismatched assets.
- Measure peak, true-peak where supported, integrated loudness, duration, leading silence, and channel layout against content policy.
- Simulate overlapping critical cues and radio to ensure the priority mixer remains intelligible.
- Record station shuffle sequences and prevent immediate repeats.

Listening review on multiple devices remains mandatory for release, but its absence does not block further automated audio integration, measurement, or fault testing.

## Performance and reliability

Dedicated performance jobs on named hardware or controlled virtual machines own product acceptance. Shared CI cannot prove target frame rate, but conservative average, tail, and hard-frame bounds reject gross regressions while preserving evidence for diagnosis.

Reliability campaigns include:

- Repeated run, death, restart, menu, mode, and quit cycles.
- Long headless simulations with periodic state hashes.
- Controller and audio-device add, removal, and remap events.
- Focus loss and display-mode changes at every state.
- Read-only paths, full disk simulation, interrupted writes, corrupt files, future schemas, and non-ASCII paths.
- Missing, invalid, truncated, duplicate, and incompatible content packs.
- Replay load, seek, resume, and version rejection.
- Memory and handle leak checks across repeated scene transitions.

## Cross-platform artifact matrix

Windows, macOS, and Linux are first-class 1.0 platforms. Each platform builds on its native CI runner and tests the exact exported artifact outside the checkout.

The current workflow defines build, scripted headless launch, logical binding and focus checks, fallback-audio execution, isolated replay user data, warning and leak rejection, artifact inspection, manifest generation, and upload for all three systems. Release rows additionally run 100 fresh-profile launches and a candidate lifecycle preflight through the actual exported player. The lifecycle covers hash-identical repair, preferences schemas 1 through 6, personal-best schema 1, local-playtest-summary schema 1, source preservation, future-schema rejection without overwrite, optional-pack and player-data recovery, and application removal with data retained. Every packaged smoke mirrors 100,000 balanced-AI steps per Classic and Vibe ruleset, restarts 100 spectator sessions while checking reset state and eleven exact Godot resource samples, injects all seven roadmap fault classes, verifies local crash and first-divergence reports, and measures 120 live frames across three exact effects profiles. `release-matrix-qualification-v1` requires exactly three rows from one source revision and build mode, one state hash and lock-set digest, manifest-bound unsigned signing readiness, immutable read-only installs, deterministic package hashes, 600,000 compared steps, 300 spectator restarts, 21 fault rows, both triage report types, 360 performance samples, and one performance rules hash. Release-mode matrices additionally require 300 clean launches and 24 platform-fixture migration results; Debug matrices require those candidate-only totals to remain zero. Protected signing, selected-channel lifecycle, real cross-version rollback, retained Release execution, named-hardware performance acceptance, and final platform integration remain unclaimed until release evidence exists.

The required 1.0 matrix expands that foundation to input prompts, physical controller lifecycle, audio-device failure, display modes, save migration, optional content, logs, crash reporting, clean removal, and complete artifact identity. macOS must additionally verify signing, hardened runtime, notarization, stapling, and both supported CPU architectures. Windows must verify Authenticode when signing is enabled. Linux must verify executable permissions, the declared library baseline, desktop entry behavior, and supported display and audio paths.

## Automation-first continuation policy

Automation should reduce the human task to questions that cannot be answered mechanically. Before recording any player-facing system as ready for observation, automatically produce a handoff bundle containing:

- Exact application, ruleset, content, scenario, and source revision identities.
- Fixed seeds and minimized command traces for quiet, pressure, recovery, death, restart, and maximum-intensity states.
- Replays, normalized events, state hashes, screenshots, semantic masks, audio captures, cue timelines, performance traces, and accessibility-profile outputs.
- Input latency and buffer-consumption evidence for keyboard and controller action streams.
- Contrast, clipping, focus, text-scale, critical-cell occlusion, flash, motion, peak, loudness, ducking, cooldown, polyphony, and caption results.
- Balance distributions, effect sizes, dominant or useless strategy flags, outlier seeds, mutation survivors, and coverage gaps.
- A short list of experience questions that remain genuinely unautomatable.

If no human reviewer is available, label the build `automated-qualified, experience-unverified`, retain the bundle, and continue with the next reversible roadmap task whose technical prerequisites pass. Do not mark a human acceptance item complete, publish a fun claim, freeze a subjective tuning choice, or promote a release based on that label.

## Human validation handoff

A build is ready for focused human playtesting only when:

- No known severity-1 or severity-2 correctness issue remains in scope.
- Changed rules pass exact, property, stateful, replay, and relevant differential tests.
- The fixed seed corpus has no unexplained invariant or divergence failure.
- Balance reports contain no unreviewed extreme outlier or dominant strategy signal.
- Required screens, cues, content, and platform artifacts pass automated validation.
- The build records rules, seed, content, and revision identity for every test run.

Human testers then spend their attention on comprehension, control feel, tension, agency, surprise, fatigue, aesthetics, emotional payoff, and desire to replay. Their absence is an evidence gap, not an engineering stop signal.

## Research and tooling basis

- [Hypothesis stateful testing](https://hypothesis.readthedocs.io/en/latest/stateful.html): generates operation sequences, checks invariants after rules, and minimizes failures into short reproductions.
- [Search-based automated play testing with an EFSM](https://zenodo.org/records/5140432): demonstrates model-based action generation, meaningful model coverage, mutation detection, and discovery of unknown faults in a game.
- [Automated playtesting with procedural personas](https://ieee-cog.org/2019/papers/paper_127.pdf): supports using distinct automated play styles instead of treating one optimal agent as representative.
- [MDA framework](https://aaai.org/papers/ws04-04-001-mda-a-formal-approach-to-game-design-and-game-research/): reinforces the boundary between mechanically verified behavior and the player-facing experience that still needs human evaluation.
