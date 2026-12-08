using System.IO;
using System.Security.Cryptography;
using System.Text;
using GitHubPluginManager.Core;

namespace Flow.Launcher.Plugin.GitHubPluginManager;

// Windows DPAPI binds the encrypted token to the current Windows user account.
internal sealed class TokenVault(string directory)
{
    private readonly string path = Path.Combine(directory, "github-token.dpapi");
    internal string? Read()
    {
        if (!File.Exists(path)) return null;
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 || new FileInfo(path).Length > 16384)
            throw new InvalidDataException("Invalid credential file.");
        byte[] clear = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
        try { return GitHubClient.ValidateToken(Encoding.UTF8.GetString(clear)); }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    internal void Save(string token)
    {
        byte[] clear = Encoding.UTF8.GetBytes(GitHubClient.ValidateToken(token));
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            byte[] encrypted = ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser);
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { stream.Write(encrypted); stream.Flush(true); }
            File.Move(temp, path, true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    internal void Clear() => File.Delete(path);
}
