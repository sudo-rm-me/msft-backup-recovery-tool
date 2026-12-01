using System.Diagnostics;
using System.Diagnostics.Metrics;
using Mbr.Core.Abstractions;
using Mbr.Core.Model;

namespace Mbr.Infrastructure.Telemetry;

/// <summary>
/// The app's own metrics (meter "Mbr"), exported with OpenTelemetry when it's configured (see docs/setup.md, Monitoring).
/// Tags carry IDs and type names only: never object names, user names or content.
/// </summary>
public static class MbrMetrics
{
    public const string MeterName = "Mbr";
    private static readonly Meter Meter = new(MeterName, "1.0");

    private static readonly Counter<long> JobsCompleted = Meter.CreateCounter<long>("mbr.jobs.completed", "{job}", "Jobs that ended, by type and status");
    private static readonly Histogram<double> JobDuration = Meter.CreateHistogram<double>("mbr.jobs.duration", "s", "How long each job attempt ran");
    private static readonly Counter<long> JobRetries = Meter.CreateCounter<long>("mbr.jobs.retries", "{job}", "Failed job attempts queued again");
    private static readonly Counter<long> ApiRetries = Meter.CreateCounter<long>("mbr.api.retries", "{request}",
        "Microsoft API requests retried after throttling (429), a transient server error or a network error");
    private static readonly Histogram<double> ApiRetryWait = Meter.CreateHistogram<double>("mbr.api.retry_wait", "s", "Time spent waiting before a retry (Retry-After or backoff)");
    private static readonly Counter<long> SnapshotGaps = Meter.CreateCounter<long>("mbr.snapshot.issues", "{issue}", "Items a snapshot could not capture, by resource type and severity");

    public static void JobAttempt(string type, Guid? tenantId, JobStatus status, TimeSpan duration, bool retrying)
    {
        var tags = new TagList { { "job.type", type }, { "job.status", status.ToString() }, { "mbr.tenant", tenantId?.ToString() ?? "" } };
        JobDuration.Record(duration.TotalSeconds, tags);
        if (retrying) JobRetries.Add(1, new TagList { { "job.type", type }, { "mbr.tenant", tenantId?.ToString() ?? "" } });
        else JobsCompleted.Add(1, tags);
    }

    /// <param name="reason">The HTTP status code, or "network".</param>
    public static void ApiRetry(ApiKind api, string? directoryId, string reason, TimeSpan wait)
    {
        var tags = new TagList { { "mbr.api", api.ToString() }, { "mbr.directory", directoryId ?? "" }, { "mbr.reason", reason } };
        ApiRetries.Add(1, tags);
        ApiRetryWait.Record(wait.TotalSeconds, tags);
    }

    public static void SnapshotIssue(Guid tenantId, string resourceType, string severity) =>
        SnapshotGaps.Add(1, new TagList { { "mbr.tenant", tenantId.ToString() }, { "mbr.resource_type", resourceType }, { "mbr.severity", severity } });
}

