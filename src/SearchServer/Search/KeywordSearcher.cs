using System.Text;
using SearchServer.Indexing;

namespace SearchServer.Search;

/// <summary>One search hit as defined by the API contract.</summary>
public sealed record SearchResult(string DocId, double Score, string Snippet);

/// <summary>
/// TF-IDF ranking over an <see cref="InvertedIndex"/>:
/// <c>score(d) = Σ weight(t) · tf(t, d) / |d| · ln(1 + N / df(t))</c>, where the weight is
/// <see cref="OriginalTermWeight"/> for the user's terms and <see cref="GetExpandedTermWeight"/> for LLM terms.
/// Scores are divided by the best one, so the top hit has 1.0 and all scores are in [0, 1].
/// </summary>
/// <remarks>
/// Thread-safe: no instance state. Reads only a published (no longer modified) index, so any number
/// of searches can run in parallel, including during a rebuild (which works on a separate index).
/// </remarks>
public sealed class KeywordSearcher
{
    public const int MaxResults = 10;
    public const double OriginalTermWeight = 1.0;
    public const double ExpandedTermWeight = 0.5;

    /// <summary>Characters of context on each side of the first matched word.</summary>
    private const int SnippetContext = 80;

    private readonly ILogger<KeywordSearcher> _logger;

    public KeywordSearcher(ILogger<KeywordSearcher> logger)
    {
        _logger = logger;
    }

    public List<SearchResult> Search(InvertedIndex index, IReadOnlyList<string> originalTerms, IReadOnlyList<string> expandedTerms)
    {
        var documentCount = index.DocumentCount;
        if (documentCount == 0)
        {
            return [];
        }

        var scores = new double[documentCount];
        var matchedTerms = new List<string>();
        AddScores(index, originalTerms, OriginalTermWeight, scores, matchedTerms);
        var matchedOriginalCount = matchedTerms.Count;
        AddScores(index, expandedTerms, GetExpandedTermWeight(originalTerms.Count, expandedTerms.Count), scores, matchedTerms);
        if (matchedTerms.Count == 0)
        {
            return [];
        }

        var top = SelectTop(scores, MaxResults);
        if (top.Count == 0)
        {
            return [];
        }

        var best = scores[top[0]];
        var results = new List<SearchResult>(top.Count);
        foreach (var documentIndex in top)
        {
            results.Add(new SearchResult(
                index.DocumentIds[documentIndex],
                Math.Round(scores[documentIndex] / best, 4),
                BuildSnippet(index, documentIndex, matchedTerms, matchedOriginalCount)));
        }

        return results;
    }

    /// <summary>
    /// <see cref="ExpandedTermWeight"/> per term, reduced when the LLM returns more terms than the query has,
    /// so that all expanded terms together weigh at most half of the original ones: expansion adds recall
    /// but cannot outrank documents that match what the user actually typed.
    /// </summary>
    public static double GetExpandedTermWeight(int originalCount, int expandedCount)
    {
        if (originalCount == 0 || expandedCount <= originalCount)
        {
            return ExpandedTermWeight;
        }

        return ExpandedTermWeight * originalCount / expandedCount;
    }

    private static void AddScores(
        InvertedIndex index,
        IReadOnlyList<string> terms,
        double weight,
        double[] scores,
        List<string> matchedTerms)
    {
        var lengths = index.DocumentLengths;
        foreach (var term in terms)
        {
            if (matchedTerms.Contains(term) || !index.Terms.TryGetValue(term, out var postings) || postings.Count == 0)
            {
                continue;
            }

            matchedTerms.Add(term);
            var idf = Math.Log(1.0 + ((double)index.DocumentCount / postings.Count));
            foreach (var posting in postings)
            {
                scores[posting.DocumentIndex] += weight * idf * posting.Frequency / lengths[posting.DocumentIndex];
            }
        }
    }

    /// <summary>Indices of the <paramref name="count"/> highest positive scores, best first; ties by document order (doc_id).</summary>
    private static List<int> SelectTop(double[] scores, int count)
    {
        var top = new List<int>(count + 1);
        for (var i = 0; i < scores.Length; i++)
        {
            var score = scores[i];
            if (score <= 0 || (top.Count == count && score <= scores[top[^1]]))
            {
                continue;
            }

            var position = top.Count;
            while (position > 0 && scores[top[position - 1]] < score)
            {
                position--;
            }

            top.Insert(position, i);
            if (top.Count > count)
            {
                top.RemoveAt(count);
            }
        }

        return top;
    }

    /// <summary>
    /// A one-line fragment around the first occurrence (as a whole word, any case) of a matched term,
    /// trimmed to word boundaries and marked with "..." where text was cut. The user's own terms are
    /// looked for first; the expanded ones only if the document contains none of them.
    /// </summary>
    private string BuildSnippet(InvertedIndex index, int documentIndex, List<string> terms, int originalCount)
    {
        string text;
        try
        {
            text = File.ReadAllText(Path.Combine(index.DatasetPath, index.DocumentIds[documentIndex]));
        }
        catch (IOException exception)
        {
            _logger.LogWarning("Cannot read document {DocId} for snippet: {Error}", index.DocumentIds[documentIndex], exception.Message);
            return string.Empty;
        }

        var (matchStart, matchLength) = FindFirstMatch(text, terms[..originalCount]);
        if (matchStart < 0)
        {
            (matchStart, matchLength) = FindFirstMatch(text, terms[originalCount..]);
        }

        if (matchStart < 0)
        {
            (matchStart, matchLength) = (0, 0);
        }

        var start = Math.Max(0, matchStart - SnippetContext);
        var end = Math.Min(text.Length, matchStart + matchLength + SnippetContext);

        if (start > 0)
        {
            var space = text.IndexOfAny([' ', '\n'], start);
            start = space >= 0 && space < matchStart ? space + 1 : start;
        }

        if (end < text.Length)
        {
            var space = text.LastIndexOfAny([' ', '\n'], end - 1, end - (matchStart + matchLength));
            end = space > matchStart ? space : end;
        }

        var builder = new StringBuilder(end - start + 6);
        if (start > 0)
        {
            builder.Append("...");
        }

        var previousSpace = false;
        for (var i = start; i < end; i++)
        {
            var c = char.IsWhiteSpace(text[i]) ? ' ' : text[i];
            if (c == ' ' && previousSpace)
            {
                continue;
            }

            builder.Append(c);
            previousSpace = c == ' ';
        }

        if (end < text.Length)
        {
            builder.Append("...");
        }

        return builder.ToString().Trim();
    }

    private static (int Start, int Length) FindFirstMatch(string text, List<string> terms)
    {
        var i = 0;
        while (i < text.Length)
        {
            if (!Tokenizer.IsLatinLetter(text[i]))
            {
                i++;
                continue;
            }

            var start = i;
            while (i < text.Length && Tokenizer.IsLatinLetter(text[i]))
            {
                i++;
            }

            var length = i - start;
            foreach (var term in terms)
            {
                if (term.Length == length && text.AsSpan(start, length).Equals(term, StringComparison.OrdinalIgnoreCase))
                {
                    return (start, length);
                }
            }
        }

        return (-1, 0);
    }
}
