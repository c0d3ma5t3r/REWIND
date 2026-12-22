using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Rewind.Core.Metadata;

namespace Rewind.App.ViewModels;

/// <summary>One episode file on the Rip screen: its season, episode and title, all editable.</summary>
public sealed partial class EpisodeRowViewModel : ObservableObject
{
    private readonly Action _changed;
    private readonly EpisodeSlot _from;

    public EpisodeRowViewModel(EpisodeMatch match, Action changed)
    {
        _changed = changed;
        _from = match.Slot;
        Season = match.Slot.Season.ToString(CultureInfo.InvariantCulture);
        Episode = match.Slot.Episode.ToString(CultureInfo.InvariantCulture);
        Name = match.Slot.Title ?? string.Empty;
        Length = match.Length.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture);
        Warning = match.LengthMatches == false && match.Slot.Runtime is { } r
            ? $"TVmaze lists {r.TotalMinutes:0} min: check it is this episode"
            : null;
    }

    public string Length { get; }

    public string? Warning { get; }

    public bool HasWarning => Warning is not null;

    [ObservableProperty] public partial string Season { get; set; }
    [ObservableProperty] public partial string Episode { get; set; }
    [ObservableProperty] public partial string Name { get; set; }

    public bool IsSpecial => Season.Trim() == "0" || Season.Trim() == "00";

    /// <summary>The episode as typed, or null while a number is not valid.</summary>
    public EpisodeSlot? ToSlot()
    {
        if (!int.TryParse(Season, NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) || s < 0) return null;
        if (!int.TryParse(Episode, NumberStyles.Integer, CultureInfo.InvariantCulture, out var e) || e < 1) return null;
        var title = string.IsNullOrWhiteSpace(Name) ? null : Name.Trim();
        // Where it aired stays with the special the guide gave; a special typed in by hand airs nowhere in particular.
        return s == _from.Season && e == _from.Episode
            ? _from with { Title = title }
            : new EpisodeSlot(s, e, title);
    }

    partial void OnSeasonChanged(string value)
    {
        OnPropertyChanged(nameof(IsSpecial));
        _changed();
    }

    partial void OnEpisodeChanged(string value) => _changed();

    partial void OnNameChanged(string value) => _changed();
}
