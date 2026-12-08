using System.Text.Json;

namespace GitHubPluginManager.Core;

public sealed record SettingsCandidate(string Target,long Size,string? Sha256,bool CustomAdapter,string? Restriction)
{
    public bool Allowed => Restriction==null && Sha256!=null;
    public string Detail => Restriction ?? (CustomAdapter ? "Recognized custom adapter" : "Generic JSON settings");
}

public sealed record SettingsScan(string? Directory,SettingsCandidate[] Files,string? Problem=null,bool Restricted=false)
{
    public int Available => Files.Count(f=>f.Allowed);
    public int Blocked => Files.Count(f=>!f.Allowed);
    public string Summary(int included)
    {
        string status=Available>0 ? included>0?$"Included ({included}/{Available})":$"Available ({Available})":
            Restricted||Blocked>0?"Restricted":Problem!=null?"Unavailable":"None";
        if(Available>0&&Blocked>0)status+=$" · {Blocked} restricted";
        if(Problem!=null&&(Available>0||Blocked>0))status+=" · partial scan";
        return status;
    }
}

public static class SettingsDiscovery
{
    public const int MaxEntries=512, MaxSelectedPerPlugin=30;
    private const long MaxScanBytes=32L*1024*1024;

    // Discovery never selects files, follows links, or retains file contents.
    public static async Task<SettingsScan> ScanAsync(string root,ProfilePlugin plugin,CancellationToken token)
    {
        var results=new List<SettingsCandidate>();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? problem=null;
        int visited=0;long readBudget=0;
        try
        {
            token.ThrowIfCancellationRequested();
            root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            string parent=Path.GetDirectoryName(root)??throw new InvalidDataException("A drive root is not a plugin settings directory.");
            Profiles.SafeLocalPath(parent,Path.GetFileName(root));
            FileAttributes attrs;
            try { attrs=File.GetAttributes(root); }
            catch(FileNotFoundException){return new(root,[]);}
            catch(DirectoryNotFoundException){return new(root,[]);}
            if((attrs&FileAttributes.Directory)==0||(attrs&FileAttributes.ReparsePoint)!=0)
                return new(root,[],"Settings root is not a regular directory.",true);
            async Task Visit(string directory,int depth)
            {
                foreach(var path in Directory.EnumerateFileSystemEntries(directory))
                {
                    token.ThrowIfCancellationRequested();
                    if(++visited>MaxEntries){problem="Scan entry limit reached; not all files were inspected.";return;}
                    string relative=Path.GetRelativePath(root,path).Replace('\\','/');
                    try
                    {
                        if(!seen.Add(relative))
                        {
                            results.RemoveAll(x=>x.Target.Equals(relative,StringComparison.OrdinalIgnoreCase)||x.Target.StartsWith(relative+"/",StringComparison.OrdinalIgnoreCase));
                            results.Add(new(relative,0,null,false,"Ambiguous case-insensitive path."));
                            continue;
                        }
                        var attributes=File.GetAttributes(path);
                        if((attributes&FileAttributes.ReparsePoint)!=0)
                        {results.Add(new(relative,0,null,false,"Linked file or directory is excluded."));continue;}
                        if((attributes&FileAttributes.Directory)!=0)
                        {
                            if(depth>=2){results.Add(new(relative+"/",0,null,false,"Nested directory exceeds portable depth."));continue;}
                            Profiles.ValidateSettingsTarget(relative+"/Settings.json");
                            await Visit(Profiles.SafeLocalPath(root,relative),depth+1);
                            if(visited>MaxEntries)return;
                            continue;
                        }
                        Profiles.ValidateSettingsTarget(relative);
                        Profiles.Relative("settings/"+plugin.Id+"/"+relative);
                        string safe=Profiles.SafeLocalPath(root,relative);
                        long size=new FileInfo(safe).Length;
                        if(size>Profiles.MaxFile){results.Add(new(relative,size,null,false,"File exceeds the 2 MiB limit."));continue;}
                        if(readBudget+size>MaxScanBytes||readBudget>=MaxScanBytes)
                        {results.Add(new(relative,size,null,false,"Scan byte budget exhausted."));problem="Scan byte limit reached.";continue;}
                        int limit=(int)Math.Min(Profiles.MaxFile,MaxScanBytes-readBudget);
                        byte[] bytes;
                        try
                        {
                            await using var input=File.OpenRead(safe);
                            bytes=await Profiles.ReadBoundedAsync(input,limit,token);
                            readBudget+=bytes.Length;
                        }
                        catch {readBudget+=limit;throw;}
                        string hash=Profiles.Hash(bytes);
                        Profiles.ValidateSettingsBytes(bytes,hash);
                        var setting=new ProfileSettings("settings/"+plugin.Id+"/"+relative,relative,hash);
                        bool custom=false;
                        if(SettingsAdapters.Supports(plugin.Id))
                        {
                            try{SettingsAdapters.Validate(plugin with{SettingsMode="custom"},setting,bytes);custom=true;}
                            catch(InvalidDataException){}
                            catch(JsonException){}
                        }
                        results.Add(new(relative,bytes.Length,hash,custom,null));
                    }
                    catch(InvalidDataException ex){results.Add(new(relative,0,null,false,ex.Message));}
                    catch(JsonException){results.Add(new(relative,0,null,false,"Not supported JSON configuration."));}
                    catch(IOException){results.Add(new(relative,0,null,false,"File or directory could not be read."));}
                    catch(UnauthorizedAccessException){results.Add(new(relative,0,null,false,"Access denied."));}
                    catch(ArgumentException){results.Add(new(relative,0,null,false,"Invalid portable path."));}
                }
            }
            await Visit(root,0);
        }
        catch(InvalidDataException ex){return new(root,[],ex.Message,true);}
        catch(IOException){problem="Settings directory could not be read.";}
        catch(UnauthorizedAccessException){problem="Access to settings directory was denied.";}
        catch(ArgumentException){problem="Invalid settings directory.";}
        return new(root,results.OrderBy(x=>x.Target,StringComparer.OrdinalIgnoreCase).ToArray(),problem);
    }

    public static string Mode(IEnumerable<SettingsCandidate> selected)
    {
        var files=selected.ToArray();
        return files.Length==0?"none":files.All(f=>f.Allowed&&f.CustomAdapter)?"custom":"settings";
    }
}
