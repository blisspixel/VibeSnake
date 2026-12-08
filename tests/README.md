# Shared Rules Fixtures

This directory retains the seven frozen deterministic rules fixtures under
[fixtures/shared/](fixtures/shared/) used by the native .NET qualification suite
in [native/tests/VibeSnake.Rules.Tests/](../native/tests/VibeSnake.Rules.Tests/)
and verified by `RepositoryChecks`.

All runtime tests and repository contract tests live in
[native/tests/VibeSnake.Rules.Tests/](../native/tests/VibeSnake.Rules.Tests/)
and run via `dotnet test` and `./scripts/test_native.ps1`.
