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
public sealed class ReelTools(ReviewQueries queries, IAssetStore assets, IAssetReelStore store,
    IReferenceVideoStore videos, IVoiceStore voices, IAiSettingsStore settings, ReviewActions actions,
    AiReelCapture capture, ReviewLinks links, IHttpContextAccessor http)
{
    private static AssetReferenceReel Find(AssetLibrary library, Guid reel) =>
        library.Reels.SingleOrDefault(r => r.Id == reel) ?? throw new WorkspaceStoreException("Choose a reel from list_reels.");

    [McpServerTool(Name = "list_reels", ReadOnly = true, OpenWorld = false)]
    [Description("Reel drafts, generated footage, selected keyframes, voice excerpts and character defaults. Filter by owner asset if needed.")]
    public Task<string> List(string project, Guid? asset = null, CancellationToken ct = default) => Guard(async () =>
    {
        var doc = await assets.LoadAsync((await queries.ProjectAsync(project,ct)).Id,ct);
        return Text(new { doc.Revision,
            drafts = doc.ReelDrafts.Where(d => asset == null || d.AssetId == asset).Select(d => new {
                d.Id, d.Revision, d.AssetId, d.Name, framing = d.Framing.ToString(), d.Prompt, d.UseGuidance,
                d.GenerationPreset, d.Images, d.Duration, d.Line, d.VoiceDescription }),
            reels = doc.Reels.Where(r => asset == null || r.AssetId == asset).Select(r => new {
                r.Id, r.AssetId, r.Name, r.Media, r.Keyframes, r.UseGuidance, r.Generation?.JobId,
                seed = r.Generation?.Seed.ToString(System.Globalization.CultureInfo.InvariantCulture), r.Generation?.Recipe.Prompt }),
            voices = doc.Voices.Where(v => asset == null || v.AssetId == asset).Select(v => new {
                v.Id, v.AssetId, v.Name, v.Start, v.ExcerptDuration, v.SourceReel, isDefault = doc.Assets.Any(a => a.Id == v.AssetId && a.DefaultVoiceId == v.Id) }) });
    });

    [McpServerTool(Name = "save_reel", Destructive = true, OpenWorld = false)]
    [Description("Author a complete reel recipe from an asset image. Supply a stable draft UUID and its revision (0 for new). Framing examples include CharacterVoiceReference, CharacterFacePriority, CharacterCapture, EnvironmentFullSet, EnvironmentWalkthrough and PropOrbit. Omit prompt to compose the native preset. Supply a line for speech.")]
    public Task<string> Save(string project, Guid draft, Guid asset, Guid image, string name, string framing, long expected_revision,
        string? line = null, string? voice_description = null, double? duration = null, string? prompt = null, string? guidance = null,
        string aspect = "16:9", string preset = "fusion-lite4", string resolution = "Quick", CancellationToken ct = default) => Guard(async () =>
    {
        var id = (await queries.ProjectAsync(project,ct)).Id;
        var library = await assets.LoadAsync(id,ct);
        var owner = library.Assets.SingleOrDefault(a => a.Id == asset) ?? throw new WorkspaceStoreException("Choose an existing asset.");
        var d = ReferenceReels.DraftFromImage(owner,image,library);
        if (!Enum.TryParse<ReelFraming>(framing,true,out var view) || !ReferenceReels.Framings(d).Contains(view) ||
            !Enum.TryParse<VideoResolution>(resolution,true,out var size) || !Enum.IsDefined(size))
            throw new WorkspaceStoreException("Choose a supported resolution and framing for this asset.");
        if (ReferenceReels.IsCameraReel(d)) ReferenceReels.SelectCameraPreset(d,view);
        else
        {
            ReferenceReels.SelectCharacterPreset(d,view);
            d.Voice = null;
            d.VoiceMode = string.IsNullOrWhiteSpace(line) ? ReelVoiceMode.Silent : ReelVoiceMode.NewVoice;
            d.Line = line ?? "";
            d.VoiceDescription = voice_description;
        }
        d.Id = draft;
        d.Name = name;
        d.Duration = duration ?? d.Duration;
        d.Aspect = aspect;
        d.GenerationPreset = preset;
        d.Resolution = size;
        var pair = prompt == null ? ReferenceReels.Preset(d,library) : new ReelPromptPair(prompt,guidance ?? "");
        d.Prompt = pair.Prompt;
        d.UseGuidance = guidance ?? pair.UseGuidance;
        ReferenceReels.Validate(d,true);
        var saved = await store.SaveDraftAsync(id,d,expected_revision,ct);
        return Text(new { saved.Id, saved.Revision, saved.Prompt, saved.UseGuidance, saved.Duration, saved.GenerationPreset });
    });

    [McpServerTool(Name = "generate_reel", Destructive = true, OpenWorld = false)]
    [Description("Capture a saved reel revision for the local render queue. Reuse the request UUID and arguments for retries.")]
    public Task<string> Generate(string project, Guid draft, long expected_revision, Guid request_id, int count = 1, CancellationToken ct = default) => Guard(async () =>
    {
        var id = (await queries.ProjectAsync(project,ct)).Id;
        var job = await actions.SubmitAsync(id,request_id,new { id, draft, expected_revision, count },
            () => capture.CaptureAsync(request_id,ReviewRenderQueue.Origin,id,draft,expected_revision,count,ct),ct);
        return Text(new { job.Id, state = job.State.ToString() });
    });

    public sealed record Pick(int Frame, string Name, string Notes = "", Guid? Id = null, ImageCropRegion? Crop = null);

    [McpServerTool(Name = "save_keyframes", Destructive = true, OpenWorld = false)]
    [Description("Replace the selected keyframes of a reel. Frames are counted from 1. Keep each pick's UUID to retain its identity. Use the library revision from list_reels.")]
    public Task<string> Keyframes(string project, Guid reel, long expected_revision, Pick[] picks, CancellationToken ct) => Guard(async () =>
    {
        var id = (await queries.ProjectAsync(project,ct)).Id;
        var r = Find(await assets.LoadAsync(id,ct),reel);
        var catalog = await videos.FrameCatalogAsync(id,r.Media,(await settings.LoadAsync(ct)).H3,ct);
        var set = new ReelKeyframeSet();
        foreach (var p in picks)
        {
            if (p.Frame < 1 || p.Frame > catalog.Timestamps.Count) throw new WorkspaceStoreException("Frame outside reel.");
            set.Frames.Add(new() { Id = p.Id ?? Guid.NewGuid(), Name = p.Name, Notes = p.Notes, Crop = p.Crop,
                Frame = new(r.Media.Id,catalog.Source,p.Frame-1,catalog.Timestamps[p.Frame-1]) });
        }
        var doc = await store.SaveKeyframesAsync(id,r,set,expected_revision,ct);
        return Text(new { doc.Revision, set.Frames });
    });

    [McpServerTool(Name = "extract_voice", Destructive = true, OpenWorld = false)]
    [Description("Extract a character recording from a reel with an excerpt in seconds. Audition using get_media. Use the revision from list_reels.")]
    public Task<string> Voice(string project, Guid reel, string name, double start, double end, long expected_revision,
        bool make_default = false, CancellationToken ct = default) => Guard(async () =>
    {
        var id = (await queries.ProjectAsync(project,ct)).Id;
        var doc = await assets.LoadAsync(id,ct);
        if (doc.Revision != expected_revision) throw new WorkspaceConflictException();
        var r = Find(doc,reel);
        await using var source = await videos.OpenAsync(id,r.Media.Id,ct) ?? throw new WorkspaceStoreException("Missing reel.");
        var staged = await voices.StageReelVoiceAsync(id,reel,source.Content,(await settings.LoadAsync(ct)).H3,ct);
        try
        {
            var saved = await voices.CommitVoiceAsync(id,staged.Id,name,start,end,make_default,expected_revision,ct);
            return Text(new { saved.Revision, recording = saved.Voices.ExceptBy(doc.Voices.Select(v => v.Id), v => v.Id).Single().Id });
        }
        finally { await voices.CancelVoiceImportAsync(id,staged.Id,CancellationToken.None); }
    });

    [McpServerTool(Name = "set_default_voice", Destructive = true, OpenWorld = false)]
    [Description("Set or clear a character's default recording. Existing shot choices stay as captured.")]
    public Task<string> Default(string project, Guid asset, long expected_revision, Guid? recording = null, CancellationToken ct = default) => Guard(async () =>
    {
        var saved = await voices.SetDefaultVoiceAsync((await queries.ProjectAsync(project,ct)).Id,asset,recording,expected_revision,ct);
        return Text(new { saved.Revision, recording });
    });

    [McpServerTool(Name = "get_media", ReadOnly = true, OpenWorld = false)]
    [Description("Get a temporary loopback playback URL for one take, reel, keyframe or voice UUID. A voice returns the assigned excerpt. Use kind recording for the full recording. Keyframes include saved crops. With a reel, optionally supply its frame counted from 1.")]
    public Task<string> Media(string project, string kind, Guid id, int? frame = null, CancellationToken ct = default) => Guard(async () =>
    {
        var projectId = (await queries.ProjectAsync(project,ct)).Id;
        var doc = await assets.LoadAsync(projectId,ct);
        var key = kind.ToLowerInvariant();
        ReelFrameIdentity? still = null;
        Guid media = id;
        ImageCropRegion? crop = null;
        ReelAudioExcerpt? excerpt = null;
        if (key == "reel")
        {
            var r = Find(doc,id);
            media = r.Media.Id;
            if (frame is int f)
            {
                var catalog = await videos.FrameCatalogAsync(projectId,r.Media,(await settings.LoadAsync(ct)).H3,ct);
                if (f < 1 || f > catalog.Timestamps.Count) throw new WorkspaceStoreException("Frame outside reel.");
                still = new(media,catalog.Source,f-1,catalog.Timestamps[f-1]);
            }
        }
        else if (key == "keyframe")
        {
            var pick = doc.Reels.SelectMany(r => r.Keyframes?.Frames ?? []).FirstOrDefault(f => f.Id == id)
                ?? throw new WorkspaceStoreException("Unknown keyframe.");
            still = pick.Frame;
            crop = pick.Crop;
        }
        else if (key is "voice" or "recording")
        {
            var recording = doc.Voices.SingleOrDefault(v => v.Id == id)
                ?? throw new WorkspaceStoreException("Unknown recording.");
            if (key == "voice") excerpt = new(recording.Start, recording.ExcerptDuration);
        }
        else if (key != "take") throw new WorkspaceStoreException("Unknown media kind.");
        else _ = ReviewQueries.Take(await queries.SnapshotAsync(project, ct), id.ToString());
        var context = http.HttpContext ?? throw new WorkspaceStoreException("Missing HTTP context.");
        return Text(links.Issue(context, projectId, key, media, still, crop, excerpt));
    });
}
