using Flow.Launcher.Plugin;
using GitHubPluginManager.Core;
using System.IO;
using System.Threading;
using System.Windows;

namespace Flow.Launcher.Plugin.GitHubPluginManager;

internal sealed partial class Manager
{
    internal async Task Rollback(string repo)
    {
        var source = Require(repo);
        EnsureNotPending(source);
        var existing = Installed(source.PluginId) ?? throw new InvalidOperationException("The tracked plugin is not installed.");
        EnsureUserPlugin(existing);
        if (existing.ID == ownId) throw new InvalidOperationException("The manager cannot uninstall itself for rollback. Use its saved ZIP manually.");
        if (Modified(existing.ID)) throw new InvalidOperationException("Restart Flow Launcher before rolling back.");
        var backup = source.Backup ?? throw new InvalidOperationException("No backup is available for this source.");
        string input = VerifiedArchive(backup.FileName, backup.Sha256), normalized = NewArchive();
        try
        {
            var manifest = await Task.Run(() => Packages.Normalize(input, normalized));
            ValidateIdentity(source, manifest);
            if (!string.Equals(existing.ID, manifest.ID, StringComparison.Ordinal) || manifest.Version != backup.Version)
                throw new InvalidDataException("Backup does not match the tracked plugin.");
            if (Versions.Parse(existing.Version) == null) throw new InvalidDataException("Invalid installed version.");
            if (await Task.Run(() => Packages.MatchesDirectory(normalized, existing.PluginDirectory)))
                throw new InvalidOperationException("The saved package is already installed.");
            var current = await MakeBackup(existing);
            var pending = ToPending(normalized, manifest, "rollback") with
            { OriginalDirectory=Path.GetFileName(Path.TrimEndingDirectorySeparator(existing.PluginDirectory)) };
            await EnsureOriginalUnchanged(existing,current,source,CancellationToken.None);
            Store.Put(source with { Pending = pending, Backup = current });
            normalized = "";
            if (!await api.UninstallPluginAsync(existing, false))
                throw new InvalidOperationException("Flow refused uninstall; pending rollback and both backup archives were kept.");
            RestartNotice("Rollback prepared", "Restart, then run ghpm resume " + repo + ". Plugin data files are kept; Flow may reset the action keyword or disabled state.");
        }
        finally { DeleteTemporary(normalized); }
    }

    internal async Task Resume(string repo)
    {
        var source = Require(repo);
        var pending = source.Pending ?? throw new InvalidOperationException("No pending update, replacement or rollback.");
        var installed = Installed(pending.PluginId);
        if (Modified(pending.PluginId)) throw new InvalidOperationException("Restart Flow Launcher before resuming.");
        var input = VerifiedArchive(pending.FileName, pending.Sha256);
        if (pending.Kind == "install")
        {
            await ResumeInitialInstall(source,installed,input);
            return;
        }
        if (pending.Kind == "update")
        {
            if(pending.RestoreOriginal)await ResumeOriginalUpdate(source,installed);
            else await ResumeForwardUpdate(source,installed,input);
            return;
        }
        if (installed != null)
        {
            EnsureUserPlugin(installed);
            EnsureNoOtherPackageDirectories(pending.PluginId,installed.PluginDirectory);
            await EnsureLegacyRecoveryPaths(source,pending,installed.PluginDirectory);
            if (installed.Version == pending.Version &&
                await Task.Run(() => Packages.MatchesDirectory(input, installed.PluginDirectory)))
            {
                Store.Put(source with { Pending = null, Receipt = ReplacementReceipt(pending) });
                api.ShowMsg("Recovery complete", "The saved package is already installed and verified.");
                return;
            }

            var backup = source.Backup ?? throw new InvalidOperationException("The original backup is missing.");
            var original = VerifiedArchive(backup.FileName, backup.Sha256);
            if (installed.Version != backup.Version ||
                !await Task.Run(() => Packages.MatchesDirectory(original, installed.PluginDirectory)))
                throw new InvalidOperationException("The installed files match neither saved package. No files were removed. Inspect the plugin or cancel the operation.");

            if (!await api.UninstallPluginAsync(installed, false))
                throw new InvalidOperationException("Flow refused to remove the verified original; the journal is retained.");
            RestartNotice("Removal prepared", "Restart, then resume " + repo + " again.");
            return;
        }
        string normalized = NewArchive();
        try
        {
            var manifest = await Task.Run(() => Packages.Normalize(input, normalized));
            ValidateIdentity(source, manifest);
            if (manifest.ID != pending.PluginId || manifest.Version != pending.Version)
                throw new InvalidDataException("Pending package identity has changed.");
            EnsureDestinationAvailable(manifest);
            EnsureNoOtherPackageDirectories(pending.PluginId);
            await EnsureLegacyRecoveryPaths(source,pending,null);
            if (!api.InstallPlugin(ToUserPlugin(manifest, repo, normalized), normalized))
                throw new InvalidOperationException("Flow rejected restoration. The pending archive is retained for retry.");
            await VerifyStagedPackage(manifest,normalized);
            Store.Put(source with { Pending = null, Name = manifest.Name, PluginId = manifest.ID, Receipt = ReplacementReceipt(pending) });
            RestartNotice("Restoration ready", manifest.Name + " " + manifest.Version + ". Restart to load it.");
        }
        finally { DeleteTemporary(normalized); }
    }

    internal async Task Recover(string repo)
    {
        var source = Require(repo);
        if (source.Pending == null) throw new InvalidOperationException("No pending operation.");
        if(source.Pending.Kind=="update"&&source.Pending.RestoreOriginal)
        {
            await Resume(repo);
            return;
        }
        if (Installed(source.PluginId) != null || Modified(source.PluginId))
            throw new InvalidOperationException("Restart after removal before recovering the original package.");
        if (source.Pending.Kind=="install") throw new InvalidOperationException("A first installation has no original package to recover. Resume or cancel it.");
        var backup = source.Backup ?? throw new InvalidOperationException("No original backup is available.");
        var input = VerifiedArchive(backup.FileName, backup.Sha256);
        string normalized = NewArchive();
        try
        {
            var manifest = await Task.Run(() => Packages.Normalize(input, normalized));
            ValidateIdentity(source, manifest);
            if (manifest.Version != backup.Version) throw new InvalidDataException("Backup version mismatch.");
            if (api.ShowMsgBox($"Restore the original saved package {manifest.Name} {manifest.Version} instead of the pending package?",
                "Recover original plugin", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            EnsureDestinationAvailable(manifest);
            EnsureNoOtherPackageDirectories(manifest.ID);
            if (source.Pending.Kind == "update")
            {
                string pendingNormalized=NewArchive();
                try
                {
                    var target=await Task.Run(()=>Packages.Normalize(VerifiedArchive(source.Pending.FileName,source.Pending.Sha256),pendingNormalized));
                    ValidateIdentity(source,target);
                    if(target.ID!=source.Pending.PluginId||target.Version!=source.Pending.Version)
                        throw new InvalidDataException("Pending update package identity has changed.");
                    if(PathPresent(Destination(target)))
                        throw new InvalidOperationException("The new plugin directory remains on disk. Resolve the conflict before restoring the original backup.");
                }
                finally { DeleteTemporary(pendingNormalized); }
                string originalPath = Path.Combine(pluginRoot,source.Pending.Prior!.OriginalDirectory);
                if (PathPresent(originalPath))
                    throw new InvalidOperationException("The original plugin directory remains on disk but is not loaded. Resolve it before restoring the backup.");
                var restoring=source with {Pending=source.Pending with {RestoreOriginal=true,AwaitingRestart=false}};
                Store.Put(restoring);
                await ResumeOriginalUpdate(restoring,null);
                return;
            }
            await EnsureLegacyRecoveryPaths(source,source.Pending,null);
            Store.Put(source with { Pending = ToPending(normalized, manifest, "rollback") with { OriginalDirectory=source.Pending.OriginalDirectory } });
            string saved = normalized;
            normalized = "";
            if (!api.InstallPlugin(ToUserPlugin(manifest, repo, saved), saved))
                throw new InvalidOperationException("Flow rejected recovery. The recovery journal is retained.");
            await VerifyStagedPackage(manifest,saved);
            Store.Put(source with { Pending = null, Name = manifest.Name, Receipt = null });
            RestartNotice("Original package restored", manifest.Name + " " + manifest.Version);
        }
        finally { DeleteTemporary(normalized); }
    }

    internal async Task Cancel(string repo)
    {
        var source = Require(repo);
        if (source.Pending == null) throw new InvalidOperationException("No pending operation.");
        var installed = Installed(source.PluginId);
        if(source.Pending.Kind=="install")
        {
            string normalized=NewArchive();
            try
            {
                var target=await Task.Run(()=>Packages.Normalize(VerifiedArchive(source.Pending.FileName,source.Pending.Sha256),normalized));
                ValidateIdentity(source,target);
                if(target.ID!=source.Pending.PluginId||target.Version!=source.Pending.Version||!InitialInstallAbsent(target))
                    throw new InvalidOperationException("Cannot cancel while any installation files remain. Resolve the conflict or resume first.");
                Store.Put(BeforeForwardUpdate(source));
                api.ShowMsg("Pending installation cleared","Saved package retained.");
                return;
            }
            finally { DeleteTemporary(normalized); }
        }
        if(source.Pending.RestoreOriginal)throw new InvalidOperationException("Original recovery was selected. Resume it rather than canceling the saved direction.");
        if (installed == null || Modified(source.PluginId))
            throw new InvalidOperationException("Cannot cancel while the original plugin is absent or awaiting restart. Resume instead.");
        if (source.Pending.Kind == "update")
        {
            string normalized = NewArchive();
            try
            {
                var manifest = await Task.Run(() => Packages.Normalize(VerifiedArchive(source.Pending.FileName,source.Pending.Sha256),normalized));
                ValidateIdentity(source,manifest);
                if (manifest.ID != source.Pending.PluginId || manifest.Version != source.Pending.Version)
                    throw new InvalidDataException("Pending update package identity has changed.");
                if (!await IsOriginalUpdateIntact(source,installed,manifest))
                    throw new InvalidOperationException("Cannot cancel: the original package is not intact or new files are present. Resume or resolve the conflicting installation first.");
                Store.Put(BeforeForwardUpdate(source));
            }
            finally { DeleteTemporary(normalized); }
        }
        else
        {
            EnsureUserPlugin(installed);
            var backup=source.Backup??throw new InvalidOperationException("Missing original backup.");
            if(installed.Version!=backup.Version||!await Task.Run(()=>Packages.MatchesDirectory(VerifiedArchive(backup.FileName,backup.Sha256),installed.PluginDirectory)))
                throw new InvalidOperationException("Original plugin does not match its saved backup. Recovery journal retained.");
            string normalized=NewArchive();
            try
            {
                var target=await Task.Run(()=>Packages.Normalize(VerifiedArchive(source.Pending.FileName,source.Pending.Sha256),normalized));
                ValidateIdentity(source,target);
                if(!Path.TrimEndingDirectorySeparator(installed.PluginDirectory).Equals(Destination(target),StringComparison.OrdinalIgnoreCase)&&PathPresent(Destination(target)))
                    throw new InvalidOperationException("A conflicting pending package directory exists. Resolve it first.");
                EnsureNoOtherPackageDirectories(installed.ID,installed.PluginDirectory);
                await EnsureLegacyRecoveryPaths(source,source.Pending,installed.PluginDirectory);
                Store.Put(source with { Pending = null });
            }
            finally{DeleteTemporary(normalized);}
        }
        api.ShowMsg("Pending operation cleared", "All backup and pending ZIP archives were kept.");
    }
}
