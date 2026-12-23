namespace lumibelle.Models;

// Positions are in source frames of the soundtrack take, before trimming.
// Hidden intervals survive a trim and reappear when the trim is reset.
public sealed record PictureInsert(Guid TakeId, int StartFrame, int EndFrameExclusive, int Destination)
{
    public long End => (long)Destination + EndFrameExclusive - StartFrame;
}

public sealed record CutClip
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<PictureInsert>? Inserts { get; set; }
    public (Guid TakeId, int Frame) PictureAt(int frame)
    {
        var insert = Inserts?.FirstOrDefault(p => p.Destination <= frame && frame < p.End);
        return insert == null ? (TakeId,frame) : (insert.TakeId,insert.StartFrame + (frame - insert.Destination));
    }

    public IEnumerable<(Guid TakeId,int Start,int End)> Pictures()
    {
        var at = StartFrame;
        foreach (var p in (Inserts ?? []).OrderBy(p => p.Destination))
        {
            if (p.End <= at || p.Destination >= EndFrameExclusive) continue;
            if (p.Destination > at) yield return (TakeId,at,p.Destination);
            at = Math.Max(at,p.Destination);
            var end = (int)Math.Min(p.End,EndFrameExclusive);
            var first = p.StartFrame + (at-p.Destination);
            yield return (p.TakeId,first,first+(end-at));
            at = end;
        }
        if (at < EndFrameExclusive) yield return (TakeId,at,EndFrameExclusive);
    }
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ShotId { get; set; }
    public Guid TakeId { get; set; }
    public string ShotTitle { get; set; } = "";
    public string TakeLabel { get; set; } = "";
    public int FrameCount { get; set; }
    public double Fps { get; set; }
    public int StartFrame { get; set; }
    public int EndFrameExclusive { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public double Duration => (EndFrameExclusive - StartFrame) / Fps;
    public static CutClip From(Shot shot, ShotTake take) => new()
    {
        ShotId = shot.Id, TakeId = take.Id, ShotTitle = shot.Title,
        TakeLabel = $"Take {take.Candidate} · {take.CreatedUtc:yyyy-MM-dd HH:mm} · {take.Id.ToString()[..8]}",
        FrameCount = take.FrameCount, Fps = take.Fps, EndFrameExclusive = take.FrameCount
    };
}

public sealed record CutDocument
{
    public int SchemaVersion { get; set; } = 1;
    public Guid ProjectId { get; set; }
    public long Revision { get; set; }
    public DateTimeOffset? UpdatedUtc { get; set; }
    public List<CutClip> Clips { get; set; } = [];
    public CutDocument Copy() => ShotCopy.Of(this);
}
