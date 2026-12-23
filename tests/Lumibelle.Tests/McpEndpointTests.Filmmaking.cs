using lumibelle.Models;
using lumibelle.Services.Shots;
using lumibelle.Services.Story;
using Microsoft.Extensions.DependencyInjection;

namespace Lumibelle.Tests;

public sealed partial class McpEndpointTests
{
    [Fact]
    public async Task BlankProjectCanReachReviewedH3CoverageWithoutOpeningAStudio()
    {
        await using var client = await ConnectAsync(await EnableAsync(true));
        var project = Guid.NewGuid();
        var request = new { request_id = project, name = "The Crossing", style = "Photographic", direction = "Overcast" };
        await CallAsync(client,"create_project",request);
        Assert.Equal(project,(await CallAsync(client,"create_project",request)).GetProperty("id").GetGuid());
        var changed = await client.CallToolAsync("create_project",new Dictionary<string,object?> { ["request_id"] = project, ["name"] = "Another" },cancellationToken:Ct);
        Assert.True(changed.IsError);
        await CallAsync(client,"save_source",new { project, title = "Story", text = "She turns on the lamp.", expected_revision = 0 });
        Assert.Equal("She turns on the lamp.",(await CallAsync(client,"get_source",new { project })).GetProperty("text").GetString());
        var scene = Guid.NewGuid();
        var action = Guid.NewGuid();
        var script = new { project, expected_revision = 0, blocks = new[] {
            new { id = scene, kind = "Scene", text = "INT. OFFICE - DAY" },
            new { id = action, kind = "Action", text = "Kit turns on the lamp." } } };
        await CallAsync(client,"save_script",script);
        var shot = Guid.NewGuid();
        var strategy = new DirectionStrategy { SceneId = scene, Approach = "Wait." };
        await CallAsync(client,"save_scene",new { project, expected_revision = 0, script_revision = 1, strategy });
        var plan = new { id = shot, sceneId = scene, blocks = new[] {action}, title = "Lamp", description = "Kit switches on the lamp.",
            duration = 4, cast = new[] {"Kit"}, dialogue = Array.Empty<ShotDialogue>(), strategy = strategy.Id,
            direction = new ShotDirection { Staging = new() { Framing = "Wide", CameraMovement = "Stationary" } } };
        await CallAsync(client,"save_coverage",new { project, expected_revision = 1, script_revision = 1, plans = new[] {plan} });
        var prepared = await CallAsync(client,"prepare_shot",new { project, shot, expected_revision = 2, expected_version = 0, reviewed = true,
            sections = new { subjectDefinitions = "Kit.", summary = "An office.", retentionAnalysis = "Keep the glass.", detailedDescription = new[] { "A locked wide shot. Kit lights the lamp." }, overallSoundscape = "Quiet." } });
        Assert.Contains("No background music.",prepared.GetProperty("prompt").GetString());
        var row = (await CallAsync(client,"get_coverage",new { project })).GetProperty("shots")[0];
        Assert.Equal("Stationary",row.GetProperty("direction").GetProperty("staging").GetProperty("cameraMovement").GetString());
        var doc = await _app.Services.GetRequiredService<IShotStore>().LoadAsync(project,Ct);
        Assert.Equal(strategy.Id,Assert.Single(doc.Shots).DirectionStrategyId);
        Assert.Equal(2,doc.Revision);
        var stale = await client.CallToolAsync("save_script",new Dictionary<string,object?> { ["project"] = project, ["expected_revision"] = 0, ["blocks"] = script.blocks },cancellationToken:Ct);
        Assert.True(stale.IsError);
        Assert.Equal(2,(await _app.Services.GetRequiredService<IScriptStore>().LoadAsync(project,Ct)).Blocks.Count);
    }

    [Fact]
    public async Task AllFilmmakingWritesRequireLibraryEditing()
    {
        await using var client = await ConnectAsync(await EnableAsync(false));
        var tools = await client.ListToolsAsync(cancellationToken:Ct);
        foreach (var name in new[] {"create_project","update_project","save_asset","generate_images","save_source","save_script","save_outline",
            "save_reel","generate_reel","save_keyframes","extract_voice","set_default_voice","save_scene","save_environment_views","save_coverage","prepare_frame",
            "prepare_shot","refine_batch","control_refinement","save_cut","apply_cut_refinements"})
        {
            Assert.DoesNotContain(tools,t => t.Name == name);
            var result = await client.CallToolAsync(name,new Dictionary<string,object?>(),cancellationToken:Ct);
            Assert.True(result.IsError);
            Assert.Contains("editing through MCP is turned off",TextOf(result));
        }
    }
}
