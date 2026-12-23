using Bunit;
using lumibelle;
using lumibelle.Components.Pages;
using lumibelle.Components.Shots;
using lumibelle.Models;
using lumibelle.Services;
using lumibelle.Services.AI;
using lumibelle.Services.Shots;
using lumibelle.Services.Story;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace Lumibelle.Tests;

public sealed partial class ShotTests
{
    [Fact, Trait("Category", "Component")]
    public async Task StrategySaveFinishingAfterProjectSwitchDoesNotReplaceNewCoverage()
    {
        await using var ui = new BunitContext();
        ui.JSInterop.Mode = JSRuntimeMode.Loose;
        ui.Services.AddSingleton<ISecretProtector, ComfyAccessTestProtector>();
        ui.Services.AddLumibelleCore(new ApplicationPaths(_root), exclusive: false).AddLumibelleUI();
        var projects = ui.Services.GetRequiredService<IProjectStore>();
        var scripts = ui.Services.GetRequiredService<IScriptStore>();
        var shots = ui.Services.GetRequiredService<IShotStore>();
        async Task<(Guid Project, Guid Scene)> Create(string title)
        {
            var project = await projects.CreateAsync(new(title, "Fixture"), _ct);
            var scene = ScriptBlock.Create(ScriptBlockKind.Scene, $"INT. {title} - DAY");
            await scripts.SaveAsync(new() { ProjectId = project.Id, Blocks = [scene, ScriptBlock.Create(ScriptBlockKind.Action, "A door closes.")] }, 0, cancellationToken: _ct);
            var shot = Ready();
            shot.Title = title;
            shot.SceneId = scene.Id;
            await shots.SaveAsync(project.Id, [shot], 0, ct: _ct);
            return (project.Id, scene.Id);
        }
        var a = await Create("Pier");
        var b = await Create("Station");
        ui.Render<MudPopoverProvider>();
        ui.Render<MudDialogProvider>();
        var page = ui.Render<ProductionStudio>(p => p.Add(c => c.Id, a.Project).Add(c => c.ScenesMode, true));
        ScenePlanningHub Hub() => page.FindComponent<ScenePlanningHub>().Instance;
        page.WaitForAssertion(() => Assert.False(Hub().Busy), TimeSpan.FromSeconds(10));

        // Block only A's write while the same studio instance loads B.
        var files = ui.Services.GetRequiredService<ProjectFiles>();
        Task pending;
        using (await ProjectFiles.LockAsync(await files.DirectoryAsync(a.Project, _ct), _ct))
        {
            var editor = Hub();
            var strategy = new DirectionStrategy { SceneId = a.Scene, Approach = "Wait." };
            pending = page.InvokeAsync(() => editor.StrategySaved.InvokeAsync((strategy, Array.Empty<Guid>(), editor.Document.Revision)));
            await page.InvokeAsync(() => page.Render(p => p.Add(c => c.Id, b.Project).Add(c => c.ScenesMode, true)));
            page.WaitForAssertion(() => Assert.Equal(b.Project, Hub().Document.ProjectId), TimeSpan.FromSeconds(10));
            Assert.False(pending.IsCompleted);
        }
        await pending.WaitAsync(TimeSpan.FromSeconds(10), _ct);
        Assert.Single((await shots.LoadAsync(a.Project, _ct)).DirectionStrategies);
        Assert.Equal(b.Project, Hub().Document.ProjectId);
        Assert.Equal("Station", Assert.Single(Hub().Document.Shots).Title);
        Assert.Empty(Hub().Document.DirectionStrategies);
    }
}
