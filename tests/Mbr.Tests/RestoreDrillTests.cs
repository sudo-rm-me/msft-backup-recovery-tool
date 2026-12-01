using System.Text.Json.Nodes;
using Mbr.Core.Abstractions;
using Mbr.Tests.Fakes;
using Microsoft.Extensions.DependencyInjection;

namespace Mbr.Tests;

public class RestoreDrillTests
{
    private static async Task<(TestApp App, HttpClient Client, Mbr.Core.Model.Tenant Tenant)> BackedUpAsync()
    {
        var app = new TestApp();
        var client = app.CreateClient();
        var tenant = await app.AddTenantAsync();
        var seeded = FakeTenantData.Seed(app.Graph);
        var drive = app.Graph.AddDrive($"users/{seeded.UserId}", "OneDrive");
        drive.PutFile("/Reports/q1.docx", "Q1 numbers");
        drive.PutFile("/notes.txt", "hello");
        await app.RunJobAsync(client, "backup.config", tenant.Id, new { workloads = new[] { "intune", "entra" } });
        await app.RunJobAsync(client, "backup.data", tenant.Id, new { kinds = new[] { "OneDrive" } });
        return (app, client, tenant);
    }

    [Fact]
    public async Task A_drill_reads_the_whole_snapshot_and_sampled_files_and_passes()
    {
        var (app, client, tenant) = await BackedUpAsync();
        using var _ = app;
        var job = await app.RunJobAsync(client, "drill.restore", tenant.Id);
        Assert.Equal("Succeeded", job["status"]!.GetValue<string>());
        var r = job["result"]!;
        Assert.True(r["configItems"]!.GetValue<int>() > 0);
        Assert.Equal(r["configItems"]!.GetValue<int>(), r["configItemsReadable"]!.GetValue<int>());
        Assert.Equal(2, r["dataSampled"]!.GetValue<int>());
        Assert.Equal(2, r["dataReadable"]!.GetValue<int>());
        Assert.Equal(0, r["problems"]!.GetValue<int>());

        var report = JsonNode.Parse(await client.GetStringAsync("/api/reports/protection"))!;
        var row = report["tenants"]!.AsArray().Single(t => t!["tenantId"]!.GetValue<string>() == tenant.Id.ToString())!;
        Assert.Equal("Succeeded", row["lastRestoreDrillStatus"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_missing_object_fails_the_drill_and_shows_in_the_report()
    {
        var (app, client, tenant) = await BackedUpAsync();
        using var _ = app;
        // Lose one file's content from storage (as if someone deleted it from the bucket).
        var version = app.Db(db => db.DataItemVersions.First(v => v.Name == "notes.txt"));
        using (var scope = app.Services.CreateScope())
        {
            var content = scope.ServiceProvider.GetRequiredService<ITenantContentStore>();
            await content.DeleteObjectAsync(app.Db(db => db.Tenants.Single(t => t.Id == tenant.Id)), version.StorageTargetId, version.Chunks.Split(',')[0]);
        }

        var job = await app.RunJobAsync(client, "drill.restore", tenant.Id, new { dataSample = 100 });
        Assert.Equal("PartiallySucceeded", job["status"]!.GetValue<string>());
        Assert.Equal(1, job["result"]!["problems"]!.GetValue<int>());
        Assert.Equal(1, job["result"]!["dataReadable"]!.GetValue<int>());

        var report = JsonNode.Parse(await client.GetStringAsync("/api/reports/protection"))!;
        var row = report["tenants"]!.AsArray().Single(t => t!["tenantId"]!.GetValue<string>() == tenant.Id.ToString())!;
        Assert.Contains(row["problems"]!.AsArray(), p => p!.GetValue<string>().StartsWith("The last restore drill"));
    }
}
