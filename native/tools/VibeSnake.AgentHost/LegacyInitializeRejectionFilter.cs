using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;

namespace VibeSnake.AgentHost;

internal static class LegacyInitializeRejectionFilter
{
    internal const int UnsupportedProtocolVersionErrorCode = -32022;
    internal const int MaximumProtocolVersionLength = 64;
    private const int MaximumTrackedRequests = 64;
    private const int MaximumRequestIdKeyLength = 128;

    public static void Register(
        IMcpMessageFilterBuilder filters,
        string supportedProtocolVersion)
    {
        ArgumentNullException.ThrowIfNull(filters);
        ArgumentException.ThrowIfNullOrWhiteSpace(supportedProtocolVersion);

        var gate = new object();
        var pending = new Dictionary<string, (string Version, LinkedListNode<string> Node)>(
            StringComparer.Ordinal);
        var order = new LinkedList<string>();
        filters.AddIncomingFilter(next => async (context, cancellationToken) =>
        {
            if (context.JsonRpcMessage is JsonRpcRequest request
                && string.Equals(request.Method, "initialize", StringComparison.Ordinal)
                && TryReadRequestedProtocolVersion(request, out var requestedVersion))
            {
                var key = RequestIdKey(request.Id);
                if (key is not null)
                {
                    lock (gate)
                    {
                        if (pending.TryGetValue(key, out var existing))
                        {
                            order.Remove(existing.Node);
                            order.AddLast(existing.Node);
                            pending[key] = (requestedVersion, existing.Node);
                        }
                        else
                        {
                            while (pending.Count >= MaximumTrackedRequests && order.First is { } oldest)
                            {
                                order.RemoveFirst();
                                pending.Remove(oldest.Value);
                            }

                            var node = order.AddLast(key);
                            pending[key] = (requestedVersion, node);
                        }
                    }
                }
            }

            await next(context, cancellationToken).ConfigureAwait(false);
        });

        filters.AddOutgoingFilter(next => async (context, cancellationToken) =>
        {
            if (context.JsonRpcMessage is JsonRpcMessageWithId response)
            {
                string? requestedVersion = null;
                var key = RequestIdKey(response.Id);
                if (key is not null)
                {
                    lock (gate)
                    {
                        if (pending.Remove(key, out var tracked))
                        {
                            order.Remove(tracked.Node);
                            requestedVersion = tracked.Version;
                        }
                    }
                }

                if (requestedVersion is not null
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
            }

            await next(context, cancellationToken).ConfigureAwait(false);
        });
    }

    internal static string FormatRejectionMessage(
        string requestedProtocolVersion,
        string supportedProtocolVersion)
    {
        var sanitized = SanitizeProtocolVersion(requestedProtocolVersion);
        return $"Protocol version '{sanitized}' is not supported; "
            + $"this host uses stateless MCP '{supportedProtocolVersion}' without an "
            + "'initialize' handshake. Use 'server/discover' and per-request metadata instead.";
    }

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
            protocolVersion = SanitizeProtocolVersion(text);
            return protocolVersion.Length > 0;
        }

        protocolVersion = string.Empty;
        return false;
    }

    internal static string SanitizeProtocolVersion(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(Math.Min(text.Length, MaximumProtocolVersionLength));
        foreach (var ch in text)
        {
            if (ch is >= (char)0x20 and <= (char)0x7E)
            {
                builder.Append(ch);
                if (builder.Length == MaximumProtocolVersionLength)
                {
                    break;
                }
            }
        }

        return builder.ToString().Trim();
    }

    private static string? RequestIdKey(RequestId id)
    {
        var key = JsonSerializer.Serialize(id);
        return key.Length <= MaximumRequestIdKeyLength ? key : null;
    }
}
