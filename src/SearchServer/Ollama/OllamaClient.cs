using System.Text.Json;
using System.Text.Json.Serialization;

namespace SearchServer.Ollama;

/// <summary>
/// Client for the Ollama HTTP API. Registered as a singleton and owns the application's single
/// <see cref="HttpClient"/> for Ollama (pooled connections, recycled periodically to pick up DNS changes).
/// Thread-safe: no mutable state; <see cref="HttpClient"/> supports concurrent requests.
/// Never throws because Ollama is down, slow or returns garbage — callers get <c>false</c> / <c>null</c>.
/// Only cancellation of the caller's own token is propagated.
/// </summary>
/// <remarks>
/// When Ollama cannot be reached at all (connection or DNS error — with the container stopped, Docker DNS
/// takes seconds to fail), generate calls are skipped for <see cref="_unavailableCooldown"/>, so searches
/// do not pay that delay every time. <c>_skipUntilMs</c> (<see cref="Environment.TickCount64"/>) is read and
/// written with <see cref="Volatile"/>; a lost update only shifts the end of the cool-down slightly.
/// A timeout does not trigger the cool-down: a busy Ollama is still up.
/// </remarks>
public sealed class OllamaClient : IDisposable
{
    private static readonly TimeSpan _pingTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan _connectTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan _unavailableCooldown = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan _warmUpTimeout = TimeSpan.FromMinutes(2);

    /// <summary>How long Ollama keeps the model in memory after a request.</summary>
    private const string KeepAlive = "1h";

    /// <summary>Fixed sampling seed; with temperature 0 the same query gets the same expansion.</summary>
    private const int GenerateSeed = 42;

    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly OllamaOptions _options;
    private readonly ILogger<OllamaClient> _logger;
    private readonly HttpClient _httpClient;

    private long _skipUntilMs;

    public OllamaClient(OllamaOptions options, ILogger<OllamaClient> logger)
    {
        _options = options;
        _logger = logger;

        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = _connectTimeout,
        };

        // Per-request timeouts are applied with cancellation tokens.
        _httpClient = new HttpClient(handler) { BaseAddress = options.BaseUrl, Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>Returns <c>true</c> if Ollama answers <c>GET /api/version</c> within the ping timeout.</summary>
    public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_pingTimeout);

        try
        {
            using var response = await _httpClient.GetAsync("api/version", timeout.Token);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>
    /// Calls <c>POST /api/generate</c> (<c>stream: false</c>, <c>format: json</c>) and returns the model's
    /// <c>response</c> text, or <c>null</c> if Ollama is unavailable, exceeds the timeout or answers with an error.
    /// </summary>
    public async Task<string?> GenerateJsonAsync(string prompt, CancellationToken cancellationToken)
    {
        if (Environment.TickCount64 < Volatile.Read(ref _skipUntilMs))
        {
            return null;
        }

        var request = new GenerateRequest(
            _options.Model,
            prompt,
            Stream: false,
            Format: "json",
            new GenerateOptions(Temperature: 0, Seed: GenerateSeed, NumPredict: 128),
            KeepAlive);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.GenerateTimeout);

        try
        {
            using var response = await _httpClient.PostAsJsonAsync("api/generate", request, _jsonOptions, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Ollama generate returned HTTP {StatusCode}", (int)response.StatusCode);
                return null;
            }

            var body = await response.Content.ReadFromJsonAsync<GenerateResponse>(_jsonOptions, timeout.Token);
            return body?.Response;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            _logger.LogWarning("Ollama generate timed out after {Timeout}", _options.GenerateTimeout);
            return null;
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Neither our token nor the timeout fired: the handler's connect timeout did.
            MarkUnreachable(exception.Message);
            return null;
        }
        catch (HttpRequestException exception) when (exception.StatusCode is null)
        {
            // No HTTP response at all (connection refused, DNS failure).
            MarkUnreachable(exception.Message);
            return null;
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or NotSupportedException)
        {
            _logger.LogWarning("Ollama generate failed: {Error}", exception.Message);
            return null;
        }
    }

    /// <summary>Loads the model into memory (a generate request without a prompt) so the first search is not slow.</summary>
    public async Task<bool> WarmUpAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_warmUpTimeout);

        try
        {
            var request = new GenerateRequest(_options.Model, Prompt: null, Stream: false, Format: null, Options: null, KeepAlive);
            using var response = await _httpClient.PostAsJsonAsync("api/generate", request, _jsonOptions, timeout.Token);
            return response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        _httpClient.Dispose();
    }

    private void MarkUnreachable(string error)
    {
        Volatile.Write(ref _skipUntilMs, Environment.TickCount64 + (long)_unavailableCooldown.TotalMilliseconds);
        _logger.LogWarning("Ollama is unreachable ({Error}); skipping query expansion for {Cooldown}", error, _unavailableCooldown);
    }

    private sealed record GenerateRequest(
        string Model,
        string? Prompt,
        bool Stream,
        string? Format,
        GenerateOptions? Options,
        string KeepAlive);

    private sealed record GenerateOptions(double Temperature, int Seed, int NumPredict);

    private sealed record GenerateResponse(string? Response);
}
