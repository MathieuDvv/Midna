using System;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Midna;

// Keep GlazeWM's frequent read-only queries on one local connection. The caller retains the CLI fallback.
internal sealed class GlazeQueries
{
    private static readonly Uri Endpoint = new("ws://127.0.0.1:6123");
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly CancellationTokenSource lifetime = new();
    private ClientWebSocket? connection;
    private byte[]? buffer;
    private long retryAt;

    internal async Task<string?> Read(string[] arguments, CancellationToken cancellation)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellation, lifetime.Token);
        await gate.WaitAsync(request.Token).ConfigureAwait(false);
        try
        {
            if (Environment.TickCount64 < retryAt) return null;
            request.CancelAfter(TimeSpan.FromMilliseconds(850));
            if (connection?.State != WebSocketState.Open)
            {
                connection?.Dispose();
                connection = new ClientWebSocket();
                connection.Options.Proxy = null;
                await connection.ConnectAsync(Endpoint, request.Token).ConfigureAwait(false);
            }
            string query = string.Join(' ', arguments);
            await connection.SendAsync(Encoding.UTF8.GetBytes(query).AsMemory(), WebSocketMessageType.Text, true,
                request.Token).ConfigureAwait(false);
            using var response = new MemoryStream();
            buffer ??= new byte[8192];
            ValueWebSocketReceiveResult part;
            do
            {
                part = await connection.ReceiveAsync(buffer.AsMemory(), request.Token).ConfigureAwait(false);
                if (part.MessageType != WebSocketMessageType.Text || response.Length + part.Count > 4 * 1024 * 1024)
                    throw new InvalidDataException("Invalid GlazeWM query response.");
                response.Write(buffer, 0, part.Count);
            }
            while (!part.EndOfMessage);
            using var json = JsonDocument.Parse(response.GetBuffer().AsMemory(0, (int)response.Length));
            if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("success", out var success) ||
                success.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new JsonException();
            return json.RootElement.GetRawText();
        }
        catch (Exception error) when (error is IOException or WebSocketException or JsonException or OperationCanceledException)
        {
            connection?.Dispose();
            connection = null;
            cancellation.ThrowIfCancellationRequested();
            lifetime.Token.ThrowIfCancellationRequested();
            retryAt = Environment.TickCount64 + 15_000;
            return null;
        }
        finally { gate.Release(); }
    }

    internal async Task Stop()
    {
        lifetime.Cancel();
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            connection?.Dispose();
            connection = null;
        }
        finally { gate.Release(); }
    }
}
