using System.Text.Json;

namespace SearchServer.Api;

/// <summary>Error body for every non-2xx response: <c>{ "error": "invalid_query", "message": "..." }</c>.</summary>
public sealed record ErrorResponse(string Error, string Message);

/// <summary>Error codes and helpers from the API contract (CLAUDE.md, section 2.4).</summary>
public static class ApiErrors
{
    public const string InvalidJson = "invalid_json";
    public const string InvalidQuery = "invalid_query";
    public const string InvalidMode = "invalid_mode";
    public const string InvalidThreads = "invalid_threads";
    public const string UnsupportedMediaType = "unsupported_media_type";
    public const string IndexNotBuilt = "index_not_built";
    public const string IndexBuildInProgress = "index_build_in_progress";
    public const string InternalError = "internal_error";

    public static IResult Create(int statusCode, string error, string message)
    {
        return Results.Json(new ErrorResponse(error, message), statusCode: statusCode);
    }

    /// <summary>
    /// Reads the request body as a JSON object. Returns the parsed document, or an error result
    /// (415 for a non-JSON content type, 400 <c>invalid_json</c> for an empty or malformed body or a non-object root).
    /// </summary>
    public static async Task<(JsonDocument? Document, IResult? Error)> ReadJsonObjectAsync(
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        if (!request.HasJsonContentType())
        {
            return (null, Create(
                StatusCodes.Status415UnsupportedMediaType,
                UnsupportedMediaType,
                "Content-Type must be application/json."));
        }

        JsonDocument document;
        try
        {
            document = await JsonDocument.ParseAsync(request.Body, cancellationToken: cancellationToken);
        }
        catch (JsonException)
        {
            return (null, Create(StatusCodes.Status400BadRequest, InvalidJson, "Request body is not valid JSON."));
        }

        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            document.Dispose();
            return (null, Create(StatusCodes.Status400BadRequest, InvalidJson, "Request body must be a JSON object."));
        }

        return (document, null);
    }

    /// <summary>Replaces the default error page / ProblemDetails for unhandled exceptions with 500 <c>internal_error</c>.</summary>
    public static void UseInternalErrorHandler(this IApplicationBuilder app)
    {
        app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
        {
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            await context.Response.WriteAsJsonAsync(new ErrorResponse(InternalError, "Internal server error."));
        }));
    }
}
