using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GitHubPluginManager.Core;

public sealed record ProfilePlugin(string Key, string Name, string Source, string? Id = null,
    string? Repository = null, string? Version = null, string? Management = null,
    bool? Prerelease = null, string? AssetPattern = null, bool? Enabled = null,
    string[]? ActionKeywords = null, ProfileSettings[]? Settings = null, bool? Install = null, string? SettingsMode = null, string? SettingsVersion = null);
public sealed record ProfileSettings(string Path,string Target,string Sha256);
public sealed record PortableProfile(int SchemaVersion,string Name,ProfilePlugin[] Plugins,string[]? Extends = null);
public sealed record LoadedProfile(PortableProfile Profile,IReadOnlyDictionary<string,byte[]> Files,string Revision);
public sealed record ProfileReference(string Repository,string? Ref,string Path,string[]? BlobTail = null)
{
    public static ProfileReference Parse(string input)
    {
        input = input.Trim();
        if (input.StartsWith("https://",StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(input,UriKind.Absolute,out var url) || url.Host != "github.com" ||
                !url.IsDefaultPort || url.UserInfo.Length != 0 || url.Query.Length != 0 || url.Fragment.Length != 0)
                throw new FormatException("Use a GitHub file URL, owner/repo or owner/repo@ref:path.");
            var raw = input[(input.IndexOf("://",StringComparison.Ordinal)+3)..];
            if (raw.Split('/').Select(Uri.UnescapeDataString).Any(s=>s is "." or ".."))
                throw new FormatException("Invalid GitHub profile path.");
            var segments = url.AbsolutePath.Trim('/').Split('/');
            if (segments.Length == 2) return new(Repositories.Parse(input),null,"flow-profile.json");
            if (segments.Length < 5 || segments[2] != "blob")
                throw new FormatException("Use a GitHub blob file URL.");
            var tail = segments.Skip(3).Select(Uri.UnescapeDataString).ToArray();
            if(tail.Length>16)throw new FormatException("Use owner/repo@ref:path for deeply nested profiles.");
            var reference=Create(segments[0]+"/"+segments[1],tail[0],string.Join('/',tail.Skip(1)));
            return reference with { BlobTail=tail };
        }
        int at = input.IndexOf('@');
        if (at < 0) return new(Repositories.Parse(input),null,"flow-profile.json");
        int colon = input.IndexOf(':',at+1);
        if (colon < 0) throw new FormatException("Use owner/repo@ref:path.");
        return Create(input[..at],input[(at+1)..colon],input[(colon+1)..]);
    }
    private static ProfileReference Create(string repo,string reference,string path)
    {
        if (reference.Length is < 1 or > 200 || reference.Any(char.IsControl) ||
            reference.Contains('\\') || reference.Split('/').Any(s => s is "" or "." or ".."))
            throw new FormatException("Invalid Git ref.");
        return new(Repositories.Parse(repo),reference,Profiles.Relative(path));
    }
}

public static class Profiles
{
    public const int MaxJson = 1024*1024, MaxFile = 2*1024*1024, MaxTotal = 24*1024*1024, MaxPlugins = 300;
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, MaxDepth = 32,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    public static string Relative(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\\') || path.EndsWith('/') ||
            path.Split('/').Any(s => s is "." or "..")) throw new InvalidDataException("Invalid profile relative path.");
        return Packages.SafePath(path);
    }
    public static string Resolve(string owner,string relative)
    {
        Relative(owner); Relative(relative);
        int slash = owner.LastIndexOf('/');
        return Relative((slash < 0 ? "" : owner[..(slash+1)]) + relative);
    }
    public static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    public static PortableProfile Parse(byte[] bytes)
    {
        if (bytes.Length > MaxJson) throw new InvalidDataException("Profile JSON exceeds size limit.");
        using var doc = JsonDocument.Parse(bytes,new JsonDocumentOptions { MaxDepth = 32 });
        CheckNames(doc.RootElement);
        var profile = doc.RootElement.Deserialize<PortableProfile>(Options) ?? throw new InvalidDataException("Missing profile.");
        if(profile.Plugins!=null)
            profile=profile with { Plugins=profile.Plugins.Select(p=>p!=null&&p.Source=="github"&&p.Repository!=null?
                p with {Repository=Repositories.Parse(p.Repository)}:p!).ToArray() };
        Validate(profile);
        return profile;
    }
    private static void CheckNames(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in e.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new InvalidDataException("Duplicate JSON member: " + property.Name);
                CheckNames(property.Value);
            }
        }
        else if (e.ValueKind == JsonValueKind.Array) foreach (var item in e.EnumerateArray()) CheckNames(item);
    }
    public static byte[] Serialize(PortableProfile profile)
    {
        Validate(profile);
        var data = JsonSerializer.SerializeToUtf8Bytes(profile,Options);
        if (data.Length > MaxJson) throw new InvalidDataException("Profile JSON exceeds size limit.");
        return data;
    }
    public static void Validate(PortableProfile profile)
    {
        if (profile.SchemaVersion != 1 || string.IsNullOrWhiteSpace(profile.Name) || profile.Name.Length > 160 || profile.Name.Any(char.IsControl) ||
            profile.Plugins == null || profile.Plugins.Length > MaxPlugins || (profile.Extends?.Length ?? 0) > 8)
            throw new InvalidDataException("Unsupported or invalid profile.");
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var repos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in profile.Plugins)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.Key) || entry.Key.Length > 240 ||
                entry.Key.Any(char.IsControl) || !keys.Add(entry.Key) || string.IsNullOrWhiteSpace(entry.Name) || entry.Name.Length > 180 || entry.Name.Any(char.IsControl))
                throw new InvalidDataException("Invalid or duplicate plugin key.");
            if (entry.Id != null && (!Packages.ValidId(entry.Id) || !ids.Add(entry.Id)))
                throw new InvalidDataException("Invalid or duplicate plugin ID.");
            if (entry.Source is not ("store" or "github" or "builtin" or "manual"))
                throw new InvalidDataException("Unknown plugin source.");
            if (entry.Source == "github")
            {
                if (entry.Repository == null || Repositories.Parse(entry.Repository) != entry.Repository || !repos.Add(entry.Repository))
                    throw new InvalidDataException("Invalid or duplicate GitHub source.");
                if (entry.Management is not (null or "track" or "bind" or "managed"))
                    throw new InvalidDataException("Unknown management intent.");
                if (entry.Id == null && (entry.Enabled != null || entry.ActionKeywords != null || entry.Settings is { Length: > 0 }))
                    throw new InvalidDataException("Unbound source cannot contain local plugin preferences.");
                if (entry.Id == null && entry.Install != false)
                    throw new InvalidDataException("An installable GitHub entry requires an exact plugin ID; use install:false for track-only sources.");
                if(entry.Version!="latest"&&!Releases.ValidTag(entry.Version))throw new InvalidDataException("Invalid GitHub release tag.");
                Releases.AssetFilter(entry.AssetPattern);
            }
            else if (entry.Id == null || entry.Repository != null || entry.Management != null ||
                entry.Prerelease != null || entry.AssetPattern != null)
                throw new InvalidDataException("Non-GitHub sources require an ID and no GitHub policy.");
            if (entry.Version != null && (entry.Version.Length is < 1 or > 200 || entry.Version.Any(char.IsControl) ||
                entry.Version != "latest" && entry.Source != "github" && Versions.Parse(entry.Version) == null))
                throw new InvalidDataException("Invalid release policy.");
            var keywords = entry.ActionKeywords ?? [];
            if (keywords.Length > 40 || keywords.Any(k => string.IsNullOrWhiteSpace(k) || k.Length > 80 || k.Any(char.IsWhiteSpace) || k.Any(char.IsControl)) ||
                keywords.Distinct(StringComparer.OrdinalIgnoreCase).Count() != keywords.Length)
                throw new InvalidDataException("Invalid or duplicate action keyword.");
            if (entry.SettingsMode is not (null or "none" or "settings" or "custom") ||
                entry.SettingsVersion != null && Versions.Parse(entry.SettingsVersion) == null)
                throw new InvalidDataException("Invalid settings migration mode or version.");
            var files = entry.Settings ?? [];
            if (entry.SettingsMode == "none" && files.Length != 0)
                throw new InvalidDataException("Settings mode none cannot include files.");
            if (files.Length > 30 || files.Any(s=>s == null) || files.Select(s => s.Target).Distinct(StringComparer.OrdinalIgnoreCase).Count() != files.Length)
                throw new InvalidDataException("Duplicate or too many settings files.");
            foreach (var file in files)
            {
                Relative(file.Path); ValidateSettingsTarget(file.Target,entry.Id);
                if (file.Sha256 == null || file.Sha256.Length != 64 || !file.Sha256.All(Uri.IsHexDigit))
                    throw new InvalidDataException("Settings require a SHA-256 hash.");
            }
        }
        foreach (var parent in profile.Extends ?? []) Relative(parent);
    }
    public static void ValidateSettingsTarget(string target,string? pluginId=null)
    {
        Relative(target);
        var parts=target.Split('/');
        if(parts.Length>3)throw new InvalidDataException("Path exceeds the supported depth of two nested directories.");
        if(PortableAssets.IsManager(pluginId))
        {
            if(!PortableAssets.IsManagerPreferences(pluginId,target))
                throw new InvalidDataException("Manager internal state and credentials are excluded; only portable preferences are supported.");
            return;
        }
        // Preserve the portable allowlist, but explain exactly which rule excludes the entry.
        if(parts.Any(s=>s.EndsWith(".bak",StringComparison.OrdinalIgnoreCase)||s.EndsWith(".backup",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Backup copy; not required for migration of current settings.");
        if(parts.Any(s=>new[]{"token","credential","secret","password"}.Any(k=>s.Contains(k,StringComparison.OrdinalIgnoreCase))))
            throw new InvalidDataException("Name suggests credentials or secrets; not exported.");
        if(parts.Any(s=>new[]{"history","clipboard"}.Any(k=>s.Contains(k,StringComparison.OrdinalIgnoreCase))))
            throw new InvalidDataException("Name suggests private history or clipboard data; not exported.");
        if(parts.Any(s=>s.Contains("cache",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Cache data is not portable.");
        if(parts.Any(s=>s.Contains("backup",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Backup copy; not required for migration of current settings.");
        if(parts.Any(s=>s.Contains("archive",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Archive data is not required for portable settings.");
        if(parts.Any(s=>new[]{"journal","sources.json","profiles.json"}.Any(k=>s.Contains(k,StringComparison.OrdinalIgnoreCase))))
            throw new InvalidDataException("Internal state or operation journal is not portable.");
        if(parts.Any(s=>s.Equals("logs",StringComparison.OrdinalIgnoreCase)||s.Equals("log",StringComparison.OrdinalIgnoreCase)||
            s.Equals("logs.json",StringComparison.OrdinalIgnoreCase)||s.Equals("log.json",StringComparison.OrdinalIgnoreCase)||
            s.EndsWith(".log.json",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Log data is not portable.");
        if(parts.Length==2&&PortableAssets.IsIconDirectory(pluginId,parts[0])&&
            !parts[1].Equals("Settings.json",StringComparison.OrdinalIgnoreCase)&&!PortableAssets.IsIcon(pluginId,target))
            throw new InvalidDataException("Unsupported icon format for this plugin.");
        if(!target.EndsWith(".json",StringComparison.OrdinalIgnoreCase)&&!PortableAssets.IsIcon(pluginId,target))
            throw new InvalidDataException("Unsupported file format; only JSON settings and approved raster icon paths are portable.");
    }
    public static void ValidateSettingsBytes(byte[] data,string sha)
    {
        if (data.Length > MaxFile || !Hash(data).Equals(sha,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Settings size or checksum mismatch.");
        using var doc = ParseSettingsJson(data);
        CheckNames(doc.RootElement);
        if (doc.RootElement.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
            throw new InvalidDataException("Settings must contain a JSON object or array.");
        ScanSecrets(doc.RootElement);
    }
    internal static JsonDocument ParseSettingsJson(byte[] data)
    {
        // Preserve the original bytes and hash, but permit UTF-8 BOM from existing plugins.
        ReadOnlyMemory<byte> json=data;
        if(data.Length>=3&&data[0]==0xef&&data[1]==0xbb&&data[2]==0xbf)json=json[3..];
        return JsonDocument.Parse(json,new JsonDocumentOptions{MaxDepth=32});
    }
    private static void ScanSecrets(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in e.EnumerateObject())
            {
                if (new[]{"password","secret","apikey","api_key","accesstoken","access_token","refreshtoken","refresh_token","credential","authorization","token"}.Any(k => p.Name.Contains(k,StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("Settings contain a possible credential field; exclude this file.");
                // History embedded in an otherwise ordinary Settings.json is not portable either.
                string field=p.Name.Replace("_","").Replace("-","").ToLowerInvariant();
                if(field is "history" or "clipboardhistory" or "searchhistory" or "queryhistory" or "commandhistory" or "recentfiles")
                {
                    bool populated=p.Value.ValueKind switch
                    {
                        JsonValueKind.Array=>p.Value.GetArrayLength()>0,
                        JsonValueKind.Object=>p.Value.EnumerateObject().Any(),
                        JsonValueKind.String=>!string.IsNullOrWhiteSpace(p.Value.GetString()),
                        _=>false
                    };
                    if(populated)throw new InvalidDataException("Settings contain a possible private history field; exclude this file.");
                }
                ScanSecrets(p.Value);
            }
        }
        else if (e.ValueKind == JsonValueKind.Array) foreach (var item in e.EnumerateArray()) ScanSecrets(item);
        else if (e.ValueKind == JsonValueKind.String && e.GetString() is { } value &&
            (value.Contains("github_pat_",StringComparison.Ordinal) || value.Contains("ghp_",StringComparison.Ordinal)))
            throw new InvalidDataException("Settings may contain a GitHub token.");
    }
    public static async Task<LoadedProfile> LoadAsync(string root,Func<string,CancellationToken,Task<byte[]>> read,string revision,CancellationToken token)
    {
        var stack = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
        var plugins = new Dictionary<string,ProfilePlugin>(StringComparer.OrdinalIgnoreCase);
        int total = 0;
        async Task<PortableProfile> Visit(string path,int depth)
        {
            token.ThrowIfCancellationRequested();
            path = Relative(path);
            if (depth > 8 || !stack.Add(path)) throw new InvalidDataException("Profile inheritance cycle or depth limit.");
            if (!visited.Add(path)) { stack.Remove(path); return new(1,"Already loaded",[]); }
            if (visited.Count > 24) throw new InvalidDataException("Too many inherited profiles.");
            var bytes = await read(path,token);
            total = checked(total + bytes.Length);
            if (total > MaxTotal) throw new InvalidDataException("Profile bundle too large.");
            var current = Parse(bytes);
            foreach (var parent in current.Extends ?? []) await Visit(Resolve(path,parent),depth+1);
            foreach (var original in current.Plugins)
            {
                var entry = original with { Settings = original.Settings?.Select(s => s with { Path = Resolve(path,s.Path) }).ToArray() };
                // Complete entry override, not ambiguous field-by-field inheritance.
                string identity = entry.Id ?? entry.Key;
                plugins[identity] = entry;
                if (plugins.Count > MaxPlugins) throw new InvalidDataException("Too many merged plugins.");
            }
            stack.Remove(path);
            return current;
        }
        var top = await Visit(root,0);
        var result = top with { Plugins = plugins.Values.OrderBy(e=>e.Key,StringComparer.OrdinalIgnoreCase).ToArray(), Extends = null };
        Validate(result);
        foreach (var setting in result.Plugins.SelectMany(p=>p.Settings??[]))
        {
            if (!files.TryGetValue(setting.Path,out var data))
            {
                data = await read(setting.Path,token);
                total = checked(total+data.Length);
                if (total > MaxTotal) throw new InvalidDataException("Profile bundle too large.");
                files.Add(setting.Path,data);
            }
        }
        foreach (var plugin in result.Plugins)
            foreach (var setting in plugin.Settings ?? [])
                SettingsAdapters.Validate(plugin,setting,files[setting.Path]);
        if (revision.StartsWith("local ",StringComparison.Ordinal))
            revision="local@"+Hash(Serialize(result));
        return new(result,files,revision);
    }
    public static async Task<LoadedProfile> LoadLocalAsync(string file,CancellationToken token)
    {
        file = Path.GetFullPath(file);
        if (file.EndsWith(".zip",StringComparison.OrdinalIgnoreCase))
        {
            if (new FileInfo(file).Length > MaxTotal) throw new InvalidDataException("Profile ZIP too large.");
            using var zip = ZipFile.OpenRead(file);
            if (zip.Entries.Count > 1000) throw new InvalidDataException("Too many ZIP entries.");
            var entries = new Dictionary<string,ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            long expanded = 0;
            foreach (var entry in zip.Entries)
            {
                var path = Relative(entry.FullName.TrimEnd('/'));
                var attr = unchecked((uint)entry.ExternalAttributes);
                if ((attr & 0x400) != 0 || ((attr >> 16)&0xf000) == 0xa000)
                    throw new InvalidDataException("Links are not allowed in profile ZIP.");
                if (entry.FullName.EndsWith('/')) continue;
                expanded += entry.Length;
                if (expanded > MaxTotal || entry.Length > MaxFile || !entries.TryAdd(path,entry))
                    throw new InvalidDataException("Invalid or oversized profile ZIP.");
            }
            return await LoadAsync("flow-profile.json",async (path,ct) =>
            {
                if (!entries.TryGetValue(path,out var entry)) throw new FileNotFoundException("Missing profile member: " + path);
                using var input = entry.Open();
                return await ReadBoundedAsync(input,MaxFile,ct);
            }, "local ZIP",token);
        }
        string directory = Path.GetDirectoryName(file)!;
        return await LoadAsync(Path.GetFileName(file),async (path,ct) =>
        {
            string target = SafeLocalPath(directory,path);
            await using var stream = File.OpenRead(target);
            return await ReadBoundedAsync(stream,MaxFile,ct);
        },"local JSON",token);
    }
    public static string SafeLocalPath(string root,string relative)
    {
        root = Path.GetFullPath(root);
        Relative(relative);
        // Check the root and all existing ancestors of a child, not only its final component.
        for (var dir = new DirectoryInfo(root); dir != null; dir = dir.Parent)
            if (dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Linked settings/profile root is not supported.");
        var target = root;
        foreach (var segment in relative.Split('/'))
        {
            target = Path.Combine(target,segment);
            if ((Directory.Exists(target) || File.Exists(target)) &&
                (File.GetAttributes(target)&FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Linked profile/settings path is not supported.");
        }
        return target;
    }
    public static async Task<byte[]> ReadBoundedAsync(Stream input,int limit,CancellationToken token)
    {
        using var memory = new MemoryStream();
        byte[] buffer = new byte[81920];
        int n;
        while ((n = await input.ReadAsync(buffer,token)) > 0)
        {
            if (memory.Length+n > limit) throw new InvalidDataException("Profile member exceeds size limit.");
            await memory.WriteAsync(buffer.AsMemory(0,n),token);
        }
        return memory.ToArray();
    }
    public static void Export(string destination,LoadedProfile bundle)
    {
        var data = Serialize(bundle.Profile);
        long total = data.Length;
        var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in bundle.Profile.Plugins)
            foreach (var setting in entry.Settings ?? [])
            {
                if (!bundle.Files.TryGetValue(setting.Path,out var bytes)) throw new InvalidDataException("Missing settings member.");
                SettingsAdapters.Validate(entry,setting,bytes);
                if (expected.Add(setting.Path)) total += bytes.Length;
            }
        if (total > MaxTotal || expected.Count != bundle.Files.Count) throw new InvalidDataException("Invalid or oversized export bundle.");
        if (!destination.EndsWith(".zip",StringComparison.OrdinalIgnoreCase) && bundle.Files.Count != 0)
            throw new InvalidOperationException("Use ZIP export for profiles containing settings.");
        string temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            if (destination.EndsWith(".zip",StringComparison.OrdinalIgnoreCase))
            {
                using var zip = ZipFile.Open(temp,ZipArchiveMode.Create);
                void Write(string name,byte[] content) { using var output = zip.CreateEntry(Relative(name)).Open(); output.Write(content); }
                Write("flow-profile.json",data);
                foreach (var item in bundle.Files.OrderBy(p=>p.Key,StringComparer.OrdinalIgnoreCase))
                {
                    if (item.Key.Equals("flow-profile.json",StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Conflicting ZIP member.");
                    Write(item.Key,item.Value);
                }
            }
            else File.WriteAllBytes(temp,data);
            File.Move(temp,destination,true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
