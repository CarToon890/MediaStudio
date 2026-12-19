namespace MediaStudio.Services;

// Shared by the tool view-models and maintenance actions. Leases cover cleanup as
// well as visible busy state, so cancellation cannot prematurely unlock updates.
public sealed class OperationCoordinator
{
    private readonly object _sync = new();
    private int _workers;
    private bool _maintenance;
    private readonly CancellationTokenSource _shutdown = new();
    // Cancelled when the user closes the app: every running tool links this token so it stops its process and removes partial output.
    public CancellationToken ShutdownToken => _shutdown.Token;
    public bool IsShuttingDown => _shutdown.IsCancellationRequested;
    public void RequestShutdown() { try { _shutdown.Cancel(); } catch (ObjectDisposedException) { } }
    public async Task<bool> ShutdownAsync(TimeSpan timeout)
    {
        RequestShutdown();
        var deadline = DateTime.UtcNow + timeout;
        while (HasActiveWork && DateTime.UtcNow < deadline) await Task.Delay(50);
        return !HasActiveWork;
    }
    public bool IsMaintenance { get { lock (_sync) return _maintenance; } }
    // Tool jobs (download, convert, trim). Maintenance such as the app updater closes the window itself and must not be prompted.
    public bool HasWorkers { get { lock (_sync) return _workers > 0; } }
    public bool HasActiveWork { get { lock (_sync) return _maintenance || _workers > 0; } }
    public bool TryBeginWork(out IDisposable lease) => TryBegin(false, out lease);
    public bool TryBeginMaintenance(out IDisposable lease) => TryBegin(true, out lease);
    private bool TryBegin(bool exclusive, out IDisposable lease)
    {
        lock (_sync)
        {
            if (_shutdown.IsCancellationRequested || _maintenance || (exclusive && _workers != 0)) { lease = null!; return false; }
            if (exclusive) _maintenance = true; else _workers++;
            lease = new Lease(this, exclusive);
            return true;
        }
    }
    private sealed class Lease(OperationCoordinator owner, bool exclusive) : IDisposable
    {
        private OperationCoordinator? _owner = owner;
        public void Dispose()
        {
            var current = Interlocked.Exchange(ref _owner, null);
            if (current == null) return;
            lock (current._sync) { if (exclusive) current._maintenance = false; else current._workers--; }
        }
    }
}
