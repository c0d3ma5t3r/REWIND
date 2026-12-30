using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Rewind.Core.Metadata;
using Rewind.Core.Ripping;
using Rewind.Core.Subtitles;

namespace Rewind.App.ViewModels;

/// <summary>One episode file on the Rip screen: its season, episode and title, all editable.</summary>
public sealed partial class EpisodeRowViewModel : ObservableObject
{
    private readonly Action _changed;
    private readonly EpisodeSlot _from;

    private readonly string? _lengthWarning;

    /// <summary>Set once the row holds its first values, so later changes are typed ones.</summary>
    private readonly bool _shown;

    /// <param name="check">What the file's subtitles said, once they were compared.</param>
    /// <param name="typed">What was typed by hand before the row was made again.</param>
    public EpisodeRowViewModel(EpisodeMatch match, Action changed, EpisodeCheck? check = null, TypedByHand typed = TypedByHand.None)
    {
        Typed = typed;
        Check = check;
        _changed = changed;
        _from = match.Slot;
        Season = match.Slot.Season.ToString(CultureInfo.InvariantCulture);
        Episode = match.Slot.Episode.ToString(CultureInfo.InvariantCulture) + (match.Slot.IsDouble ? "-" + match.Slot.End.ToString(CultureInfo.InvariantCulture) : "");
        Name = match.Slot.Title ?? string.Empty;
        Length = match.Length.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture);
        _lengthWarning = match.LengthMatches == false && match.Slot.Runtime is { } r
            ? $"TVmaze lists {r.TotalMinutes:0} min: check it is this episode"
            : null;
        _shown = true;
    }

    public string Length { get; }

    /// <summary>What was typed by hand, which Re-check keeps.</summary>
    public TypedByHand Typed { get; private set; }

    public EpisodeCheck? Check { get; }

    private EpisodeCheckState CheckState => Check?.StateFor(ToSlot()) ?? EpisodeCheckState.Unknown;

    /// <summary>The dialogue on the disc is the episode this row names now.</summary>
    public bool IsConfirmed => CheckState == EpisodeCheckState.Confirmed;

    /// <summary>The dialogue is another episode's, or at least not this one's.</summary>
    public bool IsMismatch => CheckState == EpisodeCheckState.Mismatch;

    public string? Warning => CheckState switch
    {
        EpisodeCheckState.Confirmed => null,
        EpisodeCheckState.Mismatch when Check?.Match is { } m => $"The subtitles are from {(m.IsSpecial ? "the special" : m.Code)} {m.Title}".TrimEnd(),
        EpisodeCheckState.Mismatch => "The subtitles don't match this episode",
        _ => _lengthWarning,
    };

    public bool HasWarning => Warning is not null;

    [ObservableProperty] public partial string Season { get; set; }
    [ObservableProperty] public partial string Episode { get; set; }
    [ObservableProperty] public partial string Name { get; set; }

    public bool IsSpecial => Season.Trim() == "0" || Season.Trim() == "00";

    /// <summary>The episode as typed, or null while a number is not valid.</summary>
    public EpisodeSlot? ToSlot()
    {
        if (!int.TryParse(Season, NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) || s < 0) return null;
        // "25-26": one title that holds two episodes.
        var numbers = Episode.Split('-', 2);
        if (!int.TryParse(numbers[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var e) || e < 1) return null;
        int? last = null;
        if (numbers.Length == 2)
        {
            if (s == 0 || !int.TryParse(numbers[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) || l != e + 1) return null;
            last = l;
        }
        var title = string.IsNullOrWhiteSpace(Name) ? null : Name.Trim();
        // Where it aired stays with the special the guide gave; a special typed in by hand airs nowhere in particular.
        return s == _from.Season && e == _from.Episode && last == _from.LastEpisode
            ? _from with { Title = title }
            : new EpisodeSlot(s, e, title) { LastEpisode = last };
    }

    partial void OnSeasonChanged(string value)
    {
        OnPropertyChanged(nameof(IsSpecial));
        Edited(TypedByHand.Number);
    }

    partial void OnEpisodeChanged(string value) => Edited(TypedByHand.Number);

    partial void OnNameChanged(string value) => Edited(TypedByHand.Title);

    private void Edited(TypedByHand what)
    {
        if (!_shown) return;
        // An emptied title is one to look up again.
        Typed = what == TypedByHand.Title && string.IsNullOrWhiteSpace(Name) ? Typed & ~what : Typed | what;
        OnPropertyChanged(nameof(IsConfirmed));
        OnPropertyChanged(nameof(Warning));
        OnPropertyChanged(nameof(HasWarning));
        _changed();
    }
}
