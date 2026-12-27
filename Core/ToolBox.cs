using System.IO;
using System.IO.Compression;
using System.Reflection;

namespace MusicResolver.Core;

/// <summary>
/// Unpacks the yt-dlp, FFmpeg and Deno programs embedded in this app into the user's local app data.
/// They live outside the exe so yt-dlp can update itself when YouTube changes something.
/// </summary>
public static class ToolBox
{
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MusicResolver", "tools");
    private static readonly Lazy<Task> Unpacked = new(() => Task.Run(Unpack));

    public static string YtDlp => Path.Combine(Folder, "yt-dlp.exe");
    public static string Ffmpeg => Path.Combine(Folder, "ffmpeg.exe");
    public static string Deno => Path.Combine(Folder, "deno.exe");

    public static Task ReadyAsync() => Unpacked.Value;

    private static void Unpack()
    {
        // Half-finished downloads from a run that was closed midway.
        foreach (var folder in Directory.EnumerateDirectories(Path.GetTempPath(), "MusicResolver-*"))
        {
            try { if (Directory.GetLastWriteTimeUtc(folder) < DateTime.UtcNow.AddHours(-1)) Directory.Delete(folder, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("tools.zip")
            ?? throw new InvalidOperationException("This build is missing its embedded download tools.");
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        Directory.CreateDirectory(Folder);
        foreach (var entry in archive.Entries.Where(e => e.Name.Length > 0))
        {
            var target = Path.Combine(Folder, entry.Name);
            var stamp = target + ".stamp";
            var identity = entry.Crc32.ToString("x8");
            // The stamp records which embedded copy was unpacked, so a self-updated yt-dlp is left alone.
            if (File.Exists(target) && File.Exists(stamp) && File.ReadAllText(stamp) == identity) continue;
            var partial = target + ".partial";
            entry.ExtractToFile(partial, overwrite: true);
            File.Move(partial, target, overwrite: true);
            File.WriteAllText(stamp, identity);
        }
    }

    public static async Task<string> UpdateYtDlpAsync(CancellationToken token)
    {
        await ReadyAsync();
        var update = await ProcessRunner.RunAsync(YtDlp, ["--ignore-config", "-U"], token);
        if (update.ExitCode != 0) throw new InvalidOperationException("yt-dlp could not update itself. Check your connection and try again.");
        var version = await ProcessRunner.RunAsync(YtDlp, ["--version"], token);
        return version.Output.Trim();
    }
}
