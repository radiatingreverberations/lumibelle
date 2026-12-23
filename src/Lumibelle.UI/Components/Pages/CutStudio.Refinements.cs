using lumibelle.Models;
using lumibelle.Services.Shots;
using lumibelle.Services.Story;

namespace lumibelle.Components.Pages;

public partial class CutStudio
{
    private bool _refineOpen;
    private int _refineVersion;
    private string? _refineError;
    private List<(ShotTake Source, ShotTake[] Children, ShotTake? Original)> _links = [];
    private readonly Dictionary<Guid, Guid> _targets = [];
    private int LinkCount => _targets.Count(x => x.Key != x.Value);

    private async Task OpenRefinements()
    {
        if (_refreshing) return;
        var project = Id;
        await RefreshTakes();
        if (_disposed || Id != project) return;
        _refineVersion = _version;
        _refineError = null;
        _links = CutRefinements.Choices(_doc, _shots)
            .Where(x => x.Children.Length > 0 || x.Original != null).ToList();
        _targets.Clear();
        ChooseLinks(false);
        _refineOpen = true;
    }

    private void ChooseLinks(bool originals)
    {
        foreach (var row in _links)
            _targets[row.Source.Id] = (originals ? row.Original : row.Children.FirstOrDefault())?.Id ?? row.Source.Id;
    }

    private async Task ApplyRefinements()
    {
        if (_adding || !_refineOpen || LinkCount == 0) return;
        var project = Id;
        _adding = true;
        try
        {
            var links = _targets.Where(x => x.Key != x.Value).Select(x => new CutTakeLink(x.Key, x.Value)).ToList();
            var shots = await Shots.LoadAsync(project, _lifetime.Token);
            await StopSequence();
            if (_disposed || Id != project || !_refineOpen) return;
            if (_refineVersion != _version)
                throw new WorkspaceStoreException("The cut changed. Reopen refinements to review it.");
            var next = CutRefinements.Apply(_doc, shots, links);
            Remember();
            _redo.Clear();
            _shots = shots;
            _doc.Clips = next;
            _editingInsert = null;
            _trimError = null;
            _refineOpen = false;
            _previewSelection++;
            Changed();
        }
        catch (Exception e) when (!_disposed) { _refineError = e.Message; }
        finally { _adding = false; }
    }
}
