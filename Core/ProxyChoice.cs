using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace MusicResolver.Core;

/// <summary>The proxy every request goes through. It can be changed while the app is running.</summary>
public sealed class ProxyChoice : IWebProxy, ICredentials
{
    private static readonly string[] Schemes = ["http", "https", "socks4", "socks5"];
    private volatile Uri? _address;

    /// <summary>Full proxy address including any login, or null for a direct connection.</summary>
    public Uri? Address { get => _address; set => _address = value; }

    ICredentials? IWebProxy.Credentials { get => this; set { } }
    public Uri? GetProxy(Uri destination) => _address is { } a ? new UriBuilder(a) { UserName = "", Password = "" }.Uri : null;
    public bool IsBypassed(Uri host) => _address is null;

    public NetworkCredential? GetCredential(Uri uri, string authType)
    {
        if (_address is not { UserInfo.Length: > 0 } a) return null;
        var parts = a.UserInfo.Split(':', 2);
        return new NetworkCredential(Uri.UnescapeDataString(parts[0]), parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : "");
    }

    /// <summary>Accepts "host:port", the "host:port:user:password" form proxy sites export, or a full http, https, socks4 or socks5 address.</summary>
    public static Uri? Parse(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return null;
        if (!text.Contains("://") && text.Split(':', 4) is [var host, var port, var user, var password])
            text = $"{host}:{port}".Insert(0, $"{Uri.EscapeDataString(user)}:{Uri.EscapeDataString(password)}@");
        if (!text.Contains("://")) text = "http://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && Schemes.Contains(uri.Scheme) && uri.Host.Length > 0 && uri.Port > 0 ? uri : null;
    }

    /// <summary>Address without the login, for showing on screen.</summary>
    public static string Label(Uri uri) => $"{uri.Host}:{uri.Port}";

    // Proxy addresses can hold passwords, so they are encrypted for this Windows account before being saved.
    public static string Protect(string value) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser));

    public static string? Unprotect(string value)
    {
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(value), null, DataProtectionScope.CurrentUser)); }
        catch (Exception e) when (e is CryptographicException or FormatException) { return null; }
    }
}
