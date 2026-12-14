namespace lumibelle.Services.Review;

public enum McpCommandState { Running, Completed, Failed, Cancelled }

public sealed record McpCommandActivity(Guid Id, string Command, DateTimeOffset StartedUtc,
    DateTimeOffset? FinishedUtc = null, McpCommandState State = McpCommandState.Running);

public readonly record struct McpActivityStatus(int Running, bool Recent, DateTimeOffset? LastActivityUtc);

/// <summary>Recent MCP tool calls in this app process. Arguments, results and credentials are never recorded.</summary>
public sealed class McpActivity(TimeProvider clock)
{
    public static readonly TimeSpan RecentWindow = TimeSpan.FromSeconds(30);
    private readonly Lock _gate = new();
    private readonly List<McpCommandActivity> _commands = [];
    public event Action? Changed;

    public IReadOnlyList<McpCommandActivity> Commands
    {
        get { lock (_gate) return _commands.AsEnumerable().Reverse().ToArray(); }
    }

    public McpActivityStatus Status
    {
        get
        {
            var now = clock.GetUtcNow();
            lock (_gate)
            {
                var running = _commands.Count(c => c.State == McpCommandState.Running);
                var last = _commands.Count == 0 ? (DateTimeOffset?)null : _commands.Max(c => c.FinishedUtc ?? c.StartedUtc);
                var recent = running == 0 && last is { } at && now >= at && now - at < RecentWindow;
                return new(running, recent, last);
            }
        }
    }

    public Guid Start(string command)
    {
        var entry = new McpCommandActivity(Guid.NewGuid(), command, clock.GetUtcNow());
        lock (_gate) _commands.Add(entry);
        Changed?.Invoke();
        return entry.Id;
    }

    public void Finish(Guid id, McpCommandState state)
    {
        lock (_gate)
        {
            var index = _commands.FindIndex(c => c.Id == id);
            if (index < 0) return;
            var completed = _commands[index] with { FinishedUtc = clock.GetUtcNow(), State = state };
            _commands.RemoveAt(index);
            _commands.Add(completed);
            while (_commands.Count(c => c.FinishedUtc is not null) > 100)
                _commands.RemoveAt(_commands.FindIndex(c => c.FinishedUtc is not null));
        }
        Changed?.Invoke();
    }
}
