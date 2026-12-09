using Flow.Launcher.Plugin;
using GitHubPluginManager.Core;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace Flow.Launcher.Plugin.GitHubPluginManager;

public partial class InventoryPanel : UserControl
{
    private readonly Manager manager;
    private readonly IPublicAPI api;
    private List<InventoryRow> entries = [];
    private readonly Dictionary<string,string> releaseStatuses = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,Selection?> releases = new(StringComparer.OrdinalIgnoreCase);
    private Selection? selectedRelease;
    private InventoryRow? selected;
    private CancellationTokenSource? active;
    private bool ready;
    private bool busy;
    internal event Action<bool>? BusyChanged;

    internal void RefreshAfterSettings()
    {
        if (busy) return;
        releases.Clear();
        releaseStatuses.Clear();
        _=Work(async token=>await ReloadLocal(token));
    }

    internal InventoryPanel(Manager manager,IPublicAPI api)
    {
        this.manager = manager;
        this.api = api;
        InitializeComponent();
        ready = true;
        Loaded += async (_,_) => await Work(ReloadLocal);
        Unloaded += (_,_) => active?.Cancel();
        ShowSelection();
    }

    private async Task Work(Func<CancellationToken,Task> action)
    {
        if (busy) return;
        busy = true;
        BusyChanged?.Invoke(true);
        using var cts = new CancellationTokenSource();
        active = cts;
        RefreshActions();
        OperationStatus.Text = "Working…";
        try { await action(cts.Token); OperationStatus.Text = "Ready"; }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { OperationStatus.Text = "Cancelled"; }
        catch (Exception ex) { OperationStatus.Text = ex.Message; }
        finally { active = null; busy = false; RefreshActions(); BusyChanged?.Invoke(false); }
    }

    private async Task ReloadLocal(CancellationToken token=default)
    {
        var old = entries.Where(x => x.Repo != null && (x.Identity != null || x.Error != null))
            .GroupBy(x => x.Repo!).ToDictionary(g => g.Key,g => g.First(),StringComparer.OrdinalIgnoreCase);
        var local=await manager.BrowseInventoryAsync(token);
        token.ThrowIfCancellationRequested();
        entries = local.Select(row => row.Repo != null && old.TryGetValue(row.Repo,out var prev) ?
            row with { Identity = row.UserPlugin ? prev.Identity : null, Error = row.UserPlugin ? prev.Error : null } : row).ToList();
        foreach (var source in manager.Store.Snapshot().Where(s => !entries.Any(r => r.Source?.Repo == s.Repo)))
            entries.Add(new InventoryRow(source.PluginId ?? "",source.Name ?? source.Repo,source.PluginId == null ? "Unknown" : "Not installed",
                source.Repo,source,true,source.Pending != null ? "Recovery pending" : source.PluginId == null ? "Not bound · installation unknown" : "Not installed"));
        ApplyFilter();
    }

    private async Task Scan(bool refresh,CancellationToken token)
    {
        if (refresh) { releases.Clear(); releaseStatuses.Clear(); ApplyFilter(); }
        entries = await manager.Discover(refresh,token);
        foreach (var source in manager.Store.Snapshot().Where(s => !entries.Any(r => r.Source?.Repo == s.Repo)))
            entries.Add(new InventoryRow(source.PluginId ?? "",source.Name ?? source.Repo,source.PluginId == null ? "Unknown" : "Not installed",source.Repo,source,true,
                source.Pending != null ? "Recovery pending" : source.PluginId == null ? "Not bound · installation unknown" : "Not installed"));
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        if (!ready) return;
        (string Id,string? Repo)? key = selected == null ? null : (selected.Id, selected.Repo);
        string search = Search.Text.Trim();
        var rows = entries.Where(r =>
            (TrackedFilter.IsChecked != true || r.Source != null) &&
            (ManagedFilter.IsChecked != true || r.Managed) &&
            (ForkFilter.IsChecked != true || r.Identity?.Fork == true) &&
            (UpdatesFilter.IsChecked != true || r.Repo != null && releaseStatuses.TryGetValue(r.Repo,out var releaseStatus) && releaseStatus.StartsWith("Update available",StringComparison.Ordinal)) &&
            (UntrackedFilter.IsChecked != true || r.UserPlugin && r.Source?.PluginId == null && r.Id.Length > 0) &&
            (search.Length == 0 || r.Name.Contains(search,StringComparison.OrdinalIgnoreCase) ||
                r.Repository.Contains(search,StringComparison.OrdinalIgnoreCase) || r.Status.Contains(search,StringComparison.OrdinalIgnoreCase)))
            .OrderBy(r => r.Name,StringComparer.OrdinalIgnoreCase)
            .Select(r => r with { ReleaseSummary = r.Repo != null && releaseStatuses.TryGetValue(r.Repo,out var status) ? status : null }).ToList();
        Rows.ItemsSource = rows;
        Rows.SelectedItem = rows.FirstOrDefault(r => key.HasValue && (r.Id,r.Repo) == key.Value) ?? rows.FirstOrDefault();
        ShowSelection();
        ResultCount.Text = $"{rows.Count} shown";
        EmptyList.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Summary.Text = $"{entries.Count(r => r.Version is not ("Not installed" or "Unknown"))} installed · {manager.Store.Snapshot().Count} tracked sources · " +
             $"{entries.Count(r => r.Managed)} managed ({entries.Count(r => r.Status == "Managed")} verified) · {entries.Count(r => r.Identity?.Fork == true)} detected forks";
    }

    private void Body_SizeChanged(object sender,SizeChangedEventArgs e)
    {
        if (!ready) return;
        bool narrow = e.NewSize.Width < 680 && e.NewSize.Height >= 380;
        ListColumn.Width = narrow ? new GridLength(1,GridUnitType.Star) : new GridLength(5,GridUnitType.Star);
        DetailColumn.Width = narrow ? new GridLength(0) : new GridLength(6,GridUnitType.Star);
        ListRow.Height = narrow ? new GridLength(2,GridUnitType.Star) : new GridLength(1,GridUnitType.Star);
        DetailRow.Height = narrow ? new GridLength(3,GridUnitType.Star) : new GridLength(0);
        Grid.SetRow(DetailPane,narrow ? 1 : 0);
        Grid.SetColumn(DetailPane,narrow ? 0 : 1);
        DetailPane.Margin = narrow ? new Thickness(0,10,0,0) : new Thickness(12,0,0,0);
    }

    private void Filter_Changed(object sender,RoutedEventArgs e) => ApplyFilter();
    private void Search_Changed(object sender,TextChangedEventArgs e) => ApplyFilter();
    private void Asset_Changed(object sender,SelectionChangedEventArgs e) { if (ready) RefreshActions(); }

    private void Selection_Changed(object sender,SelectionChangedEventArgs e) => ShowSelection();

    private void ShowSelection()
    {
        if (!ready) return;
        selected = Rows.SelectedItem as InventoryRow;
        selectedRelease = selected?.Repo is { } sourceRepo && releases.TryGetValue(sourceRepo,out var cached) ? cached : null;
        Assets.ItemsSource = selectedRelease?.Assets;
        Assets.SelectedIndex = selectedRelease?.Assets.Count == 1 ? 0 : -1;
        DetailName.Text = selected?.Name ?? "Select a plugin";
        DetailState.Text = selected == null ? "" : selected.Status + "  ·  " + selected.Version;
        DetailRepo.Text = selected?.Repository ?? "";
        Details.Text = selected?.Detail ?? "Choose a plugin from the list to view its source and available actions.";
        DetailContent.Visibility = selected == null ? Visibility.Collapsed : Visibility.Visible;
        Advanced.IsExpanded = selected?.Source?.Pending != null;
        Prerelease.IsChecked = selected?.Source?.Prerelease == true;
        AssetPattern.Text = selected?.Source?.AssetPattern ?? "";
        ReleaseTag.Text = selected?.Source?.ReleaseTag ?? "";
        BackupPolicy.SelectedIndex=selected?.Source?.KeepBackups switch{true=>1,false=>2,_=>0};
        BackupEffective.Text=selected?.Source is { } source?
            "Effective: "+(manager.Store.RetainBackups(source)?"keep":"do not keep")+" previous versions after successful updates.":"";
        ReleaseStatus.Text = selected?.Repo is { } repo && releaseStatuses.TryGetValue(repo,out var status) ?
            status : "Check the selected source to choose a release ZIP.";
        RefreshActions();
    }

    private void RefreshActions()
    {
        if (!ready) return;
        bool source = selected?.Repo != null && selected.UserPlugin;
        bool pending = selected?.Source?.Pending != null;
        bool canChange = selected?.UserPlugin == true && selected.Status is not ("Restart required" or "Restart / recovery pending");
        bool asset = selectedRelease != null && Assets.SelectedItem is Asset;
        GlobalActions.IsEnabled = !busy;
        AddAction.IsEnabled = !busy;
        BusyIndicator.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        Assets.IsEnabled = !busy && selectedRelease is { Assets.Count: > 0 };
        ReleaseSection.Visibility = source && !pending ? Visibility.Visible : Visibility.Collapsed;
        Advanced.Visibility = selected?.Source != null ? Visibility.Visible : Visibility.Collapsed;
        RecoverySection.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
        ImportButton.Visibility = selected?.Source == null && selected?.Id.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        BindButton.Visibility = selected?.Source is { PluginId: null } ? Visibility.Visible : Visibility.Collapsed;
        BindButton.IsEnabled = !busy && source && canChange && !pending && asset && selected?.Source is { PluginId: null };
        bool canAdopt = source && selected?.Source != null && selected.Version != "Not installed";
        AdoptButton.Visibility = canAdopt ? Visibility.Visible : Visibility.Collapsed;
        AdoptButton.IsEnabled = !busy && canChange && !pending && asset && canAdopt;
        AdoptButton.Content = selected?.Managed == true ? "Verify installed build" : "Take under management";
        InstallButton.Visibility = selected?.Source != null ? Visibility.Visible : Visibility.Collapsed;
        var currentVersion = Versions.Parse(selected?.Version);
        var releaseVersion = Versions.Parse(selectedRelease?.Release.Tag,true);
        InstallButton.Content = currentVersion != null && releaseVersion != null && releaseVersion <= currentVersion ? "Review / adopt package" : "Install / update";
        CheckButton.IsEnabled = !busy && source && !pending;
        ImportButton.IsEnabled = !busy && canChange && asset && selected?.CanImport == true;
        InstallButton.IsEnabled = !busy && source && canChange && asset && selected?.Source != null && !pending;
        ReplaceButton.IsEnabled = !busy && canChange && asset && selected?.Source?.PluginId != null && !pending &&
            selected.Repo != Manager.SelfRepo && selected.Version != "Not installed";
        RollbackButton.IsEnabled = !busy && canChange && selected?.Source?.Backup != null && !pending && selected.Repo != Manager.SelfRepo && selected.Version != "Not installed";
        ResumeButton.IsEnabled = !busy && pending && selected?.UserPlugin == true;
        RecoverButton.IsEnabled = !busy && pending && selected?.Version == "Not installed" && selected?.Source?.Pending?.Kind!="install" && selected?.Source?.Pending?.RestoreOriginal!=true;
        RemoveButton.IsEnabled = !busy && selected?.Source != null && !pending && selected.Repo != Manager.SelfRepo;
        RepoButton.IsEnabled = !busy && selected?.Repo != null;
        RepoButton.Visibility = selected?.Repo != null ? Visibility.Visible : Visibility.Collapsed;
        ChannelButton.IsEnabled = FilterButton.IsEnabled = Prerelease.IsEnabled = AssetPattern.IsEnabled = !busy && selected?.Source != null && !pending;
        TagButton.IsEnabled=ReleaseTag.IsEnabled=!busy&&selected?.Source!=null&&!pending&&selected.Repo!=Manager.SelfRepo;
        BackupPolicyButton.IsEnabled=BackupPolicy.IsEnabled=!busy&&selected?.Source!=null&&!pending;
        CancelButton.IsEnabled = !busy && pending && selected?.Source?.Pending?.RestoreOriginal!=true && (selected?.Version != "Not installed" || selected?.Source?.Pending?.Kind=="install");
    }

    private async Task CheckSelected(CancellationToken token)
    {
        var row = selected;
        if (row?.Repo == null) return;
        releases.Remove(row.Repo);
        releaseStatuses.Remove(row.Repo);
        selectedRelease = null;
        Assets.ItemsSource = null;
        ReleaseStatus.Text = "Checking GitHub…";
        try
        {
            var release = await manager.Latest(row.Source ?? new Source(row.Repo),false,token);
            releases[row.Repo] = release;
            releaseStatuses[row.Repo] = DescribeRelease(row,release);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) { releaseStatuses[row.Repo] = "Check failed: " + ex.Message; throw; }
        finally { ApplyFilter(); }
    }

    private static string DescribeRelease(InventoryRow row,Selection? release)
    {
        if (release == null) return "No compatible release ZIP";
        var current = Versions.Parse(row.Version);
        var target = Versions.Parse(release.Release.Tag,true);
        string state = row.Version == "Unknown" ? "Verify package ID" : row.Version == "Not installed" ? "Ready to install" : current == null || target == null ? "Inspect package" :
            target > current ? "Update available" : row.Managed ? "Already managed · verify if needed" : "No newer release · take under management";
        return $"{state} · {release.Release.Tag} · {release.Assets.Count} ZIP(s)";
    }

    private async Task Mutate(Func<Task> action,bool refreshLabels=true)
    {
        try
        {
            await Task.Run(()=>manager.RunChecked(action,refreshLabels));
        }
        finally
        {
            releases.Clear();
            releaseStatuses.Clear();
            await ReloadLocal();
        }
    }
    private async void Scan_Click(object sender,RoutedEventArgs e) => await Work(token => Scan(true,token));
    private async void Check_Click(object sender,RoutedEventArgs e) => await Work(CheckSelected);
    private async void CheckAll_Click(object sender,RoutedEventArgs e) => await Work(async token =>
    {
        foreach (var row in entries.Where(r => r.UserPlugin && r.Source != null && r.Repo != null && r.Source.Pending == null).GroupBy(r => r.Repo).Select(g => g.First()))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var release = await manager.Latest(row.Source!,false,token);
                releases[row.Repo!] = release;
                releaseStatuses[row.Repo!] = DescribeRelease(row,release);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex) { releases.Remove(row.Repo!); releaseStatuses[row.Repo!] = "Check failed: " + ex.Message; }
        }
        ApplyFilter();
    });
    private async void Add_Click(object sender,RoutedEventArgs e) => await Work(async _ =>
    {
        var repo = Repositories.Parse(RepoInput.Text);
        await Mutate(() => manager.Add(repo));
        RepoInput.Clear();
    });
    private async void UpdateAll_Click(object sender,RoutedEventArgs e) => await Work(async _ =>
    {
        if (api.ShowMsgBox("Install newer eligible packages from your tracked sources? Review updates first.",
            "Update all",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No) == MessageBoxResult.Yes)
            await Mutate(manager.UpdateAll);
    });
    private async void ImportAll_Click(object sender,RoutedEventArgs e) => await Work(_ => Mutate(manager.ImportAll));
    private async void Import_Click(object sender,RoutedEventArgs e)
    {
        if (selected is { } row && selectedRelease is { } release && Assets.SelectedItem is Asset asset)
            await Work(_ => Mutate(() => manager.Import(row,release,asset)));
    }
    private async void Bind_Click(object sender,RoutedEventArgs e)
    {
        if (selected is { Source: { PluginId: null } source } row && selectedRelease is { } release && Assets.SelectedItem is Asset asset)
            await Work(_ => Mutate(() => manager.BindExisting(source.Repo,release.Release,asset,row.Id.Length == 0 ? null : row.Id)));
    }
    private async void Adopt_Click(object sender,RoutedEventArgs e)
    {
        if (selected is { Source: { } source } row && selectedRelease is { } release && Assets.SelectedItem is Asset asset)
            await Work(_ => Mutate(() => manager.AdoptExisting(source.Repo,release.Release,asset,row.Id.Length == 0 ? null : row.Id)));
    }
    private async void Install_Click(object sender,RoutedEventArgs e) => await Apply(false);
    private async void Replace_Click(object sender,RoutedEventArgs e) => await Apply(true);
    private async Task Apply(bool replace)
    {
        if (selected?.Repo is { } repo && selectedRelease is { } release && Assets.SelectedItem is Asset asset)
            await Work(_ => Mutate(() => manager.Apply(repo,release.Release,asset,replace)));
    }
    private async void Rollback_Click(object sender,RoutedEventArgs e)
    {
        if (selected?.Repo is { } repo && api.ShowMsgBox("Restore the saved backup? This requires two restarts.",
            "Rollback",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No) == MessageBoxResult.Yes)
            await Work(_ => Mutate(() => manager.Rollback(repo)));
    }
    private async void Resume_Click(object sender,RoutedEventArgs e)
    { if (selected?.Repo is { } repo) await Work(_ => Mutate(() => manager.Resume(repo))); }
    private async void Recover_Click(object sender,RoutedEventArgs e)
    { if (selected?.Repo is { } repo) await Work(_ => Mutate(() => manager.Recover(repo))); }
    private async void Remove_Click(object sender,RoutedEventArgs e)
    {
        if (selected?.Repo is { } repo && api.ShowMsgBox("Stop tracking this source? Installed files and backups stay.",
            "Untrack",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No) == MessageBoxResult.Yes)
            await Work(_ => Mutate(() => manager.Remove(repo)));
    }
    private async void Channel_Click(object sender,RoutedEventArgs e)
    {
        if (selected?.Source is { } source)
        {
            bool enabled = Prerelease.IsChecked == true;
            await Work(_ => Mutate(() => manager.Configure(source.Repo,prerelease: enabled),refreshLabels:false));
        }
    }
    private async void SaveFilter_Click(object sender,RoutedEventArgs e)
    {
        if (selected?.Source is { } source)
        {
            string? pattern = string.IsNullOrWhiteSpace(AssetPattern.Text) ? null : AssetPattern.Text.Trim();
            await Work(_ => Mutate(() => manager.Configure(source.Repo,pattern: pattern,changePattern: true),refreshLabels:false));
        }
    }
    private async void Tag_Click(object sender,RoutedEventArgs e)
    {
        if(selected?.Source is { } source)
        {
            string? tag=string.IsNullOrWhiteSpace(ReleaseTag.Text)?null:ReleaseTag.Text.Trim();
            await Work(_=>Mutate(()=>manager.Configure(source.Repo,releaseTag:tag,changeTag:true),refreshLabels:false));
        }
    }
    private async void BackupPolicy_Click(object sender,RoutedEventArgs e)
    {
        if(selected?.Source is not { } source)return;
        bool? retain=BackupPolicy.SelectedIndex switch{1=>true,2=>false,_=>null};
        await Work(_=>Mutate(()=>manager.SetBackupPolicy(source.Repo,retain),refreshLabels:false));
    }
    private async void Cancel_Click(object sender,RoutedEventArgs e)
    { if (selected?.Repo is { } repo) await Work(_ => Mutate(() => manager.Cancel(repo))); }
    private void Repo_Click(object sender,RoutedEventArgs e)
    { if (selected?.Repo is { } repo) api.OpenWebUrl("https://github.com/" + repo); }
}
