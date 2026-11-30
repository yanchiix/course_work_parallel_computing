namespace SearchServer.Ollama;

/// <summary>Loads the Ollama model in the background at startup; the server does not wait for it.</summary>
public sealed class OllamaWarmUpService : BackgroundService
{
    private readonly OllamaClient _ollama;
    private readonly OllamaOptions _options;
    private readonly ILogger<OllamaWarmUpService> _logger;

    public OllamaWarmUpService(OllamaClient ollama, OllamaOptions options, ILogger<OllamaWarmUpService> logger)
    {
        _ollama = ollama;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var loaded = await _ollama.WarmUpAsync(stoppingToken);
        if (loaded)
        {
            _logger.LogInformation("Ollama model {Model} loaded", _options.Model);
        }
        else
        {
            _logger.LogWarning("Could not load Ollama model {Model}; query expansion will be skipped while it is unavailable", _options.Model);
        }
    }
}
