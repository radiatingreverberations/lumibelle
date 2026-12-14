using lumibelle.Services.Review;
using Bunit;
using lumibelle.Components.AI;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;

namespace Lumibelle.Tests;

public sealed class McpActivityTests
{
    private sealed class ActivityClock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 11, 13, 19, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void RunningCommandsStayActiveAndShortCommandsRemainRecentForThirtySeconds()
    {
        var clock = new ActivityClock(); var activity = new McpActivity(clock);
        Assert.Equal(new(0, false, null), activity.Status);
        var id = activity.Start("get_frames");
        clock.Now += TimeSpan.FromMinutes(2);
        Assert.Equal(1, activity.Status.Running);
        activity.Finish(id, McpCommandState.Completed);
        Assert.Equal(new(0, true, clock.Now), activity.Status);
        clock.Now += TimeSpan.FromSeconds(29);
        Assert.True(activity.Status.Recent);
        clock.Now += TimeSpan.FromSeconds(1);
        Assert.False(activity.Status.Recent);
        var next = activity.Start("wait_for_plan");
        Assert.Equal(1, activity.Status.Running);
        Assert.False(activity.Status.Recent);
        activity.Finish(next, McpCommandState.Cancelled);
        Assert.True(activity.Status.Recent);
    }

    [Fact]
    public void HeaderReturnsToIdleAfterRecentActivityWithoutAnotherCommand()
    {
        var clock = new ActivityClock(); var activity = new McpActivity(clock);
        activity.Finish(activity.Start("list_projects"), McpCommandState.Completed);
        using var ui = new BunitContext();
        ui.Services.AddMudServices();
        ui.Services.AddSingleton(activity);
        var button = ui.Render<McpActivityButton>();
        Assert.Contains("recent", button.Find(".mcp-activity-dot").ClassName);
        clock.Now += McpActivity.RecentWindow;
        button.WaitForAssertion(() =>
        {
            Assert.DoesNotContain("recent", button.Find(".mcp-activity-dot").ClassName);
            Assert.Contains("idle", button.Find("button").GetAttribute("aria-label"));
        }, TimeSpan.FromSeconds(3));
    }

    [Fact]
    public void CompletedHistoryIsBoundedWithoutEvictingRunningCommands()
    {
        var activity = new McpActivity(TimeProvider.System);
        var running = activity.Start("wait_for_plan");
        for (var i = 0; i < 105; i++) activity.Finish(activity.Start("get_shot"), McpCommandState.Completed);
        Assert.Equal(101, activity.Commands.Count);
        Assert.Equal(McpCommandState.Running, activity.Commands.Single(c => c.Id == running).State);
        activity.Finish(running, McpCommandState.Cancelled);
        Assert.Equal(100, activity.Commands.Count);
        Assert.Equal(McpCommandState.Cancelled, activity.Commands.Single(c => c.Id == running).State);
    }
}
