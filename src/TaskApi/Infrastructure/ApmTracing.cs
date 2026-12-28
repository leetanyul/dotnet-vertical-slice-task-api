using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore.Diagnostics;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace TaskApi.Infrastructure;

internal sealed class ApmTracing : IDisposable
{
    private const string _sourceName = "TaskApi.Operations";
    private readonly ActivitySource? _source;
    private readonly TracerProvider? _provider;
    private readonly Meter _meter = new(_sourceName);
    private readonly MeterProvider? _meterProvider;
    private readonly Histogram<double> _lockDuration;
    private readonly Counter<long> _conflicts;
    private readonly Counter<long> _denials;

    public ApmTracing(IConfiguration configuration, IWebHostEnvironment environment)
    {
        _lockDuration = _meter.CreateHistogram<double>("task.lock.duration", "ms");
        _conflicts = _meter.CreateCounter<long>("task.version.conflicts");
        _denials = _meter.CreateCounter<long>("task.access.denied");
        var settings = configuration.GetSection("Apm");
        if (!settings.GetValue<bool>("Enabled")) return;

        var credentials = settings["Authorization"];
        var hasCredentials = !string.IsNullOrWhiteSpace(credentials);
        if (!Uri.TryCreate(settings["Endpoint"], UriKind.Absolute, out var endpoint) ||
            endpoint.UserInfo.Length != 0 || endpoint.AbsolutePath != "/" ||
            endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0 ||
            (endpoint.Scheme != Uri.UriSchemeHttps && !(endpoint.Scheme == Uri.UriSchemeHttp &&
                (endpoint.IsLoopback || (environment.IsDevelopment() && !hasCredentials)))))
            throw new InvalidOperationException("Apm:Endpoint requires a trusted HTTP(S) origin. Use HTTPS for credentials.");

        AuthenticationHeaderValue? authorization = null;
        if (hasCredentials && (!AuthenticationHeaderValue.TryParse(credentials, out authorization) ||
            authorization.Scheme is not ("Bearer" or "ApiKey") || string.IsNullOrWhiteSpace(authorization.Parameter)))
            throw new InvalidOperationException("Invalid APM authorization scheme or credential.");

        if (!double.TryParse(settings["SampleRate"] ?? "1", NumberStyles.Float, CultureInfo.InvariantCulture, out var rate)
            || !double.IsFinite(rate) || rate is < 0 or > 1)
            throw new InvalidOperationException("Apm:SampleRate must be between 0 and 1.");
        if (rate == 0) return;

        var resource = ResourceBuilder.CreateEmpty().AddTelemetrySdk()
            .AddService(settings["ServiceName"] ?? "dotnet-vertical-slice-task-api",
                serviceVersion: settings["ServiceVersion"] ?? "1.0.0", autoGenerateServiceInstanceId: false)
            .AddAttributes([new("deployment.environment", settings["Environment"] ?? "local")]);

        OtlpExporterOptions ExportOptions(string signal) => new()
        {
            Protocol = OtlpExportProtocol.HttpProtobuf,
            Endpoint = new Uri(endpoint, "/v1/" + signal),
            TimeoutMilliseconds = 1500,
            Headers = string.Empty,
            HttpClientFactory = () =>
            {
                var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
                {
                    Timeout = TimeSpan.FromMilliseconds(1500)
                };
                client.DefaultRequestHeaders.Authorization = authorization;
                return client;
            }
        };
        var exporter = new OtlpTraceExporter(ExportOptions("traces"));
        var reader = new PeriodicExportingMetricReader(new OtlpMetricExporter(ExportOptions("metrics")), 5000, 2000)
        {
            TemporalityPreference = MetricReaderTemporalityPreference.Delta
        };
        _meterProvider = Sdk.CreateMeterProviderBuilder().SetResourceBuilder(resource)
            .AddMeter(_sourceName).AddReader(reader).Build();
        // 이 소스에서 직접 만든 스팬만 전송한다. 자동 HTTP/SQL 계측이 원문을 추가하지 않도록 한다.
        _provider = Sdk.CreateTracerProviderBuilder()
            .SetResourceBuilder(resource)
            .AddSource(_sourceName)
            .SetSampler(new TraceIdRatioBasedSampler(rate))
            .AddProcessor(new BatchActivityExportProcessor(exporter, maxQueueSize: 2048,
                scheduledDelayMilliseconds: 500, exporterTimeoutMilliseconds: 2000, maxExportBatchSize: 256))
            .Build();
        _source = new ActivitySource(_sourceName);
    }

    internal void RecordLock(TimeSpan elapsed, string scope)
    {
        // DB 왕복이 포함된 잠금 획득 시간이다. 지표 차원은 조직과 프로젝트 두 종류로 제한한다.
        _lockDuration.Record(elapsed.TotalMilliseconds, new KeyValuePair<string, object?>("scope", scope));
        if (Activity.Current is { } span && span.Source == _source)
            span.SetTag("task.lock.duration_ms", elapsed.TotalMilliseconds);
    }

    internal void RecordOutcome(Activity? span, int status, string? code)
    {
        if (status == 403)
        {
            _denials.Add(1);
            span?.SetTag("task.outcome", "denied");
        }
        if (code == "stale_version")
        {
            _conflicts.Add(1);
            span?.SetTag("task.outcome", "stale_version");
        }
    }

    internal Activity? StartRequest(HttpContext http, string route)
    {
        if (_source is null || !route.StartsWith("/api/v1/", StringComparison.Ordinal)) return null;
        var method = http.Request.Method;
        ActivityContext.TryParse(http.Request.Headers.TraceParent, null, true, out var parent);
        var activity = _source.StartActivity($"{method} {route}", ActivityKind.Server, parent);
        if (activity is not null)
        {
            activity.TraceStateString = null;
            activity.SetTag("http.request.method", method);
            activity.SetTag("http.route", route);
        }
        return activity;
    }

    internal Activity? StartSlice(string name) =>
        _source != null && Activity.Current?.Source == _source ? _source.StartActivity(name) : null;

    internal void DatabaseCall(CommandEndEventData command, bool failed)
    {
        if (_source == null || Activity.Current is not { Recorded: true } parent || parent.Source != _source) return;
        var operation = command.CommandSource switch
        {
            CommandSource.LinqQuery => "SELECT",
            CommandSource.SaveChanges => "SAVE",
            CommandSource.ExecuteUpdate => "UPDATE",
            CommandSource.ExecuteDelete => "DELETE",
            _ => "EXECUTE"
        };
        using var span = _source.StartActivity($"PostgreSQL {operation}", ActivityKind.Client,
            parent.Context, startTime: command.StartTime);
        if (span == null) return;
        span.SetTag("db.system", "postgresql");
        span.SetTag("db.operation", operation);
        span.SetTag("db.system.name", "postgresql");
        span.SetTag("db.operation.name", operation);
        if (failed) span.SetStatus(ActivityStatusCode.Error);
        span.SetEndTime((command.StartTime + command.Duration).UtcDateTime);
    }

    internal static void RecordServerError(Activity? span, Exception error)
    {
        if (span is null) return;
        span.SetStatus(ActivityStatusCode.Error);
        span.AddEvent(new ActivityEvent("exception", tags: new ActivityTagsCollection
        {
            ["exception.type"] = error.GetType().FullName,
            ["exception.message"] = "Server request failed"
        }));
    }

    public void Dispose()
    {
        _source?.Dispose();
        _provider?.Dispose();
        _meterProvider?.Dispose();
        _meter.Dispose();
    }
}

internal static class TraceSliceExtensions
{
    public static RouteHandlerBuilder TraceSlice(this RouteHandlerBuilder route, string operation) =>
        route.AddEndpointFilter(async (context, next) =>
        {
            using var span = context.HttpContext.RequestServices.GetRequiredService<ApmTracing>().StartSlice(operation);
            return await next(context);
        });
}
