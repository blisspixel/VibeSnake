# Contributing

Vibe Snake is in alpha. Changes should improve the playable experience while keeping source behavior, documentation, and tests aligned.

External contribution intake is currently closed until the repository has tested private security and conduct-reporting routes. Public source review is welcome, but maintainers must not accept pull requests or operate official community spaces before both confidential channels are available and documented. Keep the GitHub pull-request feature disabled while this policy is in force.

## Before changing code

1. Read the [status](docs/release/STATUS.md) and [roadmap](ROADMAP.md).
2. Install PowerShell 7 and the pinned .NET 10.0.404 SDK (`global.json`). Python is not required.
3. Restore locked native dependencies with `dotnet restore native/VibeSnake.slnx --locked-mode`.
4. Check the relevant subsystem guide in the [documentation hub](docs/README.md).
5. Apply the [code quality standards](docs/engineering/CODE_QUALITY_STANDARDS.md) to the change and its evidence.

## Definition of done

A change is complete when:

- Its behavior is covered by deterministic native xUnit tests.
- Coverlet enforces at least 90 percent line and 85 percent branch coverage per measured native module.
- `dotnet restore native/VibeSnake.slnx --locked-mode` and `dotnet build native/VibeSnake.slnx --configuration Release --no-restore` pass with zero warnings.
- `dotnet format native/VibeSnake.slnx --verify-no-changes --no-restore` passes.
- `dotnet run --project native/tools/RepositoryChecks/RepositoryChecks.csproj -- all .` passes for documentation, product-version, source, candidate-freeze, project-logo, station-badge, content-inventory, README screenshots, release-material foundation, release-rehearsal foundation, stable-promotion foundation, manual-product foundation, external-validation foundation, exact achievement-candidate, Last Stand, Phase Shift, Shield, Remaining Powers, Core Rules, and Movement fixture freshness, Agent Knowledge, Agent Interoperability, and Agent Plugin policy. Assembled Agent Host packages use the separate `host-package` route. Qualified download roots use `release-matrix`, and unsigned alpha assembly uses `unsigned-preview`. Canonical pack qualification uses `content-packs`, and an already-approved radio archive uses `radio-pack`. The scheduled upstream probe uses `interop-upstream`. Pending manual-review workspace preparation uses `product-review-prepare`. Hash-bound radio listening records use `radio-listening`. Full-decode radio qualification uses `radio-audio`. Station review-copy preparation uses `radio-review`. Sample-catalog listing uses `radio-preview`. Those eleven routes are outside `all`.
- The source and assembled Agent Plugin, interoperability baseline, and generated OKF bundle pass their drift and containment gates.
- `./scripts/test_native.ps1` passes.
- User-facing behavior and known limitations are reflected in the canonical docs.
- Save-data changes include a compatibility or migration decision.
- New assets have a documented license, source, size, and runtime ownership path.

Run the local CI equivalent before handing off a change:

```powershell
dotnet restore native/VibeSnake.slnx --locked-mode
dotnet build native/VibeSnake.slnx --configuration Release --no-restore
dotnet format native/VibeSnake.slnx --verify-no-changes --no-restore
dotnet run --project native/tools/RepositoryChecks/RepositoryChecks.csproj --configuration Release --no-build -- all .
dotnet run --project native/tools/RepositoryChecks/RepositoryChecks.csproj --configuration Release --no-build -- plugin integrations/vibesnake-agent-plugin
dotnet run --project native/tools/RepositoryChecks/RepositoryChecks.csproj --configuration Release --no-build -- knowledge .
dotnet run --project native/tools/RepositoryChecks/RepositoryChecks.csproj --configuration Release --no-build -- interop .
./scripts/package_agent_plugin.ps1 -OutputRoot TestResults/agent-plugin -Force
./scripts/package_agent_host.ps1 -OutputRoot TestResults/agent-host -Force
dotnet run --project native/tools/RepositoryChecks/RepositoryChecks.csproj --configuration Release --no-build -- plugin TestResults/agent-plugin/portable/vibesnake-agent --require-mcp
./scripts/test_native.ps1
```

Changes to native code, the Godot shell, export presets, artifact inspection, or
runtime packaging must also qualify the packaged player for the current operating
system:

```powershell
./scripts/test_native_export.ps1
```

Windows, macOS, and Linux artifact evidence remains a hosted release gate even
when the current-platform export passes locally.

## Test boundaries

The default suite is deterministic and does not call paid APIs or require a visible display. Manual and external-service validation programs are listed in the [testing guide](docs/engineering/TESTING.md). Do not silently move network-dependent checks into the default suite.

## Documentation policy

Markdown anywhere under `docs/` is canonical except the source-pointer policy under `docs/research/`. Raw research, superseded plans, and historical reports remain in the ignored local archive and must not be cited as current status or added to a public commit.

When behavior and documentation disagree, update both in the same change. Historical documents stay unchanged unless their organization or archive labeling is being corrected.
