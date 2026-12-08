using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace GitHubPluginManager.Core;

public sealed class GitHubClient : IDisposable
{
    private readonly HttpClient http;
    private sealed record Credentials(string? Token, long Generation);
    private Credentials credentials = new(null, 0);
    public bool HasToken => Volatile.Read(ref credentials).Token != null;

    public static string ValidateToken(string token)
    {
        token = token.Trim();
        if (token.Length is < 16 or > 1024 || token.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
            throw new FormatException("Enter a GitHub personal access token without spaces.");
        return token;
    }

    public void SetToken(string? token)
    {
        if (token != null) token = ValidateToken(token);
        Credentials previous;
        do { previous = Volatile.Read(ref credentials); }
        while (!ReferenceEquals(Interlocked.CompareExchange(ref credentials,new Credentials(token,previous.Generation + 1),previous),previous));
        cache.Clear();
        repositoryCache.Clear();
    }

    public async Task<string> TestTokenAsync(string token, CancellationToken cancellationToken)
    {
        token = ValidateToken(token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await GetAsync(new Uri("https://api.github.com/user"), false, token, timeout.Token);
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var buffer = new MemoryStream();
        await CopyBoundedAsync(stream, buffer, 1024 * 1024, timeout.Token);
        buffer.Position = 0;
        using var document = await JsonDocument.ParseAsync(buffer, cancellationToken: timeout.Token);
        return document.RootElement.TryGetProperty("login", out var login) && login.GetString() is { Length: > 0 } name
            ? name : throw new InvalidDataException("GitHub did not return an authenticated account.");
    }
    private readonly ConcurrentDictionary<(string Repo, long Generation), (DateTimeOffset At, RepositoryIdentity Value)> repositoryCache = new();

    public async Task<RepositoryIdentity> RepositoryAsync(string repo, bool refresh, CancellationToken token)
    {
        repo = Repositories.Parse(repo);
        token.ThrowIfCancellationRequested();
        var auth = Volatile.Read(ref credentials);
        var key = (repo, auth.Generation);
        if (!refresh && repositoryCache.TryGetValue(key, out var cached) &&
            DateTimeOffset.UtcNow - cached.At < TimeSpan.FromMinutes(15)) return cached.Value;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await GetAsync(new Uri("https://api.github.com/repos/" + repo), false, auth.Token, timeout.Token);
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var buffer = new MemoryStream();
        await CopyBoundedAsync(stream, buffer, 2 * 1024 * 1024, timeout.Token);
        buffer.Position = 0;
        var info = await JsonSerializer.DeserializeAsync<RepositoryIdentity>(buffer, cancellationToken: timeout.Token)
            ?? throw new InvalidDataException("Invalid GitHub repository metadata.");
        if (Repositories.Parse(info.FullName) != repo)
            throw new InvalidDataException("Repository was renamed or redirected. Confirm its current URL before tracking.");
        if (Volatile.Read(ref credentials) != auth) throw new InvalidOperationException("GitHub authorization changed. Scan again.");
        repositoryCache[key] = (DateTimeOffset.UtcNow, info);
        return info;
    }

    private readonly ConcurrentDictionary<(string Repo, bool Prerelease, string Pattern, string Architecture, long Generation), (DateTimeOffset At, Selection? Value)> cache = new();
    public GitHubClient(HttpMessageHandler? handler = null)
    {
        http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Flow-GitHubPluginManager/1.4");
    }

    public async Task<Selection?> LatestAsync(Source source, string architecture, bool refresh, CancellationToken token)
    {
        if(source.ReleaseTag!=null)return await TaggedAsync(source,source.ReleaseTag,architecture,token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        token = timeout.Token;
        token.ThrowIfCancellationRequested();
        var auth = Volatile.Read(ref credentials);
        var key = (source.Repo, source.Prerelease, source.AssetPattern ?? "", architecture, auth.Generation);
        if (!refresh && cache.TryGetValue(key, out var entry) &&
            DateTimeOffset.UtcNow - entry.At < TimeSpan.FromMinutes(5))
            return entry.Value;
        var all = new List<Release>();
        // Fetch a bounded release history; do not silently mistake an HTTP failure for no releases.
        for (int page = 1; page <= 3; page++)
        {
            var url = new Uri($"https://api.github.com/repos/{Repositories.Parse(source.Repo)}/releases?per_page=30&page={page}");
            using var response = await GetAsync(url, false, auth.Token, token);
            await using var stream = await response.Content.ReadAsStreamAsync(token);
            using var buffer = new MemoryStream();
            await CopyBoundedAsync(stream, buffer, 8L * 1024 * 1024, token);
            buffer.Position = 0;
            var releases = await JsonSerializer.DeserializeAsync<List<Release>>(buffer, cancellationToken: token)
                ?? throw new InvalidDataException("GitHub returned an invalid release list.");
            all.AddRange(releases);
            if (releases.Count < 30) break;
        }
        var result = Releases.Select(all, source, architecture);
        if (Volatile.Read(ref credentials) != auth) throw new InvalidOperationException("GitHub authorization changed. Check releases again.");
        cache[key] = (DateTimeOffset.UtcNow, result);
        return result;
    }

    public async Task<LoadedProfile> LoadProfileAsync(ProfileReference reference,CancellationToken token)
    {
        var auth = Volatile.Read(ref credentials);
        async Task<byte[]> Read(Uri uri,int limit,CancellationToken ct)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            using var response = await GetAsync(uri,false,auth.Token,timeout.Token);
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            var bytes = await Profiles.ReadBoundedAsync(stream,limit,timeout.Token);
            if (Volatile.Read(ref credentials) != auth) throw new InvalidOperationException("GitHub authorization changed.");
            return bytes;
        }
        var repo = Repositories.Parse(reference.Repository);
        string gitRef = reference.Ref ?? "";
        if (gitRef.Length == 0)
        {
            using var metadata = JsonDocument.Parse(await Read(new Uri("https://api.github.com/repos/"+repo),Profiles.MaxJson,token));
            if (Repositories.Parse(metadata.RootElement.GetProperty("full_name").GetString()!) != repo)
                throw new InvalidDataException("Repository was renamed.");
            gitRef = metadata.RootElement.GetProperty("default_branch").GetString() ?? throw new InvalidDataException("Missing default branch.");
        }
        async Task<string> ResolveCommit(string value)
        {
            using var commit=JsonDocument.Parse(await Read(new Uri("https://api.github.com/repos/"+repo+"/commits/"+Uri.EscapeDataString(value)),Profiles.MaxFile,token));
            return commit.RootElement.GetProperty("sha").GetString()??"";
        }
        string sha="", rootPath=reference.Path;
        if(reference.BlobTail is {Length:>2} tail)
        {
            // GitHub blob URLs do not delimit refs containing slashes. Try longest valid ref first.
            for(int count=Math.Min(tail.Length-1,8);count>=1;count--)
            {
                string candidate=string.Join('/',tail.Take(count));
                try
                {
                    sha=await ResolveCommit(candidate);
                    rootPath=Profiles.Relative(string.Join('/',tail.Skip(count)));
                    break;
                }
                catch(HttpRequestException ex) when(ex.StatusCode==HttpStatusCode.NotFound) {}
            }
            if(sha.Length==0)throw new InvalidDataException("Unable to resolve blob URL. Use owner/repo@ref:path.");
        }
        else sha=await ResolveCommit(gitRef);
        if (sha.Length != 40 || !sha.All(Uri.IsHexDigit)) throw new InvalidDataException("Invalid commit SHA.");
        return await Profiles.LoadAsync(rootPath,async (path,ct) =>
        {
            string encoded = string.Join('/',Profiles.Relative(path).Split('/').Select(Uri.EscapeDataString));
            var url = new Uri("https://api.github.com/repos/"+repo+"/contents/"+encoded+"?ref="+sha);
            using var content = JsonDocument.Parse(await Read(url,4*1024*1024,ct));
            var root = content.RootElement;
            if (root.GetProperty("type").GetString() != "file" || root.GetProperty("encoding").GetString() != "base64")
                throw new InvalidDataException("Profile member is not a regular GitHub content file.");
            if (root.GetProperty("size").GetInt64() > Profiles.MaxFile) throw new InvalidDataException("Profile member too large.");
            var data = Convert.FromBase64String(root.GetProperty("content").GetString() ?? "");
            if (data.Length > Profiles.MaxFile || data.Length != root.GetProperty("size").GetInt64())
                throw new InvalidDataException("GitHub profile member size mismatch.");
            return data;
        },repo+"@"+sha,token);
    }

    public async Task<Selection?> TaggedAsync(Source source,string tag,string architecture,CancellationToken token)
    {
        if(!Releases.ValidTag(tag))throw new FormatException("Invalid release tag.");
        var auth = Volatile.Read(ref credentials);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        using var response = await GetAsync(new Uri("https://api.github.com/repos/"+Repositories.Parse(source.Repo)+"/releases/tags/"+Uri.EscapeDataString(tag)),false,auth.Token,timeout.Token);
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        var data = await Profiles.ReadBoundedAsync(stream,8*1024*1024,timeout.Token);
        var release = JsonSerializer.Deserialize<Release>(data) ?? throw new InvalidDataException("Invalid release.");
        if (release.Tag != tag || Volatile.Read(ref credentials) != auth) throw new InvalidDataException("Release or authorization changed.");
        return Releases.Select([release],source,architecture);
    }

    public void Invalidate(string repo)
    {
        repo = Repositories.Parse(repo);
        foreach (var key in cache.Keys.Where(k => k.Repo == repo)) cache.TryRemove(key, out _);
        foreach (var key in repositoryCache.Keys.Where(k => k.Repo == repo)) repositoryCache.TryRemove(key, out _);
    }

    public async Task DownloadAsync(string repo, Asset asset, string destination, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        token = timeout.Token;
        if (!Uri.TryCreate(asset.DownloadUrl, UriKind.Absolute, out var url) ||
            url.Scheme != "https" || url.Host != "github.com" ||
            !url.AbsolutePath.StartsWith("/" + Repositories.Parse(repo) + "/releases/download/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Asset URL does not belong to the tracked GitHub repository.");
        if (asset.Size <= 0 || asset.Size > Releases.MaxArchiveBytes) throw new InvalidDataException("Invalid ZIP size.");
        var auth = Volatile.Read(ref credentials);
        if (auth.Token != null && asset.Id <= 0)
            throw new InvalidDataException("Authenticated downloads require a GitHub release asset ID. Refresh releases.");
        var requestUri = auth.Token == null ? url :
            new Uri($"https://api.github.com/repos/{Repositories.Parse(repo)}/releases/assets/{asset.Id}");
        using var response = await GetAsync(requestUri, true, auth.Token, token);
        if (response.Content.Headers.ContentLength is long length && length != asset.Size)
            throw new InvalidDataException("Download length differs from GitHub metadata.");
        await using var source = await response.Content.ReadAsStreamAsync(token);
        bool created = false;
        try
        {
            await using (var target = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                await CopyBoundedAsync(source, target, asset.Size, token);
            }
            if (new FileInfo(destination).Length != asset.Size) throw new InvalidDataException("Downloaded size differs from GitHub metadata.");
            if (Volatile.Read(ref credentials) != auth) throw new InvalidOperationException("GitHub authorization changed. Select the release again.");
            if (!string.IsNullOrWhiteSpace(asset.Digest))
            {
                var parts = asset.Digest.Split(':', 2);
                if (parts.Length != 2 || !parts[0].Equals("sha256", StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(Packages.Hash(destination), parts[1], StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("GitHub asset digest verification failed.");
            }
        }
        catch
        {
            if (created) File.Delete(destination);
            throw;
        }
    }

    private async Task<HttpResponseMessage> GetAsync(Uri uri, bool download, string? credential, CancellationToken token)
    {
        for (int i = 0; i < 6; i++)
        {
            if (!uri.IsAbsoluteUri || uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
                !(download ? uri.Host is "api.github.com" or "github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com" or "github-releases.githubusercontent.com"
                           : uri.Host == "api.github.com"))
                throw new InvalidDataException("Unexpected GitHub redirect host.");
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            // Credentials are scoped to GitHub's API. Signed CDN URLs never receive them.
            if (uri.Host == "api.github.com")
            {
                if (credential != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(download ? "application/octet-stream" : "application/vnd.github+json"));
                request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
            }
            else request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
            HttpResponseMessage response;
            try { response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token); }
            catch (HttpRequestException) { throw new HttpRequestException("GitHub network request failed. Check your connection."); }
            if ((int)response.StatusCode is >= 300 and < 400)
            {
                var location = response.Headers.Location;
                response.Dispose();
                if (location == null) throw new HttpRequestException("GitHub redirect has no destination.");
                var next = new Uri(uri, location);
                // Do not reattach the token after a redirect has left the API origin.
                if (next.Host == "api.github.com" && uri.Host != "api.github.com")
                    throw new InvalidDataException("Unexpected redirect back to GitHub API.");
                uri = next;
                continue;
            }
            if (response.IsSuccessStatusCode) return response;
            var status = response.StatusCode;
            var exhausted = response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) && remaining.Contains("0");
            response.Dispose();
            if (status == HttpStatusCode.TooManyRequests || exhausted)
                throw new HttpRequestException("GitHub API rate limit reached. Try again after the rate limit resets.");
            if (status == HttpStatusCode.Unauthorized) throw new HttpRequestException("GitHub rejected the token. Check or replace it in plugin settings.");
            if (status == HttpStatusCode.NotFound || status == HttpStatusCode.Forbidden)
                throw new HttpRequestException($"GitHub returned HTTP {(int)status}. Check repository access, token Contents: Read permission and organization approval.",null,status);
            throw new HttpRequestException($"GitHub returned HTTP {(int)status} ({status}). Check the repository and network.");
        }
        throw new HttpRequestException("Too many GitHub redirects.");
    }

    private static async Task CopyBoundedAsync(Stream input, Stream output, long max, CancellationToken token)
    {
        byte[] buffer = new byte[81920];
        long total = 0;
        int n;
        while ((n = await input.ReadAsync(buffer, token)) > 0)
        {
            total += n;
            if (total > max) throw new InvalidDataException("Download exceeds permitted size.");
            await output.WriteAsync(buffer.AsMemory(0, n), token);
        }
    }

    public void Dispose() => http.Dispose();
}
