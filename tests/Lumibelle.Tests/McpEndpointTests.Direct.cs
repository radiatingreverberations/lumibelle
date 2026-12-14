using System.Text.Json;
using lumibelle;
using lumibelle.Mcp;
using lumibelle.Services;
using lumibelle.Services.Assets;
using lumibelle.Models;
using lumibelle.Services.AI;
using lumibelle.Services.Production;
using lumibelle.Services.Review;
using lumibelle.Services.Shots;
using lumibelle.Services.Story;
using Microsoft.Extensions.DependencyInjection;

namespace Lumibelle.Tests;

public sealed partial class McpEndpointTests
{
    private static long Version(JsonElement shot) => shot.GetProperty("setup").GetProperty("version").GetInt64();
    private static long ShotsRevision(JsonElement shot) => shot.GetProperty("shotsRevision").GetInt64();

    [Fact]
    public async Task EditingIsHiddenAndRefusedUntilLibraryEditAccessIsEnabled()
    {
        var (project, _) = await ProjectWithShotAsync();
        await using var client = await ConnectAsync(await EnableAsync());
        var tools = await client.ListToolsAsync(cancellationToken: Ct);
        Assert.DoesNotContain(tools, t => ReviewActionTools.Writes.Contains(t.Name));
        Assert.DoesNotContain(tools, t => t.Name.Contains("plan"));
        var denied = await client.CallToolAsync("edit_shot", new Dictionary<string, object?>
        {
            ["project"] = project, ["shot"] = "#1", ["kind"] = "SetPrompt", ["prompt"] = "New prompt", ["expected_version"] = 0, ["expected_shots_revision"] = 0
        }, cancellationToken: Ct);
        Assert.True(denied.IsError);
        Assert.Contains("editing", TextOf(denied));
        await EnableAsync(approval: true);
        Assert.Contains(await client.ListToolsAsync(cancellationToken: Ct), t => t.Name == "edit_shot");
    }

    [Fact]
    public async Task DirectPromptEditRejectsAStaleStudioVersion()
    {
        var (project, _) = await ProjectWithShotAsync();
        await using var client = await ConnectAsync(await EnableAsync(approval: true));
        var before = await CallAsync(client, "get_shot", new { project, shot = "#1" });
        var changed = await CallAsync(client, "edit_shot", new { project, shot = "#1", kind = "SetPrompt", prompt = "A quiet close-up.", expected_version = Version(before), expected_shots_revision = ShotsRevision(before) });
        Assert.Equal("A quiet close-up.", changed.GetProperty("prompt").GetString());
        // A studio save lands after the MCP client reads the updated version.
        var production = _app.Services.GetRequiredService<IProductionStore>();
        var studio = (await production.LoadAsync(project, Ct)).Compositions.Single();
        studio.Prompt = "The studio's concurrent edit.";
        await production.SaveAsync(project, studio, studio.Version, Ct);
        var conflict = await client.CallToolAsync("edit_shot", new Dictionary<string, object?>
        {
            ["project"] = project, ["shot"] = "#1", ["kind"] = "SetPrompt", ["prompt"] = "Stale edit", ["expected_version"] = Version(changed), ["expected_shots_revision"] = ShotsRevision(changed)
        }, cancellationToken: Ct);
        Assert.True(conflict.IsError);
        Assert.Contains("changed", TextOf(conflict));
        Assert.Equal("The studio's concurrent edit.", (await CallAsync(client, "get_shot", new { project, shot = "#1" })).GetProperty("prompt").GetString());
    }

    [Fact]
    public async Task ReelBindingCanBeDiscoveredRemovedAndVerifiedDirectly()
    {
        var (project, _) = await ProjectWithShotAsync();
        var production = _app.Services.GetRequiredService<IProductionStore>();
        var setup = (await production.LoadAsync(project, Ct)).Compositions.Single();
        var binding = new ShotVideoBinding { Media = new(Guid.NewGuid(), new string('A', 64), 100, 64, 64, 48, 24, 2, false) };
        setup.Shot.Videos.Add(binding);
        await production.SaveAsync(project, setup, setup.Version, Ct);
        await using var client = await ConnectAsync(await EnableAsync(approval: true));
        var before = await CallAsync(client, "get_shot", new { project, shot = "#1" });
        var id = before.GetProperty("reels")[0].GetProperty("bindingId").GetGuid();
        Assert.Equal(binding.Id, id);
        var after = await CallAsync(client, "edit_shot", new { project, shot = "#1", kind = "RemoveReel", reel_binding = id, expected_version = Version(before), expected_shots_revision = ShotsRevision(before) });
        Assert.Empty(after.GetProperty("reels").EnumerateArray());
        var duration = await CallAsync(client, "edit_shot", new { project, shot = "#1", kind = "SetDuration", duration = 3, expected_version = Version(after), expected_shots_revision = ShotsRevision(after) });
        Assert.Equal(3, duration.GetProperty("seconds").GetDouble());
    }

    [Fact]
    public async Task ConcurrentAndReconnectedGenerationRetriesReuseOneCapturedJob()
    {
        var (project, _) = await ProjectWithShotAsync();
        var token = await EnableAsync(approval: true);
        await using var client = await ConnectAsync(token);
        await _app.Services.GetRequiredService<AiJobCoordinator>().SetPausedAsync(AiBackend.ComfyUI, true, Ct);
        var shot = await CallAsync(client, "get_shot", new { project, shot = "#1" });
        var id = Guid.NewGuid();
        var args = new { project, shot = "#1", request_id = id, takes = 2, expected_version = Version(shot) };
        var replies = await Task.WhenAll(CallAsync(client, "generate_takes", args), CallAsync(client, "generate_takes", args));
        Assert.All(replies, r => Assert.Equal(id, r.GetProperty("id").GetGuid()));
        await using var reconnect = await ConnectAsync(token);
        var repeated = await CallAsync(reconnect, "generate_takes", args);
        Assert.Equal(id, repeated.GetProperty("id").GetGuid());
        Assert.Single(_renders.Captured);
        Assert.Single((await _app.Services.GetRequiredService<IAiJobStore>().ReadAsync(Ct)).Jobs, j => j.Id == id);
        var changed = await reconnect.CallToolAsync("generate_takes", new Dictionary<string, object?> { ["project"] = project, ["shot"] = "#1", ["request_id"] = id, ["takes"] = 3, ["expected_version"] = Version(shot) }, cancellationToken: Ct);
        Assert.True(changed.IsError);
        await CallAsync(client, "cancel_request", new { request = id });
        var finished = await CallAsync(reconnect, "wait_for_request", new { project, request = id, after_version = repeated.GetProperty("version").GetInt64(), seconds = 1 });
        Assert.Equal("Cancelled", finished.GetProperty("state").GetString());
        var other = await _app.Services.GetRequiredService<IProjectStore>().CreateAsync(new("Other", ""), Ct);
        var foreign = await reconnect.CallToolAsync("get_request", new Dictionary<string, object?> { ["project"] = other.Id, ["request"] = id }, cancellationToken: Ct);
        Assert.True(foreign.IsError);
        await _app.Services.GetRequiredService<IAiJobStore>().ResetProductionAsync(project, Ct);
        var removed = await reconnect.CallToolAsync("generate_takes", JsonSerializer.SerializeToElement(args).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value), cancellationToken: Ct);
        Assert.True(removed.IsError);
        Assert.Contains("already submitted", TextOf(removed));
        Assert.Single(_renders.Captured);
    }

    [Fact]
    public async Task LegacyApprovalSettingsDoNotGrantBroaderEditingAccess()
    {
        var data = Path.Combine(_root, "legacy-access"); Directory.CreateDirectory(data);
        await File.WriteAllTextAsync(Path.Combine(data, "agent-access.json"), """{"schemaVersion":1,"revision":2,"enabled":true,"allowClientApproval":true}""", Ct);
        var access = new FileAgentAccessStore(new ApplicationPaths(data), new WebSecretProtector(new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider()));
        Assert.False((await access.LoadAsync(Ct)).AllowEdits);
        Assert.True((await access.SaveAsync(true, true, 2, Ct)).AllowEdits);
    }

    [Fact]
    public async Task RetiringLegacyPlansSkipsFutureStepsAndPreservesQueuedJobsAndHistory()
    {
        var (project, shot) = await ProjectWithShotAsync();
        var job = Guid.NewGuid();
        var original = new ReviewPlan { Title = "Legacy", State = ReviewPlanState.Approved, Steps = [new() { Kind = ReviewStepKind.GenerateTakes, ShotId = shot.Id, State = ReviewStepState.Running, JobId = job }, new() { Kind = ReviewStepKind.SetPrompt, ShotId = shot.Id, State = ReviewStepState.Waiting, After = "Must not apply" }] };
        var directory = await _app.Services.GetRequiredService<ProjectFiles>().DirectoryAsync(project, Ct);
        using (await ProjectFiles.LockAsync(directory, Ct))
            await ReviewPlanStore.Documents.SaveAsync(directory, project, new ReviewPlanDocument { ProjectId = project, Plans = [original] }, Ct);
        await _app.Services.GetRequiredService<LegacyReviewRecovery>().RetireAsync(project, Ct);
        var saved = Assert.Single(await _app.Services.GetRequiredService<ReviewPlanStore>().ListAsync(project, Ct));
        Assert.Equal(ReviewPlanState.Stopped, saved.State);
        Assert.All(saved.Steps, s => Assert.Equal(ReviewStepState.Skipped, s.State));
        Assert.Equal(job, saved.Steps[0].JobId);
        Assert.Equal(original.Title, saved.Title);
        Assert.Empty(_renders.States);
        Assert.DoesNotContain("Must not apply", (await _app.Services.GetRequiredService<IProductionStore>().LoadAsync(project, Ct)).Compositions.Single().Prompt);
    }

    [Fact]
    public async Task RetirementCompletesAnInterruptedTakePickBeforeSkippingFutureSteps()
    {
        var (project, shot) = await ProjectWithShotAsync();
        var shots = _app.Services.GetRequiredService<IShotStore>();
        var run = Guid.NewGuid();
        var stage = Path.Combine(await shots.RunDirectoryAsync(project, run, Ct), "candidate");
        Directory.CreateDirectory(stage);
        await File.WriteAllBytesAsync(Path.Combine(stage, "video.mp4"), [1, 2, 3], Ct);
        var archive = LosslessFrameArchive.FileName(0);
        await File.WriteAllBytesAsync(Path.Combine(stage, archive), [1], Ct);
        var take = new ShotTake { ShotId = shot.Id, RunId = run, Candidate = 1, Width = 64, Height = 64,
            Frames = Enumerable.Range(0, 24).Select(i => new ShotFrame(i, archive, 1) { ArchiveFrameIndex = i }).ToList(),
            Snapshot = new(project, 1, shot.Copy(), "Prompt", "fingerprint", "http://mock", new(), 64, 64, 24) };
        await shots.PublishTakeAsync(project, take, stage, Ct);
        var original = new ReviewPlan { State = ReviewPlanState.Approved, Steps = [
            new() { Kind = ReviewStepKind.GenerateTakes, ShotId = shot.Id, State = ReviewStepState.Pick, ProducedTakeIds = [take.Id], PickingChoice = take.Id },
            new() { Kind = ReviewStepKind.SetPrompt, ShotId = shot.Id, State = ReviewStepState.Waiting, After = "Must not apply" }] };
        var directory = await _app.Services.GetRequiredService<ProjectFiles>().DirectoryAsync(project, Ct);
        using (await ProjectFiles.LockAsync(directory, Ct))
            await ReviewPlanStore.Documents.SaveAsync(directory, project, new ReviewPlanDocument { ProjectId = project, Plans = [original] }, Ct);
        await _app.Services.GetRequiredService<LegacyReviewRecovery>().RetireAsync(project, Ct);
        Assert.Equal(take.Id, (await shots.LoadAsync(project, Ct)).Shots.Single().SelectedTakeId);
        var saved = Assert.Single(await _app.Services.GetRequiredService<ReviewPlanStore>().ListAsync(project, Ct));
        Assert.Equal(ReviewPlanState.Stopped, saved.State);
        Assert.Equal(ReviewStepState.Done, saved.Steps[0].State);
        Assert.Null(saved.Steps[0].PickingChoice);
        Assert.Equal(ReviewStepState.Skipped, saved.Steps[1].State);
    }
}
