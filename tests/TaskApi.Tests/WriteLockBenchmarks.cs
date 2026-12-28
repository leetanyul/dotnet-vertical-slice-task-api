using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Xunit.Abstractions;

namespace TaskApi.Tests;

[Collection("Local stack"), Trait("Category", "Performance")]
public class WriteLockBenchmarks(StackFixture stack, ITestOutputHelper output)
{
    [Fact]
    public async Task CompareProjectWrites()
    {
        const int concurrency = 4;
        async Task<string> OrganizationAsync()
        {
            var org = await stack.CallAsync("alice", "POST", "/organizations", 201, new { name = "Write sample" });
            return $"/organizations/{org.GetProperty("id").GetGuid()}";
        }

        async Task<string> ProjectAsync(string organization, int index)
        {
            var project = await stack.CallAsync("alice", "POST", organization + "/projects", 201, new { name = $"Sample {index}" });
            return $"{organization}/projects/{project.GetProperty("id").GetGuid()}/tasks";
        }

        var shared = await OrganizationAsync();
        var same = new List<string>();
        var separate = new List<string>();
        for (var i = 0; i < concurrency; i++)
        {
            same.Add(await ProjectAsync(shared, i));
            separate.Add(await ProjectAsync(await OrganizationAsync(), i));
        }

        var locks = new ConcurrentQueue<double>();
        var latency = new ConcurrentQueue<double>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, current) =>
        {
            if (instrument.Name == "task.lock.duration") current.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<double>((_, value, _, _) => locks.Enqueue(value));
        listener.Start();
        static double P95(ConcurrentQueue<double> values) =>
            values.Order().ElementAt((int)Math.Ceiling(values.Count * .95) - 1);

        async Task MeasureAsync(List<string> paths, string label, int samples)
        {
            locks.Clear();
            latency.Clear();
            var timer = Stopwatch.StartNew();
            await Task.WhenAll(paths.Select(async path =>
            {
                for (var j = 0; j < samples; j++)
                {
                    var started = Stopwatch.GetTimestamp();
                    await stack.CallAsync("alice", "POST", path, 201, new { title = "Write sample" });
                    latency.Enqueue(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                }
            }));
            timer.Stop();
            Assert.Equal(samples * concurrency, locks.Count);
            if (samples == 50)
                output.WriteLine(FormattableString.Invariant(
                    $"writes={label} count={latency.Count} rps={latency.Count / timer.Elapsed.TotalSeconds:F1} p95={P95(latency):F2} lockMean={locks.Average():F2} lockP95={P95(locks):F2}"));
        }

        await MeasureAsync(same, "warm", 6);
        await MeasureAsync(separate, "warm", 6);
        for (var i = 0; i < 3; i++)
        {
            await MeasureAsync(i == 1 ? separate : same, i == 1 ? "separate" : "same", 50);
            await MeasureAsync(i == 1 ? same : separate, i == 1 ? "same" : "separate", 50);
        }
    }
}
