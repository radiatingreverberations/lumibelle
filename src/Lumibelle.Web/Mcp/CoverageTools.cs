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
public sealed class CoverageTools(ReviewQueries queries, IScriptStore scripts, IShotStore shots, IProductionStore production, AiTextJobCapture sources)
{
    private static object View(EnvironmentViewCandidate view) => new
    {
        view.Id, view.Name, view.Approved, view.Notes, view.Sha256, image = view.Image?.MediaId,
        reel = view.Reel?.Id, keyframe = view.Keyframe?.Id, frame = view.Keyframe?.Frame.Index + 1
    };

    [McpServerTool(Name = "list_environment_views", ReadOnly = true, OpenWorld = false)]
    [Description("Inspect an environment's available images and reel keyframes with exact hashes. Use get_asset_image or get_media to see the picture. No text model is called.")]
    public Task<string> Views(string project, Guid asset, CancellationToken ct) => Guard(async () =>
    {
        var pool = await sources.CaptureEnvironmentSourcesAsync((await queries.ProjectAsync(project, ct)).Id, asset, ct);
        return Text(new { pool.AssetId, pool.AssetName, pool.Guidance, pool.SourceFingerprint, pool.Unavailable,
            views = pool.Candidates.Select(View) });
    });

    [McpServerTool(Name = "save_environment_views", Destructive = true, OpenWorld = false)]
    [Description("Update the selected scene's planning views and staging constraints without changing shot generation inputs. Use exact view IDs and source_fingerprint from list_environment_views.")]
    public Task<string> SaveViews(string project, Guid scene, Guid asset, string source_fingerprint, string[] views, string constraints,
        long expected_revision, long script_revision, CancellationToken ct) => Guard(async () =>
    {
        var id = (await queries.ProjectAsync(project, ct)).Id;
        var doc = await shots.LoadAsync(id, ct);
        if (doc.Revision != expected_revision) throw new WorkspaceConflictException();
        var script = await scripts.CaptureSourceAsync(id, script_revision, ct) ?? throw new WorkspaceStoreException("Save a screenplay first.");
        var section = ScriptStructure.Sections(script.Blocks).SingleOrDefault(x => x.Id == scene && x.Kind == ScriptBlockKind.Scene)
            ?? throw new WorkspaceStoreException("Choose an existing scene.");
        var pool = await sources.CaptureEnvironmentSourcesAsync(id, asset, ct);
        if (source_fingerprint != pool.SourceFingerprint) throw new WorkspaceConflictException();
        var selection = new DraftingEnvironmentSetup
        {
            AssetId = asset, Constraints = constraints,
            Views = views.Select(key => pool.Candidates.SingleOrDefault(view => view.Id == key)
                ?? throw new WorkspaceStoreException("A planning view is unavailable. Inspect the environment again.")).ToList()
        };
        _ = DraftingEnvironments.Snapshot(scene, selection, pool);
        var setup = doc.SceneSetups.SingleOrDefault(x => x.SceneId == scene) ?? new SceneReferenceSetup { SceneId = scene };
        doc.SceneSetups.RemoveAll(x => x.SceneId == scene);
        doc.SceneSetups.Add(setup with { SceneTitle = section.Title, Version = Guid.NewGuid(), Environment = selection });
        var saved = await shots.SaveDirectedWorkspaceAsync(id, doc.Shots, doc.SceneSetups, doc.DirectionStrategies,
            expected_revision, "Before changing environment views", ct);
        return Text(new { saved.Revision, selection.Version, selection.AssetId, views });
    });

    public sealed record Plan(Guid Id, Guid SceneId, Guid[] Blocks, string Title, string Description, double Duration,
        string[] Cast, ShotDialogue[] Dialogue, ShotDirection Direction, Guid? Strategy = null, string Atmosphere = "", string Music = "No background music.");

    [McpServerTool(Name = "get_coverage", ReadOnly = true, OpenWorld = false)]
    [Description("Inspect an inclusive range across scenes, starting at shot 1. Compares planned direction with current and captured prompts. Use get_scene_sheet with from and to for paired opening and closing thumbnails. Includes project-wide dependencies, shared frames and render order.")]
    public Task<string> Coverage(string project, int first = 1, int? last = null, CancellationToken ct = default) => Guard(async () =>
    {
        var s = await queries.SnapshotAsync(project,ct);
        return Text(new { s.Shots.Revision, scriptRevision = s.Script?.Revision, s.Shots.DirectionStrategies,
            sceneSetups = s.Shots.SceneSetups.Select(x => new { x.SceneId, x.SceneTitle, x.Version, x.Images,
                environment = x.Environment is { } e ? new { e.Version, e.AssetId, e.Constraints, views = e.Views.Select(View) } : null }),
            sources = ShotFrameOrder.Sources(s), order = ShotFrameOrder.Build(s),
            frames = s.Rows.SelectMany(row => row.Shot.ShotFrames.Select(f => new { row.Id, f.TakeId, frame = f.Frame + 1 }))
                .GroupBy(f => new { f.TakeId, f.frame }).Select(g => new { source = g.Key, dependants = g.Select(f => f.Id) }),
            shots = s.Rows.Where(row => row.Number >= first && row.Number <= (last ?? int.MaxValue)).Select(row =>
            {
                var c = row.Coverage;
                var t = row.SelectedTake;
                return new { row.Number, c.Id, c.SceneId, c.Title, c.Description, c.Duration, c.SourceBlockIds, c.Direction, c.DirectionStrategyId,
                    c.Characters, c.Dialogue, c.Atmosphere, c.Music, setup = row.Setup?.Id, version = row.Setup?.Version ?? 0, row.Prompt,
                    footage = t == null ? null : new { t.Id, firstFrame = 1, lastFrame = t.FrameCount, t.Snapshot.Prompt } };
            }) });
    });

    [McpServerTool(Name = "save_coverage", Destructive = true, OpenWorld = false)]
    [Description("Upsert planned shots with stable UUIDs and script block IDs from the scene. Supply the entire resulting UUID order to insert or reorder. Explicit remove IDs only, subject to media protection. Preserves existing footage and setups.")]
    public Task<string> Save(string project, long expected_revision, long script_revision, Plan[] plans,
        Guid[]? order = null, Guid[]? remove = null, CancellationToken ct = default) => Guard(async () =>
    {
        var id = (await queries.ProjectAsync(project,ct)).Id;
        var doc = await shots.LoadAsync(id,ct);
        if (doc.Revision != expected_revision) throw new WorkspaceConflictException();
        var script = await scripts.CaptureSourceAsync(id,script_revision,ct) ?? throw new WorkspaceStoreException("Save a screenplay first.");
        var scenes = ScriptStructure.Sections(script.Blocks).Where(x => x.Kind == ScriptBlockKind.Scene).ToDictionary(x => x.Id);
        if (plans.DistinctBy(x => x.Id).Count() != plans.Length || remove?.Any(x => plans.Any(p => p.Id == x) || doc.Shots.All(s => s.Id != x)) == true)
            throw new WorkspaceStoreException("Check duplicate or missing shot IDs.");
        doc.Shots.RemoveAll(s => remove?.Contains(s.Id) == true);
        foreach (var p in plans)
        {
            if (p.Id == Guid.Empty || !scenes.TryGetValue(p.SceneId,out var scene)) throw new WorkspaceStoreException("Choose a shot ID and existing screenplay scene.");
            var blocks = script.Blocks.Skip(scene.Start).Take(scene.Count).Where(b => p.Blocks.Contains(b.Id)).ToList();
            if (blocks.Count == 0 || blocks.Count != p.Blocks.Length || p.Strategy != null && !doc.DirectionStrategies.Any(x => x.Id == p.Strategy && x.SceneId == p.SceneId))
                throw new WorkspaceStoreException("Use blocks and a direction strategy from the shot's scene.");
            var shot = doc.Shots.FirstOrDefault(x => x.Id == p.Id);
            if (shot == null) { shot = new Shot { Id = p.Id }; doc.Shots.Add(shot); }
            shot.Title = p.Title;
            shot.ApprovedScriptId = script.Id;
            shot.SceneId = scene.Id;
            shot.SceneTitle = scene.Title;
            shot.SourceBlockIds = blocks.Select(b => b.Id).ToList();
            shot.SourceExcerpt = ScriptStructure.Markdown(blocks);
            shot.Duration = p.Duration;
            shot.Description = p.Description;
            shot.Dialogue = [..p.Dialogue];
            shot.Characters = p.Cast.Select(n => shot.Characters.FirstOrDefault(c => c.Name == n) ?? new ShotCharacter(Guid.NewGuid(),n)).ToList();
            shot.Atmosphere = p.Atmosphere;
            shot.Music = p.Music;
            shot.Direction = p.Direction;
            shot.DirectionStrategyId = p.Strategy;
            H3Policy.Validate(shot,false);
        }
        if (order != null)
        {
            if (order.Length != doc.Shots.Count || !order.ToHashSet().SetEquals(doc.Shots.Select(s => s.Id)))
                throw new WorkspaceStoreException("Order must contain each surviving shot exactly once.");
            doc.Shots = order.Select(x => doc.Shots.Single(s => s.Id == x)).ToList();
        }
        foreach (var shot in doc.Shots.Where(s => plans.Any(p => p.Id == s.Id)))
            ShotDirections.Review(shot,ShotDirections.Strategy(doc,shot),ShotDirections.Neighbours(doc,shot));
        var saved = await shots.SaveDirectedWorkspaceAsync(id,doc.Shots,doc.SceneSetups,doc.DirectionStrategies,expected_revision,"Before MCP coverage edit",ct);
        return Text(new { saved.Revision, order = saved.Shots.Select(s => s.Id) });
    });

    [McpServerTool(Name = "save_scene", Destructive = true, OpenWorld = false)]
    [Description("Save a new strategy version with a fresh UUID. Optionally apply to named shots in the scene. A supplied scene setup defines planning views separately from generation inputs.")]
    public Task<string> Scene(string project, long expected_revision, long script_revision, DirectionStrategy strategy,
        Guid[]? apply_to = null, SceneReferenceSetup? setup = null, CancellationToken ct = default) => Guard(async () =>
    {
        var id = (await queries.ProjectAsync(project,ct)).Id;
        var doc = await shots.LoadAsync(id,ct);
        var script = await scripts.CaptureSourceAsync(id,script_revision,ct) ?? throw new WorkspaceStoreException("Save a screenplay first.");
        var scene = ScriptStructure.Sections(script.Blocks).SingleOrDefault(x => x.Id == strategy.SceneId && x.Kind == ScriptBlockKind.Scene)
            ?? throw new WorkspaceStoreException("Choose an existing scene.");
        strategy.SourceId = script.Id;
        strategy.SourceFingerprint = ShotDirections.Hash(script.Blocks.Skip(scene.Start).Take(scene.Count));
        ShotDirections.ApplyStrategy(doc,strategy,apply_to ?? []);
        if (setup != null)
        {
            doc.SceneSetups.RemoveAll(x => x.SceneId == scene.Id);
            doc.SceneSetups.Add(setup with { SceneId = scene.Id, SceneTitle = scene.Title, Version = Guid.NewGuid() });
        }
        var saved = await shots.SaveDirectedWorkspaceAsync(id,doc.Shots,doc.SceneSetups,doc.DirectionStrategies,expected_revision,"Before revising scene direction",ct);
        return Text(new { saved.Revision, strategy.Id });
    });

    public sealed record ReelInput(Guid Reel, Guid[]? Keyframes = null);
    public sealed record Sections(string SubjectDefinitions, string Summary, string RetentionAnalysis, string[] DetailedDescription,
        string OverallSoundscape, string NonDiegeticMusic = "No background music.");

    [McpServerTool(Name = "prepare_shot", Destructive = true, OpenWorld = false)]
    [Description("Bind new coverage to a generation setup without opening Shots. Refresh coverage, replace supplied ordered pictures/reels, and optionally compose and review six H3 sections. Use version 0 for an unbound setup. Give one action passage before each saved dialogue line plus one closing passage. Omitted inputs remain unchanged.")]
    public Task<string> Prepare(string project, string shot, long expected_revision, long expected_version,
        Guid? setup = null, AssetImageReference[]? pictures = null, ReelInput[]? reels = null, bool default_voices = false,
        Sections? sections = null, bool reviewed = false, CancellationToken ct = default) => Guard(async () =>
    {
        var s = await queries.SnapshotAsync(project,ct);
        if (s.Shots.Revision != expected_revision) throw new WorkspaceConflictException();
        var row = ReviewQueries.Shot(s,shot);
        if (setup == null && s.RenderSetup == null && s.Setups.Count == 0 && row.Setup == null && expected_version == 0)
        {
            // Bootstrap an empty library with the same default as the Shots studio.
            var initialized = await production.InitializeAsync(s.ProjectId,ct);
            expected_version = initialized.Compositions.Single(x => x.ShotId == row.Id).Version;
            s = await queries.SnapshotAsync(project,ct);
            if (s.Shots.Revision != expected_revision) throw new WorkspaceConflictException();
            row = ReviewQueries.Shot(s,shot);
        }
        var preset = (setup == null ? s.RenderSetup : s.Setups.SingleOrDefault(p => p.Id == setup && !p.Archived))
            ?? throw new WorkspaceStoreException("Choose a generation setup.");
        var existing = s.Production.Compositions.FirstOrDefault(x => x.ShotId == row.Id && x.GenerationSetupId == preset.Id && !x.Archived);
        if ((existing?.Version ?? 0) != expected_version) throw new WorkspaceConflictException();
        var c = existing?.Copy() ?? new ProductionComposition { ShotId = row.Id, Shot = ProductionPolicy.CoverageCopy(row.Coverage) };
        if (existing == null && row.Setup != null)
        {
            preset.Apply(c);
            var bound = await production.SaveAsync(s.ProjectId,c,0,ct);
            c = bound.Compositions.Single(x => x.Id == c.Id).Copy();
        }
        ProductionPolicy.CopyCoverage(row.Coverage,c.Shot);
        c.SourceFingerprint = ProductionPolicy.SourceFingerprint(row.Coverage);
        preset.Apply(c);
        if (pictures != null) c.Shot.Images = pictures.Select(p =>
        {
            var owner = s.Assets.Assets.SingleOrDefault(a => a.Id == p.AssetId);
            var image = owner?.Images.SingleOrDefault(i => i.Id == p.ImageId && i.PendingReview != true)
                ?? throw new WorkspaceStoreException("Choose an available, accepted picture.");
            return new ShotImageBinding { Kind = ShotImageKind.AssetImage, AssetId = p.AssetId, MediaId = image.Id,
                Name = owner!.Name, LookId = image.LookId, InferUsage = true };
        }).ToList();
        if (reels != null) c.Shot.Videos = reels.Select(input =>
        {
            var reel = s.Assets.Reels.SingleOrDefault(r => r.Id == input.Reel) ?? throw new WorkspaceStoreException("Missing reel.");
            var keys = input.Keyframes?.Select(id => reel.Keyframes?.Frames.SingleOrDefault(f => f.Id == id)
                ?? throw new WorkspaceStoreException("Missing keyframe.")).ToList();
            return new ShotVideoBinding { Media = reel.Media, OwnerAssetId = reel.AssetId, Name = reel.Name, Description = reel.UseGuidance,
                OwnerCategory = s.Assets.Assets.Single(a => a.Id == reel.AssetId).Category,
                Visuals = keys == null ? ReelVisuals.FullReel : ReelVisuals.Keyframes,
                Keyframes = keys == null ? null : new() { Frames = keys } };
        }).ToList();
        if (default_voices)
        {
            foreach (var speaker in c.Shot.Dialogue.Select(x => x.Speaker).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var matches = s.Assets.Assets.Where(a => a.Category == AssetCategory.Character && DialogueSpeakers.Names(speaker,a.Name)).ToList();
                if (matches.Count != 1 || CharacterVoices.Default(matches[0],s.Assets) is not { } recording)
                    throw new WorkspaceStoreException($"Choose a unique character and default recording for {speaker}.");
                var choice = CharacterVoices.Initial(c.Shot,matches[0],s.Assets);
                choice.Speaker = speaker;
                choice.SpeakerConfirmed = true;
                CharacterVoices.SelectRecording(choice,recording,true);
                CharacterVoices.Set(c.Shot,choice,s.Assets);
            }
            CharacterVoices.Validate(c.Shot);
        }
        if (sections != null)
        {
            if (sections.DetailedDescription.Length != c.Shot.Dialogue.Count + 1)
                throw new WorkspaceStoreException("Supply exactly one more passage than dialogue lines.");
            var raw = Text(new { sections = new { subject_definitions = sections.SubjectDefinitions, summary = sections.Summary,
                retention_analysis = sections.RetentionAnalysis, detailed_description = sections.DetailedDescription,
                overall_soundscape = sections.OverallSoundscape, non_diegetic_music = sections.NonDiegeticMusic }, referenceUsage = "Direct MCP authorship" });
            c.Prompt = PromptComposer.Parse(raw,new(s.ProjectId,c.Id,c.Version,"",c.SourceFingerprint,c.Shot,"",[],[],[],[],"","","",
                new(AiBackend.Codex,"mcp-author","Direct MCP authorship"))).Prompt;
        }
        var doc = await production.SaveAsync(s.ProjectId,c,c.Version,ct);
        var saved = doc.Compositions.Single(x => x.Id == c.Id);
        if (reviewed) saved = (await production.AcceptAsync(s.ProjectId,c.Id,saved.Version,ct:ct)).Compositions.Single(x => x.Id == c.Id);
        return Text(new { saved.Id, saved.Version, saved.Prompt, warning = ProductionPolicy.PromptWarning(saved.Prompt,saved.Shot) });
    });
}
