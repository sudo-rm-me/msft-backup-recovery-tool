using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using System.Text.Json.Nodes;
using Mbr.Core.Abstractions;
using Mbr.Infrastructure.Api;
using Mbr.Infrastructure.Telemetry;
using Mbr.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;

namespace Mbr.Tests;

public class MetricsTests
{
    /// <summary>Collects the "Mbr" meter's measurements. Tests run in parallel, so each one filters by its own tenant or directory.</summary>
    private sealed class Recorder : IDisposable
    {
        private readonly MeterListener _listener = new();
        public ConcurrentQueue<(string Name, double Value, Dictionary<string, string?> Tags)> Measurements { get; } = new();

        public Recorder()
        {
            _listener.InstrumentPublished = (i, l) => { if (i.Meter.Name == MbrMetrics.MeterName) l.EnableMeasurementEvents(i); };
            _listener.SetMeasurementEventCallback<long>((i, v, tags, _) => Add(i, v, tags));
            _listener.SetMeasurementEventCallback<double>((i, v, tags, _) => Add(i, v, tags));
            _listener.Start();
        }

        private void Add(Instrument i, double v, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            var d = new Dictionary<string, string?>();
            foreach (var t in tags) d[t.Key] = t.Value?.ToString();
            Measurements.Enqueue((i.Name, v, d));
        }

        public List<(string Name, double Value, Dictionary<string, string?> Tags)> For(string name, string tag, string value) =>
            Measurements.Where(m => m.Name == name && m.Tags.GetValueOrDefault(tag) == value).ToList();

        public void Dispose() => _listener.Dispose();
    }

    [Fact]
    public async Task Jobs_record_their_outcome_and_duration()
    {
        using var rec = new Recorder();
        using var app = new TestApp();
        var client = app.CreateClient();
        var tenant = await app.AddTenantAsync();
        FakeTenantData.Seed(app.Graph);
        await app.RunJobAsync(client, "backup.config", tenant.Id, new { workloads = new[] { "intune" } });

        var completed = Assert.Single(rec.For("mbr.jobs.completed", "mbr.tenant", tenant.Id.ToString()));
        Assert.Equal("backup.config", completed.Tags["job.type"]);
        Assert.Equal("Succeeded", completed.Tags["job.status"]);
        Assert.Single(rec.For("mbr.jobs.duration", "mbr.tenant", tenant.Id.ToString()));
    }

    [Fact]
    public async Task Throttled_requests_are_counted_with_their_wait()
    {
        using var rec = new Recorder();
        var directory = Guid.NewGuid().ToString();
        var g = new FakeGraph();
        var calls = 0;
        g.On(HttpMethod.Get, "/v1.0/organization", (_, _) =>
        {
            if (++calls == 1)
            {
                var r = FakeGraph.Error((HttpStatusCode)429, "TooManyRequests", "slow down");
                r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
                return r;
            }
            return FakeGraph.Json(new JsonObject { ["value"] = new JsonArray() });
        });
        var client = new ApiClient(new HttpClient(g), ApiKind.Graph, "https://graph.microsoft.com", _ => Task.FromResult("t"),
            new SemaphoreSlim(4), NullLogger.Instance, directory) { Delay = (_, _) => Task.CompletedTask };
        await client.GetAsync("/v1.0/organization");

        var retry = Assert.Single(rec.For("mbr.api.retries", "mbr.directory", directory));
        Assert.Equal("429", retry.Tags["mbr.reason"]);
        Assert.Equal("Graph", retry.Tags["mbr.api"]);
        Assert.Equal(7, Assert.Single(rec.For("mbr.api.retry_wait", "mbr.directory", directory)).Value);
    }
}
