using System.Text.Json.Nodes;
using Mbr.Infrastructure.AzureConfig;
using Mbr.Infrastructure.Demo;
using Mbr.Tests.Fakes;

namespace Mbr.Tests;

public class AzureBackupStatusTests
{
    private const string Sub = "11111111-1111-1111-1111-111111111111";
    private static string Vm(string rg, string name) => $"/subscriptions/{Sub}/resourceGroups/{rg}/providers/Microsoft.Compute/virtualMachines/{name}";
    private static string Item(string name) =>
        $"/subscriptions/{Sub}/resourceGroups/rg-backup/providers/Microsoft.RecoveryServices/vaults/rsv-prod/backupFabrics/Azure/protectionContainers/iaasvmcontainerv2;rg;{name}/protectedItems/vm;iaasvmcontainerv2;rg;{name}";

    private static JsonObject Protected(string name, string state, string? last, DateTimeOffset? at) => new()
    {
        ["id"] = Item(name), ["subscriptionId"] = Sub,
        ["properties"] = new JsonObject
        {
            ["friendlyName"] = name, ["workloadType"] = "VM", ["sourceResourceId"] = Vm("rg-web", name).ToLowerInvariant(), // Resource Graph lower-cases IDs
            ["protectionState"] = state, ["lastBackupStatus"] = last, ["lastBackupTime"] = at?.ToString("o"), ["policyName"] = "DailyPolicy",
        },
    };

    [Fact]
    public async Task Reports_failed_missed_and_unprotected_backups()
    {
        using var app = new TestApp();
        var client = app.CreateClient();
        var tenant = await app.AddTenantAsync();
        var now = DateTimeOffset.UtcNow;
        var queries = new List<string>();
        app.Arm.On(HttpMethod.Post, "/providers/Microsoft.ResourceGraph/resources", (_, body) =>
        {
            var query = JsonNode.Parse(body!)!["query"]!.GetValue<string>();
            queries.Add(query);
            var data = query.StartsWith("recoveryservicesresources")
                ? new JsonArray(
                    Protected("web1", "Protected", "Completed", now.AddHours(-3)),
                    Protected("web2", "Protected", "Failed", now.AddHours(-3)),
                    Protected("web3", "Protected", "Completed", now.AddDays(-3)),
                    Protected("old1", "ProtectionStopped", "Completed", now.AddDays(-90)))
                : new JsonArray(
                    new JsonObject { ["id"] = Vm("rg-web", "web1"), ["name"] = "web1", ["subscriptionId"] = Sub, ["resourceGroup"] = "rg-web" },
                    new JsonObject { ["id"] = Vm("rg-web", "web2"), ["name"] = "web2", ["subscriptionId"] = Sub, ["resourceGroup"] = "rg-web" },
                    new JsonObject { ["id"] = Vm("rg-dev", "dev1"), ["name"] = "dev1", ["subscriptionId"] = Sub, ["resourceGroup"] = "rg-dev", ["location"] = "westeurope" });
            return InMemoryGraph.Json(new JsonObject { ["data"] = data, ["totalRecords"] = data.Count });
        });

        var r = JsonNode.Parse(await client.GetStringAsync($"/api/tenants/{tenant.Id}/azure/backup"))!;
        Assert.Null(r["error"]);
        var items = r["items"]!.AsArray();
        Assert.Equal(4, items.Count);
        var attention = items.Where(i => i!["needsAttention"]!.GetValue<bool>()).ToDictionary(i => i!["name"]!.GetValue<string>(), i => i!["reason"]!.GetValue<string>());
        Assert.Equal(2, attention.Count);
        Assert.Equal("Last backup: Failed", attention["web2"]);
        Assert.StartsWith("No backup for 7", attention["web3"]);
        Assert.All(items, i => Assert.Equal("rsv-prod", i!["vault"]!.GetValue<string>()));
        Assert.Equal("dev1", Assert.Single(r["unprotectedVms"]!.AsArray())!["name"]!.GetValue<string>());
        Assert.Equal(2, queries.Count);
    }

    [Fact]
    public async Task Without_azure_access_the_error_is_returned()
    {
        using var app = new TestApp();
        var client = app.CreateClient();
        var tenant = await app.AddTenantAsync();
        app.Arm.On(HttpMethod.Post, "/providers/Microsoft.ResourceGraph/resources", (_, _) =>
            InMemoryGraph.Error(System.Net.HttpStatusCode.Forbidden, "AuthorizationFailed", "The client does not have authorization"));
        var r = JsonNode.Parse(await client.GetStringAsync($"/api/tenants/{tenant.Id}/azure/backup"))!;
        Assert.Contains("authorization", r["error"]!.GetValue<string>());
        Assert.Empty(r["items"]!.AsArray());
    }
}
