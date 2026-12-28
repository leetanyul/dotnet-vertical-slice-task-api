using System.Diagnostics;
using Npgsql;

namespace TaskApi.Infrastructure;

public sealed class ApiError(int status, string code) : Exception(code)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
    public static ApiError Missing() => new(404, "resource_not_found");
    public static ApiError Denied() => new(403, "access_denied");

    public static IResult Problem(HttpContext http, int status, string? code = null, string[]? fields = null)
    {
        code ??= status switch
        {
            400 => "invalid_request",
            401 => "authentication_required",
            403 => "access_denied",
            404 => "resource_not_found",
            405 => "method_not_allowed",
            415 => "unsupported_media_type",
            503 => "dependency_unavailable",
            _ => "request_failed"
        };
        return Results.Problem(statusCode: status, title: Microsoft.AspNetCore.WebUtilities.ReasonPhrases.GetReasonPhrase(status),
            type: $"urn:task-api:error:{code}", extensions: new Dictionary<string, object?>
            {
                ["code"] = code,
                ["traceId"] = Activity.Current?.TraceId.ToString() ?? http.TraceIdentifier,
                ["fields"] = fields ?? []
            });
    }

    public static async Task HandleAsync(HttpContext http, RequestDelegate next)
    {
        var started = Stopwatch.GetTimestamp();
        var traceId = Activity.Current?.TraceId.ToString() ?? http.TraceIdentifier;
        http.Response.Headers["X-Trace-Id"] = traceId;
        try { await next(http); }
        catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested) { http.Response.StatusCode = 499; }
        catch (Exception ex) when (!http.Response.HasStarted)
        {
            var (status, code) = ex switch
            {
                ApiError failure => (failure.Status, failure.Code),
                BadHttpRequestException bad => (bad.StatusCode, null),
                DbUpdateConcurrencyException => (409, "stale_version"),
                _ when ex.GetBaseException() is PostgresException { SqlState: "23505" } => (409, "already_exists"),
                _ when ex.GetBaseException() is PostgresException { SqlState: "23503" } => (409, "resource_in_use"),
                _ when ex is NpgsqlException or TimeoutException || ex.InnerException is NpgsqlException => (503, "dependency_unavailable"),
                _ => (500, "internal_error")
            };
            if (status >= 500)
                http.RequestServices.GetRequiredService<ILogger<ApiError>>().LogError("Failure {FailureType}", ex.GetType().Name);
            await Problem(http, status, code).ExecuteAsync(http);
        }
        finally
        {
            http.RequestServices.GetRequiredService<ILogger<ApiError>>().LogInformation(
                "{Method} {Route} {Status} {ElapsedMs} ms {TraceId}", http.Request.Method,
                (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "unknown",
                http.Response.StatusCode, Stopwatch.GetElapsedTime(started).TotalMilliseconds, traceId);
        }
    }
}

public static class ValidationExtensions
{
    public static RouteHandlerBuilder Validate<T>(this RouteHandlerBuilder route) where T : class =>
        route.AddEndpointFilter(async (context, next) =>
        {
            var validator = context.HttpContext.RequestServices.GetRequiredService<IValidator<T>>();
            var result = await validator.ValidateAsync(context.Arguments.OfType<T>().Single(), context.HttpContext.RequestAborted);
            if (result.IsValid) return await next(context);
            return ApiError.Problem(context.HttpContext, 400, "validation_failed",
                result.Errors.Select(e => System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(e.PropertyName)).Distinct().ToArray());
        });
}
