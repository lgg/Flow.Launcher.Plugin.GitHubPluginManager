using Flow.Launcher.Plugin;
using GitHubPluginManager.Core;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Windows;

namespace Flow.Launcher.Plugin.GitHubPluginManager;

internal sealed record InventoryRow(string Id, string Name, string Version, string? Repo, Source? Source,
    bool UserPlugin, string Status, string? CatalogRepo = null, RepositoryIdentity? Identity = null, string? Error = null, string? ReleaseSummary = null, string? CandidateRepo = null, string? Restriction = null)
{
    public bool Managed => Status is "Managed" or "Managed (adopted)";
    public string Repository => Repo ?? "No GitHub source";
    public string Kind => !UserPlugin ? Status : Repo == null ? "No GitHub source" : Identity == null ? "Not checked" :
        Identity.Fork ? "Fork of " + (Identity.Parent?.FullName ?? Identity.Root?.FullName ?? "another repository") : "GitHub repository";
    public string Detail => Restriction ?? Error ?? (CatalogRepo != null && CatalogRepo != Repo ? "Store: " + CatalogRepo : Kind);
    public bool CanImport => UserPlugin && Id.Length > 0 && Version != "Not installed" && Repo != null && Source?.PluginId == null && Identity != null && Error == null;
}

internal sealed record SourceState(string Name,string Status,string Detail,int Priority,string Action,string? CandidateId = null);

internal sealed partial class Manager
{
    private readonly Dictionary<PluginMetadata,(string Original,string Applied)> labels = new(ReferenceEqualityComparer.Instance);
    private readonly ConcurrentDictionary<string,(Backup Receipt,string Directory,string Version)> verified = new(StringComparer.OrdinalIgnoreCase);
    private sealed record DisplayEvidence(Backup Receipt,string Directory,string Version,long Epoch,long Overflow,
        long ArchiveLength,long ArchiveWrite,long ArchiveCreated,string PayloadStamp,bool IgnoreLogs,DateTimeOffset Checked);
    private readonly ConcurrentDictionary<string,DisplayEvidence> displayEvidence=new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan DisplayVerificationLifetime=TimeSpan.FromSeconds(30);
    private readonly SemaphoreSlim labelGate = new(1,1);
    private Window? managerWindow;
    private FileSystemWatcher? packageWatcher;
    private long packageEpoch;
    private int refreshScheduled;
    private readonly ConcurrentDictionary<string,long> directoryEpochs=new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string,long> diagnosticEpochs=new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string,byte> invalidDisplay=new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string,byte> watchedDirectories=new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string,byte> dirtyDirectories=new(StringComparer.OrdinalIgnoreCase);
    private long watcherOverflow;
    private long DirectoryEpoch(string path)=>directoryEpochs.GetValueOrDefault(path);
    private string? PackageDirectory(string path)
    {
        string relative=Path.GetRelativePath(pluginRoot,path);
        if(Path.IsPathRooted(relative)||relative=="."||relative==".."||relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal))return null;
        return Path.Combine(pluginRoot,relative.Split(Path.DirectorySeparatorChar)[0]);
    }

    internal string ReviewLocalState(Source? source,bool includePresentation=false)
    {
        var all=UniqueMetadata(api.GetAllPlugins().Select(p=>p.Metadata));
        IEnumerable<PluginMetadata> selected=source?.PluginId!=null?all.Where(p=>string.Equals(p.ID,source.PluginId,StringComparison.OrdinalIgnoreCase)):all;
        var bindings=Store.Snapshot();
        IReadOnlyList<UserPlugin> catalog;
        bool catalogAvailable=true;
        try{catalog=api.GetPluginManifest()??[];}
        catch(Exception){catalog=[];catalogAvailable=false;}
        var rows=selected.Select(p=>
        {
            var catalogRows=catalog.Where(c=>string.Equals(c.ID,p.ID,StringComparison.OrdinalIgnoreCase))
                .Select(c=>new{c.UrlSourceCode,c.Website}).Distinct()
                .OrderBy(c=>c.UrlSourceCode,StringComparer.Ordinal).ThenBy(c=>c.Website,StringComparer.Ordinal).ToArray();
            var candidates=catalogRows.Select(c=>Inventory.Candidate(c.UrlSourceCode)??Inventory.Candidate(c.Website))
                .Where(x=>x!=null).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var candidate=Inventory.Candidate(p.Website,candidates.Length==1?candidates[0]:null);
            bool relevant=source==null||source.PluginId!=null||string.Equals(candidate,source.Repo,StringComparison.OrdinalIgnoreCase);
            var bound=relevant?bindings.SingleOrDefault(s=>s.PluginId!=null&&string.Equals(s.PluginId,p.ID,StringComparison.OrdinalIgnoreCase)):null;
            return new
            {
                p.ID,p.Version,p.Name,p.Website,p.PluginDirectory,
                Modified=Modified(p.ID),Candidate=candidate,Catalog=catalogRows,BoundRepo=bound?.Repo,
                BindingRevision=relevant&&p.ID!=null?Store.PluginBindingRevision(p.ID):0,
                Epoch=string.IsNullOrEmpty(p.PluginDirectory)?0:DirectoryEpoch(Path.TrimEndingDirectorySeparator(p.PluginDirectory)),
                InvalidDisplay=includePresentation&&!string.IsNullOrEmpty(p.PluginDirectory)&&invalidDisplay.ContainsKey(Path.TrimEndingDirectorySeparator(p.PluginDirectory))
            };
        }).OrderBy(p=>p.ID,StringComparer.OrdinalIgnoreCase).ThenBy(p=>p.PluginDirectory,StringComparer.OrdinalIgnoreCase);
        return System.Text.Json.JsonSerializer.Serialize(new{Rows=rows,CatalogAvailable=catalogAvailable,Overflow=Volatile.Read(ref watcherOverflow)});
    }

    private void StartPackageWatcher()
    {
        if(packageWatcher!=null||!Directory.Exists(pluginRoot))return;
        try
        {
            packageWatcher=new FileSystemWatcher(pluginRoot)
            {
                IncludeSubdirectories=true,
                NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.LastWrite|NotifyFilters.Size|NotifyFilters.Attributes
            };
            packageWatcher.Changed+=PackageChanged;
            packageWatcher.Created+=PackageChanged;
            packageWatcher.Deleted+=PackageChanged;
            packageWatcher.Renamed+=(sender,args)=>{PackageChanged(sender,args);var old=PackageDirectory(args.OldFullPath);if(old==null||!TryScheduleDiagnosticCheck(old,args.OldFullPath))InvalidatePackageVerification(old);};
            packageWatcher.Error+=(_,_)=>InvalidatePackageVerification(null);
            packageWatcher.EnableRaisingEvents=true;
        }
        catch(Exception ex)
        {
            packageWatcher?.Dispose();packageWatcher=null;
            api.LogWarn(nameof(Manager),"Cannot watch installed packages: "+ex.GetType().Name);
        }
    }

    private void PackageChanged(object sender,FileSystemEventArgs args)
    {
        var directory=PackageDirectory(args.FullPath);
        if(directory!=null&&TryScheduleDiagnosticCheck(directory,args.FullPath))return;
        InvalidatePackageVerification(directory);
    }

    private bool TryScheduleDiagnosticCheck(string directory,string path)
    {
        string relative=Path.GetRelativePath(directory,path).Replace('\\','/');
        if(!relative.StartsWith("logs/",StringComparison.OrdinalIgnoreCase)||relative.Count(c=>c=='/')!=1||
            !relative.EndsWith(".log",StringComparison.OrdinalIgnoreCase))return false;
        if(!displayEvidence.Values.Any(e=>e.IgnoreLogs&&SameDirectory(e.Directory,directory)))return false;
        // A log-only event keeps the payload evidence, but its log policy must be checked again.
        long epoch=Interlocked.Increment(ref packageEpoch);
        diagnosticEpochs.AddOrUpdate(directory,epoch,(_,prior)=>Math.Max(prior,epoch));
        foreach(var item in verified.Where(x=>SameDirectory(x.Value.Directory,directory)))verified.TryRemove(item.Key,out _);
        dirtyDirectories[directory]=0;
        SchedulePackageRefresh();
        return true;
    }

    private void InvalidatePackageVerification(string? directory)
    {
        long epoch=Interlocked.Increment(ref packageEpoch);
        if(directory==null)
        {
            Interlocked.Exchange(ref watcherOverflow,epoch);
            verified.Clear();
            displayEvidence.Clear();
            diagnosticEpochs.Clear();
            foreach(var path in watchedDirectories.Keys)dirtyDirectories[path]=0;
        }
        else
        {
            directoryEpochs.AddOrUpdate(directory,epoch,(_,prior)=>Math.Max(prior,epoch));
            foreach(var item in displayEvidence.Where(x=>SameDirectory(x.Value.Directory,directory)))displayEvidence.TryRemove(item.Key,out _);
            foreach(var item in verified.Where(x=>SameDirectory(x.Value.Directory,directory)))verified.TryRemove(item.Key,out _);
            if(!watchedDirectories.ContainsKey(directory))return;
            dirtyDirectories[directory]=0;
        }
        SchedulePackageRefresh();
    }

    private void SchedulePackageRefresh()
    {
        if(Volatile.Read(ref stopped)!=0||dirtyDirectories.IsEmpty||Interlocked.Exchange(ref refreshScheduled,1)!=0)return;
        _=RefreshAfterPackageChange();
    }

    private async Task RefreshAfterPackageChange()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(2),lifetime.Token);
            var dirty=dirtyDirectories.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach(var path in dirty)dirtyDirectories.TryRemove(path,out _);
            await RefreshLabelsCore(dirty);
        }
        catch(OperationCanceledException) when(lifetime.IsCancellationRequested){}
        finally
        {
            Interlocked.Exchange(ref refreshScheduled,0);
            SchedulePackageRefresh();
        }
    }

    private static Backup MakeReceipt(string path, Manifest manifest) =>
        new(Path.GetFileName(path), Packages.Hash(path), manifest.Version, DateTimeOffset.UtcNow);
    private static Backup? ReplacementReceipt(Pending pending) => pending.Kind is "replace" or "update" or "install" ?
        new Backup(pending.FileName,pending.Sha256,pending.Version,DateTimeOffset.UtcNow) : null;

    internal bool IsManaged(PluginMetadata metadata, Source? source)
    {
        return VerifyManaged(metadata,source,allowDisplayCache:false);
    }

    private bool VerifyManaged(PluginMetadata metadata,Source? source,bool allowDisplayCache)
    {
        if (source?.Receipt is not { } receipt || source.Pending != null || Modified(metadata.ID) ||
            receipt.Version!=metadata.Version || !IsUserPlugin(metadata)) return false;
        var directory=Path.TrimEndingDirectorySeparator(metadata.PluginDirectory);
        long epoch=DirectoryEpoch(directory),overflow=Volatile.Read(ref watcherOverflow),diagnostics=diagnosticEpochs.GetValueOrDefault(directory);
        try
        {
            bool Stable()=>Store.Find(source.Repo)==source&&!Modified(metadata.ID)&&epoch==DirectoryEpoch(directory)&&overflow==Volatile.Read(ref watcherOverflow);
            bool DisplayStable()=>Stable()&&diagnostics==diagnosticEpochs.GetValueOrDefault(directory);
            bool Mark()
            {
                if(!DisplayStable())return false;
                verified[metadata.ID]=(receipt,metadata.PluginDirectory,metadata.Version);
                if(DisplayStable()){invalidDisplay.TryRemove(directory,out _);return true;}
                verified.TryRemove(metadata.ID,out _);
                return false;
            }
            bool RetryDisplay()
            {
                verified.TryRemove(metadata.ID,out _);
                dirtyDirectories[directory]=0;
                SchedulePackageRefresh();
                return false;
            }
            bool canCache=packageWatcher!=null&&packageWatcher.EnableRaisingEvents;
            EnsureArchiveRoot();
            var archive=Path.Combine(archiveRoot,receipt.FileName);
            (long Length,long Written,long Created) ArchiveStamp()
            {
                var info=new FileInfo(archive);
                if(!info.Exists||(info.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Saved archive unavailable.");
                return (info.Length,info.LastWriteTimeUtc.Ticks,info.CreationTimeUtc.Ticks);
            }
            var stamp=ArchiveStamp();
            if(allowDisplayCache&&canCache&&displayEvidence.TryGetValue(metadata.ID,out var evidence)&&
                evidence.Receipt==receipt&&SameDirectory(evidence.Directory,directory)&&evidence.Version==metadata.Version&&
                evidence.Epoch==epoch&&evidence.Overflow==overflow&&
                (evidence.ArchiveLength,evidence.ArchiveWrite,evidence.ArchiveCreated)==stamp&&
                DateTimeOffset.UtcNow-evidence.Checked<DisplayVerificationLifetime)
            {
                var current=Packages.DisplayPayloadStamp(directory,evidence.IgnoreLogs);
                if(current==evidence.PayloadStamp&&ArchiveStamp()==stamp&&Stable())
                    return Mark()||RetryDisplay();
                // Invalid tree/log policy is enough to reject display evidence without reading payload bytes.
                if(current==null&&evidence.IgnoreLogs&&Stable())
                {
                    if(!DisplayStable())return RetryDisplay();
                    invalidDisplay[directory]=0;
                    verified.TryRemove(metadata.ID,out _);
                    return false;
                }
            }
            string input=VerifiedArchive(receipt.FileName,receipt.Sha256);
            bool ignoreLogs=canCache&&!Packages.ContainsPackagedLogs(input);
            string? before=canCache?Packages.DisplayPayloadStamp(directory,ignoreLogs):null;
            if(Packages.MatchesDirectory(input,directory,allowDiagnosticLogs:true)&&ArchiveStamp()==stamp&&Stable())
            {
                if(canCache&&before!=null&&before==Packages.DisplayPayloadStamp(directory,ignoreLogs)&&Stable())
                    displayEvidence[metadata.ID]=new(receipt,directory,metadata.Version,epoch,overflow,stamp.Length,stamp.Written,stamp.Created,
                        before,ignoreLogs,DateTimeOffset.UtcNow);
                if(Mark())return true;
                if(canCache)return RetryDisplay();
            }
        }
        catch(Exception ex){api.LogWarn(nameof(Manager),"Cannot revalidate managed package: "+ex.GetType().Name);}
        displayEvidence.TryRemove(metadata.ID,out _);
        if(epoch==DirectoryEpoch(directory)&&overflow==Volatile.Read(ref watcherOverflow)&&diagnostics==diagnosticEpochs.GetValueOrDefault(directory))invalidDisplay[directory]=0;
        if(verified.TryRemove(metadata.ID,out _)&&packageWatcher!=null)
        {
            dirtyDirectories[directory]=0;
            SchedulePackageRefresh();
        }
        return false;
    }

    private bool IsUserPlugin(PluginMetadata metadata) => ClassifyLocation(metadata).Allowed;

    // Repeated references to the very same host metadata are not separate installations.
    private static List<PluginMetadata> UniqueMetadata(IEnumerable<PluginMetadata> items) =>
        items.Distinct<PluginMetadata>(ReferenceEqualityComparer.Instance).ToList();

    private static Task OnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
            return dispatcher.InvokeAsync(action,System.Windows.Threading.DispatcherPriority.Background).Task;
        action();
        return Task.CompletedTask;
    }

    internal Task RefreshLabelsSafe()=>Task.Run(()=>RefreshLabelsCore(null));

    private async Task RefreshLabelsCore(HashSet<string>? dirty)
    {
        if (Volatile.Read(ref stopped) != 0) return;
        await labelGate.WaitAsync();
        try
        {
            if (Volatile.Read(ref stopped) != 0) return;
            var sources = Store.Snapshot();
            var plugins = UniqueMetadata(api.GetAllPlugins().Select(p => p.Metadata));
            var duplicates = plugins.Where(p => Packages.ValidId(p.ID)).GroupBy(p => p.ID,StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var checks = new List<(PluginMetadata Metadata, Source Source)>();
            var eligible = new Dictionary<PluginMetadata,(string Directory,string Version)>(ReferenceEqualityComparer.Instance);
            foreach (var metadata in plugins)
            {
                if (!Packages.ValidId(metadata.ID)) continue;
                var source = sources.SingleOrDefault(s => string.Equals(s.PluginId,metadata.ID,StringComparison.OrdinalIgnoreCase));
                if (source == null || duplicates.Contains(metadata.ID) || !IsUserPlugin(metadata)) continue;
                eligible[metadata]=(metadata.PluginDirectory,metadata.Version);
                if (source.Receipt != null && source.Pending == null && !Modified(metadata.ID) && source.Receipt.Version == metadata.Version)
                    checks.Add((metadata,source));
            }
            var watched=checks.Select(x=>Path.TrimEndingDirectorySeparator(x.Metadata.PluginDirectory)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach(var path in watchedDirectories.Keys)if(!watched.Contains(path))watchedDirectories.TryRemove(path,out _);
            foreach(var path in watched)watchedDirectories[path]=0;
            if(dirty==null)verified.Clear();
            foreach (var (metadata,source) in checks)
            {
                string directory=metadata.PluginDirectory;
                string canonical=Path.TrimEndingDirectorySeparator(directory);
                if(dirty!=null&&!dirty.Contains(canonical))continue;
                if (Volatile.Read(ref stopped)!=0) return;
                VerifyManaged(metadata,source,allowDisplayCache:true);
            }
            await OnUi(() =>
            {
                if (Volatile.Read(ref stopped) != 0) return;
                RestoreLabelsCore();
                if (!Store.ShowLabels) return;
                var current = Store.Snapshot();
                var loaded = UniqueMetadata(api.GetAllPlugins().Select(p => p.Metadata));
                foreach (var group in loaded.GroupBy(p => p.ID,StringComparer.OrdinalIgnoreCase))
                {
                    if (group.Count() != 1) continue;
                    var metadata = group.First();
                    if (!Packages.ValidId(metadata.ID)) continue;
                    var source = current.SingleOrDefault(s => string.Equals(s.PluginId,metadata.ID,StringComparison.OrdinalIgnoreCase));
                    if (source == null || !eligible.TryGetValue(metadata,out var location) ||
                        location.Directory != metadata.PluginDirectory || location.Version != metadata.Version) continue;
                    var original = metadata.Description ?? "";
                    bool checkedMatch = source.Receipt is { } receipt && source.Pending == null && !Modified(metadata.ID) &&
                        verified.TryGetValue(metadata.ID,out var match) && match.Receipt == receipt &&
                        match.Directory == metadata.PluginDirectory && match.Version == metadata.Version;
                    var applied = Inventory.Annotate(original,checkedMatch,source.Adopted);
                    labels[metadata] = (original,applied);
                    metadata.Description = applied;
                }
            });
        }
        catch (Exception ex) { api.LogWarn(nameof(Manager),"Plugin description refresh failed: " + ex.GetType().Name); }
        finally { labelGate.Release(); }
    }

    private void RestoreLabelsCore()
    {
        foreach (var (metadata,label) in labels)
            if (metadata.Description == label.Applied) metadata.Description = label.Original;
        labels.Clear();
    }

    private void RestoreLabels()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher?.HasShutdownStarted == true) return;
        _ = OnUi(() =>
        {
            RestoreLabelsCore();
            managerWindow?.Close();
        });
    }

    internal Task SetLabels(bool enabled)
    {
        Store.SetLabels(enabled);
        return Task.CompletedTask;
    }

    private bool HasVerifiedLabel(PluginMetadata metadata,Source source)=>
        source.Receipt is { } receipt&&verified.TryGetValue(metadata.ID,out var match)&&match.Receipt==receipt&&
        match.Directory==metadata.PluginDirectory&&match.Version==metadata.Version;

    private readonly object browseGate=new();
    private Task<List<InventoryRow>>? browseInventory;

    // Concurrent readers share one metadata-only scan. Cancelling one query does not cancel other readers.
    internal Task<List<InventoryRow>> BrowseInventoryAsync(CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        lock(browseGate)
        {
            if(browseInventory==null||browseInventory.IsCompleted)
                browseInventory=Task.Run(()=>LocalInventory(verifyPayload:false));
            return browseInventory.WaitAsync(token);
        }
    }

    internal List<InventoryRow> LocalInventory()=>LocalInventoryFor(null);
    internal List<InventoryRow> LocalInventory(bool verifyPayload)=>LocalInventoryFor(null,verifyPayload);

    internal List<InventoryRow> LocalInventoryFor(Source? relevant,bool verifyPayload=true)
    {
        var sources = Store.Snapshot();
        IReadOnlyList<UserPlugin> catalog;
        try { catalog = api.GetPluginManifest() ?? []; }
        catch (Exception ex) { api.LogWarn(nameof(Manager),"Catalog unavailable: " + ex.GetType().Name); catalog = []; }
        var result = new List<InventoryRow>();
        foreach (var group in UniqueMetadata(api.GetAllPlugins().Select(p => p.Metadata)).GroupBy(p => p.ID,StringComparer.OrdinalIgnoreCase))
        {
            var p = group.First();
            var catalogRepos = catalog.Where(c => string.Equals(c.ID,p.ID,StringComparison.OrdinalIgnoreCase))
                .Select(c => Inventory.Candidate(c.UrlSourceCode) ?? Inventory.Candidate(c.Website))
                .Where(x => x != null).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            string? catalogRepo = catalogRepos.Length == 1 ? catalogRepos[0] : null;
            var bound = Packages.ValidId(p.ID) ? sources.SingleOrDefault(s => string.Equals(s.PluginId,p.ID,StringComparison.OrdinalIgnoreCase)) : null;
            string? candidate = Inventory.Candidate(p.Website,catalogRepo);
            string? repo = bound?.Repo ?? candidate;
            if(relevant!=null && (relevant.PluginId!=null
                ? !string.Equals(p.ID,relevant.PluginId,StringComparison.OrdinalIgnoreCase)
                : !string.Equals(candidate,relevant.Repo,StringComparison.OrdinalIgnoreCase)))continue;
            var location = group.Count() > 1 && Packages.ValidId(p.ID)
                ? new PluginLocation("Duplicate ID",group.Count() + " loaded plugin records share ID " + p.ID + ". Resolve the ID conflict before managing.")
                : ClassifyLocation(p);
            bool user = location.Allowed;
            var source = bound ?? sources.FirstOrDefault(s => s.Repo == repo && s.PluginId == null);
            string status = !user ? location.Status : bound == null ?
                (Modified(p.ID) ? "Restart required" : source != null ? "Bind required" : "Untracked") :
                bound.Pending != null || Modified(p.ID) ? "Restart / recovery pending" :
                (verifyPayload?VerifyManaged(p,bound,allowDisplayCache:true):HasVerifiedLabel(p,bound)) ? "Managed" : bound.Adopted ? "Managed (adopted)" : "Tracked";
            result.Add(new(p.ID ?? "",p.Name ?? "(Unnamed plugin)",p.Version ?? "Unknown",repo,source,user,status,catalogRepo,CandidateRepo: candidate,Restriction: user ? null : location.Detail));
        }
        return result.OrderBy(p => p.Name,StringComparer.OrdinalIgnoreCase).ToList();
    }

    // URL matches are candidates, not proof of package identity.
    internal SourceState DescribeSource(Source source,IReadOnlyList<InventoryRow> local)
    {
        string name = source.Name ?? source.Repo;
        if (source.Pending is { } pending)
            return new(name,"Recovery pending",pending.RestoreOriginal?"Restore original → "+source.Backup!.Version+" · restart / resume":"Pending " + pending.Kind + " → " + pending.Version + " · restart / resume",150,"source");
        if (Modified(source.PluginId))
            return new(name,"Restart required","Restart Flow Launcher to load the changed plugin",140,"restart");
        if (source.PluginId != null)
        {
            var installed = local.SingleOrDefault(r => string.Equals(r.Id,source.PluginId,StringComparison.OrdinalIgnoreCase));
            if (installed == null) return new(name,"Not installed","Previously bound ID is not loaded · install again",70,"source");
            if (!installed.UserPlugin) return new(installed.Name,"Blocked",installed.Status + " · " + installed.Detail,130,"source");
            return new(installed.Name,"Installed · " + (installed.Status == "Managed" ? "Managed" : installed.Managed ? "Managed (adopted)" : "Bound"),
                "Installed v" + installed.Version + " · " + (installed.Status == "Managed" ? "verified package" :
                    installed.Managed ? "adopted; build unverified" : "source linked · take under management"),installed.Managed ? 60 : 100,"source");
        }
        var matches = local.Where(r => string.Equals(r.CandidateRepo,source.Repo,StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count > 1)
            return new(name,"Ambiguous match",matches.Count + " local candidates · verify release ID before binding",125,"bind");
        if (matches.Count == 1)
        {
            var row = matches[0];
            if (!row.UserPlugin) return new(row.Name,"Blocked",row.Status + " · " + row.Detail,130,"source");
            if (Modified(row.Id)) return new(row.Name,"Restart required","Local candidate changed · restart before binding",140,"restart");
            if (row.Source?.PluginId != null)
                return new(row.Name,"Bound elsewhere","Installed v" + row.Version + " · linked to " + row.Source.Repo,135,"source");
            return new(row.Name,"Bind required","Installed v" + row.Version + " · candidate found · verify ID and link only",120,"bind",row.Id);
        }
        return new(name,"Not bound","Installation unknown · verify a release ZIP to find a local match, or install explicitly",90,"source");
    }

    internal async Task<List<InventoryRow>> Discover(bool refresh,CancellationToken token)
    {
        var rows=await BrowseInventoryAsync(token);
        using var limit = new SemaphoreSlim(1);
        var tasks = rows.Select(async row =>
        {
            if (!row.UserPlugin || row.Repo == null) return row;
            await limit.WaitAsync(token);
            try
            {
                var identity = await GitHub.RepositoryAsync(row.Repo,refresh,token);
                return row with { Identity = identity };
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex) { return row with { Error = ex.Message }; }
            finally { limit.Release(); }
        });
        return (await Task.WhenAll(tasks)).ToList();
    }

    internal async Task Import(InventoryRow row,Selection selection,Asset asset,bool notify = true)
    {
        if (!row.CanImport || row.Repo == null || !selection.Assets.Contains(asset))
            throw new InvalidOperationException("Select an untracked verified GitHub candidate and its release package.");
        var metadata = Installed(row.Id) ?? throw new InvalidOperationException("Installed plugin disappeared. Scan again.");
        EnsureUserPlugin(metadata);
        if (Modified(metadata.ID)) throw new InvalidOperationException("Restart Flow Launcher first.");
        var fresh = (await Task.Run(LocalInventory)).SingleOrDefault(p => p.Id == row.Id);
        if (fresh == null || !fresh.UserPlugin || fresh.Repo != row.Repo || fresh.Source?.PluginId != null)
            throw new InvalidOperationException("The source changed. Scan again.");
        var source = fresh.Source ?? new Source(row.Repo);
        ValidateReleaseAsset(source,selection.Release,asset);
        string raw = NewArchive(), normalized = NewArchive();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            await DownloadPackage(row.Repo,asset,raw,timeout.Token);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            var manifest = await Task.Run(() => Packages.Prepare(raw,normalized,timeout.Token),timeout.Token);
            ValidateIdentity(source,manifest);
            if (manifest.ID != metadata.ID)
                throw new InvalidDataException("Release package ID does not match the installed plugin. Nothing was imported.");
            if (notify && api.ShowMsgBox($"Track {metadata.Name} from {row.Repo}?\nPackage ID verified: {manifest.ID}.\nThis does not install code or establish the origin of the installed build. Trust the repository before approving future updates.",
                "Confirm GitHub source",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No) != MessageBoxResult.Yes) return;
            Store.Put(source with { PluginId = metadata.ID,Name = metadata.Name });
            if (notify) Notify(NoticeKind.SourceChanges,"Source imported",metadata.Name + " — tracked, installed files unchanged.");
        }
        finally { DeleteTemporary(raw); DeleteTemporary(normalized); }
    }

    internal async Task ImportAll()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var rows = (await Discover(false,timeout.Token)).Where(r => r.CanImport).ToList();
        if (rows.Count == 0) { Notify(NoticeKind.BatchResult,"Import sources","No verified GitHub candidates to import."); return; }
        if (api.ShowMsgBox("Track these repositories after checking their release package IDs?\n\n" +
            string.Join("\n",rows.Select(r => r.Name + " — " + r.Repo)) +
            "\n\nNo installed files will change. Only approve trusted sources.",
            "Import GitHub sources",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No) != MessageBoxResult.Yes) return;
        int imported = 0, skipped = 0;
        var errors = new List<string>();
        foreach (var row in rows)
        {
            try
            {
                var source = row.Source ?? new Source(row.Repo!);
                using var check = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                var selection = await Latest(source,false,check.Token);
                if (selection?.Assets.Count != 1) { skipped++; continue; }
                await Import(row,selection,selection.Assets[0],false);
                imported++;
            }
            catch (Exception ex) { errors.Add(row.Name + ": " + ex.Message); }
        }
        Notify(NoticeKind.BatchResult,"Import completed",$"{imported} imported, {skipped} skipped (no unique ZIP), {errors.Count} failed." +
            (errors.Count == 0 ? "" : " First error: " + errors[0]));
    }

    internal void OpenManagerWindow(string? profileView = null)
    {
        _ = OnUi(() =>
        {
            if (Volatile.Read(ref stopped) != 0) return;
            if (managerWindow != null)
            {
                if (managerWindow.WindowState == WindowState.Minimized) managerWindow.WindowState = WindowState.Normal;
                if (managerWindow.WindowState == WindowState.Normal) WindowPlacement.EnsureVisible(managerWindow);
                managerWindow.Activate();
                if (profileView != null && managerWindow is ManagerWindow existing) existing.OpenProfiles(profileView);
                return;
            }
            var window = new ManagerWindow(this,api);
            var monitor = WindowPlacement.CursorMonitor();
            window.Closed += (_,_) => managerWindow = null;
            managerWindow = window;
            window.Show();
            WindowPlacement.Center(window,monitor);
            window.Activate();
            if (profileView != null) window.OpenProfiles(profileView);
        });
    }
}
