namespace VibeSnake.Rules.Tests;

public sealed class RemainingPowerTests
{
    [Fact]
    public void Bait_records_head_and_biases_next_food_spawn()
    {
        var run = SnakeRun.CreateForTesting(
            new RunConfig(
                Width: 6,
                Height: 4,
                StarvationTicks: 100,
                PowerSpawnIntervalTicks: 0,
                PowerVisibleTicks: 4),
            [new GridPoint(1, 1)],
            Direction.Right,
            new GridPoint(4, 1),
            hungerTicksRemaining: 100,
            powerPickup: new PowerPickup(PowerKind.Bait, new GridPoint(2, 1), 3));

        var collected = run.Step();
        Assert.Equal(new GridPoint(2, 1), run.BaitPosition);
        Assert.Contains(
            collected.OrderedEvents,
            value => value.Kind == RunEventKind.PowerActivated && value.Power == PowerKind.Bait);
        Assert.Equal(new GridPoint(4, 1), run.Food);

        // Eating with bait set clears the marker on respawn.
        run.Step();
        run.Step();
        Assert.Null(run.BaitPosition);
    }

    [Fact]
    public void Gluttony_eats_food_without_growing()
    {
        var run = SnakeRun.CreateForTesting(
            new RunConfig(
                Width: 6,
                Height: 4,
                StarvationTicks: 100,
                PowerSpawnIntervalTicks: 0,
                PowerVisibleTicks: 4,
                GluttonyDurationTicks: 4),
            [new GridPoint(1, 1), new GridPoint(2, 1)],
            Direction.Right,
            new GridPoint(3, 1),
            hungerTicksRemaining: 100,
            gluttonyTicksRemaining: 3);

        var result = run.Step();
        Assert.Equal(2, run.Body.Count);
        Assert.Equal(new GridPoint(3, 1), run.Head);
        Assert.Contains(result.OrderedEvents, value => value.Kind == RunEventKind.AteFood);
        Assert.Equal(2, run.GluttonyTicksRemaining);
    }

    [Fact]
    public void Segment_detach_creates_obstacles_and_phase_shift_bypasses_them()
    {
        var body = new[]
        {
            new GridPoint(0, 1),
            new GridPoint(1, 1),
            new GridPoint(2, 1),
            new GridPoint(3, 1),
            new GridPoint(4, 1),
            new GridPoint(5, 1),
        };
        var run = SnakeRun.CreateForTesting(
            new RunConfig(
                Width: 10,
                Height: 4,
                StarvationTicks: 100,
                PowerSpawnIntervalTicks: 0,
                PowerVisibleTicks: 4,
                SegmentDetachObstacleTicks: 4,
                SegmentDetachMaxSegments: 5),
            body,
            Direction.Right,
            new GridPoint(8, 1),
            hungerTicksRemaining: 100,
            powerPickup: new PowerPickup(PowerKind.SegmentDetach, new GridPoint(6, 1), 3));

        var detached = run.Step();
        // Move without food: add head then remove tail (length stays 6), then detach 5 -> length 1.
        Assert.Single(run.Body);
        Assert.Equal(5, run.DetachedObstacles.Count);
        Assert.Equal(4, run.DetachedObstacleTicksRemaining);
        Assert.Contains(
            detached.OrderedEvents,
            value => value is { Kind: RunEventKind.PowerActivated, Power: PowerKind.SegmentDetach, Value: 5 });

        // Without phase shift, stepping into an obstacle kills.
        var lethal = SnakeRun.CreateForTesting(
            new RunConfig(
                Width: 10,
                Height: 4,
                StarvationTicks: 100,
                PowerSpawnIntervalTicks: 0,
                PowerVisibleTicks: 4,
                SegmentDetachObstacleTicks: 4),
            [new GridPoint(2, 1)],
            Direction.Left,
            new GridPoint(8, 1),
            hungerTicksRemaining: 100,
            detachedObstacles: [new GridPoint(1, 1)],
            detachedObstacleTicksRemaining: 3);
        var death = lethal.Step();
        Assert.Equal(RunStatus.Dead, lethal.Status);
        Assert.Equal(DeathCause.SelfCollision, lethal.DeathCause);
        Assert.Equal(RunEvent.Died, death.Events);

        // Phase shift allows moving through obstacles.
        var phased = SnakeRun.CreateForTesting(
            new RunConfig(
                Width: 10,
                Height: 4,
                StarvationTicks: 100,
                PowerSpawnIntervalTicks: 0,
                PowerVisibleTicks: 4,
                SegmentDetachObstacleTicks: 4),
            [new GridPoint(2, 1)],
            Direction.Left,
            new GridPoint(8, 1),
            hungerTicksRemaining: 100,
            phaseShiftTicksRemaining: 2,
            detachedObstacles: [new GridPoint(1, 1)],
            detachedObstacleTicksRemaining: 3);
        phased.Step();
        Assert.Equal(RunStatus.Running, phased.Status);
        Assert.Equal(new GridPoint(1, 1), phased.Head);
    }

    [Fact]
    public void Remaining_powers_round_trip_canonical_state()
    {
        var run = SnakeRun.CreateForTesting(
            new RunConfig(
                Width: 8,
                Height: 4,
                StarvationTicks: 100,
                PowerSpawnIntervalTicks: 0,
                PowerVisibleTicks: 4,
                GluttonyDurationTicks: 5,
                SegmentDetachObstacleTicks: 6),
            [new GridPoint(1, 1), new GridPoint(2, 1)],
            Direction.Right,
            new GridPoint(6, 1),
            hungerTicksRemaining: 100,
            gluttonyTicksRemaining: 3,
            baitPosition: new GridPoint(2, 1),
            detachedObstacles: [new GridPoint(0, 0), new GridPoint(0, 1)],
            detachedObstacleTicksRemaining: 4);

        var restored = SnakeRun.RestoreCanonicalState(run.SerializeCanonicalState());
        Assert.Equal(run.ComputeStateHash(), restored.ComputeStateHash());
        Assert.Equal(run.GluttonyTicksRemaining, restored.GluttonyTicksRemaining);
        Assert.Equal(run.BaitPosition, restored.BaitPosition);
        Assert.Equal(run.DetachedObstacles, restored.DetachedObstacles);
        Assert.Equal(run.DetachedObstacleTicksRemaining, restored.DetachedObstacleTicksRemaining);
    }

    [Fact]
    public void Phase_overlap_with_detached_obstacle_does_not_false_win_on_eat()
    {
        var run = SnakeRun.CreateForTesting(
            new RunConfig(
                Width: 3,
                Height: 2,
                StarvationTicks: 100,
                PowerSpawnIntervalTicks: 0,
                PowerVisibleTicks: 4,
                SegmentDetachObstacleTicks: 8,
                EnableNearMiss: false,
                EnableComboExpiredEvent: false),
            [
                new GridPoint(0, 0),
                new GridPoint(1, 0),
                new GridPoint(2, 0),
                new GridPoint(2, 1),
            ],
            Direction.Left,
            new GridPoint(1, 1),
            hungerTicksRemaining: 100,
            phaseShiftTicksRemaining: 3,
            detachedObstacles: [new GridPoint(2, 1)],
            detachedObstacleTicksRemaining: 6);

        var result = run.Step();

        Assert.Equal(RunStatus.Running, run.Status);
        Assert.DoesNotContain(result.OrderedEvents, value => value.Kind == RunEventKind.Won);
        Assert.Equal(5, run.Body.Count);
        Assert.NotNull(run.Food);
        Assert.Equal(new GridPoint(0, 1), run.Food);
    }

    [Theory]
    [InlineData(9, 18)]
    [InlineData(10, 19)]
    [InlineData(11, 20)]
    [InlineData(40, 75)]
    public void Gluttony_preserves_the_exact_normal_eat_length_bonus_across_the_length_threshold(
        int preEatLength,
        int expectedScore)
    {
        var config = new RunConfig(
            Width: 64,
            Height: 33,
            StarvationTicks: 600,
            PowerSpawnIntervalTicks: 0,
            EnableNearMiss: false,
            EnableComboExpiredEvent: false);
        var body = Enumerable
            .Range(0, preEatLength)
            .Select(x => new GridPoint(x, 10))
            .ToArray();
        var food = new GridPoint(preEatLength, 10);

        var normal = SnakeRun.CreateForTesting(
            config,
            body,
            Direction.Right,
            food,
            hungerTicksRemaining: 595,
            ticksSinceLastFood: 5);
        var gluttony = SnakeRun.CreateForTesting(
            config,
            body,
            Direction.Right,
            food,
            hungerTicksRemaining: 595,
            ticksSinceLastFood: 5,
            gluttonyTicksRemaining: 50);

        normal.Step();
        gluttony.Step();

        Assert.Equal(expectedScore, normal.Score);
        Assert.Equal(expectedScore, gluttony.Score);
        Assert.Equal(preEatLength + 1, normal.Body.Count);
        Assert.Equal(preEatLength, gluttony.Body.Count);
    }

    [Fact]
    public void Magnet_pulls_food_across_horizontal_and_vertical_wrap_edges()
    {
        var config = new RunConfig(
            Width: 64,
            Height: 33,
            StarvationTicks: 600,
            PowerSpawnIntervalTicks: 0,
            EnableNearMiss: false,
            EnableComboExpiredEvent: false);

        // Horizontal wrap: head at (1, 20), food at (62, 20) -> wrapped distance 3.
        // ApplyMagnetPull runs before movement: step 1 pulls (62,20)->(63,20) while
        // head moves to (1,19); step 2 pulls (63,20)->(0,19) across the wrap edge.
        var horizontal = SnakeRun.CreateForTesting(
            config,
            [new GridPoint(1, 21), new GridPoint(1, 20)],
            Direction.Up,
            new GridPoint(62, 20),
            hungerTicksRemaining: 600,
            magnetTicksRemaining: 20);
        horizontal.Step();
        Assert.Equal(new GridPoint(63, 20), horizontal.Food);
        horizontal.Step();
        Assert.Equal(new GridPoint(0, 19), horizontal.Food);

        // Vertical wrap: head at (10, 1), food at (10, 31) -> wrapped distance 3.
        // Step 1 pulls (10,31)->(10,32) while head moves to (11,1);
        // step 2 pulls (10,32)->(11,0) across the wrap edge.
        var vertical = SnakeRun.CreateForTesting(
            config,
            [new GridPoint(9, 1), new GridPoint(10, 1)],
            Direction.Right,
            new GridPoint(10, 31),
            hungerTicksRemaining: 600,
            magnetTicksRemaining: 20);
        vertical.Step();
        Assert.Equal(new GridPoint(10, 32), vertical.Food);
        vertical.Step();
        Assert.Equal(new GridPoint(11, 0), vertical.Food);
    }

    [Fact]
    public void Bait_weights_cells_equally_across_wrapped_board_edges()
    {
        var config = new RunConfig(
            Width: 64,
            Height: 33,
            StarvationTicks: 600,
            PowerSpawnIntervalTicks: 0,
            EnableNearMiss: false,
            EnableComboExpiredEvent: false);

        var rightBand = 0;
        var wrappedLeftBand = 0;
        const int trials = 2_000;
        for (var trial = 0; trial < trials; trial++)
        {
            var run = SnakeRun.CreateForTesting(
                config,
                [new GridPoint(30, 16), new GridPoint(31, 16)],
                Direction.Right,
                new GridPoint(32, 16),
                hungerTicksRemaining: 600,
                randomState: 50_000UL + (ulong)trial,
                baitPosition: new GridPoint(0, 16));
            run.Step();
            var spawned = Assert.IsType<GridPoint>(run.Food);
            if (spawned.Y is >= 13 and <= 19)
            {
                if (spawned.X is >= 1 and <= 3)
                {
                    rightBand++;
                }
                else if (spawned.X is >= 61 and <= 63)
                {
                    wrappedLeftBand++;
                }
            }
        }

        Assert.InRange(rightBand, 200, 600);
        Assert.InRange(wrappedLeftBand, 200, 600);
    }
}
