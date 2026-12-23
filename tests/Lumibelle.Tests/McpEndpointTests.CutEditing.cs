using lumibelle.Models;
using lumibelle.Services.Shots;
using Microsoft.Extensions.DependencyInjection;

namespace Lumibelle.Tests;

public sealed partial class McpEndpointTests
{
    private async Task<ShotTake> PublishCutEndpointTakeAsync(Guid project, Shot shot, ShotTake? source = null)
    {
        var shots = _app.Services.GetRequiredService<IShotStore>();
        var run = Guid.NewGuid();
        var stage = Path.Combine(await shots.RunDirectoryAsync(project, run, Ct), "candidate");
        Directory.CreateDirectory(stage);
        await File.WriteAllBytesAsync(Path.Combine(stage, "video.mp4"), [1,2,3], Ct);
        var archive = LosslessFrameArchive.FileName(0);
        await File.WriteAllBytesAsync(Path.Combine(stage, archive), [1], Ct);
        var take = new ShotTake { ShotId = shot.Id, RunId = run, Candidate = 1, Width = 64, Height = 64,
            Frames = Enumerable.Range(0,24).Select(i => new ShotFrame(i,archive,1) { ArchiveFrameIndex = i }).ToList(),
            Snapshot = new(project,1,shot.Copy(),"Prompt","fingerprint","http://mock",new(),64,64,24) };
        if (source != null)
            take.Snapshot = take.Snapshot with { MotionReference = new(source.Id, Guid.NewGuid(),
                new(Guid.NewGuid(), new string('A',64), 100, 64, 64, 24, 24, 1, true), 24, 24, "Prompt", "Keep timing.") };
        await shots.PublishTakeAsync(project,take,stage,Ct);
        return take;
    }

    [Fact]
    public async Task ExactCutLinksPreserveRepeatedUsesAndHiddenPictureRangesAcrossSaveAndRestore()
    {
        var (project, shot) = await ProjectWithShotAsync();
        var a = await PublishCutEndpointTakeAsync(project, shot);
        var b = await PublishCutEndpointTakeAsync(project, shot);
        var refinedA = await PublishCutEndpointTakeAsync(project, shot, a);
        var refinedB = await PublishCutEndpointTakeAsync(project, shot, b);
        var cuts = _app.Services.GetRequiredService<ICutStore>();
        var first = CutClip.From(shot, a) with { StartFrame = 5, EndFrameExclusive = 17,
            Inserts = [new(b.Id, 0, 3, 0), new(b.Id, 4, 9, 8)] };
        var repeat = first with { Id = Guid.NewGuid(), StartFrame = 1, Inserts = null };
        var cut = await cuts.SaveAsync(project, [first, repeat], 0, Ct);
        await using var client = await ConnectAsync(await EnableAsync(approval:true));
        var options = await CallAsync(client, "get_cut_refinements", new { project });
        var sources = options.GetProperty("sources");
        Assert.Equal(2, sources.GetArrayLength());
        Assert.Equal(refinedB.Id, sources[1].GetProperty("refinements")[0].GetProperty("target").GetGuid());
        var pairs = new CutTakeLink[] { new(a.Id, refinedA.Id), new(b.Id, refinedB.Id) };
        async Task Rejected(long revision, params CutTakeLink[] links)
        {
            var r = await client.CallToolAsync("apply_cut_refinements", new Dictionary<string,object?> {
                ["project"] = project, ["expected_revision"] = revision, ["refinements"] = links }, cancellationToken:Ct);
            Assert.True(r.IsError);
        }
        await Rejected(cut.Revision, new CutTakeLink(a.Id, refinedB.Id));
        await Rejected(cut.Revision, pairs[0], pairs[0]);
        await CallAsync(client, "apply_cut_refinements", new { project, expected_revision = cut.Revision, refinements = pairs });
        var updated = await cuts.LoadAsync(project, Ct);
        Assert.Equal(first.Id, updated.Clips[0].Id);
        Assert.Equal((5,17), (updated.Clips[0].StartFrame, updated.Clips[0].EndFrameExclusive));
        Assert.Equal((repeat.Id,1), (updated.Clips[1].Id, updated.Clips[1].StartFrame));
        Assert.All(updated.Clips, c => Assert.Equal(refinedA.Id, c.TakeId));
        Assert.Equal(first.Inserts.Select(i => i with { TakeId = refinedB.Id }), updated.Clips[0].Inserts);
        await Rejected(cut.Revision, new CutTakeLink(refinedA.Id, a.Id));
        await CallAsync(client, "apply_cut_refinements", new { project, expected_revision = updated.Revision,
            refinements = pairs.Select(l => new CutTakeLink(l.Target, l.Source)).ToArray() });
        var restored = await cuts.LoadAsync(project, Ct);
        Assert.Equal(first.Inserts, restored.Clips[0].Inserts);
        Assert.All(restored.Clips, c => Assert.Equal(a.Id, c.TakeId));
    }

    [Fact]
    public async Task CutRemovalRequiresEditAccessRejectsStalePositionsAndUpdatesPreserveOmissions()
    {
        var (project, first) = await ProjectWithShotAsync();
        var shots = _app.Services.GetRequiredService<IShotStore>();
        var second = new Shot { Title = "Unneeded insert", Duration = 1 };
        var doc = await shots.LoadAsync(project,Ct);
        await shots.SaveAsync(project,[..doc.Shots,second],doc.Revision,ct:Ct);
        var a = await PublishCutEndpointTakeAsync(project,first);
        var b = await PublishCutEndpointTakeAsync(project,second);
        doc = await shots.LoadAsync(project,Ct);
        doc.Shots.Single(s=>s.Id==first.Id).SelectedTakeId=a.Id;
        doc.Shots.Single(s=>s.Id==second.Id).SelectedTakeId=b.Id;
        await shots.SaveAsync(project,doc.Shots,doc.Revision,ct:Ct);
        var cuts = _app.Services.GetRequiredService<ICutStore>();
        var cut = await cuts.SaveAsync(project,[CutClip.From(first,a),CutClip.From(second,b)],0,Ct);
        await using var client = await ConnectAsync(await EnableAsync());
        var denied = await client.CallToolAsync("remove_cut_clip",new Dictionary<string,object?> {
            ["project"]=project,["clip"]=2,["expected_revision"]=cut.Revision },cancellationToken:Ct);
        Assert.True(denied.IsError); Assert.Equal(2,(await cuts.LoadAsync(project,Ct)).Clips.Count);
        await EnableAsync(approval:true);
        foreach (var index in new[] {0,3})
        {
            var invalid = await client.CallToolAsync("remove_cut_clip",new Dictionary<string,object?> {
                ["project"]=project,["clip"]=index,["expected_revision"]=cut.Revision },cancellationToken:Ct);
            Assert.True(invalid.IsError);
        }
        var removed = await CallAsync(client,"remove_cut_clip",new {project,clip=2,expected_revision=cut.Revision});
        Assert.Single(removed.GetProperty("clips").EnumerateArray());
        var revision = removed.GetProperty("revision").GetInt64();
        var updated = await CallAsync(client,"update_cut",new {project,expected_revision=revision});
        Assert.Single(updated.GetProperty("clips").EnumerateArray());
        Assert.Equal(revision,updated.GetProperty("revision").GetInt64());
        var studio = await cuts.LoadAsync(project,Ct);
        studio = await cuts.SaveAsync(project,studio.Clips,studio.Revision,Ct);
        var stale = await client.CallToolAsync("remove_cut_clip",new Dictionary<string,object?> {
            ["project"]=project,["clip"]=1,["expected_revision"]=revision },cancellationToken:Ct);
        Assert.True(stale.IsError); Assert.Contains("changed",TextOf(stale));
        var restored = await CallAsync(client,"update_cut",new {project,expected_revision=studio.Revision,add_missing=true});
        Assert.Equal(2,restored.GetProperty("clips").GetArrayLength());
        Assert.Equal(2,(await shots.LoadAsync(project,Ct)).Takes.Count);
        Assert.Equal(b.Id,(await shots.LoadAsync(project,Ct)).Shots.Single(s=>s.Id==second.Id).SelectedTakeId);
    }
}
