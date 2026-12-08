namespace Flow.Launcher.Plugin.GitHubPluginManager;

// Explicit launcher review actions outlive individual keystroke/query cancellation.
internal sealed class ReviewQueue<TKey,T> : IDisposable where TKey : notnull
{
    private sealed record Entry(DateTimeOffset Created,Task<T> Task,bool Invalidated = false,DateTimeOffset? Completed = null);
    private readonly object gate = new();
    private readonly TimeProvider clock;
    internal ReviewQueue(TimeProvider? clock = null) => this.clock = clock ?? TimeProvider.System;
    private readonly Dictionary<TKey,Entry> entries = new();
    private readonly CancellationTokenSource lifetime = new();
    private bool disposed;

    internal Task<T>? Find(TKey key)
    {
        lock (gate)
        {
            if (!entries.TryGetValue(key,out var entry)) return null;
            if (entry.Task.IsCompleted)
            {
                if (entry.Invalidated || entry.Completed is { } completed && clock.GetUtcNow() - completed >= TimeSpan.FromMinutes(5))
                {
                    entries.Remove(key);
                    return null;
                }
                if (entry.Completed == null) entries[key] = entry with { Completed = clock.GetUtcNow() };
            }
            return entry.Task;
        }
    }

    internal (Task<T> Task,bool Started) Start(TKey key,Func<CancellationToken,Task<T>> work)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            if (entries.TryGetValue(key,out var existing) && !existing.Task.IsCompleted)
                return (existing.Task,false);
            if (!entries.ContainsKey(key) && entries.Count >= 32)
            {
                var completed = entries.Where(pair => pair.Value.Task.IsCompleted).OrderBy(pair => pair.Value.Created).Take(1).ToArray();
                if (completed.Length == 0) throw new InvalidOperationException("Too many release checks are running. Wait for a check to finish.");
                entries.Remove(completed[0].Key);
            }
            var token = lifetime.Token;
            var task = Task.Run(() => work(token),token);
            entries[key] = new(clock.GetUtcNow(),task);
            _ = task.ContinueWith(completed =>
            {
                lock (gate)
                    if (entries.TryGetValue(key,out var entry) && ReferenceEquals(entry.Task,completed) && entry.Completed == null)
                        entries[key] = entry with { Completed = clock.GetUtcNow() };
            },CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
            return (task,true);
        }
    }

    internal void Clear()
    {
        lock (gate)
        {
            // Keep running work for deduplication, but do not expose its eventual stale result.
            foreach (var key in entries.Keys.ToArray())
            {
                if (entries[key].Task.IsCompleted) entries.Remove(key);
                else entries[key] = entries[key] with { Invalidated = true };
            }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            entries.Clear();
        }
        lifetime.Cancel();
        lifetime.Dispose();
    }
}
