using GitHubPluginManager.Core;
using System.ComponentModel;
using System.Windows;

namespace Flow.Launcher.Plugin.GitHubPluginManager;

public partial class SettingsSelectionWindow:Window
{
    private readonly FileRow[] rows;
    internal SettingsCandidate[] Chosen=>rows.Where(r=>r.Selected).Select(r=>r.Candidate).ToArray();
    internal SettingsSelectionWindow(string pluginName,SettingsScan scan,IEnumerable<SettingsCandidate> selected)
    {
        InitializeComponent();
        Heading.Text=pluginName+" · settings";
        DirectoryLabel.Text=scan.Directory??(scan.Files.Any(f=>f.IsGenerated)?"Generated configuration (no raw settings files)":"No accessible settings directory");
        Diagnostic.Text=scan.Problem??scan.Note??"Choose files to export. Excluded folders are not scanned; excluded entries cannot be selected.";
        rows=scan.Files.Select(f=>new FileRow(f,selected.Contains(f))).ToArray();
        foreach(var row in rows)row.PropertyChanged+=(_,_)=>Refresh();
        FileRows.ItemsSource=rows;Refresh();
    }
    private void Refresh()
    {
        var chosen=Chosen;
        SelectionStatus.Text=$"{chosen.Length} / {rows.Count(r=>r.Allowed)} available selected · {rows.Count(r=>!r.Allowed)} restricted · "+
            $"{chosen.Sum(f=>f.Size)/1024.0:0.#} KiB · {SettingsDiscovery.Mode(chosen)}";
    }
    private void All_Click(object sender,RoutedEventArgs e)
    {
        if(rows.Count(r=>r.Allowed)>SettingsDiscovery.MaxSelectedPerPlugin)
        {SelectionStatus.Text="Select at most 30 files per plugin.";return;}
        foreach(var row in rows)row.Selected=row.Allowed;
        Refresh();
    }
    private void Clear_Click(object sender,RoutedEventArgs e)
    {
        foreach(var row in rows)row.Selected=false;
        Refresh();
    }
    private void Apply_Click(object sender,RoutedEventArgs e)
    {
        if(Chosen.Length>SettingsDiscovery.MaxSelectedPerPlugin){SelectionStatus.Text="Select at most 30 files per plugin.";return;}
        if(Chosen.Sum(f=>f.Size)>Profiles.MaxTotal-Profiles.MaxJson){SelectionStatus.Text="Selected files exceed the portable size budget.";return;}
        DialogResult=true;
    }
    private sealed class FileRow(SettingsCandidate candidate,bool initial):INotifyPropertyChanged
    {
        public SettingsCandidate Candidate{get;}=candidate;
        private bool selected=initial&&candidate.Allowed;
        public bool Selected{get=>selected;set{if(selected==(value&&Allowed))return;selected=value&&Allowed;PropertyChanged?.Invoke(this,new(nameof(Selected)));PropertyChanged?.Invoke(this,new(nameof(ExportStatus)));}}
        public bool Allowed=>Candidate.Allowed;
        public string Target=>Candidate.DisplayTarget;
        public string ExportStatus=>SettingsDiscovery.DescribeSelection(Candidate,Selected);
        public string Detail=>Candidate.Detail+(Candidate.IsDirectory?" (folder contents not scanned)":"");
        public string SizeLabel=>Candidate.SizeLabel;
        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
