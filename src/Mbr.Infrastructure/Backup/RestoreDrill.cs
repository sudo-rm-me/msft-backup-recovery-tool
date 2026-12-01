using System.Diagnostics;
using System.Text.Json.Nodes;
using Mbr.Core.Abstractions;
using Mbr.Core.Jobs;
using Mbr.Core.Model;
using Mbr.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Mbr.Infrastructure.Backup;

/// <summary>
/// "drill.restore": proves backups can be restored without writing anything to the tenant. It reads the latest config
/// snapshot's manifest and every item, and a random sample of file and mail versions, from storage: each object must exist,
/// decrypt with the tenant key and match its SHA-256. Schedule it (monthly, say) for evidence that restores would work.
/// Parameters: dataSample (file/mail versions to read, default 25; 0 skips data).
/// </summary>
public sealed class RestoreDrillJob : IJobHandler
{
    public const string JobType = "drill.restore";
    public string Type => JobType;
    public TenantRole RequiredRole => TenantRole.BackupOperator;
    private const int MaxProblemsLogged = 20;

    public async Task<JobOutcome> ExecuteAsync(IJobContext context, CancellationToken ct)
    {
        var tenant = context.RequireTenant();
        var db = context.Services.GetRequiredService<MbrDbContext>();
        var content = context.Services.GetRequiredService<ITenantContentStore>();
        var sample = context.Parameters["dataSample"]?.GetValue<int>() ?? 25;
        var problems = new List<string>();
        var clock = Stopwatch.StartNew();

        // 1. Configuration: the newest usable snapshot, all of it.
        var snapshot = await db.Snapshots.AsNoTracking()
            .Where(s => s.TenantId == tenant.Id && (s.Status == SnapshotStatus.Completed || s.Status == SnapshotStatus.Partial))
            .OrderByDescending(s => s.CreatedAt).FirstOrDefaultAsync(ct);
        int configItems = 0, configRead = 0;
        long configBytes = 0;
        if (snapshot is null) problems.Add("There is no configuration snapshot to restore from.");
        else
        {
            await context.InfoAsync($"Reading snapshot {snapshot.Id} from {snapshot.CreatedAt:u}");
            var (manifest, manifestError) = await Try(async () =>
                await content.GetDocumentAsync(tenant, snapshot.StorageTargetId, ConfigBackupService.ManifestName(snapshot.Id), ct)
                ?? throw new FileNotFoundException("it's missing from storage"));
            if (manifest is null) problems.Add($"The snapshot's manifest can't be read: {manifestError}.");
            var items = await db.SnapshotItems.AsNoTracking().Where(i => i.SnapshotId == snapshot.Id).Select(i => new { i.ResourceType, i.DisplayName, i.Hash }).ToListAsync(ct);
            configItems = items.Count;
            // Items share content when unchanged; each distinct object is read once.
            var hashes = items.GroupBy(i => i.Hash).ToList();
            for (var n = 0; n < hashes.Count; n++)
            {
                var (bytes, err) = await Try(() => content.GetObjectAsync(tenant, snapshot.StorageTargetId, hashes[n].Key, ct));
                if (bytes is null)
                    foreach (var i in hashes[n]) problems.Add($"{i.ResourceType} '{i.DisplayName}': {err}");
                else
                {
                    configRead += hashes[n].Count();
                    configBytes += bytes.Length;
                }
                if (n % 50 == 0) await context.ReportProgressAsync(0.7 * n / hashes.Count);
            }
            await context.InfoAsync($"Configuration: {configRead} of {configItems} item(s) readable");
        }

        // 2. Data: a random sample of current file and mail versions, every chunk.
        int dataChecked = 0, dataOk = 0;
        long dataBytes = 0;
        if (sample > 0)
        {
            var ids = await db.DataItemVersions.AsNoTracking()
                .Where(v => v.TenantId == tenant.Id && !v.IsFolder && v.SupersededAt == null && v.DeletedAt == null && v.Chunks != "")
                .Select(v => v.Id).ToListAsync(ct);
            var picked = ids.OrderBy(_ => Random.Shared.Next()).Take(sample).ToList();
            var versions = await db.DataItemVersions.AsNoTracking().Where(v => picked.Contains(v.Id)).ToListAsync(ct);
            foreach (var v in versions)
            {
                dataChecked++;
                long size = 0;
                string? failure = null;
                foreach (var chunk in v.Chunks.Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    var (bytes, err) = await Try(() => content.GetObjectAsync(tenant, v.StorageTargetId, chunk, ct));
                    if (bytes is null) { failure = err; break; }
                    size += bytes.Length;
                }
                if (failure is null && size != v.Size) failure = $"read {size} bytes, expected {v.Size}";
                if (failure is null) { dataOk++; dataBytes += size; }
                else problems.Add($"{v.Path.TrimEnd('/')}/{v.Name}: {failure}");
                await context.ReportProgressAsync(0.7 + 0.3 * dataChecked / Math.Max(1, versions.Count));
            }
            if (ids.Count > 0) await context.InfoAsync($"Data: {dataOk} of {dataChecked} sampled file/mail item(s) readable (of {ids.Count})");
        }

        foreach (var p in problems.Take(MaxProblemsLogged)) await context.ErrorAsync(p);
        if (problems.Count > MaxProblemsLogged) await context.ErrorAsync($"…and {problems.Count - MaxProblemsLogged} more");
        var result = new JsonObject
        {
            ["snapshotId"] = snapshot?.Id.ToString(), ["snapshotAt"] = snapshot?.CreatedAt,
            ["configItems"] = configItems, ["configItemsReadable"] = configRead, ["configBytes"] = configBytes,
            ["dataSampled"] = dataChecked, ["dataReadable"] = dataOk, ["dataBytes"] = dataBytes,
            ["problems"] = problems.Count, ["seconds"] = Math.Round(clock.Elapsed.TotalSeconds, 1),
        };
        await context.InfoAsync(problems.Count == 0 ? "Drill passed: everything checked can be restored" : $"Drill found {problems.Count} problem(s)");
        return problems.Count == 0 ? JobOutcome.Success(result) : JobOutcome.Partial(result);
    }

    private static async Task<(T? Value, string? Error)> Try<T>(Func<Task<T>> read) where T : class
    {
        try { return (await read(), null); }
        catch (Exception e) when (e is FileNotFoundException or InvalidDataException or System.Security.Cryptography.CryptographicException or IOException or InvalidOperationException)
        {
            return (null, e.Message);
        }
    }
}
