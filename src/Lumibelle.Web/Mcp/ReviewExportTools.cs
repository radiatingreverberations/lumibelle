using System.ComponentModel;
using lumibelle.Models;
using lumibelle.Services.Review;
using lumibelle.Services.Shots;
using lumibelle.Services.Story;
using ModelContextProtocol.Server;
using static lumibelle.Mcp.McpHosting;

namespace lumibelle.Mcp;

public sealed record PreviewCandidate(
    [property: Description("The clip to replace in the saved cut, counted from 1.")] int Clip,
    [property: Description("An available take of that clip's shot, from list_takes.")] string Take,
    [property: Description("First candidate frame to keep, counted from 1. Omit for the first frame.")] int? FirstFrame = null,
    [property: Description("Last candidate frame to keep, included. Omit for the last frame.")] int? LastFrame = null);

[McpServerToolType]
public sealed class ReviewExportTools(ReviewQueries queries, ICutStore cuts, ICutExporter exporter, IHttpContextAccessor http)
{
    public sealed record Insert(Guid Take, int First, int Last, int Destination);
    public sealed record Clip(Guid Id, Guid Take, int First, int Last, Insert[]? Inserts = null);

    [McpServerTool(Name = "save_cut", Destructive = true, OpenWorld = false)]
    [Description("Save the complete ordered cut. Use stable clip UUIDs. First and last are inclusive frame numbers from 1. Picture-only inserts keep base sound and subtitles. Destination is the one-based frame in the untrimmed base take. Omit inserts to preserve them, send [] to clear.")]
    public Task<string> SaveCut(string project, long expected_revision, Clip[] clips, CancellationToken ct) => Guard(async () =>
    {
        var s = await queries.SnapshotAsync(project,ct);
        if (s.Cut.Revision != expected_revision) throw new WorkspaceConflictException();
        var next = clips.Select(item =>
        {
            var take = ReviewQueries.Take(s,item.Take.ToString());
            var owner = s.Row(take.ShotId) ?? throw new WorkspaceStoreException("Missing shot.");
            var old = s.Cut.Clips.SingleOrDefault(x => x.Id == item.Id);
            return CutClip.From(owner.Coverage,take) with { Id = item.Id, StartFrame = item.First-1, EndFrameExclusive = item.Last,
                Inserts = item.Inserts?.Select(p => new PictureInsert(p.Take,p.First-1,p.Last,p.Destination-1)).ToList() ?? old?.Inserts };
        }).ToList();
        var saved = await cuts.SaveAsync(s.ProjectId,next,expected_revision,ct);
        return Text(new { saved.Revision, count = saved.Clips.Count, seconds = saved.Clips.Sum(c => c.Duration) });
    });

    [McpServerTool(Name = "get_cut_refinements", ReadOnly = true, OpenWorld = false)]
    [Description("List each source used in the Cut, including picture inserts, and available direct refinements or originals with matching frame count and rate. Pass source and target pairs to export_cut or apply_cut_refinements.")]
    public Task<string> CutRefinementsForProject(string project, CancellationToken ct) => Guard(async () =>
    {
        var s = await queries.SnapshotAsync(project, ct);
        return Text(new
        {
            s.Cut.Revision,
            sources = CutRefinements.Choices(s.Cut, s.Shots).Select(c => new
            {
                source = c.Source.Id, c.Source.ShotId, c.Source.FrameCount, c.Source.Fps,
                original = c.Original?.Id,
                refinements = c.Children.Select(t => new { target = t.Id, t.Width, t.Height, t.CreatedUtc,
                    outputAudio = t.Refinement is { } latent && RefinementPolicy.KeepsAudio(latent.Mode) ? "retained" : "regenerated" })
            })
        });
    });

    [McpServerTool(Name = "apply_cut_refinements", Destructive = true, OpenWorld = false)]
    [Description("Save exact source/target pairs from get_cut_refinements for all uses, including inserts. Preserves order, trims, timing, clip identities and shot selections. Omitted sources stay unchanged. Supply the saved Cut revision.")]
    public Task<string> ApplyCutRefinements(string project, long expected_revision, CutTakeLink[] refinements, CancellationToken ct) => Guard(async () =>
    {
        if (refinements.Length == 0) throw new WorkspaceStoreException("Choose at least one source and target.");
        var s = await queries.SnapshotAsync(project, ct);
        if (s.Cut.Revision != expected_revision) throw new WorkspaceConflictException();
        var clips = CutRefinements.Apply(s.Cut, s.Shots, refinements);
        var saved = await cuts.SaveAsync(s.ProjectId, clips, expected_revision, ct);
        return Text(new { saved.Revision, count = saved.Clips.Count, seconds = saved.Clips.Sum(c => c.Duration), refinements });
    });

    [McpServerTool(Name = "export_cut", OpenWorld = false), Description("Exports the saved cut to MP4 through Lumibelle's normal exporter. Changes no project data and uses no GPU. Returns a temporary download URL. Optional first_clip and last_clip are counted from 1 and included; omit both for the whole film. For a temporary refined export, pass refinements as source/target pairs from get_cut_refinements and expected_revision. A long cut can take several minutes.")]
    public Task<string> ExportCut(string project, int? first_clip = null, int? last_clip = null,
        CutTakeLink[]? refinements = null, long? expected_revision = null, CancellationToken ct = default) => Guard(async () =>
    {
        var found = await queries.ProjectAsync(project, ct);
        var cut = await cuts.LoadAsync(found.Id, ct);
        CutExportRange? range = null;
        if (first_clip is not null || last_clip is not null)
        {
            if (first_clip is not >= 1 || last_clip is null || last_clip < first_clip || last_clip > cut.Clips.Count)
                throw new WorkspaceStoreException($"Give first_clip and last_clip within this cut's {cut.Clips.Count} clips, counted from 1.");
            range = new(first_clip.Value - 1, last_clip.Value - 1);
        }
        if (expected_revision.HasValue && expected_revision != cut.Revision) throw new WorkspaceConflictException();
        if (refinements?.Length > 0)
        {
            if (expected_revision == null) throw new WorkspaceStoreException("Supply expected_revision from get_cut_refinements.");
            range = (range ?? new CutExportRange(0, cut.Clips.Count - 1)) with { Refinements = refinements };
        }
        var result = await exporter.ExportAsync(found.Id, cut.Revision, range, ct);
        var origin = http.HttpContext is { } context ? $"{context.Request.Scheme}://{context.Request.Host}" : "";
        return Text(new { download = origin + result.Url, fileName = result.FileName, expires = result.ExpiresUtc, cutRevision = result.Revision, refinements });
    });

    [McpServerTool(Name = "preview_cut", OpenWorld = false), Description("Exports a playable MP4 excerpt with candidate takes temporarily substituted or clips omitted. Changes no selections or saved cut, uses no GPU. Neighbours keep the saved cut's exact take, order and trims. Direct refinements keep trims and inserts. Other candidates default to full take duration. To audition revised trims over a refined edition, supply refinements and expected_revision as for export_cut. Pairs are applied before candidate trims. Optional firstFrame and lastFrame are counted from 1 and included. omit_clips names original saved-cut positions counted from 1, inside first_clip..last_clip. Supply candidates, omit_clips or both; a clip cannot be both replaced and omitted. Use to review an edit before saving it.")]
    public Task<string> PreviewCut(string project, int first_clip, int last_clip, PreviewCandidate[]? candidates = null, int[]? omit_clips = null,
        CutTakeLink[]? refinements = null, long? expected_revision = null, CancellationToken ct = default) => Guard(async () =>
    {
        var snapshot = await queries.SnapshotAsync(project, ct);
        if (expected_revision.HasValue && expected_revision != snapshot.Cut.Revision) throw new WorkspaceConflictException();
        if (refinements?.Length > 0 && expected_revision == null)
            throw new WorkspaceStoreException("Supply expected_revision from get_cut_refinements.");
        if (first_clip < 1 || last_clip < first_clip || last_clip > snapshot.Cut.Clips.Count)
            throw new WorkspaceStoreException($"Give first_clip and last_clip within this cut's {snapshot.Cut.Clips.Count} clips, counted from 1.");
        if (candidates is not { Length: > 0 } && omit_clips is not { Length: > 0 }) throw new WorkspaceStoreException("Name a candidate take or a clip to omit from the preview.");
        var replacements = (candidates ?? []).Select(c => new CutPreviewReplacement(c.Clip - 1, ReviewQueries.Take(snapshot, c.Take).Id,
            c.FirstFrame is { } first ? first - 1 : null, c.LastFrame)).ToArray();
        var range = new CutExportRange(first_clip - 1, last_clip - 1) {
            OmittedClips = (omit_clips ?? []).Select(i => i - 1).ToArray(), Refinements = refinements ?? [] };
        var result = await exporter.PreviewAsync(snapshot.ProjectId, snapshot.Cut.Revision, range, replacements, ct);
        var origin = http.HttpContext is { } context ? $"{context.Request.Scheme}://{context.Request.Host}" : "";
        return Text(new { download = origin + result.Url, fileName = result.FileName, expires = result.ExpiresUtc,
            cutRevision = result.Revision, preview = true, firstClip = first_clip, lastClip = last_clip, candidates, omitClips = omit_clips, refinements });
    });
}
