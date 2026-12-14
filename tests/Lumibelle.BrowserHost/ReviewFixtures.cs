using lumibelle.Models;
using lumibelle.Services.Production;
using lumibelle.Services.Review;
using lumibelle.Services.Shots;
using Lumibelle.Testing;

internal static class ReviewFixtures
{
    public static void MapReviewFixtures(this WebApplication app)
    {
        // Three shots with prompts; the first has two takes and one selected, the second one unselected take, the third none.
        // Then a submitted plan, as an agent might have written it.
        app.MapPost("/fixtures/{id:guid}/review-checks", async (Guid id, IShotStore shots, IProductionStore production, IVideoGenerator generator) =>
        {
            var first = new Shot { Title = "Arrival", Duration = 2, Description = "A quiet arrival." };
            var second = new Shot { Title = "The reply", Duration = 2, Description = "She replies." };
            var third = new Shot { Title = "Not generated", Duration = 2, Description = "A future shot." };
            var document = await shots.SaveAsync(id, [first, second, third], (await shots.LoadAsync(id)).Revision);
            // Setups come before takes, as in the app: opening Shots for the first time starts them.
            foreach (var setup in (await production.InitializeAsync(id)).Compositions)
            {
                setup.Prompt = "The camera holds as she looks up.";
                await production.SaveAsync(id, setup, setup.Version);
            }
            document = await shots.LoadAsync(id);
            foreach (var (shot, candidate) in new[] { (first, 1), (first, 2), (second, 1) })
            {
                var snapshot = new VideoSnapshot(id, document.Revision, shot.Copy(), H3Policy.Compile(shot), H3Policy.Fingerprint(shot), "http://mock:8188", new(), 160, 96, H3Policy.Frames(2));
                var run = new VideoRun { Snapshot = snapshot }; var item = new VideoCandidate { Number = candidate, Seed = candidate };
                var path = Path.Combine(await shots.RunDirectoryAsync(id, run.Id), "candidate");
                var take = await ((MockVideoGenerator)generator).DownloadAsync(run, item, path, _ => Task.CompletedTask, CancellationToken.None);
                document = await shots.PublishTakeAsync(id, take, path);
            }
            document.Shots[0].SelectedTakeId = document.Takes[0].Id;
            document = await shots.SaveAsync(id, document.Shots, document.Revision);

            return new { shot = first.Id };
        });
    }
}
