using System.ComponentModel;
using lumibelle.Models;
using lumibelle.Services.Assets;
using lumibelle.Services.Review;
using lumibelle.Services.Story;
using ModelContextProtocol.Server;
using static lumibelle.Mcp.McpHosting;

namespace lumibelle.Mcp;

[McpServerToolType]
public sealed class ReviewReferenceTools(ReviewQueries queries, IAssetStore assets)
{
    [McpServerTool(Name = "save_reference_image", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Saves an existing take frame or an asset image crop into Assets, without AI generation or GPU spend. Uses the studio's image-copy service, preserving source provenance. Supply assetsRevision as expected_revision. request_id is a new image UUID, reused with identical arguments on retry. asset is the destination asset UUID; to create it, supply new_asset_name and optionally new_asset_category (Reference, Prop, Environment or Character). For a take frame, supply take and frame counted from 1. For a crop, supply parent_asset, parent_image and crop with normalized x, y, width and height between 0 and 1. Save a take frame first, then crop that saved image in a second call. This does not attach the result to any shot; use edit_shot AddPicture afterwards.")]
    public Task<string> SaveReferenceImage(string project, string request_id, string asset, string name, long expected_revision,
        string notes = "", string? new_asset_name = null, string new_asset_category = "Reference",
        string? take = null, int? frame = null, string? parent_asset = null, string? parent_image = null,
        ImageCropRegion? crop = null, CancellationToken ct = default) => Guard(async () =>
    {
        var found = await queries.ProjectAsync(project, ct);
        if (take is not null && (frame is null or < 1 || parent_asset is not null || parent_image is not null || crop is not null) ||
            take is null && (frame is not null || parent_asset is null || parent_image is null || crop is null))
            throw new WorkspaceStoreException("Choose a take and frame counted from 1, or a parent asset, parent image and crop.");
        if (!Enum.TryParse<AssetCategory>(new_asset_category, true, out var category) || !Enum.IsDefined(category))
            throw new WorkspaceStoreException("new_asset_category is Reference, Prop, Environment or Character.");
        var request = new DerivedImageRequest(ReviewActionTools.Id(request_id),
            new(ReviewActionTools.Id(asset), NewAssetName: new_asset_name, NewAssetCategory: category), name, notes,
            TakeId: take is null ? null : ReviewActionTools.Id(take), FrameIndex: frame - 1,
            Parent: parent_asset is null ? null : new(ReviewActionTools.Id(parent_asset), ReviewActionTools.Id(parent_image!)), Crop: crop);
        var saved = await assets.SaveDerivedImageAsync(found.Id, request, expected_revision, ct);
        var image = saved.Library.Assets.FirstOrDefault(a => a.Id == saved.AssetId)?.Images.FirstOrDefault(i => i.Id == saved.ImageId);
        return Text(new { asset = saved.AssetId, image = saved.ImageId, assetsRevision = saved.Library.Revision,
            available = saved.Available, width = image?.Width, height = image?.Height, source = image?.Source });
    });
}
