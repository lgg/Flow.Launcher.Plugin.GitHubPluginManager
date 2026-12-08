using Flow.Launcher.Plugin;
using GitHubPluginManager.Core;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;

namespace Flow.Launcher.Plugin.GitHubPluginManager;

internal sealed partial class Manager
{
    private readonly IPublicAPI api;
    internal const string SelfRepo = "lgg/flow.launcher.plugin.githubpluginmanager";
    internal const string SelfId = "a4e7fc5e-4058-4db4-b0c8-61a7b3493f25";
    private readonly string ownId;
    private readonly TokenVault vault;
    internal string? CredentialError { get; private set; }
    internal string CurrentVersion { get; }
    internal bool HasToken => GitHub.HasToken;
    private readonly string archiveRoot;
    private readonly string pluginRoot;
    private readonly string profileRoot;
    internal StateStore Store { get; }
    internal GitHubClient GitHub { get; }
    private readonly SemaphoreSlim mutations = new(1, 1);
    private readonly CancellationTokenSource lifetime = new();
    private readonly bool ownsGitHub;
    private Task? watchTask;
    private int stopped;
    private readonly Dictionary<string, string> notified = new(StringComparer.OrdinalIgnoreCase);
    private readonly string architecture = RuntimeInformation.ProcessArchitecture.ToString();
    private static readonly HashSet<string> BuiltInIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "0ECADE17459B49F587BF81DC3A125110", "CEA0FDFC6D3B4085823D60DC76F28855",
        "572be03c74c642baae319fc283e561a8", "6A122269676E40EB86EB543B945932B9",
        "9f8f9b14-2518-4907-b211-35ab6290dee7", "b64d0a79-329a-48b0-b53f-d658318a1bf6",
        "791FC278BA414111B8D1886DFE447410", "D409510CD0D2481F853690A07E6DC426",
        "CEA08895D2544B019B2E9C5009600DF4", "0308FD86DE0A4DEE8D62B9B535370992",
        "565B73353DBF4806919830B9202EE3BF", "5043CETYU6A748679OPA02D27D99677A"
    };

    internal Manager(PluginInitContext context, GitHubClient? gitHub = null)
    {
        api = context.API;
        ownId = context.CurrentPluginMetadata.ID;
        CurrentVersion = context.CurrentPluginMetadata.Version;
        string data = context.CurrentPluginMetadata.PluginSettingsDirectoryPath;
        if (string.IsNullOrWhiteSpace(data)) throw new InvalidOperationException("Flow did not supply the plugin settings directory.");
        Store = new StateStore(data);
        profileRoot = Path.Combine(data,"portable-profiles");
        archiveRoot = Path.Combine(data, "archives");
        Directory.CreateDirectory(archiveRoot);
        if ((File.GetAttributes(archiveRoot) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("Archive directory must not be a junction or symbolic link.");
        pluginRoot = Path.GetFullPath(Path.Combine(api.GetDataDirectory(), "Plugins"));
        ownsGitHub = gitHub == null;
        GitHub = gitHub ?? new GitHubClient();
        vault = new TokenVault(data);
        try { var saved = vault.Read(); if (saved != null) GitHub.SetToken(saved); }
        catch (Exception) { CredentialError = "The saved GitHub token could not be decrypted. Replace or remove it in plugin settings."; }
        RegisterSelf();
    }

    private void RegisterSelf()
    {
        if (!string.Equals(ownId, SelfId, StringComparison.OrdinalIgnoreCase)) return;
        // The manager's own ID is always pinned to its official release source.
        var existing = Store.Find(SelfRepo);
        var other = Store.Snapshot().FirstOrDefault(s => s.Repo != SelfRepo &&
            string.Equals(s.PluginId, ownId, StringComparison.OrdinalIgnoreCase));
        if (other != null)
        {
            // Preserve a previously tracked fork as an unbound source; never inherit its archives.
            if (other.Pending != null) throw new InvalidOperationException("Resolve the manager's old pending source before self-registration.");
            Store.Put(other with { PluginId = null, Name = null, Backup = null, Receipt = null, Adopted = false });
        }
        if (existing == null || existing.PluginId != ownId)
            Store.Put(new Source(SelfRepo, ownId, "GitHub Plugin Manager"));
    }

    internal async Task<string> SaveToken(string value, CancellationToken token)
    {
        if (!await mutations.WaitAsync(0, token)) throw new InvalidOperationException("Another plugin operation is in progress.");
        try
        {
            if (Volatile.Read(ref stopped) != 0) throw new InvalidOperationException("Plugin is shutting down.");
            value = GitHubClient.ValidateToken(value);
            string account = await GitHub.TestTokenAsync(value, token);
            token.ThrowIfCancellationRequested();
            vault.Save(value);
            GitHub.SetToken(value);
            CredentialError = null;
            return account;
        }
        finally { mutations.Release(); }
    }

    internal async Task ClearToken()
    {
        if (!await mutations.WaitAsync(0)) throw new InvalidOperationException("Another plugin operation is in progress.");
        try
        {
            if (Volatile.Read(ref stopped) != 0) throw new InvalidOperationException("Plugin is shutting down.");
            vault.Clear();
            GitHub.SetToken(null);
            CredentialError = null;
        }
        finally { mutations.Release(); }
    }

    internal async Task UpdateSelf()
    {
        if (Modified(ownId)) throw new InvalidOperationException("Restart Flow Launcher to finish the pending self-update.");
        var source = Require(SelfRepo);
        api.ShowMsg("Checking GitHub Plugin Manager","Looking for a newer manager release.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var selected = await Latest(source, true, timeout.Token);
        if (selected == null || selected.Assets.Count != 1)
            throw new InvalidOperationException("No unambiguous manager release ZIP found.");
        var current = Versions.Parse(CurrentVersion);
        var target = Versions.Parse(selected.Release.Tag, true);
        if (target == null || current == null) throw new InvalidOperationException("Unable to compare manager release versions.");
        if (target <= current) { api.ShowMsg("GitHub Plugin Manager", "You already have the latest matching version (" + CurrentVersion + ")."); return; }
        await Apply(SelfRepo, selected.Release, selected.Assets[0], false);
    }

    internal string Archives => archiveRoot;
    internal void StartWatch() => watchTask ??= WatchLoop(lifetime.Token);
    internal void StopWatch()
    {
        if (Interlocked.Exchange(ref stopped, 1) != 0) return;
        lifetime.Cancel();
        RestoreLabels();
        _ = ReleaseResources();
    }
    private async Task ReleaseResources()
    {
        if (watchTask != null) await watchTask;
        await mutations.WaitAsync();
        try { if (ownsGitHub) GitHub.Dispose(); }
        finally { mutations.Release(); }
    }
    internal Task SetWatch(bool enabled)
    {
        Store.SetWatch(enabled);
        api.ShowMsg("Release notifications", enabled ? "Enabled. Checks run periodically while Flow is running." : "Disabled.");
        return Task.CompletedTask;
    }
    private async Task WatchLoop(CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(2), token);
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(30));
            DateTimeOffset last = DateTimeOffset.MinValue;
            do
            {
                if (!Store.Watch || DateTimeOffset.UtcNow - last < TimeSpan.FromHours(6)) continue;
                last = DateTimeOffset.UtcNow;
                var changed = new List<string>();
                foreach (var source in Store.Snapshot())
                {
                    token.ThrowIfCancellationRequested();
                    if (!Store.Watch) break;
                    try
                    {
                        if (source.PluginId == null || source.Pending != null || Modified(source.PluginId)) continue;
                        var existing = Installed(source.PluginId);
                        if (existing == null) continue;
                        var selection = await Latest(source, false, token);
                        if (selection == null || Versions.Parse(selection.Release.Tag, true) is not { } target ||
                            Versions.Parse(existing.Version) is not { } current || target <= current) continue;
                        if (Store.Find(source.Repo) != source || Modified(source.PluginId)) continue;
                        if (notified.TryGetValue(source.Repo, out var seen) && seen == selection.Release.Tag) continue;
                        notified[source.Repo] = selection.Release.Tag;
                        changed.Add(source.Name ?? source.Repo);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                    catch (Exception ex) { api.LogWarn(nameof(Manager), source.Repo + ": " + ex.Message); }
                }
                if (changed.Count > 0 && Store.Watch && !token.IsCancellationRequested)
                    api.ShowMsg("GitHub plugin updates", string.Join(", ", changed) + " — run ghpm updates to review.");
            }
            while (await timer.WaitForNextTickAsync(token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { api.LogError(nameof(Manager), "Release watcher stopped: " + ex.Message); }
    }
    internal PluginMetadata? Installed(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var matches = UniqueMetadata(api.GetAllPlugins().Select(p => p.Metadata))
            .Where(m => string.Equals(m.ID, id, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count > 1) throw new InvalidOperationException("Multiple loaded plugins share this ID. Resolve the duplicate first.");
        return matches.SingleOrDefault();
    }
    internal bool Modified(string? id) => id != null && api.PluginModified(id);
    internal async Task<Selection?> Latest(Source source, bool refresh, CancellationToken token)
    {
        try { return await GitHub.LatestAsync(source, architecture, refresh, token); }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("GitHub release check timed out (45 seconds). Check your connection, proxy or VPN and retry.",ex);
        }
    }
    internal Source Require(string repo) => Store.Find(repo) ?? throw new InvalidOperationException("Track this repository first with ghpm add.");

    internal async Task Run(Func<Task> action)
    {
        try { await RunChecked(action); }
        catch (Exception ex)
        {
            api.LogError(nameof(Manager), ex.GetType().Name + ": " + ex.Message);
            api.ShowMsgError("GitHub Plugin Manager", ex is OperationCanceledException
                ? "The operation timed out or was cancelled. Check your connection and try again." : ex.Message);
        }
    }

    // The launcher reports errors in notifications; the workspace needs the actual result.
    internal async Task RunChecked(Func<Task> action, bool refreshLabels = true)
    {
        if (Volatile.Read(ref stopped) != 0) throw new InvalidOperationException("Plugin is shutting down.");
        if (!await mutations.WaitAsync(0)) throw new InvalidOperationException("Another operation is in progress.");
        try
        {
            if (Volatile.Read(ref stopped) != 0) throw new InvalidOperationException("Plugin is shutting down.");
            await action();
        }
        finally
        {
            mutations.Release();
            if (refreshLabels && Volatile.Read(ref stopped) == 0) await RefreshLabelsSafe();
        }
    }

    internal Task TrackForReview(string repo) => Task.Run(() => RunChecked(() =>
    {
        if (Store.Find(repo) == null) Store.Put(new Source(repo));
        return Task.CompletedTask;
    },refreshLabels:false));

    internal Task Add(string repo)
    {
        if (Store.Find(repo) == null) Store.Put(new Source(repo));
        api.ShowMsg("Repository tracked", repo + " — open ghpm source " + repo + " to select a release.");
        return Task.CompletedTask;
    }

    internal Task Configure(string repo, bool? prerelease = null, string? pattern = null, bool changePattern = false, string? releaseTag=null,bool changeTag=false)
    {
        var source = Require(repo);
        EnsureNotPending(source);
        if (changePattern) Releases.AssetFilter(pattern);
        if(changeTag && (!Releases.ValidTag(releaseTag) || repo==SelfRepo&&releaseTag!=null))throw new FormatException("Invalid tag or self-update pin.");
        Store.Put(source with { Prerelease = prerelease ?? source.Prerelease, AssetPattern = changePattern ? pattern : source.AssetPattern,ReleaseTag=changeTag?releaseTag:source.ReleaseTag });
        GitHub.Invalidate(repo);
        api.ShowMsg("Source settings saved", repo);
        return Task.CompletedTask;
    }

    internal Task Remove(string repo)
    {
        var source = Require(repo);
        if (repo == SelfRepo) throw new InvalidOperationException("The manager's own release source is built in and cannot be removed.");
        EnsureNotPending(source);
        Store.Remove(repo);
        GitHub.Invalidate(repo);
        // Keep backups on disk; untracking is not an uninstall or backup deletion.
        api.ShowMsg("Source removed", "The installed plugin and local backup archives were kept.");
        return Task.CompletedTask;
    }

    private void ValidateReleaseAsset(Source source, Release release, Asset asset)
    {
        EnsureNotPending(source);
        if(source.ReleaseTag!=null&&source.ReleaseTag!=release.Tag)throw new InvalidOperationException("Release does not match the pinned tag.");
        if (release.Draft || ((release.Prerelease || Releases.LooksPrerelease(release.Tag)) && !source.Prerelease))
            throw new InvalidOperationException("Release is no longer allowed by this source.");
        var pattern = Releases.AssetFilter(source.AssetPattern);
        if (pattern != null && !pattern.IsMatch(asset.Name)) throw new InvalidOperationException("Asset no longer matches the configured filter.");
        if (!Releases.IsCompatible(asset.Name, architecture) || !release.Assets.Contains(asset))
            throw new InvalidOperationException("Asset is not a compatible member of this release.");
    }

    internal async Task<bool> BindExisting(string repo, Release release, Asset asset, string? expectedId = null,Version? expectedVersion=null,CancellationToken cancellationToken=default)
    {
        var source = Require(repo);
        if (source.PluginId != null) throw new InvalidOperationException("This source is already bound.");
        ValidateReleaseAsset(source,release,asset);
        string raw = NewArchive(), normalized = NewArchive();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            await GitHub.DownloadAsync(repo,asset,raw,timeout.Token);
            var manifest = await Task.Run(() => Packages.Normalize(raw,normalized));
            timeout.Token.ThrowIfCancellationRequested();
            ValidateIdentity(source,manifest);
            if(expectedVersion!=null&&Versions.Parse(manifest.Version)!=expectedVersion)throw new InvalidDataException("Package version changed after profile review.");
            if (expectedId != null && !string.Equals(expectedId,manifest.ID,StringComparison.Ordinal))
                throw new InvalidDataException("Release ID does not match the detected local candidate. Nothing was linked.");
            var existing = Installed(manifest.ID);
            if (existing == null)
            {
                api.ShowMsg("No installed match",manifest.Name + " is not loaded. Use install if desired. Nothing was changed.");
                return false;
            }
            EnsureUserPlugin(existing);
            if (Modified(existing.ID)) throw new InvalidOperationException("Restart Flow Launcher before binding.");
            if (!string.Equals(existing.ID,manifest.ID,StringComparison.Ordinal))
                throw new InvalidDataException("Plugin ID casing differs from the installed manifest.");
            if (api.ShowMsgBox($"Link installed {existing.Name} {existing.Version} to {repo}?\nRelease: {manifest.Version}\nVerified plugin ID: {manifest.ID}\nNo install, update or file changes. This does not prove the origin of the installed build. Only link trusted sources.",
                "Bind existing plugin",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No) != MessageBoxResult.Yes) return false;
            if (Require(repo) != source) throw new InvalidOperationException("Source changed; review it again.");
            ValidateIdentity(source,manifest);
            if (Modified(existing.ID)) throw new InvalidOperationException("Restart Flow Launcher before binding.");
            Store.Put(source with { PluginId = manifest.ID, Name = existing.Name });
            api.ShowMsg("Source bound",existing.Name + " " + existing.Version + " · installed files unchanged.");
            return true;
        }
        finally { DeleteTemporary(raw); DeleteTemporary(normalized); }
    }

    // Adoption changes only source metadata and, for an exact match, retains a verified release ZIP.
    // The local build is never claimed to originate from GitHub solely because IDs/versions match.
    internal async Task<bool> AdoptExisting(string repo, Release release, Asset asset, string? expectedId = null,Version? expectedVersion=null,CancellationToken cancellationToken=default)
    {
        var source = Require(repo);
        ValidateReleaseAsset(source,release,asset);
        string raw = NewArchive(), normalized = NewArchive();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            await GitHub.DownloadAsync(repo,asset,raw,timeout.Token);
            var manifest = await Task.Run(() => Packages.Normalize(raw,normalized));
            timeout.Token.ThrowIfCancellationRequested();
            ValidateIdentity(source,manifest);
            if(expectedVersion!=null&&Versions.Parse(manifest.Version)!=expectedVersion)throw new InvalidDataException("Package version changed after profile review.");
            if (expectedId != null && !string.Equals(expectedId,manifest.ID,StringComparison.Ordinal))
                throw new InvalidDataException("Release ID does not match the detected local plugin.");
            var existing = Installed(manifest.ID);
            if (existing == null)
            {
                api.ShowMsg("No installed match","Install the plugin first. No files or sources changed.");
                return false;
            }
            var result = await AdoptPackage(source,manifest,existing,normalized);
            if (result.Retain) normalized = "";
            return result.Accepted;
        }
        finally { DeleteTemporary(raw); DeleteTemporary(normalized); }
    }

    private async Task<(bool Accepted,bool Retain)> AdoptPackage(Source source, Manifest manifest, PluginMetadata existing,string normalized)
    {
        EnsureUserPlugin(existing);
        if (Modified(existing.ID)) throw new InvalidOperationException("Restart Flow Launcher before adopting.");
        if (!string.Equals(existing.ID,manifest.ID,StringComparison.Ordinal))
            throw new InvalidDataException("Plugin ID casing differs from the installed manifest.");
        bool matches = manifest.Version == existing.Version &&
            await Task.Run(() => Packages.MatchesDirectory(normalized,existing.PluginDirectory,allowDiagnosticLogs:true));
        if (IsManaged(existing,source) || source.Adopted && !matches)
        {
            api.ShowMsg("Already managed",existing.Name + " " + existing.Version + " · current files unchanged. Use Replace explicitly to switch to an equal/older build.");
            return (true,false);
        }
        if (api.ShowMsgBox($"Manage installed {existing.Name} {existing.Version} using {source.Repo}?\nRelease version: {manifest.Version}\nPlugin ID verified: {manifest.ID}\n" +
            (matches ? "Installed files match this release. The verified ZIP will be retained.\n" :
                "Installed build is not verified against this release. Future updates will use this repository; the installed build is not being replaced.\n") +
            "No installation, update, downgrade or restart. Only approve trusted sources.",
            "Take under management",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No) != MessageBoxResult.Yes)
            return (false,false);
        if (Require(source.Repo) != source) throw new InvalidOperationException("Source changed; review it again.");
        ValidateIdentity(source,manifest);
        var fresh = Installed(existing.ID);
        if (fresh == null || fresh.Version != existing.Version || fresh.PluginDirectory != existing.PluginDirectory || Modified(existing.ID))
            throw new InvalidOperationException("Installed plugin changed. Restart or scan again.");
        EnsureUserPlugin(fresh);
        if (matches && !await Task.Run(() => Packages.MatchesDirectory(normalized,existing.PluginDirectory,allowDiagnosticLogs:true)))
            throw new InvalidOperationException("Installed files changed during verification. Try again.");
        var receipt = matches ? MakeReceipt(normalized,manifest) : source.Receipt;
        Store.Put(source with { PluginId = manifest.ID, Name = existing.Name, Adopted = true, Receipt = receipt });
        api.ShowMsg("Plugin now managed",existing.Name + " " + existing.Version +
            (matches ? " · verified release files" : " · adopted; installed build unverified") + " · no restart needed.");
        return (true,matches);
    }

    internal async Task<bool> Apply(string repo, Release release, Asset asset, bool replace, bool notify = true, string? expectedId = null, Version? expectedVersion = null, CancellationToken cancellationToken = default, bool allowAdoption = true)
    {
        var source = Require(repo);
        ValidateReleaseAsset(source,release,asset);
        string raw = NewArchive(), normalized = NewArchive();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            if (notify) api.ShowMsg("Downloading plugin package",asset.Name + " · " + repo + " · validating before installation.");
            await GitHub.DownloadAsync(repo, asset, raw, timeout.Token);
            var manifest = await Task.Run(() => Packages.Normalize(raw, normalized));
            timeout.Token.ThrowIfCancellationRequested();
            ValidateIdentity(source, manifest);
            if (expectedId != null && manifest.ID != expectedId) throw new InvalidDataException("Profile plugin ID differs from release manifest.");
            if (expectedVersion != null && Versions.Parse(manifest.Version) != expectedVersion)
                throw new InvalidDataException("Profile version differs from release manifest.");
            var existing = Installed(manifest.ID);
            if (string.Equals(manifest.ID, ownId, StringComparison.OrdinalIgnoreCase) && existing == null)
                throw new InvalidOperationException("The running manager is not registered in Flow's loaded plugins. Restart Flow before updating it.");
            bool adoption = existing != null && !replace && Versions.Parse(existing.Version) is { } currentVersion &&
                Versions.Parse(manifest.Version)! <= currentVersion;
            if ((source.PluginId == null && !adoption) || replace)
            {
                string detail = $"{repo}\n{asset.Name}\nPlugin: {manifest.Name} {manifest.Version}\nID: {manifest.ID}\n" +
                    (existing != null ? $"Currently installed: {existing.Name} {existing.Version}\n" : "") +
                    (replace ? "This operation removes the existing version, keeps its data files, and requires two restarts.\n" : "") +
                    "Plugins run code with your account's permissions. Continue only if you trust this repository.";
                if (api.ShowMsgBox(detail, "Confirm GitHub plugin package", MessageBoxButton.YesNo,
                    MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return false;
            }
            if (existing != null)
            {
                EnsureUserPlugin(existing);
                if (Modified(existing.ID)) throw new InvalidOperationException("This plugin already changed. Restart Flow Launcher first.");
                if (!string.Equals(existing.ID, manifest.ID, StringComparison.Ordinal))
                    throw new InvalidOperationException("Plugin ID casing differs from the installed manifest. Refusing an ambiguous replacement.");
                var installedVersion = Versions.Parse(existing.Version) ?? throw new InvalidDataException("Installed plugin has an invalid version.");
                var packageVersion = Versions.Parse(manifest.Version)!;
                if (replace)
                {
                    if (existing.ID == ownId) throw new InvalidOperationException("Replacing the manager itself with an equal/older build is not supported.");
                    if (packageVersion > installedVersion) throw new InvalidOperationException("Use update for a newer version; replace is for equal/older fork versions.");
                    if (await Task.Run(() => Packages.MatchesDirectory(normalized, existing.PluginDirectory,allowDiagnosticLogs:true)))
                    {
                        // Exact same-version replacement is unnecessary: verify and adopt instead.
                        var adopted = await AdoptPackage(source,manifest,existing,normalized);
                        if (adopted.Retain) normalized = "";
                        return false;
                    }
                    var backup = await MakeBackup(existing);
                    var pending = ToPending(normalized, manifest, "replace");
                    Store.Put(source with { PluginId = manifest.ID, Name = manifest.Name, Backup = backup, Pending = pending });
                    normalized = ""; // The journal now owns the validated archive.
                    if (!await api.UninstallPluginAsync(existing, false))
                        throw new InvalidOperationException("Flow refused uninstall. The pending package and backup are kept; inspect the installed plugin and use resume after restart.");
                    if (notify) RestartNotice("Replacement prepared", "Restart, then run ghpm resume " + repo + ". Plugin data files are kept; Flow may reset the action keyword or disabled state.");
                    return true;
                }
                if (packageVersion <= installedVersion)
                {
                    if (!allowAdoption) return false;
                    var adopted = await AdoptPackage(source,manifest,existing,normalized);
                    if (adopted.Retain) normalized = "";
                    return false; // No binary change and no restart needed.
                }

                EnsureDestinationAvailable(manifest);
                var backupForUpdate = await MakeBackup(existing);
                timeout.Token.ThrowIfCancellationRequested();
                var journal = ToPending(normalized,manifest,"update") with
                {
                    Prior = new PriorUpdateBinding(source.PluginId,source.Name,source.Backup)
                };
                var staged = source with { PluginId = manifest.ID, Name = manifest.Name, Backup = backupForUpdate, Pending = journal };
                Store.Put(staged);
                string package = normalized;
                normalized = "";
                await CompleteForwardUpdate(staged,existing,manifest,package,notify);
            }
            else
            {
                if (replace) throw new InvalidOperationException("No installed plugin to replace. Use install.");
                if (Modified(manifest.ID)) throw new InvalidOperationException("Restart Flow Launcher before installing this plugin again.");
                EnsureDestinationAvailable(manifest);
                if (!api.InstallPlugin(ToUserPlugin(manifest, repo, normalized), normalized))
                    throw new InvalidOperationException("Flow rejected installation. The source remains tracked.");
                Store.Put(source with { PluginId = manifest.ID, Name = manifest.Name, Receipt = MakeReceipt(normalized, manifest) });
                normalized = "";
                if (notify) RestartNotice("Installation ready", manifest.Name + " " + manifest.Version);
            }
            return true;
        }
        finally
        {
            DeleteTemporary(raw);
            DeleteTemporary(normalized);
        }
    }

    internal async Task UpdateAll()
    {
        int completed = 0, skipped = 0;
        var errors = new List<string>();
        foreach (var source in Store.Snapshot().OrderBy(s => string.Equals(s.PluginId, ownId, StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                if (source.PluginId == null || source.Pending != null || Modified(source.PluginId))
                { skipped++; continue; }
                var existing = Installed(source.PluginId);
                if (existing == null) { skipped++; continue; }
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                var selected = await Latest(source, false, timeout.Token);
                if (selected == null || selected.Assets.Count != 1 ||
                    Versions.Parse(selected.Release.Tag, true) is not { } target ||
                    Versions.Parse(existing.Version) is not { } current || target <= current)
                { skipped++; continue; }
                if (await Apply(source.Repo, selected.Release, selected.Assets[0], false, false,allowAdoption:false)) completed++;
                else skipped++;
            }
            catch (Exception ex)
            {
                errors.Add(source.Repo + ": " + ex.Message);
                api.LogError(nameof(Manager), errors[^1]);
            }
        }
        string message = $"{completed} prepared; {skipped} skipped (current, unbound, pending or ambiguous); {errors.Count} failed.";
        if (errors.Count > 0) message += " First error: " + errors[0];
        if (completed > 0) RestartNotice("Batch update finished", message);
        else api.ShowMsg("Batch update finished", message);
    }

    private static Source BeforeForwardUpdate(Source staged)
    {
        var prior = staged.Pending?.Prior ?? throw new InvalidOperationException("Missing original update binding.");
        return staged with { PluginId = prior.PluginId, Name = prior.Name, Backup = prior.Backup, Pending = null };
    }

    private async Task<bool> IsOriginalUpdateIntact(Source staged, PluginMetadata existing, Manifest target)
    {
        if (Modified(existing.ID) || Directory.Exists(Destination(target)) || File.Exists(Destination(target))) return false;
        if (staged.Backup is not { } backup || existing.Version != backup.Version) return false;
        var archive = VerifiedArchive(backup.FileName,backup.Sha256);
        return await Task.Run(() => Packages.MatchesDirectory(archive,existing.PluginDirectory));
    }

    private async Task CompleteForwardUpdate(Source staged,PluginMetadata existing,Manifest manifest,string package,bool notify)
    {
        // Flow installs the new directory before removing the old one; false is not proof of no mutation.
        try
        {
            if (!await api.UpdatePluginAsync(existing,ToUserPlugin(manifest,staged.Repo,package),package))
                throw new InvalidOperationException("Flow rejected the update.");
        }
        catch (Exception ex)
        {
            bool unchanged = false;
            try { unchanged = await IsOriginalUpdateIntact(staged,existing,manifest); }
            catch (Exception checkError) { api.LogWarn(nameof(Manager),"Cannot prove unchanged update state: " + checkError.GetType().Name); }
            if (unchanged)
            {
                Store.Put(BeforeForwardUpdate(staged));
                throw new InvalidOperationException("Flow rejected the update without changing the installed package. The original source binding was restored; backup retained: " + staged.Backup!.FileName,ex);
            }
            throw new InvalidOperationException("Flow may have partially applied the update. Both packages and the recovery journal are retained. Restart and run ghpm resume " + staged.Repo + ".",ex);
        }
        Store.Put(staged with { Pending = null, Receipt = ReplacementReceipt(staged.Pending!) });
        if (notify) RestartNotice("Update ready",manifest.Name + " " + manifest.Version);
    }

    private async Task ResumeForwardUpdate(Source source,PluginMetadata? installed,string input)
    {
        var pending = source.Pending!;
        string normalized = NewArchive();
        try
        {
            var manifest = await Task.Run(() => Packages.Normalize(input,normalized));
            ValidateIdentity(source,manifest);
            if (manifest.ID != pending.PluginId || manifest.Version != pending.Version)
                throw new InvalidDataException("Pending update package identity has changed.");
            if (installed != null)
            {
                EnsureUserPlugin(installed);
                if (installed.Version == pending.Version &&
                    await Task.Run(() => Packages.MatchesDirectory(input,installed.PluginDirectory,allowDiagnosticLogs:true)))
                {
                    Store.Put(source with { Pending = null, Receipt = ReplacementReceipt(pending) });
                    api.ShowMsg("Recovery complete","The updated package is installed and verified.");
                    return;
                }
                if (!await IsOriginalUpdateIntact(source,installed,manifest))
                    throw new InvalidOperationException("The update left conflicting or changed files. Inspect the old and new plugin directories; no files were removed. Both saved packages remain available.");
                await CompleteForwardUpdate(source,installed,manifest,input,true);
                return;
            }
            EnsureDestinationAvailable(manifest);
            if (!api.InstallPlugin(ToUserPlugin(manifest,source.Repo,input),input))
                throw new InvalidOperationException("Flow rejected recovery. The update journal is retained.");
            Store.Put(source with { Pending = null, Receipt = ReplacementReceipt(pending) });
            RestartNotice("Update recovered",manifest.Name + " " + manifest.Version);
        }
        finally { DeleteTemporary(normalized); }
    }

    internal async Task Rollback(string repo)
    {
        var source = Require(repo);
        EnsureNotPending(source);
        var existing = Installed(source.PluginId) ?? throw new InvalidOperationException("The tracked plugin is not installed.");
        EnsureUserPlugin(existing);
        if (existing.ID == ownId) throw new InvalidOperationException("The manager cannot uninstall itself for rollback. Use its saved ZIP manually.");
        if (Modified(existing.ID)) throw new InvalidOperationException("Restart Flow Launcher before rolling back.");
        var backup = source.Backup ?? throw new InvalidOperationException("No backup is available for this source.");
        string input = VerifiedArchive(backup.FileName, backup.Sha256), normalized = NewArchive();
        try
        {
            var manifest = await Task.Run(() => Packages.Normalize(input, normalized));
            ValidateIdentity(source, manifest);
            if (!string.Equals(existing.ID, manifest.ID, StringComparison.Ordinal) || manifest.Version != backup.Version)
                throw new InvalidDataException("Backup does not match the tracked plugin.");
            if (Versions.Parse(existing.Version) == null) throw new InvalidDataException("Invalid installed version.");
            if (await Task.Run(() => Packages.MatchesDirectory(normalized, existing.PluginDirectory)))
                throw new InvalidOperationException("The saved package is already installed.");
            var current = await MakeBackup(existing);
            var pending = ToPending(normalized, manifest, "rollback");
            Store.Put(source with { Pending = pending, Backup = current });
            normalized = "";
            if (!await api.UninstallPluginAsync(existing, false))
                throw new InvalidOperationException("Flow refused uninstall; pending rollback and both backup archives were kept.");
            RestartNotice("Rollback prepared", "Restart, then run ghpm resume " + repo + ". Plugin data files are kept; Flow may reset the action keyword or disabled state.");
        }
        finally { DeleteTemporary(normalized); }
    }

    internal async Task Resume(string repo)
    {
        var source = Require(repo);
        var pending = source.Pending ?? throw new InvalidOperationException("No pending update, replacement or rollback.");
        var installed = Installed(pending.PluginId);
        if (Modified(pending.PluginId)) throw new InvalidOperationException("Restart Flow Launcher before resuming.");
        var input = VerifiedArchive(pending.FileName, pending.Sha256);
        if (pending.Kind == "update")
        {
            await ResumeForwardUpdate(source,installed,input);
            return;
        }
        if (installed != null)
        {
            EnsureUserPlugin(installed);
            if (installed.Version == pending.Version &&
                await Task.Run(() => Packages.MatchesDirectory(input, installed.PluginDirectory)))
            {
                Store.Put(source with { Pending = null, Receipt = ReplacementReceipt(pending) });
                api.ShowMsg("Recovery complete", "The saved package is already installed and verified.");
                return;
            }

            var backup = source.Backup ?? throw new InvalidOperationException("The original backup is missing.");
            var original = VerifiedArchive(backup.FileName, backup.Sha256);
            if (installed.Version != backup.Version ||
                !await Task.Run(() => Packages.MatchesDirectory(original, installed.PluginDirectory)))
                throw new InvalidOperationException("The installed files match neither saved package. No files were removed. Inspect the plugin or cancel the operation.");

            if (!await api.UninstallPluginAsync(installed, false))
                throw new InvalidOperationException("Flow refused to remove the verified original; the journal is retained.");
            RestartNotice("Removal prepared", "Restart, then resume " + repo + " again.");
            return;
        }
        string normalized = NewArchive();
        try
        {
            var manifest = await Task.Run(() => Packages.Normalize(input, normalized));
            ValidateIdentity(source, manifest);
            if (manifest.ID != pending.PluginId || manifest.Version != pending.Version)
                throw new InvalidDataException("Pending package identity has changed.");
            EnsureDestinationAvailable(manifest);
            if (!api.InstallPlugin(ToUserPlugin(manifest, repo, normalized), normalized))
                throw new InvalidOperationException("Flow rejected restoration. The pending archive is retained for retry.");
            Store.Put(source with { Pending = null, Name = manifest.Name, PluginId = manifest.ID, Receipt = ReplacementReceipt(pending) });
            RestartNotice("Restoration ready", manifest.Name + " " + manifest.Version + ". Restart to load it.");
        }
        finally { DeleteTemporary(normalized); }
    }

    internal async Task Recover(string repo)
    {
        var source = Require(repo);
        if (source.Pending == null) throw new InvalidOperationException("No pending operation.");
        if (Installed(source.PluginId) != null || Modified(source.PluginId))
            throw new InvalidOperationException("Restart after removal before recovering the original package.");
        var backup = source.Backup ?? throw new InvalidOperationException("No original backup is available.");
        var input = VerifiedArchive(backup.FileName, backup.Sha256);
        string normalized = NewArchive();
        try
        {
            var manifest = await Task.Run(() => Packages.Normalize(input, normalized));
            ValidateIdentity(source, manifest);
            if (manifest.Version != backup.Version) throw new InvalidDataException("Backup version mismatch.");
            if (api.ShowMsgBox($"Restore the original saved package {manifest.Name} {manifest.Version} instead of the pending package?",
                "Recover original plugin", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            EnsureDestinationAvailable(manifest);
            if (source.Pending.Kind == "update")
            {
                if (!api.InstallPlugin(ToUserPlugin(manifest,repo,normalized),normalized))
                    throw new InvalidOperationException("Flow rejected recovery. The update journal is retained.");
                Store.Put(BeforeForwardUpdate(source));
                RestartNotice("Original package restored",manifest.Name + " " + manifest.Version);
                return;
            }
            Store.Put(source with { Pending = ToPending(normalized, manifest, "rollback") });
            string saved = normalized;
            normalized = "";
            if (!api.InstallPlugin(ToUserPlugin(manifest, repo, saved), saved))
                throw new InvalidOperationException("Flow rejected recovery. The recovery journal is retained.");
            Store.Put(source with { Pending = null, Name = manifest.Name, Receipt = null });
            RestartNotice("Original package restored", manifest.Name + " " + manifest.Version);
        }
        finally { DeleteTemporary(normalized); }
    }

    internal async Task Cancel(string repo)
    {
        var source = Require(repo);
        if (source.Pending == null) throw new InvalidOperationException("No pending operation.");
        var installed = Installed(source.PluginId);
        if (installed == null || Modified(source.PluginId))
            throw new InvalidOperationException("Cannot cancel while the original plugin is absent or awaiting restart. Resume instead.");
        if (source.Pending.Kind == "update")
        {
            string normalized = NewArchive();
            try
            {
                var manifest = await Task.Run(() => Packages.Normalize(VerifiedArchive(source.Pending.FileName,source.Pending.Sha256),normalized));
                if (!await IsOriginalUpdateIntact(source,installed,manifest))
                    throw new InvalidOperationException("Cannot cancel: the original package is not intact or new files are present. Resume or resolve the conflicting installation first.");
                Store.Put(BeforeForwardUpdate(source));
            }
            finally { DeleteTemporary(normalized); }
        }
        else Store.Put(source with { Pending = null });
        api.ShowMsg("Pending operation cleared", "All backup and pending ZIP archives were kept.");
    }

    private void ValidateIdentity(Source source, Manifest manifest)
    {
        if (string.Equals(manifest.ID, ownId, StringComparison.OrdinalIgnoreCase) && source.Repo != SelfRepo)
            throw new InvalidOperationException("The manager can only update itself from its official repository.");
        if (BuiltInIds.Contains(manifest.ID)) throw new InvalidOperationException("Built-in Flow Launcher plugins cannot be managed here.");
        if (source.PluginId != null && !string.Equals(source.PluginId, manifest.ID, StringComparison.Ordinal))
            throw new InvalidDataException("Package ID differs from the pinned plugin ID. No files were installed.");
        if (Store.Snapshot().Any(s => s.Repo != source.Repo && string.Equals(s.PluginId, manifest.ID, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Plugin ID is already bound to another source.");
    }

    private string Destination(Manifest manifest) => Path.Combine(pluginRoot,manifest.Name + "-" + manifest.Version);

    private void EnsureDestinationAvailable(Manifest manifest)
    {
        if (!Directory.Exists(pluginRoot) || (File.GetAttributes(pluginRoot) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("Flow user plugin folder is unavailable or redirected.");
        string name = manifest.Name + "-" + manifest.Version;
        if (!Packages.SafeComponent(manifest.Name) || name.Length > 240)
            throw new InvalidDataException("Unsafe target plugin folder name.");
        string target = Destination(manifest);
        if (Directory.Exists(target) || File.Exists(target))
            throw new InvalidOperationException("Target plugin folder already exists. Restart Flow or resolve the leftover directory before installing: " + target);
    }

    internal sealed record PluginLocation(string Status,string Detail)
    {
        internal bool Allowed => Status == "User plugin";
    }

    internal PluginLocation ClassifyLocation(PluginMetadata metadata)
    {
        if (metadata.ID != null && BuiltInIds.Contains(metadata.ID))
            return new("Built-in","Flow Launcher built-in plugin; managed by the host.");
        if (!Packages.ValidId(metadata.ID))
            return new("Invalid ID","Plugin metadata does not contain a valid plugin ID.");
        if (string.IsNullOrWhiteSpace(metadata.PluginDirectory))
            return new("Unavailable","Flow Launcher did not supply the plugin directory.");
        try
        {
            if (!Path.IsPathFullyQualified(metadata.PluginDirectory))
                return new("Unavailable","Plugin directory is not an absolute path.");
            var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(metadata.PluginDirectory));
            string relative = Path.GetRelativePath(pluginRoot,path);
            if (Path.IsPathRooted(relative) || relative == "." || relative == ".." ||
                relative.StartsWith(".." + Path.DirectorySeparatorChar,StringComparison.Ordinal) ||
                relative.Contains(Path.DirectorySeparatorChar))
                return new("External","Outside the Flow Launcher user plugin folder: " + path);
            var rootAttributes = File.GetAttributes(pluginRoot);
            var attributes = File.GetAttributes(path);
            if ((rootAttributes & FileAttributes.Directory) == 0 || (attributes & FileAttributes.Directory) == 0)
                return new("Unavailable","Plugin path is not a directory.");
            if ((rootAttributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.ReparsePoint) != 0)
                return new("Linked directory","User plugin folder or plugin directory is a symbolic link or junction; changes are blocked.");
            return new("User plugin","");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return new("Unavailable","Plugin directory cannot be inspected (" + ex.GetType().Name + ").");
        }
    }

    private void EnsureUserPlugin(PluginMetadata existing)
    {
        var location = ClassifyLocation(existing);
        if (!location.Allowed) throw new InvalidOperationException(location.Status + ": " + location.Detail);
    }

    private async Task<Backup> MakeBackup(PluginMetadata existing)
    {
        string raw = NewArchive(), validated = NewArchive();
        bool keep = false;
        try
        {
            await Task.Run(() => Packages.BackupDirectory(existing.PluginDirectory, raw));
            var manifest = await Task.Run(() => Packages.Normalize(raw, validated));
            if (manifest.ID != existing.ID || manifest.Version != existing.Version)
                throw new InvalidDataException("Installed files do not match Flow's loaded metadata. Restart or repair before updating.");
            var backup = new Backup(Path.GetFileName(validated), Packages.Hash(validated), manifest.Version, DateTimeOffset.UtcNow);
            keep = true;
            return backup;
        }
        finally
        {
            DeleteTemporary(raw);
            if (!keep) DeleteTemporary(validated);
        }
    }

    private string NewArchive()
    {
        EnsureArchiveRoot();
        return Path.Combine(archiveRoot, Guid.NewGuid().ToString("N") + ".zip");
    }
    private void EnsureArchiveRoot()
    {
        if (!Directory.Exists(archiveRoot) || (File.GetAttributes(archiveRoot) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("Archive directory is unavailable or redirected.");
    }
    private string VerifiedArchive(string name, string hash)
    {
        EnsureArchiveRoot();
        if (!name.EndsWith(".zip", StringComparison.Ordinal) ||
            !Guid.TryParseExact(Path.GetFileNameWithoutExtension(name), "N", out _) ||
            Path.GetFileName(name) != name)
            throw new InvalidDataException("Invalid saved archive name.");
        string path = Path.Combine(archiveRoot, name);
        if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 ||
            !string.Equals(Packages.Hash(path), hash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Saved archive is missing or its SHA-256 has changed.");
        return path;
    }
    private static Pending ToPending(string path, Manifest manifest, string kind) =>
        new(Path.GetFileName(path), Packages.Hash(path), manifest.Version, manifest.ID, kind);
    private static void EnsureNotPending(Source source)
    {
        if (source.Pending != null) throw new InvalidOperationException("Resolve the pending operation with ghpm resume or ghpm cancel first.");
    }
    private void DeleteTemporary(string path)
    {
        if (path.Length == 0) return;
        try { EnsureArchiveRoot(); if (File.Exists(path)) File.Delete(path); }
        catch (IOException ex) { api.LogWarn(nameof(Manager), "Temporary ZIP retained: " + ex.Message); }
        catch (UnauthorizedAccessException ex) { api.LogWarn(nameof(Manager), "Temporary ZIP retained: " + ex.Message); }
        catch (InvalidOperationException ex) { api.LogWarn(nameof(Manager), "Temporary ZIP retained: " + ex.Message); }
    }

    private static UserPlugin ToUserPlugin(Manifest m, string repo, string path) => new()
    {
        ID = m.ID, Name = m.Name, Version = m.Version, Language = m.Language,
        Description = m.Description ?? "", Author = m.Author ?? "",
        Website = "https://github.com/" + repo, UrlSourceCode = "https://github.com/" + repo,
        IcoPath = m.IcoPath ?? "", LocalInstallPath = path, MinimumAppVersion = m.MinimumAppVersion ?? ""
    };
    internal Task Restart()
    {
        // Notification callbacks may execute outside the WPF dispatcher.
        void RestartHost() { api.SaveAppAllSettings(); api.RestartApp(); }
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess()) dispatcher.Invoke(RestartHost);
        else RestartHost();
        return Task.CompletedTask;
    }

    private void RestartNotice(string title, string message) =>
        api.ShowMsgWithButton(title, "Restart Flow Launcher", () => { _ = Run(Restart); }, message);
}
