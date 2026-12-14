using lumibelle.Models;
using lumibelle.Services.Story;

namespace lumibelle.Services.Shots;

// What a generation preset adds to an H3 graph, shared by the video and image workflows.
// The settings' Model must already be the file the preset runs on: see H3Presets.Model.
internal static class H3PresetGraph
{
    private static object Link(string id, int port = 0) => new object[] { id, port };

    public static string Adapters(string key, H3Settings settings, H3Sampling sampling, string model, Action<string, string, object> node)
    {
        if (H3EulerAdapter.Find(key) is { } adapter) return adapter.Apply(model, settings, node);
        if (key == "turbo4") {
            if (sampling.Lora is { } file && H3Policy.TurboFileIssue(file, sampling.Steps) is { } issue)
                throw new WorkspaceStoreException(issue);
            node("16", "LoraLoaderModelOnly", new { model = Link("1"), lora_name = sampling.Lora, strength_model = sampling.LoraStrength });
            model = "16";
        }
        if (key == H3PikaFlexRecipe.Key) {
            if (!H3Ref2VaBase.IsBase(settings.Model)) throw new WorkspaceStoreException("Capture Pika H3 Flex's selected pruned INT8 base before submission.");
            model = H3PikaFlexRecipe.Apply(model, settings, node);
        }
        if (key == "larry")
        {
            var presetInputs = H3Presets.Inputs(key, settings); presetInputs["model"] = Link(model);
            node("51", H3Presets.LarryNode, presetInputs); model = "51";
        }
        return model;
    }

    public static void Sampler(string key, string samplerName, Action<string, string, object> node)
    {
        if (key == "larry") node("8", "MiniMaxH3TurboSampler", new { });
        else node("8", "KSamplerSelect", new { sampler_name = samplerName });
    }

    public static void Schedule(string key, H3Sampling sampling, string scheduleModel, Action<string, string, object> node)
    {
        if (H3EulerAdapter.Find(key) is not null) scheduleModel = H3EulerAdapter.ShiftNode;
        if (key == H3PikaFlexRecipe.Key) node("9", "ManualSigmas", new { sigmas = H3PikaFlexRecipe.Sigmas });
        else node("9", "BasicScheduler", new { model = Link(scheduleModel), scheduler = sampling.Scheduler, steps = sampling.Steps, denoise = 1.0 });
    }
}
