using SearchCli;

// Exit codes: 0 - success, 1 - invalid command line, 2 - the server rejected the request,
// 3 - the server cannot be reached. See CommandLine.HelpText.

const int Success = 0;
const int UsageError = 1;
const int ServerError = 2;
const int ServerUnavailable = 3;

CliCommand command;
try
{
    command = CommandLine.Parse(args);
}
catch (UsageException exception)
{
    Console.Error.WriteLine($"Error: {exception.Message}");
    Console.Error.WriteLine("Run \"search help\" for usage.");
    return UsageError;
}

if (command.Kind == CommandKind.Help)
{
    Console.WriteLine(CommandLine.HelpText);
    return Success;
}

using var client = new SearchApiClient(command.ServerUrl);
try
{
    switch (command.Kind)
    {
        case CommandKind.Search:
            Printer.PrintSearch(Console.Out, command.Query, await client.SearchAsync(command.Query));
            break;
        case CommandKind.Index:
            Console.WriteLine($"Building the index on {command.Threads} thread(s)...");
            Printer.PrintIndex(Console.Out, command.Threads, await client.IndexAsync(command.Threads));
            break;
        case CommandKind.Stats:
            Printer.PrintStats(Console.Out, await client.StatsAsync());
            break;
        case CommandKind.Health:
            Printer.PrintHealth(Console.Out, command.ServerUrl, await client.HealthAsync());
            break;
        default:
            throw new InvalidOperationException($"Unhandled command {command.Kind}.");
    }

    return Success;
}
catch (ServerErrorException exception)
{
    Console.Error.WriteLine($"Error: {Printer.DescribeServerError(exception)}");
    return ServerError;
}
catch (ServerUnavailableException exception)
{
    Console.Error.WriteLine($"Error: cannot reach the search server at {command.ServerUrl} ({exception.Message}).");
    Console.Error.WriteLine("Is it running? Start it with: docker compose up");
    return ServerUnavailable;
}
