using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using SearchServer.Search;

using HttpJsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace SearchServer.Api;

/// <summary>A server → client WebSocket message: <c>{ "stage": "...", "data": { ... } }</c> (no <c>data</c> for <c>done</c>).</summary>
public sealed record StageMessage(string Stage, object? Data = null);

public sealed record QueryExpansionData(string Original, IReadOnlyList<string> ExpandedTerms);

public sealed record KeywordSearchData(IReadOnlyList<SearchResult> Results, long TimeMs);

/// <summary>
/// <c>/ws/search</c>: runs the same <see cref="SearchPipeline"/> as <c>POST /api/search</c>, sending each stage
/// as soon as it completes (<c>query_expansion</c>, <c>keyword_search</c>, <c>done</c>). Request errors are sent
/// as a <c>stage: "error"</c> message and the connection stays open; queries in one connection are processed
/// one after another.
/// </summary>
/// <remarks>
/// Thread-safe singleton: per-connection state lives in <see cref="Connection"/>. Each connection has one loop
/// that receives and processes messages. Sends go through the connection's send lock, because on server shutdown
/// a close frame is sent from another thread while the loop may be sending (a socket allows only one send at a time).
/// The receive is never cancelled on shutdown — cancelling it would abort the socket without a close handshake.
/// A client that disappears (abort, reset) ends its loop quietly; it is not an error.
/// </remarks>
public sealed class SearchWebSocketHandler
{
    public const string StageQueryExpansion = "query_expansion";
    public const string StageKeywordSearch = "keyword_search";
    public const string StageDone = "done";
    public const string StageError = "error";

    /// <summary>Larger messages are rejected with <c>invalid_json</c> (the connection stays open).</summary>
    private const int MaxMessageBytes = 16 * 1024;

    private const int ReceiveBufferBytes = 4 * 1024;

    private readonly SearchPipeline _pipeline;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ILogger<SearchWebSocketHandler> _logger;
    private readonly JsonSerializerOptions _jsonOptions;

    public SearchWebSocketHandler(
        SearchPipeline pipeline,
        IOptions<HttpJsonOptions> httpJsonOptions,
        IHostApplicationLifetime lifetime,
        ILogger<SearchWebSocketHandler> logger)
    {
        _pipeline = pipeline;
        _lifetime = lifetime;
        _logger = logger;

        // Same snake_case settings as REST, so "results" is serialized identically; omit "data" for "done".
        _jsonOptions = new JsonSerializerOptions(httpJsonOptions.Value.SerializerOptions)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };
    }

    public async Task HandleAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            var error = ApiErrors.BadRequest(ApiErrors.WebSocketRequired, "This endpoint accepts WebSocket connections only.");
            await error.ToResult().ExecuteAsync(context);
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        using var connection = new Connection(socket, _jsonOptions);

        // On shutdown, start the close handshake; the client's reply ends the receive loop normally.
        using var shutdown = _lifetime.ApplicationStopping.Register(
            () => _ = CloseQuietlyAsync(connection, WebSocketCloseStatus.EndpointUnavailable, "Server is shutting down."));

        try
        {
            await RunAsync(connection, context.RequestAborted);
        }
        catch (Exception exception) when (IsDisconnect(exception))
        {
            _logger.LogDebug("WebSocket client {Connection} disconnected: {Error}", context.Connection.Id, exception.Message);
        }
    }

    private async Task RunAsync(Connection connection, CancellationToken cancellationToken)
    {
        var buffer = new byte[ReceiveBufferBytes];
        using var message = new MemoryStream();

        while (connection.Socket.State == WebSocketState.Open)
        {
            var (type, tooLarge) = await ReceiveMessageAsync(connection.Socket, buffer, message, cancellationToken);
            if (type == WebSocketMessageType.Close)
            {
                // Client-initiated close: answer it. After our own close (shutdown) the state is already Closed.
                if (connection.Socket.State == WebSocketState.CloseReceived)
                {
                    await CloseQuietlyAsync(connection, WebSocketCloseStatus.NormalClosure, null);
                }

                return;
            }

            if (tooLarge)
            {
                await connection.SendErrorAsync(ApiErrors.BadRequest(ApiErrors.InvalidJson, $"Message exceeds {MaxMessageBytes} bytes."), cancellationToken);
                continue;
            }

            if (type != WebSocketMessageType.Text)
            {
                await connection.SendErrorAsync(ApiErrors.BadRequest(ApiErrors.InvalidJson, "Only text messages are supported."), cancellationToken);
                continue;
            }

            try
            {
                await ProcessQueryAsync(connection, message.GetBuffer().AsMemory(0, (int)message.Length), cancellationToken);
            }
            catch (Exception exception) when (!IsDisconnect(exception))
            {
                _logger.LogError(exception, "WebSocket search failed");
                await connection.SendErrorAsync(ApiErrors.Internal(), cancellationToken);
            }
        }
    }

    /// <summary>One query: validation errors first (before any stage), then the stages in contract order.</summary>
    private async Task ProcessQueryAsync(Connection connection, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)
    {
        var (document, parseError) = ApiErrors.ParseJsonObject(payload);
        if (document is null)
        {
            await connection.SendErrorAsync(parseError ?? ApiErrors.BadRequest(ApiErrors.InvalidJson, "Invalid message."), cancellationToken);
            return;
        }

        string query;
        using (document)
        {
            if (!SearchPipeline.TryReadRequest(document.RootElement, out query, out var requestError))
            {
                await connection.SendErrorAsync(requestError, cancellationToken);
                return;
            }
        }

        if (!_pipeline.TryGetIndex(out var index, out var indexError))
        {
            await connection.SendErrorAsync(indexError, cancellationToken);
            return;
        }

        var expansion = await _pipeline.ExpandAsync(query, cancellationToken);
        await connection.SendAsync(
            new StageMessage(StageQueryExpansion, new QueryExpansionData(expansion.Original, expansion.ExpandedTerms)),
            cancellationToken);

        var search = _pipeline.Search(index, expansion);
        await connection.SendAsync(
            new StageMessage(StageKeywordSearch, new KeywordSearchData(search.Results, search.TimeMs)),
            cancellationToken);

        await connection.SendAsync(new StageMessage(StageDone), cancellationToken);
    }

    /// <summary>
    /// Reads one complete message into <paramref name="message"/>. If it grows past <see cref="MaxMessageBytes"/>,
    /// the rest is read and discarded and <c>TooLarge</c> is returned.
    /// </summary>
    private static async Task<(WebSocketMessageType Type, bool TooLarge)> ReceiveMessageAsync(
        WebSocket socket,
        byte[] buffer,
        MemoryStream message,
        CancellationToken cancellationToken)
    {
        message.SetLength(0);
        var tooLarge = false;
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer.AsMemory(), cancellationToken);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return (WebSocketMessageType.Close, false);
            }

            if (!tooLarge && message.Length + result.Count > MaxMessageBytes)
            {
                tooLarge = true;
                message.SetLength(0);
            }

            if (!tooLarge)
            {
                message.Write(buffer, 0, result.Count);
            }

            if (result.EndOfMessage)
            {
                return (result.MessageType, tooLarge);
            }
        }
    }

    private async Task CloseQuietlyAsync(Connection connection, WebSocketCloseStatus status, string? description)
    {
        try
        {
            await connection.CloseAsync(status, description);
        }
        catch (Exception exception) when (IsDisconnect(exception))
        {
            _logger.LogDebug("WebSocket close handshake not completed: {Error}", exception.Message);
        }
    }

    /// <summary>Exceptions that mean the peer is gone or the server is stopping — expected, not errors.</summary>
    private static bool IsDisconnect(Exception exception)
    {
        return exception is WebSocketException or OperationCanceledException or IOException or ObjectDisposedException;
    }

    /// <summary>
    /// One client connection. <c>_sendLock</c> serializes everything written to the socket (stage messages and
    /// the close frame), since a WebSocket allows only one outstanding send.
    /// </summary>
    private sealed class Connection : IDisposable
    {
        private static readonly TimeSpan _closeTimeout = TimeSpan.FromSeconds(2);

        private readonly JsonSerializerOptions _jsonOptions;
        private readonly SemaphoreSlim _sendLock = new(1, 1);

        public Connection(WebSocket socket, JsonSerializerOptions jsonOptions)
        {
            Socket = socket;
            _jsonOptions = jsonOptions;
        }

        public WebSocket Socket { get; }

        public Task SendErrorAsync(ApiError error, CancellationToken cancellationToken)
        {
            return SendAsync(new StageMessage(StageError, error.ToResponse()), cancellationToken);
        }

        public async Task SendAsync(StageMessage message, CancellationToken cancellationToken)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(message, _jsonOptions);
            await _sendLock.WaitAsync(cancellationToken);
            try
            {
                await Socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, cancellationToken);
            }
            finally
            {
                _sendLock.Release();
            }
        }

        /// <summary>Sends a close frame if the socket is still open or the client's close is unanswered.</summary>
        public async Task CloseAsync(WebSocketCloseStatus status, string? description)
        {
            using var timeout = new CancellationTokenSource(_closeTimeout);
            await _sendLock.WaitAsync(timeout.Token);
            try
            {
                if (Socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    await Socket.CloseOutputAsync(status, description, timeout.Token);
                }
            }
            finally
            {
                _sendLock.Release();
            }
        }

        public void Dispose()
        {
            _sendLock.Dispose();
        }
    }
}
