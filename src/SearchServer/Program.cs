using System.Text.Json;
using SearchServer.Api;
using SearchServer.Dataset;
using SearchServer.Indexing;
using SearchServer.Ollama;
using SearchServer.Search;

var builder = WebApplication.CreateBuilder(args);

var dataset = DatasetOptions.FromConfiguration(builder.Configuration);
builder.Services.AddSingleton(dataset);
builder.Services.AddSingleton<IndexBuilder>();
builder.Services.AddSingleton<IndexService>();

// One OllamaClient (and so one HttpClient) for the whole application.
builder.Services.AddSingleton(OllamaOptions.FromConfiguration(builder.Configuration));
builder.Services.AddSingleton<OllamaClient>();
builder.Services.AddHostedService<OllamaWarmUpService>();

builder.Services.AddSingleton<QueryExpander>();
builder.Services.AddSingleton<KeywordSearcher>();
builder.Services.AddSingleton<SearchPipeline>();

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
app.MapSearchEndpoints();

app.Run();
