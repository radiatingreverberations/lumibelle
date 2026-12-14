using lumibelle.Models;
using lumibelle.Services.AI;
using lumibelle.Services.Assets;
using lumibelle.Services.Production;
using lumibelle.Services.Shots;
using lumibelle.Services.Story;

namespace lumibelle.Services.Review;

/// <summary>Completes only interrupted legacy pick saves, then retires the stored plans. Never starts or cancels a render.</summary>
public sealed class LegacyReviewRecovery(ReviewPlanStore store, IShotStore shots, IAssetStore assets, TimeProvider clock, ILogger<LegacyReviewRecovery> logger)
{
    public async Task RetireAsync(Guid project, CancellationToken ct)
    {
        foreach (var old in await store.ListAsync(project, ct))
        {
            if (old.State is ReviewPlanState.Finished or ReviewPlanState.Stopped) continue;
            await ResumePicksAsync(old, project, ct);
            var current = await store.GetAsync(project, old.Id, ct);
            if (current.Steps.Any(s => s.PickingChoice is not null)) throw new WorkspaceStoreException("An interrupted pick still needs recovery.");
            await store.UpdateAsync(project, old.Id, p => p with
            {
                State = ReviewPlanState.Stopped,
                Steps = p.Steps.Select(s => s.Open ? s with { State = ReviewStepState.Skipped, Message = "Plan workflow retired. Queued requests remain in AI activity." } : s).ToArray(),
                Log = [.. p.Log, new(clock.GetUtcNow(), "Lumibelle", "Plan workflow retired after reconciling interrupted saves. Queued requests continue in AI activity.")]
            }, ct: ct);
        }
    }
    private async Task CommitPicksAsync(Guid projectId, Guid planId, IReadOnlyList<(ReviewPlanStep Step, Guid Choice)> steps, string who, bool resuming)
    {
        var commit = CancellationToken.None;
        var takePicks = steps.Where(s => s.Step.Kind != ReviewStepKind.EditImage).ToArray();
        var imagePicks = steps.Where(s => s.Step.Kind == ReviewStepKind.EditImage).ToArray();
        var latest = await shots.LoadAsync(projectId, commit);
        var library = await assets.LoadAsync(projectId, commit);
        var chosen = imagePicks.Select(p => new AssetImageReference(p.Step.AssetId!.Value, p.Choice)).ToHashSet();
        // What an interrupted run wrote and is known to own. A pick being made now has written nothing yet.
        var (ownedTakes, ownedImages) = resuming ? Owned(latest, library, steps) : (Array.Empty<(ReviewPlanStep Step, Guid Choice)>(), new HashSet<AssetImageReference>());
        try
        {
            foreach (var (step, choice) in takePicks)
            {
                if (latest.Shots.FirstOrDefault(s => s.Id == step.ShotId) is not { } shot || !latest.Takes.Any(t => t.Id == choice && t.ShotId == step.ShotId))
                    throw new WorkspaceStoreException("A chosen take is no longer in the project. It may be in Trash. Nothing was picked.");
                // The shot still has the take recorded as its earlier one, or this pick's take after an interrupted run. Anything
                // else is another editor's choice since, which the batch neither overwrites nor would undo to the earlier take.
                if (shot.SelectedTakeId != step.PickingFrom && shot.SelectedTakeId != choice)
                    throw new StaleSelectionException();
            }
            if (chosen.Any(c => library.Assets.FirstOrDefault(a => a.Id == c.AssetId)?.Images.Any(i => i.Id == c.ImageId) != true))
                throw new WorkspaceStoreException("A chosen image is no longer in Assets. It may be in Trash. Nothing was picked.");
        }
        catch (Exception e) when (e is StaleSelectionException or WorkspaceStoreException)
        {
            // Finishing an interrupted run: what it is known to own is undone before the record of what was there is cleared.
            if (resuming && !await UndoAsync(projectId, ownedTakes, latest.Revision, ownedImages, library.Revision))
            {
                logger.LogWarning("What interrupted picks in plan {Plan} wrote could not all be undone; their record is kept for the next pass.", planId);
                throw e is StaleSelectionException ? new WorkspaceStoreException("These picks could not be finished or undone yet. They are tried again on the next pass.") : e;
            }
            await ForgetPicksAsync(projectId, planId, steps, resuming ? Unowned(latest, library, steps, ownedTakes, ownedImages) : []);
            if (e is StaleSelectionException) throw new WorkspaceStoreException("Another take was selected for one of these shots meanwhile. Nothing was picked; look at the picks again.");
            throw;
        }
        var kept = library.Assets.SelectMany(a => a.Images.Where(i => i.PendingReview == true && chosen.Contains(new(a.Id, i.Id))).Select(i => new AssetImageReference(a.Id, i.Id))).ToHashSet();
        var changing = takePicks.Where(p => latest.Shots.Single(s => s.Id == p.Step.ShotId).SelectedTakeId != p.Choice).ToArray();
        // What this batch answers for: what it changes now, and what an interrupted run of it is known to have written.
        var mineTakes = changing.Concat(ownedTakes).ToArray();
        var mineImages = kept.Concat(ownedImages).ToHashSet();
        // The revision each save left, so an undo only touches a store nobody saved to since.
        long? selected = null, keptSaved = null;
        try
        {
            // Only the takes this batch changes are selected: a shot that already shows the chosen take is left as it is.
            if (changing.Length > 0)
            {
                foreach (var (step, choice) in changing) latest.Shots.Single(s => s.Id == step.ShotId).SelectedTakeId = choice;
                selected = (await shots.SaveAsync(projectId, latest.Shots, latest.Revision, "Choose production take", commit)).Revision;
            }
            if (kept.Count > 0)
                keptSaved = (await assets.SaveAsync(library with { Assets = library.Assets.Select(a => a with { Images = a.Images.Select(i => kept.Contains(new(a.Id, i.Id)) ? i with { PendingReview = false } : i).ToList() }).ToList() }, library.Revision, commit)).Revision;
            // The revisions those saves left are recorded, so that after a restart this batch's writes are told from anyone else's.
            if (selected is not null || keptSaved is not null)
            {
                var takeSteps = mineTakes.Select(p => p.Step.Id).ToHashSet();
                var imageSteps = imagePicks.Where(p => mineImages.Contains(new(p.Step.AssetId!.Value, p.Choice))).Select(p => p.Step.Id).ToHashSet();
                await store.UpdateAsync(projectId, planId, p => p with { Steps = p.Steps.Select(s =>
                    selected is { } r && takeSteps.Contains(s.Id) ? s with { PickingWrittenAt = r } : keptSaved is { } k && imageSteps.Contains(s.Id) ? s with { PickingWrittenAt = k } : s).ToArray() }, ct: commit);
            }
            await store.UpdateAsync(projectId, planId, p => steps.Aggregate(p, (current, pick) => pick.Step.Kind == ReviewStepKind.EditImage
                ? Picked(current, pick.Step.Id, s => Finished(s) with { NewImageId = pick.Choice }, who, "Picked an image.")
                : Picked(current, pick.Step.Id, s => Finished(s) with { TakeId = pick.Choice }, who, "Picked a take.")), ct: commit);
        }
        catch (Exception e) when (e is WorkspaceStoreException or WorkspaceConflictException or IOException or UnauthorizedAccessException)
        {
            var takesBack = await UndoAsync(projectId, mineTakes, selected ?? latest.Revision, new HashSet<AssetImageReference>(), 0);
            var imagesBack = await UndoAsync(projectId, [], 0, mineImages, keptSaved ?? library.Revision);
            if (resuming && !(takesBack && imagesBack))
            {
                logger.LogWarning("What interrupted picks in plan {Plan} wrote could not all be undone; their record is kept for the next pass.", planId);
                throw new WorkspaceStoreException("These picks could not be finished or undone yet. They are tried again on the next pass.", e);
            }
            await ForgetPicksAsync(projectId, planId, steps, resuming ? Unowned(latest, library, steps, ownedTakes, ownedImages) : []);
            if (selected is null && keptSaved is null && !resuming) throw;
            // Say so when undoing failed too, rather than claim nothing was picked.
            throw new WorkspaceStoreException(takesBack && imagesBack ? "The picks could not all be saved, so none was made. Try them again."
                : "The picks could not all be saved, and part of what was saved could not be undone: "
                    + string.Join(" and ", new[] { takesBack ? null : "check the selected takes in Shots", imagesBack ? null : "check the images waiting for review in Assets" }.OfType<string>())
                    + ". The steps still wait for their picks; make them again once that is sorted.", e);
        }
        foreach (var (step, choice) in imagePicks) await DiscardCandidatesAsync(projectId, step, step.ProducedImageIds.Where(i => i != choice).ToArray(), commit);
    }

    private ReviewPlanStep Finished(ReviewPlanStep step) => step with
    {
        State = ReviewStepState.Done, Message = null, FinishedUtc = clock.GetUtcNow(), PickingChoice = null, PickingFrom = null, PickingKeeps = null, PickingWrittenAt = null,
    };

    private sealed class StaleSelectionException : Exception;

    // What interrupted picks wrote and are known to own: a take selected, or an image kept, in a store still at the revision
    // their own save left. Anything else that matches a pick may be someone's choice since, and is never undone.
    private static ((ReviewPlanStep Step, Guid Choice)[] Takes, HashSet<AssetImageReference> Images) Owned(ShotDocument latest, AssetLibrary library, IReadOnlyList<(ReviewPlanStep Step, Guid Choice)> steps) =>
        (steps.Where(p => p.Step.Kind != ReviewStepKind.EditImage && p.Step.PickingWrittenAt == latest.Revision && Selects(latest, p)).ToArray(),
         steps.Where(p => p.Step.Kind == ReviewStepKind.EditImage && p.Step.PickingWrittenAt == library.Revision && Keeps(library, p))
             .Select(p => new AssetImageReference(p.Step.AssetId!.Value, p.Choice)).ToHashSet());

    // The steps whose interrupted pick may have written what is there now, but cannot be shown to have.
    private static Guid[] Unowned(ShotDocument latest, AssetLibrary library, IReadOnlyList<(ReviewPlanStep Step, Guid Choice)> steps,
        IReadOnlyList<(ReviewPlanStep Step, Guid Choice)> ownedTakes, IReadOnlySet<AssetImageReference> ownedImages) =>
        steps.Where(p => p.Step.Kind == ReviewStepKind.EditImage
                ? Keeps(library, p) && !ownedImages.Contains(new(p.Step.AssetId!.Value, p.Choice))
                : Selects(latest, p) && !ownedTakes.Any(o => o.Step.Id == p.Step.Id))
            .Select(p => p.Step.Id).ToArray();

    // The pick's take is selected in place of another one.
    private static bool Selects(ShotDocument latest, (ReviewPlanStep Step, Guid Choice) p) =>
        p.Step.PickingFrom != p.Choice && latest.Shots.FirstOrDefault(s => s.Id == p.Step.ShotId)?.SelectedTakeId == p.Choice;

    // The pick's image, which was waiting for review, is kept.
    private static bool Keeps(AssetLibrary library, (ReviewPlanStep Step, Guid Choice) p) => p.Step.PickingKeeps == true &&
        library.Assets.FirstOrDefault(a => a.Id == p.Step.AssetId)?.Images.FirstOrDefault(i => i.Id == p.Choice)?.PendingReview == false;

    // Puts back the takes and images given, each only while its store is at the revision given. Returns whether all of it is undone.
    private async Task<bool> UndoAsync(Guid projectId, IReadOnlyList<(ReviewPlanStep Step, Guid Choice)> takes, long takesAt, IReadOnlySet<AssetImageReference> images, long imagesAt)
    {
        var takesBack = takes.Count == 0 || await RestoreSelectionsAsync(projectId, takes.ToDictionary(p => p.Step.ShotId!.Value, p => p.Step.PickingFrom), takes, takesAt);
        var imagesBack = images.Count == 0 || await RestoreKeptAsync(projectId, images, imagesAt);
        return takesBack && imagesBack;
    }

    // Clears the record of picks that were not made. Failing to is only logged: the next pass then finishes those picks.
    // A step whose interrupted pick may have left its take selected or its image kept is told so, as that is left as it is.
    private async Task ForgetPicksAsync(Guid projectId, Guid planId, IReadOnlyList<(ReviewPlanStep Step, Guid Choice)> steps, IReadOnlyCollection<Guid> left)
    {
        var ids = steps.Select(s => s.Step.Id).ToHashSet();
        if (left.Count > 0) logger.LogWarning("Picks a restart interrupted in plan {Plan} could not be finished, and what they chose was left in place.", planId);
        try
        {
            await store.UpdateAsync(projectId, planId, p => p with
            {
                Steps = p.Steps.Select(s => !ids.Contains(s.Id) || s.State != ReviewStepState.Pick ? s : s with
                {
                    PickingChoice = null, PickingFrom = null, PickingKeeps = null, PickingWrittenAt = null,
                    Message = !left.Contains(s.Id) ? s.Message : s.Kind == ReviewStepKind.EditImage
                        ? "A restart interrupted this pick, and it could not be finished. The chosen image is still kept in Assets, as someone may have kept it there since: check it before picking again."
                        : "A restart interrupted this pick, and it could not be finished. The chosen take is still selected in Shots, as someone may have selected it there since: check it before picking again.",
                }).ToArray(),
                Log = left.Count == 0 ? p.Log : [.. p.Log, new(clock.GetUtcNow(), ReviewActionValidation.Director, "Picks a restart interrupted could not be finished. What they chose was left in place, as it may be someone's choice since.")],
            }, ct: CancellationToken.None);
        }
        catch (Exception e) when (e is WorkspaceStoreException or IOException) { logger.LogWarning(e, "The record of picks that were not made could not be cleared."); }
    }

    // Picks a restart interrupted are finished, on the director's word that was already given. If that fails, they are
    // undone as a failed pick is. Returns whether there was one.
    private async Task<bool> ResumePicksAsync(ReviewPlan plan, Guid projectId, CancellationToken ct)
    {
        var interrupted = plan.Steps.Where(s => s.State == ReviewStepState.Pick && s.PickingChoice is not null).Select(s => (s, s.PickingChoice!.Value)).ToArray();
        if (interrupted.Length == 0) return false;
        // Either way the plan is read again; the caller tries this once per advance.
        try { await CommitPicksAsync(projectId, plan.Id, interrupted, ReviewActionValidation.Director, resuming: true); }
        catch (WorkspaceStoreException e) { logger.LogWarning(e, "Picks interrupted in review plan {Plan} could not be finished.", plan.Id); }
        return true;
    }

    // Returns the images a failed batch kept to waiting for review, where nothing else changed them since.
    // Each undoes the batch's own save only while the store is still at the revision that save left: once someone else has
    // saved, what is there may be their choice, and it is left alone and reported. A save that fails for another reason is
    // tried again a few times. Returns whether the batch's change is gone.
    private const int UndoAttempts = 3;

    private async Task<bool> RestoreKeptAsync(Guid projectId, IReadOnlySet<AssetImageReference> kept, long savedRevision)
    {
        for (var attempt = 1; ; attempt++)
        try
        {
            var library = await assets.LoadAsync(projectId, CancellationToken.None);
            if (library.Revision != savedRevision) return false;
            if (!library.Assets.Any(a => a.Images.Any(i => i.PendingReview == false && kept.Contains(new(a.Id, i.Id))))) return true;
            await assets.SaveAsync(library with { Assets = library.Assets.Select(a => a with { Images = a.Images.Select(i => i.PendingReview == false && kept.Contains(new(a.Id, i.Id)) ? i with { PendingReview = true } : i).ToList() }).ToList() }, library.Revision, CancellationToken.None);
            return true;
        }
        catch (Exception e) when (e is WorkspaceStoreException or WorkspaceConflictException or IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(e, "The images kept by a batch of picks that failed could not be returned to review (attempt {Attempt}).", attempt);
            if (attempt >= UndoAttempts) return false;
        }
    }

    // Puts back the selections a failed batch made, where nothing else changed them since.
    private async Task<bool> RestoreSelectionsAsync(Guid projectId, IReadOnlyDictionary<Guid, Guid?> before, IReadOnlyList<(ReviewPlanStep Step, Guid Choice)> made, long savedRevision)
    {
        for (var attempt = 1; ; attempt++)
        try
        {
            var latest = await shots.LoadAsync(projectId, CancellationToken.None); var changed = false;
            if (latest.Revision != savedRevision) return false;
            foreach (var (step, choice) in made)
                if (latest.Shots.FirstOrDefault(s => s.Id == step.ShotId) is { } shot && shot.SelectedTakeId == choice) { shot.SelectedTakeId = before[shot.Id]; changed = true; }
            if (changed) await shots.SaveAsync(projectId, latest.Shots, latest.Revision, "Choose production take", CancellationToken.None);
            return true;
        }
        catch (Exception e) when (e is WorkspaceStoreException or WorkspaceConflictException or IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(e, "The takes selected by a batch of picks that failed could not be put back (attempt {Attempt}).", attempt);
            if (attempt >= UndoAttempts) return false;
        }
    }

    private ReviewPlan Picked(ReviewPlan plan, Guid stepId, Func<ReviewPlanStep, ReviewPlanStep> change, string who, string what) =>
        plan.Active && plan.Step(stepId)?.State == ReviewStepState.Pick ? Set(plan, stepId, change, who, what) : throw new WorkspaceStoreException("This step has nothing waiting for a pick.");

    // The candidates not chosen go to Trash, where they can be restored. Failing to move them never undoes a pick.
    private async Task DiscardCandidatesAsync(Guid projectId, ReviewPlanStep step, IReadOnlyCollection<Guid> images, CancellationToken ct)
    {
        // Disk errors count as well: the candidates then stay in Assets, waiting for review, and the pick is still recorded.
        try
        {
            var library = await assets.LoadAsync(projectId, ct);
            var pending = images.Where(id => library.Assets.Any(a => a.Id == step.AssetId && a.Images.Any(i => i.Id == id && i.PendingReview == true))).Select(id => new AssetImageReference(step.AssetId!.Value, id)).ToArray();
            if (pending.Length == 0) return;
            await assets.DiscardPendingImagesAsync(projectId, Guid.NewGuid(), pending, library.Revision, ct);
        }
        catch (Exception e) when (e is WorkspaceStoreException or WorkspaceConflictException or IOException or UnauthorizedAccessException)
        { logger.LogWarning(e, "Image candidates of step {Step} could not be moved to Trash.", step.Id); }
    }

    private ReviewPlan Set(ReviewPlan plan, Guid stepId, Func<ReviewPlanStep, ReviewPlanStep> change, string who, string what) =>
        plan with { Steps = plan.Steps.Select(s => s.Id == stepId ? change(s) : s).ToArray(), Log = [.. plan.Log, new(clock.GetUtcNow(), who, what)] };
}

/// <summary>Retries upgrade recovery after transient store failures or a project-format upgrade.</summary>
public sealed class LegacyReviewRecoveryWorker(LegacyReviewRecovery recovery, IProjectStore projects, ILogger<LegacyReviewRecoveryWorker> logger) : BackgroundService
{
    internal TimeSpan RetryInterval { get; init; } = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var completed = new HashSet<Guid>();
        while (!stoppingToken.IsCancellationRequested)
        {
            await RecoverPendingAsync(completed, stoppingToken);
            await Task.Delay(RetryInterval, stoppingToken);
        }
    }

    private async Task RecoverPendingAsync(HashSet<Guid> completed, CancellationToken ct)
    {
        ProjectLibrary library;
        try { library = await projects.ListAsync(ct); }
        catch (Exception e) when (IsStorageError(e))
        {
            logger.LogWarning(e, "Could not list projects for legacy review recovery. Will retry.");
            return;
        }

        foreach (var project in library.Projects)
        {
            if (completed.Contains(project.Id)) continue;
            try
            {
                await recovery.RetireAsync(project.Id, ct);
                completed.Add(project.Id);
            }
            catch (Exception e) when (IsStorageError(e))
            {
                logger.LogWarning(e, "Legacy review recovery for {Project} will be retried.", project.Id);
            }
        }
    }

    private static bool IsStorageError(Exception e) => e is WorkspaceStoreException or ProjectStoreException or IOException;
}
