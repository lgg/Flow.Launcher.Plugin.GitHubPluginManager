using System.Text.Json;
using System.Text.Json.Nodes;

namespace GitHubPluginManager.Core;

public sealed record OfflineFile(string Directory,string Target,string Payload,string Sha256,string? OriginalHash,string? PluginId=null);
public sealed record OfflinePreference(string Id,bool Enabled,bool ExpectedDisabled);
public sealed record OfflineRequest(int SchemaVersion,string FlowDataRoot,int HostPid,long HostStartedUtcTicks,
    OfflineFile[] Files,OfflinePreference[] Preferences);
public sealed record OfflineOutcome(string Status,string Detail);
internal sealed record OfflineChange(string Target,string DesiredHash,string? OriginalHash);
internal sealed record OfflineTransaction(string RequestHash,OfflineChange[] Changes,string Status);

// The helper accepts only manager-staged relative settings targets, not profile-supplied commands.
public static class OfflineSettings
{
    private static readonly JsonSerializerOptions Json = new(){WriteIndented=true,MaxDepth=64};
    private const int HostSettingsLimit=8*1024*1024;
    public static void WriteJson<T>(string path,T value)=>Atomic(path,JsonSerializer.SerializeToUtf8Bytes(value,Json));
    public static T ReadJson<T>(string path,int limit=Profiles.MaxJson)
    {
        var bytes=Read(path,limit);
        var value=JsonSerializer.Deserialize<T>(bytes,Json);
        if(value is null)throw new InvalidDataException("Missing offline journal.");
        return value;
    }
    private static byte[] Read(string path,int limit)
    {
        using var input=File.OpenRead(path);
        if(input.Length>limit)throw new InvalidDataException("Offline file exceeds size limit.");
        using var output=new MemoryStream();
        byte[] buffer=new byte[81920];int n;
        while((n=input.Read(buffer))>0){if(output.Length+n>limit)throw new InvalidDataException("Offline file exceeds size limit.");output.Write(buffer,0,n);}
        return output.ToArray();
    }
    private static void Atomic(string target,byte[] data,Action? beforeReplace=null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        string temporary=target+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {output.Write(data);output.Flush(true);}
            beforeReplace?.Invoke();
            File.Move(temporary,target,true);
        }
        finally{if(File.Exists(temporary))File.Delete(temporary);}
    }
    private static bool ValidHash(string? value)=>value!=null&&value.Length==64&&value.All(Uri.IsHexDigit);
    private static string? CurrentHash(string path,int limit)=>File.Exists(path)?Profiles.Hash(Read(path,limit)):null;
    private static bool EqualHash(string? a,string? b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);

    private static void RequireUnchanged(string target,int max,string? expected,Action ensureHostStopped)
    {
        ensureHostStopped();
        if(!EqualHash(CurrentHash(target,max),expected))
            throw new InvalidOperationException("Settings changed during the transaction: "+Path.GetFileName(target));
    }

    private static void ReplaceChecked(string target,byte[]? data,int max,string? expected,Action ensureHostStopped)
    {
        void Check()=>RequireUnchanged(target,max,expected,ensureHostStopped);
        if(data==null){Check();File.Delete(target);}
        else Atomic(target,data,Check);
        RequireUnchanged(target,max,data==null?null:Profiles.Hash(data),ensureHostStopped);
    }

    private static void ConfirmFinalState(OfflineTransaction tx,Func<string,string> destination,bool restored,Action ensureHostStopped)
    {
        foreach(var change in tx.Changes)
            RequireUnchanged(destination(change.Target),change.Target=="Settings/Settings.json"?HostSettingsLimit:Profiles.MaxFile,
                restored?change.DesiredHash:change.OriginalHash,ensureHostStopped);
    }
    private static string Target(OfflineFile file)
    {
        if(!Packages.SafeComponent(file.Directory)||file.Directory.Contains("GitHubPluginManager",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid or manager-owned settings directory.");
        if(PortableAssets.IsManager(file.PluginId))throw new InvalidDataException("Manager preferences cannot be restored by the offline helper.");
        if(PortableAssets.IsIcon(file.PluginId,file.Target)&&!PortableAssets.IsIconDestination(file.PluginId,file.Directory,file.Target))
            throw new InvalidDataException("Icon destination does not match the known plugin directory.");
        Profiles.ValidateSettingsTarget(file.Target,file.PluginId);
        return "Settings/Plugins/"+file.Directory+"/"+file.Target;
    }
    public static OfflineRequest ReadRequest(string requestPath)
    {
        requestPath=Path.GetFullPath(requestPath);
        var request=ReadJson<OfflineRequest>(requestPath);
        if(request.SchemaVersion!=1||!Path.IsPathFullyQualified(request.FlowDataRoot)||request.HostPid<=0||request.HostStartedUtcTicks<=0||
            request.Files==null||request.Preferences==null||request.Files.Length>300||request.Preferences.Length>300||
            request.Files.Length+request.Preferences.Length==0) throw new InvalidDataException("Invalid offline restore request.");
        string relative=Path.GetRelativePath(request.FlowDataRoot,requestPath).Replace('\\','/');
        var segments=relative.Split('/');
        if(segments.Length!=7||!segments[0].Equals("Settings",StringComparison.OrdinalIgnoreCase)||
            !segments[1].Equals("Plugins",StringComparison.OrdinalIgnoreCase)||
            !segments[2].Contains("GitHubPluginManager",StringComparison.OrdinalIgnoreCase)||
            segments[3]!="portable-profiles"||segments[4]!="offline"||!Guid.TryParseExact(segments[5],"N",out _)||segments[6]!="request.json")
            throw new InvalidDataException("Offline request is outside the manager staging directory.");
        if(!string.Equals(Profiles.SafeLocalPath(request.FlowDataRoot,relative),requestPath,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid offline request path.");
        var targets=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var payloads=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var file in request.Files)
        {
            if(file==null||!ValidHash(file.Sha256)||file.OriginalHash!=null&&!ValidHash(file.OriginalHash)||
                !targets.Add(Target(file))||!payloads.Add(file.Payload)||!file.Payload.StartsWith("payload/",StringComparison.Ordinal))
                throw new InvalidDataException("Invalid or duplicate offline restore entry.");
            Profiles.Relative(file.Payload);
        }
        var ids=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var pref in request.Preferences)
            if(pref==null||!Packages.ValidId(pref.Id)||!ids.Add(pref.Id)||
                pref.Id.Equals("a4e7fc5e-4058-4db4-b0c8-61a7b3493f25",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Invalid or manager-owned host preference.");
        return request;
    }
    public static OfflineOutcome Rollback(string requestPath,Action ensureHostStopped)
    {
        var request=ReadRequest(requestPath);
        string stage=Path.GetDirectoryName(Path.GetFullPath(requestPath))!;
        string Local(string path)=>Profiles.SafeLocalPath(stage,path);
        string Destination(string path)=>Profiles.SafeLocalPath(request.FlowDataRoot,path);
        ensureHostStopped();
        using var exclusive=new FileStream(Local("restore.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        string statePath=Local("transaction.json");
        var tx=ReadJson<OfflineTransaction>(statePath);
        if(tx.RequestHash!=Profiles.Hash(Read(requestPath,Profiles.MaxJson)))throw new InvalidDataException("Restore request changed.");
        if(tx.Status=="rolled back")return new("Rolled back","Already rolled back.");
        if(tx.Status is not ("complete" or "prepared" or "rolling back"))throw new InvalidDataException("Unsupported transaction state.");
        var expected=request.Files.Select(Target).Concat(request.Preferences.Length==0?Array.Empty<string>():new[]{"Settings/Settings.json"}).ToArray();
        if(tx.Changes==null||!tx.Changes.Select(x=>x.Target).SequenceEqual(expected,StringComparer.Ordinal))throw new InvalidDataException("Invalid rollback targets.");
        for(int i=0;i<tx.Changes.Length;i++)
        {
            var change=tx.Changes[i];int max=change.Target=="Settings/Settings.json"?HostSettingsLimit:Profiles.MaxFile;
            if(i<request.Files.Length&&(!EqualHash(change.DesiredHash,request.Files[i].Sha256)||!EqualHash(change.OriginalHash,request.Files[i].OriginalHash)))
                throw new InvalidDataException("Rollback journal hash mismatch.");
            if(!EqualHash(CurrentHash(Local("backup/"+i+".json"),max),change.OriginalHash))throw new InvalidDataException("Backup checksum mismatch.");
            var actual=CurrentHash(Destination(change.Target),max);
            if(!EqualHash(actual,change.OriginalHash)&&!EqualHash(actual,change.DesiredHash))throw new InvalidOperationException("Settings changed since restore; automatic rollback would overwrite newer data.");
        }
        ensureHostStopped();
        WriteJson(statePath,tx with{Status="rolling back"});
        for(int i=tx.Changes.Length-1;i>=0;i--)
        {
            ensureHostStopped();
            var change=tx.Changes[i];int max=change.Target=="Settings/Settings.json"?HostSettingsLimit:Profiles.MaxFile;
            string target=Destination(change.Target);
            var actual=CurrentHash(target,max);
            if(EqualHash(actual,change.OriginalHash))continue;
            if(!EqualHash(actual,change.DesiredHash))throw new InvalidOperationException("Settings changed during rollback.");
            ReplaceChecked(target,change.OriginalHash==null?null:Read(Local("backup/"+i+".json"),max),max,change.DesiredHash,ensureHostStopped);
        }
        ConfirmFinalState(tx,Destination,false,ensureHostStopped);
        ensureHostStopped();
        WriteJson(statePath,tx with{Status="rolled back"});
        return new("Rolled back","Original settings restored. Backups retained.");
    }

    public static OfflineOutcome Apply(string requestPath,Action ensureHostStopped)
    {
        var request=ReadRequest(requestPath);
        string stage=Path.GetDirectoryName(Path.GetFullPath(requestPath))!;
        string Local(string path)=>Profiles.SafeLocalPath(stage,path);
        string Destination(string path)=>Profiles.SafeLocalPath(request.FlowDataRoot,path);
        ensureHostStopped();
        string requestHash=Profiles.Hash(Read(requestPath,Profiles.MaxJson));
        string statePath=Local("transaction.json");
        using var exclusive=new FileStream(Local("restore.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        OfflineTransaction tx;
        if(File.Exists(statePath))
        {
            tx=ReadJson<OfflineTransaction>(statePath);
            if(tx.RequestHash!=requestHash)throw new InvalidDataException("Offline request changed after preparation.");
            if(tx.Status=="complete")return new("Complete","Already restored. Backups retained.");
            if(tx.Status=="rolled back")return new("Rolled back","Prior restore was rolled back. Prepare a new request.");
            if(tx.Status=="rolling back")throw new InvalidOperationException("Rollback interrupted. Resume rollback, not restore, before preparing a new request.");
            if(tx.Status!="prepared")throw new InvalidDataException("Unknown transaction state.");
        }
        else
        {
            var changes=new List<OfflineChange>();
            long bytes=0;
            void Prepare(string target,byte[] desired,string? expected)
            {
                ensureHostStopped();
                string path=Destination(target);
                int max=target=="Settings/Settings.json"?HostSettingsLimit:Profiles.MaxFile;
                var original=File.Exists(path)?Read(path,max):null;
                var actual=original==null?null:Profiles.Hash(original);
                if(!EqualHash(actual,expected))throw new InvalidOperationException("Local settings changed after preview: "+target+". Prepare a new restore.");
                bytes+=desired.Length+(original?.Length??0);
                if(bytes>Profiles.MaxTotal*2L)throw new InvalidDataException("Offline restore exceeds total size limit.");
                int index=changes.Count;
                if(original!=null)Atomic(Local("backup/"+index+".json"),original);
                Atomic(Local("desired/"+index+".json"),desired);
                changes.Add(new(target,Profiles.Hash(desired),actual));
            }
            foreach(var file in request.Files)
            {
                var data=Read(Local(file.Payload),Profiles.MaxFile);
                SettingsAdapters.Validate(new ProfilePlugin("offline","Offline settings","manual",file.PluginId),
                    new ProfileSettings(file.Payload,file.Target,file.Sha256),data);
                Prepare(Target(file),data,file.OriginalHash);
            }
            if(request.Preferences.Length>0)
            {
                var current=Read(Destination("Settings/Settings.json"),HostSettingsLimit);
                var document=JsonNode.Parse(current,documentOptions:new JsonDocumentOptions{MaxDepth=64}) as JsonObject
                    ??throw new InvalidDataException("Unsupported host settings document.");
                var plugins=document["PluginSettings"]?["Plugins"] as JsonObject
                    ??throw new InvalidDataException("Unsupported Flow Launcher plugin settings schema.");
                foreach(var pref in request.Preferences)
                {
                    if(plugins[pref.Id] is not JsonObject record||record["ID"]?.GetValue<string>()!=pref.Id||
                        record["Disabled"]?.GetValue<bool>()!=pref.ExpectedDisabled)
                        throw new InvalidOperationException("Host plugin preference changed or is missing: "+pref.Id);
                    record["Disabled"]=!pref.Enabled;
                }
                Prepare("Settings/Settings.json",JsonSerializer.SerializeToUtf8Bytes(document,Json),Profiles.Hash(current));
            }
            tx=new(requestHash,changes.ToArray(),"prepared");
            WriteJson(statePath,tx);
        }
        var expectedTargets=request.Files.Select(Target).Concat(request.Preferences.Length==0?Array.Empty<string>():new[]{"Settings/Settings.json"}).ToArray();
        if(tx.Changes==null||!tx.Changes.Select(x=>x.Target).SequenceEqual(expectedTargets,StringComparer.Ordinal)||
            tx.Changes.Any(x=>!ValidHash(x.DesiredHash)||x.OriginalHash!=null&&!ValidHash(x.OriginalHash)))
            throw new InvalidDataException("Offline journal target mismatch.");
        for(int i=0;i<request.Files.Length;i++)
            if(!EqualHash(tx.Changes[i].DesiredHash,request.Files[i].Sha256)||!EqualHash(tx.Changes[i].OriginalHash,request.Files[i].OriginalHash))
                throw new InvalidDataException("Offline journal does not match approved file hashes.");
        // Check all saved bytes and current targets before changing anything.
        for(int i=0;i<tx.Changes.Length;i++)
        {
            var change=tx.Changes[i];int max=change.Target=="Settings/Settings.json"?HostSettingsLimit:Profiles.MaxFile;
            if(!EqualHash(CurrentHash(Local("desired/"+i+".json"),max),change.DesiredHash)||
                !EqualHash(CurrentHash(Local("backup/"+i+".json"),max),change.OriginalHash))
                throw new InvalidDataException("Offline staging or backup checksum mismatch.");
            var actual=CurrentHash(Destination(change.Target),max);
            if(!EqualHash(actual,change.OriginalHash)&&!EqualHash(actual,change.DesiredHash))
                throw new InvalidOperationException("Local settings changed since preparation. Backups retained: "+change.Target);
        }
        try
        {
            for(int i=0;i<tx.Changes.Length;i++)
            {
                ensureHostStopped();
                var change=tx.Changes[i];int max=change.Target=="Settings/Settings.json"?HostSettingsLimit:Profiles.MaxFile;
                var target=Destination(change.Target);var current=CurrentHash(target,max);
                if(EqualHash(current,change.DesiredHash))continue;
                if(!EqualHash(current,change.OriginalHash))throw new InvalidOperationException("Settings changed during restore.");
                ReplaceChecked(target,Read(Local("desired/"+i+".json"),max),max,change.OriginalHash,ensureHostStopped);
            }
            ConfirmFinalState(tx,Destination,true,ensureHostStopped);
            ensureHostStopped();
            WriteJson(statePath,tx with{Status="complete"});
            return new("Complete","Restored "+tx.Changes.Length+" settings files; original backups retained.");
        }
        catch
        {
            // Persist the rollback direction before touching any original bytes.
            ensureHostStopped();
            WriteJson(statePath,tx with{Status="rolling back"});
            for(int i=tx.Changes.Length-1;i>=0;i--)
            {
                ensureHostStopped();
                var change=tx.Changes[i];int max=change.Target=="Settings/Settings.json"?HostSettingsLimit:Profiles.MaxFile;
                var target=Destination(change.Target);var current=CurrentHash(target,max);
                if(EqualHash(current,change.OriginalHash))continue;
                if(!EqualHash(current,change.DesiredHash))throw new InvalidOperationException("External settings change prevents automatic rollback; backups retained.");
                ReplaceChecked(target,change.OriginalHash==null?null:Read(Local("backup/"+i+".json"),max),max,change.DesiredHash,ensureHostStopped);
            }
            ConfirmFinalState(tx,Destination,false,ensureHostStopped);
            WriteJson(statePath,tx with{Status="rolled back"});
            throw;
        }
    }
}
