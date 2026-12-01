using System.Text.Json.Nodes;
using Mbr.Core.Abstractions;
using Mbr.Core.Model;
using Mbr.Infrastructure.Backup;

namespace Mbr.Infrastructure.AzureConfig;

/// <summary>An item protected by an Azure Backup (Recovery Services) vault.</summary>
public record AzureProtectedItem(string Id, string Name, string WorkloadType, string? SourceResourceId, string SubscriptionId, string Vault,
    string? Policy, string? ProtectionState, string? LastBackupStatus, DateTimeOffset? LastBackupTime, string? Health, bool NeedsAttention, string? Reason);

/// <summary>A virtual machine that no vault protects.</summary>
public record AzureUnprotectedVm(string Id, string Name, string SubscriptionId, string ResourceGroup, string? Location);

public record AzureBackupStatusResult(DateTimeOffset CheckedAt, IReadOnlyList<AzureProtectedItem> Items, IReadOnlyList<AzureUnprotectedVm> UnprotectedVms, string? Error);

/// <summary>
/// The data inside Azure resources (VM disks, databases, file shares) is Azure Backup's job, not MBR's. This reports what Azure
/// Backup protects, how its last backups went, and which VMs no vault protects, with Azure Resource Graph (Reader is enough).
/// </summary>
public sealed class AzureBackupStatus(TenantSessionFactory sessions)
{
    public const string ResourceGraphPath = "https://management.azure.com/providers/Microsoft.ResourceGraph/resources?api-version=2022-10-01";
    /// <summary>A backup older than this counts as missed (daily policies run once a day; this allows for one late run).</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(36);

    public const string ProtectedItemsQuery =
        "recoveryservicesresources | where type =~ 'microsoft.recoveryservices/vaults/backupfabrics/protectioncontainers/protecteditems' " +
        "| project id, subscriptionId, properties";
    public const string VirtualMachinesQuery =
        "resources | where type =~ 'microsoft.compute/virtualmachines' | project id, name, subscriptionId, resourceGroup, location";

    public async Task<AzureBackupStatusResult> GetAsync(Tenant tenant, CancellationToken ct, DateTimeOffset? now = null)
    {
        var at = now ?? DateTimeOffset.UtcNow;
        try
        {
            var arm = sessions.Create(tenant, AppRole.Backup).Arm;
            var items = (await QueryAsync(arm, ProtectedItemsQuery, ct)).Select(r => ToItem(r, at)).ToList();
            var protectedIds = items.Select(i => i.SourceResourceId).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            var vms = (await QueryAsync(arm, VirtualMachinesQuery, ct))
                .Where(v => v["id"]?.ToString() is { } id && !protectedIds.Contains(id))
                .Select(v => new AzureUnprotectedVm(v["id"]!.ToString(), v["name"]?.ToString() ?? "", v["subscriptionId"]?.ToString() ?? "",
                    v["resourceGroup"]?.ToString() ?? "", v["location"]?.ToString()))
                .OrderBy(v => v.SubscriptionId).ThenBy(v => v.ResourceGroup).ThenBy(v => v.Name).ToList();
            return new AzureBackupStatusResult(at, items.OrderByDescending(i => i.NeedsAttention).ThenBy(i => i.Vault).ThenBy(i => i.Name).ToList(), vms, null);
        }
        catch (Exception e) when (e is ApiException or InvalidOperationException or HttpRequestException)
        {
            return new AzureBackupStatusResult(at, [], [], e.Message);
        }
    }

    private static AzureProtectedItem ToItem(JsonNode row, DateTimeOffset now)
    {
        var id = row["id"]?.ToString() ?? "";
        var p = row["properties"] ?? new JsonObject();
        var state = p["protectionState"]?.ToString();
        var last = p["lastBackupStatus"]?.ToString();
        DateTimeOffset? lastTime = DateTimeOffset.TryParse(p["lastBackupTime"]?.ToString(), out var t) && t.Year > 1 ? t : null;
        var health = p["healthStatus"]?.ToString();

        // Stopped or paused protection is a deliberate choice, so only active protection (or an error) is judged.
        var active = state is null || state.Equals("Protected", StringComparison.OrdinalIgnoreCase) || state.Equals("IRPending", StringComparison.OrdinalIgnoreCase);
        string? reason = null;
        if (state is not null && state.Equals("ProtectionError", StringComparison.OrdinalIgnoreCase)) reason = "Protection error";
        else if (!active) reason = null;
        else if (last is not null && !last.Equals("Completed", StringComparison.OrdinalIgnoreCase) && !last.Equals("Healthy", StringComparison.OrdinalIgnoreCase)) reason = $"Last backup: {last}";
        else if (lastTime is null) reason = "No backup has run yet";
        else if (now - lastTime > MaxAge) reason = $"No backup for {(int)(now - lastTime.Value).TotalHours} hours";

        var parts = id.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var vaultIndex = Array.FindIndex(parts, s => s.Equals("vaults", StringComparison.OrdinalIgnoreCase));
        return new AzureProtectedItem(id, p["friendlyName"]?.ToString() ?? parts.LastOrDefault() ?? id, p["workloadType"]?.ToString() ?? p["protectedItemType"]?.ToString() ?? "",
            p["sourceResourceId"]?.ToString(), row["subscriptionId"]?.ToString() ?? "", vaultIndex >= 0 && vaultIndex + 1 < parts.Length ? parts[vaultIndex + 1] : "",
            p["policyName"]?.ToString(), state, last, lastTime, health, reason != null, reason);
    }

    /// <summary>Runs a Resource Graph query over every subscription the app can read, following skip tokens.</summary>
    private static async Task<List<JsonNode>> QueryAsync(IApiClient arm, string query, CancellationToken ct)
    {
        var rows = new List<JsonNode>();
        string? skipToken = null;
        do
        {
            var options = new JsonObject { ["resultFormat"] = "objectArray", ["$top"] = 1000 };
            if (skipToken != null) options["$skipToken"] = skipToken;
            var r = await arm.SendAsync(HttpMethod.Post, ResourceGraphPath, new JsonObject { ["query"] = query, ["options"] = options }, ct: ct);
            foreach (var row in r?["data"] as JsonArray ?? []) if (row != null) rows.Add(row.DeepClone());
            skipToken = r?["$skipToken"]?.ToString();
        } while (!string.IsNullOrEmpty(skipToken) && rows.Count < 50_000);
        return rows;
    }
}
