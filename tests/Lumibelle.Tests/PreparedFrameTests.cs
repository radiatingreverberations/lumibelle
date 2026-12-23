using lumibelle.Models;
using lumibelle.Services.Assets;
using lumibelle.Services.Shots;
using lumibelle.Services.Story;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Lumibelle.Tests;

public sealed class PreparedFrameTests
{
    private static byte[] Png(int n, Rgba32 color)
    {
        using var img = new Image<Rgba32>(n,n,color);
        using var result = new MemoryStream();
        img.SaveAsPng(result);
        return result.ToArray();
    }
    [Theory]
    [InlineData(64,FrameMode.Masked)]
    [InlineData(128,FrameMode.Masked)]
    [InlineData(64,FrameMode.Cleaned)]
    [InlineData(128,FrameMode.Cleaned)]
    public async Task NormalizedMaskPreservesOutsidePixelsAndCropsAfterPreparation(int size, FrameMode mode)
    {
        var background = new Rgba32(12,13,14);
        var edit = new Rgba32(204,70,30);
        var crop = new ImageCropRegion { X = .25, Y = .25, Width = .5, Height = .5 };
        var frame = new ShotContinuityFrame(Guid.NewGuid(),Guid.NewGuid(),42,"Office") {
            Preparation = new(mode,crop,[new(false,false,true,.04,[new(.4,.4),new(.6,.6)])],"Clear",2,new("model","encoder","vae",47)) };
        var edits = 0;
        var result = await ContinuityFrames.TransformAsync(frame,Png(size,background),
            (_,w,h) => { edits++; Assert.Equal(size,h); return Task.FromResult(Png(w,edit)); },TestContext.Current.CancellationToken);
        using var output = Image.Load<Rgba32>(result);
        Assert.Equal(size/2,output.Width);
        Assert.Equal(background,output[0,0]);
        Assert.Equal(mode == FrameMode.Cleaned ? edit : RegionalImageEdits.Cover,output[size/4,size/4]);
        Assert.Equal(mode == FrameMode.Cleaned ? 1 : 0,edits);
    }

    [Fact]
    public void TrimClipsBothInsertsWithoutChangingTheSoundtrackOrLosingHiddenFrames()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid(); var c = Guid.NewGuid();
        var clip = new CutClip { ShotId = Guid.NewGuid(),TakeId = a, FrameCount = 100, Fps = 24, StartFrame = 15, EndFrameExclusive = 33,
            Inserts = [new(b,5,15,10),new(c,0,9,30)] };
        Assert.Equal([(b,10,15),(a,20,30),(c,0,3)],clip.Pictures().ToList());
        Assert.Equal((a,20),clip.PictureAt(20));
        Assert.Equal((c,2),clip.PictureAt(32));
        var doc = new CutDocument { ProjectId = Guid.NewGuid(), Clips = [clip] };
        FileCutStore.Validate(doc,doc.ProjectId);
        clip.Inserts.Add(new(b,1,7,18));
        Assert.Throws<WorkspaceStoreException>(() => FileCutStore.Validate(doc,doc.ProjectId));
    }
}
