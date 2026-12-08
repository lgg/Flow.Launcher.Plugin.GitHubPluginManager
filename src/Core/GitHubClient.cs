using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace GitHubPluginManager.Core;

public sealed class GitHubClient : IDisposable
{
    private readonly HttpClient http;
    private readonly ConcurrentDictionary<(string Repo, bool Prerelease, string Pattern, string Architecture), (DateTimeOffset At, Selection? Value)> cache = new();
    public GitHubClient(HttpMessageHandler? handler = null)
    {
        http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Flow-GitHubPluginManager/1.0");
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }

    public async Task<Selection?> LatestAsync(Source source, string architecture, bool refresh, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        token = timeout.Token;
        var key = (source.Repo, source.Prerelease, source.AssetPattern ?? "", architecture);
        if (!refresh && cache.TryGetValue(key, out var entry) &&
            DateTimeOffset.UtcNow - entry.At < TimeSpan.FromMinutes(5))
            return entry.Value;
        var all = new List<Release>();
        // Fetch a bounded release history; do not silently mistake an HTTP failure for no releases.
        for (int page = 1; page <= 3; page++)
        {
            var url = new Uri($"https://api.github.com/repos/{Repositories.Parse(source.Repo)}/releases?per_page=30&page={page}");
            using var response = await GetAsync(url, false, token);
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
        cache[key] = (DateTimeOffset.UtcNow, result);
        return result;
    }

    public void Invalidate(string repo)
    {
        foreach (var key in cache.Keys.Where(k => k.Repo == repo)) cache.TryRemove(key, out _);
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
        using var response = await GetAsync(url, true, token);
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

    private async Task<HttpResponseMessage> GetAsync(Uri uri, bool download, CancellationToken token)
    {
        for (int i = 0; i < 6; i++)
        {
            if (!uri.IsAbsoluteUri || uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
                !(download ? uri.Host is "github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com" or "github-releases.githubusercontent.com"
                           : uri.Host == "api.github.com"))
                throw new InvalidDataException("Unexpected GitHub redirect host.");
            var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
            if ((int)response.StatusCode is >= 300 and < 400)
            {
                var location = response.Headers.Location;
                response.Dispose();
                if (location == null) throw new HttpRequestException("GitHub redirect has no destination.");
                uri = new Uri(uri, location);
                continue;
            }
            if (response.IsSuccessStatusCode) return response;
            var status = response.StatusCode;
            var exhausted = response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) && remaining.Contains("0");
            response.Dispose();
            if (status == HttpStatusCode.TooManyRequests || exhausted)
                throw new HttpRequestException("GitHub API rate limit reached. Try again after the rate limit resets.");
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
