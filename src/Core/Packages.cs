using System.Buffers;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GitHubPluginManager.Core;

public sealed record Manifest(string ID, string Name, string Version, string Language, string ExecuteFileName,
    string IcoPath, string? Author, string? Description, string? Website, string? MinimumAppVersion);

public static class Packages
{
    private const long ExpandedLimit = 512L * 1024 * 1024;
    private const int EntryLimit = 12000;
    private static readonly Regex IdPattern = new(@"^[A-Za-z0-9][A-Za-z0-9_-]{7,127}$", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> Languages = new(StringComparer.OrdinalIgnoreCase)
    { "CSharp", "FSharp", "Python", "Python_v2", "Executable", "Executable_V2", "TypeScript", "TypeScript_V2", "JavaScript", "JavaScript_V2" };
    private static readonly Regex Reserved = new(@"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])(\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly char[] Invalid = ['<','>',':','"','/','\\','|','?','*'];
    public static bool ValidId(string? value) => value != null && IdPattern.IsMatch(value) && !value.Contains('\n');
    public static bool SafeComponent(string value) =>
        value.Length is > 0 and <= 180 && value is not "." and not ".." &&
        !value.EndsWith('.') && !value.EndsWith(' ') &&
        !value.Any(c => c < 32 || Invalid.Contains(c)) && !Reserved.IsMatch(value.Split('.')[0].TrimEnd(' ')) &&
        !value.Equals("CONIN$", StringComparison.OrdinalIgnoreCase) && !value.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase);

    public static string SafePath(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > 512 || path.Contains('\\') || path.EndsWith("//",StringComparison.Ordinal))
            throw new InvalidDataException("Invalid archive path.");
        var segments = path.TrimEnd('/').Split('/');
        if (segments.Any(s => !SafeComponent(s))) throw new InvalidDataException("Unsafe archive path: " + path);
        return string.Join('/', segments);
    }
    public static string Hash(string path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var stream = File.OpenRead(path);
        if (!token.CanBeCanceled) return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer=ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            int read;
            while((read=stream.Read(buffer,0,65536))!=0)
            {
                token.ThrowIfCancellationRequested();
                hash.AppendData(buffer,0,read);
            }
            token.ThrowIfCancellationRequested();
            return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        }
        finally { ArrayPool<byte>.Shared.Return(buffer,clearArray:true); }
    }

    // Validate without extracting executable content; emit a canonical ZIP with the manifest at its root.
    public static Manifest Normalize(string input, string output) => Inspect(input,output,true,default);

    // Keep an already canonical package byte-for-byte; wrapper archives still require normalization.
    public static Manifest Prepare(string input,string output,CancellationToken token=default) => Inspect(input,output,true,token,reuseCanonical:true);

    // Recovery archives are already canonical. Validate every entry without creating another ZIP.
    public static Manifest ValidateCanonical(string input,CancellationToken token=default) => Inspect(input,null,true,token);

    // Layout-only inspection is paired with strict byte comparison of the loaded directory.
    public static Manifest InspectCanonicalLayout(string input,CancellationToken token=default) => Inspect(input,null,false,token);

    private static Manifest Inspect(string input, string? output,bool verifyPayload,CancellationToken token,bool reuseCanonical=false)
    {
        token.ThrowIfCancellationRequested();
        if (new FileInfo(input).Length > Releases.MaxArchiveBytes) throw new InvalidDataException("ZIP too large.");
        using var zip = ZipFile.OpenRead(input);
        if (zip.Entries.Count is 0 or > EntryLimit) throw new InvalidDataException("Unexpected archive entry count.");
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        var allPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            string path = SafePath(entry.FullName);
            uint attr = unchecked((uint)entry.ExternalAttributes);
            uint kind = (attr >> 16) & 0xF000;
            if ((attr & 0x400) != 0 || kind is 0xA000 or 0x6000 or 0x2000 or 0x1000 or 0xC000)
                throw new InvalidDataException("Archive contains a link or special file.");
            for (int slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1))
                RegisterFolder(path[..slash]);
            if (entry.FullName.EndsWith('/')) RegisterFolder(path);
            if (!allPaths.Add(path)) throw new InvalidDataException("Duplicate archive entry: " + path);
            if (entry.FullName.EndsWith('/'))
            {
                if (entry.Length != 0) throw new InvalidDataException("Invalid directory entry.");
                continue;
            }
            total = checked(total + entry.Length);
            if (total > ExpandedLimit) throw new InvalidDataException("Expanded ZIP exceeds limit.");
            entries.Add(path, entry);
            if (folders.Count + entries.Count > EntryLimit) throw new InvalidDataException("Archive contains too many paths.");
        }
        void RegisterFolder(string folder)
        {
            if (folders.TryGetValue(folder, out var existing) && existing != folder)
                throw new InvalidDataException("Conflicting directory casing: " + folder);
            folders[folder] = folder;
            if (folders.Count + entries.Count > EntryLimit) throw new InvalidDataException("Archive contains too many paths.");
        }
        foreach (var path in allPaths)
        {
            for (int slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1))
                if (entries.ContainsKey(path[..slash])) throw new InvalidDataException("Archive path conflicts with file.");
        }
        var manifests = entries.Keys.Where(p => p.Split('/')[^1].Equals("plugin.json", StringComparison.OrdinalIgnoreCase)).ToList();
        if (manifests.Count != 1) throw new InvalidDataException("ZIP must contain exactly one plugin.json.");
        string manifestPath = manifests[0];
        int index = manifestPath.LastIndexOf('/');
        string prefix = index < 0 ? "" : manifestPath[..(index + 1)];
        if (prefix.Count(c => c == '/') > 1 || entries.Keys.Any(p => !p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("ZIP must contain a plugin at root or in one wrapper directory.");
        var manifestEntry = entries[manifestPath];
        if (manifestEntry.Length > 128 * 1024) throw new InvalidDataException("Manifest exceeds size limit.");
        Manifest manifest;
        using (var reader = manifestEntry.Open())
        using (var buffer = new MemoryStream())
        {
            CopyExact(reader, buffer, manifestEntry.Length,token);
            buffer.Position = 0;
            using var document = JsonDocument.Parse(buffer);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Manifest must be a JSON object.");
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in document.RootElement.EnumerateObject())
                if (!names.Add(property.Name)) throw new InvalidDataException("Duplicate manifest property: " + property.Name);
            manifest = document.RootElement.Deserialize<Manifest>() ?? throw new InvalidDataException("Invalid plugin manifest.");
        }
        ValidateManifest(manifest);
        if (!entries.ContainsKey(prefix + SafePath(manifest.ExecuteFileName.Replace('\\','/'))))
            throw new InvalidDataException("Plugin executable declared in manifest is missing.");
        if (!string.IsNullOrWhiteSpace(manifest.IcoPath) &&
            !entries.ContainsKey(prefix + SafePath(manifest.IcoPath.Replace('\\','/'))))
            throw new InvalidDataException("Plugin icon declared in manifest is missing.");
        bool canonical=prefix.Length==0&&manifestPath=="plugin.json";
        if (output == null || reuseCanonical&&canonical)
        {
            if (!canonical)
                throw new InvalidDataException("Saved archive is not canonical.");
            if (verifyPayload)
            {
                foreach (var item in entries.Values)
                {
                    token.ThrowIfCancellationRequested();
                    using var source = item.Open();
                    CopyExact(source,Stream.Null,item.Length,token);
                }
            }
            if(output!=null)
            {
                using var compressed=File.OpenRead(input);
                using var copy=new FileStream(output,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                CopyExact(compressed,copy,compressed.Length,token);
            }
            return manifest;
        }
        using (var target = ZipFile.Open(output, ZipArchiveMode.Create))
        {
            foreach (var folder in folders.Values.Where(f => f.StartsWith(prefix, StringComparison.Ordinal) && f.Length > prefix.Length))
                target.CreateEntry(folder[prefix.Length..] + "/");
            foreach (var item in entries)
            {
                var path = item.Key[prefix.Length..];
                if (path.Equals("plugin.json", StringComparison.OrdinalIgnoreCase)) path = "plugin.json";
                var e = target.CreateEntry(path, CompressionLevel.Optimal);
                using var source = item.Value.Open();
                using var dest = e.Open();
                CopyExact(source, dest, item.Value.Length,token);
            }
        }
        if (new FileInfo(output).Length > Releases.MaxArchiveBytes) throw new InvalidDataException("Normalized ZIP exceeds limit.");
        return manifest;
    }

    private static void CopyExact(Stream source, Stream destination, long expected,CancellationToken token=default)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            long total = 0;
            int n;
            while ((n = source.Read(buffer,0,65536)) > 0)
            {
                token.ThrowIfCancellationRequested();
                total += n;
                if (total > expected) throw new InvalidDataException("Entry expanded beyond declared size.");
                destination.Write(buffer, 0, n);
            }
            if (total != expected) throw new InvalidDataException("Truncated archive entry.");
        }
        finally { ArrayPool<byte>.Shared.Return(buffer,clearArray:true); }
    }

    private static bool SameContent(Stream expected,Stream actual,long length,byte[] left,byte[] right,CancellationToken token)
    {
        try
        {
            while (length>0)
            {
                token.ThrowIfCancellationRequested();
                int count=(int)Math.Min(length,65536);
                expected.ReadExactly(left.AsSpan(0,count));
                actual.ReadExactly(right.AsSpan(0,count));
                if (!left.AsSpan(0,count).SequenceEqual(right.AsSpan(0,count))) return false;
                length-=count;
            }
            token.ThrowIfCancellationRequested();
            return expected.ReadByte()==-1 && actual.ReadByte()==-1;
        }
        catch(EndOfStreamException) { return false; }
    }

    public static void ValidateManifest(Manifest m)
    {
        if (!ValidId(m.ID) ||
            string.IsNullOrWhiteSpace(m.Name) || !SafeComponent(m.Name) ||
            string.IsNullOrWhiteSpace(m.Version) || m.Version.Length > 32 ||
            !Regex.IsMatch(m.Version, @"^[0-9]+(\.[0-9]+){1,3}$", RegexOptions.CultureInvariant) || Versions.Parse(m.Version) == null ||
            string.IsNullOrWhiteSpace(m.Language) || !Languages.Contains(m.Language) ||
            string.IsNullOrWhiteSpace(m.ExecuteFileName))
            throw new InvalidDataException("Manifest requires a safe ID, name, numeric version, supported language and executable.");
        if (!string.IsNullOrEmpty(m.MinimumAppVersion) && Versions.Parse(m.MinimumAppVersion) == null)
            throw new InvalidDataException("Invalid MinimumAppVersion.");
        SafePath(m.ExecuteFileName.Replace('\\','/'));
        if (string.IsNullOrWhiteSpace(m.IcoPath)) throw new InvalidDataException("Plugin icon is required.");
        SafePath(m.IcoPath.Replace('\\','/'));
    }

    // Every archived file must match. Only callers explicitly permitting diagnostics may accept extra bounded logs.
    public static bool MatchesDirectory(string archive, string directory, bool allowDiagnosticLogs = false,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        if (!Directory.Exists(directory) || (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) return false;
        using var zip = ZipFile.OpenRead(archive);
        var expectedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var expectedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        byte[] left=ArrayPool<byte>.Shared.Rent(65536),right=ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            foreach (var entry in zip.Entries)
            {
                token.ThrowIfCancellationRequested();
                var relative = SafePath(entry.FullName);
                for (int slash = relative.IndexOf('/'); slash >= 0; slash = relative.IndexOf('/',slash + 1))
                    expectedDirectories.Add(relative[..slash]);
                if (entry.FullName.EndsWith('/')) expectedDirectories.Add(relative);
                else expectedFiles.Add(relative);
                string path = directory;
                foreach (var segment in relative.Split('/'))
                {
                    path = Path.Combine(path, segment);
                    if (!File.Exists(path) && !Directory.Exists(path)) return false;
                    if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
                }
                if (entry.FullName.EndsWith('/'))
                {
                    if (!Directory.Exists(path)) return false;
                    continue;
                }
                if (!File.Exists(path) || new FileInfo(path).Length != entry.Length) return false;
                using var expected = entry.Open();
                using var actual = File.OpenRead(path);
                if (!SameContent(expected,actual,entry.Length,left,right,token)) return false;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(left,clearArray:true);
            ArrayPool<byte>.Shared.Return(right,clearArray:true);
        }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int count = 0;
        long diagnosticBytes = 0;
        bool Walk(string current)
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(current))
            {
                token.ThrowIfCancellationRequested();
                if (++count > EntryLimit) return false;
                string relative = SafePath(Path.GetRelativePath(directory,path).Replace('\\','/'));
                if (!seen.Add(relative)) return false;
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0) return false;
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (!expectedDirectories.Contains(relative) &&
                        !(allowDiagnosticLogs && relative.Equals("logs",StringComparison.OrdinalIgnoreCase))) return false;
                    if (!Walk(path)) return false;
                }
                else if (!expectedFiles.Contains(relative))
                {
                    if (!allowDiagnosticLogs || !relative.StartsWith("logs/",StringComparison.OrdinalIgnoreCase) ||
                        relative.Count(c => c == '/') != 1 || !relative.EndsWith(".log",StringComparison.OrdinalIgnoreCase))
                        return false;
                    if(!ReadDiagnosticLog(path,ref diagnosticBytes))return false;
                }
            }
            return true;
        }
        return Walk(directory);
    }

    private static bool ReadDiagnosticLog(string path,ref long diagnosticBytes)
    {
        using var log = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        if(log.Length>2L*1024*1024)return false;
        using var reader=new StreamReader(log,new System.Text.UTF8Encoding(false,true),detectEncodingFromByteOrderMarks:false);
        char[] buffer=new char[4096];
        int read,total=0;
        try
        {
            while((read=reader.Read(buffer,0,buffer.Length))!=0)
            {
                total+=read;
                if(total>2*1024*1024||buffer.AsSpan(0,read).Contains('\0'))return false;
            }
        }
        catch(System.Text.DecoderFallbackException){return false;}
        long bytes=log.Position;
        diagnosticBytes+=bytes;
        return bytes<=2L*1024*1024&&diagnosticBytes<=16L*1024*1024;
    }

    public static bool ContainsPackagedLogs(string archive)
    {
        using var zip=ZipFile.OpenRead(archive);
        return zip.Entries.Any(entry=>
        {
            var path=SafePath(entry.FullName);
            return path.Equals("logs",StringComparison.OrdinalIgnoreCase)||path.StartsWith("logs/",StringComparison.OrdinalIgnoreCase);
        });
    }

    private sealed record FileStamp(string Path,long Length,long Written,long Created,FileAttributes Attributes);

    // A display-only stamp avoids rehashing stable package bytes. It is not a cryptographic receipt.
    // Operation checks must still use MatchesDirectory and verify the saved archive digest.
    public static string? DisplayPayloadStamp(string directory,bool ignoreUnpackagedLogs)
    {
        if(!Directory.Exists(directory)||(File.GetAttributes(directory)&FileAttributes.ReparsePoint)!=0)return null;
        var entries=new List<FileStamp>();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long diagnosticBytes=0;
        bool Walk(string current)
        {
            foreach(var path in Directory.EnumerateFileSystemEntries(current))
            {
                if(seen.Count>=EntryLimit)return false;
                string relative=SafePath(Path.GetRelativePath(directory,path).Replace('\\','/'));
                if(!seen.Add(relative))return false;
                var attributes=File.GetAttributes(path);
                if((attributes&FileAttributes.ReparsePoint)!=0)return false;
                bool isDirectory=(attributes&FileAttributes.Directory)!=0;
                if(ignoreUnpackagedLogs&&relative.Equals("logs",StringComparison.OrdinalIgnoreCase))
                {
                    if(!isDirectory||!Walk(path))return false;
                    continue;
                }
                if(ignoreUnpackagedLogs&&relative.StartsWith("logs/",StringComparison.OrdinalIgnoreCase))
                {
                    if(isDirectory||relative.Count(c=>c=='/')!=1||!relative.EndsWith(".log",StringComparison.OrdinalIgnoreCase)||
                        !ReadDiagnosticLog(path,ref diagnosticBytes))return false;
                    continue;
                }
                // Directory timestamps can change when a permitted diagnostic directory is created.
                if(isDirectory)
                {
                    entries.Add(new(relative,0,0,0,attributes));
                    if(!Walk(path))return false;
                }
                else
                {
                    var info=new FileInfo(path);
                    entries.Add(new(relative,info.Length,info.LastWriteTimeUtc.Ticks,info.CreationTimeUtc.Ticks,attributes));
                }
            }
            return true;
        }
        return Walk(directory)?Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            entries.OrderBy(x=>x.Path,StringComparer.OrdinalIgnoreCase)))):null;
    }

    public static void BackupDirectory(string directory, string output,bool omitDiagnosticLogs=false,string? referenceArchive=null,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException(directory);
        if((File.GetAttributes(directory)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Backup contains a directory link.");
        long total = 0,diagnosticBytes=0;
        int count = 0;
        var preserve=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if(referenceArchive!=null)
        {
            using var reference=ZipFile.OpenRead(referenceArchive);
            foreach(var entry in reference.Entries)preserve.Add(SafePath(entry.FullName));
        }
        if(omitDiagnosticLogs)
        {
            var manifestPath=Path.Combine(directory,"plugin.json");
            if((File.GetAttributes(manifestPath)&FileAttributes.ReparsePoint)!=0||new FileInfo(manifestPath).Length>128*1024)
                throw new InvalidDataException("Unsafe backup manifest.");
            using var document=JsonDocument.Parse(File.ReadAllBytes(manifestPath));
            var manifest=document.RootElement.Deserialize<Manifest>()??throw new InvalidDataException("Invalid backup manifest.");
            ValidateManifest(manifest);
            preserve.Add(SafePath(manifest.ExecuteFileName.Replace('\\','/')));
            preserve.Add(SafePath(manifest.IcoPath.Replace('\\','/')));
        }
        using var zip = ZipFile.Open(output, ZipArchiveMode.Create);
        void Walk(string current)
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Backup contains a directory link.");
            foreach (var file in Directory.EnumerateFiles(current))
            {
                token.ThrowIfCancellationRequested();
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Backup contains a file link.");
                if(++count>EntryLimit)throw new InvalidDataException("Backup exceeds entry limit.");
                var relative = SafePath(Path.GetRelativePath(directory, file).Replace('\\','/'));
                // Preserve known package members and manifest-declared files even if their names resemble diagnostics.
                if(omitDiagnosticLogs&&!preserve.Contains(relative)&&relative.StartsWith("logs/",StringComparison.OrdinalIgnoreCase)&&
                    relative.Count(c=>c=='/')==1&&relative.EndsWith(".log",StringComparison.OrdinalIgnoreCase)&&
                    ReadDiagnosticLog(file,ref diagnosticBytes))continue;
                var info = new FileInfo(file);
                total = checked(total + info.Length);
                if (total > ExpandedLimit) throw new InvalidDataException("Backup exceeds limits.");
                using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var target = zip.CreateEntry(relative, CompressionLevel.Optimal).Open();
                CopyExact(input, target, info.Length,token);
            }
            foreach (var dir in Directory.EnumerateDirectories(current))
            {
                token.ThrowIfCancellationRequested();
                if (++count > EntryLimit) throw new InvalidDataException("Backup exceeds entry limit.");
                zip.CreateEntry(SafePath(Path.GetRelativePath(directory, dir).Replace('\\','/')) + "/");
                Walk(dir);
            }
        }
        Walk(directory);
    }
}
