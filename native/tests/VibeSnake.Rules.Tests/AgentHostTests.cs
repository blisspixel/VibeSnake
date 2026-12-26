using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using VibeSnake.AgentHost;
using VibeSnake.AgentPlay;
using VibeSnake.AgentViewer;
using VibeSnake.Persistence;
using VibeSnake.Rules;

using static VibeSnake.Rules.Tests.AgentSurvivalTestFacts;

namespace VibeSnake.Rules.Tests;

[Collection(AgentHostIntegrationGroup.Name)]
public sealed class AgentHostTests
{
    [Fact]
    public void Registry_runs_complete_match_and_saves_only_after_explicit_request()
    {
        using var temporary = new AgentHostTemporaryDirectory();
        var registry = CreateRegistry(temporary.Path);
        var started = registry.StartMatch(
            RunModeCatalog.ClassicId,
            AgentSeedVisibility.Open,
            "18446744073709551615",
            maximumSteps: 1);

        var tools = new McpAgentTools(registry);
        var refused = tools.SaveVerifiedReplay(started.MatchHandle);
        Assert.Equal(AgentReplaySaveV1.Contract, refused.Schema);
        Assert.Equal(ReplaySaveCode.MatchNotFinished, refused.Code);
        Assert.False(refused.IsSuccess);
        Assert.Null(refused.FileName);
        Assert.Null(refused.ReplayVerificationCode);
        Assert.Null(refused.RivalCode);
        Assert.Null(refused.RivalFileName);
        Assert.Equal(refused, tools.SaveVerifiedReplay(started.MatchHandle));
        Assert.Empty(Directory.EnumerateFiles(temporary.Path, "*", SearchOption.AllDirectories));
        var before = registry.GetResult(started.MatchHandle);
        var moved = registry.PlayMove(
            started.MatchHandle,
            "move-1",
            started.Observation.Tick,
            started.Observation.StateHash,
            AgentAction.Continue);
        var after = registry.GetResult(started.MatchHandle);
        var saved = registry.SaveVerifiedReplay(started.MatchHandle);
        var savedAgain = registry.SaveVerifiedReplay(started.MatchHandle);

        Assert.Equal(StartAgentMatchV5.Contract, started.Schema);
        Assert.Equal("match_test", started.MatchHandle);
        Assert.Equal(AgentSessionRegistry.RetentionPolicy, started.RetentionPolicy);
        Assert.False(before.IsAvailable);
        Assert.Null(before.Result);
        Assert.True(moved.Accepted);
        Assert.True(after.IsAvailable);
        var result = Assert.IsType<AgentMatchSummaryV5>(after.Result);
        AssertSummary(result, "match_test", ulong.MaxValue.ToString(CultureInfo.InvariantCulture));
        Assert.True(saved.IsSuccess);
        Assert.Equal(ReplaySaveCode.Saved, saved.Code);
        Assert.Equal(ReplayVerificationCode.Verified, saved.ReplayVerificationCode);
        Assert.NotNull(saved.FileName);
        Assert.True(File.Exists(Path.Combine(
            temporary.Path,
            ReplayStore.ReplayDirectoryName,
            saved.FileName)));
        Assert.True(savedAgain.IsSuccess);
        Assert.Equal(ReplaySaveCode.AlreadyExists, savedAgain.Code);
        Assert.Equal(saved.FileName, savedAgain.FileName);

        var loaded = new ReplayStore(temporary.Path).Load(saved.FileName!);
        Assert.True(loaded.IsSuccess, loaded.Message);
        var playback = new RunReplayPlayback(Assert.IsType<RunReplay>(loaded.Replay));
        while (playback.TryAdvance(out _))
        {
        }

        Assert.True(playback.IsComplete);
        Assert.Equal(result.FinalTick, playback.StepIndex);
        Assert.Equal(result.FinalStateHash, playback.CurrentSnapshot.StateHash);
    }

    [Fact]
    public void Registry_generates_hidden_seed_and_reveals_it_only_in_result()
    {
        using var temporary = new AgentHostTemporaryDirectory();
        var registry = CreateRegistry(temporary.Path, seed: 987UL);

        var started = registry.StartMatch(
            RunModeCatalog.VibeId,
            AgentSeedVisibility.Blind,
            gameplaySeed: null,
            maximumSteps: null);
        var finished = registry.Finish(started.MatchHandle);

        Assert.Null(started.Observation.GameplaySeed);
        Assert.Equal("987", finished.GameplaySeed);
        Assert.Equal(AgentMatchLifecycle.Aborted, finished.Lifecycle);
        Assert.Equal(AgentMatchEndReason.AgentFinished, finished.EndReason);
        Assert.Equal(finished, registry.Finish(started.MatchHandle));
    }

    [Fact]
    public void Registry_starts_only_canonical_signal_school_practice()
    {
        using var temporary = new AgentHostTemporaryDirectory();
        using var registry = CreateRegistry(temporary.Path);
        var lesson = AgentSignalSchoolCatalog.Get("first-turn");

        var started = registry.StartLesson(
            lesson.Id,
            actionProfile: AgentPassportV4.FourDirectionBurstActionProfile);

        Assert.Equal(lesson.ModeId, started.Observation.ModeId);
        Assert.Equal(lesson.PracticeSeed, started.Observation.GameplaySeed);
        Assert.Equal(lesson.MaximumSteps, started.Observation.MaximumSteps);
        Assert.Equal(lesson.Id, started.Observation.LessonProgress!.LessonId);
        Assert.Null(started.Observation.StyleContract);
        Assert.Null(started.Observation.Rival);
        Assert.Throws<ArgumentException>(() => registry.StartLesson("unknown"));
    }

    [Fact]
    public void Registry_validates_closed_inputs_and_unknown_handles()
    {
        using var temporary = new AgentHostTemporaryDirectory();
        var registry = CreateRegistry(temporary.Path);

        Assert.ThrowsAny<ArgumentException>(() => registry.StartMatch(
            " ", AgentSeedVisibility.Open, null, null));
        Assert.Throws<ArgumentException>(() => registry.StartMatch(
            "arcade", AgentSeedVisibility.Open, null, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => registry.StartMatch(
            RunModeCatalog.ClassicId, (AgentSeedVisibility)255, null, null));
        var blindSeed = Assert.Throws<ArgumentException>(() => registry.StartMatch(
            RunModeCatalog.ClassicId, AgentSeedVisibility.Blind, "1", null));
        Assert.Contains("No match state changed", blindSeed.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("(Parameter", blindSeed.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => registry.StartMatch(
            RunModeCatalog.ClassicId, AgentSeedVisibility.Open, "", null));
        Assert.Throws<ArgumentException>(() => registry.StartMatch(
            RunModeCatalog.ClassicId, AgentSeedVisibility.Open, "-1", null));
        Assert.Throws<ArgumentException>(() => registry.StartMatch(
            RunModeCatalog.ClassicId,
            AgentSeedVisibility.Open,
            new string('1', 21),
            null));
        Assert.Throws<ArgumentOutOfRangeException>(() => registry.StartMatch(
            RunModeCatalog.ClassicId, AgentSeedVisibility.Open, null, 0));
        Assert.Throws<ArgumentException>(() => registry.Observe("bad"));
        Assert.Throws<ArgumentException>(() => registry.Observe(
            "match_" + new string('a', AgentMatchOptions.MaximumMatchIdLength)));
        Assert.Throws<ArgumentException>(() => registry.Observe("match_invalid!"));
        Assert.ThrowsAny<ArgumentException>(() => registry.Observe(null!));
        var missingHandle = Assert.Throws<KeyNotFoundException>(
            () => registry.Observe("match_unknown"));
        Assert.Contains("Start a new match", missingHandle.Message, StringComparison.Ordinal);
        Assert.Contains(
            "No match state changed",
            missingHandle.Message,
            StringComparison.Ordinal);
        Assert.False(registry.RetainsHandle("match_unknown"));
        var retained = registry.StartMatch(
            RunModeCatalog.ClassicId,
            AgentSeedVisibility.Open,
            "42",
            null);
        Assert.True(registry.RetainsHandle(retained.MatchHandle));
        Assert.False(registry.RetainsHandle("match_unknown"));
        var refusal = registry.SaveVerifiedReplay(retained.MatchHandle);
        Assert.False(refusal.IsSuccess);
        Assert.Equal(ReplaySaveCode.MatchNotFinished, refusal.Code);
        Assert.Equal(retained.MatchHandle, refusal.MatchHandle);
    }

    [Fact]
    public void Registry_bounds_live_capacity_and_evicts_oldest_completed_match()
    {
        using var temporary = new AgentHostTemporaryDirectory();
        var next = 0;
        var registry = new AgentSessionRegistry(
            new ReplayStore(temporary.Path),
            () => $"match_{next++}",
            () => 1UL);
        var handles = Enumerable.Range(0, AgentSessionRegistry.MaximumRetainedMatches)
            .Select(_ => registry.StartMatch(
                RunModeCatalog.ClassicId,
                AgentSeedVisibility.Open,
                null,
                null).MatchHandle)
            .ToArray();

        var capacity = Assert.Throws<InvalidOperationException>(() => registry.StartMatch(
            RunModeCatalog.ClassicId,
            AgentSeedVisibility.Open,
            null,
            null));
        AssertLiveCapacityMessage(capacity.Message);
        registry.Finish(handles[0]);
        var replacement = registry.StartMatch(
            RunModeCatalog.ClassicId,
            AgentSeedVisibility.Open,
            null,
            null);

        Assert.Equal("match_8", replacement.MatchHandle);
        Assert.Throws<KeyNotFoundException>(() => registry.Observe(handles[0]));
        Assert.Equal(0, registry.Observe(handles[1]).Tick);
    }

    [Fact]
    public void Registry_validates_replacement_before_capacity_eviction()
    {
        using var temporary = new AgentHostTemporaryDirectory();
        var next = 0;
        using var registry = new AgentSessionRegistry(
            new ReplayStore(temporary.Path),
            () => $"match_{next++}",
            () => 1UL);
        var handles = Enumerable.Range(0, AgentSessionRegistry.MaximumRetainedMatches)
            .Select(_ => registry.StartMatch(
                RunModeCatalog.ClassicId,
                AgentSeedVisibility.Open,
                null,
                null).MatchHandle)
            .ToArray();
        _ = registry.Finish(handles[0]);

        Assert.Throws<ArgumentException>(() => registry.StartMatch(
            RunModeCatalog.ClassicId,
            AgentSeedVisibility.Open,
            null,
            null,
            actionProfile: "unsupported-profile"));

        Assert.True(registry.GetResult(handles[0]).IsAvailable);
        Assert.Equal(0, registry.Observe(handles[1]).Tick);
        var replacement = registry.StartMatch(
            RunModeCatalog.ClassicId,
            AgentSeedVisibility.Open,
            null,
            null);
        Assert.Throws<KeyNotFoundException>(() => registry.Observe(handles[0]));
        Assert.Equal("match_9", replacement.MatchHandle);
    }

    [Fact]
    public void Registry_reclaims_only_expired_live_matches_without_creating_results()
    {
        using var temporary = new AgentHostTemporaryDirectory();
        var clock = new ManualTimeProvider();
        var next = 0;
        using var registry = new AgentSessionRegistry(
            new ReplayStore(temporary.Path),
            () => $"match_{next++}",
            () => 1UL,
            clock);
        var handles = Enumerable.Range(0, AgentSessionRegistry.MaximumRetainedMatches)
            .Select(_ => registry.StartMatch(
                RunModeCatalog.ClassicId,
                AgentSeedVisibility.Open,
                null,
                null).MatchHandle)
            .ToArray();

        clock.Advance(TimeSpan.FromMinutes(
            AgentSessionRegistry.LiveMatchIdleLeaseMinutes - 1));
        _ = registry.Observe(handles[0]);
        var capacity = Assert.Throws<InvalidOperationException>(() => registry.StartLesson(
            "first-turn"));
        AssertLiveCapacityMessage(capacity.Message, seconds: 60);

        clock.Advance(TimeSpan.FromMinutes(1));
        var replacement = registry.StartMatch(
            RunModeCatalog.ClassicId,
            AgentSeedVisibility.Open,
            null,
            null);

        Assert.Equal("match_8", replacement.MatchHandle);
        Assert.Equal(0, registry.Observe(handles[0]).Tick);
        Assert.Throws<KeyNotFoundException>(() => registry.Observe(handles[1]));
        Assert.False(registry.RetainsHandle(handles[1]));
        // A retention read must not refresh the idle lease. handles[2] is the
        // oldest expired live match; reading it still leaves it reclaimable.
        Assert.True(registry.RetainsHandle(handles[2]));
        var afterRead = registry.StartMatch(
            RunModeCatalog.ClassicId,
            AgentSeedVisibility.Open,
            null,
            null);
        Assert.Equal("match_9", afterRead.MatchHandle);
        Assert.False(registry.RetainsHandle(handles[2]));
        Assert.Throws<KeyNotFoundException>(() => registry.Observe(handles[2]));
        Assert.Equal(0, registry.Observe(handles[3]).Tick);
        Assert.Equal(0, registry.Observe(handles[0]).Tick);
        registry.Dispose();
        Assert.False(registry.RetainsHandle(handles[0]));
        Assert.False(Directory.Exists(Path.Combine(
            temporary.Path,
            ReplayStore.ReplayDirectoryName)));
        Assert.Contains("without a result or replay", AgentSessionRegistry.RetentionPolicy, StringComparison.Ordinal);
        Assert.Contains("Viewer activity never refreshes", AgentSessionRegistry.RetentionPolicy, StringComparison.Ordinal);
    }

    [Fact]
    public void Registry_rejects_invalid_or_repeated_generated_handles()
    {
        using var temporary = new AgentHostTemporaryDirectory();
        var invalid = CreateRegistry(temporary.Path, handle: "invalid");
        Assert.Throws<ArgumentException>(() => invalid.StartMatch(
            RunModeCatalog.ClassicId,
            AgentSeedVisibility.Open,
            null,
            null));

        var repeated = CreateRegistry(temporary.Path, handle: "match_same");
        repeated.StartMatch(
            RunModeCatalog.ClassicId,
            AgentSeedVisibility.Open,
            null,
            null);
        Assert.Throws<InvalidOperationException>(() => repeated.StartMatch(
            RunModeCatalog.ClassicId,
            AgentSeedVisibility.Open,
            null,
            null));
    }

    [Fact]
    public void Registry_default_generators_mint_bounded_opaque_identity()
    {
        using var temporary = new AgentHostTemporaryDirectory();
        var registry = new AgentSessionRegistry(new ReplayStore(temporary.Path));

        var started = registry.StartMatch(
            RunModeCatalog.ClassicId,
            AgentSeedVisibility.Open,
            null,
            maximumSteps: 1);

        Assert.StartsWith("match_", started.MatchHandle, StringComparison.Ordinal);
        Assert.InRange(started.MatchHandle.Length, 7, AgentMatchOptions.MaximumMatchIdLength);
        Assert.NotNull(started.Observation.GameplaySeed);
    }

    [Fact]
    public void Mcp_tools_expose_eight_safe_operations_and_sanitized_failures()
    {
        using var temporary = new AgentHostTemporaryDirectory();
        var registry = CreateRegistry(temporary.Path);
        var tools = new McpAgentTools(registry);
        var started = tools.StartMatch(
            RunModeCatalog.ClassicId,
            AgentSeedVisibility.Open,
            "123",
            2,
            AgentStyleContractCatalog.StillwaterId,
            "optimal");

        var observed = tools.ObserveMatch(started.MatchHandle);
        var moved = tools.PlayMove(
            started.MatchHandle,
            "tool-move",
            observed.Tick,
            observed.StateHash,
            AgentAction.Up,
            AgentPublicIntent.SeekFood);
        var pending = tools.GetMatchResult(started.MatchHandle);
        var finished = tools.FinishMatch(started.MatchHandle);
        var saved = tools.SaveVerifiedReplay(started.MatchHandle);
        using var burstRegistry = CreateRegistry(temporary.Path, handle: "match_burst");
        var burstTools = new McpAgentTools(burstRegistry);
        var burstStarted = burstTools.StartMatch(
            RunModeCatalog.ClassicId,
            AgentSeedVisibility.Open,
            "321",
            4,
            actionProfile: AgentPassportV4.FourDirectionBurstActionProfile);
        var burst = burstTools.PlayBurst(
            burstStarted.MatchHandle,
            "tool-burst",
            burstStarted.Observation.Tick,
            burstStarted.Observation.StateHash,
            AgentAction.Up,
            2,
            AgentPublicIntent.PreserveSpace);

        Assert.True(moved.Accepted);
        Assert.Equal(
            AgentPublicIntent.SeekFood,
            moved.Observation.PreviousAction!.DeclaredIntent);
        Assert.Equal(AgentActionResponseV5.Contract, moved.Schema);
        Assert.Null(moved.MatchResult);
        Assert.False(pending.IsAvailable);
        Assert.Equal(AgentMatchEndReason.AgentFinished, finished.EndReason);
        Assert.True(saved.IsSuccess);
        Assert.NotNull(saved.RivalFileName);
        Assert.Equal(ReplaySaveCode.Saved, saved.RivalCode);
        Assert.Equal(ReplayVerificationCode.Verified, saved.RivalReplayVerificationCode);
        Assert.Equal(AgentBurstResponseV5.Contract, burst.Schema);
        Assert.True(burst.Accepted);
        Assert.Equal(2, burst.StepsAdvanced);
        Assert.Equal(AgentBurstStopReason.RequestedLimit, burst.StopReason);
        var failure = Assert.Throws<McpException>(() => tools.ObserveMatch("bad"));
        Assert.Equal("The match handle is invalid. (Parameter 'value')", failure.Message);
        Assert.Throws<ArgumentNullException>(() => new McpAgentTools(null!));
    }

    [Fact]
    public void Mcp_tool_metadata_declares_closed_world_and_structured_outputs()
    {
        var methods = typeof(McpAgentTools).GetMethods()
            .Select(method => new
            {
                Method = method,
                Tool = method.GetCustomAttributes(typeof(McpServerToolAttribute), inherit: false)
                    .Cast<McpServerToolAttribute>()
                    .SingleOrDefault(),
            })
            .Where(value => value.Tool is not null)
            .ToArray();

        Assert.Equal(
            [
                "archive_exhibition",
                "finish_match",
                "forget_exhibition",
                "forget_passport",
                "get_exhibition_receipt",
                "get_exhibition_story",
                "get_match_result",
                "get_qualification_report",
                "list_exhibitions",
                "list_passports",
                "observe_match",
                "play_burst",
                "play_move",
                "record_passport",
                "save_verified_replay",
                "start_lesson",
                "start_match",
            ],
            methods.Select(value => value.Tool!.Name!).Order().ToArray());
        Assert.All(methods, value =>
        {
            Assert.False(value.Tool!.OpenWorld);
            Assert.True(value.Tool.UseStructuredContent);
            Assert.Equal(
                value.Tool.Name switch
                {
                    "start_match" or "start_lesson" => typeof(StartAgentMatchV5),
                    "observe_match" => typeof(AgentObservationV5),
                    "get_exhibition_receipt" => typeof(AgentExhibitionReceiptStatusV1),
                    "get_exhibition_story" => typeof(AgentExhibitionStoryReportV1),
                    "get_qualification_report" => typeof(AgentQualificationReportV1),
                    "play_move" => typeof(AgentActionResponseV5),
                    "play_burst" => typeof(AgentBurstResponseV5),
                    "finish_match" => typeof(AgentMatchSummaryV5),
                    "get_match_result" => typeof(AgentMatchResultStatusV5),
                    "save_verified_replay" => typeof(AgentReplaySaveV1),
                    "archive_exhibition" => typeof(AgentExhibitionArchiveStatusV2),
                    "list_exhibitions" => typeof(AgentExhibitionArchiveListingV1),
                    "forget_exhibition" => typeof(AgentExhibitionForgetStatusV1),
                    "record_passport" => typeof(AgentPassportWriteStatusV1),
                    "list_passports" => typeof(AgentPassportListingV1),
                    "forget_passport" => typeof(AgentPassportForgetStatusV1),
                    _ => throw new InvalidOperationException(
                        $"Unexpected MCP tool {value.Tool.Name}."),
                },
                value.Tool.OutputSchemaType);
        });
        Assert.True(methods.Single(value => value.Tool!.Name == "observe_match").Tool!.ReadOnly);
        Assert.True(methods.Single(value => value.Tool!.Name == "get_match_result").Tool!.ReadOnly);
        Assert.True(
            methods.Single(value => value.Tool!.Name == "get_exhibition_receipt").Tool!.ReadOnly);
        Assert.True(
            methods.Single(value => value.Tool!.Name == "get_exhibition_story").Tool!.ReadOnly);
        Assert.True(
            methods.Single(value => value.Tool!.Name == "get_qualification_report").Tool!.ReadOnly);
        Assert.True(methods.Single(value => value.Tool!.Name == "list_passports").Tool!.ReadOnly);
        Assert.True(methods.Single(value => value.Tool!.Name == "forget_passport").Tool!.Destructive);
        Assert.False(methods.Single(value => value.Tool!.Name == "save_verified_replay").Tool!.Destructive);
        Assert.False(methods.Single(value => value.Tool!.Name == "start_match").Tool!.Idempotent);
        Assert.False(methods.Single(value => value.Tool!.Name == "start_lesson").Tool!.Idempotent);
        Assert.True(methods.Single(value => value.Tool!.Name == "play_move").Tool!.Idempotent);
        Assert.True(methods.Single(value => value.Tool!.Name == "play_burst").Tool!.Idempotent);
        var moveDescription = methods.Single(value => value.Tool!.Name == "play_move")
            .Method
            .GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), inherit: false)
            .Cast<System.ComponentModel.DescriptionAttribute>()
            .Single()
            .Description;
        Assert.Contains("including action", moveDescription, StringComparison.Ordinal);
        Assert.Contains("before this tool runs", moveDescription, StringComparison.Ordinal);
        Assert.Contains("recommended_next_tool", moveDescription, StringComparison.Ordinal);
        var burstDescription = methods.Single(value => value.Tool!.Name == "play_burst")
            .Method
            .GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), inherit: false)
            .Cast<System.ComponentModel.DescriptionAttribute>()
            .Single()
            .Description;
        Assert.Contains("initialAction", burstDescription, StringComparison.Ordinal);
        Assert.Contains("maximumSteps", burstDescription, StringComparison.Ordinal);
        Assert.Contains("before this tool runs", burstDescription, StringComparison.Ordinal);
        Assert.Contains("recommended_next_tool", burstDescription, StringComparison.Ordinal);
        var finishDescription = methods.Single(value => value.Tool!.Name == "finish_match")
            .Method
            .GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), inherit: false)
            .Cast<System.ComponentModel.DescriptionAttribute>()
            .Single()
            .Description;
        Assert.Contains("requirements satisfied", finishDescription, StringComparison.Ordinal);
        Assert.Contains("not pass/fail grades", finishDescription, StringComparison.Ordinal);
    }

    [Fact]
    public void Tool_argument_filter_names_missing_and_unexpected_move_fields()
    {
        static JsonElement JsonValue(object value) => JsonSerializer.SerializeToElement(value);

        Assert.Throws<ArgumentNullException>(() => AgentToolArgumentFilter.Validate(null!));
        Assert.Null(AgentToolArgumentFilter.Validate(new CallToolRequestParams
        {
            Name = "list_leaderboards",
        }));
        Assert.Null(AgentToolArgumentFilter.Validate(new CallToolRequestParams
        {
            Name = "play_move",
            Arguments = new Dictionary<string, JsonElement>
            {
                ["matchHandle"] = JsonValue("match_filter"),
                ["idempotencyKey"] = JsonValue("key"),
                ["expectedTick"] = JsonValue(0),
                ["expectedStateHash"] = JsonValue("hash"),
                ["action"] = JsonValue("continue"),
                ["declaredIntent"] = JsonValue("undeclared"),
            },
        }));

        var missingAll = Assert.IsType<CallToolResult>(
            AgentToolArgumentFilter.Validate(new CallToolRequestParams
            {
                Name = "play_move",
            }));
        var missingAllText = Assert.Single(missingAll.Content.OfType<TextContentBlock>()).Text;
        Assert.True(missingAll.IsError);
        Assert.Contains("missing required argument(s)", missingAllText, StringComparison.Ordinal);
        Assert.Contains("\"action\"", missingAllText, StringComparison.Ordinal);
        Assert.Contains("No match state changed", missingAllText, StringComparison.Ordinal);

        var wrongMove = Assert.IsType<CallToolResult>(
            AgentToolArgumentFilter.Validate(new CallToolRequestParams
            {
                Name = "play_move",
                Arguments = new Dictionary<string, JsonElement>
                {
                    ["matchHandle"] = JsonValue("match_filter"),
                    ["idempotencyKey"] = JsonValue("key"),
                    ["expectedTick"] = JsonValue(0),
                    ["expectedStateHash"] = JsonValue("hash"),
                    ["direction"] = JsonValue("up"),
                },
            }));
        var wrongMoveText = Assert.Single(wrongMove.Content.OfType<TextContentBlock>()).Text;
        Assert.Contains("unexpected argument name(s): \"direction\"", wrongMoveText, StringComparison.Ordinal);
        Assert.Contains("missing required argument(s): \"action\"", wrongMoveText, StringComparison.Ordinal);

        var extraBurst = Assert.IsType<CallToolResult>(
            AgentToolArgumentFilter.Validate(new CallToolRequestParams
            {
                Name = "play_burst",
                Arguments = new Dictionary<string, JsonElement>
                {
                    ["matchHandle"] = JsonValue("match_filter"),
                    ["idempotencyKey"] = JsonValue("key"),
                    ["expectedTick"] = JsonValue(0),
                    ["expectedStateHash"] = JsonValue("hash"),
                    ["initialAction"] = JsonValue("continue"),
                    ["maximumSteps"] = JsonValue(4),
                    ["action"] = JsonValue("continue"),
                },
            }));
        var extraBurstText = Assert.Single(extraBurst.Content.OfType<TextContentBlock>()).Text;
        Assert.Contains("unexpected argument name(s): \"action\"", extraBurstText, StringComparison.Ordinal);
        Assert.DoesNotContain("missing required argument(s)", extraBurstText, StringComparison.Ordinal);
    }

    [Fact]
    public void Tool_argument_filter_names_wrong_json_types_for_every_tool()
    {
        static JsonElement JsonValue(object? value) => JsonSerializer.SerializeToElement(value);

        Assert.Null(AgentToolArgumentFilter.Validate(new CallToolRequestParams
        {
            Name = "start_match",
            Arguments = new Dictionary<string, JsonElement>
            {
                ["modeId"] = JsonValue("classic"),
                ["seedVisibility"] = JsonValue("open"),
                ["gameplaySeed"] = JsonValue("42"),
                ["maximumSteps"] = JsonValue(120),
                ["styleContractId"] = JsonValue(null),
                ["rivalPersonalityId"] = JsonValue(null),
                ["watchEnabled"] = JsonValue(true),
                ["passport"] = JsonValue(null),
                ["actionProfile"] = JsonValue(AgentPassportV4.FourDirectionActionProfile),
            },
        }));

        var numericSeed = Assert.IsType<CallToolResult>(
            AgentToolArgumentFilter.Validate(new CallToolRequestParams
            {
                Name = "start_match",
                Arguments = new Dictionary<string, JsonElement>
                {
                    ["modeId"] = JsonValue("classic"),
                    ["seedVisibility"] = JsonValue("open"),
                    ["gameplaySeed"] = JsonValue(42),
                },
            }));
        var numericSeedText = Assert.Single(numericSeed.Content.OfType<TextContentBlock>()).Text;
        Assert.True(numericSeed.IsError);
        Assert.Contains(
            "wrong argument type(s): \"gameplaySeed\" must be a JSON string or null "
                + "but received a number",
            numericSeedText,
            StringComparison.Ordinal);
        Assert.Contains(
            "Quote a decimal text value, for example \"42\".",
            numericSeedText,
            StringComparison.Ordinal);
        Assert.Contains("No match state changed", numericSeedText, StringComparison.Ordinal);
        Assert.DoesNotContain("missing required", numericSeedText, StringComparison.Ordinal);
        Assert.DoesNotContain("unexpected argument", numericSeedText, StringComparison.Ordinal);

        var missingLesson = Assert.IsType<CallToolResult>(
            AgentToolArgumentFilter.Validate(new CallToolRequestParams
            {
                Name = "start_lesson",
                Arguments = new Dictionary<string, JsonElement>
                {
                    ["lesson"] = JsonValue("first-turn"),
                },
            }));
        var missingLessonText = Assert.Single(missingLesson.Content.OfType<TextContentBlock>()).Text;
        Assert.Contains(
            "unexpected argument name(s): \"lesson\"",
            missingLessonText,
            StringComparison.Ordinal);
        Assert.Contains(
            "missing required argument(s): \"lessonId\"",
            missingLessonText,
            StringComparison.Ordinal);

        var fractionalTick = Assert.IsType<CallToolResult>(
            AgentToolArgumentFilter.Validate(new CallToolRequestParams
            {
                Name = "play_move",
                Arguments = new Dictionary<string, JsonElement>
                {
                    ["matchHandle"] = JsonValue("match_filter"),
                    ["idempotencyKey"] = JsonValue("key"),
                    ["expectedTick"] = JsonValue(1.5),
                    ["expectedStateHash"] = JsonValue("hash"),
                    ["action"] = JsonValue("continue"),
                },
            }));
        Assert.Contains(
            "\"expectedTick\" must be a JSON integer but received a number",
            Assert.Single(fractionalTick.Content.OfType<TextContentBlock>()).Text,
            StringComparison.Ordinal);

        foreach (var readOnlyTool in new[]
        {
            "observe_match",
            "finish_match",
            "get_match_result",
            "get_exhibition_receipt",
            "save_verified_replay",
            "archive_exhibition",
        })
        {
            Assert.Null(AgentToolArgumentFilter.Validate(new CallToolRequestParams
            {
                Name = readOnlyTool,
                Arguments = new Dictionary<string, JsonElement>
                {
                    ["matchHandle"] = JsonValue("match_filter"),
                },
            }));
            var wrongHandle = Assert.IsType<CallToolResult>(
                AgentToolArgumentFilter.Validate(new CallToolRequestParams
                {
                    Name = readOnlyTool,
                    Arguments = new Dictionary<string, JsonElement>
                    {
                        ["handle"] = JsonValue("match"),
                    },
                }));
            var wrongHandleText = Assert.Single(
                wrongHandle.Content.OfType<TextContentBlock>()).Text;
            Assert.Contains(
                $"Invalid arguments for '{readOnlyTool}'",
                wrongHandleText,
                StringComparison.Ordinal);
            Assert.Contains(
                "unexpected argument name(s): \"handle\"",
                wrongHandleText,
                StringComparison.Ordinal);
            Assert.Contains(
                "missing required argument(s): \"matchHandle\"",
                wrongHandleText,
                StringComparison.Ordinal);
            Assert.Contains("No match state changed", wrongHandleText, StringComparison.Ordinal);
        }

        Assert.Null(AgentToolArgumentFilter.Validate(new CallToolRequestParams
        {
            Name = "unknown_tool",
            Arguments = new Dictionary<string, JsonElement>
            {
                ["anything"] = JsonValue(1),
            },
        }));
        Assert.Null(AgentToolArgumentFilter.Validate(new CallToolRequestParams
        {
            Name = "record_passport",
            Arguments = new Dictionary<string, JsonElement>
            {
                ["matchHandle"] = JsonValue("match_filter"),
            },
        }));
        Assert.Null(AgentToolArgumentFilter.Validate(new CallToolRequestParams
        {
            Name = "record_passport",
            Arguments = new Dictionary<string, JsonElement>
            {
                ["receiptHash"] = JsonValue("abc"),
            },
        }));
        var bothPassportSources = Assert.IsType<CallToolResult>(
            AgentToolArgumentFilter.Validate(new CallToolRequestParams
            {
                Name = "record_passport",
                Arguments = new Dictionary<string, JsonElement>
                {
                    ["matchHandle"] = JsonValue("match_filter"),
                    ["unexpected"] = JsonValue("x"),
                },
            }));
        Assert.Contains(
            "unexpected argument name(s): \"unexpected\"",
            Assert.Single(bothPassportSources.Content.OfType<TextContentBlock>()).Text,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Tool_argument_filter_describes_every_rejected_json_value_kind()
    {
        static JsonElement JsonValue(object? value) => JsonSerializer.SerializeToElement(value);

        static Dictionary<string, JsonElement> StartArguments(
            string name,
            JsonElement value)
        {
            var arguments = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["modeId"] = JsonValue("classic"),
                ["seedVisibility"] = JsonValue("open"),
            };
            arguments[name] = value;
            return arguments;
        }

        static string Reject(Dictionary<string, JsonElement> arguments)
        {
            var result = Assert.IsType<CallToolResult>(
                AgentToolArgumentFilter.Validate(new CallToolRequestParams
                {
                    Name = "start_match",
                    Arguments = arguments,
                }));
            Assert.True(result.IsError);
            var text = Assert.Single(result.Content.OfType<TextContentBlock>()).Text;
            Assert.Contains("No match state changed", text, StringComparison.Ordinal);
            return text;
        }

        Assert.Contains(
            "\"watchEnabled\" must be a JSON boolean but received a string",
            Reject(StartArguments("watchEnabled", JsonValue("true"))),
            StringComparison.Ordinal);
        Assert.Contains(
            "\"passport\" must be a JSON object or null but received an array",
            Reject(StartArguments("passport", JsonValue(Enumerable.Range(1, 1)))),
            StringComparison.Ordinal);
        Assert.Contains(
            "\"actionProfile\" must be a JSON string but received null",
            Reject(StartArguments("actionProfile", JsonValue(null))),
            StringComparison.Ordinal);
        Assert.Contains(
            "\"maximumSteps\" must be a JSON integer or null but received a string",
            Reject(StartArguments("maximumSteps", JsonValue("12"))),
            StringComparison.Ordinal);
        Assert.Contains(
            "\"modeId\" must be a JSON string but received a boolean",
            Reject(StartArguments("modeId", JsonValue(true))),
            StringComparison.Ordinal);
        Assert.Contains(
            "\"modeId\" must be a JSON string but received an object",
            Reject(StartArguments("modeId", JsonValue(new { unexpected = 1 }))),
            StringComparison.Ordinal);
        Assert.Contains(
            "\"modeId\" must be a JSON string but received an undefined value",
            Reject(StartArguments("modeId", default)),
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "Quote a decimal text value",
            Reject(StartArguments("modeId", JsonValue(true))),
            StringComparison.Ordinal);

        Assert.Null(AgentToolArgumentFilter.Validate(new CallToolRequestParams
        {
            Name = "start_match",
            Arguments = StartArguments("watchEnabled", JsonValue(false)),
        }));
        Assert.Null(AgentToolArgumentFilter.Validate(new CallToolRequestParams
        {
            Name = "start_match",
            Arguments = StartArguments(
                "passport",
                JsonValue(new { schema = AgentPassportV4.Contract })),
        }));
    }

    // F1 from playtest round 6: an unknown lesson id used to reach the tool and
    // throw, so the host log said the tool crashed while the client received a
    // recoverable sentence. Every argument-shaped miss is now decided before
    // method binding, in the same voice as a wrong name or a wrong JSON type.
    [Fact]
    public void Tool_argument_filter_rejects_out_of_contract_values_before_binding()
    {
        static JsonElement JsonValue(object? value) => JsonSerializer.SerializeToElement(value);

        static string Reject(string tool, Dictionary<string, JsonElement> arguments)
        {
            var result = Assert.IsType<CallToolResult>(
                AgentToolArgumentFilter.Validate(new CallToolRequestParams
                {
                    Name = tool,
                    Arguments = arguments,
                }));
            Assert.True(result.IsError);
            var text = Assert.Single(result.Content.OfType<TextContentBlock>()).Text;
            Assert.Contains("out-of-contract argument value(s)", text, StringComparison.Ordinal);
            Assert.Contains("No match state changed", text, StringComparison.Ordinal);
            Assert.DoesNotContain("wrong argument type(s)", text, StringComparison.Ordinal);
            Assert.DoesNotContain("missing required argument(s)", text, StringComparison.Ordinal);
            Assert.DoesNotContain("unexpected argument name(s)", text, StringComparison.Ordinal);
            return text;
        }

        static void Accept(string tool, Dictionary<string, JsonElement> arguments) =>
            Assert.Null(AgentToolArgumentFilter.Validate(new CallToolRequestParams
            {
                Name = tool,
                Arguments = arguments,
            }));

        static Dictionary<string, JsonElement> Start(
            params (string Name, JsonElement Value)[] overrides)
        {
            var arguments = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["modeId"] = JsonValue("classic"),
                ["seedVisibility"] = JsonValue("open"),
            };
            foreach (var (name, value) in overrides)
            {
                arguments[name] = value;
            }

            return arguments;
        }

        static Dictionary<string, JsonElement> Move(
            params (string Name, JsonElement Value)[] overrides)
        {
            var arguments = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["matchHandle"] = JsonValue("match_filter"),
                ["idempotencyKey"] = JsonValue("key-1"),
                ["expectedTick"] = JsonValue(0),
                ["expectedStateHash"] = JsonValue("b2075ee7"),
                ["action"] = JsonValue("continue"),
            };
            foreach (var (name, value) in overrides)
            {
                arguments[name] = value;
            }

            return arguments;
        }

        var unknownLesson = Reject(
            "start_lesson",
            new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["lessonId"] = JsonValue("not-a-real-lesson"),
            });
        Assert.Contains("\"lessonId\" must be one of ", unknownLesson, StringComparison.Ordinal);
        Assert.Contains(
            "from vibesnake://agent/signal-school but received \"not-a-real-lesson\"",
            unknownLesson,
            StringComparison.Ordinal);
        foreach (var lesson in AgentSignalSchoolCatalog.All)
        {
            Assert.Contains($"\"{lesson.Id}\"", unknownLesson, StringComparison.Ordinal);
            Accept(
                "start_lesson",
                new Dictionary<string, JsonElement>(StringComparer.Ordinal)
                {
                    ["lessonId"] = JsonValue(lesson.Id),
                });
        }

        // The published lists are the live catalogs, so a new entry cannot drift
        // out of the closed set this filter enforces.
        foreach (var style in AgentStyleContractCatalog.All)
        {
            Accept("start_match", Start(("styleContractId", JsonValue(style.Id))));
        }

        foreach (var rival in AiPersonalityCatalog.BuiltIn)
        {
            Accept("start_match", Start(("rivalPersonalityId", JsonValue(rival.Id))));
        }

        Assert.Contains(
            "\"modeId\" must be one of \"classic\", \"vibe\" from vibesnake://agent/modes "
                + "but received \"kart\"",
            Reject("start_match", Start(("modeId", JsonValue("kart")))),
            StringComparison.Ordinal);
        Assert.Contains(
            "\"seedVisibility\" must be one of \"blind\", \"open\"",
            Reject("start_match", Start(("seedVisibility", JsonValue("sideways")))),
            StringComparison.Ordinal);
        Assert.Contains(
            "from vibesnake://agent/styles but received \"unknown-style\"",
            Reject("start_match", Start(("styleContractId", JsonValue("unknown-style")))),
            StringComparison.Ordinal);
        Assert.Contains(
            "from vibesnake://agent/rivals but received \"nobody\"",
            Reject("start_match", Start(("rivalPersonalityId", JsonValue("nobody")))),
            StringComparison.Ordinal);
        Assert.Contains(
            "\"actionProfile\" must be one of \"four-direction-burst-v1\", "
                + "\"four-direction-step-v1\"",
            Reject("start_match", Start(("actionProfile", JsonValue("six-direction-v1")))),
            StringComparison.Ordinal);
        Accept("start_match", Start(("styleContractId", JsonValue(null))));
        Accept("start_match", Start(("rivalPersonalityId", JsonValue(null))));
        Accept(
            "start_match",
            Start(
                ("actionProfile",
                    JsonValue(AgentPassportV4.FourDirectionBurstActionProfile))));

        Assert.Contains(
            "\"gameplaySeed\" must be an unsigned 64-bit decimal string such as \"42\" "
                + "but received \"-1\"",
            Reject("start_match", Start(("gameplaySeed", JsonValue("-1")))),
            StringComparison.Ordinal);
        Reject("start_match", Start(("gameplaySeed", JsonValue("18446744073709551616"))));
        Reject("start_match", Start(("gameplaySeed", JsonValue(" 42"))));
        Accept("start_match", Start(("gameplaySeed", JsonValue("42"))));
        Accept(
            "start_match",
            Start(
                ("gameplaySeed",
                    JsonValue(ulong.MaxValue.ToString(CultureInfo.InvariantCulture)))));
        Accept("start_match", Start(("gameplaySeed", JsonValue(null))));

        Assert.Contains(
            "\"maximumSteps\" must be an integer from 1 through "
                + AgentMatchOptions.MaximumAllowedSteps.ToString(CultureInfo.InvariantCulture)
                + " but received 0",
            Reject("start_match", Start(("maximumSteps", JsonValue(0)))),
            StringComparison.Ordinal);
        Reject(
            "start_match",
            Start(("maximumSteps", JsonValue(AgentMatchOptions.MaximumAllowedSteps + 1))));
        Accept("start_match", Start(("maximumSteps", JsonValue(1))));
        Accept(
            "start_match",
            Start(("maximumSteps", JsonValue(AgentMatchOptions.MaximumAllowedSteps))));

        Assert.Contains(
            "\"action\" must be one of \"continue\", \"down\", \"left\", \"right\", \"up\" "
                + "from vibesnake://agent/rules but received \"sideways\"",
            Reject("play_move", Move(("action", JsonValue("sideways")))),
            StringComparison.Ordinal);
        Assert.Contains(
            "\"declaredIntent\" must be one of ",
            Reject("play_move", Move(("declaredIntent", JsonValue("seek-food")))),
            StringComparison.Ordinal);
        Accept("play_move", Move(("declaredIntent", JsonValue("seek_food"))));
        Accept("play_move", Move(("action", JsonValue("left"))));

        Assert.Contains(
            "\"matchHandle\" must be an opaque match handle returned by start_match or "
                + "start_lesson but received \"nope\"",
            Reject("play_move", Move(("matchHandle", JsonValue("nope")))),
            StringComparison.Ordinal);
        Reject("play_move", Move(("matchHandle", JsonValue("match_bad handle"))));
        Reject("play_move", Move(("idempotencyKey", JsonValue("key with spaces"))));
        Reject(
            "play_move",
            Move(
                ("idempotencyKey",
                    JsonValue(new string(
                        'k',
                        AgentActionRequest.MaximumIdempotencyKeyLength + 1)))));
        Accept(
            "play_move",
            Move(
                ("idempotencyKey",
                    JsonValue(new string(
                        'k',
                        AgentActionRequest.MaximumIdempotencyKeyLength)))));
        Reject("play_move", Move(("expectedTick", JsonValue(-1))));
        Reject("play_move", Move(("expectedStateHash", JsonValue("   "))));
        Reject("play_move", Move(("expectedStateHash", JsonValue(new string('a', 65)))));
        Accept("play_move", Move(("expectedStateHash", JsonValue(new string('a', 64)))));

        var burst = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["matchHandle"] = JsonValue("match_filter"),
            ["idempotencyKey"] = JsonValue("key-1"),
            ["expectedTick"] = JsonValue(0),
            ["expectedStateHash"] = JsonValue("b2075ee7"),
            ["initialAction"] = JsonValue("continue"),
            ["maximumSteps"] = JsonValue(AgentBurstRequest.MaximumBurstSteps + 1),
        };
        Assert.Contains(
            "\"maximumSteps\" must be an integer from 1 through "
                + AgentBurstRequest.MaximumBurstSteps.ToString(CultureInfo.InvariantCulture),
            Reject("play_burst", burst),
            StringComparison.Ordinal);
        burst["maximumSteps"] = JsonValue(AgentBurstRequest.MaximumBurstSteps);
        Accept("play_burst", burst);

        // A very long rejected value is echoed in bounded form.
        var longValue = Reject(
            "start_lesson",
            new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["lessonId"] = JsonValue(new string('z', 400)),
            });
        Assert.Contains(new string('z', 64) + "...", longValue, StringComparison.Ordinal);
        Assert.DoesNotContain(new string('z', 65), longValue, StringComparison.Ordinal);

        // A tool with no optional arguments says so instead of trailing off.
        Assert.Contains(
            "Optional: none.",
            Reject(
                "observe_match",
                new Dictionary<string, JsonElement>(StringComparer.Ordinal)
                {
                    ["matchHandle"] = JsonValue("nope"),
                }),
            StringComparison.Ordinal);

        // Archive and passport identities are bounded non-whitespace text, and
        // record_passport takes exactly one of its two alternative sources.
        Reject(
            "get_exhibition_story",
            new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["receiptHash"] = JsonValue("  "),
            });
        Reject(
            "get_exhibition_story",
            new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["receiptHash"] = JsonValue(new string('a', 129)),
            });
        Accept(
            "get_exhibition_story",
            new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["receiptHash"] = JsonValue(new string('a', 64)),
            });
        Reject(
            "list_exhibitions",
            new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["routeIdentityHash"] = JsonValue(""),
            });
        Accept(
            "list_exhibitions",
            new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["routeIdentityHash"] = JsonValue(null),
            });
        Reject(
            "list_passports",
            new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["agentId"] = JsonValue("\t"),
            });

        var neitherSource = Assert.IsType<CallToolResult>(
            AgentToolArgumentFilter.Validate(new CallToolRequestParams
            {
                Name = "record_passport",
            }));
        Assert.Contains(
            "exactly one of \"matchHandle\", \"receiptHash\" is required",
            Assert.Single(neitherSource.Content.OfType<TextContentBlock>()).Text,
            StringComparison.Ordinal);
        var bothSources = Assert.IsType<CallToolResult>(
            AgentToolArgumentFilter.Validate(new CallToolRequestParams
            {
                Name = "record_passport",
                Arguments = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
                {
                    ["matchHandle"] = JsonValue("match_filter"),
                    ["receiptHash"] = JsonValue(new string('a', 64)),
                },
            }));
        Assert.Contains(
            "exactly one of \"matchHandle\", \"receiptHash\" is required",
            Assert.Single(bothSources.Content.OfType<TextContentBlock>()).Text,
            StringComparison.Ordinal);
        Accept(
            "record_passport",
            new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["matchHandle"] = JsonValue("match_filter"),
                ["receiptHash"] = JsonValue(null),
            });
        Accept(
            "record_passport",
            new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["receiptHash"] = JsonValue(new string('a', 64)),
            });
    }

    [Fact]
    public void Unknown_handle_and_blind_seed_use_the_argument_rejection_voice()
    {
        static JsonElement JsonValue(object? value) => JsonSerializer.SerializeToElement(value);

        static string Reject(
            string tool,
            Dictionary<string, JsonElement> arguments,
            Func<string, bool>? retainedHandle = null)
        {
            var result = Assert.IsType<CallToolResult>(
                AgentToolArgumentFilter.Validate(
                    new CallToolRequestParams
                    {
                        Name = tool,
                        Arguments = arguments,
                    },
                    retainedHandle));
            Assert.True(result.IsError);
            var text = Assert.Single(result.Content.OfType<TextContentBlock>()).Text;
            Assert.Contains($"Invalid arguments for '{tool}'", text, StringComparison.Ordinal);
            Assert.Contains("No match state changed", text, StringComparison.Ordinal);
            Assert.DoesNotContain("An error occurred invoking", text, StringComparison.Ordinal);
            Assert.DoesNotContain("(Parameter", text, StringComparison.Ordinal);
            return text;
        }

        bool NoneRetained(string handle) => false;

        bool OnlyLive(string handle) => handle == "match_live";

        foreach (var tool in new[]
        {
            "observe_match",
            "finish_match",
            "get_match_result",
            "save_verified_replay",
            "get_exhibition_receipt",
            "archive_exhibition",
        })
        {
            var text = Reject(
                tool,
                new Dictionary<string, JsonElement>(StringComparer.Ordinal)
                {
                    ["matchHandle"] = JsonValue("match_nope"),
                },
                NoneRetained);
            Assert.Contains(
                "\"matchHandle\" must name a handle this host process still retains "
                    + "but received \"match_nope\"",
                text,
                StringComparison.Ordinal);
            Assert.Contains(
                "Start a new match; handles die when the host process exits",
                text,
                StringComparison.Ordinal);
            Assert.Contains("Required: \"matchHandle\"", text, StringComparison.Ordinal);
            Assert.Contains("Optional: none", text, StringComparison.Ordinal);
            Assert.Null(AgentToolArgumentFilter.Validate(new CallToolRequestParams
            {
                Name = tool,
                Arguments = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
                {
                    ["matchHandle"] = JsonValue("match_live"),
                },
            }, OnlyLive));
        }

        var burst = Reject(
            "play_burst",
            new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["matchHandle"] = JsonValue("match_nope"),
                ["idempotencyKey"] = JsonValue("key-1"),
                ["expectedTick"] = JsonValue(0),
                ["expectedStateHash"] = JsonValue("b2075ee7"),
                ["initialAction"] = JsonValue("up"),
                ["maximumSteps"] = JsonValue(2),
            },
            NoneRetained);
        Assert.Contains("still retains", burst, StringComparison.Ordinal);
        Assert.DoesNotContain("wrong_action_profile", burst, StringComparison.Ordinal);

        var move = Reject(
            "play_move",
            new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["matchHandle"] = JsonValue("match_nope"),
                ["idempotencyKey"] = JsonValue("key-1"),
                ["expectedTick"] = JsonValue(0),
                ["expectedStateHash"] = JsonValue("b2075ee7"),
                ["action"] = JsonValue("continue"),
            },
            NoneRetained);
        Assert.Contains("still retains", move, StringComparison.Ordinal);

        var passport = Reject(
            "record_passport",
            new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["matchHandle"] = JsonValue("match_nope"),
            },
            NoneRetained);
        Assert.Contains("still retains", passport, StringComparison.Ordinal);
        var bothSources = Reject(
            "record_passport",
            new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["matchHandle"] = JsonValue("match_nope"),
                ["receiptHash"] = JsonValue(new string('a', 64)),
            },
            NoneRetained);
        Assert.Contains("exactly one of", bothSources, StringComparison.Ordinal);
        Assert.DoesNotContain("still retains", bothSources, StringComparison.Ordinal);

        var malformed = Reject(
            "observe_match",
            new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["matchHandle"] = JsonValue("bad"),
            },
            NoneRetained);
        Assert.Contains("out-of-contract argument value(s)", malformed, StringComparison.Ordinal);
        Assert.DoesNotContain("still retains", malformed, StringComparison.Ordinal);

        var blind = Reject(
            "start_match",
            new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["modeId"] = JsonValue("classic"),
                ["seedVisibility"] = JsonValue("blind"),
                ["gameplaySeed"] = JsonValue("42"),
            });
        Assert.Contains(
            "\"gameplaySeed\" must be omitted when seedVisibility is \"blind\" "
                + "but received \"42\"",
            blind,
            StringComparison.Ordinal);
        Assert.Contains(
            "Omit gameplaySeed, or set seedVisibility to \"open\" to choose a seed",
            blind,
            StringComparison.Ordinal);
        Assert.Contains("Required: \"modeId\", \"seedVisibility\"", blind, StringComparison.Ordinal);
        Assert.DoesNotContain("(Parameter 'gameplaySeed')", blind, StringComparison.Ordinal);

        var typedSeed = Reject(
            "start_match",
            new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["modeId"] = JsonValue("classic"),
                ["seedVisibility"] = JsonValue("blind"),
                ["gameplaySeed"] = JsonValue(42),
            });
        Assert.Contains("wrong argument type(s)", typedSeed, StringComparison.Ordinal);
        Assert.DoesNotContain("must be omitted when seedVisibility", typedSeed, StringComparison.Ordinal);

        Assert.Null(AgentToolArgumentFilter.Validate(new CallToolRequestParams
        {
            Name = "start_match",
            Arguments = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["modeId"] = JsonValue("classic"),
                ["seedVisibility"] = JsonValue("blind"),
            },
        }));
        Assert.Null(AgentToolArgumentFilter.Validate(new CallToolRequestParams
        {
            Name = "start_match",
            Arguments = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["modeId"] = JsonValue("classic"),
                ["seedVisibility"] = JsonValue("blind"),
                ["gameplaySeed"] = JsonValue(null),
            },
        }));
        Assert.Null(AgentToolArgumentFilter.Validate(new CallToolRequestParams
        {
            Name = "start_match",
            Arguments = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["modeId"] = JsonValue("classic"),
                ["seedVisibility"] = JsonValue("open"),
                ["gameplaySeed"] = JsonValue("42"),
            },
        }));
    }

    [Fact]
    public void Resources_publish_closed_rules_official_modes_and_playbook()
    {
        using var rules = JsonDocument.Parse(AgentResources.GetRules());
        using var modes = JsonDocument.Parse(AgentResources.GetModes());
        using var identity = JsonDocument.Parse(AgentResources.GetIdentity());
        var playbook = AgentResources.GetPlaybook();

        Assert.Equal(
            "vibesnake-agent-rules-resource-v22",
            rules.RootElement.GetProperty("contract").GetString());
        Assert.Equal(
            "vibesnake-agent-modes-resource-v2",
            modes.RootElement.GetProperty("contract").GetString());
        var archive = rules.RootElement.GetProperty("archive");
        Assert.Equal(
            AgentExhibitionArchiveV2.Contract,
            archive.GetProperty("contract").GetString());
        Assert.Equal(
            AgentArchivedExhibitionV2.Contract,
            archive.GetProperty("entry_contract").GetString());
        Assert.Equal(
            AgentExhibitionArchiveStatusV2.Contract,
            archive.GetProperty("status_contract").GetString());
        Assert.Equal(
            AgentArchivedExhibitionIndexEntryV3.Contract,
            archive.GetProperty("index_entry_contract").GetString());
        Assert.Equal(
            AgentExhibitionArchiveListingV1.Contract,
            archive.GetProperty("listing_contract").GetString());
        Assert.Equal(
            AgentExhibitionForgetStatusV1.Contract,
            archive.GetProperty("forget_contract").GetString());
        Assert.Equal(
            AgentExhibitionArchiveIndexV3.Contract,
            archive.GetProperty("index_contract").GetString());
        Assert.Equal(
            AgentExhibitionArchiveDropV1.Contract,
            archive.GetProperty("drop_contract").GetString());
        Assert.Equal(
            ["archive_exhibition", "list_exhibitions", "forget_exhibition"],
            archive.GetProperty("tools").EnumerateArray()
                .Select(value => value.GetString() ?? string.Empty)
                .ToArray());
        Assert.Equal(
            AgentExhibitionArchiveV2.CurrentSchemaVersion,
            archive.GetProperty("schema_version").GetInt32());
        Assert.Equal(
            AgentExhibitionArchiveV2.LegacySchemaVersion,
            archive.GetProperty("migrates_from_schema_version").GetInt32());
        Assert.Equal(
            AgentExhibitionArchiveV2.MaximumEntries,
            archive.GetProperty("capacity").GetInt32());
        Assert.Equal(
            AgentExhibitionArchiveV2.MaximumBytes,
            archive.GetProperty("maximum_bytes").GetInt32());
        Assert.Equal(
            Enum.GetValues<AgentExhibitionArchiveCode>().Length,
            archive.GetProperty("archive_codes").GetArrayLength());
        Assert.Equal(
            Enum.GetValues<AgentExhibitionForgetCode>().Length,
            archive.GetProperty("forget_codes").GetArrayLength());
        Assert.Contains(
            "lossless by construction",
            archive.GetProperty("migration").GetString(),
            StringComparison.Ordinal);
        Assert.Contains(
            "without writing to it",
            archive.GetProperty("listing").GetString(),
            StringComparison.Ordinal);
        Assert.Contains(
            "bytes_used",
            archive.GetProperty("capacity_rule").GetString(),
            StringComparison.Ordinal);
        Assert.Contains(
            "save_verified_replay must already have written every lane",
            archive.GetProperty("prerequisites").GetString(),
            StringComparison.Ordinal);
        Assert.Contains(
            "outside the supported player Persistence assembly",
            archive.GetProperty("boundary").GetString(),
            StringComparison.Ordinal);
        var passports = rules.RootElement.GetProperty("passport");
        Assert.Equal(
            AgentPassportDocumentV1.Contract,
            passports.GetProperty("contract").GetString());
        Assert.Equal(
            AgentPassportRecordV1.Contract,
            passports.GetProperty("record_contract").GetString());
        Assert.Equal(
            AgentPassportWriteStatusV1.Contract,
            passports.GetProperty("status_contract").GetString());
        Assert.Equal(
            AgentPassportListingV1.Contract,
            passports.GetProperty("listing_contract").GetString());
        Assert.Equal(
            AgentPassportForgetStatusV1.Contract,
            passports.GetProperty("forget_contract").GetString());
        Assert.Equal(
            AgentPassportIndexV1.Contract,
            passports.GetProperty("index_contract").GetString());
        Assert.Equal(
            AgentPassportIndexEntryV1.Contract,
            passports.GetProperty("index_entry_contract").GetString());
        Assert.Equal(
            AgentPassportDropV1.Contract,
            passports.GetProperty("drop_contract").GetString());
        Assert.Equal(
            ["record_passport", "list_passports", "forget_passport"],
            passports.GetProperty("tools").EnumerateArray()
                .Select(value => value.GetString() ?? string.Empty)
                .ToArray());
        Assert.Equal(
            AgentPassportDocumentV1.CurrentSchemaVersion,
            passports.GetProperty("schema_version").GetInt32());
        Assert.Equal(
            AgentPassportDocumentV1.MaximumRecords,
            passports.GetProperty("capacity").GetInt32());
        Assert.Equal(
            AgentPassportDocumentV1.MaximumRecordedReceiptsPerAgent,
            passports.GetProperty("maximum_receipts_per_agent").GetInt32());
        Assert.Equal(
            AgentPassportDocumentV1.MaximumBytes,
            passports.GetProperty("maximum_bytes").GetInt32());
        Assert.Equal(
            Enum.GetValues<AgentPassportWriteCode>().Length,
            passports.GetProperty("write_codes").GetArrayLength());
        Assert.Equal(
            Enum.GetValues<AgentPassportForgetCode>().Length,
            passports.GetProperty("forget_codes").GetArrayLength());
        Assert.Equal(
            AgentPassportMilestoneV1.All.Count,
            passports.GetProperty("milestones").GetArrayLength());
        Assert.Contains(
            "without writing to it",
            passports.GetProperty("listing").GetString(),
            StringComparison.Ordinal);
        Assert.Contains(
            "stores no display name",
            passports.GetProperty("boundary").GetString(),
            StringComparison.Ordinal);
        var story = rules.RootElement.GetProperty("story");
        Assert.Equal(
            AgentExhibitionStoryV1.Contract,
            story.GetProperty("contract").GetString());
        Assert.Equal(
            AgentExhibitionStoryReportV1.Contract,
            story.GetProperty("report_contract").GetString());
        Assert.Equal(
            AgentExhibitionStoryCursorV1.Contract,
            story.GetProperty("cursor_contract").GetString());
        Assert.Equal("get_exhibition_story", story.GetProperty("tool").GetString());
        Assert.Equal(
            Enum.GetValues<AgentExhibitionStoryRefuse>().Length,
            story.GetProperty("refuse_codes").GetArrayLength());
        Assert.Equal(
            Enum.GetValues<AgentHighlightKind>().Length,
            story.GetProperty("highlight_kinds").GetArrayLength());
        Assert.Contains(
            "StyleThresholdFirst",
            story.GetProperty("first_crossing").GetString(),
            StringComparison.Ordinal);
        Assert.Contains(
            "cut, not an interpolation",
            story.GetProperty("pacing").GetString(),
            StringComparison.Ordinal);
        Assert.Contains(
            "never writes",
            story.GetProperty("boundary").GetString(),
            StringComparison.Ordinal);
        var qualification = rules.RootElement.GetProperty("qualification");
        Assert.Equal(
            AgentQualificationReportV1.Contract,
            qualification.GetProperty("contract").GetString());
        Assert.Equal("get_qualification_report", qualification.GetProperty("tool").GetString());
        Assert.Equal(
            Enum.GetValues<AgentQualificationClass>().Length,
            qualification.GetProperty("classes").GetArrayLength());
        Assert.Contains(
            "never mix",
            qualification.GetProperty("standings").GetString(),
            StringComparison.Ordinal);
        using var qualificationResource = JsonDocument.Parse(AgentResources.GetQualification());
        Assert.Equal(
            "vibesnake-agent-qualification-resource-v1",
            qualificationResource.RootElement.GetProperty("contract").GetString());
        Assert.Equal(
            8,
            qualificationResource.RootElement.GetProperty("manifest")
                .GetProperty("divisions")
                .GetArrayLength());
        Assert.Contains(
            "quarantined beside the archive rather than repaired",
            archive.GetProperty("integrity").GetString(),
            StringComparison.Ordinal);
        var lifecycleSemantics = rules.RootElement.GetProperty("lifecycle_semantics");
        Assert.Contains(
            "never describes the snake",
            lifecycleSemantics.GetProperty("lifecycle").GetString(),
            StringComparison.Ordinal);
        Assert.Contains(
            "run_status running",
            lifecycleSemantics.GetProperty("run_status").GetString(),
            StringComparison.Ordinal);
        Assert.Contains(
            "never merged",
            lifecycleSemantics.GetProperty("pairing").GetString(),
            StringComparison.Ordinal);
        Assert.Contains(
            "Satisfying requirements never ends a match",
            lifecycleSemantics.GetProperty("is_action_awaited").GetString(),
            StringComparison.Ordinal);
        Assert.Contains(
            "not a grade",
            lifecycleSemantics.GetProperty("requirement_satisfied").GetString(),
            StringComparison.Ordinal);
        Assert.Contains(
            "may keep playing instead",
            lifecycleSemantics.GetProperty("recommended_next_tool").GetString(),
            StringComparison.Ordinal);
        var argumentBinding = rules.RootElement.GetProperty("argument_binding").GetString();
        Assert.Contains("wrong-typed", argumentBinding, StringComparison.Ordinal);
        Assert.Contains("quoted decimal string", argumentBinding, StringComparison.Ordinal);
        Assert.Contains("change no match state", argumentBinding, StringComparison.Ordinal);
        Assert.Contains(
            "handle this host process does not retain",
            argumentBinding,
            StringComparison.Ordinal);
        Assert.Contains(
            "caller-selected seed on a blind match",
            argumentBinding,
            StringComparison.Ordinal);
        Assert.Contains(
            "handles die when the host process exits",
            argumentBinding,
            StringComparison.Ordinal);
        Assert.Contains(
            "remain separate errors",
            argumentBinding,
            StringComparison.Ordinal);
        Assert.Contains(
            "whole seconds until the oldest idle lease",
            argumentBinding,
            StringComparison.Ordinal);
        Assert.Contains(
            "cannot list a handle the client has lost",
            argumentBinding,
            StringComparison.Ordinal);
        Assert.Contains(
            "whole seconds until the oldest idle lease",
            rules.RootElement.GetProperty("idle_reclamation").GetString(),
            StringComparison.Ordinal);
        Assert.Equal(
            AgentObservationV5.Contract,
            rules.RootElement.GetProperty("observation_schema").GetString());
        Assert.Equal(
            AgentPassportV4.SymbolicStepObservationProfile,
            rules.RootElement.GetProperty("observation_profile").GetString());
        Assert.Equal(
            AgentPassportV4.Contract,
            rules.RootElement.GetProperty("passport_schema").GetString());
        Assert.Equal(
            AgentMatchResultV5.Contract,
            rules.RootElement.GetProperty("result_schema").GetString());
        Assert.Equal(
            "vibesnake://agent/identity",
            rules.RootElement.GetProperty("identity_resource").GetString());
        Assert.Equal(
            AgentMatchOptions.MaximumAllowedSteps,
            rules.RootElement.GetProperty("maximum_steps").GetInt32());
        Assert.Equal(
            ["continue", "up", "right", "down", "left"],
            rules.RootElement.GetProperty("actions")
                .EnumerateArray()
                .Select(value => value.GetString()!)
                .ToArray());
        Assert.Equal(
            [
                AgentPassportV4.FourDirectionActionProfile,
                AgentPassportV4.FourDirectionBurstActionProfile,
            ],
            rules.RootElement.GetProperty("action_profiles")
                .EnumerateArray()
                .Select(value => value.GetString()!)
                .ToArray());
        Assert.Equal(
            AgentBurstRequest.MaximumBurstSteps,
            rules.RootElement.GetProperty("burst").GetProperty("maximum_steps").GetInt32());
        var viewer = rules.RootElement.GetProperty("viewer");
        Assert.Equal(
            AgentViewerFrameV9.Contract,
            viewer.GetProperty("frame_contract").GetString());
        Assert.Equal(
            ["initial", "step", "burst", "finish"],
            viewer.GetProperty("operations")
                .EnumerateArray()
                .Select(value => value.GetString()!)
                .ToArray());
        Assert.True(viewer.GetProperty("exact_steps_advanced").GetBoolean());
        Assert.True(viewer.GetProperty("pre_mutation_tick_and_state_hash").GetBoolean());
        Assert.True(viewer.GetProperty("burst_stop_reason_and_event").GetBoolean());
        Assert.True(viewer.GetProperty("monotonic_sequence").GetBoolean());
        Assert.Equal(
            AgentSessionRegistry.LiveMatchIdleLeaseMinutes,
            rules.RootElement.GetProperty("live_match_idle_lease_minutes").GetInt32());
        Assert.Equal(
            ["undeclared", "seek_food", "seek_power", "preserve_space", "take_risk", "recover"],
            rules.RootElement.GetProperty("public_intents")
                .EnumerateArray()
                .Select(value => value.GetString()!)
                .ToArray());
        using var styles = JsonDocument.Parse(AgentResources.GetStyles());
        using var school = JsonDocument.Parse(AgentResources.GetSignalSchool());
        using var rivals = JsonDocument.Parse(AgentResources.GetRivals());
        Assert.Equal(2, modes.RootElement.GetProperty("modes").GetArrayLength());
        Assert.Equal(
            AgentStyleContractCatalog.All.Count,
            styles.RootElement.GetProperty("styles").GetArrayLength());
        Assert.Equal(
            "vibesnake-agent-style-catalog-v4",
            styles.RootElement.GetProperty("contract").GetString());
        Assert.Equal(
            AgentStyleProgressV4.Contract,
            styles.RootElement.GetProperty("progress_schema").GetString());
        Assert.Equal(
            AgentStyleOutcomeV3.Contract,
            styles.RootElement.GetProperty("outcome_schema").GetString());
        Assert.Contains(
            "unreachable_under_step_cap",
            styles.RootElement.GetProperty("semantics").GetProperty("feasibility").GetString()!,
            StringComparison.Ordinal);
        var publishedStyles = styles.RootElement.GetProperty("styles").EnumerateArray().ToArray();
        Assert.Equal(
            AgentStyleContractCatalog.All.Select(value => value.Id),
            publishedStyles.Select(value => value.GetProperty("id").GetString()!));
        Assert.All(publishedStyles, style =>
        {
            Assert.Equal(
                AgentStyleContractCatalog.EvaluationPolicyId,
                style.GetProperty("evaluation_policy_id").GetString());
            Assert.Equal(2, style.GetProperty("criteria").GetArrayLength());
            Assert.All(
                style.GetProperty("criteria").EnumerateArray(),
                criterion => Assert.Equal(
                    "at_least",
                    criterion.GetProperty("comparator").GetString()));
        });
        Assert.Contains(
            "rules-advanced-step facts",
            styles.RootElement.GetProperty("semantics").GetProperty("live").GetString(),
            StringComparison.Ordinal);
        Assert.Contains(
            "verified replay",
            styles.RootElement.GetProperty("semantics").GetProperty("terminal").GetString(),
            StringComparison.Ordinal);
        Assert.Contains(
            "ThresholdReached",
            styles.RootElement.GetProperty("semantics").GetProperty("interpretation").GetString(),
            StringComparison.Ordinal);
        Assert.Equal(
            AgentSignalSchoolCatalog.All.Count,
            school.RootElement.GetProperty("lessons").GetArrayLength());
        Assert.Equal(8, AgentSignalSchoolCatalog.All.Count);
        Assert.Equal(
            "vibesnake-agent-signal-school-v4",
            school.RootElement.GetProperty("contract").GetString());
        Assert.Equal(
            AgentSignalSchoolCatalog.EvaluationPolicyId,
            school.RootElement.GetProperty("evaluation_policy").GetString());
        Assert.Equal(
            AgentSignalSchoolCatalog.MaximumAttemptWitnesses,
            school.RootElement.GetProperty("maximum_attempt_witnesses").GetInt32());
        Assert.Equal(
            AgentLessonProgressV3.Contract,
            school.RootElement.GetProperty("progress_schema").GetString());
        Assert.Equal(
            AgentLessonProgressDeltaV2.Contract,
            school.RootElement.GetProperty("delta_schema").GetString());
        Assert.Equal(
            AgentLessonOutcomeV3.Contract,
            school.RootElement.GetProperty("outcome_schema").GetString());
        Assert.Equal(
            AgentLessonRetryDescriptorV1.Contract,
            school.RootElement.GetProperty("retry_schema").GetString());
        var publishedLessons = school.RootElement.GetProperty("lessons")
            .EnumerateArray()
            .ToArray();
        Assert.Equal(
            [
                "first-turn",
                "wrap-line",
                "hunger-route",
                "exit-route",
                "power-route",
                "recover-route",
                "combo-route",
                "death-read",
            ],
            publishedLessons.Select(value => value.GetProperty("id").GetString()!).ToArray());
        Assert.All(publishedLessons, lesson =>
        {
            Assert.False(string.IsNullOrWhiteSpace(lesson.GetProperty("instruction").GetString()));
            var requirements = lesson.GetProperty("requirements").EnumerateArray().ToArray();
            Assert.Equal(2, requirements.Length);
            Assert.Equal(
                requirements.Length,
                requirements.Select(value => value.GetProperty("id").GetString())
                    .Distinct(StringComparer.Ordinal)
                    .Count());
            Assert.All(requirements, requirement =>
            {
                var source = requirement.GetProperty("evidence_source").GetString();
                Assert.True(source is "replay_trace" or "attempt_witness");
            });
        });
        Assert.Contains(
            publishedLessons[0].GetProperty("requirements").EnumerateArray(),
            requirement => requirement.GetProperty("evidence_source").GetString()
                == "attempt_witness");
        Assert.Equal(
            AiPersonalityCatalog.BuiltIn.Count,
            rivals.RootElement.GetProperty("rivals").GetArrayLength());
        Assert.Equal(
            "vibesnake-agent-identity-resource-v3",
            identity.RootElement.GetProperty("contract").GetString());
        Assert.Equal(
            AgentPassportV4.Contract,
            identity.RootElement.GetProperty("passport_schema").GetString());
        Assert.Equal(
            CosmeticSetCatalog.Sets.Select(value => value.Id).ToArray(),
            identity.RootElement.GetProperty("avatars")
                .EnumerateArray()
                .Select(value => value.GetProperty("id").GetString()!)
                .ToArray());
        Assert.Equal(
            AgentAccentCatalog.All.Select(value => value.Id).ToArray(),
            identity.RootElement.GetProperty("accents")
                .EnumerateArray()
                .Select(value => value.GetProperty("id").GetString()!)
                .ToArray());
        Assert.Equal(
            StationIdentityCatalog.All.Select(value => value.Id).ToArray(),
            identity.RootElement.GetProperty("stations")
                .EnumerateArray()
                .Select(value => value.GetProperty("id").GetString()!)
                .ToArray());
        var identitySemantics = identity.RootElement.GetProperty("semantics");
        Assert.Contains(
            "not authenticated",
            identitySemantics.GetProperty("declaration").GetString(),
            StringComparison.Ordinal);
        Assert.Contains(
            "presentation-only",
            identitySemantics.GetProperty("presentation").GetString(),
            StringComparison.Ordinal);
        Assert.Contains(
            "independent",
            identitySemantics.GetProperty("independence").GetString(),
            StringComparison.Ordinal);
        Assert.Contains(
            "not approval",
            identitySemantics.GetProperty("station_boundary").GetString(),
            StringComparison.Ordinal);
        Assert.Contains(
            "never writes a display name",
            identitySemantics.GetProperty("persistence").GetString(),
            StringComparison.Ordinal);
        Assert.Contains("start_match", playbook, StringComparison.Ordinal);
        Assert.Contains("start_lesson", playbook, StringComparison.Ordinal);
        Assert.Contains("play_burst", playbook, StringComparison.Ordinal);
        Assert.Contains("recommended_next_tool", playbook, StringComparison.Ordinal);
        Assert.Contains("wrong_action_profile", playbook, StringComparison.Ordinal);
        Assert.Contains(
            "handles die when the host process exits",
            playbook,
            StringComparison.Ordinal);
        Assert.Contains("Omit `gameplaySeed` for a blind match", playbook, StringComparison.Ordinal);
        Assert.Contains(
            "cannot list a lost handle",
            playbook,
            StringComparison.Ordinal);
        Assert.Contains(
            "wrong_action_profile rejection names the match action_profile",
            rules.RootElement.GetProperty("action_semantics").GetString(),
            StringComparison.Ordinal);
        Assert.Contains("save_verified_replay", playbook, StringComparison.Ordinal);
        Assert.Contains("record_passport", playbook, StringComparison.Ordinal);
        Assert.Contains("get_exhibition_story", playbook, StringComparison.Ordinal);
        Assert.Contains("get_qualification_report", playbook, StringComparison.Ordinal);
        Assert.Contains("vibesnake://agent/identity", playbook, StringComparison.Ordinal);
        var lessonSemantics = school.RootElement.GetProperty("evidence_semantics");
        Assert.Contains(
            "verified replay",
            lessonSemantics.GetProperty("replay").GetString(),
            StringComparison.Ordinal);
        Assert.Contains(
            "distinct from replay schema 1",
            lessonSemantics.GetProperty("attempts").GetString(),
            StringComparison.Ordinal);
        Assert.Contains(
            "fresh session",
            lessonSemantics.GetProperty("failed_closed").GetString(),
            StringComparison.Ordinal);
        Assert.Contains(
            "reached target omits retry guidance",
            lessonSemantics.GetProperty("terminal").GetString(),
            StringComparison.Ordinal);
        Assert.Contains(
            "integer count",
            school.RootElement.GetProperty("practice_semantics").GetString(),
            StringComparison.Ordinal);
        var interactionAccounting = school.RootElement.GetProperty("interaction_accounting");
        Assert.Equal(
            "mcp-tool-arguments-and-structured-response-json-v1",
            interactionAccounting.GetProperty("policy").GetString());
        Assert.Contains(
            "play_move and play_burst",
            interactionAccounting.GetProperty("action_calls").GetString(),
            StringComparison.Ordinal);
        Assert.Equal(
            [
                "mcp_or_json_rpc_framing",
                "logs_or_stderr",
                "viewer_traffic",
                "token_estimates",
            ],
            interactionAccounting.GetProperty("excluded")
                .EnumerateArray()
                .Select(value => value.GetString()!)
                .ToArray());
        var qualificationEvidence = school.RootElement.GetProperty("qualification_evidence");
        Assert.Equal(
            "measured",
            qualificationEvidence.GetProperty("status").GetString());
        Assert.Equal(
            ["start_lesson", "play_move", "play_burst", "finish_match"],
            qualificationEvidence.GetProperty("included_calls")
                .EnumerateArray()
                .Select(value => value.GetString()!)
                .ToArray());
        Assert.Contains(
            "observation-derived maximumSteps between 1 and 16",
            qualificationEvidence.GetProperty("burst_measurement").GetString(),
            StringComparison.Ordinal);
        Assert.Contains(
            "at least six of eight lessons must use fewer",
            qualificationEvidence.GetProperty("regression_policy").GetString(),
            StringComparison.Ordinal);
        Assert.Contains(
            "only required arguments",
            qualificationEvidence.GetProperty("request_policy").GetString(),
            StringComparison.Ordinal);
        Assert.Contains(
            "match_route-{lesson_id}",
            qualificationEvidence.GetProperty("fixture_policy").GetString(),
            StringComparison.Ordinal);
        Assert.Equal(
            ["lesson_id", "action_profile"],
            qualificationEvidence.GetProperty("dimensions")
                .EnumerateArray()
                .Select(value => value.GetString()!)
                .ToArray());
        Assert.Equal(
            [
                "action_calls",
                "request_utf8_bytes",
                "response_utf8_bytes",
                "total_utf8_bytes",
            ],
            qualificationEvidence.GetProperty("measures")
                .EnumerateArray()
                .Select(value => value.GetString()!)
                .ToArray());
        var qualificationObservations = qualificationEvidence.GetProperty("observations")
            .EnumerateArray()
            .ToArray();
        Assert.Equal(16, qualificationObservations.Length);
        Assert.Equal(
            AgentSignalSchoolCatalog.All.SelectMany(lesson => new[]
            {
                $"{lesson.Id}/{AgentPassportV4.FourDirectionActionProfile}",
                $"{lesson.Id}/{AgentPassportV4.FourDirectionBurstActionProfile}",
            }),
            qualificationObservations.Select(value =>
                $"{value.GetProperty("lesson_id").GetString()}/{value.GetProperty("action_profile").GetString()}"));
        Assert.All(qualificationObservations, value => Assert.Equal(
            value.GetProperty("request_utf8_bytes").GetInt32()
                + value.GetProperty("response_utf8_bytes").GetInt32(),
            value.GetProperty("total_utf8_bytes").GetInt32()));
        var replayContract = rules.RootElement.GetProperty("replay").GetString();
        Assert.Contains("verified lane result", replayContract, StringComparison.Ordinal);
        Assert.Contains("other nonterminal early finishes report aborted", replayContract, StringComparison.Ordinal);
        Assert.Contains("not match grades", replayContract, StringComparison.Ordinal);
        Assert.Contains("Failed-closed", replayContract, StringComparison.Ordinal);
        Assert.DoesNotContain("replay receipt", replayContract, StringComparison.Ordinal);
        Assert.Contains("finalize a completed lesson", playbook, StringComparison.Ordinal);
        Assert.Contains("aborted early finish", playbook, StringComparison.Ordinal);
        Assert.Contains("Confirm that finalization returned a verified result", playbook, StringComparison.Ordinal);
        Assert.Contains("canonical accepted-step history", AgentViewerServer.ViewerRetentionPolicy, StringComparison.Ordinal);
        Assert.Contains("bounded attempt evidence", AgentViewerServer.ViewerRetentionPolicy, StringComparison.Ordinal);
        Assert.DoesNotContain("chain of thought", AgentResources.GetRules(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Host_paths_match_each_Godot_platform_layout()
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "agent-host-path"));

        var windows = AgentHostDataPaths.ResolveGodotUserDataRoot(
            root,
            AgentHostPlatform.Windows);
        var mac = AgentHostDataPaths.ResolveGodotUserDataRoot(
            root,
            AgentHostPlatform.MacOS);
        var linux = AgentHostDataPaths.ResolveGodotUserDataRoot(
            root,
            AgentHostPlatform.Linux);

        Assert.EndsWith(
            Path.Combine("Godot", "app_userdata", "Vibe Snake"),
            windows,
            StringComparison.Ordinal);
        Assert.Equal(windows, mac);
        Assert.EndsWith(
            Path.Combine("godot", "app_userdata", "Vibe Snake"),
            linux,
            StringComparison.Ordinal);
        Assert.True(Path.IsPathFullyQualified(AgentHostDataPaths.ResolveGodotUserDataRoot()));
        Assert.Throws<InvalidOperationException>(() =>
            AgentHostDataPaths.ResolveGodotUserDataRoot("relative", AgentHostPlatform.Linux));
        Assert.Throws<InvalidOperationException>(() =>
            AgentHostDataPaths.ResolveGodotUserDataRoot(" ", AgentHostPlatform.Linux));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AgentHostDataPaths.ResolveGodotUserDataRoot(root, (AgentHostPlatform)255));
    }

    [Fact]
    public void Isolated_user_data_override_stays_outside_the_host_package()
    {
        using var temporary = new AgentHostTemporaryDirectory();
        var isolated = Path.Combine(temporary.Path, "user-data");
        var package = Path.Combine(temporary.Path, "package");
        var nested = Path.Combine(package, "nested");
        Directory.CreateDirectory(isolated);
        Directory.CreateDirectory(nested);

        Assert.Equal(
            Path.GetFullPath(isolated),
            AgentHostDataPaths.ResolveUserDataRoot(isolated, package));
        Assert.Equal(
            AgentHostDataPaths.ResolveGodotUserDataRoot(),
            AgentHostDataPaths.ResolveUserDataRoot(null, package));
        Assert.Equal(
            AgentHostDataPaths.ResolveGodotUserDataRoot(),
            AgentHostDataPaths.ResolveUserDataRoot(" ", package));
        Assert.Throws<InvalidOperationException>(() =>
            AgentHostDataPaths.ResolveUserDataRoot("relative", package));
        Assert.Throws<InvalidOperationException>(() =>
            AgentHostDataPaths.ResolveUserDataRoot(
                Path.Combine(temporary.Path, "missing"),
                package));
        Assert.Throws<InvalidOperationException>(() =>
            AgentHostDataPaths.ResolveUserDataRoot(package, package));
        Assert.Throws<InvalidOperationException>(() =>
            AgentHostDataPaths.ResolveUserDataRoot(nested, package));
    }

    [Fact]
    public async Task Invalid_user_data_root_is_a_one_line_configuration_error()
    {
        var assembly = ResolveHostAssemblyForChildProcess();
        Assert.True(File.Exists(assembly));
        var missingDirectory = Path.Combine(
            Path.GetPathRoot(assembly) ?? "/",
            "nonexistent",
            "dir",
            "x");
        var cases = new (string Value, string Message)[]
        {
            ("relative/path",
                "VIBESNAKE_AGENT_USER_DATA_ROOT must be a fully qualified directory."),
            (missingDirectory,
                "VIBESNAKE_AGENT_USER_DATA_ROOT must be an existing directory."),
        };

        // Exercise Program.Main in-process for deterministic coverage of its exit-code-2
        // configuration guard without launching Coverlet-instrumented child assemblies.
        var previousRoot = Environment.GetEnvironmentVariable(
            AgentHostDataPaths.UserDataRootEnvironmentVariable);
        var originalError = Console.Error;
        try
        {
            foreach (var (value, message) in cases)
            {
                Environment.SetEnvironmentVariable(
                    AgentHostDataPaths.UserDataRootEnvironmentVariable,
                    value);
                using var capturedError = new StringWriter();
                Console.SetError(capturedError);
                var exitCode = await Program.Main([]);
                Assert.Equal(2, exitCode);
                Assert.Equal(message + Environment.NewLine, capturedError.ToString());
            }
        }
        finally
        {
            Console.SetError(originalError);
            Environment.SetEnvironmentVariable(
                AgentHostDataPaths.UserDataRootEnvironmentVariable,
                previousRoot);
        }

        foreach (var (value, message) in cases)
        {
            using var process = new Process();
            process.StartInfo = new ProcessStartInfo
            {
                FileName = "dotnet",
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };
            process.StartInfo.ArgumentList.Add(assembly);
            process.StartInfo.Environment[AgentHostDataPaths.UserDataRootEnvironmentVariable] = value;
            process.StartInfo.Environment["DOTNET_NOLOGO"] = "1";
            Assert.True(process.Start());
            var stderr = process.StandardError.ReadToEnd();
            var stdout = process.StandardOutput.ReadToEnd();
            Assert.True(process.WaitForExit(TimeSpan.FromSeconds(20)));
            Assert.Equal(2, process.ExitCode);
            Assert.Equal(message + Environment.NewLine, stderr);
            Assert.Equal(string.Empty, stdout);
            Assert.DoesNotContain("Unhandled exception", stderr, StringComparison.Ordinal);
            Assert.DoesNotContain("at VibeSnake", stderr, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Signal_school_publishes_exact_canonical_route_interaction_evidence()
    {
        using var temporary = new AgentHostTemporaryDirectory();
        var measured = AgentSignalSchoolCatalog.All
            .SelectMany(definition => new[]
            {
                MeasureQualificationRoute(
                    definition,
                    AgentPassportV4.FourDirectionActionProfile,
                    temporary.Path),
                MeasureQualificationRoute(
                    definition,
                    AgentPassportV4.FourDirectionBurstActionProfile,
                    temporary.Path),
            })
            .ToArray();
        using var school = JsonDocument.Parse(AgentResources.GetSignalSchool());
        var evidence = school.RootElement.GetProperty("qualification_evidence");
        var observations = evidence.GetProperty("observations");

        Assert.Equal(16, measured.Length);
        Assert.All(measured, value =>
        {
            Assert.Equal(
                AgentLessonRouteDriver.DriveSession(
                    AgentSignalSchoolCatalog.Get(value.LessonId),
                    value.ActionProfile).Calls.Count,
                value.ActionCalls);
            Assert.True(value.ActionCalls > 0);
            Assert.True(value.RequestUtf8Bytes > 0);
            Assert.True(value.ResponseUtf8Bytes > 0);
            Assert.Equal(
                value.RequestUtf8Bytes + value.ResponseUtf8Bytes,
                value.TotalUtf8Bytes);
        });
        var actionCallsByLesson = measured
            .GroupBy(value => value.LessonId, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.ToDictionary(
                    value => value.ActionProfile,
                    value => value.ActionCalls,
                    StringComparer.Ordinal),
                StringComparer.Ordinal);
        Assert.All(actionCallsByLesson.Values, actionCalls => Assert.True(
            actionCalls[AgentPassportV4.FourDirectionBurstActionProfile]
                <= actionCalls[AgentPassportV4.FourDirectionActionProfile]));
        Assert.True(actionCallsByLesson.Values.Count(actionCalls =>
            actionCalls[AgentPassportV4.FourDirectionBurstActionProfile]
                < actionCalls[AgentPassportV4.FourDirectionActionProfile]) >= 6);
        Assert.Equal("measured", evidence.GetProperty("status").GetString());
        var measuredElement = JsonSerializer.SerializeToElement(
            measured,
            Program.CreateSerializerOptions());
        Assert.True(
            JsonElement.DeepEquals(measuredElement, observations),
            measuredElement.GetRawText());
    }

    [Fact]
    public void Host_builder_uses_strict_snake_case_protocol_serialization()
    {
        using var temporary = new AgentHostTemporaryDirectory();
        var options = Program.CreateSerializerOptions();
        var json = JsonSerializer.Serialize(
            new AgentMatchResultStatusV5(
                AgentMatchResultStatusV5.Contract,
                "match_test",
                IsAvailable: false,
                Result: null),
            options);

        Assert.Contains("\"match_handle\"", json, StringComparison.Ordinal);
        Assert.Contains("\"is_available\"", json, StringComparison.Ordinal);
        var styleSession = new AgentMatchSession(new AgentMatchOptions(
            "style-wire",
            RunModeCatalog.ClassicId,
            RunModeCatalog.CurrentModeVersion,
            1UL,
            AgentSeedVisibility.Open,
            maximumSteps: 1,
            styleContractId: AgentStyleContractCatalog.StillwaterId));
        var styleJson = JsonSerializer.Serialize(styleSession.Observe().StyleContract, options);
        Assert.Contains("\"threshold_reached\"", styleJson, StringComparison.Ordinal);
        Assert.Contains("\"thresholds_reached\"", styleJson, StringComparison.Ordinal);
        Assert.Contains("\"all_thresholds_reached\"", styleJson, StringComparison.Ordinal);
        Assert.DoesNotContain("\"satisfied\"", styleJson, StringComparison.Ordinal);
        Assert.False(options.PropertyNameCaseInsensitive);
        Assert.False(options.AllowDuplicateProperties);
        Assert.True(options.RespectRequiredConstructorParameters);
        Assert.Equal(JsonUnmappedMemberHandling.Disallow, options.UnmappedMemberHandling);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<AgentMatchResultStatusV5>(
            json[..^1] + ",\"legacy_result\":true}",
            options));
        var builder = Program.CreateHostApplicationBuilder([], temporary.Path);
        using var host = builder.Build();
        var defaultBuilder = Program.CreateHostApplicationBuilder([]);
        using var defaultHost = defaultBuilder.Build();
        Assert.NotNull(host.Services);
        Assert.NotNull(defaultHost.Services);
        Assert.Equal("vibesnake-agent-host", Program.HostName);
        Assert.Equal("0.18.7", Program.HostVersion);
        Assert.Throws<ArgumentNullException>(() =>
            Program.CreateHostApplicationBuilder(null!, temporary.Path));
    }

    [Fact]
    public void Host_summary_and_save_contracts_are_complete()
    {
        using var temporary = new AgentHostTemporaryDirectory();
        var registry = CreateRegistry(temporary.Path);
        var started = registry.StartMatch(
            RunModeCatalog.VibeId,
            AgentSeedVisibility.Open,
            "123",
            maximumSteps: 1);
        registry.PlayMove(
            started.MatchHandle,
            "move",
            started.Observation.Tick,
            started.Observation.StateHash,
            AgentAction.Continue);
        var result = registry.GetResult(started.MatchHandle).Result!;
        var saved = registry.SaveVerifiedReplay(started.MatchHandle);

        Assert.Equal(AgentMatchSummaryV5.Contract, result.Schema);
        Assert.Equal(AgentMatchLifecycle.Completed, result.Lifecycle);
        Assert.Equal(AgentMatchEndReason.StepLimit, result.EndReason);
        Assert.Equal(RulesetIdentity.CurrentId, result.RulesetId);
        Assert.Equal(RulesetIdentity.CurrentVersion, result.RulesVersion);
        Assert.Equal(RunModeCatalog.VibeId, result.ModeId);
        Assert.Equal(RunModeCatalog.CurrentModeVersion, result.ModeVersion);
        Assert.Equal(RunConfig.ConfigHashAlgorithmId, result.ConfigHashAlgorithm);
        Assert.Equal(started.Observation.ConfigHash, result.ConfigHash);
        Assert.Equal(AgentSeedVisibility.Open, result.SeedVisibility);
        Assert.Equal("123", result.GameplaySeed);
        Assert.Equal(1, result.FinalTick);
        Assert.Equal(RunStatus.Running, result.RunStatus);
        Assert.Equal(DeathCause.None, result.DeathCause);
        Assert.Equal(0, result.Score);
        Assert.Equal(started.Observation.MatchId, result.MatchHandle);
        Assert.NotEqual(started.Observation.StateHash, result.FinalStateHash);
        Assert.Equal(64, result.ReplayPayloadHash.Length);
        Assert.Equal(ReplayVerificationCode.Verified, result.ReplayVerificationCode);
        Assert.Equal(AgentEpisodeMetricsV1.Contract, result.EpisodeMetrics.Schema);
        Assert.Equal(1, result.EpisodeMetrics.SurvivalSteps);
        Assert.Null(result.StyleOutcome);
        Assert.Equal(AgentReplaySaveV1.Contract, saved.Schema);
        Assert.Equal(result.MatchHandle, saved.MatchHandle);
        Assert.NotEmpty(saved.Message);

        var terminalRegistry = CreateRegistry(
            temporary.Path,
            handle: "match_terminal",
            seed: 456UL);
        var terminalStarted = terminalRegistry.StartMatch(
                RunModeCatalog.ClassicId,
                AgentSeedVisibility.Open,
                "456",
                maximumSteps: 1);
        var terminalResponse = terminalRegistry.PlayMove(
            terminalStarted.MatchHandle,
            "terminal-move",
            terminalStarted.Observation.Tick,
            terminalStarted.Observation.StateHash,
            AgentAction.Continue);
        Assert.NotNull(terminalResponse.MatchResult);
        Assert.DoesNotContain(
            terminalResponse.MatchResult!.GetType().GetProperties(),
            property => property.Name == nameof(AgentMatchResultV5.VerifiedReplay));
    }

    [Fact]
    public async Task Stdio_host_uses_current_stateless_MCP_and_completes_a_burst_transcript()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var transport = new StdioClientTransport(CreateHostTransportOptions());
        await using var client = await McpClient.CreateAsync(
            transport,
            new McpClientOptions
            {
                ProtocolVersion = Program.McpProtocolVersion,
                InitializationTimeout = TimeSpan.FromSeconds(45),
                DiscoverProbeTimeout = TimeSpan.FromSeconds(30),
                ClientInfo = new Implementation
                {
                    Name = "vibesnake-agent-host-tests",
                    Version = "1.0.0",
                },
            },
            cancellationToken: timeout.Token);

        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        var resources = await client.ListResourcesAsync(cancellationToken: timeout.Token);
        var rules = await client.ReadResourceAsync(
            "vibesnake://agent/rules",
            cancellationToken: timeout.Token);
        var started = await client.CallToolAsync(
            "start_match",
            new Dictionary<string, object?>
            {
                ["modeId"] = "classic",
                ["seedVisibility"] = "open",
                ["gameplaySeed"] = "456",
                ["maximumSteps"] = 2,
                ["watchEnabled"] = true,
                ["styleContractId"] = AgentStyleContractCatalog.StillwaterId,
                ["rivalPersonalityId"] = "optimal",
                ["actionProfile"] = AgentPassportV4.FourDirectionBurstActionProfile,
                ["passport"] = new Dictionary<string, object?>
                {
                    ["schema"] = AgentPassportV4.Contract,
                    ["agent_id"] = "golden-agent",
                    ["policy_version"] = "policy-1",
                    ["display_name"] = "Golden Agent",
                    ["avatar_id"] = "redline",
                    ["accent_id"] = "coil-gold",
                    ["station_id"] = "global_coil",
                    ["observation_profile"] = AgentPassportV4.SymbolicStepObservationProfile,
                    ["action_profile"] = AgentPassportV4.FourDirectionBurstActionProfile,
                },
            },
            cancellationToken: timeout.Token);
        var startDiagnostic = string.Join(
            " | ",
            started.Content.OfType<TextContentBlock>().Select(content => content.Text));
        Assert.False(started.IsError ?? false, startDiagnostic);
        Assert.True(started.StructuredContent.HasValue, startDiagnostic);
        var startedJson = Assert.IsType<JsonElement>(started.StructuredContent);
        Assert.Equal(StartAgentMatchV5.Contract, startedJson.GetProperty("schema").GetString());
        var handle = startedJson.GetProperty("match_handle").GetString()!;
        var observation = startedJson.GetProperty("observation");
        var viewer = startedJson.GetProperty("viewer");
        using var viewerClient = new AgentViewerClient(
            viewer.GetProperty("pipe_name").GetString()!,
            viewer.GetProperty("access_token").GetString()!);
        var initialViewerFrame = await TakeViewerFrameAsync(viewerClient, minimumSequence: 0);
        Assert.Equal(AgentViewerOperationKind.Initial, initialViewerFrame.Operation);
        Assert.Equal(0, initialViewerFrame.StepsAdvanced);
        Assert.Equal(
            "golden-agent",
            observation.GetProperty("passport").GetProperty("agent_id").GetString());
        Assert.Equal(
            AgentStyleContractCatalog.StillwaterId,
            observation.GetProperty("style_contract").GetProperty("contract_id").GetString());
        Assert.Equal(
            "optimal",
            observation.GetProperty("rival").GetProperty("personality_id").GetString());
        var wrongBurst = await client.CallToolAsync(
            "play_burst",
            new Dictionary<string, object?>
            {
                ["matchHandle"] = handle,
                ["idempotencyKey"] = "wrong-burst-field",
                ["expectedTick"] = observation.GetProperty("tick").GetInt32(),
                ["expectedStateHash"] = observation.GetProperty("state_hash").GetString(),
                ["action"] = "up",
                ["maximumSteps"] = 2,
            },
            cancellationToken: timeout.Token);
        var wrongBurstText = Assert.Single(wrongBurst.Content.OfType<TextContentBlock>()).Text;
        Assert.True(wrongBurst.IsError);
        Assert.Contains("unexpected argument name(s): \"action\"", wrongBurstText, StringComparison.Ordinal);
        Assert.Contains(
            "missing required argument(s): \"initialAction\"",
            wrongBurstText,
            StringComparison.Ordinal);
        Assert.Contains("No match state changed", wrongBurstText, StringComparison.Ordinal);
        foreach (var tool in new[]
        {
            "observe_match",
            "finish_match",
            "get_match_result",
            "save_verified_replay",
            "get_exhibition_receipt",
            "archive_exhibition",
        })
        {
            var unknownHandle = await client.CallToolAsync(
                tool,
                new Dictionary<string, object?> { ["matchHandle"] = "match_nope" },
                cancellationToken: timeout.Token);
            var unknownHandleText = Assert.Single(
                unknownHandle.Content.OfType<TextContentBlock>()).Text;
            Assert.True(unknownHandle.IsError);
            Assert.Contains(
                $"Invalid arguments for '{tool}'",
                unknownHandleText,
                StringComparison.Ordinal);
            Assert.Contains(
                "\"matchHandle\" must name a handle this host process still retains "
                    + "but received \"match_nope\"",
                unknownHandleText,
                StringComparison.Ordinal);
            Assert.Contains(
                "Start a new match; handles die when the host process exits",
                unknownHandleText,
                StringComparison.Ordinal);
            Assert.Contains("No match state changed", unknownHandleText, StringComparison.Ordinal);
            Assert.DoesNotContain(
                "An error occurred invoking",
                unknownHandleText,
                StringComparison.Ordinal);
            Assert.DoesNotContain("(Parameter", unknownHandleText, StringComparison.Ordinal);
        }

        var unknownBurst = await client.CallToolAsync(
            "play_burst",
            new Dictionary<string, object?>
            {
                ["matchHandle"] = "match_nope",
                ["idempotencyKey"] = "unknown-handle",
                ["expectedTick"] = observation.GetProperty("tick").GetInt32(),
                ["expectedStateHash"] = observation.GetProperty("state_hash").GetString(),
                ["initialAction"] = "up",
                ["maximumSteps"] = 2,
            },
            cancellationToken: timeout.Token);
        var unknownBurstText = Assert.Single(
            unknownBurst.Content.OfType<TextContentBlock>()).Text;
        Assert.True(unknownBurst.IsError);
        Assert.Contains("still retains", unknownBurstText, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "An error occurred invoking",
            unknownBurstText,
            StringComparison.Ordinal);
        var blindSeed = await client.CallToolAsync(
            "start_match",
            new Dictionary<string, object?>
            {
                ["modeId"] = "classic",
                ["seedVisibility"] = "blind",
                ["gameplaySeed"] = "42",
            },
            cancellationToken: timeout.Token);
        var blindSeedText = Assert.Single(blindSeed.Content.OfType<TextContentBlock>()).Text;
        Assert.True(blindSeed.IsError);
        Assert.Contains(
            "\"gameplaySeed\" must be omitted when seedVisibility is \"blind\" "
                + "but received \"42\"",
            blindSeedText,
            StringComparison.Ordinal);
        Assert.Contains("No match state changed", blindSeedText, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "An error occurred invoking",
            blindSeedText,
            StringComparison.Ordinal);
        Assert.DoesNotContain("(Parameter", blindSeedText, StringComparison.Ordinal);
        var observedAfterWrongBurst = await client.CallToolAsync(
            "observe_match",
            new Dictionary<string, object?> { ["matchHandle"] = handle },
            cancellationToken: timeout.Token);
        var observationAfterWrongBurst = Assert.IsType<JsonElement>(
            observedAfterWrongBurst.StructuredContent);
        Assert.Equal(
            observation.GetProperty("tick").GetInt32(),
            observationAfterWrongBurst.GetProperty("tick").GetInt32());
        Assert.Equal(
            observation.GetProperty("state_hash").GetString(),
            observationAfterWrongBurst.GetProperty("state_hash").GetString());
        var moved = await client.CallToolAsync(
            "play_burst",
            new Dictionary<string, object?>
            {
                ["matchHandle"] = handle,
                ["idempotencyKey"] = "golden-1",
                ["expectedTick"] = observation.GetProperty("tick").GetInt32(),
                ["expectedStateHash"] = observation.GetProperty("state_hash").GetString(),
                ["initialAction"] = "up",
                ["maximumSteps"] = 2,
                ["declaredIntent"] = "preserve_space",
            },
            cancellationToken: timeout.Token);
        var finished = await client.CallToolAsync(
            "finish_match",
            new Dictionary<string, object?> { ["matchHandle"] = handle },
            cancellationToken: timeout.Token);
        var terminalViewerFrame = await TakeViewerFrameAsync(
            viewerClient,
            minimumSequence: 1);
        var lessonStarted = await client.CallToolAsync(
            "start_lesson",
            new Dictionary<string, object?>
            {
                ["lessonId"] = AgentSignalSchoolCatalog.FirstTurnId,
                ["actionProfile"] = AgentPassportV4.FourDirectionActionProfile,
            },
            cancellationToken: timeout.Token);
        var lessonDiagnostic = string.Join(
            " | ",
            lessonStarted.Content.OfType<TextContentBlock>().Select(content => content.Text));
        Assert.False(lessonStarted.IsError ?? false, lessonDiagnostic);
        var lessonJson = Assert.IsType<JsonElement>(lessonStarted.StructuredContent);
        Assert.Equal(StartAgentMatchV5.Contract, lessonJson.GetProperty("schema").GetString());
        var lessonHandle = lessonJson.GetProperty("match_handle").GetString()!;
        var lessonObservation = lessonJson.GetProperty("observation");
        Assert.Equal(
            AgentObservationV5.Contract,
            lessonObservation.GetProperty("schema").GetString());
        var lessonProgress = lessonObservation.GetProperty("lesson_progress");
        Assert.Equal(
            AgentSignalSchoolCatalog.FirstTurnId,
            lessonProgress.GetProperty("lesson_id").GetString());
        Assert.Equal(AgentLessonProgressV3.Contract, lessonProgress.GetProperty("schema").GetString());
        Assert.Equal("live", lessonProgress.GetProperty("evidence_state").GetString());
        Assert.Equal(0, lessonProgress.GetProperty("attempt_evidence_count").GetInt32());
        Assert.Equal(2, lessonProgress.GetProperty("requirements").GetArrayLength());

        var oppositeAction = lessonObservation.GetProperty("direction").GetString() switch
        {
            "up" => "down",
            "right" => "left",
            "down" => "up",
            "left" => "right",
            var direction => throw new Xunit.Sdk.XunitException(
                $"Unexpected first-turn direction {direction}."),
        };
        var legalAction = lessonObservation.GetProperty("direction").GetString() is "up" or "down"
            ? "right"
            : "up";
        var rejectedArguments = new Dictionary<string, object?>
        {
            ["matchHandle"] = lessonHandle,
            ["idempotencyKey"] = "lesson-reversal",
            ["expectedTick"] = lessonObservation.GetProperty("tick").GetInt32(),
            ["expectedStateHash"] = lessonObservation.GetProperty("state_hash").GetString(),
            ["action"] = oppositeAction,
        };
        var wrongLessonMove = await client.CallToolAsync(
            "play_move",
            new Dictionary<string, object?>
            {
                ["matchHandle"] = lessonHandle,
                ["idempotencyKey"] = "wrong-move-field",
                ["expectedTick"] = lessonObservation.GetProperty("tick").GetInt32(),
                ["expectedStateHash"] = lessonObservation.GetProperty("state_hash").GetString(),
                ["direction"] = legalAction,
            },
            cancellationToken: timeout.Token);
        var wrongLessonMoveText = Assert.Single(
            wrongLessonMove.Content.OfType<TextContentBlock>()).Text;
        Assert.True(wrongLessonMove.IsError);
        Assert.Contains(
            "unexpected argument name(s): \"direction\"",
            wrongLessonMoveText,
            StringComparison.Ordinal);
        Assert.Contains(
            "missing required argument(s): \"action\"",
            wrongLessonMoveText,
            StringComparison.Ordinal);
        var observedAfterWrongMove = await client.CallToolAsync(
            "observe_match",
            new Dictionary<string, object?> { ["matchHandle"] = lessonHandle },
            cancellationToken: timeout.Token);
        var observationAfterWrongMove = Assert.IsType<JsonElement>(
            observedAfterWrongMove.StructuredContent);
        Assert.Equal(
            lessonObservation.GetProperty("tick").GetInt32(),
            observationAfterWrongMove.GetProperty("tick").GetInt32());
        Assert.Equal(
            lessonObservation.GetProperty("state_hash").GetString(),
            observationAfterWrongMove.GetProperty("state_hash").GetString());
        var rejectedLessonMove = await client.CallToolAsync(
            "play_move",
            rejectedArguments,
            cancellationToken: timeout.Token);
        var rejectedLessonJson = Assert.IsType<JsonElement>(rejectedLessonMove.StructuredContent);
        Assert.False(rejectedLessonMove.IsError ?? false);
        Assert.Equal(AgentActionResponseV5.Contract, rejectedLessonJson.GetProperty("schema").GetString());
        Assert.False(rejectedLessonJson.GetProperty("accepted").GetBoolean());
        Assert.False(rejectedLessonJson.GetProperty("rules_advanced").GetBoolean());
        Assert.Equal("illegal_direction", rejectedLessonJson.GetProperty("rejection").GetString());
        var rejectionDelta = rejectedLessonJson.GetProperty("lesson_delta");
        Assert.Equal(AgentLessonProgressDeltaV2.Contract, rejectionDelta.GetProperty("schema").GetString());
        Assert.Equal(
            ["opposite_reversal_rejected"],
            rejectionDelta.GetProperty("newly_satisfied_requirement_ids")
                .EnumerateArray()
                .Select(value => value.GetString()!)
                .ToArray());
        Assert.Equal(1, rejectionDelta.GetProperty("attempt_evidence_count").GetInt32());

        var exactRetry = await client.CallToolAsync(
            "play_move",
            rejectedArguments,
            cancellationToken: timeout.Token);
        Assert.False(exactRetry.IsError ?? false);
        Assert.Equal(
            rejectedLessonJson.GetRawText(),
            Assert.IsType<JsonElement>(exactRetry.StructuredContent).GetRawText());

        var afterRejection = rejectedLessonJson.GetProperty("observation");
        var recoveredLessonMove = await client.CallToolAsync(
            "play_move",
            new Dictionary<string, object?>
            {
                ["matchHandle"] = lessonHandle,
                ["idempotencyKey"] = "lesson-recovery",
                ["expectedTick"] = afterRejection.GetProperty("tick").GetInt32(),
                ["expectedStateHash"] = afterRejection.GetProperty("state_hash").GetString(),
                ["action"] = legalAction,
            },
            cancellationToken: timeout.Token);
        Assert.False(recoveredLessonMove.IsError ?? false);
        var recoveredLessonJson = Assert.IsType<JsonElement>(recoveredLessonMove.StructuredContent);
        Assert.True(recoveredLessonJson.GetProperty("accepted").GetBoolean());
        Assert.True(recoveredLessonJson.GetProperty("rules_advanced").GetBoolean());
        Assert.True(
            recoveredLessonJson.GetProperty("lesson_delta")
                .GetProperty("all_requirements_reached_this_mutation")
                .GetBoolean());
        Assert.True(
            recoveredLessonJson.GetProperty("observation")
                .GetProperty("lesson_progress")
                .GetProperty("all_requirements_satisfied")
                .GetBoolean());
        Assert.Equal(
            "finish_match",
            recoveredLessonJson.GetProperty("observation")
                .GetProperty("lesson_progress")
                .GetProperty("recommended_next_tool")
                .GetString());

        var completedLesson = await client.CallToolAsync(
            "finish_match",
            new Dictionary<string, object?> { ["matchHandle"] = lessonHandle },
            cancellationToken: timeout.Token);
        Assert.False(completedLesson.IsError ?? false);
        var completedLessonJson = Assert.IsType<JsonElement>(completedLesson.StructuredContent);
        Assert.Equal(AgentMatchSummaryV5.Contract, completedLessonJson.GetProperty("schema").GetString());
        var completedOutcome = completedLessonJson.GetProperty("lesson_outcome");
        Assert.Equal(AgentLessonOutcomeV3.Contract, completedOutcome.GetProperty("schema").GetString());
        Assert.True(completedOutcome.GetProperty("all_requirements_satisfied").GetBoolean());
        Assert.Equal("target_reached", completedOutcome.GetProperty("review_code").GetString());
        Assert.False(completedOutcome.TryGetProperty("retry_descriptor", out _));
        Assert.Equal(
            completedLessonJson.GetProperty("replay_payload_hash").GetString(),
            completedOutcome.GetProperty("replay_payload_hash").GetString());
        Assert.NotEqual(
            completedOutcome.GetProperty("replay_payload_hash").GetString(),
            completedOutcome.GetProperty("attempt_evidence_hash").GetString());
        Assert.Equal(64, completedOutcome.GetProperty("evidence_hash").GetString()!.Length);

        var incompleteStarted = await client.CallToolAsync(
            "start_lesson",
            new Dictionary<string, object?>
            {
                ["lessonId"] = AgentSignalSchoolCatalog.FirstTurnId,
                ["actionProfile"] = AgentPassportV4.FourDirectionActionProfile,
            },
            cancellationToken: timeout.Token);
        Assert.False(incompleteStarted.IsError ?? false);
        var incompleteStartJson = Assert.IsType<JsonElement>(incompleteStarted.StructuredContent);
        var incompleteHandle = incompleteStartJson.GetProperty("match_handle").GetString()!;
        var incompleteFinished = await client.CallToolAsync(
            "finish_match",
            new Dictionary<string, object?> { ["matchHandle"] = incompleteHandle },
            cancellationToken: timeout.Token);
        Assert.False(incompleteFinished.IsError ?? false);
        var incompleteOutcome = Assert.IsType<JsonElement>(incompleteFinished.StructuredContent)
            .GetProperty("lesson_outcome");
        Assert.False(incompleteOutcome.GetProperty("all_requirements_satisfied").GetBoolean());
        Assert.Equal(
            "opposite_reversal_rejected",
            incompleteOutcome.GetProperty("first_unmet_requirement_id").GetString());
        Assert.Equal(
            "insufficient_attempt_evidence",
            incompleteOutcome.GetProperty("review_code").GetString());
        var retry = incompleteOutcome.GetProperty("retry_descriptor");
        Assert.Equal(AgentLessonRetryDescriptorV1.Contract, retry.GetProperty("schema").GetString());
        Assert.Equal("start_lesson", retry.GetProperty("tool").GetString());
        Assert.True(retry.GetProperty("fresh_session_required").GetBoolean());
        var retriedLesson = await client.CallToolAsync(
            retry.GetProperty("tool").GetString()!,
            new Dictionary<string, object?>
            {
                ["lessonId"] = retry.GetProperty("lesson_id").GetString(),
                ["actionProfile"] = retry.GetProperty("action_profile").GetString(),
            },
            cancellationToken: timeout.Token);
        Assert.False(retriedLesson.IsError ?? false);
        Assert.NotEqual(
            incompleteHandle,
            Assert.IsType<JsonElement>(retriedLesson.StructuredContent)
                .GetProperty("match_handle")
                .GetString());

        var liveReceipt = await client.CallToolAsync(
            "get_exhibition_receipt",
            new Dictionary<string, object?> { ["matchHandle"] = incompleteHandle },
            cancellationToken: timeout.Token);
        Assert.False(liveReceipt.IsError ?? false);
        var liveReceiptJson = Assert.IsType<JsonElement>(liveReceipt.StructuredContent);
        Assert.Equal(
            AgentExhibitionReceiptStatusV1.Contract,
            liveReceiptJson.GetProperty("schema").GetString());

        var finishedReceipt = await client.CallToolAsync(
            "get_exhibition_receipt",
            new Dictionary<string, object?> { ["matchHandle"] = handle },
            cancellationToken: timeout.Token);
        Assert.False(finishedReceipt.IsError ?? false);
        var receiptJson = Assert.IsType<JsonElement>(finishedReceipt.StructuredContent);
        Assert.True(receiptJson.GetProperty("is_available").GetBoolean());
        var receiptBody = receiptJson.GetProperty("receipt");
        Assert.Equal(
            AgentExhibitionReceiptV2.Contract,
            receiptBody.GetProperty("schema").GetString());
        Assert.Equal(
            finished.StructuredContent!.Value.GetProperty("replay_payload_hash").GetString(),
            receiptBody.GetProperty("agent_replay_payload_hash").GetString());
        Assert.Equal(64, receiptBody.GetProperty("receipt_hash").GetString()!.Length);
        Assert.Equal(
            AgentDivisionIdentityV1.Contract,
            receiptBody.GetProperty("division").GetProperty("schema").GetString());
        Assert.False(receiptBody.TryGetProperty("display_time_utc", out _));

        // The AA-06 archive tool over real MCP, on a route that writes nothing.
        // This transcript runs the shipped host executable, which resolves the
        // machine's real Godot user-data root, so it must never exercise a write
        // path. Bounded archive writes, eviction, corruption recovery, and
        // repeat archiving are covered by AgentExhibitionArchiveTests over a
        // temporary root.
        var unsavedArchive = await client.CallToolAsync(
            "archive_exhibition",
            new Dictionary<string, object?> { ["matchHandle"] = handle },
            cancellationToken: timeout.Token);
        Assert.False(unsavedArchive.IsError ?? false);
        var unsavedArchiveJson = Assert.IsType<JsonElement>(unsavedArchive.StructuredContent);
        Assert.Equal(
            AgentExhibitionArchiveStatusV2.Contract,
            unsavedArchiveJson.GetProperty("schema").GetString());
        Assert.Equal(
            AgentExhibitionArchiveV2.MaximumEntries,
            unsavedArchiveJson.GetProperty("archive").GetProperty("capacity").GetInt32());
        Assert.False(unsavedArchiveJson.GetProperty("archived").GetBoolean());
        Assert.Equal(
            "replay_not_saved",
            unsavedArchiveJson.GetProperty("code").GetString());
        Assert.Equal(
            receiptBody.GetProperty("receipt_hash").GetString(),
            unsavedArchiveJson.GetProperty("receipt_hash").GetString());
        Assert.Equal(
            receiptBody.GetProperty("route_identity_hash").GetString(),
            unsavedArchiveJson.GetProperty("route_identity_hash").GetString());

        // AA-07 passport tools over real MCP, also on routes that write nothing.
        // The shipped host resolves the machine's real Godot user-data root.
        var livePassportMatch = await client.CallToolAsync(
            "start_match",
            new Dictionary<string, object?>
            {
                ["modeId"] = RunModeCatalog.ClassicId,
                ["seedVisibility"] = "open",
            },
            cancellationToken: timeout.Token);
        Assert.False(livePassportMatch.IsError ?? false);
        var livePassportHandle = Assert.IsType<JsonElement>(livePassportMatch.StructuredContent)
            .GetProperty("match_handle")
            .GetString();
        var livePassport = await client.CallToolAsync(
            "record_passport",
            new Dictionary<string, object?> { ["matchHandle"] = livePassportHandle },
            cancellationToken: timeout.Token);
        Assert.False(livePassport.IsError ?? false);
        var livePassportJson = Assert.IsType<JsonElement>(livePassport.StructuredContent);
        Assert.Equal(
            AgentPassportWriteStatusV1.Contract,
            livePassportJson.GetProperty("schema").GetString());
        Assert.False(livePassportJson.GetProperty("recorded").GetBoolean());
        Assert.Equal(
            "no_verified_receipt",
            livePassportJson.GetProperty("code").GetString());
        Assert.Equal(
            AgentPassportDocumentV1.MaximumRecords,
            livePassportJson.GetProperty("passports").GetProperty("capacity").GetInt32());
        var listedPassports = await client.CallToolAsync(
            "list_passports",
            new Dictionary<string, object?>(),
            cancellationToken: timeout.Token);
        Assert.False(listedPassports.IsError ?? false);
        var listedPassportsJson = Assert.IsType<JsonElement>(listedPassports.StructuredContent);
        Assert.Equal(
            AgentPassportListingV1.Contract,
            listedPassportsJson.GetProperty("schema").GetString());

        var numericSeedMatch = await client.CallToolAsync(
            "start_match",
            new Dictionary<string, object?>
            {
                ["modeId"] = RunModeCatalog.ClassicId,
                ["seedVisibility"] = "open",
                ["gameplaySeed"] = 42,
            },
            cancellationToken: timeout.Token);
        var numericSeedText = Assert.Single(
            numericSeedMatch.Content.OfType<TextContentBlock>()).Text;
        Assert.True(numericSeedMatch.IsError);
        Assert.Contains(
            "\"gameplaySeed\" must be a JSON string or null but received a number",
            numericSeedText,
            StringComparison.Ordinal);
        Assert.Contains(
            "Quote a decimal text value, for example \"42\".",
            numericSeedText,
            StringComparison.Ordinal);
        Assert.Contains("No match state changed", numericSeedText, StringComparison.Ordinal);
        var quotedSeedMatch = await client.CallToolAsync(
            "start_match",
            new Dictionary<string, object?>
            {
                ["modeId"] = RunModeCatalog.ClassicId,
                ["seedVisibility"] = "open",
                ["gameplaySeed"] = "42",
            },
            cancellationToken: timeout.Token);
        Assert.False(quotedSeedMatch.IsError ?? false);
        Assert.Equal(
            42UL,
            Assert.IsType<JsonElement>(quotedSeedMatch.StructuredContent)
                .GetProperty("observation")
                .GetProperty("gameplay_seed")
                .GetUInt64());

        var refusedSave = await client.CallToolAsync(
            "save_verified_replay",
            new Dictionary<string, object?>
            {
                ["matchHandle"] = quotedSeedMatch.StructuredContent!.Value.GetProperty("match_handle").GetString(),
            },
            cancellationToken: timeout.Token);
        Assert.False(refusedSave.IsError ?? false);
        var refusal = Assert.IsType<JsonElement>(refusedSave.StructuredContent);
        Assert.Equal(AgentReplaySaveV1.Contract, refusal.GetProperty("schema").GetString());
        Assert.False(refusal.GetProperty("is_success").GetBoolean());
        Assert.Equal("match_not_finished", refusal.GetProperty("code").GetString());

        var legacyPassport = await client.CallToolAsync(
            "start_lesson",
            new Dictionary<string, object?>
            {
                ["lessonId"] = AgentSignalSchoolCatalog.FirstTurnId,
                ["passport"] = new Dictionary<string, object?>
                {
                    ["schema"] = "vibesnake-agent-passport-v3",
                    ["agent_id"] = "legacy-agent",
                    ["policy_version"] = "v1",
                    ["display_name"] = "Legacy Agent",
                    ["avatar_id"] = "redline",
                    ["accent_id"] = "coil-gold",
                    ["station_id"] = "global_coil",
                    ["observation_profile"] = "symbolic-step-v3",
                    ["action_profile"] = AgentPassportV4.FourDirectionActionProfile,
                },
            },
            cancellationToken: timeout.Token);
        Assert.True(legacyPassport.IsError ?? false);
        var mixedPassport = await client.CallToolAsync(
            "start_lesson",
            new Dictionary<string, object?>
            {
                ["lessonId"] = AgentSignalSchoolCatalog.FirstTurnId,
                ["passport"] = new Dictionary<string, object?>
                {
                    ["schema"] = AgentPassportV4.Contract,
                    ["agent_id"] = "mixed-agent",
                    ["policy_version"] = "v1",
                    ["display_name"] = "Mixed Agent",
                    ["avatar_id"] = "redline",
                    ["accent_id"] = "coil-gold",
                    ["station_id"] = "global_coil",
                    ["observation_profile"] = AgentPassportV4.SymbolicStepObservationProfile,
                    ["action_profile"] = AgentPassportV4.FourDirectionActionProfile,
                    ["legacy_name"] = "not allowed",
                },
            },
            cancellationToken: timeout.Token);
        Assert.True(mixedPassport.IsError ?? false);

        Assert.Equal(Program.McpProtocolVersion, client.NegotiatedProtocolVersion);
        Assert.Null(client.SessionId);
        Assert.Equal(
            [
                "archive_exhibition",
                "finish_match",
                "forget_exhibition",
                "forget_passport",
                "get_exhibition_receipt",
                "get_exhibition_story",
                "get_match_result",
                "get_qualification_report",
                "list_exhibitions",
                "list_passports",
                "observe_match",
                "play_burst",
                "play_move",
                "record_passport",
                "save_verified_replay",
                "start_lesson",
                "start_match",
            ],
            tools.Select(tool => tool.Name).Order().ToArray());
        Assert.Equal(8, resources.Count);
        Assert.Contains(
            resources,
            resource => resource.Uri == "vibesnake://agent/playbook");
        Assert.Contains(
            resources,
            resource => resource.Uri == "vibesnake://agent/signal-school");
        Assert.Contains(
            resources,
            resource => resource.Uri == "vibesnake://agent/styles");
        Assert.Contains(
            resources,
            resource => resource.Uri == "vibesnake://agent/rivals");
        Assert.Contains(
            resources,
            resource => resource.Uri == "vibesnake://agent/identity");
        Assert.Contains(
            resources,
            resource => resource.Uri == "vibesnake://agent/qualification");
        var rulesText = Assert.IsType<TextResourceContents>(Assert.Single(rules.Contents));
        Assert.Contains(
            "vibesnake-agent-rules-resource-v22",
            rulesText.Text,
            StringComparison.Ordinal);
        Assert.False(moved.IsError ?? false);
        Assert.Equal(
            AgentBurstResponseV5.Contract,
            moved.StructuredContent!.Value.GetProperty("schema").GetString());
        Assert.True(moved.StructuredContent!.Value.GetProperty("accepted").GetBoolean());
        Assert.Equal(2, moved.StructuredContent.Value.GetProperty("steps_advanced").GetInt32());
        Assert.Equal(AgentViewerOperationKind.Burst, terminalViewerFrame.Operation);
        Assert.Equal(AgentViewerFrameV9.Contract, terminalViewerFrame.Schema);
        Assert.Equal(2, terminalViewerFrame.StepsAdvanced);
        Assert.Equal(AgentBurstStopReason.MatchStepLimit, terminalViewerFrame.BurstStopReason);
        Assert.Equal(AgentMatchEndReason.StepLimit, terminalViewerFrame.EndReason);
        Assert.True(terminalViewerFrame.VerifiedResultAvailable);
        Assert.Equal(
            "preserve_space",
            moved.StructuredContent.Value
                .GetProperty("observation")
                .GetProperty("previous_action")
                .GetProperty("declared_intent")
                .GetString());
        Assert.False(finished.IsError ?? false);
        Assert.Equal(
            AgentMatchSummaryV5.Contract,
            finished.StructuredContent!.Value.GetProperty("schema").GetString());
        Assert.Equal(
            "step_limit",
            finished.StructuredContent!.Value.GetProperty("end_reason").GetString());
    }

    private static string ResolveHostAssemblyForChildProcess()
    {
        var packagedRoot = Environment.GetEnvironmentVariable(
            "VIBESNAKE_AGENT_PLUGIN_ROOT");
        if (!string.IsNullOrWhiteSpace(packagedRoot))
        {
            var options = CreateHostTransportOptions();
            if (options.Arguments is { Count: 1 } && File.Exists(options.Arguments[0]))
            {
                return options.Arguments[0];
            }
        }

        var testAssemblyLocation = typeof(Program).Assembly.Location;
        var tfmDirectory = Path.GetDirectoryName(testAssemblyLocation);
        var configurationDirectory = tfmDirectory is null
            ? null
            : Path.GetDirectoryName(tfmDirectory);
        var tfmName = tfmDirectory is null ? null : Path.GetFileName(tfmDirectory);
        var configurationName = configurationDirectory is null
            ? null
            : Path.GetFileName(configurationDirectory);

        if (!string.IsNullOrWhiteSpace(tfmName) && !string.IsNullOrWhiteSpace(configurationName))
        {
            var current = new DirectoryInfo(tfmDirectory!);
            while (current is not null)
            {
                var candidate = Path.Combine(
                    current.FullName,
                    "native",
                    "tools",
                    "VibeSnake.AgentHost",
                    "bin",
                    configurationName,
                    tfmName,
                    "VibeSnake.AgentHost.dll");
                if (File.Exists(candidate))
                {
                    return candidate;
                }

                current = current.Parent;
            }
        }

        return testAssemblyLocation;
    }

    private static StdioClientTransportOptions CreateHostTransportOptions()
    {
        var packagedRoot = Environment.GetEnvironmentVariable(
            "VIBESNAKE_AGENT_PLUGIN_ROOT");
        if (string.IsNullOrWhiteSpace(packagedRoot))
        {
            var sourceHostAssembly = ResolveHostAssemblyForChildProcess();
            Assert.True(
                File.Exists(sourceHostAssembly),
                $"Agent host assembly is missing: {sourceHostAssembly}");
            return new StdioClientTransportOptions
            {
                Name = "Vibe Snake Agent Host Test",
                Command = "dotnet",
                Arguments = [sourceHostAssembly],
                ShutdownTimeout = TimeSpan.FromSeconds(5),
            };
        }

        var pluginRoot = Path.GetFullPath(packagedRoot);
        var configurationPath = Path.Combine(pluginRoot, "mcp.json");
        Assert.True(
            File.Exists(configurationPath),
            $"Packaged MCP declaration is missing: {configurationPath}");
        using var configuration = JsonDocument.Parse(File.ReadAllText(configurationPath));
        var servers = configuration.RootElement.GetProperty("mcpServers");
        var serverProperties = servers.EnumerateObject().ToArray();
        var server = Assert.Single(serverProperties);
        Assert.Equal("vibesnake-agent", server.Name);
        Assert.Equal("stdio", server.Value.GetProperty("type").GetString());
        var command = Assert.IsType<string>(
            server.Value.GetProperty("command").GetString());
        Assert.DoesNotContain(' ', command);
        var arguments = server.Value.GetProperty("args")
            .EnumerateArray()
            .Select(argument => ExpandPluginRoot(
                Assert.IsType<string>(argument.GetString()),
                pluginRoot))
            .ToArray();
        var workingDirectory = ExpandPluginRoot(
            Assert.IsType<string>(server.Value.GetProperty("cwd").GetString()),
            pluginRoot);
        Assert.Equal("dotnet", command);
        var hostAssembly = Assert.Single(arguments);
        Assert.True(
            File.Exists(hostAssembly),
            $"Declared Agent Host assembly is missing: {hostAssembly}");
        Assert.Equal(pluginRoot, workingDirectory);
        return new StdioClientTransportOptions
        {
            Name = "Vibe Snake Packaged Agent Host Test",
            Command = command,
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            ShutdownTimeout = TimeSpan.FromSeconds(5),
        };
    }

    private static async Task<AgentViewerFrameV9> TakeViewerFrameAsync(
        AgentViewerClient client,
        long minimumSequence) =>
        (await TakeViewerDeliveryAsync(client, minimumSequence)).Frame;

    private static async Task<(AgentViewerFrameV9 Frame, long CoalescedFrames)>
        TakeViewerDeliveryAsync(
            AgentViewerClient client,
            long minimumSequence)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if (client.TryTakeLatest(out var frame, out var coalescedFrames)
                && frame is not null
                && frame.Sequence >= minimumSequence)
            {
                return (frame, coalescedFrames);
            }

            await Task.Delay(10);
        }

        throw new TimeoutException(
            $"Packaged Agent Host viewer did not publish sequence {minimumSequence}: {client.Status}");
    }

    private static string ExpandPluginRoot(string value, string pluginRoot)
    {
        const string placeholder = "${PLUGIN_ROOT}";
        Assert.StartsWith(placeholder, value, StringComparison.Ordinal);
        var relative = value[placeholder.Length..].TrimStart('/', '\\');
        if (relative.Length == 0)
        {
            return pluginRoot;
        }

        var expanded = Path.GetFullPath(Path.Combine(
            pluginRoot,
            relative.Replace('/', Path.DirectorySeparatorChar)));
        Assert.StartsWith(
            pluginRoot + Path.DirectorySeparatorChar,
            expanded,
            StringComparison.OrdinalIgnoreCase);
        return expanded;
    }

    [Fact]
    public async Task Stdio_host_rejects_legacy_initialize_era_protocol_clients()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "Vibe Snake Legacy Protocol Rejection Test",
            Command = "dotnet",
            Arguments = [ResolveHostAssemblyForChildProcess()],
            ShutdownTimeout = TimeSpan.FromSeconds(5),
        });

        var exception = await Record.ExceptionAsync(() => McpClient.CreateAsync(
            transport,
            new McpClientOptions
            {
                ProtocolVersion = "2025-11-25",
                InitializationTimeout = TimeSpan.FromSeconds(15),
                DiscoverProbeTimeout = TimeSpan.FromSeconds(15),
                ClientInfo = new Implementation
                {
                    Name = "vibesnake-legacy-client-test",
                    Version = "1.0.0",
                },
            },
            cancellationToken: timeout.Token));
        Assert.NotNull(exception);
        Assert.IsNotType<OperationCanceledException>(exception);
        Assert.Equal(
            "ModelContextProtocol.UnsupportedProtocolVersionException",
            exception.GetType().FullName);
        Assert.Contains("protocol", exception.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Stdio_host_legacy_initialize_rejection_echoes_requested_version_and_names_discover()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var temporary = new AgentHostTemporaryDirectory();
        var startInfo = new System.Diagnostics.ProcessStartInfo
        {
            FileName = "dotnet",
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add(ResolveHostAssemblyForChildProcess());
        startInfo.Environment[AgentHostDataPaths.UserDataRootEnvironmentVariable] = temporary.Path;

        using var process = System.Diagnostics.Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start AgentHost process.");
        try
        {
            await process.StandardInput.WriteLineAsync(
                "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-11-25\",\"capabilities\":{},\"clientInfo\":{\"name\":\"c\",\"version\":\"1\"}}}");
            await process.StandardInput.FlushAsync(timeout.Token);

            var responseLine = await process.StandardOutput.ReadLineAsync(timeout.Token);
            Assert.NotNull(responseLine);
            using var document = JsonDocument.Parse(responseLine);
            var error = document.RootElement.GetProperty("error");
            Assert.Equal(
                LegacyInitializeRejectionFilter.UnsupportedProtocolVersionErrorCode,
                error.GetProperty("code").GetInt32());
            var message = error.GetProperty("message").GetString() ?? string.Empty;
            Assert.Contains("2025-11-25", message, StringComparison.Ordinal);
            Assert.Contains("server/discover", message, StringComparison.Ordinal);
            var data = error.GetProperty("data");
            Assert.Equal("2025-11-25", data.GetProperty("requested").GetString());
            var supported = data.GetProperty("supported")
                .EnumerateArray()
                .Select(entry => entry.GetString()!)
                .ToArray();
            Assert.Equal([Program.McpProtocolVersion], supported);
        }
        finally
        {
            process.StandardInput.Close();
            if (!process.WaitForExit(5_000) && !process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(5_000);
                }
                catch (InvalidOperationException)
                {
                }
            }
        }
    }

    [Fact]
    public async Task Stdio_host_style_mode_mismatch_names_supported_modes_and_reports_feasibility_under_step_cap()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var temporary = new AgentHostTemporaryDirectory();
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "Vibe Snake Style Mode & Feasibility Test",
            Command = "dotnet",
            Arguments = [ResolveHostAssemblyForChildProcess()],
            EnvironmentVariables = new Dictionary<string, string?>
            {
                [AgentHostDataPaths.UserDataRootEnvironmentVariable] = temporary.Path,
            },
            ShutdownTimeout = TimeSpan.FromSeconds(5),
        });

        await using var client = await McpClient.CreateAsync(
            transport,
            new McpClientOptions
            {
                ProtocolVersion = Program.McpProtocolVersion,
                InitializationTimeout = TimeSpan.FromSeconds(10),
                DiscoverProbeTimeout = TimeSpan.FromSeconds(10),
                ClientInfo = new Implementation
                {
                    Name = "vibesnake-style-mode-test",
                    Version = "1.0.0",
                },
            },
            cancellationToken: timeout.Token);

        var mismatch = await client.CallToolAsync(
            "start_match",
            new Dictionary<string, object?>
            {
                ["modeId"] = "classic",
                ["seedVisibility"] = "open",
                ["styleContractId"] = "crownchaser",
            },
            cancellationToken: timeout.Token);
        var mismatchText = Assert.Single(mismatch.Content.OfType<TextContentBlock>()).Text;
        Assert.True(mismatch.IsError);
        Assert.Contains("vibe", mismatchText, StringComparison.Ordinal);
        Assert.Contains("vibesnake://agent/styles", mismatchText, StringComparison.Ordinal);
        Assert.Contains("\"classic\"", mismatchText, StringComparison.Ordinal);
        Assert.Contains("No match was started.", mismatchText, StringComparison.Ordinal);
        Assert.DoesNotContain("An error occurred invoking", mismatchText, StringComparison.Ordinal);
        Assert.DoesNotContain("(Parameter", mismatchText, StringComparison.Ordinal);

        var unreachable = await client.CallToolAsync(
            "start_match",
            new Dictionary<string, object?>
            {
                ["modeId"] = "classic",
                ["seedVisibility"] = "open",
                ["gameplaySeed"] = "42",
                ["maximumSteps"] = 10,
                ["styleContractId"] = "stillwater",
            },
            cancellationToken: timeout.Token);
        Assert.False(unreachable.IsError == true);
        var unreachableStructured = Assert.IsType<JsonElement>(unreachable.StructuredContent);
        var unreachableStyle = unreachableStructured
            .GetProperty("observation")
            .GetProperty("style_contract");
        Assert.Equal(
            AgentStyleProgressV4.Contract,
            unreachableStyle.GetProperty("schema").GetString());
        var unreachableCriteria = unreachableStyle.GetProperty("criteria").EnumerateArray().ToArray();
        Assert.Equal("survival_steps", unreachableCriteria[0].GetProperty("criterion_id").GetString());
        Assert.Equal(
            "unreachable_under_step_cap",
            unreachableCriteria[0].GetProperty("feasibility").GetString());
        Assert.Equal("open", unreachableCriteria[1].GetProperty("feasibility").GetString());

        var reachable = await client.CallToolAsync(
            "start_match",
            new Dictionary<string, object?>
            {
                ["modeId"] = "classic",
                ["seedVisibility"] = "open",
                ["gameplaySeed"] = "42",
                ["maximumSteps"] = 200,
                ["styleContractId"] = "stillwater",
            },
            cancellationToken: timeout.Token);
        Assert.False(reachable.IsError == true);
        var reachableStructured = Assert.IsType<JsonElement>(reachable.StructuredContent);
        var reachableCriteria = reachableStructured
            .GetProperty("observation")
            .GetProperty("style_contract")
            .GetProperty("criteria")
            .EnumerateArray()
            .ToArray();
        Assert.Equal("open", reachableCriteria[0].GetProperty("feasibility").GetString());
        Assert.Equal("open", reachableCriteria[1].GetProperty("feasibility").GetString());
    }

    [Fact]
    public void Classic_hunger_clock_remains_constant_and_resources_publish_starvation_contract()
    {
        using var modes = JsonDocument.Parse(AgentResources.GetModes());
        Assert.Equal(
            "vibesnake-agent-modes-resource-v2",
            modes.RootElement.GetProperty("contract").GetString());
        var modeEntries = modes.RootElement
            .GetProperty("modes")
            .EnumerateArray()
            .ToDictionary(entry => entry.GetProperty("id").GetString()!, StringComparer.Ordinal);
        Assert.False(modeEntries[RunModeCatalog.ClassicId].GetProperty("starvation_enabled").GetBoolean());
        Assert.True(modeEntries[RunModeCatalog.VibeId].GetProperty("starvation_enabled").GetBoolean());

        using var rules = JsonDocument.Parse(AgentResources.GetRules());
        var hungerClock = rules.RootElement.GetProperty("hunger_clock").GetString()!;
        Assert.Contains("classic", hungerClock, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("hunger_ticks_remaining", hungerClock, StringComparison.Ordinal);
        Assert.Contains("hunger_maximum_ticks", hungerClock, StringComparison.Ordinal);
        Assert.Contains("hunger_warning_ticks", hungerClock, StringComparison.Ordinal);
        Assert.Contains("constant", hungerClock, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("starvation", hungerClock, StringComparison.OrdinalIgnoreCase);

        using var temporary = new AgentHostTemporaryDirectory();
        using var registry = CreateRegistry(temporary.Path, handle: "match_classic_hunger");
        var started = registry.StartMatch(
            RunModeCatalog.ClassicId,
            AgentSeedVisibility.Open,
            "42",
            maximumSteps: 20);
        var initial = started.Observation;
        Assert.Equal(initial.HungerMaximumTicks, initial.HungerTicksRemaining);

        var current = initial;
        for (var step = 0; step < 5; step++)
        {
            var moved = registry.PlayMove(
                started.MatchHandle,
                $"classic-step-{step}",
                current.Tick,
                current.StateHash,
                AgentAction.Continue);
            Assert.True(moved.Accepted);
            current = moved.Observation;
            Assert.Equal(initial.HungerTicksRemaining, current.HungerTicksRemaining);
            Assert.Equal(initial.HungerMaximumTicks, current.HungerMaximumTicks);
            Assert.Equal(initial.HungerWarningTicks, current.HungerWarningTicks);
        }

        using var vibeRegistry = CreateRegistry(temporary.Path, handle: "match_vibe_hunger");
        var vibeStarted = vibeRegistry.StartMatch(
            RunModeCatalog.VibeId,
            AgentSeedVisibility.Open,
            "42",
            maximumSteps: 20);
        var vibeMoved = vibeRegistry.PlayMove(
            vibeStarted.MatchHandle,
            "vibe-step-0",
            vibeStarted.Observation.Tick,
            vibeStarted.Observation.StateHash,
            AgentAction.Continue);
        Assert.True(vibeMoved.Accepted);
        Assert.True(
            vibeMoved.Observation.HungerTicksRemaining < vibeStarted.Observation.HungerTicksRemaining);
    }

    [Fact]
    public void Rules_resource_power_catalog_matches_compiled_PowerKind_and_live_rules_behavior()
    {
        using var rules = JsonDocument.Parse(AgentResources.GetRules());
        var entries = rules.RootElement
            .GetProperty("power_catalog")
            .EnumerateArray()
            .ToArray();
        var compiledKinds = Enum.GetValues<PowerKind>();
        Assert.Equal(compiledKinds.Length, entries.Length);

        var byId = entries.ToDictionary(
            entry => entry.GetProperty("id").GetString()!,
            StringComparer.Ordinal);
        Assert.Equal(compiledKinds.Length, byId.Count);

        var config = RunModeCatalog.CreateConfig(RunModeCatalog.Vibe);
        foreach (var kind in compiledKinds)
        {
            var wireId = JsonNamingPolicy.SnakeCaseLower.ConvertName(kind.ToString());
            Assert.True(byId.ContainsKey(wireId), $"Missing power_catalog entry for {wireId}.");
            var entry = byId[wireId];
            var decision = PowerDecisionCatalog.Get(kind);

            Assert.False(string.IsNullOrWhiteSpace(entry.GetProperty("display_name").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(entry.GetProperty("effect").GetString()));
            Assert.Equal(
                JsonNamingPolicy.SnakeCaseLower.ConvertName(decision.Family.ToString()),
                entry.GetProperty("family").GetString());
            Assert.Equal(
                JsonNamingPolicy.SnakeCaseLower.ConvertName(decision.StatePresentation.ToString()),
                entry.GetProperty("state_kind").GetString());
            var activatesOnCollect = entry.GetProperty("activates_on_collect").GetBoolean();
            var canPreventCollision = entry.GetProperty("can_prevent_collision").GetBoolean();
            var emitsCollisionPrevented = entry.GetProperty("emits_collision_prevented_event").GetBoolean();
            var canPreventStarvation = entry.GetProperty("can_prevent_starvation").GetBoolean();
            Assert.True(activatesOnCollect);

            // Prove activates_on_collect against live SnakeRun.
            var collectRun = SnakeRun.CreateForTesting(
                config,
                [new GridPoint(2, 5), new GridPoint(3, 5), new GridPoint(4, 5)],
                Direction.Right,
                food: new GridPoint(20, 20),
                hungerTicksRemaining: config.StarvationTicks,
                powerPickup: new PowerPickup(kind, new GridPoint(5, 5), visibilityTicksRemaining: 10));
            var collectStep = collectRun.Step();
            Assert.Contains(
                collectStep.OrderedEvents,
                item => item.Kind == RunEventKind.PowerCollected && item.Power == kind);
            Assert.Contains(
                collectStep.OrderedEvents,
                item => item.Kind == RunEventKind.PowerActivated && item.Power == kind);

            // Prove can_prevent_collision and emits_collision_prevented_event against live SnakeRun.
            var collisionRun = CreateRunWithActivePower(
                config,
                kind,
                body:
                [
                    new GridPoint(1, 1),
                    new GridPoint(1, 2),
                    new GridPoint(2, 2),
                    new GridPoint(3, 2),
                    new GridPoint(3, 1),
                    new GridPoint(2, 1),
                ],
                direction: Direction.Down,
                hungerTicksRemaining: config.StarvationTicks);
            var collisionStep = collisionRun.Step();
            Assert.Equal(canPreventCollision, collisionRun.Status == RunStatus.Running);
            Assert.Equal(
                emitsCollisionPrevented,
                collisionStep.OrderedEvents.Any(item =>
                    item.Kind == RunEventKind.CollisionPrevented && item.Power == kind));

            // Prove can_prevent_starvation against live SnakeRun (fixed hunger drain).
            var fixedHungerConfig = RunModeCatalog.CreateConfig(
                RunModeCatalog.Vibe,
                enableAdaptation: false);
            var starvationRun = CreateRunWithActivePower(
                fixedHungerConfig,
                kind,
                body: [new GridPoint(2, 5), new GridPoint(3, 5), new GridPoint(4, 5)],
                direction: Direction.Right,
                hungerTicksRemaining: 1);
            var starvationStep = starvationRun.Step();
            Assert.Equal(canPreventStarvation, starvationRun.Status == RunStatus.Running);
            if (canPreventStarvation)
            {
                Assert.Contains(
                    starvationStep.OrderedEvents,
                    item => item.Kind == RunEventKind.CollisionPrevented
                        && item.Cause == DeathCause.Starvation
                        && item.Power == kind);
            }
            else
            {
                Assert.Equal(DeathCause.Starvation, starvationRun.DeathCause);
            }
        }
    }

    [Fact]
    public void Passport_validation_filter_rejects_every_field_cleanly_on_start_match_and_start_lesson()
    {
        static JsonElement JsonValue(object? value) => JsonSerializer.SerializeToElement(value);

        static Dictionary<string, object?> ValidPassport(string actionProfile = AgentPassportV4.FourDirectionActionProfile) =>
            new(StringComparer.Ordinal)
            {
                ["schema"] = AgentPassportV4.Contract,
                ["agent_id"] = "filter-agent",
                ["policy_version"] = "policy-1",
                ["display_name"] = "Filter Agent",
                ["avatar_id"] = "redline",
                ["accent_id"] = "coil-gold",
                ["station_id"] = "global_coil",
                ["observation_profile"] = AgentPassportV4.SymbolicStepObservationProfile,
                ["action_profile"] = actionProfile,
            };

        static Dictionary<string, JsonElement> StartArgs(
            string tool,
            Dictionary<string, object?> passport,
            string? actionProfile = null)
        {
            var args = tool == "start_match"
                ? new Dictionary<string, JsonElement>(StringComparer.Ordinal)
                {
                    ["modeId"] = JsonValue("classic"),
                    ["seedVisibility"] = JsonValue("open"),
                    ["passport"] = JsonValue(passport),
                }
                : new Dictionary<string, JsonElement>(StringComparer.Ordinal)
                {
                    ["lessonId"] = JsonValue(AgentSignalSchoolCatalog.FirstTurnId),
                    ["passport"] = JsonValue(passport),
                };
            if (actionProfile is not null)
            {
                args["actionProfile"] = JsonValue(actionProfile);
            }

            return args;
        }

        static string AssertCleanRejection(
            string tool,
            Dictionary<string, JsonElement> args,
            string expectedField,
            string expectedSnippet)
        {
            var result = Assert.IsType<CallToolResult>(
                AgentToolArgumentFilter.TryValidatePassport(new CallToolRequestParams
                {
                    Name = tool,
                    Arguments = args,
                }));
            Assert.True(result.IsError);
            var text = Assert.Single(result.Content.OfType<TextContentBlock>()).Text;
            var expectedEnd = tool == "start_lesson"
                ? "No lesson was started."
                : "No match was started.";
            Assert.Contains(expectedField, text, StringComparison.Ordinal);
            Assert.Contains(expectedSnippet, text, StringComparison.Ordinal);
            Assert.Contains("vibesnake://agent/identity", text, StringComparison.Ordinal);
            Assert.EndsWith(expectedEnd, text, StringComparison.Ordinal);
            Assert.DoesNotContain("An error occurred invoking", text, StringComparison.Ordinal);
            Assert.DoesNotContain("(Parameter ", text, StringComparison.Ordinal);
            return text;
        }

        // Non-start tools, null arguments, absent/null passport, and valid passports pass cleanly.
        Assert.Throws<ArgumentNullException>(() => AgentToolArgumentFilter.TryValidatePassport(null!));
        Assert.Null(AgentToolArgumentFilter.TryValidatePassport(new CallToolRequestParams { Name = "observe_match" }));
        Assert.Null(AgentToolArgumentFilter.TryValidatePassport(new CallToolRequestParams { Name = "start_match" }));
        Assert.Null(AgentToolArgumentFilter.TryValidatePassport(new CallToolRequestParams
        {
            Name = "start_match",
            Arguments = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["modeId"] = JsonValue("classic"),
                ["seedVisibility"] = JsonValue("open"),
                ["passport"] = JsonValue(null),
            },
        }));

        foreach (var tool in new[] { "start_match", "start_lesson" })
        {
            Assert.Null(AgentToolArgumentFilter.TryValidatePassport(new CallToolRequestParams
            {
                Name = tool,
                Arguments = StartArgs(tool, ValidPassport()),
            }));
            var minimalValid = ValidPassport();
            minimalValid.Remove("observation_profile");
            minimalValid.Remove("action_profile");
            Assert.Null(AgentToolArgumentFilter.TryValidatePassport(new CallToolRequestParams
            {
                Name = tool,
                Arguments = StartArgs(tool, minimalValid),
            }));

            // Unexpected field inside passport.
            var extraField = ValidPassport();
            extraField["legacy_name"] = "nope";
            AssertCleanRejection(tool, StartArgs(tool, extraField), "unexpected field(s)", "\"legacy_name\"");

            // Missing each required field.
            foreach (var requiredField in new[]
            {
                "schema",
                "agent_id",
                "policy_version",
                "display_name",
                "avatar_id",
                "accent_id",
                "station_id",
            })
            {
                var missing = ValidPassport();
                missing.Remove(requiredField);
                AssertCleanRejection(tool, StartArgs(tool, missing), $"passport.{requiredField}", "missing");
            }

            // Wrong values and wrong JSON types for every field.
            var badSchema = ValidPassport();
            badSchema["schema"] = "vibesnake-agent-passport-v3";
            AssertCleanRejection(tool, StartArgs(tool, badSchema), "passport.schema", "\"vibesnake-agent-passport-v3\"");

            var numericSchema = ValidPassport();
            numericSchema["schema"] = 4;
            AssertCleanRejection(tool, StartArgs(tool, numericSchema), "passport.schema", "a number");

            var badAgentId = ValidPassport();
            badAgentId["agent_id"] = "bad agent!";
            AssertCleanRejection(tool, StartArgs(tool, badAgentId), "passport.agent_id", "\"bad agent!\"");

            var longAgentId = ValidPassport();
            longAgentId["agent_id"] = new string('a', 65);
            AssertCleanRejection(tool, StartArgs(tool, longAgentId), "passport.agent_id", "...");

            var numericAgentId = ValidPassport();
            numericAgentId["agent_id"] = 42;
            AssertCleanRejection(tool, StartArgs(tool, numericAgentId), "passport.agent_id", "a number");

            var badPolicy = ValidPassport();
            badPolicy["policy_version"] = "v 1";
            AssertCleanRejection(tool, StartArgs(tool, badPolicy), "passport.policy_version", "\"v 1\"");

            var untrimmedName = ValidPassport();
            untrimmedName["display_name"] = " Leading";
            AssertCleanRejection(tool, StartArgs(tool, untrimmedName), "passport.display_name", "\" Leading\"");

            var controlName = ValidPassport();
            controlName["display_name"] = "Bad\nName";
            AssertCleanRejection(tool, StartArgs(tool, controlName), "passport.display_name", "control characters");

            var longName = ValidPassport();
            longName["display_name"] = new string('x', AgentPassportV4.MaximumDisplayNameLength + 1);
            AssertCleanRejection(tool, StartArgs(tool, longName), "passport.display_name", "48 characters");

            var numericName = ValidPassport();
            numericName["display_name"] = 99;
            AssertCleanRejection(tool, StartArgs(tool, numericName), "passport.display_name", "a number");

            var badAvatar = ValidPassport();
            badAvatar["avatar_id"] = "unknown-avatar";
            var avatarText = AssertCleanRejection(
                tool,
                StartArgs(tool, badAvatar),
                "passport.avatar_id",
                "\"unknown-avatar\"");
            Assert.Contains("\"classic-signal\"", avatarText, StringComparison.Ordinal);

            var numericAvatar = ValidPassport();
            numericAvatar["avatar_id"] = 7;
            AssertCleanRejection(tool, StartArgs(tool, numericAvatar), "passport.avatar_id", "a number");

            var badAccent = ValidPassport();
            badAccent["accent_id"] = "unknown-accent";
            var accentText = AssertCleanRejection(
                tool,
                StartArgs(tool, badAccent),
                "passport.accent_id",
                "\"unknown-accent\"");
            Assert.Contains("\"signal-cyan\"", accentText, StringComparison.Ordinal);

            var badStation = ValidPassport();
            badStation["station_id"] = "unknown_station";
            var stationText = AssertCleanRejection(
                tool,
                StartArgs(tool, badStation),
                "passport.station_id",
                "\"unknown_station\"");
            Assert.Contains("\"global_coil\"", stationText, StringComparison.Ordinal);

            var badObs = ValidPassport();
            badObs["observation_profile"] = "symbolic-step-v3";
            AssertCleanRejection(
                tool,
                StartArgs(tool, badObs),
                "passport.observation_profile",
                "\"symbolic-step-v3\"");

            var nullObs = ValidPassport();
            nullObs["observation_profile"] = null;
            AssertCleanRejection(
                tool,
                StartArgs(tool, nullObs),
                "passport.observation_profile",
                "null");

            var badActionProfile = ValidPassport();
            badActionProfile["action_profile"] = "three-dir-v1";
            AssertCleanRejection(
                tool,
                StartArgs(tool, badActionProfile),
                "passport.action_profile",
                "\"three-dir-v1\"");

            var nullActionProfile = ValidPassport();
            nullActionProfile["action_profile"] = null;
            AssertCleanRejection(
                tool,
                StartArgs(tool, nullActionProfile),
                "passport.action_profile",
                "null");

            var mismatchExplicit = ValidPassport(AgentPassportV4.FourDirectionActionProfile);
            AssertCleanRejection(
                tool,
                StartArgs(tool, mismatchExplicit, AgentPassportV4.FourDirectionBurstActionProfile),
                "passport.action_profile",
                AgentPassportV4.FourDirectionBurstActionProfile);

            var mismatchOmitted = ValidPassport();
            mismatchOmitted.Remove("action_profile");
            AssertCleanRejection(
                tool,
                StartArgs(tool, mismatchOmitted, AgentPassportV4.FourDirectionBurstActionProfile),
                "passport.action_profile",
                "omitted");
        }

        // Capacity filter preflight helper branches.
        Assert.Throws<ArgumentNullException>(() => AgentToolArgumentFilter.TryValidateCapacity(null!, null));
        Assert.Null(AgentToolArgumentFilter.TryValidateCapacity(
            new CallToolRequestParams { Name = "observe_match" },
            () => "unused"));
        Assert.Null(AgentToolArgumentFilter.TryValidateCapacity(
            new CallToolRequestParams { Name = "start_match" },
            null));
        Assert.Null(AgentToolArgumentFilter.TryValidateCapacity(
            new CallToolRequestParams { Name = "start_match" },
            () => null));
        var capResult = Assert.IsType<CallToolResult>(
            AgentToolArgumentFilter.TryValidateCapacity(
                new CallToolRequestParams { Name = "start_lesson" },
                () => "The host reached its live-match capacity. No match was started."));
        Assert.True(capResult.IsError);
        Assert.Equal(
            "The host reached its live-match capacity. No match was started.",
            Assert.Single(capResult.Content.OfType<TextContentBlock>()).Text);

        using var temporary = new AgentHostTemporaryDirectory();
        var next = 0;
        using var registry = new AgentSessionRegistry(
            new ReplayStore(temporary.Path),
            () => $"match_cap_{next++}",
            () => 1UL);
        Assert.Null(registry.TryDescribeLiveCapacity());
        var handles = Enumerable.Range(0, AgentSessionRegistry.MaximumRetainedMatches)
            .Select(_ => registry.StartMatch(RunModeCatalog.ClassicId, AgentSeedVisibility.Open, null, null).MatchHandle)
            .ToArray();
        var liveCapacityMessage = Assert.IsType<string>(registry.TryDescribeLiveCapacity());
        AssertLiveCapacityMessage(liveCapacityMessage);
        _ = registry.Finish(handles[0]);
        Assert.Null(registry.TryDescribeLiveCapacity());
        registry.Dispose();
        Assert.Null(registry.TryDescribeLiveCapacity());
    }

    [Fact]
    public async Task Stdio_host_passport_rejections_and_live_capacity_return_clean_recoverable_errors()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        using var temporary = new AgentHostTemporaryDirectory();
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "Vibe Snake Passport & Capacity Voice Test",
            Command = "dotnet",
            Arguments = [ResolveHostAssemblyForChildProcess()],
            EnvironmentVariables = new Dictionary<string, string?>
            {
                [AgentHostDataPaths.UserDataRootEnvironmentVariable] = temporary.Path,
            },
            ShutdownTimeout = TimeSpan.FromSeconds(5),
        });

        await using var client = await McpClient.CreateAsync(
            transport,
            new McpClientOptions
            {
                ProtocolVersion = Program.McpProtocolVersion,
                InitializationTimeout = TimeSpan.FromSeconds(15),
                DiscoverProbeTimeout = TimeSpan.FromSeconds(15),
                ClientInfo = new Implementation
                {
                    Name = "vibesnake-passport-capacity-test",
                    Version = "1.0.0",
                },
            },
            cancellationToken: timeout.Token);

        static Dictionary<string, object?> BasePassport() => new(StringComparer.Ordinal)
        {
            ["schema"] = AgentPassportV4.Contract,
            ["agent_id"] = "voice-agent",
            ["policy_version"] = "v1",
            ["display_name"] = "Voice Agent",
            ["avatar_id"] = "redline",
            ["accent_id"] = "coil-gold",
            ["station_id"] = "global_coil",
            ["observation_profile"] = AgentPassportV4.SymbolicStepObservationProfile,
            ["action_profile"] = AgentPassportV4.FourDirectionActionProfile,
        };

        var cases = new (string Field, string ExpectedSnippet, Action<Dictionary<string, object?>> Mutate, string? ActionProfile)[]
        {
            ("passport.schema", "\"vibesnake-agent-passport-v3\"", p => p["schema"] = "vibesnake-agent-passport-v3", null),
            ("passport.agent_id", "missing", p => p.Remove("agent_id"), null),
            ("passport.policy_version", "\"bad version\"", p => p["policy_version"] = "bad version", null),
            ("passport.display_name", "\"  spaced  \"", p => p["display_name"] = "  spaced  ", null),
            ("passport.avatar_id", "\"ghost-snake\"", p => p["avatar_id"] = "ghost-snake", null),
            ("passport.accent_id", "\"neon-pink\"", p => p["accent_id"] = "neon-pink", null),
            ("passport.station_id", "\"pirate_fm\"", p => p["station_id"] = "pirate_fm", null),
            ("passport.observation_profile", "\"symbolic-step-v3\"", p => p["observation_profile"] = "symbolic-step-v3", null),
            ("passport.action_profile", "\"four-direction-burst-v1\"", _ => { }, AgentPassportV4.FourDirectionBurstActionProfile),
        };

        foreach (var tool in new[] { "start_match", "start_lesson" })
        {
            var expectedEnd = tool == "start_lesson"
                ? "No lesson was started."
                : "No match was started.";
            foreach (var (field, snippet, mutate, actionProfile) in cases)
            {
                var passport = BasePassport();
                mutate(passport);
                var arguments = tool == "start_match"
                    ? new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["modeId"] = "classic",
                        ["seedVisibility"] = "open",
                        ["passport"] = passport,
                    }
                    : new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["lessonId"] = AgentSignalSchoolCatalog.FirstTurnId,
                        ["passport"] = passport,
                    };
                if (actionProfile is not null)
                {
                    arguments["actionProfile"] = actionProfile;
                }

                var rejected = await client.CallToolAsync(
                    tool,
                    arguments,
                    cancellationToken: timeout.Token);
                Assert.True(rejected.IsError == true);
                var text = Assert.Single(rejected.Content.OfType<TextContentBlock>()).Text;
                Assert.Contains(field, text, StringComparison.Ordinal);
                Assert.Contains(snippet, text, StringComparison.Ordinal);
                Assert.Contains("vibesnake://agent/identity", text, StringComparison.Ordinal);
                Assert.EndsWith(expectedEnd, text, StringComparison.Ordinal);
                Assert.DoesNotContain("An error occurred invoking", text, StringComparison.Ordinal);
                Assert.DoesNotContain("(Parameter ", text, StringComparison.Ordinal);
            }
        }

        // Fill all 8 live-match slots (proving none of the rejected passport calls consumed a slot).
        var liveHandles = new List<string>(AgentSessionRegistry.MaximumRetainedMatches);
        for (var index = 0; index < AgentSessionRegistry.MaximumRetainedMatches; index++)
        {
            var started = await client.CallToolAsync(
                "start_match",
                new Dictionary<string, object?>
                {
                    ["modeId"] = "classic",
                    ["seedVisibility"] = "open",
                    ["gameplaySeed"] = (index + 1).ToString(CultureInfo.InvariantCulture),
                },
                cancellationToken: timeout.Token);
            Assert.False(started.IsError == true);
            liveHandles.Add(
                Assert.IsType<JsonElement>(started.StructuredContent)
                    .GetProperty("match_handle")
                    .GetString()!);
        }

        var capacityMatch = await client.CallToolAsync(
            "start_match",
            new Dictionary<string, object?>
            {
                ["modeId"] = "classic",
                ["seedVisibility"] = "open",
            },
            cancellationToken: timeout.Token);
        Assert.True(capacityMatch.IsError == true);
        var capacityMatchText = Assert.Single(capacityMatch.Content.OfType<TextContentBlock>()).Text;
        AssertLiveCapacityMessage(capacityMatchText);
        Assert.DoesNotContain("An error occurred invoking", capacityMatchText, StringComparison.Ordinal);
        Assert.DoesNotContain("(Parameter ", capacityMatchText, StringComparison.Ordinal);

        var capacityLesson = await client.CallToolAsync(
            "start_lesson",
            new Dictionary<string, object?>
            {
                ["lessonId"] = AgentSignalSchoolCatalog.FirstTurnId,
            },
            cancellationToken: timeout.Token);
        Assert.True(capacityLesson.IsError == true);
        var capacityLessonText = Assert.Single(capacityLesson.Content.OfType<TextContentBlock>()).Text;
        AssertLiveCapacityMessage(capacityLessonText);
        Assert.DoesNotContain("An error occurred invoking", capacityLessonText, StringComparison.Ordinal);
        Assert.DoesNotContain("(Parameter ", capacityLessonText, StringComparison.Ordinal);

        var finished = await client.CallToolAsync(
            "finish_match",
            new Dictionary<string, object?> { ["matchHandle"] = liveHandles[0] },
            cancellationToken: timeout.Token);
        Assert.False(finished.IsError == true);

        var recovered = await client.CallToolAsync(
            "start_match",
            new Dictionary<string, object?>
            {
                ["modeId"] = "classic",
                ["seedVisibility"] = "open",
            },
            cancellationToken: timeout.Token);
        Assert.False(recovered.IsError == true);
    }

    private static SnakeRun CreateRunWithActivePower(
        RunConfig config,
        PowerKind kind,
        IReadOnlyList<GridPoint> body,
        Direction direction,
        int hungerTicksRemaining) =>
        SnakeRun.CreateForTesting(
            config,
            body,
            direction,
            food: new GridPoint(20, 20),
            hungerTicksRemaining: hungerTicksRemaining,
            shieldTicksRemaining: kind == PowerKind.Shield ? 5 : 0,
            phaseShiftTicksRemaining: kind == PowerKind.PhaseShift ? 5 : 0,
            lastStandHeld: kind == PowerKind.LastStand,
            slowMoTicksRemaining: kind == PowerKind.SlowMo ? 5 : 0,
            boostTicksRemaining: kind == PowerKind.Boost ? 5 : 0,
            magnetTicksRemaining: kind == PowerKind.Magnet ? 5 : 0,
            gluttonyTicksRemaining: kind == PowerKind.Gluttony ? 5 : 0,
            baitPosition: kind == PowerKind.Bait ? new GridPoint(10, 10) : null,
            detachedObstacles: kind == PowerKind.SegmentDetach ? [new GridPoint(15, 15)] : null,
            detachedObstacleTicksRemaining: kind == PowerKind.SegmentDetach ? 5 : 0);

    [Fact]
    public async Task Named_pipe_viewer_is_one_time_read_only_and_receives_latest_frames()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var temporary = new AgentHostTemporaryDirectory();
        using var registry = CreateRegistry(temporary.Path);
        var started = registry.StartMatch(
            RunModeCatalog.ClassicId,
            AgentSeedVisibility.Open,
            "654",
            maximumSteps: 2,
            watchEnabled: true);
        var connection = Assert.IsType<AgentViewerConnectionV1>(started.Viewer);
        Assert.Equal(AgentViewerConnectionV1.Contract, connection.Schema);
        Assert.Equal("named-pipe", connection.Transport);
        Assert.NotEmpty(connection.RetentionPolicy);

        await using var pipe = new NamedPipeClientStream(
            ".",
            connection.PipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(timeout.Token);
        var token = Encoding.ASCII.GetBytes(connection.AccessToken + "\n");
        await pipe.WriteAsync(token, timeout.Token);
        await pipe.FlushAsync(timeout.Token);
        using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
        var initialLine = await reader.ReadLineAsync(timeout.Token);
        using var initialFrame = JsonDocument.Parse(Assert.IsType<string>(initialLine));
        Assert.Equal(0, initialFrame.RootElement.GetProperty("sequence").GetInt64());
        Assert.Equal(0, initialFrame.RootElement.GetProperty("observation").GetProperty("tick").GetInt32());

        _ = registry.PlayMove(
            started.MatchHandle,
            "view-move",
            started.Observation.Tick,
            started.Observation.StateHash,
            AgentAction.Up);
        var movedLine = await reader.ReadLineAsync(timeout.Token);
        using var movedFrame = JsonDocument.Parse(Assert.IsType<string>(movedLine));
        Assert.Equal(1, movedFrame.RootElement.GetProperty("sequence").GetInt64());
        Assert.Equal(1, movedFrame.RootElement.GetProperty("observation").GetProperty("tick").GetInt32());
        Assert.Equal(1, registry.Observe(started.MatchHandle).Tick);
    }

    [Fact]
    public async Task Viewer_server_retains_only_the_newest_unsent_frame()
    {
        using var server = new AgentViewerServer(
            "t_" + Guid.NewGuid().ToString("N")[..16],
            [4, 5, 6]);
        var session = new AgentMatchSession(
            new AgentMatchOptions(
                "coalesced-server",
                RunModeCatalog.ClassicId,
                RunModeCatalog.CurrentModeVersion,
                7UL,
                AgentSeedVisibility.Open,
                maximumSteps: 2),
            server);
        var initial = session.Observe();
        var first = session.SubmitAction(new AgentActionRequest(
            "server-first",
            initial.Tick,
            initial.StateHash,
            AgentAction.Up));
        _ = session.SubmitAction(new AgentActionRequest(
            "server-second",
            first.Observation.Tick,
            first.Observation.StateHash,
            AgentAction.Right));
        using var client = new AgentViewerClient(server.PipeName, server.AccessToken);

        var delivery = await TakeViewerDeliveryAsync(client, minimumSequence: 2);

        Assert.Equal(2, delivery.Frame.Sequence);
        Assert.Equal(2, delivery.CoalescedFrames);
        Assert.Equal(AgentViewerOperationKind.Step, delivery.Frame.Operation);
        Assert.Equal(1, delivery.Frame.StepsAdvanced);
        Assert.Equal(AgentMatchEndReason.StepLimit, delivery.Frame.EndReason);
    }

    [Fact]
    public void Viewer_server_validates_capabilities_and_registry_disposal()
    {
        Assert.ThrowsAny<ArgumentException>(() => new AgentViewerServer("bad pipe", [1]));
        Assert.Throws<ArgumentException>(() => new AgentViewerServer(
            new string('a', AgentViewerTransport.MaximumPipeNameLength + 1),
            [1]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AgentViewerServer("valid", []));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new AgentViewerServer("valid", new byte[65]));

        using var server = new AgentViewerServer(
            "t_" + Guid.NewGuid().ToString("N")[..16],
            [1, 2, 3]);
        Assert.Throws<ArgumentNullException>(() => server.TryPublish(null!));
        var initialObservation = new AgentMatchSession(new AgentMatchOptions(
            "frame",
            RunModeCatalog.ClassicId,
            RunModeCatalog.CurrentModeVersion,
            1UL,
            AgentSeedVisibility.Open)).Observe();
        Assert.True(server.TryPublish(new AgentViewerFrameV9(
            AgentViewerFrameV9.Contract,
            0,
            AgentViewerOperationKind.Initial,
            StartTick: initialObservation.Tick,
            StartStateHash: initialObservation.StateHash,
            StepsAdvanced: 0,
            BurstStopReason: null,
            BurstStopEvent: null,
            initialObservation,
            SurvivalFor(initialObservation),
            AgentMatchEndReason.None,
            VerifiedResultAvailable: false)));
        server.Dispose();
        var secondObservation = new AgentMatchSession(new AgentMatchOptions(
            "frame-two",
            RunModeCatalog.ClassicId,
            RunModeCatalog.CurrentModeVersion,
            2UL,
            AgentSeedVisibility.Open)).Observe();
        Assert.False(server.TryPublish(new AgentViewerFrameV9(
            AgentViewerFrameV9.Contract,
            1,
            AgentViewerOperationKind.Initial,
            StartTick: secondObservation.Tick,
            StartStateHash: secondObservation.StateHash,
            StepsAdvanced: 0,
            BurstStopReason: null,
            BurstStopEvent: null,
            secondObservation,
            SurvivalFor(secondObservation),
            AgentMatchEndReason.None,
            VerifiedResultAvailable: false)));

        using var temporary = new AgentHostTemporaryDirectory();
        var registry = CreateRegistry(temporary.Path);
        registry.Dispose();
        registry.Dispose();
        Assert.Throws<ObjectDisposedException>(() => registry.StartMatch(
            RunModeCatalog.ClassicId,
            AgentSeedVisibility.Open,
            null,
            null));
        Assert.Throws<ObjectDisposedException>(() => registry.Observe("match_test"));
    }

    private static AgentSessionRegistry CreateRegistry(
        string root,
        string handle = "match_test",
        ulong seed = 123UL) =>
        new(
            new ReplayStore(root),
            () => handle,
            () => seed,
            archiveStore: new AgentExhibitionArchiveStore(root));

    private static SignalSchoolQualificationMeasurement MeasureQualificationRoute(
        AgentSignalLessonDefinitionV2 definition,
        string actionProfile,
        string root)
    {
        var serializerOptions = Program.CreateSerializerOptions();
        var handle = $"match_route-{definition.Id}";
        using var registry = CreateRegistry(root, handle, definition.PracticeSeed);
        var tools = new McpAgentTools(registry);
        var requestUtf8Bytes = JsonSerializer.SerializeToUtf8Bytes(
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["lessonId"] = definition.Id,
                ["actionProfile"] = actionProfile,
            },
            serializerOptions).Length;
        var started = tools.StartLesson(definition.Id, actionProfile: actionProfile);
        var responseUtf8Bytes = JsonSerializer.SerializeToUtf8Bytes(
            started,
            serializerOptions).Length;
        var actionCalls = 0;
        var observation = started.Observation;
        AgentMatchSummaryV5? result = null;

        AgentMatchSummaryV5? Submit(string key, AgentAction action)
        {
            actionCalls++;
            if (actionProfile == AgentPassportV4.FourDirectionActionProfile)
            {
                requestUtf8Bytes += JsonSerializer.SerializeToUtf8Bytes(
                    new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["matchHandle"] = handle,
                        ["idempotencyKey"] = key,
                        ["expectedTick"] = observation.Tick,
                        ["expectedStateHash"] = observation.StateHash,
                        ["action"] = action,
                    },
                    serializerOptions).Length;
                var response = tools.PlayMove(
                    handle,
                    key,
                    observation.Tick,
                    observation.StateHash,
                    action);
                responseUtf8Bytes += JsonSerializer.SerializeToUtf8Bytes(
                    response,
                    serializerOptions).Length;
                observation = response.Observation;
                return response.MatchResult;
            }

            Assert.Equal(AgentPassportV4.FourDirectionBurstActionProfile, actionProfile);
            var maximumSteps = AgentLessonRouteDriver.ChooseBurstMaximumSteps(
                definition.Id,
                observation,
                action);
            requestUtf8Bytes += JsonSerializer.SerializeToUtf8Bytes(
                new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["matchHandle"] = handle,
                    ["idempotencyKey"] = key,
                    ["expectedTick"] = observation.Tick,
                    ["expectedStateHash"] = observation.StateHash,
                    ["initialAction"] = action,
                    ["maximumSteps"] = maximumSteps,
                },
                serializerOptions).Length;
            var burst = tools.PlayBurst(
                handle,
                key,
                observation.Tick,
                observation.StateHash,
                action,
                maximumSteps);
            responseUtf8Bytes += JsonSerializer.SerializeToUtf8Bytes(
                burst,
                serializerOptions).Length;
            observation = burst.Observation;
            return burst.MatchResult;
        }

        var keyPrefix = $"route-{definition.Id}";
        if (definition.Id == AgentSignalSchoolCatalog.FirstTurnId)
        {
            result = Submit(
                $"{keyPrefix}-reversal",
                AgentLessonRouteDriver.OppositeAction(observation));
        }

        for (var step = 0; step < definition.MaximumSteps && result is null; step++)
        {
            if (observation.LessonProgress!.AllRequirementsSatisfied)
            {
                break;
            }

            result = Submit(
                $"{keyPrefix}-{step}",
                AgentLessonRouteDriver.ChooseAction(definition.Id, observation));
        }

        requestUtf8Bytes += JsonSerializer.SerializeToUtf8Bytes(
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["matchHandle"] = handle,
            },
            serializerOptions).Length;
        var finished = tools.FinishMatch(handle);
        responseUtf8Bytes += JsonSerializer.SerializeToUtf8Bytes(
            finished,
            serializerOptions).Length;
        Assert.True(
            finished.LessonOutcome!.AllRequirementsSatisfied,
            $"{definition.Id}/{actionProfile}: first unmet "
            + finished.LessonOutcome.FirstUnmetRequirementId);
        Assert.Equal(AgentLessonReviewCode.TargetReached, finished.LessonOutcome.ReviewCode);
        return new SignalSchoolQualificationMeasurement(
            definition.Id,
            actionProfile,
            actionCalls,
            requestUtf8Bytes,
            responseUtf8Bytes,
            checked(requestUtf8Bytes + responseUtf8Bytes));
    }

    private static void AssertSummary(
        AgentMatchSummaryV5 result,
        string expectedHandle,
        string expectedSeed)
    {
        Assert.Equal(AgentMatchSummaryV5.Contract, result.Schema);
        Assert.Equal(expectedHandle, result.MatchHandle);
        Assert.Equal(expectedSeed, result.GameplaySeed);
        Assert.Equal(AgentMatchLifecycle.Completed, result.Lifecycle);
        Assert.Equal(AgentMatchEndReason.StepLimit, result.EndReason);
        Assert.Equal(ReplayVerificationCode.Verified, result.ReplayVerificationCode);
    }

    private sealed class AgentHostTemporaryDirectory : IDisposable
    {
        public AgentHostTemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "VibeSnakeAgentHostTests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }

    private sealed record SignalSchoolQualificationMeasurement(
        string LessonId,
        string ActionProfile,
        int ActionCalls,
        int RequestUtf8Bytes,
        int ResponseUtf8Bytes,
        int TotalUtf8Bytes);

    private static void AssertLiveCapacityMessage(string message, long? seconds = null)
    {
        Assert.Contains("live-match capacity", message, StringComparison.Ordinal);
        Assert.Contains(
            AgentSessionRegistry.MaximumRetainedMatches.ToString(CultureInfo.InvariantCulture)
                + " of "
                + AgentSessionRegistry.MaximumRetainedMatches.ToString(CultureInfo.InvariantCulture)
                + " retained matches are live",
            message,
            StringComparison.Ordinal);
        Assert.Contains(
            "Finish a match this client still holds",
            message,
            StringComparison.Ordinal);
        Assert.Contains(
            "recoverable only by the client that holds them",
            message,
            StringComparison.Ordinal);
        Assert.Contains(
            "cannot list a handle the client has lost",
            message,
            StringComparison.Ordinal);
        Assert.Contains("No match was started", message, StringComparison.Ordinal);
        Assert.DoesNotContain("(Parameter", message, StringComparison.Ordinal);
        const string marker = "reclaimed in ";
        var start = message.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0);
        var number = message[(start + marker.Length)..].Split(' ', 2)[0];
        Assert.True(long.TryParse(
            number,
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out var parsed));
        if (seconds is long expected)
        {
            Assert.Equal(expected, parsed);
        }
        else
        {
            Assert.InRange(
                parsed,
                1,
                AgentSessionRegistry.LiveMatchIdleLeaseMinutes * 60L);
        }
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private long _timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _timestamp;

        public void Advance(TimeSpan duration) => _timestamp += duration.Ticks;
    }
}
