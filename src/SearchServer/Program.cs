using System.Text.Json;
using SearchServer.Api;
using SearchServer.Ollama;

var builder = WebApplication.CreateBuilder(args);

var ollamaUrl = builder.Configuration["OLLAMA_URL"] ?? "http://localhost:11434";
builder.Services.AddHttpClient<OllamaClient>(client => client.BaseAddress = new Uri(ollamaUrl.TrimEnd('/') + "/"));

// The API contract uses snake_case field names (doc_id, time_ms, ...).
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
    options.SerializerOptions.DictionaryKeyPolicy = JsonNamingPolicy.SnakeCaseLower;
});

var app = builder.Build();

app.MapHealthEndpoints();

app.Run();
