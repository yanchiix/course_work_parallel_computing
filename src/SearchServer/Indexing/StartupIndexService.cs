namespace SearchServer.Indexing;

/// <summary>
/// Starts the first index build when the application starts. The server does not wait for it: until the
/// build completes, searches fail with <c>index_not_built</c>. A failed build (e.g. no dataset) is logged
/// and leaves the server running, so the index can still be built with <c>POST /api/index</c>.
/// </summary>
/// <remarks>
/// <see cref="IndexService.Build"/> blocks its caller while the pool works, so it gets a dedicated thread,
/// like the pool's own workers. The thread is a background one and does not delay shutdown.
/// </remarks>
public sealed class StartupIndexService : IHostedService
{
    private readonly IndexService _indexService;
    private readonly IndexOptions _options;
    private readonly ILogger<StartupIndexService> _logger;

    public StartupIndexService(IndexService indexService, IndexOptions options, ILogger<StartupIndexService> logger)
    {
        _indexService = indexService;
        _options = options;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        new Thread(BuildIndex) { IsBackground = true, Name = "index-startup" }.Start();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    private void BuildIndex()
    {
        try
        {
            _indexService.Build(_options.StartupThreads);
        }
        catch (IndexBuildInProgressException)
        {
            _logger.LogInformation("Startup index build skipped: a build was already requested");
        }
        catch (Exception exception)
        {
            // An exception escaping a thread would terminate the process.
            _logger.LogError(exception, "Startup index build failed; build the index with POST /api/index");
        }
    }
}
