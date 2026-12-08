using System.Diagnostics;
using GitHubPluginManager.Core;

if(args.Length is <1 or >2 || args.Length==2&&args[1]!="--rollback"){Console.Error.WriteLine("Usage: ProfileRestore <local staged request.json> [--rollback]");return 2;}
string request=Path.GetFullPath(args[0]);
try
{
    var plan=OfflineSettings.ReadRequest(request);
    static bool IsFlow(Process process)=>process.ProcessName.Equals("Flow.Launcher",StringComparison.OrdinalIgnoreCase)||
        process.ProcessName.Equals("FlowLauncher",StringComparison.OrdinalIgnoreCase);
    static void CheckStopped()
    {
        foreach(var name in new[]{"Flow.Launcher","FlowLauncher"})
        {
            var processes=Process.GetProcessesByName(name);
            try{if(processes.Length!=0)throw new InvalidOperationException("Flow Launcher is running. Exit it fully before continuing.");}
            finally{foreach(var process in processes)process.Dispose();}
        }
    }
    Process? host=null;
    try{host=Process.GetProcessById(plan.HostPid);}catch(ArgumentException){}
    using(host)
    {
        if(host!=null&&!host.HasExited&&host.StartTime.ToUniversalTime().Ticks==plan.HostStartedUtcTicks)
        {
            if(!IsFlow(host))throw new InvalidOperationException("The staged host process is not Flow Launcher.");
            Console.WriteLine("Exit Flow Launcher completely (do not use Restart). Leave it closed until this window says Complete.");
            if(!host.WaitForExit(600_000))throw new TimeoutException("Flow Launcher did not exit. No settings were changed; resume the staged restore.");
        }
    }
    Console.WriteLine("Waiting for all Flow Launcher processes to exit. Do not reopen Flow until this window says Complete.");
    var deadline=DateTime.UtcNow.AddMinutes(10);
    while(true)
    {
        try{CheckStopped();break;}
        catch(InvalidOperationException) when(DateTime.UtcNow<deadline){Thread.Sleep(500);}
    }
    OfflineOutcome outcome;
    using (HostStartupLease.Acquire(HostStartupLease.FlowMutexName,CheckStopped))
    {
        outcome=args.Length==2?OfflineSettings.Rollback(request,CheckStopped):OfflineSettings.Apply(request,CheckStopped);
    }
    OfflineSettings.WriteJson(Path.Combine(Path.GetDirectoryName(request)!,"outcome.json"),outcome);
    Console.WriteLine(outcome.Status+": "+outcome.Detail);
    Console.WriteLine("You can now open Flow Launcher.");
    Console.WriteLine("Press Enter to close.");Console.ReadLine();return 0;
}
catch(Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    Console.Error.WriteLine("Restore not completed. Keep the staged request and backups. Exit Flow and resume if needed.");
    Console.Error.WriteLine("Press Enter to close.");Console.ReadLine();return 1;
}
