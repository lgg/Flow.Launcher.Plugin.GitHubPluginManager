using Flow.Launcher.Plugin;
using GitHubPluginManager.Core;
using System.IO;
using System.Threading;

namespace Flow.Launcher.Plugin.GitHubPluginManager;

internal sealed partial class Manager
{
    private async Task<Manifest> ReadRecoveryManifest(string archive,string id,string version,bool verifyPayload=true,CancellationToken token=default)
    {
        var manifest=await Task.Run(()=>verifyPayload?Packages.ValidateCanonical(archive,token):Packages.InspectCanonicalLayout(archive,token),token);
        if(manifest.ID!=id||manifest.Version!=version)
            throw new InvalidDataException("Saved recovery package identity changed.");
        return manifest;
    }

    private async Task<bool> RestoreOriginalPackage(string id,Manifest target,Backup backup,string originalDirectory,
        PluginMetadata? installed,Func<Manifest,string,UserPlugin> package)
    {
        string archive=await VerifiedArchiveAsync(backup.FileName,backup.Sha256);
        var original=await ReadRecoveryManifest(archive,id,backup.Version,verifyPayload:installed==null);
        string old=Path.Combine(pluginRoot,originalDirectory);
        if(Modified(id)||PathPresent(Destination(target)))
            throw new InvalidOperationException("Restart or resolve the conflicting target before restoring the original.");
        if(installed!=null)
        {
            EnsureUserPlugin(installed);
            EnsureNoOtherPackageDirectories(id,installed.PluginDirectory);
            if((!SameDirectory(old,installed.PluginDirectory)&&PathPresent(old))||
                (!SameDirectory(Destination(original),installed.PluginDirectory)&&PathPresent(Destination(original)))||
                installed.Version!=backup.Version||
                !await Task.Run(()=>Packages.MatchesDirectory(archive,installed.PluginDirectory,allowDiagnosticLogs:true)))
                throw new InvalidOperationException("Loaded original does not match the saved backup or another directory remains. Recovery retained.");
            EnsureLoadedUnchanged(installed);
            return true;
        }
        if(PathPresent(old))throw new InvalidOperationException("Unloaded original directory remains on disk.");
        EnsureDestinationAvailable(original);
        EnsureNoOtherPackageDirectories(id);
        if(!api.InstallPlugin(package(original,archive),archive))
            throw new InvalidOperationException("Flow rejected original recovery. The saved recovery direction is retained.");
        await VerifyStagedPackage(original,archive);
        return false;
    }

    private async Task ResumeOriginalUpdate(Source source,PluginMetadata? installed)
    {
        var pending=source.Pending!;
        var backup=source.Backup??throw new InvalidOperationException("Missing original backup.");
        if(!pending.RestoreOriginal)throw new InvalidOperationException("Original recovery was not selected.");
        var target=await ReadRecoveryManifest(await VerifiedArchiveAsync(pending.FileName,pending.Sha256),pending.PluginId,pending.Version);
        if(await RestoreOriginalPackage(pending.PluginId,target,backup,pending.Prior!.OriginalDirectory,installed,
            (manifest,path)=>ToUserPlugin(manifest,source.Repo,path)))
        {
            if(Require(source.Repo)!=source)throw new InvalidOperationException("Original recovery journal changed during verification.");
            Store.Put(BeforeForwardUpdate(source));
            Notify(NoticeKind.Recovery,"Original package restored",backup.Version+" · verified after restart.");
        }
        else
        {
            Store.Put(source with{Pending=pending with{AwaitingRestart=true}});
            RestartNotice("Original recovery staged",backup.Version+" · restart to finalize.");
        }
    }

    private async Task ResumeNativeOriginal(NativeOperation op,Manifest target,PluginMetadata? installed)
    {
        var backup=op.Original??throw new InvalidOperationException("Missing original native backup.");
        if(!op.RestoreOriginal)throw new InvalidOperationException("Original native recovery was not selected.");
        if(await RestoreOriginalPackage(op.Package.PluginId,target,backup,op.OriginalDirectory!,installed,
            (manifest,path)=>NativePackage(op,manifest,path)))
        {
            if(NativePendingFor(op.Package.PluginId)!=op)throw new InvalidOperationException("Original native recovery journal changed during verification.");
            ClearNativeOperation(op);
            Notify(NoticeKind.Recovery,"Original native package restored",backup.Version+" · verified after restart.");
        }
        else
        {
            SaveNativeOperation(op with{AwaitingRestart=true});
            RestartNotice("Original native recovery staged",backup.Version+" · restart to finalize.");
        }
    }
}
