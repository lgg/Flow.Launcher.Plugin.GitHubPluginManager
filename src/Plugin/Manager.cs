using Flow.Launcher.Plugin;
using GitHubPluginManager.Core;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;

namespace Flow.Launcher.Plugin.GitHubPluginManager;

internal sealed class Manager
{
    private readonly IPublicAPI api;
    private readonly string ownId;
    private readonly string archiveRoot;
    private readonly string pluginRoot;
    internal StateStore Store { get; }
    internal GitHubClient GitHub { get; }
    private readonly SemaphoreSlim mutations = new(1, 1);
    private readonly CancellationTokenSource lifetime = new();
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
        GitHub = gitHub ?? new GitHubClient();
        api = context.API;
        ownId = context.CurrentPluginMetadata.ID;
        string data = context.CurrentPluginMetadata.PluginSettingsDirectoryPath;
        if (string.IsNullOrWhiteSpace(data)) throw new InvalidOperationException("Flow did not supply the plugin settings directory.");
        Store = new StateStore(data);
        archiveRoot = Path.Combine(data, "archives");
        Directory.CreateDirectory(archiveRoot);
        if ((File.GetAttributes(archiveRoot) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("Archive directory must not be a junction or symbolic link.");
        pluginRoot = Path.GetFullPath(Path.Combine(api.GetDataDirectory(), "Plugins"));
    }

    internal string Archives => archiveRoot;
    internal void StartWatch() => _ = WatchLoop(lifetime.Token);
    internal void StopWatch() => lifetime.Cancel();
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
                if (!await mutations.WaitAsync(0, token)) continue;
                try
                {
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
                finally { mutations.Release(); }
            }
            while (await timer.WaitForNextTickAsync(token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { api.LogError(nameof(Manager), "Release watcher stopped: " + ex.Message); }
    }
    internal PluginMetadata? Installed(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var matches = api.GetAllPlugins().Select(p => p.Metadata)
            .Where(m => string.Equals(m.ID, id, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count > 1) throw new InvalidOperationException("Multiple loaded plugins share this ID. Resolve the duplicate first.");
        return matches.SingleOrDefault();
    }
    internal bool Modified(string? id) => id != null && api.PluginModified(id);
    internal Task<Selection?> Latest(Source source, bool refresh, CancellationToken token) =>
        GitHub.LatestAsync(source, architecture, refresh, token);
    internal Source Require(string repo) => Store.Find(repo) ?? throw new InvalidOperationException("Track this repository first with ghpm add.");

    internal async Task Run(Func<Task> action)
    {
        // A second mutation must not start while an archive is being validated or a plugin is changing.
        if (!await mutations.WaitAsync(0))
        {
            api.ShowMsg("GitHub Plugin Manager", "Another operation is in progress.");
            return;
        }
        try { await action(); }
        catch (Exception ex)
        {
            api.LogError(nameof(Manager), ex.GetType().Name + ": " + ex.Message);
            api.ShowMsgError("GitHub Plugin Manager", ex.Message);
        }
        finally { mutations.Release(); }
    }

    internal Task Add(string repo)
    {
        if (Store.Find(repo) == null) Store.Put(new Source(repo));
        api.ShowMsg("Repository tracked", repo + " — open ghpm source " + repo + " to select a release.");
        return Task.CompletedTask;
    }

    internal Task Configure(string repo, bool? prerelease = null, string? pattern = null, bool changePattern = false)
    {
        var source = Require(repo);
        EnsureNotPending(source);
        if (changePattern) Releases.AssetFilter(pattern);
        Store.Put(source with { Prerelease = prerelease ?? source.Prerelease, AssetPattern = changePattern ? pattern : source.AssetPattern });
        GitHub.Invalidate(repo);
        api.ShowMsg("Source settings saved", repo);
        return Task.CompletedTask;
    }

    internal Task Remove(string repo)
    {
        var source = Require(repo);
        EnsureNotPending(source);
        Store.Remove(repo);
        GitHub.Invalidate(repo);
        // Keep backups on disk; untracking is not an uninstall or backup deletion.
        api.ShowMsg("Source removed", "The installed plugin and local backup archives were kept.");
        return Task.CompletedTask;
    }

    internal async Task<bool> Apply(string repo, Release release, Asset asset, bool replace, bool notify = true)
    {
        var source = Require(repo);
        EnsureNotPending(source);
        if (release.Draft || ((release.Prerelease || Releases.LooksPrerelease(release.Tag)) && !source.Prerelease))
            throw new InvalidOperationException("Release is no longer allowed by this source.");
        var pattern = Releases.AssetFilter(source.AssetPattern);
        if (pattern != null && !pattern.IsMatch(asset.Name)) throw new InvalidOperationException("Asset no longer matches the configured filter.");
        string raw = NewArchive(), normalized = NewArchive();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await GitHub.DownloadAsync(repo, asset, raw, timeout.Token);
            var manifest = await Task.Run(() => Packages.Normalize(raw, normalized));
            ValidateIdentity(source, manifest);
            var existing = Installed(manifest.ID);
            if (source.PluginId == null || replace)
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
                    if (source.PluginId == null)
                    {
                        Store.Put(source with { PluginId = manifest.ID, Name = manifest.Name });
                        if (notify) api.ShowMsg("Source bound", "Installed " + existing.Version + "; package " + manifest.Version +
                            ". No downgrade performed. Use ghpm replace to install an equal/older fork explicitly.");
                        return false;
                    }
                    throw new InvalidOperationException("Package " + manifest.Version + " is not newer than installed " + existing.Version + ".");
                }

                EnsureDestinationAvailable(manifest);
                var backupForUpdate = await MakeBackup(existing);
                // Persist the source binding and rollback archive before asking Flow to modify files.
                Store.Put(source with { PluginId = manifest.ID, Name = manifest.Name, Backup = backupForUpdate });
                if (!await api.UpdatePluginAsync(existing, ToUserPlugin(manifest, repo, normalized), normalized))
                    throw new InvalidOperationException("Flow rejected the update. The previous backup is retained; inspect the installed version.");
                if (notify) RestartNotice("Update ready", manifest.Name + " " + manifest.Version);
            }
            else
            {
                if (replace) throw new InvalidOperationException("No installed plugin to replace. Use install.");
                if (Modified(manifest.ID)) throw new InvalidOperationException("Restart Flow Launcher before installing this plugin again.");
                EnsureDestinationAvailable(manifest);
                Store.Put(source with { PluginId = manifest.ID, Name = manifest.Name });
                if (!api.InstallPlugin(ToUserPlugin(manifest, repo, normalized), normalized))
                    throw new InvalidOperationException("Flow rejected installation. The source remains tracked.");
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
                if (await Apply(source.Repo, selected.Release, selected.Assets[0], false, false)) completed++;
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
            if (Versions.Parse(manifest.Version)! >= (Versions.Parse(existing.Version) ?? throw new InvalidDataException("Invalid installed version.")))
                throw new InvalidOperationException("The saved backup is not older than the installed version.");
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
        var pending = source.Pending ?? throw new InvalidOperationException("No pending replacement or rollback.");
        var installed = Installed(pending.PluginId);
        if (Modified(pending.PluginId)) throw new InvalidOperationException("Restart Flow Launcher before resuming.");
        if (installed != null)
        {
            if (installed.Version == pending.Version)
            {
                // A restart after a successful install may precede persisting the journal.
                // Keep the journal until the user explicitly chooses this resume action.
                throw new InvalidOperationException("A plugin with this ID and version is already loaded. To avoid replacing an unrelated build, inspect it and use ghpm cancel " + repo + " to clear the pending operation.");
            }
            throw new InvalidOperationException("A plugin with this ID is still installed. Resolve it in Flow's plugin manager before resuming; backup retained.");
        }
        var input = VerifiedArchive(pending.FileName, pending.Sha256);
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
            Store.Put(source with { Pending = null, Name = manifest.Name, PluginId = manifest.ID });
            RestartNotice("Restoration ready", manifest.Name + " " + manifest.Version + ". Restart to load it.");
        }
        finally { DeleteTemporary(normalized); }
    }

    internal Task Cancel(string repo)
    {
        var source = Require(repo);
        if (source.Pending == null) throw new InvalidOperationException("No pending operation.");
        if (Installed(source.PluginId) == null || Modified(source.PluginId))
            throw new InvalidOperationException("Cannot cancel while the original plugin is absent or awaiting restart. Resume instead.");
        Store.Put(source with { Pending = null });
        api.ShowMsg("Pending operation cleared", "All backup and pending ZIP archives were kept.");
        return Task.CompletedTask;
    }

    private void ValidateIdentity(Source source, Manifest manifest)
    {
        if (BuiltInIds.Contains(manifest.ID)) throw new InvalidOperationException("Built-in Flow Launcher plugins cannot be managed here.");
        if (source.PluginId != null && !string.Equals(source.PluginId, manifest.ID, StringComparison.Ordinal))
            throw new InvalidDataException("Package ID differs from the pinned plugin ID. No files were installed.");
        if (Store.Snapshot().Any(s => s.Repo != source.Repo && string.Equals(s.PluginId, manifest.ID, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Plugin ID is already bound to another source.");
    }

    private void EnsureDestinationAvailable(Manifest manifest)
    {
        if (!Directory.Exists(pluginRoot) || (File.GetAttributes(pluginRoot) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("Flow user plugin folder is unavailable or redirected.");
        string name = manifest.Name + "-" + manifest.Version;
        if (!Packages.SafeComponent(manifest.Name) || name.Length > 240)
            throw new InvalidDataException("Unsafe target plugin folder name.");
        string target = Path.Combine(pluginRoot, name);
        if (Directory.Exists(target) || File.Exists(target))
            throw new InvalidOperationException("Target plugin folder already exists. Restart Flow or resolve the leftover directory before installing: " + target);
    }

    private void EnsureUserPlugin(PluginMetadata existing)
    {
        if (BuiltInIds.Contains(existing.ID)) throw new InvalidOperationException("Built-in plugins are not supported.");
        var path = Path.GetFullPath(existing.PluginDirectory);
        string relative = Path.GetRelativePath(pluginRoot, path);
        if (Path.IsPathRooted(relative) || relative == "." || relative == ".." ||
            relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            relative.Contains(Path.DirectorySeparatorChar))
            throw new InvalidOperationException("Installed plugin is outside Flow's user plugin directory.");
        if ((File.GetAttributes(pluginRoot) & FileAttributes.ReparsePoint) != 0 ||
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("Plugin directory is a link; refusing to modify it.");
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

    private string NewArchive() => Path.Combine(archiveRoot, Guid.NewGuid().ToString("N") + ".zip");
    private string VerifiedArchive(string name, string hash)
    {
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
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException ex) { api.LogWarn(nameof(Manager), "Temporary ZIP retained: " + ex.Message); }
        catch (UnauthorizedAccessException ex) { api.LogWarn(nameof(Manager), "Temporary ZIP retained: " + ex.Message); }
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
        api.SaveAppAllSettings();
        api.RestartApp();
        return Task.CompletedTask;
    }

    private void RestartNotice(string title, string message) =>
        api.ShowMsgWithButton(title, "Restart Flow Launcher", () => { _ = Run(Restart); }, message);
}
