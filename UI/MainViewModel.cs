using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows.Media;
using System.Windows.Shell;
using Microsoft.Win32;
using MusicResolver.Core;

namespace MusicResolver.UI;

public sealed class MainViewModel : Observable
{
    private const int ParallelDetails = 5;
    private const int ParallelLookups = 3;
    private const int ParallelDownloads = 2;
    /// <summary>Gap between searches. Faster than this and YouTube starts refusing long playlists.</summary>
    private static readonly TimeSpan SearchGap = TimeSpan.FromMilliseconds(900);
    private static readonly Color DefaultTint = Color.FromRgb(0x3A, 0x3F, 0x5C);

    private readonly HttpClient _http;
    private readonly SpotifyClient _spotify;
    private readonly Matcher _matcher;
    private readonly Downloader _downloader;
    private readonly Settings _settings = Settings.Load();
    private readonly ProxyChoice _proxy = new();
    private readonly YouTubeAccount _account = new();
    /// <summary>Songs that failed only because YouTube wants a signed-in account.</summary>
    private readonly HashSet<SongRow> _needSignIn = [];
    private readonly Pace _pace = new(SearchGap);
    private readonly MatchCache _cache = new();
    private readonly SemaphoreSlim _slots = new(ParallelDownloads);

    private CancellationTokenSource _session = new();
    private SpotifyCollection? _collection;
    private string _link = "", _error = "", _notice = "", _profileNote = "";
    private bool _isLoading, _isUpdating, _isSigningIn;
    private ImageSource? _cover, _backdrop;
    private Color _tint = DefaultTint;
    private ProfileRow? _profile;

    public MainViewModel()
    {
        _http = new HttpClient(new SocketsHttpHandler
        {
            Proxy = _proxy,
            UseProxy = true,
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        }) { Timeout = TimeSpan.FromSeconds(30) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; MusicResolver/3.0)");
        _spotify = new SpotifyClient(_http);
        _matcher = new Matcher(new YouTubeSearch(_http, _pace), _cache);
        _downloader = new Downloader(_http, _proxy);
        _downloader.ProfileLocked += _ => App.Current.Dispatcher.BeginInvoke(() =>
            ProfileNote = "Chrome won't share this profile's sign-in with other programs. Use Sign in to YouTube below instead.");

        LoadCommand = new Command(() => _ = LoadAsync(), () => !IsLoading);
        DownloadAllCommand = new Command(() => { if (AllSaved) OpenFolder(); else DownloadAll(); }, () => AllSaved || Songs.Any(CanDownload));
        HomeCommand = new Command(GoHome, () => HasCollection && !IsDownloading);
        OpenRecentCommand = new Command(p => OpenRecent((RecentRow)p!), () => !IsLoading);
        CancelCommand = new Command(CancelDownloads);
        RowCommand = new Command(p => RunRow((SongRow)p!));
        OpenFolderCommand = new Command(OpenFolder);
        ChooseFolderCommand = new Command(ChooseFolder);
        ChooseCookiesCommand = new Command(ChooseCookies);
        ClearCookiesCommand = new Command(() => { SetCookies(null); });
        SignInCommand = new Command(() => _ = SignInAsync(), () => !_isSigningIn);
        SignOutCommand = new Command(SignOut, () => !_isSigningIn && !IsDownloading);
        AddProxyCommand = new Command(AddProxy);
        RemoveProxyCommand = new Command(p => RemoveProxy((ProxyRow)p!));
        LoadProxies();
        UpdateCommand = new Command(() => _ = UpdateAsync(), () => !_isUpdating && !IsDownloading);
        CloseNoticeCommand = new Command(() => { Notice = ""; });
        ReloadProfiles();
        ShowRecent();
        _ = PrepareToolsAsync();
    }

    public ObservableCollection<SongRow> Songs { get; } = [];
    public ObservableCollection<ProfileRow> Profiles { get; } = [];

    public Command LoadCommand { get; }
    public Command DownloadAllCommand { get; }
    public Command HomeCommand { get; }
    public Command OpenRecentCommand { get; }
    public ObservableCollection<RecentRow> Recent { get; } = [];
    public bool HasRecent => Recent.Count > 0;
    private bool AllSaved => Songs.Count > 0 && Songs.All(s => s.State == SongState.Saved);
    public Command CancelCommand { get; }
    public Command RowCommand { get; }
    public Command OpenFolderCommand { get; }
    public Command ChooseFolderCommand { get; }
    public Command ChooseCookiesCommand { get; }
    public Command ClearCookiesCommand { get; }
    public Command SignInCommand { get; }
    public Command SignOutCommand { get; }
    public Command AddProxyCommand { get; }
    public Command RemoveProxyCommand { get; }
    public Command UpdateCommand { get; }
    public Command CloseNoticeCommand { get; }

    /// <summary>Asks the window to show the match picker for a song.</summary>
    public event Action<SongRow>? PickRequested;

    public string Link { get => _link; set { if (Set(ref _link, value)) Error = ""; } }
    public string Error { get => _error; private set => Set(ref _error, value); }
    public string Notice { get => _notice; private set => Set(ref _notice, value); }
    public bool IsLoading { get => _isLoading; private set => Set(ref _isLoading, value); }
    public bool HasCollection => _collection is not null;
    public string Title => _collection?.Title ?? "";
    public ImageSource? Cover { get => _cover; private set => Set(ref _cover, value); }
    /// <summary>A tiny copy of the cover; stretched across the window it becomes a soft blur at no cost.</summary>
    public ImageSource? Backdrop { get => _backdrop; private set => Set(ref _backdrop, value); }
    public Color Tint { get => _tint; private set { if (Set(ref _tint, value)) Raise(nameof(Accent)); } }

    /// <summary>The cover's hue, tuned to read clearly on the dark background.</summary>
    public Brush Accent
    {
        get
        {
            // Keep the hue, but bring saturation and lightness into a range that glows without washing out.
            double r = Tint.R / 255.0, g = Tint.G / 255.0, b = Tint.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), spread = max - min;
            var hue = spread == 0 ? 0 : max == r ? (g - b) / spread % 6 : max == g ? (b - r) / spread + 2 : (r - g) / spread + 4;
            var light = (max + min) / 2;
            var saturation = spread == 0 ? 0 : spread / (1 - Math.Abs(2 * light - 1));
            if (saturation > 0.12) saturation = Math.Clamp(saturation, 0.6, 0.95);
            light = 0.68;
            byte Channel(double n)
            {
                var k = (n + hue * 2 + 24) % 12;
                return (byte)Math.Round(255 * (light - saturation * Math.Min(light, 1 - light) * Math.Max(-1, Math.Min(k - 3, Math.Min(9 - k, 1)))));
            }
            var brush = new SolidColorBrush(Color.FromRgb(Channel(0), Channel(8), Channel(4)));
            brush.Freeze();
            return brush;
        }
    }

    public string Byline => _collection switch
    {
        null => "",
        { Kind: "track" } c => c.Owner,
        { Kind: "album" } c => $"Album by {c.Owner}",
        var c => $"Playlist by {c.Owner}",
    };

    public string Summary
    {
        get
        {
            if (_collection is null) return "";
            var total = TimeSpan.FromTicks(_collection.Tracks.Sum(t => t.Duration.Ticks));
            var length = total.TotalHours >= 1 ? $"{(int)total.TotalHours} hr {total.Minutes} min" : $"{total.Minutes} min {total.Seconds} sec";
            var parts = new List<string> { Songs.Count == 1 ? "1 song" : $"{Songs.Count} songs", length };
            var looking = Songs.Count(s => s.State == SongState.Matching);
            if (looking > 0) parts.Add(BreakText is { Length: > 0 } pause ? pause : $"{Songs.Count - looking} of {Songs.Count} matched");
            else
            {
                var attention = Songs.Count(s => s.State is SongState.Review or SongState.NoMatch);
                parts.Add(attention == 0 ? "all matched" : $"{attention} to check");
            }
            return string.Join("   ", parts);
        }
    }

    // Downloads ---------------------------------------------------------------------------------

    private readonly HashSet<SongRow> _batch = [];
    public bool IsDownloading => _batch.Any(s => s.IsActive);
    public bool ShowProgress => _batch.Count > 0;
    public double OverallPercent => _batch.Count == 0 ? 0 : _batch.Average(s => s.State switch
    {
        SongState.Saved or SongState.Failed => 100, SongState.Finishing => 97, SongState.Downloading => s.Percent * 0.95, _ => 0,
    });
    public TaskbarItemProgressState TaskbarState => IsDownloading ? TaskbarItemProgressState.Normal : TaskbarItemProgressState.None;
    public double TaskbarValue => OverallPercent / 100;

    public string ProgressText
    {
        get
        {
            var saved = _batch.Count(s => s.State == SongState.Saved);
            var failed = _batch.Count(s => s.State == SongState.Failed);
            var problems = failed == 0 ? "" : $", {failed} failed";
            if (!IsDownloading) return $"{saved} {(saved == 1 ? "song" : "songs")} saved{problems}";
            if (BreakText.Length > 0 && !_batch.Any(s => s.State is SongState.Downloading or SongState.Finishing)) return BreakText;
            return $"Saved {saved} of {_batch.Count}{problems}";
        }
    }

    private string BreakText => _pace.Remaining is { Ticks: > 0 } left ? $"YouTube asked us to slow down. Continuing in {Format.Clock(TimeSpan.FromSeconds(Math.Ceiling(left.TotalSeconds)))}" : "";

    private static bool CanDownload(SongRow s) => s.Match is not null && s.State is SongState.Ready or SongState.Failed;

    private void RaiseProgress() => Raise(nameof(IsDownloading), nameof(ShowProgress), nameof(OverallPercent), nameof(ProgressText),
        nameof(TaskbarState), nameof(TaskbarValue), nameof(DownloadAllText), nameof(Summary));

    public string DownloadAllText
    {
        get
        {
            var count = Songs.Count(CanDownload);
            if (AllSaved) return "Open folder";
            if (IsDownloading && count == 0) return "Downloading";
            return Songs.Count == 1 ? "Download" : count == Songs.Count || count == 0 ? "Download all" : $"Download {count}";
        }
    }

    public async Task LoadAsync()
    {
        if (IsLoading) return;
        if (string.IsNullOrWhiteSpace(Link)) { Error = "Paste a Spotify link first."; return; }
        if (IsDownloading) { Notice = "Finish or cancel the current downloads before opening another link."; return; }

        IsLoading = true;
        Error = "";
        try
        {
            var collection = await _spotify.LoadAsync(Link, CancellationToken.None);
            _session.Cancel();
            _session = new CancellationTokenSource();
            _collection = collection;
            _batch.Clear();
            Songs.Clear();
            Cover = Backdrop = null;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var track in collection.Tracks)
            {
                var stem = Downloader.SafeName($"{track.Title} – {(track.Artists.Count > 0 ? track.ArtistText : "Unknown artist")}");
                var unique = stem;
                for (var n = 2; !names.Add(unique); n++) unique = $"{stem} ({n})";
                Songs.Add(new SongRow(track) { FileStem = unique });
            }
            Tint = collection.Color is { } c ? Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c) : DefaultTint;
            Notice = collection.MayBeTruncated
                ? "Spotify only shows the first 100 songs of a playlist publicly. To get the rest, split it into playlists of 100 or fewer." : "";
            Raise(nameof(HasCollection), nameof(Title), nameof(Byline));
            RaiseProgress();
            _ = PrepareSongsAsync(_session.Token);
            Remember(collection);
            Backdrop = await Artwork.LoadAsync(_http, collection.ImageUrl, 20);
            Cover = await Artwork.LoadAsync(_http, collection.ImageUrl, 480);
        }
        catch (Exception e) when (e is InvalidOperationException or HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            Error = e is InvalidOperationException ? e.Message
                : _proxy.Address is not null ? "Couldn't connect through the proxy. Pick another one, or use a direct connection."
                : "Couldn't reach Spotify. Check your internet connection and try again.";
            if (HasCollection) Notice = Error;
        }
        finally
        {
            IsLoading = false;
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        }
    }

    private void Remember(SpotifyCollection c)
    {
        _settings.Recent.RemoveAll(r => r.Id == c.Id);
        _settings.Recent.Insert(0, new RecentLink(c.Kind, c.Id, c.Title, c.Owner, c.ImageUrl, c.Tracks.Count));
        if (_settings.Recent.Count > 6) _settings.Recent.RemoveRange(6, _settings.Recent.Count - 6);
        _settings.Save();
        ShowRecent();
    }

    private void ShowRecent()
    {
        Recent.Clear();
        foreach (var link in _settings.Recent)
        {
            var row = new RecentRow(link);
            Recent.Add(row);
            _ = Load(row);
        }
        Raise(nameof(HasRecent));
        async Task Load(RecentRow row) => row.Art = await Artwork.LoadAsync(_http, row.Link.ImageUrl, 120);
    }

    private void OpenRecent(RecentRow row)
    {
        Link = $"https://open.spotify.com/{row.Link.Kind}/{row.Link.Id}";
        _ = LoadAsync();
    }

    private void GoHome()
    {
        _session.Cancel();
        _collection = null;
        _batch.Clear();
        Songs.Clear();
        Cover = Backdrop = null;
        Tint = DefaultTint;
        Link = Notice = "";
        _needSignIn.Clear();
        Raise(nameof(OffersSignIn));
        Raise(nameof(HasCollection));
        RaiseProgress();
    }

    private async Task PrepareSongsAsync(CancellationToken token)
    {
        using var gate = new SemaphoreSlim(ParallelLookups);
        // Keeps the countdown moving while YouTube has us waiting.
        var clock = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        clock.Tick += (_, _) => { if (_pace.Remaining > TimeSpan.Zero) RaiseProgress(); };
        clock.Start();
        using var detailsGate = new SemaphoreSlim(ParallelDetails);
        var songs = Songs.ToList();
        foreach (var song in songs) song.Details = LoadDetailsAsync(song, detailsGate, token);
        await Task.WhenAll(songs.Select(async song =>
        {
            await gate.WaitAsync(CancellationToken.None);
            try { if (!token.IsCancellationRequested) await PrepareSongAsync(song, token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            finally { gate.Release(); }
        }));
        await Task.WhenAll(songs.Select(s => s.Details));
        clock.Stop();
        _cache.Save();
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }

    private async Task LoadDetailsAsync(SongRow song, SemaphoreSlim gate, CancellationToken token)
    {
        await gate.WaitAsync(CancellationToken.None);
        try { if (!token.IsCancellationRequested) await _spotify.FillDetailsAsync(song.Track, token); }
        catch (Exception e) when (e is InvalidOperationException or HttpRequestException or OperationCanceledException)
        {
            // The listing already has the name, artists and length, which is all matching needs.
        }
        finally { gate.Release(); }
        if (token.IsCancellationRequested) return;
        if (song.Track.ImageUrl.Length == 0) song.Track.ImageUrl = _collection?.ImageUrl ?? "";
        song.Art = await Artwork.LoadAsync(_http, Artwork.Small(song.Track.ImageUrl), 96);
    }

    private async Task PrepareSongAsync(SongRow song, CancellationToken token)
    {
        // A song that is already on disk doesn't need a search.
        if (File.Exists(PathFor(song)))
        {
            song.SavedPath = PathFor(song);
            song.State = SongState.Saved;
            RaiseProgress();
            return;
        }

        try
        {
            var found = await _matcher.FindAsync(song.Track, token);
            song.Candidates = found.Select(c => new CandidateRow(c)).ToList();
            var best = found.FirstOrDefault(c => c.Quality != MatchQuality.Rejected);
            song.Match = best;
            song.State = best?.Quality switch { MatchQuality.Exact => SongState.Ready, MatchQuality.Close => SongState.Review, _ => SongState.NoMatch };
        }
        catch (Exception e) when (e is ThrottledException or InvalidOperationException or HttpRequestException || (e is TaskCanceledException && !token.IsCancellationRequested))
        {
            song.Error = e is ThrottledException ? e.Message : "YouTube search didn't respond";
            song.State = SongState.Failed;
        }
        RaiseProgress();
    }

    private string FolderFor(SpotifyCollection c) =>
        c.Kind == "track" ? _settings.OutputFolder : Path.Combine(_settings.OutputFolder, Downloader.SafeName(c.Title, 80));

    private string PathFor(SongRow song) => Path.Combine(FolderFor(_collection!), song.FileStem + Downloader.Extension(_settings.Format));

    private void RunRow(SongRow song)
    {
        switch (song.State)
        {
            case SongState.Saved when song.SavedPath is not null: Process.Start("explorer.exe", $"/select,\"{song.SavedPath}\""); break;
            case SongState.NoMatch: PickRequested?.Invoke(song); break;
            case SongState.Failed when song.Match is null: _pace.Reset(); song.State = SongState.Matching; _ = PrepareSongAsync(song, _session.Token); break;
            case SongState.Queued or SongState.Downloading or SongState.Finishing: song.Cancel?.Cancel(); break;
            case SongState.Ready or SongState.Review or SongState.Failed: Start([song]); break;
        }
    }

    public void Choose(SongRow song, Candidate candidate)
    {
        if (song.IsActive) return;
        var changed = song.Match != candidate;
        song.Match = candidate;
        if (changed || song.State is SongState.Review) song.State = SongState.Ready;
        _batch.Remove(song);
        RaiseProgress();
    }

    public void OpenOnYouTube(string url) => ChromeProfiles.Open(url, Profile?.Profile);

    private void DownloadAll() => Start(Songs.Where(CanDownload).ToList());

    private void Start(List<SongRow> songs)
    {
        if (!IsDownloading) { _batch.Clear(); _pace.Reset(); }
        var askedToSignIn = _needSignIn.Count > 0;
        foreach (var song in songs)
        {
            song.Cancel = CancellationTokenSource.CreateLinkedTokenSource(_session.Token);
            song.Percent = 0;
            song.State = SongState.Queued;
            _needSignIn.Remove(song);
            _batch.Add(song);
        }
        if (askedToSignIn && _needSignIn.Count == 0) Notice = "";
        Raise(nameof(OffersSignIn));
        RaiseProgress();
        foreach (var song in songs) _ = DownloadAsync(song, PathFor(song), _settings.Format, song.Cancel!.Token);
    }

    private void CancelDownloads() { foreach (var song in _batch.Where(s => s.IsActive).ToList()) song.Cancel?.Cancel(); }

    private async Task DownloadAsync(SongRow song, string path, AudioFormat format, CancellationToken token)
    {
        var holding = false;
        try
        {
            await _slots.WaitAsync(token);
            holding = true;
            await song.Details.WaitAsync(token);
            while (true)
            {
                await WaitForYouTubeAsync(token);
                song.State = SongState.Downloading;
                var progress = new Progress<DownloadProgress>(p =>
                {
                    if (!song.IsActive || song.State == SongState.Queued) return;
                    song.Percent = p.Percent;
                    if (p.Finishing) song.State = SongState.Finishing;
                    RaiseProgress();
                });
                try
                {
                    var signIn = new SignIn(Profile?.Profile?.Directory, _settings.CookiesFile, _account.Cookies);
                    var length = await _downloader.DownloadAsync(song.Track, song.Match!, path, format, signIn, progress, token);
                    // The real file length is the final word on whether this was the right upload.
                    if (Math.Abs((length - song.Track.Duration).TotalSeconds) > 20)
                        Notice = $"“{song.Title}” came out {Format.LengthNote(length - song.Track.Duration)} than on Spotify. Check it's the right one.";
                    song.SavedPath = path;
                    song.State = SongState.Saved;
                    _pace.Succeeded();
                    return;
                }
                catch (DownloadException e) when (e.Kind == DownloadFailure.BotCheck && _pace.TakeBreak())
                {
                    // The break holds back every song, rather than pushing on with the others.
                    song.State = SongState.Queued;
                }
            }
        }
        catch (OperationCanceledException) { song.State = SongState.Ready; _batch.Remove(song); }
        catch (Exception e)
        {
            song.Error = e is DownloadException or InvalidOperationException ? e.Message
                : e is UnauthorizedAccessException or IOException ? "Couldn't save the file. Check the folder and free space." : "The download didn't finish.";
            song.State = SongState.Failed;
            if (e is DownloadException { Kind: DownloadFailure.SignInNeeded })
            {
                _needSignIn.Add(song);
                Raise(nameof(OffersSignIn));
                Notice = _needSignIn.Count == 1 ? $"YouTube only plays “{song.Title}” when you're signed in."
                    : $"YouTube only plays {_needSignIn.Count} of these songs when you're signed in.";
            }
        }
        finally
        {
            if (holding) _slots.Release();
            RaiseProgress();
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        }
    }

    private async Task WaitForYouTubeAsync(CancellationToken token)
    {
        while (_pace.Remaining > TimeSpan.Zero)
        {
            RaiseProgress();
            await Task.Delay(1000, token);
        }
    }

    // Settings ----------------------------------------------------------------------------------

    public string OutputFolder => _settings.OutputFolder;
    public string FolderName => Path.GetFileName(_settings.OutputFolder.TrimEnd('\\')) is { Length: > 0 } name ? name : _settings.OutputFolder;

    public bool IsM4a { get => _settings.Format == AudioFormat.M4a; set { if (value) SetFormat(AudioFormat.M4a); } }
    public bool IsMp3 { get => _settings.Format == AudioFormat.Mp3; set { if (value) SetFormat(AudioFormat.Mp3); } }
    public bool IsOpus { get => _settings.Format == AudioFormat.Opus; set { if (value) SetFormat(AudioFormat.Opus); } }

    private void SetFormat(AudioFormat format)
    {
        if (_settings.Format == format) return;
        _settings.Format = format;
        _settings.Save();
        Raise(nameof(IsM4a), nameof(IsMp3), nameof(IsOpus));
        RefreshSaved();
    }

    /// <summary>Re-checks which songs already exist after the folder or format changes.</summary>
    private void RefreshSaved()
    {
        if (_collection is null) return;
        foreach (var song in Songs.Where(s => !s.IsActive && s.State is not (SongState.Matching or SongState.NoMatch)))
        {
            var path = PathFor(song);
            if (File.Exists(path)) { song.SavedPath = path; song.State = SongState.Saved; }
            else if (song.State == SongState.Saved && song.Match is null)
            {
                song.State = SongState.Matching;
                _ = PrepareSongAsync(song, _session.Token);
            }
            else if (song.State == SongState.Saved)
                song.State = song.Match!.Quality == MatchQuality.Close ? SongState.Review : SongState.Ready;
        }
        if (!IsDownloading) _batch.Clear();
        RaiseProgress();
    }

    private void ChooseFolder()
    {
        var dialog = new OpenFolderDialog { Title = "Save music to", InitialDirectory = _settings.OutputFolder };
        if (dialog.ShowDialog() != true) return;
        _settings.OutputFolder = dialog.FolderName;
        _settings.Save();
        Raise(nameof(OutputFolder), nameof(FolderName));
        RefreshSaved();
    }

    private void OpenFolder()
    {
        var folder = _collection is null ? _settings.OutputFolder : FolderFor(_collection);
        if (!Directory.Exists(folder)) folder = _settings.OutputFolder;
        try { Process.Start("explorer.exe", $"\"{Directory.CreateDirectory(folder).FullName}\""); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Notice = "Couldn't open the folder. Choose another one."; }
    }

    // Chrome profile ----------------------------------------------------------------------------

    public ProfileRow? Profile
    {
        get => _profile;
        set
        {
            if (value is null || !Set(ref _profile, value)) return;
            _settings.ChromeProfile = value.Profile?.Directory;
            _settings.Save();
            _downloader.ForgetLocks();
            ProfileNote = "";
        }
    }

    public string ProfileNote { get => _profileNote; private set => Set(ref _profileNote, value); }
    public bool HasCookies => _settings.CookiesFile is not null;
    public string CookiesName => Path.GetFileName(_settings.CookiesFile) ?? "";

    public void ReloadProfiles()
    {
        var chosen = _settings.ChromeProfile;
        Profiles.Clear();
        Profiles.Add(new ProfileRow(null));
        foreach (var profile in ChromeProfiles.List()) Profiles.Add(new ProfileRow(profile));
        _profile = Profiles.FirstOrDefault(p => p.Profile?.Directory == chosen) ?? Profiles[0];
        if (_settings.CookiesFile is { } file && !File.Exists(file)) _settings.CookiesFile = null;
        Raise(nameof(Profile), nameof(HasCookies), nameof(CookiesName));
    }

    public bool IsSignedIn => _account.Cookies is not null;
    public string SignInLabel => _isSigningIn ? "Finish signing in, then close that window" : IsSignedIn ? "Sign in again" : "Sign in to YouTube";
    /// <summary>Whether the message bar should offer the sign-in button.</summary>
    public bool OffersSignIn => _needSignIn.Count > 0 || _isSigningIn;

    private async Task SignInAsync()
    {
        if (_isSigningIn) return;
        if (ChromeProfiles.Executable is null) { Notice = "Signing in needs Google Chrome, which isn't installed. You can use a cookies.txt file instead."; return; }
        _isSigningIn = true;
        Raise(nameof(SignInLabel), nameof(OffersSignIn));
        Notice = "Sign in to YouTube in the Chrome window that just opened, then close that window.";
        var ok = false;
        try { ok = await _account.SignInAsync(CancellationToken.None); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException or InvalidOperationException
            or System.ComponentModel.Win32Exception or System.Net.WebSockets.WebSocketException) { }
        _isSigningIn = false;
        Raise(nameof(SignInLabel), nameof(IsSignedIn), nameof(OffersSignIn));
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        if (!ok) { Notice = "You're not signed in to YouTube yet. Try again, and close the window only once YouTube shows your account."; return; }
        ProfileNote = "";
        Notice = "Signed in to YouTube.";
        var waiting = _needSignIn.Where(s => Songs.Contains(s) && s.State == SongState.Failed).ToList();
        _needSignIn.Clear();
        Raise(nameof(OffersSignIn));
        if (waiting.Count > 0) Start(waiting);
    }

    private void SignOut()
    {
        _account.SignOut();
        Raise(nameof(SignInLabel), nameof(IsSignedIn));
    }

    private void ChooseCookies()
    {
        var dialog = new OpenFileDialog { Title = "Choose a cookies.txt file", Filter = "Cookies file (*.txt)|*.txt" };
        if (dialog.ShowDialog() == true) SetCookies(dialog.FileName);
    }

    private void SetCookies(string? path)
    {
        _settings.CookiesFile = path;
        _settings.Save();
        Raise(nameof(HasCookies), nameof(CookiesName));
    }

    // Proxies -----------------------------------------------------------------------------------

    private ProxyRow? _activeProxy;
    private string _newProxy = "", _proxyError = "";
    public ObservableCollection<ProxyRow> Proxies { get; } = [];
    public string NewProxy { get => _newProxy; set { if (Set(ref _newProxy, value)) ProxyError = ""; } }
    public string ProxyError { get => _proxyError; private set => Set(ref _proxyError, value); }

    public ProxyRow? ActiveProxy
    {
        get => _activeProxy;
        set
        {
            if (value is null || !Set(ref _activeProxy, value)) return;
            _proxy.Address = value.Address;
            Raise(nameof(ProxyTip));
            SaveProxies();
        }
    }

    public string ProxyTip => _proxy.Address is null ? "Proxy: direct connection" : $"Proxy: {ActiveProxy!.Name}";

    private void LoadProxies()
    {
        Proxies.Add(new ProxyRow(null));
        foreach (var saved in _settings.Proxies)
            Proxies.Add(new ProxyRow(ProxyChoice.Unprotect(saved) is { } text ? ProxyChoice.Parse(text) : null));
        _activeProxy = Proxies.ElementAtOrDefault(_settings.ActiveProxy + 1) ?? Proxies[0];
        _proxy.Address = _activeProxy.Address;
        // Entries that can't be read on this account are dropped.
        foreach (var broken in Proxies.Skip(1).Where(p => p.Address is null).ToList()) Proxies.Remove(broken);
        if (!Proxies.Contains(_activeProxy)) _activeProxy = Proxies[0];
    }

    private void AddProxy()
    {
        // A whole list can be pasted at once.
        var addresses = NewProxy.Split([' ', '\t', '\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries).Select(ProxyChoice.Parse).ToList();
        if (addresses.Count == 0 || addresses.Contains(null))
        {
            ProxyError = "Use host:port, host:port:user:password, or an address starting with http://, https://, socks4:// or socks5://.";
            return;
        }
        ProxyRow? first = null;
        foreach (var address in addresses)
        {
            var row = Proxies.FirstOrDefault(p => p.Address?.OriginalString == address!.OriginalString);
            if (row is null) Proxies.Add(row = new ProxyRow(address));
            first ??= row;
        }
        NewProxy = "";
        ActiveProxy = first;
        SaveProxies();
    }

    private void RemoveProxy(ProxyRow row)
    {
        if (ActiveProxy == row) ActiveProxy = Proxies[0];
        Proxies.Remove(row);
        SaveProxies();
    }

    private void SaveProxies()
    {
        _settings.Proxies = Proxies.Skip(1).Select(p => ProxyChoice.Protect(p.Address!.OriginalString)).ToList();
        _settings.ActiveProxy = Proxies.IndexOf(ActiveProxy!) - 1;
        _settings.Save();
    }

    // Tools -------------------------------------------------------------------------------------

    private async Task PrepareToolsAsync()
    {
        try { await ToolBox.ReadyAsync(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
        {
            Notice = "The download tools couldn't be unpacked. Free up about 400 MB on this drive and restart the app.";
        }
    }

    private async Task UpdateAsync()
    {
        _isUpdating = true;
        Notice = "Updating yt-dlp…";
        try { Notice = $"yt-dlp is up to date ({await ToolBox.UpdateYtDlpAsync(CancellationToken.None)})."; }
        catch (Exception e) { Notice = e is InvalidOperationException ? e.Message : "yt-dlp couldn't be updated. Try again later."; }
        finally { _isUpdating = false; }
    }

    public void Shutdown() { _session.Cancel(); _cache.Save(); }
}
