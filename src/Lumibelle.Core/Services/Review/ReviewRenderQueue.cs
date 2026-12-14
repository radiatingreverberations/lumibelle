using lumibelle.Models;
using lumibelle.Services.AI;
using lumibelle.Services.Assets;
using lumibelle.Services.Production;
using lumibelle.Services.Shots;
using lumibelle.Services.Story;

namespace lumibelle.Services.Review;

/// <summary>Captures render inputs for direct MCP actions. The app's queue in production; a stand-in under test.</summary>
public interface IReviewRenderQueue
{
    /// <summary>Captures the request with the same checks as Generate takes in Shots. A refusal is a <see cref="WorkspaceStoreException"/>.</summary>
    Task<AiJobSubmission> CaptureAsync(Guid id, Guid projectId, ProductionComposition setup, int takes, VideoResolution? resolution, string? preset, CancellationToken ct);
    /// <summary>Captures an image edit with the same checks as the Assets studio.</summary>
    Task<AiJobSubmission> CaptureEditAsync(Guid id, Guid assetId, ReferenceEditRequest request, IReadOnlyList<AssetImageReference> references, CancellationToken ct);
    Task EnqueueAsync(AiJobSubmission request, CancellationToken ct);
    Task CancelAsync(Guid jobId, CancellationToken ct);
    /// <summary>
    /// The request's state, or null when the queue no longer lists it. Until the queue has been read after a restart, every
    /// request counts as waiting: an unread queue lists nothing, which must not be taken for a lost request.
    /// </summary>
    AiJobState? State(Guid jobId);
}

public sealed class ReviewRenderQueue(AiVideoJobCapture capture, AiImageJobCapture images, AiJobCoordinator jobs) : IReviewRenderQueue
{
    /// <summary>The queue's origin for requests MCP started; no browser tab owns them.</summary>
    public static readonly Guid Origin = new("7d0c5a3e-2f0b-4c57-9a55-0c1e5f6b7a11");
    public Task<AiJobSubmission> CaptureAsync(Guid id, Guid projectId, ProductionComposition setup, int takes, VideoResolution? resolution, string? preset, CancellationToken ct) => resolution is not null || preset is not null
        ? capture.CaptureCompositionWithPresetAsync(id, Origin, projectId, setup.Id, setup.Version, takes, setup.Seed, preset ?? H3Presets.Key(setup.Shot), resolution, ct: ct, generationSetupVersion: setup.GenerationSetupVersion)
        : capture.CaptureCompositionAsync(id, Origin, projectId, setup.Id, setup.Version, takes, setup.Seed, ct, setup.GenerationSetupVersion);
    public Task<AiJobSubmission> CaptureEditAsync(Guid id, Guid assetId, ReferenceEditRequest request, IReadOnlyList<AssetImageReference> references, CancellationToken ct) =>
        images.EditAsync(id, Origin, assetId, request, references, ct);
    public async Task EnqueueAsync(AiJobSubmission request, CancellationToken ct) => await jobs.EnqueueAsync(request, ct);
    public Task CancelAsync(Guid jobId, CancellationToken ct) => jobs.CancelAsync(jobId, ct);
    public AiJobState? State(Guid jobId) => jobs.Loaded ? jobs.View.Jobs.FirstOrDefault(j => j.Id == jobId)?.State : AiJobState.Waiting;
}
