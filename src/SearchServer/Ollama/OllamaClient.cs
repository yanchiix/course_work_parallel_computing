namespace SearchServer.Ollama;

/// <summary>
/// HTTP client for the Ollama service.
/// Thread-safe: holds no mutable state, <see cref="HttpClient"/> supports concurrent requests.
/// </summary>
public sealed class OllamaClient
{
    private static readonly TimeSpan _pingTimeout = TimeSpan.FromSeconds(2);

    private readonly HttpClient _httpClient;

    public OllamaClient(HttpClient httpClient)
    {
        _httpClient = httpClient;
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
}
