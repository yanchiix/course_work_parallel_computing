using System.Globalization;

namespace SearchServer.Ollama;

/// <summary>Ollama connection settings from <c>OLLAMA_URL</c>, <c>OLLAMA_MODEL</c>, <c>OLLAMA_TIMEOUT_SECONDS</c>.</summary>
public sealed record OllamaOptions(Uri BaseUrl, string Model, TimeSpan GenerateTimeout)
{
    public const string DefaultUrl = "http://localhost:11434";
    public const string DefaultModel = "qwen2.5:1.5b";
    public const int DefaultTimeoutSeconds = 10;

    public static OllamaOptions FromConfiguration(IConfiguration configuration)
    {
        var url = configuration["OLLAMA_URL"];
        var model = configuration["OLLAMA_MODEL"];
        var timeout = configuration["OLLAMA_TIMEOUT_SECONDS"];

        var timeoutSeconds = int.TryParse(timeout, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) && seconds > 0
            ? seconds
            : DefaultTimeoutSeconds;

        return new OllamaOptions(
            new Uri((string.IsNullOrWhiteSpace(url) ? DefaultUrl : url.Trim()).TrimEnd('/') + "/"),
            string.IsNullOrWhiteSpace(model) ? DefaultModel : model.Trim(),
            TimeSpan.FromSeconds(timeoutSeconds));
    }
}
