using System.Text.Json;
using SearchServer.Api;
using SearchServer.Dataset;
using SearchServer.Indexing;
using SearchServer.Ollama;

var builder = WebApplication.CreateBuilder(args);

var dataset = DatasetOptions.FromConfiguration(builder.Configuration);
builder.Services.AddSingleton(dataset);
builder.Services.AddSingleton<IndexBuilder>();
builder.Services.AddSingleton<IndexService>();

var ollamaUrl = builder.Configuration["OLLAMA_URL"] ?? "http://localhost:11434";
builder.Services.AddHttpClient<OllamaClient>(client => client.BaseAddress = new Uri(ollamaUrl.TrimEnd('/') + "/"));

// The API contract uses snake_case field names (doc_id, time_ms, ...).
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
    options.SerializerOptions.DictionaryKeyPolicy = JsonNamingPolicy.SnakeCaseLower;
});

var app = builder.Build();

app.UseInternalErrorHandler();

app.Logger.LogInformation(
    "Dataset path: {DatasetPath} (exists: {DatasetExists})",
    dataset.Path,
    Directory.Exists(dataset.Path));

app.MapHealthEndpoints();
app.MapIndexEndpoints();

app.Run();
