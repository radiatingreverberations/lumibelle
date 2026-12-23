using ModelContextProtocol.Protocol;
using System.ComponentModel;
using lumibelle.Models;
using lumibelle.Services;
using lumibelle.Services.AI;
using lumibelle.Services.Assets;
using lumibelle.Services.Production;
using lumibelle.Services.Review;
using lumibelle.Services.Shots;
using lumibelle.Services.Story;
using ModelContextProtocol.Server;
using static lumibelle.Mcp.McpHosting;

namespace lumibelle.Mcp;

[McpServerToolType]
public sealed class FrameTools(ReviewQueries queries, IShotStore shots, IProductionStore production, ContinuityFrames frames)
{
    [McpServerTool(Name = "prepare_frame", Destructive = true, OpenWorld = false)]
    [Description("Preview an ordinary continuity picture and optionally attach or update it. Frame counted from 1. Mode Original, Masked (neutral grey) or Cleaned (local FLUX.2 Klein edit). Coordinates normalized to the whole frame before crop. Rectangle uses two opposite corners. For attachment supply shot, expected_version, expected_revision and optionally the preview hash. Never changes starting frames.")]
    public Task<IEnumerable<ContentBlock>> Prepare(string project, string take, int frame, string mode = "Original",
        MaskStroke[]? strokes = null, ImageCropRegion? crop = null, string instructions = "", int edge_blend = 3,
        string seed = "1", string? shot = null, long? expected_version = null, long? expected_revision = null,
        string? preview_hash = null, string name = "Continuity", CancellationToken ct = default) => Guard<IEnumerable<ContentBlock>>(async () =>
    {
        if (!Enum.TryParse<FrameMode>(mode,true,out var operation) || !long.TryParse(seed,out var number) || number < 0)
            throw new WorkspaceStoreException("Choose a supported mode and decimal seed.");
        var s = await queries.SnapshotAsync(project,ct);
        var source = ReviewQueries.Take(s,take);
        if (frame < 1 || frame > source.FrameCount) throw new WorkspaceStoreException("Frame outside take.");
        var c = shot == null ? null : ReviewQueries.Shot(s,shot).Setup?.Copy() ?? throw new WorkspaceStoreException("Prepare the destination shot first.");
        if (c != null && (c.Version != expected_version || s.Shots.Revision != expected_revision)) throw new WorkspaceConflictException();
        var previous = c?.Shot.ShotFrames.FirstOrDefault(x => x.TakeId == source.Id && x.Frame == frame-1);
        var binding = new ShotContinuityFrame(previous?.Id ?? Guid.NewGuid(),source.Id,frame-1,name);
        var original = await ProductionInputs.PreparedAsync(s.ProjectId,binding,shots,ct);
        var recipe = await frames.RecipeAsync(operation,crop,strokes ?? [],instructions,edge_blend,number,ct);
        binding = binding with { Preparation = recipe };
        var picture = operation == FrameMode.Original && crop == null ? original :
            await shots.PrepareFrameAsync(s.ProjectId,binding,original.Bytes,ct);
        if (preview_hash != null && preview_hash != picture.Hash) throw new WorkspaceStoreException("The prepared image changed. Preview it again.");
        if (c != null)
        {
            binding = binding with { Preparation = operation == FrameMode.Original && crop == null ? null : recipe with { ResultHash = picture.Hash } };
            if (previous == null) c.Shot.ShotFrames.Add(binding);
            else c.Shot.ShotFrames[c.Shot.ShotFrames.IndexOf(previous)] = binding;
            c = (await production.SaveAsync(s.ProjectId,c,c.Version,ct)).Compositions.Single(x => x.Id == c.Id);
        }
        return [new TextContentBlock { Text = Text(new { take = source.Id, frame, recipe, cleanupSeed = recipe.Recipe == null ? null : ReviewGeneration.Seed(recipe.Recipe.Seed), picture.Hash, picture.Milliseconds, picture.Reused,
            originalHash = original.Hash, version = c?.Version }) }, ImageContentBlock.FromBytes(original.Bytes,"image/png"),
            ImageContentBlock.FromBytes(picture.Bytes,"image/png")];
    });
}
