using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rewind.App.Services;
using Rewind.Core.Discs;
using Rewind.Core.Metadata;
using Rewind.Core.Naming;
using Rewind.Core.Ripping;
using Rewind.Core.Subtitles;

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
    private CancellationTokenSource? _checking;

    /// <summary>Something was changed by hand, so the disc is not saved unasked.</summary>
    private bool _edited;

    public ReviewItemViewModel(AppServices services, AutoRipViewModel owner, RipJob job, ReviewNotes notes)
    {
        _services = services;
        _owner = owner;
        Job = job;
        _notes = notes with { LookedUpSeries = notes.LookedUpSeries ?? notes.SeriesTitle };
        Read = job.Titles.Select(t => t.Title).ToList();

        _rebuilding = true;
        IsTv = notes.Kind == LibraryKind.TvShow;
        MovieTitle = notes.MovieTitle;
        MovieYear = notes.MovieYear?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        MovieImdbId = notes.MovieImdbId ?? string.Empty;
        SeriesTitle = notes.SeriesTitle;
        SeriesYear = notes.SeriesYear?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        SeriesImdbId = notes.SeriesImdbId ?? string.Empty;
        BuildRows(notes.Episodes, notes.LengthMatches, notes.Typed);
        _rebuilding = false;
        UpdatePreview();
        // Not checked yet, also when REWIND was closed during the check.
        if (notes is { CheckSubtitles: true, SubtitleChecks.Count: 0 }) _ = CheckSubtitlesAsync(saveAfter: true);
    }

    public RipJob Job { get; }

    /// <summary>The suggestion with what was changed by hand, or as it was while something typed is not valid.</summary>
    internal ReviewNotes Notes => Current() ?? _notes;

    /// <summary>The titles that were read from the disc.</summary>
    public IReadOnlyList<TitleInfo> Read { get; }

    public string DiscName => Job.DiscName;

    public string ReadText => Job.Device + (Job.DiscDoneAt is { } at ? $" · read {at.LocalDateTime:MMM d, HH:mm}" : "");

    /// <summary>Why the disc needs a look. Subtitles that confirm every episode settle all but a doubt about the show.</summary>
    public IReadOnlyList<string> Flags => IsTv && !_notes.ShowInDoubt && Episodes.Count > 0 && Episodes.All(e => e.IsConfirmed) ? [] : _notes.Flags;

    public bool HasFlags => Flags.Count > 0;

    /// <summary>What the subtitle check is doing, or why it could not check some episodes.</summary>
    [ObservableProperty] public partial string? CheckNote { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRecheck))]
    public partial bool IsChecking { get; set; }

    /// <summary>Re-check was pressed and is still at it, so the disc stays the one shown.</summary>
    public bool IsRechecking { get; private set; }

    public bool CanRecheck => IsTv && !IsChecking && Episodes.Count > 0;

    /// <summary>The subtitles name other episodes than some rows do.</summary>
    public bool CanUseMatches => IsTv && Episodes.Any(e => e.IsMismatch && e.Check?.Match is not null);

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
                _edited = true;
                if (IsTv && Episodes.Count == 0 && CanBeTv) Renumber(_owner.NextSeasonValue, _owner.NextEpisodeValue, _owner.GuideFor(SeriesTitle));
                UpdatePreview();
                break;
            case nameof(MovieTitle) or nameof(MovieYear) or nameof(MovieImdbId)
                or nameof(SeriesTitle) or nameof(SeriesYear) or nameof(SeriesImdbId):
                _edited = true;
                UpdatePreview();
                break;
        }
    }

    /// <summary>Called when the queue reports a change, such as a failed save.</summary>
    public void Refresh() => Status = Job.Error is { } error ? "Could not save: " + error : null;

    /// <summary>The last regular (not special) episode by number, where the next disc carries on. The disc may store them in another order.</summary>
    public EpisodeSlot? LastRegularEpisode() => EpisodeSlot.Ends(Episodes.Select(r => r.ToSlot()).OfType<EpisodeSlot>()).Last;

    /// <summary>Whether the names are more than a guess: changed by hand, or all confirmed by the subtitles.</summary>
    public bool IsSettled => _edited || Episodes.Any(e => e.Typed != TypedByHand.None) || (Episodes.Count > 0 && Episodes.All(e => e.IsConfirmed));

    /// <summary>The numbers wait for an earlier disc of the box set.</summary>
    public bool InOrderDoubt => Flags.Any(DiscOrder.IsDoubt);

    /// <summary>Numbers the episodes again from a start: along the guide when there is one, otherwise in order.</summary>
    /// <param name="orderSettled">The disc before it is known and certain, so doubts about the order go.</param>
    public void Renumber(int season, int episode, EpisodeGuide? guide, bool orderSettled = false)
    {
        _notes = AutoRipPlanner.Renumber(_notes with { SeriesTitle = SeriesTitle.Trim() }, EpisodeLengths(), season, episode, guide, TakenSpecials(), orderSettled);
        BuildRows(_notes.Episodes, _notes.LengthMatches);
        UpdatePreview();
        if (Job.IsHeld && Current() is { } notes) _owner.ShowProgress(Job, notes);
    }

    private SeriesName Series() => new(SeriesTitle.Trim(), ParseInt(SeriesYear), AutoRipViewModel.ImdbIdOrNull(SeriesImdbId));

    private List<TakenSpecial> TakenSpecials() =>
        _owner.TakenSpecials(SeriesTitle, except: Job).Concat(_owner.SavedSpecials(Series())).ToList();

    /// <summary>
    /// After something was corrected: looks the series up again, lines the episodes up with it from the rows
    /// that are certain (typed by hand, or confirmed by their subtitles), then compares the subtitles again.
    /// It uses the files already read, and never saves the disc.
    /// </summary>
    [RelayCommand]
    private async Task Recheck()
    {
        if (IsChecking || Current() is not { Kind: LibraryKind.TvShow }) return;
        _edited = true;
        IsRechecking = true;
        try { await LineUpAndCheckAsync(); }
        finally { IsRechecking = false; }
    }

    private async Task LineUpAndCheckAsync()
    {
        string? note;
        using (var cancel = _checking = CancellationTokenSource.CreateLinkedTokenSource(_services.Closing))
        {
            IsChecking = true;
            CheckNote = "Looking up the episodes…";
            _owner.CheckingChanged(this);
            try
            {
                note = await LineUpAsync(cancel.Token);
            }
            catch (OperationCanceledException)
            {
                CheckNote = null;
                return;
            }
            finally
            {
                _checking = null;
                IsChecking = false;
                _owner.CheckingChanged(this);
            }
        }
        if (_services.Account.HasKey) await CheckSubtitlesAsync(saveAfter: false);
        else CheckNote = "Subtitles not checked: that needs an OpenSubtitles key (Settings › Episode check).";
        // The list beside it shows the new names too.
        if (Job.IsHeld && Current() is { } checkedNotes) _owner.ShowProgress(Job, checkedNotes);
        if (note is not null) CheckNote = CheckNote is null ? note : note + Environment.NewLine + CheckNote;
    }

    /// <summary>Lines the rows up with TVmaze again. The result is why it could not, if so.</summary>
    private async Task<string?> LineUpAsync(CancellationToken ct)
    {
        var typed = Series();
        // Under a new name, a year and IMDb id that were there before belong to the old series.
        var renamed = _notes.LookedUpSeries is { } before && !AutoRipPlanner.SameName(before, typed.Title);
        var asked = renamed
            ? typed with { Year = typed.Year == _notes.SeriesYear ? null : typed.Year, ImdbId = typed.ImdbId == _notes.SeriesImdbId ? null : typed.ImdbId }
            : typed;
        var (series, guide) = await _owner.GuideAsync(asked, ct, refresh: true);
        ct.ThrowIfCancellationRequested();
        if (guide is null) return $"TVmaze has no show named \"{typed.Title}\", or can't be reached. The names were not changed.";
        // Typed over during the lookup: that is newer than what was looked up.
        if (Series() != typed || Current() is not { Kind: LibraryKind.TvShow } now) return "Something was changed during the lookup. Press Re-check again.";

        // Only for a new series: filling them in otherwise would move the disc to another folder than the discs before it.
        if (renamed)
        {
            _rebuilding = true;
            SeriesYear = series.Year?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            SeriesImdbId = series.ImdbId ?? string.Empty;
            _rebuilding = false;
            now = now with { SeriesYear = series.Year, SeriesImdbId = series.ImdbId };
        }
        var old = now.Episodes;
        _notes = AutoRipPlanner.Realign(now, guide, EpisodeLengths(), TakenSpecials());
        BuildRows(_notes.Episodes, _notes.LengthMatches, _notes.Typed);
        UpdatePreview();
        var changed = _notes.Episodes.Where((e, i) => e.Code != old[i].Code || e.Title != old[i].Title).Count();
        _owner.AddLog($"{DiscName}: looked up again, {(changed == 0 ? "no names changed" : $"{changed} of {old.Count} names changed")}.");
        return null;
    }

    /// <summary>
    /// Compares the read files' subtitles with known ones, marks each episode, and saves the disc if it was
    /// only waiting for this. One disc at a time, in the background; the drive reads on meanwhile.
    /// </summary>
    private async Task CheckSubtitlesAsync(bool saveAfter)
    {
        if (IsChecking || !IsTv) return;
        using var cancel = _checking = CancellationTokenSource.CreateLinkedTokenSource(_services.Closing);
        IsChecking = true;
        CheckNote = "Waiting to check the subtitles…";
        _owner.CheckingChanged(this);
        try
        {
            var checks = _services.Account.HasKey ? await CompareAsync(cancel.Token) : [];
            cancel.Token.ThrowIfCancellationRequested();
            _notes = _notes with { SubtitleChecks = checks };
            // The same rows, now with their marks: anything typed meanwhile stays.
            var slots = Episodes.Select(r => r.ToSlot()).ToList();
            if (slots.All(s => s is not null)) BuildRows(slots.Select(s => s!).ToList(), _notes.LengthMatches, Episodes.Select(r => r.Typed).ToList());
            CheckNote = NoteFor(checks);
            if (Current() is { } now && AutoRipPlanner.NamedBySubtitles(now) is { } named)
            {
                var before = Episodes.Select(r => r.ToSlot()!.Code).ToList();
                var end = LastRegularEpisode();
                Rename(named);
                // Names given by hand were to be saved as they are, so other ones need a look unless clear matches save themselves.
                _notes = _notes with { SaveAfterCheck = _notes.SaveAfterCheck && _services.Settings.AutoSaveClearMatches };
                CheckNote = (before.Order(StringComparer.Ordinal).SequenceEqual(Episodes.Select(r => r.ToSlot()!.Code).Order(StringComparer.Ordinal))
                                ? "The names were filled in from the subtitles: this disc stores its episodes in another order."
                                : "The names were filled in from the subtitles: this disc holds other episodes than it was numbered with.")
                            + (LastRegularEpisode() is { } last && end is not null && last.Code != end.Code
                                ? $" It now ends with {last.Code}, not {end.Code}: press Renumber next discs if discs after it are listed." : "");
                _owner.AddLog($"{DiscName}: renamed by subtitles: {string.Join(", ", before.Zip(Episodes, (b, e) => $"{b} → {e.ToSlot()?.Code}"))}.");
                if (Job.IsHeld && Current() is { } renamed) _owner.ShowProgress(Job, renamed);
            }
            UpdatePreview();
            if (checks.Count > 0)
                _owner.AddLog($"{DiscName}: {Episodes.Count(e => e.IsConfirmed)} of {Episodes.Count} episodes confirmed by subtitles"
                              + (Episodes.Count(e => e.IsMismatch) is > 0 and var wrong ? $", {wrong} named wrong: check the names." : ".")
                              + " " + string.Join("; ", checks.Select((c, i) => c.Detail is { } d && i < Episodes.Count ? $"{Episodes[i].ToSlot()?.Code}: {d}, {c.Quality:P0} readable" : null).OfType<string>())
                              + (CheckNote is { } note ? " " + note.Replace(Environment.NewLine, " ", StringComparison.Ordinal) : ""));
        }
        catch (OperationCanceledException)
        {
            // Saved, discarded, or REWIND is closing (then it is checked at the next start).
            CheckNote = null;
            saveAfter = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            CheckNote = $"Could not check the subtitles: {ex.Message}";
        }
        finally
        {
            _checking = null;
            IsChecking = false;
            _owner.CheckingChanged(this);
        }
        if (saveAfter && !_edited && Job.IsHeld && Current() is { CanSaveUnasked: true }) Save();
    }

    private async Task<IReadOnlyList<EpisodeCheck>> CompareAsync(CancellationToken ct)
    {
        await _owner.CheckSlot.WaitAsync(ct);
        try
        {
            var slots = Episodes.Select(r => r.ToSlot()).OfType<EpisodeSlot>().ToList();
            var paths = _notes.EpisodeTitleIds.Select(id => Job.HeldFiles.GetValueOrDefault(id)).OfType<string>().ToList();
            if (slots.Count != Episodes.Count || paths.Count == 0) return [];
            var split = _notes.SplitInto is >= 2 && paths.Count == 1;
            if (!split && paths.Count != slots.Count) return [];
            var files = split ? [new EpisodeFile(paths[0], slots)] : paths.Select((p, i) => new EpisodeFile(p, [slots[i]])).ToList();

            var (series, guide) = await _owner.GuideAsync(Series(), ct);
            if (!split)
            {
                // As long as two of the others, or as two of the show's: 1:25 is no 60-minute slot.
                var lengths = EpisodeLengths();
                var shortest = lengths.Count > 0 ? lengths.Min() : TimeSpan.Zero;
                files = files.Select((f, i) => f with { MayHoldTwo = i < lengths.Count && (lengths[i] >= shortest * 1.6 || lengths[i] >= guide?.UsualRuntime * 1.3) }).ToList();
            }
            var progress = new Progress<string>(step => { if (IsChecking) CheckNote = step + "…"; });
            return await Task.Run(() => _services.EpisodeChecker.CheckAsync(series, guide, files, progress, ct), ct);
        }
        finally
        {
            _owner.CheckSlot.Release();
        }
    }

    /// <summary>Why episodes could not be compared, once when it is the same for all.</summary>
    private string? NoteFor(IReadOnlyList<EpisodeCheck> checks)
    {
        var notes = checks.Select((c, i) => (c.Note, Code: i < Episodes.Count ? Episodes[i].ToSlot()?.Code : null)).Where(n => n.Note is not null).ToList();
        if (notes.Count == 0) return null;
        return notes.Select(n => n.Note).Distinct().Count() == 1 && notes.Count == checks.Count
            ? $"Not checked by subtitles. {notes[0].Note}"
            : string.Join(Environment.NewLine, notes.Select(n => $"{n.Code} not checked. {n.Note}"));
    }

    /// <summary>Names the rows after the episodes their subtitles are from.</summary>
    [RelayCommand]
    private void UseMatches()
    {
        var slots = Episodes.Select(r => r.IsMismatch && r.Check?.Match is { } m ? m : r.ToSlot()).ToList();
        if (slots.Any(s => s is null)) return;
        _edited = true;
        Rename(slots.OfType<EpisodeSlot>().ToList());
    }

    private void Rename(IReadOnlyList<EpisodeSlot> slots)
    {
        var lengths = EpisodeLengths();
        var matches = SpecialNumbers.Renumber(slots.Select((s, i) => new EpisodeMatch(s, i < lengths.Count ? lengths[i] : TimeSpan.Zero, null)).ToList(), TakenSpecials());
        BuildRows(matches.Select(m => m.Slot).ToList(), []);
        UpdatePreview();
    }

    private IReadOnlyList<TimeSpan> EpisodeLengths() => _notes.EpisodeLengths(Read);

    private void BuildRows(IReadOnlyList<EpisodeSlot> slots, IReadOnlyList<bool?> matches, IReadOnlyList<TypedByHand>? typed = null)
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
                Episodes.Add(new EpisodeRowViewModel(new EpisodeMatch(slots[i], length, match), OnEpisodeEdited,
                    i < _notes.SubtitleChecks.Count ? _notes.SubtitleChecks[i] : null,
                    typed is not null && i < typed.Count ? typed[i] : TypedByHand.None));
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
        _edited = true;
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
                Typed = Episodes.Select(r => r.Typed).ToList(),
                LengthMatches = [],
                // Changed by hand: also after a restart it waits for Save.
                SaveAfterCheck = _notes.SaveAfterCheck && !_edited,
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
        OnPropertyChanged(nameof(Flags));
        OnPropertyChanged(nameof(HasFlags));
        OnPropertyChanged(nameof(CanRecheck));
        OnPropertyChanged(nameof(CanUseMatches));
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
        _owner.ShowProgress(Job, notes);
        // The names it is saved under, which the disc gets again if it is ripped again.
        Job.ReviewData = notes.ToJson();
        var problems = _services.RipQueue.Approve(Job, notes.Root, plan);
        Problem = problems.Count > 0 ? string.Join(Environment.NewLine, problems) : null;
        if (problems.Count == 0) _checking?.Cancel();
    }

    [RelayCommand]
    private void Discard()
    {
        _checking?.Cancel();
        _services.RipQueue.Discard(Job);
        _owner.Forget(Job);
        _owner.AddLog($"Discarded {Job.DiscName}.");
    }

    [RelayCommand]
    private void RenumberFollowing() => _owner.RenumberAfter(this);

    private static int? ParseInt(string? s) =>
        int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
}
