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
public sealed class RefinementTools(ReviewQueries queries, RefinementBatchWorkflow batches, AiVideoJobCapture capture, IAiJobStore jobs)
{
    [McpServerTool(Name = "refine_batch", Destructive = true, OpenWorld = false)]
    [Description("Prepare a persistent video-based refinement batch for exact take UUIDs. Default held for inspection. Use start_now for automatic submission. Downstream references use earlier refined pictures when available. Output sound is regenerated. No selections change.")]
    public Task<string> Queue(string project, Guid request_id, Guid[] takes, long expected_revision, string resolution = "Preview",
        string preset = "standard", bool start_now = false, bool use_refined_frames = true, string? instructions = null,
        [Description("Optional exact decimal seed strings, one per take in the same order. Omit to choose independent seeds.")] string[]? seeds = null,
        CancellationToken ct = default) => Guard(async () =>
    {
        if (!VideoResolutions.TryParse(resolution,out var size) || !H3Presets.Offered.Contains(preset) ||
            request_id == Guid.Empty || takes.Length == 0 || takes.Distinct().Count() != takes.Length)
            throw new WorkspaceStoreException("Choose a supported preset, resolution, request UUID and distinct takes.");
        if (seeds != null && seeds.Length != takes.Length)
            throw new WorkspaceStoreException("Supply one seed per take in the same order.");
        var exact = seeds?.Select(ReviewGeneration.ParseSeed).ToArray();
        var s = await queries.SnapshotAsync(project,ct);
        var existing = (await batches.LoadAsync(s.ProjectId,ct)).Runs.SingleOrDefault(r => r.Id == request_id);
        // An omitted instruction must replay the captured default across upgrades.
        var note = instructions ?? existing?.Items.FirstOrDefault()?.Options.Instructions ?? MotionReferencePolicy.DefaultInstructions;
        var intent = ShotDirections.Hash(new { takes, expected_revision, size, preset, start_now, use_refined_frames, note });
        if (exact != null) intent = ShotDirections.Hash(new { intent, exact });
        if (existing == null)
        {
            if (s.Shots.Revision != expected_revision) throw new WorkspaceConflictException();
            List<RefinementBatchEntry> entries = [];
            foreach (var id in takes)
            {
                var t = ReviewQueries.Take(s,id.ToString());
                var draft = await capture.PrepareMotionReferenceAsync(s.ProjectId,id,ct);
                var options = new MotionReferenceOptions(draft,draft.Source.BasePrompt,note,size,Seed: exact?[entries.Count],SaveLosslessFrames:true) { GenerationPreset = preset };
                entries.Add(new(RefinementSourceKind.Take,id,t.Snapshot.Shot.Title,options));
            }
            existing = await batches.CreateAsync(s.ProjectId,ReviewRenderQueue.Origin,
                new(request_id,"",start_now,entries,use_refined_frames) { RequestFingerprint = intent },ct);
        }
        if (existing.RequestFingerprint != intent) throw new WorkspaceStoreException("A different batch uses this request ID.");
        return await Status(project,request_id,ct);
    });

    [McpServerTool(Name = "get_refinements", ReadOnly = true, OpenWorld = false)]
    [Description("Read batch progress, item and job IDs, retained and upgraded frames, preparation notes, errors and result IDs.")]
    public Task<string> Status(string project, Guid? batch = null, CancellationToken ct = default) => Guard(async () =>
    {
        var doc = await batches.LoadAsync((await queries.ProjectAsync(project,ct)).Id,ct);
        var queue = (await jobs.ReadAsync(ct)).Jobs;
        return Text(doc.Runs.Where(r => batch == null || r.Id == batch).Select(r => new {
            r.Id, r.Name, state = r.State.ToString(), r.UseRefinedFrames, r.CreatedUtc,
            items = RefinementBatchWorkflow.View(r,queue).Select(view => new {
                view.Item.Id, view.Item.SourceId, view.Item.Name, stage = view.Stage.ToString(), view.Item.ResultId,
                view.Item.WaitingForItemId, view.Item.Notice, recovery = view.Job?.Recovery.ToString(), view.Item.Adjustments, error = view.Item.Error ?? view.Job?.Error,
                resolution = view.Item.Options.Resolution.ToString(), view.Item.Options.GenerationPreset,
                seed = view.Item.Options.Seed?.ToString(System.Globalization.CultureInfo.InvariantCulture), outputAudio = "regenerated" }) }));
    });

    [McpServerTool(Name = "control_refinement", Destructive = true, OpenWorld = false)]
    [Description("Start or pause a video refinement batch, or retry failed items. Confirmed terminal failures start a new job with the captured settings and seed. Action is start, pause or retry_failed.")]
    public Task<string> Control(string project, Guid batch, string action, CancellationToken ct) => Guard(async () =>
    {
        var id = (await queries.ProjectAsync(project,ct)).Id;
        switch (action)
        {
            case "start": await batches.StartAsync(id,batch,ct); break;
            case "pause": await batches.PauseAsync(id,batch,ct); break;
            case "retry_failed": await batches.RetryFailedAsync(id,batch,ct); break;
            default: throw new WorkspaceStoreException("Choose start, pause or retry_failed.");
        }
        return await Status(project,batch,ct);
    });
}
