using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;

namespace VibeSnake.AgentHost;

internal static class LegacyInitializeRejectionFilter
{
    internal const int UnsupportedProtocolVersionErrorCode = -32022;
    private const int MaximumTrackedRequests = 64;

    public static void Register(
        IMcpMessageFilterBuilder filters,
        string supportedProtocolVersion)
    {
        ArgumentNullException.ThrowIfNull(filters);
        ArgumentException.ThrowIfNullOrWhiteSpace(supportedProtocolVersion);

        var pending = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        filters.AddIncomingFilter(next => async (context, cancellationToken) =>
        {
            if (context.JsonRpcMessage is JsonRpcRequest request
                && string.Equals(request.Method, "initialize", StringComparison.Ordinal)
                && TryReadRequestedProtocolVersion(request, out var requestedVersion))
            {
                if (pending.Count >= MaximumTrackedRequests)
                {
                    pending.Clear();
                }

                pending[RequestIdKey(request.Id)] = requestedVersion;
            }

            await next(context, cancellationToken).ConfigureAwait(false);
        });

        filters.AddOutgoingFilter(next => async (context, cancellationToken) =>
        {
            if (context.JsonRpcMessage is JsonRpcMessageWithId response
                && pending.TryRemove(RequestIdKey(response.Id), out var requestedVersion)
                && response is JsonRpcError error
                && error.Error.Code == UnsupportedProtocolVersionErrorCode)
            {
                error.Error = new JsonRpcErrorDetail
                {
                    Code = UnsupportedProtocolVersionErrorCode,
                    Message = FormatRejectionMessage(
                        requestedVersion,
                        supportedProtocolVersion),
                    Data = new JsonObject
                    {
                        ["supported"] = new JsonArray(supportedProtocolVersion),
                        ["requested"] = requestedVersion,
                    },
                };
            }

            await next(context, cancellationToken).ConfigureAwait(false);
        });
    }

    internal static string FormatRejectionMessage(
        string requestedProtocolVersion,
        string supportedProtocolVersion) =>
        $"Protocol version '{requestedProtocolVersion}' is not supported; "
        + $"this host uses stateless MCP '{supportedProtocolVersion}' without an "
        + "'initialize' handshake. Use 'server/discover' and per-request metadata instead.";

    internal static bool TryReadRequestedProtocolVersion(
        JsonRpcRequest request,
        out string protocolVersion)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Params is JsonObject parameters
            && parameters.TryGetPropertyValue("protocolVersion", out var node)
            && node is JsonValue value
            && value.TryGetValue<string>(out var text)
            && !string.IsNullOrWhiteSpace(text))
        {
            protocolVersion = text;
            return true;
        }

        protocolVersion = string.Empty;
        return false;
    }

    private static string RequestIdKey(RequestId id) =>
        JsonSerializer.Serialize(id);
}
