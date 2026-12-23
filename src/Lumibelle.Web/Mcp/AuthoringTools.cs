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
public sealed class AuthoringTools(IProjectStore projects, ReviewQueries queries, FileSourceStore sources,
    IScriptStore scripts, IProjectAiPreferencesStore preferences, IAssetStore assets, AiImageJobCapture images, ReviewActions actions)
{
    private static void Check(bool valid, string message)
    {
        if (!valid) throw new WorkspaceStoreException(message);
    }

    [McpServerTool(Name = "create_project", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Create a new project with no imported material. Use a fresh request_id UUID as the project ID. Reuse identical inputs on retry. style is Photographic, Anime, Illustration, ThreeDimensional, Custom or Unspecified.")]
    public Task<string> CreateProject(Guid request_id, string name, string? description = null, string aspect = "16:9",
        string style = "Unspecified", string direction = "", CancellationToken ct = default) => Guard(async () =>
    {
        var p = await projects.CreateAsync(new(name, description) { OperationId = request_id, VideoAspect = aspect, VisualStyle = Style(style, direction) }, ct);
        return Text(p);
    });

    private static VisualStyle Style(string style, string direction) =>
        Enum.TryParse<VisualStylePreset>(style, true, out var preset) && Enum.IsDefined(preset)
            ? new() { Preset = preset, Direction = direction } : throw new WorkspaceStoreException("Unknown visual style.");

    [McpServerTool(Name = "get_project", ReadOnly = true, OpenWorld = false)]
    [Description("Project settings and current workspace revisions, including empty projects.")]
    public Task<string> Project(string project, CancellationToken ct) => Guard(async () =>
    {
        var p = await queries.ProjectAsync(project, ct);
        var prefs = await preferences.LoadAsync(p.Id, ct);
        return Text(new { project = p, fingerprint = ShotDirections.Hash(p), revision = prefs.VisualStyleRevision, style = prefs.VisualStyle?.Preset.ToString(),
            direction = prefs.VisualStyle?.Direction, assetsRevision = (await assets.LoadAsync(p.Id,ct)).Revision,
            scriptRevision = (await scripts.LoadAsync(p.Id,ct)).Revision, sourceRevision = (await sources.LoadAsync(p.Id,ct)).SourceRevision });
    });

    [McpServerTool(Name = "update_project", Destructive = true, OpenWorld = false)]
    [Description("Update either project details (name, description, aspect) or visual style (style, direction) using get_project versions.")]
    public Task<string> UpdateProject(string project, string fingerprint, long expected_revision, string? name = null,
        string? description = null, string? aspect = null, string? style = null, string? direction = null, CancellationToken ct = default) => Guard(async () =>
    {
        var p = await queries.ProjectAsync(project,ct);
        if (ShotDirections.Hash(p) != fingerprint) throw new WorkspaceConflictException();
        if (style is not null || direction is not null)
        {
            Check(name is null && description is null && aspect is null, "Update style separately from project details.");
            var old = (await preferences.LoadAsync(p.Id,ct)).VisualStyle;
            await preferences.SetVisualStyleAsync(p.Id,Style(style ?? old?.Preset.ToString() ?? "Unspecified",direction ?? old?.Direction ?? ""),expected_revision,ct);
        }
        else await projects.UpdateAsync(p,new(name ?? p.Name, description ?? p.Description,aspect),ct);
        return await Project(p.Id.ToString(),ct);
    });

    [McpServerTool(Name = "get_source", ReadOnly = true, OpenWorld = false)]
    [Description("Read the original manuscript, adaptation direction and outlines. Optional zero-based UTF-16 text offset and length.")]
    public Task<string> Source(string project, int offset = 0, int length = 500000, CancellationToken ct = default) => Guard(async () =>
    {
        var doc = await sources.LoadAsync((await queries.ProjectAsync(project,ct)).Id, ct);
        Check(offset >= 0 && offset <= doc.Text.Length && length >= 0, "Invalid source range.");
        return Text(new { doc.Title, doc.SourceRevision, doc.Revision, doc.Direction, offset, doc.Text.Length,
            text = doc.Text.Substring(offset,Math.Min(length,doc.Text.Length-offset)),
            outlines = doc.Runs.Where(r => r.Reviewed != null || r.Proposal != null).Select(r =>
                new { r.Id, state = r.State.ToString(), stale = SourceAnalysis.Stale(doc,r), r.ReviewRevision, outline = r.Reviewed ?? r.Proposal }) });
    });

    [McpServerTool(Name = "save_source", Destructive = true, OpenWorld = false)]
    [Description("Save original text separately from Script. Use sourceRevision from get_source.")]
    public Task<string> SaveSource(string project, long expected_revision, string title, string text, string direction = "", CancellationToken ct = default) => Guard(async () =>
    {
        var doc = await sources.SaveAsync((await queries.ProjectAsync(project,ct)).Id, expected_revision,title,text,direction,ct);
        return Text(new { doc.SourceRevision, doc.Revision, doc.Text.Length });
    });

    [McpServerTool(Name = "save_outline", Destructive = true, OpenWorld = false)]
    [Description("Save a directly authored adaptation as a new accepted outline. Use revision from get_source. Each sequence uses sources [1], the captured manuscript.")]
    public Task<string> SaveOutline(string project, long expected_revision, Guid request_id, SourceOutline outline, CancellationToken ct) => Guard(async () =>
    {
        Check(request_id != Guid.Empty, "Choose a nonempty outline ID.");
        var id = (await queries.ProjectAsync(project,ct)).Id;
        var updated = await sources.UpdateAsync(id, doc =>
        {
            if (doc.Runs.SingleOrDefault(r => r.Id == request_id) is { } existing)
            {
                Check(ShotDirections.Hash(existing.Proposal) == ShotDirections.Hash(outline) && !SourceAnalysis.Stale(doc,existing), "This ID already belongs to a different outline.");
                return Task.FromResult(doc);
            }
            if (doc.Revision != expected_revision) throw new WorkspaceConflictException();
            Check(!string.IsNullOrWhiteSpace(doc.Text), "Save a manuscript first.");
            SourceAnalysis.ValidateOutline(outline,[1]);
            var run = new SourceAnalysisRun { Id = request_id, Title = doc.Title, Direction = doc.Direction, Text = doc.Text,
                Fingerprint = SourceAnalysis.Fingerprint(doc.Title,doc.Text,doc.Direction), TabId = ReviewRenderQueue.Origin,
                Model = new(AiBackend.Codex,"mcp-author","Direct MCP authorship"), PromptBudget = 3000,
                Chunks = [new(1,doc.Title,0,doc.Text.Length)], State = SourceRunState.Accepted, Proposal = outline, Reviewed = outline };
            return Task.FromResult(FileSourceStore.Replace(doc,run));
        },ct);
        return Text(new { id = request_id, updated.Revision });
    });

    [McpServerTool(Name = "get_script", ReadOnly = true, OpenWorld = false)]
    [Description("Get the screenplay in order, stable block IDs and revision. Act and Scene headings define the outline.")]
    public Task<string> Script(string project, CancellationToken ct) => Guard(async () =>
    {
        var d = await scripts.LoadAsync((await queries.ProjectAsync(project,ct)).Id,ct);
        return Text(new { d.Revision, blocks = d.Blocks.Select(b => new { b.Id, kind = b.Kind.ToString(), b.Text, b.Spans }) });
    });

    public sealed record Block(string Kind, string? Text = null, Guid? Id = null, ScriptSpan[]? Spans = null);
    [McpServerTool(Name = "save_script", Destructive = true, OpenWorld = false)]
    [Description("Save the complete ordered screenplay with recovery. Keep existing block IDs when revising. For each block use kind Act, Scene, Action, Character, Dialogue, Parenthetical or Transition and text or formatted spans. Omit IDs for fresh blocks.")]
    public Task<string> SaveScript(string project, long expected_revision, Block[] blocks, CancellationToken ct) => Guard(async () =>
    {
        var doc = await scripts.LoadAsync((await queries.ProjectAsync(project,ct)).Id,ct);
        var next = blocks.Select(b =>
        {
            Check(Enum.TryParse<ScriptBlockKind>(b.Kind,true,out var kind) && Enum.IsDefined(kind), "Unknown script block kind.");
            var old = doc.Blocks.FirstOrDefault(x => x.Id == b.Id);
            return new ScriptBlock { Id = b.Id ?? Guid.NewGuid(), Kind = kind,
                Spans = b.Text is not null && b.Text != old?.Text ? [new(b.Text)] : b.Spans?.ToList() ?? old?.Spans ?? [new(b.Text ?? "")] };
        }).ToList();
        var saved = await scripts.SaveAsync(doc with { Blocks = next },expected_revision,"Before MCP screenplay revision",ct);
        return await Script(saved.ProjectId.ToString(),ct);
    });

    [McpServerTool(Name = "save_asset", Destructive = true, OpenWorld = false)]
    [Description("Create or update a Character, Environment, Prop or Reference. Use a fresh UUID or an existing asset id, and assetsRevision. Supply looks with stable IDs to add or edit character appearances.")]
    public Task<string> SaveAsset(string project, Guid asset, long expected_revision, string name, string category,
        string description = "", string guidance = "", CharacterLook[]? looks = null, CancellationToken ct = default) => Guard(async () =>
    {
        var doc = await assets.LoadAsync((await queries.ProjectAsync(project,ct)).Id,ct);
        Check(asset != Guid.Empty && Enum.TryParse<AssetCategory>(category,true,out _) && !string.IsNullOrWhiteSpace(name),"Choose a valid asset ID, name and category.");
        var kind = Enum.Parse<AssetCategory>(category,true);
        var old = doc.Assets.SingleOrDefault(a => a.Id == asset);
        Check(Enum.IsDefined(kind) && (old is null || old.Category == kind), "The category must match this asset.");
        var merged = old?.Looks.ToList() ?? [];
        foreach (var l in looks ?? [])
        {
            var i = merged.FindIndex(x => x.Id == l.Id);
            if (i < 0) merged.Add(l); else merged[i] = l;
        }
        var a = (old ?? new ReferenceAsset { Id = asset, Name = name, Category = kind, CreatedUtc = DateTimeOffset.UtcNow }) with
        { Name = name, Description = description, PreservationGuidance = guidance, Looks = merged, UpdatedUtc = DateTimeOffset.UtcNow };
        if (old is null) doc.Assets.Add(a); else doc.Assets[doc.Assets.IndexOf(old)] = a;
        var saved = await assets.SaveAsync(doc, expected_revision,ct);
        return Text(new { asset, assetsRevision = saved.Revision, a.Looks });
    });

    [McpServerTool(Name = "generate_images", Destructive = true, OpenWorld = false)]
    [Description("Queue local text-to-image candidates for an asset. Pass assetsRevision, a create-capable local model, aspect, and a new request_id UUID. Replay identical arguments to resume. Inspect get_request and get_asset_image before select_image.")]
    public Task<string> Images(string project, Guid asset, long expected_revision, Guid request_id, string prompt, string model,
        string aspect = "16:9", int? resolution = null, int count = 1, Guid? look = null, string? seed = null, CancellationToken ct = default) => Guard(async () =>
    {
        var id = (await queries.ProjectAsync(project,ct)).Id;
        Check(Enum.TryParse<ImageWorkflow>(model,true,out var workflow) && Enum.IsDefined(workflow) &&
            workflow is not (ImageWorkflow.CodexImages or ImageWorkflow.MiniMaxH3), "Choose a local creation workflow.");
        var job = await actions.SubmitAsync(id,request_id,new { id, asset, expected_revision, prompt, model, aspect, resolution, count, look, seed },async () =>
        {
            var doc = await assets.LoadAsync(id,ct);
            if (doc.Revision != expected_revision) throw new WorkspaceConflictException();
            var owner = doc.Assets.SingleOrDefault(x => x.Id == asset) ?? throw new WorkspaceStoreException("Choose an existing asset.");
            Check(seed is null || seed.All(char.IsAsciiDigit) && long.TryParse(seed,out _),"Invalid seed.");
            return await images.CreateAsync(request_id, ReviewRenderQueue.Origin,asset,new() { ProjectId = id,
                Workflow = workflow, Prompt = prompt, Count = count, PendingReview = true, AspectRatio = aspect,
                Resolution = resolution ?? (workflow == ImageWorkflow.MiniMaxH3Image ? 2048 : 1024), Look = LookPolicy.Capture(owner,look), Seed = seed is null ? null : long.Parse(seed) },ct);
        },ct);
        return Text(new { job.Id, state = job.State.ToString() });
    });
}
