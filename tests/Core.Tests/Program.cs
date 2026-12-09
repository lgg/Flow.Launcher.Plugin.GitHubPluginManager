using GitHubPluginManager.Core;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

var sandbox = Path.Combine(Path.GetTempPath(), "ghpm-tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(sandbox);
int assertions = 0;
void Check(bool ok, string description)
{
    assertions++;
    if (!ok) throw new Exception("FAILED: " + description);
}
void Reject(Action action, string description)
{
    bool rejected = false;
    try { action(); }
    catch (Exception ex) when (ex is FormatException or InvalidDataException or ArgumentException or InvalidOperationException or JsonException)
    { rejected = true; }
    Check(rejected, description);
}
async Task RejectAsync(Func<Task> action, string description)
{
    bool rejected = false;
    try { await action(); }
    catch (Exception ex) when (ex is InvalidDataException or HttpRequestException)
    { rejected = true; }
    Check(rejected, description);
}
string PathFor(string name) => Path.Combine(sandbox, name);
var valid = new Manifest("12345678-0000-0000-0000-000000000000", "Test Plugin", "1.2.3",
    "csharp", "Test.dll", "Images/icon.png", "Owner", "Test", "https://github.com/owner/repo", "2.1.0");
string json = JsonSerializer.Serialize(valid);
void Zip(string file, params (string Name, string Data)[] entries)
{
    using var z = ZipFile.Open(file, ZipArchiveMode.Create);
    foreach (var item in entries)
    {
        using var writer = new StreamWriter(z.CreateEntry(item.Name).Open(), new UTF8Encoding(false));
        writer.Write(item.Data);
    }
}
Asset A(string name, string? digest = null, long size = 10) =>
    new(name, "https://github.com/owner/repo/releases/download/v1.2.3/" + name, size, digest, "uploaded");
Release R(string tag, bool pre, int day, params Asset[] assets) =>
    new(tag, false, pre, new DateTimeOffset(2025, 1, day, 0, 0, 0, TimeSpan.Zero), assets.ToList());
var source = new Source("owner/repo");

try
{
    Check(Repositories.Parse("https://github.com/Owner/Repo.git/") == "owner/repo", "normalize URL");
    Check(Repositories.Parse("owner/repo") == "owner/repo", "repository shorthand");
    foreach (var bad in new[] {"http://github.com/a/b", "https://github.com.evil/a/b", "https://github.com:123/a/b",
        "https://user@github.com/a/b", "https://github.com/a/b/releases", "owner/../repo", "a/%2e%2e",
        "https://github.com/a/b?token=abc", "file:///C:/test", "owner/repo#frag", "a\\b"})
        Reject(() => Repositories.Parse(bad), "reject repository " + bad);
    Check(Versions.Parse("v2.10.0", true) > Versions.Parse("2.9.9"), "numeric comparison");
    Check(Versions.Parse("1.2") == Versions.Parse("1.2.0.0"), "normalized trailing zeros");
    Check(Versions.Parse("v1.2.3-beta.1", true) == Versions.Parse("1.2.3"), "tag numeric part");
    Check(Versions.Parse("latest", true) == null, "unknown tag");
    var releases = new[] {
        R("v1.3.0-beta.1", false, 4, A("plugin.zip")),
        R("v1.2.3", false, 3, A("plugin-win-x64.zip"), A("plugin-win-arm64.zip"), A("plugin-linux-x64.zip")),
        R("v1.2.0", false, 2, A("plugin.zip")),
        R("v9.0.0", false, 5, A("draft.zip")) with { Draft = true }
    };
    var stable = Releases.Select(releases, source, "X64");
    Check(stable?.Release.Tag == "v1.2.3", "stable excludes prerelease tag and draft");
    Check(stable?.Assets.Single().Name == "plugin-win-x64.zip", "architecture and OS filter");
    Check(Releases.Select(releases, source with { Prerelease = true }, "X64")?.Release.Tag == "v1.3.0-beta.1", "allow prerelease");
    Check(Releases.Select(releases, source, "Arm64")?.Assets.Single().Name == "plugin-win-arm64.zip", "arm64");
    Check(Releases.Select(releases, source with { AssetPattern = "^plugin\\.zip$" }, "X64")?.Release.Tag == "v1.2.0", "filtered older compatible release");
    Check(Releases.Select([R("v1.0.0", false, 1, A("a.zip"), A("b.zip"))], source, "X64")?.Assets.Count == 2, "ambiguous ZIPs retained");
    Check(Releases.Select([R("v1.0.0", false, 1, A("too-big.zip", size: Releases.MaxArchiveBytes + 1))], source, "X64") == null, "oversize excluded");
    Reject(() => Releases.AssetFilter("["), "invalid regex");
    Reject(() => Releases.AssetFilter(new string('a',257)), "regex length");

    Zip(PathFor("good.zip"), ("plugin.json",json),("Test.dll","dummy"),("Images/icon.png","image"));
    Check(Packages.Normalize(PathFor("good.zip"),PathFor("normalized.zip")).ID == valid.ID, "root package validation");
    using (var z = ZipFile.OpenRead(PathFor("normalized.zip")))
        Check(z.GetEntry("plugin.json") != null && z.GetEntry("Images/icon.png") != null, "normalized archive");
    Zip(PathFor("wrapper.zip"), ("Folder/plugin.json",json),("Folder/Test.dll","dummy"),("Folder/Images/icon.png","image"));
    Check(Packages.Normalize(PathFor("wrapper.zip"),PathFor("flat.zip")).Version == valid.Version, "wrapper support");
    Check(Packages.Prepare(PathFor("good.zip"),PathFor("prepared.zip"))==valid&&
        File.ReadAllBytes(PathFor("prepared.zip")).SequenceEqual(File.ReadAllBytes(PathFor("good.zip"))),
        "canonical preparation preserves the exact compressed archive");
    Check(Packages.Prepare(PathFor("wrapper.zip"),PathFor("prepared-wrapper.zip"))==valid&&
        Packages.ValidateCanonical(PathFor("prepared-wrapper.zip"))==valid,"wrapper preparation still normalizes");
    Check(Packages.ValidateCanonical(PathFor("normalized.zip"))==valid &&
        Packages.InspectCanonicalLayout(PathFor("flat.zip"))==valid,"canonical archive validation preserves manifest");
    Reject(()=>Packages.ValidateCanonical(PathFor("wrapper.zip")),"saved archive validation rejects noncanonical layout");
    using(var cancelledArchiveCheck=new CancellationTokenSource())
    {
        cancelledArchiveCheck.Cancel();
        bool cancelled=false;
        try { Packages.ValidateCanonical(PathFor("normalized.zip"),cancelledArchiveCheck.Token); }
        catch(OperationCanceledException) { cancelled=true; }
        Check(cancelled,"canonical archive validation honors cancellation");
    }
    using (var z = ZipFile.OpenRead(PathFor("flat.zip"))) Check(z.GetEntry("Test.dll") != null, "flatten wrapper");
    foreach (var bad in new[] {"../evil.dll","/absolute","C:/evil.dll","folder/../../evil.dll",
        "file.dll:stream","CON","dir/AUX.txt","bad. /x","bad /x","a\\b"})
    {
        string input = PathFor(Guid.NewGuid().ToString("N")+".zip");
        Zip(input, ("plugin.json",json),("Test.dll","dummy"),("Images/icon.png","image"),(bad,"bad"));
        Reject(() => Packages.Normalize(input,PathFor(Guid.NewGuid().ToString("N")+".zip")), "reject unsafe ZIP entry " + bad);
    }
    Zip(PathFor("duplicates.zip"),("plugin.json",json),("Test.dll","dummy"),("test.DLL","bad"),("Images/icon.png","image"));
    Reject(() => Packages.Normalize(PathFor("duplicates.zip"),PathFor("dup-out.zip")), "case-insensitive duplicate");
    Zip(PathFor("missing.zip"),("plugin.json",json),("Images/icon.png","image"));
    Reject(() => Packages.Normalize(PathFor("missing.zip"),PathFor("missing-out.zip")), "missing executable");
    Zip(PathFor("many.zip"),("plugin.json",json),("other/plugin.json",json),("Test.dll","dummy"),("Images/icon.png","image"));
    Reject(() => Packages.Normalize(PathFor("many.zip"),PathFor("many-out.zip")), "multiple manifests");
    Zip(PathFor("conflict.zip"),("plugin.json",json),("Test.dll","dummy"),("Images/icon.png","image"),("Test.dll/child","bad"));
    Reject(() => Packages.Normalize(PathFor("conflict.zip"),PathFor("conflict-out.zip")), "file/directory conflict");
    Zip(PathFor("link.zip"),("plugin.json",json),("Test.dll","dummy"),("Images/icon.png","image"),("link","target"));
    using (var z = ZipFile.Open(PathFor("link.zip"), ZipArchiveMode.Update))
        z.GetEntry("link")!.ExternalAttributes = unchecked((int)0xA1FF0000);
    Reject(() => Packages.Normalize(PathFor("link.zip"),PathFor("link-out.zip")), "symbolic link");
    Reject(() => Packages.ValidateManifest(valid with { Name = "../outside" }), "unsafe plugin name");
    Reject(() => Packages.ValidateManifest(valid with { ExecuteFileName = "../other.dll" }), "unsafe executable");
    Reject(() => Packages.ValidateManifest(valid with { Version = "v1.2.3" }), "native version requires numeric");
    Reject(() => Packages.ValidateManifest(valid with { Version = "1.2.3 " }), "version cannot have trailing whitespace");
    Reject(() => Packages.ValidateManifest(valid with { Language = "unknown" }), "unsupported language");
    var installed = PathFor("installed");
    Directory.CreateDirectory(Path.Combine(installed,"Images"));
    File.WriteAllText(Path.Combine(installed,"plugin.json"),json);
    File.WriteAllText(Path.Combine(installed,"Test.dll"),"original");
    File.WriteAllText(Path.Combine(installed,"Images","icon.png"),"image");
    Packages.BackupDirectory(installed,PathFor("backup.zip"));
    Check(Packages.Normalize(PathFor("backup.zip"),PathFor("backup-normalized.zip")).Version == valid.Version, "backup can be restored");
    Check(Packages.Hash(PathFor("backup.zip")).Length == 64, "sha256");

    var storePath = PathFor("state");
    Directory.CreateDirectory(storePath);
    File.WriteAllText(Path.Combine(storePath,"sources.json"),"{\"Sources\":[],\"Watch\":false,\"ShowLabels\":true}");
    var store = new StateStore(storePath);
    Check(store.Downloads==new DownloadPolicy(5,10),"old state migrates to five-minute idle and ten-minute total");
    store.SetDownloadPolicy(new(3,15));
    Check(new StateStore(storePath).Downloads==new DownloadPolicy(3,15),"download limits persist");
    Reject(()=>store.SetDownloadPolicy(new(16,15)),"idle cannot exceed total");
    Reject(()=>store.SetDownloadPolicy(new(0,10)),"zero idle rejected");
    Reject(()=>store.SetDownloadPolicy(new(5,121)),"excessive total rejected");
    Check(store.Downloads==new DownloadPolicy(3,15),"invalid settings keep previous policy");
    store.Put(source with { PluginId = valid.ID, Name = valid.Name, AssetPattern = "win-x64" });
    store.SetWatch(true);
    store.Put(new Source("another/repo"));
    Check(new StateStore(storePath).Watch, "watch persists through source change");
    Check(new StateStore(storePath).Downloads==new DownloadPolicy(3,15),"source writes keep download settings");
    store.SetPortablePreferences(new(true,false));
    Check(store.Downloads==new DownloadPolicy(3,15),"portable preferences keep local download settings");
    store.SetDownloadPolicy(new());
    Check(new StateStore(storePath).Downloads==new DownloadPolicy(5,10),"reset persists defaults");
    var checkedAt=DateTimeOffset.UtcNow;
    store.RecordBackgroundCheck(checkedAt);
    store.RecordApiPause(checkedAt.AddMinutes(15));
    Check(new StateStore(storePath).LastBackgroundCheck==checkedAt&&new StateStore(storePath).ApiPauseUntil==checkedAt.AddMinutes(15),"background cadence and cooldown persist");
    Check(store.KeepBackups&&!store.Notifications.Progress&&!store.Notifications.ReviewComplete&&store.Notifications.RestartRequired,
        "migration defaults to retained backups and quiet notifications");
    store.SetOperationPreferences(false,new(Progress:true,ReviewComplete:true,RestartRequired:false));
    var policyStore=new StateStore(storePath);
    Check(!policyStore.KeepBackups&&policyStore.Notifications.Allows(NoticeKind.Progress)&&!policyStore.Notifications.Allows(NoticeKind.RestartRequired),
        "backup and notification preferences persist");
    Check(!policyStore.RetainBackups(source)&&policyStore.RetainBackups(source with{KeepBackups=true})&&!policyStore.RetainBackups(source with{KeepBackups=false}),
        "per-source override wins over global backup default");
    store.SetOperationPreferences(true,new());
    Check(!store.RetainBackups(source with{KeepBackups=false})&&store.RetainBackups(source),"global keep with source opt-out");
    Check(new StateStore(storePath).Find(source.Repo)?.PluginId == valid.ID, "source binding persists");
    Reject(() => store.Put(new Source("fork/repo", valid.ID.ToUpperInvariant())), "duplicate plugin binding");
    var bound = store.Find(source.Repo)!;
    Reject(() => Packages.SafePath("folder//"),"reject repeated trailing path separators");
    Reject(() => store.Put(bound with { Pending = new Pending(Guid.NewGuid().ToString("N")+".zip",new string('a',64),"1.0.0",valid.ID,"rollback") }),"pending recovery needs original backup");
    bound = bound with { Backup = new Backup(Guid.NewGuid().ToString("N")+".zip",new string('b',64),"1.2.3",DateTimeOffset.UtcNow) };
    store.Put(bound with { Pending = new Pending(Guid.NewGuid().ToString("N")+".zip",new string('a',64),"1.0.0",valid.ID,"rollback") });
    Check(new StateStore(storePath).Find(source.Repo)?.Pending?.Kind == "rollback", "rollback journal persists");
    store.Remove("another/repo");
    Check(new StateStore(storePath).Snapshot().Count == 1, "remove only selected source");
    string corrupt = PathFor("corrupt");
    Directory.CreateDirectory(corrupt);
    File.WriteAllText(Path.Combine(corrupt,"sources.json"),"{invalid");
    Reject(() => new StateStore(corrupt), "invalid state fails closed");
    Check(File.ReadAllText(Path.Combine(corrupt,"sources.json")) == "{invalid", "corrupt state not overwritten");

    var portable = new PortableProfile(1,"Portable",[new("fixture","Fixture","github",valid.ID,source.Repo,"latest","managed")]);
    Check(Profiles.Parse(Profiles.Serialize(portable)).Plugins.Single().Repository == source.Repo,"profile round trip");
    Reject(()=>Profiles.Parse(Encoding.UTF8.GetBytes("{\"schemaVersion\":1,\"schemaVersion\":1,\"name\":\"x\",\"plugins\":[]}")),"profile duplicate JSON members");
    Reject(()=>Profiles.Validate(portable with { Plugins = [portable.Plugins[0],portable.Plugins[0]] }),"duplicate profile entries");
    Reject(()=>Profiles.Relative("../outside.json"),"profile traversal");
    Reject(()=>Profiles.ValidateSettingsTarget("tokens.json"),"profile credential filename");
    var secretBytes = Encoding.UTF8.GetBytes("{\"password\":\"hidden\"}");
    Reject(()=>Profiles.ValidateSettingsBytes(secretBytes,Profiles.Hash(secretBytes)),"profile credential field");
    Check(ProfileReference.Parse("owner/repo@feature/test:profiles/desktop.json").Ref == "feature/test","explicit slash branch");
    var baseProfile = portable with { Name = "Base" };
    var overrideProfile = portable with { Name = "Desktop",Extends = ["base.json"],Plugins = [portable.Plugins[0] with { Version = "v2.0.0" }] };
    var documents = new Dictionary<string,byte[]> { ["base.json"] = Profiles.Serialize(baseProfile), ["flow-profile.json"] = Profiles.Serialize(overrideProfile) };
    var merged = await Profiles.LoadAsync("flow-profile.json",(path,_)=>Task.FromResult(documents[path]),"fixture",default);
    Check(merged.Profile.Plugins.Single().Version == "v2.0.0","profile override");
    var bundlePath = PathFor("profile.zip");
    Profiles.Export(bundlePath,merged);
    Check((await Profiles.LoadLocalAsync(bundlePath,default)).Profile.Plugins.Single().Version == "v2.0.0","portable ZIP round trip");
    var inheritedCycle=portable with { Extends=["cycle.json"] };
    bool cycleRejected=false;
    try{await Profiles.LoadAsync("cycle.json",(_,_)=>Task.FromResult(Profiles.Serialize(inheritedCycle)),"fixture",default);}
    catch(InvalidDataException){cycleRejected=true;}
    Check(cycleRejected,"profile inheritance cycle rejected");
    var settingData=Encoding.UTF8.GetBytes("{\"SizeInterval\":10}");
    var settingRef=new ProfileSettings("settings/window/Settings.json","Settings.json",Profiles.Hash(settingData));
    var settingsProfile=new PortableProfile(1,"Settings",[new("wm","Window Manager","github",SettingsAdapters.WindowManager,"owner/wm","latest","managed",Settings:[settingRef],SettingsMode:"custom")]);
    var discoveryRoot=PathFor("discovery-settings");
    Directory.CreateDirectory(Path.Combine(discoveryRoot,"nested"));
    File.WriteAllBytes(Path.Combine(discoveryRoot,"Settings.json"),[0xef,0xbb,0xbf,..settingData]);
    File.WriteAllText(Path.Combine(discoveryRoot,"nested","Options.json"),"{\"enabled\":true}");
    File.WriteAllText(Path.Combine(discoveryRoot,"credentials.json"),"{\"value\":1}");
    File.WriteAllText(Path.Combine(discoveryRoot,"SecretsInConfig.json"),"{\"password\":\"secret\"}");
    File.WriteAllText(Path.Combine(discoveryRoot,"History.json"),"[]");
    File.WriteAllText(Path.Combine(discoveryRoot,"Mixed.json"),"{\"ClipboardHistory\":[\"private\"]}");
    File.WriteAllText(Path.Combine(discoveryRoot,"Broken.json"),"{");
    File.WriteAllText(Path.Combine(discoveryRoot,"plugin.dll"),"not a settings file");
    var discovery=await SettingsDiscovery.ScanAsync(discoveryRoot,settingsProfile.Plugins[0],default);
    Check(discovery.Available==2&&discovery.Blocked==6&&discovery.Summary(0)=="Available (2) · 6 restricted","discover safe JSON and report restricted files");
    Check(discovery.Files.Single(f=>f.Target=="Settings.json").CustomAdapter,"recognized custom adapter including UTF-8 BOM");
    Check(discovery.Files.Single(f=>f.Target=="credentials.json").Detail.Contains("credentials")&&
        discovery.Files.Single(f=>f.Target=="History.json").Detail.Contains("history")&&
        discovery.Files.Single(f=>f.Target=="plugin.dll").Detail.Contains("Unsupported file format")&&
        discovery.Files.Single(f=>f.Target=="plugin.dll").Size>0,"excluded files retain individual policy reason and size");
    Directory.CreateDirectory(Path.Combine(discoveryRoot,"cache"));
    File.WriteAllText(Path.Combine(discoveryRoot,"cache","Settings.json"),"{}");
    var directoryScan=await SettingsDiscovery.ScanAsync(discoveryRoot,settingsProfile.Plugins[0],default);
    var excludedFolder=directoryScan.Files.Single(f=>f.IsDirectory);
    Check(directoryScan.BlockedDirectories==1&&excludedFolder.DisplayTarget=="cache/"&&excludedFolder.Detail.Contains("Cache")&&
        !directoryScan.Files.Any(f=>f.Target=="cache/Settings.json"),"excluded directory is counted once and not inspected");
    var eligible=discovery.Files.First(f=>f.Allowed);
    Check(SettingsDiscovery.DescribeSelection(eligible,false)=="Not selected"&&SettingsDiscovery.DescribeSelection(eligible,true)=="Included"&&
        SettingsDiscovery.DescribeSelection(excludedFolder,true)=="Excluded"&&SettingsDiscovery.DescribeSelection(eligible,true,false)=="Plugin not included",
        "file export statuses distinguish selection, restrictions and omitted plugins");
    Check(SettingsDiscovery.Mode(discovery.Files.Where(f=>f.Allowed))=="settings"&&
        SettingsDiscovery.Mode(discovery.Files.Where(f=>f.CustomAdapter))=="custom","auto adapter only when all selected files match");
    Check(discovery.Summary(1).StartsWith("Included (1/2)")&&discovery.Summary(2).StartsWith("Included (2/2)"),"included counts are distinct from available");
    Check((await SettingsDiscovery.ScanAsync(PathFor("not-created-settings"),settingsProfile.Plugins[0],default)).Summary(0)=="None","missing settings folder has no files");
    using(var cancelledScan=new CancellationTokenSource())
    {
        cancelledScan.Cancel();bool cancelledObserved=false;
        try{await SettingsDiscovery.ScanAsync(discoveryRoot,settingsProfile.Plugins[0],cancelledScan.Token);}
        catch(OperationCanceledException){cancelledObserved=true;}
        Check(cancelledObserved,"settings scan cancellation");
    }
    var mismatchedSettings=PathFor("mismatched-adapter");
    Directory.CreateDirectory(mismatchedSettings);
    File.WriteAllText(Path.Combine(mismatchedSettings,"Settings.json"),"{\"SizeInterval\":\"unknown\"}");
    File.WriteAllText(Path.Combine(mismatchedSettings,"log.json"),"[]");
    var mismatchScan=await SettingsDiscovery.ScanAsync(mismatchedSettings,settingsProfile.Plugins[0],default);
    Check(mismatchScan.Available==1&&mismatchScan.Blocked==1&&!mismatchScan.Files.Single(f=>f.Allowed).CustomAdapter,
        "unrecognized adapter schema remains generic and log files are excluded");
    var manySettings=PathFor("many-settings");
    Directory.CreateDirectory(manySettings);
    for(int i=0;i<35;i++)File.WriteAllText(Path.Combine(manySettings,$"Config{i}.json"),"{}");
    var manySettingsScan=await SettingsDiscovery.ScanAsync(manySettings,settingsProfile.Plugins[0],default);
    Check(manySettingsScan.Available==35&&manySettingsScan.Problem==null,"discovery is not limited to 30 selectable files or 16 small files");
    Check(new SettingsScan(null,[],"Not installed").Summary(0)=="Unavailable"&&
        new SettingsScan(null,[],"Excluded",true).Summary(0)=="Restricted","availability status distinguishes inaccessible and excluded paths");
    var settingsBundle=new LoadedProfile(settingsProfile,new Dictionary<string,byte[]>{{settingRef.Path,settingData}},"fixture");
    var png=Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAAFklEQVR4nGM0SpnGwMDAxMDAwMDAAAAN1gEwpPE8dQAAAABJRU5ErkJggg==");
    var jpeg=Convert.FromBase64String("/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAgGBgcGBQgHBwcJCQgKDBQNDAsLDBkSEw8UHRofHh0aHBwgJC4nICIsIxwcKDcpLDAxNDQ0Hyc5PTgyPC4zNDL/2wBDAQkJCQwLDBgNDRgyIRwhMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjL/wAARCAACAAIDASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwDmqKKK908U/9k=");
    var gif=Convert.FromBase64String("R0lGODdhAgACAIEAADJklgAAAAAAAAAAACwAAAAAAgACAAAIBgABCAQQEAA7");
    var bmp=Convert.FromBase64String("Qk1GAAAAAAAAADYAAAAoAAAAAgAAAAIAAAABABgAAAAAABAAAADEDgAAxA4AAAAAAAAAAAAAlmQylmQyAACWZDKWZDIAAA==");
    var iconFixtures=new Dictionary<string,byte[]>{{"test.png",png},{"test.jpg",jpeg},{"test.gif",gif},{"test.bmp",bmp}};
    foreach(var fixture in iconFixtures)PortableAssets.ValidateIcon(fixture.Key,fixture.Value);
    byte[] emptyGif=gif.Take(gif.Length-9).Concat(new byte[]{0,0x3b}).ToArray();
    Reject(()=>PortableAssets.ValidateIcon("bad.gif",emptyGif),"reject empty or truncated GIF raster");
    byte[] brokenJpeg=jpeg.ToArray();
    int scan=Enumerable.Range(0,brokenJpeg.Length-1).First(i=>brokenJpeg[i]==0xff&&brokenJpeg[i+1]==0xda);
    brokenJpeg[scan+1]=0xdb;
    Reject(()=>PortableAssets.ValidateIcon("bad.jpg",brokenJpeg),"reject JPEG without decodable scan");
    byte[] undecodableJpeg=[0xff,0xd8,0xff,0xc0,0,11,8,0,1,0,1,1,1,0x00,0,0xff,0xda,0,8,1,1,0,0,63,0,0x7f,0xff,0xd9];
    Reject(()=>PortableAssets.ValidateIcon("bad.jpg",undecodableJpeg),"structurally plausible JPEG with invalid component sampling fails actual decoder");
    string webRoot=PathFor("Flow.Launcher.Plugin.WebSearch");
    Directory.CreateDirectory(Path.Combine(webRoot,"CustomIcons"));
    var webJson=Encoding.UTF8.GetBytes("{\"SearchSources\":[{\"Title\":\"Test\",\"Url\":\"https://example.com/?q={q}\",\"CustomIcon\":true,\"Icon\":\"test.png\"}]}");
    File.WriteAllBytes(Path.Combine(webRoot,"Settings.json"),webJson);
    File.WriteAllBytes(Path.Combine(webRoot,"Settings.json.bak"),webJson);
    foreach(var item in iconFixtures)File.WriteAllBytes(Path.Combine(webRoot,"CustomIcons",item.Key),item.Value);
    File.WriteAllText(Path.Combine(webRoot,"CustomIcons","invalid.png"),"not an image");
    var webEntry=new ProfilePlugin("web","Web Searches","builtin",SettingsAdapters.WebSearch);
    var webScan=await SettingsDiscovery.ScanAsync(webRoot,webEntry,default);
    Check(webScan.Available==5&&webScan.Blocked==2&&webScan.Files.Count(f=>f.Allowed&&f.IsIcon)==4,
        "Web Search discovers all four supported raster formats and rejects disguised files");
    Check(webScan.Files.Single(f=>f.Target=="Settings.json.bak").Detail.Contains("Backup copy"),"backup classified separately");
    var webFiles=new Dictionary<string,byte[]>();
    var webRefs=webScan.Files.Where(x=>x.Allowed).Select(x=>
    {
        var path="settings/web/"+x.Target;webFiles[path]=File.ReadAllBytes(Path.Combine(webRoot,x.Target));
        return new ProfileSettings(path,x.Target,x.Sha256!);
    }).ToArray();
    webEntry=webEntry with{Settings=webRefs,SettingsMode="custom"};
    var webBundle=new LoadedProfile(new PortableProfile(1,"Web icons",[webEntry]),webFiles,"fixture");
    Profiles.Export(PathFor("icons.zip"),webBundle);
    var webImported=await Profiles.LoadLocalAsync(PathFor("icons.zip"),default);
    Check(webImported.Files["settings/web/CustomIcons/test.png"].SequenceEqual(png)&&webImported.Files.Count==5,"raster files round-trip in profile ZIP");
    Check(PortableAssets.MissingIconReferences(webEntry,webFiles).Length==0&&
        PortableAssets.MissingIconReferences(webEntry with{Settings=webRefs.Where(x=>!x.Target.EndsWith("test.png")).ToArray()},webFiles).Length==1,
        "missing custom icon references produce explicit warning");
    var runnerRoot=PathFor("Flow.Launcher.Plugin.Runner.Reborn");
    Directory.CreateDirectory(Path.Combine(runnerRoot,"Icons"));
    File.WriteAllBytes(Path.Combine(runnerRoot,"Icons","command.png"),png);
    File.WriteAllBytes(Path.Combine(runnerRoot,"Icons","command.jpg"),jpeg);
    var runnerEntry=new ProfilePlugin("runner","Runner","manual",SettingsAdapters.Runner);
    var runnerScan=await SettingsDiscovery.ScanAsync(runnerRoot,runnerEntry,default);
    Check(runnerScan.Available==1&&runnerScan.Blocked==1&&runnerScan.Files.Single(f=>f.Allowed).IsIcon,"Runner only exports managed PNG icon files");
    Reject(()=>Profiles.ValidateSettingsTarget("CustomIcons/test.png",valid.ID),"unrelated plugin cannot export image assets");
    Reject(()=>Profiles.ValidateSettingsTarget("Icons/test.exe",SettingsAdapters.Runner),"executable cannot be portable icon");
    Reject(()=>Profiles.ValidateSettingsTarget("sources.json",PortableAssets.ManagerId),"manager source state cannot be exported");
    Reject(()=>PortableAssets.ParsePreferences(Encoding.UTF8.GetBytes("{\"Watch\":true,\"ShowLabels\":false,\"Token\":\"secret\"}")),"manager preferences reject unknown or sensitive fields");
    var prefs=new PortableAssets.ManagerPreferences(true,false);
    Check(PortableAssets.ParsePreferences(PortableAssets.SerializePreferences(prefs))==prefs,"manager preferences round trip");
    Profiles.Export(PathFor("settings-profile.zip"),settingsBundle);
    var restoredBundle=await Profiles.LoadLocalAsync(PathFor("settings-profile.zip"),default);
    Check(restoredBundle.Files[settingRef.Path].SequenceEqual(settingData),"settings bytes round trip");
    Reject(()=>Profiles.Export(PathFor("settings-profile.json"),settingsBundle),"settings cannot be lost in JSON-only export");
    Reject(()=>SettingsAdapters.Validate(settingsProfile.Plugins[0],settingRef,Encoding.UTF8.GetBytes("{}")),"adapter rejects tampered settings");
    string flowRoot=PathFor("offline-flow");
    string stage=Path.Combine(flowRoot,"Settings","Plugins","GitHubPluginManager","portable-profiles","offline",Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(Path.Combine(stage,"payload"));
    string targetRoot=Path.Combine(flowRoot,"Settings","Plugins","Fixture");
    Directory.CreateDirectory(targetRoot);
    string targetFile=Path.Combine(targetRoot,"Settings.json");
    byte[] original=Encoding.UTF8.GetBytes("{\"value\":1}"), desired=Encoding.UTF8.GetBytes("{\"value\":2}");
    File.WriteAllBytes(targetFile,original);
    File.WriteAllBytes(Path.Combine(stage,"payload","0.json"),desired);
    string hostSettings=Path.Combine(flowRoot,"Settings","Settings.json");
    var hostJson=JsonSerializer.SerializeToUtf8Bytes(new {PluginSettings=new {Plugins=new Dictionary<string,object>{{valid.ID,new {ID=valid.ID,Disabled=false,Unrelated="keep"}}}},Other="preserve"});
    File.WriteAllBytes(hostSettings,hostJson);
    var offline=new OfflineRequest(1,flowRoot,123,1,[new("Fixture","Settings.json","payload/0.json",Profiles.Hash(desired),Profiles.Hash(original))],[new(valid.ID,false,false)]);
    string requestPath=Path.Combine(stage,"request.json");
    OfflineSettings.WriteJson(requestPath,offline);
    Reject(()=>OfflineSettings.Apply(requestPath,()=>throw new InvalidOperationException("host running")),"offline restore refuses running host");
    string mutexName="GHPM-restore-test-"+Guid.NewGuid().ToString("N");
    using(HostStartupLease.Acquire(mutexName,()=>{}))
    {
        using var contender=new Mutex(false,mutexName,out bool first);
        Check(!first,"restore owns the named startup reservation");
        Reject(()=>HostStartupLease.Acquire(mutexName,()=>{}),"second restore cannot enter guarded interval");
    }
    using(var contender=new Mutex(false,mutexName,out bool available))
        Check(available,"startup reservation is released after restore");
    int startupChecks=0;
    Reject(()=>HostStartupLease.Acquire(mutexName,()=>{if(++startupChecks==2)throw new InvalidOperationException("host restarted");}),"host rechecked after acquiring startup reservation");
    using(var contender=new Mutex(false,mutexName,out bool released))
        Check(released,"failed startup recheck releases reservation");
    Check(File.ReadAllBytes(targetFile).SequenceEqual(original),"refusal leaves settings untouched");
    File.WriteAllText(targetFile,"{\"value\":3}");
    Reject(()=>OfflineSettings.Apply(requestPath,()=>{}),"offline restore refuses local drift");
    Check(File.ReadAllText(targetFile)=="{\"value\":3}","local drift is not overwritten");
    File.WriteAllBytes(targetFile,original);
    Check(OfflineSettings.Apply(requestPath,()=>{}).Status=="Complete","offline restore transaction");
    Check(File.ReadAllBytes(targetFile).SequenceEqual(desired)&&File.ReadAllText(hostSettings).Contains("preserve"),"restore preserves unrelated host settings");
    using(var hostDocument=JsonDocument.Parse(File.ReadAllBytes(hostSettings)))
        Check(hostDocument.RootElement.GetProperty("PluginSettings").GetProperty("Plugins").GetProperty(valid.ID).GetProperty("Disabled").GetBoolean(),"offline enabled state restored");
    Check(OfflineSettings.Apply(requestPath,()=>{}).Status=="Complete","offline restore idempotent");
    bool interrupted=false;
    Reject(()=>OfflineSettings.Rollback(requestPath,()=>
    {
        if(!interrupted&&File.ReadAllBytes(hostSettings).SequenceEqual(hostJson))
        {interrupted=true;throw new InvalidOperationException("simulated interruption after first rollback write");}
    }),"interrupted rollback retains direction");
    Check(interrupted&&File.ReadAllText(Path.Combine(stage,"transaction.json")).Contains("rolling back")&&
        File.ReadAllBytes(targetFile).SequenceEqual(desired),"partial rollback must not claim completed restore");
    Reject(()=>OfflineSettings.Apply(requestPath,()=>{}),"apply refuses interrupted rollback");
    Check(OfflineSettings.Rollback(requestPath,()=>{}).Status=="Rolled back","offline rollback resumes");
    Check(File.ReadAllBytes(targetFile).SequenceEqual(original)&&File.ReadAllBytes(hostSettings).SequenceEqual(hostJson),"rollback preserves original bytes");
    string driftStage=Path.Combine(flowRoot,"Settings","Plugins","GitHubPluginManager","portable-profiles","offline",Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(Path.Combine(driftStage,"payload"));
    File.WriteAllBytes(Path.Combine(driftStage,"payload","0.json"),desired);
    string driftRequest=Path.Combine(driftStage,"request.json");
    OfflineSettings.WriteJson(driftRequest,offline with{Preferences=[]});
    byte[] external=Encoding.UTF8.GetBytes("{\"value\":99}");
    bool drifted=false;
    Reject(()=>OfflineSettings.Apply(driftRequest,()=>
    {
        if(!drifted&&File.ReadAllBytes(targetFile).SequenceEqual(desired))
        {
            drifted=true;
            File.WriteAllBytes(targetFile,external);
        }
    }),"readback detects an external write and refuses to mark transaction complete");
    Check(drifted&&File.ReadAllBytes(targetFile).SequenceEqual(external)&&
        File.ReadAllText(Path.Combine(driftStage,"transaction.json")).Contains("rolling back"),"external change preserved and journal retains rollback direction");
    File.WriteAllBytes(targetFile,original);
    string iconStage=Path.Combine(flowRoot,"Settings","Plugins","GitHubPluginManager","portable-profiles","offline",Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(Path.Combine(iconStage,"payload"));
    File.WriteAllBytes(Path.Combine(iconStage,"payload","0.json"),png);
    string iconRequest=Path.Combine(iconStage,"request.json");
    var iconOffline=new OfflineRequest(1,flowRoot,123,1,[new("Flow.Launcher.Plugin.WebSearch","CustomIcons/test.png","payload/0.json",Profiles.Hash(png),null,SettingsAdapters.WebSearch)],[]);
    OfflineSettings.WriteJson(iconRequest,iconOffline with{Files=[iconOffline.Files[0] with{Directory="OtherPlugin"}]});
    Reject(()=>OfflineSettings.ReadRequest(iconRequest),"offline icons restricted to known plugin destination");
    OfflineSettings.WriteJson(iconRequest,iconOffline);
    string iconTarget=Path.Combine(flowRoot,"Settings","Plugins","Flow.Launcher.Plugin.WebSearch","CustomIcons","test.png");
    Check(OfflineSettings.Apply(iconRequest,()=>{}).Status=="Complete"&&File.ReadAllBytes(iconTarget).SequenceEqual(png),"offline icon restoration");
    Check(OfflineSettings.Rollback(iconRequest,()=>{}).Status=="Rolled back"&&!File.Exists(iconTarget),"offline icon rollback removes newly created icon");
    var remoteData=Profiles.Serialize(portable);
    var remoteSha=Convert.ToHexString(SHA1.HashData(Encoding.ASCII.GetBytes("blob "+remoteData.Length+"\0").Concat(remoteData).ToArray())).ToLowerInvariant();
    string commitSha=new string('a',40), treeSha=new string('b',40);
    using(var profileClient=new GitHubClient(new FakeHandler(req=>
    {
        Check(req.Headers.Authorization?.Parameter=="github_pat_fixture_profile_123456","private profile uses API token");
        var path=req.RequestUri!.AbsolutePath;
        object response=path switch
        {
            "/repos/owner/profile"=>new {full_name="owner/profile",default_branch="main"},
            "/repos/owner/profile/commits/main"=>new {sha=commitSha,commit=new {tree=new {sha=treeSha}}},
            _ when path.EndsWith("/git/trees/"+treeSha)=>new {truncated=false,tree=new[]{new {path="flow-profile.json",mode="100644",type="blob",sha=remoteSha,size=remoteData.Length}}},
            _ when path.EndsWith("/git/blobs/"+remoteSha)=>new {sha=remoteSha,size=remoteData.Length,encoding="base64",content=Convert.ToBase64String(remoteData)},
            _=>throw new Exception("Unexpected profile request "+path)
        };
        return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(response))};
    })))
    {
        profileClient.SetToken("github_pat_fixture_profile_123456");
        var remote=await profileClient.LoadProfileAsync(ProfileReference.Parse("owner/profile"),default);
        Check(remote.Revision=="owner/profile@"+commitSha&&remote.Profile.Plugins.Single().Id==valid.ID,"private Git profile pinned and verified");
    }
    // Exercise HTTP through an injected handler, including real serialized release payloads.
    byte[] bytes = Encoding.UTF8.GetBytes("release bytes");
    string digest = "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    var downloadAsset = A("test.zip",digest,bytes.Length);
    int requests = 0;
    using (var client = new GitHubClient(new FakeHandler(req =>
    {
        requests++;
        if (req.RequestUri!.Host == "api.github.com")
            return new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent(JsonSerializer.Serialize(new[]{R("v1.2.3",false,3,downloadAsset)})) };
        if (req.RequestUri.Host == "github.com")
            return new HttpResponseMessage(HttpStatusCode.Redirect)
            { Headers = { Location = new Uri("https://release-assets.githubusercontent.com/test") } };
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
    })))
    {
        Check((await client.LatestAsync(source,"X64",false,default))?.Release.Tag == "v1.2.3", "API JSON deserialization");
        await client.LatestAsync(source,"X64",false,default);
        Check(requests == 1, "cache avoids duplicate request");
        await client.LatestAsync(source with{Prerelease=true},"ARM64",false,default);
        await client.LatestAsync(source,"X64",true,default);
        Check(requests==1,"source policy and immediate refresh reuse raw cached response");
        client.Invalidate(source.Repo);
        await client.LatestAsync(source,"X64",false,default);
        Check(requests == 2, "invalidate refreshes");
        var transfer=new List<long>();
        bool digestStage=false;
        await client.DownloadAsync(source.Repo,downloadAsset,PathFor("download.zip"),default,transferred:transfer.Add,verifying:()=>digestStage=true);
        Check(transfer.First()==0&&transfer.Last()==bytes.Length&&digestStage,"download reports bytes and digest stage");
        Check(File.ReadAllBytes(PathFor("download.zip")).SequenceEqual(bytes), "GitHub redirect and digest");
        await RejectAsync(() => client.DownloadAsync(source.Repo,downloadAsset with { Digest = "sha256:" + new string('0',64) },PathFor("bad-digest.zip"),default), "reject digest mismatch");
        await RejectAsync(() => client.DownloadAsync(source.Repo,downloadAsset with { Size = bytes.Length+1 },PathFor("bad-size.zip"),default), "reject size mismatch");
        await RejectAsync(() => client.DownloadAsync(source.Repo,downloadAsset with { DownloadUrl = "https://github.com/other/repo/releases/download/v1/test.zip" },PathFor("bad-origin.zip"),default), "reject cross-repository asset");
    }
    using(var client=new GitHubClient(new FakeHandler(req=>
    {
        Check(req.RequestUri!.Host=="github.com"&&req.Headers.Authorization==null,"explicit public download never sends saved credentials");
        return new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(bytes)};
    })))
    {
        client.SetToken("github_pat_fixture_public_123456");
        await client.DownloadAsync(source.Repo,downloadAsset,PathFor("public-with-token.zip"),default,publicDownload:true);
        Check(File.ReadAllBytes(PathFor("public-with-token.zip")).SequenceEqual(bytes),"public asset downloads with token configured");
    }
    using(var client=new GitHubClient(new FakeHandler(_=>new HttpResponseMessage(HttpStatusCode.OK)
    {Content=new StreamContent(new StalledDownloadStream())})))
    {
        bool timedOut=false;
        string partial=PathFor("stalled.zip");
        try { await client.DownloadAsync(source.Repo,downloadAsset,partial,default,idleTimeout:TimeSpan.FromMilliseconds(100)); }
        catch(TimeoutException ex) { timedOut=ex.Message.Contains("no progress"); }
        Check(timedOut&&!File.Exists(partial),"stalled download times out and removes partial file");
    }
    // A transfer can take longer than the idle budget as long as each gap is shorter.
    using(var client=new GitHubClient(new FakeHandler(_=>new HttpResponseMessage(HttpStatusCode.OK)
    {Content=new StreamContent(new StalledDownloadStream(bytes,TimeSpan.FromMilliseconds(250)))})))
    {
        var progress=new List<long>();
        await client.DownloadAsync(source.Repo,downloadAsset,PathFor("slow-active.zip"),default,transferred:progress.Add,
            idleTimeout:TimeSpan.FromSeconds(1),totalTimeout:TimeSpan.FromSeconds(10));
        Check(progress.Count==bytes.Length+1&&File.ReadAllBytes(PathFor("slow-active.zip")).SequenceEqual(bytes),
            "slow continuous transfer exceeds idle interval and succeeds");
    }
    using(var client=new GitHubClient(new FakeHandler(_=>new HttpResponseMessage(HttpStatusCode.OK)
    {Content=new StreamContent(new StalledDownloadStream(bytes,TimeSpan.Zero,stopAfter:1))})))
    {
        long count=0;bool timedOut=false;string partial=PathFor("midstream-stall.zip");
        try{await client.DownloadAsync(source.Repo,downloadAsset,partial,default,transferred:n=>count=n,idleTimeout:TimeSpan.FromMilliseconds(200));}
        catch(TimeoutException ex){timedOut=ex.Message.Contains("no progress")&&ex.Message.Contains("1 /");}
        Check(timedOut&&count==1&&!File.Exists(partial),"no-progress deadline fires after partial transfer and cleans up");
    }
    using(var client=new GitHubClient(new FakeHandler(_=>new HttpResponseMessage(HttpStatusCode.OK)
    {Content=new StreamContent(new StalledDownloadStream(bytes,TimeSpan.FromMilliseconds(200)))})))
    {
        long count=0;bool timedOut=false;string partial=PathFor("total-deadline.zip");
        try{await client.DownloadAsync(source.Repo,downloadAsset,partial,default,transferred:n=>count=n,
            idleTimeout:TimeSpan.FromMilliseconds(600),totalTimeout:TimeSpan.FromMilliseconds(1100));}
        catch(TimeoutException ex){timedOut=ex.Message.Contains("total limit");}
        Check(timedOut&&count>0&&count<bytes.Length&&!File.Exists(partial),"total deadline is not reset by incoming data");
    }
    using(var client=new GitHubClient(new DelayedHeaderHandler()))
    {
        bool timedOut=false;string partial=PathFor("header-stall.zip");
        try{await client.DownloadAsync(source.Repo,downloadAsset,partial,default,idleTimeout:TimeSpan.FromMilliseconds(100));}
        catch(TimeoutException ex){timedOut=ex.Message.Contains("no progress")&&ex.Message.Contains("0 /");}
        Check(timedOut&&!File.Exists(partial),"no-progress deadline includes waiting for response headers");
    }
    using(var client=new GitHubClient(new FakeHandler(_=>new HttpResponseMessage(HttpStatusCode.OK)
    {Content=new StreamContent(new StalledDownloadStream())})))
    {
        using var cancellation=new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        bool cancelled=false;string partial=PathFor("cancelled-download.zip");
        try{await client.DownloadAsync(source.Repo,downloadAsset,partial,cancellation.Token);}
        catch(OperationCanceledException){cancelled=true;}
        Check(cancelled&&!File.Exists(partial),"caller cancellation is not misreported as timeout");
    }
    using (var client = new GitHubClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.Redirect)
    { Headers = { Location = new Uri("https://untrusted.example/test") } })))
        await RejectAsync(() => client.DownloadAsync(source.Repo,downloadAsset,PathFor("redirect.zip"),default), "reject external redirect");
    int exhaustedRequests=0;
    DateTimeOffset? savedPause=null;
    using (var client = new GitHubClient(new FakeHandler(_ =>
    {
        exhaustedRequests++;
        return new HttpResponseMessage(HttpStatusCode.Forbidden)
        {Headers={{"X-RateLimit-Remaining","0"},{"X-RateLimit-Reset",DateTimeOffset.UtcNow.AddMinutes(15).ToUnixTimeSeconds().ToString()}}};
    }),savePause:until=>savedPause=until))
    {
        await RejectAsync(()=>client.LatestAsync(source,"X64",false,default),"rate limit not reported as no release");
        await RejectAsync(()=>client.RepositoryAsync("owner/other",true,default),"cooldown blocks different API endpoint");
        Check(exhaustedRequests==1&&savedPause>DateTimeOffset.UtcNow&&!client.BackgroundAllowed&&client.Usage.Requests==1,"primary quota halts network and records cooldown");
    }
    using(var client=new GitHubClient(new FakeHandler(_=>throw new Exception("No request expected")),initialPause:savedPause))
        await RejectAsync(()=>client.RepositoryAsync(source.Repo,true,default),"cooldown survives client restart");
    int secondaryRequests=0;
    using(var client=new GitHubClient(new FakeHandler(_=>
    {
        secondaryRequests++;
        return new HttpResponseMessage(HttpStatusCode.Forbidden){Content=new StringContent("{\"message\":\"You have exceeded a secondary rate limit\"}")};
    })))
    {
        await RejectAsync(()=>client.LatestAsync(source,"X64",false,default),"secondary 403 detected without retry header");
        await RejectAsync(()=>client.RepositoryAsync("owner/other",false,default),"secondary cooldown across endpoints");
        Check(secondaryRequests==1,"secondary backoff prevents retry storm");
    }
    int pageRequests=0;
    using(var client=new GitHubClient(new FakeHandler(_=>
    {
        pageRequests++;
        var history=Enumerable.Range(0,30).Select(i=>R("v1.2."+i,false,i,downloadAsset)).ToArray();
        return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(history))};
    })))
    {
        await client.LatestAsync(source,"X64",false,default);
        Check(pageRequests==1,"release history uses one bounded request");
    }
    int parallelRequests=0;
    using(var client=new GitHubClient(new FakeHandler(_=>
    {
        Interlocked.Increment(ref parallelRequests);
        return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new[]{R("v1.2.3",false,3,downloadAsset)}))};
    })))
    {
        await Task.WhenAll(Enumerable.Range(0,12).Select(_=>Task.Run(()=>client.LatestAsync(source,"X64",true,default))));
        Check(parallelRequests==1&&client.Usage.CacheHits==11,"concurrent refreshes share response and immediate polling floor");
    }
    Reject(() => Repositories.Parse("https://github.com/owner/../another/repo"), "reject normalized dot segments");
    Reject(() => Repositories.Parse("https://github.com/owner/%72epo"), "reject encoded repository path");
    Check(!Packages.SafeComponent("CON .txt") && !Packages.SafeComponent("CONIN$"), "reserved Windows device aliases");
    Zip(PathFor("duplicate-json.zip"), ("plugin.json",json.Replace("\"ID\":", "\"id\":\"other-id\", \"ID\":")),("Test.dll","dummy"),("Images/icon.png","image"));
    Reject(() => Packages.Normalize(PathFor("duplicate-json.zip"),PathFor("duplicate-json-out.zip")), "duplicate case-insensitive manifest key");
    Zip(PathFor("case-dir.zip"),("plugin.json",json),("Test.dll","dummy"),("Images/icon.png","image"),("images/extra","data"));
    Reject(() => Packages.Normalize(PathFor("case-dir.zip"),PathFor("case-dir-out.zip")), "conflicting folder casing");
    Reject(() => Packages.ValidateManifest(valid with { IcoPath = "" }), "missing icon path");
    Zip(PathFor("empty-dir.zip"),("plugin.json",json),("Test.dll","dummy"),("Images/icon.png","image"),("data/",""));
    Packages.Normalize(PathFor("empty-dir.zip"),PathFor("empty-dir-out.zip"));
    using (var z = ZipFile.OpenRead(PathFor("empty-dir-out.zip"))) Check(z.GetEntry("data/") != null,"empty folder retained");
    Check(Packages.MatchesDirectory(PathFor("backup-normalized.zip"), installed),"backup payload matches installed files");
    Check(!Packages.ContainsPackagedLogs(PathFor("backup-normalized.zip")),"archive without packaged logs can use independent diagnostic validation");
    var displayStamp=Packages.DisplayPayloadStamp(installed,true);
    Check(displayStamp!=null,"initial display payload stamp");
    string displayLogs=Path.Combine(installed,"logs");
    Directory.CreateDirectory(displayLogs);
    string displayLog=Path.Combine(displayLogs,"activity.log");
    File.WriteAllText(displayLog,"first line");
    Check(Packages.DisplayPayloadStamp(installed,true)==displayStamp,"ordinary new diagnostic log does not invalidate payload stamp");
    File.AppendAllText(displayLog,"another line");
    Check(Packages.DisplayPayloadStamp(installed,true)==displayStamp,"diagnostic writes leave payload stamp unchanged");
    Check(Packages.DisplayPayloadStamp(installed,false)!=displayStamp,"packaged log paths are included in strict display stamp");
    File.WriteAllBytes(displayLog,new byte[]{77,90,0,0});
    Check(Packages.DisplayPayloadStamp(installed,true)==null,"invalid binary log invalidates display evidence");
    Directory.Delete(displayLogs,true);
    File.AppendAllText(Path.Combine(installed,"Test.dll"),"change");
    Check(Packages.DisplayPayloadStamp(installed,true)!=displayStamp,"changed payload invalidates display stamp");
    File.WriteAllText(Path.Combine(installed,"Test.dll"),"original");
    string diagnosticDir = Path.Combine(installed,"logs");
    Directory.CreateDirectory(diagnosticDir);
    File.WriteAllText(Path.Combine(diagnosticDir,"runtime.log"),"diagnostic");
    Check(!Packages.MatchesDirectory(PathFor("backup-normalized.zip"),installed) &&
        Packages.MatchesDirectory(PathFor("backup-normalized.zip"),installed,allowDiagnosticLogs:true),"only explicit diagnostic-log policy permits extra logs");
    string runtimeLog=Path.Combine(diagnosticDir,"runtime.log");
    string packagedLog=Path.Combine(diagnosticDir,"packaged.log");
    File.WriteAllText(packagedLog,"known release member");
    Packages.BackupDirectory(installed,PathFor("with-packaged-log.zip"));
    Packages.Normalize(PathFor("with-packaged-log.zip"),PathFor("with-packaged-log-normalized.zip"));
    using(var reference=ZipFile.Open(PathFor("known-logs.zip"),ZipArchiveMode.Create))
    {
        using var writer=new StreamWriter(reference.CreateEntry("logs/packaged.log").Open());
        writer.Write("known release member");
    }
    Packages.BackupDirectory(installed,PathFor("diagnostic-backup.zip"),omitDiagnosticLogs:true,referenceArchive:PathFor("known-logs.zip"));
    Packages.Normalize(PathFor("diagnostic-backup.zip"),PathFor("diagnostic-backup-normalized.zip"));
    using(var saved=ZipFile.OpenRead(PathFor("diagnostic-backup-normalized.zip")))
        Check(saved.GetEntry("logs/runtime.log")==null&&saved.GetEntry("logs/packaged.log")!=null,"backup excludes permitted runtime logs but preserves known package members");
    File.AppendAllText(runtimeLog,"more diagnostic output");
    Check(Packages.MatchesDirectory(PathFor("diagnostic-backup-normalized.zip"),installed,allowDiagnosticLogs:true),"diagnostic append does not invalidate the backed-up payload");
    File.AppendAllText(packagedLog,"changed");
    Check(!Packages.MatchesDirectory(PathFor("diagnostic-backup-normalized.zip"),installed,allowDiagnosticLogs:true),"archived log still requires an exact match");
    File.Delete(packagedLog);
    File.WriteAllBytes(Path.Combine(diagnosticDir,"disguised.log"),new byte[]{0x4d,0x5a,0,0});
    Packages.BackupDirectory(installed,PathFor("binary-log-backup.zip"),omitDiagnosticLogs:true);
    using(var saved=ZipFile.OpenRead(PathFor("binary-log-backup.zip")))
        Check(saved.GetEntry("logs/disguised.log")!=null,"binary file disguised as log is never omitted from backup");
    Check(!Packages.MatchesDirectory(PathFor("backup-normalized.zip"),installed,allowDiagnosticLogs:true),"binary payload disguised as a diagnostic log is rejected");
    File.Delete(Path.Combine(diagnosticDir,"disguised.log"));
    File.WriteAllText(Path.Combine(diagnosticDir,"extra.dll"),"unexpected code");
    Check(!Packages.MatchesDirectory(PathFor("backup-normalized.zip"),installed,allowDiagnosticLogs:true),"extra executable rejected even in logs");
    Directory.Delete(diagnosticDir,true);
    File.WriteAllText(Path.Combine(installed,"unexpected.dll"),"extra code");
    Check(!Packages.MatchesDirectory(PathFor("backup-normalized.zip"),installed,allowDiagnosticLogs:true),"unexpected root executable rejects verification");
    File.Delete(Path.Combine(installed,"unexpected.dll"));
    File.WriteAllText(Path.Combine(installed,"Test.dll"),"different");
    Check(!Packages.MatchesDirectory(PathFor("backup-normalized.zip"), installed),"different same-version bytes detected");
    Reject(() => store.Put(bound with { Pending = new Pending("../bad.zip",new string('a',64),"1.0.0",valid.ID,"rollback") }), "reject invalid journal path");
    Reject(() => store.Put(bound with { Pending = new Pending(Guid.NewGuid().ToString("N")+".zip","bad","1.0.0",valid.ID,"rollback") }), "reject invalid journal digest");
    var updateBackup = new Backup(Guid.NewGuid().ToString("N")+".zip",new string('a',64),"1.0.0",DateTimeOffset.UtcNow);
    var updatePending = new Pending(Guid.NewGuid().ToString("N")+".zip",new string('b',64),"2.0.0",valid.ID,"update");
    Reject(()=>store.Put(bound with { Backup=updateBackup,Pending=updatePending }),"forward journal requires prior binding");
    Reject(()=>store.Put(bound with { Backup=updateBackup,Pending=updatePending with { Prior=new(valid.ID,"Fixture",null,"../unsafe") } }),"forward journal rejects unsafe original directory");
    Reject(()=>store.Put(bound with { Backup=updateBackup,Pending=updatePending with { Version="1.0.0",Prior=new(valid.ID,"Fixture",null,"Fixture-1.0.0") } }),"forward journal requires genuinely newer version");
    Check(!File.Exists(PathFor("bad-digest.zip")) && !File.Exists(PathFor("bad-size.zip")), "failed downloads do not leave partial files");
    int pages = 0;
    using (var client = new GitHubClient(new FakeHandler(req =>
    {
        pages++;
        Check(req.RequestUri!.Query.Contains("per_page=100"),"release history requests maximum bounded page");
        var items=Enumerable.Range(1,30).Select(i=>R("v1.0."+i,false,1,A("a.zip")))
            .Append(R("v2.0.0",false,2,A("b.zip"))).ToArray();
        return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(items))};
    })))
    {
        Check((await client.LatestAsync(source,"X64",false,default))?.Release.Tag=="v2.0.0","history compares publication dates even for older-positioned releases");
        Check((await client.LatestAsync(source with{AssetPattern="^a\\.zip$"},"X64",false,default))?.Assets.Single().Name=="a.zip","filter uses same raw history");
        Check(pages==1,"one history request across different filters");
    }
    var cacheClock=new TestClock();
    int etagCalls=0;
    using(var client=new GitHubClient(new FakeHandler(req=>
    {
        etagCalls++;
        if(etagCalls==1)return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Headers={ETag=new System.Net.Http.Headers.EntityTagHeaderValue("\"release-v1\"")},
            Content=new StringContent(JsonSerializer.Serialize(new[]{R("v1.2.3",false,3,downloadAsset)}))
        };
        Check(req.Headers.IfNoneMatch.Single().Tag=="\"release-v1\"","conditional request uses saved ETag");
        return new HttpResponseMessage(HttpStatusCode.NotModified);
    }),clock:cacheClock))
    {
        client.SetToken("github_pat_fixture_etag_123456");
        var first=await client.LatestAsync(source,"X64",false,default);
        cacheClock.Advance(TimeSpan.FromMinutes(31));
        var again=await client.LatestAsync(source,"X64",false,default);
        Check(first?.Release.Tag==again?.Release.Tag&&etagCalls==2&&client.Usage.NotModified==1,"304 reuses cached release without another response body");
    }
    int publicRequests=0;
    using(var client=new GitHubClient(new FakeHandler(req=>
    {
        publicRequests++;
        Check(req.RequestUri!.Host=="github.com"&&req.Headers.Authorization==null,"ordinary public ZIP bypasses REST API and token");
        return new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(bytes)};
    })))
    {
        client.SetToken("github_pat_fixture_public_route_123456");
        await client.DownloadAsync(source.Repo,downloadAsset with{Id=42},PathFor("public-auto-route.zip"),default);
        Check(publicRequests==1&&client.Usage.Requests==0,"public package transfer consumes no REST requests");
    }
    const string fakeToken = "github_pat_fixture_read_only_123456";
    const string anotherToken = "github_pat_fixture_other_123456";
    int privateCalls = 0, assetCalls = 0, cdnCalls = 0;
    var privateAsset = downloadAsset with { Id = 42, DownloadUrl = "https://github.com/owner/private/releases/download/v1/test.zip" };
    var privateSource = new Source("owner/private");
    using (var client = new GitHubClient(new FakeHandler(req =>
    {
        var uri = req.RequestUri!;
        if (uri.Host == "release-assets.githubusercontent.com")
        {
            cdnCalls++;
            Check(req.Headers.Authorization == null,"signed asset CDN does not receive token");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        }
        if(uri.Host=="github.com")
        {
            Check(req.Headers.Authorization==null,"private public-route probe never sends token");
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
        Check(uri.Host == "api.github.com","authenticated traffic uses GitHub API");
        if (uri.AbsolutePath == "/user")
        {
            Check(req.Headers.Authorization?.Parameter == fakeToken,"candidate token verified without changing active token");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"login\":\"fixture-user\"}") };
        }
        if (uri.AbsolutePath.EndsWith("/assets/42",StringComparison.Ordinal))
        {
            assetCalls++;
            Check(req.Headers.Authorization?.Parameter == fakeToken,"private asset API uses bearer");
            Check(req.Headers.Accept.Any(x => x.MediaType == "application/octet-stream"),"binary accept header");
            return new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://release-assets.githubusercontent.com/signed") } };
        }
        privateCalls++;
        if (req.Headers.Authorization?.Parameter != fakeToken) return new HttpResponseMessage(HttpStatusCode.NotFound);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new[]{R("v1.2.3",false,3,privateAsset)})) };
    })))
    {
        Check(await client.TestTokenAsync(fakeToken,default) == "fixture-user" && !client.HasToken,"verify candidate before saving");
        client.SetToken(fakeToken);
        Check(client.HasToken,"token enabled");
        var selected = await client.LatestAsync(privateSource,"X64",false,default);
        Check(selected?.Assets.Single().Id == 42,"private API asset ID deserializes");
        await client.LatestAsync(privateSource,"X64",false,default);
        Check(privateCalls == 1,"authenticated release cache");
        await client.DownloadAsync(privateSource.Repo,privateAsset,PathFor("private.zip"),default);
        Check(assetCalls == 1 && cdnCalls == 1 && File.ReadAllBytes(PathFor("private.zip")).SequenceEqual(bytes),"private signed download and integrity");
        await RejectAsync(() => client.DownloadAsync(privateSource.Repo,privateAsset with { Id = 0 },PathFor("no-asset-id.zip"),default),"missing API asset ID fails closed");
        client.SetToken(anotherToken);
        await RejectAsync(() => client.LatestAsync(privateSource,"X64",false,default),"changed token does not reuse private metadata");
        client.SetToken(null);
        Check(!client.HasToken,"token removed");
        await RejectAsync(() => client.LatestAsync(privateSource,"X64",false,default),"anonymous mode does not reuse private metadata");
        Reject(() => client.SetToken("bad token\nheader"),"reject malformed token");
    }
    using (var client = new GitHubClient(new FakeHandler(req =>
    {
        if(req.RequestUri!.Host=="github.com")return new HttpResponseMessage(HttpStatusCode.NotFound);
        Check(req.RequestUri.Host == "api.github.com","unexpected redirect rejected before request");
        return new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://evil.example/asset") } };
    })))
    {
        client.SetToken(fakeToken);
        await RejectAsync(() => client.DownloadAsync(privateSource.Repo,privateAsset,PathFor("private-redirect.zip"),default),"private asset redirect host allowlist");
    }
    using (var client = new GitHubClient(new FakeHandler(req =>
    {
        if(req.RequestUri!.Host=="github.com")return new HttpResponseMessage(HttpStatusCode.NotFound);
        Check(req.Headers.Authorization?.Parameter == fakeToken,"direct binary API authorization");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
    })))
    {
        client.SetToken(fakeToken);
        await client.DownloadAsync(privateSource.Repo,privateAsset,PathFor("private-direct.zip"),default);
        Check(File.ReadAllBytes(PathFor("private-direct.zip")).SequenceEqual(bytes),"API can return binary without redirect");
    }
    Check(Inventory.Candidate("https://github.com/Owner/Fork") == "owner/fork","local GitHub source candidate");
    Check(Inventory.Candidate("https://example.com/","https://github.com/owner/repo") == null,"do not override explicit non-GitHub website");
    Check(Inventory.Candidate(null,"https://github.com/owner/repo") == "owner/repo","catalog fallback when website absent");
    Check(Inventory.Candidate("https://github.com/owner/repo/releases") == null,"not a repository root");
    Check(Inventory.Annotate("Description",false) == "Description\n[Tracked by GitHub Plugin Manager]","tracked annotation");
    Check(Inventory.Annotate("Description",true) == "Description\n[Managed by GitHub Plugin Manager]","managed annotation");
    Check(Inventory.Annotate(null,false) == "[Tracked by GitHub Plugin Manager]","empty description annotation");
    Check(Inventory.Annotate("Description",false,true) == "Description\n" + Inventory.AdoptedLabel,"unverified adopted annotation");
    Check(Inventory.Annotate(null,true,true) == Inventory.ManagedLabel,"verified annotation takes precedence");
    store.SetLabels(false);
    Check(!new StateStore(storePath).ShowLabels,"label preference persists");
    var preferencesBefore=store.PortablePreferences();
    var preferencesHash=Profiles.Hash(PortableAssets.SerializePreferences(preferencesBefore));
    var sourcesBeforePreferences=store.Snapshot().ToArray();
    var preferencesAfter=new PortableAssets.ManagerPreferences(!preferencesBefore.Watch,!preferencesBefore.ShowLabels);
    Check(!store.TrySetPortablePreferences(preferencesAfter,new string('0',64))&&store.PortablePreferences()==preferencesBefore,
        "stale manager preferences cannot overwrite current state");
    Check(store.TrySetPortablePreferences(preferencesAfter,preferencesHash)&&
        new StateStore(storePath).PortablePreferences()==preferencesAfter&&store.Snapshot().SequenceEqual(sourcesBeforePreferences),
        "atomic manager preferences write preserves source records");
    store.SetPortablePreferences(preferencesBefore);
    int repoRequests = 0;
    using (var client = new GitHubClient(new FakeHandler(req =>
    {
        repoRequests++;
        Check(req.RequestUri!.AbsolutePath == "/repos/owner/fork","repository endpoint");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
            "{\"full_name\":\"Owner/Fork\",\"fork\":true,\"private\":true,\"parent\":{\"full_name\":\"Upstream/Plugin\"},\"source\":{\"full_name\":\"Root/Plugin\"}}") };
    })))
    {
        var info = await client.RepositoryAsync("owner/fork",false,default);
        Check(info.Fork && info.Private && info.Parent?.FullName == "Upstream/Plugin" && info.Root?.FullName == "Root/Plugin","fork identity from GitHub");
        await client.RepositoryAsync("owner/fork",false,default);
        Check(repoRequests == 1,"repository metadata cache");
        client.SetToken("github_pat_fixture_inventory_123456");
        await client.RepositoryAsync("owner/fork",false,default);
        Check(repoRequests == 2,"repository cache separated by credentials");
    }
    Console.WriteLine($"Passed {assertions} assertions: repository validation, release selection, ZIP safety, backup, persistence and HTTP.");
}
finally { Directory.Delete(sandbox, true); }

sealed class FakeHandler(Func<HttpRequestMessage,HttpResponseMessage> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(respond(request));
}

sealed class DelayedHeaderHandler : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
    {await Task.Delay(Timeout.InfiniteTimeSpan,cancellationToken);throw new InvalidOperationException("Unreachable");}
}

sealed class StalledDownloadStream(byte[]? data=null,TimeSpan delay=default,int stopAfter=int.MaxValue) : Stream
{
    private int index;
    public override bool CanRead=>true;
    public override bool CanSeek=>false;
    public override bool CanWrite=>false;
    public override long Length=>throw new NotSupportedException();
    public override long Position {get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
    public override int Read(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken cancellationToken=default)
    {
        if(data==null||index>=stopAfter){await Task.Delay(Timeout.InfiniteTimeSpan,cancellationToken);return 0;}
        if(index==data.Length)return 0;
        await Task.Delay(delay,cancellationToken);
        buffer.Span[0]=data[index++];
        return 1;
    }
    public override Task<int> ReadAsync(byte[] buffer,int offset,int count,CancellationToken cancellationToken)=>ReadAsync(buffer.AsMemory(offset,count),cancellationToken).AsTask();
    public override void Flush()=>throw new NotSupportedException();
    public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
    public override void SetLength(long value)=>throw new NotSupportedException();
    public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
}

sealed class TestClock : TimeProvider
{
    private DateTimeOffset now=DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow()=>now;
    public void Advance(TimeSpan by)=>now+=by;
}
