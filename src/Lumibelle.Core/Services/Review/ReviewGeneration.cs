using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using lumibelle.Models;
using lumibelle.Services.Shots;
using lumibelle.Services.Story;

namespace lumibelle.Services.Review;

// Project only captured evidence. In particular a global setup can have the same ID
// and a completely different preset today. Never expose the raw job or its paths.
public static class ReviewGeneration
{
    public static long ParseSeed(string seed) =>
        long.TryParse(seed, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && seed.All(char.IsAsciiDigit)
            ? value : throw new WorkspaceStoreException("Give seed as a decimal string from 0 to 9223372036854775807.");

    public static string Seed(long value) => value.ToString(CultureInfo.InvariantCulture);

    public static string Preset(VideoSnapshot snapshot) =>
        snapshot.Preset?.Key ?? snapshot.Shot.GenerationPreset ??
        (snapshot.Shot.Turbo ? H3Presets.Key(snapshot.Shot) : "unknown");

    public static object Request(AiVideoJobRequest request, AiBatchDefinition? batch) => new
    {
        capture = Capture(request.Snapshot, request.Refinement, request.Recipe),
        candidates = batch?.Candidates.Select(c => new { id = c.Id, number = c.Number, seedText = Seed(c.Seed) }),
        inputs = request.Inputs.Select((i, n) => new { position = n + 1, kind = i.EffectiveKind.ToString(), sha256 = i.Sha256 })
    };

    private static string LatentAudio(TakeRefinementMode mode) =>
        RefinementPolicy.KeepsAudio(mode) ? "retained" : "regenerated";

    public static object Capture(VideoSnapshot s, TakeRefinement? refinement, H3GenerationRecipe? recipe)
    {
        var guide = s.MotionReference;
        var production = s.Production;
        var size = H3PreviewUpscaling.OutputSize(s, refinement);
        // A latent pass retains the source snapshot, which may itself have a video guide.
        var operation = refinement is not null ? (refinement.Mode == TakeRefinementMode.Refine ? "latent_refine" : "latent_rework")
            : s.Dub is not null ? "dub" : s.Motion is not null ? "extend"
            : s.RegenerationSource is not null ? "regenerate" : guide is not null ? "refine_from_video"
            : s.Preset is not null || s.Sampling is not null ? "generate" : "unknown";
        return new
        {
            operation, presetKey = Preset(s),
            samplingProfile = refinement?.Profile ?? s.Sampling?.Profile ?? "unknown",
            steps = refinement?.Steps ?? s.Sampling?.Steps,
            sampler = refinement is null ? s.Sampling?.Sampler : RefinementPolicy.Sampler,
            scheduler = refinement is null ? s.Sampling?.Scheduler : RefinementPolicy.Scheduler,
            continuity = s.Shot.ShotFrames.Select(f => new { f.TakeId, frame = f.Frame + 1, f.Preparation,
                cleanupSeed = f.Preparation?.Recipe is { } cleanup ? Seed(cleanup.Seed) : null }),
            width = size.Width, height = size.Height, frames = s.FrameCount,
            setup = production is null ? null : new { id = production.GenerationSetupId, version = production.GenerationSetupVersion,
                name = production.Name, compositionId = production.CompositionId, compositionVersion = production.Version },
            sourceTake = refinement?.ParentTakeId ?? s.Dub?.SourceTakeId ?? s.Motion?.SourceTakeId ?? s.RegenerationSource?.TakeId
                ?? (guide?.ReelId is null ? guide?.TakeId : null),
            sourceReel = operation == "refine_from_video" ? guide?.ReelId : null,
            guideAudioUsed = operation == "refine_from_video" ? s.Shot.Videos.FirstOrDefault(v => v.Id == guide!.BindingId)?.UseSoundtrack : null,
            outputAudio = refinement is not null ? LatentAudio(refinement.Mode) : operation switch
            {
                "refine_from_video" or "regenerate" or "dub" => "regenerated",
                "generate" => "generated",
                _ => "unknown"
            },
            promptSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s.Prompt))),
            recipeFingerprint = recipe?.Fingerprint
        };
    }

    // Eligibility concerns the source only. File integrity and runner availability
    // are checked by the production capture path at submission time.
    public static object RefinementOptions(ShotTake take)
    {
        var video = MotionReferencePolicy.Issue(take);
        var latent = RefinementPolicy.SourceIssue(take);
        static object Option(string? issue, string audio) => new { sourceEligible = issue is null, issue, outputAudio = audio };
        return new
        {
            refineFromVideo = Option(video, "regenerated"),
            latentRefine = Option(latent, LatentAudio(TakeRefinementMode.Refine)),
            latentRework = Option(latent, LatentAudio(TakeRefinementMode.Rework))
        };
    }
}
