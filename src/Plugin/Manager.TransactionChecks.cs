using Flow.Launcher.Plugin;
using GitHubPluginManager.Core;
using System.IO;
using System.Text.Json;
using System.Threading;

namespace Flow.Launcher.Plugin.GitHubPluginManager;

internal sealed partial class Manager
{
    private static bool SameDirectory(string a,string b)=>Path.TrimEndingDirectorySeparator(a).Equals(Path.TrimEndingDirectorySeparator(b),StringComparison.OrdinalIgnoreCase);

    // Flow may omit a marked or failed plugin from loaded metadata while its files still exist.
    private void EnsureNoOtherPackageDirectories(string id,string? allowed=null,CancellationToken token=default)
    {
        if(!Directory.Exists(pluginRoot)||(File.GetAttributes(pluginRoot)&FileAttributes.ReparsePoint)!=0)
            throw new InvalidOperationException("User plugin root unavailable or redirected.");
        var unknown=new List<string>();
        foreach(var dir in Directory.EnumerateDirectories(pluginRoot))
        {
            token.ThrowIfCancellationRequested();
            if(allowed!=null&&SameDirectory(dir,allowed))continue;
            if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0){unknown.Add(dir);continue;}
            var metadata=Path.Combine(dir,"plugin.json");
            if(!PathPresent(metadata))
            {
                // Nonempty directories without a readable manifest have unknown identity.
                if(Directory.EnumerateFileSystemEntries(dir).Any())unknown.Add(dir);
                continue;
            }
            try
            {
                if((File.GetAttributes(metadata)&FileAttributes.ReparsePoint)!=0||new FileInfo(metadata).Length>1024*1024){unknown.Add(dir);continue;}
                byte[] bytes=File.ReadAllBytes(metadata);
                ReadOnlyMemory<byte> jsonBytes=bytes;
                if(bytes.AsSpan().StartsWith(new byte[]{0xef,0xbb,0xbf}))jsonBytes=jsonBytes[3..];
                using var json=JsonDocument.Parse(jsonBytes);
                var ids=json.RootElement.ValueKind==JsonValueKind.Object
                    ?json.RootElement.EnumerateObject().Where(x=>x.Name.Equals("ID",StringComparison.OrdinalIgnoreCase)).ToArray():[];
                if(ids.Length!=1||ids[0].Value.ValueKind!=JsonValueKind.String||!Packages.ValidId(ids[0].Value.GetString()))
                {unknown.Add(dir);continue;}
                if(string.Equals(ids[0].Value.GetString(),id,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Another package directory for this ID remains on disk: "+dir);
            }
            catch(JsonException){unknown.Add(dir);}
        }
        if(unknown.Count!=0)
            throw new InvalidOperationException("Cannot exclude a conflicting plugin: "+unknown.Count+" nonempty or linked directories have unknown identity. Inspect them before continuing: "+unknown[0]);
    }

    private bool InitialInstallAbsent(Manifest manifest)
    {
        if(Modified(manifest.ID)||Installed(manifest.ID)!=null||PathPresent(Destination(manifest)))return false;
        EnsureNoOtherPackageDirectories(manifest.ID);
        return true;
    }

    private async Task EnsureOriginalUnchanged(PluginMetadata existing,Backup backup,Source source,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var current=Installed(existing.ID);
        if(current==null||current.Version!=existing.Version||current.PluginDirectory!=existing.PluginDirectory||Modified(existing.ID)||Require(source.Repo)!=source)
            throw new InvalidOperationException("Plugin or source changed while preparing backup.");
        EnsureUserPlugin(current);
        EnsureNoOtherPackageDirectories(existing.ID,existing.PluginDirectory,token);
        if(!await Task.Run(()=>Packages.MatchesDirectory(VerifiedArchive(backup.FileName,backup.Sha256,token),existing.PluginDirectory,allowDiagnosticLogs:backup.AllowDiagnosticLogs,token:token),token))
            throw new InvalidOperationException("Original package changed after backup; review again.");
    }

    private async Task EnsureLegacyRecoveryPaths(Source source,Pending pending,string? allowed,CancellationToken token=default)
    {
        async Task CheckArchive(string name,string sha)
        {
            var manifest=await Task.Run(()=>Packages.ValidateCanonical(VerifiedArchive(name,sha,token),token),token);
            ValidateIdentity(source,manifest);
            var path=Destination(manifest);
            if((allowed==null||!SameDirectory(path,allowed))&&PathPresent(path))
                throw new InvalidOperationException("Conflicting package directory remains on disk: "+path);
        }
        if(pending.OriginalDirectory!=null)
        {
            var path=Path.Combine(pluginRoot,pending.OriginalDirectory);
            if((allowed==null||!SameDirectory(path,allowed))&&PathPresent(path))
                throw new InvalidOperationException("Original package directory remains on disk: "+path);
        }
        await CheckArchive(pending.FileName,pending.Sha256);
        if(source.Backup is { } backup)await CheckArchive(backup.FileName,backup.Sha256);
    }

    private void EnsureLoadedUnchanged(PluginMetadata installed)
    {
        var current=Installed(installed.ID);
        if(Modified(installed.ID)||current==null||current.Version!=installed.Version||!SameDirectory(current.PluginDirectory,installed.PluginDirectory))
            throw new InvalidOperationException("Loaded package changed during verification; review again.");
    }

    private async Task<bool> LoadedMatchesPackage(PluginMetadata installed,Manifest manifest,string archive,string? originalDirectory,CancellationToken token=default)
    {
        if(installed.Version!=manifest.Version||!string.Equals(installed.ID,manifest.ID,StringComparison.Ordinal))return false;
        EnsureUserPlugin(installed);
        if(!await Task.Run(()=>Packages.MatchesDirectory(archive,installed.PluginDirectory,allowDiagnosticLogs:true,token:token),token))return false;
        EnsureNoOtherPackageDirectories(installed.ID,installed.PluginDirectory,token);
        string target=Destination(manifest);
        if(!SameDirectory(target,installed.PluginDirectory)&&PathPresent(target))
            throw new InvalidOperationException("The staged target directory also exists.");
        if(originalDirectory!=null)
        {
            string original=Path.Combine(pluginRoot,originalDirectory);
            if(!SameDirectory(original,installed.PluginDirectory)&&PathPresent(original))
                throw new InvalidOperationException("The original package directory remains on disk.");
        }
        EnsureLoadedUnchanged(installed);
        return true;
    }

    private async Task<bool> TryFinalizeLoadedGitHub(Source source,PluginMetadata installed,string archive,CancellationToken token=default)
    {
        var pending=source.Pending!;
        if(pending.RestoreOriginal)
        {
            await ResumeOriginalUpdate(source,installed);
            return true;
        }
        if(installed.Version!=pending.Version)return false;
        var manifest=await ReadRecoveryManifest(archive,pending.PluginId,pending.Version,verifyPayload:false,token:token);
        ValidateIdentity(source,manifest);
        if(!await LoadedMatchesPackage(installed,manifest,archive,pending.Kind=="update"?pending.Prior!.OriginalDirectory:pending.OriginalDirectory,token))return false;
        if(pending.Kind is "replace" or "rollback")await EnsureLegacyRecoveryPaths(source,pending,installed.PluginDirectory,token);
        EnsureLoadedUnchanged(installed);
        if(Require(source.Repo)!=source)throw new InvalidOperationException("Recovery journal changed while checking the loaded package.");
        token.ThrowIfCancellationRequested();
        bool retain=Store.RetainBackups(source);
        Store.Put(source with{Pending=null,Name=manifest.Name,Receipt=ReplacementReceipt(pending),Backup=retain?source.Backup:null});
        if(!retain)ReleaseUnreferencedArchives(source.Backup?.FileName,source.Receipt?.FileName,pending.Prior?.Backup?.FileName,pending.FileName);
        Notify(NoticeKind.Recovery,"Recovery complete",manifest.Name+" "+manifest.Version+" · verified after restart.");
        return true;
    }

    private async Task<bool> TryFinalizeLoadedNative(NativeOperation operation,Manifest manifest,string archive,PluginMetadata installed,CancellationToken token=default)
    {
        if(operation.RestoreOriginal)
        {
            await ResumeNativeOriginal(operation,manifest,installed);
            return true;
        }
        if(!await LoadedMatchesPackage(installed,manifest,archive,operation.OriginalDirectory,token))return false;
        if(NativePendingFor(operation.Package.PluginId)!=operation)throw new InvalidOperationException("Native recovery journal changed during verification.");
        token.ThrowIfCancellationRequested();
        ClearNativeOperation(operation);
        if(!Store.KeepBackups)ReleaseUnreferencedArchives(operation.Original?.FileName,operation.Package.FileName);
        Notify(NoticeKind.Recovery,"Recovery complete",manifest.Name+" "+manifest.Version+" · verified after restart.");
        return true;
    }

    internal Task ReconcileAfterStartup() => Task.Run(ReconcileStartupCore);

    private async Task ReconcileStartupCore()
    {
        var token = lifetime.Token;
        try
        {
            await mutations.WaitAsync(token);
            try
            {
                token.ThrowIfCancellationRequested();
                // A restart flag is useful for display but not proof: a crash can occur before it is saved.
                // Startup only verifies loaded packages; installation and removal require explicit actions.
                foreach(var source in Store.Snapshot().Where(s=>s.Pending!=null))
                {
                    token.ThrowIfCancellationRequested();
                    if(Modified(source.PluginId))continue;
                    try
                    {
                        var installed=Installed(source.PluginId);
                        if(installed==null)continue;
                        var pending=source.Pending!;
                        if(!pending.RestoreOriginal&&installed.Version!=pending.Version)continue;
                        await TryFinalizeLoadedGitHub(source,installed,await VerifiedArchiveAsync(pending.FileName,pending.Sha256,token),token);
                    }
                    catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
                    catch(Exception ex){api.LogWarn(nameof(Manager),"Package still requires recovery: "+ex.Message);}
                }
                foreach(var op in NativeOperations())
                {
                    token.ThrowIfCancellationRequested();
                    if(Modified(op.Package.PluginId))continue;
                    try
                    {
                        var installed=Installed(op.Package.PluginId);
                        if(installed==null||!op.RestoreOriginal&&installed.Version!=op.Package.Version)continue;
                        await WithNativeOperation(op.Package.PluginId,async (saved,target,archive,loaded)=>
                        {
                            if(loaded!=null)await TryFinalizeLoadedNative(saved,target,archive,loaded,token);
                        },verifyPayload:op.RestoreOriginal,token:token);
                    }
                    catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
                    catch(Exception ex){api.LogWarn(nameof(Manager),"Native package still requires recovery: "+ex.Message);}
                }
            }
            finally { mutations.Release(); }
            if (!token.IsCancellationRequested) await RefreshLabelsSafe();
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested) { }
        catch(Exception ex){api.LogWarn(nameof(Manager),"Startup recovery check failed: "+ex.Message);}
    }
}
