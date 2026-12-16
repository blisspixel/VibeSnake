using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using VibeSnake.AgentPlay;
using VibeSnake.Persistence;

namespace VibeSnake.AgentHost;

public static class Program
{
    public const string HostName = "vibesnake-agent-host";
    public const string HostVersion = "0.18.6";
    public const string McpProtocolVersion = "2026-07-28";

    public static async Task<int> Main(string[] args)
    {
        try
        {
            var host = CreateHostApplicationBuilder(args).Build();
            await host.RunAsync().ConfigureAwait(false);
            return 0;
        }
        catch (InvalidOperationException exception)
            when (exception.Message.StartsWith(
                AgentHostDataPaths.UserDataRootEnvironmentVariable,
                StringComparison.Ordinal))
        {
            // A bad data root is configuration, not a crash. One line, no stack.
            Console.Error.WriteLine(exception.Message);
            return 2;
        }
    }

    internal static HostApplicationBuilder CreateHostApplicationBuilder(
        string[] args,
        string? userDataRoot = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        var builder = Host.CreateApplicationBuilder(args);
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole(options =>
        {
            options.LogToStandardErrorThreshold = LogLevel.Trace;
        });

        var resolvedUserDataRoot = userDataRoot
            ?? AgentHostDataPaths.ResolveUserDataRoot();
        var replayStore = new ReplayStore(resolvedUserDataRoot);
        var registry = new AgentSessionRegistry(
            replayStore,
            archiveStore: new AgentExhibitionArchiveStore(resolvedUserDataRoot),
            passportStore: new AgentPassportStore(resolvedUserDataRoot));
        var tools = new McpAgentTools(registry);
        var serializerOptions = CreateSerializerOptions();

        builder.Services.AddSingleton(registry);

        builder.Services
            .AddMcpServer(options =>
            {
                options.ProtocolVersion = McpProtocolVersion;
                options.InitializationTimeout = TimeSpan.FromSeconds(45);
                options.ServerInfo = new Implementation
                {
                    Name = HostName,
                    Version = HostVersion,
                };
            })
            .WithStreamServerTransport(
                new BoundedLineStream(Console.OpenStandardInput()),
                Console.OpenStandardOutput())
            .WithMessageFilters(filters =>
            {
                LegacyInitializeRejectionFilter.Register(filters, McpProtocolVersion);
            })
            .WithRequestFilters(filters =>
            {
                filters.AddCallToolFilter(
                    AgentToolArgumentFilter.Create(
                        registry.RetainsHandle,
                        registry.TryDescribeLiveCapacity));
            })
            .WithTools(tools, serializerOptions)
            .WithResources<AgentResources>();
        return builder;
    }

    internal static JsonSerializerOptions CreateSerializerOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = false,
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            AllowDuplicateProperties = false,
            RespectRequiredConstructorParameters = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        };
        options.Converters.Add(
            new JsonStringEnumConverter(
                JsonNamingPolicy.SnakeCaseLower,
                allowIntegerValues: false));
        return options;
    }

    internal sealed class BoundedLineStream : Stream
    {
        public const int DefaultMaximumLineBytes = 512 * 1024;
        private readonly Stream _inner;
        private readonly int _maximumLineBytes;
        private int _currentLineBytes;

        public BoundedLineStream(Stream inner, int maximumLineBytes = DefaultMaximumLineBytes)
        {
            ArgumentNullException.ThrowIfNull(inner);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumLineBytes);
            _inner = inner;
            _maximumLineBytes = maximumLineBytes;
        }

        public override bool CanRead => _inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = _inner.Read(buffer, offset, count);
            TrackBytes(buffer.AsSpan(offset, read));
            return read;
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            var read = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            TrackBytes(buffer.Span[..read]);
            return read;
        }

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private void TrackBytes(ReadOnlySpan<byte> span)
        {
            foreach (var value in span)
            {
                if (value == (byte)'\n')
                {
                    _currentLineBytes = 0;
                    continue;
                }

                _currentLineBytes++;
                if (_currentLineBytes > _maximumLineBytes)
                {
                    throw new IOException(
                        $"JSON-RPC input line exceeded the {_maximumLineBytes}-byte safety limit.");
                }
            }
        }
    }
}
