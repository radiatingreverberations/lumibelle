using System.Text.Json;
using lumibelle.Models;
using lumibelle.Services.Story;

namespace lumibelle.Services.Shots;

public static class H3Presets
{
    public const string Beta = "beta", EulerBeta = "euler-beta", TurboLight = "turbo4-075";
    public static readonly string[] Offered = [
        "standard", Beta, EulerBeta, "larry", "turbo4", .. H3EulerAdapter.All.Select(a => a.Key),
        H3AcceleratedCheckpoints.Compact, H3AcceleratedCheckpoints.Orthfix, H3PikaFlexRecipe.Key, H3AcceleratedCheckpoints.Fast
    ];
    // Keep retired identifiers for stored drafts, take metadata and clear retry errors.
    private static readonly Dictionary<string, string> Replacements = new()
    {
        ["pdd"] = "Turbo Fusion Lite 8", ["smd4"] = "Turbo Fusion Lite 4", ["ptd-refasym6"] = "Pika H3 Flex",
        ["spectrum"] = "Standard", ["turbo8"] = "Turbo Fusion Lite 8", [TurboLight] = "Turbo 4", [H3HyperFlow.Key] = "Orthfix"
    };
    public static readonly string[] Keys = [.. Offered, .. Replacements.Keys];
    public static bool Retired(string? key) => key is not null && Replacements.ContainsKey(key);
    public static string RemovedIssue(string key) => $"{Label(key)} was removed. Choose {Replacements[key]} or another current preset to generate again.";
    public static string? UnavailableIssue(string key, H3Settings? settings) =>
        Retired(key) ? RemovedIssue(key) :
        key == H3AcceleratedCheckpoints.Compact && H3AcceleratedCheckpoints.IsBeta7File(settings?.TenErosCompactModel)
            ? H3AcceleratedCheckpoints.Beta7Issue : null;

    // Beta7 used to be the implicit Compact selection. Never reinterpret a captured Euler run as Hybrid LCM.
    internal static string? UnavailableIssue(VideoSnapshot snapshot)
    {
        var key = Key(snapshot.Shot);
        if (key == H3AcceleratedCheckpoints.Compact &&
            (snapshot.Sampling?.Profile == "h3-10eros-compact-v1" || H3AcceleratedCheckpoints.IsBeta7File(snapshot.Settings.Model) ||
             snapshot.Preset?.Inputs is { ValueKind: JsonValueKind.Object } inputs && inputs.TryGetProperty("model", out var model) &&
             model.ValueKind == JsonValueKind.String && H3AcceleratedCheckpoints.IsBeta7File(model.GetString())))
            return H3AcceleratedCheckpoints.Beta7Issue;
        return UnavailableIssue(key, snapshot.Settings);
    }
    internal static void RequireAvailable(VideoSnapshot snapshot)
    {
        if (UnavailableIssue(snapshot) is { } issue) throw new WorkspaceStoreException(issue);
    }
    public static IEnumerable<string> Choices(string current) => Retired(current) ? Offered.Append(current) : Offered;
    public static string ChoiceLabel(string key) => Label(key) + (Retired(key) ? " · Retired" : "");
    public const string LarryCheckpoint = "minimax_h3_turbo_v4_step600_ema.safetensors";
    public static string Key(Shot shot) => shot.GenerationPreset ?? (shot.Turbo ? shot.TurboSteps == 8 ? "turbo8" : "turbo4" : "standard");
    public static bool RequiresPresetProfile(string key) => key is "larry" or Beta or EulerBeta || Retired(key) && key != "turbo8" || OwnModel(key);
    public static bool UsesTurboLora(string key) => key == "turbo4";
    public static string Label(string key) => key switch
    {
        "standard" => "Standard · 20 steps", Beta => "Beta · 20 steps", EulerBeta => "Euler beta · 20 steps",
        _ when H3EulerAdapter.Find(key) is { } adapter => adapter.Label,
        H3AcceleratedCheckpoints.Orthfix => "ErosMax Orthfix · 8 steps",
        H3AcceleratedCheckpoints.Compact => "10Eros Compact · 8 steps",
        "smd4" => "SMD Ref2VA · 4 steps",
        H3PikaFlexRecipe.Key => "Pika H3 Flex · 6 steps",
        H3AcceleratedCheckpoints.Fast => "FastH3 Omni · 8 steps",
        "ptd-refasym6" => "PTD + RefAsymOPD · 6 steps",
        "larry" => "Larry · 6 steps", "pdd" => "PDD · 8 steps", "spectrum" => "Spectrum · Standard 20 steps",
        "turbo4" => "Turbo · 4 steps", TurboLight => "Turbo · 4 steps · 0.75", "turbo8" => "Turbo · 8 steps",
        H3HyperFlow.Key => "HyperFlow · 8 steps", _ => "Unknown preset"
    };
    // The file a preset runs on: its own selection, or the model chosen in Video models.
    public static string Model(string key, H3Settings settings) => key switch
    {
        _ when H3AcceleratedCheckpoints.Full(key) => H3AcceleratedCheckpoints.Model(settings, key),
        _ when H3EulerAdapter.Find(key) is { } adapter => adapter.Model(settings),
        H3PikaFlexRecipe.Key => H3PikaFlexRecipe.Model(settings),
        _ => settings.Model
    };
    public static bool OwnModel(string key) => H3EulerAdapter.Find(key) is not null || H3AcceleratedCheckpoints.Full(key) || key == H3PikaFlexRecipe.Key;
    public static string Help(string key) => About(key) + (key is H3AcceleratedCheckpoints.Compact or H3AcceleratedCheckpoints.Orthfix ? " Use as motion reference for a fresh Standard final." : "");
    // What each preset is, as fact, whichever workflow runs it.
    public static string About(string key) => Retired(key) ? RemovedIssue(key) : key switch
    {
        _ when H3EulerAdapter.Find(key) is { } adapter => adapter.Description,
        H3AcceleratedCheckpoints.Orthfix => "ErosMax v1 Ref2VA Orthfix with embedded Turbo. One LCM/simple pass with Comfy Kitchen and SLA from 20% through the end.",
        H3AcceleratedCheckpoints.Compact => "ErosMax v1 Hybrid Compact with embedded eight-step Turbo and LCM sampling.",
        H3PikaFlexRecipe.Key => "Pika's H3 Flex Ref2VA LoRA, distilled from a 50-step generator to six steps, at strength 1 on its separately selected official pruned INT8 base. Uses lcm and the fixed sigmas from ComfyUI's template.",
        H3AcceleratedCheckpoints.Fast => "A complete OmniRef checkpoint with eight Euler/simple steps, shifts 12/3 and native VSA at 10%.",
        Beta => "Standard with the beta scheduler.",
        EulerBeta => "Standard with the Euler sampler and the beta scheduler.",
        "larry" => "Six steps with Larry's Turbo LoRA and its own sampler.",
        "turbo4" => "Four steps with the LightX2V Ref2V Turbo 4-step LoRA at strength 1.",
        _ => "The original 20-step recipe."
    };
    // Which Ref2VA models each preset is known to work with, and where that knowledge comes from.
    public static IReadOnlyList<string> WorksWith(string key)
    {
        const string trained = "Trained on the official Ref2VA weights. Finetunes such as Singularity run it outside what it was trained on.";
        return key switch
        {
            _ when H3EulerAdapter.Find(key) is { } adapter => [$"Use the official pruned INT8 Ref2VA base and the {adapter.Label} adapter at strength 1. Do not stack acceleration LoRAs."],
            H3AcceleratedCheckpoints.Orthfix => ["Select the Ref2VA Orthfix Compact or HQ checkpoint. Each includes its own acceleration."],
            H3AcceleratedCheckpoints.Compact => ["The published ErosMax v1 Hybrid Compact mixed W4/W6/INT8 checkpoint, with native ComfyUI quantization support. Select the Compact checkpoint here for this preset."],
            H3PikaFlexRecipe.Key => ["The official pruned INT8 Ref2VA base and the Pika H3 Flex Ref2VA LoRA, as in ComfyUI's Pika H3 Flex template. Don't stack a Turbo or Lightning LoRA on it.",
                "Shared encoder and VAEs remain configured explicitly; the template uses the NVFP4-AWQ text encoder."],
            H3AcceleratedCheckpoints.Fast => ["The native ComfyUI OmniRef INT8 ConvRot checkpoint, with VSA attention. T2V/FL2VA FastH3 checkpoints use a different workflow."],
            "standard" or Beta or EulerBeta => ["Any Ref2VA model. It uses only ComfyUI's built-in nodes."],
            "turbo4" => [trained, "The Singularity author recommends it with Singularity."],
            "larry" => ["Its loader is built for pruned models, such as the official pruned files and Singularity."],
            _ => []
        };
    }
    // The recipe as short badges, explained on hover. The step count is already in the label.
    public static IReadOnlyList<H3Badge> Recipe(string key)
    {
        if (Retired(key)) return [];
        static H3Badge Sampler(string name) => new(name, "The ComfyUI sampler.");
        static H3Badge Scheduler(string name) => new(name, "The scheduler, which spaces the noise levels across the steps.");
        return key switch
        {
            _ when H3EulerAdapter.Find(key) is not null => [Sampler("euler"), Scheduler("simple"), new("strength 1", "Single acceleration adapter with video/audio shifts 12/3.")],
            H3AcceleratedCheckpoints.Orthfix => [Sampler("lcm"), Scheduler("simple"), new("Complete checkpoint", "Embedded Turbo."), new("CK + SLA 13%", "Comfy Kitchen, 13% keep from 20% to 100%, no dense block exclusions.")],
            H3AcceleratedCheckpoints.Compact => [Sampler(H3AcceleratedCheckpoints.CompactSampling().Sampler), Scheduler("simple"), new("Complete checkpoint", "Embedded Turbo; no extra acceleration adapter."), new("CK + VSA 10%", "Companion attention recipe; dense blocks 0,1 and exact conditioning/audio rows.")],
            H3AcceleratedCheckpoints.Fast => [Sampler("euler"), Scheduler("simple"), new("Complete checkpoint", "No additional acceleration adapter."), new("VSA 10%", "Native OmniRef attention recipe.")],
            Beta => [Sampler("res_multistep"), Scheduler("beta")],
            EulerBeta => [Sampler("euler"), Scheduler("beta")],
            "larry" => [new("Turbo sampler", "Larry's own sampler node."), Scheduler("simple")],
            H3PikaFlexRecipe.Key => [Sampler("lcm"), new("fixed sigmas", H3PikaFlexRecipe.Sigmas), new("strength 1", "Pika H3 Flex Ref2VA LoRA on the official pruned INT8 base.")],
            "turbo4" => [Sampler("res_multistep"), Scheduler("simple")],
            _ => [Sampler("res_multistep"), Scheduler("simple")]
        };
    }
    public static string? Checkpoint(string key, H3Settings s) => key switch
    {
        _ when H3EulerAdapter.Find(key) is { } adapter => adapter.Adapter(s),
        H3PikaFlexRecipe.Key => H3PikaFlexRecipe.Adapter(s),
        "larry" => s.LarryLora ?? LarryCheckpoint,
        "turbo4" => s.TurboLora, _ => null
    };
    public const string LarryNode = "MiniMaxH3TurboLoRA";
    public static Dictionary<string, object> Inputs(string key, H3Settings settings) => key switch
    {
        _ when H3EulerAdapter.Find(key) is { } adapter => adapter.Inputs(settings),
        H3AcceleratedCheckpoints.Orthfix => H3AcceleratedCheckpoints.OrthfixInputs(settings),
        H3AcceleratedCheckpoints.Compact => H3AcceleratedCheckpoints.Inputs(settings),
        H3AcceleratedCheckpoints.Fast => H3AcceleratedCheckpoints.FastInputs(settings),
        H3PikaFlexRecipe.Key => H3PikaFlexRecipe.Inputs(settings),
        // Native nodes only; captured so a queued request cannot pick up a changed recipe.
        Beta => new() { ["sampler"] = "res_multistep", ["scheduler"] = "beta", ["steps"] = 20 },
        EulerBeta => new() { ["sampler"] = "euler", ["scheduler"] = "beta", ["steps"] = 20 },
        "larry" => new() { ["lora_name"] = Checkpoint(key, settings)!, ["strength"] = 1.0, ["low_vram"] = false },
        _ => new()
    };
    public static H3PresetProfile Capture(Shot shot, H3Settings settings) => Profile(shot, settings, historical: false);
    private static H3PresetProfile Profile(Shot shot, H3Settings settings, bool historical)
    {
        var key = Key(shot);
        if (!Keys.Contains(key)) throw new WorkspaceStoreException("Choose a supported generation preset.");
        if (UnavailableIssue(key, settings) is { } unavailable) throw new WorkspaceStoreException(unavailable);
        H3EulerAdapter.Find(key)?.CheckFiles(settings);
        if (!historical && !OwnModel(key) && H3AcceleratedCheckpoints.IsBakedFile(settings.Model))
            throw new WorkspaceStoreException("Use a validated preset for this checkpoint's embedded acceleration recipe, or select ordinary H3 weights for Standard.");
        return new("h3-presets-v1", key, Checkpoint(key, settings), JsonSerializer.SerializeToElement(Inputs(key, settings)));
    }
    public static H3PerformancePreferences NewPerformance(H3Settings settings) => new()
    { Attention = settings.Performance.Attention, SolAttention = false, ArchiveCompression = H3ArchiveCompression.Fast };
    public static void Validate(VideoSnapshot snapshot)
    {
        if (snapshot.Preset is null)
        {
            if (RequiresPresetProfile(Key(snapshot.Shot)) || snapshot.OutputPolicy is not null)
                throw new WorkspaceStoreException("This video request is missing its captured preset.");
            return;
        }
        // Retired workflows are stored as metadata. Only current recipes can be reconstructed.
        var expected = UnavailableIssue(snapshot) is null ? Profile(snapshot.Shot, snapshot.Settings, historical: true) : null;
        var actual = snapshot.Preset;
        if (actual.Version != "h3-presets-v1" || actual.Key != Key(snapshot.Shot) || actual.Inputs.ValueKind != JsonValueKind.Object ||
            expected is not null && (actual.Checkpoint != expected.Checkpoint || !JsonElement.DeepEquals(actual.Inputs, expected.Inputs)) ||
            snapshot.OutputPolicy is null ||
            snapshot.OutputPolicy.SaveLosslessFrames != snapshot.Shot.SaveLosslessFrames ||
            snapshot.OutputPolicy.KeptFrames is { } kept && (snapshot.OutputPolicy.SaveLosslessFrames || kept.Count is < 1 or > H3OutputPolicy.MaximumKeptFrames ||
                kept.Any(f => f < 0 || f >= snapshot.FrameCount) || !kept.SequenceEqual(kept.Distinct().Order())) ||
            snapshot.Performance != H3Performance.Capture(NewPerformance(snapshot.Settings)))
            throw new WorkspaceStoreException("The captured video preset or output policy is invalid. Start a new batch.");
    }
    public const string LatentsIssue = "Update ComfyUI to save latents. It needs the stock LTXVSeparateAVLatent and SaveLatent nodes.";
    public static string? Issue(H3Configuration c, Shot shot)
    {
        var key = Key(shot);
        if (Retired(key)) return RemovedIssue(key);
        var setup = c.Presets.FirstOrDefault(p => p.Key == key);
        var issue = setup?.Issue ?? (setup is not null ? null : key switch {
            "standard" => c.StandardReady ? null : c.Message,
            "turbo4" => c.TurboReady ? null : c.TurboIssue ?? c.Message,
            _ => "Refresh Video models to check this preset." });
        return (H3AcceleratedCheckpoints.Full(key) ? null : c.AttentionIssue) ?? issue ?? (shot.SaveLosslessFrames ? c.ArchiveIssue ?? c.Performance.FastArchiveIssue : null)
            ?? (shot.SaveLatents && !shot.UpscalePreview && !c.PackageCaptureReady ? LatentsIssue : null)
            ?? (shot.UpscalePreview ? c.PreviewUpscaling.Issue ?? (c.PreviewUpscaling.Implementation is null ? "Refresh preview upscaling setup." : null) : null);
    }
    public static void CheckSubmission(VideoSnapshot s, H3Configuration c)
    {
        RequireAvailable(s);
        Validate(s);
        string? issue;
        if (s.Preset is not null) issue = Issue(c, s.Shot);
        else issue = c.SelectedPerformanceIssue ?? c.ArchiveIssue ?? (s.Shot.Turbo
            ? c.TurboReady ? null : c.TurboIssue ?? c.Message
            : c.StandardReady ? null : c.Message);
        if (issue is not null) throw new WorkspaceStoreException(issue);
    }
    public static IReadOnlyList<H3PresetSetup> Inspect(JsonElement root, H3Settings settings, string? baseIssue, string? standard, string? turbo4, string? sharedIssue)
    {
        return Offered.Select(key => {
            if (H3AcceleratedCheckpoints.Full(key)) return H3AcceleratedCheckpoints.Inspect(root, settings, sharedIssue, key);
            if (H3EulerAdapter.Find(key) is { } adapter) return adapter.Inspect(root, settings, sharedIssue);
            if (key == H3PikaFlexRecipe.Key) return H3PikaFlexRecipe.Inspect(root, settings, sharedIssue);
            if (key is Beta or EulerBeta)
            {
                var sampler = key == Beta ? "res_multistep" : "euler";
                return new H3PresetSetup(key, baseIssue ??
                    (!ComfyH3Video.Options(root, "KSamplerSelect", "sampler_name").Contains(sampler) ? $"Update ComfyUI: missing {sampler} sampler." : null) ??
                    (!ComfyH3Video.Options(root, "BasicScheduler", "scheduler").Contains("beta") ? "Update ComfyUI: missing beta scheduler." : null), []);
            }
            var files = key switch {
                "larry" => ComfyH3Video.Options(root, LarryNode, "lora_name"),
                "turbo4" => ComfyH3Video.Options(root, "LoraLoaderModelOnly", "lora_name"), _ => [] };
            var issue = key switch { "standard" => standard, "turbo4" => turbo4, _ => baseIssue };
            if (key == "larry")
            {
                var values = Inputs(key, settings); values["model"] = new object[] { "1", 0 };
                issue ??= ContractIssue(root, LarryNode, values, ["MODEL"]);
                issue ??= ContractIssue(root, "MiniMaxH3TurboSampler", new(), ["SAMPLER"]);
            }
            return new H3PresetSetup(key, issue, files);
        }).ToArray();
    }
    internal static string? ContractIssue(JsonElement root, string node, Dictionary<string, object> values, string[] outputs)
    {
        string Error(string field) => $"{node}: missing or unsupported {field}. Install the supported package, restart ComfyUI, and refresh.";
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(node, out var schema) || schema.ValueKind != JsonValueKind.Object || !schema.TryGetProperty("output", out var ports) || ports.ValueKind != JsonValueKind.Array ||
            !ports.EnumerateArray().Select(p => p.ValueKind == JsonValueKind.String ? p.GetString() : null).SequenceEqual(outputs)) return Error("outputs");
        if (schema.TryGetProperty("output_is_list", out var lists) && (lists.ValueKind != JsonValueKind.Array || lists.GetArrayLength() != outputs.Length ||
            lists.EnumerateArray().Any(v => v.ValueKind != JsonValueKind.False))) return Error("list outputs");
        if (!schema.TryGetProperty("input", out var input) || input.ValueKind != JsonValueKind.Object) return Error("inputs");
        if (input.TryGetProperty("required", out var required) && (required.ValueKind != JsonValueKind.Object ||
            required.EnumerateObject().Any(p => !values.ContainsKey(p.Name)))) return Error("required inputs");
        foreach (var (field, value) in values)
        {
            var contract = ComfyH3Video.Input(root, node, field);
            if (contract.ValueKind != JsonValueKind.Array || contract.GetArrayLength() == 0) return Error(field);
            var options = ComfyH3Video.Options(root, node, field);
            if (options.Length > 0) { if (value is not string text || !options.Contains(text)) return Error(field + " selection"); continue; }
            var type = contract[0].ValueKind == JsonValueKind.String ? contract[0].GetString() : null;
            if (value is object[]) { if (type != "MODEL") return Error(field); }
            else if (value is bool) { if (type != "BOOLEAN") return Error(field); }
            else if (value is string) { if (type != "STRING") return Error(field + " selection"); }
            else
            {
                if (type != (value is int ? "INT" : "FLOAT") || contract.GetArrayLength() < 2) return Error(field);
                var bounds = contract[1]; var number = Convert.ToDouble(value);
                if (bounds.ValueKind != JsonValueKind.Object || !bounds.TryGetProperty("min", out var min) || !bounds.TryGetProperty("max", out var max) ||
                    min.ValueKind != JsonValueKind.Number || max.ValueKind != JsonValueKind.Number ||
                    !min.TryGetDouble(out var lo) || !max.TryGetDouble(out var hi) || number < lo || number > hi) return Error(field + " range");
            }
        }
        return null;
    }
}
