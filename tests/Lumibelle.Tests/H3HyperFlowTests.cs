using System.Text.Json;
using lumibelle.Models;
using lumibelle.Services;
using lumibelle.Services.AI;
using lumibelle.Services.Assets;
using lumibelle.Services.Production;
using lumibelle.Services.Shots;
using lumibelle.Services.Story;

namespace Lumibelle.Tests;

public sealed partial class ShotTests
{
    [Theory]
    [InlineData("spectrum")][InlineData("turbo8")][InlineData("turbo4-075")][InlineData("hyperflow")]
    [InlineData("pdd")][InlineData("smd4")][InlineData("ptd-refasym6")]
    public void RemovedPresetsRemainHistoricalButCannotBeSelectedCapturedOrExecuted(string key)
    {
        var current = PresetSnapshot("standard");
        var shot = current.Shot with { GenerationPreset = key };
        var historical = current with {
            Shot = shot, Fingerprint = H3Policy.Fingerprint(shot),
            Preset = new("h3-presets-v1", key, "legacy.safetensors", JsonSerializer.SerializeToElement(new { legacy = true })),
            Sampling = new("legacy-profile", H3Policy.Quality(shot), "legacy", "simple", 12, 3, "legacy.safetensors", 1)
        };
        H3Presets.Validate(ShotCopy.Of(historical));
        var original = JsonSerializer.Serialize(historical, AtomicJsonFile.Options);
        Assert.DoesNotContain(key, H3Presets.Offered);
        Assert.Contains(key, H3Presets.Choices(key));
        Assert.DoesNotContain(key, H3Presets.Choices("standard"));
        Assert.Empty(H3Requirements.ForPreset(key));
        Assert.Throws<WorkspaceStoreException>(() => H3Presets.Capture(historical.Shot, historical.Settings));
        Assert.Throws<WorkspaceStoreException>(() => ComfyH3Video.BuildWorkflow(historical, 42, "removed", []));
        var request = new AiVideoJobRequest(2, Guid.NewGuid(), historical, []);
        request = request with { Recipe = H3GenerationRecipes.Capture(request) };
        AiVideoJobPolicy.Validate(request, historical: true);
        var takeId = Guid.NewGuid();
        var take = new ShotTake {
            Id = takeId, Directory = takeId.ToString("D"), ShotId = shot.Id, RunId = request.BatchId,
            Snapshot = historical, Width = historical.Width, Height = historical.Height,
            CopySource = new(Guid.NewGuid(), Guid.NewGuid(), historical), CopyRequest = request
        };
        var document = new ShotDocument { ProjectId = historical.ProjectId, Shots = [shot], Takes = [take] };
        FileShotStore.Validate(ShotCopy.Of(document), historical.ProjectId);
        Assert.Throws<WorkspaceStoreException>(() => AiVideoJobPolicy.Validate(
            request with { BatchId = Guid.NewGuid() }, historical: true));
        Assert.Throws<WorkspaceStoreException>(() => H3Policy.Sampling(shot, historical.Settings));
        Assert.Equal(H3Presets.RemovedIssue(key), Assert.Throws<WorkspaceStoreException>(() => AiVideoJobPolicy.Validate(request)).Message);
        Assert.Equal(original, JsonSerializer.Serialize(historical, AtomicJsonFile.Options));
    }

    [Theory]
    [InlineData("spectrum")][InlineData("turbo8")][InlineData("turbo4-075")][InlineData("hyperflow")]
    [InlineData("pdd")][InlineData("smd4")][InlineData("ptd-refasym6")]
    public async Task RetiredPresetStaysSelectedInSavedSetupsShotsAndReels(string key)
    {
        var paths = new ApplicationPaths(Path.Combine(_root, "removed-" + key)); Directory.CreateDirectory(paths.Data);
        var setup = new GenerationSetup { Version = 1, Name = "Saved recipe", Settings = new() { GenerationPreset = key, Resolution = VideoResolution.Quick, Seed = 42 } };
        await AtomicJsonFile.WriteAsync(Path.Combine(paths.Data, "generation-setups.json"), new GenerationSetupLibrary { Setups = [setup] }, _ct);
        var store = new FileGenerationSetupStore(paths);
        var saved = Assert.Single((await store.LoadAsync(_ct)).Setups);
        Assert.Equal(key, saved.Settings.GenerationPreset); Assert.Equal(42, saved.Settings.Seed);
        Assert.Equal(VideoResolution.Quick, saved.Settings.Resolution); Assert.Null(saved.Settings.GenerationPresetMigration);
        var composition = new ProductionComposition(); saved.Apply(composition);
        Assert.Equal(key, H3Presets.Key(composition.Shot));
        var f = Fixture(); var shot = Ready(); shot.GenerationPreset = key;
        var dir = await f.Files.DirectoryAsync(f.Project.Id, _ct);
        await AtomicJsonFile.WriteAsync(Path.Combine(dir, "shots.json"), new ShotDocument { ProjectId = f.Project.Id, Shots = [shot] }, _ct);
        await TestProjectDatabase.UpgradeAsync(dir, f.Project.Id, _ct);
        var document = await f.Shots.LoadAsync(f.Project.Id, _ct);
        Assert.Equal(key, Assert.Single(document.Shots).GenerationPreset);
        Assert.Null(document.Shots[0].GenerationPresetMigration);
        var reel = new ReferenceReelDraft();
        ReelGenerationSetups.Apply(reel, setup);
        Assert.Equal(key, reel.GenerationPreset);
        Assert.Equal(key, reel.GenerationSetup!.Settings.GenerationPreset);
        Assert.Equal("standard", H3Presets.Key(new Shot()));
    }

    [Fact]
    public void ImplicitBeta7SnapshotRemainsReadableButCannotRetryAsHybrid()
    {
        var current = PresetSnapshot(H3AcceleratedCheckpoints.Compact);
        var old = current with {
            Preset = current.Preset! with { Inputs = JsonSerializer.SerializeToElement(new { model = H3AcceleratedCheckpoints.Beta7File }) },
            Sampling = new("h3-10eros-compact-v1", 8, "euler", "simple", 12, 3, null, 0)
        };
        H3Presets.Validate(ShotCopy.Of(old));
        Assert.Equal(H3AcceleratedCheckpoints.Beta7Issue, Assert.Throws<WorkspaceStoreException>(() =>
            ComfyH3Video.BuildWorkflow(old, 42, "retired", [])).Message);
        Assert.Equal("lcm", current.Sampling!.Sampler);
    }
}
