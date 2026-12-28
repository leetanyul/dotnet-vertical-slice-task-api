using System.Collections.Concurrent;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using ProtoBuf;

namespace TaskApi.Tests;

// OTLP 검증에 필요한 필드만 읽고, 역직렬화에서 빠진 필드의 민감정보는 원본 바이트로 검사한다.
[ProtoContract]
internal sealed class TraceBatch
{
    [ProtoMember(1)] public List<TraceResource> Resources { get; } = [];
}

[ProtoContract]
internal sealed class TraceResource
{
    [ProtoMember(1)] public ResourceLabels Resource { get; set; } = new();
    [ProtoMember(2)] public List<TraceScope> Scopes { get; } = [];
}

[ProtoContract]
internal sealed class ResourceLabels
{
    [ProtoMember(1)] public List<TraceAttribute> Labels { get; } = [];
}

[ProtoContract]
internal sealed class TraceScope
{
    [ProtoMember(2)] public List<ReceivedSpan> Spans { get; } = [];
}

[ProtoContract]
internal sealed class ReceivedSpan
{
    [ProtoMember(1)] public byte[] TraceId { get; set; } = [];
    [ProtoMember(2)] public byte[] SpanId { get; set; } = [];
    [ProtoMember(4)] public byte[] ParentId { get; set; } = [];
    [ProtoMember(5)] public string Name { get; set; } = "";
    [ProtoMember(6)] public int Kind { get; set; }
    [ProtoMember(7, DataFormat = DataFormat.FixedSize)] public ulong Start { get; set; }
    [ProtoMember(8, DataFormat = DataFormat.FixedSize)] public ulong End { get; set; }
    [ProtoMember(9)] public List<TraceAttribute> Attributes { get; } = [];
    [ProtoMember(11)] public List<TraceEvent> Events { get; } = [];
    [ProtoMember(15)] public TraceStatus Status { get; set; } = new();
}

[ProtoContract]
internal sealed class TraceStatus
{
    [ProtoMember(3)] public int Code { get; set; }
}

[ProtoContract]
internal sealed class TraceEvent
{
    [ProtoMember(2)] public string Name { get; set; } = "";
    [ProtoMember(3)] public List<TraceAttribute> Attributes { get; } = [];
}

[ProtoContract]
internal sealed class TraceAttribute
{
    [ProtoMember(1)] public string Key { get; set; } = "";
    [ProtoMember(2)] public TraceValue Value { get; set; } = new();
}

[ProtoContract]
internal sealed class TraceValue
{
    [ProtoMember(1)] public string Text { get; set; } = "";
    [ProtoMember(3)] public long Number { get; set; }
}

[ProtoContract]
internal sealed class MetricBatch
{
    [ProtoMember(1)] public List<MetricResource> Resources { get; } = [];
}

[ProtoContract]
internal sealed class MetricResource
{
    [ProtoMember(2)] public List<MetricScope> Scopes { get; } = [];
}

[ProtoContract]
internal sealed class MetricScope
{
    [ProtoMember(2)] public List<ReceivedMetric> Metrics { get; } = [];
}

[ProtoContract]
internal sealed class ReceivedMetric
{
    [ProtoMember(1)] public string Name { get; set; } = "";
    [ProtoMember(7)] public MetricSeries Sum { get; set; } = new();
    [ProtoMember(9)] public HistogramSeries Histogram { get; set; } = new();
}

[ProtoContract]
internal sealed class MetricSeries
{
    [ProtoMember(1)] public List<MetricPoint> Points { get; } = [];
    [ProtoMember(2)] public int Temporality { get; set; }
}

[ProtoContract]
internal sealed class MetricPoint
{
    [ProtoMember(6, DataFormat = DataFormat.FixedSize)] public long Value { get; set; }
}

[ProtoContract]
internal sealed class HistogramSeries
{
    [ProtoMember(1)] public List<HistogramPoint> Points { get; } = [];
}

[ProtoContract]
internal sealed class HistogramPoint
{
    [ProtoMember(4, DataFormat = DataFormat.FixedSize)] public ulong Count { get; set; }
    [ProtoMember(5)] public double Total { get; set; }
    [ProtoMember(9)] public List<TraceAttribute> Dimensions { get; } = [];
}

internal sealed class TraceReceiver : IAsyncDisposable
{
    private readonly WebApplication _app;
    internal ConcurrentQueue<byte[]> Payloads { get; } = new();
    internal ConcurrentQueue<byte[]> MetricPayloads { get; } = new();
    internal IEnumerable<ReceivedMetric> Metrics =>
        MetricPayloads.SelectMany(bytes => Serializer.Deserialize<MetricBatch>(new MemoryStream(bytes)).Resources)
            .SelectMany(r => r.Scopes).SelectMany(s => s.Metrics);
    internal string Endpoint => _app.Urls.Single();
    internal IEnumerable<TraceResource> Resources =>
        Payloads.SelectMany(bytes => Serializer.Deserialize<TraceBatch>(new MemoryStream(bytes)).Resources);
    internal IEnumerable<ReceivedSpan> Spans => Resources.SelectMany(r => r.Scopes).SelectMany(s => s.Spans);
    internal int Rejected { get; private set; }

    internal TraceReceiver()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        _app = builder.Build();
        _app.MapPost("/v1/{signal}", async (string signal, HttpRequest request) =>
        {
            if (request.ContentType != "application/x-protobuf" ||
                request.Headers.Authorization != "Bearer synthetic-exporter-secret")
            {
                Rejected++;
                return Results.Unauthorized();
            }
            using var buffer = new MemoryStream();
            await request.Body.CopyToAsync(buffer);
            if (signal == "metrics") MetricPayloads.Enqueue(buffer.ToArray());
            else if (signal == "traces") Payloads.Enqueue(buffer.ToArray());
            else return Results.NotFound();
            return Results.Bytes([], "application/x-protobuf");
        });
    }

    internal Task StartAsync() => _app.StartAsync();

    internal async Task WaitForServersAsync(int expected)
    {
        // 배치 전송은 요청과 별도 스레드에서 실행되므로 앱을 종료하기 전에 수신을 확인한다.
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!deadline.IsCancellationRequested)
        {
            Assert.Equal(0, Rejected);
            if (Spans.Count(s => s.Kind == 2) >= expected) return;
            await Task.Delay(50);
        }
        Assert.Fail($"Received {Payloads.Count} batches and {Spans.Count()} spans before timeout.");
    }

    internal void AssertPrivate(params string[] forbidden)
    {
        foreach (var payload in Payloads.Concat(MetricPayloads))
            foreach (var value in forbidden)
                Assert.False(payload.AsSpan().IndexOf(Encoding.UTF8.GetBytes(value)) >= 0, "Sensitive value in trace payload");
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}

internal sealed class TraceLogs : ILoggerProvider, ILogger
{
    internal ConcurrentQueue<string> Messages { get; } = new();
    public ILogger CreateLogger(string categoryName) => this;
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Dispose() { }
    public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> format)
    {
        Messages.Enqueue(format(state, exception));
        if (exception != null) Messages.Enqueue(exception.ToString());
    }
}
