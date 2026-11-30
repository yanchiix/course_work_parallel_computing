using System.Text.Json;
using SearchServer.Indexing;

namespace SearchServer.Api;

public static class IndexEndpoints
{
    public static IEndpointRouteBuilder MapIndexEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/index", BuildIndexAsync);
        endpoints.MapGet("/api/stats", GetStats);
        return endpoints;
    }

    private static async Task<IResult> BuildIndexAsync(HttpRequest request, IndexService indexService, CancellationToken cancellationToken)
    {
        var (document, error) = await ApiErrors.ReadJsonObjectAsync(request, cancellationToken);
        if (document is null)
        {
            return error ?? ApiErrors.Create(StatusCodes.Status400BadRequest, ApiErrors.InvalidJson, "Invalid request body.");
        }

        int threads;
        using (document)
        {
            if (!TryReadThreads(document.RootElement, out threads, out var threadsError))
            {
                return threadsError;
            }
        }

        try
        {
            // Synchronous by contract: the response is sent once the build has finished.
            var index = indexService.Build(threads);
            return Results.Json(new IndexResponse("ok", index.DocumentCount, index.BuildTimeMs));
        }
        catch (IndexBuildInProgressException exception)
        {
            return ApiErrors.Create(StatusCodes.Status409Conflict, ApiErrors.IndexBuildInProgress, exception.Message);
        }
    }

    private static StatsResponse GetStats(IndexService indexService)
    {
        var index = indexService.Current;
        return index is null
            ? new StatsResponse(0, 0, 0)
            : new StatsResponse(index.DocumentCount, index.BuildTimeMs, index.ThreadsUsed);
    }

    private static bool TryReadThreads(JsonElement root, out int threads, out IResult error)
    {
        threads = 0;
        error = Results.Empty;

        if (!root.TryGetProperty("threads", out var element) || element.ValueKind == JsonValueKind.Null)
        {
            error = ApiErrors.Create(StatusCodes.Status400BadRequest, ApiErrors.InvalidThreads, "threads is required.");
            return false;
        }

        if (element.ValueKind != JsonValueKind.Number)
        {
            error = ApiErrors.Create(StatusCodes.Status400BadRequest, ApiErrors.InvalidJson, "threads must be a number.");
            return false;
        }

        if (!element.TryGetInt32(out threads) || threads < IndexService.MinThreads || threads > IndexService.MaxThreads)
        {
            error = ApiErrors.Create(
                StatusCodes.Status400BadRequest,
                ApiErrors.InvalidThreads,
                $"threads must be an integer from {IndexService.MinThreads} to {IndexService.MaxThreads}.");
            return false;
        }

        return true;
    }
}

/// <summary>Response of <c>POST /api/index</c>.</summary>
public sealed record IndexResponse(string Status, int DocumentsIndexed, long TimeMs);

/// <summary>Response of <c>GET /api/stats</c>; all zeros before the first build.</summary>
public sealed record StatsResponse(int Documents, long IndexBuildTimeMs, int ThreadsUsed);
