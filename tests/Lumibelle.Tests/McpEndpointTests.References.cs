using System.Text.Json;
using lumibelle.Models;
using lumibelle.Services.Assets;
using Microsoft.Extensions.DependencyInjection;

namespace Lumibelle.Tests;

public sealed partial class McpEndpointTests
{
    [Fact]
    public async Task ReferenceCropUsesStudioSavesProvenanceRetriesAndConflicts()
    {
        var (project, _) = await ProjectWithShotAsync();
        var assets = _app.Services.GetRequiredService<IAssetStore>();
        var parent = new ReferenceAsset { Id = Guid.NewGuid(), Name = "Room" };
        var library = await assets.SaveAsync(new() { ProjectId = project, Assets = [parent] }, 0, Ct);
        using var png = new MemoryStream(AssetStoreTests.Png(100, 80));
        library = await assets.AddImageAsync(project, parent.Id, png, new("room.png", [], AssetImageOrigin.Imported), library.Revision, Ct);
        var destination = Guid.NewGuid(); var image = Guid.NewGuid();
        var args = new { project, asset = destination, request_id = image, name = "Plain pipe", new_asset_name = "Mantel pipe", new_asset_category = "Prop",
            expected_revision = library.Revision, parent_asset = parent.Id, parent_image = library.Assets[0].Images[0].Id,
            crop = new { x = .5, y = .25, width = .5, height = .5 } };
        await using var client = await ConnectAsync(await EnableAsync());
        var denied = await client.CallToolAsync("save_reference_image", JsonSerializer.SerializeToElement(args).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value), cancellationToken: Ct);
        Assert.True(denied.IsError);
        Assert.Equal(library.Revision, (await assets.LoadAsync(project, Ct)).Revision);

        await EnableAsync(approval: true);
        var saved = await CallAsync(client, "save_reference_image", args);
        Assert.Equal(destination, saved.GetProperty("asset").GetGuid());
        Assert.Equal(image, saved.GetProperty("image").GetGuid());
        Assert.Equal(50, saved.GetProperty("width").GetInt32());
        Assert.Equal(40, saved.GetProperty("height").GetInt32());
        Assert.Equal(parent.Id, saved.GetProperty("source").GetProperty("crop").GetProperty("assetId").GetGuid());
        var retry = await CallAsync(client, "save_reference_image", args);
        Assert.Equal(saved.GetProperty("assetsRevision").GetInt64(), retry.GetProperty("assetsRevision").GetInt64());
        library = await assets.LoadAsync(project, Ct);
        Assert.Equal(AssetCategory.Prop, library.Assets.Single(a => a.Id == destination).Category);
        Assert.Single(library.Assets.Single(a => a.Id == destination).Images);

        var shot = await CallAsync(client, "get_shot", new { project, shot = "#1" });
        var detail = await CallAsync(client, "edit_shot", new { project, shot = "#1", kind = "AddPicture", asset = destination, image,
            expected_version = Version(shot), expected_shots_revision = ShotsRevision(shot) });
        var picture = detail.GetProperty("pictures").EnumerateArray().Single(p => p.GetProperty("imageId").GetGuid() == image);
        Assert.Equal("Mantel pipe", picture.GetProperty("asset").GetString());
        Assert.Equal("Plain pipe", picture.GetProperty("imageName").GetString());

        var stale = JsonSerializer.SerializeToElement(args).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
        stale["request_id"] = Guid.NewGuid(); stale["asset"] = Guid.NewGuid();
        var conflict = await client.CallToolAsync("save_reference_image", stale, cancellationToken: Ct);
        Assert.True(conflict.IsError);
        Assert.Contains("changed", TextOf(conflict));
        stale["request_id"] = image; stale["asset"] = destination; stale["name"] = "Different pipe";
        var mismatch = await client.CallToolAsync("save_reference_image", stale, cancellationToken: Ct);
        Assert.True(mismatch.IsError);
        Assert.Contains("different inputs", TextOf(mismatch));
        Assert.Empty(_renders.Captured);
    }

    [Fact]
    public async Task ReferenceFrameRejectsZeroAndMixedSourcesBeforeSaving()
    {
        var (project, _) = await ProjectWithShotAsync();
        await using var client = await ConnectAsync(await EnableAsync(approval: true));
        foreach (var args in new[] {
            new { project, request_id = Guid.NewGuid(), asset = Guid.NewGuid(), name = "Frame", expected_revision = 0, take = Guid.NewGuid(), frame = 0, parent_asset = (Guid?)null },
            new { project, request_id = Guid.NewGuid(), asset = Guid.NewGuid(), name = "Frame", expected_revision = 0, take = Guid.NewGuid(), frame = 1, parent_asset = (Guid?)Guid.NewGuid() }
        })
        {
            var result = await client.CallToolAsync("save_reference_image", JsonSerializer.SerializeToElement(args).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value), cancellationToken: Ct);
            Assert.True(result.IsError);
            Assert.Contains("counted from 1", TextOf(result));
        }
        Assert.Empty((await _app.Services.GetRequiredService<IAssetStore>().LoadAsync(project, Ct)).Assets);
    }
}
