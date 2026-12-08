using Flow.Launcher.Plugin;
using System.Windows;

namespace Flow.Launcher.Plugin.GitHubPluginManager;

public partial class ManagerWindow : Window
{
    private bool ready;
    internal ManagerWindow(Manager manager,IPublicAPI api)
    {
        InitializeComponent();
        var inventory = new InventoryPanel(manager,api);
        InventoryHost.Content = inventory;
        inventory.BusyChanged += busy => SettingsTab.IsEnabled = !busy;
        SettingsHost.Content = new SettingsPanel(manager,api,true);
        ready = true;
    }
    private void Navigate(object sender,RoutedEventArgs e)
    {
        if (!ready) return;
        bool settings = ReferenceEquals(sender,SettingsTab);
        InventoryHost.Visibility = settings ? Visibility.Collapsed : Visibility.Visible;
        SettingsHost.Visibility = settings ? Visibility.Visible : Visibility.Collapsed;
        if (!settings && InventoryHost.Content is InventoryPanel inventory) inventory.RefreshAfterSettings();
    }
}
