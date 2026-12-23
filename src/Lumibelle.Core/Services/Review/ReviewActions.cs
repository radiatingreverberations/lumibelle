using System.Text.Json;
using lumibelle.Models;
using lumibelle.Services.AI;
using lumibelle.Services.Assets;
using lumibelle.Services.Production;
using lumibelle.Services.Shots;
using lumibelle.Services.Story;

namespace lumibelle.Services.Review;

/// <summary>Direct MCP operations through the same stores and capture services used by the studios.</summary>
public sealed class ReviewActions(IProductionStore production, IShotStore shots, ICutStore cuts, IAssetStore assets,
    IReviewRenderQueue renders, AiJobCoordinator jobs, IAiJobStore jobStore, ProjectFiles files, IGenerationSetupStore setups)
{
    public async Task ApplyAsync(ProjectReviewSnapshot snapshot, ReviewStepProposal action, long expectedVersion, long expectedShotsRevision, Guid? requestId, CancellationToken ct)
    {
        if (action.Kind is ReviewStepKind.GenerateTakes or ReviewStepKind.EditImage or ReviewStepKind.UpdateCut)
            throw new WorkspaceStoreException("Use the generation or cut tool for this operation.");
        var row = snapshot.Row(action.ShotId ?? Guid.Empty) ?? throw new WorkspaceStoreException("Name a shot.");
        if (row.Setup?.Version != expectedVersion || snapshot.Shots.Revision != expectedShotsRevision) throw new WorkspaceConflictException();
        // A same-take selection is a harmless repeat of the desired state.
        if (action.Kind == ReviewStepKind.UseTake && row.Coverage.SelectedTakeId == action.TakeId) return;
        var step = ReviewActionValidation.Build(snapshot, action, "MCP");
        if (action.Kind == ReviewStepKind.TrimTake)
            step = step with { Id = requestId is { } id && id != Guid.Empty ? id : throw new WorkspaceStoreException("A trim needs a request_id UUID to make retries safe.") };
        var issue = await ApplyAsync(snapshot, step, expectedVersion, expectedShotsRevision, ct);
        if (issue is not null) throw new WorkspaceStoreException(issue);
    }

    public Task UpdateCutAsync(ProjectReviewSnapshot snapshot, long expectedRevision, CancellationToken ct) => UpdateCutAsync(snapshot.ProjectId, expectedRevision, ct);

    public Task UpdateCutAsync(ProjectReviewSnapshot snapshot, long expectedRevision, bool addMissing, CancellationToken ct) => UpdateCutAsync(snapshot.ProjectId, expectedRevision, ct, addMissing);

    public async Task RemoveCutClipAsync(Guid projectId, int clipIndex, long expectedRevision, CancellationToken ct)
    {
        var cut = await cuts.LoadAsync(projectId, ct);
        if (cut.Revision != expectedRevision) throw new WorkspaceConflictException();
        if (clipIndex < 0 || clipIndex >= cut.Clips.Count) throw new WorkspaceStoreException($"Choose a clip from 1 to {cut.Clips.Count}.");
        cut.Clips.RemoveAt(clipIndex);
        await cuts.SaveAsync(projectId, cut.Clips, expectedRevision, ct);
    }

    private sealed record SavedRender(string Intent, AiJobSubmission Submission, bool Enqueued = false);

    /// <summary>Save the captured input before queueing it. Repeating an identity always uses that input, even after a restart.</summary>
    public async Task<AiJobHeader> GenerateAsync(ProjectReviewSnapshot snapshot, ReviewStepProposal action, long expectedVersion, Guid requestId, CancellationToken ct)
        => await SubmitAsync(snapshot.ProjectId, requestId, new { snapshot.ProjectId, action, expectedVersion }, async () =>
        {
            var step = ReviewActionValidation.Build(snapshot, action, "MCP");
            AiJobSubmission submission;
            if (step.Kind == ReviewStepKind.GenerateTakes)
            {
                var row = snapshot.Row(step.ShotId!.Value)!;
                if (row.Setup?.Version != expectedVersion) throw new WorkspaceConflictException();
                var setup = await RenderSetupAsync(snapshot.ProjectId, step, ct);
                if (action.Seed is { } seed) setup = setup with { Seed = seed };
                // All bound setups carry the shared prompt and references. Compare against the version the caller read.
                var current = Setup(await production.LoadAsync(snapshot.ProjectId, ct), row.Id);
                if (current.Version != expectedVersion) throw new WorkspaceConflictException();
                submission = await renders.CaptureAsync(requestId, snapshot.ProjectId, setup, step.Takes, step.Resolution, step.Preset, ct);
            }
            else if (step.Kind == ReviewStepKind.EditImage)
            {
                var owner = snapshot.Assets.Assets.Single(a => a.Id == step.AssetId);
                var image = owner.Images.Single(i => i.Id == step.ImageId);
                if (snapshot.Assets.Revision != expectedVersion || (await assets.LoadAsync(snapshot.ProjectId, ct)).Revision != expectedVersion) throw new WorkspaceConflictException();
                submission = await renders.CaptureEditAsync(requestId, owner.Id, new ReferenceEditRequest
                {
                    ProjectId = snapshot.ProjectId, SourceAssetId = owner.Id, SourceImageId = image.Id, Prompt = step.After!, AspectRatio = ImageAspectPolicy.FromImage1,
                    Count = step.Takes, PendingReview = true, Resolution = step.Workflow == ImageWorkflow.MiniMaxH3Image ? 2048 : 1024,
                    Look = LookPolicy.Capture(owner, image.LookId), Workflow = step.Workflow, H3Preset = step.Preset
                }, [new(owner.Id, image.Id), .. step.ReferenceImages], ct);
            }
            else throw new WorkspaceStoreException("Choose video generation or an image edit.");
            return submission;
        }, ct);

    public async Task<AiJobHeader> SubmitAsync(Guid project, Guid requestId, object intentData, Func<Task<AiJobSubmission>> capture, CancellationToken ct)
    {
        if (requestId == Guid.Empty) throw new WorkspaceStoreException("Give a nonempty request_id UUID and reuse it only for retries.");
        var directory = await files.DirectoryAsync(project, ct);
        var path = Path.Combine(directory, "mcp-requests", requestId.ToString("D") + ".json");
        var intent = JsonSerializer.Serialize(intentData, AtomicJsonFile.Options);
        using var gate = await ProjectFiles.LockAsync(path, ct);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var saved = await AtomicJsonFile.ReadAsync<SavedRender>(path, ct);
        if (saved is not null)
        {
            if (saved.Intent != intent) throw new WorkspaceStoreException("This request_id already belongs to different generation inputs.");
            if (saved.Enqueued)
                return (await jobStore.ReadAsync(ct)).Jobs.FirstOrDefault(j => j.Id == requestId)
                    ?? throw new WorkspaceStoreException("This request was already submitted and has since been removed from AI activity. Use a new request_id only for an authorized new render.");
            var recovered = await jobs.EnqueueAsync(saved.Submission, CancellationToken.None);
            await AtomicJsonFile.WriteAsync(path, saved with { Enqueued = true }, CancellationToken.None);
            return recovered;
        }
        // An identity used in another project or by another producer must never be recaptured.
        if ((await jobStore.ReadAsync(ct)).Jobs.Any(j => j.Id == requestId)) throw new WorkspaceStoreException("This request_id already belongs to another request.");
        var submission = await capture();
        var receipt = new SavedRender(intent, submission);
        await AtomicJsonFile.WriteAsync(path, receipt, ct);
        var queued = await jobs.EnqueueAsync(submission, CancellationToken.None);
        await AtomicJsonFile.WriteAsync(path, receipt with { Enqueued = true }, CancellationToken.None);
        return queued;
    }

    public async Task SelectImageAsync(Guid project, Guid asset, Guid image, long expectedRevision, CancellationToken ct)
    {
        var library = await assets.LoadAsync(project, ct);
        if (library.Revision != expectedRevision) throw new WorkspaceConflictException();
        var owner = library.Assets.SingleOrDefault(a => a.Id == asset) ?? throw new WorkspaceStoreException("The asset no longer exists.");
        var candidate = owner.Images.SingleOrDefault(i => i.Id == image) ?? throw new WorkspaceStoreException("The image no longer exists.");
        if (candidate.PendingReview != true) return;
        await assets.SaveAsync(library with { Assets = library.Assets.Select(a => a.Id != asset ? a : a with { Images = a.Images.Select(i => i.Id != image ? i : i with { PendingReview = false }).ToList() }).ToList() }, expectedRevision, ct);
    }
    private async Task<string?> ApplyAsync(ProjectReviewSnapshot snapshot, ReviewPlanStep step, long expectedVersion, long expectedShotsRevision, CancellationToken ct)
    {
        var project = snapshot.ProjectId;
        if (step.Kind == ReviewStepKind.UpdateCut) { await UpdateCutAsync(project, snapshot.Cut.Revision, ct); return null; }
        var shotId = step.ShotId!.Value;
        if (step.Kind == ReviewStepKind.SetDuration)
        {
            var latest = await shots.LoadAsync(project, ct);
            if (latest.Revision != expectedShotsRevision) throw new WorkspaceConflictException();
            var coverage = latest.Shots.Single(s => s.Id == shotId);
            if (coverage.Duration == step.Duration) return null;
            if (coverage.Duration != step.DurationBefore) throw new WorkspaceStoreException("The shot's duration changed after this step was written. Propose a new duration step against the current shot.");
            coverage.Duration = step.Duration;
            await shots.SaveAsync(project, latest.Shots, latest.Revision, "Change shot duration", ct);
            return null;
        }
        if (step.Kind == ReviewStepKind.TrimTake)
        {
            // The step id is the trim identity: a restart between publication and recording this step reuses the receipt.
            var range = step.Trim!;
            await shots.TrimTakeAsync(project, new(step.TakeId!.Value, step.Id, range.StartFrame, range.EndFrameExclusive), ct: ct);
            return null;
        }
        if (step.Kind == ReviewStepKind.UseTake)
        {
            if (!snapshot.Shots.Takes.Any(t => t.Id == step.TakeId && t.ShotId == shotId)) return "That take is no longer one of this shot's takes.";
            await SelectAsync(project, shotId, step.TakeId!.Value, expectedShotsRevision, ct); return null;
        }
        var setup = Setup(await production.LoadAsync(project, ct), shotId).Copy();
        if (setup.Version != expectedVersion) throw new WorkspaceConflictException();
        var shot = setup.Shot;
        switch (step.Kind)
        {
            case ReviewStepKind.AddPicture:
                if (shot.Images.Any(i => i.Kind == ShotImageKind.AssetImage && i.AssetId == step.AssetId && i.MediaId == step.ImageId)) return null;
                var addedOwner = snapshot.Assets.Assets.FirstOrDefault(a => a.Id == step.AssetId);
                var addedImage = addedOwner?.Images.FirstOrDefault(i => i.Id == step.ImageId);
                if (addedImage is null || addedImage.PendingReview == true) throw new WorkspaceStoreException("The picture to add is no longer available for use.");
                shot.Images.Add(new() { Id = step.Id, Kind = ShotImageKind.AssetImage, AssetId = addedOwner!.Id, MediaId = addedImage.Id, Name = addedOwner.Name, LookId = addedImage.LookId });
                break;
            case ReviewStepKind.RemoveReel:
                if (shot.Videos.RemoveAll(v => v.Id == step.ReelBindingId) == 0) return null;
                break;
            case ReviewStepKind.SetPrompt:
                if (ReviewActionValidation.Text(setup.Prompt) != ReviewActionValidation.Text(step.After))
                {
                    if (ReviewActionValidation.Text(setup.Prompt) != ReviewActionValidation.Text(step.Before)) return "The prompt was edited after this step was written.";
                    setup.Prompt = step.After!;
                    setup = Setup(await production.SaveAsync(project, setup, setup.Version, ct), shotId);
                }
                await production.AcceptAsync(project, setup.Id, setup.Version, ct: ct);
                return null;
            case ReviewStepKind.MarkPromptReviewed:
                if (ReviewActionValidation.Text(setup.Prompt) != ReviewActionValidation.Text(step.Before)) return "The prompt was edited after this step was written.";
                await production.AcceptAsync(project, setup.Id, setup.Version, ct: ct);
                return null;
            case ReviewStepKind.SetVoice:
                var character = snapshot.Assets.Assets.FirstOrDefault(a => a.Id == step.CharacterAssetId) ?? throw new WorkspaceStoreException("The character is no longer in Assets.");
                var choice = ShotCopy.Of(shot.CharacterVoices?.FirstOrDefault(c => c.AssetId == character.Id) ?? CharacterVoices.Initial(shot, character, snapshot.Assets));
                if (step.VoiceId is { } voiceId)
                {
                    var voice = snapshot.Assets.Voices.FirstOrDefault(v => v.Id == voiceId && v.AssetId == character.Id) ?? throw new WorkspaceStoreException("The voice recording is no longer in Assets.");
                    if (!choice.SpeakerConfirmed || choice.Source == CharacterVoiceSource.Unselected && choice.Speaker.Length == 0)
                    {
                        // Which dialogue speaker is this character? Only an unambiguous name decides it.
                        var speakers = shot.Dialogue.Select(d => d.Speaker.Trim()).Where(s => DialogueSpeakers.Names(s, character.Name)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                        if (speakers.Length > 1) throw new WorkspaceStoreException($"More than one dialogue speaker could be {character.Name}. Choose the speaker in Manage references.");
                        choice.Speaker = speakers.FirstOrDefault() ?? ""; choice.SpeakerConfirmed = true;
                    }
                    CharacterVoices.SelectRecording(choice, voice, fromDefault: character.DefaultVoiceId == voice.Id);
                }
                else { choice.Source = CharacterVoiceSource.None; choice.Recording = null; choice.ReelBindingId = null; choice.ReelMediaId = null; choice.Excerpt = null; choice.SourceName = ""; choice.FromDefault = false; choice.SpeakerConfirmed = true; }
                CharacterVoices.Set(shot, choice, snapshot.Assets); CharacterVoices.Validate(shot);
                break;
            case ReviewStepKind.AddShotFrame:
                var source = step.Frame!;
                var takeId = source.TakeId ?? snapshot.Row(source.FromShotId!.Value)?.Coverage.SelectedTakeId ?? throw new WorkspaceStoreException("The shot supplying the frame has no selected take.");
                var take = snapshot.Shots.Takes.FirstOrDefault(t => t.Id == takeId) ?? throw new WorkspaceStoreException("The take supplying the frame is no longer in this project.");
                var frame = source.Resolve(take);
                if (frame < 0 || frame >= take.FrameCount) throw new WorkspaceStoreException($"The take supplying the frame has frames 1 to {take.FrameCount}.");
                if (shot.ShotFrames.Any(f => f.TakeId == take.Id && f.Frame == frame)) return null;
                shot.ShotFrames.Add(new(Guid.NewGuid(), take.Id, frame, source.Name));
                break;
            case ReviewStepKind.RemoveShotFrame:
                if (shot.ShotFrames.RemoveAll(f => f.TakeId == step.Frame!.TakeId && f.Frame == step.Frame.Index) == 0) return null;
                break;
            case ReviewStepKind.ReplacePicture:
                var binding = shot.Images.FirstOrDefault(i => i.Kind == ShotImageKind.AssetImage && i.AssetId == step.AssetId && i.MediaId == step.ImageId);
                if (binding is null) return shot.Images.Any(i => i.AssetId == step.NewAssetId && i.MediaId == step.NewImageId) ? null : "This shot no longer selects the picture that was to be replaced.";
                var owner = snapshot.Assets.Assets.FirstOrDefault(a => a.Id == step.NewAssetId); var image = owner?.Images.FirstOrDefault(i => i.Id == step.NewImageId);
                if (owner is null || image is null || image.PendingReview == true) throw new WorkspaceStoreException("The replacement picture is no longer in Assets.");
                // The binding keeps its place, role and guidance, so <Picture N> in the prompt still means the same subject.
                binding.AssetId = owner.Id; binding.MediaId = image.Id;
                break;
            case ReviewStepKind.RemovePicture:
                if (shot.Images.RemoveAll(i => i.Kind == ShotImageKind.AssetImage && i.AssetId == step.AssetId && i.MediaId == step.ImageId) == 0) return null;
                break;
            default: throw new WorkspaceStoreException("That kind of step is not supported.");
        }
        H3Policy.Validate(shot, ready: false, requireScene: false);
        await production.SaveAsync(project, setup, setup.Version, ct);
        return null;
    }

    private async Task<ProductionComposition> RenderSetupAsync(Guid project, ReviewPlanStep step, CancellationToken ct)
    {
        var shotId = step.ShotId!.Value; var document = await production.LoadAsync(project, ct);
        var library = setups is null ? null : await setups.LoadAsync(ct);
        var preset = step.GenerationSetupId is { } id
            ? library?.Setups.FirstOrDefault(s => s.Id == id) ?? throw new WorkspaceStoreException($"The generation setup “{step.GenerationSetupName}” no longer exists. Read list_video_options again.")
            : library?.Active();
        if (preset is null) return Setup(document, shotId);
        if (preset.Archived) throw new WorkspaceStoreException($"The generation setup “{preset.Name}” was archived since it was read. Restore it, or read list_video_options again.");
        if (document.Compositions.FirstOrDefault(c => c.ShotId == shotId && c.GenerationSetupId == preset.Id && !c.Archived) is { } bound) return bound;
        var source = (await shots.LoadAsync(project, ct)).Shots.FirstOrDefault(s => s.Id == shotId) ?? throw new WorkspaceStoreException("The shot was removed.");
        var created = new ProductionComposition { ShotId = shotId, Shot = ProductionPolicy.CoverageCopy(source), SourceFingerprint = ProductionPolicy.SourceFingerprint(source) };
        preset.Apply(created);
        return (await production.SaveAsync(project, created, 0, ct)).Compositions.First(c => c.Id == created.Id);
    }

    // The setup that carries the shot's shared prompt and references, as the review reads it.
    private static ProductionComposition Setup(ProductionDocument document, Guid shotId) =>
        document.Compositions.FirstOrDefault(c => c.ShotId == shotId && !c.Archived) ?? document.Compositions.FirstOrDefault(c => c.ShotId == shotId)
        ?? throw new WorkspaceStoreException("The shot has no setup. It may have been removed.");

    private async Task SelectAsync(Guid projectId, Guid shotId, Guid takeId, long expectedRevision, CancellationToken ct)
    {
        var latest = await shots.LoadAsync(projectId, ct);
        if (latest.Revision != expectedRevision) throw new WorkspaceConflictException();
        var shot = latest.Shots.FirstOrDefault(s => s.Id == shotId) ?? throw new WorkspaceStoreException("The shot was removed.");
        if (!latest.Takes.Any(t => t.Id == takeId && t.ShotId == shotId)) throw new WorkspaceStoreException("That take is no longer one of this shot's takes. It may be in Trash.");
        if (shot.SelectedTakeId == takeId) return;
        shot.SelectedTakeId = takeId;
        await shots.SaveAsync(projectId, latest.Shots, latest.Revision, "Choose production take", ct);
    }

    /// <summary>Replaces each clip whose shot has another take selected, and adds selected shots the cut lacks at their place in shot order.</summary>
    private async Task UpdateCutAsync(Guid projectId, long expectedRevision, CancellationToken ct, bool addMissing = true)
    {
        var cut = await cuts.LoadAsync(projectId, ct); var latest = await shots.LoadAsync(projectId, ct);
        if (cut.Revision != expectedRevision) throw new WorkspaceConflictException();
        var order = latest.Shots.Select((s, i) => (s.Id, i)).ToDictionary(x => x.Id, x => x.i);
        ShotTake? Selected(Shot shot) => latest.Takes.FirstOrDefault(t => t.Id == shot.SelectedTakeId && t.ShotId == shot.Id);
        var clips = new List<CutClip>(); var changed = false;
        foreach (var clip in cut.Clips)
        {
            var shot = latest.Shots.FirstOrDefault(s => s.Id == clip.ShotId);
            if (shot is not null && Selected(shot) is { } take && take.Id != clip.TakeId)
            {
                clips.Add(CutRefinements.Replace(clip, shot, take, latest));
                changed = true;
            }
            else clips.Add(clip);
        }
        var visible = clips.SelectMany(c => c.Pictures()).Select(p => p.TakeId).ToHashSet();
        foreach (var shot in latest.Shots.Where(s => addMissing && clips.All(c => c.ShotId != s.Id) &&
            (s.SelectedTakeId == null || !visible.Contains(s.SelectedTakeId.Value))))
        {
            if (Selected(shot) is not { } take) continue;
            var after = clips.FindLastIndex(c => order.TryGetValue(c.ShotId, out var position) && position < order[shot.Id]);
            clips.Insert(after + 1, CutClip.From(shot, take)); changed = true;
        }
        if (changed) await cuts.SaveAsync(projectId, clips, cut.Revision, ct);
    }

}
