using Flow.Launcher.Plugin;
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

    internal SettingsPanel(Manager manager, IPublicAPI api, bool standalone = false)
    {
        this.manager = manager;
        this.api = api;
        InitializeComponent();
        OpenWindowButton.Visibility = standalone ? Visibility.Collapsed : Visibility.Visible;
        Labels.IsChecked = manager.Store.ShowLabels;
        Watch.IsChecked = manager.Store.Watch;
        VersionText.Text = "Installed manager version: " + manager.CurrentVersion;
        RefreshStatus();
        ready = true;
        Unloaded += (_, _) => TokenInput.Clear();
        IsVisibleChanged+=(_,_)=>{if(IsVisible&&!busy){ready=false;Labels.IsChecked=manager.Store.ShowLabels;Watch.IsChecked=manager.Store.Watch;ready=true;}};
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

    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        UpdateButton.IsEnabled = false;
        try { await manager.Run(manager.UpdateSelf); }
        finally { UpdateButton.IsEnabled = true; }
    }
}
