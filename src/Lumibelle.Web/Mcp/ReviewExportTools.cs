using System.ComponentModel;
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
    [McpServerTool(Name = "export_cut", OpenWorld = false), Description("Exports the saved cut to MP4 through Lumibelle's normal exporter. Changes no project data and uses no GPU. Returns a temporary download URL. Optional first_clip and last_clip are counted from 1 and included; omit both for the whole film. A long cut can take several minutes.")]
    public Task<string> ExportCut(string project, int? first_clip = null, int? last_clip = null, CancellationToken ct = default) => Guard(async () =>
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
        var result = await exporter.ExportAsync(found.Id, cut.Revision, range, ct);
        var origin = http.HttpContext is { } context ? $"{context.Request.Scheme}://{context.Request.Host}" : "";
        return Text(new { download = origin + result.Url, fileName = result.FileName, expires = result.ExpiresUtc, cutRevision = result.Revision });
    });

    [McpServerTool(Name = "preview_cut", OpenWorld = false), Description("Exports a playable MP4 excerpt with candidate takes temporarily substituted or clips omitted. Changes no selections or saved cut, uses no GPU. Neighbours keep the saved cut's exact take, order and trims. candidates default to full take duration; optional firstFrame and lastFrame are counted from 1 and included. omit_clips names original saved-cut positions counted from 1, inside first_clip..last_clip. Supply candidates, omit_clips or both; a clip cannot be both replaced and omitted. Use to review an edit before saving it.")]
    public Task<string> PreviewCut(string project, int first_clip, int last_clip, PreviewCandidate[]? candidates = null, int[]? omit_clips = null, CancellationToken ct = default) => Guard(async () =>
    {
        var snapshot = await queries.SnapshotAsync(project, ct);
        if (first_clip < 1 || last_clip < first_clip || last_clip > snapshot.Cut.Clips.Count)
            throw new WorkspaceStoreException($"Give first_clip and last_clip within this cut's {snapshot.Cut.Clips.Count} clips, counted from 1.");
        if (candidates is not { Length: > 0 } && omit_clips is not { Length: > 0 }) throw new WorkspaceStoreException("Name a candidate take or a clip to omit from the preview.");
        var replacements = (candidates ?? []).Select(c => new CutPreviewReplacement(c.Clip - 1, ReviewQueries.Take(snapshot, c.Take).Id,
            c.FirstFrame is { } first ? first - 1 : null, c.LastFrame)).ToArray();
        var range = new CutExportRange(first_clip - 1, last_clip - 1) { OmittedClips = (omit_clips ?? []).Select(i => i - 1).ToArray() };
        var result = await exporter.PreviewAsync(snapshot.ProjectId, snapshot.Cut.Revision, range, replacements, ct);
        var origin = http.HttpContext is { } context ? $"{context.Request.Scheme}://{context.Request.Host}" : "";
        return Text(new { download = origin + result.Url, fileName = result.FileName, expires = result.ExpiresUtc,
            cutRevision = result.Revision, preview = true, firstClip = first_clip, lastClip = last_clip, candidates, omitClips = omit_clips });
    });
}
