using Flow.Launcher.Plugin;
using GitHubPluginManager.Core;
using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;

namespace Flow.Launcher.Plugin.GitHubPluginManager;

internal sealed partial class Manager
{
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
}
