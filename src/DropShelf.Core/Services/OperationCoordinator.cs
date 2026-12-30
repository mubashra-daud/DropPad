namespace DropShelf.Core.Services;

public sealed record OperationProgress(
    string Title,
    string Detail,
    double? Fraction = null);

public sealed record OperationOutcome(
    bool Succeeded,
    bool WasCanceled,
    string Summary,
    IReadOnlyList<string>? GeneratedStagedPaths = null,
    IReadOnlyList<string>? CompletedRemovedPaths = null);

/// <summary>
/// Serializes long-running shelf operations (one at a time) with unified progress and cancellation.
/// </summary>
public sealed class OperationCoordinator
{
    private readonly object _gate = new();
    private CancellationTokenSource? _activeCts;
    private bool _isRunning;

    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _isRunning;
            }
        }
    }

    public event EventHandler<OperationProgress?>? ProgressChanged;
    public event EventHandler<bool>? RunningStateChanged;

    public async Task<OperationOutcome> RunAsync(
        string initialTitle,
        Func<IProgress<OperationProgress>, CancellationToken, Task<OperationOutcome>> work)
    {
        CancellationTokenSource cts;
        lock (_gate)
        {
            if (_isRunning)
            {
                return new OperationOutcome(false, false, "Another operation is already in progress.");
            }

            _isRunning = true;
            cts = new CancellationTokenSource();
            _activeCts = cts;
        }

        RunningStateChanged?.Invoke(this, true);
        ProgressChanged?.Invoke(this, new OperationProgress(initialTitle, "Starting…", null));

        var progress = new SynchronousProgress<OperationProgress>(p => ProgressChanged?.Invoke(this, p));

        try
        {
            return await work(progress, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new OperationOutcome(false, true, $"{initialTitle} canceled.");
        }
        catch (Exception ex)
        {
            return new OperationOutcome(false, false, $"{initialTitle} failed: {ex.Message}");
        }
        finally
        {
            lock (_gate)
            {
                _isRunning = false;
                _activeCts = null;
            }

            cts.Dispose();
            ProgressChanged?.Invoke(this, null);
            RunningStateChanged?.Invoke(this, false);
        }
    }

    public void CancelCurrent()
    {
        lock (_gate)
        {
            try
            {
                _activeCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private sealed class SynchronousProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
