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
using var github = new GitHubClient(new FakeHttp(request =>
{
    string url = request.RequestUri!.AbsoluteUri;
    if (request.RequestUri.Host == "api.github.com")
    {
        string name = request.RequestUri.AbsolutePath.Split('/')[3];
        return new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent(JsonSerializer.Serialize(new[]{releases["owner/" + name]})) };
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
    var v1 = Publish(repo,"1.0.0",id);
    await manager.Add(repo);
    flow.Consent = false;
    Check(!await manager.Apply(repo,v1.Release,v1.Asset,false),"first package consent can decline");
    Check(flow.Installed.Count == 0 && manager.Require(repo).PluginId == null,"decline does not install or bind");
    flow.Consent = true;
    Check(await manager.Apply(repo,v1.Release,v1.Asset,false),"install");
    Check(manager.Require(repo).PluginId == id && flow.Modified.Contains(id),"bind after install");
    await Reject(() => manager.Apply(repo,v1.Release,v1.Asset,false),"restart gate");
    flow.Restart();
    Check(manager.Installed(id)?.Version == "1.0.0","loaded version after restart");
    string data = Path.Combine(profile,"Settings","fixture-data.txt");
    File.WriteAllText(data,"preserve");
    var v2 = Publish(repo,"2.0.0",id);
    Check(await manager.Apply(repo,v2.Release,v2.Asset,false),"forward update");
    Check(manager.Require(repo).Backup?.Version == "1.0.0","previous version backup");
    Check(File.Exists(Path.Combine(manager.Archives,manager.Require(repo).Backup!.FileName)),"backup ZIP exists");
    flow.Restart();
    Check(manager.Installed(id)?.Version == "2.0.0" && File.ReadAllText(data) == "preserve","updated version and data");
    var malicious = Publish(repo,"3.0.0","e4e67aa6-4f97-417d-a69f-9f099a9f91e2");
    await Reject(() => manager.Apply(repo,malicious.Release,malicious.Asset,false),"pinned ID mismatch");
    Check(manager.Installed(id)?.Version == "2.0.0","pinned plugin unchanged");
    await manager.Rollback(repo);
    Check(manager.Require(repo).Pending?.Version == "1.0.0" && flow.Modified.Contains(id),"rollback journal written before restart");
    await Reject(() => manager.Resume(repo),"cannot resume before restart");
    flow.Restart();
    // Simulate process restart: state is read from disk by a fresh Manager instance.
    manager = new Manager(context,github);
    Check(manager.Require(repo).Pending?.Kind == "rollback","rollback journal survives restart");
    await manager.Resume(repo);
    Check(manager.Require(repo).Pending == null,"journal clears only after successful install");
    flow.Restart();
    Check(manager.Installed(id)?.Version == "1.0.0" && File.ReadAllText(data) == "preserve","rollback restores prior version");
    await manager.Add(fork);
    var same = Publish(fork,"1.0.0",id);
    await Reject(() => manager.Apply(fork,same.Release,same.Asset,false),"duplicate source pin refused");
    await manager.Remove(repo);
    Check(!await manager.Apply(fork,same.Release,same.Asset,false),"same version binding does not replace");
    Check(manager.Require(fork).PluginId == id && !flow.Modified.Contains(id),"fork bound without modification");
    Check(await manager.Apply(fork,same.Release,same.Asset,true),"explicit replacement staged");
    flow.Restart();
    await manager.Resume(fork);
    flow.Restart();
    Check(File.ReadAllText(Path.Combine(manager.Installed(id)!.PluginDirectory,"Fixture.dll")).Contains(fork),"same-version fork bytes actually installed");
    await manager.Rollback(fork);
    Check(manager.Require(fork).Pending?.Version == "1.0.0","rollback supports same-version different payload");
    flow.Restart();
    await manager.Resume(fork);
    flow.Restart();
    Check(File.ReadAllText(Path.Combine(manager.Installed(id)!.PluginDirectory,"Fixture.dll")).Contains(repo),"original bytes restored");
    Check(await manager.Apply(fork,same.Release,same.Asset,true),"replacement after same-version rollback");
    flow.Restart();
    await manager.Recover(fork);
    flow.Restart();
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
    Check(File.ReadAllText(Path.Combine(manager.Installed(id)!.PluginDirectory,"Fixture.dll")).Contains(fork),"resume retries verified original removal");
    var v3 = Publish(fork,"3.0.0",id);
    await manager.UpdateAll();
    Check(flow.Modified.Contains(id),"batch update stages newer bound package");
    flow.Restart();
    Check(manager.Installed(id)?.Version == "3.0.0","batch update loaded");
    Check(File.ReadAllText(data) == "preserve","separate data retained in all operations");
    Console.WriteLine($"Passed {assertions} manager/host-contract assertions.");
}
finally { Directory.Delete(profile,true); }

// The fake exercises the real manager against the actual Flow API types without launching the GUI.
public class FakeFlow : DispatchProxy
{
    public string Profile = "";
    public bool Consent = true;
    public bool FailUninstall;
    public Dictionary<string,PluginMetadata> Installed { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Modified { get; } = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,PluginMetadata?> pending = new(StringComparer.OrdinalIgnoreCase);
    public void Restart()
    {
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
            case "GetAllPlugins":
                return Installed.Values.Select(m =>
                {
                    var pair = new PluginPair();
                    typeof(PluginPair).GetProperty(nameof(PluginPair.Metadata))!.SetValue(pair,m);
                    return pair;
                }).ToList();
            case "PluginModified": return Modified.Contains((string)args[0]!);
            case "ShowMsgBox": return Consent ? MessageBoxResult.Yes : MessageBoxResult.No;
            case "InstallPlugin": return Install((UserPlugin)args[0]!, (string)args[1]!);
            case "UpdatePluginAsync":
                var old = (PluginMetadata)args[0]!;
                var plugin = (UserPlugin)args[1]!;
                if (Modified.Contains(old.ID) || Versions.Parse(plugin.Version)! <= Versions.Parse(old.Version)!) return Task.FromResult(false);
                bool ok = Install(plugin,(string)args[2]!,true);
                if (ok) Directory.Delete(old.PluginDirectory,true);
                return Task.FromResult(ok);
            case "UninstallPluginAsync":
                var existing = (PluginMetadata)args[0]!;
                if ((bool)args[1]!) throw new InvalidOperationException("Manager must not remove settings.");
                if (FailUninstall || Modified.Contains(existing.ID)) return Task.FromResult(false);
                Directory.Delete(existing.PluginDirectory,true);
                Modified.Add(existing.ID);
                pending[existing.ID] = null;
                return Task.FromResult(true);
            case "ShowMsg":
            case "ShowMsgError":
            case "ShowMsgWithButton":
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
