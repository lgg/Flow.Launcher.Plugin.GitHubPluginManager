using Flow.Launcher.Plugin;
using System.Windows;

namespace Flow.Launcher.Plugin.GitHubPluginManager;

public partial class ManagerWindow : Window
{
    private bool ready;
    private readonly ProfilesPanel profiles;
    internal ManagerWindow(Manager manager,IPublicAPI api)
    {
        InitializeComponent();
        var inventory = new InventoryPanel(manager,api);
        profiles = new ProfilesPanel(manager,api);
        InventoryHost.Content = inventory;
        ProfilesHost.Content = profiles;
        inventory.BusyChanged += busy => SettingsTab.IsEnabled = ProfilesTab.IsEnabled = !busy;
        profiles.BusyChanged += busy => SettingsTab.IsEnabled = InventoryTab.IsEnabled = !busy;
        SettingsHost.Content = new SettingsPanel(manager,api,true);
        ready = true;
    }
    internal void OpenProfiles(string view)
    {
        if (!ProfilesTab.IsEnabled) return;
        ProfilesTab.IsChecked = true;
        profiles.OpenView(view);
    }
    private void Navigate(object sender,RoutedEventArgs e)
    {
        if (!ready) return;
        bool settings = ReferenceEquals(sender,SettingsTab), profile = ReferenceEquals(sender,ProfilesTab);
        InventoryHost.Visibility = !settings && !profile ? Visibility.Visible : Visibility.Collapsed;
        SettingsHost.Visibility = settings ? Visibility.Visible : Visibility.Collapsed;
        ProfilesHost.Visibility = profile ? Visibility.Visible : Visibility.Collapsed;
        if (!settings && !profile && InventoryHost.Content is InventoryPanel inventory) inventory.RefreshAfterSettings();
    }
}
