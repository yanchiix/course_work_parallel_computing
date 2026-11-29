using SearchServer.Ollama;

namespace SearchServer.Api;

public static class HealthEndpoints
{
    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/health", GetHealthAsync);
        return endpoints;
    }

    private static async Task<HealthResponse> GetHealthAsync(OllamaClient ollama, CancellationToken cancellationToken)
    {
        var ollamaAvailable = await ollama.IsAvailableAsync(cancellationToken);
        return new HealthResponse("ok", ollamaAvailable);
    }
}

/// <summary>Response of <c>GET /api/health</c>: <c>{ "status": "ok", "ollama": true|false }</c>.</summary>
public sealed record HealthResponse(string Status, bool Ollama);
