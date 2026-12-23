using System.Diagnostics;
using lumibelle.Models;
using lumibelle.Services.AI;
using lumibelle.Services.Assets;
using lumibelle.Services.Story;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace lumibelle.Services.Shots;

public sealed record PreparedPicture(byte[] Bytes, bool Reused, long Milliseconds)
{
    public string Hash => RegionalImageEdits.Hash(Bytes);
}

public sealed class ContinuityFrames(ProjectFiles files, IAiSettingsStore settings, IContinuityImageEditor editor)
{
    public async Task<FramePreparation> RecipeAsync(FrameMode mode, ImageCropRegion? crop, IReadOnlyList<MaskStroke> strokes,
        string instructions, int blend, long seed, CancellationToken ct)
    {
        if (!Enum.IsDefined(mode) || seed < 0 || blend is < 0 or > 32 || instructions.Length > 8000 ||
            mode == FrameMode.Original && strokes.Count != 0 || mode != FrameMode.Original && strokes.Count == 0)
            throw new WorkspaceStoreException("Choose a valid mode, mask, seed, instructions and blend (0–32 pixels).");
        if (crop != null) ComfyReferenceImageEditor.ValidateCrop(crop);
        FrameCleanupRecipe? recipe = null;
        if (mode == FrameMode.Cleaned)
        {
            if (string.IsNullOrWhiteSpace(instructions)) throw new WorkspaceStoreException("Describe the local background reconstruction.");
            var config = await settings.LoadAsync(ct);
            recipe = new(config.FluxKleinModel,config.FluxKleinTextEncoder,config.FluxKleinVae,seed);
        }
        return new(mode,crop,strokes,instructions,blend,recipe);
    }

    public async Task<PreparedPicture> PrepareAsync(Guid project, ShotContinuityFrame frame, byte[] png, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        var p = frame.Preparation ?? throw new WorkspaceStoreException("Missing preparation instructions.");
        var key = ShotDirections.Hash(new { version = 1, source = RegionalImageEdits.Hash(png), frame.Frame, recipe = p with { ResultHash = null } });
        var folder = Path.Combine(await files.DirectoryAsync(project,ct),"continuity-cache");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder,key + ".png");
        using var gate = await ProjectFiles.LockAsync(path,ct);
        if (File.Exists(path) && File.Exists(path + ".sha256"))
        {
            var bytes = await File.ReadAllBytesAsync(path,ct);
            var expected = await File.ReadAllTextAsync(path + ".sha256",ct);
            if (RegionalImageEdits.Hash(bytes) == expected && (p.ResultHash == null || p.ResultHash == expected))
                return new(bytes,true,clock.ElapsedMilliseconds);
        }
        var result = await TransformAsync(frame,png,async (recipe,w,h) =>
            await editor.CleanFrameAsync(await settings.LoadAsync(ct),recipe,p.Instructions,png,w,h,ct),ct);
        var hash = RegionalImageEdits.Hash(result);
        if (p.ResultHash != null && p.ResultHash != hash)
            throw new WorkspaceStoreException("The prepared frame has changed. Preview and approve the new picture.");
        var temp = path + "." + Guid.NewGuid().ToString("N");
        await File.WriteAllBytesAsync(temp,result,ct);
        File.Move(temp,path,true);
        await File.WriteAllTextAsync(path + ".sha256",hash,ct);
        return new(result,false,clock.ElapsedMilliseconds);
    }

    internal static async Task<byte[]> TransformAsync(ShotContinuityFrame frame, byte[] png,
        Func<FrameCleanupRecipe,int,int,Task<byte[]>> clean, CancellationToken ct)
    {
        var p = frame.Preparation!;
        using var source = Image.Load<Rgba32>(png);
        int w = source.Width, h = source.Height;
        var selection = new RegionalImageSelection { Source = new(frame.TakeId,frame.Id), SourceHash = RegionalImageEdits.Hash(png),
            Width = w, Height = h, Mode = RegionalEditMode.Edit, Strokes = p.Strokes };
        if (p.Mode != FrameMode.Original)
        {
            var (mask,_) = RegionalImageEdits.Masks(selection);
            if (!mask.Any(x => x)) throw new WorkspaceStoreException("Select an area of the frame.");
            if (p.Mode == FrameMode.Masked)
            {
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                        if (mask[y*w+x]) source[x,y] = RegionalImageEdits.Cover;
                using var buffer = new MemoryStream();
                await source.SaveAsPngAsync(buffer,ct);
                png = buffer.ToArray();
            }
            else if (p.Mode == FrameMode.Cleaned && p.Recipe != null)
            {
                var width = (w + 15) / 16 * 16;
                var height = (h + 15) / 16 * 16;
                var edited = await clean(p.Recipe,width,height);
                png = await RegionalImageEdits.CombineAsync(new(png,selection,new(0,0,width,height,width,height)),edited,p.EdgeBlend,ct);
            }
            else throw new WorkspaceStoreException("Unknown or incomplete frame preparation.");
        }
        if (p.Crop == null) return png;
        using var input = new MemoryStream(png);
        return await ComfyReferenceImageEditor.PrepareSourcePngAsync(input,p.Crop,ct);
    }
}
