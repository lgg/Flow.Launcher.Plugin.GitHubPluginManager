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
    private bool exportScanned;
    private LoadedProfile? loaded;
    private string? loadedLocation;
    private CancellationTokenSource? active;
    internal event Action<bool>? BusyChanged;

    internal ProfilesPanel(Manager manager,IPublicAPI api)
    {
        this.manager=manager; this.api=api;
        InitializeComponent();
        PlanRows.ItemsSource=plan; ExportRows.ItemsSource=export;
        Views.SelectionChanged+=(_,e)=>
        {
            if(ReferenceEquals(e.Source,Views)&&Views.SelectedIndex==1&&!exportScanned&&active==null)
                Run(ReadExport);
        };
        Loaded+=async (_,_)=>{try { await RefreshSaved(); } catch(Exception ex) { Status.Text=ex.Message; }};
        Unloaded+=(_,_)=>active?.Cancel();
    }
    internal void OpenView(string view)
    {
        if(active!=null) return;
        bool autoScan=view=="export"&&Views.SelectedIndex!=1&&!exportScanned;
        Views.SelectedIndex=view=="export"?1:view=="saved"?2:0;
        if(view=="export"&&!autoScan&&active==null) Run(ReadExport);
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
        var profile=loaded.Profile;
        var steps=await Task.Run(()=>manager.PlanProfile(profile,token),token);
        foreach(var step in steps) plan.Add(new PlanRow(step));
        PreviewHeader.Text=loaded.Profile.Name+" · "+loaded.Revision+" · "+steps.Count+" entries · review each action";
        ApplyButton.IsEnabled=steps.Any(s=>s.Allowed);
        if(loadedLocation!=null)
        {
            var location=loadedLocation;
            var revision=loaded.Revision;
            await Task.Run(()=>manager.RunChecked(()=>{manager.RememberProfileComparison(location,revision,
                steps.All(s=>s.Action is "Skip" or "Keep"));return Task.CompletedTask;}),token);
            await RefreshSaved();
        }
        Status.Text="Comparison complete. No installed files changed.";
    }
    private void Resume_Click(object sender,RoutedEventArgs e)=>Run(Resume);
    private async Task Resume(CancellationToken token)
    {
        loaded=await manager.ResumeProfile(token);
        loadedLocation=await Task.Run(manager.ResumeLocation,token);
        await Compare(token);
        var selected=(await Task.Run(manager.ResumeSelection,token)).ToHashSet(StringComparer.OrdinalIgnoreCase);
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
        var bundle=loaded;
        var location=loadedLocation;
        ProfileResult[] results=[];
        await Task.Run(()=>manager.RunChecked(async ()=>
        {
            results=await manager.ApplyProfile(bundle,selected,result=>Dispatcher.Invoke(()=>
            {
                var row=plan.FirstOrDefault(x=>x.Step.Plugin.Key==result.Key);
                if(row!=null) row.Result=result.Status+": "+result.Detail;
                Status.Text=result.Status+" · "+result.Key;
            }),token,location);
        }),token);
        Status.Text=results.Count(x=>x.Status=="Applied")+" applied · "+results.Count(x=>x.Status=="Failed")+" failed · "+results.Count(x=>x.Status=="Review")+" need review. Compare again after restarting.";
        ApplyButton.IsEnabled=false;
    });
    private void InspectSettings_Click(object sender,RoutedEventArgs e)=>Run(async token=>
    {
        if(loaded==null||PlanRows.SelectedItem is not PlanRow row||row.Step.Plugin.Settings is not {Length:>0} settings)
            throw new InvalidOperationException("Select a profile row with settings files.");
        var root=manager.ProfileSettingsDirectory(row.Step.Plugin.Id??"");
        var document=new System.Text.StringBuilder();
        foreach(var warning in PortableAssets.MissingIconReferences(row.Step.Plugin,loaded.Files))
            document.AppendLine("WARNING: "+warning);
        foreach(var setting in settings)
        {
            document.AppendLine(setting.Target).AppendLine("PROFILE:");
            string Preview(byte[] bytes)
            {
                if(PortableAssets.IsIcon(row.Step.Plugin.Id,setting.Target))
                    return $"Raster icon · {bytes.Length} bytes · SHA-256 {Profiles.Hash(bytes)}";
                const int limit=128*1024;
                return System.Text.Encoding.UTF8.GetString(bytes.AsSpan(0,Math.Min(limit,bytes.Length)))+
                    (bytes.Length>limit?"\n[Preview truncated; inspect the original file before approving.]":"");
            }
            document.AppendLine(Preview(loaded.Files[setting.Path])).AppendLine("LOCAL:");
            string? path=root==null?null:Profiles.SafeLocalPath(root,setting.Target);
            if(PortableAssets.IsManagerPreferences(row.Step.Plugin.Id,setting.Target))
                document.AppendLine(Preview(manager.PortableManagerPreferences()));
            else if(path!=null&&File.Exists(path))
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
        var bundle=loaded;
        await Task.Run(()=>manager.RunChecked(async()=>{var request=await manager.StageOfflineRestore(bundle,selected,token);manager.LaunchOfflineRestore(request);}),token);
        Status.Text="Restore prepared. Exit Flow Launcher completely, then wait for the helper to report completion.";
    });
    private void ResumeOffline_Click(object sender,RoutedEventArgs e)=>Run(async _=>
    {
        var request=await Task.Run(manager.LastOfflineRestore)??throw new InvalidOperationException("No staged offline restore.");
        if(api.ShowMsgBox("Resume the last staged offline restore? Exit Flow Launcher completely when instructed.",
            "Resume offline restore",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)
            await Task.Run(()=>manager.RunChecked(()=>{manager.LaunchOfflineRestore(request);return Task.CompletedTask;}));
    });
    private void RollbackOffline_Click(object sender,RoutedEventArgs e)=>Run(async _=>
    {
        var request=await Task.Run(manager.LastOfflineRestore)??throw new InvalidOperationException("No staged offline restore.");
        if(api.ShowMsgBox("Restore the original backed-up settings? Any newer changes cause rollback to stop rather than overwrite them. Exit Flow Launcher when instructed.",
            "Rollback offline restore",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes)
            await Task.Run(()=>manager.RunChecked(()=>{manager.LaunchOfflineRestore(request,true);return Task.CompletedTask;}));
    });
    private void Restart_Click(object sender,RoutedEventArgs e)=>Run(async _=>
    {
        if(api.ShowMsgBox("Restart Flow Launcher to load staged plugins?","Restart",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)
            await manager.RunChecked(manager.Restart);
    });
    private void ExportRefresh_Click(object sender,RoutedEventArgs e)=>Run(ReadExport);
    private async Task ReadExport(CancellationToken token)
    {
        CommitExportSelection();
        var profile=await manager.ExportProfileAsync(token);
        var previous=export.ToDictionary(row=>row.Plugin.Key,StringComparer.OrdinalIgnoreCase);
        var selectedKey=(ExportRows.SelectedItem as ExportRow)?.Plugin.Key;
        exportScanned=false;
        export.Clear();
        foreach(var entry in profile.Plugins)
        {
            var row=new ExportRow(entry);
            if(previous.TryGetValue(entry.Key,out var old))row.Selected=old.Selected;
            export.Add(row);
        }
        int index=0,removed=0;
        foreach(var row in export)
        {
            token.ThrowIfCancellationRequested();
            Status.Text=$"Scanning settings {++index}/{export.Count} · {row.Name}";
            try { row.SetScan(await manager.DiscoverProfileSettings(row.Plugin,token)); }
            catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
            catch(Exception){row.SetScan(new SettingsScan(null,[],"Settings discovery failed for this plugin."));}
            if(previous.TryGetValue(row.Plugin.Key,out var old))
            {
                var oldFiles=old.Settings.ToArray();
                var unchanged=row.Scan!.Files.Where(c=>c.Allowed&&oldFiles.Any(s=>s.Target==c.Target&&s.Sha256==c.Sha256)).ToArray();
                row.SetSelection(unchanged);
                removed+=oldFiles.Length-unchanged.Length;
            }
        }
        exportScanned=true;
        ExportRows.SelectedItem=export.FirstOrDefault(r=>r.Plugin.Key==selectedKey)??export.FirstOrDefault(r=>r.Scan?.Available>0)??export.FirstOrDefault();
        Status.Text=$"{export.Count} plugins/sources · {export.Sum(r=>r.Scan?.Available??0)} eligible files · {export.Sum(r=>r.Scan?.Blocked??0)} excluded entries."+
            (removed>0?$" {removed} changed or missing selections cleared.":"");
    }
    private void CommitExportSelection()
    {
        ExportRows.CommitEdit(DataGridEditingUnit.Cell,true);
        ExportRows.CommitEdit(DataGridEditingUnit.Row,true);
    }
    private void IncludeAllSettings_Click(object sender,RoutedEventArgs e)
    {
        try
        {
            CommitExportSelection();
            if(!exportScanned)throw new InvalidOperationException("Complete the settings scan first.");
            var rows=export.Where(r=>r.Selected).ToArray();
            if(rows.Length==0)throw new InvalidOperationException("Select plugins to export first.");
            var choices=rows.Select(r=>(Row:r,Files:r.Scan?.Files.Where(f=>f.Allowed).ToArray()??[])).ToArray();
            if(choices.Any(c=>c.Files.Length>SettingsDiscovery.MaxSelectedPerPlugin))
                throw new InvalidOperationException("Some plugins exceed 30 portable settings files. Choose individual files for those plugins.");
            if(choices.SelectMany(c=>c.Files).Sum(f=>f.Size)>Profiles.MaxTotal-Profiles.MaxJson)
                throw new InvalidOperationException("The selected settings exceed the portable bundle size budget. Choose individual files or fewer plugins.");
            int count=choices.Sum(c=>c.Files.Length);
            if(count==0){Status.Text="No available settings for included plugins.";return;}
            if(api.ShowMsgBox($"Include {count} available JSON settings files from {choices.Count(c=>c.Files.Length>0)} included plugins? Restricted files are skipped. Inspect sensitive values and device-specific paths before sharing.",
                "Include available settings",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            foreach(var choice in choices)choice.Row.SetSelection(choice.Files);
            Status.Text=$"Included {count} settings files for selected plugins. Known adapters were detected automatically."+
                (choices.Any(c=>c.Row.Scan?.Problem!=null)?" Some scans were incomplete; inspect their diagnostics.":"");
        }
        catch(Exception ex){Status.Text=ex.Message;}
    }
    private void SettingsFiles_Click(object sender,RoutedEventArgs e)
    {
        try
        {
            if(ExportRows.SelectedItem is not ExportRow row||row.Scan==null)
                throw new InvalidOperationException("Select a scanned plugin.");
            var dialog=new SettingsSelectionWindow(row.Name,row.Scan,row.Settings){Owner=Window.GetWindow(this)};
            if(dialog.ShowDialog()!=true)return;
            row.SetSelection(dialog.Chosen);
            Status.Text=$"{row.Name}: {row.SettingsSummary}";
        }
        catch(Exception ex){Status.Text=ex.Message;}
    }
    private void OpenSettingsFolder_Click(object sender,RoutedEventArgs e)
    {
        try
        {
            if(ExportRows.SelectedItem is not ExportRow row||row.Plugin.Id==null)
                throw new InvalidOperationException("Select an installed plugin.");
            var root=manager.ProfileSettingsDirectory(row.Plugin.Id);
            if(root==null||!Directory.Exists(root))throw new InvalidOperationException("No accessible settings folder for this plugin.");
            using var process=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(root){UseShellExecute=true});
        }
        catch(Exception ex){Status.Text=ex.Message;}
    }
    private void PreviewExportSettings_Click(object sender,RoutedEventArgs e)=>Run(async token=>
    {
        if(ExportRows.SelectedItem is not ExportRow row||row.Settings.Length==0){Status.Text="Choose settings files first.";return;}
        var document=new System.Text.StringBuilder();
        foreach(var candidate in row.Settings)
        {
            var (setting,bytes)=await manager.ReadDiscoveredSetting(row.Plugin,candidate,token);
            document.AppendLine(setting.Target);
            if(PortableAssets.IsIcon(row.Plugin.Id,setting.Target))
                document.AppendLine($"Raster icon · {bytes.Length} bytes · SHA-256 {Profiles.Hash(bytes)}");
            else
            {
                const int limit=128*1024;
                document.AppendLine(System.Text.Encoding.UTF8.GetString(bytes.AsSpan(0,Math.Min(limit,bytes.Length))));
                if(bytes.Length>limit)document.AppendLine("[Preview truncated; review the original file before sharing.]");
            }
            document.AppendLine();
        }
        var viewer=new Window{Title="Export preview — "+row.Name,Width=850,Height=600,MinWidth=480,MinHeight=300,
            Owner=Window.GetWindow(this),WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Content=new TextBox{Text=document.ToString(),IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.NoWrap,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                FontFamily=new System.Windows.Media.FontFamily("Consolas"),Margin=new Thickness(10)}};
        viewer.ShowDialog();
    });
    private void ClearSettings_Click(object sender,RoutedEventArgs e)
    {
        if(ExportRows.SelectedItem is ExportRow row)row.SetSelection([]);
    }
    private void ClearAllSettings_Click(object sender,RoutedEventArgs e)
    {
        foreach(var row in export)row.SetSelection([]);
        Status.Text="Settings selections cleared. Plugin selections unchanged.";
    }
    private void Export_Click(object sender,RoutedEventArgs e)=>Run(async token=>
    {
        CommitExportSelection();
        var rows=export.Where(x=>x.Selected).ToArray();
        if(rows.Length==0)throw new InvalidOperationException("Choose entries to export.");
        if(!exportScanned&&rows.Any(r=>r.Scan==null))
            throw new InvalidOperationException("Complete the settings scan or read current setup again before exporting.");
        if(rows.SelectMany(r=>r.Settings).Sum(f=>f.Size)>Profiles.MaxTotal-Profiles.MaxJson)
            throw new InvalidOperationException("Selected settings exceed the portable bundle size budget.");
        var selected=new List<ProfilePlugin>();
        var contents=new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach(var row in rows)
        {
            var references=new List<ProfileSettings>();
            foreach(var candidate in row.Settings)
            {
                token.ThrowIfCancellationRequested();
                var (setting,bytes)=await manager.ReadDiscoveredSetting(row.Plugin,candidate,token);
                references.Add(setting);contents.Add(setting.Path,bytes);
            }
            selected.Add(row.Plugin with{Settings=references.Count==0?null:references.ToArray(),
                SettingsMode=references.Count==0?null:SettingsDiscovery.Mode(row.Settings)});
        }
        var bundle=new LoadedProfile(new PortableProfile(1,ExportName.Text.Trim(),selected.ToArray()),contents,"local export");
        // Review the actual revalidated snapshot, including every skipped discovery entry.
        Profiles.Validate(bundle.Profile);
        if(!ShowExportReview(export,bundle))return;
        token.ThrowIfCancellationRequested();
        var dialog=new SaveFileDialog { Filter=contents.Count==0?"Profile JSON (*.json)|*.json|Profile ZIP (*.zip)|*.zip":"Portable ZIP (*.zip)|*.zip",
            FileName="flow-profile",DefaultExt=contents.Count==0?".json":".zip",AddExtension=true };
        if(dialog.ShowDialog()!=true) return;
        token.ThrowIfCancellationRequested();
        await Task.Run(()=>Profiles.Export(dialog.FileName,bundle),token);
        Status.Text=$"Exported {selected.Count} entries and {contents.Count} settings files to {dialog.FileName}";
    });
    private bool ShowExportReview(IEnumerable<ExportRow> all,LoadedProfile bundle)
    {
        int fileCount=bundle.Files.Count;
        var rows=all.ToArray();
        var document=new System.Text.StringBuilder();
        document.AppendLine($"Export format: {(fileCount==0?"JSON (or ZIP without settings)":"ZIP")}").AppendLine(
            $"{rows.Count(r=>r.Selected)} plugins/sources included · {fileCount} settings files included · {rows.Count(r=>!r.Selected)} plugins/sources omitted.")
            .AppendLine("Portable profiles are not complete folder backups. Excluded directories are not scanned recursively.").AppendLine();
        foreach(var row in rows)
        {
            document.AppendLine((row.Selected?"INCLUDE PLUGIN: ":"OMIT PLUGIN: ")+row.Name+" ("+row.Source+")");
            if(!row.Selected){document.AppendLine();continue;}
            if(row.Scan?.Problem!=null)document.AppendLine("  Scan note: "+row.Scan.Problem);
            if(row.Scan?.Note!=null)document.AppendLine("  "+row.Scan.Note);
            if(row.Scan?.Files.Length is not >0)document.AppendLine("  No discovered settings entries.");
            foreach(var file in row.FileDetails)
                document.AppendLine($"  {file.Status}: {file.Target} [{file.Size}] — {file.Reason}");
            var entry=bundle.Profile.Plugins.Single(p=>p.Key==row.Plugin.Key);
            foreach(var warning in PortableAssets.MissingIconReferences(entry,bundle.Files))
                document.AppendLine("  WARNING: "+warning);
            document.AppendLine();
        }
        var viewer=new Window{Title="Review portable profile export",Width=850,Height=640,MinWidth=480,MinHeight=300,
            Owner=Window.GetWindow(this),WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false};
        viewer.SetResourceReference(Control.BackgroundProperty,"Color01B");
        viewer.SetResourceReference(Control.ForegroundProperty,"Color05B");
        var layout=new DockPanel{Margin=new Thickness(16)};
        var note=new TextBlock{Text="Review included and excluded entries. Settings may contain local paths or sensitive values. Only the listed included files will be exported.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,10)};
        DockPanel.SetDock(note,Dock.Top);layout.Children.Add(note);
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,10,0,0)};
        var cancel=new Button{Content="Cancel",IsCancel=true,Padding=new Thickness(16,7,16,7),Margin=new Thickness(0,0,8,0)};
        var save=new Button{Content="Continue to save",IsDefault=true,Padding=new Thickness(16,7,16,7)};
        foreach(var button in new[]{cancel,save})
        {
            button.SetResourceReference(Control.BackgroundProperty,"Color02B");
            button.SetResourceReference(Control.ForegroundProperty,"Color05B");
            button.SetResourceReference(Control.BorderBrushProperty,"Color14B");
        }
        save.Click+=(_,_)=>viewer.DialogResult=true;
        actions.Children.Add(cancel);actions.Children.Add(save);DockPanel.SetDock(actions,Dock.Bottom);layout.Children.Add(actions);
        var report=new TextBox{Text=document.ToString(),IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,FontFamily=new System.Windows.Media.FontFamily("Consolas")};
        report.SetResourceReference(Control.BackgroundProperty,"Color02B");report.SetResourceReference(Control.ForegroundProperty,"Color05B");
        report.SetResourceReference(Control.BorderBrushProperty,"Color14B");report.SetResourceReference(TextBox.CaretBrushProperty,"Color05B");
        layout.Children.Add(report);viewer.Content=layout;
        return viewer.ShowDialog()==true;
    }
    private async Task RefreshSaved()=>SavedRows.ItemsSource=await Task.Run(manager.SavedProfiles);
    private void Saved_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(SavedRows.SelectedItem is SavedProfile item){SavedName.Text=item.Name;SavedLocation.Text=item.Location;}
    }
    private void SaveReference_Click(object sender,RoutedEventArgs e)=>Run(async _=>
    {
        string name=SavedName.Text,location=SavedLocation.Text;
        await Task.Run(()=>manager.RunChecked(()=>{manager.SaveProfileReference(name,location);return Task.CompletedTask;}));await RefreshSaved();
    });
    private void RemoveReference_Click(object sender,RoutedEventArgs e)=>Run(async _=>
    {
        if(SavedRows.SelectedItem is SavedProfile item)
        {await Task.Run(()=>manager.RunChecked(()=>{manager.RemoveProfileReference(item.Name);return Task.CompletedTask;}));await RefreshSaved();}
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
    private sealed record ExportFileDetail(string Target,string Size,string Status,string Reason);
    private sealed class ExportRow(ProfilePlugin plugin):INotifyPropertyChanged
    {
        public ProfilePlugin Plugin{get;}=plugin;
        private bool selected=true;
        public bool Selected{get=>selected;set{if(selected==value)return;selected=value;PropertyChanged?.Invoke(this,new(nameof(Selected)));Refresh();}}
        public string Name=>Plugin.Name;
        public string Source=>Plugin.Source;
        public SettingsScan? Scan{get;private set;}
        public SettingsCandidate[] Settings{get;private set;}=[];
        public string SettingsSummary=>Scan==null?"Not scanned":Scan.Summary(Settings.Length)+
            (SettingsDiscovery.Mode(Settings)=="custom"?" · custom adapter":
                Settings.Length==0&&Scan.Files.Any(f=>f.Allowed&&f.CustomAdapter)?" · adapter available":"");
        public string IncludedSummary=>Scan==null?"Not scanned":!Selected?"Plugin omitted":
            Scan.Available>0?$"{Settings.Length} / {Scan.Available}"+
            (SettingsDiscovery.Mode(Settings)=="custom"?" · custom adapter":""):Scan.Summary(0);
        public string ExcludedSummary=>Scan==null?"—":Scan.Restricted&&Scan.Blocked==0?"Source excluded":
            Scan.Blocked==0?"0":Scan.BlockedDirectories>0?$"{Scan.Blocked} ({Scan.BlockedDirectories} folders)":Scan.Blocked.ToString();
        public string SettingsDetail=>Scan==null?"Settings not scanned.":string.Join(" · ",
            new[]{Scan.Directory,Scan.Problem,Scan.Note,$"{Scan.Available} eligible files; {(Selected?Settings.Length:0)} included; {Scan.Blocked} excluded entries",
                Scan.BlockedDirectories>0?$"{Scan.BlockedDirectories} excluded folders not scanned":null,!Selected?"Plugin omitted from export":null}
            .Where(s=>!string.IsNullOrWhiteSpace(s)));
        public ExportFileDetail[] FileDetails=>Scan?.Files.Select(file=>new ExportFileDetail(file.DisplayTarget,file.SizeLabel,
            SettingsDiscovery.DescribeSelection(file,Settings.Contains(file),Selected),
            file.IsDirectory&&!file.Allowed?file.Detail+" (folder contents not scanned)":file.Detail)).ToArray()??[];
        public event PropertyChangedEventHandler? PropertyChanged;
        internal void SetScan(SettingsScan scan){Scan=scan;Refresh();}
        internal void SetSelection(IEnumerable<SettingsCandidate> selected)
        {
            var values=selected.ToArray();
            if(values.Length>SettingsDiscovery.MaxSelectedPerPlugin||values.Any(f=>!f.Allowed||Scan==null||!Scan.Files.Contains(f)))
                throw new InvalidOperationException("Invalid settings selection.");
            Settings=values;Refresh();
        }
        private void Refresh()
        {
            PropertyChanged?.Invoke(this,new(nameof(SettingsSummary)));
            PropertyChanged?.Invoke(this,new(nameof(SettingsDetail)));
            PropertyChanged?.Invoke(this,new(nameof(IncludedSummary)));
            PropertyChanged?.Invoke(this,new(nameof(ExcludedSummary)));
            PropertyChanged?.Invoke(this,new(nameof(FileDetails)));
        }
    }
}
