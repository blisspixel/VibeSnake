using System.Text.Json;
using ModelContextProtocol.Protocol;
using VibeSnake.AgentHost;
using VibeSnake.AgentPlay;
using VibeSnake.Persistence;
using Xunit;

namespace VibeSnake.Rules.Tests;

public sealed class SecurityHardeningTests
{
    [Fact]
    public void Legacy_initialize_filter_sanitizes_control_characters_and_truncates()
    {
        var raw = "2025-11-25\u001b[31m\r\n" + new string('x', 200);
        var sanitized = LegacyInitializeRejectionFilter.SanitizeProtocolVersion(raw);

        Assert.Equal(LegacyInitializeRejectionFilter.MaximumProtocolVersionLength, sanitized.Length);
        Assert.DoesNotContain(sanitized, char.IsControl);
        Assert.StartsWith("2025-11-25[31m", sanitized, StringComparison.Ordinal);
    }

    [Fact]
    public void Agent_tool_filter_rejects_int32_overflow_whitespace_ids_and_caps_unexpected_keys()
    {
        var overflow = AgentToolArgumentFilter.Validate(new CallToolRequestParams
        {
            Name = "play_move",
            Arguments = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["matchHandle"] = JsonSerializer.SerializeToElement("match-1"),
                ["idempotencyKey"] = JsonSerializer.SerializeToElement("step-1"),
                ["expectedTick"] = JsonSerializer.SerializeToElement(3_000_000_000L),
                ["expectedStateHash"] = JsonSerializer.SerializeToElement("0123456789abcdef"),
                ["action"] = JsonSerializer.SerializeToElement("up"),
            },
        });
        Assert.NotNull(overflow);
        Assert.True(overflow.IsError);

        var blankForgetExhibition = AgentToolArgumentFilter.Validate(new CallToolRequestParams
        {
            Name = "forget_exhibition",
            Arguments = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["receiptHash"] = JsonSerializer.SerializeToElement("   "),
            },
        });
        Assert.NotNull(blankForgetExhibition);
        Assert.True(blankForgetExhibition.IsError);

        var blankForgetPassport = AgentToolArgumentFilter.Validate(new CallToolRequestParams
        {
            Name = "forget_passport",
            Arguments = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["agentId"] = JsonSerializer.SerializeToElement("   "),
            },
        });
        Assert.NotNull(blankForgetPassport);
        Assert.True(blankForgetPassport.IsError);

        var manyUnexpected = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        for (var i = 0; i < 24; i++)
        {
            manyUnexpected[$"extra_{i:D2}_" + new string('k', 90)] = JsonSerializer.SerializeToElement(i);
        }

        var bounded = AgentToolArgumentFilter.Validate(new CallToolRequestParams
        {
            Name = "list_passports",
            Arguments = manyUnexpected,
        });
        Assert.NotNull(bounded);
        Assert.True(bounded.IsError);
        var text = Assert.IsType<TextContentBlock>(bounded.Content[0]).Text;
        Assert.Contains("and 8 more", text, StringComparison.Ordinal);
        Assert.Contains("...", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("valid.vibesnake-replay.json", true)]
    [InlineData("agent.replay", true)]
    [InlineData("../escape.json", false)]
    [InlineData("sub/escape.json", false)]
    [InlineData(@"sub\escape.json", false)]
    [InlineData("C:escape.json", false)]
    [InlineData("trailing.", false)]
    [InlineData("bad\nname.json", false)]
    [InlineData("   ", false)]
    public void Archive_replay_filename_validation_blocks_traversal_and_control_chars(
        string candidate,
        bool expected)
    {
        Assert.Equal(expected, AgentArchivedExhibitionV2.IsSafeReplayFileName(candidate));
    }

    [Fact]
    public void Passport_and_archive_stores_quarantine_explicit_json_null_fields()
    {
        var root = Path.Combine(Path.GetTempPath(), "vibesnake-sec-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, AgentPassportStore.DirectoryName));
            var passportStore = new AgentPassportStore(root);
            File.WriteAllText(
                passportStore.DocumentPath,
                """{"schema":"vibesnake-agent-passport-store-v1","schema_version":1,"capacity":16,"recorded_receipt_hashes":[],"records":null}""");

            var passportRead = passportStore.Inspect();
            Assert.True(passportRead.RecoveredFromCorruption);
            Assert.Empty(passportRead.Document.Records);

            var archiveStore = new AgentExhibitionArchiveStore(root);
            File.WriteAllText(
                archiveStore.ArchivePath,
                """{"schema":"vibesnake-agent-exhibition-archive-v2","schema_version":2,"capacity":32,"entries":[null]}""");

            var archiveRead = archiveStore.Inspect();
            Assert.True(archiveRead.RecoveredFromCorruption);
            Assert.Empty(archiveRead.Archive.Entries);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void Passport_record_rejects_negative_counts()
    {
        var invalidRival = new AgentPassportRecordV1(
            AgentPassportRecordV1.Contract,
            "agent-1",
            ["1.0"],
            ["vibe@1"],
            1,
            100,
            [new AgentPassportStyleRecordV1(AgentPassportStyleRecordV1.Contract, "crownchaser", 1, -1, 0)],
            [],
            [new AgentPassportRivalRecordV1(AgentPassportRivalRecordV1.Contract, "steady_eddie", 1, 2, -1, 0)],
            [new AgentPassportMilestoneV1(AgentPassportMilestoneV1.Contract, AgentPassportMilestoneV1.FirstExhibitionId, "r1", "route1")],
            ["r1"],
            "r1",
            "r1");

        Assert.False(invalidRival.IsSelfConsistent());
    }

    [Fact]
    public void Replay_and_optional_pack_stores_reject_unc_paths()
    {
        var root = Path.Combine(Path.GetTempPath(), "vibesnake-unc-" + Guid.NewGuid().ToString("N"));
        try
        {
            var replayStore = new ReplayStore(root);
            var external = replayStore.InspectExternal(@"\\example.invalid\share\test.vibesnake-replay.json");
            Assert.Equal(ReplayLoadCode.InvalidName, external.Code);

            var packStore = new OptionalPackStore(root);
            var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", ".."));
            var inventory = ContentInventory.LoadFromFile(Path.Combine(repoRoot, "config", "content_inventory.json"));
            var install = packStore.InstallArchive(@"\\example.invalid\share\pack.vibesnake-pack.zip", inventory);
            Assert.Equal(OptionalPackInstallCode.InvalidRequest, install.Code);

            Assert.Throws<InvalidOperationException>(() =>
                AgentHostDataPaths.ResolveUserDataRoot(@"\\example.invalid\share\data", null));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
