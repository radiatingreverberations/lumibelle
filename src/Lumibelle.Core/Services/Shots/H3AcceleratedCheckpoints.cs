using System.Text.Json;
using System.Text.Json.Nodes;
using lumibelle.Models;
using lumibelle.Services.Story;

namespace lumibelle.Services.Shots;

public static class H3AcceleratedCheckpoints
{
    public const string Compact = "10eros-compact";
    public const string Beta7File = "10Eros_Max_h3_8stepTURBO_beta7_activation_learned_compact_w4w6int8_14.65gb.safetensors";
    public const string Beta7Hash = "64BF10E2EF650C2484C60A0EB3BC495BBA707AADC50281361AD0DD8BBA7C7B1E";
    public const string CompactV1File = "10Eros_Max_8stepTurbo_v1.0_hybrid_activation_learned_compact_w4w6int8_14.50gb.safetensors";
    public const string CompactV1Hash = "569F4337F6101B909C5FCF96EFB207464A862A540394CFF2723534CAEA4C73ED";
    public const string Fast = "fasth3-omni";
    public const string FastFile = "fasth3_omniref_8step_pruned_int8_convrot.safetensors";
    public const string FastHash = "851B2DC9670ED864B7F1E951AC9DA047D83B1C04DED9BFCC1A9E5BBA0EE33F80";
    public const string Orthfix = "erosmax-orthfix";
    public const string OrthfixCompactFile = "10Eros_Max_8stepTurbo_v1.0_ref2va_orthfix_activation_learned_Compact.safetensors";
    public const string OrthfixCompactHash = "5D74A8411059593A49F5EAC72F4913AA8F1617322D01A8A22440715267CF0A93";
    public const string OrthfixHqFile = "10Eros_Max_8stepTurbo_v1.0_ref2va_orthfix_activation_learned_HQ.safetensors";
    public const string OrthfixHqHash = "AE7DF01A3815DF1FEEE23F4F3C70F786D3C0B564F12BF8A7D109831A38CA5FC8";
    public static bool Full(string key) => key is Compact or Fast or Orthfix;
    public static string Model(H3Settings settings, string key = Compact) => key switch {
        Fast => settings.FastH3Model ?? FastFile, Orthfix => settings.OrthfixModel ?? OrthfixCompactFile,
        _ => settings.TenErosCompactModel ?? CompactV1File
    };
    public const string Beta7Issue = "Beta7 Compact was removed. Select ErosMax v1 Hybrid Compact in Video models or choose Orthfix to generate a new take.";
    // Image jobs and pending motion-reference batches have no sampling profile to disambiguate old defaults.
    internal static H3Settings PinCompact(string key, H3Settings settings) =>
        key == Compact ? settings with { TenErosCompactModel = Model(settings) } : settings;

    internal static string? CapturedSettingsIssue(string key, H3Settings settings) =>
        key == Compact && settings.TenErosCompactModel is null ? Beta7Issue : H3Presets.UnavailableIssue(key, settings);

    public static bool IsCompactFile(string file) => Path.GetFileName(file.Replace('\\', '/')).Equals(CompactV1File, StringComparison.OrdinalIgnoreCase);
    public static bool IsBeta7File(string? file) => string.Equals(Path.GetFileName(file?.Replace('\\', '/')), Beta7File, StringComparison.OrdinalIgnoreCase);
    internal static H3Sampling CompactSampling() => new("h3-erosmax-v1-compact-lcm-v1", 8, "lcm", "simple", 12, 3, null, 0);
    public static bool IsFastFile(string file) => Path.GetFileName(file.Replace('\\', '/')).Equals(FastFile, StringComparison.OrdinalIgnoreCase);
    private static (string Hash, long Bytes)? OrthfixIdentity(string file)
    {
        var name = Path.GetFileName(file.Replace('\\', '/'));
        if (name.Equals(OrthfixCompactFile, StringComparison.OrdinalIgnoreCase)) return (OrthfixCompactHash, 13993277561L);
        if (name.Equals(OrthfixHqFile, StringComparison.OrdinalIgnoreCase)) return (OrthfixHqHash, 17921431598L);
        return null;
    }
    internal static bool Matches(string file, string key) => key switch {
        Fast => IsFastFile(file), Orthfix => OrthfixIdentity(file) is not null, Compact => IsCompactFile(file), _ => false
    };
    public static bool IsBakedFile(string file)
    {
        var name = Path.GetFileName(file.Replace('\\', '/'));
        return IsCompactFile(file) || name.Contains("10eros", StringComparison.OrdinalIgnoreCase) && name.Contains("8stepTURBO", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("fasth3", StringComparison.OrdinalIgnoreCase) && name.Contains("omniref", StringComparison.OrdinalIgnoreCase);
    }
    public static bool Baked(VideoSnapshot snapshot) => Full(H3Presets.Key(snapshot.Shot)) || IsBakedFile(snapshot.Settings.Model);
    public const string RefinementIssue = "Use as motion reference to generate a fresh Standard final. Standard partial-denoise refinement is unavailable for this accelerated checkpoint.";
    public const string ExtensionIssue = "Extending continues a Standard generation. Use as motion reference to make a Standard final of this take first, then extend that.";
    public static VideoSnapshot Effective(VideoSnapshot snapshot)
        => Full(H3Presets.Key(snapshot.Shot)) ? snapshot with { Settings = snapshot.Settings with { Model = Model(snapshot.Settings, H3Presets.Key(snapshot.Shot)) } } : snapshot;
    public static Dictionary<string, object> FastInputs(H3Settings settings)
    {
        var inputs = Inputs(Model(settings, Fast), FastHash, "euler", "Native ComfyUI OmniRef INT8 ConvRot checkpoint, VSA keep 10%, shifts 12/3. T2V/FL2VA FastH3 checkpoints are incompatible.", Fast);
        inputs.Remove("embedded_turbo"); inputs["distillation"] = "FastH3 OmniRef";
        return inputs;
    }
    public static Dictionary<string, object> Inputs(H3Settings settings)
    {
        var model = Model(settings);
        return Inputs(model, CompactV1Hash, "lcm",
            "Native W4/W6/INT8 support; ErosMax v1 Compact. Uses the published workflow's first-pass sampling and attention settings.");
    }
    internal static Dictionary<string, object> OrthfixInputs(H3Settings settings)
    {
        var file = Model(settings, Orthfix);
        var identity = OrthfixIdentity(file) ?? throw new WorkspaceStoreException("Select the Ref2VA Orthfix Compact or HQ checkpoint.");
        return Inputs(file, identity.Hash, "lcm", "ErosMax v1 Ref2VA Orthfix, first pass only.", Orthfix);
    }
    private static Dictionary<string, object> Inputs(string model, string hash, string sampler, string compatibility, string key = Compact)
    {
        Dictionary<string, object> inputs = new() {
            ["kind"] = "complete-checkpoint", ["model"] = model, ["checkpoint_sha256"] = hash,
            ["embedded_turbo"] = true, ["additional_acceleration_adapter"] = false,
            ["steps"] = 8, ["sampler"] = sampler, ["scheduler"] = "simple", ["shift_video"] = 12.0, ["shift_audio"] = 3.0,
            ["attention"] = "comfy kitchen attention"
        };
        foreach (var (name, value) in SparseInputs(key)) inputs.Add(name, value);
        inputs["compatibility"] = compatibility;
        return inputs;
    }
    private static string Selection(string key) => key == Orthfix ? "sla" : "vsa";
    private static Dictionary<string, object> SparseInputs(string key) => new() {
        ["selection"] = Selection(key), ["selection.keep_percent"] = key == Orthfix ? 13.0 : 10.0,
        ["start_percent"] = key == Orthfix ? 0.2 : 0.0, ["end_percent"] = 1.0,
        ["dense_blocks"] = key == Compact ? "0,1" : "", ["min_tokens"] = 12288,
        ["extra_tokens"] = 256, ["sink_conditioning"] = "exact_kv_and_rows", ["verbose"] = false
    };
    public static string Apply(string model, Action<string, string, object> node, string key = Compact)
    {
        var prefix = key switch { Fast => "fasth3", Orthfix => "orthfix", _ => "compact" };
        var sparseId = prefix + "-" + Selection(key);
        node("18", "MiniMaxH3SigmaShift", new { model = new object[] { model, 0 }, shift_video = 12.0, shift_audio = 3.0 });
        var sparse = SparseInputs(key);
        sparse["model"] = new object[] { "18", 0 };
        node(sparseId, "BlockSparseAttention", sparse);
        node(prefix + "-attention", "ModelAttentionBackend", new { model = new object[] { sparseId, 0 }, attention = "comfy kitchen attention" });
        return prefix + "-attention";
    }
    public static H3PresetSetup Inspect(JsonElement root, H3Settings settings, string? baseIssue, string key = Compact)
    {
        var files = ComfyH3Video.Options(root, "UNETLoader", "unet_name").Where(f => Matches(f, key)).ToArray();
        var model = Model(settings, key);
        var issue = H3Presets.UnavailableIssue(key, settings) ?? baseIssue ?? (!Matches(model, key) || !files.Contains(model) ? "Select the installed checkpoint listed for this preset." : null);
        issue ??= H3Presets.ContractIssue(root, "MiniMaxH3SigmaShift", new() { ["model"] = new object[] { "1", 0 }, ["shift_video"] = 12.0, ["shift_audio"] = 3.0 }, ["MODEL"]);
        issue ??= H3Presets.ContractIssue(root, "ModelAttentionBackend", new() { ["model"] = new object[] { "1", 0 }, ["attention"] = "comfy kitchen attention" }, ["MODEL"]);
        issue ??= SparseContractIssue(root, key);
        var sampler = key switch { Fast => "euler", Orthfix => "lcm", _ => CompactSampling().Sampler };
        if (issue is null && key == Orthfix && !ComfyH3Video.Options(root, "BasicScheduler", "scheduler").Contains("simple"))
            issue = "Update ComfyUI for the simple schedule.";
        if (issue is null && !ComfyH3Video.Options(root, "KSamplerSelect", "sampler_name").Contains(sampler))
            issue = sampler == "lcm" ? "Update ComfyUI for LCM sampling." : "Update ComfyUI for Euler sampling.";
        return new(key, issue, files);
    }
    private static string? SparseContractIssue(JsonElement root, string key)
    {
        var method = Selection(key);
        var option = ComfyH3Video.DynamicOption(ComfyH3Video.Input(root, "BlockSparseAttention", "selection"), method);
        if (option.ValueKind != JsonValueKind.Object || !option.TryGetProperty("inputs", out var nested) || !nested.TryGetProperty("required", out var fields))
            return $"Update ComfyUI for native {method.ToUpperInvariant()} attention, then refresh Video models.";
        // Flatten the selected dynamic branch exactly as the submitted API graph does.
        var normalized = new JsonObject { ["BlockSparseAttention"] = JsonNode.Parse(root.GetProperty("BlockSparseAttention").GetRawText()) };
        var required = normalized["BlockSparseAttention"]!["input"]!["required"]!.AsObject();
        required["selection"] = new JsonArray(new JsonArray(method));
        foreach (var field in fields.EnumerateObject()) required["selection." + field.Name] = JsonNode.Parse(field.Value.GetRawText());
        var values = SparseInputs(key);
        values["model"] = new object[] { "18", 0 };
        return H3Presets.ContractIssue(JsonSerializer.SerializeToElement(normalized), "BlockSparseAttention", values, ["MODEL"]);
    }
    public static void ValidateIdentity(VideoSnapshot snapshot, H3GenerationRecipe recipe)
    {
        var key = H3Presets.Key(snapshot.Shot);
        if (!Full(key)) {
            if (recipe.ProbeAvailable && recipe.Models.FirstOrDefault(m => m.Category == "diffusion_models")?.Sha256 is Beta7Hash or CompactV1Hash or FastHash or OrthfixCompactHash or OrthfixHqHash)
                throw new WorkspaceStoreException("This complete checkpoint has embedded acceleration. Choose its dedicated preset and capture its supported recipe.");
            return;
        }
        if (snapshot.Settings.Model != Model(snapshot.Settings, key) || !Matches(snapshot.Settings.Model, key))
            throw new WorkspaceStoreException("This preset must use its separately selected complete checkpoint.");
        if (!recipe.ProbeAvailable) return;
        var model = recipe.Models.FirstOrDefault(m => m.Category == "diffusion_models");
        if (OrthfixIdentity(snapshot.Settings.Model) is { } orthfix
            ? model?.Sha256 != orthfix.Hash || model.Bytes != orthfix.Bytes
            : model?.Sha256 != (key == Fast ? FastHash : CompactV1Hash))
            throw new WorkspaceStoreException("This file does not match the preset's published checkpoint. Select the listed weights and capture a new request.");
    }
}
