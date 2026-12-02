namespace Shink.Mobile.Services;

internal sealed class ImageCacheWorkers
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Task<string?>> _workers = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _activity = new();
    private Task _drain = Task.CompletedTask;

    public Task<string?> GetOrStart(string key, Func<string, CancellationToken, Task<string?>> prepare)
    {
        lock (_gate)
        {
            if (_activity is null)
                return Task.FromCanceled<string?>(new CancellationToken(canceled: true));
            if (_workers.TryGetValue(key, out var existing))
                return existing;

            var token = _activity.Token;
            var previousDrain = _drain;
            var worker = Task.Run(async () =>
            {
                // A rapid resume can overlap the preceding generation's temp-file cleanup.
                await previousDrain.ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return await prepare(key, token).ConfigureAwait(false);
            }, token);
            _workers.Add(key, worker);
            _ = RemoveWhenFinishedAsync(key, worker);
            return worker;
        }
    }

    public Task Suspend()
    {
        lock (_gate)
        {
            if (_activity is null)
                return _drain;

            var activity = _activity;
            _activity = null;
            // CancelAsync signals now and lets UIKit grant background time without
            // blocking the main thread on network or stream cancellation callbacks.
            var pending = _workers.Values.Cast<Task>().Append(_drain).Append(activity.CancelAsync()).ToArray();
            _workers.Clear();
            return _drain = DrainAsync(pending, activity);
        }
    }

    public void Resume()
    {
        lock (_gate)
            _activity ??= new CancellationTokenSource();
    }

    private async Task RemoveWhenFinishedAsync(string key, Task<string?> worker)
    {
        await ((Task)worker).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        lock (_gate)
        {
            if (_workers.TryGetValue(key, out var current) && ReferenceEquals(current, worker))
                _workers.Remove(key);
        }
    }

    private static async Task DrainAsync(Task[] pending, CancellationTokenSource activity)
    {
        // Callers observe their own failures. Suspension waits for cleanup even on cancellation.
        await Task.WhenAll(pending).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        activity.Dispose();
    }
}
