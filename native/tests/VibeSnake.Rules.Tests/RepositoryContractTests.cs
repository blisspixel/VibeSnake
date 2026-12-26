using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace VibeSnake.Rules.Tests;

[Collection(AgentHostIntegrationGroup.Name)]
public sealed partial class RepositoryContractTests
{
    private static readonly string RepositoryRoot = ResolveRepositoryRoot();

    private static readonly Regex FullCommitShaPattern = new(
        "^[0-9a-f]{40}$",
        RegexOptions.CultureInvariant);

    private static readonly Regex ReleaseTagPattern = new(
        @"^v\d+(?:\.\d+){1,2}$",
        RegexOptions.CultureInvariant);

    private static readonly Regex ActionReferencePattern = new(
        @"^\s*(?:-\s*)?uses:\s*([^\s@]+)@([^\s#]+)\s*(?:#\s*(\S+))?\s*$",
        RegexOptions.CultureInvariant);

    [Fact]
    public void Accessibility_guide_publishes_exact_supported_boundaries_and_links()
    {
        var guide = ReadText("docs/guides/ACCESSIBILITY.md");

        string[] requiredSupport =
        [
            "85 to 150 percent",
            "13.16:1 on the canvas, standard body text stays above 12:1, and high-contrast primary text is 21:1",
            "chroma at most 0.10",
            "focus-accent text at least 4.5:1 on the canvas",
            "no magenta shell or menu colour",
            "Keyboard-only use",
            "Controller-only use",
            "Remapping",
            "Single-action navigation",
            "Master, Music, SFX, and UI",
            "Mono output",
            "Visual alternatives",
            "Reduced motion",
            "Flash safety",
            "no full-screen flashes",
            "eight supported display classes",
            "P1 release blocker",
        ];
        foreach (var boundary in requiredSupport)
        {
            Assert.Contains(boundary, guide, StringComparison.Ordinal);
        }

        string[] requiredHumanBoundaries =
        [
            "Retained visible audit on Windows, macOS, and Linux.",
            "Maximum-text-scale platform captures.",
            "Physical keyboard-only and controller-only required-flow review.",
            "Candidate review by players who use relevant accessibility settings.",
            "Human focus, contrast, readability, audio, and photosensitivity review.",
        ];
        foreach (var boundary in requiredHumanBoundaries)
        {
            Assert.Contains(boundary, guide, StringComparison.Ordinal);
        }

        foreach (var relativePath in new[] { "README.md", "docs/README.md", "docs/guides/README.md" })
        {
            Assert.Contains("ACCESSIBILITY.md", ReadText(relativePath), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Documented_shell_launchers_and_shebang_scripts_are_tracked_executable()
    {
        var modes = ReadTrackedGitModes();
        foreach (var relativePath in new[] { "play.sh", "scripts/install_player.sh" })
        {
            Assert.True(modes.TryGetValue(relativePath, out var mode), $"{relativePath} is not tracked");
            Assert.Equal("100755", mode);
        }

        var missing = new List<string>();
        foreach (var (path, mode) in modes.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (!path.EndsWith(".sh", StringComparison.Ordinal))
            {
                continue;
            }

            var absolute = Path.Combine(RepositoryRoot, path);
            if (!File.Exists(absolute))
            {
                continue;
            }

            var firstLine = File.ReadLines(absolute, Encoding.UTF8).FirstOrDefault();
            if (firstLine is not null && firstLine.StartsWith("#!", StringComparison.Ordinal) && mode != "100755")
            {
                missing.Add($"{path} ({mode})");
            }
        }

        Assert.Empty(missing);
    }

    [Fact]
    public void Player_launchers_forward_arguments_cleanly()
    {
        var powershellLauncher = ReadText("play.ps1");
        var code = string.Join(
            '\n',
            powershellLauncher
                .Split('\n')
                .Where(line => !line.TrimStart().StartsWith('#')));

        Assert.DoesNotContain("[CmdletBinding()]", code, StringComparison.Ordinal);
        Assert.Contains("Set-StrictMode -Version Latest", code, StringComparison.Ordinal);
        Assert.Matches(@"\$forwardedArguments\s*=\s*@\(\)", powershellLauncher);
        Assert.Contains("if ($null -ne $args)", code, StringComparison.Ordinal);
        Assert.Contains("@forwardedArguments", code, StringComparison.Ordinal);
        Assert.Contains("--path $gamePath", code, StringComparison.Ordinal);
        Assert.Contains("assert_godot_import.ps1", code, StringComparison.Ordinal);

        var shellLauncher = ReadText("play.sh");
        Assert.StartsWith("#!", shellLauncher, StringComparison.Ordinal);
        Assert.Contains("\"$@\"", shellLauncher, StringComparison.Ordinal);

        var powershellInstaller = ReadText("scripts/install_player.ps1");
        Assert.DoesNotContain("requirements-runtime.lock", powershellInstaller, StringComparison.Ordinal);
        Assert.DoesNotContain("pip install", powershellInstaller, StringComparison.Ordinal);
        Assert.Contains("play.ps1", powershellInstaller, StringComparison.Ordinal);
    }

    [Fact]
    public void Shell_installer_starts_native_play_and_preserves_existing_work()
    {
        var bash = ResolveBashExecutable();
        if (bash is null)
        {
            return;
        }

        var tempRoot = Path.Combine(Path.GetTempPath(), "vibesnake-installer-" + Guid.NewGuid().ToString("N"));
        try
        {
            var upstream = Path.Combine(tempRoot, "fixture upstream");
            Directory.CreateDirectory(upstream);
            RunProcess("git", ["init", "--initial-branch=main"], upstream, expectSuccess: true);
            RunProcess("git", ["config", "user.name", "Nick Seal"], upstream, expectSuccess: true);
            RunProcess("git", ["config", "user.email", "32712898+blisspixel@users.noreply.github.com"], upstream, expectSuccess: true);
            var playPath = Path.Combine(upstream, "play.sh");
            File.WriteAllText(playPath, "#!/usr/bin/env bash\nprintf 'NATIVE_LAUNCH_OK\\n'\n", new UTF8Encoding(false));
            RunProcess("git", ["add", "--chmod=+x", "play.sh"], upstream, expectSuccess: true);
            RunProcess("git", ["-c", "commit.gpgsign=false", "commit", "-m", "fixture: native launch"], upstream, expectSuccess: true);

            var destination = Path.Combine(tempRoot, "installed source");
            var installer = Path.Combine(RepositoryRoot, "scripts", "install_player.sh").Replace('\\', '/');
            var env = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["VIBESNAKE_REPO"] = upstream.Replace('\\', '/'),
                ["VIBESNAKE_BRANCH"] = "main",
            };

            var first = RunProcess(bash, [installer, destination.Replace('\\', '/')], tempRoot, expectSuccess: false, env: env);
            Assert.Equal(0, first.ExitCode);
            Assert.Contains("NATIVE_LAUNCH_OK", first.StandardOutput, StringComparison.Ordinal);
            Assert.False(Directory.Exists(Path.Combine(destination, ".venv")));

            var repeated = RunProcess(bash, [installer, destination.Replace('\\', '/')], tempRoot, expectSuccess: false, env: env);
            Assert.Equal(0, repeated.ExitCode);
            Assert.Contains("NATIVE_LAUNCH_OK", repeated.StandardOutput, StringComparison.Ordinal);

            var localWork = Path.Combine(destination, "local-work.txt");
            File.WriteAllText(localWork, "preserve me", new UTF8Encoding(false));
            var refusedDirty = RunProcess(bash, [installer, destination.Replace('\\', '/')], tempRoot, expectSuccess: false, env: env);
            Assert.NotEqual(0, refusedDirty.ExitCode);
            Assert.DoesNotContain("NATIVE_LAUNCH_OK", refusedDirty.StandardOutput, StringComparison.Ordinal);
            Assert.Equal("preserve me", File.ReadAllText(localWork));

            File.Delete(localWork);
            RunProcess("git", ["switch", "-c", "local-work"], destination, expectSuccess: true);
            var refusedBranch = RunProcess(bash, [installer, destination.Replace('\\', '/')], tempRoot, expectSuccess: false, env: env);
            Assert.NotEqual(0, refusedBranch.ExitCode);
            Assert.DoesNotContain("NATIVE_LAUNCH_OK", refusedBranch.StandardOutput, StringComparison.Ordinal);
            var branch = RunProcess("git", ["branch", "--show-current"], destination, expectSuccess: true).StandardOutput.Trim();
            Assert.Equal("local-work", branch);
        }
        finally
        {
            DeleteDirectoryForce(tempRoot);
        }
    }

    [Theory]
    [InlineData("fresh")]
    [InlineData("delayed")]
    [InlineData("draft")]
    [InlineData("published")]
    [InlineData("conflict")]
    [InlineData("missing")]
    [InlineData("extra")]
    [InlineData("corrupt")]
    [InlineData("api")]
    [InlineData("upload")]
    [InlineData("mutable")]
    public void Source_release_publisher_requires_exact_bytes_and_never_rewrites_published_assets(string mode)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var tempRoot = Path.Combine(Path.GetTempPath(), "vibesnake-publisher-" + Guid.NewGuid().ToString("N"));
        try
        {
            var binaries = Path.Combine(tempRoot, "bin");
            var assets = Path.Combine(tempRoot, "assets");
            var remote = Path.Combine(tempRoot, "remote");
            Directory.CreateDirectory(binaries);
            Directory.CreateDirectory(assets);
            Directory.CreateDirectory(remote);

            var fakeGhPath = Path.Combine(binaries, "gh");
            File.WriteAllText(fakeGhPath, FakeGhScript, new UTF8Encoding(false));
            RunProcess("chmod", ["700", fakeGhPath], tempRoot, expectSuccess: true);

            var payloadBytes = "qualified bytes"u8.ToArray();
            File.WriteAllBytes(Path.Combine(assets, "player.zip"), payloadBytes);
            var digest = Convert.ToHexString(SHA256.HashData(payloadBytes)).ToLowerInvariant();
            File.WriteAllText(Path.Combine(assets, "SHA256SUMS.txt"), $"{digest}  player.zip\n", new UTF8Encoding(false));
            var notesPath = Path.Combine(tempRoot, "notes");
            File.WriteAllText(notesPath, "qualified source", new UTF8Encoding(false));

            var sha = new string('a', 40);
            var hasRelease = mode is "draft" or "published";
            if (mode == "published")
            {
                foreach (var asset in Directory.EnumerateFiles(assets))
                {
                    File.Copy(asset, Path.Combine(remote, Path.GetFileName(asset)));
                }
            }

            File.WriteAllText(
                Path.Combine(tempRoot, "state.sha"),
                mode == "conflict" ? new string('b', 40) : hasRelease ? sha : string.Empty,
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(tempRoot, "state.exists"),
                hasRelease ? "true" : "false",
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(tempRoot, "state.draft"),
                mode == "draft" ? "true" : "false",
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(tempRoot, "state.immutable"),
                mode == "published" ? "true" : "false",
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(tempRoot, "state.observed"),
                "false",
                new UTF8Encoding(false));

            var currentPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            var env = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["PATH"] = $"{binaries}{Path.PathSeparator}{currentPath}",
                ["FAKE_RELEASE_ROOT"] = tempRoot,
                ["FAKE_RELEASE_MODE"] = mode,
                ["GITHUB_REPOSITORY"] = "fixture/repo",
                ["GITHUB_RUN_ID"] = "123",
                ["GITHUB_RUN_ATTEMPT"] = "1",
                ["QUALIFIED_SHA"] = sha,
            };

            var publisherScript = Path.Combine(RepositoryRoot, "scripts", "publish_source_release.sh");
            var result = RunProcess("bash", [publisherScript, assets, notesPath], tempRoot, expectSuccess: false, env: env);

            var expectedSuccess = mode is "fresh" or "delayed" or "draft" or "published";
            Assert.Equal(expectedSuccess, result.ExitCode == 0);

            var finalExists = File.ReadAllText(Path.Combine(tempRoot, "state.exists")).Trim() == "true";
            var finalDraft = File.ReadAllText(Path.Combine(tempRoot, "state.draft")).Trim() == "true";
            var finalImmutable = File.ReadAllText(Path.Combine(tempRoot, "state.immutable")).Trim() == "true";
            if (expectedSuccess)
            {
                Assert.True(finalExists && finalImmutable && !finalDraft);
            }
            else if (mode == "mutable")
            {
                Assert.False(finalImmutable);
                Assert.False(finalDraft);
                Assert.DoesNotContain("Published verified immutable snapshot", result.StandardOutput, StringComparison.Ordinal);
            }
            else if (finalExists)
            {
                Assert.True(finalDraft);
            }

            var callLines = File.ReadAllLines(Path.Combine(tempRoot, "calls"));
            Assert.DoesNotContain(callLines, line => line.Contains("DELETE", StringComparison.Ordinal) || line.Contains("force=true", StringComparison.Ordinal));
            Assert.DoesNotContain(callLines, line => line.Contains("immutable-releases", StringComparison.Ordinal));
            if (mode == "published")
            {
                Assert.DoesNotContain(callLines, line => line.StartsWith("release upload ", StringComparison.Ordinal) || line.StartsWith("release edit ", StringComparison.Ordinal));
            }
        }
        finally
        {
            DeleteDirectoryForce(tempRoot);
        }
    }

    [Fact]
    public void Dotnet_quality_contract_and_toolchain_pins_are_explicit_and_python_free()
    {
        var propsDoc = XDocument.Load(Path.Combine(RepositoryRoot, "Directory.Build.props"));
        var properties = propsDoc
            .Descendants("PropertyGroup")
            .Elements()
            .ToDictionary(element => element.Name.LocalName, element => element.Value.Trim(), StringComparer.Ordinal);

        Assert.Equal("14.0", properties["LangVersion"]);
        Assert.Equal("enable", properties["Nullable"]);
        Assert.Equal("10.0-recommended", properties["AnalysisLevel"]);
        Assert.Equal("true", properties["EnforceCodeStyleInBuild"]);
        Assert.Equal("true", properties["TreatWarningsAsErrors"]);
        Assert.Equal("true", properties["Deterministic"]);
        Assert.Equal("true", properties["RestorePackagesWithLockFile"]);
        Assert.Equal("true", properties["NuGetAudit"]);
        Assert.Equal("all", properties["NuGetAuditMode"]);
        Assert.Equal("low", properties["NuGetAuditLevel"]);

        using var globalDoc = JsonDocument.Parse(ReadText("global.json"));
        using var toolchainDoc = JsonDocument.Parse(ReadText("native/toolchain.json"));
        var sdkVersion = globalDoc.RootElement.GetProperty("sdk").GetProperty("version").GetString();
        Assert.Equal("10.0.405", sdkVersion);
        Assert.Equal("disable", globalDoc.RootElement.GetProperty("sdk").GetProperty("rollForward").GetString());
        Assert.False(globalDoc.RootElement.GetProperty("sdk").GetProperty("allowPrerelease").GetBoolean());
        Assert.Equal(sdkVersion, toolchainDoc.RootElement.GetProperty("dotnetSdk").GetProperty("version").GetString());

        var editorConfig = ReadText(".editorconfig");
        foreach (var required in new[]
        {
            "root = true",
            "charset = utf-8",
            "end_of_line = lf",
            "insert_final_newline = true",
            "trim_trailing_whitespace = true",
            "csharp_prefer_braces = true:warning",
            "dotnet_diagnostic.IDE0055.severity = warning",
        })
        {
            Assert.Contains(required, editorConfig, StringComparison.Ordinal);
        }

        foreach (var scriptName in new[] { "write_dependency_inventory.ps1", "inspect_native_artifact.ps1" })
        {
            var script = ReadText($"scripts/{scriptName}");
            Assert.Contains("dotnet --version", script, StringComparison.Ordinal);
            Assert.Contains("does not match pinned SDK", script, StringComparison.Ordinal);
        }

        var inventoryScript = ReadText("scripts/write_dependency_inventory.ps1");
        var committedLockPaths = Directory
            .EnumerateFiles(RepositoryRoot, "packages.lock.json", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(RepositoryRoot, path).Replace('\\', '/'))
            .Where(path => !path.StartsWith(".tools/", StringComparison.Ordinal)
                && !path.StartsWith("TestResults/", StringComparison.Ordinal))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(11, committedLockPaths.Length);
        foreach (var lockPath in committedLockPaths)
        {
            Assert.Contains($"\"{lockPath}\"", inventoryScript, StringComparison.Ordinal);
        }

        var nativeTestScript = ReadText("scripts/test_native.ps1");
        Assert.Contains("@($dependencyInventory.sources).Count -ne 11", nativeTestScript, StringComparison.Ordinal);

        var hostProject = XDocument.Load(Path.Combine(
            RepositoryRoot, "native", "tools", "VibeSnake.AgentHost", "VibeSnake.AgentHost.csproj"));
        var packages = hostProject
            .Descendants("PackageReference")
            .ToDictionary(
                element => element.Attribute("Include")!.Value,
                element => element.Attribute("Version")!.Value,
                StringComparer.Ordinal);
        Assert.Equal("10.0.16", packages["Microsoft.Extensions.Hosting"]);
        Assert.Equal("10.0.16", packages["Microsoft.Extensions.Caching.Abstractions"]);

        // Retired Python runtime and packaging files must remain absent.
        Assert.False(Directory.Exists(Path.Combine(RepositoryRoot, "src", "vibesnake")));
        Assert.False(File.Exists(Path.Combine(RepositoryRoot, "pyproject.toml")));
        Assert.False(File.Exists(Path.Combine(RepositoryRoot, "requirements-ci.lock")));
        Assert.False(File.Exists(Path.Combine(RepositoryRoot, "requirements-runtime.lock")));
    }

    [Fact]
    public void Workflows_pin_actions_enforce_least_privilege_and_run_pure_dotnet_gates()
    {
        var workflowDirectory = Path.Combine(RepositoryRoot, ".github", "workflows");
        var workflowFiles = Directory
            .EnumerateFiles(workflowDirectory, "*.yml", SearchOption.TopDirectoryOnly)
            .Concat(Directory.EnumerateFiles(workflowDirectory, "*.yaml", SearchOption.TopDirectoryOnly))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        Assert.NotEmpty(workflowFiles);

        var actionReferences = new List<(string File, int Line, string Action, string Ref, string? Tag)>();
        foreach (var workflowPath in workflowFiles)
        {
            var fileName = Path.GetFileName(workflowPath);
            var text = File.ReadAllText(workflowPath, Encoding.UTF8);
            var lines = text.Split('\n');

            Assert.Contains("\npermissions:\n  contents: read", "\n" + text.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
            Assert.DoesNotContain("pull_request_target", text, StringComparison.Ordinal);
            Assert.DoesNotContain("actions/setup-python", text, StringComparison.Ordinal);
            Assert.DoesNotContain("pip install", text, StringComparison.Ordinal);
            Assert.DoesNotContain("python -m ", text, StringComparison.Ordinal);

            for (var index = 0; index < lines.Length; index++)
            {
                var line = lines[index].TrimEnd('\r');
                if (!Regex.IsMatch(line, @"^\s*(?:-\s*)?uses:"))
                {
                    continue;
                }

                var match = ActionReferencePattern.Match(line);
                Assert.True(match.Success, $"Malformed action reference in {fileName}:{index + 1}: {line.Trim()}");
                var action = match.Groups[1].Value;
                if (!action.StartsWith("./", StringComparison.Ordinal)
                    && !action.StartsWith("docker://", StringComparison.Ordinal))
                {
                    var reference = match.Groups[2].Value;
                    var tag = match.Groups[3].Success ? match.Groups[3].Value : null;
                    Assert.True(
                        FullCommitShaPattern.IsMatch(reference),
                        $"Action must pin full 40-char SHA in {fileName}:{index + 1}: {action}@{reference}");
                    Assert.True(
                        tag is not null && ReleaseTagPattern.IsMatch(tag),
                        $"Action must carry version tag comment in {fileName}:{index + 1}: {action}@{reference}");
                    Assert.True(
                        action.StartsWith("actions/", StringComparison.Ordinal),
                        $"Only approved actions/* are allowed in {fileName}:{index + 1}: {action}");
                    actionReferences.Add((fileName, index + 1, action, reference, tag));
                }
            }
        }

        Assert.NotEmpty(actionReferences);

        var dependabot = ReadText(".github/dependabot.yml").Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Contains("package-ecosystem: nuget\n    directory: \"/native\"", dependabot, StringComparison.Ordinal);
        Assert.Contains("package-ecosystem: nuget\n    directory: \"/game\"", dependabot, StringComparison.Ordinal);
        Assert.Contains("package-ecosystem: github-actions\n    directory: \"/\"", dependabot, StringComparison.Ordinal);
        Assert.DoesNotContain("package-ecosystem: pip", dependabot, StringComparison.Ordinal);

        var ci = ReadText(".github/workflows/ci.yml");
        Assert.Contains("dotnet restore native/VibeSnake.slnx --locked-mode", ci, StringComparison.Ordinal);
        Assert.Contains("dotnet build native/VibeSnake.slnx --configuration Release --no-restore", ci, StringComparison.Ordinal);
        Assert.Contains("dotnet format native/VibeSnake.slnx --verify-no-changes --no-restore", ci, StringComparison.Ordinal);
        Assert.Contains("./scripts/test_native_coverage.ps1", ci, StringComparison.Ordinal);
        Assert.Contains("./scripts/package_agent_plugin.ps1 -OutputRoot TestResults/agent-plugin -Force", ci, StringComparison.Ordinal);
        Assert.Contains("./scripts/package_agent_host.ps1 -OutputRoot TestResults/agent-host -Force", ci, StringComparison.Ordinal);
        Assert.Contains("--configuration Release --no-restore -- interop .", ci, StringComparison.Ordinal);
        Assert.Contains("--configuration Release --no-restore -- knowledge .", ci, StringComparison.Ordinal);
        Assert.Contains("--configuration Release --no-restore -- achievement-candidates .", ci, StringComparison.Ordinal);
        Assert.Contains("--configuration Release --no-restore -- last-stand .", ci, StringComparison.Ordinal);
        Assert.Contains("--configuration Release --no-restore -- phase-shift .", ci, StringComparison.Ordinal);
        Assert.Contains("--configuration Release --no-restore -- shield .", ci, StringComparison.Ordinal);
        Assert.Contains("--configuration Release --no-restore -- remaining-powers .", ci, StringComparison.Ordinal);
        Assert.Contains("--configuration Release --no-restore -- core-rules .", ci, StringComparison.Ordinal);
        Assert.Contains("--configuration Release --no-restore -- movement .", ci, StringComparison.Ordinal);
        Assert.Contains("name: CI complete", ci, StringComparison.Ordinal);
        Assert.Contains("needs: [quality, native-rules, godot-smoke, release-matrix, linux-source]", ci, StringComparison.Ordinal);
        Assert.Contains("needs.linux-source.result", ci, StringComparison.Ordinal);
        Assert.Contains("ubuntu-24.04-arm", ci, StringComparison.Ordinal);
        Assert.Contains("xvfb-run -a ./play.sh -- --smoke-test", ci, StringComparison.Ordinal);
        Assert.Contains("[[ \"${result}\" == \"success\" ]]", ci, StringComparison.Ordinal);

        var drift = ReadText(".github/workflows/agent-interop-drift.yml");
        Assert.Contains("--configuration Release --no-restore -- interop .", drift, StringComparison.Ordinal);
        Assert.Contains("--configuration Release --no-restore -- interop-upstream .", drift, StringComparison.Ordinal);

        var playerBuild = ReadText(".github/workflows/player-build.yml");
        Assert.Contains("github.event.workflow_run.conclusion == 'success'", playerBuild, StringComparison.Ordinal);
        Assert.Contains("github.event.workflow_run.event == 'push'", playerBuild, StringComparison.Ordinal);
        Assert.Contains("github.event.workflow_run.head_repository.full_name == github.repository", playerBuild, StringComparison.Ordinal);
        Assert.Contains("ref: ${{ github.event.workflow_run.head_sha }}", playerBuild, StringComparison.Ordinal);
        Assert.Contains("persist-credentials: false", playerBuild, StringComparison.Ordinal);
        Assert.Contains("**Native source player**", playerBuild, StringComparison.Ordinal);
        Assert.Contains("bash scripts/publish_source_release.sh dist \"${NOTES}\"", playerBuild, StringComparison.Ordinal);
        Assert.DoesNotContain("dist/*.whl", playerBuild, StringComparison.Ordinal);
        Assert.DoesNotContain("dist/*.tar.gz", playerBuild, StringComparison.Ordinal);

        var publisher = ReadText("scripts/publish_source_release.sh");
        Assert.Contains("tag=\"player-${GITHUB_RUN_ID}-${GITHUB_RUN_ATTEMPT}\"", publisher, StringComparison.Ordinal);
        Assert.Contains("-f target_commitish=\"$QUALIFIED_SHA\"", publisher, StringComparison.Ordinal);
        Assert.Contains(".immutable == true", publisher, StringComparison.Ordinal);
        Assert.Contains("sha256sum --check SHA256SUMS.txt", publisher, StringComparison.Ordinal);
        Assert.DoesNotContain("force=true", publisher, StringComparison.Ordinal);
        Assert.DoesNotContain("--method DELETE", publisher, StringComparison.Ordinal);

        var preCommit = ReadText(".pre-commit-config.yaml");
        Assert.DoesNotContain("python -m ruff", preCommit, StringComparison.Ordinal);
        Assert.Contains("RepositoryChecks.csproj -- source .", preCommit, StringComparison.Ordinal);
        Assert.Contains("RepositoryChecks.csproj -- docs .", preCommit, StringComparison.Ordinal);
        Assert.Contains("RepositoryChecks.csproj -- interop .", preCommit, StringComparison.Ordinal);

        // Fixture checks remain independent of VibeSnake.Rules.
        var repoChecksProject = ReadText("native/tools/RepositoryChecks/RepositoryChecks.csproj");
        Assert.DoesNotContain(@"src\VibeSnake.Rules", repoChecksProject, StringComparison.Ordinal);
        Assert.DoesNotContain("src/VibeSnake.Rules", repoChecksProject, StringComparison.Ordinal);
        foreach (var checker in new[]
        {
            "AchievementCandidateFixtureCheck.cs",
            "LastStandFixtureCheck.cs",
            "PhaseShiftFixtureCheck.cs",
            "ShieldFixtureCheck.cs",
            "RemainingPowersFixtureCheck.cs",
            "CoreRulesFixtureCheck.cs",
        })
        {
            var source = ReadText($"native/tools/RepositoryChecks/{checker}");
            Assert.DoesNotContain("SnakeRun", source, StringComparison.Ordinal);
            Assert.DoesNotContain("VibeSnake.Rules", source, StringComparison.Ordinal);
        }
    }

    private static string ResolveRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "VERSION"))
                && Directory.Exists(Path.Combine(current.FullName, "native")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root.");
    }

    private static string ReadText(string relativePath) =>
        File.ReadAllText(Path.Combine(RepositoryRoot, relativePath), Encoding.UTF8);

    private static Dictionary<string, string> ReadTrackedGitModes()
    {
        var result = RunProcess("git", ["ls-files", "-s"], RepositoryRoot, expectSuccess: true);
        var modes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = line.TrimEnd('\r');
            var tab = trimmed.IndexOf('\t');
            if (tab <= 0)
            {
                continue;
            }

            var metadata = trimmed[..tab];
            var path = trimmed[(tab + 1)..];
            var space = metadata.IndexOf(' ');
            if (space > 0)
            {
                modes[path] = metadata[..space];
            }
        }

        return modes;
    }

    private static string? ResolveBashExecutable()
    {
        if (!OperatingSystem.IsWindows())
        {
            return File.Exists("/bin/bash") ? "/bin/bash" : "bash";
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var gitBash = Path.Combine(programFiles, "Git", "bin", "bash.exe");
        return File.Exists(gitBash) ? gitBash : null;
    }

    private static (int ExitCode, string StandardOutput, string StandardError) RunProcess(
        string fileName,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        bool expectSuccess,
        IReadOnlyDictionary<string, string>? env = null)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        if (env is not null)
        {
            foreach (var (key, value) in env)
            {
                startInfo.Environment[key] = value;
            }
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Failed to start {fileName}.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(20_000))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }

            throw new TimeoutException($"Process timed out: {fileName} {string.Join(' ', arguments)}");
        }

        var stdout = stdoutTask.GetAwaiter().GetResult();
        var stderr = stderrTask.GetAwaiter().GetResult();
        if (expectSuccess && process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"Command failed ({process.ExitCode}): {fileName} {string.Join(' ', arguments)}\n{stdout}\n{stderr}");
        }

        return (process.ExitCode, stdout, stderr);
    }

    private static void DeleteDirectoryForce(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            try
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }
            catch (IOException)
            {
            }
        }

        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private const string FakeGhScript = """
        #!/usr/bin/env bash
        set -euo pipefail
        root="${FAKE_RELEASE_ROOT}"
        mode="${FAKE_RELEASE_MODE:-}"
        printf '%s\n' "$*" >> "${root}/calls"
        sha="$(cat "${root}/state.sha")"
        exists="$(cat "${root}/state.exists")"
        draft="$(cat "${root}/state.draft")"
        immutable="$(cat "${root}/state.immutable")"
        observed="$(cat "${root}/state.observed")"

        if [[ "${mode}" == "api" && "${1:-}" == "api" ]]; then
            exit 1
        fi

        if [[ "${1:-}" == "api" ]]; then
            route=""
            has_post=0
            has_jq=0
            tag="player-123-1"
            for arg in "$@"; do
                case "${arg}" in
                    repos/*) route="${arg}" ;;
                    POST) has_post=1 ;;
                    --jq) has_jq=1 ;;
                    tag_name=*) tag="${arg#tag_name=}" ;;
                esac
            done
            if [[ "${route}" == *git/refs ]]; then
                if [[ -n "${sha}" ]]; then
                    exit 1
                fi
                printf '%s' "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa" > "${root}/state.sha"
                exit 0
            elif [[ "${route}" == */git/ref/* ]]; then
                printf 'commit\t%s\n' "${sha}"
                exit 0
            elif [[ "${route}" == */releases && "${has_post}" -eq 1 ]]; then
                if [[ "${exists}" == "true" ]]; then
                    exit 1
                fi
                printf 'true' > "${root}/state.exists"
                printf 'true' > "${root}/state.draft"
                printf 'false' > "${root}/state.immutable"
                printf '{"id":7,"tag_name":"%s","draft":true,"prerelease":true,"immutable":false}\n' "${tag}"
                exit 0
            elif [[ "${route}" == *releases\?* ]]; then
                if [[ "${exists}" == "true" && "${mode}" != "delayed" ]]; then
                    printf '{"id":7,"tag_name":"player-123-1","draft":%s,"prerelease":true,"immutable":%s}\n' "${draft}" "${immutable}"
                fi
                exit 0
            elif [[ "${route}" == */releases/7 ]]; then
                if [[ "${has_jq}" -eq 1 ]]; then
                    if [[ "${draft}" == "false" && "${immutable}" == "true" ]]; then
                        printf 'true\n'
                    else
                        printf 'false\n'
                    fi
                else
                    printf '{"id":7,"tag_name":"player-123-1","draft":%s,"prerelease":true,"immutable":%s}\n' "${draft}" "${immutable}"
                fi
                exit 0
            fi
            exit 3
        elif [[ "${1:-}" == "release" && "${2:-}" == "view" ]]; then
            if [[ "${mode}" == "delayed" && "${observed}" != "true" ]]; then
                printf 'true' > "${root}/state.observed"
                exit 1
            fi
            printf '7\n'
            exit 0
        elif [[ "${1:-}" == "release" && "${2:-}" == "upload" ]]; then
            if [[ "${draft}" != "true" || "${mode}" == "upload" ]]; then
                exit 1
            fi
            shift 3
            for src in "$@"; do
                if [[ "${src}" == "--clobber" ]]; then
                    break
                fi
                cp "${src}" "${root}/remote/$(basename "${src}")"
            done
            exit 0
        elif [[ "${1:-}" == "release" && "${2:-}" == "download" ]]; then
            dest=""
            prev=""
            for arg in "$@"; do
                if [[ "${prev}" == "--dir" ]]; then
                    dest="${arg}"
                    break
                fi
                prev="${arg}"
            done
            for src in "${root}/remote/"*; do
                name="$(basename "${src}")"
                if [[ "${mode}" != "missing" || "${name}" != "player.zip" ]]; then
                    cp "${src}" "${dest}/${name}"
                fi
            done
            if [[ "${mode}" == "extra" ]]; then
                printf 'extra' > "${dest}/unexpected"
            fi
            if [[ "${mode}" == "corrupt" ]]; then
                printf 'changed' > "${dest}/player.zip"
            fi
            exit 0
        elif [[ "${1:-}" == "release" && "${2:-}" == "edit" ]]; then
            printf 'false' > "${root}/state.draft"
            if [[ "${mode}" == "mutable" ]]; then
                printf 'false' > "${root}/state.immutable"
            else
                printf 'true' > "${root}/state.immutable"
            fi
            exit 0
        fi
        exit 3
        """;
}
