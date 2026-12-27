using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MusicResolver.Core;

/// <summary>Searches YouTube Music's song catalogue and YouTube videos directly over HTTP.</summary>
public sealed partial class YouTubeSearch
{
    private readonly HttpClient _http;
    private readonly Pace _pace;
    public YouTubeSearch(HttpClient http, Pace pace) => (_http, _pace) = (http, pace);

    [GeneratedRegex(@"^(?:\d+:)?\d{1,2}:\d{2}$")]
    private static partial Regex ClockText();

    public async Task<List<Candidate>> SongsAsync(string query, CancellationToken token)
    {
        var root = await PostAsync("https://music.youtube.com", "WEB_REMIX", "1.20261201.01.00", query, "EgWKAQIIAWoKEAkQBRAKEAMQBA==", token);
        var results = new List<Candidate>();
        foreach (var item in Find(root, "musicResponsiveListItemRenderer"))
        {
            var columns = (item["flexColumns"] as JsonArray)?
                .Select(c => c?["musicResponsiveListItemFlexColumnRenderer"]?["text"]?["runs"] as JsonArray).ToList();
            var id = item["playlistItemData"]?["videoId"]?.ToString();
            if (id is null || columns is not { Count: >= 2 }) continue;
            var details = columns[1]?.OfType<JsonNode>().ToList() ?? [];
            string Linked(string prefix) => string.Join(", ", details
                .Where(r => r["navigationEndpoint"]?["browseEndpoint"]?["browseId"]?.ToString().StartsWith(prefix) == true)
                .Select(r => r["text"]?.ToString()));
            results.Add(new Candidate
            {
                VideoId = id, Title = Join(columns[0]), IsSong = true, Album = Linked("MPREb"),
                // Not every artist is a link, so use everything before the first bullet.
                Channel = Join(columns[1]).Split(" • ")[0],
                Duration = Parse(details.Select(r => r["text"]?.ToString() ?? "").LastOrDefault(t => ClockText().IsMatch(t))),
            });
        }
        return results;
    }

    public async Task<List<Candidate>> VideosAsync(string query, CancellationToken token)
    {
        var root = await PostAsync("https://www.youtube.com", "WEB", "2.20261201.01.00", query, "EgIQAQ==", token);
        return Find(root, "videoRenderer").Where(v => v["videoId"] is not null).Select(v => new Candidate
        {
            VideoId = v["videoId"]!.ToString(), Title = Join(v["title"]?["runs"] as JsonArray),
            Channel = Join(v["ownerText"]?["runs"] as JsonArray), Duration = Parse(v["lengthText"]?["simpleText"]?.ToString()),
        }).ToList();
    }

    private async Task<JsonNode?> PostAsync(string site, string client, string version, string query, string filter, CancellationToken token)
    {
        for (var attempt = 1; ; attempt++)
        {
            await _pace.WaitTurnAsync(token);
            using var request = new HttpRequestMessage(HttpMethod.Post, site + "/youtubei/v1/search?prettyPrint=false")
            {
                Content = JsonContent.Create(new
                {
                    context = new { client = new { clientName = client, clientVersion = version, hl = "en", gl = "US" } },
                    query, @params = filter,
                }),
            };
            request.Headers.Add("Origin", site);
            using var response = await _http.SendAsync(request, token);
            if (response.IsSuccessStatusCode)
            {
                _pace.Succeeded();
                return JsonNode.Parse(await response.Content.ReadAsStringAsync(token));
            }
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            {
                if (!_pace.TakeBreak()) throw new ThrottledException();
                attempt = 0;
                continue;
            }
            if (attempt == 3) throw new InvalidOperationException($"YouTube search isn't responding (error {(int)response.StatusCode}).");
            await Task.Delay(TimeSpan.FromSeconds(3 * attempt), token);
        }
    }

    private static IEnumerable<JsonNode> Find(JsonNode? node, string name)
    {
        if (node is JsonObject obj)
        {
            foreach (var (key, value) in obj)
            {
                if (key == name && value is not null) yield return value;
                else foreach (var found in Find(value, name)) yield return found;
            }
        }
        else if (node is JsonArray array)
            foreach (var child in array)
                foreach (var found in Find(child, name)) yield return found;
    }

    private static string Join(JsonArray? runs) => string.Concat(runs?.Select(r => r?["text"]?.ToString()) ?? []);

    private static TimeSpan Parse(string? clock) =>
        (clock ?? "").Split(':').Aggregate(TimeSpan.Zero, (total, part) =>
            total * 60 + TimeSpan.FromSeconds(int.TryParse(part, out var value) ? value : 0));
}
