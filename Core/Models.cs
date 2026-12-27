namespace MusicResolver.Core;

public sealed class SpotifyCollection
{
    public required string Kind { get; init; }
    public required string Id { get; init; }
    public required string Title { get; init; }
    public string Owner { get; init; } = "";
    public string ImageUrl { get; init; } = "";
    /// <summary>Dominant cover colour as 0xRRGGBB, or null when Spotify did not supply one.</summary>
    public int? Color { get; init; }
    public List<Track> Tracks { get; } = [];
    /// <summary>Spotify's public page lists at most 100 songs.</summary>
    public bool MayBeTruncated { get; init; }
}

public sealed class Track
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public List<string> Artists { get; init; } = [];
    public string ArtistText => string.Join(", ", Artists);
    public TimeSpan Duration { get; init; }
    public int Position { get; init; }
    public string ImageUrl { get; set; } = "";
    public string Album { get; set; } = "";
    public string AlbumArtist { get; set; } = "";
    public int AlbumTrack { get; set; }
    public int Year { get; set; }
    public string Url => $"https://open.spotify.com/track/{Id}";
}

public enum MatchQuality { Rejected, Close, Exact }

public sealed class Candidate
{
    public required string VideoId { get; init; }
    public required string Title { get; init; }
    public string Channel { get; init; } = "";
    public string Album { get; init; } = "";
    public TimeSpan Duration { get; init; }
    /// <summary>True for a YouTube Music catalogue song rather than an uploaded video.</summary>
    public bool IsSong { get; init; }
    public string Url => $"https://www.youtube.com/watch?v={VideoId}";

    public double Score { get; set; }
    public MatchQuality Quality { get; set; }
    public TimeSpan Difference { get; set; }
}

public enum AudioFormat { M4a, Mp3, Opus }

public static class Format
{
    public static string Clock(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";

    public static string LengthNote(TimeSpan difference)
    {
        var seconds = (int)Math.Round(Math.Abs(difference.TotalSeconds));
        if (seconds <= 1) return "same length";
        return $"{seconds}s {(difference > TimeSpan.Zero ? "longer" : "shorter")}";
    }
}
