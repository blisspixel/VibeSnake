using VibeSnake.Rules;

namespace VibeSnake.Rules.Tests;

/// <summary>
/// Metamorphic danger and near-miss characterization suite for issue #61.
/// Pins current vibesnake-core@5 body-proximity behavior honestly without
/// changing gameplay or scoring feel ahead of the V070-06 human playtest gate.
/// </summary>
public sealed class NearMissMetamorphicTests
{
    private const int SquareBoardSize = 21;

    public enum DihedralSymmetry : byte
    {
        Identity = 0,
        Rotate90 = 1,
        Rotate180 = 2,
        Rotate270 = 3,
        FlipHorizontal = 4,
        FlipVertical = 5,
        FlipMainDiagonal = 6,
        FlipAntiDiagonal = 7,
    }

    private sealed record InteriorRouteFixture(
        string Name,
        IReadOnlyList<GridPoint> InitialBody,
        Direction InitialDirection,
        GridPoint Food,
        IReadOnlyList<Direction> StepCommands);

    private sealed record StepObservation(
        int Tick,
        int Score,
        int SessionNearMisses,
        IReadOnlyList<(RunEventKind Kind, GridPoint? Position, int? Value)> OrderedEvents,
        NearMissEvent? DirectProximityEvent);

    private sealed record RouteTrace(
        int FinalScore,
        int FinalSessionNearMisses,
        int NearMissEventCount,
        IReadOnlyList<StepObservation> Steps);

    private static readonly InteriorRouteFixture[] SymmetryFixtures =
    [
        // 1. Genuinely constrained recoverable corridor: distant body wall above and below
        //    head path while keeping a clean escape corridor to the right.
        new(
            Name: "constrained-recoverable-corridor",
            InitialBody: BuildSingleEscapeLayout(closeDownEscape: true),
            InitialDirection: Direction.Right,
            Food: new GridPoint(2, 2),
            StepCommands:
            [
                Direction.Right,
                Direction.Right,
                Direction.Down,
                Direction.Left,
                Direction.Left,
                Direction.Left,
                Direction.Left,
            ]),

        // 2. Tight U-pocket: distant body frames the head on three sides during entry,
        //    then the snake exits back out cleanly without colliding.
        new(
            Name: "tight-u-pocket",
            InitialBody:
            [
                new GridPoint(7, 11),
                new GridPoint(8, 11),
                new GridPoint(9, 11),
                new GridPoint(10, 11),
                new GridPoint(11, 11),
                new GridPoint(12, 11),
                new GridPoint(12, 10),
                new GridPoint(12, 9),
                new GridPoint(12, 8),
                new GridPoint(11, 8),
                new GridPoint(10, 8),
                new GridPoint(9, 8),
                new GridPoint(8, 8),
                new GridPoint(7, 8),
                new GridPoint(7, 9),
                new GridPoint(8, 9),
                new GridPoint(9, 9),
            ],
            InitialDirection: Direction.Right,
            Food: new GridPoint(2, 2),
            StepCommands:
            [
                Direction.Right,
                Direction.Down,
                Direction.Left,
                Direction.Left,
                Direction.Left,
                Direction.Left,
            ]),

        // 3. Open-board 90-degree turn (length >= 8).
        new(
            Name: "open-board-90-degree-turn",
            InitialBody: BuildHorizontalBody(startX: 3, y: 10, length: 10),
            InitialDirection: Direction.Right,
            Food: new GridPoint(2, 2),
            StepCommands:
            [
                Direction.Down,
                Direction.Down,
                Direction.Down,
            ]),

        // 4. Open-board U-turn (length >= 8).
        new(
            Name: "open-board-u-turn",
            InitialBody: BuildHorizontalBody(startX: 3, y: 10, length: 10),
            InitialDirection: Direction.Right,
            Food: new GridPoint(2, 2),
            StepCommands:
            [
                Direction.Down,
                Direction.Left,
                Direction.Left,
                Direction.Left,
            ]),

        // 5. Open-board straight run (length >= 8).
        new(
            Name: "open-board-straight-run",
            InitialBody: BuildHorizontalBody(startX: 2, y: 10, length: 10),
            InitialDirection: Direction.Right,
            Food: new GridPoint(2, 2),
            StepCommands:
            [
                Direction.Right,
                Direction.Right,
                Direction.Right,
                Direction.Right,
                Direction.Right,
            ]),
    ];

    [Fact]
    public void Dihedral_D4_symmetries_preserve_near_miss_events_rewards_and_scores_across_all_interior_routes()
    {
        var allSymmetries = Enum.GetValues<DihedralSymmetry>();
        Assert.Equal(8, allSymmetries.Length);

        var config = CreateSquareInteriorConfig();

        foreach (var fixture in SymmetryFixtures)
        {
            var baseline = ExecuteRoute(fixture, config);
            Assert.All(
                baseline.Steps,
                step => Assert.All(
                    step.OrderedEvents,
                    detail =>
                    {
                        if (detail.Position is { } point)
                        {
                            Assert.InRange(point.X, 1, SquareBoardSize - 2);
                            Assert.InRange(point.Y, 1, SquareBoardSize - 2);
                        }
                    }));

            foreach (var symmetry in allSymmetries)
            {
                var transformedFixture = TransformFixture(fixture, symmetry, SquareBoardSize);
                var observed = ExecuteRoute(transformedFixture, config);

                Assert.Equal(baseline.FinalScore, observed.FinalScore);
                Assert.Equal(baseline.FinalSessionNearMisses, observed.FinalSessionNearMisses);
                Assert.Equal(baseline.NearMissEventCount, observed.NearMissEventCount);
                Assert.Equal(baseline.Steps.Count, observed.Steps.Count);

                for (var stepIndex = 0; stepIndex < baseline.Steps.Count; stepIndex++)
                {
                    var expectedStep = baseline.Steps[stepIndex];
                    var actualStep = observed.Steps[stepIndex];

                    Assert.Equal(expectedStep.Tick, actualStep.Tick);
                    Assert.Equal(expectedStep.Score, actualStep.Score);
                    Assert.Equal(expectedStep.SessionNearMisses, actualStep.SessionNearMisses);

                    Assert.Equal(expectedStep.OrderedEvents.Count, actualStep.OrderedEvents.Count);
                    for (var eventIndex = 0; eventIndex < expectedStep.OrderedEvents.Count; eventIndex++)
                    {
                        var expectedEvent = expectedStep.OrderedEvents[eventIndex];
                        var actualEvent = actualStep.OrderedEvents[eventIndex];
                        Assert.Equal(expectedEvent.Kind, actualEvent.Kind);
                        Assert.Equal(expectedEvent.Value, actualEvent.Value);
                        Assert.Equal(
                            expectedEvent.Position is { } point
                                ? TransformPoint(point, symmetry, SquareBoardSize)
                                : (GridPoint?)null,
                            actualEvent.Position);
                    }

                    Assert.Equal(
                        expectedStep.DirectProximityEvent is not null,
                        actualStep.DirectProximityEvent is not null);
                    if (expectedStep.DirectProximityEvent is { } expectedNearMiss
                        && actualStep.DirectProximityEvent is { } actualNearMiss)
                    {
                        Assert.Equal(expectedNearMiss.Kind, actualNearMiss.Kind);
                        Assert.Equal(expectedNearMiss.IsWarning, actualNearMiss.IsWarning);
                        Assert.Equal(expectedNearMiss.ScoreBonus, actualNearMiss.ScoreBonus);
                        Assert.Equal(expectedNearMiss.Message, actualNearMiss.Message);
                        Assert.Equal(
                            expectedNearMiss.Position is { } pos
                                ? TransformPoint(pos, symmetry, SquareBoardSize)
                                : (GridPoint?)null,
                            actualNearMiss.Position);
                    }
                }
            }
        }
    }

    [Fact]
    public void Interior_translations_on_standard_vibe_board_preserve_near_miss_events_rewards_and_scores()
    {
        var config = new RunConfig(
            Width: 64,
            Height: 33,
            StarvationTicks: 600,
            PowerSpawnIntervalTicks: 0,
            EnableNearMiss: true);
        (int Dx, int Dy)[] offsets =
        [
            (0, 0),
            (5, 3),
            (19, 7),
            (37, 11),
            (42, 12),
        ];

        foreach (var fixture in SymmetryFixtures)
        {
            var baseline = ExecuteRoute(fixture, config);
            foreach (var (dx, dy) in offsets)
            {
                var translated = TranslateFixture(fixture, dx, dy);
                var observed = ExecuteRoute(translated, config);

                Assert.Equal(baseline.FinalScore, observed.FinalScore);
                Assert.Equal(baseline.FinalSessionNearMisses, observed.FinalSessionNearMisses);
                Assert.Equal(baseline.NearMissEventCount, observed.NearMissEventCount);
                Assert.Equal(baseline.Steps.Count, observed.Steps.Count);

                for (var stepIndex = 0; stepIndex < baseline.Steps.Count; stepIndex++)
                {
                    var expectedStep = baseline.Steps[stepIndex];
                    var actualStep = observed.Steps[stepIndex];
                    Assert.Equal(expectedStep.Score, actualStep.Score);
                    Assert.Equal(expectedStep.SessionNearMisses, actualStep.SessionNearMisses);
                    Assert.Equal(expectedStep.OrderedEvents.Count, actualStep.OrderedEvents.Count);
                    for (var eventIndex = 0; eventIndex < expectedStep.OrderedEvents.Count; eventIndex++)
                    {
                        var expectedEvent = expectedStep.OrderedEvents[eventIndex];
                        var actualEvent = actualStep.OrderedEvents[eventIndex];
                        Assert.Equal(expectedEvent.Kind, actualEvent.Kind);
                        Assert.Equal(expectedEvent.Value, actualEvent.Value);
                        Assert.Equal(
                            expectedEvent.Position is { } point
                                ? new GridPoint(point.X + dx, point.Y + dy)
                                : (GridPoint?)null,
                            actualEvent.Position);
                    }
                }
            }
        }
    }

    [Fact]
    public void Single_escape_cell_perturbation_deterministically_preserves_and_escalates_danger_while_staying_recoverable()
    {
        var config = CreateSquareInteriorConfig();

        // Part A: 2 legal future escapes -> 1 legal future escape by moving exactly one body cell
        // from (9, 12) to (10, 11) under identical config, seed, length, head, and neck.
        var twoEscapesBody = BuildSingleEscapeLayout(closeDownEscape: false);
        var oneEscapeBody = BuildSingleEscapeLayout(closeDownEscape: true);
        AssertSingleCellDifference(twoEscapesBody, oneEscapeBody, new GridPoint(9, 12), new GridPoint(10, 11));

        var twoEscapesRun = CreateRun(config, twoEscapesBody, Direction.Right, new GridPoint(2, 2));
        var oneEscapeRun = CreateRun(config, oneEscapeBody, Direction.Right, new GridPoint(2, 2));

        var twoEscapesStep = twoEscapesRun.Step();
        var oneEscapeStep = oneEscapeRun.Step();

        Assert.Equal(new GridPoint(10, 10), twoEscapesRun.Head);
        Assert.Equal(new GridPoint(10, 10), oneEscapeRun.Head);
        Assert.Equal(2, CountLegalNonCollidingEscapes(twoEscapesRun));
        Assert.Equal(1, CountLegalNonCollidingEscapes(oneEscapeRun));
        Assert.Equal(4, CountEightNeighbors(twoEscapesRun));
        Assert.Equal(5, CountEightNeighbors(oneEscapeRun));

        var twoEscapesDetail = Assert.Single(twoEscapesStep.OrderedEvents, e => e.Kind == RunEventKind.NearMiss);
        var oneEscapeDetail = Assert.Single(oneEscapeStep.OrderedEvents, e => e.Kind == RunEventKind.NearMiss);
        Assert.Equal(2, twoEscapesDetail.Value);
        Assert.Equal(2, oneEscapeDetail.Value);
        Assert.True(oneEscapeDetail.Value >= twoEscapesDetail.Value);
        Assert.Equal(1, twoEscapesRun.SessionNearMisses);
        Assert.Equal(1, oneEscapeRun.SessionNearMisses);

        // Verify both states recover cleanly along the surviving escape route.
        Direction[] recoveryRoute =
        [
            Direction.Right,
            Direction.Down,
            Direction.Left,
            Direction.Left,
            Direction.Left,
            Direction.Left,
            Direction.Left,
            Direction.Left,
            Direction.Left,
            Direction.Left,
        ];
        foreach (var direction in recoveryRoute)
        {
            twoEscapesRun.QueueDirection(direction);
            oneEscapeRun.QueueDirection(direction);
            Assert.Equal(RunStatus.Running, twoEscapesRun.Step().Status);
            Assert.Equal(RunStatus.Running, oneEscapeRun.Step().Status);
        }

        // Part B: Single-cell perturbation escalates tier from DangerWarning (0) -> CLOSE CALL! (+1)
        // when closing the Down escape from 3 escapes down to 2 escapes.
        var warningBody = BuildEscalationLayout(includeDiagonalNorthEast: false, closeDownEscape: false);
        var closeCallBody = BuildEscalationLayout(includeDiagonalNorthEast: false, closeDownEscape: true);
        AssertSingleCellDifference(warningBody, closeCallBody, new GridPoint(9, 12), new GridPoint(10, 11));

        var warningRun = CreateRun(config, warningBody, Direction.Right, new GridPoint(2, 2));
        var closeCallRun = CreateRun(config, closeCallBody, Direction.Right, new GridPoint(2, 2));
        var warningStep = warningRun.Step();
        var closeCallStep = closeCallRun.Step();

        Assert.Equal(3, CountLegalNonCollidingEscapes(warningRun));
        Assert.Equal(2, CountLegalNonCollidingEscapes(closeCallRun));
        Assert.Equal(2, CountEightNeighbors(warningRun));
        Assert.Equal(3, CountEightNeighbors(closeCallRun));

        var warningDetail = Assert.Single(warningStep.OrderedEvents, e => e.Kind == RunEventKind.NearMiss);
        var closeCallDetail = Assert.Single(closeCallStep.OrderedEvents, e => e.Kind == RunEventKind.NearMiss);
        Assert.Equal(0, warningDetail.Value);
        Assert.Equal(1, closeCallDetail.Value);
        Assert.Equal(0, warningRun.SessionNearMisses);
        Assert.Equal(1, closeCallRun.SessionNearMisses);

        // Part C: Single-cell perturbation escalates tier from CLOSE CALL! (+1) -> THREADING THE NEEDLE! (+2).
        var threeNeighborBody = BuildEscalationLayout(includeDiagonalNorthEast: true, closeDownEscape: false);
        var fourNeighborBody = BuildEscalationLayout(includeDiagonalNorthEast: true, closeDownEscape: true);
        AssertSingleCellDifference(threeNeighborBody, fourNeighborBody, new GridPoint(9, 12), new GridPoint(10, 11));

        var threeNeighborRun = CreateRun(config, threeNeighborBody, Direction.Right, new GridPoint(2, 2));
        var fourNeighborRun = CreateRun(config, fourNeighborBody, Direction.Right, new GridPoint(2, 2));
        var threeNeighborStep = threeNeighborRun.Step();
        var fourNeighborStep = fourNeighborRun.Step();

        Assert.Equal(3, CountEightNeighbors(threeNeighborRun));
        Assert.Equal(4, CountEightNeighbors(fourNeighborRun));
        Assert.Equal(1, Assert.Single(threeNeighborStep.OrderedEvents, e => e.Kind == RunEventKind.NearMiss).Value);
        Assert.Equal(2, Assert.Single(fourNeighborStep.OrderedEvents, e => e.Kind == RunEventKind.NearMiss).Value);
    }

    [Fact]
    public void Three_way_comparison_baseline_pins_vibesnake_core_5_behavior_without_changing_feel()
    {
        var config = new RunConfig(
            Width: 64,
            Height: 33,
            StarvationTicks: 600,
            PowerSpawnIntervalTicks: 0,
            EnableNearMiss: true);

        // (a) Genuinely constrained recoverable danger: distant body frames head, legal escape survives.
        var constrainedRun = CreateRun(
            config,
            BuildSingleEscapeLayout(closeDownEscape: true),
            Direction.Right,
            new GridPoint(2, 2));
        var constrainedStep = constrainedRun.Step();
        var constrainedDetector = new NearMissDetector();
        var constrainedProximity = constrainedDetector.CheckBodyProximity(
            constrainedRun.Head,
            constrainedRun.Body.ToHashSet(),
            constrainedRun.Body.Count);
        Assert.NotNull(constrainedProximity);
        Assert.Equal(NearMissKind.BodyProximity, constrainedProximity.Value.Kind);
        Assert.False(constrainedProximity.Value.IsWarning);
        Assert.Equal(2, constrainedProximity.Value.ScoreBonus);
        Assert.Equal("THREADING THE NEEDLE!", constrainedProximity.Value.Message);
        Assert.Equal(2, constrainedRun.Score);
        Assert.Equal(1, constrainedRun.SessionNearMisses);
        Assert.Contains(constrainedStep.OrderedEvents, e => e.Kind == RunEventKind.NearMiss && e.Value == 2);
        Assert.Equal(1, CountLegalNonCollidingEscapes(constrainedRun));
        Assert.Equal(RunStatus.Running, constrainedRun.Step().Status);

        // (b1) Open-board 90-degree turn next to neck -> DangerWarning (0 bonus, 0 SessionNearMisses).
        var turnRun = CreateRun(
            config,
            BuildHorizontalBody(startX: 10, y: 10, length: 10),
            Direction.Right,
            new GridPoint(55, 25));
        turnRun.QueueDirection(Direction.Down);
        var turnStep = turnRun.Step();
        var turnProximity = new NearMissDetector().CheckBodyProximity(
            turnRun.Head,
            turnRun.Body.ToHashSet(),
            turnRun.Body.Count);
        Assert.NotNull(turnProximity);
        Assert.Equal(NearMissKind.DangerWarning, turnProximity.Value.Kind);
        Assert.True(turnProximity.Value.IsWarning);
        Assert.Equal(0, turnProximity.Value.ScoreBonus);
        Assert.Equal(0, turnRun.Score);
        Assert.Equal(0, turnRun.SessionNearMisses);
        Assert.Equal(0, Assert.Single(turnStep.OrderedEvents, e => e.Kind == RunEventKind.NearMiss).Value);

        // (b2) Open-board U-turn next to neck -> current @5 awards THREADING THE NEEDLE! (+2).
        var uTurnRun = CreateRun(
            config,
            BuildHorizontalBody(startX: 10, y: 10, length: 10),
            Direction.Right,
            new GridPoint(55, 25));
        uTurnRun.QueueDirection(Direction.Down);
        var uTurnFirst = uTurnRun.Step();
        Assert.Equal(0, Assert.Single(uTurnFirst.OrderedEvents, e => e.Kind == RunEventKind.NearMiss).Value);
        uTurnRun.QueueDirection(Direction.Left);
        var uTurnSecond = uTurnRun.Step();
        var uTurnProximity = new NearMissDetector().CheckBodyProximity(
            uTurnRun.Head,
            uTurnRun.Body.ToHashSet(),
            uTurnRun.Body.Count);
        Assert.NotNull(uTurnProximity);
        Assert.Equal(NearMissKind.BodyProximity, uTurnProximity.Value.Kind);
        Assert.False(uTurnProximity.Value.IsWarning);
        Assert.Equal(2, uTurnProximity.Value.ScoreBonus);
        Assert.Equal("THREADING THE NEEDLE!", uTurnProximity.Value.Message);
        Assert.Equal(2, uTurnRun.Score);
        Assert.Equal(1, uTurnRun.SessionNearMisses);
        Assert.Equal(2, Assert.Single(uTurnSecond.OrderedEvents, e => e.Kind == RunEventKind.NearMiss).Value);

        // (b3) 20-step open-board staircase -> 20 zero-bonus DangerWarning events, 0 score, 0 SessionNearMisses.
        var staircaseRun = CreateRun(
            config,
            BuildHorizontalBody(startX: 4, y: 4, length: 10),
            Direction.Right,
            new GridPoint(58, 28));
        var staircaseWarnings = 0;
        for (var step = 0; step < 20; step++)
        {
            staircaseRun.QueueDirection(step % 2 == 0 ? Direction.Down : Direction.Right);
            var stepResult = staircaseRun.Step();
            Assert.Equal(RunStatus.Running, stepResult.Status);
            var nearMissDetail = Assert.Single(stepResult.OrderedEvents, e => e.Kind == RunEventKind.NearMiss);
            Assert.Equal(0, nearMissDetail.Value);
            staircaseWarnings++;
        }

        Assert.Equal(20, staircaseWarnings);
        Assert.Equal(0, staircaseRun.Score);
        Assert.Equal(0, staircaseRun.SessionNearMisses);

        // (c) Open-board straight negative: only neck adjacent -> 0 events, 0 score, 0 SessionNearMisses.
        var straightRun = CreateRun(
            config,
            BuildHorizontalBody(startX: 4, y: 15, length: 10),
            Direction.Right,
            new GridPoint(58, 28));
        for (var step = 0; step < 20; step++)
        {
            var stepResult = straightRun.Step();
            Assert.Equal(RunStatus.Running, stepResult.Status);
            Assert.DoesNotContain(stepResult.OrderedEvents, e => e.Kind == RunEventKind.NearMiss);
        }

        Assert.Equal(0, straightRun.Score);
        Assert.Equal(0, straightRun.SessionNearMisses);
    }

    [Fact]
    public void Identical_canonical_states_and_replays_preserve_hashes_while_classic_and_disabled_near_miss_stay_isolated()
    {
        var enabledConfig = CreateSquareInteriorConfig(enableNearMiss: true);
        var disabledConfig = CreateSquareInteriorConfig(enableNearMiss: false);
        var classicConfig = RunModeCatalog.CreateConfig(RunModeCatalog.Classic);

        foreach (var fixture in SymmetryFixtures)
        {
            var first = CreateRun(enabledConfig, fixture.InitialBody, fixture.InitialDirection, fixture.Food);
            var canonicalInitial = first.SerializeCanonicalState();
            var restored = SnakeRun.RestoreCanonicalState(canonicalInitial);

            // Capture and verify replay through full serialization round-trip.
            var commandBatches = fixture.StepCommands
                .Select(direction => (IReadOnlyList<Direction>)[direction])
                .ToArray();
            var replay = RunReplay.Capture(first, commandBatches, checkpointInterval: 1);
            Assert.True(replay.Verify().IsValid);
            var roundTrip = RunReplay.Read(replay.Serialize());
            Assert.True(roundTrip.Compatibility.IsCompatible);
            Assert.True(roundTrip.Replay!.Verify().IsValid);

            // Step both first and restored runs and assert identical scores, events, and hashes.
            foreach (var direction in fixture.StepCommands)
            {
                first.QueueDirection(direction);
                restored.QueueDirection(direction);
                var firstResult = first.Step();
                var restoredResult = restored.Step();

                Assert.Equal(firstResult.StateHash, restoredResult.StateHash);
                Assert.Equal(firstResult.Events, restoredResult.Events);
                Assert.Equal(firstResult.OrderedEvents, restoredResult.OrderedEvents);
                Assert.Equal(first.Score, restored.Score);
                Assert.Equal(first.SessionNearMisses, restored.SessionNearMisses);
            }

            Assert.Equal(first.ComputeStateHash(), replay.Outcome.StateHash);
            Assert.Equal(first.Score, replay.Outcome.Score);

            // EnableNearMiss: false isolation produces zero near-miss events and zero score delta.
            var disabledRun = CreateRun(disabledConfig, fixture.InitialBody, fixture.InitialDirection, fixture.Food);
            foreach (var direction in fixture.StepCommands)
            {
                disabledRun.QueueDirection(direction);
                var result = disabledRun.Step();
                Assert.DoesNotContain(result.OrderedEvents, e => e.Kind == RunEventKind.NearMiss);
            }

            Assert.Equal(0, disabledRun.Score);
            Assert.Equal(0, disabledRun.SessionNearMisses);

            // Classic mode isolation on the full 64x33 board produces zero near-miss events and zero score delta.
            var classicRun = CreateRun(classicConfig, fixture.InitialBody, fixture.InitialDirection, fixture.Food);
            foreach (var direction in fixture.StepCommands)
            {
                classicRun.QueueDirection(direction);
                var result = classicRun.Step();
                Assert.DoesNotContain(result.OrderedEvents, e => e.Kind == RunEventKind.NearMiss);
            }

            Assert.Equal(0, classicRun.Score);
            Assert.Equal(0, classicRun.SessionNearMisses);
        }
    }

    private static RunConfig CreateSquareInteriorConfig(bool enableNearMiss = true) =>
        new(
            Width: SquareBoardSize,
            Height: SquareBoardSize,
            StarvationTicks: 600,
            PowerSpawnIntervalTicks: 0,
            EnableNearMiss: enableNearMiss);

    private static SnakeRun CreateRun(
        RunConfig config,
        IReadOnlyList<GridPoint> body,
        Direction direction,
        GridPoint food) =>
        SnakeRun.CreateForTesting(
            config,
            body,
            direction,
            food,
            hungerTicksRemaining: config.StarvationTicks,
            randomState: 12345UL,
            randomIncrement: 109UL);

    private static GridPoint[] BuildHorizontalBody(int startX, int y, int length)
    {
        var points = new GridPoint[length];
        for (var i = 0; i < length; i++)
        {
            points[i] = new GridPoint(startX + i, y);
        }

        return points;
    }

    /// <summary>
    /// Builds a 19-segment snake whose head is at (9, 10) facing Right. After one Right step
    /// onto (10, 10), Up (10, 9) is blocked by a distant body segment, Right (11, 10) is an open
    /// recoverable escape, and index 2 toggles Down (10, 11) between open and blocked by moving
    /// exactly one cell: (9, 12) versus (10, 11).
    /// </summary>
    private static GridPoint[] BuildSingleEscapeLayout(bool closeDownEscape) =>
    [
        new(8, 11),
        new(9, 11),
        closeDownEscape ? new(10, 11) : new(9, 12),
        new(10, 12),
        new(11, 12),
        new(12, 12),
        new(13, 12),
        new(13, 11),
        new(13, 10),
        new(13, 9),
        new(12, 9),
        new(11, 9),
        new(10, 9),
        new(10, 8),
        new(9, 8),
        new(8, 8),
        new(8, 9),
        new(8, 10),
        new(9, 10),
    ];

    /// <summary>
    /// Builds a snake ending at (9, 10) facing Right whose top rail stays clear of (10, 9),
    /// allowing exact single-cell escalation from 2 -> 3 neighbors (warning to CLOSE CALL!)
    /// or 3 -> 4 neighbors (CLOSE CALL! to THREADING THE NEEDLE!) when index 2 moves from
    /// (9, 12) to (10, 11).
    /// </summary>
    private static GridPoint[] BuildEscalationLayout(bool includeDiagonalNorthEast, bool closeDownEscape) =>
        includeDiagonalNorthEast
            ?
            [
                new(8, 11),
                new(9, 11),
                closeDownEscape ? new(10, 11) : new(9, 12),
                new(10, 12),
                new(11, 12),
                new(12, 12),
                new(13, 12),
                new(13, 11),
                new(13, 10),
                new(13, 9),
                new(12, 9),
                new(11, 9),
                new(11, 8),
                new(10, 8),
                new(9, 8),
                new(8, 8),
                new(8, 9),
                new(8, 10),
                new(9, 10),
            ]
            :
            [
                new(8, 11),
                new(9, 11),
                closeDownEscape ? new(10, 11) : new(9, 12),
                new(10, 12),
                new(11, 12),
                new(12, 12),
                new(13, 12),
                new(13, 11),
                new(13, 10),
                new(13, 9),
                new(13, 8),
                new(12, 8),
                new(11, 8),
                new(10, 8),
                new(9, 8),
                new(8, 8),
                new(8, 9),
                new(8, 10),
                new(9, 10),
            ];

    private static void AssertSingleCellDifference(
        GridPoint[] baseline,
        GridPoint[] perturbed,
        GridPoint expectedBaselineCell,
        GridPoint expectedPerturbedCell)
    {
        Assert.Equal(baseline.Length, perturbed.Length);
        var differences = 0;
        for (var i = 0; i < baseline.Length; i++)
        {
            if (baseline[i] != perturbed[i])
            {
                differences++;
                Assert.Equal(expectedBaselineCell, baseline[i]);
                Assert.Equal(expectedPerturbedCell, perturbed[i]);
            }
        }

        Assert.Equal(1, differences);
    }

    private static RouteTrace ExecuteRoute(InteriorRouteFixture fixture, RunConfig config)
    {
        var run = CreateRun(config, fixture.InitialBody, fixture.InitialDirection, fixture.Food);
        var detectorMirror = new NearMissDetector();
        var observations = new List<StepObservation>(fixture.StepCommands.Count);
        var nearMissCount = 0;

        foreach (var command in fixture.StepCommands)
        {
            run.QueueDirection(command);
            var result = run.Step();
            Assert.Equal(RunStatus.Running, result.Status);

            detectorMirror.AdvanceTicks(1);
            var direct = detectorMirror.CheckBodyProximity(
                run.Head,
                run.Body.ToHashSet(),
                run.Body.Count);
            if (direct is { IsWarning: false })
            {
                detectorMirror.TrackEvent(direct.Value);
            }

            nearMissCount += result.OrderedEvents.Count(e => e.Kind == RunEventKind.NearMiss);
            observations.Add(new StepObservation(
                result.Tick,
                run.Score,
                run.SessionNearMisses,
                result.OrderedEvents.Select(e => (e.Kind, e.Position, e.Value)).ToArray(),
                direct));
        }

        return new RouteTrace(run.Score, run.SessionNearMisses, nearMissCount, observations);
    }

    private static InteriorRouteFixture TransformFixture(
        InteriorRouteFixture fixture,
        DihedralSymmetry symmetry,
        int boardSize) =>
        new(
            fixture.Name,
            fixture.InitialBody.Select(point => TransformPoint(point, symmetry, boardSize)).ToArray(),
            TransformDirection(fixture.InitialDirection, symmetry, boardSize),
            TransformPoint(fixture.Food, symmetry, boardSize),
            fixture.StepCommands.Select(direction => TransformDirection(direction, symmetry, boardSize)).ToArray());

    private static InteriorRouteFixture TranslateFixture(
        InteriorRouteFixture fixture,
        int dx,
        int dy) =>
        new(
            fixture.Name,
            fixture.InitialBody.Select(point => new GridPoint(point.X + dx, point.Y + dy)).ToArray(),
            fixture.InitialDirection,
            new GridPoint(fixture.Food.X + dx, fixture.Food.Y + dy),
            fixture.StepCommands);

    private static GridPoint TransformPoint(GridPoint point, DihedralSymmetry symmetry, int boardSize)
    {
        var max = boardSize - 1;
        return symmetry switch
        {
            DihedralSymmetry.Identity => point,
            DihedralSymmetry.Rotate90 => new GridPoint(max - point.Y, point.X),
            DihedralSymmetry.Rotate180 => new GridPoint(max - point.X, max - point.Y),
            DihedralSymmetry.Rotate270 => new GridPoint(point.Y, max - point.X),
            DihedralSymmetry.FlipHorizontal => new GridPoint(max - point.X, point.Y),
            DihedralSymmetry.FlipVertical => new GridPoint(point.X, max - point.Y),
            DihedralSymmetry.FlipMainDiagonal => new GridPoint(point.Y, point.X),
            DihedralSymmetry.FlipAntiDiagonal => new GridPoint(max - point.Y, max - point.X),
            _ => throw new ArgumentOutOfRangeException(nameof(symmetry)),
        };
    }

    private static Direction TransformDirection(Direction direction, DihedralSymmetry symmetry, int boardSize)
    {
        var origin = new GridPoint(1, 1);
        var offset = direction.Offset();
        var transformedOrigin = TransformPoint(origin, symmetry, boardSize);
        var transformedTarget = TransformPoint(
            new GridPoint(origin.X + offset.X, origin.Y + offset.Y),
            symmetry,
            boardSize);
        var dx = transformedTarget.X - transformedOrigin.X;
        var dy = transformedTarget.Y - transformedOrigin.Y;
        return (dx, dy) switch
        {
            (0, -1) => Direction.Up,
            (1, 0) => Direction.Right,
            (0, 1) => Direction.Down,
            (-1, 0) => Direction.Left,
            _ => throw new InvalidOperationException("Symmetry transform did not preserve cardinal direction."),
        };
    }

    private static int CountLegalNonCollidingEscapes(SnakeRun run)
    {
        var nonTailOccupied = run.Body.Skip(1).ToHashSet();
        var count = 0;
        foreach (var direction in Enum.GetValues<Direction>())
        {
            if (direction == run.Direction.Opposite())
            {
                continue;
            }

            var next = run.Head
                .Add(direction.Offset())
                .Wrap(run.Configuration.Width, run.Configuration.Height);
            if (!nonTailOccupied.Contains(next))
            {
                count++;
            }
        }

        return count;
    }

    private static int CountEightNeighbors(SnakeRun run)
    {
        var occupied = run.Body.ToHashSet();
        var count = 0;
        for (var dx = -1; dx <= 1; dx++)
        {
            for (var dy = -1; dy <= 1; dy++)
            {
                if (dx == 0 && dy == 0)
                {
                    continue;
                }

                if (occupied.Contains(new GridPoint(run.Head.X + dx, run.Head.Y + dy)))
                {
                    count++;
                }
            }
        }

        return count;
    }
}
