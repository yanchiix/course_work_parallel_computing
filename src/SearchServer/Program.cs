using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);

// The API contract uses snake_case field names (doc_id, time_ms, ...).
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
    options.SerializerOptions.DictionaryKeyPolicy = JsonNamingPolicy.SnakeCaseLower;
});

var app = builder.Build();

app.Run();
