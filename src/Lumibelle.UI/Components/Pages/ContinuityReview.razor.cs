using lumibelle.Models;
using lumibelle.Services;
using lumibelle.Services.Review;
using lumibelle.Services.Story;
using Microsoft.AspNetCore.Components;

namespace lumibelle.Components.Pages;

/// <summary>Deterministic project checks and optional measured sound levels.</summary>
public partial class ContinuityReview
{
    [Parameter] public Guid Id { get; set; }
    // Legacy plan links deliberately open the checks.
    [Parameter] public Guid? RequestedPlanId { get; set; }
    private ProjectInfo? _project;
    private ProjectReviewSnapshot? _snapshot;
    private IReadOnlyList<ReviewFinding> _findings = [];
    private string? _error;
    private bool _busy, _measuring, _soundMeasured, _disposed;
    private int _levels, _load;
    private readonly CancellationTokenSource _lifetime = new();

    protected override async Task OnParametersSetAsync()
    {
        if (_project?.Id == Id) return;
        _project = null; _snapshot = null; _findings = []; _soundMeasured = false; _error = null;
        var id = Id; var load = _load;
        try
        {
            var project = await Projects.GetAsync(id, _lifetime.Token) ?? throw new WorkspaceStoreException("This project is no longer in your library.");
            if (id != Id || load != _load) return;
            _project = project;
            await RunChecks();
        }
        catch (WorkspaceStoreException e) { if (id == Id) _error = e.Message; }
    }

    private async Task RunChecks()
    {
        var id = Id; var load = ++_load;
        _busy = true; _error = null; _soundMeasured = false;
        try
        {
            var snapshot = await Review.LoadAsync(id, _lifetime.Token);
            if (load != _load || id != Id) return;
            _snapshot = snapshot; _findings = ReviewChecks.Run(snapshot);
        }
        catch (WorkspaceStoreException e) { if (load == _load) _error = e.Message; }
        catch (OperationCanceledException) when (_disposed) { }
        finally { if (load == _load) _busy = false; }
    }
    private string Summary
    {
        get
        {
            var problems = _findings.Count(f => f.Severity == ReviewSeverity.Problem); var looks = _findings.Count - problems;
            return _findings.Count == 0 ? $"No findings in {Count(_snapshot!.Rows.Count, "shot")}."
                : $"{Count(problems, "problem")} and {looks} worth a look, in {Count(_findings.Where(f => f.ShotId is not null).Select(f => f.ShotId).Distinct().Count(), "shot")} of {_snapshot!.Rows.Count}.";
        }
    }

    // Only shots that feed or follow another need an order.
    private IReadOnlyList<string[]> RenderWaves
    {
        get
        {
            if (_snapshot is null) return [];
            var order = ShotFrameOrder.Build(_snapshot);
            return order.Waves.Select(w => w.Where(s => order.Sources.ContainsKey(s) || order.Dependants(s).Count > 0).Select(s => "#" + _snapshot.Row(s)?.Number).ToArray()).Where(w => w.Length > 0).ToArray();
        }
    }

    private string ChecksSummary => _snapshot is null ? "Running…" : _snapshot.Rows.Count == 0 ? "No shots yet" : _findings.Count == 0 ? "No findings"
        : $"{Count(_findings.Count(f => f.Severity == ReviewSeverity.Problem), "problem")} · {_findings.Count(f => f.Severity == ReviewSeverity.Look)} worth a look";
    private string Title(Guid shot) => _snapshot?.Row(shot)?.Coverage.Title ?? "";
    private static string Count(int n, string one) => $"{n} {one}{(n == 1 ? "" : "s")}";

    private async Task MeasureSound()
    {
        if (_snapshot is not { } measured || _measuring) return;
        _measuring = true; _error = null;
        // Measured against this project as it was loaded; a result that arrives after another project was opened is dropped.
        var id = Id; var load = _load;
        try
        {
            var levels = await Media.AudioLevelsAsync(measured, ct: _lifetime.Token);
            if (id != Id || load != _load) return;
            _findings = [.. _findings.Where(f => f.Check != ReviewMedia.Levels), .. ReviewMedia.LevelFindings(measured, levels)];
            _levels = levels.Count; _soundMeasured = true;
        }
        catch (WorkspaceStoreException e) { if (id == Id) _error = e.Message; }
        catch (OperationCanceledException) when (_disposed) { }
        finally { _measuring = false; }
    }

    public void Dispose() { _disposed = true; _lifetime.Cancel(); _lifetime.Dispose(); }
}
