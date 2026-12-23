using lumibelle.Models;
using lumibelle.Services.AI;
using lumibelle.Services.Production;
using lumibelle.Services.Shots;
using Microsoft.Extensions.DependencyInjection;

namespace Lumibelle.Tests;

public sealed partial class McpEndpointTests
{
    [Theory]
    [InlineData("0", 4, 0L)]
    [InlineData("8744205775357249498", 2, 8744205775357249498L)]
    [InlineData("9223372036854775807", 1, long.MaxValue)]
    public async Task SeedIsExactRequestScopedAndPartOfTheRetryIdentity(string seed, int count, long expected)
    {
        var (project, _) = await ProjectWithShotAsync();
        await using var client = await ConnectAsync(await EnableAsync(approval: true));
        await _app.Services.GetRequiredService<AiJobCoordinator>().SetPausedAsync(AiBackend.ComfyUI, true, Ct);
        var studio = _app.Services.GetRequiredService<IProductionStore>();
        var original = (await studio.LoadAsync(project, Ct)).Compositions.Single();
        var id = Guid.NewGuid();
        var args = new { project, shot = "#1", request_id = id, takes = count, expected_version = original.Version, seed };
        await CallAsync(client, "generate_takes", args);
        await CallAsync(client, "generate_takes", args);
        var changed = await client.CallToolAsync("generate_takes", new Dictionary<string, object?>
        {
            ["project"] = project, ["shot"] = "#1", ["request_id"] = id, ["takes"] = count, ["expected_version"] = original.Version, ["seed"] = "9"
        }, cancellationToken: Ct);
        Assert.True(changed.IsError);
        Assert.Contains("different generation inputs", TextOf(changed));
        Assert.Equal(expected, Assert.Single(_renders.Seeds));
        var after = (await studio.LoadAsync(project, Ct)).Compositions.Single();
        Assert.Equal(original.Seed, after.Seed);
        Assert.Equal(original.Version, after.Version);
    }

    [Theory]
    [InlineData("17", "18")]
    [InlineData("9223372036854775808")]
    [InlineData("1e2")]
    public async Task RefinementBatchValidatesOrderedSeedsBeforePreparingInputs(params string[] seeds)
    {
        var (project, _) = await ProjectWithShotAsync();
        await using var client = await ConnectAsync(await EnableAsync(approval: true));
        var error = await client.CallToolAsync("refine_batch", new Dictionary<string, object?>
        {
            ["project"] = project, ["takes"] = new[] { Guid.NewGuid() }, ["request_id"] = Guid.NewGuid(),
            ["expected_revision"] = 0, ["seeds"] = seeds
        }, cancellationToken: Ct);
        Assert.True(error.IsError);
        Assert.Contains("seed", TextOf(error));
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("1.2")]
    [InlineData("1e3")]
    [InlineData("")]
    [InlineData("9223372036854775808")]
    [InlineData("9223372036854775807")]
    public async Task InvalidOrOverflowingBatchSeedsDoNotCapture(string seed)
    {
        var (project, _) = await ProjectWithShotAsync();
        await using var client = await ConnectAsync(await EnableAsync(approval: true));
        var shot = await CallAsync(client, "get_shot", new { project, shot = "#1" });
        var result = await client.CallToolAsync("generate_takes", new Dictionary<string, object?>
        {
            ["project"] = project, ["shot"] = "#1", ["request_id"] = Guid.NewGuid(), ["takes"] = 2,
            ["expected_version"] = Version(shot), ["seed"] = seed
        }, cancellationToken: Ct);
        Assert.True(result.IsError);
        Assert.Contains("seed", TextOf(result));
        Assert.Empty(_renders.Captured);
    }

    [Fact]
    public async Task SelectedSetupHasStableIdentityPresetKeyAndDiscoveryStatus()
    {
        await ProjectWithShotAsync();
        await using var client = await ConnectAsync(await EnableAsync());
        var options = await CallAsync(client, "list_video_options", new { });
        var active = options.GetProperty("setups").EnumerateArray().Single(s => s.GetProperty("selected").GetBoolean());
        Assert.Equal(options.GetProperty("selectedSetupId").GetGuid(), active.GetProperty("id").GetGuid());
        Assert.Equal(options.GetProperty("selectedSetup").GetString(), active.GetProperty("name").GetString());
        Assert.Equal(options.GetProperty("selectedPresetKey").GetString(), active.GetProperty("presetKey").GetString());
        Assert.True(active.TryGetProperty("ready", out _));
        var generator = (Lumibelle.Testing.MockVideoGenerator)_app.Services.GetRequiredService<IVideoGenerator>();
        generator.Catalog = (await generator.CheckAsync(new AiSettings(), Ct)) with { DiscoverySucceeded = false };
        options = await CallAsync(client, "list_video_options", new { });
        Assert.All(options.GetProperty("setups").EnumerateArray(), s => Assert.False(s.TryGetProperty("ready", out _)));
    }
}
