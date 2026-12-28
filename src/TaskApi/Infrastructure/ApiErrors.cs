using System.Diagnostics;
using Npgsql;

namespace TaskApi.Infrastructure;

public sealed class ApiError(int status, string code) : Exception(code)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
    public static ApiError Missing() => new(404, "resource_not_found");
    public static ApiError Denied() => new(403, "access_denied");

    internal static (int Status, string Code) Classify(Exception error)
    {
        // EF가 감싼 SQLSTATE를 먼저 판별한다. 드라이버 예외만으로 재시도할 수 있는 장애라고 볼 수 없다.
        for (Exception? current = error; current is not null; current = current.InnerException)
        {
            switch (current)
            {
                case ApiError failure: return (failure.Status, failure.Code);
                case BadHttpRequestException bad: return (bad.StatusCode, bad.StatusCode == 400 ? "invalid_request" : "request_failed");
                case DbUpdateConcurrencyException: return (409, "stale_version");
                case PostgresException postgres:
                    return postgres.SqlState switch
                    {
                        "23505" => (409, "already_exists"),
                        "23503" => (409, "resource_in_use"),
                        "22001" or "22021" or "22P05" or "22P02" or "23514" => (400, "invalid_request"),
                        "53300" or "57P01" or "57P02" or "57P03" or "57014" or "55P03" => (503, "dependency_unavailable"),
                        var state when state.StartsWith("08", StringComparison.Ordinal) => (503, "dependency_unavailable"),
                        _ => (500, "internal_error")
                    };
                case NpgsqlException { InnerException: IOException or System.Net.Sockets.SocketException }:
                case TimeoutException: return (503, "dependency_unavailable");
            }
        }
        return (500, "internal_error");
    }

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

    internal static async Task HandleAsync(HttpContext http, RequestDelegate next, ApmTracing tracing)
    {
        var started = Stopwatch.GetTimestamp();
        var route = (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "unknown";
        using var requestSpan = tracing.StartRequest(http, route);
        var traceId = Activity.Current?.TraceId.ToString() ?? http.TraceIdentifier;
        http.Response.Headers["X-Trace-Id"] = traceId;
        string? responseCode = null;
        try { await next(http); }
        catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested) { http.Response.StatusCode = 499; }
        catch (Exception ex) when (!http.Response.HasStarted)
        {
            var (status, code) = Classify(ex);
            responseCode = code;
            if (status >= 500)
            {
                ApmTracing.RecordServerError(requestSpan, ex);
                http.RequestServices.GetRequiredService<ILogger<ApiError>>()
                    .LogError("Failure {FailureType} {TraceId}", ex.GetType().Name, traceId);
            }
            await Problem(http, status, code).ExecuteAsync(http);
        }
        finally
        {
            var status = http.Response.StatusCode;
            tracing.RecordOutcome(requestSpan, status, responseCode);
            requestSpan?.SetTag("http.response.status_code", status);
            if (status >= 500) requestSpan?.SetStatus(ActivityStatusCode.Error);
            http.RequestServices.GetRequiredService<ILogger<ApiError>>().LogInformation(
                "{Method} {Route} {Status} {ElapsedMs} ms {TraceId} {SpanId}", http.Request.Method, route,
                status, Stopwatch.GetElapsedTime(started).TotalMilliseconds, traceId, requestSpan?.SpanId.ToString());
        }
    }
}

public static class ValidationExtensions
{
    // PostgreSQL 문자열에는 NUL을 저장할 수 없어 쓰기와 검색 모두 바인딩 직후 거부한다.
    public static bool IsDatabaseText(string? value) => value is null || !value.Contains('\0');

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
