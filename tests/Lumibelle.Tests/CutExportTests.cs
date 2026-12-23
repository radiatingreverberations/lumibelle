using lumibelle.Models;
using Lumibelle.Testing;
using lumibelle.Services;
using lumibelle.Services.AI;
using lumibelle.Services.Shots;
using lumibelle.Services.Story;

namespace Lumibelle.Tests;

public sealed partial class ShotTests
{
    private sealed class LunaExportSettings : IAiSettingsStore
    {
        public Task<AiSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(new AiSettings());
        public Task<AiSettings> SaveAsync(AiSettings settings, string? replacementKey = null, bool removeKey = false,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<string?> ReadOpenRouterKeyAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }
    private sealed class LunaExportClock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 9, 17, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private sealed class LunaExportMedia : IProductionMediaTools
    {
        public int Calls;
        public IReadOnlyList<CutExportSegment> Segments = [];
        public TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource? Hold;
        public Exception? Failure;
        public byte[][] CapturedInputs = [];
        public async Task ExportCutAsync(IReadOnlyList<CutExportSegment> segments, string target, H3Settings settings, CancellationToken ct)
        {
            Calls++; Segments = segments.ToArray(); Entered.TrySetResult();
            if (Hold is not null) await Hold.Task.WaitAsync(ct);
            CapturedInputs = await Task.WhenAll(segments.Select(s => File.ReadAllBytesAsync(s.Source, ct)));
            await File.WriteAllBytesAsync(target, [0, 1, 2, 3, 4, 5], ct);
            if (Failure is not null) throw Failure;
        }
        public Task<double> AudioDurationAsync(string path, H3Settings settings, CancellationToken ct) => throw new NotSupportedException();
        public Task PrepareVoiceAsync(string source, string target, double start, double duration, H3Settings settings, CancellationToken ct) => throw new NotSupportedException();
        public Task<VideoFileInfo> VideoInfoAsync(string path, H3Settings settings, CancellationToken ct) => throw new NotSupportedException();
    }
    private sealed record LunaExportFixture(Guid ProjectId, IShotStore Shots, ProjectFiles Files, FileCutStore Cuts,
        CutDocument Cut, ApplicationPaths Paths, CutExporter Exporter, LunaExportMedia Media, LunaExportClock Clock);
    private async Task<LunaExportFixture> CreateLunaExportFixture()
    {
        var f = Fixture(); var shot = Ready();
        await f.Shots.SaveAsync(f.Project.Id, [shot], 0, ct: _ct);
        var document = await AddTake(f.Project.Id, f.Shots, shot);
        var cuts = new FileCutStore(f.Files, f.Shots, _clock);
        var a = CutClip.From(shot, document.Takes[0]); a.StartFrame = 1; a.EndFrameExclusive = 2;
        var b = CutClip.From(shot, document.Takes[0]); b.StartFrame = 2; b.EndFrameExclusive = 4;
        var cut = await cuts.SaveAsync(f.Project.Id, [a, b], 0, _ct);
        var paths = new ApplicationPaths(Path.Combine(await f.Files.DirectoryAsync(f.Project.Id, _ct), "export-test-data"));
        var media = new LunaExportMedia(); var clock = new LunaExportClock();
        var exporter = new CutExporter(f.Files, cuts, f.Shots, media, new LunaExportSettings(), paths, clock);
        return new(f.Project.Id, f.Shots, f.Files, cuts, cut, paths, exporter, media, clock);
    }
    private static string[] LunaExportFiles(ApplicationPaths paths) => Directory.Exists(paths.Temporary)
        ? Directory.GetFiles(paths.Temporary, "*.mp4", SearchOption.AllDirectories) : [];

    [Fact]
    public async Task RefinedExportReusesTheEditWithoutChangingItsRevisionOrInputs()
    {
        var f = await CreateLunaExportFixture();
        await using var exporter = f.Exporter;
        var source = (await f.Shots.LoadAsync(f.ProjectId, _ct)).Takes[0];
        var run = Guid.NewGuid();
        var stage = Path.Combine(await f.Shots.RunDirectoryAsync(f.ProjectId, run, _ct), "refinement");
        Directory.CreateDirectory(stage);
        await File.WriteAllBytesAsync(Path.Combine(stage, "video.mp4"), [4,5,6], _ct);
        var media = new ReferenceVideoMedia(Guid.NewGuid(), new string('A',64), 100, source.Width, source.Height,
            source.FrameCount, source.Fps, source.FrameCount/source.Fps, true);
        var child = source with { Id = Guid.NewGuid(), RunId = run, Frames = await MockFrameArchive.WriteAsync(stage, source.FrameCount, 32, 32, _ct),
            Snapshot = source.Snapshot with { MotionReference = new(source.Id, Guid.NewGuid(), media, source.FrameCount, 24, "Test", "Keep timing.") } };
        await f.Shots.PublishTakeAsync(f.ProjectId, child, stage, _ct);
        Assert.False(CutRefinements.Matches(source, child with { Fps = 25 }));
        Assert.False(CutRefinements.Matches(source, child with { ShotId = Guid.NewGuid() }));
        Assert.False(CutRefinements.Matches(source, child with { Snapshot = child.Snapshot with { FrameCount = source.FrameCount - 1 } }));
        Assert.False(CutRefinements.Matches(source, child with { Snapshot = source.Snapshot }));
        var clips = f.Cut.Clips;
        clips[1].Inserts = [new(source.Id, 0, 1, 2)];
        var saved = await f.Cuts.SaveAsync(f.ProjectId, clips, f.Cut.Revision, _ct);
        await exporter.ExportAsync(f.ProjectId, saved.Revision, new CutExportRange(0, 1) {
            Refinements = [new(source.Id, child.Id)] }, _ct);
        Assert.All(f.Media.CapturedInputs, bytes => Assert.Equal(new byte[] {4,5,6}, bytes));
        var last = f.Media.Segments[1];
        Assert.Equal((2,4), (last.StartFrame, last.EndFrameExclusive));
        Assert.Equal((0,1), (last.Pictures[0].Start, last.Pictures[0].End));
        Assert.All(last.Pictures, p => Assert.Equal(last.Source, p.Source));
        var after = await f.Cuts.LoadAsync(f.ProjectId, _ct);
        Assert.Equal(saved.Revision, after.Revision);
        Assert.Equal(source.Id, after.Clips[1].Inserts![0].TakeId);
        Assert.All(after.Clips, clip => Assert.Equal(source.Id, clip.TakeId));
        await exporter.PreviewAsync(f.ProjectId, saved.Revision, new(1,1), [new(1, child.Id)], _ct);
        var preview = Assert.Single(f.Media.Segments);
        Assert.Equal((2,4), (preview.StartFrame, preview.EndFrameExclusive));
        Assert.NotEqual(preview.Source, preview.Pictures[0].Source);
        await exporter.PreviewAsync(f.ProjectId, saved.Revision, new(1,1) { Refinements = [new(source.Id, child.Id)] },
            [new(1, child.Id, StartFrame: 1)], _ct);
        var adjusted = Assert.Single(f.Media.Segments);
        Assert.Equal((1,4), (adjusted.StartFrame, adjusted.EndFrameExclusive));
        Assert.Equal((0,1), (adjusted.Pictures[1].Start, adjusted.Pictures[1].End));
        Assert.All(adjusted.Pictures, p => Assert.Equal(adjusted.Source, p.Source));
    }

    [Fact]
    public async Task OmissionPreviewKeepsOriginalNeighbourPositionsAndNeverSavesTheCut()
    {
        var f = await CreateLunaExportFixture(); await using var exporter = f.Exporter;
        var third = f.Cut.Clips[0] with { Id = Guid.NewGuid(), StartFrame = 4, EndFrameExclusive = 8 };
        var cut = await f.Cuts.SaveAsync(f.ProjectId, [.. f.Cut.Clips, third], f.Cut.Revision, _ct);
        var result = await exporter.PreviewAsync(f.ProjectId, cut.Revision,
            new(0, 2) { OmittedClips = [1] }, [], _ct);
        Assert.True(result.IsPreview); Assert.Equal("candidate-preview.mp4", result.FileName);
        Assert.Equal(2, f.Media.Segments.Count);
        Assert.Equal((1, 2), (f.Media.Segments[0].StartFrame, f.Media.Segments[0].EndFrameExclusive));
        Assert.Equal((4, 8), (f.Media.Segments[1].StartFrame, f.Media.Segments[1].EndFrameExclusive));
        var saved = await f.Cuts.LoadAsync(f.ProjectId, _ct);
        Assert.Equal(cut.Revision, saved.Revision); Assert.Equal(cut.Clips, saved.Clips);
    }

    [Fact]
    public async Task OmissionPreviewRejectsDuplicatesOutsideRangeOverlapAndEmptyResultsBeforeEncoding()
    {
        var f = await CreateLunaExportFixture(); await using var exporter = f.Exporter;
        foreach (var range in new CutExportRange[] {
            new(0,1) { OmittedClips = [-1] }, new(0,1) { OmittedClips = [2] },
            new(0,1) { OmittedClips = [0,0] }, new(0,1) { OmittedClips = [0,1] },
            new(1,1) { OmittedClips = [0] } })
            await Assert.ThrowsAsync<WorkspaceStoreException>(() => exporter.PreviewAsync(f.ProjectId, f.Cut.Revision, range, [], _ct));
        await Assert.ThrowsAsync<WorkspaceStoreException>(() => exporter.PreviewAsync(f.ProjectId, f.Cut.Revision,
            new(0,1) { OmittedClips = [0] }, [new(0, f.Cut.Clips[0].TakeId)], _ct));
        await Assert.ThrowsAsync<WorkspaceConflictException>(() => exporter.PreviewAsync(f.ProjectId, f.Cut.Revision-1,
            new(0,1) { OmittedClips = [0] }, [], _ct));
        Assert.Equal(0, f.Media.Calls); Assert.Empty(LunaExportFiles(f.Paths));
    }

    [Fact]
    public async Task CandidatePreviewKeepsSavedOrderAndNeighbourTrimWithoutChangingTheCutOrSelection()
    {
        var f = await CreateLunaExportFixture(); await using var exporter = f.Exporter;
        var original = await f.Shots.LoadAsync(f.ProjectId, _ct);
        var shot = original.Shots.Single();
        var candidate = (await AddTake(f.ProjectId, f.Shots, shot, 2)).Takes.Last();
        var result = await exporter.PreviewAsync(f.ProjectId, f.Cut.Revision, new(0, 1), [new(1, candidate.Id, 3, 8)], _ct);
        Assert.True(result.IsPreview); Assert.Equal("candidate-preview.mp4", result.FileName);
        Assert.Equal((1, 2), (f.Media.Segments[0].StartFrame, f.Media.Segments[0].EndFrameExclusive));
        Assert.Equal((3, 8), (f.Media.Segments[1].StartFrame, f.Media.Segments[1].EndFrameExclusive));
        Assert.Contains(candidate.Id.ToString("N"), f.Media.Segments[1].Source);
        Assert.NotEqual(f.Media.Segments[0].Source, f.Media.Segments[1].Source);
        var saved = await f.Cuts.LoadAsync(f.ProjectId, _ct);
        Assert.Equal(f.Cut.Revision, saved.Revision);
        Assert.Equal(f.Cut.Clips, saved.Clips);
        Assert.Equal(shot.SelectedTakeId, (await f.Shots.LoadAsync(f.ProjectId, _ct)).Shots.Single().SelectedTakeId);
        await using var download = await exporter.OpenAsync(f.ProjectId, result.Id, _ct);
        Assert.NotNull(download);
    }

    [Fact]
    public async Task CandidatePreviewRejectsWrongShotsDuplicatesRangesAndStaleCutsBeforeEncoding()
    {
        var f = await CreateLunaExportFixture(); await using var exporter = f.Exporter;
        var take = f.Cut.Clips[0].TakeId;
        foreach (var replacements in new CutPreviewReplacement[][] {
            [new(0, take), new(0, take)], [new(-1, take)], [new(2, take)],
            [new(0, take, -1)], [new(0, take, 4, 4)], [new(0, take, 0, 999)], [new(0, Guid.NewGuid())] })
            await Assert.ThrowsAsync<WorkspaceStoreException>(() => exporter.PreviewAsync(f.ProjectId, f.Cut.Revision, new(0, 1), replacements, _ct));
        await Assert.ThrowsAsync<WorkspaceStoreException>(() => exporter.PreviewAsync(f.ProjectId, f.Cut.Revision, new(1, 1), [new(0, take)], _ct));
        await Assert.ThrowsAsync<WorkspaceConflictException>(() => exporter.PreviewAsync(f.ProjectId, f.Cut.Revision - 1, new(0, 1), [new(0, take)], _ct));
        var other = Ready();
        var document = await f.Shots.LoadAsync(f.ProjectId, _ct);
        await f.Shots.SaveAsync(f.ProjectId, [.. document.Shots, other], document.Revision, ct: _ct);
        var wrongShot = (await AddTake(f.ProjectId, f.Shots, other)).Takes.Last();
        await Assert.ThrowsAsync<WorkspaceStoreException>(() => exporter.PreviewAsync(f.ProjectId, f.Cut.Revision, new(0, 1), [new(0, wrongShot.Id)], _ct));
        Assert.Equal(0, f.Media.Calls);
        Assert.Empty(LunaExportFiles(f.Paths));
    }

    [Fact]
    public async Task APartOfTheCutExportsOnlyItsClipsAndIsNamedForThem()
    {
        var f = await CreateLunaExportFixture(); await using var exporter = f.Exporter;
        var part = await exporter.ExportAsync(f.ProjectId, f.Cut.Revision, new CutExportRange(1, 1), _ct);
        var segment = Assert.Single(f.Media.Segments);
        Assert.Equal((2, 4), (segment.StartFrame, segment.EndFrameExclusive));
        Assert.Equal("cut-clips-2-2.mp4", part.FileName); Assert.Equal("clip 2", part.Range!.Label);
        // Every clip is the whole cut, named as such.
        var whole = await exporter.ExportAsync(f.ProjectId, f.Cut.Revision, new CutExportRange(0, 1), _ct);
        Assert.Equal(2, f.Media.Segments.Count); Assert.Null(whole.Range); Assert.Equal("cut.mp4", whole.FileName);
        foreach (var outside in new[] { new CutExportRange(1, 2), new CutExportRange(-1, 0), new CutExportRange(1, 0) })
            await Assert.ThrowsAsync<WorkspaceStoreException>(() => exporter.ExportAsync(f.ProjectId, f.Cut.Revision, outside, _ct));
    }

    [Fact]
    public async Task CutExportDownloadsHeadAndRangesReadOneStableArtifact()
    {
        var f = await CreateLunaExportFixture(); await using var exporter = f.Exporter;
        var result = await exporter.ExportAsync(f.ProjectId, f.Cut.Revision, _ct);
        Assert.Equal(f.Cut.Revision, result.Revision); Assert.Equal(f.ProjectId, result.ProjectId);
        Assert.Equal(f.Media.Segments[0].Source, f.Media.Segments[1].Source);
        Assert.Equal(1, f.Media.Segments[0].StartFrame); Assert.Equal(2, f.Media.Segments[0].EndFrameExclusive);
        Assert.Equal(2, f.Media.Segments[1].StartFrame); Assert.Equal(4, f.Media.Segments[1].EndFrameExclusive);
        Assert.Single(LunaExportFiles(f.Paths)); // No captured inputs remain after rendering.
        var resources = new MediaResources(null!, null!, f.Shots, null!, new LunaExportSettings(), cutExporter: exporter);
        await using (var head = await resources.GetAsync(result.Url, "HEAD", ct: _ct))
        {
            Assert.Equal(200, head.Status); Assert.Equal("6", head.Headers["Content-Length"]);
            Assert.Equal(0, head.Content.Length);
        }
        await using (var range = await resources.GetAsync(result.Url, headers: new Dictionary<string, string> { ["Range"] = "bytes=1-3" }, ct: _ct))
        {
            Assert.Equal(206, range.Status); Assert.Equal("bytes 1-3/6", range.Headers["Content-Range"]);
            using var copy = new MemoryStream(); await range.Content.CopyToAsync(copy, _ct);
            Assert.Equal(new byte[] { 1, 2, 3 }, copy.ToArray());
        }
        await f.Cuts.SaveAsync(f.ProjectId, [], f.Cut.Revision, _ct);
        await using (var download = await resources.GetAsync(result.Url, ct: _ct)) Assert.Equal(200, download.Status);
        await using (var legacy = await resources.GetAsync($"/downloads/projects/{f.ProjectId:D}/cut.mp4", ct: _ct)) Assert.Equal(404, legacy.Status);
        Assert.Null(await exporter.OpenAsync(Guid.NewGuid(), result.Id, _ct));
        Assert.Equal(1, f.Media.Calls);
    }

    [Fact]
    public async Task CutExportCapturedInputsSurviveSourcePurgeAndNewCutEdits()
    {
        var f = await CreateLunaExportFixture(); await using var exporter = f.Exporter;
        f.Media.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var render = exporter.ExportAsync(f.ProjectId, f.Cut.Revision, _ct);
        await f.Media.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), _ct);
        var sourceBytes = await File.ReadAllBytesAsync(f.Media.Segments[0].Source, _ct);
        var document = await f.Shots.LoadAsync(f.ProjectId, _ct);
        var discarded = await f.Shots.DiscardAsync(f.ProjectId, f.Cut.Clips[0].TakeId, ShotTrashKind.Take, document.Revision, _ct);
        await f.Shots.PurgeAsync(f.ProjectId, [discarded.Trash[0].Id], discarded.Revision, _ct);
        await f.Cuts.SaveAsync(f.ProjectId, [], f.Cut.Revision, _ct);
        f.Media.Hold.SetResult();
        var result = await render;
        Assert.Equal(f.Cut.Revision, result.Revision);
        Assert.All(f.Media.CapturedInputs, bytes => Assert.Equal(sourceBytes, bytes));
    }

    [Fact]
    public async Task CutExportCancellationRemovesScratchAndReleasesTheRenderGate()
    {
        var f = await CreateLunaExportFixture(); await using var exporter = f.Exporter;
        f.Media.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_ct);
        var render = exporter.ExportAsync(f.ProjectId, f.Cut.Revision, cancel.Token);
        await f.Media.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), _ct);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => render);
        Assert.Empty(LunaExportFiles(f.Paths));
        f.Media.Hold = null;
        var result = await exporter.ExportAsync(f.ProjectId, f.Cut.Revision, _ct);
        await using var media = await exporter.OpenAsync(f.ProjectId, result.Id, _ct);
        Assert.NotNull(media);
    }

    [Fact]
    public async Task CutExportFailurePreservesActionableErrorAndDeletesPartialOutput()
    {
        var f = await CreateLunaExportFixture(); await using var exporter = f.Exporter;
        f.Media.Failure = new WorkspaceStoreException("Encoder unavailable: diagnostic sentinel.");
        var error = await Assert.ThrowsAsync<WorkspaceStoreException>(() => exporter.ExportAsync(f.ProjectId, f.Cut.Revision, _ct));
        Assert.Contains("diagnostic sentinel", error.Message); Assert.Empty(LunaExportFiles(f.Paths));
    }

    [Fact]
    public async Task CutExportRejectsStaleRevisionEmptyCutsAndMissingMp4BeforeRendering()
    {
        var f = await CreateLunaExportFixture(); await using var exporter = f.Exporter;
        await Assert.ThrowsAsync<WorkspaceConflictException>(() => exporter.ExportAsync(f.ProjectId, f.Cut.Revision - 1, _ct));
        var directory = await f.Files.DirectoryAsync(f.ProjectId, _ct);
        File.Delete(Path.Combine(directory, "shots", "takes", f.Cut.Clips[0].TakeId.ToString("D"), "video.mp4"));
        await Assert.ThrowsAsync<WorkspaceStoreException>(() => exporter.ExportAsync(f.ProjectId, f.Cut.Revision, _ct));
        var empty = await f.Cuts.SaveAsync(f.ProjectId, [], f.Cut.Revision, _ct);
        await Assert.ThrowsAsync<WorkspaceStoreException>(() => exporter.ExportAsync(f.ProjectId, empty.Revision, _ct));
        Assert.Equal(0, f.Media.Calls); Assert.Empty(LunaExportFiles(f.Paths));
    }

    [Fact]
    public async Task CutExportArtifactsExpireWithoutRerendering()
    {
        var f = await CreateLunaExportFixture(); await using var exporter = f.Exporter;
        var result = await exporter.ExportAsync(f.ProjectId, f.Cut.Revision, _ct);
        f.Clock.Now = result.ExpiresUtc;
        Assert.Null(await exporter.OpenAsync(f.ProjectId, result.Id, _ct));
        Assert.Equal(1, f.Media.Calls); Assert.Empty(LunaExportFiles(f.Paths));
    }

    [Fact]
    public async Task CutExporterDisposalCancelsActiveWorkAndCleansOwnedFiles()
    {
        var f = await CreateLunaExportFixture();
        f.Media.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var render = f.Exporter.ExportAsync(f.ProjectId, f.Cut.Revision, _ct);
        await f.Media.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), _ct);
        await f.Exporter.DisposeAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => render);
        Assert.Empty(LunaExportFiles(f.Paths));
    }
}
