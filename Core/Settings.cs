using System.IO;
using System.Text.Json;

namespace MusicResolver.Core;

public sealed record RecentLink(string Kind, string Id, string Title, string Owner, string ImageUrl, int Songs);

public sealed class Settings
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MusicResolver", "settings.json");

    public string OutputFolder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "MusicResolver");
    public AudioFormat Format { get; set; } = AudioFormat.M4a;
    /// <summary>Chrome profile folder name, or null to download signed out.</summary>
    public string? ChromeProfile { get; set; }
    /// <summary>Optional cookies.txt the user exported. Only its path is stored.</summary>
    public string? CookiesFile { get; set; }

    /// <summary>Saved proxies, encrypted for this Windows account.</summary>
    public List<string> Proxies { get; set; } = [];
    /// <summary>Position in <see cref="Proxies"/>, or -1 for a direct connection.</summary>
    public int ActiveProxy { get; set; } = -1;

    public List<RecentLink> Recent { get; set; } = [];

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new Settings(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
