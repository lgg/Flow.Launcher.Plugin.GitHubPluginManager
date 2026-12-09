using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace GitHubPluginManager.Core;

public static class Repositories
{
    private static readonly Regex Segment = new(@"^[A-Za-z0-9][A-Za-z0-9_.-]{0,99}$", RegexOptions.CultureInvariant);
    public static string Parse(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new FormatException("Repository is required.");
        value = value.Trim().TrimEnd('/');
        if (value.Contains('\\') || value.Contains('%')) throw new FormatException("Invalid repository path.");
        if (value.Contains("://", StringComparison.Ordinal))
        {
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
                !uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || !uri.IsDefaultPort ||
                uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
                throw new FormatException("Enter a GitHub repository URL or owner/repo.");
            // Reject dot segments before URI normalization can silently change the repository.
            var rawPath = value[(value.IndexOf("://", StringComparison.Ordinal) + 3)..];
            if (rawPath.Split('/').Any(s => s is "." or "..")) throw new FormatException("Invalid repository path.");
            value = uri.AbsolutePath.Trim('/');
        }
        var segments = value.Split('/');
        if (segments.Length != 2) throw new FormatException("Enter owner/repo, not a release or file URL.");
        if (segments[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            segments[1] = segments[1][..^4];
        if (segments.Any(x => !Segment.IsMatch(x) || x is "." or ".."))
            throw new FormatException("Invalid GitHub repository name.");
        return string.Join('/', segments).ToLowerInvariant();
    }
}

public static class Versions
{
    public static Version? Parse(string? input, bool tag = false)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var s = input.Trim();
        if (tag)
        {
            if (s.StartsWith('v') || s.StartsWith('V')) s = s[1..];
            s = s.Split('-', '+')[0];
        }
        return Version.TryParse(s, out var v)
            ? new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision))
            : null;
    }
}

public sealed record Asset(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("browser_download_url")] string DownloadUrl,
    [property: JsonPropertyName("size")] long Size,
    [property: JsonPropertyName("digest")] string? Digest,
    [property: JsonPropertyName("state")] string? State,
    [property: JsonPropertyName("id")] long Id = 0);

public sealed record Release(
    [property: JsonPropertyName("tag_name")] string Tag,
    [property: JsonPropertyName("draft")] bool Draft,
    [property: JsonPropertyName("prerelease")] bool Prerelease,
    [property: JsonPropertyName("published_at")] DateTimeOffset? Published,
    [property: JsonPropertyName("assets")] List<Asset> Assets);

public sealed record Selection(Release Release, IReadOnlyList<Asset> Assets);

public static class Releases
{
    public const long MaxArchiveBytes = 256L * 1024 * 1024;
    public static bool ValidTag(string? tag) => tag==null || tag.Length is >0 and <=200 &&
        !tag.Any(char.IsControl) && !tag.Any(char.IsWhiteSpace) && !tag.Contains('\\') &&
        tag.Split('/').All(s=>s is not ("" or "." or ".."));
    public static Regex? AssetFilter(string? pattern) =>
        string.IsNullOrWhiteSpace(pattern) ? null : pattern.Length > 256
            ? throw new FormatException("Asset filter must be at most 256 characters.")
            : new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public static Selection? Select(IEnumerable<Release> releases, Source source, string architecture)
    {
        var filter = AssetFilter(source.AssetPattern);
        foreach (var release in releases.Where(r => r != null && !string.IsNullOrWhiteSpace(r.Tag) && !r.Draft && (source.Prerelease || (!r.Prerelease && !LooksPrerelease(r.Tag))))
                     .OrderByDescending(r => r.Published ?? DateTimeOffset.MinValue))
        {
            var assets = (release.Assets ?? []).Where(a =>
                a != null && !string.IsNullOrWhiteSpace(a.Name) && !string.IsNullOrWhiteSpace(a.DownloadUrl) && a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                a.State == "uploaded" && a.Size > 0 && a.Size <= MaxArchiveBytes &&
                (filter == null || filter.IsMatch(a.Name)) &&
                IsCompatible(a.Name, architecture)).ToList();
            if (assets.Count > 0) return new(release, assets);
        }
        return null;
    }

    public static bool LooksPrerelease(string? tag) => tag != null &&
        Regex.IsMatch(tag, @"(?:^|[-_.+])(?:alpha|beta|rc|preview|nightly|dev|canary)(?:[0-9]|[-_.+]|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool IsCompatible(string name, string architecture)
    {
        var normalized = name.ToLowerInvariant();
        // These explicit non-Windows markers never match Windows packages.
        if (Regex.IsMatch(normalized, @"(^|[_. -])(linux|macos|darwin|osx|android|freebsd|ios)([_. -]|$)")) return false;
        var arch = Regex.Match(normalized, @"(^|[_. -])(arm64|aarch64|x64|amd64|x86_64|x86|i386|win32|win64|armv7|armhf)([_. -]|$)");
        if (!arch.Success) return true;
        var value = arch.Groups[2].Value;
        return architecture.ToLowerInvariant() switch
        {
            "arm64" => value is "arm64" or "aarch64",
            "x86" => value is "x86" or "i386" or "win32",
            "x64" => value is "x64" or "amd64" or "x86_64" or "win64",
            _ => false
        };
    }
}

public sealed record Backup(string FileName, string Sha256, string Version, DateTimeOffset Created, bool AllowDiagnosticLogs = false);
public sealed record PriorUpdateBinding(string? PluginId, string? Name, Backup? Backup, string OriginalDirectory);
public sealed record Pending(string FileName, string Sha256, string Version, string PluginId, string Kind, PriorUpdateBinding? Prior = null, string? OriginalDirectory = null, bool AwaitingRestart = false, bool RestoreOriginal = false);
public sealed record Source(string Repo, string? PluginId = null, string? Name = null,
    bool Prerelease = false, string? AssetPattern = null, Backup? Backup = null, Pending? Pending = null, Backup? Receipt = null, bool Adopted = false, string? ReleaseTag = null, bool? KeepBackups=null);
public sealed record DownloadPolicy(int IdleMinutes=5,int TotalMinutes=10)
{
    public const int DefaultIdleMinutes=5;
    public const int DefaultTotalMinutes=10;
    public const int MaxMinutes=120;
    public TimeSpan Idle=>TimeSpan.FromMinutes(IdleMinutes);
    public TimeSpan Total=>TimeSpan.FromMinutes(TotalMinutes);
    public bool IsValid=>IdleMinutes is >=1 and <=MaxMinutes && TotalMinutes is >=1 and <=MaxMinutes && IdleMinutes<=TotalMinutes;
    public void Validate()
    {
        if(!IsValid)throw new ArgumentOutOfRangeException(nameof(IdleMinutes),"Use 1–120 whole minutes; no-progress timeout must not exceed the total download timeout.");
    }
}
public enum NoticeKind { Progress, ReviewComplete, SourceChanges, RestartRequired, Recovery, BatchResult }
public sealed record NotificationPreferences(bool Progress=false,bool ReviewComplete=false,bool SourceChanges=false,
    bool RestartRequired=true,bool Recovery=false,bool BatchResult=true)
{
    public bool Allows(NoticeKind kind)=>kind switch
    {
        NoticeKind.Progress=>Progress,NoticeKind.ReviewComplete=>ReviewComplete,NoticeKind.SourceChanges=>SourceChanges,
        NoticeKind.RestartRequired=>RestartRequired,NoticeKind.Recovery=>Recovery,NoticeKind.BatchResult=>BatchResult,
        _=>false
    };
}
public sealed record State(List<Source> Sources, bool Watch = false, bool ShowLabels = true,
    int DownloadIdleMinutes=DownloadPolicy.DefaultIdleMinutes,int DownloadTotalMinutes=DownloadPolicy.DefaultTotalMinutes,
    DateTimeOffset? LastBackgroundCheck=null,DateTimeOffset? ApiPauseUntil=null,
    bool KeepBackups=true,NotificationPreferences? Notifications=null);

public sealed class StateStore
{
    private readonly object gate = new();
    private readonly object writeGate = new();
    private readonly string file;
    private State state;
    private long revision;
    private long sourceRevision;
    private readonly Dictionary<string,long> repositoryRevisions=new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,long> bindingRevisions=new(StringComparer.OrdinalIgnoreCase);
    public long PluginBindingRevision(string id) { lock(gate)return bindingRevisions.GetValueOrDefault(id); }
    public long SourceRevision { get { lock (gate) return sourceRevision; } }
    public long RepositoryRevision(string repo)
    {
        lock(gate)return repositoryRevisions.GetValueOrDefault(repo);
    }
    public long Revision { get { lock (gate) return revision; } }
    public StateStore(string directory)
    {
        Directory.CreateDirectory(directory);
        file = Path.Combine(directory, "sources.json");
        state = File.Exists(file)
            ? JsonSerializer.Deserialize<State>(File.ReadAllText(file)) ?? throw new InvalidDataException("Invalid source store.")
            : new State([]);
        if (state.Sources == null || state.Sources.Any(s => s == null || !ValidSource(s)) ||
            state.Sources.Select(s => s.Repo).Distinct(StringComparer.OrdinalIgnoreCase).Count() != state.Sources.Count ||
            state.Sources.Where(s => s.PluginId != null).Select(s => s.PluginId).Distinct(StringComparer.OrdinalIgnoreCase).Count() != state.Sources.Count(s => s.PluginId != null))
            throw new InvalidDataException("Invalid or duplicate tracked repositories.");
    }

    private static bool ValidSource(Source s)
    {
        if (Repositories.Parse(s.Repo) != s.Repo) return false;
        Releases.AssetFilter(s.AssetPattern);
        return Releases.ValidTag(s.ReleaseTag) && (!s.Adopted || s.PluginId != null) && (s.PluginId == null || Packages.ValidId(s.PluginId)) &&
            (s.Backup == null || (ValidArchive(s.Backup.FileName, s.Backup.Sha256) && Versions.Parse(s.Backup.Version) != null)) &&
            (s.Receipt == null || (s.PluginId != null && ValidArchive(s.Receipt.FileName, s.Receipt.Sha256) && Versions.Parse(s.Receipt.Version) != null)) &&
            ValidPending(s);
    }

    private static bool ValidPending(Source source)
    {
        if (source.Pending is not { } pending) return true;
        if (source.PluginId == null || source.PluginId != pending.PluginId ||
            !ValidArchive(pending.FileName,pending.Sha256) || Versions.Parse(pending.Version) == null)
            return false;
        if (pending.OriginalDirectory!=null && !Packages.SafeComponent(pending.OriginalDirectory))return false;
        if (pending.RestoreOriginal && pending.Kind!="update")return false;
        if (pending.Kind == "install") return pending.Prior is { OriginalDirectory: "" } installPrior &&
            (installPrior.PluginId == source.PluginId || installPrior.PluginId == null && source.Receipt == null && !source.Adopted) &&
            installPrior.Backup == source.Backup;
        if (source.Backup == null) return false;
        if (pending.Kind is "replace" or "rollback") return pending.Prior == null;
        return pending.Kind == "update" && pending.Prior is { } prior &&
            !string.IsNullOrEmpty(prior.OriginalDirectory) && Packages.SafeComponent(prior.OriginalDirectory) &&
            (prior.PluginId == source.PluginId || prior.PluginId == null && source.Receipt == null && !source.Adopted) &&
            Versions.Parse(source.Backup.Version) is { } originalVersion &&
            Versions.Parse(pending.Version) is { } targetVersion && targetVersion > originalVersion &&
            (prior.Backup == null || ValidArchive(prior.Backup.FileName,prior.Backup.Sha256) && Versions.Parse(prior.Backup.Version) != null);
    }

    private static bool ValidArchive(string name, string hash) =>
        !string.IsNullOrEmpty(name) && name.EndsWith(".zip", StringComparison.Ordinal) &&
        Guid.TryParseExact(name[..^4], "N", out _) &&
        hash != null && Regex.IsMatch(hash, @"\A[0-9a-fA-F]{64}\z", RegexOptions.CultureInvariant);

    public IReadOnlyList<Source> Snapshot()
    {
        lock (gate) return state.Sources.ToArray();
    }
    public Source? Find(string repo) { lock(gate) return state.Sources.FirstOrDefault(s => s.Repo == repo); }
    public bool Watch { get { lock (gate) return state.Watch; } }
    public DateTimeOffset? LastBackgroundCheck { get { lock(gate)return state.LastBackgroundCheck; } }
    public DateTimeOffset? ApiPauseUntil { get { lock(gate)return state.ApiPauseUntil; } }
    public void RecordBackgroundCheck(DateTimeOffset at){lock(writeGate)Save(state with{LastBackgroundCheck=at});}
    public void RecordApiPause(DateTimeOffset until){lock(writeGate)if(state.ApiPauseUntil is not { } old||until>old)Save(state with{ApiPauseUntil=until});}
    public bool ShowLabels { get { lock (gate) return state.ShowLabels; } }
    public bool KeepBackups { get { lock(gate)return state.KeepBackups; } }
    public NotificationPreferences Notifications { get { lock(gate)return state.Notifications??new(); } }
    public bool RetainBackups(Source source){lock(gate)return source.KeepBackups??state.KeepBackups;}
    public void SetOperationPreferences(bool backups,NotificationPreferences notifications)
    {
        ArgumentNullException.ThrowIfNull(notifications);
        lock(writeGate)Save(state with{KeepBackups=backups,Notifications=notifications});
    }
    // Network limits are local to this machine and are not part of portable plugin profiles.
    public DownloadPolicy Downloads
    {
        get
        {
            lock(gate)
            {
                var policy=new DownloadPolicy(state.DownloadIdleMinutes,state.DownloadTotalMinutes);
                return policy.IsValid?policy:new DownloadPolicy();
            }
        }
    }
    public void SetDownloadPolicy(DownloadPolicy policy)
    {
        policy.Validate();
        lock(writeGate)Save(state with { DownloadIdleMinutes=policy.IdleMinutes,DownloadTotalMinutes=policy.TotalMinutes });
    }
    public PortableAssets.ManagerPreferences PortablePreferences()
    { lock(gate) return new(state.Watch,state.ShowLabels); }
    public void SetPortablePreferences(PortableAssets.ManagerPreferences preferences)
    { lock(writeGate) Save(state with { Watch=preferences.Watch,ShowLabels=preferences.ShowLabels }); }
    public bool TrySetPortablePreferences(PortableAssets.ManagerPreferences preferences,string expectedHash)
    {
        lock(writeGate)
        {
            var current=PortableAssets.SerializePreferences(new(state.Watch,state.ShowLabels));
            if(!Profiles.Hash(current).Equals(expectedHash,StringComparison.OrdinalIgnoreCase))return false;
            Save(state with { Watch=preferences.Watch,ShowLabels=preferences.ShowLabels });
            return true;
        }
    }
    public void SetLabels(bool enabled) { lock(writeGate) Save(state with { ShowLabels = enabled }); }
    public void SetWatch(bool enabled) { lock(writeGate) Save(state with { Watch = enabled }); }
    public void Put(Source source)
    {
        lock(writeGate)
        {
            if (!ValidSource(source)) throw new InvalidDataException("Invalid source or saved archive reference.");
            if (source.PluginId != null && state.Sources.Any(s => s.Repo != source.Repo &&
                string.Equals(s.PluginId, source.PluginId, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("This plugin ID is already bound to another repository. Remove that source first.");
            Save(state with { Sources = state.Sources.Where(s => s.Repo != source.Repo).Append(source).OrderBy(s => s.Repo).ToList() });
        }
    }
    public void Remove(string repo)
    {
        lock(writeGate) Save(state with { Sources = state.Sources.Where(s => s.Repo != repo).ToList() });
    }
    private void Save(State next)
    {
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, next, new JsonSerializerOptions { WriteIndented = true });
                stream.Flush(true);
            }
            File.Move(temp, file, true);
            // Publish only after durable persistence; readers never wait for disk I/O.
            lock(gate)
            {
                if (!state.Sources.SequenceEqual(next.Sources))
                {
                    sourceRevision++;
                    var previous=state.Sources.ToDictionary(s=>s.Repo,StringComparer.OrdinalIgnoreCase);
                    var following=next.Sources.ToDictionary(s=>s.Repo,StringComparer.OrdinalIgnoreCase);
                    foreach(var repo in previous.Keys.Union(following.Keys,StringComparer.OrdinalIgnoreCase))
                        if(previous.GetValueOrDefault(repo)!=following.GetValueOrDefault(repo))
                            repositoryRevisions[repo]=sourceRevision;
                    var oldBindings=state.Sources.Where(s=>s.PluginId!=null).ToDictionary(s=>s.PluginId!,s=>s.Repo,StringComparer.OrdinalIgnoreCase);
                    var newBindings=next.Sources.Where(s=>s.PluginId!=null).ToDictionary(s=>s.PluginId!,s=>s.Repo,StringComparer.OrdinalIgnoreCase);
                    foreach(var id in oldBindings.Keys.Union(newBindings.Keys,StringComparer.OrdinalIgnoreCase))
                        if(oldBindings.GetValueOrDefault(id)!=newBindings.GetValueOrDefault(id))bindingRevisions[id]=sourceRevision;
                }
                state = next;
                revision++;
            }
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
