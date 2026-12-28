using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VibeSnake.AgentPlay;
using VibeSnake.Rules;

namespace RepositoryChecks;

public sealed record RulesStepCostEnvironmentV1(
    string OperatingSystem,
    string OsArchitecture,
    string ProcessArchitecture,
    string RuntimeIdentifier,
    string FrameworkDescription,
    int ProcessorCount,
    string BuildConfiguration,
    bool RulesAssemblyJitOptimized,
    bool CoverageInstrumentationDetected,
    bool UninstrumentedReleaseVerified);

public sealed record RulesStepCostTimingV1(
    int SamplesPerRound,
    int Rounds,
    double MedianNanosecondsPerCall,
    double MinNanosecondsPerCall,
    double MaxNanosecondsPerCall,
    double MedianAllocatedBytesPerCall);

public sealed record RulesStepCostVerifyTimingV1(
    int StepsPerRound,
    int CheckpointInterval,
    int CheckpointsVerified,
    int Rounds,
    double MedianNanosecondsPerStep,
    double MinNanosecondsPerStep,
    double MaxNanosecondsPerStep,
    double MedianAllocatedBytesPerStep,
    string VerificationCode);

public sealed record RulesStepCostDerivedMetricsV1(
    double HashShareOfStep,
    double HashShareOfVerifyStep,
    double SerializationToRemainderRatio,
    double ModeledVerifySpeedupAtCheckpoint200);

public sealed record RulesStepCostLengthRowV1(
    int BodyLength,
    int CanonicalStateBytes,
    RulesStepCostTimingV1 Step,
    RulesStepCostTimingV1 ComputeStateHash,
    RulesStepCostVerifyTimingV1 ReplayVerify,
    RulesStepCostDerivedMetricsV1 Derived);

public sealed record RulesStepCostAgentStepRowV1(
    string LaneProfile,
    string? RivalPersonalityId,
    int StartBodyLength,
    int EndBodyLength,
    int CanonicalStateBytesAtEnd,
    RulesStepCostTimingV1 AgentStep);

public sealed record RulesStepCostGoNoGoV1(
    int ReferenceBodyLength,
    double? ReferenceVerifyHashShare,
    double GoThreshold,
    double StopThreshold,
    string Recommendation,
    bool HostDependentDiagnosticOnly);

public sealed record RulesStepCostReportV1(
    int SchemaVersion,
    string Kind,
    string RulesetId,
    int RulesVersion,
    string StateHashAlgorithm,
    string ConfigHash,
    string ConfigHashAlgorithm,
    string ModeId,
    RulesStepCostEnvironmentV1 Environment,
    IReadOnlyList<RulesStepCostLengthRowV1> BodyLengths,
    IReadOnlyList<RulesStepCostAgentStepRowV1> AgentSteps,
    RulesStepCostGoNoGoV1 GoNoGo,
    IReadOnlyList<string> Notes);

public static class RulesStepCostCheck
{
    public const int SchemaVersion = 1;
    public const string Kind = "rules-step-cost-v1";
    public const int DefaultStepsPerLength = 400;
    public const int DefaultRounds = 5;
    public const int DefaultAgentSteps = 200;
    public const int MaximumStepsPerLength = 500;
    public const int MaximumRounds = 25;
    public const int MaximumAgentSteps = 500;
    public const double GoThreshold = 0.50;
    public const double StopThreshold = 1.0 / 3.0;

    public static readonly IReadOnlyList<int> DefaultBodyLengths = [1, 50, 150, 300, 600];

    private const ulong BenchmarkSeed = 42UL;

    private static readonly JsonSerializerOptions IndentedJson = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private static readonly JsonSerializerOptions CompactJson = new()
    {
        WriteIndented = false,
    };

    public static RulesStepCostReportV1 Measure(
        IReadOnlyList<int>? bodyLengths = null,
        int stepsPerLength = DefaultStepsPerLength,
        int rounds = DefaultRounds,
        int agentSteps = DefaultAgentSteps)
    {
        var lengths = bodyLengths ?? DefaultBodyLengths;
        if (lengths.Count == 0)
        {
            throw new ArgumentException("At least one body length is required.", nameof(bodyLengths));
        }

        if (stepsPerLength is < 1 or > MaximumStepsPerLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(stepsPerLength),
                $"Steps per length must be between 1 and {MaximumStepsPerLength}.");
        }

        if (rounds is < 1 or > MaximumRounds)
        {
            throw new ArgumentOutOfRangeException(
                nameof(rounds),
                $"Rounds must be between 1 and {MaximumRounds}.");
        }

        if (agentSteps is < 1 or > MaximumAgentSteps)
        {
            throw new ArgumentOutOfRangeException(
                nameof(agentSteps),
                $"Agent steps must be between 1 and {MaximumAgentSteps}.");
        }

        var config = RunModeCatalog.CreateConfig(RunModeCatalog.Vibe);
        var cycle = BuildSafeCycle(config.Width, config.Height);
        var baselineState = SnakeRun.Create(BenchmarkSeed, config).SerializeCanonicalState();

        // Warm up JIT across core rules, replay verification, and agent session paths.
        _ = MeasureLength(baselineState, cycle, bodyLength: 150, steps: Math.Min(stepsPerLength, 120), rounds: 2);
        _ = MeasureAgentLane("single-lane", rivalPersonalityId: null, steps: Math.Min(agentSteps, 40), rounds: 2);
        _ = MeasureAgentLane("rival-lane", rivalPersonalityId: "optimal", steps: Math.Min(agentSteps, 40), rounds: 2);

        var rows = new List<RulesStepCostLengthRowV1>(lengths.Count);
        foreach (var bodyLength in lengths)
        {
            if (bodyLength is < 1 or > 1_000)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(bodyLengths),
                    $"Body length {bodyLength} must be between 1 and 1000.");
            }

            rows.Add(MeasureLength(baselineState, cycle, bodyLength, stepsPerLength, rounds));
        }

        var agentRows = new[]
        {
            MeasureAgentLane("single-lane", rivalPersonalityId: null, agentSteps, rounds),
            MeasureAgentLane("rival-lane", rivalPersonalityId: "optimal", agentSteps, rounds),
        };

        var environment = CaptureEnvironment();
        var goNoGo = EvaluateGoNoGo(rows);
        return new RulesStepCostReportV1(
            SchemaVersion,
            Kind,
            SnakeRun.RulesetId,
            SnakeRun.RulesVersion,
            SnakeRun.StateHashAlgorithmId,
            config.ComputeConfigHash(),
            RunConfig.ConfigHashAlgorithmId,
            RunModeCatalog.VibeId,
            environment,
            rows,
            agentRows,
            goNoGo,
            [
                "Pure public-API measurement using Stopwatch and GC.GetAllocatedBytesForCurrentThread().",
                "Long bodies are restored via SnakeRun.RestoreCanonicalState along a collision-free cycle.",
                "Host-dependent measurement; treat as V030-07 evidence only when run on declared hardware with coverage off.",
            ]);
    }

    public static string Serialize(RulesStepCostReportV1 report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return JsonSerializer.Serialize(report, IndentedJson) + "\n";
    }

    public static RulesStepCostReportV1 Write(
        string outputPath,
        int stepsPerLength = DefaultStepsPerLength,
        int rounds = DefaultRounds,
        int agentSteps = DefaultAgentSteps)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        var fullOutputPath = Path.GetFullPath(outputPath);
        var parent = Path.GetDirectoryName(fullOutputPath);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        var report = Measure(DefaultBodyLengths, stepsPerLength, rounds, agentSteps);
        File.WriteAllText(
            fullOutputPath,
            Serialize(report),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return report;
    }

    public static IReadOnlyList<string> ValidateReportJson(string json)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(json))
        {
            errors.Add("report JSON is empty");
            return errors;
        }

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            errors.Add("report root must be an object");
            return errors;
        }

        if (!root.TryGetProperty("schemaVersion", out var schemaVersion)
            || schemaVersion.ValueKind != JsonValueKind.Number
            || schemaVersion.GetInt32() != SchemaVersion)
        {
            errors.Add("schemaVersion must equal 1");
        }

        if (!root.TryGetProperty("kind", out var kind)
            || !string.Equals(kind.GetString(), Kind, StringComparison.Ordinal))
        {
            errors.Add($"kind must equal {Kind}");
        }

        if (!root.TryGetProperty("environment", out var env) || env.ValueKind != JsonValueKind.Object)
        {
            errors.Add("environment object is required");
        }
        else
        {
            foreach (var required in new[]
            {
                "operatingSystem",
                "osArchitecture",
                "processArchitecture",
                "runtimeIdentifier",
                "frameworkDescription",
                "processorCount",
                "buildConfiguration",
                "rulesAssemblyJitOptimized",
                "coverageInstrumentationDetected",
                "uninstrumentedReleaseVerified",
            })
            {
                if (!env.TryGetProperty(required, out _))
                {
                    errors.Add($"environment.{required} is required");
                }
            }
        }

        if (!root.TryGetProperty("bodyLengths", out var lengths)
            || lengths.ValueKind != JsonValueKind.Array
            || lengths.GetArrayLength() == 0)
        {
            errors.Add("bodyLengths must be a non-empty array");
        }
        else
        {
            foreach (var row in lengths.EnumerateArray())
            {
                if (!row.TryGetProperty("bodyLength", out var len) || len.GetInt32() <= 0)
                {
                    errors.Add("each bodyLengths row must declare a positive bodyLength");
                }

                if (!row.TryGetProperty("canonicalStateBytes", out var bytes) || bytes.GetInt32() <= 0)
                {
                    errors.Add("each bodyLengths row must declare positive canonicalStateBytes");
                }

                foreach (var nested in new[] { "step", "computeStateHash", "replayVerify", "derived" })
                {
                    if (!row.TryGetProperty(nested, out var section)
                        || section.ValueKind != JsonValueKind.Object)
                    {
                        errors.Add($"bodyLengths row missing {nested}");
                    }
                }
            }
        }

        if (!root.TryGetProperty("agentSteps", out var agentSteps)
            || agentSteps.ValueKind != JsonValueKind.Array
            || agentSteps.GetArrayLength() < 2)
        {
            errors.Add("agentSteps must include single-lane and rival-lane rows");
        }

        if (!root.TryGetProperty("goNoGo", out var goNoGo)
            || goNoGo.ValueKind != JsonValueKind.Object
            || !goNoGo.TryGetProperty("recommendation", out var recommendation)
            || recommendation.GetString() is not ("go" or "owner-decision" or "stop" or "unmeasured"))
        {
            errors.Add("goNoGo must declare a valid recommendation");
        }

        return errors;
    }

    internal static RulesStepCostGoNoGoV1 EvaluateGoNoGo(IReadOnlyList<RulesStepCostLengthRowV1> rows)
    {
        var reference = rows.FirstOrDefault(row => row.BodyLength == 150);
        if (reference is null)
        {
            return new RulesStepCostGoNoGoV1(
                150,
                null,
                GoThreshold,
                StopThreshold,
                "unmeasured",
                HostDependentDiagnosticOnly: true);
        }

        var share = reference.Derived.HashShareOfVerifyStep;
        var recommendation = share >= GoThreshold
            ? "go"
            : share < StopThreshold
                ? "stop"
                : "owner-decision";
        return new RulesStepCostGoNoGoV1(
            150,
            share,
            GoThreshold,
            StopThreshold,
            recommendation,
            HostDependentDiagnosticOnly: true);
    }

    private static RulesStepCostEnvironmentV1 CaptureEnvironment()
    {
        var buildConfiguration =
#if DEBUG
            "Debug";
#else
            "Release";
#endif
        var rulesAssembly = typeof(SnakeRun).Assembly;
        var debuggable = rulesAssembly
            .GetCustomAttributes(typeof(DebuggableAttribute), inherit: false)
            .OfType<DebuggableAttribute>()
            .FirstOrDefault();
        var jitOptimized = debuggable is null || !debuggable.IsJITOptimizerDisabled;
        var coverageDetected = DetectCoverageInstrumentation(rulesAssembly);
        var uninstrumentedRelease = string.Equals(buildConfiguration, "Release", StringComparison.Ordinal)
            && jitOptimized
            && !coverageDetected;
        return new RulesStepCostEnvironmentV1(
            RuntimeInformation.OSDescription,
            RuntimeInformation.OSArchitecture.ToString(),
            RuntimeInformation.ProcessArchitecture.ToString(),
            RuntimeInformation.RuntimeIdentifier,
            RuntimeInformation.FrameworkDescription,
            Environment.ProcessorCount,
            buildConfiguration,
            jitOptimized,
            coverageDetected,
            uninstrumentedRelease);
    }

    private static bool DetectCoverageInstrumentation(System.Reflection.Assembly rulesAssembly)
    {
        if (rulesAssembly.GetTypes().Any(type =>
            type.Namespace is not null
            && type.Namespace.StartsWith("Coverlet", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return AppDomain.CurrentDomain.GetAssemblies().Any(assembly =>
            assembly.GetName().Name is { } name
            && name.StartsWith("coverlet", StringComparison.OrdinalIgnoreCase));
    }

    private static RulesStepCostLengthRowV1 MeasureLength(
        string baselineCanonicalState,
        IReadOnlyList<GridPoint> cycle,
        int bodyLength,
        int steps,
        int rounds)
    {
        var initialState = BuildCraftedCanonicalState(baselineCanonicalState, cycle, bodyLength);
        var probe = SnakeRun.RestoreCanonicalState(initialState);
        var canonicalBytes = Encoding.UTF8.GetByteCount(initialState);

        var commands = BuildCycleCommands(cycle, bodyLength, steps);
        var replay = RunReplay.Capture(
            probe,
            commands,
            checkpointInterval: RunReplay.DefaultCheckpointInterval);

        var stepNs = new double[rounds];
        var stepAlloc = new double[rounds];
        var hashNs = new double[rounds];
        var hashAlloc = new double[rounds];
        var verifyNs = new double[rounds];
        var verifyAlloc = new double[rounds];
        var verificationCode = ReplayVerificationCode.Verified;
        var hashSinkLength = 0;

        for (var round = 0; round < rounds; round++)
        {
            var runForStep = SnakeRun.RestoreCanonicalState(initialState);
            var allocBefore = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            for (var index = 0; index < steps; index++)
            {
                var stepCommands = commands[index];
                if (stepCommands.Count > 0)
                {
                    runForStep.QueueDirection(stepCommands[0]);
                }

                var result = runForStep.Step();
                hashSinkLength ^= result.StateHash.Length;
            }

            var elapsed = Stopwatch.GetElapsedTime(start);
            var allocAfter = GC.GetAllocatedBytesForCurrentThread();
            if (runForStep.Status != RunStatus.Running || runForStep.Body.Count != bodyLength)
            {
                throw new InvalidOperationException(
                    $"Benchmark run at body length {bodyLength} did not preserve running length.");
            }

            stepNs[round] = elapsed.TotalNanoseconds / steps;
            stepAlloc[round] = Math.Max(0L, allocAfter - allocBefore) / (double)steps;

            var runForHash = SnakeRun.RestoreCanonicalState(initialState);
            allocBefore = GC.GetAllocatedBytesForCurrentThread();
            start = Stopwatch.GetTimestamp();
            for (var index = 0; index < steps; index++)
            {
                hashSinkLength ^= runForHash.ComputeStateHash().Length;
            }

            elapsed = Stopwatch.GetElapsedTime(start);
            allocAfter = GC.GetAllocatedBytesForCurrentThread();
            hashNs[round] = elapsed.TotalNanoseconds / steps;
            hashAlloc[round] = Math.Max(0L, allocAfter - allocBefore) / (double)steps;

            allocBefore = GC.GetAllocatedBytesForCurrentThread();
            start = Stopwatch.GetTimestamp();
            var verification = replay.Verify();
            elapsed = Stopwatch.GetElapsedTime(start);
            allocAfter = GC.GetAllocatedBytesForCurrentThread();
            if (!verification.IsValid)
            {
                throw new InvalidOperationException(
                    $"Replay verification failed at body length {bodyLength}: {verification.Code}.");
            }

            verificationCode = verification.Code;
            verifyNs[round] = elapsed.TotalNanoseconds / steps;
            verifyAlloc[round] = Math.Max(0L, allocAfter - allocBefore) / (double)steps;
        }

        if (hashSinkLength < 0)
        {
            throw new InvalidOperationException("Unreachable hash sink guard.");
        }

        var stepTiming = SummarizeTiming(steps, rounds, stepNs, stepAlloc);
        var hashTiming = SummarizeTiming(steps, rounds, hashNs, hashAlloc);
        var verifyTiming = new RulesStepCostVerifyTimingV1(
            steps,
            replay.CheckpointInterval,
            replay.Checkpoints.Count,
            rounds,
            Median(verifyNs),
            verifyNs.Min(),
            verifyNs.Max(),
            Median(verifyAlloc),
            verificationCode.ToString());

        var hashShareOfStep = hashTiming.MedianNanosecondsPerCall
            / Math.Max(stepTiming.MedianNanosecondsPerCall, 1e-6);
        var hashShareOfVerify = hashTiming.MedianNanosecondsPerCall
            / Math.Max(verifyTiming.MedianNanosecondsPerStep, 1e-6);
        var remainderNs = Math.Max(
            stepTiming.MedianNanosecondsPerCall - hashTiming.MedianNanosecondsPerCall,
            1e-6);
        var sOverC = hashTiming.MedianNanosecondsPerCall / remainderNs;
        var clampedVerifyShare = Math.Clamp(hashShareOfVerify, 0.0, 0.9999);
        var modeledVerifySpeedup = 1.0 / (1.0 - clampedVerifyShare + clampedVerifyShare / 200.0);

        return new RulesStepCostLengthRowV1(
            bodyLength,
            canonicalBytes,
            stepTiming,
            hashTiming,
            verifyTiming,
            new RulesStepCostDerivedMetricsV1(
                hashShareOfStep,
                hashShareOfVerify,
                sOverC,
                modeledVerifySpeedup));
    }

    private static RulesStepCostAgentStepRowV1 MeasureAgentLane(
        string laneProfile,
        string? rivalPersonalityId,
        int steps,
        int rounds)
    {
        var nsPerStep = new double[rounds];
        var allocPerStep = new double[rounds];
        var startBodyLength = 0;
        var endBodyLength = 0;
        var endCanonicalBytes = 0;

        for (var round = 0; round < rounds; round++)
        {
            var session = new AgentMatchSession(new AgentMatchOptions(
                $"bench-{laneProfile}-{round.ToString(CultureInfo.InvariantCulture)}",
                RunModeCatalog.VibeId,
                RunModeCatalog.CurrentModeVersion,
                BenchmarkSeed,
                AgentSeedVisibility.Open,
                maximumSteps: steps,
                rivalPersonalityId: rivalPersonalityId));
            var observation = session.Observe();
            startBodyLength = observation.Body.Count;
            var executed = 0;

            var allocBefore = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            for (var index = 0; index < steps; index++)
            {
                var response = session.SubmitAction(new AgentActionRequest(
                    $"step-{index.ToString(CultureInfo.InvariantCulture)}",
                    observation.Tick,
                    observation.StateHash,
                    AgentAction.Continue));
                if (!response.Accepted)
                {
                    throw new InvalidOperationException(
                        $"Agent benchmark step {index} was rejected: {response.Rejection}.");
                }

                observation = response.Observation;
                executed++;
                if (response.MatchResult is not null)
                {
                    break;
                }
            }

            var elapsed = Stopwatch.GetElapsedTime(start);
            var allocAfter = GC.GetAllocatedBytesForCurrentThread();
            nsPerStep[round] = elapsed.TotalNanoseconds / Math.Max(executed, 1);
            allocPerStep[round] = Math.Max(0L, allocAfter - allocBefore) / (double)Math.Max(executed, 1);
            endBodyLength = observation.Body.Count;
            endCanonicalBytes = Encoding.UTF8.GetByteCount(
                JsonSerializer.Serialize(observation, CompactJson));
        }

        return new RulesStepCostAgentStepRowV1(
            laneProfile,
            rivalPersonalityId,
            startBodyLength,
            endBodyLength,
            endCanonicalBytes,
            SummarizeTiming(steps, rounds, nsPerStep, allocPerStep));
    }

    private static RulesStepCostTimingV1 SummarizeTiming(
        int samplesPerRound,
        int rounds,
        double[] nanoseconds,
        double[] allocations) =>
        new(
            samplesPerRound,
            rounds,
            Median(nanoseconds),
            nanoseconds.Min(),
            nanoseconds.Max(),
            Median(allocations));

    private static double Median(double[] values)
    {
        var copy = values.Order().ToArray();
        var middle = copy.Length / 2;
        return copy.Length % 2 == 1
            ? copy[middle]
            : (copy[middle - 1] + copy[middle]) / 2.0;
    }

    private static GridPoint[] BuildSafeCycle(int width, int height)
    {
        // Even number of rows (height - 1 = 32 on 64x33) leaves row y = height - 1 free for food.
        var usableRows = (height - 1) - ((height - 1) % 2);
        var cycle = new List<GridPoint>(usableRows * width);
        for (var x = 0; x < width; x++)
        {
            cycle.Add(new GridPoint(x, 0));
        }

        for (var y = 1; y < usableRows; y++)
        {
            if (y % 2 == 1)
            {
                for (var x = width - 1; x >= 1; x--)
                {
                    cycle.Add(new GridPoint(x, y));
                }
            }
            else
            {
                for (var x = 1; x < width; x++)
                {
                    cycle.Add(new GridPoint(x, y));
                }
            }
        }

        for (var y = usableRows - 1; y >= 1; y--)
        {
            cycle.Add(new GridPoint(0, y));
        }

        return cycle.ToArray();
    }

    private static string BuildCraftedCanonicalState(
        string baselineCanonicalState,
        IReadOnlyList<GridPoint> cycle,
        int bodyLength)
    {
        var root = JsonNode.Parse(baselineCanonicalState)!.AsObject();
        var bodyArray = new JsonArray();
        for (var index = 0; index < bodyLength; index++)
        {
            var point = cycle[index];
            bodyArray.Add(new JsonObject
            {
                ["x"] = point.X,
                ["y"] = point.Y,
            });
        }

        var initialDirection = bodyLength == 1
            ? DirectionBetween(cycle[0], cycle[1])
            : DirectionBetween(cycle[bodyLength - 2], cycle[bodyLength - 1]);
        root["body"] = bodyArray;
        root["direction"] = (byte)initialDirection;
        root["food"] = new JsonObject
        {
            ["x"] = 32,
            ["y"] = 32,
        };
        return root.ToJsonString(CompactJson);
    }

    private static IReadOnlyList<Direction>[] BuildCycleCommands(
        IReadOnlyList<GridPoint> cycle,
        int bodyLength,
        int steps)
    {
        var commands = new IReadOnlyList<Direction>[steps];
        var currentDirection = bodyLength == 1
            ? DirectionBetween(cycle[0], cycle[1])
            : DirectionBetween(cycle[bodyLength - 2], cycle[bodyLength - 1]);
        var headIndex = bodyLength - 1;
        for (var step = 0; step < steps; step++)
        {
            var nextIndex = (headIndex + 1) % cycle.Count;
            var required = DirectionBetween(cycle[headIndex], cycle[nextIndex]);
            if (required != currentDirection)
            {
                commands[step] = [required];
                currentDirection = required;
            }
            else
            {
                commands[step] = [];
            }

            headIndex = nextIndex;
        }

        return commands;
    }

    private static Direction DirectionBetween(GridPoint from, GridPoint to)
    {
        if (to.X == from.X + 1 && to.Y == from.Y)
        {
            return Direction.Right;
        }

        if (to.X == from.X - 1 && to.Y == from.Y)
        {
            return Direction.Left;
        }

        if (to.Y == from.Y + 1 && to.X == from.X)
        {
            return Direction.Down;
        }

        if (to.Y == from.Y - 1 && to.X == from.X)
        {
            return Direction.Up;
        }

        throw new InvalidOperationException($"Cycle points {from} -> {to} are not adjacent.");
    }
}
