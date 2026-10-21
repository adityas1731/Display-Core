namespace DisplayCore.Remote;

public sealed record RemoteRequestObservation(DateTimeOffset At, string Stage, int StatusCode, long Milliseconds);

// Desktop-local, bounded observations. Never retain a URL, address, header, body, credential or device name.
public sealed class RemoteConnectionDiagnostics(TimeProvider? time = null)
{
    private readonly object _gate = new();
    private readonly Queue<RemoteRequestObservation> _recent = new();
    public IReadOnlyList<RemoteRequestObservation> Recent { get { lock (_gate) return _recent.ToArray(); } }
    public void Reset() { lock (_gate) _recent.Clear(); }
    public void Record(string? path, int status, long milliseconds)
    {
        var stage = path switch
        {
            "/" or "/pair" => "Page",
            "/app.css" or "/app.js" or "/touch-echo.js" => "Assets",
            "/api/v1/public/info" => "Public info",
            "/api/v1/me" => "Session check",
            "/api/v1/state" or "/api/v1/profiles" => "Profile state",
            _ => "Other"
        };
        var item = new RemoteRequestObservation((time ?? TimeProvider.System).GetUtcNow(), stage,
            status is >= 100 and <= 599 ? status : 0, Math.Clamp(milliseconds, 0, 60000));
        lock (_gate) { if (_recent.Count == 32) _recent.Dequeue(); _recent.Enqueue(item); }
    }
}
