using System.Text.Json;
using System.Text.Json.Nodes;
using lumibelle.Models;
using lumibelle.Services.AI;
using lumibelle.Services.Shots;
using lumibelle.Services.Story;
using Lumibelle.Testing;

namespace Lumibelle.Tests;

public sealed partial class ShotTests
{
    private static JsonNode NativeAccelerationCatalog()
    {
        var root = PresetCatalog();
        var native = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures/h3-native-acceleration-contract.json")))!.AsObject();
        foreach (var pair in native) root[pair.Key] = pair.Value!.DeepClone();
        return root;
    }

    [Theory]
    [InlineData("fusion-lite4", 4, "minimax_h3_ref2v_turbo_fusion_4step_v1.0_lite_r32_pruned_comfyui.safetensors")]
    [InlineData("fusion-lite8", 8, "minimax_h3_ref2v_turbo_fusion_8step_v1.0_lite_r32_pruned_comfyui.safetensors")]
    [InlineData("pdmd4", 4, "minimax_h3_pdmd_4nfe_comfyui_v6.safetensors")]
    public async Task EulerAdaptersUseOnlyTheSelectedFilesAndFreezeTheRetry(string key, int steps, string file)
    {
        var draft = PresetSnapshot(key);
        var settings = draft.Settings;
        settings.Model = "ordinary.safetensors";
        settings.TenErosCompactModel = H3AcceleratedCheckpoints.CompactV1File;
        var needs = H3Requirements.ForPreset(key);
        Assert.Equal(file, H3Requirements.Selected(needs[1], settings));
        const string model = "models/" + H3Ref2VaBase.BaseFile;
        H3Requirements.Select(needs[0], settings, model);
        H3Requirements.Select(needs[1], settings, "h3/" + file);
        var saved = JsonSerializer.Deserialize<H3Settings>(JsonSerializer.Serialize(settings))!;
        Assert.Equal("ordinary.safetensors", saved.Model);
        Assert.Equal(settings.TenErosCompactModel, saved.TenErosCompactModel);
        Assert.Equal(model, H3Presets.Model(key, saved));
        Assert.Equal("h3/" + file, H3Presets.Checkpoint(key, saved));
        foreach (var other in H3EulerAdapter.All.Where(a => a.Key != key))
            Assert.Null(other.Read(saved));

        var snapshot = draft with { Settings = saved, Preset = H3Presets.Capture(draft.Shot, saved), Sampling = H3Policy.Sampling(draft.Shot, saved) };
        var job = await H3GenerationRecipes.StampAsync(new(2, Guid.NewGuid(), snapshot, []), new MockVideoGenerator(), TestContext.Current.CancellationToken);
        H3Requirements.Select(needs[1], saved, "wrong.safetensors");
        Assert.Equal("ordinary.safetensors", saved.Model);
        H3GenerationRecipes.Validate(job);
        H3Presets.Validate(job.Snapshot);
        Assert.Equal(model, job.Snapshot.Settings.Model);
        Assert.Equal("h3/" + file, Assert.Single(job.Recipe!.Models, x => x.Category == "loras").FileName);
        Assert.Equal(steps, H3Policy.Quality(snapshot.Shot));
        var graph = JsonSerializer.SerializeToElement(ComfyH3Video.BuildWorkflow(WithLoras(job.Snapshot), 42, "test", [])).GetProperty("prompt");
        JsonElement Inputs(string node) => graph.GetProperty(node).GetProperty("inputs");
        Assert.Equal(model, Inputs("1").GetProperty("unet_name").GetString());
        Assert.Equal("BasicGuider", graph.GetProperty("6").GetProperty("class_type").GetString());
        Assert.Equal("h3/" + file, Inputs("preset-adapter").GetProperty("lora_name").GetString());
        Assert.Equal(1, Inputs("preset-adapter").GetProperty("strength_model").GetDouble());
        Assert.Equal("preset-adapter", Inputs("preset-shift").GetProperty("model")[0].GetString());
        Assert.Equal(12, Inputs("preset-shift").GetProperty("shift_video").GetDouble());
        Assert.Equal(3, Inputs("preset-shift").GetProperty("shift_audio").GetDouble());
        Assert.Equal("preset-shift", Inputs("lora_1").GetProperty("model")[0].GetString());
        Assert.Equal("preset-shift", Inputs("9").GetProperty("model")[0].GetString());
        Assert.Equal("euler", Inputs("8").GetProperty("sampler_name").GetString());
        Assert.Equal("simple", Inputs("9").GetProperty("scheduler").GetString());
        Assert.Equal(steps, Inputs("9").GetProperty("steps").GetInt32());
        Assert.False(graph.TryGetProperty("16", out _));
        var changed = job.Snapshot with { Sampling = job.Snapshot.Sampling! with { Steps = 10 } };
        Assert.Throws<WorkspaceStoreException>(() => H3GenerationRecipes.Validate(job with { Snapshot = changed }));
        H3Requirements.Select(needs[1], job.Snapshot.Settings, file);
        Assert.Throws<WorkspaceStoreException>(() => H3GenerationRecipes.Validate(job));
        Assert.Throws<WorkspaceStoreException>(() => H3Presets.Validate(job.Snapshot));
    }

    [Theory]
    [InlineData("fusion-lite4")] [InlineData("fusion-lite8")] [InlineData("pdmd4")]
    public void DiscoveryRequiresTheMatchingAdapterBaseAndNativeNodes(string key)
    {
        var a = H3EulerAdapter.Find(key)!;
        var root = NativeAccelerationCatalog();
        var settings = new H3Settings { Model = "other.safetensors" };
        var file = "sub/" + a.File;
        var wrong = H3EulerAdapter.All.First(other => other.Key != key).File;
        var files = root["LoraLoaderModelOnly"]!["input"]!["required"]!["lora_name"]![0]!.AsArray();
        files.Add(wrong);
        H3PresetSetup Check() => a.Inspect(JsonSerializer.SerializeToElement(root), settings, null);
        Assert.NotNull(Check().Issue);
        files.Add(file);
        a.Write(settings, new(Lora: file));
        Assert.Null(Check().Issue);
        Assert.Equal([file], Check().Files);
        a.Write(settings, new("wrong.safetensors", file));
        Assert.NotNull(Check().Issue);
        a.Write(settings, new(Lora: wrong));
        Assert.NotNull(Check().Issue);
        Assert.Throws<WorkspaceStoreException>(() => H3Presets.Capture(PresetSnapshot(key).Shot, settings));
        a.Write(settings, new(Lora: file));
        root["MiniMaxH3SigmaShift"]!["output"] = new JsonArray("CLIP");
        Assert.Contains("MiniMaxH3SigmaShift", Check().Issue);
        Assert.NotNull(H3Policy.TurboFileIssue(file, a.Steps));
        var standard = PresetSnapshot("standard");
        var selection = VideoLora(file);
        standard.Shot.Loras = [selection];
        Assert.Throws<WorkspaceStoreException>(() => H3Loras.ValidateSnapshot(standard with {
            AppliedLoras = [new(selection.Reference, selection.Strength)] }));
    }

    [Theory]
    [InlineData(null, H3AcceleratedCheckpoints.OrthfixCompactHash)]
    [InlineData("eros/" + H3AcceleratedCheckpoints.OrthfixHqFile, H3AcceleratedCheckpoints.OrthfixHqHash)]
    public void OrthfixUsesSinglePassSlaAndRejectsHybridOrMissingDependencies(string? file, string hash)
    {
        const string key = H3AcceleratedCheckpoints.Orthfix;
        var draft = PresetSnapshot(key, attention: H3AttentionBackend.Sage);
        var settings = draft.Settings;
        settings.TenErosCompactModel = H3AcceleratedCheckpoints.CompactV1File;
        if (file is not null) H3Requirements.Select(H3Requirements.Orthfix, settings, file);
        var name = file ?? H3AcceleratedCheckpoints.OrthfixCompactFile;
        var snapshot = H3AcceleratedCheckpoints.Effective(draft with { Preset = H3Presets.Capture(draft.Shot, settings) });
        Assert.Equal(name, snapshot.Settings.Model);
        Assert.Equal(H3AcceleratedCheckpoints.CompactV1File, settings.TenErosCompactModel);
        Assert.Equal(hash, snapshot.Preset!.Inputs.GetProperty("checkpoint_sha256").GetString());
        var graph = JsonSerializer.SerializeToElement(ComfyH3Video.BuildWorkflow(snapshot, 42, "test", [])).GetProperty("prompt");
        JsonElement Inputs(string id) => graph.GetProperty(id).GetProperty("inputs");
        Assert.Single(graph.EnumerateObject(), n => n.Value.GetProperty("class_type").GetString() == "SamplerCustomAdvanced");
        Assert.DoesNotContain(graph.EnumerateObject(), n => n.Value.GetProperty("class_type").GetString() == "LoraLoaderModelOnly");
        Assert.Equal("orthfix-attention", Inputs("6").GetProperty("model")[0].GetString());
        Assert.Equal("comfy kitchen attention", Inputs("orthfix-attention").GetProperty("attention").GetString());
        var sparse = Inputs("orthfix-sla");
        Assert.Equal("sla", sparse.GetProperty("selection").GetString());
        Assert.Equal(13, sparse.GetProperty("selection.keep_percent").GetDouble());
        Assert.Equal(0.2, sparse.GetProperty("start_percent").GetDouble());
        Assert.Equal(1, sparse.GetProperty("end_percent").GetDouble());
        Assert.Equal("", sparse.GetProperty("dense_blocks").GetString());
        Assert.Equal("lcm", Inputs("8").GetProperty("sampler_name").GetString());
        Assert.Equal(8, Inputs("9").GetProperty("steps").GetInt32());
        Assert.Equal("simple", Inputs("9").GetProperty("scheduler").GetString());
        Assert.Equal("18", Inputs("9").GetProperty("model")[0].GetString());
        var root = NativeAccelerationCatalog();
        var models = root["UNETLoader"]!["input"]!["required"]!["unet_name"]![0]!.AsArray();
        models.Add(settings.TenErosCompactModel);
        H3PresetSetup Check() => H3AcceleratedCheckpoints.Inspect(JsonSerializer.SerializeToElement(root), settings, null, key);
        Assert.NotNull(Check().Issue);
        models.Add(name);
        Assert.Null(Check().Issue);
        Assert.Equal([name], Check().Files);
        root["BlockSparseAttention"]!["input"]!["required"]!["selection"]![1]!["options"] = new JsonArray();
        Assert.Contains("SLA", Check().Issue);
        settings.OrthfixModel = settings.TenErosCompactModel;
        Assert.Throws<WorkspaceStoreException>(() => H3Presets.Capture(draft.Shot, settings));
    }

    [Theory]
    [InlineData("fusion-lite4", null, 818925468L)]
    [InlineData("fusion-lite8", null, 818925468L)]
    [InlineData("pdmd4", null, 1956194168L)]
    [InlineData("erosmax-orthfix", H3AcceleratedCheckpoints.OrthfixCompactFile, 13993277561L)]
    [InlineData("erosmax-orthfix", H3AcceleratedCheckpoints.OrthfixHqFile, 17921431598L)]
    public void PinnedWeightsRejectSubstitutionEvenIfRecipeIsResealed(string key, string? model, long bytes)
    {
        var original = PresetSnapshot(key);
        original.Settings.OrthfixModel = model;
        var snapshot = H3AcceleratedCheckpoints.Effective(original with { Preset = H3Presets.Capture(original.Shot, original.Settings) });
        var job = new AiVideoJobRequest(2, Guid.NewGuid(), snapshot, []);
        var category = model is null ? "loras" : "diffusion_models";
        var hash = snapshot.Preset!.Inputs.GetProperty(model is null ? "adapter_sha256" : "checkpoint_sha256").GetString();
        void Validate(string? digest, long size, string baseHash = H3Ref2VaBase.BaseHash)
        {
            var models = H3GenerationRecipes.Models(job).Select(m => m.Category == category
                ? m with { Bytes = size, Sha256 = digest }
                : m with { Bytes = m.Category == "diffusion_models" ? 20970379616L : 10, Sha256 = m.Category == "diffusion_models" ? baseHash : new('A', 64) }).ToArray();
            var evidence = new H3RecipeEvidence(models, new(new Dictionary<string, string?>(), new Dictionary<string, string?>()));
            H3GenerationRecipes.Validate(job with { Recipe = H3GenerationRecipes.Capture(job, evidence) });
        }
        Validate(hash, bytes);
        Assert.Throws<WorkspaceStoreException>(() => Validate(new('B', 64), bytes));
        Assert.Throws<WorkspaceStoreException>(() => Validate(hash, bytes - 1));
        if (model is null) Assert.Throws<WorkspaceStoreException>(() => Validate(hash, bytes, new('C', 64)));
    }
}
