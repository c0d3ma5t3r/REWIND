using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rewind.App.Services;
using Rewind.Core.Discs;
using Rewind.Core.Metadata;
using Rewind.Core.Naming;
using Rewind.Core.Ripping;

namespace Rewind.App.ViewModels;

/// <summary>
/// One disc on the review list: read and waiting, with its suggested names (movie, or series and one row
/// per episode) to check and edit, why it was held, and Save or Discard.
/// </summary>
public sealed partial class ReviewItemViewModel : ViewModelBase
{
    private readonly AppServices _services;
    private readonly AutoRipViewModel _owner;
    private ReviewNotes _notes;
    private bool _rebuilding;

    public ReviewItemViewModel(AppServices services, AutoRipViewModel owner, RipJob job, ReviewNotes notes)
    {
        _services = services;
        _owner = owner;
        Job = job;
        _notes = notes;
        Read = job.Titles.Select(t => t.Title).ToList();

        _rebuilding = true;
        IsTv = notes.Kind == LibraryKind.TvShow;
        MovieTitle = notes.MovieTitle;
        MovieYear = notes.MovieYear?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        MovieImdbId = notes.MovieImdbId ?? string.Empty;
        SeriesTitle = notes.SeriesTitle;
        SeriesYear = notes.SeriesYear?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        SeriesImdbId = notes.SeriesImdbId ?? string.Empty;
        BuildRows(notes.Episodes, notes.LengthMatches);
        _rebuilding = false;
        UpdatePreview();
    }

    public RipJob Job { get; }

    /// <summary>The titles that were read from the disc.</summary>
    public IReadOnlyList<TitleInfo> Read { get; }

    public string DiscName => Job.DiscName;

    public string ReadText => Job.Device + (Job.DiscDoneAt is { } at ? $" · read {at.LocalDateTime:MMM d, HH:mm}" : "");

    public IReadOnlyList<string> Flags => _notes.Flags;

    public bool HasFlags => _notes.Flags.Count > 0;

    public string? LeftOut => _notes.LeftOut.Count == 0 ? null : "Not read: " + string.Join("; ", _notes.LeftOut);

    public bool CanBeTv => _notes.EpisodeTitleIds.Count > 0;

    public ObservableCollection<EpisodeRowViewModel> Episodes { get; } = new();

    public ObservableCollection<string> OutputPaths { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMovie))]
    public partial bool IsTv { get; set; }

    public bool IsMovie
    {
        get => !IsTv;
        set => IsTv = !value;
    }

    [ObservableProperty] public partial string MovieTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial string MovieYear { get; set; } = string.Empty;
    [ObservableProperty] public partial string MovieImdbId { get; set; } = string.Empty;
    [ObservableProperty] public partial string SeriesTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial string SeriesYear { get; set; } = string.Empty;
    [ObservableProperty] public partial string SeriesImdbId { get; set; } = string.Empty;
    [ObservableProperty] public partial string? Problem { get; set; }
    [ObservableProperty] public partial string? Status { get; set; }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_rebuilding) return;
        switch (e.PropertyName)
        {
            case nameof(IsTv):
                if (IsTv && Episodes.Count == 0 && CanBeTv) Renumber(_owner.NextSeasonValue, _owner.NextEpisodeValue, _owner.GuideFor(SeriesTitle));
                UpdatePreview();
                break;
            case nameof(MovieTitle) or nameof(MovieYear) or nameof(MovieImdbId)
                or nameof(SeriesTitle) or nameof(SeriesYear) or nameof(SeriesImdbId):
                UpdatePreview();
                break;
        }
    }

    /// <summary>Called when the queue reports a change, such as a failed save.</summary>
    public void Refresh() => Status = Job.Error is { } error ? "Could not save: " + error : null;

    /// <summary>The last regular (not special) episode, where the next disc carries on.</summary>
    public EpisodeSlot? LastRegularEpisode() => Episodes.Select(r => r.ToSlot()).LastOrDefault(s => s is { IsSpecial: false });

    /// <summary>Numbers the episodes again from a start: along the guide when there is one, otherwise in order.</summary>
    public void Renumber(int season, int episode, EpisodeGuide? guide)
    {
        var lengths = EpisodeLengths();
        var series = new SeriesName(SeriesTitle.Trim(), int.TryParse(SeriesYear, NumberStyles.Integer, CultureInfo.InvariantCulture, out var year) ? year : null,
            AutoRipViewModel.ImdbIdOrNull(SeriesImdbId));
        var taken = _owner.TakenSpecials(SeriesTitle, except: this).Concat(_owner.SavedSpecials(series)).ToList();
        var matches = guide?.Assign(season, episode, lengths, taken) ?? EpisodeGuide.Sequential(season, episode, lengths);
        // Specials count up from the library's Season 00 and other discs on their way, not TVmaze's list.
        matches = SpecialNumbers.Renumber(matches, taken);
        BuildRows(matches.Select(m => m.Slot).ToList(), matches.Select(m => m.LengthMatches).ToList());
        UpdatePreview();
    }

    private List<TimeSpan> EpisodeLengths()
    {
        var titles = _notes.EpisodeTitleIds.Select(id => Read.FirstOrDefault(t => t.Id == id)).OfType<TitleInfo>().ToList();
        return _notes.SplitInto is >= 2 and var n && titles.Count == 1
            ? Enumerable.Repeat(titles[0].Duration / n, n).ToList()
            : titles.Select(t => t.Duration).ToList();
    }

    private void BuildRows(IReadOnlyList<EpisodeSlot> slots, IReadOnlyList<bool?> matches)
    {
        var lengths = EpisodeLengths();
        var was = _rebuilding;
        _rebuilding = true;
        try
        {
            Episodes.Clear();
            for (var i = 0; i < slots.Count; i++)
            {
                var length = i < lengths.Count ? lengths[i] : TimeSpan.Zero;
                var match = i < matches.Count ? matches[i] : null;
                Episodes.Add(new EpisodeRowViewModel(new EpisodeMatch(slots[i], length, match), OnEpisodeEdited));
            }
        }
        finally
        {
            _rebuilding = was;
        }
    }

    private void OnEpisodeEdited()
    {
        if (_rebuilding) return;
        UpdatePreview();
    }

    /// <summary>The notes as edited, or null with <see cref="Problem"/> set while something typed is not valid.</summary>
    private ReviewNotes? Current()
    {
        if (IsTv)
        {
            if (!CanBeTv) { Problem = "No episodes were read from this disc. Save it as a movie, or discard it and rip it again from the Rip screen."; return null; }
            if (string.IsNullOrWhiteSpace(SeriesTitle)) { Problem = "Type the series name."; return null; }
            var slots = Episodes.Select(r => r.ToSlot()).ToList();
            if (slots.Count == 0 || slots.Any(s => s is null)) { Problem = "Each episode needs a season (0 for a special) and an episode number."; return null; }
            return _notes with
            {
                Kind = LibraryKind.TvShow,
                SeriesTitle = SeriesTitle.Trim(),
                SeriesYear = ParseInt(SeriesYear),
                SeriesImdbId = AutoRipViewModel.ImdbIdOrNull(SeriesImdbId),
                Episodes = slots.Select(s => s!).ToList(),
                LengthMatches = [],
            };
        }
        if (_notes.MovieTitleIds.Count == 0) { Problem = "Only the episodes were read from this disc (not its longest, play-all title). Save it as a TV show, or discard it and rip it again from the Rip screen."; return null; }
        if (string.IsNullOrWhiteSpace(MovieTitle)) { Problem = "Type the movie's title."; return null; }
        return _notes with
        {
            Kind = LibraryKind.Movie,
            MovieTitle = MovieTitle.Trim(),
            MovieYear = ParseInt(MovieYear),
            MovieImdbId = AutoRipViewModel.ImdbIdOrNull(MovieImdbId),
        };
    }

    private IReadOnlyList<PlannedTitle>? Plan(ReviewNotes notes) => RipPlanner.Plan(notes.ToRequest(Read));

    private void UpdatePreview()
    {
        OutputPaths.Clear();
        Problem = null;
        if (Current() is not { } notes) return;
        var plan = Plan(notes);
        var shownFrom = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(notes.Root)) ?? notes.Root;
        foreach (var path in plan?.SelectMany(p => p.AllTargets) ?? []) OutputPaths.Add(Path.GetRelativePath(shownFrom, path));
        // Keep the edits with the files, so they survive a restart.
        Job.ReviewData = notes.ToJson();
        RipQueue.SaveReviewData(Job);
    }

    [RelayCommand]
    private void Save()
    {
        if (Current() is not { } notes) return;
        var plan = Plan(notes);
        if (plan is null || plan.Count == 0)
        {
            Problem = "Nothing to save: check the titles.";
            return;
        }
        var problems = _services.RipQueue.Approve(Job, notes.Root, plan);
        Problem = problems.Count > 0 ? string.Join(Environment.NewLine, problems) : null;
    }

    [RelayCommand]
    private void Discard()
    {
        _services.RipQueue.Discard(Job);
        _owner.Forget(Job);
        _owner.AddLog($"Discarded {Job.DiscName}.");
    }

    [RelayCommand]
    private void RenumberFollowing() => _owner.RenumberAfter(this);

    private static int? ParseInt(string? s) =>
        int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
}
