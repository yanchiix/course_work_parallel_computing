using System.Text.Json;
using SearchServer.Indexing;
using SearchServer.Ollama;

namespace SearchServer.Search;

/// <summary>Query terms: the user's own (after tokenization) and the extra ones suggested by the LLM.</summary>
public sealed record QueryExpansion(string Original, IReadOnlyList<string> OriginalTerms, IReadOnlyList<string> ExpandedTerms);

/// <summary>
/// Asks Ollama for synonyms and related keywords of a query. The answer goes through the same
/// <see cref="Tokenizer"/> as the index; duplicates and the query's own terms are removed.
/// Any Ollama failure (down, timeout, invalid JSON) yields an empty expansion. Thread-safe (stateless).
/// </summary>
public sealed class QueryExpander
{
    public const int MaxExpandedTerms = 10;

    /// <summary>Longer queries are cut before they go into the prompt.</summary>
    private const int MaxPromptQueryLength = 200;

    private readonly OllamaClient _ollama;
    private readonly ILogger<QueryExpander> _logger;

    public QueryExpander(OllamaClient ollama, ILogger<QueryExpander> logger)
    {
        _ollama = ollama;
        _logger = logger;
    }

    public async Task<QueryExpansion> ExpandAsync(string query, CancellationToken cancellationToken)
    {
        var originalTerms = Distinct(Tokenizer.Tokenize(query));

        var response = await _ollama.GenerateJsonAsync(BuildPrompt(query), cancellationToken);
        var expandedTerms = new List<string>();
        foreach (var word in ParseWords(response))
        {
            foreach (var term in Tokenizer.Tokenize(word))
            {
                if (expandedTerms.Count < MaxExpandedTerms && !originalTerms.Contains(term) && !expandedTerms.Contains(term))
                {
                    expandedTerms.Add(term);
                }
            }
        }

        _logger.LogInformation(
            "Query expansion for \"{Query}\": [{OriginalTerms}] + [{ExpandedTerms}]",
            query,
            string.Join(", ", originalTerms),
            string.Join(", ", expandedTerms));
        return new QueryExpansion(query, originalTerms, expandedTerms);
    }

    public static string BuildPrompt(string query)
    {
        var cleaned = query.Length > MaxPromptQueryLength ? query[..MaxPromptQueryLength] : query;
        cleaned = cleaned.Replace('"', '\'').Replace('\r', ' ').Replace('\n', ' ').Trim();

        return $$"""
            You expand queries for an English full-text search engine.
            Query: "{{cleaned}}"
            List up to 8 English synonyms and closely related keywords that a relevant document might use instead of the query words.
            Rules: every item is exactly one lowercase English word in its base form (singular noun, infinitive verb);
            no phrases, no explanations; do not repeat the query words.
            Answer with JSON only, in this format: {"terms": ["word1", "word2"]}
            """;
    }

    /// <summary>
    /// Extracts strings from the model's JSON: a top-level array, or the first array property of an object
    /// (models do not always keep the requested key). Returns nothing for anything else.
    /// </summary>
    private List<string> ParseWords(string? response)
    {
        var words = new List<string>();
        if (string.IsNullOrWhiteSpace(response))
        {
            return words;
        }

        try
        {
            using var document = JsonDocument.Parse(response);
            var root = document.RootElement;
            JsonElement? array = root.ValueKind == JsonValueKind.Array ? root : null;
            if (array is null && root.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in root.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.Array)
                    {
                        array = property.Value;
                        break;
                    }
                }
            }

            if (array is { } items)
            {
                foreach (var item in items.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String && item.GetString() is { } word)
                    {
                        words.Add(word);
                    }
                }
            }
        }
        catch (JsonException exception)
        {
            _logger.LogWarning("Ollama returned invalid JSON for query expansion: {Error}", exception.Message);
        }

        return words;
    }

    private static List<string> Distinct(List<string> terms)
    {
        var result = new List<string>(terms.Count);
        foreach (var term in terms)
        {
            if (!result.Contains(term))
            {
                result.Add(term);
            }
        }

        return result;
    }
}
