using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rewind.App.Services;
using Rewind.Core.Playback;

namespace Rewind.App.ViewModels;

/// <summary>An entry in the audio or subtitle list; Id null is "Off".</summary>
public sealed record TrackChoice(int? Id, string Label);

/// <summary>
/// The Player screen: plays discs and files in mpv's window and controls it from here, over mpv's IPC
/// socket. mpv reports its state many times a second, so the screen copies at most one snapshot per
/// UI frame, and changes it made itself are not sent back to mpv.
/// </summary>
public sealed partial class PlayerViewModel : ViewModelBase
{
    private readonly AppServices _services;
    private readonly IDialogService _dialogs;
    private PlayerState? _pending;
    private bool _applying;

    public PlayerViewModel(AppServices services, DiscSession session, IDialogService dialogs)
    {
        _services = services;
        _dialogs = dialogs;
        Session = session;
        services.Player.StateChanged += OnState;
        Session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(DiscSession.Selected) or nameof(DiscSession.SelectedIsVideo))
            {
                OnPropertyChanged(nameof(CanPlayDisc));
                OnPropertyChanged(nameof(DiscButtonText));
            }
        };
    }

    public DiscSession Session { get; }

    [ObservableProperty] public partial bool IsRunning { get; set; }
    [ObservableProperty] public partial bool HasMedia { get; set; }
    [ObservableProperty] public partial string NowPlaying { get; set; } = "Nothing playing";
    [ObservableProperty] public partial string? Source { get; set; }
    [ObservableProperty] public partial bool Paused { get; set; }
    [ObservableProperty] public partial double Duration { get; set; }
    [ObservableProperty] public partial double Position { get; set; }
    [ObservableProperty] public partial string PositionText { get; set; } = "0:00";
    [ObservableProperty] public partial string DurationText { get; set; } = "0:00";
    [ObservableProperty] public partial double Volume { get; set; } = 100;
    [ObservableProperty] public partial string? Message { get; set; }
    [ObservableProperty] public partial PlayerChapter? SelectedChapter { get; set; }
    [ObservableProperty] public partial TrackChoice? SelectedAudio { get; set; }
    [ObservableProperty] public partial TrackChoice? SelectedSubtitle { get; set; }

    public ObservableCollection<PlayerChapter> Chapters { get; } = [];
    public ObservableCollection<TrackChoice> AudioTracks { get; } = [];
    public ObservableCollection<TrackChoice> SubtitleTracks { get; } = [];

    public string PauseText => Paused ? "Play" : "Pause";
    public bool HasChapters => Chapters.Count > 0;
    public bool CanPlayDisc => Session.SelectedIsVideo;
    public string DiscButtonText => Session.Selected is { } d && Session.SelectedIsVideo
        ? $"Play disc in {d.Device}"
        : "Play disc";

    partial void OnPausedChanged(bool value) => OnPropertyChanged(nameof(PauseText));

    /// <summary>Plays the main feature of the disc selected on the Drives screen.</summary>
    [RelayCommand]
    private async Task PlayDisc()
    {
        if (Session.Selected is not { } card || !card.Drive.Media.IsVideoDisc) return;
        if (_services.RipQueue.IsDriveBusy(card.Device))
        {
            Message = $"{card.Device} is being ripped. Play it when the rip is done, or play the ripped file from the Library.";
            return;
        }
        await RunAsync(() => _services.Player.PlayDiscAsync(card.Drive), $"Opening {Session.DiscName}…");
    }

    [RelayCommand]
    private async Task OpenFile()
    {
        var path = await _dialogs.PickVideoFileAsync("Play a file", _services.Settings.MoviesRoot);
        if (path is not null) await PlayFileAsync(path);
    }

    public Task PlayFileAsync(string path) =>
        RunAsync(() => _services.Player.PlayFileAsync(path), $"Opening {Path.GetFileName(path)}…");

    private async Task RunAsync(Func<Task> start, string opening)
    {
        Message = opening;
        try
        {
            await start();
            Message = null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or MpvCommandException or System.Net.Sockets.SocketException)
        {
            Message = ex is TimeoutException
                ? "mpv did not open its control socket. Check that mpv starts on its own (run mpv --version in a terminal)."
                : ex.Message;
        }
    }

    [RelayCommand] private Task TogglePause() => _services.Player.TogglePauseAsync();
    [RelayCommand] private Task Back() => _services.Player.SeekRelativeAsync(-10);
    [RelayCommand] private Task Forward() => _services.Player.SeekRelativeAsync(30);
    [RelayCommand] private Task PreviousChapter() => _services.Player.PreviousChapterAsync();
    [RelayCommand] private Task NextChapter() => _services.Player.NextChapterAsync();
    [RelayCommand] private Task Stop() => _services.Player.StopAsync();
    [RelayCommand] private Task Close() => _services.Player.QuitAsync();

    partial void OnPositionChanged(double value)
    {
        PositionText = Clock(value);
        // A drag on the seek bar; not mpv's own position coming back.
        if (!_applying && Math.Abs(value - _services.Player.State.Position.TotalSeconds) > 1.5)
            _ = _services.Player.SeekAsync(TimeSpan.FromSeconds(value));
    }

    partial void OnVolumeChanged(double value)
    {
        if (!_applying) _ = _services.Player.SetVolumeAsync(value);
    }

    partial void OnSelectedChapterChanged(PlayerChapter? value)
    {
        if (!_applying && value is not null) _ = _services.Player.SetChapterAsync(value.Index);
    }

    partial void OnSelectedAudioChanged(TrackChoice? value)
    {
        if (!_applying && value?.Id is { } id) _ = _services.Player.SetAudioAsync(id);
    }

    partial void OnSelectedSubtitleChanged(TrackChoice? value)
    {
        if (!_applying && value is not null) _ = _services.Player.SetSubtitleAsync(value.Id);
    }

    private void OnState(PlayerState state)
    {
        // Coalesce: keep only the newest snapshot and apply it once on the UI thread.
        if (Interlocked.Exchange(ref _pending, state) is null)
            Dispatcher.UIThread.Post(() => Apply(Interlocked.Exchange(ref _pending, null)), DispatcherPriority.Background);
    }

    internal void Apply(PlayerState? s)
    {
        if (s is null) return;
        _applying = true;
        try
        {
            IsRunning = s.IsRunning;
            HasMedia = s.IsRunning && !s.Idle;
            NowPlaying = !s.IsRunning ? "Nothing playing" : s.Idle ? "mpv is open, nothing loaded" : s.Title ?? Path.GetFileName(s.Source) ?? "Playing";
            Source = s.Source;
            Paused = s.Paused;
            Duration = Math.Max(s.Duration.TotalSeconds, 0);
            DurationText = Clock(Duration);
            Position = Math.Min(s.Position.TotalSeconds, Math.Max(Duration, s.Position.TotalSeconds));
            Volume = s.Volume;
            if (s.Error is { } error) Message = error;

            if (!Chapters.SequenceEqual(s.Chapters))
            {
                Chapters.Clear();
                foreach (var c in s.Chapters) Chapters.Add(c);
                OnPropertyChanged(nameof(HasChapters));
            }
            SelectedChapter = s.Chapter is { } ci && ci < Chapters.Count ? Chapters[ci] : null;

            Sync(AudioTracks, s.Audio.Select(t => new TrackChoice(t.Id, t.Label)));
            SelectedAudio = AudioTracks.FirstOrDefault(t => s.Audio.Any(a => a.Selected && a.Id == t.Id));
            Sync(SubtitleTracks, s.Subtitles.Count == 0 ? [] : s.Subtitles.Select(t => new TrackChoice(t.Id, t.Label)).Prepend(new TrackChoice(null, "Off")));
            SelectedSubtitle = SubtitleTracks.FirstOrDefault(t => t.Id is { } id ? s.Subtitles.Any(x => x.Selected && x.Id == id) : !s.Subtitles.Any(x => x.Selected));
        }
        finally
        {
            _applying = false;
        }
    }

    private static void Sync(ObservableCollection<TrackChoice> target, IEnumerable<TrackChoice> items)
    {
        var list = items.ToList();
        if (target.SequenceEqual(list)) return;
        target.Clear();
        foreach (var i in list) target.Add(i);
    }

    internal static string Clock(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.ToString(t.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture);
    }
}
