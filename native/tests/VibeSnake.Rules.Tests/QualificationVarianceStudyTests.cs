using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using VibeSnake.AgentPlay;

namespace VibeSnake.Rules.Tests;

/// <summary>
/// Non-mutating characterization tests and offline stand-in personality variance
/// study for #73 Step 1. Touches no production schemas, tools, receipts,
/// passports, or scoring code.
/// </summary>
public sealed class QualificationVarianceStudyTests
{
    private const int StudySchemaVersion = 1;
    private const string StudyKind = "qualification-variance-study-v1";
    private const int AttemptsPerBoard = 32;
    private const ulong ControllerSeedSalt = 0xA180_0200_0000_0001UL;

    private static readonly string[] ExpectedSeedTwoVibeLessons =
    [
        AgentSignalSchoolCatalog.HungerRouteId,
        AgentSignalSchoolCatalog.ExitRouteId,
        AgentSignalSchoolCatalog.PowerRouteId,
        AgentSignalSchoolCatalog.ComboRouteId,
        AgentSignalSchoolCatalog.DeathReadId,
    ];

    private static readonly string[] ExpectedUnaffectedLessons =
    [
        AgentSignalSchoolCatalog.FirstTurnId,
        AgentSignalSchoolCatalog.WrapLineId,
        AgentSignalSchoolCatalog.RecoverRouteId,
    ];

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    [Fact]
    public void Single_one_step_open_vibe_seed_two_match_counts_toward_five_qualification_lessons()
    {
        // Characterization test for #73 Check 2: pins current qualification-time
        // generalization behavior without mutating AgentQualificationReport.
        // A later build-out fix is expected to invert these assertions.
        var firstReceipt = PlayOpenVibeMatch(seed: 2UL, maximumSteps: 1, matchSuffix: "once");
        var eligibility = AgentQualificationReportV1.Classify(firstReceipt);

        Assert.Equal(AgentMatchEndReason.StepLimit, firstReceipt.EndReason);
        Assert.Equal(AgentQualificationClass.QualifyingCapped, eligibility.Class);
        Assert.True(eligibility.Qualifying);
        Assert.Equal(AgentDeckKind.QualificationTime, eligibility.DeckKind);
        Assert.Null(firstReceipt.LessonOutcome);

        var singleReport = AgentQualificationReportV1.FromArchive([Archive(firstReceipt)]);
        var affected = singleReport.Generalization
            .Where(row => row.QualificationTimeComplete > 0)
            .Select(row => row.LessonId)
            .ToArray();

        Assert.Equal(5, affected.Length);
        foreach (var lessonId in ExpectedSeedTwoVibeLessons)
        {
            var row = singleReport.Generalization.Single(item => item.LessonId == lessonId);
            Assert.Equal(0, row.PracticeComplete);
            Assert.Equal(1, row.QualificationTimeComplete);
            Assert.Equal(1, row.Gap);
        }

        foreach (var lessonId in ExpectedUnaffectedLessons)
        {
            var row = singleReport.Generalization.Single(item => item.LessonId == lessonId);
            Assert.Equal(0, row.PracticeComplete);
            Assert.Equal(0, row.QualificationTimeComplete);
            Assert.Equal(0, row.Gap);
        }

        // Repeating the same 1-step open Vibe seed 2 match increments all five counts again.
        var secondReceipt = PlayOpenVibeMatch(seed: 2UL, maximumSteps: 1, matchSuffix: "twice");
        var repeatedReport = AgentQualificationReportV1.FromArchive(
            [Archive(firstReceipt), Archive(secondReceipt)]);
        foreach (var lessonId in ExpectedSeedTwoVibeLessons)
        {
            var row = repeatedReport.Generalization.Single(item => item.LessonId == lessonId);
            Assert.Equal(2, row.QualificationTimeComplete);
            Assert.Equal(2, row.Gap);
        }
    }

    [Fact]
    public void Offline_stand_in_qualification_variance_study_writes_report()
    {
        var deck = AgentQualificationCatalog.Decks.QualificationTime;
        Assert.Equal(18, deck.Count);

        var personalities = AiPersonalityCatalog.BuiltIn;
        Assert.Equal(10, personalities.Count);

        // Deduplicate prefix-identical trajectories by (modeId, gameplaySeed) while
        // sampling scores at every deck entry's exact MaximumSteps cap.
        var uniqueTracks = deck
            .Select((entry, boardIndex) => (entry, boardIndex))
            .GroupBy(item => (item.entry.ModeId, item.entry.GameplaySeed))
            .Select(group => new BoardTrack(
                group.Key.ModeId,
                group.Key.GameplaySeed,
                group.Max(item => item.entry.MaximumSteps),
                group.Select(item => new BoardCheckpoint(item.boardIndex, item.entry.MaximumSteps))
                    .OrderBy(checkpoint => checkpoint.MaximumSteps)
                    .ToArray()))
            .OrderBy(track => track.ModeId, StringComparer.Ordinal)
            .ThenBy(track => track.GameplaySeed)
            .ToArray();

        var jobs = new List<TrackJob>(personalities.Count * uniqueTracks.Length * AttemptsPerBoard);
        for (var personalityIndex = 0; personalityIndex < personalities.Count; personalityIndex++)
        {
            var personality = personalities[personalityIndex];
            for (var trackIndex = 0; trackIndex < uniqueTracks.Length; trackIndex++)
            {
                var track = uniqueTracks[trackIndex];
                for (var attempt = 0; attempt < AttemptsPerBoard; attempt++)
                {
                    jobs.Add(new TrackJob(personalityIndex, personality, trackIndex, track, attempt));
                }
            }
        }

        var jobResults = IndependentWork.Map(jobs, ExecuteTrackJob);

        // Reconstruct scores[personalityIndex, boardIndex, attempt].
        var scores = new int[personalities.Count, deck.Count, AttemptsPerBoard];
        foreach (var result in jobResults)
        {
            foreach (var checkpointScore in result.CheckpointScores)
            {
                scores[result.PersonalityIndex, checkpointScore.BoardIndex, result.Attempt] =
                    checkpointScore.Score;
            }
        }

        // Verify determinism on the first board and personality.
        var replayCheck = ExecuteTrackJob(jobs[0]);
        Assert.Equal(jobResults[0].CheckpointScores, replayCheck.CheckpointScores);

        var perBoardRows = new List<QualificationBoardSpreadRow>(personalities.Count * deck.Count);
        for (var boardIndex = 0; boardIndex < deck.Count; boardIndex++)
        {
            var board = deck[boardIndex];
            for (var pIndex = 0; pIndex < personalities.Count; pIndex++)
            {
                var samples = ExtractSamples(scores, pIndex, boardIndex);
                perBoardRows.Add(BuildBoardSpreadRow(
                    boardIndex,
                    board,
                    personalities[pIndex].Id,
                    samples));
            }
        }

        var modeSummaries = new[]
        {
            BuildModeSummary(RunModeCatalog.VibeId, deck, personalities, scores, perBoardRows),
            BuildModeSummary(RunModeCatalog.ClassicId, deck, personalities, scores, perBoardRows),
        };

        var study = new QualificationVarianceStudyEvidence(
            StudySchemaVersion,
            StudyKind,
            SnakeRun.RulesetId,
            SnakeRun.RulesVersion,
            AiPersonalityController.AlgorithmId,
            Pcg32.AlgorithmId,
            deck.Count,
            uniqueTracks.Length,
            personalities.Count,
            AttemptsPerBoard,
            ControllerSeedScheme:
                "gameplaySeed ^ ((personalityIndex + 1) << 48) ^ (attemptIndex << 32) ^ 0xA180020000000001",
            GeneralizationCheckSummary: new QualificationGeneralizationFinding(
                Seed: 2UL,
                ModeId: RunModeCatalog.VibeId,
                MaximumSteps: 1,
                AffectedLessonCount: ExpectedSeedTwoVibeLessons.Length,
                AffectedLessonIds: ExpectedSeedTwoVibeLessons),
            ModeSummaries: modeSummaries,
            PerBoardSpreads: perBoardRows,
            Notes:
            [
                "Offline stand-in study using built-in AI personalities on the 18 public qualification-time boards.",
                "Touches no production report schemas, tools, receipts, passports, or competitive human scores.",
                "Best-of-32 matches the 32-entry exhibition archive cap in AgentExhibitionArchive.",
                "Split-half rank stability compares controller attempts 0..15 against attempts 16..31.",
            ]);

        var repositoryRoot = BalanceLaboratoryReport.ResolveRepositoryRoot();
        var outputDirectory = Environment.GetEnvironmentVariable("VIBESNAKE_EVIDENCE_DIR");
        outputDirectory = string.IsNullOrWhiteSpace(outputDirectory)
            ? Path.Combine(repositoryRoot, "TestResults", "native")
            : Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(outputDirectory);
        var path = Path.Combine(outputDirectory, "qualification_variance_study.json");
        File.WriteAllText(
            path,
            JsonSerializer.Serialize(study, SerializerOptions) + "\n",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        Assert.True(File.Exists(path));
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        Assert.Equal(StudySchemaVersion, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(StudyKind, root.GetProperty("kind").GetString());
        Assert.Equal(18, root.GetProperty("qualificationDeckBoardCount").GetInt32());
        Assert.Equal(10, root.GetProperty("personalityCount").GetInt32());
        Assert.Equal(AttemptsPerBoard, root.GetProperty("attemptsPerBoard").GetInt32());
        Assert.Equal(180, root.GetProperty("perBoardSpreads").GetArrayLength());
        Assert.Equal(2, root.GetProperty("modeSummaries").GetArrayLength());
    }

    private static TrackJobResult ExecuteTrackJob(TrackJob job)
    {
        var config = string.Equals(job.Track.ModeId, RunModeCatalog.ClassicId, StringComparison.Ordinal)
            ? RunModeCatalog.CreateConfig(RunModeCatalog.Classic)
            : RunModeCatalog.CreateConfig(RunModeCatalog.Vibe);
        var controllerSeed = job.Track.GameplaySeed
            ^ ((ulong)(job.PersonalityIndex + 1) << 48)
            ^ ((ulong)job.Attempt << 32)
            ^ ControllerSeedSalt;
        var run = SnakeRun.Create(job.Track.GameplaySeed, config);
        var controller = new AiPersonalityController(job.Personality, controllerSeed);

        var checkpointScores = new BoardCheckpointScore[job.Track.Checkpoints.Length];
        var nextCheckpoint = 0;

        while (nextCheckpoint < job.Track.Checkpoints.Length)
        {
            if (run.Status == RunStatus.Running && run.Tick < job.Track.MaximumSteps)
            {
                var decision = controller.SelectDecision(run);
                run.QueueDirection(decision.Direction);
                _ = run.Step();
            }

            while (nextCheckpoint < job.Track.Checkpoints.Length
                && (run.Tick >= job.Track.Checkpoints[nextCheckpoint].MaximumSteps
                    || run.Status != RunStatus.Running))
            {
                checkpointScores[nextCheckpoint] = new BoardCheckpointScore(
                    job.Track.Checkpoints[nextCheckpoint].BoardIndex,
                    run.Score);
                nextCheckpoint++;
            }
        }

        return new TrackJobResult(job.PersonalityIndex, job.Attempt, checkpointScores);
    }

    private static int[] ExtractSamples(int[,,] scores, int personalityIndex, int boardIndex)
    {
        var samples = new int[AttemptsPerBoard];
        for (var attempt = 0; attempt < AttemptsPerBoard; attempt++)
        {
            samples[attempt] = scores[personalityIndex, boardIndex, attempt];
        }

        return samples;
    }

    private static QualificationBoardSpreadRow BuildBoardSpreadRow(
        int boardIndex,
        AgentDeckSeedV1 board,
        string personalityId,
        int[] samples)
    {
        var mean = samples.Average();
        var variance = samples.Select(value => (value - mean) * (value - mean)).Average();
        var stdDev = Math.Sqrt(variance);
        var minScore = samples.Min();
        var maxScore = samples.Max();
        var sorted = samples.Order().ToArray();
        var median = (sorted[(sorted.Length / 2) - 1] + sorted[sorted.Length / 2]) / 2.0;
        var bestOf5 = MeanBlockMax(samples, blockSize: 5);
        var bestOf10 = MeanBlockMax(samples, blockSize: 10);
        var inflation = maxScore - mean;
        double? inflationSigmas = stdDev > 1e-9 ? inflation / stdDev : null;
        return new QualificationBoardSpreadRow(
            boardIndex,
            board.ModeId,
            board.GameplaySeed.ToString(CultureInfo.InvariantCulture),
            board.MaximumSteps,
            board.LessonId,
            board.StyleContractId,
            board.RivalPersonalityId,
            personalityId,
            samples.Length,
            minScore,
            Math.Round(mean, 3),
            Math.Round(stdDev, 3),
            Math.Round(median, 3),
            Math.Round(bestOf5, 3),
            Math.Round(bestOf10, 3),
            maxScore,
            Math.Round(inflation, 3),
            inflationSigmas is { } sigmas ? Math.Round(sigmas, 3) : null,
            minScore == maxScore);
    }

    private static QualificationModeSummary BuildModeSummary(
        string modeId,
        IReadOnlyList<AgentDeckSeedV1> deck,
        IReadOnlyList<AiPersonality> personalities,
        int[,,] scores,
        IReadOnlyList<QualificationBoardSpreadRow> perBoardRows)
    {
        var modeBoardIndices = deck
            .Select((board, index) => (board, index))
            .Where(item => string.Equals(item.board.ModeId, modeId, StringComparison.Ordinal))
            .Select(item => item.index)
            .ToArray();

        var personalitySummaries = new List<QualificationPersonalitySummary>(personalities.Count);
        var halfAMeans = new double[personalities.Count];
        var halfBMeans = new double[personalities.Count];
        var halfABest = new int[personalities.Count];
        var halfBBest = new int[personalities.Count];

        for (var pIndex = 0; pIndex < personalities.Count; pIndex++)
        {
            var personalityId = personalities[pIndex].Id;
            var rows = perBoardRows
                .Where(row => string.Equals(row.ModeId, modeId, StringComparison.Ordinal)
                    && string.Equals(row.PersonalityId, personalityId, StringComparison.Ordinal))
                .ToArray();

            var halfAScores = new List<int>(modeBoardIndices.Length * (AttemptsPerBoard / 2));
            var halfBScores = new List<int>(modeBoardIndices.Length * (AttemptsPerBoard / 2));
            var allScores = new List<int>(modeBoardIndices.Length * AttemptsPerBoard);
            foreach (var boardIndex in modeBoardIndices)
            {
                for (var attempt = 0; attempt < AttemptsPerBoard; attempt++)
                {
                    var score = scores[pIndex, boardIndex, attempt];
                    allScores.Add(score);
                    if (attempt < AttemptsPerBoard / 2)
                    {
                        halfAScores.Add(score);
                    }
                    else
                    {
                        halfBScores.Add(score);
                    }
                }
            }

            halfAMeans[pIndex] = halfAScores.Average();
            halfBMeans[pIndex] = halfBScores.Average();
            halfABest[pIndex] = halfAScores.Max();
            halfBBest[pIndex] = halfBScores.Max();

            var meanAcrossBoards = rows.Average(row => row.MeanScore);
            var meanStdDev = rows.Average(row => row.StdDevScore);
            var meanBestOf32 = rows.Average(row => (double)row.BestOf32Score);
            var meanInflation = rows.Average(row => row.BestOf32MinusMean);
            var archiveSingleBest = allScores.Max();

            personalitySummaries.Add(new QualificationPersonalitySummary(
                personalityId,
                modeBoardIndices.Length,
                Math.Round(meanAcrossBoards, 3),
                Math.Round(meanStdDev, 3),
                Math.Round(rows.Average(row => row.BestOf5Mean), 3),
                Math.Round(rows.Average(row => row.BestOf10Mean), 3),
                Math.Round(meanBestOf32, 3),
                Math.Round(meanInflation, 3),
                archiveSingleBest,
                Math.Round(archiveSingleBest - meanAcrossBoards, 3),
                rows.Count(row => row.ZeroVariance)));
        }

        var orderedByMean = personalitySummaries
            .OrderByDescending(summary => summary.MeanScoreAcrossBoards)
            .ThenBy(summary => summary.PersonalityId, StringComparer.Ordinal)
            .ToArray();
        var adjacentGaps = new List<QualificationAdjacentGap>(orderedByMean.Length - 1);
        for (var index = 0; index < orderedByMean.Length - 1; index++)
        {
            var higher = orderedByMean[index];
            var lower = orderedByMean[index + 1];
            adjacentGaps.Add(new QualificationAdjacentGap(
                higher.PersonalityId,
                lower.PersonalityId,
                Math.Round(higher.MeanScoreAcrossBoards - lower.MeanScoreAcrossBoards, 3)));
        }

        var sortedGaps = adjacentGaps.Select(gap => gap.MeanScoreGap).Order().ToArray();
        var medianGap = sortedGaps.Length % 2 == 1
            ? sortedGaps[sortedGaps.Length / 2]
            : (sortedGaps[(sortedGaps.Length / 2) - 1] + sortedGaps[sortedGaps.Length / 2]) / 2.0;
        var meanAdjacentGap = adjacentGaps.Average(gap => gap.MeanScoreGap);
        var meanBestOf32Inflation = personalitySummaries.Average(summary => summary.MeanPerBoardBestOf32Inflation);
        var medianInflationValues = personalitySummaries
            .Select(summary => summary.MeanPerBoardBestOf32Inflation)
            .Order()
            .ToArray();
        var medianBestOf32Inflation = (medianInflationValues[(medianInflationValues.Length / 2) - 1]
            + medianInflationValues[medianInflationValues.Length / 2]) / 2.0;

        var meanOrderHalfA = RankOrder(personalities, halfAMeans);
        var meanOrderHalfB = RankOrder(personalities, halfBMeans);
        var bestOrderHalfA = RankOrder(personalities, halfABest.Select(value => (double)value).ToArray());
        var bestOrderHalfB = RankOrder(personalities, halfBBest.Select(value => (double)value).ToArray());

        return new QualificationModeSummary(
            modeId,
            modeBoardIndices.Length,
            Math.Round(meanBestOf32Inflation, 3),
            Math.Round(medianBestOf32Inflation, 3),
            Math.Round(meanAdjacentGap, 3),
            Math.Round(medianGap, 3),
            meanBestOf32Inflation >= medianGap,
            medianGap > 1e-9 ? Math.Round(meanBestOf32Inflation / medianGap, 3) : null,
            new QualificationSplitHalfStability(
                ExactOrderMatch: meanOrderHalfA.SequenceEqual(meanOrderHalfB, StringComparer.Ordinal),
                PairwiseDiscordances: CountPairwiseDiscordances(meanOrderHalfA, meanOrderHalfB),
                HalfAOrder: meanOrderHalfA,
                HalfBOrder: meanOrderHalfB),
            new QualificationSplitHalfStability(
                ExactOrderMatch: bestOrderHalfA.SequenceEqual(bestOrderHalfB, StringComparer.Ordinal),
                PairwiseDiscordances: CountPairwiseDiscordances(bestOrderHalfA, bestOrderHalfB),
                HalfAOrder: bestOrderHalfA,
                HalfBOrder: bestOrderHalfB),
            orderedByMean,
            adjacentGaps);
    }

    private static double MeanBlockMax(int[] samples, int blockSize)
    {
        var blocks = samples.Length / blockSize;
        var sum = 0.0;
        for (var block = 0; block < blocks; block++)
        {
            var start = block * blockSize;
            var blockMax = samples[start];
            for (var offset = 1; offset < blockSize; offset++)
            {
                if (samples[start + offset] > blockMax)
                {
                    blockMax = samples[start + offset];
                }
            }

            sum += blockMax;
        }

        return sum / blocks;
    }

    private static string[] RankOrder(IReadOnlyList<AiPersonality> personalities, double[] values) =>
        personalities
            .Select((personality, index) => (personality.Id, Value: values[index]))
            .OrderByDescending(item => item.Value)
            .ThenBy(item => item.Id, StringComparer.Ordinal)
            .Select(item => item.Id)
            .ToArray();

    private static int CountPairwiseDiscordances(string[] leftOrder, string[] rightOrder)
    {
        var rightPosition = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var index = 0; index < rightOrder.Length; index++)
        {
            rightPosition[rightOrder[index]] = index;
        }

        var discordances = 0;
        for (var i = 0; i < leftOrder.Length; i++)
        {
            for (var j = i + 1; j < leftOrder.Length; j++)
            {
                if (rightPosition[leftOrder[i]] > rightPosition[leftOrder[j]])
                {
                    discordances++;
                }
            }
        }

        return discordances;
    }

    private static AgentExhibitionReceiptV2 PlayOpenVibeMatch(
        ulong seed,
        int maximumSteps,
        string matchSuffix)
    {
        var session = new AgentMatchSession(new AgentMatchOptions(
            "qualify-vibe-seed2-" + matchSuffix,
            RunModeCatalog.VibeId,
            RunModeCatalog.CurrentModeVersion,
            seed,
            AgentSeedVisibility.Open,
            maximumSteps));
        var observation = session.Observe();
        AgentMatchResultV5? result = null;
        for (var step = 0; step < maximumSteps && result is null; step++)
        {
            var moved = session.SubmitAction(new AgentActionRequest(
                "qualify-vibe-step-" + step.ToString(CultureInfo.InvariantCulture),
                observation.Tick,
                observation.StateHash,
                AgentAction.Continue));
            observation = moved.Observation;
            result = moved.MatchResult;
        }

        result ??= session.Finish();
        return Assert.IsType<AgentExhibitionReceiptV2>(session.TryCreateExhibitionReceipt());
    }

    private static AgentArchivedExhibitionV2 Archive(AgentExhibitionReceiptV2 receipt) =>
        AgentArchivedExhibitionV2.Create(receipt, "agent.replay", null);

    private readonly record struct BoardCheckpoint(int BoardIndex, int MaximumSteps);

    private readonly record struct BoardTrack(
        string ModeId,
        ulong GameplaySeed,
        int MaximumSteps,
        BoardCheckpoint[] Checkpoints);

    private readonly record struct TrackJob(
        int PersonalityIndex,
        AiPersonality Personality,
        int TrackIndex,
        BoardTrack Track,
        int Attempt);

    private readonly record struct BoardCheckpointScore(int BoardIndex, int Score);

    private readonly record struct TrackJobResult(
        int PersonalityIndex,
        int Attempt,
        BoardCheckpointScore[] CheckpointScores);

    private sealed record QualificationGeneralizationFinding(
        ulong Seed,
        string ModeId,
        int MaximumSteps,
        int AffectedLessonCount,
        IReadOnlyList<string> AffectedLessonIds);

    private sealed record QualificationBoardSpreadRow(
        int BoardIndex,
        string ModeId,
        string GameplaySeed,
        int MaximumSteps,
        string? LessonId,
        string? StyleContractId,
        string? RivalPersonalityId,
        string PersonalityId,
        int AttemptCount,
        int MinScore,
        double MeanScore,
        double StdDevScore,
        double MedianScore,
        double BestOf5Mean,
        double BestOf10Mean,
        int BestOf32Score,
        double BestOf32MinusMean,
        double? BestOf32InflationStdDevs,
        bool ZeroVariance);

    private sealed record QualificationAdjacentGap(
        string HigherPersonalityId,
        string LowerPersonalityId,
        double MeanScoreGap);

    private sealed record QualificationSplitHalfStability(
        bool ExactOrderMatch,
        int PairwiseDiscordances,
        IReadOnlyList<string> HalfAOrder,
        IReadOnlyList<string> HalfBOrder);

    private sealed record QualificationPersonalitySummary(
        string PersonalityId,
        int BoardCount,
        double MeanScoreAcrossBoards,
        double MeanPerBoardStdDev,
        double MeanPerBoardBestOf5,
        double MeanPerBoardBestOf10,
        double MeanPerBoardBestOf32,
        double MeanPerBoardBestOf32Inflation,
        int ArchiveSingleBestScore,
        double ArchiveBestMinusMean,
        int ZeroVarianceBoardCount);

    private sealed record QualificationModeSummary(
        string ModeId,
        int BoardCount,
        double MeanPerBoardBestOf32Inflation,
        double MedianPerBoardBestOf32Inflation,
        double MeanAdjacentPersonalityGap,
        double MedianAdjacentPersonalityGap,
        bool InflationExceedsMedianAdjacentGap,
        double? InflationToMedianAdjacentGapRatio,
        QualificationSplitHalfStability DeckMeanSplitHalf,
        QualificationSplitHalfStability SingleBestSplitHalf,
        IReadOnlyList<QualificationPersonalitySummary> PersonalitiesByMean,
        IReadOnlyList<QualificationAdjacentGap> AdjacentGaps);

    private sealed record QualificationVarianceStudyEvidence(
        int SchemaVersion,
        string Kind,
        string RulesetId,
        int RulesVersion,
        string ControllerAlgorithm,
        string RandomAlgorithm,
        int QualificationDeckBoardCount,
        int UniqueBoardTrackCount,
        int PersonalityCount,
        int AttemptsPerBoard,
        string ControllerSeedScheme,
        QualificationGeneralizationFinding GeneralizationCheckSummary,
        IReadOnlyList<QualificationModeSummary> ModeSummaries,
        IReadOnlyList<QualificationBoardSpreadRow> PerBoardSpreads,
        IReadOnlyList<string> Notes);
}
