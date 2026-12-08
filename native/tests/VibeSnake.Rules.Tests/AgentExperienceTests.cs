using VibeSnake.AgentPlay;
using VibeSnake.Rules;

namespace VibeSnake.Rules.Tests;

public sealed class AgentExperienceTests
{
    [Fact]
    public void Burst_stop_policy_is_closed_and_ignores_routine_events()
    {
        Assert.Equal("decision-event-stop-v1", AgentBurstPolicy.Contract);
        Assert.Equal(15, AgentBurstPolicy.Stops.Count);
        Assert.DoesNotContain(RunEventKind.DirectionChanged, AgentBurstPolicy.Stops);
        Assert.DoesNotContain(RunEventKind.Moved, AgentBurstPolicy.Stops);
        Assert.DoesNotContain(RunEventKind.ScoreChanged, AgentBurstPolicy.Stops);
        Assert.DoesNotContain(RunEventKind.HungerReset, AgentBurstPolicy.Stops);
        Assert.True(AgentBurstPolicy.TryGetStopEvent(
            [
                new RunEventDetail(RunEventKind.Moved),
                new RunEventDetail(RunEventKind.AteFood),
                new RunEventDetail(RunEventKind.NearMiss),
            ],
            out var stopEvent));
        Assert.Equal(RunEventKind.AteFood, stopEvent);
        Assert.False(AgentBurstPolicy.TryGetStopEvent(
            [new RunEventDetail(RunEventKind.Moved)],
            out _));
        Assert.Throws<ArgumentNullException>(() =>
            AgentBurstPolicy.TryGetStopEvent(null!, out _));
    }

    [Fact]
    public void Style_catalog_is_closed_unique_exactly_two_criteria_and_mode_aware()
    {
        var expected = new Dictionary<string, (string FirstId, int FirstTarget, AgentStyleCriterionUnit FirstUnit, string SecondId, int SecondTarget, AgentStyleCriterionUnit SecondUnit)>(StringComparer.Ordinal)
        {
            [AgentStyleContractCatalog.StillwaterId] = (
                "survival_steps",
                200,
                AgentStyleCriterionUnit.Count,
                "structural_open_exit_rate_bp",
                9_900,
                AgentStyleCriterionUnit.BasisPoints),
            [AgentStyleContractCatalog.CrownchaserId] = (
                "peak_combo",
                4,
                AgentStyleCriterionUnit.Count,
                "clean_pre_peak_continuity_bp",
                10_000,
                AgentStyleCriterionUnit.BasisPoints),
            [AgentStyleContractCatalog.EdgeProphetId] = (
                "rewarded_body_proximity_near_misses",
                3,
                AgentStyleCriterionUnit.Count,
                "wrapped_rewarded_body_proximity_near_misses",
                1,
                AgentStyleCriterionUnit.Count),
            [AgentStyleContractCatalog.MutagenistId] = (
                "distinct_power_kinds_activated",
                2,
                AgentStyleCriterionUnit.Count,
                "maximum_concurrent_active_power_kinds",
                2,
                AgentStyleCriterionUnit.Count),
            [AgentStyleContractCatalog.RedlineId] = (
                "food_eaten",
                6,
                AgentStyleCriterionUnit.Count,
                "safe_food_progress_rate_bp",
                6_500,
                AgentStyleCriterionUnit.BasisPoints),
        };

        Assert.Equal(5, AgentStyleContractCatalog.All.Count);
        Assert.Equal(expected.Keys, AgentStyleContractCatalog.All.Select(value => value.Id));
        Assert.Equal(
            AgentStyleContractCatalog.All.Count,
            AgentStyleContractCatalog.All.Select(value => value.Id).Distinct().Count());
        Assert.All(AgentStyleContractCatalog.All, definition =>
        {
            Assert.Same(definition, AgentStyleContractCatalog.Get(definition.Id));
            Assert.Equal(AgentStyleContractCatalog.EvaluationPolicyId, definition.EvaluationPolicyId);
            Assert.Equal(2, definition.Criteria.Count);
            Assert.Equal(2, definition.Criteria.Select(value => value.Id).Distinct().Count());
            Assert.NotEmpty(definition.SupportedModeIds);
            Assert.All(definition.Criteria, criterion =>
            {
                Assert.Equal(AgentStyleCriterionComparator.AtLeast, criterion.Comparator);
                Assert.True(criterion.Target > 0);
                Assert.False(string.IsNullOrWhiteSpace(criterion.Description));
            });

            var values = expected[definition.Id];
            Assert.Collection(
                definition.Criteria,
                first =>
                {
                    Assert.Equal(values.FirstId, first.Id);
                    Assert.Equal(values.FirstTarget, first.Target);
                    Assert.Equal(values.FirstUnit, first.Unit);
                },
                second =>
                {
                    Assert.Equal(values.SecondId, second.Id);
                    Assert.Equal(values.SecondTarget, second.Target);
                    Assert.Equal(values.SecondUnit, second.Unit);
                });

            AgentStyleContractCatalog.ValidateMode(definition.Id, definition.SupportedModeIds[0]);
        });

        Assert.Throws<ArgumentException>(() => AgentStyleContractCatalog.Get(" "));
        Assert.Throws<ArgumentException>(() => AgentStyleContractCatalog.Get("unknown"));
        Assert.Throws<ArgumentException>(() => AgentStyleContractCatalog.ValidateMode(
            AgentStyleContractCatalog.CrownchaserId,
            RunModeCatalog.ClassicId));
        Assert.Equal([AgentStyleCriterionComparator.AtLeast], Enum.GetValues<AgentStyleCriterionComparator>());
        Assert.Equal(
            [AgentStyleCriterionUnit.Count, AgentStyleCriterionUnit.BasisPoints],
            Enum.GetValues<AgentStyleCriterionUnit>());
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(198, 200, 9_900)]
    [InlineData(197, 200, 9_850)]
    [InlineData(13, 20, 6_500)]
    [InlineData(12, 20, 6_000)]
    [InlineData(1, 3, 3_333)]
    public void Style_evidence_basis_points_uses_full_denominator_and_integer_floor(
        long numerator,
        long denominator,
        int expected)
    {
        Assert.Equal(expected, AgentStyleEvidenceMath.BasisPoints(numerator, denominator));
    }

    [Fact]
    public void Shared_structural_evidence_counts_non_reversal_wrap_and_departing_tail_exits()
    {
        var config = new RunConfig(Width: 5, Height: 5, PowerSpawnIntervalTicks: 0);
        var initial = SnakeRun.Create(1UL, config).GetSnapshot();
        var openBoard = initial with
        {
            Direction = Direction.Left,
            Body = [new GridPoint(1, 2), new GridPoint(0, 2)],
            DetachedObstacles = [],
            DetachedObstacleTicksRemaining = 0,
        };

        Assert.Equal(3, AgentStyleEvidenceMath.StructuralOpenExitCount(config, openBoard));

        var tailAndWrapOnly = openBoard with
        {
            Direction = Direction.Down,
            Body =
            [
                new GridPoint(2, 2),
                new GridPoint(1, 3),
                new GridPoint(2, 3),
                new GridPoint(2, 1),
                new GridPoint(1, 1),
                new GridPoint(1, 2),
            ],
            DetachedObstacles = [new GridPoint(0, 2)],
            DetachedObstacleTicksRemaining = 2,
        };
        Assert.Equal(
            1,
            AgentStyleEvidenceMath.StructuralOpenExitCount(config, tailAndWrapOnly));
        Assert.Equal(
            1,
            AgentStyleEvidenceMath.WrappedManhattanDistance(
                new GridPoint(0, 2),
                new GridPoint(4, 2),
                config.Width,
                config.Height));
        Assert.Equal(
            4,
            AgentStyleEvidenceMath.WrappedManhattanDistance(
                new GridPoint(0, 0),
                new GridPoint(2, 2),
                config.Width,
                config.Height));

        Assert.Equal(
            0,
            AgentStyleEvidenceMath.StructuralOpenExitCount(
                config,
                openBoard with { Status = RunStatus.Dead, DeathCause = DeathCause.SelfCollision }));
    }

    [Fact]
    public void Signal_school_defines_eight_ordered_two_requirement_lessons()
    {
        string[] expectedIds =
        [
            "first-turn",
            "wrap-line",
            "hunger-route",
            "exit-route",
            "power-route",
            "recover-route",
            "combo-route",
            "death-read",
        ];

        Assert.Equal(expectedIds, AgentSignalSchoolCatalog.All.Select(value => value.Id));
        Assert.Equal(
            AgentSignalSchoolCatalog.All.Count,
            AgentSignalSchoolCatalog.All.Select(value => value.Id).Distinct().Count());
        Assert.All(AgentSignalSchoolCatalog.All, lesson =>
        {
            Assert.Same(lesson, AgentSignalSchoolCatalog.Get(lesson.Id));
            Assert.Contains(lesson.ModeId, new[] { RunModeCatalog.ClassicId, RunModeCatalog.VibeId });
            Assert.InRange(lesson.MaximumSteps, 1, AgentMatchOptions.MaximumAllowedSteps);
            Assert.Equal(2, lesson.Requirements.Count);
            Assert.Equal(
                lesson.Requirements.Count,
                lesson.Requirements.Select(value => value.Id).Distinct().Count());
            Assert.All(lesson.Requirements, requirement => Assert.True(requirement.Target > 0));
            Assert.Equal(
                AgentSignalSchoolCatalog.EvaluationPolicyId,
                lesson.EvaluationPolicyId);
        });
        Assert.Equal(
            ["First Signal", "Open Circuit", "Feed the Signal", "Keep Two Doors",
                "Tune the Current", "Return from Static", "Hold the Chorus", "Read the End"],
            AgentSignalSchoolCatalog.All.Select(value => value.Title));
        Assert.Equal(
            [
                RunModeCatalog.ClassicId,
                RunModeCatalog.ClassicId,
                RunModeCatalog.VibeId,
                RunModeCatalog.VibeId,
                RunModeCatalog.VibeId,
                RunModeCatalog.VibeId,
                RunModeCatalog.VibeId,
                RunModeCatalog.VibeId,
            ],
            AgentSignalSchoolCatalog.All.Select(value => value.ModeId));
        Assert.Equal(
            [7UL, 65_535UL, 4_294_967_291UL, 20_260_814UL, 32_452_843UL, 0UL,
                49_979_687UL, 20_260_815UL],
            AgentSignalSchoolCatalog.All.Select(value => value.PracticeSeed));
        Assert.Equal(
            [16, 160, 180, 240, 440, 600, 480, 600],
            AgentSignalSchoolCatalog.All.Select(value => value.MaximumSteps));
        Assert.Equal(
            [
                "opposite_reversal_rejected/legal_turn_after_rejection",
                "wrapped_event/running_after_wrap",
                "food_eaten/food_before_starvation",
                "food_growth/two_structural_exits_after_growth",
                "power_collected/same_power_activated",
                "collision_prevented/running_after_recovery",
                "three_food/peak_combo_three",
                "terminal_death/matching_death_event",
            ],
            AgentSignalSchoolCatalog.All.Select(value =>
                string.Join('/', value.Requirements.Select(requirement => requirement.Id))));
        Assert.Equal(
            [
                "AttemptWitness:1/ReplayTrace:1",
                "ReplayTrace:1/ReplayTrace:1",
                "ReplayTrace:1/ReplayTrace:1",
                "ReplayTrace:1/ReplayTrace:1",
                "ReplayTrace:1/ReplayTrace:1",
                "ReplayTrace:1/ReplayTrace:1",
                "ReplayTrace:3/ReplayTrace:3",
                "ReplayTrace:1/ReplayTrace:1",
            ],
            AgentSignalSchoolCatalog.All.Select(value => string.Join(
                '/',
                value.Requirements.Select(requirement =>
                    $"{requirement.EvidenceSource}:{requirement.Target}"))));

        Assert.Throws<ArgumentException>(() => AgentSignalSchoolCatalog.Get("missing"));
        Assert.Throws<ArgumentException>(() => AgentSignalSchoolCatalog.Get(""));

        var deathRead = AgentSignalSchoolCatalog.Get(AgentSignalSchoolCatalog.DeathReadId);
        Assert.Contains("length five", deathRead.Instruction, StringComparison.Ordinal);
        Assert.Contains("left turns", deathRead.Instruction, StringComparison.Ordinal);
        Assert.Contains("self-collision", deathRead.Instruction, StringComparison.Ordinal);
        Assert.Contains("starvation exceeds", deathRead.Instruction, StringComparison.Ordinal);
    }

    [Fact]
    public void Metrics_tracker_projects_each_public_event_family()
    {
        var run = SnakeRun.Create(
            1UL,
            RunModeCatalog.CreateConfig(RunModeCatalog.Vibe));
        var snapshot = run.GetSnapshot() with { ComboCount = 5 };
        RunEventDetail[] events =
        [
            new(RunEventKind.AteFood),
            new(RunEventKind.Wrapped),
            new(RunEventKind.NearMiss),
            new(RunEventKind.PowerCollected),
            new(RunEventKind.PowerActivated),
            new(RunEventKind.CollisionPrevented),
            new(RunEventKind.StarvationWarning),
            new(RunEventKind.DirectionChanged),
            new(RunEventKind.Moved),
        ];
        var result = new RunStepResult(
            1,
            RunEvent.Moved,
            events,
            RunStatus.Running,
            DeathCause.None,
            snapshot.StateHash);
        var tracker = new AgentEpisodeMetricsTracker();

        tracker.Record(result, snapshot);
        tracker.Record(result, snapshot with { ComboCount = 3 });
        var metrics = tracker.Snapshot(2);

        Assert.Equal(AgentEpisodeMetricsV1.Contract, metrics.Schema);
        Assert.Equal(2, metrics.SurvivalSteps);
        Assert.Equal(2, metrics.FoodEaten);
        Assert.Equal(5, metrics.PeakCombo);
        Assert.Equal(2, metrics.Wraps);
        Assert.Equal(2, metrics.NearMisses);
        Assert.Equal(2, metrics.PowersCollected);
        Assert.Equal(2, metrics.PowersActivated);
        Assert.Equal(2, metrics.Recoveries);
        Assert.Equal(2, metrics.StarvationWarnings);
        Assert.Equal(2, metrics.DirectionChanges);
        Assert.Throws<ArgumentNullException>(() => tracker.Record(result, null!));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            metrics.ValueFor((AgentExperienceMetric)255));
    }

    [Fact]
    public void Styled_session_returns_live_progress_and_verified_terminal_metrics()
    {
        var session = new AgentMatchSession(new AgentMatchOptions(
            "styled",
            RunModeCatalog.VibeId,
            RunModeCatalog.CurrentModeVersion,
            123UL,
            AgentSeedVisibility.Open,
            maximumSteps: 1,
            styleContractId: AgentStyleContractCatalog.StillwaterId));
        var initial = session.Observe();
        var response = session.SubmitAction(new AgentActionRequest(
            "move",
            initial.Tick,
            initial.StateHash,
            AgentAction.Continue));

        Assert.Equal(0, initial.EpisodeMetrics.SurvivalSteps);
        Assert.Equal(AgentStyleContractCatalog.StillwaterId, initial.StyleContract!.ContractId);
        Assert.Equal(1, response.Observation.EpisodeMetrics.SurvivalSteps);
        Assert.Equal(
            1,
            response.Observation.StyleContract!.Criteria
                .Single(value => value.CriterionId == "survival_steps")
                .Current);
        var result = Assert.IsType<AgentMatchResultV5>(response.MatchResult);
        Assert.Equal(response.Observation.EpisodeMetrics, result.EpisodeMetrics);
        var outcome = Assert.IsType<AgentStyleOutcomeV3>(result.StyleOutcome);
        Assert.Equal(AgentStyleOutcomeV3.Contract, outcome.Schema);
        Assert.Equal(response.Observation.StyleContract.ContractId, outcome.ContractId);
        Assert.Equal(
            response.Observation.StyleContract.Criteria.Select(c => c.ToOutcomeCriterion()),
            outcome.Criteria);
        Assert.False(outcome.AllThresholdsReached);
        Assert.Equal(result.ReplayPayloadHash, outcome.ReplayPayloadHash);
        Assert.Equal(
            response.Observation.StyleContract,
            AgentStyleEvidenceReplayEvaluator.EvaluateProgress(
                AgentStyleContractCatalog.StillwaterId,
                RunModeCatalog.VibeId,
                result.VerifiedReplay,
                response.Observation.MaximumSteps));
        Assert.Equal(
            outcome,
            AgentStyleEvidenceReplayEvaluator.EvaluateOutcome(
                AgentStyleContractCatalog.StillwaterId,
                RunModeCatalog.VibeId,
                result.VerifiedReplay));
    }

    [Theory]
    [InlineData(AgentStyleContractCatalog.StillwaterId, RunModeCatalog.ClassicId)]
    [InlineData(AgentStyleContractCatalog.CrownchaserId, RunModeCatalog.VibeId)]
    [InlineData(AgentStyleContractCatalog.EdgeProphetId, RunModeCatalog.VibeId)]
    [InlineData(AgentStyleContractCatalog.MutagenistId, RunModeCatalog.VibeId)]
    [InlineData(AgentStyleContractCatalog.RedlineId, RunModeCatalog.ClassicId)]
    public void Style_selection_does_not_change_rules_state_or_verified_replay(
        string styleId,
        string modeId)
    {
        AgentMatchSession Create(string matchId, string? selectedStyle) => new(
            new AgentMatchOptions(
                matchId,
                modeId,
                RunModeCatalog.CurrentModeVersion,
                987UL,
                AgentSeedVisibility.Open,
                maximumSteps: 3,
                styleContractId: selectedStyle));

        var unstyled = Create("rules-identity-unstyled", null);
        var styled = Create("rules-identity-styled", styleId);
        Assert.Equal(unstyled.Observe().StateHash, styled.Observe().StateHash);
        Assert.Null(unstyled.Observe().StyleContract);
        Assert.Equal(styleId, styled.Observe().StyleContract!.ContractId);

        AgentAction[] actions = [AgentAction.Up, AgentAction.Right, AgentAction.Down];
        for (var index = 0; index < actions.Length; index++)
        {
            var left = unstyled.Observe();
            var right = styled.Observe();
            var leftResponse = unstyled.SubmitAction(new AgentActionRequest(
                $"unstyled-{index}",
                left.Tick,
                left.StateHash,
                actions[index]));
            var rightResponse = styled.SubmitAction(new AgentActionRequest(
                $"styled-{index}",
                right.Tick,
                right.StateHash,
                actions[index]));

            Assert.Equal(leftResponse.Accepted, rightResponse.Accepted);
            Assert.Equal(leftResponse.RulesAdvanced, rightResponse.RulesAdvanced);
            Assert.Equal(leftResponse.Observation.StateHash, rightResponse.Observation.StateHash);
            Assert.Equal(
                leftResponse.Observation.EpisodeMetrics,
                rightResponse.Observation.EpisodeMetrics);
        }

        var unstyledResult = unstyled.GetResult()!;
        var styledResult = styled.GetResult()!;
        Assert.Null(unstyledResult.StyleOutcome);
        Assert.NotNull(styledResult.StyleOutcome);
        Assert.Equal(unstyledResult.ReplayPayloadHash, styledResult.ReplayPayloadHash);
        Assert.Equal(
            unstyledResult.VerifiedReplay.Serialize(),
            styledResult.VerifiedReplay.Serialize());
    }

    [Fact]
    public void Lesson_session_returns_attempt_aware_delta_and_replay_bound_outcome()
    {
        var lesson = AgentSignalSchoolCatalog.Get("first-turn");
        var session = new AgentMatchSession(new AgentMatchOptions(
            "lesson",
            lesson.ModeId,
            RunModeCatalog.CurrentModeVersion,
            lesson.PracticeSeed,
            AgentSeedVisibility.Open,
            lesson.MaximumSteps,
            lessonId: lesson.Id));
        var initial = session.Observe();
        var rejection = session.SubmitAction(new AgentActionRequest(
            "lesson-reversal",
            initial.Tick,
            initial.StateHash,
            AgentAction.Left));
        var response = session.SubmitAction(new AgentActionRequest(
            "lesson-turn",
            rejection.Observation.Tick,
            rejection.Observation.StateHash,
            AgentAction.Up));
        var result = session.Finish();

        Assert.Equal(lesson.Id, initial.LessonProgress!.LessonId);
        Assert.Equal("opposite_reversal_rejected", initial.LessonProgress.FirstUnmetRequirementId);
        Assert.False(rejection.Accepted);
        Assert.False(rejection.RulesAdvanced);
        Assert.Equal(AgentActionRejection.IllegalDirection, rejection.Rejection);
        Assert.Equal(["opposite_reversal_rejected"], rejection.LessonDelta!.NewlySatisfiedRequirementIds);
        Assert.Equal(["legal_turn_after_rejection"], response.LessonDelta!.NewlySatisfiedRequirementIds);
        Assert.True(response.LessonDelta.AllRequirementsReachedThisMutation);
        Assert.True(response.Observation.LessonProgress!.AllRequirementsSatisfied);
        Assert.Equal(AgentMatchLifecycle.Completed, result.Lifecycle);
        Assert.Equal(AgentMatchEndReason.AgentFinished, result.EndReason);
        Assert.Equal(AgentLessonOutcomeV3.Contract, result.LessonOutcome!.Schema);
        Assert.True(result.LessonOutcome.AllRequirementsSatisfied);
        Assert.Equal(AgentLessonReviewCode.TargetReached, result.LessonOutcome.ReviewCode);
        Assert.Equal(result.ReplayPayloadHash, result.LessonOutcome.ReplayPayloadHash);
        Assert.Equal(
            AgentLessonEvidenceReplayEvaluator.ComputeEvidenceHash(
                result.ReplayPayloadHash,
                result.LessonOutcome.AttemptEvidenceHash),
            result.LessonOutcome.EvidenceHash);
        Assert.Equal(
            result.EpisodeMetrics,
            AgentEpisodeMetricsReplayEvaluator.Evaluate(result.VerifiedReplay));
    }

    [Fact]
    public void Every_signal_school_lesson_has_a_locked_verified_route()
    {
        var evidence = new List<string>();
        foreach (var lesson in AgentSignalSchoolCatalog.All)
        {
            var route = AgentLessonRouteDriver.DriveSession(lesson);
            var result = route.Result;
            var outcome = Assert.IsType<AgentLessonOutcomeV3>(result.LessonOutcome);
            Assert.True(
                outcome.AllRequirementsSatisfied,
                $"{lesson.Id}: first unmet {outcome.FirstUnmetRequirementId}; metrics={result.EpisodeMetrics}");
            Assert.All(route.Calls.Skip(lesson.Id == AgentSignalSchoolCatalog.FirstTurnId ? 1 : 0),
                call => Assert.True(call.Accepted, $"{lesson.Id}: {call.Rejection}"));
            if (lesson.Id == AgentSignalSchoolCatalog.FirstTurnId)
            {
                Assert.Equal(AgentActionRejection.IllegalDirection, route.Calls[0].Rejection);
            }
            Assert.Equal(AgentLessonReviewCode.TargetReached, outcome.ReviewCode);
            Assert.Null(outcome.RetryDescriptor);
            Assert.Equal(result.ReplayPayloadHash, outcome.ReplayPayloadHash);
            Assert.Equal(
                result.EpisodeMetrics,
                AgentEpisodeMetricsReplayEvaluator.Evaluate(result.VerifiedReplay));
            evidence.Add(
                $"{lesson.Id}={result.ReplayPayloadHash}/{outcome.AttemptEvidenceHash}/{outcome.EvidenceHash}");
        }

        Assert.Equal(
            [
                "first-turn=e7d88b7f85ae31a4c7ff03c282fe97d944a447288bc771cc5fc2530cc1f7ac51/50d65ea078b581b74589d753259da0f06b6d198a3f95accd8a1152817cbb47d0/3d5aa6c3770abc02aacd9448c44fcf7c4c84de74ec0a36414ed2fe24b19eeea4",
                "wrap-line=7205fa85fa6fa2a6578f10da55c112b43eb890e9e631e1566c0a9377836793dc/e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855/11a4fdb5b8ec20c42abe2e5c998d78cc9d3731a6669471bd1fae19f1abe45b67",
                "hunger-route=0acf6758ccf387d3c5620bcb4714609f6af1e5c015f9785a58d9f8e8536ee7e0/e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855/673bd59f56094fb0e9fec0ee30e1eac5d49bb7d9fbfcaba265d5316b2c2a7d75",
                "exit-route=c8d4a52476571dff238b4edd471bee436853bd3495a2d8df52554147f97d9448/e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855/8d414c5744ebb15e1e93480e71c3cf9590902a7ec48bb922adfcede5631c8607",
                "power-route=4e90c2d39f4151804c3b483ce648af3778614223578bc8c1d3e897e70e4d4f21/e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855/f4ccdbe0775d98bfc724326dca7c7d4d280fd920b7c9d490d33246f5686e2c00",
                "recover-route=1b91a013cc277aba5f12d9125bb1a02161718571d1c5714c0ed8e112eef105c5/e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855/347a110a9a00e9f34860911b85d08fbce1be6b2009cd1e6ac38218a8fd506726",
                "combo-route=3325f0bba8d2d3a2e556fae7fb10c5d724c902bb18c49e587567fb9e30f8f8f4/e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855/a3aac810f586fdfaaf9f65862f2ce9e16db80ddc5f20f0daf4e1664766601aed",
                "death-read=8dde668c9e44a294d68aefb8f0572b970deee9a464379d92c99f9f51d4857a6f/e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855/dd723fc3d4717fbc419c39efda5103df2a044366cf29818332306cc612f504c5",
            ],
            evidence);
    }

    [Fact]
    public void Lesson_replay_divergence_fails_closed_without_an_outcome()
    {
        var lesson = AgentSignalSchoolCatalog.Get(AgentSignalSchoolCatalog.FirstTurnId);
        var session = new AgentMatchSession(
            new AgentMatchOptions(
                "lesson-divergence",
                lesson.ModeId,
                RunModeCatalog.CurrentModeVersion,
                lesson.PracticeSeed,
                AgentSeedVisibility.Open,
                lesson.MaximumSteps,
                lessonId: lesson.Id),
            viewerSink: null,
            new DivergentReplayFinalizer());
        var initial = session.Observe();
        var rejected = session.SubmitAction(new AgentActionRequest(
            "lesson-divergence-reversal",
            initial.Tick,
            initial.StateHash,
            AgentAction.Left));
        var advanced = session.SubmitAction(new AgentActionRequest(
            "lesson-divergence-turn",
            rejected.Observation.Tick,
            rejected.Observation.StateHash,
            AgentAction.Up));

        Assert.True(advanced.Accepted);
        Assert.True(advanced.Observation.LessonProgress!.AllRequirementsSatisfied);
        Assert.Throws<InvalidOperationException>(() => session.Finish());
        var failed = session.Observe();
        Assert.Equal(AgentMatchLifecycle.FailedClosed, failed.Lifecycle);
        Assert.Equal(AgentLessonEvidenceState.FailedClosed, failed.LessonProgress!.EvidenceState);
        Assert.True(failed.LessonProgress.AllRequirementsSatisfied);
        Assert.NotNull(failed.LessonProgress.RetryDescriptor);
        Assert.Null(session.GetResult());
    }

    private static AgentEpisodeMetricsV1 Metrics(
        int survival = 0,
        int food = 0,
        int combo = 0,
        int wraps = 0,
        int nearMisses = 0,
        int powers = 0,
        int directionChanges = 0) =>
        new(
            AgentEpisodeMetricsV1.Contract,
            survival,
            food,
            combo,
            wraps,
            nearMisses,
            powers,
            powers,
            powers,
            0,
            directionChanges);

    private sealed class DivergentReplayFinalizer : IAgentReplayFinalizer
    {
        public AgentReplayFinalization Finalize(
            AgentReplayLane lane,
            RunReplayRecorder recorder,
            SnakeRun run)
        {
            _ = recorder;
            _ = run;
            var alternative = SnakeRun.Create(
                999UL,
                RunModeCatalog.CreateConfig(RunModeCatalog.Classic));
            var alternativeRecorder = new RunReplayRecorder(alternative);
            return AgentReplayFinalizer.Instance.Finalize(
                lane,
                alternativeRecorder,
                alternative);
        }
    }
}
