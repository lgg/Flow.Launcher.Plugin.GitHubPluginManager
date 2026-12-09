using Flow.Launcher.Plugin;
using GitHubPluginManager.Core;
using System.IO;
using System.Windows;

namespace Flow.Launcher.Plugin.GitHubPluginManager;

internal sealed record NativeOperation(Pending Package,Backup? Original,string? OriginalDirectory,
    string? Website,string? UrlSourceCode,string DownloadUrl,string? Author,string? Description,bool AwaitingRestart=false,bool RestoreOriginal=false);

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
        if(op==null)
        {
            if(PathPresent(ProfileStatePath(NativeStateName(id))))throw new InvalidDataException("Native recovery journal contains no operation.");
            return null;
        }
        if(op.Package==null||!string.Equals(op.Package.PluginId,id,StringComparison.OrdinalIgnoreCase)||
            op.Package.Kind is not ("install" or "update")||op.Package.Prior!=null||op.Package.AwaitingRestart||op.Package.RestoreOriginal||op.Package.OriginalDirectory!=null||
            BuiltInIds.Contains(id)||string.Equals(id,ownId,StringComparison.OrdinalIgnoreCase)||
            !Uri.TryCreate(op.DownloadUrl,UriKind.Absolute,out var url)||url.Scheme!="https"||url.UserInfo.Length!=0||!url.IsDefaultPort||
            !ValidNativeArchive(op.Package.FileName,op.Package.Sha256)||Versions.Parse(op.Package.Version)==null||
            (op.Package.Kind=="update"&&(op.Original==null||string.IsNullOrEmpty(op.OriginalDirectory)||!Packages.SafeComponent(op.OriginalDirectory)||
                !ValidNativeArchive(op.Original.FileName,op.Original.Sha256)||Versions.Parse(op.Original.Version) is not { } originalVersion || Versions.Parse(op.Package.Version)!<=originalVersion))||
            (op.Package.Kind=="install"&&(op.Original!=null||op.OriginalDirectory!=null||op.RestoreOriginal)))
            throw new InvalidDataException("Invalid native recovery journal.");
        return op;
    }

    private static bool ValidNativeArchive(string? name,string? hash)=>name!=null&&name.EndsWith(".zip",StringComparison.Ordinal)&&
        Guid.TryParseExact(name[..^4],"N",out _)&&hash is {Length:64}&&hash.All(Uri.IsHexDigit);

    internal sealed record NativeJournalEntry(string FileName,NativeOperation? Operation,string? Error);

    internal NativeJournalEntry[] NativeJournals()
    {
        Directory.CreateDirectory(profileRoot);
        var entries=new List<NativeJournalEntry>();
        foreach(var path in Directory.EnumerateFiles(profileRoot,"native-*.json").OrderBy(p=>p,StringComparer.OrdinalIgnoreCase))
        {
            string name=Path.GetFileName(path);
            try
            {
                var operation=NativePendingFor(Path.GetFileNameWithoutExtension(path)[7..])
                    ??throw new InvalidDataException("Journal disappeared while scanning.");
                entries.Add(new(name,operation,null));
            }
            catch(Exception ex) when(ex is (IOException or InvalidDataException or InvalidOperationException or ArgumentException or System.Text.Json.JsonException or UnauthorizedAccessException))
            {
                entries.Add(new(name,null,ex.GetType().Name));
                api.LogWarn(nameof(Manager),"Cannot read native journal "+name+": "+ex.GetType().Name);
            }
        }
        return entries.ToArray();
    }

    internal NativeOperation[] NativeOperations()=>NativeJournals().Select(e=>e.Operation).OfType<NativeOperation>().ToArray();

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
        if(op.Original==null)return InitialInstallAbsent(target);
        if(installed==null||installed.Version!=op.Original.Version||
            !Path.GetFileName(Path.TrimEndingDirectorySeparator(installed.PluginDirectory)).Equals(op.OriginalDirectory,StringComparison.OrdinalIgnoreCase))return false;
        EnsureUserPlugin(installed);
        EnsureNoOtherPackageDirectories(installed.ID,installed.PluginDirectory);
        var original=await VerifiedArchiveAsync(op.Original.FileName,op.Original.Sha256);
        return await Task.Run(()=>Packages.MatchesDirectory(original,installed.PluginDirectory,allowDiagnosticLogs:op.Original.AllowDiagnosticLogs));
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
        SaveNativeOperation(op with {AwaitingRestart=true});
        RestartNotice("Native package ready",manifest.Name+" "+manifest.Version);
    }

    private async Task WithNativeOperation(string id,Func<NativeOperation,Manifest,string,PluginMetadata?,Task> action)
    {
        var op=NativePendingFor(id)??throw new InvalidOperationException("No pending native operation.");
        if(Modified(id))throw new InvalidOperationException("Restart Flow Launcher before recovery.");
        if(Store.Snapshot().Any(s=>string.Equals(s.PluginId,id,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Plugin is bound to GitHub. Resolve the conflicting source.");
        string input=await VerifiedArchiveAsync(op.Package.FileName,op.Package.Sha256),normalized=NewArchive();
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
        if(op.RestoreOriginal){await ResumeNativeOriginal(op,manifest,installed);return;}
        if(installed!=null&&await TryFinalizeLoadedNative(op,manifest,input,installed))return;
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
        if(op.RestoreOriginal)throw new InvalidOperationException("Original recovery was selected. Resume the saved direction.");
        if(!await NativeOriginalIntact(op,installed,manifest))
            throw new InvalidOperationException("Cannot cancel while native package files conflict with the original state.");
        ClearNativeOperation(op);
        api.ShowMsg("Native recovery cleared","Saved archives retained.");
    });

    internal Task RecoverNative(string id)=>WithNativeOperation(id,async (op,target,_,installed)=>
    {
        if(op.RestoreOriginal){await ResumeNativeOriginal(op,target,installed);return;}
        if(op.Original is not { } backup||installed!=null||PathPresent(Destination(target))||
            op.OriginalDirectory!=null&&PathPresent(Path.Combine(pluginRoot,op.OriginalDirectory)))
            throw new InvalidOperationException("Original backup can only be restored when both package directories are absent.");
        EnsureNoOtherPackageDirectories(op.Package.PluginId);
        if(api.ShowMsgBox("Restore original native package "+op.Package.PluginId+" "+backup.Version+"?","Native recovery",
            MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        var restoring=op with{RestoreOriginal=true,AwaitingRestart=false};
        SaveNativeOperation(restoring);
        await ResumeNativeOriginal(restoring,target,installed);
    });
}
