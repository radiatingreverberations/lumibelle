using lumibelle.Models;
using lumibelle.Services.Assets;
using lumibelle.Services.Shots;
using lumibelle.Services.Story;

namespace lumibelle.Services.Review;

public sealed record ReviewStepProposal(ReviewStepKind Kind, Guid? ShotId, string Reason)
{
    /// <summary>SetPrompt: the whole new prompt, or leave null and give <see cref="Edits"/>.</summary>
    public string? Prompt { get; init; }
    /// <summary>SetPrompt: exact text to replace. Each old text must occur exactly once in the prompt as it stands.</summary>
    public IReadOnlyList<(string Old, string New)> Edits { get; init; } = [];
    public Guid? CharacterAssetId { get; init; }
    public Guid? VoiceId { get; init; }
    public Guid? AssetId { get; init; }
    public Guid? ImageId { get; init; }
    public Guid? NewAssetId { get; init; }
    public Guid? NewImageId { get; init; }
    public ReviewFrameSource? Frame { get; init; }
    public Guid? TakeId { get; init; }
    public Guid? ReelBindingId { get; init; }
    public double? Duration { get; init; }
    public TakeTrimRange? Trim { get; init; }
    public int Takes { get; init; } = 1;
    // Omit when unused to preserve the serialized intent of existing retry receipts.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public long? Seed { get; init; }
    public VideoResolution? Resolution { get; init; }
    /// <summary>GenerateTakes: a global setup by name or id, instead of the one selected at approval.</summary>
    public string? Setup { get; init; }
    /// <summary>GenerateTakes: an H3 preset for this render only. EditImage on MiniMax H3: the preset it runs.</summary>
    public string? Preset { get; init; }
    /// <summary>EditImage: an image model, instead of the project's default.</summary>
    public ImageWorkflow? Workflow { get; init; }
    /// <summary>EditImage: further reference images, after the source.</summary>
    public IReadOnlyList<AssetImageReference> References { get; init; } = [];
}

internal static class ReviewActionValidation
{
    internal const string Director = "Lumibelle";
    internal static string Text(string? value) => (value ?? "").Replace("\r\n", "\n").Trim();

    /// <summary>Applies exact replacements. Each old text must occur exactly once, so a fix can never land in the wrong place.</summary>
    public static string ApplyEdits(string prompt, IReadOnlyList<(string Old, string New)> edits)
    {
        foreach (var (old, replacement) in edits)
        {
            if (string.IsNullOrEmpty(old)) throw new WorkspaceStoreException("Give the exact text to replace.");
            var first = prompt.IndexOf(old, StringComparison.Ordinal);
            if (first < 0) throw new WorkspaceStoreException($"The prompt does not contain “{Short(old)}”. Quote the text exactly as get_shot returns it.");
            if (prompt.IndexOf(old, first + 1, StringComparison.Ordinal) >= 0) throw new WorkspaceStoreException($"“{Short(old)}” occurs more than once in the prompt. Quote more of the surrounding text so it is unique.");
            prompt = prompt[..first] + replacement + prompt[(first + old.Length)..];
        }
        return prompt;
    }
    private static string Short(string text) => (text = text.ReplaceLineEndings(" ")).Length <= 60 ? text : text[..57] + "…";

    // Checks the proposal against the project as it is now and captures what the step was written against.
    internal static ReviewPlanStep Build(ProjectReviewSnapshot snapshot, ReviewStepProposal p, string who)
    {
        var reason = (p.Reason ?? "").Trim();
        if (reason.Length is 0 or > 2000) throw new WorkspaceStoreException("Describe the change in up to 2000 characters.");
        var step = new ReviewPlanStep { Kind = p.Kind, ShotId = p.ShotId, Reason = reason, ProposedBy = who };
        if (p.Kind == ReviewStepKind.UpdateCut) return step with { ShotId = null };
        if (p.Kind == ReviewStepKind.EditImage)
        {
            var source = snapshot.Assets.Assets.FirstOrDefault(a => a.Id == p.AssetId)?.Images.FirstOrDefault(i => i.Id == p.ImageId) ?? throw new WorkspaceStoreException("Name the asset and image to edit, from list_assets.");
            if (source.PendingReview == true) throw new WorkspaceStoreException("That image is still waiting for review in Assets.");
            var instruction = (p.Prompt ?? "").Trim();
            if (instruction.Length is 0 or > 20000) throw new WorkspaceStoreException("Say how to edit the image, in up to 20000 characters.");
            if (p.Takes is < 1 or > 4) throw new WorkspaceStoreException("Ask for one to four candidates.");
            var model = p.Workflow ?? snapshot.ImageDefault;
            if (model is { } chosen)
            {
                if (ImageWorkflowLimits.MaximumReferences(chosen) == 0) throw new WorkspaceStoreException($"{chosen.Label()} creates images and cannot edit one. Choose a model from list_image_models.");
                if (p.References.Count + 1 > ImageWorkflowLimits.MaximumReferences(chosen)) throw new WorkspaceStoreException($"{chosen.Label()} takes up to {ImageWorkflowLimits.MaximumReferences(chosen)} images, including the source.");
                if (p.Preset is not null && chosen != ImageWorkflow.MiniMaxH3) throw new WorkspaceStoreException($"A preset applies to MiniMax H3, not {chosen.Label()}.");
            }
            if (p.Preset is { } imagePreset && H3ImagePolicy.PresetIssue(imagePreset) is { } presetIssue) throw new WorkspaceStoreException(presetIssue);
            var extra = p.References.Distinct().ToArray();
            if (extra.Any(r => r == new AssetImageReference(p.AssetId!.Value, p.ImageId!.Value))) throw new WorkspaceStoreException("The source is image 1 already. Name only further references.");
            if (extra.Any(r => snapshot.Assets.Assets.FirstOrDefault(a => a.Id == r.AssetId)?.Images.FirstOrDefault(i => i.Id == r.ImageId) is not { PendingReview: not true })) throw new WorkspaceStoreException("A reference is not in Assets, or is still waiting for review.");
            return step with { ShotId = null, AssetId = p.AssetId, ImageId = p.ImageId, After = instruction, Takes = p.Takes, Workflow = p.Workflow, Preset = p.Preset, ReferenceImages = extra };
        }
        var row = snapshot.Row(p.ShotId ?? Guid.Empty) ?? throw new WorkspaceStoreException("Name the shot to change.");
        var setup = row.Setup ?? throw new WorkspaceStoreException($"Shot #{row.Number} has no setup yet. Call prepare_shot before editing it.");
        var shot = setup.Shot;
        switch (p.Kind)
        {
            case ReviewStepKind.SetDuration:
                if (p.Duration is not (>= 1 and <= 15)) throw new WorkspaceStoreException("Choose a duration from 1 to 15 seconds.");
                return step with { DurationBefore = row.Coverage.Duration, Duration = p.Duration };
            case ReviewStepKind.TrimTake:
                var original = row.Takes.FirstOrDefault(t => t.Id == p.TakeId) ?? throw new WorkspaceStoreException("Name a take of this shot to trim.");
                var trim = p.Trim ?? throw new WorkspaceStoreException("Give the first and last frames to keep.");
                TakeTrimming.Range(trim.StartFrame, trim.EndFrameExclusive, original.FrameCount);
                if (trim.StartFrame == 0 && trim.EndFrameExclusive == original.FrameCount) throw new WorkspaceStoreException("Choose a shorter range before saving a trimmed version.");
                return step with { TakeId = original.Id, Trim = trim };
            case ReviewStepKind.AddPicture:
                var owner = snapshot.Assets.Assets.FirstOrDefault(a => a.Id == p.AssetId);
                var picture = owner?.Images.FirstOrDefault(i => i.Id == p.ImageId);
                if (picture is null || picture.PendingReview == true) throw new WorkspaceStoreException("Name a reviewed picture from list_assets.");
                if (shot.Images.Any(i => i.Kind == ShotImageKind.AssetImage && i.AssetId == owner!.Id && i.MediaId == picture.Id)) throw new WorkspaceStoreException("That picture is already attached.");
                return step with { AssetId = owner!.Id, ImageId = picture.Id };
            case ReviewStepKind.RemoveReel:
                if (!shot.Videos.Any(v => v.Id == p.ReelBindingId)) throw new WorkspaceStoreException("Name the reel binding id from get_shot.");
                return step with { ReelBindingId = p.ReelBindingId };
            case ReviewStepKind.SetPrompt:
                if (p.Prompt is null == (p.Edits.Count == 0)) throw new WorkspaceStoreException("Give either the whole new prompt or the exact texts to replace.");
                var after = p.Prompt ?? ApplyEdits(setup.Prompt, p.Edits);
                if (string.IsNullOrWhiteSpace(after) || after.Length > 100000) throw new WorkspaceStoreException("Write a prompt under 100000 characters.");
                if (Text(after) == Text(setup.Prompt)) throw new WorkspaceStoreException("That is the prompt the shot already has.");
                return step with { Before = setup.Prompt, After = after };
            case ReviewStepKind.MarkPromptReviewed:
                if (string.IsNullOrWhiteSpace(setup.Prompt)) throw new WorkspaceStoreException($"Shot #{row.Number} has no prompt to review.");
                return step with { Before = setup.Prompt };
            case ReviewStepKind.SetVoice:
                var character = snapshot.Assets.Assets.FirstOrDefault(a => a.Id == p.CharacterAssetId && a.Category == AssetCategory.Character) ?? throw new WorkspaceStoreException("Name a character from list_assets.");
                if (p.VoiceId is { } voice && !snapshot.Assets.Voices.Any(v => v.Id == voice && v.AssetId == character.Id)) throw new WorkspaceStoreException($"That is not one of {character.Name}'s voice recordings.");
                return step with { CharacterAssetId = character.Id, VoiceId = p.VoiceId };
            case ReviewStepKind.AddShotFrame:
                var source = p.Frame ?? throw new WorkspaceStoreException("Say which take the frame comes from, or which shot's pick.");
                if (source.TakeId is null == source.FromShotId is null) throw new WorkspaceStoreException("Give either a take, or the shot whose picked take will supply the frame.");
                if (source.TakeId is { } takeId)
                {
                    var take = snapshot.Shots.Takes.FirstOrDefault(t => t.Id == takeId) ?? throw new WorkspaceStoreException("That take is not in this project.");
                    if (source.Position == ReviewFramePosition.Index && (source.Index < 0 || source.Index >= take.FrameCount)) throw new WorkspaceStoreException($"That take has frames 1 to {take.FrameCount}.");
                }
                else throw new WorkspaceStoreException("Use the exact take ID after choosing the source take.");
                var name = string.IsNullOrWhiteSpace(source.Name) ? "Shot frame" : source.Name.Trim();
                if (name.Length > 200) throw new WorkspaceStoreException("Keep the frame's name under 200 characters.");
                return step with { Frame = source with { Name = name } };
            case ReviewStepKind.RemoveShotFrame:
                var remove = p.Frame is { TakeId: not null } f ? f : throw new WorkspaceStoreException("Name the take and frame of the shot frame to remove, as get_shot lists them.");
                if (!shot.ShotFrames.Any(x => x.TakeId == remove.TakeId && x.Frame == remove.Index)) throw new WorkspaceStoreException($"Shot #{row.Number} has no shot frame from that take and frame.");
                return step with { Frame = remove with { Position = ReviewFramePosition.Index } };
            case ReviewStepKind.ReplacePicture or ReviewStepKind.RemovePicture:
                if (!shot.Images.Any(i => i.Kind == ShotImageKind.AssetImage && i.AssetId == p.AssetId && i.MediaId == p.ImageId)) throw new WorkspaceStoreException($"Shot #{row.Number} does not select that picture.");
                if (p.Kind == ReviewStepKind.RemovePicture) return step with { AssetId = p.AssetId, ImageId = p.ImageId };
                var replacement = snapshot.Assets.Assets.FirstOrDefault(a => a.Id == p.NewAssetId)?.Images.FirstOrDefault(i => i.Id == p.NewImageId) ?? throw new WorkspaceStoreException("The replacement picture is not in Assets.");
                if (replacement.PendingReview == true) throw new WorkspaceStoreException("The replacement picture is still waiting for review in Assets.");
                if (shot.Images.Any(i => i.AssetId == p.NewAssetId && i.MediaId == p.NewImageId)) throw new WorkspaceStoreException($"Shot #{row.Number} already selects the replacement picture.");
                return step with { AssetId = p.AssetId, ImageId = p.ImageId, NewAssetId = p.NewAssetId, NewImageId = p.NewImageId };
            case ReviewStepKind.UseTake:
                if (!row.Takes.Any(t => t.Id == p.TakeId)) throw new WorkspaceStoreException($"That is not a take of shot #{row.Number}.");
                if (row.Coverage.SelectedTakeId == p.TakeId) throw new WorkspaceStoreException("That take is already the selected one.");
                return step with { TakeId = p.TakeId };
            case ReviewStepKind.GenerateTakes:
                if (p.Takes is < 1 or > 4) throw new WorkspaceStoreException("Ask for one to four takes.");
                if (p.Seed is < 0 || p.Seed > long.MaxValue - p.Takes + 1)
                    throw new WorkspaceStoreException("The starting seed and all following candidates must fit a nonnegative 64-bit integer.");
                if (p.Resolution is { } resolution && !Enum.IsDefined(resolution)) throw new WorkspaceStoreException("Choose one of the listed sizes.");
                if (row.Coverage.Duration is null) throw new WorkspaceStoreException($"Shot #{row.Number} has no duration. Set one in Shots first.");
                GenerationSetup? named = null;
                if (p.Setup is { Length: > 0 } wanted)
                {
                    named = snapshot.Setups.FirstOrDefault(s => s.Id.ToString() == wanted.Trim() || s.Name.Equals(wanted.Trim(), StringComparison.OrdinalIgnoreCase))
                        ?? throw new WorkspaceStoreException($"No generation setup is called “{wanted}”. Call list_video_options for the names.");
                    if (named.Archived) throw new WorkspaceStoreException($"The generation setup “{named.Name}” is archived.");
                }
                if (p.Preset is { } renderPreset && !H3Presets.Offered.Contains(renderPreset)) throw new WorkspaceStoreException(H3Presets.Retired(renderPreset) ? H3Presets.RemovedIssue(renderPreset) : "Choose a preset key from list_video_options.");
                return step with { Takes = p.Takes, Resolution = p.Resolution, Preset = p.Preset, GenerationSetupId = named?.Id, GenerationSetupName = named?.Name };
            default: throw new WorkspaceStoreException("That kind of step is not supported.");
        }
    }

}
