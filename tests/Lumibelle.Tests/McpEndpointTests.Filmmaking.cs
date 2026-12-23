using lumibelle.Models;
using lumibelle.Services.Assets;
using lumibelle.Services.Production;
using lumibelle.Services.Shots;
using lumibelle.Services.Story;
using Microsoft.Extensions.DependencyInjection;

namespace Lumibelle.Tests;

public sealed partial class McpEndpointTests
{
    [Fact]
    public async Task InvalidPictureDoesNotBindSecondSetupAndRetryStillUsesVersionZero()
    {
        var (project, shot) = await ProjectWithShotAsync();
        await using var client = await ConnectAsync(await EnableAsync(true));
        var production = _app.Services.GetRequiredService<IProductionStore>();
        var setups = _app.Services.GetRequiredService<IGenerationSetupStore>();
        var second = new GenerationSetup { Name = "Alternative" };
        await setups.SaveAsync(second, 0, Ct);
        var before = await production.LoadAsync(project, Ct);
        var first = Assert.Single(before.Compositions);
        var assets = _app.Services.GetRequiredService<IAssetStore>();
        var asset = new ReferenceAsset { Id = Guid.NewGuid(), Name = "Office", Category = AssetCategory.Environment };
        var library = await assets.SaveAsync(new() { ProjectId = project, Assets = [asset] }, 0, Ct);
        using var png = new MemoryStream();
        using (var image = new SixLabors.ImageSharp.Image<SixLabors.ImageSharp.PixelFormats.Rgba32>(32, 32))
            image.Save(png, new SixLabors.ImageSharp.Formats.Png.PngEncoder());
        png.Position = 0;
        library = await assets.AddImageAsync(project, asset.Id, png, new("office.png", [], AssetImageOrigin.Imported), library.Revision, Ct);
        var imageId = Assert.Single(Assert.Single(library.Assets).Images).Id;
        var revision = (await _app.Services.GetRequiredService<IShotStore>().LoadAsync(project, Ct)).Revision;
        var invalid = await client.CallToolAsync("prepare_shot", new Dictionary<string, object?>
        {
            ["project"] = project, ["shot"] = shot.Id, ["setup"] = second.Id, ["expected_revision"] = revision,
            ["expected_version"] = 0, ["pictures"] = new[] { new AssetImageReference(asset.Id, Guid.NewGuid()) }
        }, cancellationToken: Ct);
        Assert.True(invalid.IsError);
        Assert.Contains("accepted picture", TextOf(invalid));
        var unchanged = await production.LoadAsync(project, Ct);
        Assert.Equal(before.Revision, unchanged.Revision);
        Assert.Equal(first.Version, Assert.Single(unchanged.Compositions).Version);

        await CallAsync(client, "prepare_shot", new { project, shot = shot.Id, setup = second.Id,
            expected_revision = revision, expected_version = 0, pictures = new[] { new AssetImageReference(asset.Id, imageId) } });
        var after = await production.LoadAsync(project, Ct);
        Assert.Equal(before.Revision + 1, after.Revision);
        Assert.Equal(2, after.Compositions.Count);
        Assert.All(after.Compositions, c => {
            Assert.Equal(first.Prompt, c.Prompt);
            Assert.Equal(imageId, Assert.Single(c.Shot.Images).MediaId);
        });
        Assert.Equal(1, after.Compositions.Single(c => c.GenerationSetupId == second.Id).Version);
    }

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
        var rejected = await client.CallToolAsync("prepare_shot", new Dictionary<string, object?>
        {
            ["project"] = project, ["shot"] = shot, ["expected_revision"] = 2, ["expected_version"] = 0, ["reviewed"] = true
        }, cancellationToken: Ct);
        Assert.True(rejected.IsError);
        Assert.Contains("Write a prompt", TextOf(rejected));
        Assert.Empty((await _app.Services.GetRequiredService<IProductionStore>().LoadAsync(project, Ct)).Compositions);
        Assert.Empty((await _app.Services.GetRequiredService<IGenerationSetupStore>().LoadAsync(Ct)).Setups);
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
