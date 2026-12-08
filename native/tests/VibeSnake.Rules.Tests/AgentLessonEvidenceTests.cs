using System.Security.Cryptography;
using System.Text;
using VibeSnake.AgentPlay;
using VibeSnake.Rules;

namespace VibeSnake.Rules.Tests;

public sealed class AgentLessonEvidenceTests
{
    [Fact]
    public void Completed_lesson_recommends_finish_and_omits_retry_guidance()
    {
        var definition = AgentSignalSchoolCatalog.Get(AgentSignalSchoolCatalog.FirstTurnId);
        var session = CreateSession(definition);
        var initial = session.Observe();

        Assert.Null(initial.LessonProgress!.RecommendedNextTool);
        var rejected = session.SubmitAction(Request("complete-reversal", initial, AgentAction.Left));
        var completed = session.SubmitAction(Request(
            "complete-turn",
            rejected.Observation,
            AgentAction.Up));

        Assert.True(completed.Observation.LessonProgress!.AllRequirementsSatisfied);
        Assert.Equal("finish_match", completed.Observation.LessonProgress.RecommendedNextTool);
        Assert.Null(completed.Observation.LessonProgress.RetryDescriptor);

        var result = session.Finish();
        var outcome = Assert.IsType<AgentLessonOutcomeV3>(result.LessonOutcome);
        var terminalProgress = Assert.IsType<AgentLessonProgressV3>(session.Observe().LessonProgress);
        Assert.Equal(AgentLessonReviewCode.TargetReached, outcome.ReviewCode);
        Assert.Null(outcome.RetryDescriptor);
        Assert.Null(terminalProgress.RecommendedNextTool);
        Assert.Null(terminalProgress.RetryDescriptor);
    }

    [Fact]
    public void Empty_and_partial_outcomes_name_the_first_unmet_requirement_and_fresh_retry()
    {
        foreach (var definition in AgentSignalSchoolCatalog.All)
        {
            var result = CreateSession(definition).Finish();
            var outcome = Assert.IsType<AgentLessonOutcomeV3>(result.LessonOutcome);

            Assert.False(outcome.AllRequirementsSatisfied);
            Assert.Equal(AgentMatchLifecycle.Aborted, result.Lifecycle);
            Assert.Equal(0, outcome.RequirementsSatisfied);
            Assert.Equal(definition.Requirements[0].Id, outcome.FirstUnmetRequirementId);
            Assert.Equal(
                definition.Requirements[0].EvidenceSource == AgentLessonEvidenceSource.AttemptWitness
                    ? AgentLessonReviewCode.InsufficientAttemptEvidence
                    : AgentLessonReviewCode.ReplayRequirementUnmet,
                outcome.ReviewCode);
            Assert.Equal(AgentMatchEndReason.AgentFinished, outcome.EndReason);
            Assert.True(AgentSignalSchoolCatalog.IsValidOutcome(outcome));
            AssertRetry(
                outcome.RetryDescriptor!,
                definition.Id,
                AgentPassportV4.FourDirectionActionProfile);
        }

        var firstTurn = AgentSignalSchoolCatalog.Get(AgentSignalSchoolCatalog.FirstTurnId);
        var partial = CreateSession(firstTurn);
        var initial = partial.Observe();
        var rejected = partial.SubmitAction(Request("partial-reversal", initial, AgentAction.Left));
        var partialOutcome = Assert.IsType<AgentLessonOutcomeV3>(partial.Finish().LessonOutcome);

        Assert.Equal(AgentActionRejection.IllegalDirection, rejected.Rejection);
        Assert.Equal(1, partialOutcome.RequirementsSatisfied);
        Assert.Equal("legal_turn_after_rejection", partialOutcome.FirstUnmetRequirementId);
        Assert.Equal(AgentLessonReviewCode.ReplayRequirementUnmet, partialOutcome.ReviewCode);
        Assert.Equal(1, partialOutcome.AttemptEvidenceCount);
        Assert.DoesNotContain(
            typeof(AgentLessonRetryDescriptorV1).GetProperties(),
            property => property.Name.Contains("Handle", StringComparison.Ordinal)
                || property.Name.Contains("State", StringComparison.Ordinal)
                || property.Name.Contains("Key", StringComparison.Ordinal)
                || property.Name.Contains("History", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Exact_and_eight_way_concurrent_retries_record_one_attempt_witness()
    {
        var definition = AgentSignalSchoolCatalog.Get(AgentSignalSchoolCatalog.FirstTurnId);
        var session = CreateSession(definition);
        var initial = session.Observe();
        var request = Request("concurrent-reversal", initial, AgentAction.Left);

        var responses = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() => session.SubmitAction(request))));
        var exactRetry = session.SubmitAction(request);

        Assert.All(responses, response => Assert.Same(responses[0], response));
        Assert.Same(responses[0], exactRetry);
        Assert.All(responses, response =>
        {
            Assert.False(response.Accepted);
            Assert.False(response.RulesAdvanced);
            Assert.Equal(AgentActionRejection.IllegalDirection, response.Rejection);
        });
        Assert.Equal(0, session.Observe().Tick);
        Assert.Equal(1, session.Observe().LessonProgress!.AttemptEvidenceCount);
        Assert.Equal(
            ["opposite_reversal_rejected"],
            responses[0].LessonDelta!.NewlySatisfiedRequirementIds);
    }

    [Fact]
    public void Stale_conflicting_and_wrong_profile_requests_do_not_satisfy_attempt_evidence()
    {
        var definition = AgentSignalSchoolCatalog.Get(AgentSignalSchoolCatalog.FirstTurnId);

        var stale = CreateSession(definition);
        var initial = stale.Observe();
        var staleResponse = stale.SubmitAction(new AgentActionRequest(
            "stale-reversal",
            initial.Tick + 1,
            initial.StateHash,
            AgentAction.Left));
        Assert.Equal(AgentActionRejection.StaleTick, staleResponse.Rejection);
        Assert.Null(staleResponse.ActionProfile);
        Assert.Null(staleResponse.RecommendedNextTool);
        Assert.Null(staleResponse.Observation.PreviousAction!.RecommendedNextTool);
        AssertNoAttemptEvidence(staleResponse.Observation.LessonProgress);

        var conflict = CreateSession(definition);
        initial = conflict.Observe();
        var accepted = conflict.SubmitAction(Request("shared-key", initial, AgentAction.Continue));
        var conflicting = conflict.SubmitAction(Request("shared-key", initial, AgentAction.Left));
        Assert.True(accepted.Accepted);
        Assert.Equal(AgentActionRejection.IdempotencyConflict, conflicting.Rejection);
        Assert.Null(conflicting.ActionProfile);
        Assert.Null(conflicting.RecommendedNextTool);
        AssertNoAttemptEvidence(conflicting.Observation.LessonProgress);

        var burstProfile = CreateSession(
            definition,
            AgentPassportV4.FourDirectionBurstActionProfile);
        initial = burstProfile.Observe();
        var wrongStepRequest = Request("wrong-step-profile", initial, AgentAction.Left);
        var wrongStepProfile = burstProfile.SubmitAction(wrongStepRequest);
        Assert.Equal(AgentActionRejection.WrongActionProfile, wrongStepProfile.Rejection);
        Assert.False(wrongStepProfile.RulesAdvanced);
        Assert.Equal(initial.Tick, wrongStepProfile.Observation.Tick);
        Assert.Equal(initial.StateHash, wrongStepProfile.Observation.StateHash);
        Assert.Equal(
            AgentPassportV4.FourDirectionBurstActionProfile,
            wrongStepProfile.ActionProfile);
        Assert.Equal(AgentActionTools.PlayBurst, wrongStepProfile.RecommendedNextTool);
        Assert.Equal(
            AgentActionTools.PlayBurst,
            wrongStepProfile.Observation.PreviousAction!.RecommendedNextTool);
        Assert.Same(wrongStepProfile, burstProfile.SubmitAction(wrongStepRequest));
        AssertNoAttemptEvidence(wrongStepProfile.Observation.LessonProgress);

        var stepProfile = CreateSession(definition);
        initial = stepProfile.Observe();
        var wrongBurstProfile = stepProfile.SubmitBurst(new AgentBurstRequest(
            "wrong-burst-profile",
            initial.Tick,
            initial.StateHash,
            AgentAction.Left,
            1));
        Assert.Equal(AgentActionRejection.WrongActionProfile, wrongBurstProfile.Rejection);
        Assert.Equal(0, wrongBurstProfile.StepsAdvanced);
        Assert.Null(wrongBurstProfile.StopReason);
        Assert.False(wrongBurstProfile.RulesAdvanced);
        Assert.Equal(initial.Tick, wrongBurstProfile.Observation.Tick);
        Assert.Equal(
            AgentPassportV4.FourDirectionActionProfile,
            wrongBurstProfile.ActionProfile);
        Assert.Equal(AgentActionTools.PlayMove, wrongBurstProfile.RecommendedNextTool);
        AssertNoAttemptEvidence(wrongBurstProfile.Observation.LessonProgress);
    }

    [Fact]
    public void Attempt_witnesses_are_bounded_and_hash_every_accepted_witness()
    {
        var definition = AgentSignalSchoolCatalog.Get(AgentSignalSchoolCatalog.FirstTurnId);
        var config = RunModeCatalog.CreateConfig(RunModeCatalog.Get(
            definition.ModeId,
            RunModeCatalog.CurrentModeVersion));
        var tracker = new AgentLessonEvidenceTracker(definition.Id, config);
        var snapshot = SnakeRun.Create(definition.PracticeSeed, config).GetSnapshot();

        for (var index = 0; index < AgentSignalSchoolCatalog.MaximumAttemptWitnesses; index++)
        {
            Assert.True(tracker.TryRecordOppositeReversal(
                AgentLessonAttemptOperation.Step,
                $"witness-{index}",
                snapshot,
                AgentAction.Left));
        }

        Assert.False(tracker.TryRecordOppositeReversal(
            AgentLessonAttemptOperation.Step,
            "witness-over-cap",
            snapshot,
            AgentAction.Left));
        var progress = tracker.Snapshot(
            AgentLessonEvidenceState.Live,
            AgentPassportV4.FourDirectionActionProfile);
        Assert.Equal(32, progress.AttemptEvidenceCount);
        Assert.Matches("^[0-9a-f]{64}$", progress.AttemptEvidenceHash);
        Assert.True(AgentSignalSchoolCatalog.IsValidProgress(progress));
    }

    [Fact]
    public void Replay_evaluator_rejects_witness_shape_profile_identity_and_state_divergence()
    {
        var definition = AgentSignalSchoolCatalog.Get(AgentSignalSchoolCatalog.FirstTurnId);
        var config = RunModeCatalog.CreateConfig(RunModeCatalog.Get(
            definition.ModeId,
            RunModeCatalog.CurrentModeVersion));
        var run = SnakeRun.Create(definition.PracticeSeed, config);
        var initial = run.GetSnapshot();
        var replay = RunReplay.Capture(run, [[Direction.Up]]);
        var witness = new AgentLessonAttemptWitnessV1(
            1,
            AgentLessonAttemptOperation.Step,
            Hash("valid-witness"),
            initial.Tick,
            initial.StateHash,
            AgentAction.Left);
        var progress = AgentLessonEvidenceReplayEvaluator.Evaluate(
            definition.Id,
            AgentPassportV4.FourDirectionActionProfile,
            replay,
            [witness]);

        Assert.True(progress.AllRequirementsSatisfied);
        Assert.Equal(AgentLessonEvidenceState.Verified, progress.EvidenceState);
        AgentLessonAttemptWitnessV1[] invalid =
        [
            witness with { Ordinal = 0 },
            witness with { Ordinal = 2 },
            witness with { Operation = AgentLessonAttemptOperation.Burst },
            witness with { IdempotencyKeyHash = witness.IdempotencyKeyHash.ToUpperInvariant() },
            witness with { IdempotencyKeyHash = "short" },
            witness with { Tick = -1 },
            witness with { Tick = replay.Steps.Count + 1 },
            witness with { StateHash = AlternateHash(initial.StateHash) },
            witness with { Action = AgentAction.Up },
            witness with { Action = AgentAction.Continue },
            witness with { Action = (AgentAction)255 },
        ];
        Assert.All(invalid, item => Assert.Throws<InvalidOperationException>(() =>
            AgentLessonEvidenceReplayEvaluator.Evaluate(
                definition.Id,
                AgentPassportV4.FourDirectionActionProfile,
                replay,
                [item])));
        Assert.Throws<InvalidOperationException>(() =>
            AgentLessonEvidenceReplayEvaluator.Evaluate(
                definition.Id,
                AgentPassportV4.FourDirectionActionProfile,
                replay,
                [witness, witness with { Ordinal = 2 }]));
        var playback = new RunReplayPlayback(replay);
        Assert.True(playback.TryAdvance(out _));
        var later = witness with
        {
            IdempotencyKeyHash = Hash("later-witness"),
            Tick = 1,
            StateHash = playback.CurrentSnapshot.StateHash,
            Action = AgentAction.Down,
        };
        Assert.Throws<InvalidOperationException>(() =>
            AgentLessonEvidenceReplayEvaluator.Evaluate(
                definition.Id,
                AgentPassportV4.FourDirectionActionProfile,
                replay,
                [later, witness with { Ordinal = 2 }]));
        Assert.Throws<ArgumentException>(() => AgentLessonEvidenceReplayEvaluator.Evaluate(
            definition.Id,
            "unknown-profile",
            replay,
            [witness]));
    }

    [Fact]
    public void Replay_requirements_enforce_wrap_hunger_exit_power_recovery_combo_and_death_facts()
    {
        AssertWrapAndHungerFacts();
        AssertExitFacts();
        AssertPowerFacts();
        AssertRecoveryFacts();
        AssertComboFacts();
        AssertDeathFacts();
    }

    [Fact]
    public void Progress_delta_and_validators_reject_cross_field_drift()
    {
        var definition = AgentSignalSchoolCatalog.Get(AgentSignalSchoolCatalog.FirstTurnId);
        var session = CreateSession(definition);
        var before = session.Observe().LessonProgress!;
        var initial = session.Observe();
        var rejection = session.SubmitAction(Request("validator-reversal", initial, AgentAction.Left));
        var after = rejection.Observation.LessonProgress!;
        var delta = AgentSignalSchoolCatalog.Delta(before, after);

        Assert.Equal(AgentLessonProgressDeltaV2.Contract, delta.Schema);
        Assert.Equal(["opposite_reversal_rejected"], delta.NewlySatisfiedRequirementIds);
        Assert.Equal(0, delta.PreviousRequirementsSatisfied);
        Assert.Equal(1, delta.CurrentRequirementsSatisfied);
        Assert.False(delta.AllRequirementsReachedThisMutation);
        Assert.Throws<ArgumentNullException>(() => AgentSignalSchoolCatalog.Delta(null!, after));
        Assert.Throws<ArgumentNullException>(() => AgentSignalSchoolCatalog.Delta(before, null!));
        Assert.Throws<ArgumentException>(() => AgentSignalSchoolCatalog.Delta(
            before,
            after with { LessonId = AgentSignalSchoolCatalog.WrapLineId }));
        Assert.Throws<ArgumentException>(() => AgentSignalSchoolCatalog.Delta(
            before,
            after with { Requirements = after.Requirements.Reverse().ToArray() }));
        Assert.Throws<ArgumentException>(() => AgentSignalSchoolCatalog.Delta(after, before));
        Assert.Throws<ArgumentException>(() => AgentSignalSchoolCatalog.Delta(
            after,
            after with { AttemptEvidenceHash = AlternateHash(after.AttemptEvidenceHash) }));
        Assert.Throws<ArgumentException>(() => AgentSignalSchoolCatalog.Delta(
            after,
            after with { AttemptEvidenceCount = after.AttemptEvidenceCount + 1 }));
        Assert.Throws<ArgumentException>(() => AgentSignalSchoolCatalog.Delta(
            after,
            after with { Requirements = before.Requirements }));

        Assert.True(AgentSignalSchoolCatalog.IsValidProgress(before));
        AgentLessonProgressV3?[] invalidProgress =
        [
            null,
            before with { Schema = "wrong" },
            before with { LessonId = "missing" },
            before with { Title = "Wrong" },
            before with { Instruction = "Wrong" },
            before with { EvaluationPolicyId = "wrong" },
            before with { EvidenceState = (AgentLessonEvidenceState)255 },
            before with { AttemptEvidenceCount = -1 },
            before with { AttemptEvidenceCount = AgentSignalSchoolCatalog.MaximumAttemptWitnesses + 1 },
            before with { AttemptEvidenceHash = "short" },
            before with { AttemptEvidenceHash = before.AttemptEvidenceHash.ToUpperInvariant() },
            before with { AttemptEvidenceHash = AlternateHash(before.AttemptEvidenceHash) },
            after with { AttemptEvidenceHash = AgentSignalSchoolCatalog.EmptyAttemptEvidenceHash },
            after with
            {
                AttemptEvidenceCount = 0,
                AttemptEvidenceHash = AgentSignalSchoolCatalog.EmptyAttemptEvidenceHash,
            },
            after with
            {
                Requirements = before.Requirements,
                RequirementsSatisfied = 0,
                FirstUnmetRequirementId = before.FirstUnmetRequirementId,
            },
            before with { Requirements = before.Requirements.Take(1).ToArray() },
            before with { Requirements = before.Requirements.Reverse().ToArray() },
            before with { RequirementsSatisfied = 1 },
            before with { AllRequirementsSatisfied = true },
            before with { FirstUnmetRequirementId = "legal_turn_after_rejection" },
            before with { RecommendedNextTool = "finish_match" },
            before with { EvidenceState = AgentLessonEvidenceState.Verified },
            before with { RetryDescriptor = AgentSignalSchoolCatalog.CreateRetryDescriptor(
                definition.Id,
                AgentPassportV4.FourDirectionActionProfile) },
        ];
        Assert.All(invalidProgress, value => Assert.False(AgentSignalSchoolCatalog.IsValidProgress(value)));
        var wrapProgress = CreateSession(AgentSignalSchoolCatalog.Get(
            AgentSignalSchoolCatalog.WrapLineId)).Observe().LessonProgress!;
        Assert.False(AgentSignalSchoolCatalog.IsValidProgress(wrapProgress with
        {
            AttemptEvidenceCount = 1,
            AttemptEvidenceHash = AlternateHash(wrapProgress.AttemptEvidenceHash),
        }));

        var outcome = Assert.IsType<AgentLessonOutcomeV3>(session.Finish().LessonOutcome);
        Assert.True(AgentSignalSchoolCatalog.IsValidOutcome(outcome));
        AgentLessonOutcomeV3?[] invalidOutcomes =
        [
            null,
            outcome with { Schema = "wrong" },
            outcome with { LessonId = "missing" },
            outcome with { EvaluationPolicyId = "wrong" },
            outcome with { ReviewCode = (AgentLessonReviewCode)255 },
            outcome with { ReviewCode = AgentLessonReviewCode.TargetReached },
            outcome with { EndReason = AgentMatchEndReason.None },
            outcome with { EndReason = AgentMatchEndReason.ReplayFailure },
            outcome with { EndReason = (AgentMatchEndReason)255 },
            outcome with { AttemptEvidenceCount = -1 },
            outcome with { ReplayPayloadHash = "short" },
            outcome with { AttemptEvidenceHash = "short" },
            outcome with
            {
                AttemptEvidenceHash = AgentSignalSchoolCatalog.EmptyAttemptEvidenceHash,
                EvidenceHash = AgentLessonEvidenceReplayEvaluator.ComputeEvidenceHash(
                    outcome.ReplayPayloadHash,
                    AgentSignalSchoolCatalog.EmptyAttemptEvidenceHash),
            },
            outcome with
            {
                AttemptEvidenceCount = 0,
                AttemptEvidenceHash = AgentSignalSchoolCatalog.EmptyAttemptEvidenceHash,
                EvidenceHash = AgentLessonEvidenceReplayEvaluator.ComputeEvidenceHash(
                    outcome.ReplayPayloadHash,
                    AgentSignalSchoolCatalog.EmptyAttemptEvidenceHash),
            },
            outcome with
            {
                Requirements = before.Requirements,
                RequirementsSatisfied = 0,
                FirstUnmetRequirementId = before.FirstUnmetRequirementId,
                ReviewCode = AgentLessonReviewCode.InsufficientAttemptEvidence,
            },
            outcome with { EvidenceHash = AlternateHash(outcome.EvidenceHash) },
            outcome with { RequirementsSatisfied = 2 },
            outcome with { AllRequirementsSatisfied = true },
            outcome with { FirstUnmetRequirementId = "opposite_reversal_rejected" },
            outcome with { RetryDescriptor = outcome.RetryDescriptor! with { Tool = "get_match" } },
            outcome with { RetryDescriptor = outcome.RetryDescriptor! with { FreshSessionRequired = false } },
        ];
        Assert.All(invalidOutcomes, value => Assert.False(AgentSignalSchoolCatalog.IsValidOutcome(value)));
        var wrapOutcome = Assert.IsType<AgentLessonOutcomeV3>(CreateSession(
            AgentSignalSchoolCatalog.Get(AgentSignalSchoolCatalog.WrapLineId)).Finish().LessonOutcome);
        var nonEmptyAttemptHash = AlternateHash(wrapOutcome.AttemptEvidenceHash);
        Assert.False(AgentSignalSchoolCatalog.IsValidOutcome(wrapOutcome with
        {
            AttemptEvidenceHash = nonEmptyAttemptHash,
            EvidenceHash = AgentLessonEvidenceReplayEvaluator.ComputeEvidenceHash(
                wrapOutcome.ReplayPayloadHash,
                nonEmptyAttemptHash),
        }));
        Assert.False(AgentSignalSchoolCatalog.IsValidOutcome(wrapOutcome with
        {
            AttemptEvidenceCount = 1,
            AttemptEvidenceHash = nonEmptyAttemptHash,
            EvidenceHash = AgentLessonEvidenceReplayEvaluator.ComputeEvidenceHash(
                wrapOutcome.ReplayPayloadHash,
                nonEmptyAttemptHash),
        }));
    }

    [Theory]
    [MemberData(nameof(NonPracticeSeeds))]
    public void Non_practice_seed_rows_reach_the_same_replay_evaluated_requirements(
        string lessonId,
        ulong seed,
        string expectedEvidence)
    {
        var definition = AgentSignalSchoolCatalog.Get(lessonId);
        Assert.NotEqual(definition.PracticeSeed, seed);
        var options = new AgentMatchOptions(
            $"non-practice-{lessonId}-{seed}",
            definition.ModeId,
            RunModeCatalog.CurrentModeVersion,
            seed,
            AgentSeedVisibility.Open,
            definition.MaximumSteps);
        var session = new AgentMatchSession(options);
        var witnesses = new List<AgentLessonAttemptWitnessV1>();
        if (lessonId == AgentSignalSchoolCatalog.FirstTurnId)
        {
            var initial = session.Observe();
            var key = $"non-practice-{lessonId}-{seed}-reversal";
            var rejected = session.SubmitAction(Request(
                key,
                initial,
                AgentLessonRouteDriver.OppositeAction(initial)));
            Assert.Equal(AgentActionRejection.IllegalDirection, rejected.Rejection);
            witnesses.Add(new AgentLessonAttemptWitnessV1(
                1,
                AgentLessonAttemptOperation.Step,
                Hash(key),
                initial.Tick,
                initial.StateHash,
                AgentLessonRouteDriver.OppositeAction(initial)));
        }

        AgentMatchResultV5? result = null;
        for (var step = 0; step < definition.MaximumSteps && result is null; step++)
        {
            var observation = session.Observe();
            var response = session.SubmitAction(Request(
                $"non-practice-{lessonId}-{seed}-{step}",
                observation,
                AgentLessonRouteDriver.ChooseAction(lessonId, observation)));
            Assert.True(response.Accepted, $"{lessonId}@{seed}: {response.Rejection}");
            result = response.MatchResult;
            if (lessonId == AgentSignalSchoolCatalog.FirstTurnId)
            {
                break;
            }
        }

        result ??= session.Finish();
        var progress = AgentLessonEvidenceReplayEvaluator.Evaluate(
            lessonId,
            AgentPassportV4.FourDirectionActionProfile,
            result.VerifiedReplay,
            witnesses);
        Assert.True(
            progress.AllRequirementsSatisfied,
            $"{lessonId}@{seed}: first unmet {progress.FirstUnmetRequirementId}; replay={result.ReplayPayloadHash}");
        var evidence = $"{result.ReplayPayloadHash}/{progress.AttemptEvidenceHash}/" +
            AgentLessonEvidenceReplayEvaluator.ComputeEvidenceHash(
                result.ReplayPayloadHash,
                progress.AttemptEvidenceHash);
        Assert.Equal(expectedEvidence, evidence);
    }

    public static TheoryData<string, ulong, string> NonPracticeSeeds =>
        new()
        {
            {
                AgentSignalSchoolCatalog.FirstTurnId,
                1UL,
                "512dfae1a4018f4680f2db285a5946d5f5f90a7df1f3b85add6697607effd908/5f49e62dff40d45e87b7a6a2ccad1445be61a45fa2d4cf457da3eab681fd093f/ef16dfc7f3480bd5395dd8359c59871eeef8adabb95cb387b55a211298c93451"
            },
            {
                AgentSignalSchoolCatalog.FirstTurnId,
                2UL,
                "3b6bd61e7540203bef644fd2b4393ebf52eadb70a586e5966c1c953e12f2c74b/9a48362802a2b5fd877b0c16b0f21f8bc79fc4cfd7fa0b298d237098f628fe2e/641f3ab3629c0ddea7ad24b352f06f65c957ee0dc08ca58bfec7af4f451efad2"
            },
            {
                AgentSignalSchoolCatalog.WrapLineId,
                1UL,
                "1565de96df0ae908527a085e1d335f10bd8ce71127de9085efa5b79c60e59363/e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855/109c980894a75f6bd205d099d1ccfdb549820b56420de39d0d1968dfc2c18f4e"
            },
            {
                AgentSignalSchoolCatalog.WrapLineId,
                2UL,
                "3347d232ff00069bb8ce0bc73c7f9868422549e029b1e8288555a1a84488fe37/e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855/0714023c0473f9d8d1debd32cdbe7f29d732f260a247739ae2a1a899f6f31867"
            },
            {
                AgentSignalSchoolCatalog.HungerRouteId,
                1UL,
                "42255631eff66ade03d36f09ac7fc8ace6d5476318319391ec91a7c05f406357/e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855/0adcfbdc7c58c1ee97463b8f8fafc90a8805012268ceec58ea5ed47cd72f4720"
            },
            {
                AgentSignalSchoolCatalog.HungerRouteId,
                2UL,
                "2559cd4a43a511b663086698b5d16b3d7e8e951bb7aaf21046c989a0db902ec7/e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855/3185d86e4c8d9a5a3315cf76c7cfa2adbec194b5ec8599894fc26236655af1e9"
            },
            {
                AgentSignalSchoolCatalog.ExitRouteId,
                1UL,
                "26078e77e68165619dbb7b0e24af99e63bc8c900785eaebbdb8252b270aaf611/e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855/17576b657a89b3a1e71327ca997a1294c54a3837dd6769904010b613a43e3db5"
            },
            {
                AgentSignalSchoolCatalog.ExitRouteId,
                2UL,
                "d0b97f2034411fb09dc0e8669021cb9f4164c9a22cbfa472bb474b96d983045f/e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855/3f424cbb3ddba66e439183a9639200c4ab93cbcde7844d1e99238c6e683715b1"
            },
            {
                AgentSignalSchoolCatalog.PowerRouteId,
                3UL,
                "70182c8aa6b21d961322339dd7da661bb4196fbb144fb93e3bdf2ca20efb3a74/e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855/5ca9f33066a069baa28021088e4cc73e22d946203b404a448a025c58116b0b8b"
            },
            {
                AgentSignalSchoolCatalog.PowerRouteId,
                2UL,
                "ba03e9da492691cf839f6cbb9c0ed735a1ca05af9a3eeabea948097be8da8b89/e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855/4da70912f5ee720e5b6c4321c6613980402159461a6a624ec7193566e6f2bd55"
            },
            {
                AgentSignalSchoolCatalog.RecoverRouteId,
                5UL,
                "51fc3199f72574a8c93da7971131a8e064436beb8db5ed3fef909dcb946e0a73/e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855/e75752dc9f1119c778476b167a629574020f62c02fc5f16c7cb23561021960a5"
            },
            {
                AgentSignalSchoolCatalog.RecoverRouteId,
                6UL,
                "ae8065ed38ac41bc7ffc9f09e4e93f3ed21a530c8bdebccf73f5da20cf564652/e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855/cdd203ff86d0a5571a5e5f5804b6bd14698b767cccd61ba9d3a13ead79533a3b"
            },
            {
                AgentSignalSchoolCatalog.ComboRouteId,
                1UL,
                "e8513b96b42b9b8ff8d3a77dc7a020344c3dbddd5ed78a3f1f355112614a331f/e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855/720b63ef6f845514602ee8be44fcd9d74423709d315c48b85fc9c8c6745f8965"
            },
            {
                AgentSignalSchoolCatalog.ComboRouteId,
                2UL,
                "a118036e89a4dadf7fdadeba601470d471e83e7922ef948565a734a0f9b1aa21/e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855/9fd6991496d07255db591aaeb5c848a2a15d7bc0f0ca876abc01f12546be3aed"
            },
            {
                AgentSignalSchoolCatalog.DeathReadId,
                1UL,
                "1576fdc135d76014f9c4bc7cf481d7a61eb7ef4ed1670f3b2eb8ac45aac35c11/e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855/35d093fe3bdbb1cdbbe79de5da37151253f03b4f8ebde71517378f3bccc06851"
            },
            {
                AgentSignalSchoolCatalog.DeathReadId,
                2UL,
                "5061d51b9aeda371508bb1d3cdc640ff9db9fdbb688b1b138d1e5c371de1f18e/e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855/2bb9e5d9f5cc89512eb13ac9834d73c4f8a3b43c32481cebade56de80412f7e8"
            },
        };

    private static void AssertWrapAndHungerFacts()
    {
        var wrap = Tracker(AgentSignalSchoolCatalog.WrapLineId, out var before);
        var deadAfterWrap = before with
        {
            Tick = 1,
            Status = RunStatus.Dead,
            DeathCause = DeathCause.SelfCollision,
        };
        wrap.RecordStep(
            before,
            Result(deadAfterWrap, new RunEventDetail(RunEventKind.Wrapped)),
            deadAfterWrap);
        AssertProgress(wrap, 1, "running_after_wrap");

        wrap = Tracker(AgentSignalSchoolCatalog.WrapLineId, out before);
        var runningAfterWrap = before with { Tick = 1 };
        wrap.RecordStep(
            before,
            Result(runningAfterWrap, new RunEventDetail(RunEventKind.Wrapped)),
            runningAfterWrap);
        AssertProgress(wrap, 2, null);

        var hunger = Tracker(AgentSignalSchoolCatalog.HungerRouteId, out before);
        var starvation = before with
        {
            Tick = 1,
            Status = RunStatus.Dead,
            DeathCause = DeathCause.Starvation,
        };
        hunger.RecordStep(
            before,
            Result(starvation, new RunEventDetail(RunEventKind.AteFood)),
            starvation);
        AssertProgress(hunger, 1, "food_before_starvation");

        hunger = Tracker(AgentSignalSchoolCatalog.HungerRouteId, out before);
        var fed = before with { Tick = 1 };
        hunger.RecordStep(before, Result(fed, new RunEventDetail(RunEventKind.AteFood)), fed);
        AssertProgress(hunger, 2, null);
    }

    private static void AssertExitFacts()
    {
        var tracker = Tracker(AgentSignalSchoolCatalog.ExitRouteId, out var before);
        before = before with
        {
            Body = [new GridPoint(1, 1)],
            Direction = Direction.Right,
            DetachedObstacles = Array.Empty<GridPoint>(),
        };
        var noGrowth = before with { Tick = 1 };
        tracker.RecordStep(
            before,
            Result(noGrowth, new RunEventDetail(RunEventKind.AteFood)),
            noGrowth);
        AssertProgress(tracker, 0, "food_growth");

        tracker = Tracker(AgentSignalSchoolCatalog.ExitRouteId, out before);
        before = before with
        {
            Body = [new GridPoint(1, 1)],
            Direction = Direction.Right,
        };
        var oneExit = before with
        {
            Tick = 1,
            Body = [new GridPoint(1, 1), new GridPoint(2, 1)],
            DetachedObstacles = [new GridPoint(3, 1), new GridPoint(2, 0)],
            DetachedObstacleTicksRemaining = 1,
        };
        tracker.RecordStep(
            before,
            Result(oneExit, new RunEventDetail(RunEventKind.AteFood)),
            oneExit);
        AssertProgress(tracker, 1, "two_structural_exits_after_growth");

        tracker = Tracker(AgentSignalSchoolCatalog.ExitRouteId, out before);
        before = before with
        {
            Body = [new GridPoint(1, 1)],
            Direction = Direction.Right,
        };
        var twoExits = before with
        {
            Tick = 1,
            Body = [new GridPoint(1, 1), new GridPoint(2, 1)],
            DetachedObstacles = [new GridPoint(3, 1)],
            DetachedObstacleTicksRemaining = 1,
        };
        tracker.RecordStep(
            before,
            Result(twoExits, new RunEventDetail(RunEventKind.AteFood)),
            twoExits);
        AssertProgress(tracker, 2, null);
    }

    private static void AssertPowerFacts()
    {
        var tracker = Tracker(AgentSignalSchoolCatalog.PowerRouteId, out var before);
        var after = before with { Tick = 1 };
        tracker.RecordStep(before, Result(
            after,
            new RunEventDetail(RunEventKind.PowerActivated, Power: PowerKind.Shield),
            new RunEventDetail(RunEventKind.PowerCollected, Power: PowerKind.Shield)), after);
        AssertProgress(tracker, 1, "same_power_activated");

        tracker = Tracker(AgentSignalSchoolCatalog.PowerRouteId, out before);
        after = before with { Tick = 1 };
        tracker.RecordStep(before, Result(
            after,
            new RunEventDetail(RunEventKind.PowerCollected, Power: PowerKind.Shield),
            new RunEventDetail(RunEventKind.PowerActivated, Power: PowerKind.Boost)), after);
        AssertProgress(tracker, 1, "same_power_activated");

        tracker = Tracker(AgentSignalSchoolCatalog.PowerRouteId, out before);
        after = before with { Tick = 1 };
        tracker.RecordStep(before, Result(
            after,
            new RunEventDetail(RunEventKind.PowerCollected, Power: PowerKind.Shield),
            new RunEventDetail(RunEventKind.PowerActivated, Power: PowerKind.Shield)), after);
        AssertProgress(tracker, 2, null);
    }

    private static void AssertRecoveryFacts()
    {
        var tracker = Tracker(AgentSignalSchoolCatalog.RecoverRouteId, out var before);
        var dead = before with
        {
            Tick = 1,
            Status = RunStatus.Dead,
            DeathCause = DeathCause.SelfCollision,
        };
        tracker.RecordStep(before, Result(
            dead,
            new RunEventDetail(RunEventKind.CollisionPrevented,
                Cause: DeathCause.SelfCollision,
                Power: PowerKind.Shield)), dead);
        AssertProgress(tracker, 1, "running_after_recovery");

        tracker = Tracker(AgentSignalSchoolCatalog.RecoverRouteId, out before);
        var running = before with { Tick = 1 };
        tracker.RecordStep(before, Result(
            running,
            new RunEventDetail(RunEventKind.CollisionPrevented,
                Cause: DeathCause.SelfCollision,
                Power: PowerKind.Shield)), running);
        AssertProgress(tracker, 2, null);

        tracker = Tracker(AgentSignalSchoolCatalog.RecoverRouteId, out before);
        tracker.RecordStep(before, Result(
            running,
            new RunEventDetail(RunEventKind.CollisionPrevented, Cause: DeathCause.None)), running);
        AssertProgress(tracker, 0, "collision_prevented");
    }

    private static void AssertComboFacts()
    {
        var tracker = Tracker(AgentSignalSchoolCatalog.ComboRouteId, out var before);
        for (var combo = 1; combo <= 2; combo++)
        {
            var after = before with { Tick = before.Tick + 1, ComboCount = combo };
            tracker.RecordStep(
                before,
                Result(after, new RunEventDetail(RunEventKind.AteFood)),
                after);
            before = after;
        }
        AssertProgress(tracker, 0, "three_food");

        var completed = before with { Tick = before.Tick + 1, ComboCount = 3 };
        tracker.RecordStep(
            before,
            Result(completed, new RunEventDetail(RunEventKind.AteFood)),
            completed);
        AssertProgress(tracker, 2, null);
    }

    private static void AssertDeathFacts()
    {
        var tracker = Tracker(AgentSignalSchoolCatalog.DeathReadId, out var before);
        var dead = before with
        {
            Tick = 1,
            Status = RunStatus.Dead,
            DeathCause = DeathCause.Starvation,
        };
        tracker.RecordStep(before, Result(
            dead,
            new RunEventDetail(RunEventKind.Died, Cause: DeathCause.SelfCollision)), dead);
        AssertProgress(tracker, 1, "matching_death_event");

        tracker = Tracker(AgentSignalSchoolCatalog.DeathReadId, out before);
        tracker.RecordStep(before, Result(
            dead,
            new RunEventDetail(RunEventKind.Died, Cause: DeathCause.Starvation)), dead);
        AssertProgress(tracker, 2, null);

        tracker = Tracker(AgentSignalSchoolCatalog.DeathReadId, out before);
        var running = before with { Tick = 1 };
        tracker.RecordStep(before, Result(
            running,
            new RunEventDetail(RunEventKind.Died, Cause: DeathCause.Starvation)), running);
        AssertProgress(tracker, 0, "terminal_death");
    }

    private static AgentLessonEvidenceTracker Tracker(
        string lessonId,
        out RunSnapshot snapshot)
    {
        var definition = AgentSignalSchoolCatalog.Get(lessonId);
        var config = RunModeCatalog.CreateConfig(RunModeCatalog.Get(
            definition.ModeId,
            RunModeCatalog.CurrentModeVersion));
        snapshot = SnakeRun.Create(definition.PracticeSeed, config).GetSnapshot();
        return new AgentLessonEvidenceTracker(lessonId, config);
    }

    private static RunStepResult Result(
        RunSnapshot after,
        params RunEventDetail[] events) =>
        new(after.Tick, RunEvent.None, events, after.Status, after.DeathCause, after.StateHash);

    private static AgentMatchSession CreateSession(
        AgentSignalLessonDefinitionV2 definition,
        string actionProfile = AgentPassportV4.FourDirectionActionProfile) =>
        new(new AgentMatchOptions(
            $"evidence-{definition.Id}-{actionProfile}",
            definition.ModeId,
            RunModeCatalog.CurrentModeVersion,
            definition.PracticeSeed,
            AgentSeedVisibility.Open,
            definition.MaximumSteps,
            actionProfile: actionProfile,
            lessonId: definition.Id));

    private static AgentActionRequest Request(
        string key,
        AgentObservationV5 observation,
        AgentAction action) =>
        new(key, observation.Tick, observation.StateHash, action);

    private static void AssertNoAttemptEvidence(AgentLessonProgressV3? progress)
    {
        Assert.NotNull(progress);
        Assert.Equal(0, progress.AttemptEvidenceCount);
        Assert.Equal("opposite_reversal_rejected", progress.FirstUnmetRequirementId);
    }

    private static void AssertProgress(
        AgentLessonEvidenceTracker tracker,
        int requirementsSatisfied,
        string? firstUnmet)
    {
        var progress = tracker.Snapshot(
            AgentLessonEvidenceState.Live,
            AgentPassportV4.FourDirectionActionProfile);
        Assert.Equal(requirementsSatisfied, progress.RequirementsSatisfied);
        Assert.Equal(firstUnmet, progress.FirstUnmetRequirementId);
        Assert.Equal(requirementsSatisfied == 2, progress.AllRequirementsSatisfied);
        Assert.True(AgentSignalSchoolCatalog.IsValidProgress(progress));
    }

    private static void AssertRetry(
        AgentLessonRetryDescriptorV1 retry,
        string lessonId,
        string actionProfile)
    {
        Assert.Equal(AgentLessonRetryDescriptorV1.Contract, retry.Schema);
        Assert.Equal("start_lesson", retry.Tool);
        Assert.Equal(lessonId, retry.LessonId);
        Assert.Equal(actionProfile, retry.ActionProfile);
        Assert.True(retry.FreshSessionRequired);
    }

    private static string Hash(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static string AlternateHash(string value) =>
        value[0] == '0' ? $"1{value[1..]}" : $"0{value[1..]}";
}
