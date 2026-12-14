using lumibelle.Models;
using lumibelle.Services.Shots;
using Microsoft.Extensions.DependencyInjection;

namespace Lumibelle.Tests;

public sealed partial class McpEndpointTests
{
    private async Task<ShotTake> PublishCutEndpointTakeAsync(Guid project, Shot shot)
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
        await shots.PublishTakeAsync(project,take,stage,Ct);
        return take;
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
