using Flow.Launcher.Plugin;
using GitHubPluginManager.Core;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace Flow.Launcher.Plugin.GitHubPluginManager;

public partial class SettingsPanel : UserControl
{
    private readonly Manager manager;
    private readonly IPublicAPI api;
    private bool ready;
    private bool busy;
    private bool downloadBusy;
    private bool operationBusy;

    internal SettingsPanel(Manager manager, IPublicAPI api, bool standalone = false)
    {
        this.manager = manager;
        this.api = api;
        InitializeComponent();
        OpenWindowButton.Visibility = standalone ? Visibility.Collapsed : Visibility.Visible;
        Labels.IsChecked = manager.Store.ShowLabels;
        Watch.IsChecked = manager.Store.Watch;
        VersionText.Text = "Installed manager version: " + manager.CurrentVersion;
        RefreshDownloads();
        RefreshOperations();
        RefreshApiUsage();
        RefreshStatus();
        ready = true;
        Unloaded += (_, _) => TokenInput.Clear();
        IsVisibleChanged+=(_,_)=>{if(IsVisible&&!busy){ready=false;Labels.IsChecked=manager.Store.ShowLabels;Watch.IsChecked=manager.Store.Watch;ready=true;if(!downloadBusy)RefreshDownloads();if(!operationBusy)RefreshOperations();RefreshApiUsage();}};
    }

    private void RefreshStatus() => AuthStatus.Text = manager.CredentialError ??
        (manager.HasToken ? "A GitHub token is saved. Private repositories are available when permitted." :
            "Not signed in — public repositories only.");

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        busy = true;
        AuthButtons.IsEnabled = false;
        TokenInput.IsEnabled = false;
        string token = TokenInput.Password;
        TokenInput.Clear();
        try
        {
            AuthStatus.Text = "Verifying with GitHub...";
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            string account = await manager.SaveToken(token, timeout.Token);
            AuthStatus.Text = "Authenticated as " + account + ". Token saved.";
        }
        catch (Exception ex)
        {
            // Exception messages from cryptographic or network libraries are not displayed;
            // the candidate token must never appear in diagnostics.
            AuthStatus.Text = ex is FormatException or InvalidOperationException ? ex.Message :
                "Could not verify or save the token. Check its permissions and network connection. Existing credentials were kept.";
        }
        finally { busy = false; AuthButtons.IsEnabled = true; TokenInput.IsEnabled = true; }
    }

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        busy = true;
        AuthButtons.IsEnabled = false;
        try { await manager.ClearToken(); TokenInput.Clear(); RefreshStatus(); }
        catch (Exception) { AuthStatus.Text = "Could not remove the token. Try again after the current operation finishes."; }
        finally { busy = false; AuthButtons.IsEnabled = true; }
    }

    private void Create_Click(object sender, RoutedEventArgs e) =>
        api.OpenWebUrl("https://github.com/settings/personal-access-tokens/new");
    private void Backup_Click(object sender, RoutedEventArgs e) => api.OpenDirectory(manager.Archives);

    private void OpenWindow_Click(object sender,RoutedEventArgs e) => manager.OpenManagerWindow();

    private async void Labels_Changed(object sender,RoutedEventArgs e)
    {
        if (!ready) return;
        bool enabled = Labels.IsChecked == true;
        await manager.Run(() => manager.SetLabels(enabled));
        ready = false;
        Labels.IsChecked = manager.Store.ShowLabels;
        ready = true;
    }

    private async void Watch_Changed(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        bool value = Watch.IsChecked == true;
        await manager.Run(() => manager.SetWatch(value));
        ready = false;
        Watch.IsChecked = manager.Store.Watch;
        ready = true;
    }

    private void RefreshApiUsage()=>ApiUsageText.Text=manager.GitHub.Usage.Describe();
    private void RefreshApiUsage_Click(object sender,RoutedEventArgs e)=>RefreshApiUsage();

    private void RefreshOperations()
    {
        KeepBackups.IsChecked=manager.Store.KeepBackups;
        var prefs=manager.Store.Notifications;
        NotifyProgress.IsChecked=prefs.Progress;
        NotifyReview.IsChecked=prefs.ReviewComplete;
        NotifySource.IsChecked=prefs.SourceChanges;
        NotifyRestart.IsChecked=prefs.RestartRequired;
        NotifyRecovery.IsChecked=prefs.Recovery;
        NotifyBatch.IsChecked=prefs.BatchResult;
        OperationPreferencesStatus.Text="";
    }

    private async Task SaveOperations(bool backups,NotificationPreferences preferences)
    {
        if(operationBusy)return;
        operationBusy=true;
        OperationFields.IsEnabled=OperationButtons.IsEnabled=false;
        try
        {
            await Task.Run(()=>manager.Store.SetOperationPreferences(backups,preferences));
            RefreshOperations();
            OperationPreferencesStatus.Text="Saved.";
        }
        catch(Exception){OperationPreferencesStatus.Text="Could not save preferences. Previous settings were kept.";}
        finally{operationBusy=false;OperationFields.IsEnabled=OperationButtons.IsEnabled=true;}
    }
    private async void SaveOperations_Click(object sender,RoutedEventArgs e)=>
        await SaveOperations(KeepBackups.IsChecked==true,new(NotifyProgress.IsChecked==true,NotifyReview.IsChecked==true,
            NotifySource.IsChecked==true,NotifyRestart.IsChecked==true,NotifyRecovery.IsChecked==true,NotifyBatch.IsChecked==true));
    private async void ResetOperations_Click(object sender,RoutedEventArgs e)=>await SaveOperations(true,new());

    private void RefreshDownloads()
    {
        var policy=manager.Store.Downloads;
        IdleMinutes.Text=policy.IdleMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture);
        TotalMinutes.Text=policy.TotalMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture);
        DownloadStatus.Text="";
    }

    private async Task SaveDownloads(DownloadPolicy policy)
    {
        if(downloadBusy)return;
        if(!policy.IsValid){DownloadStatus.Text="Enter 1–120 whole minutes. No-data timeout must not exceed total download time.";return;}
        downloadBusy=true;
        DownloadFields.IsEnabled=false;
        DownloadButtons.IsEnabled=false;
        try
        {
            await Task.Run(()=>manager.Store.SetDownloadPolicy(policy));
            RefreshDownloads();
            DownloadStatus.Text="Saved. Applies to the next GitHub package download.";
        }
        catch(Exception){DownloadStatus.Text="Could not save download timeouts. Previous settings were kept.";}
        finally{downloadBusy=false;DownloadFields.IsEnabled=true;DownloadButtons.IsEnabled=true;}
    }

    private async void SaveDownloads_Click(object sender,RoutedEventArgs e)
    {
        if(!int.TryParse(IdleMinutes.Text,out int idle)||!int.TryParse(TotalMinutes.Text,out int total))
        {DownloadStatus.Text="Enter whole minutes for both timeouts.";return;}
        await SaveDownloads(new(idle,total));
    }
    private async void ResetDownloads_Click(object sender,RoutedEventArgs e)=>await SaveDownloads(new());

    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        UpdateButton.IsEnabled = false;
        try { await manager.Run(manager.UpdateSelf); }
        finally { UpdateButton.IsEnabled = true; }
    }
}
