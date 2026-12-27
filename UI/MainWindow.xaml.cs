using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using MusicResolver.Core;

namespace MusicResolver.UI;

public partial class MainWindow : Window
{
    private readonly MainViewModel _model = new();

    public MainWindow(string? link)
    {
        InitializeComponent();
        DataContext = _model;
        ProxyPopup.CustomPopupPlacementCallback = ProfilePopup.CustomPopupPlacementCallback = (popup, target, _) =>
            [new CustomPopupPlacement(new Point(target.Width - popup.Width + 16, target.Height), PopupPrimaryAxis.Horizontal)];
        _model.PropertyChanged += OnModelChanged;
        _model.PickRequested += song => ShowMatches(song, null);
        ProfileList.SelectionChanged += (_, e) => { if (ProfilePopup.IsOpen && e.AddedItems.Count > 0) ProfilePopup.IsOpen = false; };
        SizeChanged += (_, e) =>
        {
            if (IsShort) SetCompact(true);
            else if (e.PreviousSize.Height < 680) SetCompact(false);
        };
        StateChanged += (_, _) => FitToState();
        PreviewDragOver += OnDragOver;
        Drop += OnDrop;
        Loaded += (_, _) =>
        {
            FirstLink.Focus();
            if (link is not null) Open(link);
        };
    }

    private void Open(string link)
    {
        _model.Link = link;
        _ = _model.LoadAsync();
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.Tint))
        {
            Fade(TintTop, Color.FromArgb(0xB0, _model.Tint.R, _model.Tint.G, _model.Tint.B));
            Fade(TintBottom, Color.FromArgb(0, _model.Tint.R, _model.Tint.G, _model.Tint.B));
        }
        else if (e.PropertyName == nameof(MainViewModel.Title) && SongList.Items.Count > 0) SongList.ScrollIntoView(SongList.Items[0]);
    }

    private static void Fade(GradientStop stop, Color color)
    {
        var time = SystemParameters.ClientAreaAnimation ? TimeSpan.FromMilliseconds(450) : TimeSpan.Zero;
        stop.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(color, time));
    }

    private void FadeIn(object? sender, System.Windows.Data.DataTransferEventArgs e)
    {
        var image = (FrameworkElement)sender!;
        var target = double.Parse((string)image.Tag, System.Globalization.CultureInfo.InvariantCulture);
        image.BeginAnimation(OpacityProperty, new DoubleAnimation(0, target, Motion(500)));
    }

    private static TimeSpan Motion(int milliseconds) =>
        SystemParameters.ClientAreaAnimation ? TimeSpan.FromMilliseconds(milliseconds) : TimeSpan.Zero;

    private bool _compact;

    /// <summary>Shrinks the header while browsing down a long list, and restores it back at the top.</summary>
    private void OnSongsScrolled(object sender, ScrollChangedEventArgs e)
    {
        // Short lists would stop being scrollable once the header shrank, and flip back and forth.
        if (IsShort) return;
        if (!_compact && e.VerticalOffset > 30 && e.ExtentHeight > e.ViewportHeight + 300) SetCompact(true);
        else if (_compact && (e.VerticalOffset <= 0 || e.ExtentHeight < e.ViewportHeight)) SetCompact(false);
    }

    /// <summary>Short windows always use the small header, so the list keeps most of the space.</summary>
    private bool IsShort => ActualHeight < 680;

    private void SetCompact(bool compact)
    {
        if (_compact == compact) return;
        _compact = compact;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        foreach (var side in new[] { WidthProperty, HeightProperty })
            CoverBox.BeginAnimation(side, new DoubleAnimation(compact ? 92 : 188, Motion(220)) { EasingFunction = ease });
        HeaderTitle.BeginAnimation(FontSizeProperty, new DoubleAnimation(compact ? 24 : 38, Motion(220)) { EasingFunction = ease });
        HeaderTitle.TextWrapping = compact ? TextWrapping.NoWrap : TextWrapping.Wrap;
        HeaderByline.Visibility = HeaderSummary.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        Header.Margin = compact ? new Thickness(32, 6, 32, 14) : new Thickness(32, 16, 32, 20);
    }

    // Links can be dropped straight from Spotify or a browser.
    private static string? DroppedLink(DragEventArgs e) =>
        e.Data.GetData(DataFormats.UnicodeText) is string text && SpotifyClient.LooksLikeLink(text) ? text : null;

    private static void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = DroppedLink(e) is null ? DragDropEffects.None : DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e) { if (DroppedLink(e) is { } link) Open(link); }

    private void OpenProfiles(object sender, RoutedEventArgs e)
    {
        _model.ReloadProfiles();
        ProfilePopup.IsOpen = true;
    }

    private void OpenProxies(object sender, RoutedEventArgs e) => ProxyPopup.IsOpen = true;

    // A one-line text box would keep only the first line of a pasted list.
    private void PasteProxies(object sender, DataObjectPastingEventArgs e)
    {
        if (e.DataObject.GetData(DataFormats.UnicodeText) is string text)
            e.DataObject = new DataObject(DataFormats.UnicodeText, text.ReplaceLineEndings(" "));
    }

    private void ShowMatches(object sender, RoutedEventArgs e)
    {
        var button = (FrameworkElement)sender;
        ShowMatches((SongRow)button.DataContext, button);
    }

    private void ShowMatches(SongRow song, UIElement? near)
    {
        if (song.Candidates.Count == 0) return;
        MatchPopup.DataContext = null;
        MatchPopup.PlacementTarget = near ?? SongList.ItemContainerGenerator.ContainerFromItem(song) as UIElement ?? SongList;
        MatchPopup.DataContext = song;
        MatchPopup.IsOpen = true;
    }

    private void PickMatch(object sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems is not [CandidateRow row] || MatchPopup.DataContext is not SongRow song) return;
        _model.Choose(song, row.Candidate);
        MatchPopup.IsOpen = false;
    }

    private void OpenMatch(object sender, RoutedEventArgs e) =>
        _model.OpenOnYouTube(((CandidateRow)((FrameworkElement)sender).DataContext).Candidate.Url);

    private void Minimise(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    private void CloseWindow(object sender, RoutedEventArgs e) => Close();
    private void Maximise(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void FitToState()
    {
        var full = WindowState == WindowState.Maximized;
        MaximiseButton.Content = full ? "\uE923" : "\uE922";
        // A maximised window extends past the screen by its resize border.
        Root.Margin = full ? new Thickness(8) : new Thickness(0);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        int dark = 1, round = 2;
        _ = DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
        _ = DwmSetWindowAttribute(handle, 33, ref round, sizeof(int));
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_model.IsDownloading && MessageBox.Show(this, "Songs are still downloading. Stop and close?", "Music Resolver",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) e.Cancel = true;
        else _model.Shutdown();
        base.OnClosing(e);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
