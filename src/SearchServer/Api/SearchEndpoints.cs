using System.Diagnostics;
using SearchServer.Search;

namespace SearchServer.Api;

public static class SearchEndpoints
{
    public static IEndpointRouteBuilder MapSearchEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/search", SearchAsync);
        return endpoints;
    }

    /// <summary>Runs the shared <see cref="SearchPipeline"/> and returns all stages at once; <c>time_ms</c> covers both.</summary>
    private static async Task<IResult> SearchAsync(HttpRequest request, SearchPipeline pipeline, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();

        var (document, error) = await ApiErrors.ReadJsonObjectAsync(request, cancellationToken);
        if (document is null)
        {
            return (error ?? ApiErrors.BadRequest(ApiErrors.InvalidJson, "Invalid request body.")).ToResult();
        }

        string query;
        using (document)
        {
            if (!SearchPipeline.TryReadRequest(document.RootElement, out query, out var requestError))
            {
                return requestError.ToResult();
            }
        }

        if (!pipeline.TryGetIndex(out var index, out var indexError))
        {
            return indexError.ToResult();
        }

        var expansion = await pipeline.ExpandAsync(query, cancellationToken);
        var search = pipeline.Search(index, expansion);
        return Results.Json(new SearchResponse(search.Results, stopwatch.ElapsedMilliseconds));
    }
}

/// <summary>Response of <c>POST /api/search</c>.</summary>
public sealed record SearchResponse(IReadOnlyList<SearchResult> Results, long TimeMs);
