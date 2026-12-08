using System.IO.Pipes;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using RepositoryChecks;
using VibeSnake.AgentHost;
using VibeSnake.AgentPlay;
using VibeSnake.AgentViewer;
using VibeSnake.Persistence;
using VibeSnake.Rules;
using Xunit;

namespace VibeSnake.Rules.Tests;

[Collection(AgentHostIntegrationGroup.Name)]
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
                using var readCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                _ = await badPipe.ReadAsync(buf.AsMemory(), readCts.Token);
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException)
            {
            }
        }

        // Second client presents the valid capability token and receives the frame.
        await Task.Delay(50);
        using var client = new AgentViewerClient(pipeName, server.AccessToken);
        var deadline = DateTime.UtcNow.AddSeconds(10);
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

            var challengeStore = new OfflineChallengeStore(root);
            var ghostImport = challengeStore.ImportGhost(@"\\example.invalid\share\ghost.vibesnake-replay.json", 1);
            Assert.Equal(GhostImportCode.InvalidSource, ghostImport.Code);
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
    public async Task Bounded_line_stream_enforces_line_limit_and_resets_on_newline()
    {
        var input = Encoding.UTF8.GetBytes("{\"a\":1}\n{\"b\":2}\n");
        using var stream = new Program.BoundedLineStream(new MemoryStream(input), maximumLineBytes: 12);
        Assert.True(stream.CanRead);
        Assert.False(stream.CanSeek);
        Assert.False(stream.CanWrite);
        Assert.Throws<NotSupportedException>(() => stream.Length);
        Assert.Throws<NotSupportedException>(() => stream.Position);
        Assert.Throws<NotSupportedException>(() => stream.Position = 0);
        Assert.Throws<NotSupportedException>(() => stream.Flush());
        Assert.Throws<NotSupportedException>(() => stream.Seek(0, SeekOrigin.Begin));
        Assert.Throws<NotSupportedException>(() => stream.SetLength(0));
        Assert.Throws<NotSupportedException>(() => stream.Write([1], 0, 1));

        var first = new byte[8];
        Assert.Equal(8, stream.Read(first, 0, first.Length));
        var second = new byte[8];
        Assert.Equal(8, await stream.ReadAsync(second.AsMemory(), CancellationToken.None));
        Assert.Equal(0, await stream.ReadAsync(second.AsMemory(), CancellationToken.None));

        var oversized = Encoding.UTF8.GetBytes(new string('x', 20) + "\n");
        using var limited = new Program.BoundedLineStream(new MemoryStream(oversized), maximumLineBytes: 10);
        Assert.Throws<IOException>(() => limited.Read(new byte[32], 0, 32));
        using var limitedAsync = new Program.BoundedLineStream(new MemoryStream(oversized), maximumLineBytes: 10);
        await Assert.ThrowsAsync<IOException>(async () =>
            await limitedAsync.ReadExactlyAsync(new byte[32].AsMemory(), CancellationToken.None));
    }

    [Fact]
    public void Upstream_integrity_client_rejects_ip_literals_loopback_and_local_domains()
    {
        Assert.True(UpstreamIntegrityClient.TryNormalizeHttps("https://example.com/spec.json", out var valid));
        Assert.Equal("https://example.com/spec.json", valid.AbsoluteUri);
        Assert.False(UpstreamIntegrityClient.TryNormalizeHttps("https://127.0.0.1/spec.json", out _));
        Assert.False(UpstreamIntegrityClient.TryNormalizeHttps("https://[::1]/spec.json", out _));
        Assert.False(UpstreamIntegrityClient.TryNormalizeHttps("https://169.254.169.254/latest", out _));
        Assert.False(UpstreamIntegrityClient.TryNormalizeHttps("https://localhost/spec.json", out _));
        Assert.False(UpstreamIntegrityClient.TryNormalizeHttps("https://printer.local/spec.json", out _));
        Assert.False(UpstreamIntegrityClient.TryNormalizeHttps("https://metadata.google.internal/spec", out _));
    }

    [Fact]
    public async Task Jev_endpoint_and_client_enforce_loopback_headers_and_io_mapping()
    {
        Assert.Throws<ArgumentException>(() => JevEndpoint.Local(new Uri("http://169.254.169.254/v1")));
        Assert.Throws<ArgumentException>(() => JevEndpoint.Local(new Uri("https://example.com/v1")));
        Assert.Throws<ArgumentException>(() => JevEndpoint.Local(new Uri("http://user:pass@127.0.0.1:8080/v1")));

        var hosted = JevEndpoint.OpenRouterDecisions();
        using var http = new HttpClient(new ThrowingBodyHandler());
        var badKeyClient = new JevClient(hosted, http, _ => "secret\r\nX-Injected: 1");
        await Assert.ThrowsAsync<JevDecisionException>(() =>
            badKeyClient.AskAsync("{}", ["straight"], CancellationToken.None));

        var ioClient = new JevClient(hosted, http, _ => "valid-key-token");
        await Assert.ThrowsAsync<JevDecisionException>(() =>
            ioClient.AskAsync("{}", ["straight"], CancellationToken.None));
    }

    [Fact]
    public void Passport_and_playtest_documents_fail_closed_on_malformed_types_and_nulls()
    {
        var root = Path.Combine(Path.GetTempPath(), "vibesnake-malformed-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            var passportStore = new AgentPassportStore(root);
            Directory.CreateDirectory(Path.GetDirectoryName(passportStore.DocumentPath)!);
            File.WriteAllText(passportStore.DocumentPath, "[]");
            var inspected = passportStore.Inspect();
            Assert.True(inspected.RecoveredFromCorruption);
            Assert.Empty(inspected.Document.Records);

            File.WriteAllText(passportStore.DocumentPath, """{"schema_version":"bad"}""");
            var inspectedBadSchema = passportStore.Inspect();
            Assert.True(inspectedBadSchema.RecoveredFromCorruption);

            var badSchemaVersion = LocalPlaytestSummaryDocument.Read(
                """{"schemaVersion":"two","kind":"vibesnake-local-playtest-summaries-v2","collectionBasis":"explicit-local-opt-in","retentionLimit":200,"summaries":[]}""");
            Assert.Equal(LocalPlaytestLoadCode.InvalidDocument, badSchemaVersion.Code);

            var nullSummaries = LocalPlaytestSummaryDocument.Read(
                """{"schemaVersion":2,"kind":"vibesnake-local-playtest-summaries-v2","collectionBasis":"explicit-local-opt-in","retentionLimit":200,"summaries":null}""");
            Assert.Equal(LocalPlaytestLoadCode.InvalidJson, nullSummaries.Code);

            var unknownActionBindings = InputBindingsDocument.Read(
                """{"schemaVersion":1,"deviceClass":"keyboard","actions":{"move_up":"key:up","move_down":"key:down","move_left":"key:left","move_right":"key:right","confirm":"key:enter","back":"key:escape","pause":"key:p","evil_action":"key:x"}}""");
            Assert.Equal(InputBindingsLoadCode.InvalidField, unknownActionBindings.Code);

            var diagnostics = new LocalDiagnostics(root);
            var crashPath = diagnostics.WriteCrashReport(
                "0.3.0",
                "windows",
                SnakeRun.RulesetId,
                SnakeRun.RulesVersion,
                "Running",
                new InvalidOperationException($@"failed at {root}\secret.txt and \\server\share\file.txt"));
            var crashText = File.ReadAllText(crashPath);
            Assert.DoesNotContain(root.Replace('\\', '/'), crashText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("//server/share", crashText, StringComparison.OrdinalIgnoreCase);

            var log = new StructuredLocalLog(root);
            log.Error("test", $@"error in {root}\data.json and \\fileserver\drop\a.txt");
            var logText = File.ReadAllText(log.ActiveLogPath);
            Assert.DoesNotContain(root.Replace('\\', '/'), logText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("//fileserver/drop", logText, StringComparison.OrdinalIgnoreCase);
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
    public void Release_artifact_manifest_rejects_total_bytes_overflow_cleanly()
    {
        var hash64 = new string('a', 64);
        var hash128 = new string('b', 128);
        var json = $$"""
            {
              "schemaVersion": {{ReleaseArtifactManifest.CurrentSchemaVersion}},
              "product": "VibeSnake",
              "platform": "windows-x64",
              "buildMode": "Release",
              "sourceRevision": "abcdef0",
              "godotVersion": "4.7.1",
              "godotCommit": "abc",
              "godotArchiveSha512": "{{hash128}}",
              "godotExecutableSha256": "{{hash64}}",
              "dotnetSdk": "10.0.404",
              "smokeStateHash": "0123456789abcdef",
              "agentArenaPreviewExcluded": true,
              "fileCount": 2,
              "totalBytes": 10,
              "files": [
                { "path": "VibeSnake.exe", "bytes": {{long.MaxValue}}, "sha256": "{{hash64}}" },
                { "path": "VibeSnake.pck", "bytes": 10, "sha256": "{{hash64}}" }
              ]
            }
            """;
        var parsed = ReleaseArtifactManifest.Parse(json, enforceRequiredPayload: false);
        Assert.Equal(ReleaseArtifactManifestLoadCode.InvalidField, parsed.Code);
    }

    private sealed class ThrowingBodyHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new FailingStream()),
            };
            return Task.FromResult(response);
        }
    }

    private sealed class FailingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("simulated body reset");
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(new IOException("simulated body reset"));
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
