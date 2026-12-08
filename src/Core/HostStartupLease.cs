namespace GitHubPluginManager.Core;

public sealed class HostStartupLease : IDisposable
{
    // Flow Launcher 2.1+ creates this per-user named mutex before constructing its main application.
    public static string FlowMutexName => "Flow.Launcher_Unique_Application_Mutex" + Environment.UserName;
    private readonly Mutex mutex;
    private bool disposed;

    private HostStartupLease(Mutex mutex) => this.mutex = mutex;

    public static HostStartupLease Acquire(string name, Action ensureHostStopped)
    {
        ensureHostStopped();
        var mutex = new Mutex(true,name,out bool created);
        if (!created)
        {
            mutex.Dispose();
            throw new InvalidOperationException("Flow Launcher startup is already reserved. Close Flow completely before restoring settings.");
        }
        var lease = new HostStartupLease(mutex);
        try { ensureHostStopped(); return lease; }
        catch { lease.Dispose(); throw; }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { mutex.ReleaseMutex(); }
        finally { mutex.Dispose(); }
    }
}
