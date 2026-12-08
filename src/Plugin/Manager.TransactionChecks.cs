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
    private void EnsureNoOtherPackageDirectories(string id,string? allowed=null)
    {
        if(!Directory.Exists(pluginRoot)||(File.GetAttributes(pluginRoot)&FileAttributes.ReparsePoint)!=0)
            throw new InvalidOperationException("User plugin root unavailable or redirected.");
        var unknown=new List<string>();
        foreach(var dir in Directory.EnumerateDirectories(pluginRoot))
        {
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
        EnsureNoOtherPackageDirectories(existing.ID,existing.PluginDirectory);
        if(!await Task.Run(()=>Packages.MatchesDirectory(VerifiedArchive(backup.FileName,backup.Sha256),existing.PluginDirectory),token))
            throw new InvalidOperationException("Original package changed after backup; review again.");
    }

    private async Task EnsureLegacyRecoveryPaths(Source source,Pending pending,string? allowed)
    {
        async Task CheckArchive(string name,string sha)
        {
            string normalized=NewArchive();
            try
            {
                var manifest=await Task.Run(()=>Packages.Normalize(VerifiedArchive(name,sha),normalized));
                ValidateIdentity(source,manifest);
                var path=Destination(manifest);
                if((allowed==null||!SameDirectory(path,allowed))&&PathPresent(path))
                    throw new InvalidOperationException("Conflicting package directory remains on disk: "+path);
            }
            finally{DeleteTemporary(normalized);}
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

    internal async Task ReconcileAfterStartup()
    {
        try
        {
            await RunChecked(async () =>
            {
                foreach(var source in Store.Snapshot().Where(s=>s.Pending is { } pending&&(pending.AwaitingRestart||pending.RestoreOriginal)))
                {
                    if(Modified(source.PluginId))continue;
                    try
                    {
                        var installed=Installed(source.PluginId);
                        if(source.Pending!.RestoreOriginal)
                        {
                            if(installed!=null)await ResumeOriginalUpdate(source,installed);
                            continue;
                        }
                        if(installed==null||installed.Version!=source.Pending.Version)continue;
                        EnsureUserPlugin(installed);
                        EnsureNoOtherPackageDirectories(installed.ID,installed.PluginDirectory);
                        var expected=Path.Combine(pluginRoot,installed.Name+"-"+installed.Version);
                        if(!SameDirectory(expected,installed.PluginDirectory)&&PathPresent(expected))continue;
                        var old=Path.Combine(pluginRoot,source.Pending.Prior!.OriginalDirectory);
                        if(!SameDirectory(old,installed.PluginDirectory)&&PathPresent(old))continue;
                        var archive=VerifiedArchive(source.Pending.FileName,source.Pending.Sha256);
                        if(!await Task.Run(()=>Packages.MatchesDirectory(archive,installed.PluginDirectory,allowDiagnosticLogs:true)))continue;
                        Store.Put(source with{Pending=null,Receipt=ReplacementReceipt(source.Pending)});
                    }
                    catch(Exception ex){api.LogWarn(nameof(Manager),"Update still requires recovery: "+ex.Message);}
                }
                foreach(var op in NativeOperations().Where(n=>n.AwaitingRestart||n.RestoreOriginal))
                {
                    if(Modified(op.Package.PluginId))continue;
                    try
                    {
                        var installed=Installed(op.Package.PluginId);
                        if(op.RestoreOriginal)
                        {
                            if(installed!=null)await WithNativeOperation(op.Package.PluginId,(saved,target,_,loaded)=>ResumeNativeOriginal(saved,target,loaded));
                            continue;
                        }
                        if(installed==null||installed.Version!=op.Package.Version)continue;
                        EnsureUserPlugin(installed);
                        EnsureNoOtherPackageDirectories(installed.ID,installed.PluginDirectory);
                        var expected=Path.Combine(pluginRoot,installed.Name+"-"+installed.Version);
                        if(!SameDirectory(expected,installed.PluginDirectory)&&PathPresent(expected))continue;
                        if(op.OriginalDirectory!=null&&PathPresent(Path.Combine(pluginRoot,op.OriginalDirectory)))continue;
                        if(!await Task.Run(()=>Packages.MatchesDirectory(VerifiedArchive(op.Package.FileName,op.Package.Sha256),installed.PluginDirectory,allowDiagnosticLogs:true)))continue;
                        ClearNativeOperation(op);
                    }
                    catch(Exception ex){api.LogWarn(nameof(Manager),"Native update still requires recovery: "+ex.Message);}
                }
            });
        }
        catch(Exception ex){api.LogWarn(nameof(Manager),"Startup recovery check failed: "+ex.Message);}
    }
}
