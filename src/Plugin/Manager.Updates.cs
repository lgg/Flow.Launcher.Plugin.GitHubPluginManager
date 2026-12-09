using Flow.Launcher.Plugin;
using GitHubPluginManager.Core;
using System.IO;

namespace Flow.Launcher.Plugin.GitHubPluginManager;

internal sealed partial class Manager
{
    private static Source BeforeForwardUpdate(Source staged)
    {
        var prior = staged.Pending?.Prior ?? throw new InvalidOperationException("Missing original update binding.");
        return staged with { PluginId = prior.PluginId, Name = prior.Name, Backup = prior.Backup, Pending = null };
    }

    private async Task<bool> IsOriginalUpdateIntact(Source staged, PluginMetadata existing, Manifest target)
    {
        if (Modified(existing.ID) || PathPresent(Destination(target))) return false;
        var current = Installed(existing.ID);
        if (current == null || current.Version != existing.Version || current.PluginDirectory != existing.PluginDirectory)
            return false;
        EnsureUserPlugin(current);
        if (staged.Pending?.Prior is not { } prior ||
            !Path.GetFileName(Path.TrimEndingDirectorySeparator(existing.PluginDirectory)).Equals(prior.OriginalDirectory,StringComparison.OrdinalIgnoreCase)) return false;
        if (staged.Backup is not { } backup || existing.Version != backup.Version) return false;
        EnsureNoOtherPackageDirectories(existing.ID,existing.PluginDirectory);
        var archive = await VerifiedArchiveAsync(backup.FileName,backup.Sha256);
        return await Task.Run(() => Packages.MatchesDirectory(archive,existing.PluginDirectory,allowDiagnosticLogs:backup.AllowDiagnosticLogs));
    }

    private async Task CompleteForwardUpdate(Source staged,PluginMetadata existing,Manifest manifest,string package,bool notify,Action<string>? progress=null)
    {
        // Flow installs the new directory before removing the old one; false is not proof of no mutation.
        try
        {
            progress?.Invoke("Installing plugin update");
            if (!await api.UpdatePluginAsync(existing,ToUserPlugin(manifest,staged.Repo,package),package))
                throw new InvalidOperationException("Flow rejected the update.");
            progress?.Invoke("Verifying staged installation");
            await VerifyStagedPackage(manifest,package);
        }
        catch (Exception ex)
        {
            bool unchanged = false;
            try { unchanged = await IsOriginalUpdateIntact(staged,existing,manifest); }
            catch (Exception checkError) { api.LogWarn(nameof(Manager),"Cannot prove unchanged update state: " + checkError.GetType().Name); }
            if (unchanged)
            {
                Store.Put(BeforeForwardUpdate(staged));
                throw new InvalidOperationException("Flow rejected the update without changing the installed package. The original source binding was restored; backup retained: " + staged.Backup!.FileName,ex);
            }
            throw new InvalidOperationException("Flow may have partially applied the update. Both packages and the recovery journal are retained. Restart and run ghpm resume " + staged.Repo + ".",ex);
        }
        Store.Put(staged with { Pending = staged.Pending! with { AwaitingRestart=true } });
        if (notify) RestartNotice("Update ready",manifest.Name + " " + manifest.Version);
    }

    private async Task CompleteInitialInstall(Source staged,Manifest manifest,string package,bool notify,Action<string>? progress=null)
    {
        try
        {
            progress?.Invoke("Installing plugin package");
            if (!api.InstallPlugin(ToUserPlugin(manifest,staged.Repo,package),package))
                throw new InvalidOperationException("Flow rejected installation.");
            progress?.Invoke("Verifying staged installation");
            await VerifyStagedPackage(manifest,package);
        }
        catch (Exception ex)
        {
            bool unchanged=false;
            try{unchanged=InitialInstallAbsent(manifest);}
            catch(Exception checkError){api.LogWarn(nameof(Manager),"Cannot prove unchanged install state: "+checkError.GetType().Name);}
            if (unchanged)
            {
                Store.Put(BeforeForwardUpdate(staged));
                throw new InvalidOperationException("Flow rejected installation without leaving files. The original source was restored.",ex);
            }
            throw new InvalidOperationException("Installation may be partial. The saved package and journal are retained; restart and run ghpm resume "+staged.Repo+".",ex);
        }
        Store.Put(staged with { Pending=staged.Pending! with {AwaitingRestart=true} });
        if(notify) RestartNotice("Installation ready",manifest.Name+" "+manifest.Version);
    }

    private async Task ResumeInitialInstall(Source source,PluginMetadata? installed,string input)
    {
        var pending=source.Pending!;
        string normalized=NewArchive();
        try
        {
            var manifest=await Task.Run(()=>Packages.Normalize(input,normalized));
            ValidateIdentity(source,manifest);
            if(manifest.ID!=pending.PluginId||manifest.Version!=pending.Version)
                throw new InvalidDataException("Pending installation package identity has changed.");
            if(installed!=null)
                throw new InvalidOperationException("The loaded files differ from the pending package. Resolve the conflict before resuming.");
            EnsureDestinationAvailable(manifest);
            if(!InitialInstallAbsent(manifest))throw new InvalidOperationException("Initial installation is not absent. Restart or resolve conflicts.");
            await CompleteInitialInstall(source,manifest,input,true);
        }
        finally { DeleteTemporary(normalized); }
    }

    private async Task ResumeForwardUpdate(Source source,PluginMetadata? installed,string input)
    {
        var pending = source.Pending!;
        string normalized = NewArchive();
        try
        {
            var manifest = await Task.Run(() => Packages.Normalize(input,normalized));
            ValidateIdentity(source,manifest);
            if (manifest.ID != pending.PluginId || manifest.Version != pending.Version)
                throw new InvalidDataException("Pending update package identity has changed.");
            if (installed != null)
            {
                EnsureUserPlugin(installed);
                if (!await IsOriginalUpdateIntact(source,installed,manifest))
                    throw new InvalidOperationException("The update left conflicting or changed files. Inspect the old and new plugin directories; no files were removed. Both saved packages remain available.");
                await CompleteForwardUpdate(source,installed,manifest,input,true);
                return;
            }
            string originalPath = Path.Combine(pluginRoot,pending.Prior!.OriginalDirectory);
            if (PathPresent(originalPath))
                throw new InvalidOperationException("The original plugin directory remains on disk but is not loaded. Resolve it before installing another package.");
            EnsureDestinationAvailable(manifest);
            EnsureNoOtherPackageDirectories(manifest.ID);
            if (!api.InstallPlugin(ToUserPlugin(manifest,source.Repo,input),input))
                throw new InvalidOperationException("Flow rejected recovery. The update journal is retained.");
            await VerifyStagedPackage(manifest,input);
            Store.Put(source with { Pending = pending with { AwaitingRestart=true } });
            RestartNotice("Update recovered",manifest.Name + " " + manifest.Version);
        }
        finally { DeleteTemporary(normalized); }
    }
}
