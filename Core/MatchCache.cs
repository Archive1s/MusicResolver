using System.IO;
using System.Text.Json;

namespace MusicResolver.Core;

/// <summary>Remembers what YouTube offered for each Spotify song, so opening a link again needs no new searches.</summary>
public sealed class MatchCache
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(30);
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MusicResolver", "matches.json");
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Entry> _entries = Load();

    public sealed record Entry(DateTime Found, List<Candidate> Candidates);

    public List<Candidate>? Get(Track track)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(track.Id, out var entry) || DateTime.UtcNow - entry.Found > Lifetime) return null;
            foreach (var candidate in entry.Candidates) Matcher.Score(track, candidate);
            return entry.Candidates;
        }
    }

    public void Put(Track track, List<Candidate> candidates)
    {
        if (candidates.Count > 0) lock (_lock) _entries[track.Id] = new Entry(DateTime.UtcNow, candidates);
    }

    public void Save()
    {
        try
        {
            lock (_lock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(_entries));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static Dictionary<string, Entry> Load()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(FilePath)) ?? []; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return []; }
    }
}
