using System.Text.Json;
using lumibelle.Models;
using lumibelle.Services.Story;

namespace lumibelle.Services.Shots;

// Native model-only adapters using the same pruned base and shifted Euler/simple schedule.
internal sealed record H3EulerAdapter(string Key, string Name, int Steps, string File, string Hash, long Bytes,
    string Source, string Description, Func<H3Settings, H3AdapterFiles?> Read, Action<H3Settings, H3AdapterFiles> Write)
{
    public const string Fusion4 = "fusion-lite4", Fusion8 = "fusion-lite8", Pdmd4 = "pdmd4";
    private const long BaseBytes = 20970379616L;
    public const string ShiftNode = "preset-shift";
    private const string FusionSource = "lightx2v/Minimax-H3-Turbo-Fusion/blob/660ce29d8082a504bc14bf6b7299e60441c05633/pruned/";
    private const string FusionDescription = "LightX2V Ref2VA Turbo Fusion v1.0 Lite r32 combines LightX2V, Pika Flex and Larry in one pruned ComfyUI adapter.";
    public static readonly H3EulerAdapter[] All = [
        new(Fusion4, "Turbo Fusion Lite", 4, "minimax_h3_ref2v_turbo_fusion_4step_v1.0_lite_r32_pruned_comfyui.safetensors",
            "FC088567BA9452137A3D91007B92AA2E045BFE79325F881F8DA50D74A620DF81", 818925468,
            FusionSource, FusionDescription, s => s.Fusion4, (s, v) => s.Fusion4 = v),
        new(Fusion8, "Turbo Fusion Lite", 8, "minimax_h3_ref2v_turbo_fusion_8step_v1.0_lite_r32_pruned_comfyui.safetensors",
            "425D1C1C105EFFDB04C360A235710D36E6CF0680B51D40C132D48F8AD422EF72", 818925468,
            FusionSource, FusionDescription, s => s.Fusion8, (s, v) => s.Fusion8 = v),
        new(Pdmd4, "pDMD v6", 4, "minimax_h3_pdmd_4nfe_comfyui_v6.safetensors",
            "D1D7C9F08782492EBCAA57F9F823899541EE04C48A298692A229683C4B3DD8A1", 1956194168,
            "Iwannapose/minimax_h3_pdmd_4nfe_comfyui/blob/ae6ab62d28754b9ce052798b92d9567161568f28/",
            "The v6 ComfyUI conversion of pDMD. The authors trained it on FL2VA. Check reference fidelity on your Ref2VA shots.",
            s => s.Pdmd4, (s, v) => s.Pdmd4 = v)
    ];
    public static H3EulerAdapter? Find(string key) => All.FirstOrDefault(a => a.Key == key);
    public static H3EulerAdapter? ForRequirement(H3Requirement r) => All.FirstOrDefault(a => r.Id == a.Base.Id || r.Id == a.Lora.Id);
    public H3Requirement Base { get; } = new(Key + "-base", H3RequirementKind.File, $"{Name} {Steps}-step pruned INT8 Ref2VA base", "models/diffusion_models", [
        new(H3Ref2VaBase.BaseFile, "https://huggingface.co/Comfy-Org/MiniMax-H3/blob/4b53a35191437de05370da548e59aeabe2a5a09a/diffusion_models/" + H3Ref2VaBase.BaseFile)
            { Size = "20.97 GB", Format = "int8" }]);
    public H3Requirement Lora { get; } = new(Key + "-adapter", H3RequirementKind.File, $"{Name} {Steps}-step adapter", "models/loras", [
        new(File, "https://huggingface.co/" + Source + File, "Use only the matching adapter at strength 1.")
            { Size = FormattableString.Invariant($"{Bytes / 1e9:0.00} GB"), Format = "bf16" }]);
    public string Label => $"{Name} · {Steps} steps";
    public string Model(H3Settings s) => Read(s)?.Model ?? H3Ref2VaBase.BaseFile;
    public string Adapter(H3Settings s) => Read(s)?.Lora ?? File;
    public bool Matches(string file) => Path.GetFileName(file.Replace('\\', '/')).Equals(File, StringComparison.OrdinalIgnoreCase);
    public H3Sampling Sampling(H3Settings s) => new($"h3-{Key}-v1", Steps, "euler", "simple", 12, 3, Adapter(s), 1);
    public Dictionary<string, object> Inputs(H3Settings s) => new() {
        ["kind"] = "adapter", ["model"] = Model(s), ["base_sha256"] = H3Ref2VaBase.BaseHash,
        ["lora_name"] = Adapter(s), ["adapter_sha256"] = Hash, ["strength_model"] = 1.0,
        ["sampler"] = "euler", ["scheduler"] = "simple", ["steps"] = Steps, ["shift_video"] = 12.0, ["shift_audio"] = 3.0,
        ["guider"] = "BasicGuider", ["additional_acceleration_adapter"] = false
    };
    private Dictionary<string, object> Loader(string model, H3Settings s) => new() {
        ["model"] = new object[] { model, 0 }, ["lora_name"] = Adapter(s), ["strength_model"] = 1.0
    };
    private static Dictionary<string, object> Shift(string model) => new() {
        ["model"] = new object[] { model, 0 }, ["shift_video"] = 12.0, ["shift_audio"] = 3.0
    };
    public void CheckFiles(H3Settings s, bool effective = false)
    {
        if ((effective && s.Model != Model(s)) || !H3Ref2VaBase.IsBase(Model(s)) || !Matches(Adapter(s)))
            throw new WorkspaceStoreException($"{Label} requires its selected pruned INT8 Ref2VA model and matching adapter.");
    }
    public string Apply(string model, H3Settings s, Action<string, string, object> node)
    {
        CheckFiles(s, effective: true);
        node("preset-adapter", "LoraLoaderModelOnly", Loader(model, s));
        node(ShiftNode, "MiniMaxH3SigmaShift", Shift("preset-adapter"));
        return ShiftNode;
    }
    public H3PresetSetup Inspect(JsonElement root, H3Settings s, string? issue)
    {
        var files = ComfyH3Video.Options(root, "LoraLoaderModelOnly", "lora_name").Where(Matches).ToArray();
        if (!H3Ref2VaBase.IsBase(Model(s)) || !ComfyH3Video.Options(root, "UNETLoader", "unet_name").Contains(Model(s)))
            issue ??= $"Select the official pruned INT8 Ref2VA base for {Label}.";
        if (!files.Contains(Adapter(s))) issue ??= $"Select the matching {Label} adapter.";
        issue ??= H3Presets.ContractIssue(root, "LoraLoaderModelOnly", Loader("1", s), ["MODEL"]);
        issue ??= H3Presets.ContractIssue(root, "MiniMaxH3SigmaShift", Shift("preset-adapter"), ["MODEL"]);
        if (!ComfyH3Video.Options(root, "KSamplerSelect", "sampler_name").Contains("euler") ||
            !ComfyH3Video.Options(root, "BasicScheduler", "scheduler").Contains("simple"))
            issue ??= "Update ComfyUI for Euler sampling with the simple schedule.";
        return new(Key, issue, files);
    }
    public static void ValidateIdentity(VideoSnapshot snapshot, H3GenerationRecipe recipe, bool active)
    {
        var selected = Find(H3Presets.Key(snapshot.Shot));
        var s = snapshot.Settings;
        selected?.CheckFiles(s, effective: true);
        if (!recipe.ProbeAvailable) return;
        foreach (var model in recipe.Models.Where(m => m.Category == "loras"))
            if (All.Any(a => a.Hash == model.Sha256) && (!active || selected is null || model.FileName != selected.Adapter(s)))
                throw new WorkspaceStoreException("Use the dedicated acceleration preset for this adapter.");
        if (selected is null) return;
        var adapter = recipe.Models.FirstOrDefault(m => m.Category == "loras" && m.FileName == selected.Adapter(s));
        var modelIdentity = recipe.Models.FirstOrDefault(m => m.Category == "diffusion_models");
        if (modelIdentity?.Sha256 != H3Ref2VaBase.BaseHash || modelIdentity.Bytes != BaseBytes ||
            active && (adapter?.Sha256 != selected.Hash || adapter.Bytes != selected.Bytes))
            throw new WorkspaceStoreException($"The model or adapter does not match the published weights for {selected.Label}.");
    }
}
