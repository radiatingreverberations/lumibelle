using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using lumibelle.Models;
using lumibelle.Services.Review;
using lumibelle.Services.Shots;

namespace Lumibelle.Tests;

public sealed class ReviewGenerationTests
{
    private static VideoSnapshot Legacy() => new(Guid.NewGuid(), 3, new Shot(), "A silent glance.\r\n", "old",
        "http://localhost:8188", new H3Settings(), 608, 352, 107);
    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, JsonSerializerOptions.Web);

    [Fact]
    public void MissingCaptureDoesNotInventStandardPresetOrAudio()
    {
        var actual = Json(ReviewGeneration.Capture(Legacy(), null, null));
        foreach (var key in new[] { "operation", "presetKey", "samplingProfile", "outputAudio" })
            Assert.Equal("unknown", actual.GetProperty(key).GetString());
        Assert.Equal(JsonValueKind.Null, actual.GetProperty("steps").ValueKind);
        Assert.Equal(JsonValueKind.Null, actual.GetProperty("setup").ValueKind);
    }

    [Fact]
    public void CapturedRequestExposesOrderedHashesAndExactSeedsWithoutPaths()
    {
        var id = Guid.NewGuid();
        var setup = Guid.NewGuid();
        var snapshot = Legacy() with
        {
            Production = new(Guid.NewGuid(), 3, "Earlier draft", new(Guid.NewGuid(), DateTimeOffset.UtcNow, "p", "", "", ""), [])
                { GenerationSetupId = setup, GenerationSetupVersion = 11 },
            Preset = new("h3-presets-v1", "fusion-lite8", null, Json(new { })),
            Sampling = new("h3-fusion-lite8-v1", 8, "euler", "simple", 1, 1, null, 0)
        };
        var batch = AiBatchDefinition.Create(id, 2, long.MaxValue - 1);
        var actual = Json(ReviewGeneration.Request(new(2, id, snapshot,
            [new("private.jpg", false, 1, "picture"), new("voice.wav", true, 2, "recording")]), batch));
        var capture = actual.GetProperty("capture");
        Assert.Equal("fusion-lite8", capture.GetProperty("presetKey").GetString());
        Assert.Equal(setup, capture.GetProperty("setup").GetProperty("id").GetGuid());
        Assert.Equal(11, capture.GetProperty("setup").GetProperty("version").GetInt64());
        Assert.Equal(8, capture.GetProperty("steps").GetInt32());
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot.Prompt))), capture.GetProperty("promptSha256").GetString());
        Assert.Equal("9223372036854775807", actual.GetProperty("candidates")[1].GetProperty("seedText").GetString());
        Assert.Equal(new[] { "picture", "recording" }, actual.GetProperty("inputs").EnumerateArray().Select(i => i.GetProperty("sha256").GetString()));
        Assert.DoesNotContain("private.jpg", actual.ToString());
        Assert.DoesNotContain("localhost", actual.ToString());
    }

    [Fact]
    public void GuideAudioAndOutputAreIndependentAndLatestRefinementWins()
    {
        var media = new ReferenceVideoMedia(Guid.NewGuid(), "hash", 1, 608, 352, 107, 24, 107d / 24, true);
        var binding = new ShotVideoBinding { Media = media, UseSoundtrack = false };
        var guide = new MotionReferenceSource(Guid.NewGuid(), binding.Id, media, 107, 24, "prompt", "guide");
        var snapshot = Legacy() with { MotionReference = guide };
        snapshot.Shot.Videos.Add(new ShotVideoBinding { Media = media, UseSoundtrack = true });
        snapshot.Shot.Videos.Add(binding);
        var rendered = Json(ReviewGeneration.Capture(snapshot, null, null));
        Assert.Equal("refine_from_video", rendered.GetProperty("operation").GetString());
        Assert.Equal(guide.TakeId, rendered.GetProperty("sourceTake").GetGuid());
        Assert.False(rendered.GetProperty("guideAudioUsed").GetBoolean());
        Assert.Equal("regenerated", rendered.GetProperty("outputAudio").GetString());
        var parent = Guid.NewGuid();
        var refine = new TakeRefinement(parent, new(Guid.NewGuid(), 1, "hash", 608, 352, 107),
            TakeRefinementMode.Refine, 1344, 768, "up.safetensors", H3UpscalerImplementation.Lbh);
        var kept = Json(ReviewGeneration.Capture(snapshot, refine, null));
        Assert.Equal("latent_refine", kept.GetProperty("operation").GetString());
        Assert.Equal(parent, kept.GetProperty("sourceTake").GetGuid());
        Assert.Equal("retained", kept.GetProperty("outputAudio").GetString());
        Assert.Equal(refine.Steps, kept.GetProperty("steps").GetInt32());
        var rework = Json(ReviewGeneration.Capture(snapshot, refine with { Mode = TakeRefinementMode.Rework }, null));
        Assert.Equal("latent_rework", rework.GetProperty("operation").GetString());
        Assert.Equal("regenerated", rework.GetProperty("outputAudio").GetString());
    }

    [Fact]
    public void SourceEligibilityUsesVisibleDurationLatentPackageAndPresetPolicy()
    {
        var take = new ShotTake { Snapshot = Legacy() };
        var options = Json(ReviewGeneration.RefinementOptions(take));
        Assert.True(options.GetProperty("refineFromVideo").GetProperty("sourceEligible").GetBoolean());
        Assert.False(options.GetProperty("latentRefine").GetProperty("sourceEligible").GetBoolean());
        take.RefinementPackage = new(Guid.NewGuid(), 1, "hash", 608, 352, 107);
        Assert.False(Json(ReviewGeneration.RefinementOptions(take)).GetProperty("latentRefine").GetProperty("sourceEligible").GetBoolean());
        take.AiJobId = Guid.NewGuid();
        take.Trim = new(Guid.NewGuid(), 107, 0, 24, 0, 24, false);
        options = Json(ReviewGeneration.RefinementOptions(take));
        Assert.False(options.GetProperty("refineFromVideo").GetProperty("sourceEligible").GetBoolean());
        Assert.True(options.GetProperty("latentRefine").GetProperty("sourceEligible").GetBoolean());
        Assert.Equal("retained", options.GetProperty("latentRefine").GetProperty("outputAudio").GetString());
        Assert.Equal("regenerated", options.GetProperty("latentRework").GetProperty("outputAudio").GetString());
        take.Snapshot.Shot.GenerationPreset = H3AcceleratedCheckpoints.Compact;
        options = Json(ReviewGeneration.RefinementOptions(take));
        Assert.False(options.GetProperty("latentRework").GetProperty("sourceEligible").GetBoolean());
    }
}
