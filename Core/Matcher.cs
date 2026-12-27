using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MusicResolver.Core;

/// <summary>Finds the YouTube upload with the same name and the same length as a Spotify song.</summary>
public sealed partial class Matcher
{
    private readonly YouTubeSearch _youtube;
    private readonly MatchCache _cache;
    public Matcher(YouTubeSearch youtube, MatchCache cache) => (_youtube, _cache) = (youtube, cache);

    /// <summary>YouTube rounds lengths to whole seconds, so allow a little slack on "the same length".</summary>
    private const double SameLengthSeconds = 3;

    // Words that mean "a different recording" when only one of the two titles has them.
    private static readonly string[] VersionWords =
    [
        "live", "cover", "karaoke", "instrumental", "remix", "acoustic", "nightcore", "slowed", "sped", "reverb",
        "8d", "demo", "reaction", "loop", "hour", "extended", "edit", "solo", "rock", "piano", "tutorial", "mashup", "reprise",
    ];
    private static readonly HashSet<string> Filler =
        ["official", "audio", "video", "music", "lyric", "lyrics", "hd", "4k", "hq", "uhd", "visualizer", "remaster", "remastered", "explicit", "clean", "topic"];

    [GeneratedRegex(@"[\(\[](?:feat|ft|featuring|with|from)\b[^\)\]]*[\)\]]|\s-\s(?:\d{4}\s)?remaster(?:ed)?.*$", RegexOptions.IgnoreCase)]
    private static partial Regex Credits();

    /// <returns>Candidates, best first. Empty when YouTube had nothing at all.</returns>
    public async Task<List<Candidate>> FindAsync(Track track, CancellationToken token)
    {
        if (_cache.Get(track) is { } known) return known;
        var query = $"{track.Title} {track.Artists.FirstOrDefault()}".Trim();
        var candidates = await _youtube.SongsAsync(query, token);
        Rank(track, candidates);
        if (!candidates.Any(c => c.Quality == MatchQuality.Exact))
        {
            candidates.AddRange(await _youtube.VideosAsync(query, token));
            Rank(track, candidates);
        }
        var best = candidates.DistinctBy(c => c.VideoId)
            .OrderByDescending(c => c.Quality).ThenByDescending(c => c.Score).Take(8).ToList();
        _cache.Put(track, best);
        return best;
    }

    private static void Rank(Track track, List<Candidate> candidates)
    {
        foreach (var candidate in candidates) Score(track, candidate);
    }

    public static void Score(Track track, Candidate candidate)
    {
        var title = TitleSimilarity(track, candidate.Title);
        var artist = ArtistSimilarity(track, candidate);
        candidate.Difference = candidate.Duration - track.Duration;
        var off = Math.Abs(candidate.Difference.TotalSeconds);

        var wanted = Words(track.Title);
        var offered = Words(candidate.Title);
        var versionMismatch = VersionWords.Any(w => wanted.Contains(w) != offered.Contains(w));

        candidate.Score = 0.40 * title + 0.30 * Math.Max(0, 1 - Math.Max(0, off - 1) / 10) + 0.25 * artist
            + (candidate.IsSong ? 0.05 : 0) - (versionMismatch ? 0.25 : 0);
        candidate.Quality = candidate.Duration == TimeSpan.Zero ? MatchQuality.Rejected
            : title >= 0.85 && off <= SameLengthSeconds && artist > 0 && !versionMismatch ? MatchQuality.Exact
            : title >= 0.60 && off <= 15 && (artist > 0 || off <= SameLengthSeconds) ? MatchQuality.Close
            : MatchQuality.Rejected;
    }

    private static double TitleSimilarity(Track track, string offered)
    {
        var artistWords = track.Artists.SelectMany(Words).ToHashSet();
        var best = 0.0;
        foreach (var wanted in new[] { Words(track.Title), Words(Credits().Replace(track.Title, "")) })
        {
            if (wanted.Count == 0) continue;
            foreach (var version in new[] { offered, Credits().Replace(offered, "") })
            {
                var plain = Words(version);
                // "Helluva Boss - Rope (Lyrics)" should compare as "Rope".
                var bare = plain.Where(w => wanted.Contains(w) || (!artistWords.Contains(w) && !Filler.Contains(w))).ToList();
                best = Math.Max(best, Math.Max(Similarity(wanted, plain), Similarity(wanted, bare)));
            }
        }
        return best;
    }

    private static double ArtistSimilarity(Track track, Candidate candidate)
    {
        if (track.Artists.Count == 0) return 0.5;
        var text = $" {string.Join(' ', Words(candidate.Channel + " " + candidate.Title))} ";
        var found = track.Artists.Count(a => text.Contains($" {string.Join(' ', Words(a))} ", StringComparison.Ordinal));
        return found == 0 ? 0 : 0.7 + 0.3 * found / track.Artists.Count;
    }

    private static double Similarity(List<string> left, List<string> right)
    {
        var a = string.Join(' ', left);
        var b = string.Join(' ', right);
        if (a.Length == 0 || b.Length == 0) return 0;
        return 1 - Levenshtein(a, b) / (double)Math.Max(a.Length, b.Length);
    }

    private static List<string> Words(string text)
    {
        var builder = new StringBuilder();
        foreach (var c in text.Normalize(NormalizationForm.FormKD))
        {
            if (char.IsLetterOrDigit(c)) builder.Append(char.ToLowerInvariant(c));
            else if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark || c is '\'' or '’' or '‘' or '.' or '*') continue;
            else if (c == '&') builder.Append(" and ");
            else builder.Append(' ');
        }
        return [.. builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)];
    }

    private static int Levenshtein(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var diagonal = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var next = Math.Min(Math.Min(row[j], row[j - 1]) + 1, diagonal + (a[i - 1] == b[j - 1] ? 0 : 1));
                (diagonal, row[j]) = (row[j], next);
            }
        }
        return row[b.Length];
    }
}
