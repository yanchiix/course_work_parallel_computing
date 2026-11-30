using System.Globalization;

namespace SearchCli;

internal enum CommandKind
{
    Help,
    Search,
    Index,
    Stats,
    Health,
}

internal sealed record CliCommand(CommandKind Kind, string ServerUrl, string Query = "", int Threads = 0);

/// <summary>Thrown for invalid command-line usage; the message is shown with a pointer to the help.</summary>
internal sealed class UsageException : Exception
{
    public UsageException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// Parses the command line. The first word selects a command (<c>search</c>, <c>index</c>, <c>stats</c>,
/// <c>health</c>, <c>help</c>); anything else is a search query, so <c>search "football match"</c> works
/// through the wrapper script without a subcommand. <c>--server URL</c> may appear anywhere.
/// </summary>
internal static class CommandLine
{
    public const string ServerUrlVariable = "SEARCH_SERVER_URL";
    public const string DefaultServerUrl = "http://localhost:8080";

    public const string HelpText = """
        Client for the coursework search server.

        Usage:
          search "<query>"                 search (same as: search search "<query>")
          search search <query words...>   search; useful when the query is a command name
          search index --threads <N>       build the index on N threads (1-64)
          search stats                     show index statistics
          search health                    check the server and Ollama
          search help                      show this help

        Options:
          --server <url>   server address (default: $SEARCH_SERVER_URL or http://localhost:8080)

        Exit codes:
          0  success
          1  invalid command line
          2  the server rejected the request (e.g. index not built, invalid query)
          3  the server cannot be reached

        Examples:
          ./search "football match"
          ./search index --threads 8
        """;

    public static CliCommand Parse(string[] args)
    {
        var serverUrl = Environment.GetEnvironmentVariable(ServerUrlVariable);
        var rest = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg == "--server")
            {
                if (i + 1 >= args.Length)
                {
                    throw new UsageException("--server requires a URL.");
                }

                serverUrl = args[++i];
            }
            else if (arg.StartsWith("--server=", StringComparison.Ordinal))
            {
                serverUrl = arg["--server=".Length..];
            }
            else
            {
                rest.Add(arg);
            }
        }

        var server = NormalizeServerUrl(serverUrl);
        if (rest.Count == 0)
        {
            return new CliCommand(CommandKind.Help, server);
        }

        var command = rest[0];
        var commandArgs = rest.Skip(1).ToList();
        return command switch
        {
            "help" or "-h" or "--help" => new CliCommand(CommandKind.Help, server),
            "search" => new CliCommand(CommandKind.Search, server, Query: JoinQuery(commandArgs)),
            "index" => new CliCommand(CommandKind.Index, server, Threads: ParseThreads(commandArgs)),
            "stats" => NoArguments(CommandKind.Stats, server, commandArgs),
            "health" => NoArguments(CommandKind.Health, server, commandArgs),
            _ when command.StartsWith('-') => throw new UsageException($"Unknown option '{command}'."),
            _ => new CliCommand(CommandKind.Search, server, Query: JoinQuery(rest)),
        };
    }

    private static string JoinQuery(List<string> words)
    {
        var query = string.Join(' ', words).Trim();
        return query.Length > 0 ? query : throw new UsageException("Missing search query.");
    }

    private static int ParseThreads(List<string> args)
    {
        string? value = null;
        for (var i = 0; i < args.Count; i++)
        {
            if (args[i] is "--threads" or "-t")
            {
                value = i + 1 < args.Count ? args[++i] : throw new UsageException("--threads requires a number.");
            }
            else if (args[i].StartsWith("--threads=", StringComparison.Ordinal))
            {
                value = args[i]["--threads=".Length..];
            }
            else
            {
                throw new UsageException($"Unexpected argument '{args[i]}' for index.");
            }
        }

        if (value is null)
        {
            throw new UsageException("index requires --threads <N>.");
        }

        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var threads)
            ? threads
            : throw new UsageException($"--threads must be an integer, got '{value}'.");
    }

    private static CliCommand NoArguments(CommandKind kind, string server, List<string> args)
    {
        return args.Count == 0
            ? new CliCommand(kind, server)
            : throw new UsageException($"Unexpected argument '{args[0]}'.");
    }

    private static string NormalizeServerUrl(string? url)
    {
        var value = string.IsNullOrWhiteSpace(url) ? DefaultServerUrl : url.Trim();
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new UsageException($"Invalid server URL '{value}'.");
        }

        return value.TrimEnd('/');
    }
}
