using System.Net.Http.Json;
using System.Text.Json;

namespace SearchCli;

internal sealed record HealthResponse(string Status, bool Ollama);

internal sealed record IndexResponse(string Status, int DocumentsIndexed, long TimeMs);

internal sealed record StatsResponse(int Documents, long IndexBuildTimeMs, int ThreadsUsed);

internal sealed record SearchResult(string DocId, double Score, string Snippet);

internal sealed record SearchResponse(List<SearchResult> Results, long TimeMs);

internal sealed record ErrorResponse(string? Error, string? Message);

/// <summary>The server answered with an error status; <see cref="Code"/> is the contract's error code, if any.</summary>
internal sealed class ServerErrorException : Exception
{
    public ServerErrorException(int statusCode, string? code, string message)
        : base(message)
    {
        StatusCode = statusCode;
        Code = code;
    }

    public int StatusCode { get; }

    public string? Code { get; }
}

/// <summary>The server could not be reached (connection refused, DNS failure, timeout).</summary>
internal sealed class ServerUnavailableException : Exception
{
    public ServerUnavailableException(string message)
        : base(message)
    {
    }
}

/// <summary>HTTP client for the search server's REST API.</summary>
internal sealed class SearchApiClient : IDisposable
{
    /// <summary>Index builds are synchronous on the server and may take a while on few threads.</summary>
    private static readonly TimeSpan _indexTimeout = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan _requestTimeout = TimeSpan.FromMinutes(2);

    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private readonly HttpClient _httpClient;

    public SearchApiClient(string serverUrl)
    {
        _httpClient = new HttpClient
        {
            BaseAddress = new Uri(serverUrl + "/"),
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    public Task<HealthResponse> HealthAsync()
    {
        return SendAsync<HealthResponse>(HttpMethod.Get, "api/health", body: null, _requestTimeout);
    }

    public Task<StatsResponse> StatsAsync()
    {
        return SendAsync<StatsResponse>(HttpMethod.Get, "api/stats", body: null, _requestTimeout);
    }

    public Task<IndexResponse> IndexAsync(int threads)
    {
        return SendAsync<IndexResponse>(HttpMethod.Post, "api/index", new { threads }, _indexTimeout);
    }

    public Task<SearchResponse> SearchAsync(string query)
    {
        return SendAsync<SearchResponse>(HttpMethod.Post, "api/search", new { query, mode = "keyword" }, _requestTimeout);
    }

    public void Dispose()
    {
        _httpClient.Dispose();
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, TimeSpan timeout)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: _jsonOptions);
        }

        using var cancellation = new CancellationTokenSource(timeout);
        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, cancellation.Token);
        }
        catch (HttpRequestException exception)
        {
            throw new ServerUnavailableException(exception.Message);
        }
        catch (OperationCanceledException)
        {
            throw new ServerUnavailableException($"no response within {timeout.TotalSeconds:0} s");
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                throw await ReadErrorAsync(response);
            }

            try
            {
                return await response.Content.ReadFromJsonAsync<T>(_jsonOptions)
                    ?? throw new ServerErrorException((int)response.StatusCode, null, "The server returned an empty response.");
            }
            catch (JsonException)
            {
                throw new ServerErrorException((int)response.StatusCode, null, "The server returned an unexpected response.");
            }
        }
    }

    private static async Task<ServerErrorException> ReadErrorAsync(HttpResponseMessage response)
    {
        var status = (int)response.StatusCode;
        try
        {
            var error = await response.Content.ReadFromJsonAsync<ErrorResponse>(_jsonOptions);
            if (error?.Error is not null)
            {
                return new ServerErrorException(status, error.Error, error.Message ?? error.Error);
            }
        }
        catch (JsonException)
        {
            // Not the contract's error format; fall through to the status code.
        }

        return new ServerErrorException(status, null, $"HTTP {status} {response.ReasonPhrase}");
    }
}
