using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using SearchServer.Api;
using SearchServer.Indexing;

namespace SearchServer.Search;

/// <summary>Result of the keyword search stage; <see cref="TimeMs"/> covers this stage only.</summary>
public sealed record KeywordSearchResult(IReadOnlyList<SearchResult> Results, long TimeMs);

/// <summary>
/// The search pipeline shared by <c>POST /api/search</c> and <c>/ws/search</c>:
/// validate the request, take an index snapshot, expand the query, run the keyword search.
/// The transports only differ in how they report each stage. Thread-safe: no mutable state.
/// </summary>
public sealed class SearchPipeline
{
    public const string KeywordMode = "keyword";

    private readonly IndexService _indexService;
    private readonly QueryExpander _expander;
    private readonly KeywordSearcher _searcher;

    public SearchPipeline(IndexService indexService, QueryExpander expander, KeywordSearcher searcher)
    {
        _indexService = indexService;
        _expander = expander;
        _searcher = searcher;
    }

    /// <summary>
    /// Validates <c>{ "query": "...", "mode": "keyword" }</c> (mode optional) and returns the trimmed query.
    /// </summary>
    public static bool TryReadRequest(JsonElement root, out string query, [NotNullWhen(false)] out ApiError? error)
    {
        query = string.Empty;
        error = null;

        if (!root.TryGetProperty("query", out var queryElement) || queryElement.ValueKind == JsonValueKind.Null)
        {
            error = ApiErrors.BadRequest(ApiErrors.InvalidQuery, "query is required.");
            return false;
        }

        if (queryElement.ValueKind != JsonValueKind.String)
        {
            error = ApiErrors.BadRequest(ApiErrors.InvalidJson, "query must be a string.");
            return false;
        }

        query = queryElement.GetString()?.Trim() ?? string.Empty;
        if (query.Length == 0)
        {
            error = ApiErrors.BadRequest(ApiErrors.InvalidQuery, "Query must not be empty.");
            return false;
        }

        if (root.TryGetProperty("mode", out var modeElement) && modeElement.ValueKind != JsonValueKind.Null)
        {
            if (modeElement.ValueKind != JsonValueKind.String)
            {
                error = ApiErrors.BadRequest(ApiErrors.InvalidJson, "mode must be a string.");
                return false;
            }

            if (modeElement.GetString() != KeywordMode)
            {
                error = ApiErrors.BadRequest(ApiErrors.InvalidMode, $"Only mode \"{KeywordMode}\" is supported.");
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Takes one snapshot of the current index for the whole request, so that a rebuild finishing
    /// mid-request cannot mix two indexes. Fails with 409 <c>index_not_built</c> before the first build.
    /// </summary>
    public bool TryGetIndex([NotNullWhen(true)] out InvertedIndex? index, [NotNullWhen(false)] out ApiError? error)
    {
        index = _indexService.Current;
        if (index is null)
        {
            error = new ApiError(
                StatusCodes.Status409Conflict,
                ApiErrors.IndexNotBuilt,
                _indexService.IsBuilding
                    ? "The index is being built right now. Try again in a few seconds."
                    : "The index has not been built yet. Build it with POST /api/index.");
            return false;
        }

        error = null;
        return true;
    }

    public Task<QueryExpansion> ExpandAsync(string query, CancellationToken cancellationToken)
    {
        return _expander.ExpandAsync(query, cancellationToken);
    }

    public KeywordSearchResult Search(InvertedIndex index, QueryExpansion expansion)
    {
        var stopwatch = Stopwatch.StartNew();
        var results = _searcher.Search(index, expansion.OriginalTerms, expansion.ExpandedTerms);
        return new KeywordSearchResult(results, stopwatch.ElapsedMilliseconds);
    }
}
