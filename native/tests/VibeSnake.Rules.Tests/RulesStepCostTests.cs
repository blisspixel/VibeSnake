using System.Text.Json;
using RepositoryChecks;

namespace VibeSnake.Rules.Tests;

[Collection(RulesThroughputIntegrationGroup.Name)]
public sealed class RulesStepCostTests
{
    private static readonly string[] ValidBuildConfigurations = ["Debug", "Release"];
    private static readonly string[] ValidRecommendations = ["go", "owner-decision", "stop"];

    [Fact]
    public void Rules_step_cost_route_writes_valid_report_for_all_realistic_body_lengths()
    {
        var tempDirectory = Path.Combine(
            Path.GetTempPath(),
            "vibesnake-step-cost-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            var outputPath = Path.Combine(tempDirectory, "rules_step_cost.json");
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            var exitCode = RepositoryCheckCommand.Run(
                ["rules-step-cost", outputPath, "--steps", "25", "--rounds", "2", "--agent-steps", "10"],
                stdout,
                stderr);

            Assert.Equal(0, exitCode);
            Assert.Empty(stderr.ToString());
            Assert.Contains("Rules step cost benchmark written:", stdout.ToString(), StringComparison.Ordinal);
            Assert.True(File.Exists(outputPath));

            var json = File.ReadAllText(outputPath);
            Assert.Empty(RulesStepCostCheck.ValidateReportJson(json));

            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            Assert.Equal(RulesStepCostCheck.SchemaVersion, root.GetProperty("schemaVersion").GetInt32());
            Assert.Equal(RulesStepCostCheck.Kind, root.GetProperty("kind").GetString());
            Assert.Equal(SnakeRun.RulesetId, root.GetProperty("rulesetId").GetString());
            Assert.Equal(SnakeRun.RulesVersion, root.GetProperty("rulesVersion").GetInt32());
            Assert.Equal(SnakeRun.StateHashAlgorithmId, root.GetProperty("stateHashAlgorithm").GetString());
            Assert.Equal(RunConfig.ConfigHashAlgorithmId, root.GetProperty("configHashAlgorithm").GetString());

            var env = root.GetProperty("environment");
            Assert.False(string.IsNullOrWhiteSpace(env.GetProperty("operatingSystem").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(env.GetProperty("osArchitecture").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(env.GetProperty("processArchitecture").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(env.GetProperty("runtimeIdentifier").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(env.GetProperty("frameworkDescription").GetString()));
            Assert.True(env.GetProperty("processorCount").GetInt32() >= 1);
            Assert.Contains(env.GetProperty("buildConfiguration").GetString(), ValidBuildConfigurations);
            _ = env.GetProperty("rulesAssemblyJitOptimized").GetBoolean();
            _ = env.GetProperty("coverageInstrumentationDetected").GetBoolean();
            _ = env.GetProperty("uninstrumentedReleaseVerified").GetBoolean();

            var bodyLengths = root.GetProperty("bodyLengths").EnumerateArray().ToArray();
            Assert.Equal(
                RulesStepCostCheck.DefaultBodyLengths,
                bodyLengths.Select(row => row.GetProperty("bodyLength").GetInt32()).ToArray());

            var previousBytes = 0;
            foreach (var row in bodyLengths)
            {
                var canonicalBytes = row.GetProperty("canonicalStateBytes").GetInt32();
                Assert.True(canonicalBytes > previousBytes);
                previousBytes = canonicalBytes;

                Assert.True(row.GetProperty("step").GetProperty("medianNanosecondsPerCall").GetDouble() > 0.0);
                Assert.True(row.GetProperty("computeStateHash").GetProperty("medianNanosecondsPerCall").GetDouble() > 0.0);
                Assert.True(row.GetProperty("replayVerify").GetProperty("medianNanosecondsPerStep").GetDouble() > 0.0);
                Assert.Equal("Verified", row.GetProperty("replayVerify").GetProperty("verificationCode").GetString());
                Assert.True(row.GetProperty("derived").GetProperty("hashShareOfStep").GetDouble() > 0.0);
                Assert.True(row.GetProperty("derived").GetProperty("hashShareOfVerifyStep").GetDouble() > 0.0);
                Assert.True(row.GetProperty("derived").GetProperty("modeledVerifySpeedupAtCheckpoint200").GetDouble() >= 1.0);
            }

            var agentSteps = root.GetProperty("agentSteps").EnumerateArray().ToArray();
            Assert.Equal(2, agentSteps.Length);
            Assert.Equal("single-lane", agentSteps[0].GetProperty("laneProfile").GetString());
            Assert.Equal("rival-lane", agentSteps[1].GetProperty("laneProfile").GetString());
            Assert.All(
                agentSteps,
                row => Assert.True(row.GetProperty("agentStep").GetProperty("medianNanosecondsPerCall").GetDouble() > 0.0));

            var goNoGo = root.GetProperty("goNoGo");
            Assert.Equal(150, goNoGo.GetProperty("referenceBodyLength").GetInt32());
            Assert.True(goNoGo.GetProperty("hostDependentDiagnosticOnly").GetBoolean());
            Assert.Contains(
                goNoGo.GetProperty("recommendation").GetString(),
                ValidRecommendations);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    [Fact]
    public void Rules_step_cost_cli_and_validator_reject_invalid_inputs()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        Assert.Equal(2, RepositoryCheckCommand.Run(["rules-step-cost"], stdout, stderr));
        Assert.Equal(2, RepositoryCheckCommand.Run(["rules-step-cost", " "], stdout, stderr));
        Assert.Equal(2, RepositoryCheckCommand.Run(["rules-step-cost", "out.json", "--steps", "0"], stdout, stderr));
        Assert.Equal(2, RepositoryCheckCommand.Run(["rules-step-cost", "out.json", "--unknown", "5"], stdout, stderr));
        Assert.Equal(2, RepositoryCheckCommand.Run(["rules-step-cost", "out.json", "--steps", "9999"], stdout, stderr));

        Assert.Throws<ArgumentException>(() => RulesStepCostCheck.Measure(bodyLengths: []));
        Assert.Throws<ArgumentOutOfRangeException>(() => RulesStepCostCheck.Measure(bodyLengths: [0], stepsPerLength: 10, rounds: 1, agentSteps: 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => RulesStepCostCheck.Measure(stepsPerLength: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => RulesStepCostCheck.Measure(rounds: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => RulesStepCostCheck.Measure(agentSteps: 0));

        Assert.NotEmpty(RulesStepCostCheck.ValidateReportJson(string.Empty));
        Assert.NotEmpty(RulesStepCostCheck.ValidateReportJson("[]"));
        Assert.NotEmpty(RulesStepCostCheck.ValidateReportJson("{}"));
        Assert.NotEmpty(RulesStepCostCheck.ValidateReportJson(
            """{"schemaVersion":1,"kind":"rules-step-cost-v1","environment":{},"bodyLengths":[{"bodyLength":0,"canonicalStateBytes":0}],"agentSteps":[],"goNoGo":{"recommendation":"invalid"}}"""));

        var unmeasured = RulesStepCostCheck.EvaluateGoNoGo([]);
        Assert.Equal("unmeasured", unmeasured.Recommendation);
        Assert.Null(unmeasured.ReferenceVerifyHashShare);
    }

    [Fact]
    public void Rules_step_cost_go_no_go_classifies_all_three_bands()
    {
        var rowGo = MakeSyntheticRow(150, hashShareOfVerify: 0.62);
        var rowOwner = MakeSyntheticRow(150, hashShareOfVerify: 0.40);
        var rowStop = MakeSyntheticRow(150, hashShareOfVerify: 0.20);

        Assert.Equal("go", RulesStepCostCheck.EvaluateGoNoGo([rowGo]).Recommendation);
        Assert.Equal("owner-decision", RulesStepCostCheck.EvaluateGoNoGo([rowOwner]).Recommendation);
        Assert.Equal("stop", RulesStepCostCheck.EvaluateGoNoGo([rowStop]).Recommendation);
    }

    private static RulesStepCostLengthRowV1 MakeSyntheticRow(int bodyLength, double hashShareOfVerify) =>
        new(
            bodyLength,
            1000,
            new RulesStepCostTimingV1(10, 1, 100.0, 100.0, 100.0, 64.0),
            new RulesStepCostTimingV1(10, 1, 50.0, 50.0, 50.0, 32.0),
            new RulesStepCostVerifyTimingV1(10, 200, 1, 1, 100.0, 100.0, 100.0, 64.0, "Verified"),
            new RulesStepCostDerivedMetricsV1(0.5, hashShareOfVerify, 1.0, 2.0));
}
