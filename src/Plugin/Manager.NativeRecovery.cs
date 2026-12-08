using Flow.Launcher.Plugin;
using GitHubPluginManager.Core;
using System.IO;
using System.Windows;

namespace Flow.Launcher.Plugin.GitHubPluginManager;

internal sealed record NativeOperation(Pending Package,Backup? Original,string? OriginalDirectory,
    string? Website,string? UrlSourceCode,string DownloadUrl,string? Author,string? Description,bool AwaitingRestart=false);

internal sealed partial class Manager
{
    private static string NativeStateName(string id)
    {
        if(!Packages.ValidId(id))throw new InvalidDataException("Invalid native plugin ID.");
        return "native-"+id.ToLowerInvariant()+".json";
    }

    internal NativeOperation? NativePendingFor(string id)
    {
        var op=ReadProfileState<NativeOperation>(NativeStateName(id));
        if(op==null)return null;
        if(op.Package==null||!string.Equals(op.Package.PluginId,id,StringComparison.OrdinalIgnoreCase)||
            op.Package.Kind is not ("install" or "update")||op.Package.Prior!=null||
            BuiltInIds.Contains(id)||string.Equals(id,ownId,StringComparison.OrdinalIgnoreCase)||
            !Uri.TryCreate(op.DownloadUrl,UriKind.Absolute,out var url)||url.Scheme!="https"||url.UserInfo.Length!=0||!url.IsDefaultPort||
            Versions.Parse(op.Package.Version)==null||
            (op.Package.Kind=="update"&&(op.Original==null||string.IsNullOrEmpty(op.OriginalDirectory)||!Packages.SafeComponent(op.OriginalDirectory)||
                Versions.Parse(op.Original.Version) is not { } originalVersion || Versions.Parse(op.Package.Version)!<=originalVersion))||
            (op.Package.Kind=="install"&&(op.Original!=null||op.OriginalDirectory!=null)))
            throw new InvalidDataException("Invalid native recovery journal.");
        return op;
    }

    internal NativeOperation[] NativeOperations()
    {
        Directory.CreateDirectory(profileRoot);
        return Directory.EnumerateFiles(profileRoot,"native-*.json")
            .Select(path=>Path.GetFileNameWithoutExtension(path)[7..])
            .Select(NativePendingFor).OfType<NativeOperation>().ToArray();
    }

    private void SaveNativeOperation(NativeOperation operation)=>SaveProfileState(NativeStateName(operation.Package.PluginId),operation);
    private void ClearNativeOperation(NativeOperation operation)=>File.Delete(ProfileStatePath(NativeStateName(operation.Package.PluginId)));

    private UserPlugin NativePackage(NativeOperation op,Manifest manifest,string path)=>new()
    {
        ID=manifest.ID,Name=manifest.Name,Version=manifest.Version,Language=manifest.Language,
        Website=op.Website,UrlSourceCode=op.UrlSourceCode,UrlDownload=op.DownloadUrl,Author=op.Author,
        Description=op.Description,IcoPath=manifest.IcoPath,MinimumAppVersion=manifest.MinimumAppVersion??"",LocalInstallPath=path
    };

    private async Task VerifyStagedPackage(Manifest manifest,string archive)
    {
        if(!await Task.Run(()=>Packages.MatchesDirectory(archive,Destination(manifest),allowDiagnosticLogs:true)))
            throw new InvalidOperationException("Flow reported success but the staged files do not match the saved package.");
    }

    private async Task<bool> NativeOriginalIntact(NativeOperation op,PluginMetadata? installed,Manifest target)
    {
        if(Modified(op.Package.PluginId)||PathPresent(Destination(target)))return false;
        if(op.Original==null){EnsureNoOtherPackageDirectories(op.Package.PluginId);return installed==null;}
        if(installed==null||installed.Version!=op.Original.Version||
            !Path.GetFileName(Path.TrimEndingDirectorySeparator(installed.PluginDirectory)).Equals(op.OriginalDirectory,StringComparison.OrdinalIgnoreCase))return false;
        EnsureUserPlugin(installed);
        EnsureNoOtherPackageDirectories(installed.ID,installed.PluginDirectory);
        var original=VerifiedArchive(op.Original.FileName,op.Original.Sha256);
        return await Task.Run(()=>Packages.MatchesDirectory(original,installed.PluginDirectory));
    }

    private async Task CompleteNativeOperation(NativeOperation op,Manifest manifest,PluginMetadata? existing,string archive)
    {
        try
        {
            var package=NativePackage(op,manifest,archive);
            bool ok=existing==null?api.InstallPlugin(package,archive):await api.UpdatePluginAsync(existing,package,archive);
            if(!ok)throw new InvalidOperationException("Flow rejected the native package.");
            await VerifyStagedPackage(manifest,archive);
        }
        catch(Exception ex)
        {
            bool clean=false;
            try{clean=await NativeOriginalIntact(op,Installed(op.Package.PluginId),manifest);}
            catch(Exception check){api.LogWarn(nameof(Manager),"Cannot prove unchanged native installation: "+check.GetType().Name);}
            if(clean)ClearNativeOperation(op);
            throw new InvalidOperationException(clean?"Flow rejected native package without changing the original installation. Archives retained.":
                "Native package may be partially installed. Journal and archives retained; restart and run ghpm native-resume "+op.Package.PluginId+".",ex);
        }
        if(op.Package.Kind=="update")SaveNativeOperation(op with {AwaitingRestart=true});
        else ClearNativeOperation(op);
        RestartNotice("Native package ready",manifest.Name+" "+manifest.Version);
    }

    private async Task WithNativeOperation(string id,Func<NativeOperation,Manifest,string,PluginMetadata?,Task> action)
    {
        var op=NativePendingFor(id)??throw new InvalidOperationException("No pending native operation.");
        if(Modified(id))throw new InvalidOperationException("Restart Flow Launcher before recovery.");
        if(Store.Snapshot().Any(s=>string.Equals(s.PluginId,id,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Plugin is bound to GitHub. Resolve the conflicting source.");
        string input=VerifiedArchive(op.Package.FileName,op.Package.Sha256),normalized=NewArchive();
        try
        {
            var manifest=await Task.Run(()=>Packages.Normalize(input,normalized));
            if(manifest.ID!=op.Package.PluginId||manifest.Version!=op.Package.Version)
                throw new InvalidDataException("Native journal package identity changed.");
            await action(op,manifest,input,Installed(id));
        }
        finally{DeleteTemporary(normalized);}
    }

    internal Task ResumeNative(string id)=>WithNativeOperation(id,async (op,manifest,input,installed)=>
    {
        if(installed!=null&&installed.Version==manifest.Version)
        {
            EnsureUserPlugin(installed);
            if((op.OriginalDirectory!=null&&PathPresent(Path.Combine(pluginRoot,op.OriginalDirectory)))||
                !Path.TrimEndingDirectorySeparator(installed.PluginDirectory).Equals(Destination(manifest),StringComparison.OrdinalIgnoreCase)&&PathPresent(Destination(manifest))||
                !await Task.Run(()=>Packages.MatchesDirectory(input,installed.PluginDirectory,allowDiagnosticLogs:true)))
                throw new InvalidOperationException("Native package or original directory conflicts with recovery.");
            EnsureNoOtherPackageDirectories(op.Package.PluginId,installed.PluginDirectory);
            ClearNativeOperation(op);
            api.ShowMsg("Recovery complete","Native package verified.");
            return;
        }
        if(installed!=null&&!await NativeOriginalIntact(op,installed,manifest))
            throw new InvalidOperationException("Original native package changed. No files were removed.");
        if(installed==null&&op.OriginalDirectory!=null&&PathPresent(Path.Combine(pluginRoot,op.OriginalDirectory)))
            throw new InvalidOperationException("Original native directory remains on disk.");
        EnsureDestinationAvailable(manifest);
        EnsureNoOtherPackageDirectories(manifest.ID,installed?.PluginDirectory);
        if(api.ShowMsgBox("Resume the saved native package "+manifest.Name+" "+manifest.Version+"?","Native recovery",
            MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        await CompleteNativeOperation(op,manifest,installed,input);
    });

    internal Task CancelNative(string id)=>WithNativeOperation(id,async (op,manifest,_,installed)=>
    {
        if(!await NativeOriginalIntact(op,installed,manifest))
            throw new InvalidOperationException("Cannot cancel while native package files conflict with the original state.");
        ClearNativeOperation(op);
        api.ShowMsg("Native recovery cleared","Saved archives retained.");
    });

    internal Task RecoverNative(string id)=>WithNativeOperation(id,async (op,target,_,installed)=>
    {
        if(op.Original is not { } backup||installed!=null||PathPresent(Destination(target))||
            op.OriginalDirectory!=null&&PathPresent(Path.Combine(pluginRoot,op.OriginalDirectory)))
            throw new InvalidOperationException("Original backup can only be restored when both package directories are absent.");
        string input=VerifiedArchive(backup.FileName,backup.Sha256),normalized=NewArchive();
        try
        {
            var manifest=await Task.Run(()=>Packages.Normalize(input,normalized));
            if(manifest.ID!=op.Package.PluginId||manifest.Version!=backup.Version)
                throw new InvalidDataException("Native original package identity changed.");
            EnsureDestinationAvailable(manifest);
            EnsureNoOtherPackageDirectories(manifest.ID);
            if(api.ShowMsgBox("Restore original native package "+manifest.Name+" "+manifest.Version+"?","Native recovery",
                MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            if(!api.InstallPlugin(NativePackage(op,manifest,input),input))
                throw new InvalidOperationException("Flow rejected original native package; journal retained.");
            await VerifyStagedPackage(manifest,input);
            ClearNativeOperation(op);
            RestartNotice("Original native package restored",manifest.Name+" "+manifest.Version);
        }
        finally{DeleteTemporary(normalized);}
    });
}
