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
    private Selection? selectedRelease;
    private InventoryRow? selected;
    private CancellationTokenSource? active;
    private bool ready;
    private bool busy;

    internal InventoryPanel(Manager manager,IPublicAPI api)
    {
        this.manager = manager;
        this.api = api;
        InitializeComponent();
        ready = true;
        Loaded += async (_,_) => await Work(async token =>
        {
            await manager.RefreshLabelsSafe();
            ReloadLocal();
            await Scan(false,token);
        });
        Unloaded += (_,_) => active?.Cancel();
        RefreshActions();
    }

    private async Task Work(Func<CancellationToken,Task> action)
    {
        if (busy) return;
        busy = true;
        using var cts = new CancellationTokenSource();
        active = cts;
        RefreshActions();
        OperationStatus.Text = "Working…";
        try { await action(cts.Token); OperationStatus.Text = "Ready"; }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { OperationStatus.Text = "Cancelled"; }
        catch (Exception ex) { OperationStatus.Text = ex.Message; }
        finally { active = null; busy = false; RefreshActions(); }
    }

    private void ReloadLocal()
    {
        var old = entries.Where(x => x.Repo != null && x.Identity != null)
            .GroupBy(x => x.Repo!).ToDictionary(g => g.Key,g => g.First(),StringComparer.OrdinalIgnoreCase);
        entries = manager.LocalInventory().Select(row => row.Repo != null && old.TryGetValue(row.Repo,out var prev) ?
            row with { Identity = prev.Identity } : row).ToList();
        foreach (var source in manager.Store.Snapshot().Where(s => !entries.Any(r => r.Source?.Repo == s.Repo)))
            entries.Add(new InventoryRow(source.PluginId ?? "",source.Name ?? source.Repo,"Not installed",
                source.Repo,source,true,source.Pending != null ? "Recovery pending" : "Tracked source"));
        ApplyFilter();
    }

    private async Task Scan(bool refresh,CancellationToken token)
    {
        entries = await manager.Discover(refresh,token);
        foreach (var source in manager.Store.Snapshot().Where(s => !entries.Any(r => r.Source?.Repo == s.Repo)))
            entries.Add(new InventoryRow(source.PluginId ?? "",source.Name ?? source.Repo,"Not installed",source.Repo,source,true,
                source.Pending != null ? "Recovery pending" : "Tracked source"));
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        if (!ready) return;
        var key = selected?.Repo ?? selected?.Id;
        string search = Search.Text.Trim();
        var rows = entries.Where(r =>
            (ManagedFilter.IsChecked != true || r.Source != null) &&
            (ForkFilter.IsChecked != true || r.Identity?.Fork == true) &&
            (UntrackedFilter.IsChecked != true || r.UserPlugin && r.Source?.PluginId == null && r.Id.Length > 0) &&
            (search.Length == 0 || r.Name.Contains(search,StringComparison.OrdinalIgnoreCase) ||
                r.Repository.Contains(search,StringComparison.OrdinalIgnoreCase)))
            .OrderBy(r => r.Name,StringComparer.OrdinalIgnoreCase).ToList();
        Rows.ItemsSource = rows;
        Rows.SelectedItem = rows.FirstOrDefault(r => (r.Repo ?? r.Id) == key) ?? rows.FirstOrDefault();
        Summary.Text = $"{entries.Count(r => r.Version != "Not installed")} installed · {manager.Store.Snapshot().Count} tracked sources · " +
            $"{entries.Count(r => r.Status == "Managed")} verified managed · {entries.Count(r => r.Identity?.Fork == true)} detected forks";
    }

    private void Filter_Changed(object sender,RoutedEventArgs e) => ApplyFilter();
    private void Search_Changed(object sender,TextChangedEventArgs e) => ApplyFilter();
    private void Asset_Changed(object sender,SelectionChangedEventArgs e) { if (ready) RefreshActions(); }

    private void Selection_Changed(object sender,SelectionChangedEventArgs e)
    {
        if (!ready) return;
        selected = Rows.SelectedItem as InventoryRow;
        selectedRelease = null;
        Assets.ItemsSource = null;
        Details.Text = selected == null ? "Select a plugin." :
            selected.Name + " · " + selected.Status + "\n" + selected.Repository + "\n" + selected.Detail;
        Prerelease.IsChecked = selected?.Source?.Prerelease == true;
        AssetPattern.Text = selected?.Source?.AssetPattern ?? "";
        ReleaseStatus.Text = selected?.Repo is { } repo && releaseStatuses.TryGetValue(repo,out var status) ?
            status : "Check the selected source to choose a release ZIP.";
        RefreshActions();
    }

    private void RefreshActions()
    {
        if (!ready) return;
        bool source = selected?.Repo != null && selected.UserPlugin;
        bool pending = selected?.Source?.Pending != null;
        bool asset = selectedRelease != null && Assets.SelectedItem is Asset;
        CheckButton.IsEnabled = !busy && source && !pending;
        ImportButton.IsEnabled = !busy && asset && selected?.CanImport == true;
        InstallButton.IsEnabled = !busy && asset && selected?.Source != null && !pending;
        ReplaceButton.IsEnabled = !busy && asset && selected?.Source?.PluginId != null && !pending &&
            selected.Repo != Manager.SelfRepo && selected.Version != "Not installed";
        RollbackButton.IsEnabled = !busy && selected?.Source?.Backup != null && !pending && selected.Repo != Manager.SelfRepo && selected.Version != "Not installed";
        ResumeButton.IsEnabled = !busy && pending;
        RecoverButton.IsEnabled = !busy && pending && selected?.Version == "Not installed";
        RemoveButton.IsEnabled = !busy && selected?.Source != null && !pending && selected.Repo != Manager.SelfRepo;
        RepoButton.IsEnabled = !busy && selected?.Repo != null;
        ChannelButton.IsEnabled = FilterButton.IsEnabled = Prerelease.IsEnabled = AssetPattern.IsEnabled = !busy && selected?.Source != null && !pending;
        CancelButton.IsEnabled = !busy && pending && selected?.Version != "Not installed";
    }

    private async Task CheckSelected(CancellationToken token)
    {
        var row = selected;
        if (row?.Repo == null) return;
        var release = await manager.Latest(row.Source ?? new Source(row.Repo),true,token);
        if (!ReferenceEquals(row,selected)) return;
        selectedRelease = release;
        Assets.ItemsSource = release?.Assets;
        Assets.SelectedIndex = release?.Assets.Count == 1 ? 0 : -1;
        string status = DescribeRelease(row,release);
        releaseStatuses[row.Repo] = status;
        ReleaseStatus.Text = status;
    }

    private static string DescribeRelease(InventoryRow row,Selection? release)
    {
        if (release == null) return "No compatible release ZIP";
        var current = Versions.Parse(row.Version);
        var target = Versions.Parse(release.Release.Tag,true);
        string state = current == null || target == null ? "Inspect package" :
            target > current ? "Update available" : "No newer release tag";
        return $"{state} · {release.Release.Tag} · {release.Assets.Count} ZIP(s)";
    }

    private async Task Mutate(Func<Task> action)
    {
        await manager.Run(action);
        ReloadLocal();
    }
    private async void Scan_Click(object sender,RoutedEventArgs e) => await Work(token => Scan(true,token));
    private async void Check_Click(object sender,RoutedEventArgs e) => await Work(CheckSelected);
    private async void CheckAll_Click(object sender,RoutedEventArgs e) => await Work(async token =>
    {
        foreach (var row in entries.Where(r => r.Source != null && r.Repo != null).GroupBy(r => r.Repo).Select(g => g.First()))
        {
            token.ThrowIfCancellationRequested();
            try { releaseStatuses[row.Repo!] = DescribeRelease(row,await manager.Latest(row.Source!,true,token)); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex) { releaseStatuses[row.Repo!] = ex.Message; }
        }
        if (selected?.Repo is { } repo && releaseStatuses.TryGetValue(repo,out var value)) ReleaseStatus.Text = value;
        Details.Text = string.Join("\n",releaseStatuses.Select(x => x.Key + ": " + x.Value));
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
            await Work(_ => Mutate(() => manager.Configure(source.Repo,prerelease: enabled)));
        }
    }
    private async void SaveFilter_Click(object sender,RoutedEventArgs e)
    {
        if (selected?.Source is { } source)
        {
            string? pattern = string.IsNullOrWhiteSpace(AssetPattern.Text) ? null : AssetPattern.Text.Trim();
            await Work(_ => Mutate(() => manager.Configure(source.Repo,pattern: pattern,changePattern: true)));
        }
    }
    private async void Cancel_Click(object sender,RoutedEventArgs e)
    { if (selected?.Repo is { } repo) await Work(_ => Mutate(() => manager.Cancel(repo))); }
    private void Repo_Click(object sender,RoutedEventArgs e)
    { if (selected?.Repo is { } repo) api.OpenWebUrl("https://github.com/" + repo); }
}
