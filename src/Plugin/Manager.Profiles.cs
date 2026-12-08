using Flow.Launcher.Plugin;
using GitHubPluginManager.Core;
using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Windows;

namespace Flow.Launcher.Plugin.GitHubPluginManager;

internal sealed record ProfileStep(ProfilePlugin Plugin,string Action,string Detail,bool Allowed,Selection? Release = null,UserPlugin? Catalog = null,string? ManifestVersion=null,IReadOnlyDictionary<string,string?>? OriginalSettings=null);
internal sealed record ProfileResult(string Key,string Action,string Status,string Detail);
internal sealed record SavedProfile(string Name,string Location,string? LastAppliedRevision = null,string? LastComparedRevision = null);
internal sealed record ProfileJournal(string Revision,string Bundle,ProfileResult[] Results,string[] Selected,string? Location = null);

internal sealed partial class Manager
{
    private static readonly JsonSerializerOptions ProfileStateJson = new() { WriteIndented = true, MaxDepth = 40 };
    private string ProfileStatePath(string name)
    {
        Directory.CreateDirectory(profileRoot);
        return Profiles.SafeLocalPath(profileRoot,name);
    }
    private void SaveProfileState<T>(string name,T value)
    {
        string path = ProfileStatePath(name), temp = path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using (var stream = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            { JsonSerializer.Serialize(stream,value,ProfileStateJson); stream.Flush(true); }
            File.Move(temp,path,true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    private T? ReadProfileState<T>(string name)
    {
        var path = ProfileStatePath(name);
        if (!File.Exists(path)) return default;
        if (new FileInfo(path).Length > Profiles.MaxTotal) throw new InvalidDataException("Profile state exceeds size limit.");
        return JsonSerializer.Deserialize<T>(File.ReadAllBytes(path),ProfileStateJson);
    }
    internal SavedProfile[] SavedProfiles() => ReadProfileState<SavedProfile[]>("saved.json") ?? [];
    internal void SaveProfileReference(string name,string location)
    {
        name = name.Trim(); location = location.Trim();
        if (name.Length is < 1 or > 100 || location.Length is < 1 or > 2048 || name.Any(char.IsControl) || location.Any(char.IsControl))
            throw new InvalidDataException("Enter a valid profile name and location.");
        if (!Path.IsPathFullyQualified(location)) ProfileReference.Parse(location);
        var previous = SavedProfiles();
        var existing = previous.FirstOrDefault(x=>x.Name.Equals(name,StringComparison.OrdinalIgnoreCase));
        var entries = previous.Where(x=>!x.Name.Equals(name,StringComparison.OrdinalIgnoreCase)).Append(
            new SavedProfile(name,location,existing?.Location == location ? existing.LastAppliedRevision : null,existing?.Location == location ? existing.LastComparedRevision : null)).OrderBy(x=>x.Name).ToArray();
        if (entries.Length > 100) throw new InvalidDataException("Too many saved profiles.");
        SaveProfileState("saved.json",entries);
    }
    internal void RemoveProfileReference(string name) =>
        SaveProfileState("saved.json",SavedProfiles().Where(x=>!x.Name.Equals(name,StringComparison.OrdinalIgnoreCase)).ToArray());
    internal void RememberProfileComparison(string location,string revision,bool satisfied)
    {
        if(string.IsNullOrWhiteSpace(location))return;
        var entries=SavedProfiles();
        if(!entries.Any(x=>x.Location==location))return;
        var journal=ReadProfileState<ProfileJournal>("last-apply.json");
        bool applied=satisfied&&journal?.Location==location&&journal.Revision==revision&&journal.Selected.Length>0&&
            journal.Results.Any(x=>x.Status is "Applied" or "Review");
        SaveProfileState("saved.json",entries.Select(x=>x.Location!=location?x:x with
            { LastComparedRevision=revision,LastAppliedRevision=applied?revision:x.LastAppliedRevision }).ToArray());
    }
    internal async Task<LoadedProfile> LoadProfile(string location,CancellationToken token)
    {
        location = location.Trim();
        if (Path.IsPathFullyQualified(location)) return await Profiles.LoadLocalAsync(location,token);
        return await GitHub.LoadProfileAsync(ProfileReference.Parse(location),token);
    }

    internal async Task<PortableProfile> ExportProfileAsync(CancellationToken token)
    {
        try { if((api.GetPluginManifest()?.Count??0)==0)await api.UpdatePluginManifestAsync(false,token); }
        catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
        catch(Exception ex){api.LogWarn(nameof(Manager),"Catalog unavailable during profile export: "+ex.GetType().Name);}
        api.SaveAppAllSettings();
        return ExportProfile();
    }
    internal PortableProfile ExportProfile()
    {
        var local = LocalInventory();
        IReadOnlyList<UserPlugin> catalog;
        try { catalog = api.GetPluginManifest() ?? []; }
        catch { catalog = []; }
        var sources = Store.Snapshot();
        var metadata = UniqueMetadata(api.GetAllPlugins().Select(x=>x.Metadata))
            .Where(x=>Packages.ValidId(x.ID)).GroupBy(x=>x.ID,StringComparer.OrdinalIgnoreCase)
            .Where(x=>x.Count()==1).ToDictionary(x=>x.Key,x=>x.Single(),StringComparer.OrdinalIgnoreCase);
        var result = new List<ProfilePlugin>();
        foreach (var row in local)
        {
            if (!Packages.ValidId(row.Id)) continue;
            var bound = sources.FirstOrDefault(s=>string.Equals(s.PluginId,row.Id,StringComparison.OrdinalIgnoreCase));
            if(!metadata.TryGetValue(row.Id,out var plugin)||(!row.UserPlugin&&row.Status!="Built-in"&&bound!=null))
            {
                if(bound!=null)
                    result.Add(new(row.Id,row.Name,"github",row.Id,bound.Repo,bound.ReleaseTag??"latest","track",bound.Prerelease,bound.AssetPattern,Install:false));
                else result.Add(new(row.Id,row.Name,"manual",row.Id));
                continue;
            }
            var matches = catalog.Where(c=>string.Equals(c.ID,row.Id,StringComparison.OrdinalIgnoreCase)).ToArray();
            string kind = row.Status == "Built-in" ? "builtin" : !row.UserPlugin ? "manual" : bound != null ? "github" :
                matches.Length == 1 && (string.IsNullOrWhiteSpace(plugin.Website)||SameStoreSource(plugin,matches[0])) ? "store" : "manual";
            bool github = kind == "github";
            result.Add(new(row.Id,row.Name,kind,row.Id,github ? bound!.Repo : null,
                github ? bound!.ReleaseTag??"latest" : kind=="store"?"latest":null,
                github ? row.Managed ? "managed" : "bind" : null,
                github ? bound!.Prerelease : null,github ? bound!.AssetPattern : null,
                kind == "manual" ? null : !plugin.Disabled,
                kind == "manual" || plugin.HideActionKeywordPanel ? null : plugin.ActionKeywords?.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                SettingsVersion: Versions.Parse(plugin.Version)!=null?plugin.Version:null));
        }
        foreach (var source in sources.Where(s=>!result.Any(p=>p.Repository == s.Repo || s.PluginId != null && string.Equals(p.Id,s.PluginId,StringComparison.OrdinalIgnoreCase))))
            result.Add(new(source.PluginId ?? source.Repo,source.Name ?? source.Repo,"github",source.PluginId,source.Repo,source.ReleaseTag??"latest",
                "track",source.Prerelease,source.AssetPattern,Install:false));
        return new(1,"Flow Launcher setup",result.OrderBy(p=>p.Key,StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private (string? Root,string? Problem,bool Restricted) ResolveProfileSettings(string? id)
    {
        if(string.Equals(id,ownId,StringComparison.OrdinalIgnoreCase))
            return (null,"Manager credentials and internal state are excluded.",true);
        try
        {
            var plugin=Installed(id);
            if(plugin==null)return (null,"Plugin is not installed.",false);
            if(Modified(id))return (null,"Restart Flow Launcher before reading settings.",false);
            if(!BuiltInIds.Contains(plugin.ID)&&!IsUserPlugin(plugin))return (null,"External or unsupported plugin location.",true);
            if(string.IsNullOrWhiteSpace(plugin.PluginSettingsDirectoryPath))return (null,"Host did not expose a settings directory.",false);
            if(!Path.IsPathFullyQualified(plugin.PluginSettingsDirectoryPath))
                return (null,"Host settings path is not absolute.",true);
            var root=Path.GetFullPath(Path.Combine(api.GetDataDirectory(),"Settings","Plugins"));
            string directory=Path.TrimEndingDirectorySeparator(Path.GetFullPath(plugin.PluginSettingsDirectoryPath));
            string relative=Path.GetRelativePath(root,directory);
            if(!Packages.SafeComponent(relative))return (null,"Settings directory is outside the supported host root.",true);
            if(relative.Contains("GitHubPluginManager",StringComparison.OrdinalIgnoreCase)||
                string.Equals(directory,Path.GetDirectoryName(profileRoot),StringComparison.OrdinalIgnoreCase))
                return (null,"Manager-owned settings directory is excluded.",true);
            var safe=Profiles.SafeLocalPath(root,relative);
            // Never export/restore a folder shared by different plugin identities.
            foreach(var other in UniqueMetadata(api.GetAllPlugins().Select(p=>p.Metadata)))
            {
                if(string.Equals(other.ID,plugin.ID,StringComparison.OrdinalIgnoreCase)||
                    string.IsNullOrWhiteSpace(other.PluginSettingsDirectoryPath)||
                    !Path.IsPathFullyQualified(other.PluginSettingsDirectoryPath))continue;
                string otherPath;
                try{otherPath=Path.TrimEndingDirectorySeparator(Path.GetFullPath(other.PluginSettingsDirectoryPath));}
                catch(ArgumentException){continue;}
                if(string.Equals(otherPath,safe,StringComparison.OrdinalIgnoreCase))
                    return (null,"Multiple plugin IDs share this settings directory.",true);
            }
            return (safe,null,false);
        }
        catch(InvalidDataException ex){return (null,ex.Message,true);}
        catch(InvalidOperationException ex){return (null,ex.Message,true);}
        catch(IOException){return (null,"Settings path could not be read.",false);}
        catch(UnauthorizedAccessException){return (null,"Settings path access denied.",false);}
        catch(ArgumentException){return (null,"Invalid settings path.",false);}
    }
    internal string? ProfileSettingsDirectory(string id)=>ResolveProfileSettings(id).Root;

    internal byte[] PortableManagerPreferences()=>PortableAssets.SerializePreferences(Store.PortablePreferences());

    internal async Task<SettingsScan> DiscoverProfileSettings(ProfilePlugin plugin,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(string.Equals(plugin.Id,ownId,StringComparison.OrdinalIgnoreCase)&&PortableAssets.IsManager(plugin.Id))
        {
            var bytes=PortableManagerPreferences();
            return new(null,[new(PortableAssets.ManagerTarget,bytes.Length,Profiles.Hash(bytes),true,null,IsGenerated:true)],
                Note:"Generated preferences: update notifications and native plugin labels only. Tokens, source receipts, archives and journals are never exported.");
        }
        if(plugin.Source=="github"&&(plugin.Install==false||plugin.Management=="track"))
            return new(null,[],"Track-only sources do not migrate settings.",true);
        var resolved=ResolveProfileSettings(plugin.Id);
        if(resolved.Root==null)return new(null,[],resolved.Problem,resolved.Restricted);
        return await Task.Run(()=>SettingsDiscovery.ScanAsync(resolved.Root,plugin,token),token);
    }

    internal async Task<(ProfileSettings Setting,byte[] Bytes)> ReadDiscoveredSetting(ProfilePlugin plugin,SettingsCandidate candidate,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!candidate.Allowed)throw new InvalidOperationException("Restricted settings cannot be exported.");
        (ProfileSettings Setting,byte[] Bytes) value;
        if(PortableAssets.IsManagerPreferences(plugin.Id,candidate.Target)&&string.Equals(plugin.Id,ownId,StringComparison.OrdinalIgnoreCase))
        {
            var bytes=PortableManagerPreferences();
            value=(new ProfileSettings("settings/"+plugin.Id+"/"+candidate.Target,candidate.Target,Profiles.Hash(bytes)),bytes);
        }
        else
        {
            var root=ProfileSettingsDirectory(plugin.Id??"")??throw new InvalidOperationException("Settings location is unavailable.");
            value=await ReadExportSetting(plugin,Profiles.SafeLocalPath(root,candidate.Target),token);
        }
        if(!string.Equals(value.Setting.Sha256,candidate.Sha256,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Settings changed since scanning: "+candidate.Target+". Read current setup again.");
        return value;
    }

    internal async Task<(ProfileSettings Setting,byte[] Bytes)> ReadExportSetting(ProfilePlugin plugin,string path,CancellationToken token)
    {
        var root=ProfileSettingsDirectory(plugin.Id ?? "") ?? throw new InvalidOperationException("Plugin settings location is unavailable.");
        string target=Path.GetRelativePath(root,Path.GetFullPath(path)).Replace('\\','/');
        Profiles.ValidateSettingsTarget(target,plugin.Id);
        if(PortableAssets.IsIcon(plugin.Id,target)&&!PortableAssets.IsIconDestination(plugin.Id,Path.GetFileName(root),target))
            throw new InvalidDataException("Unknown icon settings directory.");
        var safe=Profiles.SafeLocalPath(root,target);
        await using var stream=File.OpenRead(safe);
        var bytes=await Profiles.ReadBoundedAsync(stream,Profiles.MaxFile,token);
        var hash=Profiles.Hash(bytes);
        string relative="settings/"+plugin.Id+"/"+target;
        var setting=new ProfileSettings(relative,target,hash);
        SettingsAdapters.Validate(plugin with{SettingsMode="settings"},setting,bytes);
        return (setting,bytes);
    }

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
        foreach(var local in LocalInventory().Where(x=>Packages.ValidId(x.Id)&&!selectedIds.Contains(x.Id)))
            result.Add(new(new ProfilePlugin("keep:"+local.Id,local.Name,"manual",local.Id),"Keep","Not in profile; no removal.",false));
        return result;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Repo,Asset Asset),(DateTimeOffset At,Manifest Manifest)> profileManifests=new();
    private async Task<Manifest> InspectProfilePackage(Source source,Selection selection,ProfilePlugin entry,CancellationToken token)
    {
        var asset=selection.Assets.Single();var key=(source.Repo,asset);
        Manifest manifest;
        if(profileManifests.TryGetValue(key,out var cached)&&DateTimeOffset.UtcNow-cached.At<TimeSpan.FromMinutes(5))
            manifest=cached.Manifest;
        else
        {
            string raw=NewArchive(),normalized=NewArchive();
            try
            {
                await GitHub.DownloadAsync(source.Repo,asset,raw,token);
                manifest=await Task.Run(()=>Packages.Normalize(raw,normalized),token);
                token.ThrowIfCancellationRequested();
                if(profileManifests.Count>200)profileManifests.Clear();
                profileManifests[key]=(DateTimeOffset.UtcNow,manifest);
            }
            finally{DeleteTemporary(raw);DeleteTemporary(normalized);}
        }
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
        if (entry.Management != "bind" && !source.Adopted && !IsManaged(installed,source))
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
        return matches[0];
    }
    private Task<Selection?> ProfileRelease(Source source,ProfilePlugin entry,CancellationToken token) =>
        Latest(source,false,token);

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
    internal async Task<string> StageOfflineRestore(LoadedProfile bundle,IReadOnlyCollection<ProfileStep> approved,CancellationToken token)
    {
        api.SaveAppAllSettings();
        string dataRoot=Path.GetFullPath(api.GetDataDirectory());
        var directory=ProfileStatePath("offline/"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var files=new List<OfflineFile>();
        var preferences=new List<OfflinePreference>();
        long total=0;
        foreach(var reviewed in approved)
        {
            token.ThrowIfCancellationRequested();
            var entry=reviewed.Plugin;
            if(entry.Id==null||entry.Id==ownId)continue;
            var step=await PlanEntry(entry,token);
            if(reviewed.Action!="Review preferences") continue;
            if(step.Action!="Review preferences"||step.Detail!=reviewed.Detail||!SameSettings(step.OriginalSettings,reviewed.OriginalSettings))
                throw new InvalidOperationException("Preferences or settings changed after preview for "+entry.Name+". Compare again.");
            var installed=Installed(entry.Id)??throw new InvalidOperationException("Plugin disappeared.");
            if(entry.Enabled.HasValue&&entry.Enabled.Value==installed.Disabled)
                preferences.Add(new(entry.Id,entry.Enabled.Value,installed.Disabled));
            if(entry.Settings is not {Length:>0})continue;
            if(entry.SettingsVersion!=null&&Versions.Parse(entry.SettingsVersion)?.Major!=Versions.Parse(installed.Version)?.Major)
                throw new InvalidOperationException("Settings major version mismatch for "+entry.Name+". Review a compatible profile.");
            string root=ProfileSettingsDirectory(entry.Id)??throw new InvalidOperationException("Settings directory unavailable.");
            foreach(var setting in entry.Settings)
            {
                var target=Profiles.SafeLocalPath(root,setting.Target);
                if(File.Exists(target)&&new FileInfo(target).Length>Profiles.MaxFile)throw new InvalidDataException("Local settings file too large.");
                string? old=File.Exists(target)?Packages.Hash(target):null;
                if(reviewed.OriginalSettings==null||!reviewed.OriginalSettings.TryGetValue(setting.Target,out var expected)||
                    !string.Equals(old,expected,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Settings changed after preview: "+setting.Target+". Compare again.");
                if(old?.Equals(setting.Sha256,StringComparison.OrdinalIgnoreCase)==true)continue;
                if(!bundle.Files.TryGetValue(setting.Path,out var bytes))throw new InvalidDataException("Missing settings member.");
                SettingsAdapters.Validate(entry,setting,bytes);
                total+=bytes.Length;if(total>Profiles.MaxTotal)throw new InvalidDataException("Settings bundle too large.");
                string payload="payload/"+files.Count+".json";
                string staged=Profiles.SafeLocalPath(directory,payload);
                Directory.CreateDirectory(Path.GetDirectoryName(staged)!);
                await File.WriteAllBytesAsync(staged,bytes,token);
                files.Add(new(Path.GetFileName(root),setting.Target,payload,setting.Sha256,old,entry.Id));
            }
        }
        if(files.Count+preferences.Count==0)throw new InvalidOperationException("No selected installed settings or enabled-state changes to restore.");
        using var host=Process.GetCurrentProcess();
        string request=Profiles.SafeLocalPath(directory,"request.json");
        OfflineSettings.WriteJson(request,new OfflineRequest(1,dataRoot,host.Id,host.StartTime.ToUniversalTime().Ticks,files.ToArray(),preferences.ToArray()));
        OfflineSettings.ReadRequest(request);
        SaveProfileState("last-offline.json",request);
        return request;
    }
    internal string? LastOfflineRestore()=>ReadProfileState<string>("last-offline.json");
    internal void LaunchOfflineRestore(string request,bool rollback=false)
    {
        OfflineSettings.ReadRequest(request);
        string arch=RuntimeInformation.ProcessArchitecture switch{Architecture.X64=>"win-x64",Architecture.Arm64=>"win-arm64",_=>throw new PlatformNotSupportedException("Offline restore helper supports x64 and Arm64.")};
        string ownPath=Installed(ownId)?.PluginDirectory??throw new InvalidOperationException("Manager installation path unavailable.");
        string helper=Profiles.SafeLocalPath(ownPath,"Restore/"+arch+"/GitHubPluginManager.ProfileRestore.exe");
        if(!File.Exists(helper))throw new FileNotFoundException("Offline restore helper is missing from this build.");
        var start=new ProcessStartInfo(helper){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(helper)!};
        start.ArgumentList.Add(request);
        if(rollback)start.ArgumentList.Add("--rollback");
        using var child=Process.Start(start)??throw new InvalidOperationException("Unable to start offline restore helper.");
    }

    private string? ApplyPreferences(ProfilePlugin entry)
    {
        var installed = Installed(entry.Id);
        if (installed == null || Modified(entry.Id)) return "Restart or install before restoring preferences.";
        var remaining = new List<string>();
        if (entry.ActionKeywords != null && !installed.HideActionKeywordPanel)
        {
            var desired = new HashSet<string>(entry.ActionKeywords,StringComparer.OrdinalIgnoreCase);
            var current = new HashSet<string>(installed.ActionKeywords??[],StringComparer.OrdinalIgnoreCase);
            var other = UniqueMetadata(api.GetAllPlugins().Select(p=>p.Metadata))
                .Where(p=>!string.Equals(p.ID,installed.ID,StringComparison.OrdinalIgnoreCase))
                .SelectMany(p=>p.ActionKeywords??[]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var conflicts = desired.Except(current,StringComparer.OrdinalIgnoreCase).Where(k=>k!="*" && other.Contains(k)).ToArray();
            if (conflicts.Length>0) remaining.Add("Keyword conflict: "+string.Join(", ",conflicts));
            else
            {
                foreach(var keyword in desired.Except(current,StringComparer.OrdinalIgnoreCase)) api.AddActionKeyword(installed.ID,keyword);
                foreach(var keyword in current.Except(desired,StringComparer.OrdinalIgnoreCase)) api.RemoveActionKeyword(installed.ID,keyword);
                api.SaveAppAllSettings();
            }
        }
        if (entry.ActionKeywords != null && installed.HideActionKeywordPanel)
            remaining.Add("Keywords are owned by this plugin; use its settings adapter.");
        if (entry.Enabled.HasValue && entry.Enabled.Value==installed.Disabled) remaining.Add("Enabled state requires offline restore.");
        if(entry.Settings is {Length:>0})
        {
            var root=ProfileSettingsDirectory(installed.ID);
            if(root==null || entry.Settings.Any(s=>
            {
                var path=Profiles.SafeLocalPath(root,s.Target);
                return !File.Exists(path)||new FileInfo(path).Length>Profiles.MaxFile||!Packages.Hash(path).Equals(s.Sha256,StringComparison.OrdinalIgnoreCase);
            }))remaining.Add("Selected settings require offline restore review.");
        }
        return remaining.Count==0 ? null : string.Join(" ",remaining);
    }
}
