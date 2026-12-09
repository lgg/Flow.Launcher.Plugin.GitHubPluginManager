using Flow.Launcher.Plugin;
using Flow.Launcher.Plugin.GitHubPluginManager;
using GitHubPluginManager.Core;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;

var profile = Path.Combine(Path.GetTempPath(), "ghpm-host-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(Path.Combine(profile, "Plugins"));
Directory.CreateDirectory(Path.Combine(profile, "Settings"));
string repo = "owner/repo", fork = "owner/fork", id = "b69a7777-7d69-47b6-a11e-6b15aa42d9d3";
var api = DispatchProxy.Create<IPublicAPI, FakeFlow>();
var flow = (FakeFlow)(object)api;
flow.Profile = profile;
var downloads = new Dictionary<string, byte[]>();
var releases = new Dictionary<string, Release>();
ManualResetEventSlim? reviewGate = null;
TaskCompletionSource<bool>? reviewEntered = null;
int reviewRequests=0;
using var github = new GitHubClient(new FakeHttp(request =>
{
    string url = request.RequestUri!.AbsoluteUri;
    if (request.RequestUri.Host == "api.github.com")
    {
        var segments = request.RequestUri.AbsolutePath.Split('/');
        if (segments.Length == 4 && segments[1] == "repos")
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new RepositoryIdentity(segments[2]+"/"+segments[3], true, false, new RepositoryReference("upstream/plugin"),null))) };
        if (request.RequestUri.AbsolutePath == "/user")
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"login\":\"fixture-user\"}") };
        string source = segments[2] + "/" + segments[3];
        if(source=="owner/launcher-review-fixture")Interlocked.Increment(ref reviewRequests);
        if (source == "owner/launcher-review-fixture" && reviewGate != null)
        {
            reviewEntered?.TrySetResult(true);
            if (!reviewGate.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Test did not release GitHub response.");
        }
        return new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent(JsonSerializer.Serialize(new[]{releases[source]})) };
    }
    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(downloads[url]) };
}));
var ownMetadata = new PluginMetadata { ID = "a4e7fc5e-4058-4db4-b0c8-61a7b3493f25", Name = "GitHub Plugin Manager", Version = "1.0.0" };
typeof(PluginMetadata).GetProperty(nameof(PluginMetadata.PluginSettingsDirectoryPath))!.SetValue(ownMetadata, Path.Combine(profile,"Settings"));
var context = new PluginInitContext(ownMetadata, api);
var manager = new Manager(context, github);
int assertions = 0;
void Check(bool condition, string message)
{
    assertions++;
    if (!condition) throw new Exception("FAILED: " + message);
}
async Task Reject(Func<Task> work, string message)
{
    bool refused = false;
    try { await work(); }
    catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException)
    { refused = true; }
    Check(refused,message);
}
(Release Release, Asset Asset) Publish(string source, string version, string pluginId, string name = "Fixture")
{
    byte[] bytes;
    using (var buffer = new MemoryStream())
    {
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        {
            void Write(string path, string value)
            {
                using var writer = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false));
                writer.Write(value);
            }
            Write("plugin.json", JsonSerializer.Serialize(new Manifest(pluginId,name,version,"csharp","Fixture.dll","icon.png","Test","Fixture","https://github.com/"+source,"2.1.0")));
            Write("Fixture.dll", "fixture " + version + " " + source);
            Write("icon.png", "fixture");
        }
        bytes = buffer.ToArray();
    }
    string url = "https://github.com/" + source + "/releases/download/v" + version + "/plugin.zip";
    downloads[url] = bytes;
    var asset = new Asset("plugin.zip",url,bytes.Length,"sha256:"+Convert.ToHexString(SHA256.HashData(bytes)),"uploaded");
    var release = new Release("v"+version,false,false,DateTimeOffset.UtcNow,[asset]);
    releases[source] = release;
    github.Invalidate(source);
    return (release,asset);
}

try
{
    Check(manager.Require(Manager.SelfRepo).PluginId == Manager.SelfId,"self source registered without manual add");
    using (var queue = new ReviewQueue<string,int>())
    {
        var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = queue.Start("install owner/repo",_ => gate.Task);
        Check(started.Started && !started.Task.IsCompleted && ReferenceEquals(queue.Find("install owner/repo"),started.Task),
            "explicit release review returns immediately while network is pending");
        var repeated = queue.Start("install owner/repo",_ => Task.FromResult(99));
        Check(!repeated.Started && ReferenceEquals(repeated.Task,started.Task),"duplicate pending checks are coalesced");
        queue.Clear();
        Check(ReferenceEquals(queue.Find("install owner/repo"),started.Task),"pending checks survive cache invalidation for deduplication");
        gate.SetResult(42);
        Check(await started.Task == 42 && queue.Find("install owner/repo") == null,"invalidated pending work does not publish stale results");
        var fresh = queue.Start("install owner/repo",_ => Task.FromResult(44));
        Check(await fresh.Task == 44 && queue.Find("install owner/repo") is { IsCompletedSuccessfully: true },"completed check is available for review");
        queue.Clear();
        Check(queue.Find("install owner/repo") == null,"completed review invalidates after an action");
        var failed = queue.Start("update owner/repo",_ => Task.FromException<int>(new TimeoutException("GitHub timeout")));
        try { await failed.Task; } catch (TimeoutException) { }
        Check(queue.Find("update owner/repo")!.IsFaulted,"failed check remains visible for retry");
        var retry = queue.Start("update owner/repo",_ => Task.FromResult(43));
        Check(retry.Started && await retry.Task == 43,"failed checks can be retried");
    }
    var clock = new ManualReviewClock();
    using (var queue = new ReviewQueue<string,int>(clock))
    {
        var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started=queue.Start("long",_=>gate.Task);
        clock.Advance(TimeSpan.FromMinutes(6));
        gate.SetResult(1);
        Check(await started.Task==1 && queue.Find("long")!=null,"long running check retains result from completion rather than start");
        clock.Advance(TimeSpan.FromMinutes(6));
        Check(queue.Find("long")==null,"completed results expire");
    }
    using (var timedOutClient = new GitHubClient(new FakeHttp(_ => throw new TaskCanceledException())))
    {
        var timedOutManager = new Manager(context,timedOutClient);
        bool clearTimeout = false;
        try { await timedOutManager.Latest(new Source("owner/repo"),true,default); }
        catch (TimeoutException ex) { clearTimeout = ex.Message.Contains("45 seconds"); }
        Check(clearTimeout,"release deadline is reported as an actionable timeout, not an unexplained cancellation");
    }
    PluginMetadata FixtureMetadata(string fixtureId,string name,string path)
    {
        var metadata = new PluginMetadata { ID = fixtureId, Name = name, Version = "1.0.0", ExecuteFileName = "Fixture.dll", IcoPath = "icon.png" };
        typeof(PluginMetadata).GetProperty(nameof(PluginMetadata.PluginDirectory))!.SetValue(metadata,path);
        return metadata;
    }
    var localPath = Path.Combine(profile,"Plugins","classify");
    var externalPath = Path.Combine(profile,"External");
    Directory.CreateDirectory(localPath);
    Directory.CreateDirectory(externalPath);
    var localPlugin = FixtureMetadata("aabbccdd0011","Local",localPath + Path.DirectorySeparatorChar);
    var builtin = FixtureMetadata("0ECADE17459B49F587BF81DC3A125110","Built-in",externalPath);
    var external = FixtureMetadata("aabbccdd0012","External",externalPath);
    var absent = FixtureMetadata("aabbccdd0013","Absent",Path.Combine(profile,"Plugins","missing"));
    var duplicate = FixtureMetadata("aabbccdd0011","Conflict",externalPath);
    flow.AdditionalLoaded.AddRange([localPlugin,localPlugin,builtin,external,absent]);
    var classification = manager.LocalInventory();
    Check(classification.Single(x => x.Id == localPlugin.ID).Status == "Untracked","same metadata reference and trailing slash are not duplicates");
    Check(classification.Single(x => x.Id == builtin.ID).Status == "Built-in","built-in status is exclusive");
    Check(classification.Single(x => x.Id == external.ID).Status == "External","external status is exclusive");
    Check(classification.Single(x => x.Id == absent.ID).Status == "Unavailable","missing folder is not a duplicate");
    flow.AdditionalLoaded.Add(duplicate);
    var collision = manager.LocalInventory().Single(x => x.Id == localPlugin.ID);
    Check(collision.Status == "Duplicate ID" && !collision.UserPlugin && collision.Detail.Contains(localPlugin.ID),"actual duplicate ID has precise diagnostic");
    await Reject(() => Task.FromResult(manager.Installed(localPlugin.ID)),"duplicate ID also blocks mutation lookup");
    flow.AdditionalLoaded.Remove(duplicate);
    var settingsRoot=Path.Combine(profile,"Settings","Plugins","ActualAssemblyName");
    Directory.CreateDirectory(settingsRoot);
    typeof(PluginMetadata).GetProperty(nameof(PluginMetadata.PluginSettingsDirectoryPath))!.SetValue(localPlugin,settingsRoot+Path.DirectorySeparatorChar);
    File.WriteAllText(Path.Combine(settingsRoot,"Settings.json"),"{\"value\":1}");
    File.WriteAllText(Path.Combine(settingsRoot,"History.json"),"[]");
    var localProfile=new ProfilePlugin("local","Local","manual",localPlugin.ID,SettingsVersion:"1.0.0");
    var scan=await manager.DiscoverProfileSettings(localProfile,default);
    Check(scan.Directory==settingsRoot&&scan.Available==1&&scan.Blocked==1,"discovery uses actual metadata directory, not plugin name");
    var selectedSetting=scan.Files.Single(x=>x.Allowed);
    var read=await manager.ReadDiscoveredSetting(localProfile,selectedSetting,default);
    Check(read.Setting.Target=="Settings.json","discovered file can be read for export");
    File.WriteAllText(Path.Combine(settingsRoot,"Settings.json"),"{\"value\":2}");
    await Reject(()=>manager.ReadDiscoveredSetting(localProfile,selectedSetting,default),"changed settings require rescan");
    var manualRestore=localProfile with{Settings=[read.Setting],SettingsMode="settings"};
    var discoveryBundle=new LoadedProfile(new PortableProfile(1,"Discovered settings",[manualRestore]),
        new Dictionary<string,byte[]>{{read.Setting.Path,read.Bytes}},"fixture-discovery");
    string discoveryZip=Path.Combine(profile,"discovered-settings.zip");
    Profiles.Export(discoveryZip,discoveryBundle);
    var importedDiscovery=await Profiles.LoadLocalAsync(discoveryZip,default);
    Check(importedDiscovery.Files[read.Setting.Path].SequenceEqual(read.Bytes)&&
        importedDiscovery.Profile.Plugins.Single().Settings!.Single().Target=="Settings.json",
        "discovered settings round trip through portable ZIP");
    var manualPlan=await manager.PlanProfile(new PortableProfile(1,"Manual settings",[manualRestore]),default);
    Check(manualPlan.Single(x=>x.Plugin.Key=="local").Action=="Review preferences","manual installed plugin supports explicitly selected settings");
    Check((await manager.DiscoverProfileSettings(new("external","External","manual",external.ID),default)).Restricted,"external plugin settings restricted");
    typeof(PluginMetadata).GetProperty(nameof(PluginMetadata.PluginSettingsDirectoryPath))!.SetValue(external,settingsRoot);
    Check((await manager.DiscoverProfileSettings(localProfile,default)).Restricted,"shared settings directory with another ID is restricted");
    var selfEntry=new ProfilePlugin("self","Manager","github",Manager.SelfId,Manager.SelfRepo,"latest","managed");
    var selfScan=await manager.DiscoverProfileSettings(selfEntry,default);
    Check(selfScan.Available==1&&selfScan.Files.Single().IsGenerated&&selfScan.Files.Single().Target==PortableAssets.ManagerTarget,
        "manager exports only generated allowlisted preferences");
    var selfRead=await manager.ReadDiscoveredSetting(selfEntry,selfScan.Files.Single(),default);
    var selfPrefs=PortableAssets.ParsePreferences(selfRead.Bytes);
    var sourceSnapshot=manager.Store.Snapshot().ToArray();
    var changedPrefs=PortableAssets.SerializePreferences(new(!selfPrefs.Watch,!selfPrefs.ShowLabels));
    var selfSetting=selfRead.Setting with{Sha256=Profiles.Hash(changedPrefs)};
    var selfProfile=new PortableProfile(1,"Manager settings",[selfEntry with{Settings=[selfSetting],SettingsMode="custom"}]);
    var selfPlan=await manager.PlanProfile(selfProfile,default);
    var selfAction=selfPlan.Single(s=>s.Plugin.Key==selfEntry.Key);
    Check(selfAction.Action=="Review manager settings"&&selfAction.Allowed&&
        selfPlan.Where(s=>s.Plugin.Key!=selfEntry.Key).All(s=>s.Action=="Keep"&&!s.Allowed),
        "manager preferences have an explicit apply action while unrelated installed plugins are kept");
    var selfBundle=new LoadedProfile(selfProfile,new Dictionary<string,byte[]>{{selfSetting.Path,changedPrefs}},"manager-fixture");
    var driftPrefs=new PortableAssets.ManagerPreferences(!selfPrefs.Watch,selfPrefs.ShowLabels);
    manager.Store.SetPortablePreferences(driftPrefs);
    var driftResult=await manager.ApplyProfile(selfBundle,[selfAction],_=>{},default);
    Check(driftResult.Single().Status=="Review"&&manager.Store.PortablePreferences()==driftPrefs,
        "changed manager preferences require another comparison");
    manager.Store.SetPortablePreferences(selfPrefs);
    var selfResult=await manager.ApplyProfile(selfBundle,[selfAction],_=>{},default);
    Check(selfResult.Single().Status=="Applied"&&manager.Store.PortablePreferences()==new PortableAssets.ManagerPreferences(!selfPrefs.Watch,!selfPrefs.ShowLabels)&&
        manager.Store.Snapshot().SequenceEqual(sourceSnapshot),"manager preference apply does not alter source state");
    Check((await manager.PlanProfile(selfProfile,default)).Single(s=>s.Plugin.Key==selfEntry.Key).Action=="Skip","manager preferences idempotent");
    manager.Store.SetPortablePreferences(selfPrefs);
    var actualSelf=manager.ExportProfile().Plugins.Single(s=>s.Id==Manager.SelfId);
    Check(actualSelf.Source=="github"&&actualSelf.Repository==Manager.SelfRepo&&
        (await manager.DiscoverProfileSettings(actualSelf,default)).Files.Single().IsGenerated,
        "actual exported manager entry discovers its generated preferences");
    flow.AdditionalLoaded.Clear();
    await Reject(() => manager.RunChecked(() => throw new InvalidOperationException("fixture error")),"workspace receives mutation failures");
    await Reject(() => manager.Remove(Manager.SelfRepo),"self source cannot be untracked");
    var v1 = Publish(repo,"1.0.0",id);
    await manager.Add(repo);
    flow.Consent = false;
    Check(!await manager.Apply(repo,v1.Release,v1.Asset,false),"first package consent can decline");
    Check(flow.Installed.Count == 0 && manager.Require(repo).PluginId == null,"decline does not install or bind");
    flow.Consent = true;
    flow.FailInstall=true;
    await Reject(()=>manager.Apply(repo,v1.Release,v1.Asset,false),"clean install refusal");
    Check(manager.Require(repo).PluginId==null&&manager.Require(repo).Pending==null,"clean install restores original tracked source");
    flow.FailInstall=false;
    flow.PartialInstall=true;
    await Reject(()=>manager.Apply(repo,v1.Release,v1.Asset,false),"partial install refusal");
    Check(manager.Require(repo).Pending?.Kind=="install","partial installation retains journal");
    await Reject(()=>manager.Cancel(repo),"cannot cancel partial installation");
    flow.PartialInstall=false;
    var unexpectedInstall=Path.Combine(profile,"Plugins","UnexpectedFixture");
    Directory.Move(Path.Combine(profile,"Plugins","Fixture-1.0.0"),unexpectedInstall);
    await Reject(()=>manager.Cancel(repo),"cancel refuses relocated install directory with same ID");
    Directory.Delete(unexpectedInstall,true);
    var unknownFolder=Path.Combine(profile,"Plugins","Unidentified");
    Directory.CreateDirectory(unknownFolder);
    File.WriteAllText(Path.Combine(unknownFolder,"plugin.json"),"{invalid");
    await Reject(()=>manager.Cancel(repo),"cancel refuses directory of unknown identity");
    Directory.Delete(unknownFolder,true);
    manager=new Manager(context,github);
    await manager.Resume(repo);
    Check(manager.Require(repo).Pending?.AwaitingRestart==true,"initial installation journal remains until loaded verification");
    Check(manager.Require(repo).PluginId == id && flow.Modified.Contains(id),"bind after install");
    await Reject(() => manager.Apply(repo,v1.Release,v1.Asset,false),"restart gate");
    var stagedInstall=manager.Require(repo);
    manager.Store.Put(stagedInstall with {Pending=stagedInstall.Pending! with {AwaitingRestart=false}});
    flow.Restart();
    var damagedPayload=Path.Combine(manager.Installed(id)!.PluginDirectory,"Fixture.dll");
    File.AppendAllText(damagedPayload,"interrupted payload");
    await manager.ReconcileAfterStartup();
    Check(manager.Require(repo).Pending!=null&&!flow.Modified.Contains(id),"startup does not finalize or mutate an invalid loaded install");
    File.WriteAllText(damagedPayload,"fixture 1.0.0 "+repo);
    using(var startupGate=new ManualResetEventSlim(false))
    {
        flow.PluginReadGate=startupGate;
        flow.PluginReadEntered=new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? recovery=null;
        try
        {
            var invocation=Task.Factory.StartNew(()=>manager.ReconcileAfterStartup(),CancellationToken.None,
                TaskCreationOptions.None,TaskScheduler.Default);
            await flow.PluginReadEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            recovery=await invocation.WaitAsync(TimeSpan.FromSeconds(2));
            Check(!recovery.IsCompleted,"startup reconciliation returns without blocking its caller on host or package checks");
            Check(manager.Require(repo).Pending!=null,"recovery journal is retained until verification completes");
        }
        finally
        {
            startupGate.Set();
            flow.PluginReadGate=null;
            flow.PluginReadEntered=null;
            if(recovery!=null)await recovery;
        }
    }
    Check(manager.Installed(id)?.Version == "1.0.0"&&manager.Require(repo).Pending==null,"initial install finalizes after restart even without saved restart flag");
    await manager.RefreshLabelsSafe();
    var installedFixture = manager.Installed(id)!;
    Check(installedFixture.Description.EndsWith(Inventory.ManagedLabel),"verified package receives managed label");
    Check(installedFixture.Version == "1.0.0","annotation never modifies version");
    Check(!File.ReadAllText(Path.Combine(installedFixture.PluginDirectory,"plugin.json")).Contains(Inventory.ManagedLabel),"annotation does not modify manifest on disk");
    await manager.RefreshLabelsSafe();
    Check(installedFixture.Description.Split(Inventory.ManagedLabel).Length == 2,"annotation is idempotent");
    await manager.SetLabels(false);
    await manager.RefreshLabelsSafe();
    Check(installedFixture.Description == "Fixture","disable restores original description");
    await manager.SetLabels(true);
    await manager.RefreshLabelsSafe();
    Check(manager.LocalInventory().Single(x => x.Id == id).Status == "Managed","inventory distinguishes verified package");
    File.AppendAllText(Path.Combine(installedFixture.PluginDirectory,"Fixture.dll"),"external modification");
    Check(!manager.IsManaged(installedFixture,manager.Require(repo)),"cached verification cannot override changed files");
    await manager.RefreshLabelsSafe();
    Check(installedFixture.Description.EndsWith(Inventory.TrackedLabel),"modified package is not falsely marked managed");
    File.WriteAllText(Path.Combine(installedFixture.PluginDirectory,"Fixture.dll"),"fixture 1.0.0 " + repo);
    await manager.RefreshLabelsSafe();
    Check(installedFixture.Description.EndsWith(Inventory.ManagedLabel),"matching payload is verified again");
    string data = Path.Combine(profile,"Settings","fixture-data.txt");
    File.WriteAllText(data,"preserve");
    var v2 = Publish(repo,"2.0.0",id);
    var beforeUpdate=manager.Require(repo);
    flow.FailUpdate=true;
    await Reject(()=>manager.Apply(repo,v2.Release,v2.Asset,false),"clean host rejection is reported");
    Check(manager.Require(repo)==beforeUpdate && manager.Installed(id)?.Version=="1.0.0","clean failure restores the exact source binding");
    flow.FailUpdate=false;
    string activeLogs=Path.Combine(installedFixture.PluginDirectory,"logs");
    Directory.CreateDirectory(activeLogs);
    string activeLog=Path.Combine(activeLogs,"runtime.log");
    File.WriteAllText(activeLog,"first line");
    flow.PartialUpdate=true;
    await Reject(()=>manager.Apply(repo,v2.Release,v2.Asset,false),"partial host update is reported");
    var pendingUpdate=manager.Require(repo);
    Check(pendingUpdate.Backup?.AllowDiagnosticLogs==true,"new backup records its diagnostic policy");
    using(var saved=ZipFile.OpenRead(Path.Combine(manager.Archives,pendingUpdate.Backup!.FileName)))
        Check(saved.GetEntry("logs/runtime.log")==null,"live diagnostic output is not part of package backup");
    File.AppendAllText(activeLog,"second line");
    Check(pendingUpdate.Pending?.Kind=="update" && pendingUpdate.Backup!=null &&
        File.Exists(Path.Combine(manager.Archives,pendingUpdate.Pending.FileName)),"partial update retains both packages and recovery journal");
    await Reject(()=>manager.Cancel(repo),"cannot discard partial update with new files");
    flow.PartialUpdate=false;
    Directory.Delete(Path.Combine(profile,"Plugins","Fixture-2.0.0"),true);
    manager=new Manager(context,github);
    Check(manager.Require(repo).Pending?.Kind=="update","forward update journal survives restart");
    await manager.Resume(repo);
    Check(manager.Require(repo).Pending?.AwaitingRestart==true,"forward recovery waits for restart before finalizing receipt");
    Check(manager.Require(repo).Backup?.Version == "1.0.0","previous version backup");
    Check(File.Exists(Path.Combine(manager.Archives,manager.Require(repo).Backup!.FileName)),"backup ZIP exists");
    flow.KeepMarkedDirectories=true;
    flow.Restart();
    await manager.ReconcileAfterStartup();
    Check(manager.Require(repo).Pending?.AwaitingRestart==true,"failed cleanup keeps update journal even with new version loaded");
    await Reject(()=>manager.Resume(repo),"resume blocks remaining old directory");
    flow.KeepMarkedDirectories=false;
    var stagedForward=manager.Require(repo);
    manager.Store.Put(stagedForward with {Pending=stagedForward.Pending! with {AwaitingRestart=false}});
    flow.Restart();
    await manager.ReconcileAfterStartup();
    Check(manager.Require(repo).Pending==null&&manager.Require(repo).Receipt?.Version=="2.0.0","post-restart cleanup finalizes receipt");
    Check(manager.Installed(id)?.Version == "2.0.0" && File.ReadAllText(data) == "preserve","updated version and data");
    var recoveryRelease=Publish(repo,"2.5.0",id);
    flow.PartialUpdate=true;
    await Reject(()=>manager.Apply(repo,recoveryRelease.Release,recoveryRelease.Asset,false),"partial update before original recovery");
    flow.PartialUpdate=false;
    Directory.Delete(Path.Combine(profile,"Plugins","Fixture-2.5.0"),true);
    Directory.Delete(manager.Installed(id)!.PluginDirectory,true);
    flow.Installed.Remove(id);
    flow.FailInstall=true;
    await Reject(()=>manager.Recover(repo),"original recovery failure retains selected direction");
    Check(manager.Require(repo).Pending?.RestoreOriginal==true,"original intent persisted before host install");
    flow.FailInstall=false;
    manager=new Manager(context,github);
    await manager.Resume(repo);
    Check(manager.Require(repo).Pending?.RestoreOriginal==true&&flow.Modified.Contains(id),"resume stages original not forward target");
    var stagedOriginal=manager.Require(repo);
    manager.Store.Put(stagedOriginal with{Pending=stagedOriginal.Pending! with{AwaitingRestart=false}});
    flow.Restart();
    manager=new Manager(context,github);
    await manager.ReconcileAfterStartup();
    Check(manager.Require(repo).Pending==null&&manager.Installed(id)?.Version=="2.0.0","original recovery finalizes after restart");
    var malicious = Publish(repo,"3.0.0","e4e67aa6-4f97-417d-a69f-9f099a9f91e2");
    await Reject(() => manager.Apply(repo,malicious.Release,malicious.Asset,false),"pinned ID mismatch");
    Check(manager.Installed(id)?.Version == "2.0.0","pinned plugin unchanged");
    await manager.Rollback(repo);
    Check(manager.Require(repo).Pending?.Version == "1.0.0" && flow.Modified.Contains(id),"rollback journal written before restart");
    await Reject(() => manager.Resume(repo),"cannot resume before restart");
    flow.KeepMarkedDirectories=true;
    flow.Restart();
    await Reject(()=>manager.Resume(repo),"rollback refuses unloaded leftover original directory");
    await Reject(()=>manager.Recover(repo),"rollback recover refuses leftover original directory");
    flow.KeepMarkedDirectories=false;
    flow.Restart();
    // Simulate process restart: state is read from disk by a fresh Manager instance.
    manager = new Manager(context,github);
    Check(manager.Require(repo).Pending?.Kind == "rollback","rollback journal survives restart");
    await manager.Resume(repo);
    Check(manager.Require(repo).Pending?.AwaitingRestart==true,"rollback retains journal until successful load");
    flow.Restart();
    await manager.ReconcileAfterStartup();
    Check(manager.Require(repo).Pending==null,"rollback journal clears after verified load");
    Check(manager.Installed(id)?.Version == "1.0.0" && File.ReadAllText(data) == "preserve","rollback restores prior version");
    await manager.Add(fork);
    var same = Publish(fork,"1.0.0",id);
    await Reject(() => manager.Apply(fork,same.Release,same.Asset,false),"duplicate source pin refused");
    await manager.Remove(repo);
    var unboundFork=manager.Require(fork);
    Check(!await manager.Apply(fork,same.Release,same.Asset,false,notify:true,allowAdoption:false) &&
        manager.Require(fork)==unboundFork,"notification preference cannot permit adoption when policy forbids it");
    Check(!await manager.Apply(fork,same.Release,same.Asset,false,notify:false,allowAdoption:true),"same version adoption works independently of notifications");
    Check(manager.Require(fork).PluginId == id && !flow.Modified.Contains(id),"fork bound without modification");
    Check(await manager.Apply(fork,same.Release,same.Asset,true),"explicit replacement staged");
    flow.Restart();
    await manager.Resume(fork);
    flow.Restart();
    await manager.ReconcileAfterStartup();
    Check(File.ReadAllText(Path.Combine(manager.Installed(id)!.PluginDirectory,"Fixture.dll")).Contains(fork),"same-version fork bytes actually installed");
    await manager.Rollback(fork);
    Check(manager.Require(fork).Pending?.Version == "1.0.0","rollback supports same-version different payload");
    flow.Restart();
    await manager.Resume(fork);
    flow.Restart();
    await manager.ReconcileAfterStartup();
    Check(File.ReadAllText(Path.Combine(manager.Installed(id)!.PluginDirectory,"Fixture.dll")).Contains(repo),"original bytes restored");
    Check(await manager.Apply(fork,same.Release,same.Asset,true),"replacement after same-version rollback");
    flow.Restart();
    await manager.Recover(fork);
    Check(manager.Require(fork).Pending?.AwaitingRestart==true,"legacy original recovery retains journal until loaded");
    flow.Restart();
    await manager.ReconcileAfterStartup();
    Check(manager.Require(fork).Pending == null,"recovery clears pending operation");
    Check(File.ReadAllText(Path.Combine(manager.Installed(id)!.PluginDirectory,"Fixture.dll")).Contains(repo),"recover original without installing pending fork");
    flow.FailUninstall = true;
    await Reject(() => manager.Apply(fork,same.Release,same.Asset,true),"uninstall failure leaves journal");
    Check(manager.Require(fork).Pending != null,"failed uninstall retains recovery journal");
    flow.FailUninstall = false;
    await manager.Resume(fork);
    flow.Restart();
    await manager.Resume(fork);
    flow.Restart();
    await manager.ReconcileAfterStartup();
    Check(File.ReadAllText(Path.Combine(manager.Installed(id)!.PluginDirectory,"Fixture.dll")).Contains(fork),"resume retries verified original removal");
    var v3 = Publish(fork,"3.0.0",id);
    await manager.UpdateAll();
    Check(flow.Modified.Contains(id),"batch update stages newer bound package");
    flow.Restart();
    await manager.ReconcileAfterStartup();
    Check(manager.Installed(id)?.Version == "3.0.0"&&manager.Require(fork).Pending==null,"batch update loaded and finalized");
    Check(File.ReadAllText(data) == "preserve","separate data retained in all operations");
    // Simulate the manager's first installed version in Flow, then exercise its actual self-update path.
    var selfOld = Publish(Manager.SelfRepo,"1.0.0",Manager.SelfId,"GitHub Plugin Manager");
    string selfZip = Path.Combine(profile,"self-old.zip");
    File.WriteAllBytes(selfZip,downloads[selfOld.Asset.DownloadUrl]);
    Check(api.InstallPlugin(new UserPlugin { ID = Manager.SelfId, Name = "GitHub Plugin Manager", Version = "1.0.0" },selfZip),"fixture self install");
    flow.Restart();
    var selfNew = Publish(Manager.SelfRepo,"1.2.0",Manager.SelfId,"GitHub Plugin Manager");
    manager.Store.SetDownloadPolicy(new(2,15));
    var transferTime=DateTimeOffset.UtcNow;
    var activeTransfer=new Manager.PackageOperation(Manager.SelfRepo,"Downloading plugin package","test",transferTime,transferTime,new(1,100,manager.Store.Downloads));
    Check(activeTransfer.Describe(transferTime).Contains("Receiving data")&&
        activeTransfer.Describe(transferTime.AddSeconds(5)).Contains("No data 00:00:05 / 00:02:00")&&
        activeTransfer.Describe(transferTime.AddSeconds(5)).Contains("00:15:00"),
        "status distinguishes active transfer and idle time using configured limits");
    manager.Store.SetOperationPreferences(true,new(Progress:true,ReviewComplete:true,SourceChanges:true,Recovery:true));
    flow.PackageNotifications.Clear();
    await manager.UpdateSelf();
    Check(manager.Store.Downloads==new DownloadPolicy(2,15),"self-update keeps local download settings");
    Check(flow.PackageNotifications.Contains("Downloading plugin package")&&
        flow.PackageNotifications.Contains("Verifying downloaded package")&&
        flow.PackageNotifications.Contains("Validating plugin ZIP")&&
        flow.PackageNotifications.Contains("Backing up installed plugin")&&
        flow.PackageNotifications.Contains("Verifying original package")&&
        flow.PackageNotifications.Contains("Installing plugin update")&&
        flow.PackageNotifications.Contains("Verifying staged installation")&&manager.CurrentPackageOperation?.Stage=="Package staged",
        "self update exposes download, validation, backup, host installation and verification stages");
    Check(flow.Modified.Contains(Manager.SelfId),"self update prepared through host update API");
    Check(manager.Require(Manager.SelfRepo).Backup?.Version == "1.0.0","self update keeps rollback ZIP");
    flow.Restart();
    await manager.ReconcileAfterStartup();
    Check(manager.Installed(Manager.SelfId)?.Version == "1.2.0"&&manager.Require(Manager.SelfRepo).Pending==null,"self update loads newer version and finalizes");
    var previousSelf=manager.Require(Manager.SelfRepo);
    manager.Store.SetOperationPreferences(true,new(ReviewComplete:true));
    await manager.SetBackupPolicy(Manager.SelfRepo,false);
    Publish(Manager.SelfRepo,"1.3.0",Manager.SelfId,"GitHub Plugin Manager");
    flow.PackageNotifications.Clear();
    await manager.UpdateSelf();
    var pendingSelf=manager.Require(Manager.SelfRepo);
    Check(pendingSelf.Pending!=null&&pendingSelf.Backup!=null&&File.Exists(Path.Combine(manager.Archives,pendingSelf.Backup.FileName)),
        "opt-out retains necessary backup while update is pending");
    Check(!flow.PackageNotifications.Contains("Downloading plugin package")&&manager.CurrentPackageOperation?.Stage=="Package staged",
        "quiet progress suppresses toasts but preserves operation status");
    flow.Restart();
    await manager.ReconcileAfterStartup();
    var finalSelf=manager.Require(Manager.SelfRepo);
    Check(finalSelf.Pending==null&&finalSelf.Backup==null&&finalSelf.Receipt!=null&&
        File.Exists(Path.Combine(manager.Archives,finalSelf.Receipt.FileName))&&
        !File.Exists(Path.Combine(manager.Archives,pendingSelf.Backup!.FileName))&&
        !File.Exists(Path.Combine(manager.Archives,previousSelf.Receipt!.FileName)),
        "verified update removes old backups and old receipt only after finalization, preserves current receipt");
    await manager.SetBackupPolicy(Manager.SelfRepo,null);
    manager.Store.SetOperationPreferences(true,new(Progress:true,ReviewComplete:true,SourceChanges:true,Recovery:true));

    const string token = "github_pat_fixture_local_encryption_123456";
    Check(await manager.SaveToken(token,default) == "fixture-user","verify and save PAT");
    string tokenFile = Path.Combine(profile,"Settings","github-token.dpapi");
    Check(File.Exists(tokenFile) && !Encoding.UTF8.GetString(File.ReadAllBytes(tokenFile)).Contains(token),"token not stored as plaintext");
    var vault = new TokenVault(Path.Combine(profile,"Settings"));
    Check(vault.Read() == token,"DPAPI current-user round trip");
    Check(!File.ReadAllText(Path.Combine(profile,"Settings","sources.json")).Contains(token),"token not in source JSON");
    manager = new Manager(context,github);
    Check(manager.HasToken,"token loaded after restart");
    var tokenBeforePreferences=File.ReadAllBytes(tokenFile);
    var authenticatedSources=manager.Store.Snapshot().ToArray();
    var authenticatedPreferences=manager.Store.PortablePreferences();
    var authenticatedAction=(await manager.PlanProfile(selfProfile,default)).Single(s=>s.Plugin.Key==selfEntry.Key);
    Check(authenticatedAction.Action=="Review manager settings","manager preferences can be reviewed while authenticated");
    var authenticatedResult=await manager.ApplyProfile(selfBundle,[authenticatedAction],_=>{},default);
    Check(authenticatedResult.Single().Status=="Applied"&&manager.HasToken&&
        tokenBeforePreferences.SequenceEqual(File.ReadAllBytes(tokenFile))&&vault.Read()==token&&
        authenticatedSources.SequenceEqual(manager.Store.Snapshot()),
        "applying manager preferences preserves encrypted credentials and all existing source records");
    manager.Store.SetPortablePreferences(authenticatedPreferences);
    await manager.ClearToken();
    Check(!manager.HasToken && !File.Exists(tokenFile),"token removed from memory and disk");

    // WPF controls require STA. Exercise the real compiled XAML and dynamic resources.
    Exception? themeError = null;
    var sta = new Thread(() =>
    {
        try
        {
            var area = new Int32Rect(-1920,-1080,1920,1040);
            var fitted = WindowPlacement.Fit(new Int32Rect(100,-3000,2400,1600),area,true);
            Check(fitted.X >= area.X && fitted.Y >= area.Y && fitted.X+fitted.Width <= area.X+area.Width &&
                fitted.Y+fitted.Height <= area.Y+area.Height,"oversized window centered within negative monitor work area");
            var good = new Int32Rect(-1700,-900,800,600);
            Check(WindowPlacement.Fit(good,area,false).Equals(good),"preserve existing visible window position");
            var clamped = WindowPlacement.Fit(new Int32Rect(-2500,-1500,800,600),area,false);
            Check(clamped.X >= area.X && clamped.Y >= area.Y,"recover off-screen caption");
            var inventory = new InventoryPanel(manager,api);
            Check(inventory.FindName("Rows") != null && inventory.FindName("Advanced") != null &&
                inventory.FindName("UpdatesFilter") != null && inventory.FindName("TrackedFilter") != null && inventory.FindName("ManagedFilter") != null && inventory.FindName("AdoptButton") != null,"compiled inventory contains list, tracking, managed, adoption, updates and advanced controls");
            var profilesPanel=new ProfilesPanel(manager,api);
            var availableSetting=new SettingsCandidate("Settings.json",10,new string('a',64),false,null);
            var blockedSetting=new SettingsCandidate("History.json",0,null,false,"Restricted");
            var pickerScan=new SettingsScan(null,[availableSetting,blockedSetting]);
            var selectionWindow=new SettingsSelectionWindow("Fixture",pickerScan,[]);
            Check(selectionWindow.FindName("FileRows")!=null&&selectionWindow.Chosen.Length==0,"settings discovery file picker construction");
            selectionWindow.Close();
            var restoredSelectionWindow=new SettingsSelectionWindow("Fixture",pickerScan,[availableSetting,blockedSetting]);
            Check(restoredSelectionWindow.Chosen.SequenceEqual(new[]{availableSetting}),"settings picker restores only allowed selections");
            restoredSelectionWindow.Close();
            Check(profilesPanel.FindName("PlanRows")!=null&&profilesPanel.FindName("ExportRows")!=null&&profilesPanel.FindName("SavedRows")!=null&&
                profilesPanel.FindName("ExportFileDetails")!=null,"profile workspace XAML and inline settings details");
            var profileTabs=(System.Windows.Controls.TabControl)profilesPanel.FindName("Views");
            Check(profileTabs.OverridesDefaultStyle&&profileTabs.Items.Cast<System.Windows.Controls.TabItem>().All(tab=>tab.OverridesDefaultStyle),
                "profile tabs use self-contained templates instead of host icon glyphs");
            var window = new ManagerWindow(manager,api);
            Check(window.FindName("ProfilesTab")!=null&&window.FindName("ProfilesHost")!=null,"profile workspace navigation");
            Check(window.WindowStyle == WindowStyle.SingleBorderWindow && window.ResizeMode == ResizeMode.CanResize,
                "manager uses native resizable caption");
            window.Close();
            var panel = new SettingsPanel(manager,api);
            var password = (System.Windows.Controls.PasswordBox)panel.FindName("TokenInput");
            var status = (System.Windows.Controls.TextBlock)panel.FindName("AuthStatus");
            foreach (bool dark in new[] { false, true })
            {
                var foreground = dark ? System.Windows.Media.Brushes.White : System.Windows.Media.Brushes.Black;
                var background = dark ? System.Windows.Media.Brushes.Black : System.Windows.Media.Brushes.White;
                panel.Resources["Color05B"] = foreground;
                panel.Resources["Color04B"] = foreground;
                panel.Resources["Color02B"] = background;
                panel.Resources["Color14B"] = foreground;
                Check(Equals(password.Foreground,foreground) && Equals(password.Background,background),"password field tracks dynamic theme resources");
                Check(Equals(panel.Foreground,foreground) && Equals(password.CaretBrush,foreground),"theme text and caret contrast");
                Check(status.Text.Contains("Not signed in"),"settings status is visible without revealing credentials");
            }
        }
        catch (Exception ex) { themeError = ex; }
    });
    sta.SetApartmentState(ApartmentState.STA);
    sta.Start();
    sta.Join();
    if (themeError != null) throw new Exception("Settings panel theme test failed",themeError);
    // Import an existing package without modifying it.
    string importRepo = "owner/imported", importId = "e9c94c71-5259-4c5f-ae02-bc23c426b1ba";
    var importPackage = Publish(importRepo,"1.0.0",importId,"Imported");
    string importZip = Path.Combine(profile,"import.zip");
    File.WriteAllBytes(importZip,downloads[importPackage.Asset.DownloadUrl]);
    Check(api.InstallPlugin(new UserPlugin { ID = importId, Name = "Imported", Version = "1.0.0" },importZip),"fixture external install");
    flow.Restart();
    await manager.Add(importRepo);
    var bindState = manager.DescribeSource(manager.Require(importRepo),manager.LocalInventory());
    Check(bindState.Status == "Bind required" && bindState.CandidateId == importId && bindState.Detail.Contains("1.0.0"),"tracked local candidate needs binding, not installation");
    string unknownRepo = "owner/other-fork";
    await manager.Add(unknownRepo);
    var unknownState = manager.DescribeSource(manager.Require(unknownRepo),manager.LocalInventory());
    Check(unknownState.Status == "Not bound" && unknownState.Detail.Contains("Installation unknown"),"unbound fork does not claim not installed");
    var wrong = Publish(unknownRepo,"3.0.0","9f3a5cc8-bdce-4e51-95ec-f6be23ced751");
    Check(!await manager.BindExisting(unknownRepo,wrong.Release,wrong.Asset),"bind-only does not install missing plugin");
    Check(manager.Require(unknownRepo).PluginId == null && !flow.Modified.Contains(importId),"missing bind leaves store and files unchanged");
    var newerImport = Publish(importRepo,"2.0.0",importId,"Imported");
    flow.Consent = false;
    Check(!await manager.BindExisting(importRepo,newerImport.Release,newerImport.Asset,importId),"bind-only respects declined confirmation");
    flow.Consent = true;
    await Reject(() => manager.BindExisting(importRepo,newerImport.Release,newerImport.Asset,id),"candidate ID mismatch refused");
    Check(await manager.BindExisting(importRepo,newerImport.Release,newerImport.Asset,importId),"bind-only links even when release is newer");
    Check(manager.Installed(importId)!.Version == "1.0.0" && !flow.Modified.Contains(importId) &&
        manager.Require(importRepo).Receipt == null,"bind-only neither updates nor invents receipt");
    Check(manager.DescribeSource(manager.Require(importRepo),manager.LocalInventory()).Status == "Installed · Bound","bound installed state is explicit");
    // Already-bound installed version can be adopted without updating or restarting.
    flow.Consent = false;
    Check(!await manager.AdoptExisting(importRepo,newerImport.Release,newerImport.Asset,importId),"adoption requires explicit approval");
    Check(!manager.Require(importRepo).Adopted,"declined adoption leaves binding unchanged");
    flow.Consent = true;
    Check(await manager.AdoptExisting(importRepo,newerImport.Release,newerImport.Asset,importId),"newer release can adopt current build without updating");
    Check(manager.Require(importRepo).Adopted && manager.Require(importRepo).Receipt == null &&
        manager.Installed(importId)!.Version == "1.0.0" && !flow.Modified.Contains(importId),"unverified adoption is not a fabricated receipt");
    await manager.RefreshLabelsSafe();
    Check(manager.LocalInventory().Single(x => x.Id == importId).Managed &&
        manager.Installed(importId)!.Description.EndsWith(Inventory.AdoptedLabel),"adopted plugins are managed but explicitly unverified");
    // Install/Update on an equal-version matching ZIP must verify and retain it, not error.
    var matchingImport = Publish(importRepo,"1.0.0",importId,"Imported");
    Check(!await manager.Apply(importRepo,matchingImport.Release,matchingImport.Asset,false),"equal version adopts without changing files");
    Check(manager.Require(importRepo).Receipt != null && !flow.Modified.Contains(importId),"matching existing build receives verified receipt");
    await manager.RefreshLabelsSafe();
    Check(manager.Installed(importId)!.Description.EndsWith(Inventory.ManagedLabel),"exact match now verified managed");
    var previousReceipt = manager.Require(importRepo).Receipt;
    Check(!await manager.Apply(importRepo,matchingImport.Release,matchingImport.Asset,false) && manager.Require(importRepo).Receipt == previousReceipt,"repeated adoption does not replace existing verified receipt");
    var persisted = new StateStore(Path.Combine(profile,"Settings")).Find(importRepo);
    Check(persisted?.Adopted == true && persisted.Receipt != null,"adoption and receipt survive store reload");
    var alternate = Publish(unknownRepo,"2.0.0",importId,"Imported");
    await Reject(() => manager.BindExisting(unknownRepo,alternate.Release,alternate.Asset),"cannot bind plugin already linked to another repo");
    await manager.Remove(importRepo);
    Check(await manager.BindExisting(unknownRepo,alternate.Release,alternate.Asset),"different fork URL can bind by exact ZIP ID");
    Check(manager.DescribeSource(manager.Require(unknownRepo),manager.LocalInventory()).Status == "Installed · Bound","fork binding is visible");
    await manager.Add(importRepo);
    Check(manager.DescribeSource(manager.Require(importRepo),manager.LocalInventory()).Status == "Bound elsewhere","local URL bound to another repository is explicit");
    var missingState = manager.DescribeSource(manager.Require(unknownRepo),Array.Empty<InventoryRow>());
    Check(missingState.Status == "Not installed","known pinned ID absent from loaded inventory is not installed");
    await manager.Remove(unknownRepo);
    await manager.Remove(importRepo);
    var discovered = (await manager.Discover(false,default)).Single(x => x.Id == importId);
    Check(discovered.CanImport && discovered.Identity?.Fork == true,"discover fork candidate using GitHub API");
    var selection = await manager.Latest(new Source(importRepo),false,default);
    await manager.Import(discovered,selection!,selection!.Assets.Single(),false);
    Check(manager.Require(importRepo).PluginId == importId && !flow.Modified.Contains(importId),"import verifies ID without installing");
    await manager.RefreshLabelsSafe();
    Check(manager.Installed(importId)!.Description.EndsWith(Inventory.TrackedLabel),"imported existing package only tracked");
    Check(manager.Require(importRepo).Receipt == null,"no installation receipt fabricated");
    await manager.Remove(importRepo);
    await manager.RefreshLabelsSafe();
    Check(manager.Installed(importId)!.Description == "Fixture","untrack restores description");
    // Fresh profile setup: native catalog and GitHub use independent exact-ID paths.
    string nativeId="aabbccdd-profile-native",githubId="aabbccdd-profile-github";
    var native=Publish("owner/native","1.0.0",nativeId,"NativeFixture");
    var githubPackage=Publish("owner/profileplugin","1.0.0",githubId,"GitHubFixture");
    flow.Catalog.Add(new UserPlugin{ID=nativeId,Name="NativeFixture",Version="1.0.0",Website="https://github.com/owner/native",UrlSourceCode="https://github.com/owner/native",UrlDownload=native.Asset.DownloadUrl});
    flow.StoreDownloads[native.Asset.DownloadUrl]=downloads[native.Asset.DownloadUrl];
    var portableProfile=new PortableProfile(1,"Fresh setup",[
        new("native","NativeFixture","store",nativeId,Version:"latest"),
        new("github","GitHubFixture","github",githubId,"owner/profileplugin","latest","managed"),
        new("track","Track only","github",Repository:"owner/trackonly",Management:"track",Install:false)]);
    var portableBundle=new LoadedProfile(portableProfile,new Dictionary<string,byte[]>(),"fixture");
    var steps=await manager.PlanProfile(portableProfile,default);
    Check(steps.Any(s=>s.Action=="Install from Store")&&steps.Any(s=>s.Action=="Install from GitHub")&&steps.Any(s=>s.Action=="Track"),"profile plans native GitHub and track-only actions");
    var catalogEntry=flow.Catalog.Single(x=>x.ID==nativeId);
    string reviewedUrl=catalogEntry.UrlDownload;
    catalogEntry.UrlDownload=reviewedUrl+"?changed=1";
    var changedCatalog=await manager.ApplyProfile(portableBundle,steps.Where(s=>s.Plugin.Id==nativeId).ToArray(),_=>{},default);
    Check(changedCatalog.Single().Status=="Review"&&!flow.Modified.Contains(nativeId),"in-place catalog URL change requires a new profile preview");
    catalogEntry.UrlDownload=reviewedUrl;
    steps=await manager.PlanProfile(portableProfile,default);
    var outcomes=await manager.ApplyProfile(portableBundle,steps.Where(s=>s.Allowed).ToArray(),_=>{},default);
    Check(!outcomes.Any(x=>x.Status=="Failed")&&flow.Modified.Contains(nativeId)&&flow.Modified.Contains(githubId),"mixed profile stages installations");
    Check(manager.Store.Snapshot().All(s=>s.PluginId!=nativeId)&&manager.Require("owner/profileplugin").PluginId==githubId,"native Store does not create GitHub binding");
    Check(manager.NativePendingFor(nativeId)?.AwaitingRestart==true&&manager.Require("owner/profileplugin").Pending?.AwaitingRestart==true,"profile installations retain both journals");
    var invalidNativeJournal=Path.Combine(profile,"Settings","portable-profiles","native-aabbccdd-corrupt-fixture.json");
    File.WriteAllText(invalidNativeJournal,"null");
    await Reject(()=>Task.Run(()=>manager.NativePendingFor("aabbccdd-corrupt-fixture")),"null journal fails closed");
    using(var nativeLauncher=new Main(context,new Manager(context,github)))
    {
        foreach(var command in new[]{"native-resume","native-cancel","native-recover"})
        {
            var query=new Query{ActionKeyword="ghpm"};
            typeof(Query).GetProperty(nameof(Query.Search))!.SetValue(query,command);
            var rows=await nativeLauncher.QueryAsync(query,default);
            Check(rows.Any(x=>x.Title.Contains(nativeId))&&rows.Any(x=>x.Title.Contains("Invalid native journal")),
                "native command lists valid operations alongside the corrupt journal diagnostic: "+command);
        }
    }
    flow.Restart();await manager.ReconcileAfterStartup();
    Check(manager.NativePendingFor(nativeId)==null&&manager.Require("owner/profileplugin").Pending==null&&File.Exists(invalidNativeJournal),"startup verifies valid journals without deleting corrupt journals");
    File.Delete(invalidNativeJournal);
    var resumed=await manager.ResumeProfile(default);
    Check(resumed.Revision=="fixture"&&manager.ResumeSelection().Length==3,"profile journal resumes selected bundle");
    var after=await manager.PlanProfile(portableProfile,default);
    Check(after.Where(s=>s.Plugin.Key is "native" or "github" or "track").All(s=>s.Action=="Skip"),"repeated profile apply is idempotent");
    var exported=manager.ExportProfile();
    Check(exported.Plugins.Single(p=>p.Id==nativeId).Source=="store"&&exported.Plugins.Single(p=>p.Id==githubId).Source=="github","export preserves source kind");
    var native2=Publish("owner/native","2.0.0",nativeId,"NativeFixture");
    flow.Catalog.Single(x=>x.ID==nativeId).Version="2.0.0";
    flow.Catalog.Single(x=>x.ID==nativeId).UrlDownload=native2.Asset.DownloadUrl;
    flow.StoreDownloads[native2.Asset.DownloadUrl]=downloads[native2.Asset.DownloadUrl];
    var nativeProfile=new PortableProfile(1,"Native update",[new("native","NativeFixture","store",nativeId,Version:"latest")]);
    var nativeBundle=new LoadedProfile(nativeProfile,new Dictionary<string,byte[]>(),"native-test");
    var nativePlan=await manager.PlanProfile(nativeProfile,default);
    var nativeLogs=Path.Combine(manager.Installed(nativeId)!.PluginDirectory,"logs");
    Directory.CreateDirectory(nativeLogs);
    var nativeLog=Path.Combine(nativeLogs,"activity.log");
    File.WriteAllText(nativeLog,"first line");
    flow.PartialUpdate=true;
    var nativeFailure=await manager.ApplyProfile(nativeBundle,nativePlan.Where(x=>x.Allowed).ToArray(),_=>{},default);
    Check(nativeFailure.Any(x=>x.Status=="Failed")&&manager.NativePendingFor(nativeId)?.Package.Kind=="update","native partial update persists recovery journal");
    Check(manager.NativePendingFor(nativeId)?.Original?.AllowDiagnosticLogs==true,"native backup records diagnostic policy");
    File.AppendAllText(nativeLog,"second line");
    flow.PartialUpdate=false;
    await Reject(()=>manager.CancelNative(nativeId),"native cancellation blocks conflicting target");
    Directory.Delete(Path.Combine(profile,"Plugins","NativeFixture-2.0.0"),true);
    manager=new Manager(context,github);
    Check(manager.NativePendingFor(nativeId)!=null,"native recovery survives restart");
    var noInstall=nativeProfile with{Plugins=[nativeProfile.Plugins[0] with{Install=false}]};
    var pinned=nativeProfile with{Plugins=[nativeProfile.Plugins[0] with{Version="1.0.0"}]};
    Check(!(await manager.PlanProfile(noInstall,default)).Single(x=>x.Plugin.Id==nativeId).Allowed&&
        !(await manager.PlanProfile(pinned,default)).Single(x=>x.Plugin.Id==nativeId).Allowed,"native pending operations respect profile install and version restrictions");
    await manager.ResumeNative(nativeId);
    Check(manager.NativePendingFor(nativeId)?.AwaitingRestart==true&&flow.Modified.Contains(nativeId),"native resume retains journal until restart");
    flow.KeepMarkedDirectories=true;
    flow.Restart();
    await manager.ReconcileAfterStartup();
    Check(manager.NativePendingFor(nativeId)!=null,"native failed cleanup retains journal");
    flow.KeepMarkedDirectories=false;
    flow.Restart();
    await manager.ReconcileAfterStartup();
    Check(manager.NativePendingFor(nativeId)==null,"native journal finalizes after verified cleanup");
    var native3=Publish("owner/native","3.0.0",nativeId,"NativeFixture");
    flow.Catalog.Single(x=>x.ID==nativeId).Version="3.0.0";
    flow.Catalog.Single(x=>x.ID==nativeId).UrlDownload=native3.Asset.DownloadUrl;
    flow.StoreDownloads[native3.Asset.DownloadUrl]=downloads[native3.Asset.DownloadUrl];
    flow.PartialUpdate=true;
    await manager.ApplyProfile(nativeBundle,(await manager.PlanProfile(nativeProfile,default)).Where(x=>x.Allowed).ToArray(),_=>{},default);
    flow.PartialUpdate=false;
    Directory.Delete(Path.Combine(profile,"Plugins","NativeFixture-3.0.0"),true);
    Directory.Delete(manager.Installed(nativeId)!.PluginDirectory,true);
    flow.Installed.Remove(nativeId);
    flow.FailInstall=true;
    await Reject(()=>manager.RecoverNative(nativeId),"native original recovery failure retains direction");
    Check(manager.NativePendingFor(nativeId)?.RestoreOriginal==true,"native original intent saved before host call");
    Check(!(await manager.PlanProfile(nativeProfile,default)).Single(x=>x.Plugin.Id==nativeId).Allowed,"profile cannot resume original recovery as an update");
    flow.FailInstall=false;
    manager=new Manager(context,github);
    await manager.ResumeNative(nativeId);
    flow.Restart();
    await manager.ReconcileAfterStartup();
    Check(manager.NativePendingFor(nativeId)==null&&manager.Installed(nativeId)?.Version=="2.0.0","native original recovery resumes and finalizes");
    var badProfile=portableProfile with{Plugins=[new("bad","Mismatch","github","aabbccdd-wrong-plugin","owner/profileplugin","latest","managed")]};
    Check((await manager.PlanProfile(badProfile,default)).Any(s=>s.Action=="Conflict"),"profile mismatch is blocked");
    var cancelProfile=new PortableProfile(1,"Cancelled",[new("cancelled","Cancelled","github",Repository:"owner/cancelled",Management:"track",Install:false)]);
    var cancelBundle=new LoadedProfile(cancelProfile,new Dictionary<string,byte[]>(),"cancel-fixture");
    var cancelSteps=await manager.PlanProfile(cancelProfile,default);
    using(var cancelled=new CancellationTokenSource())
    {
        cancelled.Cancel();bool cancelledObserved=false;
        try{await manager.ApplyProfile(cancelBundle,cancelSteps,_=>{},cancelled.Token);}
        catch(OperationCanceledException){cancelledObserved=true;}
        Check(cancelledObserved&&manager.Store.Find("owner/cancelled")==null,"cancelled profile leaves source unchanged");
    }
    // A declined install must not leave the new source or block a separate selected action.
    var declineId="aabbccdd-profile-decline";
    Publish("owner/declinedprofile","1.0.0",declineId,"DeclinedFixture");
    var partialProfile=new PortableProfile(1,"Partial",[
        new("decline","Declined fixture","github",declineId,"owner/declinedprofile","latest","managed"),
        new("keep-going","Track another","github",Repository:"owner/keepgoing",Management:"track",Install:false)]);
    var partialBundle=new LoadedProfile(partialProfile,new Dictionary<string,byte[]>(),"partial-fixture");
    var partialSteps=await manager.PlanProfile(partialProfile,default);
    flow.Consent=false;
    try
    {
        var partialResults=await manager.ApplyProfile(partialBundle,partialSteps.Where(s=>s.Allowed).ToArray(),_=>{},default);
        Check(partialResults.Any(x=>x.Key=="decline"&&x.Status=="Review")&&manager.Store.Find("owner/declinedprofile")==null,
            "declined profile install does not retain source");
        Check(manager.Store.Find("owner/keepgoing")!=null&&partialResults.Any(x=>x.Key=="keep-going"&&x.Status=="Applied"),"profile continues after declined action");
        Check((await manager.ResumeProfile(default)).Revision=="partial-fixture","partial execution remains resumable");
    }
    finally{flow.Consent=true;}
    var selfPolicyProfile=new PortableProfile(1,"Self policy",[
        new("self","Manager","github",Repository:Manager.SelfRepo,Version:"v0.0.1",Management:"track",Install:false)]);
    var selfPolicyPlan=await manager.PlanProfile(selfPolicyProfile,default);
    Check(selfPolicyPlan.Single(s=>s.Plugin.Key=="self").Action=="Keep" &&
        manager.Require(Manager.SelfRepo).ReleaseTag==null,"profile cannot pin the manager's self-update source");
    var offlineDescription=ProfilesPanel.DescribeOfflineSelection([
        new ProfileStep(new ProfilePlugin("fixture","Fixture","builtin",id,Enabled:false,
            Settings:[new ProfileSettings("Settings.json","Settings.json",new string('a',64))]),"Review preferences","",true)]);
    Check(offlineDescription.SequenceEqual(new[]{"Fixture — Settings.json","Fixture — enabled state"}),"offline review describes selected settings and enabled state");
    manager.SaveProfileReference("Fixture","owner/profiles");
    Check(manager.SavedProfiles().Single(x=>x.Name=="Fixture").Location=="owner/profiles","saved profile persists");
    // Exercise actual launcher queries and result actions against the fake host, not only the review queue.
    using (var launcher = new Main(context,manager))
    {
        const string reviewRepo = "owner/launcher-review-fixture";
        Publish(reviewRepo,"1.0.0","9f8d7a4c-59e4-49d5-a6d1-6a38f8b4e918");
        Query LauncherQuery(string search)
        {
            var query = new Query { ActionKeyword = "ghpm" };
            typeof(Query).GetProperty(nameof(Query.Search))!.SetValue(query,search);
            return query;
        }
        var installQuery = LauncherQuery("install " + reviewRepo);
        var liveResults = new TaskCompletionSource<ResultUpdatedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        launcher.ResultsUpdated += (_,args) =>
        {
            if(args.Results.Any(result=>result.Title.Contains("plugin.zip"))) liveResults.TrySetResult(args);
        };
        var initial = await launcher.QueryAsync(installQuery,default);
        Check(initial.Single().Title.StartsWith("Track and check") && manager.Store.Find(reviewRepo) == null,
            "untracked install query immediately offers explicit tracking without modifying state");
        flow.ReviewNotification = new(TaskCreationOptions.RunContinuationsAsynchronously);
        initial.Single().Action!(null!);
        Check(await flow.ReviewNotification.Task.WaitAsync(TimeSpan.FromSeconds(10)) == "GitHub check complete",
            "explicit tracking and release lookup produce a completion notification");
        var pushed = await liveResults.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Check(ReferenceEquals(pushed.Query,installQuery) && pushed.Results.Any(result=>result.Title.Contains("plugin.zip")),
            "completed install review pushes actual results to the original launcher query without retyping");
        var reviewed = await launcher.QueryAsync(installQuery,default);
        Check(manager.Store.Find(reviewRepo) != null && reviewed.Any(result => result.Title.Contains("plugin.zip")) &&
            !flow.Installed.ContainsKey("9f8d7a4c-59e4-49d5-a6d1-6a38f8b4e918"),
            "review shows the ZIP without installing anything");
        var updateQuery = LauncherQuery("update " + reviewRepo);
        using var typing = new CancellationTokenSource();
        var update = await launcher.QueryAsync(updateQuery,typing.Token);
        Check(update.Single().Title == "Check GitHub releases","tracked update returns a check action immediately");
        flow.ReviewNotification = new(TaskCreationOptions.RunContinuationsAsynchronously);
        update.Single().Action!(null!);
        typing.Cancel();
        Check(await flow.ReviewNotification.Task.WaitAsync(TimeSpan.FromSeconds(10)) == "GitHub check complete",
            "cancelling a launcher query does not cancel an explicitly started review");
        var updated = await launcher.QueryAsync(updateQuery,default);
        Check(updated.Any(result => result.Title.Contains("plugin.zip")) && updated.Any(result => result.Title == "Check again"),
            "update review has a package choice and explicit refresh action");
        flow.ReviewNotification = null;
        var sourceQuery=LauncherQuery("source " + reviewRepo);
        liveResults=new(TaskCreationOptions.RunContinuationsAsynchronously);
        flow.ReviewNotification=new(TaskCreationOptions.RunContinuationsAsynchronously);
        (await launcher.QueryAsync(sourceQuery,default)).Single().Action!(null!);
        var sourcePush=await liveResults.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Check(ReferenceEquals(sourcePush.Query,sourceQuery)&&sourcePush.Results.Any(result=>result.Title.Contains("plugin.zip")),
            "source command updates the open launcher through IResultUpdated");
        await flow.ReviewNotification.Task.WaitAsync(TimeSpan.FromSeconds(10));
        using(var queryGate=new ManualResetEventSlim())
        using(var switched=new CancellationTokenSource())
        {
            github.Invalidate(reviewRepo);
            reviewGate=queryGate;
            reviewEntered=new(TaskCreationOptions.RunContinuationsAsynchronously);
            liveResults=new(TaskCreationOptions.RunContinuationsAsynchronously);
            flow.ReviewNotification=new(TaskCreationOptions.RunContinuationsAsynchronously);
            var activeSource=await launcher.QueryAsync(sourceQuery,switched.Token);
            activeSource.Single(x=>x.Title=="Check again").Action!(null!);
            await reviewEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            switched.Cancel();
            await launcher.QueryAsync(LauncherQuery("help"),default);
            queryGate.Set();
            Check(await flow.ReviewNotification.Task.WaitAsync(TimeSpan.FromSeconds(10))=="GitHub check complete"&&!liveResults.Task.IsCompleted,
                "completed review does not overwrite another launcher query");
            reviewGate=null;
            reviewEntered=null;
        }
        await manager.Add("owner/unrelated-review-source");
        Check((await launcher.QueryAsync(sourceQuery,default)).Any(result=>result.Title.Contains("plugin.zip")),
            "unrelated source mutation does not evict a repository review");
        var beforeSourceRevision=manager.Store.SourceRevision;
        manager.Store.SetWatch(!manager.Store.Watch);
        Check(manager.Store.SourceRevision==beforeSourceRevision &&
            (await launcher.QueryAsync(sourceQuery,default)).Any(result=>result.Title.Contains("plugin.zip")),
            "notification preferences do not invalidate repository release reviews");
        var reviewId="9f8d7a4c-59e4-49d5-a6d1-6a38f8b4e918";
        var localReviewPath=Path.Combine(profile,"Plugins","ReviewLocal");
        Directory.CreateDirectory(localReviewPath);
        var localReview=FixtureMetadata(reviewId,"Review fixture",localReviewPath);
        localReview.Website="https://github.com/"+reviewRepo;
        flow.AdditionalLoaded.Add(localReview);
        var localRefresh=await launcher.QueryAsync(sourceQuery,default);
        Check(localRefresh.Single().Title=="Refresh local results","external host metadata changes invalidate source rows independently of source policy");
        int requestCount=Volatile.Read(ref reviewRequests);
        flow.ReviewNotification=new(TaskCreationOptions.RunContinuationsAsynchronously);
        localRefresh.Single().Action!(null!);
        Check(await flow.ReviewNotification.Task.WaitAsync(TimeSpan.FromSeconds(10))=="GitHub check complete"&&
            Volatile.Read(ref reviewRequests)==requestCount,"local-only refresh reuses cached network selection");
        Check((await launcher.QueryAsync(sourceQuery,default)).Any(x=>x.Title.Contains("Bind required")),"refreshed source rows reflect external plugin");
        var otherBinding="owner/other-review-binding";
        manager.Store.Put(new Source(otherBinding,reviewId,"Other source"));
        var bindingRefresh=await launcher.QueryAsync(sourceQuery,default);
        Check(bindingRefresh.Single().Title=="Refresh local results","binding a local candidate to another source invalidates the old review");
        flow.ReviewNotification=new(TaskCreationOptions.RunContinuationsAsynchronously);
        bindingRefresh.Single().Action!(null!);
        Check(await flow.ReviewNotification.Task.WaitAsync(TimeSpan.FromSeconds(10))=="GitHub check complete"&&
            (await launcher.QueryAsync(sourceQuery,default)).Any(x=>x.Title.Contains("Bound elsewhere")),"refreshed review identifies conflicting binding");
        manager.Store.Remove(otherBinding);
        Check((await launcher.QueryAsync(sourceQuery,default)).Single().Title=="Refresh local results","removing a binding also invalidates review");
        var catalogRow=new UserPlugin{ID=reviewId,Website="https://github.com/"+reviewRepo};
        flow.Catalog.Add(catalogRow);
        Check(manager.ReviewLocalState(manager.Require(reviewRepo)).Contains(reviewRepo),"catalog candidate participates in local review identity");
        var catalogState=manager.ReviewLocalState(manager.Require(reviewRepo));
        catalogRow.Website="https://github.com/owner/different-catalog";
        Check(manager.ReviewLocalState(manager.Require(reviewRepo))!=catalogState,"catalog changes invalidate cached review identity");
        flow.Catalog.Remove(catalogRow);
        flow.AdditionalLoaded.Remove(localReview);
        Directory.Delete(localReviewPath,true);
        var beforeRevision=manager.Store.Revision;
        var beforeRepoRevision=manager.Store.RepositoryRevision(reviewRepo);
        await manager.Configure(reviewRepo,prerelease:true);
        Check(manager.Store.Revision>beforeRevision &&
            (await launcher.QueryAsync(updateQuery,default)).Single().Title=="Check GitHub releases",
            "source mutation invalidates completed launcher results even outside launcher actions");
        github.Invalidate(reviewRepo);
        using (reviewGate = new ManualResetEventSlim())
        {
            reviewEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            flow.ReviewNotification = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var checking = await launcher.QueryAsync(updateQuery,default);
            checking.Single().Action!(null!);
            await reviewEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            try { await manager.Configure(reviewRepo,prerelease:false); }
            finally { reviewGate.Set(); }
            Check(await flow.ReviewNotification.Task.WaitAsync(TimeSpan.FromSeconds(10))=="GitHub check needs refresh",
                "invalidated running check reports completion with retry rather than silence");
        }
        reviewGate=null;
        reviewEntered=null;
        Check(manager.Store.RepositoryRevision(reviewRepo)>beforeRepoRevision,"reverting a source policy does not resurrect its earlier review revision");
        flow.ReviewNotification = new(TaskCreationOptions.RunContinuationsAsynchronously);
        updated.First(result=>result.Title.Contains("plugin.zip")).Action!(null!);
        Check(await flow.ReviewNotification.Task.WaitAsync(TimeSpan.FromSeconds(10))=="GitHub check needs refresh" &&
            !flow.Installed.ContainsKey("9f8d7a4c-59e4-49d5-a6d1-6a38f8b4e918"),
            "already displayed stale result cannot install an outdated selection");
        flow.ReviewNotification=null;
        var boundSource=manager.Require("owner/profileplugin");
        var boundMetadata=manager.Installed(githubId)!;
        Check(manager.IsManaged(boundMetadata,boundSource),"bound review starts with a verified receipt");
        string boundDll=Path.Combine(boundMetadata.PluginDirectory,"Fixture.dll");
        string originalPayload=File.ReadAllText(boundDll);
        string initialInput=manager.ReviewLocalState(boundSource);
        string initialPresentation=manager.ReviewLocalState(boundSource,includePresentation:true);
        File.AppendAllText(boundDll,"modified since last verification");
        var boundQuery=LauncherQuery("source "+boundSource.Repo);
        flow.ReviewNotification=new(TaskCreationOptions.RunContinuationsAsynchronously);
        (await launcher.QueryAsync(boundQuery,default)).Single().Action!(null!);
        Check(await flow.ReviewNotification.Task.WaitAsync(TimeSpan.FromSeconds(10))=="GitHub check complete",
            "review that discovers changed package bytes completes instead of invalidating itself");
        Check(manager.ReviewLocalState(boundSource)==initialInput&&
            manager.ReviewLocalState(boundSource,includePresentation:true)!=initialPresentation&&
            (await launcher.QueryAsync(boundQuery,default)).Any(x=>x.Title.Contains("Installed · Bound")),
            "derived verification status is published without changing the review input key");
        File.WriteAllText(boundDll,originalPayload);
        Check(manager.IsManaged(boundMetadata,boundSource),"full verification detects repaired payload");
        var repairedReview=await launcher.QueryAsync(boundQuery,default);
        Check(repairedReview.Single().Title=="Refresh local results","later presentation change invalidates completed rows");
        flow.ReviewNotification=new(TaskCreationOptions.RunContinuationsAsynchronously);
        repairedReview.Single().Action!(null!);
        Check(await flow.ReviewNotification.Task.WaitAsync(TimeSpan.FromSeconds(10))=="GitHub check complete"&&
            (await launcher.QueryAsync(boundQuery,default)).Any(x=>x.Title.Contains("Installed · Managed")),
            "local-only refresh publishes repaired verification status");
        flow.ReviewNotification=null;
        var labelSemaphore=(SemaphoreSlim)typeof(Manager).GetField("labelGate",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(manager)!;
        await labelSemaphore.WaitAsync();
        try
        {
            int catalogReads=flow.CatalogReads,pluginReads=flow.PluginReads;
            var policies=await launcher.QueryAsync(LauncherQuery("version"),default).WaitAsync(TimeSpan.FromSeconds(3));
            Check(policies.Any(x=>x.SubTitle.Contains(reviewRepo))&&flow.CatalogReads==catalogReads&&flow.PluginReads==pluginReads,"version picker reads only tracked sources, no host inventory");
            var policy=await launcher.QueryAsync(LauncherQuery("version "+reviewRepo+" latest"),default).WaitAsync(TimeSpan.FromSeconds(3));
            Check(policy.Single().Title=="Save release policy","version policy action available during label scan");
            await manager.Run(()=>manager.Configure(reviewRepo,releaseTag:null,changeTag:true),refreshLabels:false).WaitAsync(TimeSpan.FromSeconds(3));
            await manager.TrackForReview("owner/independent-tracking").WaitAsync(TimeSpan.FromSeconds(3));
            Check(manager.Store.Find("owner/independent-tracking")!=null,"tracking new repository does not wait for label verification");
            using(var catalogGate=new ManualResetEventSlim(false))
            using(var cancelled=new CancellationTokenSource())
            {
                flow.CatalogReadGate=catalogGate;
                flow.CatalogReadEntered=new(TaskCreationOptions.RunContinuationsAsynchronously);
                int initialCatalogReads=flow.CatalogReads,initialPluginReads=flow.PluginReads;
                // The old query and the newer filters must share the same in-flight metadata read.
                var oldQuery=launcher.QueryAsync(LauncherQuery("list"),cancelled.Token);
                try
                {
                    await flow.CatalogReadEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    var installedQuery=launcher.QueryAsync(LauncherQuery("installed"),default);
                    var filteredQuery=launcher.QueryAsync(LauncherQuery("list "+boundSource.Repo),default);
                    cancelled.Cancel();
                    Check((await oldQuery.WaitAsync(TimeSpan.FromSeconds(3))).Count==0,
                        "obsolete inventory query cancels independently of the shared scan");
                    Check(flow.CatalogReads==initialCatalogReads+1,"overlapping inventory queries reuse one catalog read");
                    catalogGate.Set();
                    var installedRows=await installedQuery.WaitAsync(TimeSpan.FromSeconds(5));
                    var filteredRows=await filteredQuery.WaitAsync(TimeSpan.FromSeconds(5));
                    Check(installedRows.Any(x=>x.Title==boundMetadata.Name)&&filteredRows.Any(x=>x.SubTitle.Contains(boundSource.Repo)),
                        "independent filters use the shared inventory without waiting for label verification");
                    Check(flow.PluginReads==initialPluginReads+1&&flow.CatalogReads==initialCatalogReads+1,
                        "one metadata pass serves concurrent installed and source lists");
                }
                finally
                {
                    catalogGate.Set();
                    flow.CatalogReadGate=null;
                    flow.CatalogReadEntered=null;
                }
            }
            // Browsing must not open the saved ZIP even when the file is temporarily locked.
            using(var locked=new FileStream(Path.Combine(manager.Archives,boundSource.Receipt!.FileName),FileMode.Open,FileAccess.Read,FileShare.None))
            {
                var browsed=await manager.BrowseInventoryAsync().WaitAsync(TimeSpan.FromSeconds(5));
                Check(browsed.Single(x=>x.Id==githubId).Status=="Managed","metadata browsing retains the last verified status without reopening its ZIP");
                var listed=await launcher.QueryAsync(LauncherQuery("list "+boundSource.Repo),default).WaitAsync(TimeSpan.FromSeconds(5));
                Check(listed.Any(x=>x.Title.Contains("Installed · Managed")),"source list does not rehash locked release archives");
            }
            Check(manager.IsManaged(boundMetadata,boundSource),"strict verification remains available after metadata browsing");
        }
        finally { labelSemaphore.Release(); }
    }
    Console.WriteLine($"Passed {assertions} manager/host-contract assertions.");
}
finally { Directory.Delete(profile,true); }

// The fake exercises the real manager against the actual Flow API types without launching the GUI.
public class FakeFlow : DispatchProxy
{
    public string Profile = "";
    public bool Consent = true;
    public bool FailUninstall;
    public bool FailUpdate;
    public bool FailInstall;
    public bool PartialInstall;
    public bool PartialUpdate;
    public TaskCompletionSource<string>? ReviewNotification;
    public List<UserPlugin> Catalog { get; } = [];
    public int CatalogReads;
    public int PluginReads;
    public System.Collections.Concurrent.ConcurrentQueue<string> PackageNotifications {get;}=new();
    public ManualResetEventSlim? PluginReadGate;
    public TaskCompletionSource<bool>? PluginReadEntered;
    public ManualResetEventSlim? CatalogReadGate;
    public TaskCompletionSource<bool>? CatalogReadEntered;
    public Dictionary<string,byte[]> StoreDownloads {get;}=new(StringComparer.Ordinal);
    public List<PluginMetadata> AdditionalLoaded { get; } = [];
    public Dictionary<string,PluginMetadata> Installed { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Modified { get; } = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,PluginMetadata?> pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> markedDirectories=new(StringComparer.OrdinalIgnoreCase);
    public bool KeepMarkedDirectories;
    private void MarkForRemoval(string directory)
    {
        File.WriteAllText(Path.Combine(directory,"NeedDelete.txt"),"");
        markedDirectories.Add(directory);
    }
    public void Restart()
    {
        if(!KeepMarkedDirectories)
        {
            foreach(var directory in markedDirectories)if(Directory.Exists(directory))Directory.Delete(directory,true);
            markedDirectories.Clear();
        }
        foreach (var item in pending)
        {
            if (item.Value == null) Installed.Remove(item.Key);
            else Installed[item.Key] = item.Value;
        }
        pending.Clear();
        Modified.Clear();
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        args ??= [];
        switch (method!.Name)
        {
            case "GetDataDirectory": return Profile;
            case "GetPluginManifest":
                Interlocked.Increment(ref CatalogReads);
                CatalogReadEntered?.TrySetResult(true);
                if(CatalogReadGate is { } catalogGate&&!catalogGate.Wait(TimeSpan.FromSeconds(10)))
                    throw new TimeoutException("Test catalog gate was not released.");
                return Catalog.ToArray();
            case "UpdatePluginManifestAsync": return Task.FromResult(true);
            case "HttpGetStreamAsync": return Task.FromResult<Stream>(new MemoryStream(StoreDownloads[(string)args[0]!]));
            case "AddActionKeyword":
                var added=Installed[(string)args[0]!];added.ActionKeywords??=[];added.ActionKeywords.Add((string)args[1]!);return null;
            case "RemoveActionKeyword":
                var removed=Installed[(string)args[0]!];removed.ActionKeywords?.Remove((string)args[1]!);return null;
            case "GetAllPlugins":
                Interlocked.Increment(ref PluginReads);
                PluginReadEntered?.TrySetResult(true);
                if(PluginReadGate is { } pluginGate && !pluginGate.Wait(TimeSpan.FromSeconds(10)))
                    throw new TimeoutException("Test plugin read gate was not released.");
                return Installed.Values.Concat(AdditionalLoaded).Select(m =>
                {
                    var pair = new PluginPair();
                    typeof(PluginPair).GetProperty(nameof(PluginPair.Metadata))!.SetValue(pair,m);
                    return pair;
                }).ToList();
            case "PluginModified": return Modified.Contains((string)args[0]!);
            case "ShowMsgBox": return Consent ? MessageBoxResult.Yes : MessageBoxResult.No;
            case "InstallPlugin":
                if(FailInstall)return false;
                if(PartialInstall)
                {
                    var partial=(UserPlugin)args[0]!;
                    ZipFile.ExtractToDirectory((string)args[1]!,Path.Combine(Profile,"Plugins",partial.Name+"-"+partial.Version));
                    return false;
                }
                return Install((UserPlugin)args[0]!, (string)args[1]!);
            case "UpdatePluginAsync":
                var old = (PluginMetadata)args[0]!;
                var plugin = (UserPlugin)args[1]!;
                if (FailUpdate) return Task.FromResult(false);
                if (PartialUpdate)
                {
                    ZipFile.ExtractToDirectory((string)args[2]!,Path.Combine(Profile,"Plugins",plugin.Name+"-"+plugin.Version));
                    return Task.FromResult(false);
                }
                if (Modified.Contains(old.ID) || Versions.Parse(plugin.Version)! <= Versions.Parse(old.Version)!) return Task.FromResult(false);
                bool ok = Install(plugin,(string)args[2]!,true);
                if (ok) MarkForRemoval(old.PluginDirectory);
                return Task.FromResult(ok);
            case "UninstallPluginAsync":
                var existing = (PluginMetadata)args[0]!;
                if ((bool)args[1]!) throw new InvalidOperationException("Manager must not remove settings.");
                if (FailUninstall || Modified.Contains(existing.ID)) return Task.FromResult(false);
                MarkForRemoval(existing.PluginDirectory);
                Modified.Add(existing.ID);
                pending[existing.ID] = null;
                return Task.FromResult(true);
            case "ShowMsgWithButton":
                if (args[0] is string title && (title is "GitHub check complete" or "GitHub check failed" or "GitHub check needs refresh" or "GitHub source could not be tracked"))
                    ReviewNotification?.TrySetResult(title);
                return null;
            case "ShowMsg":
                if(args[0] is string messageTitle)PackageNotifications.Enqueue(messageTitle);
                return null;
            case "ShowMsgError":
            case "LogInfo":
            case "LogWarn":
            case "LogError":
            case "SaveAppAllSettings":
                return null;
            case "RestartApp": Restart(); return null;
            default: throw new NotSupportedException(method.Name);
        }
    }

    private bool Install(UserPlugin plugin,string path,bool update = false)
    {
        if (Modified.Contains(plugin.ID) || (!update && Installed.ContainsKey(plugin.ID))) return false;
        string folder = Path.Combine(Profile,"Plugins",plugin.Name+"-"+plugin.Version);
        ZipFile.ExtractToDirectory(path,folder);
        var metadata = JsonSerializer.Deserialize<PluginMetadata>(File.ReadAllText(Path.Combine(folder,"plugin.json")))!;
        typeof(PluginMetadata).GetProperty(nameof(PluginMetadata.PluginDirectory))!.SetValue(metadata,folder);
        Modified.Add(plugin.ID);
        pending[plugin.ID] = metadata;
        return true;
    }
}
sealed class FakeHttp(Func<HttpRequestMessage,HttpResponseMessage> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken) =>
        Task.FromResult(respond(request));
}

sealed class ManualReviewClock : TimeProvider
{
    private long ticks = DateTimeOffset.UtcNow.UtcTicks;
    public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref ticks),TimeSpan.Zero);
    internal void Advance(TimeSpan by) => Interlocked.Add(ref ticks,by.Ticks);
}
