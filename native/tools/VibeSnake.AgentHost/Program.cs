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
    public const string HostVersion = "0.18.5";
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
            .WithStdioServerTransport()
            .WithMessageFilters(filters =>
            {
                LegacyInitializeRejectionFilter.Register(filters, McpProtocolVersion);
            })
            .WithRequestFilters(filters =>
            {
                filters.AddCallToolFilter(
                    AgentToolArgumentFilter.Create(registry.RetainsHandle));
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
}
