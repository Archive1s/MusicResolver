using System.Windows.Media;
using MusicResolver.Core;

namespace MusicResolver.UI;

public enum SongState { Matching, Ready, Review, NoMatch, Queued, Downloading, Finishing, Saved, Failed }

public sealed class SongRow(Track track) : Observable
{
    private SongState _state = SongState.Matching;
    private double _percent;
    private string _error = "";
    private ImageSource? _art;
    private Candidate? _match;
    private List<CandidateRow> _candidates = [];

    public Track Track { get; } = track;
    public int Number => Track.Position;
    public string Title => Track.Title;
    public string Artists => Track.ArtistText;
    public string Length => Format.Clock(Track.Duration);

    /// <summary>File name without its extension, unique within the collection.</summary>
    public required string FileStem { get; init; }
    public string? SavedPath { get; set; }
    /// <summary>Loading of the album, cover and year from Spotify. Never fails.</summary>
    public Task Details { get; set; } = Task.CompletedTask;
    public CancellationTokenSource? Cancel { get; set; }

    public ImageSource? Art { get => _art; set => Set(ref _art, value); }

    public SongState State
    {
        get => _state;
        set
        {
            if (Set(ref _state, value))
                Raise(nameof(MatchTitle), nameof(MatchNote), nameof(StateText), nameof(Glyph), nameof(ActionTip), nameof(IsActive));
        }
    }

    public double Percent
    {
        get => _percent;
        set { if (Set(ref _percent, value)) Raise(nameof(StateText)); }
    }

    public string Error { get => _error; set { if (Set(ref _error, value)) Raise(nameof(MatchNote)); } }

    public Candidate? Match
    {
        get => _match;
        set
        {
            if (!Set(ref _match, value)) return;
            foreach (var row in _candidates) row.IsChosen = row.Candidate == value;
            Raise(nameof(MatchTitle), nameof(MatchNote));
        }
    }

    public List<CandidateRow> Candidates { get => _candidates; set => Set(ref _candidates, value); }

    public bool IsActive => State is SongState.Queued or SongState.Downloading or SongState.Finishing;

    public string MatchTitle => State == SongState.Matching ? "Looking on YouTube…" : Match?.Title ?? State switch
    {
        SongState.Saved => "Saved earlier",
        SongState.Failed => "Not matched yet",
        _ => "No match found",
    };

    public string MatchNote => State switch
    {
        SongState.Matching => "",
        SongState.Failed => Error,
        SongState.Saved when Match is null => "Already in your folder",
        _ when Match is null => Candidates.Count > 0 ? "Choose one yourself" : "Nothing on YouTube fits",
        _ => $"{Format.Clock(Match.Duration)}, {Format.LengthNote(Match.Difference)}",
    };

    public string StateText => State switch
    {
        SongState.Queued => "Waiting",
        SongState.Downloading => Percent < 1 ? "Starting" : $"{Percent:0}%",
        SongState.Finishing => "Tagging",
        SongState.Saved => "Saved",
        SongState.Failed => "Failed",
        SongState.Review => "Check match",
        _ => "",
    };

    public string Glyph => State switch
    {
        SongState.Queued or SongState.Downloading or SongState.Finishing => "\uE711",
        SongState.Saved => "\uE73E",
        SongState.Failed => "\uE72C",
        SongState.NoMatch => "\uE721",
        _ => "\uE896",
    };

    public string ActionTip => State switch
    {
        SongState.Queued or SongState.Downloading or SongState.Finishing => "Cancel this song",
        SongState.Saved => "Show in folder",
        SongState.Failed => "Try again",
        SongState.NoMatch => "Choose a match",
        _ => "Download this song",
    };
}

public sealed class CandidateRow(Candidate candidate) : Observable
{
    private bool _isChosen;
    public Candidate Candidate { get; } = candidate;
    public string Title => Candidate.Title;
    public string Detail => $"{Candidate.Channel}{(Candidate.IsSong ? "" : " (video)")}";
    public string Length => Format.Clock(Candidate.Duration);
    public string Note => Format.LengthNote(Candidate.Difference);
    public bool IsChosen { get => _isChosen; set => Set(ref _isChosen, value); }
}

public sealed class RecentRow(RecentLink link) : Observable
{
    private ImageSource? _art;
    public RecentLink Link { get; } = link;
    public string Title => Link.Title;
    public string Detail => Link.Kind == "track" ? $"Song by {Link.Owner}" : $"{(Link.Kind == "album" ? "Album" : "Playlist")}, {Link.Songs} songs";
    public ImageSource? Art { get => _art; set => Set(ref _art, value); }
}

public sealed class ProxyRow(Uri? address)
{
    public Uri? Address { get; } = address;
    public string Name => Address is null ? "Direct connection" : ProxyChoice.Label(Address);
    public string Detail => Address is null ? "No proxy" : Address.Scheme.ToUpperInvariant() + (Address.UserInfo.Length > 0 ? ", with login" : "");
    public bool CanRemove => Address is not null;
}

public sealed class ProfileRow(ChromeProfile? profile)
{
    public ChromeProfile? Profile { get; } = profile;
    public string Name => Profile?.Name ?? "Signed out";
    public string Detail => Profile is null ? "Don't use a Chrome profile" : Profile.Account == Profile.Name ? "" : Profile.Account;
    public string Initial => Profile is null ? "" : Name[..1].ToUpperInvariant();
    public ImageSource? Avatar { get; } = Artwork.FromFile(profile?.AvatarPath, 96);
}
