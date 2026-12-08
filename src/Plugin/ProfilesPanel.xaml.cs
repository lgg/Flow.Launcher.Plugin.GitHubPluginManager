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
    private string? loadedLocation;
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
        if(view=="export") Run(ReadExport);
        if(view=="resume") Run(Resume);
        if(view=="check" && loadedLocation!=null){Location.Text=loadedLocation;Run(Load);}
        else if(view=="check"&&loaded!=null)Run(Compare);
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
        var location=Location.Text.Trim();
        LoadedProfile candidate;
        try { candidate=await manager.LoadProfile(location,token); }
        catch
        {
            // Keep the previous reviewed snapshot, but do not present it as the failed source.
            if(loadedLocation!=null)Location.Text=loadedLocation;
            throw;
        }
        loaded=candidate; loadedLocation=location;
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
        if(loadedLocation!=null)
        {
            await manager.RunChecked(()=>{manager.RememberProfileComparison(loadedLocation,loaded.Revision,
                steps.All(s=>s.Action is "Skip" or "Keep"));return Task.CompletedTask;});
            RefreshSaved();
        }
        Status.Text="Comparison complete. No installed files changed.";
    }
    private void Resume_Click(object sender,RoutedEventArgs e)=>Run(Resume);
    private async Task Resume(CancellationToken token)
    {
        loaded=await manager.ResumeProfile(token);
        loadedLocation=manager.ResumeLocation();
        await Compare(token);
        var selected=manager.ResumeSelection().ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var row in plan)row.Selected=row.Step.Allowed&&selected.Contains(row.Step.Plugin.Key);
        PlanRows.Items.Refresh();
    }
    private void Apply_Click(object sender,RoutedEventArgs e)=>Run(async token=>
    {
        if(loaded==null) return;
        PlanRows.CommitEdit(DataGridEditingUnit.Cell,true);PlanRows.CommitEdit(DataGridEditingUnit.Row,true);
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
            },token,loadedLocation);
            Status.Text=results.Count(x=>x.Status=="Applied")+" applied · "+results.Count(x=>x.Status=="Failed")+" failed · "+results.Count(x=>x.Status=="Review")+" need review. Compare again after restarting.";
        });
        ApplyButton.IsEnabled=false;
    });
    private void InspectSettings_Click(object sender,RoutedEventArgs e)=>Run(async token=>
    {
        if(loaded==null||PlanRows.SelectedItem is not PlanRow row||row.Step.Plugin.Settings is not {Length:>0} settings)
            throw new InvalidOperationException("Select a profile row with settings files.");
        var root=manager.ProfileSettingsDirectory(row.Step.Plugin.Id??"");
        var document=new System.Text.StringBuilder();
        foreach(var setting in settings)
        {
            document.AppendLine(setting.Target).AppendLine("PROFILE:");
            string Preview(byte[] bytes)
            {
                const int limit=128*1024;
                return System.Text.Encoding.UTF8.GetString(bytes.AsSpan(0,Math.Min(limit,bytes.Length)))+
                    (bytes.Length>limit?"\n[Preview truncated; inspect the original file before approving.]":"");
            }
            document.AppendLine(Preview(loaded.Files[setting.Path])).AppendLine("LOCAL:");
            string? path=root==null?null:Profiles.SafeLocalPath(root,setting.Target);
            if(path!=null&&File.Exists(path))
            {
                await using var stream=File.OpenRead(path);
                var bytes=await Profiles.ReadBoundedAsync(stream,Profiles.MaxFile,token);
                document.AppendLine(Preview(bytes));
            }else document.AppendLine("(not present)");
            document.AppendLine();
        }
        var viewer=new Window{Title="Settings review — "+row.Name,Width=850,Height=600,MinWidth=480,MinHeight=300,
            Owner=Window.GetWindow(this),WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Content=new TextBox{Text=document.ToString(),IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.NoWrap,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                FontFamily=new System.Windows.Media.FontFamily("Consolas"),Margin=new Thickness(10)}};
        viewer.ShowDialog();
    });
    internal static string[] DescribeOfflineSelection(IEnumerable<ProfileStep> selected) =>
        selected.SelectMany(step=>(step.Plugin.Settings??[]).Select(s=>step.Plugin.Name+" — "+s.Target)
            .Concat(step.Plugin.Enabled.HasValue?new[]{step.Plugin.Name+" — enabled state"}:Array.Empty<string>())).ToArray();

    private void Offline_Click(object sender,RoutedEventArgs e)=>Run(async token=>
    {
        if(loaded==null)throw new InvalidOperationException("Load and compare a profile first.");
        PlanRows.CommitEdit(DataGridEditingUnit.Cell,true);PlanRows.CommitEdit(DataGridEditingUnit.Row,true);
        var selected=plan.Where(x=>x.Selected&&x.Step.Action=="Review preferences").Select(x=>x.Step).ToArray();
        var details=DescribeOfflineSelection(selected);
        if(details.Length==0)throw new InvalidOperationException("Select installed preference rows. Install and restart first if needed.");
        if(api.ShowMsgBox("Restore selected settings after Flow Launcher exits? Backups will be kept. Imported command shortcuts and local paths require review.\n\n"+string.Join("\n",details),
            "Offline settings restore",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        await manager.RunChecked(async()=>{var request=await manager.StageOfflineRestore(loaded,selected,token);manager.LaunchOfflineRestore(request);});
        Status.Text="Restore prepared. Exit Flow Launcher completely, then wait for the helper to report completion.";
    });
    private void ResumeOffline_Click(object sender,RoutedEventArgs e)=>Run(async _=>
    {
        var request=manager.LastOfflineRestore()??throw new InvalidOperationException("No staged offline restore.");
        if(api.ShowMsgBox("Resume the last staged offline restore? Exit Flow Launcher completely when instructed.",
            "Resume offline restore",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)
            await manager.RunChecked(()=>{manager.LaunchOfflineRestore(request);return Task.CompletedTask;});
    });
    private void RollbackOffline_Click(object sender,RoutedEventArgs e)=>Run(async _=>
    {
        var request=manager.LastOfflineRestore()??throw new InvalidOperationException("No staged offline restore.");
        if(api.ShowMsgBox("Restore the original backed-up settings? Any newer changes cause rollback to stop rather than overwrite them. Exit Flow Launcher when instructed.",
            "Rollback offline restore",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes)
            await manager.RunChecked(()=>{manager.LaunchOfflineRestore(request,true);return Task.CompletedTask;});
    });
    private void Restart_Click(object sender,RoutedEventArgs e)=>Run(async _=>
    {
        if(api.ShowMsgBox("Restart Flow Launcher to load staged plugins?","Restart",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)
            await manager.RunChecked(manager.Restart);
    });
    private void ExportRefresh_Click(object sender,RoutedEventArgs e)=>Run(ReadExport);
    private async Task ReadExport(CancellationToken token)
    {
        export.Clear(); files.Clear();
        var profile=await manager.ExportProfileAsync(token);
        foreach(var entry in profile.Plugins) export.Add(new ExportRow(entry));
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
        row.Mode="settings";row.Refresh();Status.Text="Settings selected. Review the files for device-specific paths and sensitive content.";
    });
    private void PreviewExportSettings_Click(object sender,RoutedEventArgs e)
    {
        if(ExportRows.SelectedItem is not ExportRow row||row.Settings.Count==0){Status.Text="Select settings files first.";return;}
        var document=new System.Text.StringBuilder();
        foreach(var setting in row.Settings)
        {
            document.AppendLine(setting.Target);
            var bytes=files[setting.Path];
            const int limit=128*1024;
            document.AppendLine(System.Text.Encoding.UTF8.GetString(bytes.AsSpan(0,Math.Min(limit,bytes.Length))));
            if(bytes.Length>limit)document.AppendLine("[Preview truncated; review the original file before sharing.]");
            document.AppendLine();
        }
        var viewer=new Window{Title="Export preview — "+row.Name,Width=850,Height=600,MinWidth=480,MinHeight=300,
            Owner=Window.GetWindow(this),WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Content=new TextBox{Text=document.ToString(),IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.NoWrap,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                FontFamily=new System.Windows.Media.FontFamily("Consolas"),Margin=new Thickness(10)}};
        viewer.ShowDialog();
    }
    private void CustomSettings_Click(object sender,RoutedEventArgs e)
    {
        if(ExportRows.SelectedItem is not ExportRow row||row.Settings.Count==0){Status.Text="Select settings files first.";return;}
        try
        {
            var entry=row.Plugin with{SettingsMode="custom"};
            foreach(var setting in row.Settings)SettingsAdapters.Validate(entry,setting,files[setting.Path]);
            row.Mode="custom";row.Refresh();Status.Text="Custom adapter selected. Review paths, monitor assignments and commands.";
        }
        catch(Exception ex){Status.Text=ex.Message;}
    }
    private void ClearSettings_Click(object sender,RoutedEventArgs e)
    {
        if(ExportRows.SelectedItem is ExportRow row) {row.Settings.Clear();row.Mode="none";row.Refresh();}
    }
    private void Export_Click(object sender,RoutedEventArgs e)=>Run(async token=>
    {
        ExportRows.CommitEdit(DataGridEditingUnit.Cell,true); ExportRows.CommitEdit(DataGridEditingUnit.Row,true);
        var selected=export.Where(x=>x.Selected).Select(x=>x.Plugin with { Settings=x.Settings.Count==0?null:x.Settings.ToArray(),SettingsMode=x.Settings.Count==0?null:x.Mode }).ToArray();
        if(selected.Length==0) throw new InvalidOperationException("Choose entries to export.");
        var contents=selected.SelectMany(x=>x.Settings??[]).ToDictionary(x=>x.Path,x=>files[x.Path],StringComparer.OrdinalIgnoreCase);
        var bundle=new LoadedProfile(new PortableProfile(1,ExportName.Text.Trim(),selected),contents,"local export");
        var dialog=new SaveFileDialog { Filter=contents.Count==0?"Profile JSON (*.json)|*.json|Profile ZIP (*.zip)|*.zip":"Portable ZIP (*.zip)|*.zip",
            FileName="flow-profile",DefaultExt=contents.Count==0?".json":".zip",AddExtension=true };
        if(dialog.ShowDialog()!=true) return;
        if(contents.Count>0 && api.ShowMsgBox("Export these selected settings files? Review them for sensitive data, commands and machine-specific values before sharing.\n\n"+
            string.Join("\n",selected.SelectMany(p=>(p.Settings??[]).Select(s=>p.Name+" — "+s.Target))),
            "Confirm portable settings export",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)
            return;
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
        private bool selected=step.Allowed;
        public bool Selected {get=>selected;set{selected=value&&Step.Allowed;PropertyChanged?.Invoke(this,new(nameof(Selected)));}}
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
        public string Mode{get;set;}="none";
        public string SettingsSummary=>Settings.Count==0?"None":Mode+" · "+string.Join(", ",Settings.Select(x=>x.Target));
        public event PropertyChangedEventHandler? PropertyChanged;
        internal void Refresh()=>PropertyChanged?.Invoke(this,new(nameof(SettingsSummary)));
    }
}
