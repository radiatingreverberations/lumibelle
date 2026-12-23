using System.Security.Cryptography;
using lumibelle.Models;
using lumibelle.Services.AI;
using lumibelle.Services.Assets;
using lumibelle.Services.Shots;
using lumibelle.Services.Storage;
using lumibelle.Services.Story;

namespace lumibelle.Services.Production;

public interface IProductionStore
{
    Task<ProductionDocument> LoadAsync(Guid project, CancellationToken ct = default);
    Task<ProductionDocument> InitializeAsync(Guid project, CancellationToken ct = default);
    Task<ProductionDocument> SaveAsync(Guid project, ProductionComposition composition, long expectedVersion, CancellationToken ct = default);
    Task<ProductionDocument> SavePreparedAsync(Guid project, ProductionComposition composition, long productionRevision, long shotsRevision, bool reviewed, CancellationToken ct = default);
    Task<ProductionDocument> ApplyResultAsync(Guid project, Guid job, bool automatic, CancellationToken ct = default, bool acceptChangedInputs = false);
    Task<ProductionDocument> RecoverResponseAsync(Guid project, Guid job, long expectedVersion, CancellationToken ct = default);
    Task<ProductionDocument> AcceptAsync(Guid project, Guid composition, long expectedVersion, Guid? job = null, TextModelReference? model = null, CancellationToken ct = default);
    Task<ProductionDocument> SetAspectAsync(Guid project, IReadOnlyCollection<Guid> shots, string? aspect, CancellationToken ct = default);
    Task<ProductionDocument> ReplaceShotContentAsync(Guid project, long expectedRevision, IReadOnlyList<ShotProductionContent> content, CancellationToken ct = default);
}

public sealed partial class FileProductionStore(ProjectFiles files, IShotStore shots, IAssetStore assets, IProjectStore projects,
    TimeProvider clock, IAiJobStore jobs, IReferenceVideoStore? referenceVideos = null, IAiSettingsStore? settings = null,
    IGenerationSetupStore? generationSetups = null) : IProductionStore
{
    // Stored as saved: the settings each composition owns, not the hydrated runtime document.
    internal static readonly ProjectDocumentStore<ProductionDocument> Documents = new(new()
    {
        Kind = "production", Description = "shot prompts and generation setups",
        // One-time upgrade backups move aside with the document they were copied from.
        Legacy = ["production.json", "production-before-shared-inputs.json", "production-before-shared-environment.json", "production-before-global-setups.json"],
        Empty = id => new() { ProjectId = id },
        Lists = [new("compositions"), new("shotContent", "shotId"), new("earlierSetupContent", "setupId")],
        ReadLegacy = async (dir, id, ct) =>
        {
            var path = Path.Combine(dir, "production.json");
            return File.Exists(path) ? await AtomicJsonFile.ReadAsync<System.Text.Json.JsonElement>(path, ct) : null;
        }
    });
    public async Task<ProductionDocument> LoadAsync(Guid project, CancellationToken ct = default)
        => await Read(await files.DirectoryAsync(project, ct), project, ct);
    private async Task<ProductionDocument> Read(string dir, Guid project, CancellationToken ct)
    {
        var d = await Documents.LoadAsync(dir, project, ct);
        ValidateDocument(d, project);
        var coverage = await CoverageAsync(project, ct);
        // Shots read from the shot store are this call's own objects: the first setup of each shot
        // takes their large parts (drafting environments) instead of copying them again.
        var owned = new HashSet<Guid>();
        foreach (var c in d.Compositions) if (coverage.FirstOrDefault(s => s.Id == c.ShotId) is { } source)
            ProductionPolicy.CopyCoverage(source, c.Shot, takeOwnership: shots is FileShotStore && owned.Add(source.Id));
        if (generationSetups is not null && d.Compositions.Any(c => c.GenerationSetupId is not null)) {
            var library = await generationSetups.LoadAsync(ct);
            foreach (var c in d.Compositions.Where(c => c.GenerationSetupId is not null))
                (library.Setups.SingleOrDefault(s => s.Id == c.GenerationSetupId)
                    ?? throw new WorkspaceStoreException("A global generation setup is missing. Your saved shot settings have been retained.")).Apply(c);
        }
        return d;
    }
    // Compositions read only the current shots; loading the whole shot document copied every take.
    private async Task<List<Shot>> CoverageAsync(Guid project, CancellationToken ct) =>
        shots is FileShotStore stored ? await stored.LoadShotsAsync(project, ct) : (await shots.LoadAsync(project, ct)).Shots;
    private static void ValidateDocument(ProductionDocument d, Guid project)
    {
        if (d.SchemaVersion != 4 || d.ProjectId != project || d.Revision < 0 || d.Compositions is null ||
            d.Compositions.Any(c => c is null || c.Id == Guid.Empty || c.ShotId == Guid.Empty || c.Version < 1 ||
                string.IsNullOrWhiteSpace(c.Name) || c.History is null || c.Prompt is null || c.DirectingNotes is null || c.RevisionNotes is null || c.ReferenceUsage is null ||
                c.History.Any(r => r is null) || c.History.Select(r => r.Id).Distinct().Count() != c.History.Count || c.AcceptedRevisionId is not null && c.Accepted is null) ||
            d.Compositions.Select(c => c.Id).Distinct().Count() != d.Compositions.Count)
            throw new WorkspaceStoreException("The production document is invalid. It has not been replaced.");
        HydrateSharedContent(d);
    }
    public async Task<ProductionDocument> InitializeAsync(Guid project, CancellationToken ct = default)
    {
        var dir = await files.DirectoryAsync(project, ct); using var gate = await ProjectFiles.LockAsync(dir, ct);
        var raw = await Documents.TryLoadAsync(dir, project, ct);
        if (raw is null) await Documents.SaveAsync(dir, project, new ProductionDocument { ProjectId = project }, ct);
        var sourceShots = await CoverageAsync(project, ct);
        var d = await Read(dir, project, ct); var changed = raw is null;
        foreach (var shot in sourceShots.Where(s => d.Compositions.All(c => c.ShotId != s.Id)))
        {
            d.Compositions.Add(new() { ShotId = shot.Id, Name = "Default setup", Version = 1,
                Shot = ProductionPolicy.CoverageCopy(shot), SourceFingerprint = ProductionPolicy.SourceFingerprint(shot) });
            changed = true;
        }
        if (generationSetups is not null && d.Compositions.Any(c => c.GenerationSetupId is null)) {
            var library = await generationSetups.ImportAsync(d, ct);
            foreach (var c in d.Compositions.Where(c => c.GenerationSetupId is null)) {
                var imported = library.Imports.Single(i => i.ProjectId == project && i.CompositionId == c.Id);
                library.Setups.Single(s => s.Id == imported.SetupId).Apply(c);
            }
            changed = true;
        }
        if (changed) await Publish(dir, d, ct);
        return d;
    }
    public Task<ProductionDocument> SaveAsync(Guid project, ProductionComposition composition, long expectedVersion, CancellationToken ct = default)
        => SaveCoreAsync(project, composition, expectedVersion, null, ct);

    // A prepared binding already includes the shared content from the caller's snapshot.
    // Check that snapshot under the project lock and publish binding, edits and review together.
    public Task<ProductionDocument> SavePreparedAsync(Guid project, ProductionComposition composition, long productionRevision, long shotsRevision, bool reviewed, CancellationToken ct = default)
        => SaveCoreAsync(project, composition, composition.Version, (productionRevision, shotsRevision, reviewed), ct);

    private async Task<ProductionDocument> SaveCoreAsync(Guid project, ProductionComposition composition, long expectedVersion,
        (long Production, long Shots, bool Reviewed)? preparation, CancellationToken ct)
    {
        var c = composition.Copy();
        if (c.OutputOverrides is { } output && (output.TakeCount is < 1 or > 4 ||
            output.Resolution is { } resolution && !Enum.IsDefined(resolution) ||
            output.UpscalePreview && output.Resolution != VideoResolution.Preview))
            throw new WorkspaceStoreException("Choose a valid resolution and one to four takes.");
        c.OutputOverrides?.Apply(c);
        ReferenceVideos.Validate(c.Shot);
        if (c.Shot.Videos.Count > 0) await (referenceVideos ?? throw new WorkspaceStoreException("Reference video storage is unavailable.")).ValidateAsync(project, c.Shot.Videos, ct);
        if (c.Id == Guid.Empty || c.TakeCount is < 1 or > 4 || c.Seed < 0 || string.IsNullOrWhiteSpace(c.Name) || c.Name.Length > 200 || c.Prompt.Length > 100000 || c.DirectingNotes.Length > 20000 || c.RevisionNotes.Length > 20000)
            throw new WorkspaceStoreException("Give the composition a name and keep its text within the editor limits.");
        if (c.Shot.AspectOverride is not (null or "16:9" or "9:16" or "1:1")) throw new WorkspaceStoreException(AspectChoice);
        // Invalid prompt drafts remain saveable; generation performs capability validation.
        c.Shot.Id = c.ShotId;
        var dir = await files.DirectoryAsync(project, ct); using var gate = await ProjectFiles.LockAsync(dir, ct);
        var d = await Read(dir, project, ct); var old = d.Compositions.SingleOrDefault(x => x.Id == c.Id);
        if ((old?.Version ?? 0) != expectedVersion) throw new WorkspaceConflictException();
        ShotDocument? source = null;
        if (preparation is { } snapshot)
        {
            if (d.Revision != snapshot.Production) throw new WorkspaceConflictException();
            source = await shots.LoadAsync(project, ct);
            if (source.Revision != snapshot.Shots) throw new WorkspaceConflictException();
        }
        if (!(source?.Shots ?? await CoverageAsync(project, ct)).Any(s => s.Id == c.ShotId)) throw new WorkspaceStoreException("The source shot was removed. Restore it before editing this composition.");
        if (old is not null && old.ShotId != c.ShotId) throw new WorkspaceStoreException("A composition cannot be moved to another shot.");
        if (c.Archived && (await jobs.ReadAsync(ct)).Jobs.Any(j => j.Target.ProjectId == project && j.Target.CompositionId == c.Id && (j.State is AiJobState.Waiting or AiJobState.Running || j.RemoteUnconfirmed)))
            throw new WorkspaceStoreException("Wait for this composition's active requests, or cancel them before archiving.");
        var shared = d.ShotContent.FirstOrDefault(s => s.ShotId == c.ShotId);
        if (old is null && shared != null && preparation == null) shared.Apply(c);
        else
        {
            c.History = ShotCopy.Of(old?.History ?? shared?.History ?? []);
            c.AcceptedRevisionId = old?.AcceptedRevisionId ?? shared?.AcceptedRevisionId;
            c.AppliedJobId = old?.AppliedJobId ?? shared?.AppliedJobId;
        }
        if (generationSetups is not null && c.GenerationSetupId is { } presetId) {
            var library = await generationSetups.LoadAsync(ct);
            var preset = library.Setups.SingleOrDefault(s => s.Id == presetId)
                ?? throw new WorkspaceStoreException("Global generation setup not found.");
            if (preset.Version != c.GenerationSetupVersion || preparation != null && preset.Archived) throw new WorkspaceConflictException();
            // A shot stores its execution adapter; edits to generation choices update
            // the shared preset, excluding output overrides. Captured jobs and takes are never rewritten.
            var generation = GenerationSettings.ForPreset(c, preset.Settings);
            if (preset.Name != c.Name || !FileGenerationSetupStore.SameSettings(preset.Settings, generation)) {
                if (preparation != null) throw new WorkspaceConflictException();
                library = await generationSetups.SaveAsync(preset with { Name = c.Name, Settings = generation }, preset.Version, ct);
                library.Setups.Single(s => s.Id == presetId).Apply(c);
            }
        }
        c.Version = expectedVersion + 1; c.Shot.SelectedTakeId = null;
        if (preparation is { Reviewed: true }) await ReviewPromptAsync(project, c, source!, null, null, ct);
        if (preparation != null && c.GenerationSetupId == null && generationSetups != null)
        {
            // First shot in an empty library. Import its default only after validation.
            if ((await generationSetups.LoadAsync(ct)).Setups.Count != 0) throw new WorkspaceConflictException();
            var library = await generationSetups.ImportAsync(new() { ProjectId = project, Compositions = [c] }, ct);
            var imported = library.Imports.Single(i => i.ProjectId == project && i.CompositionId == c.Id);
            library.Setups.Single(s => s.Id == imported.SetupId).Apply(c);
        }
        if (old is null) d.Compositions.Add(c); else d.Compositions[d.Compositions.IndexOf(old)] = c;
        await Publish(dir, d, ct, c); return d;
    }
    private const string AspectChoice = "Choose landscape, portrait, or square for the shot aspect, or follow the project.";
    // Shares one shot's aspect with others, such as the rest of its scene. Open editors
    // for those shots must reload rather than overwrite the change.
    public async Task<ProductionDocument> SetAspectAsync(Guid project, IReadOnlyCollection<Guid> shots, string? aspect, CancellationToken ct = default)
    {
        if (aspect is not (null or "16:9" or "9:16" or "1:1")) throw new WorkspaceStoreException(AspectChoice);
        var dir = await files.DirectoryAsync(project, ct); using var gate = await ProjectFiles.LockAsync(dir, ct);
        var d = await Read(dir, project, ct); var changed = false;
        foreach (var content in d.ShotContent.Where(s => shots.Contains(s.ShotId) && s.AspectOverride != aspect))
        {
            content.AspectOverride = aspect; changed = true;
            foreach (var c in d.Compositions.Where(c => c.ShotId == content.ShotId)) c.Version++;
        }
        if (changed) await Publish(dir, d, ct);
        return d;
    }
    // Writes several shots' prompts and references at once, such as a reel replaced
    // across shots. Any save since the caller read the document is a conflict.
    public async Task<ProductionDocument> ReplaceShotContentAsync(Guid project, long expectedRevision, IReadOnlyList<ShotProductionContent> content, CancellationToken ct = default)
    {
        var dir = await files.DirectoryAsync(project, ct); using var gate = await ProjectFiles.LockAsync(dir, ct);
        var d = await Read(dir, project, ct);
        if (d.Revision != expectedRevision) throw new WorkspaceConflictException();
        if (content.Count == 0) return d;
        if (content.Select(s => s.ShotId).Distinct().Count() != content.Count) throw new WorkspaceStoreException("Replace each shot's content once.");
        foreach (var next in content)
        {
            var prior = d.ShotContent.SingleOrDefault(s => s.ShotId == next.ShotId) ?? throw new WorkspaceStoreException("A shot's prompt and references are unavailable.");
            foreach (var c in d.Compositions.Where(c => c.ShotId == next.ShotId))
            {
                var edited = c.Copy(); ShotCopy.Of(next).Apply(edited);
                ReferenceVideos.Validate(edited.Shot);
                c.Version++;
            }
            d.ShotContent[d.ShotContent.IndexOf(prior)] = ShotCopy.Of(next);
        }
        if (referenceVideos is not null) await referenceVideos.ValidateAsync(project, content.SelectMany(s => s.Videos), ct);
        await Publish(dir, d, ct);
        return d;
    }
    public async Task<ProductionDocument> AcceptAsync(Guid project, Guid composition, long expectedVersion, Guid? job = null, TextModelReference? model = null, CancellationToken ct = default)
    {
        var dir = await files.DirectoryAsync(project, ct); using var gate = await ProjectFiles.LockAsync(dir, ct);
        var d = await Read(dir, project, ct); var c = d.Compositions.SingleOrDefault(c => c.Id == composition) ?? throw new WorkspaceStoreException("Composition not found.");
        if (job is not null && c.Accepted is { } prior && prior.JobId == job && prior.Prompt == c.Prompt) return d;
        if (c.Version != expectedVersion) throw new WorkspaceConflictException();
        await ReviewPromptAsync(project, c, await shots.LoadAsync(project, ct), job, model, ct);
        await Publish(dir, d, ct, c); return d;
    }

    private async Task ReviewPromptAsync(Guid project, ProductionComposition c, ShotDocument source, Guid? job, TextModelReference? model, CancellationToken ct)
    {
        if (c.Archived) throw new WorkspaceStoreException("Restore this composition before accepting its prompt.");
        var s = source.Shots.SingleOrDefault(s => s.Id == c.ShotId) ?? throw new WorkspaceStoreException("Source shot unavailable.");
        c.SourceFingerprint = ProductionPolicy.SourceFingerprint(s);
        var info = await projects.GetAsync(project, ct) ?? throw new WorkspaceStoreException("Project not found.");
        var library = await assets.LoadAsync(project, ct); var effective = ShotVideoDefaults.Capture(c.Shot, info);
        if (ProductionPolicy.PromptReviewIssue(c, library, source, info) is { } reviewIssue)
            throw new WorkspaceStoreException(reviewIssue);
        if ((await jobs.ReadAsync(ct)).Jobs.Any(j => j.Kind == AiJobKind.PromptComposition && j.Target.ProjectId == project && j.Target.ShotId == c.ShotId && j.LocksTarget))
            throw new WorkspaceStoreException("Wait for the active composition request, or cancel it before accepting this prompt.");
        if (effective.Videos.Count > 0) await (referenceVideos ?? throw new WorkspaceStoreException("Reference video storage is unavailable.")).ValidateAsync(project, effective.Videos, ct);
        foreach (var binding in effective.Images) if (lumibelle.Services.Production.ProductionPolicy.MediaIssue(binding, library) is { } issue) throw new WorkspaceStoreException(issue);
        var context = ProductionPolicy.ContextFingerprint(c, library, source, info);
        var imageData = await ProductionInputs.CaptureAsync(project, effective, assets, ct, referenceVideos, shots: shots, settings: settings is null ? null : (await settings.LoadAsync(ct)).H3);
        if (job is { } id)
        {
            var header = (await jobs.ReadAsync(ct)).Jobs.SingleOrDefault(j => j.Id == id && j.Kind == AiJobKind.PromptComposition && j.Target.ProjectId == project && j.Target.CompositionId == c.Id);
            if (header is not { State: AiJobState.Completed, CancelRequested: false }) throw new WorkspaceStoreException("Only a completed composition response can be applied.");
            var request = AiTextJobHandler.Read(header, await jobs.ReadSnapshotAsync(id, ct)).Payload<PromptCompositionRequest>();
            if (request.ContextFingerprint != context || !request.Images.SequenceEqual(imageData.Select(i => i.Identity))) throw new WorkspaceStoreException("The composition inputs changed after this request. Compose again or review a manual edit.");
            var artifact = await jobs.ReadArtifactAsync<AiTextJobResult>(id, AiJobArtifact.Result, ct);
            var proposed = artifact is { Complete: true, Error: null } ? artifact.Read<PromptCompositionResult>() : null;
            if (proposed is null || proposed.Prompt != c.Prompt || proposed.ReferenceUsage != c.ReferenceUsage)
                throw new WorkspaceStoreException("This draft differs from the saved AI response. Accept it as a manual edit, or review the original response.");
            model = request.Model;
        }
        var revision = new CompositionPromptRevision(Guid.NewGuid(), clock.GetUtcNow(), c.Prompt, c.ReferenceUsage, context, c.SourceFingerprint, job, model, imageData.Select(i => i.Identity).ToArray()) {
            DirectionFingerprint = ShotDirections.Fingerprint(source, effective),
            ReferenceFingerprint = PromptReferenceFreshness.Fingerprint(effective, ShotReferences.Resolve(effective, library, source))
        };
        c.History.Add(revision); c.AcceptedRevisionId = revision.Id; c.ReviewJobId = null; c.Version++;
    }
    public async Task<ProductionDocument> ApplyResultAsync(Guid project, Guid job, bool automatic, CancellationToken ct = default, bool acceptChangedInputs = false)
    {
        var dir = await files.DirectoryAsync(project, ct); using var gate = await ProjectFiles.LockAsync(dir, ct);
        var d = await Read(dir, project, ct);
        var header = (await jobs.ReadAsync(ct)).Jobs.SingleOrDefault(j => j.Id == job && j.Kind == AiJobKind.PromptComposition && j.Target.ProjectId == project);
        if (header is null || header.CancelRequested || header.State is AiJobState.Cancelled or AiJobState.NeedsAttention) return d;
        var c = d.Compositions.SingleOrDefault(c => c.Id == header.Target.CompositionId);
        if (c is null || c.AppliedJobId == job || c.Archived) return d;
        var request = AiTextJobHandler.Read(header, await jobs.ReadSnapshotAsync(job, ct)).Payload<PromptCompositionRequest>();
        if (automatic && !string.IsNullOrWhiteSpace(request.CurrentPrompt)) return d;
        var artifact = await jobs.ReadArtifactAsync<AiTextJobResult>(job, AiJobArtifact.Result, ct);
        var result = artifact is { Complete: true, Error: null } ? artifact.Read<PromptCompositionResult>() : null;
        if (result is null) return d;
        var source = await shots.LoadAsync(project, ct); var library = await assets.LoadAsync(project, ct);
        var info = await projects.GetAsync(project, ct) ?? throw new WorkspaceStoreException("Project not found.");
        var images = await ProductionInputs.CaptureAsync(project, ShotVideoDefaults.Capture(c.Shot, info), assets, ct, referenceVideos, shots: shots, settings: settings is null ? null : (await settings.LoadAsync(ct)).H3);
        // A superseded review is never applied. An explicit Apply may follow harmless saves (seed,
        // take count, or an unchanged draft). Automatic application keeps the exact revision guard.
        if (c.ReviewJobId != job) { if (automatic) return d; throw new WorkspaceConflictException(); }
        if (automatic && c.Version != request.CompositionVersion + 1) return d;
        var changes = ProductionPolicy.CompositionChanges(request, c, library, source, info, images.Select(i => i.Identity));
        if (!AssistedApply.Allows(changes, automatic, acceptChangedInputs, "the shot")) return d;
        if (c.Shot.Videos.Count > 0)
        {
            try { await (referenceVideos ?? throw new WorkspaceStoreException("Reference video storage is unavailable.")).ValidateAsync(project, c.Shot.Videos, ct); }
            catch (WorkspaceStoreException) when (automatic) { return d; }
        }
        ProductionPolicy.ValidateGenerationPrompt(result.Prompt);
        c.Prompt = result.Prompt; c.ReferenceUsage = result.ReferenceUsage; c.AppliedJobId = job; c.ReviewJobId = null;
        c.SourceFingerprint = ProductionPolicy.SourceFingerprint(c.Shot);
        var revision = new CompositionPromptRevision(Guid.NewGuid(), clock.GetUtcNow(), c.Prompt, c.ReferenceUsage, request.ContextFingerprint, c.SourceFingerprint, job, request.Model, request.Images) {
            DirectionFingerprint = request.DirectionContext is null ? null : ShotDirections.Hash(new { request.Shot.Direction, Context = request.DirectionContext }),
            ReferenceFingerprint = PromptReferenceFreshness.Fingerprint(request.Shot, request.Guidance)
        };
        c.History.Add(revision); c.AcceptedRevisionId = revision.Id; c.Version++;
        await Publish(dir, d, ct, c); return d;
    }
    public async Task<ProductionDocument> RecoverResponseAsync(Guid project, Guid job, long expectedVersion, CancellationToken ct = default)
    {
        var dir = await files.DirectoryAsync(project, ct); using var gate = await ProjectFiles.LockAsync(dir, ct);
        var d = await Read(dir, project, ct);
        var header = (await jobs.ReadAsync(ct)).Jobs.SingleOrDefault(j => j.Id == job && j.Kind == AiJobKind.PromptComposition && j.Target.ProjectId == project);
        if (header is not { State: AiJobState.NeedsAttention, Recovery: AiJobRecovery.GenerateAgain, RemoteUnconfirmed: false, CancelRequested: false })
            throw new WorkspaceStoreException("This request is not available for local response recovery.");
        var c = d.Compositions.SingleOrDefault(c => c.Id == header.Target.CompositionId) ?? throw new WorkspaceStoreException("Composition not found.");
        if (c.Version != expectedVersion || c.Archived || c.ReviewJobId != job) throw new WorkspaceConflictException();
        var request = AiTextJobHandler.Read(header, await jobs.ReadSnapshotAsync(job, ct)).Payload<PromptCompositionRequest>();
        var artifact = await jobs.ReadArtifactAsync<AiTextJobResult>(job, AiJobArtifact.Result, ct);
        if (artifact is not { Complete: true, Error: not null } || artifact.FinishReason is not (null or "stop"))
            throw new WorkspaceStoreException("An interrupted response cannot be recovered as a complete prompt.");
        var recovered = PromptComposer.RecoverResponse(artifact.Raw, request);
        var source = await shots.LoadAsync(project, ct); var library = await assets.LoadAsync(project, ct);
        var info = await projects.GetAsync(project, ct) ?? throw new WorkspaceStoreException("Project not found.");
        var effective = ShotVideoDefaults.Capture(c.Shot, info);
        var images = await ProductionInputs.CaptureAsync(project, effective, assets, ct, referenceVideos, shots: shots, settings: settings is null ? null : (await settings.LoadAsync(ct)).H3);
        if (c.Prompt != request.CurrentPrompt || request.ContextFingerprint != ProductionPolicy.ContextFingerprint(c, library, source, info) ||
            !request.Images.SequenceEqual(images.Select(i => i.Identity)))
            throw new WorkspaceStoreException("The prompt, shot direction or references changed after this request. Copy the saved response for manual editing instead.");
        ProductionPolicy.ValidateGenerationPrompt(recovered.Result.Prompt);
        c.Prompt = recovered.Result.Prompt; c.ReferenceUsage = recovered.Result.ReferenceUsage;
        c.ReviewJobId = null; c.AcceptedRevisionId = null; c.Version++;
        // Keep the original failed request and raw response untouched. This is a draft for review.
        await Publish(dir, d, ct, c); return d;
    }
}

public static class ProductionInputs
{
    // A token estimate needs dimensions, not decoded pixels, extracted frames or media validation.
    // The capture path below remains authoritative when the request is submitted.
    public static (IReadOnlyList<ImageSize> Images, int ReelFrames, bool OpeningFrame) EstimateSizes(Shot shot, AssetLibrary library, ShotDocument source)
    {
        static ImageSize Prepared(int width, int height, ImageCropRegion? crop = null)
        {
            if (width < 1 || height < 1) throw new WorkspaceStoreException("Reference dimensions are unavailable.");
            if (crop is not null) { var bounds = ImageGeometry.CropPixels(width, height, crop); width = bounds.Width; height = bounds.Height; }
            if ((long)width * height > ComfyReferenceImageEditor.MaximumSourcePixels) {
                var scale = Math.Sqrt(ComfyReferenceImageEditor.MaximumSourcePixels / ((double)width * height));
                width = Math.Max(1, (int)Math.Floor(width * scale)); height = Math.Max(1, (int)Math.Floor(height * scale));
            }
            return new(width, height);
        }
        ImageSize Take(Guid id, bool prepare)
        {
            var take = source.Takes.SingleOrDefault(t => t.Id == id) ?? throw new WorkspaceStoreException("Reference take metadata is unavailable.");
            return prepare ? Prepared(take.Width, take.Height) : new(take.Width, take.Height);
        }
        List<ImageSize> images = [];
        foreach (var binding in shot.Images) {
            var image = library.Assets.SingleOrDefault(a => a.Id == binding.AssetId)?.Images.SingleOrDefault(i => i.Id == binding.MediaId)
                ?? throw new WorkspaceStoreException("Reference image metadata is unavailable.");
            images.Add(Prepared(image.Width, image.Height, binding.Crop));
        }
        foreach (var continuity in shot.ShotFrames) images.Add(Take(continuity.TakeId, true));
        var resolved = ResolvedReferences.For(shot);
        foreach (var picture in resolved.Pictures.Where(p => p.Keyframe is not null))
            images.Add(Prepared(picture.Reel!.Media.Width, picture.Reel.Media.Height, picture.Keyframe!.Crop));
        var reelFrames = 0;
        foreach (var video in resolved.Videos.Where(v => v.Reel.EffectiveVisuals == ReelVisuals.RefMod)) {
            var recipe = video.Reel.RefMod?.Recipe ?? throw new WorkspaceStoreException("RefMod dimensions are unavailable.");
            images.AddRange(Enumerable.Repeat(new ImageSize(recipe.Width, recipe.Height), recipe.LatentFrames));
            reelFrames += recipe.LatentFrames;
        }
        if (shot.StartFrame is { } opening) images.Add(Take(opening.TakeId, false));
        return (images, reelFrames, shot.StartFrame is not null);
    }
    public static async Task<IReadOnlyList<(CompositionInput Identity, byte[] Bytes)>> CaptureAsync(Guid project, Shot shot, IAssetStore assets, CancellationToken ct, IReferenceVideoStore? reels = null, H3Settings? settings = null,
        IShotStore? shots = null)
    {
        var result = new List<(CompositionInput, byte[])>();
        foreach (var b in shot.Images)
        {
            await using var source = await assets.OpenImageAsync(project, b.AssetId, b.MediaId, ct);
            if (source is null) throw new WorkspaceStoreException("A reference is unavailable. Restore or replace it.");
            var png = await ComfyReferenceImageEditor.PrepareSourcePngAsync(source.Content, b.Crop, ct);
            result.Add((new(b.Id, Convert.ToHexString(SHA256.HashData(png))), png));
        }
        foreach (var continuity in shot.ShotFrames)
        {
            var png = await ContinuityPngAsync(project, continuity, shots ?? throw new WorkspaceStoreException("Take storage is unavailable."), ct);
            result.Add((new(continuity.Id, Convert.ToHexString(SHA256.HashData(png))), png));
        }
        var keyframes = ResolvedReferences.For(shot).Pictures.Where(p => p.Keyframe is not null).ToArray();
        if (keyframes.Length > 0) await (reels ?? throw new WorkspaceStoreException("Reel frame storage is unavailable.")).PrepareFramesAsync(project, keyframes.Select(p => p.Keyframe!.Frame), settings ?? new(), ct);
        foreach (var picture in keyframes)
        {
            await using var source = await (reels ?? throw new WorkspaceStoreException("Reel frame storage is unavailable.")).OpenFrameAsync(project, picture.Keyframe!.Frame, settings ?? new(), ct);
            var png = await ComfyReferenceImageEditor.PrepareSourcePngAsync(source.Content, picture.Keyframe.Crop, ct);
            result.Add((new(picture.BindingId, Convert.ToHexString(SHA256.HashData(png))), png));
        }
        return result;
    }
    /// <summary>A continuity picture as submitted: the take frame, prepared like any reference image so its hash matches the video input.</summary>
    public static async Task<byte[]> ContinuityPngAsync(Guid project, ShotContinuityFrame frame, IShotStore shots, CancellationToken ct)
        => (await PreparedAsync(project,frame,shots,ct)).Bytes;
    public static async Task<PreparedPicture> PreparedAsync(Guid project, ShotContinuityFrame frame, IShotStore shots, CancellationToken ct)
    {
        await using var source = await shots.OpenAsync(project, frame.TakeId, ShotTrashKind.Take, frame.Frame, ct: ct)
            ?? throw new WorkspaceStoreException($"The take of the continuity picture “{frame.Name}” is in Trash or was deleted. Restore it, or remove the picture.");
        var png = await ComfyReferenceImageEditor.PrepareSourcePngAsync(source.Content, null, ct);
        return frame.Preparation == null ? new(png,false,0) : await shots.PrepareFrameAsync(project,frame,png,ct);
    }
    /// <summary>The frame a shot starts from, as the PNG the composer inspects; its identity is the take and the image hash.</summary>
    public static async Task<(CompositionInput Identity, byte[] Bytes)?> StartFrameAsync(Guid project, Shot shot, IShotStore shots, CancellationToken ct)
    {
        if (shot.StartFrame is not { } start) return null;
        await using var frame = await shots.OpenAsync(project, start.TakeId, ShotTrashKind.Take, start.Frame, ct: ct)
            ?? throw new WorkspaceStoreException("The take this shot starts from is in Trash or was deleted. Restore it, or remove the starting frame.");
        using var buffer = new MemoryStream();
        await frame.Content.CopyToAsync(buffer, ct);
        var png = buffer.ToArray();
        return (new(start.TakeId, Convert.ToHexString(SHA256.HashData(png))), png);
    }
}
