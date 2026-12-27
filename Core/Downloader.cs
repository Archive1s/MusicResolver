using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;

namespace MusicResolver.Core;

public enum DownloadFailure { Other, BotCheck, SignInNeeded, Unavailable }

public sealed class DownloadException(DownloadFailure kind, string message) : Exception(message)
{
    public DownloadFailure Kind { get; } = kind;
}

/// <summary>Where yt-dlp may read a YouTube sign-in from. All are optional.</summary>
/// <param name="Cookies">The app's own sign-in, in cookies.txt form.</param>
public sealed record SignIn(string? ChromeProfile, string? CookiesFile, string? Cookies)
{
    public static readonly SignIn None = new(null, null, null);

    /// <summary>One sign-in at a time, most dependable first.</summary>
    public IEnumerable<SignIn> Each()
    {
        if (Cookies is not null) yield return None with { Cookies = Cookies };
        if (CookiesFile is not null) yield return None with { CookiesFile = CookiesFile };
        if (ChromeProfile is not null) yield return None with { ChromeProfile = ChromeProfile };
    }
}

public sealed record DownloadProgress(double Percent, bool Finishing = false);

/// <summary>Downloads audio with the embedded yt-dlp, converts it with FFmpeg and writes the Spotify tags.</summary>
public sealed partial class Downloader
{
    private readonly HttpClient _http;
    private readonly HashSet<string> _lockedProfiles = [];
    private readonly ProxyChoice _proxy;
    public Downloader(HttpClient http, ProxyChoice proxy) => (_http, _proxy) = (http, proxy);

    /// <summary>Raised once per profile when Chrome refuses to share its sign-in.</summary>
    public event Action<string>? ProfileLocked;

    [GeneratedRegex(@"Extracted (\d+) cookies from chrome(?: \((\d+) could not be decrypted\))?")]
    private static partial Regex CookieCount();
    [GeneratedRegex(@"[<>:""/\\|?*\x00-\x1F]")]
    private static partial Regex BadNameCharacters();

    public async Task<TimeSpan> DownloadAsync(Track track, Candidate match, string destination, AudioFormat format,
        SignIn signIn, IProgress<DownloadProgress> progress, CancellationToken token)
    {
        await ToolBox.ReadyAsync();
        var work = Directory.CreateTempSubdirectory("MusicResolver-").FullName;
        try
        {
            var source = await FetchWithSignInAsync(match, work, format, signIn, progress, token);
            progress.Report(new DownloadProgress(100, Finishing: true));

            var converted = Path.Combine(work, "tagged" + Extension(format));
            var cover = await CoverAsync(track, token);
            var tags = format == AudioFormat.Opus ? await WriteOpusTagsAsync(track, cover, work, token) : null;
            await ConvertAsync(source, converted, format, tags, token);
            var length = await TagAsync(converted, track, cover, format, token);

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Move(converted, destination, overwrite: true);
            return length;
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Downloads signed out, and signs in only for the few songs YouTube asks for it.</summary>
    private async Task<string> FetchWithSignInAsync(Candidate match, string work, AudioFormat format, SignIn signIn,
        IProgress<DownloadProgress> progress, CancellationToken token)
    {
        try { return await FetchAsync(match, work, format, SignIn.None, progress, token); }
        catch (DownloadException e) when (e.Kind == DownloadFailure.SignInNeeded)
        {
            foreach (var option in signIn.Each())
            {
                try { return await FetchAsync(match, work, format, option, progress, token); }
                catch (DownloadException again) when (again.Kind == DownloadFailure.SignInNeeded) { }
            }
            throw new DownloadException(DownloadFailure.SignInNeeded, signIn.Cookies is null
                ? "YouTube only plays this one when you're signed in."
                : "YouTube turned down your sign-in for this one. Sign in again, or check that the account can play it on YouTube.");
        }
    }

    private async Task<string> FetchAsync(Candidate match, string work, AudioFormat format, SignIn signIn,
        IProgress<DownloadProgress> progress, CancellationToken token)
    {
        var profile = signIn.CookiesFile is null && signIn.ChromeProfile is { } p && !IsLocked(p) ? p : null;
        var arguments = new List<string>
        {
            "--ignore-config", "--no-playlist", "--no-warnings", "--encoding", "utf-8", "--newline",
            "--js-runtimes", "deno:" + ToolBox.Deno, "--ffmpeg-location", ToolBox.Ffmpeg, "--fixup", "never",
            "--retries", "5", "--fragment-retries", "5", "--socket-timeout", "20",
            "--format", format switch
            {
                AudioFormat.M4a => "bestaudio[ext=m4a]/bestaudio/best",
                AudioFormat.Opus => "bestaudio[acodec=opus]/bestaudio/best",
                _ => "bestaudio/best",
            },
            "--progress-template", "download:PROGRESS %(progress._percent_str)s",
            "--output", Path.Combine(work, "source.%(ext)s"),
        };
        if (_proxy.Address is { } proxy) arguments.AddRange(["--proxy", proxy.AbsoluteUri]);
        if (signIn.CookiesFile is { } file)
        {
            // yt-dlp rewrites the cookie file it is given, so hand it a temporary copy.
            var copy = Path.Combine(work, "cookies.txt");
            File.Copy(file, copy, overwrite: true);
            arguments.AddRange(["--cookies", copy]);
        }
        else if (signIn.Cookies is { } cookies)
        {
            var copy = Path.Combine(work, "cookies.txt");
            await File.WriteAllTextAsync(copy, cookies, token);
            arguments.AddRange(["--cookies", copy]);
        }
        else if (profile is not null) arguments.AddRange(["--cookies-from-browser", "chrome:" + profile]);
        arguments.Add(match.Url);

        var result = await ProcessRunner.RunAsync(ToolBox.YtDlp, arguments, token, line =>
        {
            if (line.StartsWith("PROGRESS ", StringComparison.Ordinal) &&
                double.TryParse(line[9..].Trim().TrimEnd('%'), CultureInfo.InvariantCulture, out var percent))
                progress.Report(new DownloadProgress(percent));
        });

        if (profile is not null && ChromeRefused(result))
        {
            MarkLocked(profile);
            if (result.ExitCode != 0) return await FetchAsync(match, work, format, signIn, progress, token);
        }
        if (result.ExitCode != 0) throw Explain(result.Error);
        return Directory.EnumerateFiles(work, "source.*").FirstOrDefault(f => !f.EndsWith(".part"))
            ?? throw new DownloadException(DownloadFailure.Other, "yt-dlp finished without saving any audio.");
    }

    private bool IsLocked(string profile) { lock (_lockedProfiles) return _lockedProfiles.Contains(profile); }

    private void MarkLocked(string profile)
    {
        lock (_lockedProfiles) if (!_lockedProfiles.Add(profile)) return;
        ProfileLocked?.Invoke(profile);
    }

    /// <summary>Lets the user try a profile again, for example after closing Chrome.</summary>
    public void ForgetLocks() { lock (_lockedProfiles) _lockedProfiles.Clear(); }

    private static bool ChromeRefused(ProcessResult result)
    {
        if (result.Error.Contains("Could not copy Chrome cookie database", StringComparison.OrdinalIgnoreCase) ||
            result.Error.Contains("Failed to decrypt", StringComparison.OrdinalIgnoreCase) ||
            result.Error.Contains("could not find chrome cookies", StringComparison.OrdinalIgnoreCase)) return true;
        var count = CookieCount().Match(result.Output + result.Error);
        return count.Success && (count.Groups[1].Value == "0" || count.Groups[1].Value == count.Groups[2].Value);
    }

    private static DownloadException Explain(string error)
    {
        bool Has(string text) => error.Contains(text, StringComparison.OrdinalIgnoreCase);
        if (Has("not a bot") || Has("HTTP Error 429"))
            return new(DownloadFailure.BotCheck, "YouTube is limiting downloads from your connection. Wait a few minutes, then retry.");
        if (Has("ProxyError") || Has("Unable to connect to proxy") || Has("Tunnel connection failed"))
            return new(DownloadFailure.Other, "The proxy didn't respond. Pick another one or connect directly.");
        if (Has("confirm your age") || Has("Sign in"))
            return new(DownloadFailure.SignInNeeded, "YouTube only plays this one when you're signed in.");
        if (Has("unavailable") || Has("Private video") || Has("not available"))
            return new(DownloadFailure.Unavailable, "This upload isn't available any more. Pick another match.");
        var line = error.Split('\n').LastOrDefault(l => l.StartsWith("ERROR:"))?[6..].Trim() ?? "The download didn't finish.";
        return new(DownloadFailure.Other, line.Length > 160 ? line[..160] + "…" : line);
    }

    private static async Task ConvertAsync(string source, string target, AudioFormat format, string? tagFile, CancellationToken token)
    {
        var alreadyRight = format switch
        {
            AudioFormat.M4a => source.EndsWith(".m4a"),
            AudioFormat.Opus => source.EndsWith(".webm"),
            _ => false,
        };
        string[] codec = alreadyRight ? ["-c:a", "copy"] : format switch
        {
            AudioFormat.M4a => ["-c:a", "aac", "-b:a", "192k"],
            AudioFormat.Opus => ["-c:a", "libopus", "-b:a", "160k"],
            _ => ["-c:a", "libmp3lame", "-q:a", "0", "-id3v2_version", "3"],
        };
        var result = await ProcessRunner.RunAsync(ToolBox.Ffmpeg,
            ["-v", "error", "-y", "-i", source, .. (tagFile is null ? Array.Empty<string>() : ["-f", "ffmetadata", "-i", tagFile]),
             "-vn", "-map", "0:a:0", "-map_metadata", tagFile is null ? "-1" : "1", .. codec, .. (format == AudioFormat.M4a ? new[] { "-movflags", "+faststart" } : []), target], token);
        if (result.ExitCode != 0) throw new DownloadException(DownloadFailure.Other, "FFmpeg couldn't convert the audio.");
    }

    private async Task<byte[]?> CoverAsync(Track track, CancellationToken token)
    {
        if (track.ImageUrl.Length == 0) return null;
        try { return await _http.GetByteArrayAsync(track.ImageUrl, token); }
        catch (HttpRequestException) { return null; /* A song without its cover is still worth keeping. */ }
    }

    /// <summary>
    /// FFmpeg writes Opus tags as it copies the audio, because TagLib# damages the Ogg pages of some copied streams.
    /// They go through a file since a cover is too long for the command line.
    /// </summary>
    private static async Task<string> WriteOpusTagsAsync(Track track, byte[]? cover, string work, CancellationToken token)
    {
        var text = new StringBuilder(";FFMETADATA1\n");
        void Add(string key, string value)
        {
            if (value.Length == 0) return;
            text.Append(key).Append('=');
            foreach (var c in value) text.Append(c is '=' or ';' or '#' or '\\' or '\n' ? "\\" : "").Append(c);
            text.Append('\n');
        }
        Add("TITLE", track.Title);
        Add("ARTIST", string.Join("; ", track.Artists));
        Add("ALBUM", track.Album);
        Add("ALBUMARTIST", track.AlbumArtist);
        Add("TRACKNUMBER", track.AlbumTrack > 0 ? track.AlbumTrack.ToString(CultureInfo.InvariantCulture) : "");
        Add("DATE", track.Year > 0 ? track.Year.ToString(CultureInfo.InvariantCulture) : "");
        Add("COMMENT", track.Url);
        if (cover is not null)
        {
            var picture = new TagLib.Flac.Picture(new TagLib.Picture(new TagLib.ByteVector(cover)) { Type = TagLib.PictureType.FrontCover, Description = "Cover" });
            Add("METADATA_BLOCK_PICTURE", Convert.ToBase64String(picture.Render().Data));
        }
        var path = Path.Combine(work, "tags.txt");
        await File.WriteAllTextAsync(path, text.ToString(), token);
        return path;
    }

    private static Task<TimeSpan> TagAsync(string path, Track track, byte[]? cover, AudioFormat format, CancellationToken token) =>
        Task.Run(() =>
        {
            using var file = TagLib.File.Create(path);
            if (format == AudioFormat.Opus) return file.Properties.Duration;
            var tag = file.Tag;
            tag.Title = track.Title;
            tag.Performers = [.. track.Artists];
            tag.Album = track.Album.Length > 0 ? track.Album : null;
            tag.AlbumArtists = track.AlbumArtist.Length > 0 ? [track.AlbumArtist] : [];
            tag.Track = (uint)track.AlbumTrack;
            tag.Year = (uint)track.Year;
            tag.Comment = track.Url;
            if (cover is not null)
                tag.Pictures = [new TagLib.Picture(new TagLib.ByteVector(cover)) { Type = TagLib.PictureType.FrontCover, Description = "Cover" }];
            file.Save();
            return file.Properties.Duration;
        }, token);

    public static string Extension(AudioFormat format) => format switch
    {
        AudioFormat.M4a => ".m4a", AudioFormat.Mp3 => ".mp3", _ => ".opus",
    };

    public static string SafeName(string name, int limit = 140)
    {
        name = BadNameCharacters().Replace(name, "_").Trim();
        if (name.Length > limit) name = name[..limit];
        name = name.TrimEnd(' ', '.', ',');
        return name.Length == 0 ? "Untitled" : name;
    }
}
