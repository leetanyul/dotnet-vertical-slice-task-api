using System.Net.Http.Json;
using System.Text.Json;
using FluentValidation;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TaskApi.Data;
using TaskApi.Features.Tasks;

namespace TaskApi.Tests;

[Collection("Local stack"), Trait("Category", "Integration")]
public class ApmTests(StackFixture stack)
{
    private const string _marker = "private-canary-8842";
    private static readonly string _north = $"/api/v1/organizations/{DemoSeed.Key(3, 1)}/projects/";
    private static readonly string _tasks = _north + DemoSeed.Key(4, 3) + "/tasks";
    private static readonly string _atlas = _north + DemoSeed.Key(4, 1) + "/tasks";
    private readonly TraceLogs _logs = new();

    private WebApplicationFactory<Program> Instrumented(TestHost host, string endpoint, bool enabled = true,
        string sample = "1", bool injectFailure = false) =>
        host.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Apm:Enabled", enabled.ToString())
                .UseSetting("Apm:Endpoint", endpoint)
                .UseSetting("Apm:Authorization", "Bearer synthetic-exporter-secret")
                .UseSetting("Apm:SampleRate", sample)
                .UseSetting("Apm:ServiceVersion", "3.1.4");
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<ILoggerProvider>(_logs);
                if (injectFailure) services.AddSingleton<IValidator<CreateTaskCommand>, FailedValidation>();
            });
        });

    private sealed class FailedValidation : AbstractValidator<CreateTaskCommand>
    {
        public FailedValidation() => RuleFor(c => c.Title).Must(_ => throw new InvalidOperationException(_marker));
    }

    private async Task<(string Trace, JsonElement Body)> SendAsync(HttpClient client, string method, string path,
        int expected, object? body = null, string user = "alice")
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        request.Headers.Authorization = new("Bearer", stack.Token(user));
        request.Headers.Add("Cookie", "session=" + _marker);
        request.Headers.Add("X-Api-Key", _marker);
        request.Headers.Add("baggage", "personal=" + _marker);
        var upstreamTrace = Guid.NewGuid().ToString("N");
        request.Headers.Add("traceparent", $"00-{upstreamTrace}-1234567890abcdef-01");
        request.Headers.Add("tracestate", "private=" + _marker);
        if (body != null) request.Content = JsonContent.Create(body);
        using var response = await client.SendAsync(request);
        Assert.Equal(expected, (int)response.StatusCode);
        var trace = response.Headers.GetValues("X-Trace-Id").Single();
        if (trace.Length == 32) Assert.Equal(upstreamTrace, trace);
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync());
        if (expected >= 400) Assert.Equal(trace, json.RootElement.GetProperty("traceId").GetString());
        return (trace, json.RootElement.Clone());
    }

    private static ReceivedSpan Server(TraceReceiver receiver, string trace, int status)
    {
        var server = Assert.Single(receiver.Spans, s => s.Kind == 2 && Convert.ToHexStringLower(s.TraceId) == trace);
        Assert.Equal(status, server.Attributes.Single(a => a.Key == "http.response.status_code").Value.Number);
        Assert.Contains("{organizationId:guid}", server.Name);
        Assert.Contains("{projectId:guid}", server.Name);
        Assert.True(server.End > server.Start);
        return server;
    }

    private void AssertPrivate(TraceReceiver receiver, string taskId)
    {
        var forbidden = new[] { _marker, taskId, DemoSeed.Key(3, 1).ToString(), DemoSeed.Key(4, 3).ToString(),
            stack.Token("alice"), "Bearer ", "synthetic-exporter-secret", "db.statement", "db.query.text",
            "SELECT ", "UPDATE ", "INSERT INTO", "Host=127.", "Cookie", "X-Api-Key", "Alice", "example.invalid" };
        receiver.AssertPrivate(forbidden);
        foreach (var value in forbidden)
            Assert.False(_logs.Messages.Any(m => m.Contains(value, StringComparison.Ordinal)), "Sensitive value in logs");
    }

    [Fact]
    public async Task TasksCorrelateAcrossHttpSliceAndDatabaseWithoutRequestOrSqlData()
    {
        await using var collector = new TraceReceiver();
        await collector.StartAsync();
        await using var host = new TestHost();
        var operations = new List<(string Trace, string Operation, int Status)>();
        string taskId;
        await using (var app = Instrumented(host, collector.Endpoint))
        {
            using var client = app.CreateClient();
            var created = await SendAsync(client, "POST", _tasks, 201, new { title = _marker });
            taskId = created.Body.GetProperty("id").GetString()!;
            operations.Add((created.Trace, "Tasks.Create", 201));
            var list = await SendAsync(client, "GET", _tasks + "?search=" + _marker, 200);
            operations.Add((list.Trace, "Tasks.List", 200));
            var item = _tasks + "/" + taskId;
            var detail = await SendAsync(client, "GET", item, 200);
            operations.Add((detail.Trace, "Tasks.Get", 200));
            var changed = await SendAsync(client, "PUT", item + "/state", 200, new { state = "Done", version = 1 });
            operations.Add((changed.Trace, "Tasks.ChangeState", 200));
            await collector.WaitForServersAsync(4);
        }

        Assert.Equal(0, collector.Rejected);
        Assert.NotEmpty(collector.Payloads);
        AssertPrivate(collector, taskId);
        foreach (var resource in collector.Resources)
        {
            var labels = resource.Resource.Labels.ToDictionary(a => a.Key, a => a.Value.Text);
            Assert.Equal("dotnet-vertical-slice-task-api", labels["service.name"]);
            Assert.Equal("local", labels["deployment.environment"]);
            Assert.Equal("3.1.4", labels["service.version"]);
        }

        foreach (var (trace, operation, status) in operations)
        {
            var server = Server(collector, trace, status);
            var slice = Assert.Single(collector.Spans, s => s.Kind == 1 && s.Name == operation &&
                s.ParentId.SequenceEqual(server.SpanId) && s.TraceId.SequenceEqual(server.TraceId));
            Assert.Contains(collector.Spans, s => s.Kind == 3 && s.ParentId.SequenceEqual(slice.SpanId) &&
                s.TraceId.SequenceEqual(server.TraceId) && s.End > s.Start &&
                s.Attributes.Any(a => a.Key == "db.system" && a.Value.Text == "postgresql"));
            Assert.Contains(_logs.Messages, m => m.Contains(trace, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task ForbiddenAndStaleVersionAreNormalHttpResponses()
    {
        await using var collector = new TraceReceiver();
        await collector.StartAsync();
        await using var host = new TestHost();
        string forbidden, conflict;
        await using (var app = Instrumented(host, collector.Endpoint))
        {
            using var client = app.CreateClient();
            (forbidden, _) = await SendAsync(client, "POST", _atlas, 403, new { title = _marker }, "dave");
            var created = await SendAsync(client, "POST", _tasks, 201, new { title = _marker });
            var state = _tasks + "/" + created.Body.GetProperty("id").GetString() + "/state";
            (conflict, _) = await SendAsync(client, "PUT", state, 409, new { state = "Done", version = 42 });
            await collector.WaitForServersAsync(3);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!collector.Metrics.Any(m => m.Name == "task.version.conflicts") && !timeout.IsCancellationRequested)
                await Task.Delay(50);
        }

        Assert.NotEqual(2, Server(collector, forbidden, 403).Status.Code);
        Assert.NotEqual(2, Server(collector, conflict, 409).Status.Code);
        Assert.Contains(Server(collector, forbidden, 403).Attributes, a => a.Key == "task.outcome" && a.Value.Text == "denied");
        Assert.Contains(Server(collector, conflict, 409).Attributes, a => a.Key == "task.outcome" && a.Value.Text == "stale_version");
        var metrics = collector.Metrics.ToArray();
        Assert.Equal(0, collector.Rejected);
        Assert.NotEmpty(collector.MetricPayloads);
        Assert.NotEmpty(metrics);
        foreach (var name in new[] { "task.access.denied", "task.version.conflicts" })
        {
            var counter = metrics.Where(m => m.Name == name).Select(m => m.Sum).ToList();
            Assert.NotEmpty(counter);
            Assert.NotEmpty(counter.SelectMany(m => m.Points));
            Assert.Equal(1, counter.SelectMany(m => m.Points).Sum(p => p.Value));
            Assert.All(counter, m => Assert.Equal(1, m.Temporality));
        }
        var locks = metrics.Where(m => m.Name == "task.lock.duration").SelectMany(m => m.Histogram.Points).ToList();
        Assert.Equal(3, locks.Sum(p => (int)p.Count));
        Assert.All(locks, point =>
        {
            Assert.True(point.Total > 0);
            var dimension = Assert.Single(point.Dimensions);
            Assert.Equal(("scope", "project"), (dimension.Key, dimension.Value.Text));
        });
        AssertPrivate(collector, "nonexistent-task");
        Assert.DoesNotContain(collector.Spans, s => s.Events.Count != 0 || s.Status.Code == 2);
    }

    [Fact]
    public async Task ServerExceptionHasSafeTypeAndTraceWithoutOriginalMessage()
    {
        await using var collector = new TraceReceiver();
        await collector.StartAsync();
        await using var host = new TestHost();
        string trace;
        await using (var app = Instrumented(host, collector.Endpoint, injectFailure: true))
        {
            using var client = app.CreateClient();
            (trace, _) = await SendAsync(client, "POST", _tasks, 500, new { title = _marker });
            await collector.WaitForServersAsync(1);
        }

        var server = Server(collector, trace, 500);
        Assert.Equal(2, server.Status.Code);
        var failure = Assert.Single(server.Events);
        Assert.Equal("exception", failure.Name);
        Assert.Contains(failure.Attributes, a => a.Key == "exception.type" && a.Value.Text == "System.InvalidOperationException");
        Assert.Contains(_logs.Messages, m => m.Contains("Failure InvalidOperationException " + trace, StringComparison.Ordinal));
        AssertPrivate(collector, "nonexistent-task");
    }

    [Theory]
    [InlineData(false, "1")]
    [InlineData(true, "0")]
    public async Task DisabledOrZeroSamplingNeverExports(bool enabled, string sample)
    {
        await using var collector = new TraceReceiver();
        await collector.StartAsync();
        await using var host = new TestHost();
        await using (var app = Instrumented(host, collector.Endpoint, enabled, sample))
        {
            using var client = app.CreateClient();
            await SendAsync(client, "GET", _tasks, 200);
            await Task.Delay(750);
        }
        Assert.Empty(collector.Payloads);
        Assert.Empty(collector.MetricPayloads);
        Assert.Equal(0, collector.Rejected);
    }

    [Fact]
    public async Task OfflineCollectorDoesNotBreakWritesOrReads()
    {
        await using var host = new TestHost();
        await using var app = Instrumented(host, "http://127.0.0.1:1");
        using var client = app.CreateClient();
        var created = await SendAsync(client, "POST", _tasks, 201, new { title = _marker });
        await Task.Delay(750);
        await SendAsync(client, "GET", _tasks + "/" + created.Body.GetProperty("id").GetString(), 200);
    }
}
