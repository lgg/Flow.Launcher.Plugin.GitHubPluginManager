using Flow.Launcher.Plugin;
using GitHubPluginManager.Core;
using System.IO;
using System.Threading;
using System.Windows;

namespace Flow.Launcher.Plugin.GitHubPluginManager;

internal sealed partial class Manager
{
    internal async Task<List<ProfileStep>> PlanProfile(PortableProfile profile,CancellationToken token)
    {
        Profiles.Validate(profile);
        if(profile.Plugins.Any(p=>p.Source=="store"))
        {
            try { if((api.GetPluginManifest()?.Count??0)==0)await api.UpdatePluginManifestAsync(false,token); }
            catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
            catch(Exception ex){api.LogWarn(nameof(Manager),"Native catalog refresh failed: "+ex.GetType().Name);}
        }
        var result = new List<ProfileStep>();
        foreach (var entry in profile.Plugins.OrderBy(p=>string.Equals(p.Id,ownId,StringComparison.OrdinalIgnoreCase)))
        {
            token.ThrowIfCancellationRequested();
            try { result.Add(await PlanEntry(entry,token)); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex) { result.Add(new(entry,"Conflict",ex.Message,false)); }
        }
        var selectedIds=profile.Plugins.Where(x=>x.Id!=null).Select(x=>x.Id!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var local in (await Task.Run(LocalInventory,token)).Where(x=>Packages.ValidId(x.Id)&&!selectedIds.Contains(x.Id)))
            result.Add(new(new ProfilePlugin("keep:"+local.Id,local.Name,"manual",local.Id),"Keep","Not in profile; no removal.",false));
        return result;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Repo,Asset Asset,long CredentialGeneration),(DateTimeOffset At,Manifest Manifest)> profileManifests=new();
    private async Task<Manifest> InspectProfilePackage(Source source,Selection selection,ProfilePlugin entry,CancellationToken token)
    {
        var asset=selection.Assets.Single();var generation=GitHub.CredentialGeneration;
        var key=(source.Repo,asset,generation);
        Manifest manifest;
        if(profileManifests.TryGetValue(key,out var cached)&&DateTimeOffset.UtcNow-cached.At<TimeSpan.FromMinutes(5))
            manifest=cached.Manifest;
        else
        {
            string raw=NewArchive(),normalized=NewArchive();
            try
            {
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
                await DownloadPackage(source.Repo,asset,raw,timeout.Token);
                timeout.CancelAfter(TimeSpan.FromMinutes(5));
                manifest=await Task.Run(()=>Packages.Prepare(raw,normalized,timeout.Token),timeout.Token);
                token.ThrowIfCancellationRequested();
                if(GitHub.CredentialGeneration!=generation)throw new InvalidOperationException("GitHub authorization changed; compare the profile again.");
                if(profileManifests.Count>200)profileManifests.Clear();
                profileManifests[key]=(DateTimeOffset.UtcNow,manifest);
            }
            finally{DeleteTemporary(raw);DeleteTemporary(normalized);}
        }
        if(GitHub.CredentialGeneration!=generation)throw new InvalidOperationException("GitHub authorization changed; compare the profile again.");
        ValidateIdentity(source,manifest);
        if(manifest.ID!=entry.Id)throw new InvalidDataException("Profile ID does not match the selected release manifest.");
        var pin=entry.Version is null or "latest"?null:Versions.Parse(entry.Version,true);
        if(pin!=null&&Versions.Parse(manifest.Version)!=pin)throw new InvalidDataException("Pinned release tag and package version disagree.");
        return manifest;
    }

    private async Task<ProfileStep> PlanEntry(ProfilePlugin entry,CancellationToken token)
    {
        ProfileStep Step(string action,string detail,bool allowed=true,Selection? release=null,UserPlugin? catalog=null,string? manifestVersion=null) => new(entry,action,detail,allowed,release,catalog,manifestVersion);
        if (string.Equals(entry.Id,ownId,StringComparison.OrdinalIgnoreCase) ||
            entry.Source=="github" && string.Equals(entry.Repository,SelfRepo,StringComparison.OrdinalIgnoreCase))
        {
            if(string.Equals(entry.Id,ownId,StringComparison.OrdinalIgnoreCase)&&PortableAssets.IsManager(entry.Id)&&entry.Source=="github"&&
                string.Equals(entry.Repository,SelfRepo,StringComparison.OrdinalIgnoreCase)&&
                entry.Settings is {Length:1}&&PortableAssets.IsManagerPreferences(entry.Id,entry.Settings[0].Target))
            {
                if(Modified(ownId))return Step("Restart","Finish the manager update before applying preferences.",false);
                var hash=Profiles.Hash(PortableManagerPreferences());
                return hash.Equals(entry.Settings[0].Sha256,StringComparison.OrdinalIgnoreCase)
                    ?Step("Skip","Manager preferences already match; self-update policy unchanged.",false)
                    :new(entry,"Review manager settings","Apply notification and native label preferences only. No token, sources, binaries or release policy changes.",true,
                        OriginalSettings:new Dictionary<string,string?>{{PortableAssets.ManagerTarget,hash}});
            }
            return Step("Keep","The running manager and its release policy are not modified by a profile; use ghpm self.",false);
        }
        var installed = Installed(entry.Id);
        if (entry.Id != null && Modified(entry.Id)) return Step("Restart","Apply pending host changes before continuing.",false);
        if(entry.Id!=null&&NativePendingFor(entry.Id) is { } native)
            return !native.RestoreOriginal && entry.Source=="store" && entry.Install!=false &&
                (entry.Version is null or "latest" || Versions.Parse(entry.Version)==Versions.Parse(native.Package.Version))
                ?Step("Resume Store operation","Review saved "+native.Package.Kind+" to "+native.Package.Version+" · "+native.Package.Sha256,true,manifestVersion:native.Package.Version)
                :Step("Recovery pending","Saved native operation differs from this profile policy. Resolve it separately using ghpm native-resume / native-cancel.",false);
        if(entry.Source=="manual")
        {
            // Unknown distribution source is never installed or updated by a profile.
            if(installed==null||!IsUserPlugin(installed)||entry.Settings is not {Length:>0})
                return Step("Unsupported","Install or configure this plugin manually.",false);
            if(entry.Enabled!=null||entry.ActionKeywords!=null)
                return Step("Conflict","Manual entries support selected settings only, not host preference changes.",false);
            return PreferenceStep(entry,installed);
        }
        if (entry.Source == "builtin")
        {
            if (installed == null || !BuiltInIds.Contains(installed.ID)) return Step("Conflict","Built-in ID is not available.",false);
            return PreferenceStep(entry,installed);
        }
        bool trackOnly=entry.Source=="github"&&(entry.Install==false||entry.Management=="track");
        if (installed != null&&!trackOnly) EnsureUserPlugin(installed);
        var bound = Store.Snapshot().FirstOrDefault(s=>entry.Id != null && string.Equals(s.PluginId,entry.Id,StringComparison.OrdinalIgnoreCase));
        if (entry.Source == "store")
        {
            if (bound != null) return Step("Conflict","Already linked to GitHub: "+bound.Repo+". Store replacement is not automatic.",false);
            var match = StoreCatalog(entry.Id!);
            if (installed != null)
            {
                if(!SameStoreSource(installed,match))
                    return Step("Review replacement","Installed source cannot be confirmed as the catalog source. Keep it or replace manually.",false);
                var installedStoreVersion=Versions.Parse(installed.Version);var catalogVersion=Versions.Parse(match.Version);
                var pin=entry.Version is null or "latest"?null:Versions.Parse(entry.Version);
                if(pin!=null&&pin!=installedStoreVersion&&pin!=catalogVersion)return Step("Conflict","Requested Store version is not available.",false);
                if(pin!=null&&installedStoreVersion!=null&&pin<installedStoreVersion)return Step("Review replacement","Requested Store version is older; no automatic downgrade.",false);
                if(entry.Install!=false&&installedStoreVersion!=null&&catalogVersion!=null&&catalogVersion>installedStoreVersion&&(pin==null||pin==catalogVersion))
                    return Step("Update from Store",installed.Version+" → "+match.Version,true,catalog:match);
                return PreferenceStep(entry,installed);
            }
            if (entry.Install == false) return Step("Keep","Profile does not request installation.",false);
            if (entry.Version is not (null or "latest") && Versions.Parse(entry.Version) != Versions.Parse(match.Version))
                return Step("Conflict","Requested Store version is not in the current catalog.",false);
            return Step("Install from Store",match.Name+" · "+match.Version,true,catalog:match);
        }
        var repo = entry.Repository!;
        var source = Store.Find(repo);
        if (source?.Pending != null || bound?.Pending != null) return Step("Recovery pending","Finish the existing recovery before applying a profile.",false);
        if (bound != null && bound.Repo != repo || source?.PluginId != null && entry.Id != null && source.PluginId != entry.Id)
            return Step("Conflict","Plugin ID or repository is already bound elsewhere.",false);
        string? pinTag=entry.Version is null or "latest"?null:entry.Version;
        bool configDiff = source == null || source.Prerelease != (entry.Prerelease ?? false) || source.AssetPattern != entry.AssetPattern || source.ReleaseTag!=pinTag;
        if (entry.Install == false || entry.Management == "track")
            return configDiff ? Step("Track","Save source and release policy without installing.") : Step("Skip","Source already tracked.",false);
        var requested = (source ?? new Source(repo)) with { Prerelease = entry.Prerelease ?? false,AssetPattern=entry.AssetPattern,ReleaseTag=pinTag };
        var selection = await ProfileRelease(requested,entry,token);
        if (selection?.Assets.Count != 1) return Step("Conflict","No unique compatible release ZIP. Set the asset filter or select a tag.",false);
        string tag = selection.Release.Tag;
        var manifest=await InspectProfilePackage(requested,selection,entry,token);
        string assetDetail=tag+" · "+selection.Assets[0].Name+" · package "+manifest.Version;
        if (installed == null) return Step("Install from GitHub",repo+" · "+assetDetail,true,selection,manifestVersion:manifest.Version);
        if (source?.PluginId == null)
            return Step(entry.Management == "bind" ? "Bind" : "Adopt","Verify ID against "+assetDetail+"; keep installed files unchanged.",true,selection,manifestVersion:manifest.Version);
        var current = Versions.Parse(installed.Version);
        var target = Versions.Parse(manifest.Version);
        if (current != null && target != null && target > current)
            return Step("Update",installed.Version+" → "+assetDetail+" from linked source.",true,selection,manifestVersion:manifest.Version);
        if (entry.Version is not (null or "latest") && current!=null && target!=null && target<current)
            return Step("Review replacement","Requested GitHub version is older; use explicit Replace if needed.",false);
        if (entry.Management != "bind" && !source.Adopted && !await Task.Run(()=>IsManaged(installed,source),token))
            return Step("Adopt","Accept installed build without reinstalling; verify against "+assetDetail+".",true,selection,manifestVersion:manifest.Version);
        if (configDiff) return Step("Configure","Update source release policy; retain installed files.");
        return PreferenceStep(entry,installed);
    }

    private ProfileStep PreferenceStep(ProfilePlugin entry,PluginMetadata installed)
    {
        var changes=new List<string>();
        var current=new HashSet<string>(installed.ActionKeywords??[],StringComparer.OrdinalIgnoreCase);
        bool keywords = !installed.HideActionKeywordPanel && entry.ActionKeywords != null &&
            !current.SetEquals(entry.ActionKeywords);
        if(keywords)
        {
            var desired=new HashSet<string>(entry.ActionKeywords!,StringComparer.OrdinalIgnoreCase);
            var conflicts=desired.Except(current,StringComparer.OrdinalIgnoreCase)
                .Where(k=>k!="*"&&UniqueMetadata(api.GetAllPlugins().Select(p=>p.Metadata))
                    .Any(p=>!string.Equals(p.ID,installed.ID,StringComparison.OrdinalIgnoreCase)&&(p.ActionKeywords??[]).Contains(k,StringComparer.OrdinalIgnoreCase))).ToArray();
            changes.Add(conflicts.Length>0?"Keyword conflict: "+string.Join(", ",conflicts):
                "Keywords: "+string.Join(", ",current)+" → "+string.Join(", ",desired));
        }
        if(entry.Enabled.HasValue&&entry.Enabled.Value==installed.Disabled)changes.Add(entry.Enabled.Value?"Enable offline":"Disable offline");
        bool settingsChanged=false;
        var originals=new Dictionary<string,string?>(StringComparer.OrdinalIgnoreCase);
        if(entry.Settings is {Length:>0})
        {
            var root=ProfileSettingsDirectory(installed.ID);
            if(root==null)return new(entry,"Conflict","Plugin settings location unavailable or unsupported.",false);
            if(entry.SettingsVersion!=null&&Versions.Parse(entry.SettingsVersion)?.Major!=Versions.Parse(installed.Version)?.Major)
                return new(entry,"Conflict","Settings major version mismatch; review a compatible profile.",false);
            foreach(var setting in entry.Settings)
            {
                if(PortableAssets.IsIcon(entry.Id,setting.Target)&&!PortableAssets.IsIconDestination(entry.Id,Path.GetFileName(root),setting.Target))
                    return new(entry,"Conflict","Unknown icon settings directory.",false);
                var target=Profiles.SafeLocalPath(root,setting.Target);
                if(File.Exists(target)&&new FileInfo(target).Length>Profiles.MaxFile)
                    return new(entry,"Conflict","Local settings file exceeds the safe restore limit.",false);
                string? old=File.Exists(target)?Packages.Hash(target):null;
                originals.Add(setting.Target,old);
                if(!string.Equals(old,setting.Sha256,StringComparison.OrdinalIgnoreCase))
                {settingsChanged=true;changes.Add("Restore "+setting.Target+" offline");}
            }
        }
        if (keywords || entry.Enabled.HasValue && entry.Enabled.Value == installed.Disabled || settingsChanged)
            return new(entry,"Review preferences","Installed "+installed.Version+" · "+string.Join(" · ",changes),true,OriginalSettings:originals);
        return new(entry,"Skip","Already installed; no selected changes.",false);
    }

    private static bool SameStoreSource(PluginMetadata installed,UserPlugin catalog)
    {
        var local=Inventory.Candidate(installed.Website);
        var source=Inventory.Candidate(catalog.UrlSourceCode)??Inventory.Candidate(catalog.Website);
        if(!string.IsNullOrWhiteSpace(installed.Website)&&string.Equals(installed.Website,catalog.Website,StringComparison.OrdinalIgnoreCase))return true;
        return local!=null&&local==source;
    }
    private UserPlugin StoreCatalog(string id)
    {
        var matches = (api.GetPluginManifest() ?? []).Where(x=>string.Equals(x.ID,id,StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count != 1 || matches[0].ID != id) throw new InvalidOperationException("No unique exact native Store catalog ID.");
        var item=matches[0];
        // The host may update its catalog objects in place; compare a detached snapshot of reviewed fields.
        return new UserPlugin
        {
            ID=item.ID,Name=item.Name,Version=item.Version,UrlDownload=item.UrlDownload,
            Website=item.Website,UrlSourceCode=item.UrlSourceCode,Author=item.Author,Description=item.Description
        };
    }
    private Task<Selection?> ProfileRelease(Source source,ProfilePlugin entry,CancellationToken token) =>
        Latest(source,false,token);
}
