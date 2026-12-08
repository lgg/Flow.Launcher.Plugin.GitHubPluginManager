using System.Text.Json;

namespace GitHubPluginManager.Core;

// Custom mode is keyed by the actual plugin ID, never by display name or a guessed directory.
public static class SettingsAdapters
{
    public const string Runner = "B84A2F8D94C7428FADB32642E1805B61";
    public const string WindowManager = "d13e69b5-048a-4dce-a950-cbdd5f61f3be";
    public const string WebSearch = "565B73353DBF4806919830B9202EE3BF";
    public static bool Supports(string? id) => id != null && new[]{Runner,WindowManager,WebSearch}.Contains(id,StringComparer.OrdinalIgnoreCase);
    public static void Validate(ProfilePlugin plugin,ProfileSettings file,byte[] bytes)
    {
        Profiles.ValidateSettingsTarget(file.Target,plugin.Id);
        if(PortableAssets.IsIcon(plugin.Id,file.Target))
        {
            if(bytes.Length>Profiles.MaxFile||!Profiles.Hash(bytes).Equals(file.Sha256,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Icon size or checksum mismatch.");
            try{PortableAssets.ValidateIcon(file.Target,bytes);}
            catch(EndOfStreamException){throw new InvalidDataException("Truncated raster icon.");}
            return;
        }
        Profiles.ValidateSettingsBytes(bytes,file.Sha256);
        if(PortableAssets.IsManagerPreferences(plugin.Id,file.Target)){PortableAssets.ParsePreferences(bytes);return;}
        if (plugin.SettingsMode != "custom") return;
        if (!Supports(plugin.Id) || !file.Target.Equals("Settings.json",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Custom adapter requires a supported ID and Settings.json. Use explicit settings mode for other files.");
        using var doc=Profiles.ParseSettingsJson(bytes);
        var root=doc.RootElement;
        if(root.ValueKind!=JsonValueKind.Object) throw new InvalidDataException("Custom settings must be an object.");
        if(string.Equals(plugin.Id,Runner,StringComparison.OrdinalIgnoreCase))
        {
            if(!root.TryGetProperty("Commands",out var commands)||commands.ValueKind!=JsonValueKind.Array||commands.GetArrayLength()>1000)
                throw new InvalidDataException("Runner Reborn settings require a bounded Commands array.");
            foreach(var command in commands.EnumerateArray())
                if(command.ValueKind!=JsonValueKind.Object || !command.TryGetProperty("Shortcut",out var shortcut)||shortcut.ValueKind!=JsonValueKind.String ||
                    !command.TryGetProperty("Path",out var path)||path.ValueKind!=JsonValueKind.String)
                    throw new InvalidDataException("Invalid Runner Reborn command. Imported commands are never executed by this manager.");
        }
        else if(string.Equals(plugin.Id,WindowManager,StringComparison.OrdinalIgnoreCase))
        {
            bool recognized=false;
            foreach(var name in new[]{"SizeInterval","ReasonableSizeWidth","ReasonableSizeHeight"})
                if(root.TryGetProperty(name,out var value))
                {
                    recognized=true;
                    if(value.ValueKind!=JsonValueKind.Number||!value.TryGetDouble(out var number)||!double.IsFinite(number)||number<1||number>99) throw new InvalidDataException("Invalid Window Manager percentage.");
                }
            if(!recognized) throw new InvalidDataException("Unknown Window Manager settings schema; use explicit settings mode after review.");
        }
        else
        {
            if(!root.TryGetProperty("SearchSources",out var searches)||searches.ValueKind!=JsonValueKind.Array||searches.GetArrayLength()>1000)
                throw new InvalidDataException("Web Search settings require a bounded SearchSources array.");
            foreach(var search in searches.EnumerateArray())
            {
                if(search.ValueKind!=JsonValueKind.Object||!search.TryGetProperty("Title",out var title)||title.ValueKind!=JsonValueKind.String ||
                    !search.TryGetProperty("Url",out var url)||url.ValueKind!=JsonValueKind.String ||
                    !Uri.TryCreate(url.GetString(),UriKind.Absolute,out var address)||address.Scheme is not ("http" or "https"))
                    throw new InvalidDataException("Web Search adapter accepts only HTTP(S) search templates.");
                if(search.TryGetProperty("CustomIcon",out var custom)&&custom.ValueKind==JsonValueKind.True&&
                    (!search.TryGetProperty("Icon",out var icon)||icon.ValueKind!=JsonValueKind.String||
                    !Packages.SafeComponent(icon.GetString()??"")))
                    throw new InvalidDataException("Custom Web Search icons require a safe local filename.");
            }
        }
    }
}
