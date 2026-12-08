using Flow.Launcher.Plugin;
using GitHubPluginManager.Core;
using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace Flow.Launcher.Plugin.GitHubPluginManager;

public partial class ProfilesPanel : UserControl
{
    private readonly Manager manager;
    private readonly IPublicAPI api;
    private readonly ObservableCollection<PlanRow> plan=[];
    private readonly ObservableCollection<ExportRow> export=[];
    private readonly Dictionary<string,byte[]> files=new(StringComparer.OrdinalIgnoreCase);
    private LoadedProfile? loaded;
    private CancellationTokenSource? active;
    internal event Action<bool>? BusyChanged;

    internal ProfilesPanel(Manager manager,IPublicAPI api)
    {
        this.manager=manager; this.api=api;
        InitializeComponent();
        PlanRows.ItemsSource=plan; ExportRows.ItemsSource=export;
        try { RefreshSaved(); } catch(Exception ex) { Status.Text=ex.Message; }
        Unloaded+=(_,_)=>active?.Cancel();
    }
    internal void OpenView(string view)
    {
        if(active!=null) return;
        Views.SelectedIndex=view=="export"?1:view=="saved"?2:0;
        if(view=="export") Run(async _=> { ReadExport(); await Task.CompletedTask; });
        if(view=="resume") Run(Resume);
        if(view=="check" && loaded!=null) Run(Compare);
    }
    private async void Run(Func<CancellationToken,Task> work)
    {
        if(active!=null) return;
        using var cts=new CancellationTokenSource(); active=cts;
        Views.IsEnabled=false; CancelButton.IsEnabled=true; BusyChanged?.Invoke(true);
        Status.Text="Working…";
        try { await work(cts.Token); if(Status.Text=="Working…") Status.Text="Ready"; }
        catch(OperationCanceledException) when(cts.IsCancellationRequested) { Status.Text="Cancelled. Completed actions are retained."; }
        catch(Exception ex) { Status.Text=ex.Message; }
        finally { active=null; Views.IsEnabled=true; CancelButton.IsEnabled=false; BusyChanged?.Invoke(false); }
    }
    private void Cancel_Click(object sender,RoutedEventArgs e)=>active?.Cancel();
    private void Browse_Click(object sender,RoutedEventArgs e)
    {
        var dialog=new OpenFileDialog { Filter="Portable profile (*.json;*.zip)|*.json;*.zip",CheckFileExists=true };
        if(dialog.ShowDialog()==true) Location.Text=dialog.FileName;
    }
    private void Load_Click(object sender,RoutedEventArgs e)=>Run(Load);
    private async Task Load(CancellationToken token)
    {
        loaded=null; plan.Clear(); ApplyButton.IsEnabled=false; PreviewHeader.Text="Loading profile…";
        loaded=await manager.LoadProfile(Location.Text,token);
        await Compare(token);
    }
    private void Compare_Click(object sender,RoutedEventArgs e)=>Run(Compare);
    private async Task Compare(CancellationToken token)
    {
        if(loaded==null) throw new InvalidOperationException("Load a profile first.");
        plan.Clear(); ApplyButton.IsEnabled=false;
        var steps=await manager.PlanProfile(loaded.Profile,token);
        foreach(var step in steps) plan.Add(new PlanRow(step));
        PreviewHeader.Text=loaded.Profile.Name+" · "+loaded.Revision+" · "+steps.Count+" entries · review each action";
        ApplyButton.IsEnabled=steps.Any(s=>s.Allowed);
        Status.Text="Comparison complete. No installed files changed.";
    }
    private void Resume_Click(object sender,RoutedEventArgs e)=>Run(Resume);
    private async Task Resume(CancellationToken token)
    {
        loaded=await manager.ResumeProfile(token);
        await Compare(token);
    }
    private void Apply_Click(object sender,RoutedEventArgs e)=>Run(async token=>
    {
        if(loaded==null) return;
        var selected=plan.Where(row=>row.Selected&&row.Step.Allowed).Select(row=>row.Step).ToArray();
        if(selected.Length==0) throw new InvalidOperationException("Select at least one permitted action.");
        if(api.ShowMsgBox("Apply "+selected.Length+" reviewed actions? Plugins execute code with your account permissions. Approve only a trusted profile. No automatic removals or downgrades.",
            "Apply portable profile",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        await manager.RunChecked(async ()=>
        {
            var results=await manager.ApplyProfile(loaded,selected,result=>
            {
                var row=plan.FirstOrDefault(x=>x.Step.Plugin.Key==result.Key);
                if(row!=null) row.Result=result.Status+": "+result.Detail;
                Status.Text=result.Status+" · "+result.Key;
            },token);
            Status.Text=results.Count(x=>x.Status=="Applied")+" applied · "+results.Count(x=>x.Status=="Failed")+" failed · "+results.Count(x=>x.Status=="Review")+" need review. Compare again after restarting.";
        });
        ApplyButton.IsEnabled=false;
    });
    private void Restart_Click(object sender,RoutedEventArgs e)=>Run(async _=>
    {
        if(api.ShowMsgBox("Restart Flow Launcher to load staged plugins?","Restart",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)
            await manager.RunChecked(manager.Restart);
    });
    private void ExportRefresh_Click(object sender,RoutedEventArgs e)=>Run(async _=>{ReadExport();await Task.CompletedTask;});
    private void ReadExport()
    {
        export.Clear(); files.Clear();
        foreach(var entry in manager.ExportProfile().Plugins) export.Add(new ExportRow(entry));
        Status.Text=export.Count+" entries available for export.";
    }
    private void SettingsFiles_Click(object sender,RoutedEventArgs e)=>Run(async token=>
    {
        if(ExportRows.SelectedItem is not ExportRow row || row.Plugin.Id==null) throw new InvalidOperationException("Select an installed plugin.");
        var root=manager.ProfileSettingsDirectory(row.Plugin.Id) ?? throw new InvalidOperationException("No supported settings directory for this plugin.");
        var dialog=new OpenFileDialog { InitialDirectory=root, Filter="JSON settings (*.json)|*.json", Multiselect=true,CheckFileExists=true };
        if(dialog.ShowDialog()!=true) return;
        foreach(var path in dialog.FileNames)
        {
            var (setting,bytes)=await manager.ReadExportSetting(row.Plugin,path,token);
            row.Settings.RemoveAll(x=>x.Target.Equals(setting.Target,StringComparison.OrdinalIgnoreCase));
            row.Settings.Add(setting);files[setting.Path]=bytes;
        }
        row.Refresh();Status.Text="Settings selected. Review the files for device-specific paths and sensitive content.";
    });
    private void ClearSettings_Click(object sender,RoutedEventArgs e)
    {
        if(ExportRows.SelectedItem is ExportRow row) {row.Settings.Clear();row.Refresh();}
    }
    private void Export_Click(object sender,RoutedEventArgs e)=>Run(async token=>
    {
        ExportRows.CommitEdit(DataGridEditingUnit.Cell,true); ExportRows.CommitEdit(DataGridEditingUnit.Row,true);
        var selected=export.Where(x=>x.Selected).Select(x=>x.Plugin with { Settings=x.Settings.Count==0?null:x.Settings.ToArray() }).ToArray();
        if(selected.Length==0) throw new InvalidOperationException("Choose entries to export.");
        var contents=selected.SelectMany(x=>x.Settings??[]).ToDictionary(x=>x.Path,x=>files[x.Path],StringComparer.OrdinalIgnoreCase);
        var bundle=new LoadedProfile(new PortableProfile(1,ExportName.Text.Trim(),selected),contents,"local export");
        var dialog=new SaveFileDialog { Filter=contents.Count==0?"Profile JSON (*.json)|*.json|Profile ZIP (*.zip)|*.zip":"Portable ZIP (*.zip)|*.zip",
            FileName="flow-profile",DefaultExt=contents.Count==0?".json":".zip",AddExtension=true };
        if(dialog.ShowDialog()!=true) return;
        await Task.Run(()=>Profiles.Export(dialog.FileName,bundle),token);
        Status.Text="Exported "+selected.Length+" entries to "+dialog.FileName;
    });
    private void RefreshSaved()=>SavedRows.ItemsSource=manager.SavedProfiles();
    private void Saved_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(SavedRows.SelectedItem is SavedProfile item){SavedName.Text=item.Name;SavedLocation.Text=item.Location;}
    }
    private void SaveReference_Click(object sender,RoutedEventArgs e)=>Run(async _=>
    {
        await manager.RunChecked(()=>{manager.SaveProfileReference(SavedName.Text,SavedLocation.Text);return Task.CompletedTask;});RefreshSaved();
    });
    private void RemoveReference_Click(object sender,RoutedEventArgs e)=>Run(async _=>
    {
        if(SavedRows.SelectedItem is SavedProfile item)
        {await manager.RunChecked(()=>{manager.RemoveProfileReference(item.Name);return Task.CompletedTask;});RefreshSaved();}
    });
    private void LoadReference_Click(object sender,RoutedEventArgs e)
    {
        if(SavedRows.SelectedItem is SavedProfile item){Location.Text=item.Location;Views.SelectedIndex=0;Run(Load);}
    }
    private sealed class PlanRow(ProfileStep step):INotifyPropertyChanged
    {
        public ProfileStep Step {get;}=step;
        public bool Selected {get;set;}=step.Allowed;
        public string Name=>Step.Plugin.Name;
        public string Action=>Step.Action;
        public string Detail=>Step.Detail;
        private string result="";
        public string Result {get=>result;set{result=value;PropertyChanged?.Invoke(this,new(nameof(Result)));}}
        public event PropertyChangedEventHandler? PropertyChanged;
    }
    private sealed class ExportRow(ProfilePlugin plugin):INotifyPropertyChanged
    {
        public ProfilePlugin Plugin{get;}=plugin;
        public bool Selected{get;set;}=true;
        public string Name=>Plugin.Name;
        public string Source=>Plugin.Source;
        public List<ProfileSettings> Settings{get;}=[];
        public string SettingsSummary=>Settings.Count==0?"None":string.Join(", ",Settings.Select(x=>x.Target));
        public event PropertyChangedEventHandler? PropertyChanged;
        internal void Refresh()=>PropertyChanged?.Invoke(this,new(nameof(SettingsSummary)));
    }
}
