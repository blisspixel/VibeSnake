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
}
