using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MusicResolver.Core;

/// <summary>Reads Spotify's public web pages. No login, API key or token is used.</summary>
public sealed partial class SpotifyClient
{
    private const int PageLimit = 100;
    private readonly HttpClient _http;

    public SpotifyClient(HttpClient http) => _http = http;

    [GeneratedRegex(@"(?:open\.spotify\.com/(?:intl-[\w-]+/)?(?:embed/)?|spotify:)(track|playlist|album)[/:]([A-Za-z0-9]{10,})", RegexOptions.IgnoreCase)]
    private static partial Regex Link();
    [GeneratedRegex(@"^(?:https?://)?spotify\.link/\w+", RegexOptions.IgnoreCase)]
    private static partial Regex ShortLink();
    [GeneratedRegex("<script[^>]*id=\"__NEXT_DATA__\"[^>]*>(.*?)</script>", RegexOptions.Singleline)]
    private static partial Regex NextData();
    [GeneratedRegex("<meta (?:property|name)=\"([^\"]+)\" content=\"([^\"]*)\"")]
    private static partial Regex Meta();
    [GeneratedRegex(@" · [^·]+ · \d{4}$")]
    private static partial Regex DescriptionTail();

    public static bool LooksLikeLink(string text) => Link().IsMatch(text) || ShortLink().IsMatch(text.Trim());

    public async Task<SpotifyCollection> LoadAsync(string text, CancellationToken token)
    {
        text = text.Trim();
        var match = Link().Match(text);
        if (!match.Success && ShortLink().IsMatch(text))
        {
            var url = text.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? text : "https://" + text;
            using var response = await _http.GetAsync(url, token);
            match = Link().Match(response.RequestMessage?.RequestUri?.ToString() ?? "");
            if (!match.Success) match = Link().Match(await response.Content.ReadAsStringAsync(token));
        }
        if (!match.Success)
            throw new InvalidOperationException("That isn't a Spotify link. Paste a link to a song, album or playlist.");

        var kind = match.Groups[1].Value.ToLowerInvariant();
        var id = match.Groups[2].Value;
        var data = NextData().Match(await GetAsync($"https://open.spotify.com/embed/{kind}/{id}", token));
        var entity = data.Success ? JsonNode.Parse(data.Groups[1].Value)?["props"]?["pageProps"]?["state"]?["data"]?["entity"] : null;
        if (entity is null)
            throw new InvalidOperationException($"Spotify has no public page for this {kind}. If it's private, make it public and try again.");

        var title = Text(entity["name"]);
        var image = LargestImage(entity);
        var owner = kind == "track" ? string.Join(", ", ArtistsOf(entity)) : Text(entity["subtitle"]);
        var items = entity["trackList"] as JsonArray;
        var collection = new SpotifyCollection
        {
            Kind = kind, Id = id, Title = title, Owner = owner, ImageUrl = image, Color = ColorOf(entity),
            MayBeTruncated = items?.Count >= PageLimit,
        };

        if (kind == "track")
        {
            collection.Tracks.Add(new Track
            {
                Id = id, Title = title, Artists = ArtistsOf(entity), Duration = DurationOf(entity), Position = 1, ImageUrl = image,
            });
            return collection;
        }

        var year = Year(Text(entity["releaseDate"]?["isoString"]));
        foreach (var item in items ?? [])
        {
            var trackId = Text(item?["uri"]).Split(':').Last();
            if (item is null || Text(item["entityType"]) != "track" || trackId.Length == 0) continue;
            var track = new Track
            {
                Id = trackId, Title = Text(item["title"]), Artists = ArtistsOf(item), Duration = DurationOf(item),
                Position = collection.Tracks.Count + 1,
            };
            if (kind == "album")
            {
                (track.Album, track.AlbumArtist, track.AlbumTrack, track.Year, track.ImageUrl) = (title, owner, track.Position, year, image);
            }
            collection.Tracks.Add(track);
        }
        if (collection.Tracks.Count == 0) throw new InvalidOperationException($"This {kind} has no songs Spotify will show publicly.");
        return collection;
    }

    /// <summary>Adds the album, track number, year and cover that playlist listings leave out.</summary>
    public async Task FillDetailsAsync(Track track, CancellationToken token)
    {
        if (track.Album.Length > 0) return;
        var html = await GetAsync(track.Url, token);
        var tags = Meta().Matches(html).GroupBy(m => m.Groups[1].Value)
            .ToDictionary(g => g.Key, g => WebUtility.HtmlDecode(g.First().Groups[2].Value));
        string Tag(string name) => tags.GetValueOrDefault(name, "");

        // "Artist One, Artist Two · Album · Song · 2025"
        var description = Tag("og:description");
        var artists = Tag("music:musician_description") + " · ";
        if (description.StartsWith(artists, StringComparison.Ordinal) && DescriptionTail().IsMatch(description))
        {
            var album = DescriptionTail().Replace(description[artists.Length..], "");
            // A description without an album leaves only "Song · 2025", which has no separator to strip.
            if (description.Length > artists.Length + album.Length) track.Album = album;
        }
        if (int.TryParse(Tag("music:album:track"), out var number)) track.AlbumTrack = number;
        if (Tag("music:release_date") is { Length: > 0 } released) track.Year = Year(released);
        if (Tag("og:image") is { Length: > 0 } image) track.ImageUrl = image;
        if (track.AlbumArtist.Length == 0) track.AlbumArtist = track.Artists.FirstOrDefault() ?? "";
    }

    private async Task<string> GetAsync(string url, CancellationToken token)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var response = await _http.GetAsync(url, token);
            if (response.IsSuccessStatusCode) return await response.Content.ReadAsStringAsync(token);
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new InvalidOperationException("Spotify can't find that link. Check that it was copied in full.");
            if (attempt == 3) throw new InvalidOperationException($"Spotify isn't responding right now (error {(int)response.StatusCode}). Try again in a minute.");
            var wait = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(2 * attempt);
            await Task.Delay(wait < TimeSpan.FromSeconds(20) ? wait : TimeSpan.FromSeconds(20), token);
        }
    }

    private static List<string> ArtistsOf(JsonNode entity)
    {
        if (entity["artists"] is JsonArray { Count: > 0 } list) return list.Select(a => Text(a?["name"])).Where(n => n.Length > 0).ToList();
        // Listings join names with a comma and a non-breaking space, so "Tyler, The Creator" stays in one piece.
        return (entity["subtitle"]?.ToString() ?? "").Split(",\u00A0", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    private static string LargestImage(JsonNode entity)
    {
        var images = entity["visualIdentity"]?["image"] as JsonArray;
        var best = images?.OrderByDescending(i => (int?)i?["maxHeight"] ?? 0).FirstOrDefault()?["url"];
        return Text(best ?? entity["coverArt"]?["sources"]?.AsArray().LastOrDefault()?["url"]);
    }

    private static int? ColorOf(JsonNode entity) =>
        entity["visualIdentity"]?["backgroundBase"] is { } c && c["red"] is not null
            ? ((int)c["red"]! << 16) | ((int)c["green"]! << 8) | (int)c["blue"]! : null;

    private static TimeSpan DurationOf(JsonNode entity) => TimeSpan.FromMilliseconds((double?)entity["duration"] ?? 0);
    private static int Year(string date) => date.Length >= 4 && int.TryParse(date[..4], out var year) ? year : 0;
    private static string Text(JsonNode? node) => node?.ToString().Replace('\u00A0', ' ').Trim() ?? "";
}
