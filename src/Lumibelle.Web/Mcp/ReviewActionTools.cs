using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using lumibelle.Models;
using lumibelle.Services.AI;
using lumibelle.Services.Review;
using lumibelle.Services.Story;
using ModelContextProtocol.Server;
using static lumibelle.Mcp.McpHosting;

namespace lumibelle.Mcp;

[McpServerToolType]
public sealed class ReviewActionTools(ReviewQueries queries, ReviewActions actions, AiJobCoordinator jobs, IAiJobStore store)
{
    private const string Project = "The project's id or exact name.";
    private const string Kinds = "SetPrompt, MarkPromptReviewed, SetVoice, AddPicture, ReplacePicture, RemovePicture, RemoveReel, AddShotFrame, RemoveShotFrame, SetDuration";
    public static readonly HashSet<string> Writes = ["create_project", "update_project", "save_source", "save_outline", "save_script", "save_asset", "generate_images", "refine_batch", "control_refinement", "prepare_frame", "save_cut", "apply_cut_refinements", "save_coverage", "save_environment_views", "prepare_shot", "save_scene", "save_reel", "generate_reel", "save_keyframes", "extract_voice", "set_default_voice", "edit_shot", "select_take", "trim_take", "generate_takes", "edit_image", "select_image", "save_reference_image", "update_cut", "remove_cut_clip", "cancel_request", "pause_queue", "resume_queue", "resume_request"];
    public const string Off = "Library editing through MCP is turned off. Enable Allow editing this library through MCP under AI settings > Connections > Agent access.";
    public sealed record PromptEdit(string Old, string New);
    public sealed record ImageReference(string Asset, string Image);
    internal static Guid Id(string value) => Guid.TryParse(value, out var id) && id != Guid.Empty ? id : throw new WorkspaceStoreException("Give a nonempty UUID from the read tools.");

    [McpServerTool(Name = "edit_shot", Destructive = true, OpenWorld = false), Description("Applies one prompt, voice, reference or duration change immediately. kind is SetPrompt, MarkPromptReviewed, SetVoice, AddPicture, ReplacePicture, RemovePicture, RemoveReel, AddShotFrame, RemoveShotFrame or SetDuration. Supply expected_version (setup.version) and expected_shots_revision from get_shot. Frames are counted from 1. A SetPrompt change also marks the new prompt reviewed. Use exact take IDs for dependent frames after the earlier take has been chosen.")]
    public Task<string> EditShot(string project, string shot, string kind, long expected_version, long expected_shots_revision,
        string? prompt = null, PromptEdit[]? edits = null, string? character = null, string? voice = null,
        string? asset = null, string? image = null, string? new_asset = null, string? new_image = null,
        string? take = null, int? frame = null, string? frame_position = null, string? frame_name = null,
        double? duration = null, string? reel_binding = null, CancellationToken ct = default) => Guard(async () =>
    {
        if (!Kinds.Split(", ").Contains(kind, StringComparer.OrdinalIgnoreCase)) throw new WorkspaceStoreException("kind is " + Kinds);
        var snapshot = await queries.SnapshotAsync(project, ct);
        var action = new ReviewStepProposal(Enum.Parse<ReviewStepKind>(kind, true), ReviewQueries.Shot(snapshot, shot).Id, "Direct MCP edit")
        {
            Prompt = prompt, Edits = (edits ?? []).Select(e => (e.Old, e.New)).ToArray(),
            CharacterAssetId = OptionalId(character), VoiceId = OptionalId(voice), AssetId = OptionalId(asset), ImageId = OptionalId(image),
            NewAssetId = OptionalId(new_asset), NewImageId = OptionalId(new_image), Duration = duration, ReelBindingId = OptionalId(reel_binding),
            Frame = kind.EndsWith("ShotFrame", StringComparison.OrdinalIgnoreCase) ? Frame(take, frame, frame_position, frame_name, kind.StartsWith("Remove", StringComparison.OrdinalIgnoreCase)) : null
        };
        await actions.ApplyAsync(snapshot, action, expected_version, expected_shots_revision, null, ct);
        var updated = await queries.SnapshotAsync(project, ct);
        return Text(ReviewQueries.ShotDetail(updated, ReviewQueries.Shot(updated, shot)));
    });

    [McpServerTool(Name = "select_take", Destructive = true, OpenWorld = false), Description("Selects the exact take the director agreed to use. Does not update the saved cut. Use the versions from get_shot.")]
    public Task<string> SelectTake(string project, string shot, string take, long expected_version, long expected_shots_revision, CancellationToken ct = default) => Guard(async () =>
    {
        var snapshot = await queries.SnapshotAsync(project, ct);
        await actions.ApplyAsync(snapshot, new(ReviewStepKind.UseTake, ReviewQueries.Shot(snapshot, shot).Id, "Choose take") { TakeId = Id(take) }, expected_version, expected_shots_revision, null, ct);
        var updated = await queries.SnapshotAsync(project, ct);
        return Text(ReviewQueries.ShotDetail(updated, ReviewQueries.Shot(updated, shot)));
    });

    [McpServerTool(Name = "trim_take", Destructive = true, OpenWorld = false), Description("Saves a new trimmed take. first_frame and last_frame are counted from 1 and included. request_id is a new UUID for this trim, reused on retry. Returns its take ID. Select it separately when agreed.")]
    public Task<string> TrimTake(string project, string shot, string take, int first_frame, int last_frame, string request_id, long expected_version, long expected_shots_revision, CancellationToken ct = default) => Guard(async () =>
    {
        if (first_frame < 1 || last_frame < first_frame) throw new WorkspaceStoreException("Give an inclusive frame range starting at 1.");
        var snapshot = await queries.SnapshotAsync(project, ct); var id = Id(request_id);
        await actions.ApplyAsync(snapshot, new(ReviewStepKind.TrimTake, ReviewQueries.Shot(snapshot, shot).Id, "Trim take") { TakeId = Id(take), Trim = new(first_frame - 1, last_frame) }, expected_version, expected_shots_revision, id, ct);
        return Text(new { take = id });
    });

    [McpServerTool(Name = "generate_takes", Destructive = true, OpenWorld = false), Description("Queues one to four video takes using the studio capture and AI queue. Ask for GPU spend unless the director's instruction already authorizes these takes. Supply expected_version from get_shot, exact setup from list_video_options, and a new request_id UUID. Reuse identical arguments and request_id after a lost reply. It returns the same job across retries and reconnects. Returns footage seconds and job ID. Takes remain unselected.")]
    public Task<string> GenerateTakes(string project, string shot, string request_id, long expected_version, int takes = 1, string? setup = null, string? preset = null, string resolution = "Quick",
        [Description("Optional first seed as a decimal string, 0 to 9223372036854775807. Subsequent takes use consecutive seeds. Overrides the setup only for this request.")] string? seed = null,
        CancellationToken ct = default) => Guard(async () =>
    {
        long? firstSeed = null;
        if (seed is not null)
            firstSeed = ReviewGeneration.ParseSeed(seed);
        var snapshot = await queries.SnapshotAsync(project, ct);
        var action = new ReviewStepProposal(ReviewStepKind.GenerateTakes, ReviewQueries.Shot(snapshot, shot).Id, "Direct MCP generation")
        {
            Takes = takes, Setup = setup, Preset = preset, Seed = firstSeed,
            Resolution = Enum.TryParse<VideoResolution>(resolution, true, out var size) && Enum.IsDefined(size) ? size : throw new WorkspaceStoreException("Choose a resolution from list_video_options.")
        };
        var job = await actions.GenerateAsync(snapshot, action, expected_version, Id(request_id), ct);
        return Text(await RequestAsync(snapshot.ProjectId, job.Id, ct));
    });

    [McpServerTool(Name = "edit_image", Destructive = true, OpenWorld = false), Description("Queues one to four image edit candidates through Assets and AI activity. Ask for GPU spend unless already authorized. expected_version is assetsRevision from get_shot. request_id is a new UUID reused with identical arguments on retry. Get the job to discover candidates, then use select_image to keep the agreed image.")]
    public Task<string> EditImage(string project, string asset, string image, string prompt, string request_id, long expected_version, int images = 1, string? model = null, string? preset = null, ImageReference[]? references = null, CancellationToken ct = default) => Guard(async () =>
    {
        var snapshot = await queries.SnapshotAsync(project, ct);
        var action = new ReviewStepProposal(ReviewStepKind.EditImage, null, "Direct MCP image edit")
        {
            AssetId = Id(asset), ImageId = Id(image), Prompt = prompt, Takes = images, Preset = preset,
            Workflow = model is null ? null : Enum.GetValues<ImageWorkflow>().Where(w => w.ToString().Equals(model, StringComparison.OrdinalIgnoreCase) || w.Label().Equals(model, StringComparison.OrdinalIgnoreCase)).Cast<ImageWorkflow?>().FirstOrDefault() ?? throw new WorkspaceStoreException("Choose an image model from list_image_models."),
            References = (references ?? []).Select(r => new AssetImageReference(Id(r.Asset), Id(r.Image))).ToArray()
        };
        var job = await actions.GenerateAsync(snapshot, action, expected_version, Id(request_id), ct);
        return Text(await RequestAsync(snapshot.ProjectId, job.Id, ct));
    });

    [McpServerTool(Name = "select_image", Destructive = true, OpenWorld = false), Description("Keeps an exact image candidate agreed to by the director. expected_revision is assetsRevision from get_shot. Other candidates remain available for review.")]
    public Task<string> SelectImage(string project, string asset, string image, long expected_revision, CancellationToken ct = default) => Guard(async () =>
    {
        var found = await queries.ProjectAsync(project, ct);
        await actions.SelectImageAsync(found.Id, Id(asset), Id(image), expected_revision, ct);
        return Text(new { asset, image, kept = true });
    });

    [McpServerTool(Name = "update_cut", Destructive = true, OpenWorld = false), Description("Points existing saved clips at the selected takes. Keeps current clip order, intentional omissions and unchanged-take trims. Direct refinements keep trims and inserts. Unrelated replacements use the full range. Use apply_cut_refinements to include picture sources. Set add_missing=true only to assemble missing selected shots in shot-list order, or restore an omitted selected shot. Supply expected_revision from get_cut and inspect the resulting ranges before export.")]
    public Task<string> UpdateCut(string project, long expected_revision, bool add_missing = false, CancellationToken ct = default) => Guard(async () =>
    {
        var snapshot = await queries.SnapshotAsync(project, ct);
        await actions.UpdateCutAsync(snapshot, expected_revision, add_missing, ct);
        return Text(ReviewQueries.Cut(await queries.SnapshotAsync(project, ct)));
    });

    [McpServerTool(Name = "remove_cut_clip", Destructive = true, OpenWorld = false), Description("Removes one clip from the saved timeline after the director agrees to omit it. clip is its current position counted from 1, from get_cut. Supply expected_revision so a concurrent edit cannot remove the wrong clip. Keeps its shot, selected take and all generated media in the library. Preview the omission with preview_cut omit_clips first. update_cut preserves the omission by default; add_missing=true explicitly restores missing selected shots.")]
    public Task<string> RemoveCutClip(string project, int clip, long expected_revision, CancellationToken ct = default) => Guard(async () =>
    {
        var found = await queries.ProjectAsync(project, ct);
        await actions.RemoveCutClipAsync(found.Id, clip - 1, expected_revision, ct);
        return Text(ReviewQueries.Cut(await queries.SnapshotAsync(project, ct)));
    });

    [McpServerTool(Name = "get_request", ReadOnly = true, Idempotent = true, OpenWorld = false), Description("Reads state, progress, failure and produced IDs. Video requests include captured settings, exact candidate seedText, prompt SHA-256 and ordered input hashes. Project ownership is checked.")]
    public Task<string> GetRequest(string project, string request, CancellationToken ct = default) => Guard(async () => Text(await RequestAsync((await queries.ProjectAsync(project, ct)).Id, Id(request), ct)));

    [McpServerTool(Name = "wait_for_request", ReadOnly = true, OpenWorld = false), Description("Waits up to 45 seconds for a request version to change or reach a terminal state. Pass version from get_request as after_version. Returns immediately if that change happened between calls.")]
    public Task<string> WaitForRequest(string project, string request, long after_version, int seconds = 30, CancellationToken ct = default) => Guard(async () =>
    {
        if (seconds is < 1 or > 45) throw new WorkspaceStoreException("Wait from 1 to 45 seconds.");
        var found = await queries.ProjectAsync(project, ct); var id = Id(request); var until = DateTime.UtcNow.AddSeconds(seconds);
        while (true)
        {
            var job = await HeaderAsync(found.Id, id, ct);
            if (job.Version != after_version || job.State is AiJobState.Completed or AiJobState.Cancelled or AiJobState.NeedsAttention || DateTime.UtcNow >= until)
                return Text(await RequestAsync(found.Id, id, ct));
            await Task.Delay(500, ct);
        }
    });

    private async Task<AiJobHeader> HeaderAsync(Guid project, Guid id, CancellationToken ct) =>
        (await store.ReadAsync(ct)).Jobs.FirstOrDefault(j => j.Id == id && j.Target.ProjectId == project) ?? throw new WorkspaceStoreException("This project has no such AI request.");
    private async Task<object> RequestAsync(Guid project, Guid id, CancellationToken ct)
    {
        var job = await HeaderAsync(project, id, ct);
        var snapshot = await queries.SnapshotAsync(project.ToString(), ct);
        var payload = await store.ReadSnapshotAsync(job, ct);
        var video = job.Kind is AiJobKind.Video or AiJobKind.ReelVideo && payload.TryGetProperty("snapshot", out _)
            ? payload.Deserialize<AiVideoJobRequest>(AtomicJsonFile.Options) : null;
        var image = job.Kind is AiJobKind.ImageCreate or AiJobKind.ImageEdit && payload.TryGetProperty("settings",out _)
            ? payload.Deserialize<AiImageJobRequest>(AtomicJsonFile.Options) : null;
        return new { id = job.Id, version = job.Version, job.CreatedUtc, job.StartedUtc, job.FinishedUtc, state = job.State.ToString(), recovery = job.Recovery.ToString(), job.CanRetryCaptured, error = job.Error, progress = await jobs.ReadProgressAsync(id, ct),
            footageSeconds = video?.Snapshot.FrameCount / 24d * (job.Batch?.Candidates.Count ?? 1),
            imageGeneration = image == null ? null : new { workflow = image.Workflow.ToString(), image.Profile, image.AspectRatio,
                resolution = image.Create?.Resolution ?? image.Edit?.Resolution,
                promptSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(image.Prompt))),
                inputs = image.Inputs.Select((i,n) => new { position = n + 1, i.Reference, i.Crop,
                    sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(i.Png)) }) },
            generation = video is null ? null : ReviewGeneration.Request(video, job.Batch),
            reels = snapshot.Assets.Reels.Where(r => r.Generation?.JobId == id).Select(r => new { r.Id, r.Name, r.Media }).ToArray(),
            candidates = job.Batch?.Candidates.Select(c => new { c.Number, seed = c.Seed.ToString(CultureInfo.InvariantCulture) }),
            takes = snapshot.Shots.Takes.Where(t => t.AiJobId == id).Select(t => new { id = t.Id, shotId = t.ShotId, frames = t.FrameCount }).ToArray(),
            images = snapshot.Assets.Assets.SelectMany(a => a.Images.Where(i => i.Generation?.AiJobId == id).Select(i => new { asset = a.Id, image = i.Id, pendingReview = i.PendingReview })).ToArray() };
    }
    private static Guid? OptionalId(string? value) => value is null ? null : Id(value);
    private static ReviewFrameSource Frame(string? take, int? frame, string? position, string? name, bool removing)
    {
        if (take is null || frame is < 1) throw new WorkspaceStoreException("Name a take ID and a frame counted from 1.");
        if (removing && (frame is null || position is not null)) throw new WorkspaceStoreException("Remove a shot frame by its exact take and frame number from get_shot.");
        var chosen = position?.Trim().ToLowerInvariant() switch
        {
            "first" => ReviewFramePosition.First, "last" => ReviewFramePosition.Last,
            null => frame is null ? ReviewFramePosition.Last : ReviewFramePosition.Index,
            _ => throw new WorkspaceStoreException("frame_position is first or last.")
        };
        return new() { TakeId = Id(take), Position = chosen, Index = (frame ?? 1) - 1, Name = name ?? "Shot frame" };
    }

}

[McpServerToolType]
public sealed class ReviewControlTools(ReviewQueries queries, AiJobCoordinator jobs)
{
    private const string Providers = "ComfyUI, OpenRouter, Vllm or Codex.";
    private static AiBackend Provider(string value) => Enum.TryParse<AiBackend>(value, true, out var provider) && Enum.IsDefined(provider)
        ? provider : throw new WorkspaceStoreException("Choose a provider: " + Providers);
    [McpServerTool(Name = "cancel_request", Destructive = true, Idempotent = true, OpenWorld = false), Description("Cancels one request in the AI queue, as Cancel request does in AI activity. A running render stops mid-way; AI activity can recover any takes it had finished. The queue is shared with the director's own work, so cancel a request you did not start only when asked. Use get_queue for the ids.")]
    public Task<string> CancelRequest([Description("The request's id, from get_queue.")] string request, CancellationToken ct) => Guard(async () =>
    {
        var id = ReviewActionTools.Id(request);
        var job = jobs.View.Jobs.FirstOrDefault(j => j.Id == id) ?? throw new WorkspaceStoreException("That request is not in the queue. Use get_queue for the ids.");
        await jobs.CancelAsync(job.Id, ct);
        return Text(queries.Queue(job.Target.ProjectId));
    });

    [McpServerTool(Name = "pause_queue", Idempotent = true, OpenWorld = false), Description("Pauses one provider's queue. A running ComfyUI render continues unless cancelled. The queue is shared with the director's work. Resuming requires library edit access and authorization for the waiting requests.")]
    public Task<string> PauseQueue([Description(Providers)] string provider, CancellationToken ct) => Guard(async () =>
    {
        await jobs.SetPausedAsync(Provider(provider), true, ct);
        return Text(queries.Queue());
    });
    [McpServerTool(Name = "resume_queue", OpenWorld = false)]
    [Description("Resumes a paused provider queue on the director's word, so its waiting requests can start and spend GPU time or credits.")]
    public Task<string> ResumeQueue([Description(Providers)] string provider, CancellationToken ct) => Guard(async () =>
    {
        await jobs.SetPausedAsync(Provider(provider), false, ct);
        return Text(queries.Queue());
    });

    [McpServerTool(Name = "resume_request", OpenWorld = false)]
    [Description("On the director's word, picks a request back up as AI activity does: checks a lost render's status, retries its output, continues it, or recovers takes a cancelled render had finished. Continuing can spend GPU time. It does nothing for a request that has nothing to recover.")]
    public Task<string> ResumeRequest([Description("The request's id, from get_queue.")] string request, CancellationToken ct) => Guard(async () =>
    {
        var id = ReviewActionTools.Id(request);
        var job = jobs.View.Jobs.FirstOrDefault(j => j.Id == id) ?? throw new WorkspaceStoreException("That request is not in the queue. Use get_queue for the ids.");
        await jobs.ResumeAsync(job.Id, ct);
        return Text(queries.Queue(job.Target.ProjectId));
    });

}
