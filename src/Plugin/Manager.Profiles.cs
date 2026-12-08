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
        return await Task.Run(ExportProfile,token);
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
