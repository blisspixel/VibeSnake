using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using VibeSnake.AgentHost;
using VibeSnake.AgentPlay;
using VibeSnake.AgentViewer;
using VibeSnake.Persistence;
using Xunit;

namespace VibeSnake.Rules.Tests;

public sealed class SecurityHardeningTests
{
    [Fact]
    public async Task Legacy_initialize_filter_sanitizes_evicts_fifo_and_rewrites_matching_error_in_process()
    {
        var raw = "2025-11-25\u001b[31m\r\n" + new string('x', 200);
        var sanitized = LegacyInitializeRejectionFilter.SanitizeProtocolVersion(raw);

        Assert.Equal(LegacyInitializeRejectionFilter.MaximumProtocolVersionLength, sanitized.Length);
        Assert.DoesNotContain(sanitized, char.IsControl);
        Assert.StartsWith("2025-11-25[31m", sanitized, StringComparison.Ordinal);
        Assert.Equal(string.Empty, LegacyInitializeRejectionFilter.SanitizeProtocolVersion(string.Empty));
        Assert.False(LegacyInitializeRejectionFilter.TryReadRequestedProtocolVersion(
            new JsonRpcRequest { Method = "initialize", Id = new RequestId(1) },
            out _));
        Assert.False(LegacyInitializeRejectionFilter.TryReadRequestedProtocolVersion(
            new JsonRpcRequest
            {
                Method = "initialize",
                Id = new RequestId(2),
                Params = new JsonObject { ["protocolVersion"] = "   " },
            },
            out _));

        var builder = new StubMessageFilterBuilder();
        LegacyInitializeRejectionFilter.Register(builder, "2026-07-28");
        using var provider = builder.Services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<McpServerOptions>>().Value;
        var incoming = Assert.Single(options.Filters.Message.IncomingFilters)(static (_, _) => Task.CompletedTask);
        var outgoing = Assert.Single(options.Filters.Message.OutgoingFilters)(static (_, _) => Task.CompletedTask);

        await using var dummyServer = McpServer.Create(
            new StreamServerTransport(Stream.Null, Stream.Null),
            options);

        // Overflow the 64-entry FIFO queue to exercise bounded eviction, plus a >128-char ID.
        for (var i = 0; i < 66; i++)
        {
            await incoming(
                new MessageContext(dummyServer, new JsonRpcRequest
                {
                    Method = "initialize",
                    Id = new RequestId($"req-{i}"),
                    Params = new JsonObject { ["protocolVersion"] = $"2025-11-{i:D2}" },
                }),
                CancellationToken.None);
        }

        await incoming(
            new MessageContext(dummyServer, new JsonRpcRequest
            {
                Method = "initialize",
                Id = new RequestId(new string('z', 140)),
                Params = new JsonObject { ["protocolVersion"] = "2025-11-25" },
            }),
            CancellationToken.None);

        // Non-initialize request passes through untouched.
        await incoming(
            new MessageContext(dummyServer, new JsonRpcRequest { Method = "tools/list", Id = new RequestId(999) }),
            CancellationToken.None);

        // Matching outgoing error gets rewritten with requested version and server/discover guidance.
        var matchingError = new JsonRpcError
        {
            Id = new RequestId("req-65"),
            Error = new JsonRpcErrorDetail
            {
                Code = LegacyInitializeRejectionFilter.UnsupportedProtocolVersionErrorCode,
                Message = "raw",
            },
        };
        await outgoing(new MessageContext(dummyServer, matchingError), CancellationToken.None);
        Assert.Contains("2025-11-65", matchingError.Error.Message, StringComparison.Ordinal);
        Assert.Contains("server/discover", matchingError.Error.Message, StringComparison.Ordinal);

        // Different error code passes through untouched.
        var otherError = new JsonRpcError
        {
            Id = new RequestId("req-64"),
            Error = new JsonRpcErrorDetail { Code = -32601, Message = "method not found" },
        };
        await outgoing(new MessageContext(dummyServer, otherError), CancellationToken.None);
        Assert.Equal("method not found", otherError.Error.Message);

        // Evicted oldest entry ("req-0") is not rewritten.
        var evictedError = new JsonRpcError
        {
            Id = new RequestId("req-0"),
            Error = new JsonRpcErrorDetail
            {
                Code = LegacyInitializeRejectionFilter.UnsupportedProtocolVersionErrorCode,
                Message = "untouched",
            },
        };
        await outgoing(new MessageContext(dummyServer, evictedError), CancellationToken.None);
        Assert.Equal("untouched", evictedError.Error.Message);
    }

    [Fact]
    public async Task Viewer_server_rejects_bad_token_then_accepts_legitimate_viewer()
    {
        var pipeName = "vs_sec_" + Guid.NewGuid().ToString("N")[..12];
        using var server = new AgentViewerServer(pipeName, [11, 22, 33, 44, 55, 66, 77, 88]);
        var session = new AgentMatchSession(
            new AgentMatchOptions(
                "sec-viewer",
                RunModeCatalog.ClassicId,
                RunModeCatalog.CurrentModeVersion,
                5UL,
                AgentSeedVisibility.Open,
                maximumSteps: 4),
            server);
        _ = session.Observe();

        // First client sends an invalid token containing illegal characters and disconnects.
        await using (var badPipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await badPipe.ConnectAsync(3_000);
            try
            {
                var badBytes = Encoding.ASCII.GetBytes("bad!token\n");
                await badPipe.WriteAsync(badBytes);
                await badPipe.FlushAsync();
                var buf = new byte[16];
                _ = await badPipe.ReadAsync(buf);
            }
            catch (IOException)
            {
            }
        }

        // Second client presents the valid capability token and receives the frame.
        using var client = new AgentViewerClient(pipeName, server.AccessToken);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        AgentViewerFrameV9? frame = null;
        while (DateTime.UtcNow < deadline && frame is null)
        {
            if (client.TryTakeLatest(out var candidate, out _))
            {
                frame = candidate;
                break;
            }

            await Task.Delay(25);
        }

        Assert.NotNull(frame);
        Assert.Equal("sec-viewer", frame.Observation.MatchId);
    }

    [Fact]
    public void Agent_tool_filter_covers_style_mode_branches_and_data_path_guards()
    {
        Assert.Null(AgentToolArgumentFilter.TryValidateStyleMode(new CallToolRequestParams { Name = "list_passports" }));
        Assert.Null(AgentToolArgumentFilter.TryValidateStyleMode(new CallToolRequestParams
        {
            Name = "start_match",
            Arguments = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["modeId"] = JsonSerializer.SerializeToElement("vibe"),
                ["styleContractId"] = JsonSerializer.SerializeToElement("crownchaser"),
            },
        }));
        var mismatch = AgentToolArgumentFilter.TryValidateStyleMode(new CallToolRequestParams
        {
            Name = "start_match",
            Arguments = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["modeId"] = JsonSerializer.SerializeToElement("classic"),
                ["styleContractId"] = JsonSerializer.SerializeToElement("crownchaser"),
            },
        });
        Assert.NotNull(mismatch);
        Assert.True(mismatch.IsError);

        var fsRoot = Path.GetPathRoot(Path.GetTempPath())!;
        Assert.Throws<InvalidOperationException>(() => AgentHostDataPaths.ResolveUserDataRoot(fsRoot, null));
        Assert.Throws<InvalidOperationException>(() => AgentHostDataPaths.ResolveUserDataRoot("//server/share/data", null));
        Assert.True(AgentHostDataPaths.IsSameOrContainedPath(Path.GetTempPath(), Path.GetTempPath()));
    }

    private sealed class StubMessageFilterBuilder : IMcpMessageFilterBuilder
    {
        public IServiceCollection Services { get; } = new ServiceCollection();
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
