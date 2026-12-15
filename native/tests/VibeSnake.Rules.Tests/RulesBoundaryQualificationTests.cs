using System.Text.Json.Nodes;
using VibeSnake.Rules;

namespace VibeSnake.Rules.Tests;

public sealed class RulesBoundaryQualificationTests
{
    [Fact]
    public void Broadcast_tour_validator_detects_every_catalog_defect_class()
    {
        var baseline = BroadcastTourCatalog.Events.ToList();
        Assert.True(BroadcastTourCatalog.Validate(baseline).Passed);

        // Wrong event count
        var shortCatalog = baseline.Take(11).ToList();
        Assert.False(BroadcastTourCatalog.Validate(shortCatalog).Passed);

        // Duplicate reward ID
        var duplicateReward = baseline.ToList();
        duplicateReward[1] = duplicateReward[1] with { Reward = duplicateReward[0].Reward };
        var duplicateResult = BroadcastTourCatalog.Validate(duplicateReward);
        Assert.False(duplicateResult.Passed);
        Assert.Equal(1, duplicateResult.DuplicateRewardCount);

        // Missing each required copy ID field
        foreach (var mutateCopy in new Func<BroadcastTourEvent, BroadcastTourEvent>[]
        {
            e => e with { IntroCopyId = " " },
            e => e with { PostRunCopyId = "" },
            e => e with { RetryCopyId = " " },
            e => e with { ReplayCopyId = "" },
            e => e with { AccessibilityCopyId = " " },
        })
        {
            var brokenCopy = baseline.ToList();
            brokenCopy[0] = mutateCopy(brokenCopy[0]);
            var result = BroadcastTourCatalog.Validate(brokenCopy);
            Assert.False(result.Passed);
            Assert.Equal(1, result.MissingCopyCount);
        }

        // Rules/mode contamination across every checked identity field
        foreach (var mutateRules in new Func<BroadcastTourEvent, BroadcastTourEvent>[]
        {
            e => e with { ModeId = RunModeCatalog.ClassicId },
            e => e with { ModeVersion = 99 },
            e => e with { RulesetId = "other-ruleset" },
            e => e with { RulesVersion = SnakeRun.RulesVersion + 1 },
            e => e with { ScoreCategoryId = RunModeCatalog.ClassicScoreCategoryId },
            e => e with { PracticeNoncompetitive = false },
        })
        {
            var contaminated = baseline.ToList();
            contaminated[0] = mutateRules(contaminated[0]);
            var result = BroadcastTourCatalog.Validate(contaminated);
            Assert.False(result.Passed);
            Assert.Equal(1, result.RulesContaminationCount);
        }

        // Impossible primary and style goals (zero/negative target, above cap, unknown metric)
        foreach (var badGoal in new[]
        {
            new BroadcastTourGoal("zero", ProgressionMetric.HighestScore, 0, "Zero", false),
            new BroadcastTourGoal("score-cap", ProgressionMetric.HighestScore, 10_001, "Too high", false),
            new BroadcastTourGoal("combo-cap", ProgressionMetric.HighestCombo, 11, "Too high", false),
            new BroadcastTourGoal("len-cap", ProgressionMetric.LongestLength, 65, "Too high", false),
            new BroadcastTourGoal("food-cap", ProgressionMetric.MostFoodInRun, 65, "Too high", false),
            new BroadcastTourGoal("wrap-cap", ProgressionMetric.MostWrapsInRun, 101, "Too high", false),
            new BroadcastTourGoal("nm-cap", ProgressionMetric.MostNearMissesInRun, 101, "Too high", false),
            new BroadcastTourGoal("pwr-cap", ProgressionMetric.MostPowersInRun, 11, "Too high", false),
            new BroadcastTourGoal("surv-cap", ProgressionMetric.LongestSurvivalTicks, 6_001, "Too high", false),
            new BroadcastTourGoal("unknown", (ProgressionMetric)250, 1, "Unknown", false),
        })
        {
            var impossiblePrimary = baseline.ToList();
            impossiblePrimary[0] = impossiblePrimary[0] with { PrimaryGoal = badGoal };
            var primaryResult = BroadcastTourCatalog.Validate(impossiblePrimary);
            Assert.False(primaryResult.Passed);
            Assert.Equal(1, primaryResult.ImpossibleGoalCount);
        }

        var impossibleStyle = baseline.ToList();
        impossibleStyle[0] = impossibleStyle[0] with
        {
            StyleGoal = new BroadcastTourGoal("bad-style", ProgressionMetric.HighestCombo, 99, "Impossible", true),
        };
        var styleResult = BroadcastTourCatalog.Validate(impossibleStyle);
        Assert.False(styleResult.Passed);
        Assert.Equal(1, styleResult.ImpossibleGoalCount);

        // Non-expression (undefined) reward kind
        var badReward = baseline.ToList();
        badReward[0] = badReward[0] with
        {
            Reward = new ProgressionReward("bad", (ProgressionRewardKind)250, "Invalid"),
        };
        var rewardResult = BroadcastTourCatalog.Validate(badReward);
        Assert.False(rewardResult.Passed);
        Assert.Equal(1, rewardResult.MechanicalRewardCount);

        // Unknown rival or station context
        var badRival = baseline.ToList();
        badRival[0] = badRival[0] with { RivalId = "nonexistent_rival" };
        Assert.Equal(1, BroadcastTourCatalog.Validate(badRival).UnknownContextCount);

        var badStation = baseline.ToList();
        badStation[0] = badStation[0] with { StationId = "nonexistent_station" };
        Assert.Equal(1, BroadcastTourCatalog.Validate(badStation).UnknownContextCount);

        // Dependency cycle and unreachable event
        var cyclic = baseline.ToList();
        cyclic[0] = cyclic[0] with { PrerequisiteEventIds = [cyclic[1].Id] };
        cyclic[1] = cyclic[1] with { PrerequisiteEventIds = [cyclic[0].Id] };
        var cyclicResult = BroadcastTourCatalog.Validate(cyclic);
        Assert.False(cyclicResult.Passed);
        Assert.True(cyclicResult.DependencyCycleCount >= 1);
        Assert.True(cyclicResult.ReachableEventCount < cyclic.Count);

        // Unknown prerequisite ID leaves event unreachable
        var dangling = baseline.ToList();
        dangling[0] = dangling[0] with { PrerequisiteEventIds = ["missing-prereq"] };
        var danglingResult = BroadcastTourCatalog.Validate(dangling);
        Assert.False(danglingResult.Passed);
        Assert.True(danglingResult.ReachableEventCount < dangling.Count);
    }

    [Fact]
    public void Cosmetic_set_validator_detects_contrast_clipping_head_trail_and_duplicate_defects()
    {
        var baseline = CosmeticSetCatalog.Sets.ToList();
        Assert.True(CosmeticSetCatalog.Validate(baseline).Passed);

        // Wrong count
        Assert.False(CosmeticSetCatalog.Validate(baseline.Take(7).ToList()).Passed);

        // Low contrast against standard and high-contrast boards
        var lowContrast = baseline.ToList();
        lowContrast[0] = lowContrast[0] with { Primary = new AiDisplayColor(15, 22, 32) };
        var contrastResult = CosmeticSetCatalog.Validate(lowContrast);
        Assert.False(contrastResult.Passed);
        Assert.Equal(1, contrastResult.ContrastFailureCount);

        // Accessory clipping (< 0 and > 35)
        foreach (var badAccessory in new[] { -1, 36 })
        {
            var clipping = baseline.ToList();
            clipping[0] = clipping[0] with { AccessorySizePercent = badAccessory };
            var clippingResult = CosmeticSetCatalog.Validate(clipping);
            Assert.False(clippingResult.Passed);
            Assert.Equal(1, clippingResult.ClippingFailureCount);
        }

        // Undefined head marker and too-close secondary color
        var badMarker = baseline.ToList();
        badMarker[0] = badMarker[0] with { HeadMarker = (CosmeticHeadMarker)250 };
        Assert.Equal(1, CosmeticSetCatalog.Validate(badMarker).HeadRecognitionFailureCount);

        var closeColors = baseline.ToList();
        closeColors[0] = closeColors[0] with { Secondary = closeColors[0].Primary };
        Assert.Equal(1, CosmeticSetCatalog.Validate(closeColors).HeadRecognitionFailureCount);

        // Trail opacity (< 0 and > 50)
        foreach (var badOpacity in new[] { -1, 51 })
        {
            var badTrail = baseline.ToList();
            badTrail[0] = badTrail[0] with { TrailOpacityPercent = badOpacity };
            var trailResult = CosmeticSetCatalog.Validate(badTrail);
            Assert.False(trailResult.Passed);
            Assert.Equal(1, trailResult.TrailOcclusionFailureCount);
        }

        // Duplicate set ID and duplicate unlock reward ID
        var dupSet = baseline.ToList();
        dupSet[1] = dupSet[1] with { Id = dupSet[0].Id };
        Assert.Equal(1, CosmeticSetCatalog.Validate(dupSet).DuplicateSetCount);

        var dupReward = baseline.ToList();
        dupReward[1] = dupReward[1] with { UnlockRewardId = dupReward[0].UnlockRewardId };
        Assert.Equal(1, CosmeticSetCatalog.Validate(dupReward).DuplicateRewardCount);
    }

    [Fact]
    public void Spectator_rival_catalog_and_session_cover_validation_and_playback_boundaries()
    {
        SpectatorRivalCatalog.Validate(SpectatorRivalCatalog.All);

        // Wrong count
        Assert.Throws<InvalidOperationException>(() =>
            SpectatorRivalCatalog.Validate(SpectatorRivalCatalog.All.Take(9).ToList()));

        // Duplicate personality ID
        var dupPersonality = SpectatorRivalCatalog.All.ToList();
        dupPersonality[1] = dupPersonality[1] with { PersonalityId = dupPersonality[0].PersonalityId };
        Assert.Throws<InvalidOperationException>(() => SpectatorRivalCatalog.Validate(dupPersonality));

        // Duplicate shed ID
        var dupShed = SpectatorRivalCatalog.All.ToList();
        dupShed[1] = dupShed[1] with { ShedId = dupShed[0].ShedId };
        Assert.Throws<InvalidOperationException>(() => SpectatorRivalCatalog.Validate(dupShed));

        // Mismatched broadcast identity, blank station/behavior, duplicate commentary copy
        foreach (var mutate in new Func<SpectatorRivalDefinition, SpectatorRivalDefinition>[]
        {
            r => r with { BroadcastIdentity = "Wrong Name" },
            r => r with { StationAffinity = " " },
            r => r with { DeclaredBehavior = "" },
            r => r with { FoodCopyId = r.RunStartCopyId },
        })
        {
            var invalid = SpectatorRivalCatalog.All.ToList();
            invalid[0] = mutate(invalid[0]);
            Assert.Throws<InvalidOperationException>(() => SpectatorRivalCatalog.Validate(invalid));
        }

        Assert.Throws<ArgumentException>(() => _ = SpectatorRivalCatalog.Get("missing_rival"));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            _ = SpectatorRivalCatalog.All[0].CommentaryCopyId((SpectatorCommentaryTrigger)250));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            _ = SpectatorSeedCatalog.Get((SpectatorSeedClass)250));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            _ = SpectatorSeedCatalog.Get(SpectatorSeedClass.ReviewedFixed, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            _ = SpectatorSeedCatalog.Get(SpectatorSeedClass.ReviewedFixed, SpectatorSeedCatalog.SeedsPerClass));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            _ = SpectatorMatchSession.DecisionReasonCopyId((AiDecisionReason)250));

        // Session lifecycle: pause, overlay on both lanes, hidden explanation, premature BuildResult, StepOnce after completion
        var selection = new SpectatorSelection(
            PersonalityId: "speed_demon",
            RivalPersonalityId: "zen_master",
            ModeId: RunModeCatalog.VibeId,
            ModeVersion: RunModeCatalog.CurrentModeVersion,
            SeedClass: SpectatorSeedClass.ReviewedFixed,
            SeedSlot: 0,
            PlaybackSpeedIndex: 1,
            ExplanationLevel: SpectatorExplanationLevel.Hidden,
            Prediction: SpectatorPredictionKind.ScoreAtLeast100);
        var session = new SpectatorMatchSession(selection);
        Assert.Throws<InvalidOperationException>(() => _ = session.BuildResult());
        Assert.Throws<ArgumentException>(() => _ = session.ScoreFor("unknown"));

        var initialOverlay = session.BuildOverlay(localRecordScore: 100, vibeLevelId: "grounded");
        Assert.Null(initialOverlay.DecisionReasonCopyId);
        Assert.Equal("speed_demon", initialOverlay.PersonalityId);

        session.SetPaused(true);
        var pausedAdvance = session.Advance();
        Assert.False(pausedAdvance.RulesAdvanced);

        session.TogglePaused();
        session.SwitchViewedChannel();
        var rivalOverlay = session.BuildOverlay(localRecordScore: 100, vibeLevelId: "flow");
        Assert.Equal("zen_master", rivalOverlay.PersonalityId);

        session.CycleExplanationLevel(1);
        session.CyclePlaybackSpeed(1);

        var unavailable = new HashSet<string>(StringComparer.Ordinal)
        {
            SpectatorRivalCatalog.Get("zen_master").FoodCopyId,
            SpectatorRivalCatalog.Get("zen_master").PressureCopyId,
            SpectatorRivalCatalog.Get("zen_master").PowerCopyId,
            SpectatorRivalCatalog.Get("zen_master").TerminalCopyId,
        };
        while (!session.IsComplete)
        {
            _ = session.StepOnce(audioAvailable: false, unavailableCommentaryCopyIds: unavailable);
        }

        var completedStep = session.StepOnce();
        Assert.False(completedStep.RulesAdvanced);
        var completedAdvance = session.Advance();
        Assert.False(completedAdvance.RulesAdvanced);

        var matchResult = session.BuildResult();
        Assert.True(matchResult.EqualRules);
        Assert.False(matchResult.AiProgressionAwarded);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            _ = SpectatorPredictionContract.Evaluate((SpectatorPredictionKind)250, matchResult.Featured));
    }

    [Fact]
    public void Ai_personality_decision_and_controller_cover_validation_reasons_and_stall_recovery()
    {
        var valid = AiPersonalityCatalog.BuiltIn[0];

        Assert.False(AiPersonality.IsValidId(null));
        Assert.False(AiPersonality.IsValidId(""));
        Assert.False(AiPersonality.IsValidId(new string('a', 49)));
        Assert.False(AiPersonality.IsValidId("_leading"));
        Assert.False(AiPersonality.IsValidId("UpperCase"));
        Assert.False(AiPersonality.IsValidId("bad space"));
        Assert.True(AiPersonality.IsValidId("a0_b-9"));

        Assert.Throws<ArgumentException>(() => (valid with { Id = "BAD_ID" }).Validate());
        Assert.Throws<ArgumentException>(() => (valid with { Name = new string('n', 49) }).Validate());
        Assert.Throws<ArgumentException>(() => (valid with { Description = new string('d', 193) }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = valid.WithTrait((AiPersonalityTrait)250, 50));

        // Cover every AiDecision.RiskBand and AiDecision.Reason path
        var stalled = new AiDecision(Direction.Right, AiTargetKind.Food, new GridPoint(5, 5), 4, 3, 0, 3, 3, 3, false, RecoveredStalledTarget: true);
        Assert.Equal(AiDecisionReason.RecoverStalledTarget, stalled.Reason);
        Assert.Equal(AiRiskBand.Open, stalled.RiskBand);
        Assert.True(stalled.ReducedTargetDistance);

        var chaos = new AiDecision(Direction.Right, AiTargetKind.Food, new GridPoint(5, 5), 4, 5, 1, 2, 3, 3, UsedChaos: true);
        Assert.Equal(AiDecisionReason.BoundedChaos, chaos.Reason);
        Assert.Equal(AiRiskBand.Guarded, chaos.RiskBand);
        Assert.False(chaos.ReducedTargetDistance);

        var powerAdvance = new AiDecision(Direction.Up, AiTargetKind.Power, new GridPoint(5, 4), 4, 3, 2, 2, 3, 3, false);
        Assert.Equal(AiDecisionReason.AdvancePower, powerAdvance.Reason);
        Assert.Equal(AiRiskBand.Exposed, powerAdvance.RiskBand);

        var foodAdvance = new AiDecision(Direction.Up, AiTargetKind.Food, new GridPoint(5, 4), 4, 3, 0, 2, 3, 3, false);
        Assert.Equal(AiDecisionReason.AdvanceFood, foodAdvance.Reason);

        var escape = new AiDecision(Direction.Left, AiTargetKind.None, null, null, null, 1, 2, 3, 2, false);
        Assert.Equal(AiDecisionReason.EscapeHazard, escape.Reason);
        Assert.False(escape.ReducedTargetDistance);

        var preserve = new AiDecision(Direction.Left, AiTargetKind.Food, new GridPoint(1, 1), 2, 2, 0, 2, 3, 3, false);
        Assert.Equal(AiDecisionReason.PreserveOptions, preserve.Reason);

        var continueCourse = new AiDecision(Direction.Left, AiTargetKind.None, null, null, null, 0, 1, 3, 1, false);
        Assert.Equal(AiDecisionReason.ContinueCourse, continueCourse.Reason);
        Assert.Equal(AiRiskBand.DeadEnd, continueCourse.RiskBand);
        Assert.True(continueCourse.EnteredDeadEnd);

        // Overlay with null target renders "NONE"
        var profile = new AiPersonalityProfile(
            valid,
            AiPersonalityContentKind.BuiltIn,
            "BUILT-IN / LEAGUE-QUALIFIED",
            OfficialLeagueQualified: true);
        var noneOverlay = AiSpectatorOverlay.Create(profile, escape, [stalled, chaos, escape]);
        Assert.Equal("NONE", noneOverlay.Target);

        // Controller stall recovery on active power, food, null food, trapped snake, and dead run
        var controller = new AiPersonalityController(valid, seed: 42UL);
        var tinyConfig = new RunConfig(Width: 4, Height: 4, PowerSpawnIntervalTicks: 0);
        var openRun = SnakeRun.CreateForTesting(
            tinyConfig,
            body: [new GridPoint(0, 1), new GridPoint(1, 1)],
            direction: Direction.Right,
            food: new GridPoint(3, 1),
            hungerTicksRemaining: tinyConfig.StarvationTicks,
            powerPickup: new PowerPickup(PowerKind.Shield, new GridPoint(2, 2), 10));
        var powerRecovery = controller.SelectStallRecoveryDecision(openRun);
        Assert.Equal(AiTargetKind.Power, powerRecovery.TargetKind);
        Assert.True(powerRecovery.RecoveredStalledTarget);

        var noFoodRun = SnakeRun.CreateForTesting(
            tinyConfig,
            body: [new GridPoint(0, 1), new GridPoint(1, 1)],
            direction: Direction.Right,
            food: null,
            hungerTicksRemaining: tinyConfig.StarvationTicks);
        var noFoodDecision = controller.SelectDecision(noFoodRun);
        Assert.Equal(AiTargetKind.None, noFoodDecision.TargetKind);
        Assert.Null(noFoodDecision.TargetDistanceBefore);
        var noFoodRecovery = controller.SelectStallRecoveryDecision(noFoodRun);
        Assert.Equal(AiTargetKind.None, noFoodRecovery.TargetKind);

        // Trapped snake (zero safe legal moves -> falls back to legal candidates)
        var trappedRun = SnakeRun.CreateForTesting(
            tinyConfig,
            body:
            [
                new GridPoint(0, 0),
                new GridPoint(1, 0),
                new GridPoint(2, 0),
                new GridPoint(2, 1),
                new GridPoint(2, 2),
                new GridPoint(1, 2),
                new GridPoint(0, 2),
                new GridPoint(0, 1),
                new GridPoint(1, 1),
            ],
            direction: Direction.Right,
            food: new GridPoint(3, 3),
            hungerTicksRemaining: tinyConfig.StarvationTicks);
        var trappedRecovery = controller.SelectStallRecoveryDecision(trappedRun);
        Assert.Equal(0, trappedRecovery.SafeChoiceCount);

        // Dead run rejects SelectStallRecoveryDecision
        var deadConfig = new RunConfig(Width: 4, Height: 4, PowerSpawnIntervalTicks: 0, StarvationTicks: 1);
        var deadRun = SnakeRun.CreateForTesting(
            deadConfig,
            body: [new GridPoint(0, 1), new GridPoint(1, 1)],
            direction: Direction.Right,
            food: new GridPoint(3, 3),
            hungerTicksRemaining: 1);
        _ = deadRun.Step();
        Assert.Equal(RunStatus.Dead, deadRun.Status);
        Assert.Throws<InvalidOperationException>(() => _ = controller.SelectStallRecoveryDecision(deadRun));
    }

    [Fact]
    public void Replay_envelope_read_and_verification_reject_malformed_fields_and_work_overflows()
    {
        var run = SnakeRun.Create(77UL, RunModeCatalog.CreateConfig(RunModeCatalog.Vibe));
        var replay = RunReplay.Capture(
            run,
            [[Direction.Right], [Direction.Down]],
            checkpointInterval: 1,
            appVersion: "0.3.0-alpha.1",
            capturedAtUtc: "2026-12-08T12:00:00.000Z");

        // Constructor validation branches via CreateRecorded / Read mutations
        var validJson = replay.Serialize();
        Assert.True(RunReplay.Read(validJson).Compatibility.IsCompatible);

        // Invalid appVersion in JSON (empty / > 64 chars)
        var blankApp = JsonNode.Parse(validJson)!.AsObject();
        blankApp["appVersion"] = "   ";
        Assert.Equal(ReplayCompatibilityCode.InvalidPayload, RunReplay.Read(blankApp.ToJsonString()).Compatibility.Code);

        var longApp = JsonNode.Parse(validJson)!.AsObject();
        longApp["appVersion"] = new string('v', 65);
        Assert.Equal(ReplayCompatibilityCode.InvalidPayload, RunReplay.Read(longApp.ToJsonString()).Compatibility.Code);

        // Partial configHash / configHashAlgorithm and non-hex configHash
        var missingAlgo = JsonNode.Parse(validJson)!.AsObject();
        missingAlgo.Remove("configHashAlgorithm");
        Assert.Equal(ReplayCompatibilityCode.InvalidPayload, RunReplay.Read(missingAlgo.ToJsonString()).Compatibility.Code);

        var missingHash = JsonNode.Parse(validJson)!.AsObject();
        missingHash.Remove("configHash");
        Assert.Equal(ReplayCompatibilityCode.InvalidPayload, RunReplay.Read(missingHash.ToJsonString()).Compatibility.Code);

        var badConfigHex = JsonNode.Parse(validJson)!.AsObject();
        badConfigHex["configHash"] = new string('Z', 64);
        Assert.Equal(ReplayCompatibilityCode.InvalidPayload, RunReplay.Read(badConfigHex.ToJsonString()).Compatibility.Code);

        // Out-of-range checkpointInterval
        foreach (var badInterval in new[] { 0, RunReplay.MaximumSteps + 1 })
        {
            var badInt = JsonNode.Parse(validJson)!.AsObject();
            badInt["checkpointInterval"] = badInterval;
            Assert.Equal(ReplayCompatibilityCode.InvalidPayload, RunReplay.Read(badInt.ToJsonString()).Compatibility.Code);
        }

        // Non-object ruleset and null string property
        var nonObjRuleset = JsonNode.Parse(validJson)!.AsObject();
        nonObjRuleset["ruleset"] = 42;
        Assert.Equal(ReplayCompatibilityCode.InvalidPayload, RunReplay.Read(nonObjRuleset.ToJsonString()).Compatibility.Code);

        var nullKind = JsonNode.Parse(validJson)!.AsObject();
        nullKind["kind"] = null;
        Assert.Equal(ReplayCompatibilityCode.InvalidPayload, RunReplay.Read(nullKind.ToJsonString()).Compatibility.Code);

        // Non-hex payloadHash exercises FixedHashEquals failure path
        var badPayloadHash = JsonNode.Parse(validJson)!.AsObject();
        badPayloadHash["integrity"]!["payloadHash"] = "not-hex";
        Assert.Equal(ReplayCompatibilityCode.InvalidPayload, RunReplay.Read(badPayloadHash.ToJsonString()).Compatibility.Code);

        // CreateRecorded argument validation branches
        var initialState = run.SerializeCanonicalState();
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = RunReplay.CreateRecorded(
            initialState, replay.Steps, 0, replay.Checkpoints, replay.Outcome));
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = RunReplay.CreateRecorded(
            initialState, replay.Steps, RunReplay.MaximumSteps + 1, replay.Checkpoints, replay.Outcome));
        Assert.Throws<ArgumentException>(() => _ = RunReplay.CreateRecorded(
            initialState, replay.Steps, 1, replay.Checkpoints, replay.Outcome, appVersion: "  "));
        Assert.Throws<ArgumentException>(() => _ = RunReplay.CreateRecorded(
            initialState, replay.Steps, 1, replay.Checkpoints, replay.Outcome, appVersion: new string('a', 65)));
        Assert.Throws<ArgumentException>(() => _ = RunReplay.CreateRecorded(
            initialState, replay.Steps, 1, replay.Checkpoints, replay.Outcome, writeCaptureMetadata: true));
        Assert.Throws<ArgumentException>(() => _ = RunReplay.CreateRecorded(
            initialState, replay.Steps, 1, replay.Checkpoints, replay.Outcome,
            capturedAtUtc: "not-a-timestamp", gameplaySeed: 1UL, aiSeed: 1UL, writeCaptureMetadata: true));
        Assert.Throws<ArgumentException>(() => _ = RunReplay.CreateRecorded(
            initialState, replay.Steps, 1, replay.Checkpoints, replay.Outcome,
            capturedAtUtc: "2026-12-08T12:00:00.000Z", gameplaySeed: 1UL, aiSeed: 2UL, writeCaptureMetadata: true));
        Assert.Throws<ArgumentException>(() => _ = RunReplay.CreateRecorded(
            initialState, replay.Steps, 1, replay.Checkpoints, replay.Outcome,
            capturedAtUtc: "2026-12-08T12:00:00.000Z", gameplaySeed: 1UL, aiSeed: 1UL, writeCaptureMetadata: false));
        Assert.Throws<ArgumentException>(() => _ = RunReplay.CreateRecorded(
            initialState, replay.Steps, 1, replay.Checkpoints, replay.Outcome,
            gameplaySeed: 1UL, aiSeed: 2UL, writeCaptureMetadata: false));
        Assert.Throws<ArgumentException>(() => _ = RunReplay.CreateRecorded(
            initialState, replay.Steps, 1, replay.Checkpoints, replay.Outcome,
            gameplaySeed: 1UL, aiSeed: null, writeCaptureMetadata: false));

        // Verify work limit when bodyCanShrink is true (zero steps and non-zero steps)
        var shrinkConfig = new RunConfig(Width: 8, Height: 8, PowerSpawnIntervalTicks: 0);
        var shrinkRun = SnakeRun.CreateForTesting(
            shrinkConfig,
            body: [new GridPoint(1, 3), new GridPoint(2, 3), new GridPoint(3, 3)],
            direction: Direction.Right,
            food: new GridPoint(6, 6),
            hungerTicksRemaining: shrinkConfig.StarvationTicks,
            powerPickup: new PowerPickup(PowerKind.LastStand, new GridPoint(5, 5), 20));
        var zeroStepReplay = RunReplay.Capture(shrinkRun, [], checkpointInterval: 1);
        Assert.Equal(ReplayVerificationCode.WorkLimitExceeded, zeroStepReplay.Verify(maximumWorkUnits: 1).Code);

        var twoStepReplay = RunReplay.Capture(shrinkRun, [[Direction.Right], [Direction.Down]], checkpointInterval: 1);
        Assert.Equal(ReplayVerificationCode.WorkLimitExceeded, twoStepReplay.Verify(maximumWorkUnits: 3).Code);

        // Capture rejects continuing past terminal outcome and invalid commands
        var fatalConfig = new RunConfig(Width: 4, Height: 4, PowerSpawnIntervalTicks: 0, StarvationTicks: 1);
        var fatalRun = SnakeRun.CreateForTesting(
            fatalConfig,
            body: [new GridPoint(0, 1), new GridPoint(1, 1)],
            direction: Direction.Right,
            food: new GridPoint(3, 3),
            hungerTicksRemaining: 1);
        Assert.Throws<ArgumentException>(() => _ = RunReplay.Capture(fatalRun, [[Direction.Right], [Direction.Down]]));
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = RunReplay.Capture(fatalRun, [[(Direction)99]]));
        var tooManyCommands = Enumerable.Repeat(Direction.Right, ReplayStep.MaximumCommands + 1).ToArray();
        Assert.Throws<ArgumentException>(() => _ = RunReplay.Capture(fatalRun, [tooManyCommands]));
    }

    [Fact]
    public void Canonical_state_restore_rejects_malformed_types_overflows_and_inconsistent_counters()
    {
        var run = SnakeRun.Create(123UL, new RunConfig(Width: 4, Height: 4));
        _ = run.Step();
        var canonical = run.SerializeCanonicalState();

        static void AssertInvalidRestore(string baseline, Action<JsonObject> mutate)
        {
            var node = JsonNode.Parse(baseline)!.AsObject();
            mutate(node);
            Assert.Throws<InvalidDataException>(() => SnakeRun.RestoreCanonicalState(node.ToJsonString()));
        }

        // nearMissRecentEvents exceeding capacity
        AssertInvalidRestore(canonical, root =>
        {
            var array = new JsonArray();
            for (var i = 0; i < NearMissDetector.MaximumTrackedRecentEvents + 1; i++)
            {
                array.Add(new JsonObject { ["kind"] = 1, ["scoreBonus"] = 1, ["remainingTicks"] = 5 });
            }

            root["nearMissRecentEvents"] = array;
        });

        // Non-object nested fields, non-boolean optional flag, non-string optional field, null string
        AssertInvalidRestore(canonical, root => root["config"] = 42);
        AssertInvalidRestore(canonical, root => root["config"]!["enableAdaptation"] = "yes");
        AssertInvalidRestore(canonical, root => root["config"]!["modeId"] = 123);
        AssertInvalidRestore(canonical, root => root["rngAlgorithm"] = null);
        AssertInvalidRestore(canonical, root => root["random"]!["state"] = "not-a-uint64");

        // Non-array and oversized points / pendingDirections / undefined direction enum
        AssertInvalidRestore(canonical, root => root["body"] = "not-an-array");
        AssertInvalidRestore(canonical, root =>
        {
            var huge = new JsonArray();
            for (var i = 0; i < 17; i++)
            {
                huge.Add(new JsonObject { ["x"] = 0, ["y"] = 0 });
            }

            root["detachedObstacles"] = huge;
        });
        AssertInvalidRestore(canonical, root => root["pendingDirections"] = "not-an-array");
        AssertInvalidRestore(canonical, root => root["pendingDirections"] = new JsonArray(0, 1, 2, 3, 0, 1));
        AssertInvalidRestore(canonical, root => root["pendingDirections"] = new JsonArray(99));

        // Active combo exceeding ComboWindowTicks and session counter exceeding MaximumRestorableTick
        AssertInvalidRestore(canonical, root =>
        {
            root["tick"] = 1000;
            root["comboCount"] = 2;
            root["sessionFoodEaten"] = 2;
            root["ticksSinceLastFood"] = 500;
        });
        AssertInvalidRestore(canonical, root => root["sessionWraps"] = SnakeRun.MaximumRestorableTick + 1);
        AssertInvalidRestore(canonical, root => root["sessionNearMisses"] = SnakeRun.MaximumRestorableTick + 1);
        AssertInvalidRestore(canonical, root => root["sessionPowerupsCollected"] = SnakeRun.MaximumRestorableTick + 1);
        AssertInvalidRestore(canonical, root => root["sessionMaxCombo"] = SnakeRun.MaximumRestorableTick + 1);
    }

    [Fact]
    public void Notification_queue_and_stream_bank_cover_empty_dedup_capacity_and_invalid_kind()
    {
        var queue = new ProgressionNotificationQueue();
        Assert.Null(queue.Current);
        Assert.False(queue.TryDequeue(out _));

        Assert.True(queue.Enqueue("first", "First unlock", reducedMotion: true));
        Assert.NotNull(queue.Current);
        Assert.False(queue.Current!.MotionEnabled);
        Assert.False(queue.Enqueue("first", "Duplicate", reducedMotion: false));

        for (var i = 1; i < ProgressionNotificationQueue.MaximumPending; i++)
        {
            Assert.True(queue.Enqueue($"item-{i}", $"Unlock {i}", reducedMotion: false));
        }

        Assert.False(queue.Enqueue("overflow", "Overflow", reducedMotion: false));
        Assert.True(queue.TryDequeue(out var popped));
        Assert.Equal("first", popped!.Id);
        queue.Clear();
        Assert.Equal(0, queue.Count);
        Assert.Null(queue.Current);

        var bank = new RandomStreamBank(42UL);
        Assert.Same(bank.Gameplay, bank.Get(RandomStreamKind.Gameplay));
        Assert.Same(bank.Ai, bank.Get(RandomStreamKind.Ai));
        Assert.Same(bank.Cosmetic, bank.Get(RandomStreamKind.Cosmetic));
        Assert.Same(bank.Radio, bank.Get(RandomStreamKind.Radio));
        Assert.Same(bank.Copy, bank.Get(RandomStreamKind.Copy));
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = bank.Get((RandomStreamKind)250));
        Assert.True(RandomStreamBank.FirstDrawsDifferFromGameplay(42UL));
    }
}
