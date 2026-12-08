[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$GodotExecutable,

    [Parameter()]
    [string]$GodotArchivePath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
& (Join-Path $PSScriptRoot "test_native_bootstrap.ps1")
& (Join-Path $PSScriptRoot "test_preview_closeout.ps1")

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$toolchain = Get-Content -LiteralPath (Join-Path $repositoryRoot "native/toolchain.json") -Raw | ConvertFrom-Json
$spoofedIdentity = "$([string]$toolchain.godot.version).stable.mono.official.$([string]$toolchain.godot.commit)"

$verificationArguments = @{ GodotExecutable = $GodotExecutable }
if ($GodotArchivePath) {
    $verificationArguments.GodotArchivePath = $GodotArchivePath
}
& (Join-Path $PSScriptRoot "assert_godot_toolchain.ps1") @verificationArguments | Out-Null
& (Join-Path $PSScriptRoot "test_godot_import_cache.ps1") -GodotExecutable $GodotExecutable

$temporaryRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("vibesnake-powershell-gates-{0}" -f [Guid]::NewGuid())
$comparison = if ($IsWindows) { [StringComparison]::OrdinalIgnoreCase } else { [StringComparison]::Ordinal }
try {
    New-Item -ItemType Directory -Path $temporaryRoot | Out-Null
    if ($IsWindows) {
        $fakeExecutable = Join-Path $temporaryRoot "fake-godot.cmd"
        [System.IO.File]::WriteAllText(
            $fakeExecutable,
            "@echo off`r`necho $spoofedIdentity`r`n",
            [Text.UTF8Encoding]::new($false)
        )
    } else {
        $fakeExecutable = Join-Path $temporaryRoot "fake-godot"
        [System.IO.File]::WriteAllText(
            $fakeExecutable,
            "#!/bin/sh`nprintf '%s\n' '$spoofedIdentity'`n",
            [Text.UTF8Encoding]::new($false)
        )
        & chmod +x $fakeExecutable
        if ($LASTEXITCODE -ne 0) {
            throw "Could not make the fake Godot regression fixture executable."
        }
    }

    $fakeArguments = @{ GodotExecutable = $fakeExecutable }
    if ($GodotArchivePath) {
        $fakeArguments.GodotArchivePath = $GodotArchivePath
    }
    try {
        & (Join-Path $PSScriptRoot "assert_godot_toolchain.ps1") @fakeArguments | Out-Null
        throw "Godot verification accepted an executable that only spoofed the pinned version text."
    } catch {
        if ($_.Exception.Message -notlike "Godot executable bytes do not match*") {
            throw
        }
    }

    . (Join-Path $PSScriptRoot "native_artifact_policy.ps1")
    $allowedLauncher = Assert-NativeArtifactPath -RelativePath "VibeSnake.sh"
    if ($allowedLauncher -cne "VibeSnake.sh") {
        throw "Linux product launcher shell must remain allowlisted: $allowedLauncher"
    }
    try {
        Assert-NativeArtifactPath -RelativePath "tools/setup.sh" | Out-Null
        throw "Artifact policy accepted a non-product shell script: tools/setup.sh"
    } catch {
        if ($_.Exception.Message -notlike "Artifact contains prohibited content:*") {
            throw
        }
    }

    $prohibitedPaths = @(
        "python314.dll",
        "libpython3.14.so.1.0",
        "Frameworks/libpython3.14.dylib",
        "Python.framework/Versions/3.14/Python",
        ".env.local",
        "config/.env.production",
        "signing/windows-certificate.p12",
        "signing/AuthKey_RELEASE.p8",
        "signing/release.keystore"
    )
    foreach ($prohibitedPath in $prohibitedPaths) {
        try {
            Assert-NativeArtifactPath -RelativePath $prohibitedPath | Out-Null
            throw "Artifact policy accepted prohibited content: $prohibitedPath"
        } catch {
            if ($_.Exception.Message -notlike "Artifact contains prohibited content:*") {
                throw
            }
        }
    }

    Assert-NativeArtifactExcludesAgentArenaPreview `
        -ArtifactRelativePaths @(
            "VibeSnake.exe",
            "VibeSnake.pck",
            "data_VibeSnake.Game_windows_x86_64/VibeSnake.Game.dll"
        )
    $agentPreviewPaths = @(
        "data/VibeSnake.AgentPlay.dll",
        "Frameworks/VibeSnake.AgentViewer.DLL",
        "tools/VibeSnake.AgentHost.runtimeconfig.json",
        "integrations/vibesnake-agent-plugin/plugin.json",
        "INTEGRATIONS/VIBESNAKE-AGENT-KNOWLEDGE/rules.md",
        "skills/play-vibesnake/SKILL.md",
        "mcp.json",
        "data/VibeSnake.AgentPlay.dll.backup"
    )
    foreach ($agentPreviewPath in $agentPreviewPaths) {
        try {
            Assert-NativeArtifactExcludesAgentArenaPreview `
                -ArtifactRelativePaths @($agentPreviewPath)
            throw "Supported artifact policy accepted Agent Arena preview content: $agentPreviewPath"
        } catch {
            if ($_.Exception.Message -notlike "Supported artifact contains Agent Arena preview content:*") {
                throw
            }
        }
    }

    $cleanPayload = [Text.Encoding]::UTF8.GetBytes("VibeSnake.Game VibeSnake.Rules")
    Assert-NativeArtifactPayloadExcludesAgentArenaPreview `
        -Bytes $cleanPayload `
        -RelativePath "VibeSnake.Game.dll"
    foreach ($needle in @(
        "VibeSnake.AgentPlay",
        "VibeSnake.AgentViewer",
        "VibeSnake.AgentHost",
        "--agent-watch-pipe=",
        "--agent-watch-exhibitions",
        "--agent-watch-qualification",
        "--agent-watch-passports",
        "vibesnake-agent-plugin",
        "vibesnake-agent-knowledge"
    )) {
        try {
            Assert-NativeArtifactPayloadExcludesAgentArenaPreview `
                -Bytes ([Text.Encoding]::UTF8.GetBytes("prefix $needle suffix")) `
                -RelativePath "VibeSnake.Game.dll"
            throw "Supported artifact payload policy accepted Agent Arena marker: $needle"
        } catch {
            if ($_.Exception.Message -notlike "Supported artifact payload contains Agent Arena preview content in*") {
                throw
            }
        }
    }

    $invalidPaths = @(
        "/etc/passwd",
        "C:\secrets.txt",
        "C:secrets.txt",
        "\\server\share\secret.txt",
        ".",
        "bundle/..",
        "bundle/./file.txt",
        "bundle//file.txt"
    )
    foreach ($invalidPath in $invalidPaths) {
        try {
            Assert-NativeArtifactPath -RelativePath $invalidPath | Out-Null
            throw "Artifact policy accepted an invalid path: $invalidPath"
        } catch {
            if ($_.Exception.Message -notlike "Artifact contains an invalid path:*") {
                throw
            }
        }
    }

    . (Join-Path $PSScriptRoot "platform_path_policy.ps1")
    $absoluteFallback = Join-Path $temporaryRoot "data-fallback"
    $resolvedRelativeXdg = Get-AbsoluteEnvironmentPathOrDefault `
        -ConfiguredPath "relative/data" `
        -DefaultPath $absoluteFallback
    if ($resolvedRelativeXdg -cne [System.IO.Path]::GetFullPath($absoluteFallback)) {
        throw "Relative XDG data paths must resolve to the absolute platform fallback."
    }

    $inventoryPath = Join-Path $repositoryRoot "config/content_inventory.json"
    Assert-ArtifactRespectsContentInventory `
        -InventoryPath $inventoryPath `
        -ArtifactRelativePaths @("VibeSnake.exe", "VibeSnake.pck", "data_VibeSnake.Game_windows_x86_64/VibeSnake.Rules.dll")
    try {
        Assert-ArtifactRespectsContentInventory `
            -InventoryPath $inventoryPath `
            -ArtifactRelativePaths @("audio/radio/ambient_graceful_laminar.mp3")
        throw "Inventory gate accepted a non-exportEligible packaged asset path."
    } catch {
        if ($_.Exception.Message -notlike "Artifact contains inventory asset that is not exportEligible:*") {
            throw
        }
    }

    $ciWorkflowPath = Join-Path $repositoryRoot ".github/workflows/ci.yml"
    $ciWorkflow = Get-Content -LiteralPath $ciWorkflowPath -Raw
    $nativeTestScript = Get-Content -LiteralPath (Join-Path $repositoryRoot "scripts/test_native.ps1") -Raw
    $nativeCoverageScript = Get-Content -LiteralPath (Join-Path $repositoryRoot "scripts/test_native_coverage.ps1") -Raw
    $nativeExportScript = Get-Content -LiteralPath (Join-Path $repositoryRoot "scripts/test_native_export.ps1") -Raw
    $gameMainScript = Get-Content -LiteralPath (Join-Path $repositoryRoot "game/scripts/Main.cs") -Raw
    $gameProject = Get-Content -LiteralPath (Join-Path $repositoryRoot "game/VibeSnake.Game.csproj") -Raw

    # A fresh clone and the published source archive ship committed *.import
    # descriptors without their generated payloads, so the documented launcher must
    # guarantee the import cache before the first launch renders a resource.
    $playLauncher = Get-Content -LiteralPath (Join-Path $repositoryRoot "play.ps1") -Raw
    $importGuard = Get-Content -LiteralPath (
        Join-Path $repositoryRoot "scripts/assert_godot_import.ps1") -Raw
    if (-not $playLauncher.Contains("scripts/assert_godot_import.ps1", [StringComparison]::Ordinal)) {
        throw "play.ps1 must guarantee the Godot import cache before launching the game."
    }
    foreach ($requiredLauncherFragment in @(
        'DOTNET_NOLOGO = "1"',
        'DOTNET_GENERATE_ASPNET_CERTIFICATE = "false"',
        "Unrecognized launcher argument",
        "Write-LauncherUsage",
        "did not print a usable SDK version",
        "The selected host reported"
    )) {
        $launcherSource = if ($requiredLauncherFragment -like "*SDK*" -or $requiredLauncherFragment -like "The selected host*") {
            Get-Content -LiteralPath (Join-Path $repositoryRoot "scripts/assert_dotnet_sdk.ps1") -Raw
        } else {
            $playLauncher
        }
        if (-not $launcherSource.Contains($requiredLauncherFragment, [StringComparison]::Ordinal)) {
            throw "Launcher first-contact text is missing: $requiredLauncherFragment"
        }
    }
    foreach ($requiredImportFragment in @(
        "dest_files=",
        '"--headless", "--editor", "--path"',
        "Invoke-BoundedNativeProcess",
        "-TimeoutMilliseconds 300000",
        "GodotImportCache=Ready",
        "GodotImportCache=Rebuilt",
        "did not produce"
    )) {
        if (-not $importGuard.Contains($requiredImportFragment, [StringComparison]::Ordinal)) {
            throw "Godot import guard is missing: $requiredImportFragment"
        }
    }
    # Execute the documented launcher rather than only reading it. A playtester
    # reached exit 1 on both the no-argument and --agent-watch-* forms because an
    # advanced script leaves $args undefined and binds Godot switches as PowerShell
    # parameters. Both failures occur before the SDK probe, so hiding dotnet proves
    # argument handling survived that far without ever launching a window.
    $launcherProbeRoot = Join-Path $temporaryRoot "launcher-probe"
    New-Item -ItemType Directory -Path $launcherProbeRoot | Out-Null
    $launcherPath = Join-Path $launcherProbeRoot "play.ps1"
    Copy-Item -LiteralPath (Join-Path $repositoryRoot "play.ps1") -Destination $launcherPath
    # Resolve the interpreter before hiding PATH so the probe can still start.
    $powershellPath = (Get-Process -Id $PID).Path
    $bashCommand = Get-Command bash -ErrorAction SilentlyContinue
    $bashPath = if ($bashCommand) { $bashCommand.Source } else { $null }
    $originalPath = $env:PATH
    try {
        $env:PATH = $launcherProbeRoot
        foreach ($launcherArguments in @(
            @(),
            @("--agent-watch-pipe=vs_gate", "--agent-watch-token=gate-token"),
            @("--", "--agent-watch-pipe=vs_gate"),
            @("--", "--seed=42"),
            @(
                "--agent-watch-exhibitions",
                "--agent-watch-qualification",
                "--agent-watch-passports",
                "--agent-watch-accessibility"
            )
        )) {
            $launcherProbeText = (
                & $powershellPath -NoProfile -File $launcherPath @launcherArguments 2>&1 |
                    Out-String)
            $label = if ($launcherArguments.Count -eq 0) {
                "<none>"
            } else {
                $launcherArguments -join " "
            }
            if ($launcherProbeText -match "cannot be retrieved because it has not been set" -or
                $launcherProbeText -match "A parameter cannot be found") {
                throw "play.ps1 failed argument binding for [$label]: $launcherProbeText"
            }
            if ($launcherProbeText -notmatch "SDK is required") {
                throw "play.ps1 did not reach its SDK probe for [$label]: $launcherProbeText"
            }
        }
        # Help must exit before the SDK probe. Invoke the real script: the copy
        # above has no sibling VERSION file, and usage reads that file.
        $realLauncher = Join-Path $repositoryRoot "play.ps1"
        foreach ($helpArguments in @(
            @("--help"),
            @("-h"),
            @("--version"),
            @("--", "--help"),
            @("--version", "--agent-watch-pipe=vs_gate", "--agent-watch-token=gate-token")
        )) {
            $helpText = (
                & $powershellPath -NoProfile -File $realLauncher @helpArguments 2>&1 |
                    Out-String)
            $helpLabel = $helpArguments -join " "
            if ($LASTEXITCODE -ne 0) {
                throw "play.ps1 help exited $LASTEXITCODE for [$helpLabel]: $helpText"
            }
            foreach ($requiredHelpFragment in @(
                "0.3.0-alpha.1",
                "--agent-watch-pipe=",
                "--agent-watch-token=",
                "--agent-watch-exhibitions",
                "--agent-watch-qualification",
                "--agent-watch-passports",
                "--agent-watch-accessibility",
                "docs/engineering/AGENT_PLAY.md",
                "VibeSnake.AgentHost.csproj",
                "first launch can take a few minutes"
            )) {
                if (-not $helpText.Contains($requiredHelpFragment, [StringComparison]::Ordinal)) {
                    throw "play.ps1 help for [$helpLabel] is missing [$requiredHelpFragment]: $helpText"
                }
            }
            if ($helpText.Contains("SDK is required", [StringComparison]::Ordinal) -or
                $helpText.Contains("verifying Godot", [StringComparison]::Ordinal)) {
                throw "play.ps1 help for [$helpLabel] started the launcher: $helpText"
            }
        }
        foreach ($unknownArguments in @(
            @("--not-a-real-flag"),
            @("--agent-watch-pipe="),
            @("--agent-watch-smoke")
        )) {
            $unknownText = (
                & $powershellPath -NoProfile -File $launcherPath @unknownArguments 2>&1 |
                    Out-String)
            $unknownLabel = $unknownArguments -join " "
            if ($LASTEXITCODE -eq 0 -or
                -not $unknownText.Contains("Unrecognized launcher argument", [StringComparison]::Ordinal) -or
                $unknownText.Contains("SDK is required", [StringComparison]::Ordinal)) {
                throw "play.ps1 forwarded an unrecognised flag [$unknownLabel]: exit=$LASTEXITCODE $unknownText"
            }
        }
    }
    finally {
        $env:PATH = $originalPath
    }
    if ($bashPath) {
        $shellHelp = (& $bashPath (Join-Path $repositoryRoot "play.sh") "--help" 2>&1 | Out-String)
        if ($LASTEXITCODE -ne 0 -or
            -not $shellHelp.Contains("0.3.0-alpha.1", [StringComparison]::Ordinal) -or
            -not $shellHelp.Contains("docs/engineering/AGENT_PLAY.md", [StringComparison]::Ordinal) -or
            $shellHelp.Contains("SDK is required", [StringComparison]::Ordinal) -or
            $shellHelp.Contains("verifying Godot", [StringComparison]::Ordinal)) {
            throw "play.sh --help did not print usage: exit=$LASTEXITCODE $shellHelp"
        }
    }

    # A successful guard must publish its own status, independent of previously
    # failed native commands. Its bounded Process API does not set LASTEXITCODE.
    $global:LASTEXITCODE = 17
    $importGuardOutput = & (Join-Path $repositoryRoot "scripts/assert_godot_import.ps1") `
        -GodotExecutable $GodotExecutable
    $importGuardOutput | Write-Output
    if ($LASTEXITCODE -ne 0) {
        throw "The Godot import guard failed against the repository game project."
    }
    if (-not ($importGuardOutput | Where-Object { $_ -like "GodotImportDeclaredCount=*" })) {
        throw "The Godot import guard did not report its declared destination count."
    }
    if (-not ($importGuardOutput | Where-Object { $_ -like "GodotImportCache=*" })) {
        throw "The Godot import guard did not report a cache state."
    }
    if (
        -not $gameProject.Contains("'`$(Configuration)' == 'ExportRelease'") -or
        -not $gameProject.Contains("<AgentArenaPreview") -or
        -not $gameProject.Contains("AGENT_ARENA_PREVIEW") -or
        -not $gameMainScript.Contains("#if AGENT_ARENA_PREVIEW") -or
        -not $nativeExportScript.Contains("inspect_native_artifact.ps1")
    ) {
        throw "Supported Release artifacts must compile out and inspect the Agent Arena preview."
    }
    foreach ($coverageConsumer in @($ciWorkflow, $nativeTestScript)) {
        if (-not $coverageConsumer.Contains("test_native_coverage.ps1", [StringComparison]::Ordinal)) {
            throw "Native coverage consumer does not invoke the shared coverage gate."
        }
    }
    if (-not $nativeTestScript.Contains('"ExportRelease"', [StringComparison]::Ordinal)) {
        throw "Ordinary native qualification must compile the supported ExportRelease configuration."
    }
    foreach ($requiredPackagedHostFragment in @(
        "package_agent_host.ps1",
        "VIBESNAKE_AGENT_HOST_ROOT",
        "FullyQualifiedName~Godot_watch_screen"
    )) {
        if (-not $nativeTestScript.Contains($requiredPackagedHostFragment, [StringComparison]::Ordinal)) {
            throw "Godot packaged-host viewer qualification is missing: $requiredPackagedHostFragment"
        }
    }
    foreach ($requiredCoverageFragment in @(
        "-p:Threshold=90%2c85",
        "-p:ThresholdType=line%2cbranch",
        "-p:ThresholdStat=minimum",
        'for ($attempt = 1; $attempt -le 2; $attempt++)',
        "Native tests failed; a coverage-report retry cannot hide a test failure.",
        "Coverlet truncated a hit stream after a green test run.",
        "Coverlet reported zero hits for an instrumented module after a green test run.",
        "Unable to read beyond the end of the stream",
        '$testsPassed = $false',
        '$coverletTruncated = $false',
        '$instrumentedModuleReportedZeroCoverage = $false',
        "Write-Output `$testLine",
        '$testsPassed = $true',
        '$coverletTruncated = $true',
        '$instrumentedModuleReportedZeroCoverage = $true',
        "build-server",
        "Assert-NativeCoverageReport"
    )) {
        if (-not $nativeCoverageScript.Contains($requiredCoverageFragment, [StringComparison]::Ordinal)) {
            throw "Native coverage gate is missing: $requiredCoverageFragment"
        }
    }
    foreach ($prohibitedCoverageFragment in @(
        "System.Collections.Generic.List",
        "-join [Environment]::NewLine"
    )) {
        if ($nativeCoverageScript.Contains($prohibitedCoverageFragment, [StringComparison]::Ordinal)) {
            throw "Native coverage script retains unbounded output: $prohibitedCoverageFragment"
        }
    }
    . (Join-Path $repositoryRoot "scripts/test_native_coverage.ps1")
    $powershellExecutable = (Get-Process -Id $PID).Path
    $retryResult = $null
    $retryOutput = @(Invoke-NativeCoverageTestProcess `
        -Executable $powershellExecutable `
        -CommandArguments @(
            "-NoLogo",
            "-NoProfile",
            "-NonInteractive",
            "-Command",
            '[Console]::Out.WriteLine("stdout-marker"); [Console]::Error.WriteLine("stderr-marker"); [Console]::Out.WriteLine("Passed!  - Failed:     0,"); [Console]::Error.WriteLine("Unable to read beyond the end of the stream"); exit 7'
        ) `
        -Result ([ref]$retryResult))
    if ($retryResult.ExitCode -ne 7 `
        -or -not $retryResult.TestsPassed `
        -or -not $retryResult.CoverletTruncated `
        -or $retryResult.InstrumentedModuleReportedZeroCoverage `
        -or (Get-NativeCoverageAttemptAction -Result $retryResult) -cne "retry" `
        -or $retryOutput -notcontains "stdout-marker" `
        -or $retryOutput -notcontains "stderr-marker") {
        throw "Native coverage streaming retry classification failed."
    }
    $zeroCoverageResult = $null
    $zeroCoverageOutput = @(Invoke-NativeCoverageTestProcess `
        -Executable $powershellExecutable `
        -CommandArguments @(
            "-NoLogo",
            "-NoProfile",
            "-NonInteractive",
            "-Command",
            '[Console]::Out.WriteLine("Passed!  - Failed:     0,"); [Console]::Out.WriteLine("| VibeSnake.AgentHost    | 0%     | 0%     | 0%     |"); exit 7'
        ) `
        -Result ([ref]$zeroCoverageResult))
    if ($zeroCoverageResult.ExitCode -ne 7 `
        -or -not $zeroCoverageResult.TestsPassed `
        -or $zeroCoverageResult.CoverletTruncated `
        -or -not $zeroCoverageResult.InstrumentedModuleReportedZeroCoverage `
        -or (Get-NativeCoverageAttemptAction -Result $zeroCoverageResult) -cne "retry" `
        -or $zeroCoverageOutput.Count -ne 2) {
        throw "Native coverage zero-hit module retry classification failed."
    }
    $zeroCoverageOnlyResult = $null
    Invoke-NativeCoverageTestProcess `
        -Executable $powershellExecutable `
        -CommandArguments @(
            "-NoLogo",
            "-NoProfile",
            "-NonInteractive",
            "-Command",
            '[Console]::Out.WriteLine("| VibeSnake.AgentViewer  | 0%     | 0%     | 0%     |"); exit 7'
        ) `
        -Result ([ref]$zeroCoverageOnlyResult) | Out-Null
    if ($zeroCoverageOnlyResult.TestsPassed `
        -or $zeroCoverageOnlyResult.CoverletTruncated `
        -or -not $zeroCoverageOnlyResult.InstrumentedModuleReportedZeroCoverage `
        -or (Get-NativeCoverageAttemptAction -Result $zeroCoverageOnlyResult) -cne "fail") {
        throw "Native coverage retry classification accepted a zero-hit module without a pass marker."
    }
    $passedOnlyResult = $null
    Invoke-NativeCoverageTestProcess `
        -Executable $powershellExecutable `
        -CommandArguments @(
            "-NoLogo",
            "-NoProfile",
            "-NonInteractive",
            "-Command",
            '[Console]::Out.WriteLine("Passed!  - Failed:     0,"); exit 7'
        ) `
        -Result ([ref]$passedOnlyResult) | Out-Null
    if (-not $passedOnlyResult.TestsPassed `
        -or $passedOnlyResult.CoverletTruncated `
        -or $passedOnlyResult.InstrumentedModuleReportedZeroCoverage `
        -or (Get-NativeCoverageAttemptAction -Result $passedOnlyResult) -cne "fail") {
        throw "Native coverage retry classification accepted a pass marker without truncation."
    }
    $truncationOnlyResult = $null
    Invoke-NativeCoverageTestProcess `
        -Executable $powershellExecutable `
        -CommandArguments @(
            "-NoLogo",
            "-NoProfile",
            "-NonInteractive",
            "-Command",
            '[Console]::Error.WriteLine("Unable to read beyond the end of the stream"); exit 7'
        ) `
        -Result ([ref]$truncationOnlyResult) | Out-Null
    if ($truncationOnlyResult.TestsPassed `
        -or -not $truncationOnlyResult.CoverletTruncated `
        -or $truncationOnlyResult.InstrumentedModuleReportedZeroCoverage `
        -or (Get-NativeCoverageAttemptAction -Result $truncationOnlyResult) -cne "fail") {
        throw "Native coverage retry classification accepted truncation without a pass marker."
    }
    $successResult = $null
    $successOutput = @(Invoke-NativeCoverageTestProcess `
        -Executable $powershellExecutable `
        -CommandArguments @(
            "-NoLogo",
            "-NoProfile",
            "-NonInteractive",
            "-Command",
            '[Console]::Out.WriteLine("Passed!  - Failed:     0,"); exit 0'
        ) `
        -Result ([ref]$successResult))
    if ($successResult.ExitCode -ne 0 `
        -or -not $successResult.TestsPassed `
        -or $successResult.CoverletTruncated `
        -or $successResult.InstrumentedModuleReportedZeroCoverage `
        -or (Get-NativeCoverageAttemptAction -Result $successResult) -cne "validate" `
        -or $successOutput.Count -ne 1) {
        throw "Native coverage streaming success classification failed."
    }
    $failureResult = $null
    $failureOutput = @(Invoke-NativeCoverageTestProcess `
        -Executable $powershellExecutable `
        -CommandArguments @(
            "-NoLogo",
            "-NoProfile",
            "-NonInteractive",
            "-Command",
            '[Console]::Error.WriteLine("true-test-failure"); exit 3'
        ) `
        -Result ([ref]$failureResult))
    if ($failureResult.ExitCode -ne 3 `
        -or $failureResult.TestsPassed `
        -or $failureResult.CoverletTruncated `
        -or $failureResult.InstrumentedModuleReportedZeroCoverage `
        -or (Get-NativeCoverageAttemptAction -Result $failureResult) -cne "fail" `
        -or $failureOutput -notcontains "true-test-failure") {
        throw "Native coverage streaming failure classification failed."
    }
    foreach ($requiredLocalizationFragment in @(
        "ShellLocalization.All.Count == 743",
        "DrawNewBestSignature(",
        "NoteShadesTipClock();",
        "entry.Parameters.Count > 0) == 113",
        'AgentActionRejection.WrongActionProfile =>',
        '"agent-arena.action.rejected-wrong-profile"',
        'AgentActionRejection.MutationCapacityExceeded =>',
        '"agent-arena.action.rejected-mutation-capacity"',
        'private void DrawFittedAgentLabel(',
        'FitAgentOverlayText(',
        '_shellSettings.ReducedMotion && coalescedFrames > 0',
        'AgentViewerOverlayLayoutPassed: agentViewerOverlayLayoutPassed',
        'RunHudTitleLayoutPassed: runHudTitleLayoutPassed',
        'RunHudRowLayoutPassed: runHudRowLayoutPassed',
        'RunModeTitleText(mode.DisplayName, titleStatus)',
        'private void DrawRunHudCell(',
        'private readonly record struct RunHudCell(',
        'previous.RightEdge + RunHudCellGutter > next.Left',
        'GameActions.FixedPromptBindings.ContainsKey(action)',
        'DrawAgentPassportPrompts(receiptAvailable: true);',
        'Localize("action.open-latest-receipt")',
        'UnboundPromptActionCount: unboundPromptActions.Count'
    )) {
        if (-not $gameMainScript.Contains($requiredLocalizationFragment, [StringComparison]::Ordinal)) {
            throw "Godot localization evidence is missing catalog count: $requiredLocalizationFragment"
        }
    }
    foreach ($requiredLocalizationFragment in @(
        '($localizationEvidence.stringCount -ne 743)',
        '($localizationEvidence.parameterizedStringCount -ne 113)',
        '(-not $localizationEvidence.runHudTitleLayoutPassed)',
        '(-not $localizationEvidence.runHudRowLayoutPassed)',
        '($localizationEvidence.runHudRowMinimumFontSize -lt 14)',
        '($localizationEvidence.unboundPromptActionCount -ne 0)'
    )) {
        if (-not $nativeTestScript.Contains($requiredLocalizationFragment, [StringComparison]::Ordinal)) {
            throw "Native localization gate is missing catalog count: $requiredLocalizationFragment"
        }
    }
    foreach ($requiredPresentationBudgetFragment in @(
        '($presentationFrameEvidence.measurementPolicy -ne "bounded-pointwise-minimum-v1")',
        '($presentationFrameEvidence.requiredReplicateCount -ne 3)',
        '($presentationFrameEvidence.attemptCount -notin @(1, 3))',
        '($presentationFrameEvidence.sampleCount -lt 40)',
        '($presentationFrameEvidence.averageMilliseconds -gt 25.0)',
        '($presentationFrameEvidence.p95Milliseconds -gt 60.0)',
        '($presentationFrameEvidence.maxMilliseconds -gt 100.0)'
    )) {
        if (-not $nativeTestScript.Contains(
            $requiredPresentationBudgetFragment,
            [StringComparison]::Ordinal)) {
            throw "Native presentation gate drifted from the Godot bare-loop budget: $requiredPresentationBudgetFragment"
        }
    }
    if ($nativeTestScript.Contains(
        '($presentationFrameEvidence.p95Milliseconds -gt 50.0)',
        [StringComparison]::Ordinal)) {
        throw "Native presentation gate retained the obsolete 50 ms p95 ceiling."
    }
    $performanceRetryPolicyCall =
        $gameMainScript.IndexOf(
            'ExecutePerformanceRetryPolicySmokeTest();',
            [StringComparison]::Ordinal)
    $performanceSmokeCall =
        $gameMainScript.IndexOf(
            'await ExecutePerformanceQualificationSmokeTestAsync();',
            [StringComparison]::Ordinal)
    $presentationSmokeCall =
        $gameMainScript.IndexOf(
            'var frameSummary = await ExecutePresentationFrameSamplerSmokeTestAsync();',
            [StringComparison]::Ordinal)
    $bareLoopSmokeCall =
        $gameMainScript.IndexOf(
            'ExecuteBareArcadeLoopSmokeTest(frameSummary);',
            [StringComparison]::Ordinal)
    if (($performanceRetryPolicyCall -lt 0) -or
        ($performanceSmokeCall -le $performanceRetryPolicyCall) -or
        ($presentationSmokeCall -le $performanceSmokeCall) -or
        ($bareLoopSmokeCall -le $presentationSmokeCall)) {
        throw "Godot smoke must qualify all performance profiles before retaining the focused bare-loop burst."
    }
    foreach ($requiredPackagedPerformanceFragment in @(
        'Remove-Item -LiteralPath $packagedPerformancePath -Force',
        '($performanceBudget.sharedHostMaximumP95Milliseconds -ne 70.0)',
        '"The exported player did not retain presentation frame evidence."',
        '($presentationFrameEvidence.averageMilliseconds -gt 25.0)',
        '"The exported player did not retain bare arcade-loop evidence."',
        '(-not $bareLoopEvidence.framePacingComplete)'
    )) {
        if (-not $nativeExportScript.Contains(
            $requiredPackagedPerformanceFragment,
            [StringComparison]::Ordinal)) {
            throw "Packaged performance evidence gate is missing: $requiredPackagedPerformanceFragment"
        }
    }
    if (-not $nativeExportScript.Contains(
        '"effective_schema=7 code=Success"',
        [StringComparison]::Ordinal)) {
        throw "Candidate repair launch must require the current preferences schema."
    }
    foreach ($requiredReadOnlyProbeFragment in @(
        'catch [System.UnauthorizedAccessException]',
        '$readOnlyWriteExceptionType = $_.Exception.GetType().FullName',
        '$readOnlyWriteExceptionType -eq "System.UnauthorizedAccessException"',
        'writeProbeExceptionType = $readOnlyWriteExceptionType'
    )) {
        if (-not $nativeExportScript.Contains(
            $requiredReadOnlyProbeFragment,
            [StringComparison]::Ordinal)) {
            throw "Read-only install probe can hide an unrelated write failure: $requiredReadOnlyProbeFragment"
        }
    }
    if ($gameMainScript.Contains("_progressionStore?.Save", [StringComparison]::Ordinal)) {
        throw "Progression persistence can silently claim success without an initialized store."
    }
    foreach ($requiredProgressionFailureFragment in @(
        'if (!TrySaveProgression("progression_save_failed"))',
        'if (TrySaveProgression("progression_unavailable_smoke"))',
        'ExecuteUnavailableProgressionPersistenceSmokeTest();'
    )) {
        if (-not $gameMainScript.Contains(
            $requiredProgressionFailureFragment,
            [StringComparison]::Ordinal)) {
            throw "Progression failure qualification is missing: $requiredProgressionFailureFragment"
        }
    }
    foreach ($requiredPlayerDataFailureFragment in @(
        'PlayerDataOperationCompletion.Failed',
        'if (ShouldQuitAfterPlayerDataWork())',
        '!= Localize("status.player-data.quit-canceled")',
        'A failed player-data operation released quit or concealed the failure.'
    )) {
        if (-not $gameMainScript.Contains(
            $requiredPlayerDataFailureFragment,
            [StringComparison]::Ordinal)) {
            throw "Player-data failure qualification is missing: $requiredPlayerDataFailureFragment"
        }
    }
    if ($ciWorkflow -match '\$\{\{\s*secrets\.') {
        throw "Ordinary CI must not reference signing or release secrets."
    }
    $godotJobStart = $ciWorkflow.IndexOf("  godot-smoke:", [StringComparison]::Ordinal)
    $releaseMatrixJobStart = $ciWorkflow.IndexOf(
        "  release-matrix:",
        [StringComparison]::Ordinal)
    $attestationJobStart = $ciWorkflow.IndexOf(
        "  attest-qualified-manifests:",
        [StringComparison]::Ordinal)
    $radioPackJobStart = $ciWorkflow.IndexOf(
        "  package-approved-radio-content:",
        [StringComparison]::Ordinal)
    $alphaAssembleJobStart = $ciWorkflow.IndexOf(
        "  assemble-native-alpha:",
        [StringComparison]::Ordinal)
    $alphaPublishJobStart = $ciWorkflow.IndexOf(
        "  publish-native-alpha:",
        [StringComparison]::Ordinal)
    if (
        $godotJobStart -lt 0 -or
        $releaseMatrixJobStart -le $godotJobStart -or
        $attestationJobStart -le $releaseMatrixJobStart -or
        $radioPackJobStart -le $attestationJobStart -or
        $alphaAssembleJobStart -le $radioPackJobStart -or
        $alphaPublishJobStart -le $alphaAssembleJobStart
    ) {
        throw "CI must keep artifact smoke, aggregate matrix, and provenance in ordered separate jobs."
    }
    $godotJob = $ciWorkflow.Substring(
        $godotJobStart,
        $releaseMatrixJobStart - $godotJobStart)
    if ($godotJob.Contains("id-token: write", [StringComparison]::Ordinal)) {
        throw "Ordinary Godot smoke must not receive provenance identity permissions."
    }
    foreach ($requiredGodotFragment in @(
        '$candidateLaunchCount = if ($env:VIBESNAKE_QUALIFICATION_BUILD_MODE -eq "Release") { 100 } else { 0 }',
        "CandidateLaunchCount = `$candidateLaunchCount",
        '$exportArguments["CandidateLifecycle"] = $true',
        "./scripts/test_native_export.ps1 @exportArguments"
    )) {
        if (-not $godotJob.Contains($requiredGodotFragment, [StringComparison]::Ordinal)) {
            throw "Native candidate launch campaign is missing: $requiredGodotFragment"
        }
    }
    $releaseMatrixJob = $ciWorkflow.Substring(
        $releaseMatrixJobStart,
        $attestationJobStart - $releaseMatrixJobStart)
    foreach ($requiredMatrixFragment in @(
        "needs: godot-smoke",
        "pattern: vibesnake-*-qualification-evidence",
        "pattern: vibesnake-*-manifest",
        "dotnet run --project native/tools/RepositoryChecks/RepositoryChecks.csproj",
        "--configuration Release --no-restore -- release-matrix release-matrix",
        "COMMIT_SHA: `${{ github.sha }}",
        '"${COMMIT_SHA}" "$build_mode" TestResults/release-matrix/release_matrix.json',
        "name: vibesnake-release-matrix"
    )) {
        if (-not $releaseMatrixJob.Contains($requiredMatrixFragment, [StringComparison]::Ordinal)) {
            throw "Aggregate release matrix job is missing: $requiredMatrixFragment"
        }
    }
    if ($releaseMatrixJob.Contains("id-token: write", [StringComparison]::Ordinal)) {
        throw "Aggregate release matrix must not receive provenance identity permissions."
    }
    $attestationJob = $ciWorkflow.Substring(
        $attestationJobStart,
        $radioPackJobStart - $attestationJobStart)
    foreach ($requiredAttestationFragment in @(
        "needs: [godot-smoke, release-matrix]",
        "id-token: write",
        "attestations: write",
        "artifact-metadata: write",
        "actions/attest@1e69f48acb82d1966a394da916b4c1698aa569d6",
        "(github.event_name == 'workflow_dispatch' && (github.ref == 'refs/heads/main' || startsWith(github.ref, 'refs/tags/'))) || startsWith(github.ref, 'refs/tags/')"
    )) {
        if (-not $attestationJob.Contains($requiredAttestationFragment, [StringComparison]::Ordinal)) {
            throw "Separated provenance job is missing: $requiredAttestationFragment"
        }
    }
    $radioPackJob = $ciWorkflow.Substring(
        $radioPackJobStart,
        $alphaAssembleJobStart - $radioPackJobStart)
    foreach ($requiredRadioPackFragment in @(
        "startsWith(github.ref, 'refs/tags/v') && contains(github.ref_name, '-alpha.')",
        "needs: quality",
        "Expected exactly one approved alpha radio manifest",
        "--configuration Release --no-restore -- radio-pack",
        "name: vibesnake-approved-radio-pack"
    )) {
        if (-not $radioPackJob.Contains($requiredRadioPackFragment, [StringComparison]::Ordinal)) {
            throw "Approved alpha radio-pack job is missing: $requiredRadioPackFragment"
        }
    }
    $alphaAssembleJob = $ciWorkflow.Substring(
        $alphaAssembleJobStart,
        $alphaPublishJobStart - $alphaAssembleJobStart)
    foreach ($requiredAlphaAssembleFragment in @(
        "startsWith(github.ref, 'refs/tags/v') && contains(github.ref_name, '-alpha.')",
        "needs: [release-matrix, attest-qualified-manifests, package-approved-radio-content]",
        "contents: read",
        "dotnet run --project native/tools/RepositoryChecks/RepositoryChecks.csproj",
        "--configuration Release --no-restore -- inventory-release .",
        "--configuration Release --no-restore -- unsigned-preview",
        "preview-channel",
        "preview-provenance",
        "preview-radio",
        "preview-matrix/release_matrix.json",
        "RELEASE_TAG: `${{ github.ref_name }}",
        "COMMIT_SHA: `${{ github.sha }}",
        '"${RELEASE_TAG}"',
        '"${COMMIT_SHA}"',
        "dist/native-alpha",
        "name: vibesnake-approved-radio-pack",
        "name: vibesnake-native-alpha"
    )) {
        if (-not $alphaAssembleJob.Contains($requiredAlphaAssembleFragment, [StringComparison]::Ordinal)) {
            throw "Native alpha assembly job is missing: $requiredAlphaAssembleFragment"
        }
    }
    if ($alphaAssembleJob.Contains("contents: write", [StringComparison]::Ordinal)) {
        throw "Native alpha assembly must not receive release write permission."
    }
    $alphaPublishJob = $ciWorkflow.Substring($alphaPublishJobStart)
    foreach ($requiredAlphaPublishFragment in @(
        "startsWith(github.ref, 'refs/tags/v') && contains(github.ref_name, '-alpha.')",
        "needs: assemble-native-alpha",
        "contents: write",
        "name: vibesnake-native-alpha",
        "gh release create",
        "--verify-tag",
        "--prerelease",
        "--latest=false"
    )) {
        if (-not $alphaPublishJob.Contains($requiredAlphaPublishFragment, [StringComparison]::Ordinal)) {
            throw "Native alpha publication job is missing: $requiredAlphaPublishFragment"
        }
    }

    $playerBuildWorkflow = Get-Content -LiteralPath (
        Join-Path $repositoryRoot ".github/workflows/player-build.yml") -Raw
    $sourceArchiveExcludedDirectories = @(".godot", "bin", "obj", "*.egg-info")
    foreach ($directory in $sourceArchiveExcludedDirectories) {
        if (-not $playerBuildWorkflow.Contains("--exclude '$directory'", [StringComparison]::Ordinal)) {
            throw "Source archive must exclude generated build/import metadata: $directory"
        }
    }
    if ($playerBuildWorkflow.Contains('tags: ["v*"]', [StringComparison]::Ordinal)) {
        throw "Source player workflow must not own versioned tag publication."
    }
    if ($playerBuildWorkflow.Contains(
        "Publish GitHub Release for tags",
        [StringComparison]::Ordinal)) {
        throw "Source player workflow must not publish versioned releases."
    }

    $caseCount = 24 + $prohibitedPaths.Count + $invalidPaths.Count + $sourceArchiveExcludedDirectories.Count
    Write-Output "PowerShell qualification regression checks passed: cases=$caseCount."
} finally {
    if (Test-Path -LiteralPath $temporaryRoot) {
        $temporaryPrefix = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath()).TrimEnd([System.IO.Path]::DirectorySeparatorChar) + [System.IO.Path]::DirectorySeparatorChar
        $resolvedTemporaryRoot = [System.IO.Path]::GetFullPath($temporaryRoot)
        if (-not $resolvedTemporaryRoot.StartsWith($temporaryPrefix, $comparison)) {
            throw "Refusing to clean an unexpected PowerShell gate fixture directory."
        }
        [System.IO.Directory]::Delete($resolvedTemporaryRoot, $true)
    }
}
