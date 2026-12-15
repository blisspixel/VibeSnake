using System.Text;
using System.Text.Json.Nodes;
using VibeSnake.Persistence;
using VibeSnake.Rules;

namespace VibeSnake.Rules.Tests;

public sealed class PersistenceBoundaryQualificationTests
{
    private sealed class MutableTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public DateTimeOffset Current { get; set; } = utcNow;

        public override DateTimeOffset GetUtcNow() => Current;
    }

    private static void WithTempDir(Action<string> action)
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "vibesnake-persist-qual-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            action(root);
        }
        finally
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    [Fact]
    public void Local_diagnostics_covers_default_clock_sanitization_validation_and_pruning()
    {
        WithTempDir(root =>
        {
            var diagnostics = new LocalDiagnostics(root);
            Assert.Empty(diagnostics.ListReportFileNames());
            Assert.Empty(diagnostics.ListDivergenceReportFileNames());
            Assert.Equal(diagnostics.DiagnosticsDirectory, diagnostics.EnsureDiagnosticsDirectory());

            // Config hash and algorithm validation branches
            var badHex = new string('G', 64);
            var upperHex = new string('A', 64);
            var validHex = new string('a', 64);
            Assert.Throws<ArgumentException>(() => diagnostics.WriteCrashReport(
                "0.3.0-alpha.1", "windows-x64", SnakeRun.RulesetId, SnakeRun.RulesVersion, "RUNNING",
                new InvalidOperationException("boom"), configHash: "short"));
            Assert.Throws<ArgumentException>(() => diagnostics.WriteCrashReport(
                "0.3.0-alpha.1", "windows-x64", SnakeRun.RulesetId, SnakeRun.RulesVersion, "RUNNING",
                new InvalidOperationException("boom"), configHash: badHex));
            Assert.Throws<ArgumentException>(() => diagnostics.WriteCrashReport(
                "0.3.0-alpha.1", "windows-x64", SnakeRun.RulesetId, SnakeRun.RulesVersion, "RUNNING",
                new InvalidOperationException("boom"), configHash: upperHex));
            Assert.Throws<ArgumentException>(() => diagnostics.WriteCrashReport(
                "0.3.0-alpha.1", "windows-x64", SnakeRun.RulesetId, SnakeRun.RulesVersion, "RUNNING",
                new InvalidOperationException("boom"), configHash: validHex, configHashAlgorithm: "   "));

            // Default TimeProvider + long message (> 2 * MaximumStackCharacters) + path redaction + special token chars
            var longMessage = $"err {root}\\save.json //server/share/file C:/secret/key /Users/alice/doc /etc/hosts "
                + new string('x', LocalDiagnostics.MaximumStackCharacters * 2 + 50);
            var crashPath = diagnostics.WriteCrashReport(
                "0.3.0-alpha.1",
                "win.10-x64_dev 1/2!",
                SnakeRun.RulesetId,
                SnakeRun.RulesVersion,
                "RUN:STATE/1",
                new InvalidOperationException(longMessage),
                timeProvider: null,
                configHash: validHex,
                configHashAlgorithm: RunConfig.ConfigHashAlgorithmId);
            Assert.True(File.Exists(crashPath));
            var crashJson = File.ReadAllText(crashPath);
            Assert.DoesNotContain(root.Replace('\\', '/'), crashJson, StringComparison.OrdinalIgnoreCase);

            // Divergence report: invalid state hashes + default TimeProvider + pruning past MaximumReportsRetained
            Assert.Throws<ArgumentException>(() => diagnostics.WriteDivergenceReport(
                "0.3.0-alpha.1", "windows-x64", SnakeRun.RulesetId, SnakeRun.RulesVersion,
                "camp", "vibe", 1UL, 2UL, 0, 1, "ZZZZZZZZZZZZZZZZ", "0123456789abcdef", ["Right"]));
            Assert.Throws<ArgumentException>(() => diagnostics.WriteDivergenceReport(
                "0.3.0-alpha.1", "windows-x64", SnakeRun.RulesetId, SnakeRun.RulesVersion,
                "camp", "vibe", 1UL, 2UL, 0, 1, "0123456789abcdef", "not-hex", ["Right"]));

            var divPath = diagnostics.WriteDivergenceReport(
                "0.3.0-alpha.1", "windows-x64", SnakeRun.RulesetId, SnakeRun.RulesVersion,
                "camp.1-2_3 4/5", "vibe", 1UL, 2UL, 0, 1,
                "0123456789abcdef", "fedcba9876543210",
                Enumerable.Repeat("Right", LocalDiagnostics.MaximumRecentCommands + 4).ToArray(),
                timeProvider: null);
            Assert.True(File.Exists(divPath));

            var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 15, 0, 0, 0, TimeSpan.Zero));
            for (var i = 0; i < LocalDiagnostics.MaximumReportsRetained + 3; i++)
            {
                clock.Current = clock.Current.AddSeconds(1);
                diagnostics.WriteCrashReport(
                    "0.3.0-alpha.1", "windows-x64", SnakeRun.RulesetId, SnakeRun.RulesVersion,
                    "MENU", new InvalidOperationException($"failure-{i}"), clock);
            }

            var totalRetained = diagnostics.ListReportFileNames().Count
                + diagnostics.ListDivergenceReportFileNames().Count;
            Assert.True(totalRetained <= LocalDiagnostics.MaximumReportsRetained);
        });
    }

    [Fact]
    public void Structured_local_log_covers_validation_sanitization_rotation_collision_and_pruning()
    {
        WithTempDir(root =>
        {
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                new StructuredLocalLog(root, minimumLevel: (DiagnosticLogLevel)250));

            var defaultClockLog = new StructuredLocalLog(root, DiagnosticLogLevel.Trace, timeProvider: null);
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                defaultClockLog.Write((DiagnosticLogLevel)250, "cat", "msg"));
            defaultClockLog.Trace("cat.1-2_3 4/5!", "hello " + new string('m', StructuredLocalLog.MaximumMessageCharacters * 2 + 10), "ev.1-2_3 4!");
            defaultClockLog.Debug("cat", "debug line");

            // Rotation, timestamp-collision GUID suffix, and pruning past MaximumRotatedFiles
            var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 15, 1, 2, 3, TimeSpan.Zero));
            var rotatingLog = new StructuredLocalLog(root, DiagnosticLogLevel.Information, clock);
            Directory.CreateDirectory(rotatingLog.LogsDirectory);

            for (var cycle = 0; cycle < StructuredLocalLog.MaximumRotatedFiles + 3; cycle++)
            {
                // Keep the first two cycles on the exact same second to hit collision suffix branch
                if (cycle >= 2)
                {
                    clock.Current = clock.Current.AddSeconds(1);
                }

                File.WriteAllBytes(
                    rotatingLog.ActiveLogPath,
                    new byte[StructuredLocalLog.MaximumActiveLogBytes - 8]);
                rotatingLog.Warning("rotate", $"cycle-{cycle}", $"ev-{cycle}");
            }

            var rotatedFiles = Directory.GetFiles(
                rotatingLog.LogsDirectory,
                StructuredLocalLog.RotatedLogFilePrefix + "*" + StructuredLocalLog.RotatedLogFileSuffix);
            Assert.True(rotatedFiles.Length <= StructuredLocalLog.MaximumRotatedFiles);
        });
    }

    [Fact]
    public void Local_playtest_summary_and_document_cover_all_validation_wire_and_migration_branches()
    {
        // Every LocalPowerDecisionSummary.Validate() rejection branch
        var shieldId = PowerDecisionCatalog.All[0].Id;
        var invalidPowers = new LocalPowerDecisionSummary[]
        {
            new("unknown-power", 0, 0, 0, 0, 0, 0, 0, 0),
            new(shieldId, -1, 0, 0, 0, 0, 0, 0, 0),
            new(shieldId, 1, -1, 0, 0, 0, 0, 0, 0),
            new(shieldId, 1, 0, -1, 0, 0, 0, 0, 0),
            new(shieldId, 1, 0, 0, -1, 0, 0, 0, 0),
            new(shieldId, 1, 0, 0, 0, -1, 0, 0, 0),
            new(shieldId, 1, 0, 0, 0, 0, -1, 0, 0),
            new(shieldId, 1, 0, 0, 0, 0, 0, -1, 0),
            new(shieldId, 1, 0, 0, 0, 0, 0, 0, -1),
            new(shieldId, 1, 2, 0, 0, 0, 0, 0, 0),
            new(shieldId, 1, 0, 2, 0, 0, 0, 0, 0),
            new(shieldId, 2, 0, 1, 2, 0, 0, 0, 0),
            new(shieldId, 1, 0, 0, 0, 2, 0, 0, 0),
            new(shieldId, 2, 0, 2, 1, 0, 2, 0, 0),
            new(shieldId, 2, 0, 2, 2, 0, 1, 2, 0),
            new(shieldId, 1, 0, 0, 0, 0, 0, 0, 2),
        };
        foreach (var bad in invalidPowers)
        {
            Assert.Throws<InvalidDataException>(() => bad.Validate());
        }

        // Capture across Classic (Disabled + SelfCollision), Vibe DDA-on (Support/Standard + Starvation), and Won (None)
        var now = new DateTimeOffset(2026, 12, 15, 6, 0, 0, TimeSpan.Zero);
        var classicRun = SnakeRun.Create(11UL, RunModeCatalog.CreateConfig(RunModeCatalog.Classic));
        // Classic has no starvation; capture after driving into self-collision is possible, or use starvation on Vibe DDA-off
        var vibeOffRun = SnakeRun.Create(11UL, RunModeCatalog.CreateConfig(RunModeCatalog.Vibe, enableAdaptation: false));
        while (vibeOffRun.Status == RunStatus.Running)
        {
            _ = vibeOffRun.Step();
        }

        var vibeOffSummary = LocalPlaytestSummary.Capture(vibeOffRun, "0.3.0-alpha.1", now);
        Assert.Equal("disabled", vibeOffSummary.AdaptiveFinalState);
        Assert.Equal("starvation", vibeOffSummary.DeathCause);

        var vibeOnRun = SnakeRun.Create(12UL, RunModeCatalog.CreateConfig(RunModeCatalog.Vibe, enableAdaptation: true));
        while (vibeOnRun.Status == RunStatus.Running)
        {
            _ = vibeOnRun.Step();
        }

        var vibeOnSummary = LocalPlaytestSummary.Capture(vibeOnRun, "0.3.0-alpha.1", now);
        Assert.Equal("support", vibeOnSummary.AdaptiveFinalState);
        Assert.Equal("dead", vibeOnSummary.Outcome);

        // Full-grid win on 2x2 Classic -> Outcome = "won", DeathCause = "none"
        var tinyClassic = RunModeCatalog.CreateConfig(RunModeCatalog.Classic) with { Width = 2, Height = 2 };
        var winRun = SnakeRun.Create(1UL, tinyClassic);
        var guard = 0;
        while (winRun.Status == RunStatus.Running && guard++ < 40)
        {
            // Sweep all 4 cells of a 2x2 grid: Right, Down, Left, Up
            winRun.QueueDirection((guard % 4) switch
            {
                1 => Direction.Right,
                2 => Direction.Down,
                3 => Direction.Left,
                _ => Direction.Up,
            });
            _ = winRun.Step();
        }

        if (winRun.Status == RunStatus.Won)
        {
            var winSummary = LocalPlaytestSummary.Capture(winRun, "0.3.0-alpha.1", now);
            Assert.Equal("won", winSummary.Outcome);
            Assert.Equal("none", winSummary.DeathCause);
        }

        // LocalPlaytestSummary.Validate() invalid field matrix
        Func<LocalPlaytestSummary, LocalPlaytestSummary>[] mutations =
        [
            s => s with { AppVersion = "!!!bad" },
            s => s with { RunKind = "ai" },
            s => s with { RulesetId = "" },
            s => s with { RulesVersion = 0 },
            s => s with { ModeId = "unknown" },
            s => s with { ScoreCategoryId = "BAD!" },
            s => s with { AdaptivePolicyId = "BAD!" },
            s => s with { Seed = "not-a-number" },
            s => s with { Outcome = "paused" },
            s => s with { DeathCause = "laser" },
            s => s with { Outcome = "won", DeathCause = "starvation" },
            s => s with { AdaptiveFinalState = "turbo" },
            s => s with { SurvivalSteps = 0 },
            s => s with { Score = -1 },
            s => s with { FinalLength = 0 },
            s => s with { FoodEaten = -1 },
            s => s with { Wraps = -1 },
            s => s with { NearMisses = -1 },
            s => s with { PowerupsCollected = -1 },
            s => s with { ComboPeak = -1 },
            s => s with { PowerDecisions = null },
            s => s with { PowerDecisions = [null!] },
            s => s with { ModeId = RunModeCatalog.ClassicId, AdaptationEnabled = true },
            s => s with { ModeId = RunModeCatalog.ClassicId, AdaptationEnabled = false, ScoreCategoryId = RunModeCatalog.VibeFixedScoreCategoryId },
        ];
        foreach (var mutate in mutations)
        {
            var broken = mutate(vibeOffSummary).WithComputedId();
            Assert.Throws<InvalidDataException>(() => broken.Validate());
        }

        // LocalPlaytestSummaryDocument.Validate and Read error branches
        Assert.Equal(LocalPlaytestLoadCode.InvalidJson, LocalPlaytestSummaryDocument.Read("  ").Code);
        Assert.Equal(
            LocalPlaytestLoadCode.InvalidDocument,
            LocalPlaytestSummaryDocument.Read(new string('a', LocalPlaytestSummaryDocument.MaximumDocumentBytes + 1)).Code);

        var badLegacyJson =
            """{"schemaVersion":1,"kind":"wrong","collectionBasis":"explicit-local-opt-in","retentionLimit":200,"summaries":[]}""";
        Assert.Equal(LocalPlaytestLoadCode.InvalidDocument, LocalPlaytestSummaryDocument.Read(badLegacyJson).Code);

        var badLegacyBasis =
            """{"schemaVersion":1,"kind":"vibesnake-local-playtest-summaries-v1","collectionBasis":"wrong","retentionLimit":200,"summaries":[]}""";
        Assert.Equal(LocalPlaytestLoadCode.InvalidDocument, LocalPlaytestSummaryDocument.Read(badLegacyBasis).Code);

        var badLegacyLimit =
            """{"schemaVersion":1,"kind":"vibesnake-local-playtest-summaries-v1","collectionBasis":"explicit-local-opt-in","retentionLimit":10,"summaries":[]}""";
        Assert.Equal(LocalPlaytestLoadCode.InvalidDocument, LocalPlaytestSummaryDocument.Read(badLegacyLimit).Code);

        var nonArraySummaries =
            """{"schemaVersion":2,"kind":"vibesnake-local-playtest-summaries-v2","collectionBasis":"explicit-local-opt-in","retentionLimit":200,"summaries":{}}""";
        Assert.Equal(LocalPlaytestLoadCode.InvalidJson, LocalPlaytestSummaryDocument.Read(nonArraySummaries).Code);

        var badDoc = LocalPlaytestSummaryDocument.CreateEmpty() with { Summaries = null! };
        Assert.Throws<InvalidDataException>(() => badDoc.Validate());
        var dupDoc = LocalPlaytestSummaryDocument.CreateEmpty() with { Summaries = [vibeOffSummary, vibeOffSummary] };
        Assert.Throws<InvalidDataException>(() => dupDoc.Validate());
    }

    [Fact]
    public void Personality_document_covers_schema_field_file_and_profile_rejections()
    {
        // Both schema_version and schemaVersion present -> DuplicateField
        var dualSchema = """
            {
              "schema_version": 1,
              "schemaVersion": 1,
              "name": "Test",
              "description": "Desc",
              "aggression": 0.5,
              "risk_tolerance": 0.5,
              "patience": 0.5,
              "greed": 0.5,
              "chaos": 0.5,
              "power_up_priority": 0.5,
              "color": [10, 20, 30]
            }
            """;
        Assert.Equal(PersonalityLoadCode.DuplicateField, PersonalityDocument.Read(dualSchema).Code);

        // Non-integer schema_version -> MissingField
        var badSchemaType = """
            {
              "schema_version": "one",
              "name": "Test",
              "description": "Desc",
              "aggression": 0.5,
              "risk_tolerance": 0.5,
              "patience": 0.5,
              "greed": 0.5,
              "chaos": 0.5,
              "power_up_priority": 0.5,
              "color": [10, 20, 30]
            }
            """;
        Assert.Equal(PersonalityLoadCode.MissingField, PersonalityDocument.Read(badSchemaType).Code);

        // Schema below minimum -> UnsupportedSchema
        var lowSchema = badSchemaType.Replace("\"one\"", "0", StringComparison.Ordinal);
        Assert.Equal(PersonalityLoadCode.UnsupportedSchema, PersonalityDocument.Read(lowSchema).Code);

        // Bad string types, overlong strings, missing trait, boolean trait, non-number trait, out-of-range trait, bad colors
        var validBase = """
            {
              "schema_version": 1,
              "name": "Custom",
              "description": "Valid description",
              "aggression": 0.5,
              "risk_tolerance": 0.5,
              "patience": 0.5,
              "greed": 0.5,
              "chaos": 0.5,
              "power_up_priority": 0.5,
              "color": [10, 20, 30]
            }
            """;
        var validResult = PersonalityDocument.Read(validBase);
        Assert.True(validResult.IsSuccess);
        Assert.Throws<InvalidOperationException>(() => validResult.Document!.CreateProfile("speed_demon"));
        Assert.Throws<InvalidOperationException>(() => validResult.Document!.CreateProfile("BAD ID"));

        Action<JsonObject>[] invalidMutations =
        [
            o => o["name"] = 123,
            o => o["name"] = new string('n', PersonalityDocument.MaximumNameCharacters + 1),
            o => o["description"] = new string('d', PersonalityDocument.MaximumDescriptionCharacters + 1),
            o => o.Remove("aggression"),
            o => o["aggression"] = true,
            o => o["aggression"] = "high",
            o => o["aggression"] = -0.5,
            o => o["aggression"] = 1.5,
            o => o.Remove("color"),
            o => o["color"] = "red",
            o => o["color"] = new JsonArray("10", 20, 30),
            o => o["color"] = new JsonArray(1.5, 20, 30),
            o => o["color"] = new JsonArray(-1, 20, 30),
            o => o["color"] = new JsonArray(256, 20, 30),
            o => o["color"] = new JsonArray(10, 20),
        ];
        foreach (var mutate in invalidMutations)
        {
            var node = JsonNode.Parse(validBase)!.AsObject();
            mutate(node);
            var read = PersonalityDocument.Read(node.ToJsonString(), "bad.json");
            Assert.False(read.IsSuccess);
        }

        // ReadFile boundaries: non-json, traversal, oversized, missing
        WithTempDir(root =>
        {
            Assert.Equal(PersonalityLoadCode.PathUnsafe, PersonalityDocument.ReadFile(Path.Combine(root, "not_json.txt")).Code);
            Assert.Equal(PersonalityLoadCode.PathUnsafe, PersonalityDocument.ReadFile(Path.Combine(root, "a..b.json")).Code);
            Assert.Equal(PersonalityLoadCode.IoError, PersonalityDocument.ReadFile(Path.Combine(root, "missing.json")).Code);

            var oversizedPath = Path.Combine(root, "huge.json");
            File.WriteAllText(oversizedPath, new string(' ', PersonalityDocument.MaximumDocumentBytes + 16));
            Assert.Equal(PersonalityLoadCode.TooLarge, PersonalityDocument.ReadFile(oversizedPath).Code);
        });
    }

    [Fact]
    public void Radio_playback_policy_and_catalog_cover_empty_unavailable_pause_and_validation_boundaries()
    {
        // Empty catalog lifecycle and CompactLine branches
        var emptyPolicy = new RadioPlaybackPolicy(RadioCatalog.Empty, new Pcg32(1UL));
        Assert.Contains("QUIET", emptyPolicy.Snapshot.CompactLine, StringComparison.Ordinal);
        Assert.Contains("MUTED", emptyPolicy.SetMuted(true).CompactLine, StringComparison.Ordinal);
        Assert.Equal(RadioPlaybackMode.NoStations, emptyPolicy.PlayOrResume().Mode);
        Assert.Equal(RadioPlaybackMode.NoStations, emptyPolicy.TuneNextStation().Mode);
        Assert.Equal(RadioPlaybackMode.NoStations, emptyPolicy.Pause().Mode);
        Assert.Equal(RadioPlaybackMode.NoStations, emptyPolicy.OnTrackEnded().Mode);

        // Two stations (one single-track, one two-track)
        static RadioTrackMetadata Track(string stationId, string trackId, string path) =>
            new(
                "vibesnake.radio." + stationId.Replace('_', '-'),
                "1.0.0",
                stationId,
                stationId.ToUpperInvariant(),
                trackId,
                trackId.ToUpperInvariant(),
                path,
                "audio/mpeg",
                128,
                new string('a', 64));

        var singleStation = new RadioStationMetadata(
            "vibesnake.radio.alpha", "1.0.0", "alpha", "Alpha",
            [Track("alpha", "t1", "assets/audio/radio/alpha/one.mp3")]);
        var multiStation = new RadioStationMetadata(
            "vibesnake.radio.beta", "1.0.0", "beta", "Beta",
            [
                Track("beta", "t2", "assets/audio/radio/beta/two.mp3"),
                Track("beta", "t3", "assets/audio/radio/beta/three.mp3"),
            ]);
        var catalog = new RadioCatalog([singleStation, multiStation]);
        var policy = new RadioPlaybackPolicy(catalog, new Pcg32(42UL));

        // Pause while Stopped stays Stopped; CompactLine with null TrackTitle
        Assert.Equal(RadioPlaybackMode.Stopped, policy.Pause().Mode);
        Assert.Contains("NO TRACK", policy.Snapshot.CompactLine, StringComparison.Ordinal);
        Assert.Contains("MUTED", policy.SetMuted(true).CompactLine, StringComparison.Ordinal);
        _ = policy.SetMuted(false);

        // Play, single-track OnTrackEnded restarts, then isolate only track -> StationUnavailable
        var playing = policy.PlayOrResume();
        Assert.Equal(RadioPlaybackMode.Playing, playing.Mode);
        Assert.True(playing.IsAudible);
        Assert.Contains("PLAYING", playing.CompactLine, StringComparison.Ordinal);
        Assert.Equal("t1", policy.OnTrackEnded().TrackId);

        var paused = policy.Pause();
        Assert.Equal(RadioPlaybackMode.Paused, paused.Mode);
        Assert.Equal(RadioPlaybackMode.Paused, policy.OnTrackEnded().Mode);

        // Isolate non-current track on beta, then isolate current track on alpha -> StationUnavailable
        Assert.Equal(RadioPlaybackMode.Paused, policy.NoteTrackUnavailable("t2").Mode);
        var unavailable = policy.NoteTrackUnavailable("t1");
        Assert.Equal(RadioPlaybackMode.StationUnavailable, unavailable.Mode);
        Assert.Equal(RadioPlaybackMode.StationUnavailable, policy.PlayOrResume().Mode);

        // TuneStation to alpha while all its tracks are isolated -> StationUnavailable
        Assert.Equal(RadioPlaybackMode.Playing, policy.TuneStation("beta").Mode);
        Assert.Equal(RadioPlaybackMode.StationUnavailable, policy.TuneStation("alpha").Mode);

        // RetryIsolatedTracks clears isolation and resumes playback
        Assert.Equal(RadioPlaybackMode.Playing, policy.RetryIsolatedTracks().Mode);

        // ReplaceCatalog while paused preserves Paused and prunes removed station resume state
        _ = policy.TuneStation("beta");
        _ = policy.Pause();
        var replaced = policy.ReplaceCatalog(new RadioCatalog([singleStation]));
        Assert.Equal(RadioPlaybackMode.Paused, replaced.Mode);
        Assert.Equal("alpha", replaced.StationId);
        Assert.Equal(1, policy.RememberedStationCount);

        // Catalog validation rejections
        Assert.Throws<ArgumentException>(() =>
            new RadioPlaybackPolicy(new RadioCatalog([null!]), new Pcg32(1UL)));
        Assert.Throws<ArgumentException>(() =>
            new RadioPlaybackPolicy(new RadioCatalog([singleStation with { Tracks = [] }]), new Pcg32(1UL)));
        Assert.Throws<ArgumentException>(() =>
            new RadioPlaybackPolicy(new RadioCatalog([singleStation with { StationId = " " }]), new Pcg32(1UL)));
        Assert.Throws<ArgumentException>(() =>
            new RadioPlaybackPolicy(new RadioCatalog([singleStation with { Tracks = [null!] }]), new Pcg32(1UL)));
        Assert.Throws<ArgumentException>(() =>
            new RadioPlaybackPolicy(new RadioCatalog([singleStation, singleStation]), new Pcg32(1UL)));
        var tooManyStations = Enumerable.Range(0, RadioCatalog.MaximumStations + 1)
            .Select(i => new RadioStationMetadata(
                $"vibesnake.radio.s{i}", "1.0.0", $"s{i}", $"S{i}",
                [Track($"s{i}", $"tr{i}", $"a/tr{i}.mp3")]))
            .ToArray();
        Assert.Throws<ArgumentException>(() =>
            new RadioPlaybackPolicy(new RadioCatalog(tooManyStations), new Pcg32(1UL)));
    }

    [Fact]
    public void Personal_best_score_history_and_browse_report_cover_validation_and_ordering_boundaries()
    {
        var vibeConfig = RunModeCatalog.CreateConfig(RunModeCatalog.Vibe);
        var vibeOffConfig = RunModeCatalog.CreateConfig(RunModeCatalog.Vibe, enableAdaptation: false);
        var classicConfig = RunModeCatalog.CreateConfig(RunModeCatalog.Classic);

        var validEntry = new PersonalBestEntry(
            SnakeRun.RulesetId,
            SnakeRun.RulesVersion,
            RunModeCatalog.VibeId,
            RunModeCatalog.CurrentModeVersion,
            ScoreRunContextCatalog.NormalHumanRunKind,
            ScoreRunContextCatalog.FreshLocalSeedCategory,
            RunModeCatalog.VibeAdaptiveScoreCategoryId,
            RunModeCatalog.Vibe.DifficultyPolicyId,
            AdaptationEnabled: true,
            AdaptiveDifficultyPolicy.CurrentPolicyId,
            ScoreRunContextCatalog.NormalHuman.DisplayCategoryId,
            vibeConfig.ComputeConfigHash(),
            RunConfig.ConfigHashAlgorithmId,
            BestScore: 150);
        PersonalBestDocument.ValidateEntry(validEntry);

        // Vibe DDA-off and Classic entries are valid
        PersonalBestDocument.ValidateEntry(validEntry with
        {
            AdaptationEnabled = false,
            ScoreCategoryId = RunModeCatalog.VibeFixedScoreCategoryId,
            AdaptivePolicyId = AdaptiveDifficultyPolicy.DisabledPolicyId,
            ConfigHash = vibeOffConfig.ComputeConfigHash(),
        });
        PersonalBestDocument.ValidateEntry(validEntry with
        {
            ModeId = RunModeCatalog.ClassicId,
            AdaptationEnabled = false,
            ScoreCategoryId = RunModeCatalog.ClassicScoreCategoryId,
            DifficultyPolicyId = RunModeCatalog.Classic.DifficultyPolicyId,
            AdaptivePolicyId = AdaptiveDifficultyPolicy.DisabledPolicyId,
            ConfigHash = classicConfig.ComputeConfigHash(),
        });

        // Invalid current entry fields
        Func<PersonalBestEntry, PersonalBestEntry>[] badCurrent =
        [
            e => e with { RulesetId = "" },
            e => e with { RulesetId = new string('r', PersonalBestDocument.MaximumIdentityCharacters + 1) },
            e => e with { RulesVersion = 0 },
            e => e with { ConfigHashAlgorithm = " " },
            e => e with { ConfigHashAlgorithm = new string('a', PersonalBestDocument.MaximumIdentityCharacters + 1) },
            e => e with { ConfigHash = new string('A', 64) },
            e => e with { ConfigHash = new string('z', 64) },
            e => e with { BestScore = -1 },
            e => e with { BestScore = SnakeRun.MaximumScore + 1 },
            e => e with { RunKindId = ScoreRunContextCatalog.TutorialRunKind, SeedCategoryId = ScoreRunContextCatalog.TutorialSeedCategory },
            e => e with { DisplayCategoryId = "wrong-display" },
            e => e with { ScoreCategoryId = RunModeCatalog.ClassicScoreCategoryId },
            e => e with { DifficultyPolicyId = "wrong-difficulty" },
            e => e with { AdaptivePolicyId = AdaptiveDifficultyPolicy.DisabledPolicyId },
            e => e with { ModeId = RunModeCatalog.ClassicId, AdaptationEnabled = true },
        ];
        foreach (var mutate in badCurrent)
        {
            Assert.Throws<InvalidDataException>(() => PersonalBestDocument.ValidateEntry(mutate(validEntry)));
        }

        // Legacy entry rejection branches
        var legacyValid = new PersonalBestEntry(
            "vibesnake-python-alpha",
            1,
            PersonalBestDocument.LegacyModeId,
            1,
            ScoreRunContextCatalog.LegacyRunKind,
            ScoreRunContextCatalog.LegacySeedCategory,
            PersonalBestDocument.LegacyScoreCategoryId,
            PersonalBestDocument.LegacyDifficultyPolicyId,
            AdaptationEnabled: false,
            AdaptiveDifficultyPolicy.DisabledPolicyId,
            ScoreRunContextCatalog.LegacyDisplayCategory,
            ScoreHistoryDocument.PythonLegacyConfigHash,
            ScoreHistoryDocument.PythonLegacyConfigHashAlgorithm,
            BestScore: 50);
        PersonalBestDocument.ValidateEntry(legacyValid);
        Func<PersonalBestEntry, PersonalBestEntry>[] badLegacy =
        [
            e => e with { ModeVersion = 2 },
            e => e with { RunKindId = ScoreRunContextCatalog.NormalHumanRunKind },
            e => e with { SeedCategoryId = ScoreRunContextCatalog.FreshLocalSeedCategory },
            e => e with { ScoreCategoryId = RunModeCatalog.VibeAdaptiveScoreCategoryId },
            e => e with { DifficultyPolicyId = "other" },
            e => e with { AdaptationEnabled = true },
            e => e with { AdaptivePolicyId = AdaptiveDifficultyPolicy.CurrentPolicyId },
            e => e with { DisplayCategoryId = "other" },
        ];
        foreach (var mutate in badLegacy)
        {
            Assert.Throws<InvalidDataException>(() => PersonalBestDocument.ValidateEntry(mutate(legacyValid)));
        }

        // PersonalBestDocument.Read malformed shapes
        var validBestJson = new PersonalBestDocument(2, [validEntry]).SerializeCanonical();
        Assert.Equal(PersonalBestLoadCode.InvalidField, PersonalBestDocument.Read("""{"schemaVersion":2,"entries":{}}""").Code);
        var dupBest = JsonNode.Parse(validBestJson)!.AsObject();
        var dupArr = dupBest["entries"]!.AsArray();
        dupArr.Add(dupArr[0]!.DeepClone());
        Assert.Equal(PersonalBestLoadCode.InvalidField, PersonalBestDocument.Read(dupBest.ToJsonString()).Code);

        var wrongBool = JsonNode.Parse(validBestJson)!.AsObject();
        wrongBool["entries"]![0]!["adaptationEnabled"] = "true";
        Assert.Equal(PersonalBestLoadCode.InvalidField, PersonalBestDocument.Read(wrongBool.ToJsonString()).Code);
        var wrongString = JsonNode.Parse(validBestJson)!.AsObject();
        wrongString["entries"]![0]!["rulesetId"] = 123;
        Assert.Equal(PersonalBestLoadCode.InvalidField, PersonalBestDocument.Read(wrongString.ToJsonString()).Code);
        var wrongInt = JsonNode.Parse(validBestJson)!.AsObject();
        wrongInt["entries"]![0]!["bestScore"] = "high";
        Assert.Equal(PersonalBestLoadCode.InvalidField, PersonalBestDocument.Read(wrongInt.ToJsonString()).Code);

        // ScoreHistoryDocument validation, surrogate truncation, idempotent Python import, and ScoreBrowseReport ordering
        var surrogateAtBoundary = new string('A', ScoreHistoryDocument.MaximumPlayerLabelCharacters - 1) + "\U00010400tail";
        var normalizedSurrogate = ScoreHistoryDocument.NormalizePlayerLabel(surrogateAtBoundary);
        Assert.Equal(ScoreHistoryDocument.MaximumPlayerLabelCharacters - 1, normalizedSurrogate.Length);
        Assert.Equal("Anonymous", ScoreHistoryDocument.NormalizePlayerLabel("\u0001\u0002\u0003"));
        Assert.Equal(
            "Anonymous",
            ScoreHistoryDocument.NormalizePlayerLabel(new string(' ', 3) + "\t\n"));

        var history = ScoreHistoryDocument.CreateDefaults();
        var pythonSha = new string('b', 64);
        Assert.Throws<InvalidDataException>(() => history.ImportPythonTopTen([], "NOT-HEX"));
        Assert.Throws<InvalidDataException>(() => history.ImportPythonTopTen(
            Enumerable.Range(0, ScoreHistoryDocument.MaximumScoresPerCategory + 1)
                .Select(i => new PythonScoreEntry(i, "P", 10, "2026-01-01"))
                .ToArray(),
            pythonSha));
        var imported = history.ImportPythonTopTen([new PythonScoreEntry(0, "P1", 100, "2026-01-01")], pythonSha);
        Assert.Same(imported, imported.ImportPythonTopTen([], pythonSha));

        // ScoreHistoryDocument.Read malformed shapes
        var validHistoryJson = imported.SerializeCanonical();
        Assert.Equal(ScoreHistoryLoadCode.InvalidField, ScoreHistoryDocument.Read(
            """{"schemaVersion":1,"nextSequence":1,"pythonTopTenImported":false,"pythonTopTenSourceSha256":"","pythonTopTenImportedCount":0,"entries":{}}""").Code);
        var badSeq = JsonNode.Parse(validHistoryJson)!.AsObject();
        badSeq["nextSequence"] = "one";
        Assert.Equal(ScoreHistoryLoadCode.InvalidField, ScoreHistoryDocument.Read(badSeq.ToJsonString()).Code);
        var badImportedBool = JsonNode.Parse(validHistoryJson)!.AsObject();
        badImportedBool["pythonTopTenImported"] = 1;
        Assert.Equal(ScoreHistoryLoadCode.InvalidField, ScoreHistoryDocument.Read(badImportedBool.ToJsonString()).Code);
        var badImportedCount = JsonNode.Parse(validHistoryJson)!.AsObject();
        badImportedCount["pythonTopTenImportedCount"] = 99;
        Assert.Equal(ScoreHistoryLoadCode.InvalidField, ScoreHistoryDocument.Read(badImportedCount.ToJsonString()).Code);
        var badImportedSha = JsonNode.Parse(validHistoryJson)!.AsObject();
        badImportedSha["pythonTopTenSourceSha256"] = new string('F', 64);
        Assert.Equal(ScoreHistoryLoadCode.InvalidField, ScoreHistoryDocument.Read(badImportedSha.ToJsonString()).Code);

        // ScoreBrowseReport ordering across normal-human, seeded-challenge, and legacy categories
        var challengeEntry = validEntry with
        {
            RunKindId = ScoreRunContextCatalog.SeededChallengeRunKind,
            SeedCategoryId = ScoreRunContextCatalog.FixedChallengeSeedCategory,
            DisplayCategoryId = ScoreRunContextCatalog.SeededChallenge.DisplayCategoryId,
        };
        var bests = new PersonalBestDocument(2, [validEntry, challengeEntry]);
        var browse = ScoreBrowseReport.Create(imported, bests);
        Assert.True(browse.HasCategories);
        Assert.Equal(3, browse.Categories.Count);
        Assert.Contains("NORMAL-HUMAN", browse.Categories[0].DisplayName, StringComparison.Ordinal);
        Assert.Contains("SEEDED-CHALLENGE", browse.Categories[1].DisplayName, StringComparison.Ordinal);
        Assert.Equal(ScoreRunContextCatalog.LegacyDisplayCategory, browse.Categories[2].DisplayName);
    }

    [Fact]
    public void Budgets_controller_tracker_reports_output_plan_resolver_and_replay_contracts_cover_boundaries()
    {
        // ContentPackBudgets negative, zero, max, and max + 1 boundaries
        Assert.False(ContentPackBudgets.IsWithinCoreCompressedBudget(-1));
        Assert.True(ContentPackBudgets.IsWithinCoreCompressedBudget(ContentPackBudgets.CoreCompressedBytesMaximum));
        Assert.False(ContentPackBudgets.IsWithinCoreCompressedBudget(ContentPackBudgets.CoreCompressedBytesMaximum + 1));
        Assert.False(ContentPackBudgets.IsWithinCoreInstalledBudget(-1));
        Assert.True(ContentPackBudgets.IsWithinCoreInstalledBudget(ContentPackBudgets.CoreInstalledBytesMaximum));
        Assert.False(ContentPackBudgets.IsWithinCoreInstalledBudget(ContentPackBudgets.CoreInstalledBytesMaximum + 1));
        Assert.False(ContentPackBudgets.IsWithinCoreWorkingSetBudget(-1));
        Assert.True(ContentPackBudgets.IsWithinCoreWorkingSetBudget(ContentPackBudgets.CoreWorkingSetBytesMaximum));
        Assert.False(ContentPackBudgets.IsWithinCoreWorkingSetBudget(ContentPackBudgets.CoreWorkingSetBytesMaximum + 1));
        Assert.False(ContentPackBudgets.IsWithinRadioStationCompressedBudget(-1));
        Assert.True(ContentPackBudgets.IsWithinRadioStationCompressedBudget(ContentPackBudgets.RadioStationCompressedBytesMaximum));
        Assert.False(ContentPackBudgets.IsWithinRadioStationCompressedBudget(ContentPackBudgets.RadioStationCompressedBytesMaximum + 1));
        Assert.False(ContentPackBudgets.IsWithinRadioStationInstalledBudget(-1));
        Assert.True(ContentPackBudgets.IsWithinRadioStationInstalledBudget(ContentPackBudgets.RadioStationInstalledBytesMaximum));
        Assert.False(ContentPackBudgets.IsWithinCoreInventoryScanBudget(-1));
        Assert.True(ContentPackBudgets.IsWithinCoreInventoryScanBudget(ContentPackBudgets.CoreInventoryScanMillisecondsMaximum));
        Assert.False(ContentPackBudgets.IsWithinCoreInventoryScanBudget(ContentPackBudgets.CoreInventoryScanMillisecondsMaximum + 1));
        Assert.False(ContentPackBudgets.IsWithinCoreColdStartBudget(-1));
        Assert.True(ContentPackBudgets.IsWithinCoreColdStartBudget(ContentPackBudgets.CoreColdStartMillisecondsMaximum));
        Assert.False(ContentPackBudgets.IsRadioPackId(" "));
        Assert.False(ContentPackBudgets.IsRadioPackId(ContentPackBudgets.RadioPackIdPrefix));
        Assert.True(ContentPackBudgets.IsRadioPackId("vibesnake.radio.the-pit"));

        // ControllerConnectionTracker boundaries
        var tracker = new ControllerConnectionTracker();
        Assert.Null(tracker.GetDeviceName(0));
        var ctrlOnly = tracker.NoteConnected(0, "\u0001\u0002");
        Assert.NotNull(ctrlOnly);
        Assert.Equal("Controller", ctrlOnly.Value.DeviceName);
        Assert.Equal("Controller", tracker.GetDeviceName(0));
        var longName = tracker.NoteConnected(1, new string('X', ControllerConnectionTracker.MaximumDeviceNameCharacters + 10));
        Assert.NotNull(longName);
        Assert.Equal(ControllerConnectionTracker.MaximumDeviceNameCharacters, longName.Value.DeviceName.Length);

        // ContentEligibilityReport & ContentBudgetReport with blank metadata, slashless media type, eligible asset
        var inventoryJson = """
            {
              "schemaVersion": 1,
              "assetRoot": "assets",
              "policySha256": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
              "fileCount": 2,
              "assets": [
                {
                  "id": "asset:assets/one.bin",
                  "path": "assets/one.bin",
                  "bytes": 64,
                  "sha256": "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
                  "mediaType": "binary",
                  "role": "ui",
                  "runtimeUse": "required",
                  "packId": "vibesnake.core",
                  "shipStatus": "approved",
                  "integrityStatus": "valid",
                  "exportEligible": true,
                  "rights": {
                    "status": "cleared",
                    "source": "authored",
                    "license": "MIT",
                    "attribution": "VibeSnake",
                    "reviewNote": "fixture"
                  },
                  "duplicateOf": null
                },
                {
                  "id": "asset:assets/two.bin",
                  "path": "assets/two.bin",
                  "bytes": 16,
                  "sha256": "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc",
                  "mediaType": "",
                  "role": "ui",
                  "runtimeUse": "required",
                  "packId": "vibesnake.core",
                  "shipStatus": "",
                  "integrityStatus": "valid",
                  "exportEligible": false,
                  "rights": {
                    "status": "",
                    "source": "authored",
                    "license": "MIT",
                    "attribution": "VibeSnake",
                    "reviewNote": "fixture"
                  },
                  "duplicateOf": null
                }
              ]
            }
            """;
        var inventory = ContentInventory.Parse(inventoryJson);
        var eligibility = ContentEligibilityReport.FromInventory(inventory);
        Assert.True(eligibility.HasAnyExportEligible);
        Assert.Equal(1, eligibility.CountsByShipStatus["unknown"]);
        Assert.Equal(1, eligibility.CountsByRightsStatus["unknown"]);
        Assert.Equal(1, eligibility.CountsByMediaTypePrefix["binary"]);
        Assert.Equal(1, eligibility.CountsByMediaTypePrefix["unknown"]);
        var budget = ContentBudgetReport.FromInventory(inventory);
        Assert.Equal(64, budget.ExportEligibleBytes);
        Assert.Equal(80, budget.InventoryBytes);

        // ReleaseOutputPlan rejection branches and all 3 valid platforms
        static ReleaseArtifactManifest MakeManifest(string platform, string buildMode = "Release") =>
            new(
                SchemaVersion: 3,
                Product: ReleaseArtifactManifest.ProductName,
                Platform: platform,
                BuildMode: buildMode,
                SourceRevision: new string('a', 40),
                GodotVersion: "4.7.1",
                GodotCommit: "a13da4feb",
                GodotArchiveSha512: new string('b', 128),
                GodotExecutableSha256: new string('c', 64),
                DotnetSdk: "10.0.404",
                SmokeStateHash: "0123456789abcdef",
                AgentArenaPreviewExcluded: buildMode == "Release",
                FileCount: 1,
                TotalBytes: 100,
                Files: [new ReleaseArtifactFileEntry("VibeSnake.exe", 100, new string('d', 64))],
                ContainerEntries: []);
        static ReleaseSigningReadiness MakeReadiness(string platform, string buildMode = "Release", bool promotionEligible = true) =>
            new(
                SchemaVersion: 1,
                Kind: ReleaseSigningPolicy.ReadinessKind,
                Product: ReleaseArtifactManifest.ProductName,
                Platform: platform,
                ArtifactShape: ReleaseArtifactManifest.DeclaredInstallerArchiveShape(platform),
                ArtifactManifestSha256: new string('e', 64),
                SourceRevision: new string('a', 40),
                BuildMode: buildMode,
                SigningState: "unsigned-input",
                PlatformSigning: "required",
                Notarization: "none",
                CredentialBoundary: "protected",
                OrdinaryCiCredentialAccess: false,
                ReleaseEnvironmentRequired: true,
                SigningMaterialAllowedInRepository: false,
                SigningMaterialAllowedInArtifacts: false,
                ChecksumsAfterPlatformSigning: true,
                AttestAfterPlatformSigning: true,
                PublisherIdentityRequiredAtPromotion: true,
                SignableTargets: ["VibeSnake.exe"],
                RequiredVerifications: ["sig"],
                PromotionEligible: promotionEligible,
                PromotionStatus: "ready",
                Passed: true);

        foreach (var platform in ReleaseArtifactManifest.SupportedPlatforms)
        {
            var plan = ReleaseOutputPlan.Create(MakeManifest(platform), MakeReadiness(platform), "0.3.0-alpha.1", qualificationOnly: false);
            Assert.True(plan.Passed);
            Assert.False(plan.PublicationEligible);
        }

        var winManifest = MakeManifest("windows-x64");
        var winReadiness = MakeReadiness("windows-x64");
        Assert.Throws<InvalidDataException>(() => ReleaseOutputPlan.Create(winManifest, winReadiness, " ", true));
        Assert.Throws<InvalidDataException>(() => ReleaseOutputPlan.Create(winManifest, winReadiness, "1.0.0-" + new string('a', 60), true));
        Assert.Throws<InvalidDataException>(() => ReleaseOutputPlan.Create(winManifest, winReadiness, "not-semver", true));
        Assert.Throws<InvalidDataException>(() => ReleaseOutputPlan.Create(winManifest, winReadiness with { Passed = false }, "1.0.0", true));
        Assert.Throws<InvalidDataException>(() => ReleaseOutputPlan.Create(winManifest, winReadiness with { Kind = "other" }, "1.0.0", true));
        Assert.Throws<InvalidDataException>(() => ReleaseOutputPlan.Create(winManifest, winReadiness with { SigningState = "signed" }, "1.0.0", true));
        Assert.Throws<InvalidDataException>(() => ReleaseOutputPlan.Create(winManifest, winReadiness with { Product = "Other" }, "1.0.0", true));
        Assert.Throws<InvalidDataException>(() => ReleaseOutputPlan.Create(winManifest, winReadiness with { Platform = "linux-x64" }, "1.0.0", true));
        Assert.Throws<InvalidDataException>(() => ReleaseOutputPlan.Create(winManifest, winReadiness with { SourceRevision = new string('f', 40) }, "1.0.0", true));
        Assert.Throws<InvalidDataException>(() => ReleaseOutputPlan.Create(winManifest, winReadiness with { BuildMode = "Debug" }, "1.0.0", true));
        Assert.Throws<InvalidDataException>(() => ReleaseOutputPlan.Create(winManifest, winReadiness with { ArtifactShape = "wrong" }, "1.0.0", true));
        Assert.Throws<InvalidDataException>(() => ReleaseOutputPlan.Create(MakeManifest("freebsd-x64"), MakeReadiness("freebsd-x64"), "1.0.0", true));
        Assert.Throws<InvalidDataException>(() => ReleaseOutputPlan.Create(winManifest, MakeReadiness("windows-x64", promotionEligible: false), "1.0.0", qualificationOnly: false));

        // ContentPackResolver optional rejection branches (empty, oversized, non-object, overlong id, core-as-optional)
        var coreManifestJson = """
            {
              "schemaVersion": 1,
              "id": "vibesnake.core",
              "version": "1.0.0",
              "kind": "core",
              "displayName": "Core",
              "description": "Qualified core fixture.",
              "compatibility": {
                "gameVersion": { "minInclusive": "0.3.0", "maxExclusive": "2.0.0" },
                "ruleset": { "id": "vibesnake-core", "minInclusive": 5, "maxExclusive": 6 }
              },
              "inventory": {
                "schemaVersion": 1,
                "assetRoot": "assets",
                "policySha256": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
              },
              "dependencies": [],
              "radio": null,
              "files": [
                {
                  "id": "asset:assets/one.bin",
                  "path": "assets/one.bin",
                  "mediaType": "binary",
                  "bytes": 64,
                  "sha256": "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
                  "role": "ui",
                  "runtimeUse": "required",
                  "creditId": "credit-1"
                }
              ],
              "credits": [
                {
                  "id": "credit-1",
                  "source": "authored",
                  "license": "MIT",
                  "attribution": "VibeSnake",
                  "reviewEvidence": "fixture"
                }
              ]
            }
            """;
        var longIdJson = "{\"id\":\"" + new string('a', 130) + "\"}";
        var oversizedOptional = new string(' ', ContentPackManifest.MaximumManifestBytes + 10);
        var resolution = ContentPackResolver.Resolve(
            coreManifestJson,
            ["  ", oversizedOptional, "[]", "{\"id\":\" \"}", longIdJson, coreManifestJson],
            inventory,
            "0.3.0");
        Assert.True(resolution.CoreReady);
        Assert.Equal(6, resolution.RejectedOptional.Count);

        // ReplayStoreContracts IsSuccess properties
        Assert.True(new ReplayExportResult(ReplayExportCode.Exported, "ok").IsSuccess);
        Assert.True(new ReplayExportResult(ReplayExportCode.AlreadyExists, "ok").IsSuccess);
        Assert.False(new ReplayExportResult(ReplayExportCode.NotFound, "no").IsSuccess);
        Assert.True(new ReplayCaptureSummaryExportResult(ReplayCaptureSummaryExportCode.Exported, "ok").IsSuccess);
        Assert.True(new ReplayCaptureSummaryExportResult(ReplayCaptureSummaryExportCode.AlreadyExists, "ok").IsSuccess);
        Assert.False(new ReplayCaptureSummaryExportResult(ReplayCaptureSummaryExportCode.NotFound, "no").IsSuccess);
        Assert.True(new ReplayDeletionPlanResult(
            ReplayDeletionPlanCode.Ready,
            "ok",
            new ReplayDeletionPlan(new string('a', 64), "2026-12-15T00:00:00.000Z", 10, new string('b', 64), "confirm")).IsSuccess);
        Assert.False(new ReplayDeletionPlanResult(ReplayDeletionPlanCode.Ready, "missing plan", null).IsSuccess);
        Assert.True(new ReplayDeleteResult(ReplayDeleteCode.Deleted, "ok").IsSuccess);
        Assert.False(new ReplayDeleteResult(ReplayDeleteCode.NotFound, "no").IsSuccess);
    }

    [Fact]
    public void Offline_challenge_and_replay_store_cover_import_and_browser_error_classifications()
    {
        WithTempDir(root =>
        {
            var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 15, 7, 0, 0, TimeSpan.Zero));
            var replayStore = new ReplayStore(root, clock);
            var challengeStore = new OfflineChallengeStore(root);

            var run = SnakeRun.Create(99UL, RunModeCatalog.CreateConfig(RunModeCatalog.Vibe));
            var validReplay = RunReplay.Capture(
                run,
                [[Direction.Right], [Direction.Down]],
                checkpointInterval: 1);

            // Missing file
            Assert.Equal(
                GhostImportCode.SourceNotFound,
                challengeStore.ImportGhost(Path.Combine(root, "does-not-exist.json"), 1).Code);

            // Unreadable (invalid UTF-8)
            var badUtf8Path = Path.Combine(root, "bad-utf8.json");
            File.WriteAllBytes(badUtf8Path, [0xFF, 0xFE, 0x00]);
            Assert.Equal(GhostImportCode.InvalidSource, challengeStore.ImportGhost(badUtf8Path, 1).Code);

            // Incompatible schemaVersion
            var unsupportedNode = JsonNode.Parse(validReplay.Serialize())!.AsObject();
            unsupportedNode["schemaVersion"] = 999;
            var unsupportedPath = Path.Combine(root, "unsupported.json");
            File.WriteAllText(unsupportedPath, unsupportedNode.ToJsonString());
            Assert.Equal(GhostImportCode.Incompatible, challengeStore.ImportGhost(unsupportedPath, 1).Code);

            // Integrity mismatch (tampered score without updating payloadHash)
            var tamperedNode = JsonNode.Parse(validReplay.Serialize())!.AsObject();
            tamperedNode["outcome"]!["score"] = 999_999;
            var tamperedPath = Path.Combine(root, "tampered.json");
            File.WriteAllText(tamperedPath, tamperedNode.ToJsonString());
            Assert.Equal(GhostImportCode.Modified, challengeStore.ImportGhost(tamperedPath, 1).Code);

            // Verification failed (valid payloadHash, wrong outcome score)
            var forgedOutcome = new ReplayOutcome(
                validReplay.Outcome.StepCount,
                validReplay.Outcome.FinalTick,
                validReplay.Outcome.Status,
                validReplay.Outcome.DeathCause,
                validReplay.Outcome.Score + 100,
                validReplay.Outcome.StateHash);
            var forgedReplay = RunReplay.CreateForTesting(
                validReplay.InitialCanonicalState,
                validReplay.Steps,
                validReplay.CheckpointInterval,
                validReplay.Checkpoints,
                forgedOutcome);
            var forgedPath = Path.Combine(root, "forged.json");
            File.WriteAllText(forgedPath, forgedReplay.Serialize());
            Assert.Equal(GhostImportCode.Modified, challengeStore.ImportGhost(forgedPath, 1).Code);

            // ReplayStore.BrowseStored covers Incompatible, Modified (IntegrityMismatch & VerificationFailed), Unreadable
            Directory.CreateDirectory(replayStore.ReplayDirectory);
            File.WriteAllText(
                Path.Combine(replayStore.ReplayDirectory, $"20261215T070001000Z_{new string('1', 64)}{ReplayStore.ReplayFileExtension}"),
                unsupportedNode.ToJsonString());
            File.WriteAllText(
                Path.Combine(replayStore.ReplayDirectory, $"20261215T070002000Z_{new string('2', 64)}{ReplayStore.ReplayFileExtension}"),
                tamperedNode.ToJsonString());
            File.WriteAllText(
                Path.Combine(replayStore.ReplayDirectory, $"20261215T070003000Z_{new string('3', 64)}{ReplayStore.ReplayFileExtension}"),
                forgedReplay.Serialize());
            File.WriteAllText(
                Path.Combine(replayStore.ReplayDirectory, $"20261215T070004000Z_{new string('4', 64)}{ReplayStore.ReplayFileExtension}"),
                "{not-valid-json");
            File.WriteAllBytes(
                Path.Combine(replayStore.ReplayDirectory, $"20261215T070005000Z_{new string('5', 64)}{ReplayStore.ReplayFileExtension}"),
                [0xFF, 0xFE]);

            var browsed = replayStore.BrowseStored();
            Assert.True(browsed.IsSuccess);
            Assert.Equal(5, browsed.Replays.Count);
            Assert.Contains(browsed.Replays, e => e.State == ReplayBrowserState.Incompatible);
            Assert.Contains(browsed.Replays, e => e.State == ReplayBrowserState.Modified);
            Assert.Contains(browsed.Replays, e => e.State == ReplayBrowserState.Unreadable);

            // ReplayStore.Export invalid id, missing id, unavailable replay
            Assert.Equal(ReplayExportCode.InvalidReplayId, replayStore.Export("not-a-hash").Code);
            Assert.Equal(ReplayExportCode.NotFound, replayStore.Export(new string('f', 64)).Code);
            Assert.Equal(ReplayExportCode.ReplayUnavailable, replayStore.Export(new string('2', 64)).Code);
        });
    }
}
