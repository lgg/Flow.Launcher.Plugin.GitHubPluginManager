using Flow.Launcher.Plugin;
using GitHubPluginManager.Core;
using System.Threading;
using System.Windows.Controls;

namespace Flow.Launcher.Plugin.GitHubPluginManager;

public sealed class Main : IAsyncPlugin, ISettingProvider, IResultUpdated, IDisposable
{
    private const string Icon = "Images/icon.png";
    private PluginInitContext context = null!;
    private Manager? manager;
    private string? startupError;
    private sealed record ReviewKey(string Keyword, string Command, Source? Source, long Credentials, long StateRevision,string LocalState);
    private int disposed;
    public event ResultUpdatedEventHandler? ResultsUpdated;
    private sealed record ReviewView(Query Query, CancellationToken Token, string Keyword, string Command);
    private ReviewView? activeReview;
    private static bool Aggregate(string command) => command == "updates" || command == "check" ||
        command.StartsWith("forks",StringComparison.Ordinal) || command.StartsWith("import ",StringComparison.Ordinal);
    private long ReviewRevision(string command,Source? source) =>
        Aggregate(command)?manager!.Store.SourceRevision:source==null?0:manager!.Store.RepositoryRevision(source.Repo);
    private ReviewKey ReviewIdentity(string keyword,string command,Source? source) =>
        new(keyword,command,source,manager!.GitHub.CredentialGeneration,ReviewRevision(command,source),manager.ReviewLocalState(Aggregate(command)?null:source));
    private bool IsCurrent(ReviewKey key) => manager != null &&
        key.Credentials == manager.GitHub.CredentialGeneration &&
        key.StateRevision==ReviewRevision(key.Command,key.Source) &&
        key.LocalState==manager.ReviewLocalState(Aggregate(key.Command)?null:key.Source) &&
        (key.Source == null || manager.Store.Find(key.Source.Repo) == key.Source);
    private void ObserveReview(Query query,CancellationToken token,string keyword,string command) =>
        Volatile.Write(ref activeReview,new ReviewView(query,token,keyword,command.Trim()));
    // Flow validates the original query and cancellation token before replacing its result rows.
    private void PublishReview(string keyword,string command,List<Result> results)
    {
        var view = Volatile.Read(ref activeReview);
        if (Volatile.Read(ref disposed)!=0 || view == null || view.Token.IsCancellationRequested ||
            view.Keyword != keyword || view.Command != command) return;
        try { ResultsUpdated?.Invoke(this,new ResultUpdatedEventArgs { Query=view.Query,Token=view.Token,Results=results }); }
        catch (Exception ex) { context.API.LogWarn(nameof(Main),"Could not publish review results: "+ex.GetType().Name); }
    }
    private readonly ReviewQueue<ReviewKey,List<Result>> reviews = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Keyword,string Command),ReviewKey> lastCompleted = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<ReviewKey,(List<Result> Results,string State)> completedPresentation=new();
    private string PresentationState(ReviewKey key)=>manager!.ReviewLocalState(Aggregate(key.Command)?null:key.Source,includePresentation:true);
    private bool CurrentPresentation(ReviewKey key,List<Result> results)=>
        completedPresentation.TryGetValue(key,out var presentation)&&ReferenceEquals(presentation.Results,results)&&presentation.State==PresentationState(key);
    private static bool SourceCommand(string command)=>command.Split(' ',2)[0] is "source" or "install" or "update" or "replace" or "bind" or "adopt";
    private bool LocalOnlyRefresh(ReviewKey key)=>
        SourceCommand(key.Command)&&lastCompleted.TryGetValue((key.Keyword,key.Command),out var previous)&&
        previous.Credentials==key.Credentials&&previous.StateRevision==key.StateRevision&&previous.Source==key.Source&&
        reviews.Find(previous) is {IsCompletedSuccessfully:true} task &&
        (previous.LocalState!=key.LocalState||!CurrentPresentation(previous,task.Result));
    private Func<CancellationToken,Task<List<Result>>> CachedSourceWork(ReviewKey key,Func<CancellationToken,Task<List<Result>>> original)
    {
        if(key.Source==null||!LocalOnlyRefresh(key))return original;
        return ct=>SourceResults(key.Keyword,key.Source.Repo,key.Command.Split(' ',2)[0],ct,refresh:false);
    }
    public Main() { }
    internal Main(PluginInitContext ctx,Manager testManager)
    {
        context = ctx;
        manager = testManager;
    }

    public Task InitAsync(PluginInitContext ctx)
    {
        context = ctx;
        try { manager = new Manager(ctx); manager.StartWatch(); }
        catch (Exception ex)
        {
            startupError = ex.Message;
            ctx.API.LogError(nameof(Main), "Source store could not be loaded: " + ex.Message);
        }
        return Task.CompletedTask;
    }

    public Control CreateSettingPanel() => manager != null ? new SettingsPanel(manager, context.API) :
        new UserControl { Content = new TextBlock { Text = startupError ?? "Plugin is not initialized.", TextWrapping = System.Windows.TextWrapping.Wrap } };

    public void Dispose()
    {
        Interlocked.Exchange(ref disposed,1);
        Volatile.Write(ref activeReview,null);
        reviews.Dispose();
        lastCompleted.Clear();
        completedPresentation.Clear();
        manager?.StopWatch();
    }

    public async Task<List<Result>> QueryAsync(Query query, CancellationToken token)
    {
        if (manager == null) return [Info("GitHub Plugin Manager unavailable", startupError ?? "Initialization failed.")];
        string search = (query.Search ?? "").Trim();
        string keyword = string.IsNullOrWhiteSpace(query.ActionKeyword) ? "ghpm" : query.ActionKeyword;
        string[] words = search.Split((char[]?)null, 3, StringSplitOptions.RemoveEmptyEntries);
        string command = words.FirstOrDefault()?.ToLowerInvariant() ?? "";
        string arg = words.Length >= 2 ? words[1] : "";
        string tail = words.Length == 3 ? words[2].Trim() : "";
        try
        {
            token.ThrowIfCancellationRequested();
            Volatile.Write(ref activeReview,null);
            if (tail.Length > 0 && command is not ("list" or "installed" or "forks" or "untracked" or "asset" or "prerelease" or "version"))
                return [Info("Unexpected arguments", "Type ghpm help to see the command syntax.")];
            if (arg.Length > 0 && command is ("updates" or "check" or "restart" or "backups" or "help" or "gui" or "status" or "api"))
                return [Info("Unexpected arguments", "This command does not accept a repository.")];
            switch (command)
            {
                case "":
                    return Menu(keyword, "");
                case "gui":
                    return [new Result { Title = "Open GitHub Plugin Manager", SubTitle = "Installed plugins, sources, updates and settings", IcoPath = Icon, Score = 100,
                        Action = _ => { manager.OpenManagerWindow(); return true; } }];
                case "export":
                case "profile":
                    string view = command == "export" ? "export" : arg.Length == 0 ? "import" : arg.ToLowerInvariant();
                    if (view is not ("export" or "import" or "check" or "apply" or "saved" or "resume"))
                        return [Info("Unknown profile command","Use ghpm profile import/check/apply/resume/saved or ghpm export.")];
                    return [new Result { Title = "Open portable profiles — " + view, SubTitle = "Review and confirm profile changes in the manager window", IcoPath = Icon, Score = 100,
                        Action = _ => { manager.OpenManagerWindow(view); return true; } }];
                case "installed":
                case "untracked":
                    return await InventoryResults(keyword,command,string.Join(" ",words.Skip(1)),token);
                case "forks":
                    return await Review(query,token,keyword, "forks " + string.Join(" ",words.Skip(1)), null,
                        ct => InventoryResults(keyword,command,string.Join(" ",words.Skip(1)),ct));
                case "import":
                    if (arg.Equals("all",StringComparison.OrdinalIgnoreCase))
                        return [Run("Import all verified GitHub candidates", "Review sources and confirm. Checks package IDs without installing files.", manager.ImportAll)];
                    if (arg.Length == 0) return await InventoryResults(keyword,"untracked","",token);
                    var importRepo = Repositories.Parse(arg);
                    return await Review(query,token,keyword,"import " + importRepo,manager.Store.Find(importRepo),
                        ct => ImportResults(keyword,importRepo,ct));
                case "add":
                    if (arg.Length == 0) return [Info("Add a GitHub repository", "Type ghpm add owner/repo or a GitHub repository URL.")];
                    string repo = Repositories.Parse(arg);
                    if (tail.Length > 0) throw new FormatException("Add one repository at a time.");
                    return [Run("Track " + repo, "Trust this source for future explicit installs and updates. No code is installed now.", () => manager.Add(repo))];
                case "list":
                    return await ListSources(keyword,string.Join(" ",words.Skip(1)),token);
                case "api":
                    return [Info("GitHub API usage",manager.GitHub.Usage.Describe())];
                case "status":
                    var operation=manager.CurrentPackageOperation;
                    if(operation==null)return [Info("No package operation in this session","Use ghpm self or ghpm install to begin.")];
                    return [Info(operation.Stage,operation.Repo+" · "+operation.Describe(DateTimeOffset.UtcNow)+" · started "+operation.Started.ToLocalTime().ToString("HH:mm:ss")+" · last update "+operation.Updated.ToLocalTime().ToString("HH:mm:ss"))];
                case "self":
                    if (arg.Length != 0) return [Info("Unexpected arguments", "Use ghpm self.")];
                    return [Run("Check and update GitHub Plugin Manager", "Installed " + manager.CurrentVersion + " · official GitHub source", manager.UpdateSelf)];
                case "updates":
                case "check":
                    return await Review(query,token,keyword,command,null,ct => Updates(keyword,command == "check",ct));
                case "adopt":
                case "bind":
                case "source":
                case "install":
                case "update":
                case "replace":
                    if (command == "update" && arg.Equals("all", StringComparison.OrdinalIgnoreCase))
                        return [Run("Update all eligible tracked plugins", "Uses one unambiguous ZIP per newer release; skips unbound, ambiguous and pending sources. Review each source first.", manager.UpdateAll)];
                    if (arg.Length == 0) return await SourcePicker(keyword,command,token);
                    var sourceRepo = Repositories.Parse(arg);
                    var source = manager.Store.Find(sourceRepo);
                    if (source == null)
                    {
                        if (command is "install" or "update" or "source")
                        {
                            ObserveReview(query,token,keyword,command+" "+sourceRepo);
                            return [new Result { Title = "Track and check " + sourceRepo,
                                SubTitle = "Add this GitHub source and look for a release ZIP. No plugin files will change until you choose a package.",
                                IcoPath = Icon, Score = 200, Action = actionContext => { _ = Task.Run(()=>TrackThenReview(keyword,sourceRepo,command)); return false; } }];
                        }
                        return [Navigate(keyword,"Track repository first",sourceRepo,"add " + sourceRepo,200)];
                    }
                    return await Review(query,token,keyword,command + " " + sourceRepo,source,
                        ct => SourceResults(keyword,sourceRepo,command,ct));
                case "native-resume":
                case "native-cancel":
                case "native-recover":
                    if(arg.Length==0)
                    {
                        var journals=await Task.Run(manager.NativeJournals,token);
                        return journals.Select(j=>j.Operation is { } n
                            ? Navigate(keyword,n.Package.PluginId+" · "+(n.RestoreOriginal?"restore original "+n.Original!.Version:n.Package.Kind+" "+n.Package.Version),
                                "Saved native package",command+" "+n.Package.PluginId,100)
                            : Info("Invalid native journal — "+j.FileName,"Preserved for inspection ("+j.Error+"). Other operations remain available."))
                            .DefaultIfEmpty(Info("No pending native operations","")).ToList();
                    }
                    return [Run(command=="native-resume"?"Resume native package":command=="native-cancel"?"Cancel native operation":"Recover original native package",
                        arg,()=>command=="native-resume"?manager.ResumeNative(arg):command=="native-cancel"?manager.CancelNative(arg):manager.RecoverNative(arg))];
                case "remove":
                case "rollback":
                case "resume":
                case "recover":
                case "cancel":
                case "releases":
                    if (arg.Length == 0) return await SourcePicker(keyword,command,token);
                    var target = manager.Require(Repositories.Parse(arg));
                    return command switch
                    {
                        "remove" => [Run("Stop tracking " + target.Repo, "Does not uninstall the plugin or delete backups.", () => manager.Remove(target.Repo))],
                        "rollback" => target.Backup == null
                            ? [Info("No saved backup", "No retained rollback package. Check source backup settings.")]
                            : [Run("Rollback to " + target.Backup.Version, target.Repo + " — uninstall current version while keeping plugin data files, restart, then resume.", () => manager.Rollback(target.Repo))],
                        "resume" => target.Pending == null
                            ? [Info("No pending operation", target.Repo)]
                            : [Run(target.Pending.RestoreOriginal?"Resume original recovery to "+target.Backup!.Version:"Resume " + target.Pending.Kind + " to " + target.Pending.Version, target.Repo + " — install or verify the saved package after restart.", () => manager.Resume(target.Repo))],
                        "recover" => [Run("Recover original backup", "If the plugin was removed, restore its original saved ZIP instead of the pending package.", () => manager.Recover(target.Repo))],
                        "cancel" => target.Pending?.RestoreOriginal==true?[Info("Original recovery already selected","Resume the saved recovery direction.")]:[Run("Clear pending operation for " + target.Repo, "Only allowed when the original state is intact. Keeps all archives.", () => manager.Cancel(target.Repo))],
                        _ => [Open("Open GitHub releases", target.Repo, "https://github.com/" + target.Repo + "/releases")]
                    };
                case "prerelease":
                    if (arg.Length == 0) return await SourcePicker(keyword,command,token);
                    var prereleaseSource = manager.Require(Repositories.Parse(arg));
                    tail = tail.ToLowerInvariant();
                    if (tail is not ("on" or "off"))
                        return [Navigate(keyword, "Enable prereleases", prereleaseSource.Repo, "prerelease " + prereleaseSource.Repo + " on"),
                                Navigate(keyword, "Stable releases only", prereleaseSource.Repo, "prerelease " + prereleaseSource.Repo + " off")];
                    return [Run("Set prerelease " + tail, prereleaseSource.Repo, () => manager.Configure(prereleaseSource.Repo, prerelease: tail == "on"),refreshLabels:false)];
                case "version":
                    if (arg.Length == 0) return await SourcePicker(keyword,command,token);
                    var versionSource=manager.Require(Repositories.Parse(arg));
                    if(tail.Length==0)return [Info("Release policy for "+versionSource.Repo,"Current: "+(versionSource.ReleaseTag??"latest")+" · ghpm version owner/repo latest or TAG")];
                    string? releaseTag=tail.Equals("latest",StringComparison.OrdinalIgnoreCase)?null:tail;
                    if(!Releases.ValidTag(releaseTag))throw new FormatException("Invalid release tag.");
                    return [Run("Save release policy",releaseTag??"latest",()=>manager.Configure(versionSource.Repo,releaseTag:releaseTag,changeTag:true),refreshLabels:false)];
                case "asset":
                    if (arg.Length == 0) return await SourcePicker(keyword,command,token);
                    var assetSource = manager.Require(Repositories.Parse(arg));
                    if (tail.Length == 0) return [Info("Asset filter for " + assetSource.Repo,
                        "Current: " + (assetSource.AssetPattern ?? "(all compatible ZIPs)") + ". Type ghpm asset owner/repo REGEX or clear.")];
                    string? pattern = tail.Equals("clear", StringComparison.OrdinalIgnoreCase) ? null : tail;
                    Releases.AssetFilter(pattern);
                    return [Run("Save asset filter", pattern ?? "Clear filter", () => manager.Configure(assetSource.Repo, pattern: pattern, changePattern: true),refreshLabels:false)];
                case "watch":
                    if (arg.Equals("on", StringComparison.OrdinalIgnoreCase))
                        return [Run("Enable release notifications", "Checks at most once per 24 hours; never installs automatically.", () => manager.SetWatch(true))];
                    if (arg.Equals("off", StringComparison.OrdinalIgnoreCase))
                        return [Run("Disable release notifications", "Manual checks remain available.", () => manager.SetWatch(false))];
                    return [Navigate(keyword, "Release notifications: " + (manager.Store.Watch ? "on" : "off"),
                        "Enable notifications", "watch on"),
                        Navigate(keyword, "Disable release notifications", "Manual checks only", "watch off")];
                case "backups":
                    return [new Result { Title = "Open backup archive folder", SubTitle = manager.Archives, IcoPath = Icon, Score = 100,
                        Action = _ => { context.API.OpenDirectory(manager.Archives); return true; } }];
                case "restart":
                    return [Run("Restart Flow Launcher", "Apply queued plugin changes.", manager.Restart)];
                case "help":
                    return Menu(keyword, "");
                default:
                    return Menu(keyword, search);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return []; }
        catch (Exception ex) { return [Info("GitHub Plugin Manager", ex.Message)]; }
    }

    private List<Result> Menu(string keyword, string filter)
    {
        var rows = new (string Command, string Title, string Description)[]
        {
            ("gui", "Open manager window", "Manage all installed plugins and sources visually."),
            ("installed", "Installed plugins", "Inventory all local plugins."),
            ("forks", "Detected GitHub forks", "Check repository metadata on GitHub."),
            ("untracked", "Untracked plugins", "Discover local GitHub source candidates."),
            ("import all", "Import all candidates", "Verify package identities and explicitly approve sources."),
            ("add ", "Add repository", "Track a public or authorized private GitHub repository."),
            ("profile", "Portable profiles", "Import, compare and restore a setup from local files or GitHub."),
            ("export", "Export portable profile", "Select plugins and settings to export as JSON or ZIP."),
            ("list", "Tracked sources", "See installed, bound, unbound and pending sources."),
            ("bind ", "Bind existing plugin", "Verify a release ID and link an installed plugin without installing or updating."),
            ("adopt ", "Take installed plugin under management", "Adopt or verify the current build without installing, updating or restarting."),
            ("self", "Update GitHub Plugin Manager", "Check and install a newer version of this manager."),
            ("status", "Package operation status", "Show the current or most recent download, verification or installation stage."),
            ("updates", "Available updates", "Reuse recent release metadata."),
            ("api", "GitHub API usage", "Show observed quota, requests and cooldown without contacting GitHub."),
            ("check", "Refresh releases", "Revalidate tracked sources conditionally; respect GitHub polling limits."),
            ("update all", "Update all", "Prepare unambiguous newer packages, then restart once."),
            ("install ", "Install from a repository", "Review and choose a release ZIP."),
            ("replace ", "Replace with a fork", "Explicit equal/older version replacement, with backup and two restarts."),
            ("rollback ", "Rollback", "Restore the previously backed-up package."),
            ("resume ", "Resume GitHub operation", "Install or verify a pending package after restart."),
            ("native-resume ", "Resume native Store operation", "Review and resume a saved native package."),
            ("native-cancel ", "Cancel native Store operation", "Clear only when original state is intact."),
            ("native-recover ", "Recover native Store backup", "Restore the original saved package if both directories are absent."),
            ("recover ", "Recover original backup", "Restore the original package if a pending operation cannot finish."),
            ("prerelease ", "Prerelease channel", "Enable or disable prereleases per repository."),
            ("asset ", "Asset filter", "Select release ZIPs by a bounded regular expression."),
            ("version ", "Release policy", "Pin a GitHub release tag or return to latest."),
            ("remove ", "Untrack repository", "Keep installed files and backups."),
            ("watch", "Release notifications", "Optional automatic checks; never auto-install."),
            ("backups", "Backup archives", "Open the saved ZIP folder."),
            ("restart", "Restart Flow Launcher", "Activate pending changes.")
        };
        var results = rows.Where(x => x.Command.StartsWith(filter, StringComparison.OrdinalIgnoreCase) ||
                                      x.Title.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .Select(x => Navigate(keyword, x.Title, x.Description, x.Command)).ToList();
        return results.Count > 0 ? results : [Info("Unknown command", "Type ghpm help for available commands.")];
    }

    private async Task<List<Result>> InventoryResults(string keyword,string mode,string filter,CancellationToken token)
    {
        var rows = mode == "forks" ? await manager!.Discover(false,token) : await manager!.BrowseInventoryAsync(token);
        token.ThrowIfCancellationRequested();
        var results = rows.Where(r => (mode != "forks" || r.Identity?.Fork == true) &&
            (mode != "untracked" || r.UserPlugin && r.Source?.PluginId == null) &&
            (r.Name.Contains(filter,StringComparison.OrdinalIgnoreCase) || r.Repository.Contains(filter,StringComparison.OrdinalIgnoreCase)))
            .Select(r =>
            {
                string detail = r.Version + " · " + r.Status + " · " + r.Repository +
                    (!r.UserPlugin ? " · " + r.Detail : r.Identity?.Fork == true ? " · " + r.Kind : "");
                if (r.Repo == null || !r.UserPlugin) return Info(r.Name,detail);
                return Navigate(keyword,r.Name,detail,
                    (r.Source?.PluginId == null ? "import " : "source ") + r.Repo,100);
            }).ToList();
        if (mode == "forks" && rows.Any(r => r.Error != null))
            results.Add(Info("Some repository checks failed","Open ghpm gui to see individual access or network errors."));
        if (results.Count == 0) results.Add(Info("No matching plugins","Use ghpm gui to see all installed plugins and sources."));
        return results;
    }

    private async Task<List<Result>> ImportResults(string keyword,string repo,CancellationToken token)
    {
        var rows = (await manager!.BrowseInventoryAsync(token)).Where(r => r.UserPlugin && r.Repo == repo && r.Source?.PluginId == null).ToList();
        if (rows.Count != 1) return [Info("No unique untracked installed plugin", "Open ghpm gui to inspect source candidates.")];
        var row = rows[0] with { Identity = await manager.GitHub.RepositoryAsync(repo,false,token) };
        var selection = await manager.Latest(row.Source ?? new Source(repo),false,token);
        if (selection == null) return [Info("No matching release ZIP","Choose a valid release source or configure its asset filter.")];
        return selection.Assets.Select(asset => Run("Import " + row.Name + " — " + asset.Name,
            repo + " · " + selection.Release.Tag + " · verifies plugin ID; no installation",
            () => manager.Import(row,selection,asset))).ToList();
    }

    private async Task<List<Result>> ListSources(string keyword,string filter,CancellationToken token)
    {
        var sources = manager!.Store.Snapshot();
        if (sources.Count == 0) return [Navigate(keyword,"Add a repository","No tracked sources yet.","add ")];
        var local = await manager.BrowseInventoryAsync(token);
        token.ThrowIfCancellationRequested();
        var results = new List<Result>();
        foreach (var source in sources)
        {
            try
            {
                var state = manager.DescribeSource(source,local);
                string title = "[" + state.Status + "] " + state.Name;
                string detail = state.Detail + " · " + source.Repo + (source.Prerelease ? " · prereleases" : " · stable") + (source.ReleaseTag!=null?" · pinned "+source.ReleaseTag:"");
                if (!title.Contains(filter,StringComparison.OrdinalIgnoreCase) && !detail.Contains(filter,StringComparison.OrdinalIgnoreCase)) continue;
                string action = state.Action == "restart" ? "restart" : state.Action + " " + source.Repo;
                results.Add(Navigate(keyword,title,detail,action,state.Priority));
            }
            catch (Exception ex)
            {
                if (source.Repo.Contains(filter,StringComparison.OrdinalIgnoreCase))
                    results.Add(Navigate(keyword,"[Unavailable] " + source.Repo,ex.Message,"source " + source.Repo,130));
            }
        }
        return results.Count == 0 ? [Info("No matching tracked sources","Try ghpm list without a filter.")] :
            results.OrderByDescending(x => x.Score).ThenBy(x => x.Title,StringComparer.OrdinalIgnoreCase).ToList();
    }

    private async Task<List<Result>> SourcePicker(string keyword,string command,CancellationToken token)
    {
        var sources = manager!.Store.Snapshot();
        if (sources.Count == 0) return [Navigate(keyword, "Add a repository", "No tracked repositories.", "add ")];
        if(command is "version" or "prerelease" or "asset" or "releases")
            return sources.Select(s=>Navigate(keyword,s.Name??s.Repo,s.Repo+" · "+(s.ReleaseTag??"latest")+
                (s.Prerelease?" · prereleases":" · stable"),command+" "+s.Repo,100)).ToList();
        var local = await manager.BrowseInventoryAsync(token);
        token.ThrowIfCancellationRequested();
        return sources.Where(s => command is not ("bind" or "adopt") || s.Pending == null)
            .Select(s =>
            {
                var state = manager.DescribeSource(s,local);
                return Navigate(keyword,"[" + state.Status + "] " + state.Name,state.Detail + " · " + s.Repo,command + " " + s.Repo,state.Priority);
            }).DefaultIfEmpty(Info("No unbound sources","Use ghpm list to see installed and tracked sources."))
            .OrderByDescending(x => x.Score).ToList();
    }

    private async Task<List<Result>> Updates(string keyword, bool refresh, CancellationToken token)
    {
        var sources = manager!.Store.Snapshot();
        if (sources.Count == 0) return [Navigate(keyword, "Add a repository", "Track a source first.", "add ")];
        var local = await manager.BrowseInventoryAsync(token);
        using var limit = new SemaphoreSlim(1);
        var tasks = sources.Select(async s =>
        {
            await limit.WaitAsync(token);
            try
            {
                if (s.Pending != null) return Navigate(keyword, s.Name ?? s.Repo, s.Pending.RestoreOriginal?"Restore original → "+s.Backup!.Version:"Pending " + s.Pending.Kind + " → " + s.Pending.Version, "resume " + s.Repo, 120);
                if (manager.Modified(s.PluginId)) return Navigate(keyword, s.Name ?? s.Repo, "Restart required", "restart", 110);
                var state = manager.DescribeSource(s,local);
                if (s.PluginId == null || state.Status == "Blocked")
                    return Navigate(keyword,"[" + state.Status + "] " + state.Name,state.Detail + " · " + s.Repo,
                        state.Action == "restart" ? "restart" : state.Action + " " + s.Repo,state.Priority);
                var existing = manager.Installed(s.PluginId);
                var selection = await manager.Latest(s, refresh, token);
                if (selection == null) return Navigate(keyword, s.Name ?? s.Repo, "No matching published ZIP", "source " + s.Repo, 20);
                var current = Versions.Parse(existing?.Version);
                var target = Versions.Parse(selection.Release.Tag, true);
                bool newer = current != null && target != null && target > current;
                string status = existing == null ? "Not installed" : newer ? "Update available" :
                    target == null || current == null ? "Inspect package version" : "No newer release tag";
                return Navigate(keyword, (s.Name ?? s.Repo) + " — " + status,
                    (existing == null ? "Not installed" : "Installed v" + existing.Version) + " → " + selection.Release.Tag + " · " + selection.Assets.Count + " ZIP(s)",
                    "source " + s.Repo, newer ? 100 : 30);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex) { return Navigate(keyword, s.Repo + " — check failed", ex.Message, "source " + s.Repo, 60); }
            finally { limit.Release(); }
        });
        var results = (await Task.WhenAll(tasks)).OrderByDescending(x => x.Score).ToList();
        results.Add(Navigate(keyword, "Update all eligible plugins", "Review the results above; skip ambiguous or unbound sources.", "update all", 10));
        return results;
    }

    private async Task<List<Result>> SourceResults(string keyword, string repo, string command, CancellationToken token,bool refresh=false)
    {
        var source = manager!.Require(repo);
        var results = new List<Result>();
        if (source.Pending != null)
        {
            results.Add(Navigate(keyword, source.Pending.RestoreOriginal?"Pending original recovery":"Pending " + source.Pending.Kind, (source.Pending.RestoreOriginal?source.Backup!.Version:source.Pending.Version) + " — restart before resuming.", "resume " + repo, 200));
            if(source.Pending.Kind!="install"&&!source.Pending.RestoreOriginal)results.Add(Navigate(keyword, "Recover original backup", "Restore the original saved package if the plugin has been removed.", "recover " + repo, 90));
            if(!source.Pending.RestoreOriginal)results.Add(Navigate(keyword, "Cancel pending operation", "Only when no conflicting installation files remain.", "cancel " + repo, 80));
            return results;
        }
        if (manager.Modified(source.PluginId))
            return [Navigate(keyword, "Restart required", repo, "restart", 200)];
        var state = manager.DescribeSource(source,manager.LocalInventoryFor(source));
        if (state.Status == "Blocked")
            return [Info("[Blocked] " + state.Name,state.Detail)];
        var existing = manager.Installed(source.PluginId);
        if (command == "bind" && source.PluginId != null)
            return [Navigate(keyword,"Take under management — " + state.Name,state.Detail + " · no file changes","adopt " + repo,200)];
        if (command is ("bind" or "adopt") && state.Status is ("Blocked" or "Bound elsewhere" or "Restart required"))
            return [Navigate(keyword,"[" + state.Status + "] " + state.Name,state.Detail,"source " + repo,200)];
        if (command == "source")
        {
            if (state.Status is not ("Blocked" or "Bound elsewhere" or "Restart required" or "Not installed"))
                results.Add(Navigate(keyword,"Take under management / verify installed build",state.Detail + " · no install or restart","adopt " + repo,200));
            if (source.PluginId == null && state.Status is not ("Blocked" or "Bound elsewhere" or "Restart required"))
                results.Add(Navigate(keyword,"Bind existing plugin (tracking only)",state.Detail,"bind " + repo,175));
            results.Add(new Result { Title = "[" + state.Status + "] " + state.Name, SubTitle = state.Detail + " · " + repo,
                IcoPath = Icon, Score = 150, Action = _ => false });
        }
        var selected = await manager.Latest(source, refresh, token);
        if (selected == null) results.Add(Info("No matching release ZIP", "Check the prerelease channel or asset filter."));
        else
        {
            foreach (var asset in selected.Assets)
            {
                if (command == "adopt")
                {
                    results.Add(Run("Adopt / verify — " + asset.Name,state.Detail + " · " + selected.Release.Tag + " · no file changes",
                        () => manager.AdoptExisting(repo,selected.Release,asset,state.CandidateId),200));
                    continue;
                }
                if (command == "bind")
                {
                    results.Add(Run("Verify ID & bind — " + asset.Name,
                        state.Detail + " · " + selected.Release.Tag + " · no install or update",
                        () => manager.BindExisting(repo,selected.Release,asset,state.CandidateId),200));
                    continue;
                }
                if (state.Status is "Bound elsewhere" or "Restart required") continue;
                var currentVersion = Versions.Parse(existing?.Version);
                var releaseVersion = Versions.Parse(selected.Release.Tag,true);
                string verb = command == "replace" ? "Replace using" : existing != null && currentVersion != null && releaseVersion != null && releaseVersion <= currentVersion
                    ? "Review / adopt using" : existing != null ? "Update using" :
                    source.PluginId != null ? "Install using" : "Install / update / adopt using";
                results.Add(Run(verb + " " + asset.Name,
                    (existing != null ? "Installed v" + existing.Version + " · " : state.Detail + " · ") +
                    selected.Release.Tag + " · " + (asset.Size / 1024d / 1024d).ToString("0.0") +
                    " MB · manifest version decides update or adoption; explicit Replace is separate.",
                    () => manager.Apply(repo, selected.Release, asset, command == "replace"), 100));
            }
        }
        if (command is "bind" or "adopt")
            results.Add(Navigate(keyword,"Back to tracked source",repo,"source " + repo,20));
        results.Add(Open("View release notes", selected?.Release.Tag ?? repo, "https://github.com/" + repo + "/releases"));
        if (command == "source")
        {
            if (existing != null) results.Add(Navigate(keyword, "Replace with equal/older fork", "Explicit replacement; keeps plugin data files, requires two restarts.", "replace " + repo));
            if (source.Backup != null) results.Add(Navigate(keyword, "Rollback", "Saved version " + source.Backup.Version, "rollback " + repo));
            results.Add(Navigate(keyword, "Prerelease channel", source.Prerelease ? "Enabled" : "Stable only", "prerelease " + repo));
            results.Add(Navigate(keyword, "Asset filter", source.AssetPattern ?? "All compatible ZIPs", "asset " + repo + " "));
            if(repo!=Manager.SelfRepo)results.Add(Navigate(keyword,"Release policy",source.ReleaseTag??"Latest compatible","version "+repo+" "));
            if (repo != Manager.SelfRepo) results.Add(Navigate(keyword, "Untrack repository", "Do not uninstall", "remove " + repo));
        }
        return results;
    }

    private Task<List<Result>> Review(Query query,CancellationToken token,string keyword,string command,Source? source,Func<CancellationToken,Task<List<Result>>> work)
    {
        command = command.Trim();
        ObserveReview(query,token,keyword,command);
        return Task.Run(()=>ReviewResults(keyword,command,source,work),token);
    }

    private List<Result> ReviewResults(string keyword,string command,Source? source,Func<CancellationToken,Task<List<Result>>> work)
    {
        var key = ReviewIdentity(keyword,command,source);
        var task = reviews.Find(key);
        if (task is { IsCompleted: false })
            return [Info("Checking GitHub…",command + " · results will refresh automatically.")];
        bool presentationChanged=task is {IsCompletedSuccessfully:true}&&!CurrentPresentation(key,task.Result);
        bool rebuild=task==null||presentationChanged;
        var refresh = new Result
        {
            Title = rebuild ? (LocalOnlyRefresh(key)?"Refresh local results":"Check GitHub releases") : "Check again",
            SubTitle = command + " · network checks run only after selection; no files are changed.",
            IcoPath = Icon, Score = rebuild ? 200 : 5,
            Action = actionContext =>
            {
                var selectedWork=rebuild?CachedSourceWork(key,work):
                    key.Source!=null&&SourceCommand(key.Command)
                        ?ct=>SourceResults(keyword,key.Source.Repo,key.Command.Split(' ',2)[0],ct,refresh:true):work;
                _=Task.Run(()=>StartReview(keyword,key,selectedWork));
                return false;
            }
        };
        if (task == null || presentationChanged) return [refresh];
        if (task.IsCompletedSuccessfully) return [..task.Result,refresh];
        return [Info("GitHub check failed",ReviewError(task.Exception?.GetBaseException())),refresh];
    }

    private static string ReviewError(Exception? error) => error switch
    {
        OperationCanceledException => "GitHub check timed out or was cancelled. Check your connection and try again.",
        null => "The check was cancelled. Try again.",
        _ => error.Message
    };

    private async Task TrackThenReview(string keyword,string repo,string command)
    {
        try
        {
            PublishReview(keyword,command+" "+repo,[Info("Tracking GitHub source",repo)]);
            manager!.Notify(NoticeKind.Progress,"Tracking GitHub source",repo+" · preparing release check.");
            await manager!.TrackForReview(repo);
            var source = manager.Require(repo);
            var key = ReviewIdentity(keyword,command + " " + repo,source);
            await StartReview(keyword,key,ct => SourceResults(keyword,repo,command,ct));
        }
        catch (Exception ex)
        {
            if (Volatile.Read(ref disposed) != 0) return;
            PublishReview(keyword,command+" "+repo,[Info("GitHub source could not be tracked",ReviewError(ex)),
                new Result { Title="Track and check again",IcoPath=Icon,Score=90,Action=actionContext=>{_ = Task.Run(()=>TrackThenReview(keyword,repo,command));return false;} }]);
            context.API.ShowMsgWithButton("GitHub source could not be tracked","Review / retry",
                () => context.API.ChangeQuery(keyword + " " + command + " " + repo,true),ReviewError(ex));
        }
    }

    private async Task StartReview(string keyword,ReviewKey key,Func<CancellationToken,Task<List<Result>>> work)
    {
        Task<List<Result>>? task = null;
        try
        {
            if (Volatile.Read(ref disposed) != 0) return;
            if (!IsCurrent(key)) { NotifyInvalidated(keyword,key); return; }
            var started = reviews.Start(key,async ct =>
            {
                var results = await work(ct);
                string presentation=PresentationState(key);
                foreach (var result in results)
                {
                    var action = result.Action;
                    if (action == null) continue;
                    result.Action = actionContext =>
                    {
                        var current = reviews.Find(key);
                        if (!IsCurrent(key) || current?.IsCompletedSuccessfully != true ||
                            !ReferenceEquals(current.Result,results)||!CurrentPresentation(key,results))
                        {
                            NotifyInvalidated(keyword,key,publish:current==null||current.IsCompletedSuccessfully&&ReferenceEquals(current.Result,results)&&!CurrentPresentation(key,results));
                            return false;
                        }
                        return action(actionContext);
                    };
                }
                // Presentation changes computed by this review belong to its completed result, not its input key.
                if(completedPresentation.Count>64)completedPresentation.Clear();
                completedPresentation[key]=(results,presentation);
                return results;
            });
            task = started.Task;
            if (!started.Started) return;
            PublishReview(keyword,key.Command,[Info("Checking GitHub…",key.Command)]);
            manager!.Notify(NoticeKind.Progress,"Checking GitHub",key.Command+" · waiting for release information.");
            await task;
            if (Volatile.Read(ref disposed) != 0) return;
            if (IsCurrent(key) && ReferenceEquals(reviews.Find(key),task))
            {
                if(lastCompleted.Count>64)lastCompleted.Clear();
                lastCompleted[(keyword,key.Command)]=key;
                // Keep explicit Check again independent of the cached local-only reconstruction.
                Func<CancellationToken,Task<List<Result>>> nextWork=key.Source!=null&&SourceCommand(key.Command)
                    ?ct=>SourceResults(keyword,key.Source.Repo,key.Command.Split(' ',2)[0],ct,refresh:true):work;
                PublishReview(keyword,key.Command,ReviewResults(keyword,key.Command,key.Source,nextWork));
                manager!.NotifyButton(NoticeKind.ReviewComplete,"GitHub check complete","Review results",
                    () => context.API.ChangeQuery(keyword + " " + key.Command,true),key.Command);
            }
            else NotifyInvalidated(keyword,key,publish:reviews.Find(key)==null||!IsCurrent(key));
        }
        catch (Exception ex)
        {
            if (Volatile.Read(ref disposed) != 0) return;
            if (task == null || IsCurrent(key) && ReferenceEquals(reviews.Find(key),task))
            {
                string message = ReviewError(ex);
                PublishReview(keyword,key.Command,[Info("GitHub check failed",message),
                    new Result { Title="Check again",IcoPath=Icon,Score=90,Action=actionContext=>{_ = Task.Run(()=>StartReview(keyword,key,work));return false;} }]);
                context.API.LogWarn(nameof(Main),message);
                context.API.ShowMsgWithButton("GitHub check failed","Review / retry",
                    () => context.API.ChangeQuery(keyword + " " + key.Command,true),message);
            }
            else NotifyInvalidated(keyword,key,publish:reviews.Find(key)==null||!IsCurrent(key));
        }
    }

    private void NotifyInvalidated(string keyword,ReviewKey key,bool publish=true)
    {
        var current = Volatile.Read(ref activeReview);
        var fresh=ReviewIdentity(keyword,key.Command,key.Source==null?null:manager!.Store.Find(key.Source.Repo));
        if(publish && current != null && current.Keyword==keyword && current.Command==key.Command && !current.Token.IsCancellationRequested &&
            (fresh==key || reviews.Find(fresh)==null))
            PublishReview(keyword,key.Command,[Info("GitHub check needs refresh","Plugin state or credentials changed."),
                Navigate(keyword,"Review / retry",key.Command,key.Command,90)]);
        context.API.ShowMsgWithButton("GitHub check needs refresh","Review / retry",
            () => context.API.ChangeQuery(keyword + " " + key.Command,true),
            "Plugin state or credentials changed during the check. Run it again: " + key.Command);
    }

    private static Result Info(string title, string subtitle) =>
        new() { Title = title, SubTitle = subtitle, IcoPath = Icon, Score = 100, Action = _ => false };
    private Result Navigate(string keyword, string title, string subtitle, string command, int score = 50) =>
        new() { Title = title, SubTitle = subtitle, IcoPath = Icon, Score = score,
            Action = _ => { context.API.ChangeQuery(keyword + " " + command, true); return false; } };
    private Result Run(string title, string subtitle, Func<Task> action, int score = 100,bool refreshLabels=true) =>
        new() { Title = title, SubTitle = subtitle, IcoPath = Icon, Score = score,
            Action = actionContext => { _ = manager!.Run(action,refreshLabels); return true; } };
    private Result Open(string title, string subtitle, string url) =>
        new() { Title = title, SubTitle = subtitle, IcoPath = Icon, Score = 10,
            Action = _ => { context.API.OpenWebUrl(url); return true; } };
}
