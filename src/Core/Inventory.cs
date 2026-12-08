using System.Text.Json.Serialization;

namespace GitHubPluginManager.Core;

public sealed record RepositoryIdentity(
    [property: JsonPropertyName("full_name")] string FullName,
    [property: JsonPropertyName("fork")] bool Fork,
    [property: JsonPropertyName("private")] bool Private,
    [property: JsonPropertyName("parent")] RepositoryReference? Parent,
    [property: JsonPropertyName("source")] RepositoryReference? Root);
public sealed record RepositoryReference([property: JsonPropertyName("full_name")] string FullName);

public static class Inventory
{
    // Metadata is a candidate source, not proof of the installed binary's origin.
    public static string? Candidate(string? website)
    {
        if (string.IsNullOrWhiteSpace(website)) return null;
        if (!website.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return null;
        try { return Repositories.Parse(website); }
        catch (FormatException) { return null; }
    }

    public static string? Candidate(string? website, string? catalog)
    {
        // Never substitute a catalog URL for an explicit, different local website.
        if (!string.IsNullOrWhiteSpace(website)) return Candidate(website);
        return Candidate(catalog);
    }

    public const string TrackedLabel = "[Tracked by GitHub Plugin Manager]";
    public const string ManagedLabel = "[Managed by GitHub Plugin Manager]";
    public const string AdoptedLabel = "[Managed by GitHub Plugin Manager · adopted, build unverified]";
    public static string Annotate(string? original, bool managed, bool adopted = false)
    {
        string label = managed ? ManagedLabel : adopted ? AdoptedLabel : TrackedLabel;
        return string.IsNullOrEmpty(original) ? label : original + "\n" + label;
    }
}
