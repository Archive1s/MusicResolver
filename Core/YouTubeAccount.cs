using System.Diagnostics;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MusicResolver.Core;

/// <summary>
/// The app's own YouTube sign-in. The user signs in on Google's page in a normal Chrome window that uses a separate
/// profile folder, and Chrome then hands over that profile's YouTube cookies. The user's own Chrome profiles are never
/// touched, and the app never sees the password.
/// </summary>
public sealed class YouTubeAccount
{
    private const string SignInPage = "https://accounts.google.com/ServiceLogin?service=youtube&continue=https%3A%2F%2Fwww.youtube.com%2F";
    private readonly string _root;
    private readonly string _profile;
    private readonly string _store;

    public YouTubeAccount(string? root = null)
    {
        _root = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MusicResolver");
        _profile = Path.Combine(_root, "YouTubeSignIn");
        _store = Path.Combine(_root, "youtube.dat");
        try { Cookies = File.Exists(_store) ? ProxyChoice.Unprotect(File.ReadAllText(_store)) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>YouTube cookies in cookies.txt form, or null when signed out. Encrypted on disk for this Windows account.</summary>
    public string? Cookies { get; private set; }

    /// <summary>Opens the sign-in window, waits for it to be closed, and returns whether the user ended up signed in.</summary>
    public async Task<bool> SignInAsync(CancellationToken token)
    {
        using (var window = Launch("--new-window", SignInPage)) await window.WaitForExitAsync(token);
        var cookies = await ReadCookiesAsync(token);
        if (cookies is null) return false;
        File.WriteAllText(_store, ProxyChoice.Protect(cookies));
        Cookies = cookies;
        return true;
    }

    public void SignOut()
    {
        Cookies = null;
        try
        {
            File.Delete(_store);
            if (Directory.Exists(_profile)) Directory.Delete(_profile, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private Process Launch(params string[] arguments)
    {
        Directory.CreateDirectory(_profile);
        var info = new ProcessStartInfo(ChromeProfiles.Executable ?? throw new FileNotFoundException("Chrome isn't installed."));
        foreach (var argument in (string[])[$"--user-data-dir={_profile}", "--no-first-run", "--no-default-browser-check", "--disable-background-mode", .. arguments])
            info.ArgumentList.Add(argument);
        return Process.Start(info)!;
    }

    /// <summary>Asks Chrome itself for the cookies, since only Chrome can decrypt them.</summary>
    private async Task<string?> ReadCookiesAsync(CancellationToken token)
    {
        var portFile = Path.Combine(_profile, "DevToolsActivePort");
        File.Delete(portFile);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        using var chrome = Launch("--headless=new", "--remote-debugging-port=0", "about:blank");
        try
        {
            string[] address;
            while ((address = ReadLines(portFile)).Length < 2) await Task.Delay(150, limit.Token);
            using var socket = new ClientWebSocket();
            await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{address[0]}{address[1]}"), limit.Token);
            var reply = await AskAsync(socket, 1, "Storage.getCookies", limit.Token);
            var cookies = ToCookieFile(reply["result"]?["cookies"] as JsonArray ?? []);
            await AskAsync(socket, 2, "Browser.close", limit.Token);
            await chrome.WaitForExitAsync(limit.Token);
            return cookies;
        }
        finally
        {
            if (!chrome.HasExited) chrome.Kill(entireProcessTree: true);
        }
    }

    private static string[] ReadLines(string path)
    {
        try { return File.Exists(path) ? File.ReadAllLines(path) : []; }
        catch (IOException) { return []; }
    }

    private static async Task<JsonNode> AskAsync(ClientWebSocket socket, int id, string method, CancellationToken token)
    {
        await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new { id, method }), WebSocketMessageType.Text, true, token);
        var buffer = new byte[64 * 1024];
        while (true)
        {
            using var message = new MemoryStream();
            WebSocketReceiveResult part;
            do
            {
                part = await socket.ReceiveAsync(buffer, token);
                if (part.MessageType == WebSocketMessageType.Close) return new JsonObject();
                message.Write(buffer, 0, part.Count);
            } while (!part.EndOfMessage);
            if (JsonNode.Parse(message.ToArray()) is { } reply && reply["id"]?.GetValue<int>() == id) return reply;
        }
    }

    /// <summary>Keeps only YouTube's cookies. Returns null when none of them belong to a signed-in account.</summary>
    internal static string? ToCookieFile(JsonArray cookies)
    {
        var text = new StringBuilder("# Netscape HTTP Cookie File\n");
        var signedIn = false;
        foreach (var cookie in cookies)
        {
            var domain = cookie!["domain"]!.ToString();
            if (domain != "youtube.com" && !domain.EndsWith(".youtube.com", StringComparison.Ordinal)) continue;
            var name = cookie["name"]!.ToString();
            signedIn |= name == "LOGIN_INFO";
            var expires = Math.Max(0, (long)cookie["expires"]!.GetValue<double>());
            text.Append(string.Join('\t', domain, domain[0] == '.' ? "TRUE" : "FALSE", cookie["path"], cookie["secure"]!.GetValue<bool>() ? "TRUE" : "FALSE",
                expires, name, cookie["value"])).Append('\n');
        }
        return signedIn ? text.ToString() : null;
    }
}
