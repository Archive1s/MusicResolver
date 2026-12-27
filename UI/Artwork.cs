using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MusicResolver.UI;

/// <summary>Loads pictures off the UI thread, scaled to the size they are shown at.</summary>
public static class Artwork
{
    private static readonly ConcurrentDictionary<(string, int), Lazy<Task<ImageSource?>>> Cache = new();

    public static Task<ImageSource?> LoadAsync(HttpClient http, string url, int width) =>
        url.Length == 0 ? Task.FromResult<ImageSource?>(null)
        : Cache.GetOrAdd((url, width), key => new(() => FetchAsync(http, key.Item1, key.Item2))).Value;

    public static ImageSource? FromFile(string? path, int width)
    {
        try { return path is null ? null : Decode(File.ReadAllBytes(path), width); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }

    private static async Task<ImageSource?> FetchAsync(HttpClient http, string url, int width)
    {
        try
        {
            var bytes = await http.GetByteArrayAsync(url).ConfigureAwait(false);
            return await Task.Run(() => Decode(bytes, width)).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or NotSupportedException)
        {
            Cache.TryRemove((url, width), out _);
            return null;
        }
    }

    private static ImageSource Decode(byte[] bytes, int width)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = width;
        image.StreamSource = new MemoryStream(bytes);
        image.EndInit();
        image.Freeze();
        return image;
    }

    /// <summary>Spotify names each cover size with a prefix; list rows only need the 300 px one.</summary>
    public static string Small(string url) => url.Replace("ab67616d0000b273", "ab67616d00001e02");
}
