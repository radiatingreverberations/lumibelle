using lumibelle.Models;
using lumibelle.Services.Story;

namespace lumibelle.Services.Shots;

/// <summary>One explicit, reversible substitution across every use of a take in an edit.</summary>
public sealed record CutTakeLink(Guid Source, Guid Target);

public static class CutRefinements
{
    // A snapshot can survive a trim, copy, extension or regeneration. Those edits
    // are not themselves a refinement of the captured guide.
    public static Guid? Parent(ShotTake take)
    {
        if (take.Composition != null || take.Trim != null || take.Extension != null || take.CopySource != null)
            return null;
        if (take.Refinement != null) return take.Refinement.ParentTakeId;
        if (take.Snapshot is { Motion: null, Dub: null, RegenerationSource: null,
                MotionReference: { ReelId: null } guide } &&
            guide.VisibleFrames == take.FrameCount && guide.Fps == take.Fps)
            return guide.TakeId;
        return null;
    }

    public static bool Matches(ShotTake? a, ShotTake? b) =>
        a != null && b != null && a.Id != b.Id && a.ShotId == b.ShotId &&
        a.FrameCount == b.FrameCount && a.Fps == b.Fps &&
        (Parent(a) == b.Id || Parent(b) == a.Id);

    public static IEnumerable<Guid> Sources(IEnumerable<CutClip> clips) =>
        clips.SelectMany(c => (c.Inserts ?? []).Select(p => p.TakeId).Prepend(c.TakeId)).Distinct();

    public static IEnumerable<(ShotTake Source, ShotTake[] Children, ShotTake? Original)> Choices(
        CutDocument cut, ShotDocument library)
    {
        var active = library.Shots.Select(s => s.Id).ToHashSet();
        var takes = library.Takes.Where(t => active.Contains(t.ShotId)).ToDictionary(t => t.Id);
        var children = takes.Values.ToLookup(Parent);
        foreach (var id in Sources(cut.Clips))
        {
            if (!takes.TryGetValue(id, out var source)) continue;
            var options = children[id].Where(t => Matches(source, t))
                .OrderByDescending(t => t.CreatedUtc).ThenByDescending(t => t.Id).ToArray();
            var parent = Parent(source) is { } p ? takes.GetValueOrDefault(p) : null;
            yield return (source, options, Matches(parent, source) ? parent : null);
        }
    }

    public static CutClip Replace(CutClip clip, Shot shot, ShotTake target, ShotDocument library)
    {
        var current = library.Takes.FirstOrDefault(t => t.Id == clip.TakeId);
        if (Matches(current, target))
            return clip with { TakeId = target.Id, TakeLabel = CutClip.From(shot, target).TakeLabel };
        if (clip.Inserts?.Count > 0)
            throw new WorkspaceStoreException("Remove the picture inserts before replacing this clip with an unrelated take.");
        return CutClip.From(shot, target) with { Id = clip.Id };
    }

    public static List<CutClip> Apply(CutDocument cut, ShotDocument library, IReadOnlyList<CutTakeLink> links)
    {
        var choices = Choices(cut, library).ToDictionary(c => c.Source.Id);
        var replacements = new Dictionary<Guid, ShotTake>();
        foreach (var link in links)
        {
            if (link == null || !choices.TryGetValue(link.Source, out var choice))
                throw new WorkspaceStoreException("Choose a source take still in the cut.");
            var target = choice.Original?.Id == link.Target ? choice.Original :
                choice.Children.SingleOrDefault(t => t.Id == link.Target);
            if (target == null || !replacements.TryAdd(link.Source, target))
                throw new WorkspaceStoreException("Choose one direct refinement or original with the same frame count and rate per take.");
        }

        // Rewrite in one pass so A -> B and B -> C never double-substitute A.
        var shots = library.Shots.ToDictionary(s => s.Id);
        return cut.Clips.Select(clip =>
        {
            var next = replacements.TryGetValue(clip.TakeId, out var target)
                ? Replace(clip, shots[target.ShotId], target, library) : clip;
            return next with { Inserts = clip.Inserts?.Select(p => replacements.TryGetValue(p.TakeId, out var picture)
                ? p with { TakeId = picture.Id } : p).ToList() };
        }).ToList();
    }
}
