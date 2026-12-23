using System.Text.RegularExpressions;
using lumibelle.Models;
using lumibelle.Services.Production;
using lumibelle.Services.Assets;
using lumibelle.Services.Story;

namespace lumibelle.Services.Shots;

public static class MotionReferencePolicy
{
    public const string Profile = "h3-motion-reference-v1";
    public const string DefaultInstructions = "Reproduce this exact shot at higher detail. Match the first and last frames, framing, eyelines, " +
        "poses and camera path. Keep a stationary camera perfectly still. Match every action, pause and reaction at the same moment. " +
        "Preserve the room layout, lighting and object states. Use the other references for identity, wardrobe and style. " +
        "Regenerate the authored dialogue and sound in sync with the visible mouth movements and actions. Keep silent mouths still. " +
        "No added action, cuts, camera moves or background music.";

    public static string? Issue(ShotTake take) => take.Fps != 24 || take.FrameCount / take.Fps is < 2 or > ReferenceVideos.MaximumSeconds
        ? "Choose a visible clip lasting 2–15 seconds. Trim a longer take first."
        : null;
    public static string? Issue(AssetReferenceReel reel) => reel.Generation is null
        ? "This reel has no saved generation prompt or references."
        : reel.Media.Fps != 24 || reel.Media.Frames / reel.Media.Fps is < 2 or > ReferenceVideos.MaximumSeconds
            ? "Choose a reference reel lasting 2–15 seconds at 24 fps." : null;

    public static IReadOnlyList<VideoResolution> Resolutions(string aspect, int width, int height) => VideoResolutions.Choices
        .Where(r => { var size = VideoResolutions.Size(aspect, r); return size.Width >= width && size.Height >= height; }).ToArray();
    public static VideoResolution DefaultResolution(string aspect, int width, int height, bool reel)
    {
        var choices = Resolutions(aspect, width, height);
        if (choices.Count == 0) throw new WorkspaceStoreException("The source clip is larger than the available output presets.");
        var preferred = reel ? VideoResolution.Detail : VideoResolution.Native;
        return choices.Contains(preferred) ? preferred : choices.FirstOrDefault(r => (int)r >= (int)preferred, choices.Last());
    }

    // The same moment on another timeline: a source clip's frame on its refined final, first and last frames kept.
    public static int MapFrame(int frame, int sourceFrames, int outputFrames) =>
        sourceFrames <= 1 || outputFrames <= 1 ? 0 : Math.Clamp((int)Math.Round(frame * (outputFrames - 1d) / (sourceFrames - 1)), 0, outputFrames - 1);

    public static int GuideNumber(MotionReferenceDraft draft) =>
        ResolvedReferences.For(draft.Shot).Videos.FirstOrDefault(v => v.Reel.Id == draft.Source.BindingId)?.Number ?? 0;

    // Why these reviewed options cannot be queued, or null. Shared settings that do not fit one row surface here.
    public static string? Issue(MotionReferenceOptions options)
    {
        if (options.Generation is { } captured && H3AcceleratedCheckpoints.CapturedSettingsIssue(options.GenerationPreset, captured.Settings) is { } unavailable)
            return unavailable;
        if (H3Presets.Retired(options.GenerationPreset)) return H3Presets.RemovedIssue(options.GenerationPreset);
        if (!H3Presets.Offered.Contains(options.GenerationPreset)) return "Choose a supported H3 generation preset.";
        var draft = options.Draft; var media = draft.Source.Media;
        if (string.IsNullOrWhiteSpace(draft.Shot.Title) && draft.Reel is not null) return "Name the new reel.";
        if (!Resolutions(draft.Shot.Aspect, media.Width, media.Height).Contains(options.Resolution))
            return Resolutions(draft.Shot.Aspect, media.Width, media.Height).Count == 0 ? "The source clip is larger than the available output presets."
                : $"{VideoResolutions.Label(options.Resolution)} is smaller than this {media.Width} × {media.Height} source. Choose a larger size.";
        if (GuideNumber(draft) == 0) return "Keep the motion-reference clip selected.";
        try {
            ReferenceVideos.Validate(draft.Shot);
            _ = Render(options.BasePrompt, options.Instructions, GuideNumber(draft), draft.Reel?.Recipe.CapturedVisualStyle);
            if (draft.Reel is not null) _ = ReelRecipe(options);
        }
        catch (Exception e) when (e is WorkspaceStoreException or InvalidOperationException) { return e.Message; }
        return null;
    }

    public static Shot GenerationShot(MotionReferenceOptions options) => options.Draft.Shot with {
        GenerationPreset = options.GenerationPreset, Turbo = options.GenerationPreset == "turbo4", TurboSteps = 4, UpscalePreview = false };

    public static AiSettings Configuration(MotionReferenceOptions options, AiSettings current) => options.Generation is { } captured
        ? current with { ComfyUrl = captured.ComfyUrl, H3 = ShotCopy.Of(captured.Settings) } : ShotCopy.Of(current);

    public static void CheckFiles(MotionReferenceOptions options, H3Configuration check)
    {
        if (options.Generation is not { } captured) return;
        var settings = captured.Settings;
        if (H3AcceleratedCheckpoints.CapturedSettingsIssue(options.GenerationPreset, settings) is { } issue)
            throw new WorkspaceStoreException(issue);
        var model = H3Presets.Model(options.GenerationPreset, settings);
        Require(model, check.InstalledModels);
        Require(settings.Encoder, check.InstalledEncoders);
        Require(settings.VideoVae, check.InstalledVaes);
        Require(settings.AudioVae, check.InstalledVaes);
        if (H3Presets.Checkpoint(options.GenerationPreset, settings) is { } adapter)
            Require(adapter, check.InstalledLoras.Concat(check.Presets.Where(p => p.Key == options.GenerationPreset).SelectMany(p => p.Files)));
        void Require(string file, IEnumerable<string> installed)
        {
            if (!installed.Contains(file, StringComparer.Ordinal))
                throw new WorkspaceStoreException($"The captured H3 file '{file}' is missing on {captured.ComfyUrl}. Restore it and retry.");
        }
    }

    public static string Render(string basePrompt, string instructions, int number, VisualStyle? style = null)
    {
        ProductionPolicy.ValidateGenerationPrompt(basePrompt);
        if (instructions.Length > 20000) throw new WorkspaceStoreException("Motion-reference instructions are too long.");
        if (string.IsNullOrWhiteSpace(instructions)) return VisualStyles.Apply(basePrompt, style);
        if (number < 1) throw new WorkspaceStoreException("Keep the motion-reference clip selected, or remove its instructions.");
        // Rebuild from the separately retained base every time. Do not append to a rendered prompt.
        var section = Regex.Match(basePrompt, @"(?m)^\s*retention_analysis:\s*");
        if (!section.Success) throw new WorkspaceStoreException("The prompt needs a retention_analysis section.");
        var rendered = basePrompt.Insert(section.Index + section.Length, $"Motion reference <Video {number}>: {instructions.Trim()}\n");
        ProductionPolicy.ValidateGenerationPrompt(rendered);
        return VisualStyles.Apply(rendered, style);
    }

    public static void Validate(VideoSnapshot snapshot)
    {
        if (snapshot.MotionReference is not { } source) return;
        var binding = snapshot.Shot.Videos.SingleOrDefault(v => v.Id == source.BindingId);
        if ((snapshot.Reel is null ? source.TakeId == Guid.Empty || source.ReelId is not null : source.TakeId != Guid.Empty || source.ReelId is null || source.ReelId == Guid.Empty) ||
            source.BindingId == Guid.Empty || source.Media is null || source.VisibleFrames != source.Media.Frames || source.Fps != source.Media.Fps || source.Fps != 24 ||
            snapshot.Motion is not null || binding is null || binding.Media != source.Media ||
            binding.UseSoundtrack || binding.Speaker is not null || binding.EffectiveVisuals != ReelVisuals.FullReel)
            throw new WorkspaceStoreException("Invalid captured motion reference.");
        var number = ResolvedReferences.For(snapshot.Shot).Videos.Single(v => v.Reel.Id == source.BindingId).Number;
        if (snapshot.Prompt != Render(source.BasePrompt, source.Instructions, number, snapshot.Reel?.Recipe.CapturedVisualStyle))
            throw new WorkspaceStoreException("The submitted motion-reference prompt does not match its reviewed instructions.");
    }

    public static ReferenceReelDraft ReelRecipe(MotionReferenceOptions options, Guid? requestId = null)
    {
        var context = options.Draft.Reel ?? throw new WorkspaceStoreException("The destination reel is unavailable.");
        var shot = options.Draft.Shot;
        if (shot.Voices.Count > 1) throw new WorkspaceStoreException("Reference reels support one voice recording. Remove additional voice recordings.");
        var recipe = context.Recipe.Copy() with {
            Id = requestId ?? shot.Id, Revision = 0, PendingJobId = null, ResolvedJobs = [], CheckedInputs = null,
            GenerationSetup = null, OutputOverrides = null, GenerationPreset = options.GenerationPreset, Turbo = options.GenerationPreset == "turbo4", TurboSteps = 4,
            Name = shot.Title, Duration = shot.Duration!.Value, Aspect = shot.Aspect,
            Images = ShotCopy.Of(shot.Images), KeyframeReels = ShotCopy.Of(shot.Videos), Voice = ShotCopy.Of(shot.Voices.SingleOrDefault()),
            SaveLatents = options.SaveLatents, SaveLosslessFrames = options.SaveLosslessFrames,
            Loras = ShotCopy.Of(shot.Loras), ReelLoras = ShotCopy.Of(shot.ShotLoras)
        };
        if (ReferenceReels.IsCameraReel(recipe) || recipe.VoiceMode == ReelVoiceMode.Silent) {
            if (recipe.Voice is not null) throw new WorkspaceStoreException("This reel is silent. Remove voice recordings from its references.");
        }
        else recipe.VoiceMode = recipe.Voice is null ? ReelVoiceMode.NewVoice : ReelVoiceMode.ExistingRecording;
        VideoResolutions.Select(recipe, options.Resolution);
        var number = ResolvedReferences.For(shot).Videos.Single(v => v.Reel.Id == options.Draft.Source.BindingId).Number;
        recipe.Prompt = Render(options.BasePrompt, options.Instructions, number);
        ReferenceReels.Validate(recipe, true);
        return recipe;
    }
}
