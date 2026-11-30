using System.Text.Json;

namespace SearchServer.Api;

/// <summary>Error body for every non-2xx response: <c>{ "error": "invalid_query", "message": "..." }</c>.</summary>
public sealed record ErrorResponse(string Error, string Message);

/// <summary>
/// An error from the contract (CLAUDE.md, section 2.4), independent of the transport:
/// REST turns it into an HTTP response, the WebSocket into a <c>stage: "error"</c> message.
/// </summary>
public sealed record ApiError(int StatusCode, string Code, string Message)
{
    public ErrorResponse ToResponse()
    {
        return new ErrorResponse(Code, Message);
    }

    public IResult ToResult()
    {
        return Results.Json(ToResponse(), statusCode: StatusCode);
    }
}

/// <summary>Error codes and helpers from the API contract (CLAUDE.md, section 2.4).</summary>
public static class ApiErrors
{
    public const string InvalidJson = "invalid_json";
    public const string InvalidQuery = "invalid_query";
    public const string InvalidMode = "invalid_mode";
    public const string InvalidThreads = "invalid_threads";
    public const string UnsupportedMediaType = "unsupported_media_type";
    public const string WebSocketRequired = "websocket_required";
    public const string IndexNotBuilt = "index_not_built";
    public const string IndexBuildInProgress = "index_build_in_progress";
    public const string InternalError = "internal_error";

    public static ApiError BadRequest(string code, string message)
    {
        return new ApiError(StatusCodes.Status400BadRequest, code, message);
    }

    public static ApiError Internal()
    {
        return new ApiError(StatusCodes.Status500InternalServerError, InternalError, "Internal server error.");
    }

    /// <summary>
    /// Reads the request body as a JSON object. Returns the parsed document, or an error
    /// (415 for a non-JSON content type, 400 <c>invalid_json</c> for an empty or malformed body or a non-object root).
    /// </summary>
    public static async Task<(JsonDocument? Document, ApiError? Error)> ReadJsonObjectAsync(
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        if (!request.HasJsonContentType())
        {
            return (null, new ApiError(
                StatusCodes.Status415UnsupportedMediaType,
                UnsupportedMediaType,
                "Content-Type must be application/json."));
        }

        try
        {
            var document = await JsonDocument.ParseAsync(request.Body, cancellationToken: cancellationToken);
            return EnsureObject(document);
        }
        catch (JsonException)
        {
            return (null, BadRequest(InvalidJson, "Request body is not valid JSON."));
        }
    }

    /// <summary>Same as <see cref="ReadJsonObjectAsync"/> for an already received message (WebSocket).</summary>
    public static (JsonDocument? Document, ApiError? Error) ParseJsonObject(ReadOnlyMemory<byte> utf8Json)
    {
        try
        {
            return EnsureObject(JsonDocument.Parse(utf8Json));
        }
        catch (JsonException)
        {
            return (null, BadRequest(InvalidJson, "Message is not valid JSON."));
        }
    }

    /// <summary>Replaces the default error page / ProblemDetails for unhandled exceptions with 500 <c>internal_error</c>.</summary>
    public static void UseInternalErrorHandler(this IApplicationBuilder app)
    {
        app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
        {
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            await context.Response.WriteAsJsonAsync(Internal().ToResponse());
        }));
    }

    private static (JsonDocument? Document, ApiError? Error) EnsureObject(JsonDocument document)
    {
        if (document.RootElement.ValueKind == JsonValueKind.Object)
        {
            return (document, null);
        }

        document.Dispose();
        return (null, BadRequest(InvalidJson, "Body must be a JSON object."));
    }
}
