using System.Globalization;
using System.Text;

namespace SearchCli;

/// <summary>Formats server responses for the terminal (plain ASCII, so it looks the same in every console).</summary>
internal static class Printer
{
    private const int SnippetWidth = 96;
    private const string SnippetIndent = "      ";

    public static void PrintSearch(TextWriter output, string query, SearchResponse response)
    {
        output.WriteLine($"Search: \"{query}\"");
        if (response.Results.Count == 0)
        {
            output.WriteLine($"No results ({response.TimeMs} ms).");
            return;
        }

        output.WriteLine($"{response.Results.Count} result(s) in {response.TimeMs} ms");
        output.WriteLine();
        for (var i = 0; i < response.Results.Count; i++)
        {
            var result = response.Results[i];
            output.WriteLine($"{i + 1,3}. {result.DocId}   score {result.Score.ToString("0.0000", CultureInfo.InvariantCulture)}");
            foreach (var line in Wrap(result.Snippet, SnippetWidth))
            {
                output.WriteLine(SnippetIndent + line);
            }

            output.WriteLine();
        }
    }

    public static void PrintIndex(TextWriter output, int threads, IndexResponse response)
    {
        output.WriteLine($"Index built: {response.DocumentsIndexed:N0} documents in {response.TimeMs:N0} ms ({threads} thread(s)).");
    }

    public static void PrintStats(TextWriter output, StatsResponse response)
    {
        if (response.Documents == 0)
        {
            output.WriteLine("The index has not been built yet. Build it with: search index --threads <N>");
            return;
        }

        output.WriteLine($"Documents:         {response.Documents:N0}");
        output.WriteLine($"Index build time:  {response.IndexBuildTimeMs:N0} ms");
        output.WriteLine($"Threads used:      {response.ThreadsUsed}");
    }

    public static void PrintHealth(TextWriter output, string serverUrl, HealthResponse response)
    {
        output.WriteLine($"Server:  {response.Status} ({serverUrl})");
        output.WriteLine($"Ollama:  {(response.Ollama ? "available" : "unavailable (search works without query expansion)")}");
    }

    /// <summary>A human-readable explanation of a server error, with a hint for the common cases.</summary>
    public static string DescribeServerError(ServerErrorException error)
    {
        return error.Code switch
        {
            "index_not_built" => "The index has not been built yet. Build it first: search index --threads 4",
            "index_build_in_progress" => "An index build is already running. Try again when it has finished.",
            null => $"Server error: {error.Message}",
            _ => $"{error.Message} ({error.Code}, HTTP {error.StatusCode})",
        };
    }

    private static IEnumerable<string> Wrap(string text, int width)
    {
        var line = new StringBuilder();
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Length > 0 && line.Length + 1 + word.Length > width)
            {
                yield return line.ToString();
                line.Clear();
            }

            if (line.Length > 0)
            {
                line.Append(' ');
            }

            line.Append(word);
        }

        if (line.Length > 0)
        {
            yield return line.ToString();
        }
    }
}
