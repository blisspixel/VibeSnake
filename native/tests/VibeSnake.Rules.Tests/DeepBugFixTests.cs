using System.Text.Json.Nodes;
using VibeSnake.Persistence;
using VibeSnake.Rules;
using Xunit;

namespace VibeSnake.Rules.Tests;

public sealed class DeepBugFixTests
{
    [Fact]
    public void Replay_recorder_does_not_diverge_when_profile_unlocks_suppress_terminal_achievement()
    {
        var config = new RunConfig(
            Width: 10,
            Height: 10,
            EnableAchievementCandidates: true,
            EnableStarvation: true,
            StarvationTicks: 1,
            PowerSpawnIntervalTicks: 0);
        var run = SnakeRun.CreateForTesting(
            config,
            [new GridPoint(3, 5), new GridPoint(4, 5), new GridPoint(5, 5)],
            Direction.Right,
            new GridPoint(6, 5),
            hungerTicksRemaining: 1,
            randomState: 123UL);
        run.ApplyProfileUnlocks(new HashSet<string>(StringComparer.Ordinal) { "first_bite" });
        var recorder = new RunReplayRecorder(run);

        var eatStep = run.Step();
        Assert.Equal(RunStatus.Running, run.Status);
        Assert.True(recorder.TryCompleteStep(eatStep, run));

        // Step 2 starves (StarvationTicks == 1) after eating 1 food, so terminal achievement "first_bite" is suppressed.
        var terminalStep = run.Step();
        Assert.Equal(RunStatus.Dead, run.Status);
        Assert.DoesNotContain(terminalStep.OrderedEvents, e => e.Kind == RunEventKind.AchievementCandidate);
        Assert.True(recorder.TryCompleteStep(terminalStep, run));
        Assert.Equal(ReplayRecordingState.Recording, recorder.State);

        var finished = recorder.Finish(run);
        Assert.True(finished.IsSuccessful);
        Assert.NotNull(finished.Replay);
        Assert.Equal(ReplayVerificationCode.Verified, finished.Replay!.Verify().Code);
    }

    [Fact]
    public void Stepping_onto_departing_tail_still_collides_with_overlapping_obstacle_or_duplicate_body()
    {
        var config = new RunConfig(
            Width: 10,
            Height: 10,
            EnableStarvation: false,
            PowerSpawnIntervalTicks: 0);
        var obstacleRun = SnakeRun.CreateForTesting(
            config,
            [new GridPoint(5, 5), new GridPoint(5, 6), new GridPoint(4, 6), new GridPoint(4, 5)],
            Direction.Right,
            new GridPoint(0, 0),
            hungerTicksRemaining: 100,
            detachedObstacles: [new GridPoint(5, 5)],
            detachedObstacleTicksRemaining: 10,
            randomState: 7UL);
        _ = obstacleRun.Step();
        Assert.Equal(RunStatus.Dead, obstacleRun.Status);
        Assert.Equal(DeathCause.SelfCollision, obstacleRun.DeathCause);

        var duplicateRun = SnakeRun.CreateForTesting(
            config,
            [
                new GridPoint(5, 5),
                new GridPoint(5, 6),
                new GridPoint(6, 6),
                new GridPoint(6, 5),
                new GridPoint(5, 5),
                new GridPoint(4, 5),
                new GridPoint(4, 4),
                new GridPoint(5, 4),
            ],
            Direction.Down,
            new GridPoint(0, 0),
            hungerTicksRemaining: 100,
            randomState: 7UL);
        _ = duplicateRun.Step();
        Assert.Equal(RunStatus.Dead, duplicateRun.Status);
        Assert.Equal(DeathCause.SelfCollision, duplicateRun.DeathCause);
    }

    [Fact]
    public void Ai_controller_avoids_lethal_body_on_final_phase_shift_tick()
    {
        var config = new RunConfig(
            Width: 10,
            Height: 10,
            EnableStarvation: false,
            PowerSpawnIntervalTicks: 0);
        var run = SnakeRun.CreateForTesting(
            config,
            [
                new GridPoint(7, 6),
                new GridPoint(6, 6),
                new GridPoint(6, 5),
                new GridPoint(6, 4),
                new GridPoint(5, 4),
                new GridPoint(4, 4),
                new GridPoint(4, 5),
                new GridPoint(5, 5),
            ],
            Direction.Right,
            new GridPoint(7, 5),
            hungerTicksRemaining: 100,
            phaseShiftTicksRemaining: 1,
            randomState: 9UL);

        var controller = new AiPersonalityController(AiPersonalityCatalog.GetBuiltIn("balanced"), 9UL);
        var decision = controller.SelectDecision(run);
        Assert.Equal(Direction.Down, decision.Direction);
    }

    [Fact]
    public void Work_unit_estimate_accounts_for_power_offers_during_shield_and_magnet_pull_eat()
    {
        var config = new RunConfig(
            Width: 10,
            Height: 10,
            EnablePowerDecisionOffers: true,
            AvoidFoodGeodesicPowerOffers: false,
            PowerSpawnIntervalTicks: 5,
            EnableStarvation: false);
        var shieldRun = SnakeRun.CreateForTesting(
            config,
            [new GridPoint(3, 5), new GridPoint(4, 5), new GridPoint(5, 5)],
            Direction.Right,
            new GridPoint(0, 0),
            hungerTicksRemaining: 100,
            shieldTicksRemaining: 10,
            powerSpawnTicksElapsed: 4,
            randomState: 11UL);

        Assert.True(shieldRun.GetNextStepVerificationWorkUnits() >= 204);

        var magnetRun = SnakeRun.CreateForTesting(
            config with { PowerSpawnIntervalTicks = 0 },
            [new GridPoint(3, 5), new GridPoint(4, 5), new GridPoint(5, 5)],
            Direction.Right,
            new GridPoint(7, 5),
            hungerTicksRemaining: 100,
            magnetTicksRemaining: 5,
            randomState: 11UL);

        Assert.True(magnetRun.GetNextStepVerificationWorkUnits() >= 104);
    }

    [Fact]
    public void Replay_verify_allows_preexisting_shrinking_pickup_with_zero_spawn_interval()
    {
        var config = new RunConfig(
            Width: 10,
            Height: 10,
            EnableStarvation: false,
            PowerSpawnIntervalTicks: 0);
        var body = new List<GridPoint>();
        for (var i = 0; i < 8; i++)
        {
            body.Add(new GridPoint(i, 5));
        }

        var run = SnakeRun.CreateForTesting(
            config,
            body,
            Direction.Right,
            new GridPoint(0, 0),
            hungerTicksRemaining: 100,
            powerPickup: new PowerPickup(PowerKind.SegmentDetach, new GridPoint(8, 5), 10),
            randomState: 13UL);
        var recorder = new RunReplayRecorder(run);
        for (var i = 0; i < 3; i++)
        {
            var result = run.Step();
            Assert.True(recorder.TryCompleteStep(result, run));
        }

        var finished = recorder.Finish(run);
        Assert.True(finished.IsSuccessful);
        var verification = finished.Replay!.Verify(maximumWorkUnits: 38);
        Assert.Equal(ReplayVerificationCode.Verified, verification.Code);
    }

    [Fact]
    public void Restore_rejects_negative_detached_timer_and_excessive_combo_or_session_counters()
    {
        var run = SnakeRun.Create(99UL, new RunConfig(Width: 10, Height: 10));
        var baseNode = JsonNode.Parse(run.SerializeCanonicalState())!.AsObject();

        var negativeTimer = JsonNode.Parse(baseNode.ToJsonString())!.AsObject();
        negativeTimer["detachedObstacles"] = new JsonArray
        {
            new JsonObject { ["x"] = 0, ["y"] = 0 },
        };
        negativeTimer["detachedObstacleTicksRemaining"] = -1;
        Assert.Throws<InvalidDataException>(() => SnakeRun.RestoreCanonicalState(negativeTimer.ToJsonString()));

        var hugeCombo = JsonNode.Parse(baseNode.ToJsonString())!.AsObject();
        hugeCombo["comboCount"] = int.MaxValue;
        hugeCombo["sessionFoodEaten"] = int.MaxValue;
        Assert.Throws<InvalidDataException>(() => SnakeRun.RestoreCanonicalState(hugeCombo.ToJsonString()));

        var hugeSession = JsonNode.Parse(baseNode.ToJsonString())!.AsObject();
        hugeSession["sessionWraps"] = int.MaxValue;
        Assert.Throws<InvalidDataException>(() => SnakeRun.RestoreCanonicalState(hugeSession.ToJsonString()));
    }

    [Fact]
    public void Starving_on_power_pickup_round_trips_through_canonical_restore()
    {
        var config = new RunConfig(
            Width: 10,
            Height: 10,
            EnableStarvation: true,
            StarvationTicks: 10,
            PowerSpawnIntervalTicks: 100,
            PowerVisibleTicks: 50);
        var baseRun = SnakeRun.Create(17UL, config);
        var state = JsonNode.Parse(baseRun.SerializeCanonicalState())!.AsObject();
        var head = baseRun.Head;
        var nextCell = head.Add(Direction.Right.Offset()).Wrap(config.Width, config.Height);
        state["hungerTicksRemaining"] = 1;
        state["food"] = new JsonObject
        {
            ["x"] = (nextCell.X + 4) % config.Width,
            ["y"] = (nextCell.Y + 4) % config.Height,
        };
        state["powerPickup"] = new JsonObject
        {
            ["kind"] = (int)PowerKind.Shield,
            ["position"] = new JsonObject { ["x"] = nextCell.X, ["y"] = nextCell.Y },
            ["visibilityTicksRemaining"] = 10,
        };

        var run = SnakeRun.RestoreCanonicalState(state.ToJsonString());
        run.Step();
        Assert.Equal(RunStatus.Dead, run.Status);
        Assert.Equal(DeathCause.Starvation, run.DeathCause);
        Assert.NotNull(run.PowerPickup);
        Assert.Equal(run.Head, run.PowerPickup!.Position);

        var exported = run.SerializeCanonicalState();
        var restored = SnakeRun.RestoreCanonicalState(exported);
        Assert.Equal(run.ComputeStateHash(), restored.ComputeStateHash());
    }

    [Fact]
    public void Phase_shift_overlapping_body_longer_than_grid_area_round_trips_through_restore()
    {
        var config = new RunConfig(
            Width: 4,
            Height: 4,
            EnableStarvation: false,
            PowerSpawnIntervalTicks: 0);
        var baseRun = SnakeRun.Create(23UL, config);
        var state = JsonNode.Parse(baseRun.SerializeCanonicalState())!.AsObject();
        var body = new JsonArray();
        for (var i = 0; i < 18; i++)
        {
            body.Add(new JsonObject { ["x"] = i % 2, ["y"] = 0 });
        }

        state["body"] = body;
        state["food"] = new JsonObject { ["x"] = 3, ["y"] = 3 };
        state["phaseShiftTicksRemaining"] = 10;

        var restored = SnakeRun.RestoreCanonicalState(state.ToJsonString());
        Assert.Equal(18, restored.Body.Count);
        var roundTripped = SnakeRun.RestoreCanonicalState(restored.SerializeCanonicalState());
        Assert.Equal(restored.ComputeStateHash(), roundTripped.ComputeStateHash());
    }

    [Fact]
    public void Ai_personality_avoids_duplicate_tail_coordinate_after_phase_shift()
    {
        var config = new RunConfig(
            Width: 10,
            Height: 10,
            EnableStarvation: false,
            PowerSpawnIntervalTicks: 0);
        var baseRun = SnakeRun.Create(5UL, config);
        var state = JsonNode.Parse(baseRun.SerializeCanonicalState())!.AsObject();
        // Tail at (5,5) is ALSO duplicated at index 2, so stepping onto (5,5) is lethal
        // when PhaseShiftTicksRemaining == 1! Put food right at (5,5) to tempt the AI.
        state["body"] = new JsonArray
        {
            new JsonObject { ["x"] = 5, ["y"] = 5 },
            new JsonObject { ["x"] = 4, ["y"] = 5 },
            new JsonObject { ["x"] = 5, ["y"] = 5 },
            new JsonObject { ["x"] = 5, ["y"] = 6 },
            new JsonObject { ["x"] = 6, ["y"] = 6 },
            new JsonObject { ["x"] = 6, ["y"] = 5 },
        };
        state["direction"] = (int)Direction.Up;
        state["food"] = new JsonObject { ["x"] = 5, ["y"] = 4 };
        state["phaseShiftTicksRemaining"] = 1;

        var run = SnakeRun.RestoreCanonicalState(state.ToJsonString());
        var ai = new AiPersonalityController(AiPersonalityCatalog.GetBuiltIn("balanced"), 1UL);
        var chosen = ai.SelectDecision(run).Direction;
        Assert.NotEqual(Direction.Left, chosen);
    }

    [Fact]
    public void Score_history_normalizes_control_chars_and_truncation_whitespace()
    {
        Assert.Equal("Anonymous", ScoreHistoryDocument.NormalizePlayerLabel("\t\r\n\u0007"));
        Assert.Equal("Ace", ScoreHistoryDocument.NormalizePlayerLabel("\u0001Ace\u0002"));
        var padded = "A" + new string(' ', ScoreHistoryDocument.MaximumPlayerLabelCharacters) + "B";
        Assert.Equal("A", ScoreHistoryDocument.NormalizePlayerLabel(padded));
    }

    [Fact]
    public void Spectator_league_rejects_null_entries_and_overflowing_counts()
    {
        var defaults = SpectatorLeagueDocument.CreateDefaults();
        var json = defaults.SerializeCanonical();
        var root = JsonNode.Parse(json)!.AsObject();
        root["standings"]!.AsArray()[0] = null;
        Assert.Equal(SpectatorLeagueLoadCode.InvalidField, SpectatorLeagueDocument.Read(root.ToJsonString()).Code);

        var overflowRoot = JsonNode.Parse(json)!.AsObject();
        var first = overflowRoot["standings"]!.AsArray()[0]!.AsObject();
        first["matches"] = 0;
        first["wins"] = int.MaxValue;
        first["losses"] = int.MaxValue;
        first["ties"] = 2;
        Assert.Equal(SpectatorLeagueLoadCode.InvalidField, SpectatorLeagueDocument.Read(overflowRoot.ToJsonString()).Code);
    }

    [Fact]
    public void Audio_mix_allocator_does_not_evict_same_cue_when_bus_denies_request()
    {
        var allocator = new AudioMixAllocator(
            new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["sfx"] = 1,
                ["ui"] = 1,
            });
        var lowSameCue = allocator.Request(new AudioMixRequest(
            CueId: "ping",
            Bus: "sfx",
            Priority: 10,
            RequestedAtMilliseconds: 0,
            CooldownMilliseconds: 0,
            MaximumPolyphony: 1,
            ExpectedDurationMilliseconds: 1000,
            MayInterruptLowerPriority: true,
            MusicDuckDecibels: 0.0f));
        Assert.Equal(AudioMixDecisionCode.Granted, lowSameCue.Code);

        var highUiBlocker = allocator.Request(new AudioMixRequest(
            CueId: "alarm",
            Bus: "ui",
            Priority: 90,
            RequestedAtMilliseconds: 10,
            CooldownMilliseconds: 0,
            MaximumPolyphony: 1,
            ExpectedDurationMilliseconds: 1000,
            MayInterruptLowerPriority: true,
            MusicDuckDecibels: 0.0f));
        Assert.Equal(AudioMixDecisionCode.Granted, highUiBlocker.Code);

        // Requests cue "ping" on full "ui" bus with priority 50 (higher than sfx ping=10,
        // lower than ui alarm=90). Must be suppressed without killing sfx ping!
        var denied = allocator.Request(new AudioMixRequest(
            CueId: "ping",
            Bus: "ui",
            Priority: 50,
            RequestedAtMilliseconds: 20,
            CooldownMilliseconds: 0,
            MaximumPolyphony: 1,
            ExpectedDurationMilliseconds: 1000,
            MayInterruptLowerPriority: true,
            MusicDuckDecibels: 0.0f));
        Assert.Equal(AudioMixDecisionCode.SuppressedByPriority, denied.Code);
        Assert.Equal(2, allocator.ActiveVoiceCount);
    }
}
