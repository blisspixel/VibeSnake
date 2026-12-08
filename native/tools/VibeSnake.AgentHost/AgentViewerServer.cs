using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using VibeSnake.AgentPlay;

namespace VibeSnake.AgentHost;

public sealed record AgentViewerConnectionV1(
    string Schema,
    string Transport,
    string PipeName,
    string AccessToken,
    string RetentionPolicy)
{
    public const string Contract = "vibesnake-agent-viewer-connection-v1";
}

internal sealed class AgentViewerServer : IAgentViewerSink, IDisposable
{
    public const int MaximumTokenBytes = 128;
    private const int MaximumHandshakeAttempts = 4;
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(5);
    public const string ViewerRetentionPolicy =
        "One local same-user viewer may attach with the one-time capability while this host retains the match. Only the newest unsent frame is retained; sequence gaps expose coalesced earlier updates. The verified replay remains canonical accepted-step history, while a verified Signal School outcome separately binds bounded attempt evidence.";

    private static readonly JsonSerializerOptions SerializerOptions = CreateSerializerOptions();
    private readonly Channel<AgentViewerFrameV9> _frames = Channel.CreateBounded<AgentViewerFrameV9>(
        new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });
    private readonly byte[] _accessTokenBytes;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Task _serverTask;
    private int _disposed;

    public AgentViewerServer(string pipeName, byte[] accessTokenBytes)
    {
        if (!AgentViewerTransport.IsValidPipeName(pipeName))
        {
            throw new ArgumentException(
                $"The viewer pipe name must be an ASCII token no longer than {AgentViewerTransport.MaximumPipeNameLength} characters.",
                nameof(pipeName));
        }
        ArgumentNullException.ThrowIfNull(accessTokenBytes);
        if (accessTokenBytes.Length == 0 || accessTokenBytes.Length > 64)
        {
            throw new ArgumentOutOfRangeException(nameof(accessTokenBytes));
        }

        PipeName = pipeName;
        _accessTokenBytes = accessTokenBytes.ToArray();
        AccessToken = Convert.ToBase64String(_accessTokenBytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        Connection = new AgentViewerConnectionV1(
            AgentViewerConnectionV1.Contract,
            "named-pipe",
            PipeName,
            AccessToken,
            ViewerRetentionPolicy);
        _serverTask = RunAsync(_shutdown.Token);
    }

    public string PipeName { get; }

    public string AccessToken { get; }

    public AgentViewerConnectionV1 Connection { get; }

    public bool TryPublish(AgentViewerFrameV9 frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        return Volatile.Read(ref _disposed) == 0 && _frames.Writer.TryWrite(frame);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _frames.Writer.TryComplete();
        _shutdown.Cancel();
        var completed = false;
        try
        {
            completed = _serverTask.Wait(TimeSpan.FromSeconds(1));
        }
        catch (AggregateException exception) when (
            exception.InnerExceptions.All(item => item is OperationCanceledException))
        {
            completed = true;
        }

        if (completed)
        {
            CryptographicOperations.ZeroMemory(_accessTokenBytes);
            _shutdown.Dispose();
        }
        else
        {
            _ = _serverTask.ContinueWith(
                _ =>
                {
                    CryptographicOperations.ZeroMemory(_accessTokenBytes);
                    _shutdown.Dispose();
                },
                TaskScheduler.Default);
        }
    }

    internal static AgentViewerServer Create()
    {
        Span<byte> nameBytes = stackalloc byte[10];
        RandomNumberGenerator.Fill(nameBytes);
        var pipeName = "vs_" + Convert.ToHexString(nameBytes).ToLowerInvariant();
        var token = RandomNumberGenerator.GetBytes(32);
        try
        {
            return new AgentViewerServer(pipeName, token);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(token);
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        var expectedToken = _accessTokenBytes.ToArray();
        try
        {
            await using var pipe = new NamedPipeServerStream(
                PipeName,
                PipeDirection.InOut,
                maxNumberOfServerInstances: 1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

            var authenticated = false;
            for (var attempt = 0; attempt < MaximumHandshakeAttempts; attempt++)
            {
                await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                byte[]? suppliedToken = null;
                try
                {
                    using var handshakeTimeout = CancellationTokenSource.CreateLinkedTokenSource(
                        cancellationToken);
                    handshakeTimeout.CancelAfter(HandshakeTimeout);
                    suppliedToken = await ReadTokenAsync(pipe, handshakeTimeout.Token)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    suppliedToken = null;
                }
                catch (IOException)
                {
                    suppliedToken = null;
                }

                if (suppliedToken is not null
                    && CryptographicOperations.FixedTimeEquals(suppliedToken, expectedToken))
                {
                    authenticated = true;
                    break;
                }

                if (pipe.IsConnected)
                {
                    pipe.Disconnect();
                }
            }

            if (!authenticated)
            {
                return;
            }

            await foreach (var frame in _frames.Reader.ReadAllAsync(cancellationToken))
            {
                var json = JsonSerializer.Serialize(frame, SerializerOptions);
                var payload = Encoding.UTF8.GetBytes(json + "\n");
                await pipe.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
                await pipe.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (
            exception is IOException
                or OperationCanceledException
                or ObjectDisposedException)
        {
        }
        finally
        {
            CryptographicOperations.ZeroMemory(expectedToken);
        }
    }

    private static async Task<byte[]?> ReadTokenAsync(
        Stream stream,
        CancellationToken cancellationToken)
    {
        var encoded = new byte[MaximumTokenBytes];
        var length = 0;
        var single = new byte[1];
        while (length < encoded.Length)
        {
            var read = await stream.ReadAsync(single, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return null;
            }

            if (single[0] == (byte)'\n')
            {
                break;
            }

            if (!char.IsAsciiLetterOrDigit((char)single[0])
                && single[0] is not (byte)'-' and not (byte)'_')
            {
                return null;
            }

            encoded[length++] = single[0];
        }

        if (length == 0 || length == encoded.Length)
        {
            return null;
        }

        try
        {
            var text = Encoding.ASCII.GetString(encoded, 0, length);
            var padded = text.Replace('-', '+').Replace('_', '/');
            padded += new string('=', (4 - (padded.Length % 4)) % 4);
            return Convert.FromBase64String(padded);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static JsonSerializerOptions CreateSerializerOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower));
        return options;
    }
}
