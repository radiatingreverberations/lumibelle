using lumibelle.Models;
using lumibelle.Services;
using lumibelle.Services.Review;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lumibelle.Tests;

public sealed partial class ShotTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LegacyReviewRecoveryRetriesLibraryReadAndRetiresThePlan(bool wrapped)
    {
        var f = Fixture();
        var directory = await f.Files.DirectoryAsync(f.Project.Id, _ct);
        var plan = new ReviewPlan { State = ReviewPlanState.Approved };
        await ReviewPlanStore.Documents.SaveAsync(directory, f.Project.Id,
            new ReviewPlanDocument { ProjectId = f.Project.Id, Plans = [plan] }, _ct);

        Exception failure = new IOException("Library temporarily unavailable");
        if (wrapped) failure = new ProjectStoreException("Could not list projects", failure);
        var attempts = 0;
        var projects = new FakeProjectStore
        {
            List = () => ++attempts == 1
                ? Task.FromException<ProjectLibrary>(failure)
                : Task.FromResult(new ProjectLibrary([f.Project], []))
        };
        var store = new ReviewPlanStore(f.Files);
        var retired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.Changed += (_, _) => retired.TrySetResult();
        var recovery = new LegacyReviewRecovery(store, f.Shots, f.Assets, _clock, NullLogger<LegacyReviewRecovery>.Instance);
        using var worker = new LegacyReviewRecoveryWorker(recovery, projects, NullLogger<LegacyReviewRecoveryWorker>.Instance)
        {
            RetryInterval = TimeSpan.FromMilliseconds(10)
        };

        await worker.StartAsync(_ct);
        try
        {
            var running = worker.ExecuteTask!;
            var first = await Task.WhenAny(retired.Task, running).WaitAsync(TimeSpan.FromSeconds(5), _ct);
            await first;
            Assert.False(running.IsCompleted);
            Assert.Equal(ReviewPlanState.Stopped, (await store.GetAsync(f.Project.Id, plan.Id, _ct)).State);
        }
        finally { await worker.StopAsync(CancellationToken.None); }
    }
}
