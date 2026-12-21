using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Rewind.Core.Playback;

/// <summary>An error mpv returned for a command, such as "property unavailable".</summary>
public sealed class MpvCommandException(string message) : Exception(message);

/// <summary>
/// mpv's JSON IPC protocol over its Unix socket (<c>--input-ipc-server</c>): one JSON object per line.
/// Commands carry a request_id and get a reply with the same id; everything else is an event, such as
/// property-change for observed properties, file-loaded or end-file.
/// See https://mpv.io/manual/stable/#json-ipc.
/// </summary>
public sealed class MpvIpcClient : IAsyncDisposable
{
    private readonly Socket _socket;
    private readonly NetworkStream _stream;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement?>> _pending = new();
    private readonly ConcurrentDictionary<long, string> _observed = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _reader;
    private long _nextId;

    private MpvIpcClient(Socket socket)
    {
        _socket = socket;
        _stream = new NetworkStream(socket, ownsSocket: false);
        _reader = Task.Run(ReadLoopAsync);
    }

    /// <summary>An observed property changed. The value is null when the property is unavailable.</summary>
    public event Action<string, JsonElement?>? PropertyChanged;

    /// <summary>Any other event, by name (file-loaded, end-file, seek, playback-restart, shutdown…), with the whole message.</summary>
    public event Action<string, JsonElement>? EventReceived;

    /// <summary>The connection closed, normally because mpv quit.</summary>
    public event Action? Disconnected;

    public bool IsConnected => Volatile.Read(ref _connected);

    private bool _connected = true;

    /// <summary>Connects to mpv's socket, retrying while mpv starts up and creates it.</summary>
    public static async Task<MpvIpcClient> ConnectAsync(string socketPath, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancellationToken).ConfigureAwait(false);
                return new MpvIpcClient(socket);
            }
            catch (SocketException) when (DateTime.UtcNow < deadline)
            {
                socket.Dispose();
                await Task.Delay(100, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
    }

    /// <summary>Runs a command, such as ["loadfile", path] or ["seek", 10, "relative"], and returns its data.</summary>
    public async Task<JsonElement?> CommandAsync(IEnumerable<object?> command, CancellationToken cancellationToken = default)
    {
        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonElement?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        var message = new JsonObject
        {
            ["command"] = new JsonArray(command.Select(ToNode).ToArray()),
            ["request_id"] = id,
        };
        try
        {
            await SendAsync(message, cancellationToken).ConfigureAwait(false);
            using var reg = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
            return await tcs.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    public Task<JsonElement?> CommandAsync(params object?[] command) => CommandAsync(command, CancellationToken.None);

    public async Task<JsonElement?> GetPropertyAsync(string name, CancellationToken cancellationToken = default)
    {
        try
        {
            return await CommandAsync(["get_property", name], cancellationToken).ConfigureAwait(false);
        }
        catch (MpvCommandException)
        {
            return null;
        }
    }

    public Task SetPropertyAsync(string name, object? value, CancellationToken cancellationToken = default) =>
        CommandAsync(["set_property", name, value], cancellationToken);

    /// <summary>Asks mpv to report every change of a property through <see cref="PropertyChanged"/>.</summary>
    public async Task ObserveAsync(string name, CancellationToken cancellationToken = default)
    {
        var id = Interlocked.Increment(ref _nextId);
        _observed[id] = name;
        await CommandAsync(["observe_property", id, name], cancellationToken).ConfigureAwait(false);
    }

    private static JsonNode? ToNode(object? value) => value switch
    {
        null => null,
        JsonNode n => n,
        string s => JsonValue.Create(s),
        bool b => JsonValue.Create(b),
        int i => JsonValue.Create(i),
        long l => JsonValue.Create(l),
        double d => JsonValue.Create(d),
        _ => JsonValue.Create(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)),
    };

    private async Task SendAsync(JsonObject message, CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(message.ToJsonString() + "\n");
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            using var reader = new StreamReader(_stream, Encoding.UTF8, false, 1 << 16, leaveOpen: true);
            while (!_stop.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(_stop.Token).ConfigureAwait(false);
                if (line is null) break;
                if (line.Length > 0) Dispatch(line);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            // Cleared before anything hears of the disconnect, so IsConnected is already false then.
            Volatile.Write(ref _connected, false);
            foreach (var p in _pending.Values) p.TrySetException(new IOException("mpv closed the connection."));
            Disconnected?.Invoke();
        }
    }

    /// <summary>Handles one message from mpv. Internal so tests can feed captured lines.</summary>
    internal void Dispatch(string line)
    {
        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(line);
            root = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return;
        }

        if (root.TryGetProperty("request_id", out var rid) && rid.TryGetInt64(out var id) && !root.TryGetProperty("event", out _))
        {
            if (!_pending.TryGetValue(id, out var tcs)) return;
            var error = root.TryGetProperty("error", out var e) ? e.GetString() : "success";
            if (error == "success")
                tcs.TrySetResult(root.TryGetProperty("data", out var data) ? data : null);
            else
                tcs.TrySetException(new MpvCommandException(error ?? "error"));
            return;
        }

        if (!root.TryGetProperty("event", out var ev)) return;
        var name = ev.GetString() ?? string.Empty;
        if (name == "property-change" && root.TryGetProperty("name", out var prop))
        {
            JsonElement? value = root.TryGetProperty("data", out var d) && d.ValueKind != JsonValueKind.Null ? d : null;
            PropertyChanged?.Invoke(prop.GetString() ?? string.Empty, value);
            return;
        }
        EventReceived?.Invoke(name, root);
    }

    /// <summary>For tests: a client over an already connected socket.</summary>
    internal static MpvIpcClient FromSocket(Socket socket) => new(socket);

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        try { _socket.Shutdown(SocketShutdown.Both); }
        catch (SocketException) { }
        _socket.Dispose();
        try { await _reader.ConfigureAwait(false); }
        catch (Exception) { }
        await _stream.DisposeAsync().ConfigureAwait(false);
        _stop.Dispose();
        _writeLock.Dispose();
    }
}
