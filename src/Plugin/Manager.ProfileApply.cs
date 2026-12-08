using Flow.Launcher.Plugin;
using GitHubPluginManager.Core;
using System.IO;
using System.Threading;
using System.Windows;

namespace Flow.Launcher.Plugin.GitHubPluginManager;

internal sealed partial class Manager
{
    internal async Task<ProfileResult[]> ApplyProfile(LoadedProfile bundle,IReadOnlyCollection<ProfileStep> approved,Action<ProfileResult> progress,CancellationToken token,string? location=null)
    {
        token.ThrowIfCancellationRequested();
        Profiles.Validate(bundle.Profile);
        var selected = approved.Select(s=>s.Plugin.Key).ToArray();
        var approvedByKey = approved.ToDictionary(s=>s.Plugin.Key,StringComparer.OrdinalIgnoreCase);
        var results = new List<ProfileResult>();
        string bundleName="apply-"+Guid.NewGuid().ToString("N")+".zip";
        void Record(ProfileResult result)
        {
            results.Add(result);
            SaveProfileState("last-apply.json",new ProfileJournal(bundle.Revision,bundleName,results.ToArray(),selected.ToArray(),location));
            progress(result);
        }
        // Persist the reviewed flattened bundle so a new session can re-plan, never blindly replay actions.
        Profiles.Export(ProfileStatePath(bundleName),bundle);
        SaveProfileState("last-apply.json",new ProfileJournal(bundle.Revision,bundleName,[],selected.ToArray(),location));
        foreach (var entry in bundle.Profile.Plugins.Where(e=>selected.Contains(e.Key)).OrderBy(e=>string.Equals(e.Id,ownId,StringComparison.OrdinalIgnoreCase)))
        {
            token.ThrowIfCancellationRequested();
            string action = "Review";
            try
            {
                var step = await PlanEntry(entry,token);
                action = step.Action;
                var reviewed = approvedByKey[entry.Key];
                if (step.Action != reviewed.Action || step.Detail != reviewed.Detail ||
                    !SameRelease(step.Release,reviewed.Release) || !SameCatalog(step.Catalog,reviewed.Catalog) || step.ManifestVersion!=reviewed.ManifestVersion ||
                    !SameSettings(step.OriginalSettings,reviewed.OriginalSettings))
                {
                    Record(new(entry.Key,action,"Review","State or release changed after preview; compare again."));
                    continue;
                }
                if (!step.Allowed) { Record(new(entry.Key,action,action=="Skip"?"Satisfied":"Skipped",step.Detail)); continue; }
                string? detail;
                if(step.Action=="Review manager settings")
                {
                    var setting=entry.Settings!.Single();
                    var bytes=bundle.Files[setting.Path];
                    SettingsAdapters.Validate(entry,setting,bytes);
                    var desired=PortableAssets.ParsePreferences(bytes);
                    token.ThrowIfCancellationRequested();
                    if(step.OriginalSettings==null||!step.OriginalSettings.TryGetValue(PortableAssets.ManagerTarget,out var expectedHash)||
                        expectedHash==null||!Store.TrySetPortablePreferences(desired,expectedHash))
                    {
                        Record(new(entry.Key,action,"Review","Manager preferences changed after preview; compare again."));
                        continue;
                    }
                    detail=null;
                }
                else detail=await ExecuteProfileStep(step,token);
                Record(new(entry.Key,action,detail == null ? "Applied" : "Review",detail ?? "Operation completed."));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex) { Record(new(entry.Key,action,"Failed",ex.Message)); }
        }
        return results.ToArray();
    }
    private static bool SameRelease(Selection? a,Selection? b) =>
        a==null?b==null:b!=null&&a.Release.Tag==b.Release.Tag&&a.Assets.SequenceEqual(b.Assets);
    private static bool SameSettings(IReadOnlyDictionary<string,string?>? a,IReadOnlyDictionary<string,string?>? b) =>
        a==null?b==null:b!=null&&a.Count==b.Count&&a.All(x=>b.TryGetValue(x.Key,out var hash)&&string.Equals(x.Value,hash,StringComparison.OrdinalIgnoreCase));
    private static bool SameCatalog(UserPlugin? a,UserPlugin? b) =>
        a==null?b==null:b!=null&&a.ID==b.ID&&a.Version==b.Version&&a.UrlDownload==b.UrlDownload;
    internal string[] ResumeSelection()=>ReadProfileState<ProfileJournal>("last-apply.json")?.Selected??[];
    internal string? ResumeLocation()=>ReadProfileState<ProfileJournal>("last-apply.json")?.Location;
    internal async Task<LoadedProfile> ResumeProfile(CancellationToken token)
    {
        var journal = ReadProfileState<ProfileJournal>("last-apply.json") ?? throw new InvalidOperationException("No previous profile application.");
        if(!journal.Bundle.StartsWith("apply-",StringComparison.Ordinal)||!journal.Bundle.EndsWith(".zip",StringComparison.Ordinal)||
            !Guid.TryParseExact(journal.Bundle[6..^4],"N",out _))throw new InvalidDataException("Invalid profile journal bundle.");
        var bundle = await Profiles.LoadLocalAsync(ProfileStatePath(journal.Bundle),token);
        return bundle with { Revision = journal.Revision };
    }
    private async Task<string?> ExecuteProfileStep(ProfileStep step,CancellationToken token)
    {
        var entry = step.Plugin;
        if (step.Action is "Install from Store" or "Update from Store")
        {
            await InstallStore(entry,step.Catalog!,step.Action=="Update from Store",token);
            return "Native package staged; restart and review remaining preferences.";
        }
        if (step.Action == "Review preferences")
            return ApplyPreferences(entry);
        var repo = entry.Repository!;
        var previous = Store.Find(repo);
        var source = previous ?? new Source(repo);
        if (source.Pending != null) throw new InvalidOperationException("Source has pending operation.");
        var requested = source with { Prerelease=entry.Prerelease??false,AssetPattern=entry.AssetPattern,ReleaseTag=entry.Version is null or "latest"?null:entry.Version };
        if (step.Action is "Track" or "Configure")
        {
            Store.Put(requested); GitHub.Invalidate(repo);
            return step.Action == "Configure" ? ApplyPreferences(entry) : null;
        }
        var selection = await ProfileRelease(requested,entry,token);
        if (selection?.Assets.Count != 1 || !SameRelease(selection,step.Release)) throw new InvalidOperationException("Release selection changed.");
        token.ThrowIfCancellationRequested();
        Store.Put(requested);
        var asset = selection.Assets[0];
        bool completed=false;
        try
        {
            if (step.Action == "Bind" || step.Action == "Adopt")
            {
                completed=step.Action=="Bind"
                    ? await BindExisting(repo,selection.Release,asset,entry.Id,Versions.Parse(step.ManifestVersion),token)
                    : await AdoptExisting(repo,selection.Release,asset,entry.Id,Versions.Parse(step.ManifestVersion),token);
                return completed?ApplyPreferences(entry):"Binding/adoption was declined or no installed match was found.";
            }
            completed=await Apply(repo,selection.Release,asset,false,false,entry.Id,Versions.Parse(step.ManifestVersion),token,allowAdoption:false);
            return completed?"Package staged. Restart Flow Launcher, then review the profile again.":
                "No installation/update performed; check the package or approval.";
        }
        finally
        {
            // Do not discard recovery metadata or roll back an already staged host operation.
            if(!completed&&Store.Find(repo)==requested&&!Modified(entry.Id))
            {
                if(previous==null)Store.Remove(repo);else Store.Put(previous);
                GitHub.Invalidate(repo);
            }
        }
    }
    private async Task InstallStore(ProfilePlugin entry,UserPlugin reviewed,bool update,CancellationToken token)
    {
        var item = StoreCatalog(entry.Id!);
        var existing=Installed(entry.Id);
        if (!SameCatalog(item,reviewed)||(existing!=null)!=update||Modified(entry.Id) ||
            Store.Snapshot().Any(s=>string.Equals(s.PluginId,entry.Id,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Installed state changed; check the profile again.");
        if(existing!=null)
        {
            EnsureUserPlugin(existing);
            if(!SameStoreSource(existing,item)||Versions.Parse(existing.Version) is not { } current||
                Versions.Parse(item.Version) is not { } target||target<=current)
                throw new InvalidOperationException("Native Store update no longer eligible.");
        }
        if (!Uri.TryCreate(item.UrlDownload,UriKind.Absolute,out var uri) || uri.Scheme!="https" || uri.UserInfo.Length!=0 || !uri.IsDefaultPort)
            throw new InvalidDataException("Native catalog download URL is not HTTPS.");
        string raw=NewArchive(),normalized=NewArchive();
        try
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            // Use the host download API and the catalog URL, never a URL supplied by the profile.
            await using (var input=await api.HttpGetStreamAsync(item.UrlDownload,timeout.Token))
            await using (var output=new FileStream(raw,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                byte[] buffer=new byte[81920]; long size=0; int n;
                while ((n=await input.ReadAsync(buffer,timeout.Token))>0)
                { size+=n; if(size>Releases.MaxArchiveBytes) throw new InvalidDataException("Store ZIP too large."); await output.WriteAsync(buffer.AsMemory(0,n),timeout.Token); }
            }
            var manifest=await Task.Run(()=>Packages.Normalize(raw,normalized));
            if (manifest.ID!=entry.Id || manifest.ID!=item.ID || BuiltInIds.Contains(manifest.ID) || manifest.ID==ownId ||
                Versions.Parse(manifest.Version)!=Versions.Parse(item.Version) ||
                entry.Version is not (null or "latest") && Versions.Parse(manifest.Version)!=Versions.Parse(entry.Version))
                throw new InvalidDataException("Native Store ZIP does not match the reviewed catalog ID/version.");
            timeout.Token.ThrowIfCancellationRequested();
            EnsureDestinationAvailable(manifest);
            var fresh=Installed(entry.Id);
            if ((fresh!=null)!=update || Modified(entry.Id) || !SameCatalog(item,StoreCatalog(entry.Id!)) ||
                update&&(fresh!.Version!=existing!.Version||fresh.PluginDirectory!=existing.PluginDirectory||!SameStoreSource(fresh,item)))
                throw new InvalidOperationException("Plugin installation state changed.");
            // Build our own UserPlugin instance from validated catalog/manifest metadata, preserving native source identity.
            var package=new UserPlugin { ID=manifest.ID,Name=manifest.Name,Version=manifest.Version,Language=manifest.Language,
                Author=item.Author,Description=item.Description,Website=item.Website,UrlSourceCode=item.UrlSourceCode,UrlDownload=item.UrlDownload,
                IcoPath=manifest.IcoPath,MinimumAppVersion=manifest.MinimumAppVersion??"",LocalInstallPath=normalized };
            if(update)
            {
                EnsureUserPlugin(fresh!);
                var backup=await MakeBackup(fresh!);
                timeout.Token.ThrowIfCancellationRequested();
                EnsureDestinationAvailable(manifest);
                try
                {
                    if(!await api.UpdatePluginAsync(fresh!,package,normalized))
                        throw new InvalidOperationException("Flow rejected Store update.");
                }
                catch(Exception ex)
                {
                    string retained = normalized;
                    normalized = "";
                    throw new InvalidOperationException("Store update failed; Flow may have partially applied it. Original backup: " +
                        backup.FileName + "; validated new package: " + Path.GetFileName(retained) +
                        ". Both are retained in the manager archive folder. Inspect the installation before retrying.",ex);
                }
            }
            else if(!api.InstallPlugin(package,normalized))throw new InvalidOperationException("Flow Launcher refused native Store installation.");
        }
        finally { DeleteTemporary(raw); DeleteTemporary(normalized); }
    }
}
