using System.Diagnostics;
using System.Text.Json;
using SearchServer.Indexing;
using SearchServer.Search;

namespace SearchServer.Api;

public static class SearchEndpoints
{
    public const string KeywordMode = "keyword";

    public static IEndpointRouteBuilder MapSearchEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/search", SearchAsync);
        return endpoints;
    }

    /// <summary>Same pipeline as the WebSocket: query expansion, then keyword search. <c>time_ms</c> covers both.</summary>
    private static async Task<IResult> SearchAsync(
        HttpRequest request,
        IndexService indexService,
        QueryExpander expander,
        KeywordSearcher searcher,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();

        var (document, error) = await ApiErrors.ReadJsonObjectAsync(request, cancellationToken);
        if (document is null)
        {
            return error ?? ApiErrors.Create(StatusCodes.Status400BadRequest, ApiErrors.InvalidJson, "Invalid request body.");
        }

        string query;
        using (document)
        {
            if (!TryReadRequest(document.RootElement, out query, out var requestError))
            {
                return requestError;
            }
        }

        // Take one snapshot: a rebuild that finishes mid-request must not mix two indexes.
        var index = indexService.Current;
        if (index is null)
        {
            return ApiErrors.Create(
                StatusCodes.Status409Conflict,
                ApiErrors.IndexNotBuilt,
                "The index has not been built yet. Call POST /api/index first.");
        }

        var expansion = await expander.ExpandAsync(query, cancellationToken);
        var results = searcher.Search(index, expansion.OriginalTerms, expansion.ExpandedTerms);
        return Results.Json(new SearchResponse(results, stopwatch.ElapsedMilliseconds));
    }

    private static bool TryReadRequest(JsonElement root, out string query, out IResult error)
    {
        query = string.Empty;
        error = Results.Empty;

        if (!root.TryGetProperty("query", out var queryElement) || queryElement.ValueKind == JsonValueKind.Null)
        {
            error = ApiErrors.Create(StatusCodes.Status400BadRequest, ApiErrors.InvalidQuery, "query is required.");
            return false;
        }

        if (queryElement.ValueKind != JsonValueKind.String)
        {
            error = ApiErrors.Create(StatusCodes.Status400BadRequest, ApiErrors.InvalidJson, "query must be a string.");
            return false;
        }

        query = queryElement.GetString()?.Trim() ?? string.Empty;
        if (query.Length == 0)
        {
            error = ApiErrors.Create(StatusCodes.Status400BadRequest, ApiErrors.InvalidQuery, "Query must not be empty.");
            return false;
        }

        if (root.TryGetProperty("mode", out var modeElement) && modeElement.ValueKind != JsonValueKind.Null)
        {
            if (modeElement.ValueKind != JsonValueKind.String)
            {
                error = ApiErrors.Create(StatusCodes.Status400BadRequest, ApiErrors.InvalidJson, "mode must be a string.");
                return false;
            }

            if (modeElement.GetString() != KeywordMode)
            {
                error = ApiErrors.Create(StatusCodes.Status400BadRequest, ApiErrors.InvalidMode, $"Only mode \"{KeywordMode}\" is supported.");
                return false;
            }
        }

        return true;
    }
}

/// <summary>Response of <c>POST /api/search</c>.</summary>
public sealed record SearchResponse(IReadOnlyList<SearchResult> Results, long TimeMs);
