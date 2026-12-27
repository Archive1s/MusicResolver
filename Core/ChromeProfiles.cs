using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace MusicResolver.Core;

public sealed record ChromeProfile(string Directory, string Name, string Account, string? AvatarPath);

/// <summary>Reads Chrome's own profile list: names, account and picture. Never reads cookies or passwords itself.</summary>
public static class ChromeProfiles
{
    private static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Google", "Chrome", "User Data");

    public static List<ChromeProfile> List()
    {
        JsonNode? state;
        try
        {
            using var file = new FileStream(Path.Combine(Root, "Local State"), FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            state = JsonNode.Parse(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return []; }

        if (state?["profile"]?["info_cache"] is not JsonObject cache) return [];
        var order = (state["profile"]?["profiles_order"] as JsonArray)?.Select(n => n?.ToString() ?? "").ToList() ?? [];
        var profiles = new List<ChromeProfile>();
        foreach (var (key, info) in cache.OrderBy(p => order.IndexOf(p.Key) is var i && i < 0 ? int.MaxValue : i))
        {
            if (key != Path.GetFileName(key) || key is "." or ".." || info is null) continue;
            var folder = Path.Combine(Root, key);
            if (!System.IO.Directory.Exists(folder)) continue;
            var name = info["name"]?.ToString();
            var picture = Path.Combine(folder, "Google Profile Picture.png");
            profiles.Add(new ChromeProfile(key, string.IsNullOrWhiteSpace(name) ? key : name,
                info["user_name"]?.ToString() ?? "", File.Exists(picture) ? picture : null));
        }
        return profiles;
    }

    /// <summary>Where Chrome is installed, or null.</summary>
    public static string? Executable => new[] { "HKEY_LOCAL_MACHINE", "HKEY_CURRENT_USER" }
        .Select(hive => Registry.GetValue(hive + @"\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\chrome.exe", "", null) as string)
        .FirstOrDefault(File.Exists);

    /// <summary>Opens a page in the given Chrome profile, or in the default browser when none is chosen.</summary>
    public static void Open(string url, ChromeProfile? profile)
    {
        if (profile is not null && Executable is { } chrome)
        {
            var info = new ProcessStartInfo(chrome);
            info.ArgumentList.Add($"--profile-directory={profile.Directory}");
            info.ArgumentList.Add(url);
            Process.Start(info);
        }
        else Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }
}
